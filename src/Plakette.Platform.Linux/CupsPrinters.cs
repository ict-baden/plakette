// SPDX-License-Identifier: MIT
using System.ComponentModel;
using System.Globalization;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Platform.Linux;

/// <summary>
/// Warteschlangen über CUPS auf der Befehlszeile (Spezifikation §8), gemeinsam für Linux und macOS: Liste über
/// <c>lpstat -e</c>, Standard über <c>lpstat -d</c>, Rohdruck über <c>lp -d {queue} -o raw -t {jobName}</c> mit den
/// Daten auf stdin. Die Befehle laufen über einen <see cref="ICommandRunner"/> (ohne Shell, Sprache „C“); fehlen
/// <c>lp</c> oder <c>lpstat</c>, ist <see cref="IsSupported"/> false mit Grund.
/// </summary>
/// <remarks>
/// <c>lpstat -e</c> meldet keinen Fehler, wenn der CUPS-Dienst nicht läuft – es gibt dann nur eine leere Liste. Bei einer
/// leeren Liste fragt <see cref="List"/> deshalb mit <c>lpstat -r</c> nach, ob der Dienst läuft, und meldet es sonst.
/// Die Klasse steht einmal im Linux-Projekt; Plakette.Platform.MacOS verweist darauf.
/// </remarks>
public sealed partial class CupsPrinters : IPrinterProvider
{
    /// <summary>Höchstdauer für <c>lpstat</c>.</summary>
    public static TimeSpan QueryTimeout { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Höchstdauer für <c>lp</c> (Daten an den lokalen CUPS-Dienst übergeben, nicht bis zum Druck).</summary>
    public static TimeSpan SendTimeout { get; } = TimeSpan.FromSeconds(60);

    private readonly string _systemName;
    private readonly ICommandRunner _runner;
    private readonly Lazy<(string? Lp, string? Lpstat)> _commands;
    private volatile string? _problem;

    /// <summary>Mit den echten Befehlen des Systems.</summary>
    /// <param name="systemName">Systemname für die Meldungen („Linux“, „macOS“).</param>
    public CupsPrinters(string systemName) : this(systemName, new ProcessCommandRunner()) { }

    /// <summary>Mit einem eigenen Befehlsstarter (Tests).</summary>
    /// <param name="systemName">Systemname für die Meldungen.</param>
    /// <param name="runner">Startet <c>lp</c> und <c>lpstat</c>.</param>
    public CupsPrinters(string systemName, ICommandRunner runner)
    {
        ArgumentNullException.ThrowIfNull(systemName);
        ArgumentNullException.ThrowIfNull(runner);
        _systemName = systemName;
        _runner = runner;
        _commands = new Lazy<(string?, string?)>(() => (runner.FindExecutable("lp"), runner.FindExecutable("lpstat")));
    }

    /// <inheritdoc/>
    public bool IsSupported => _commands.Value is { Lp: not null, Lpstat: not null };

    /// <inheritdoc/>
    /// <remarks>Ohne CUPS der Grund dafür; sonst das Problem der letzten Abfrage von <see cref="List"/> oder null.</remarks>
    public string? UnsupportedReason => IsSupported ? _problem : Format(PrinterStrings.Cups_NotInstalled, _systemName);

    /// <inheritdoc/>
    public IReadOnlyList<SystemPrinter> List()
    {
        if (!IsSupported) return [];
        try
        {
            var result = Run(_commands.Value.Lpstat!, ["-e"]);
            if (result.TimedOut)
            {
                _problem = Format(PrinterStrings.Cups_Timeout, "lpstat -e", Seconds(QueryTimeout));
                return [];
            }
            if (result.ExitCode != 0)
            {
                _problem = SchedulerProblem() ?? Format(PrinterStrings.Cups_ListFailed, Details(result), result.ExitCode);
                return [];
            }

            var names = CupsOutput.ParseDestinations(result.StandardOutput);
            if (names.Count == 0)
            {
                // Leer: keine Warteschlangen eingerichtet – oder der Dienst läuft nicht (lpstat -e schweigt dazu)
                _problem = SchedulerProblem();
                return [];
            }
            var defaultName = QueryDefault();
            _problem = null;
            return names.Select(name => new SystemPrinter(name, string.Equals(name, defaultName, StringComparison.Ordinal), null)).ToList();
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            _problem = Format(PrinterStrings.Cups_StartFailed, "lpstat", ex.Message);
            return [];
        }
    }

    /// <inheritdoc/>
    public string? DefaultPrinterName
    {
        get
        {
            if (!IsSupported) return null;
            try
            {
                return QueryDefault();
            }
            catch (Exception ex) when (IsStartProblem(ex))
            {
                return null;
            }
        }
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">CUPS fehlt (Grund in der Meldung).</exception>
    /// <exception cref="IOException">Ungültiger Name, <c>lp</c> nicht startbar, Zeitüberschreitung oder Auftrag abgelehnt.</exception>
    public async Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        if (!IsSupported) throw new NotSupportedException(UnsupportedReason);
        if (string.IsNullOrWhiteSpace(queueName)) throw new IOException(PrinterStrings.Transport_Queue_Missing);
        if (!CupsOutput.IsValidQueueName(queueName)) throw new IOException(Format(PrinterStrings.Cups_InvalidQueueName, queueName));

        CommandResult result;
        try
        {
            result = await _runner.RunAsync(_commands.Value.Lp!, CupsOutput.SendArguments(queueName, jobName), data, SendTimeout, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            // Immer mit dem Token des Aufrufers, auch wenn der Befehlsstarter einen verknüpften Token meldet; lp kann den
            // Auftrag schon übergeben haben
            throw new SendCanceledException(ex, ct);
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            throw new IOException(Format(PrinterStrings.Cups_StartFailed, "lp", ex.Message), ex);
        }

        // Nach der Zeit beendet: vielleicht schon übergeben. Ein Exitcode ungleich 0 heißt dagegen, dass CUPS den Auftrag nicht annahm
        if (result.TimedOut) throw new TransportException(Format(PrinterStrings.Cups_Timeout, "lp", Seconds(SendTimeout)), SendState.Unclear);
        if (result.ExitCode != 0) throw new IOException(Format(PrinterStrings.Cups_SendFailed, queueName, Details(result), result.ExitCode));
    }

    /// <summary>
    /// Läuft der CUPS-Dienst nicht (<c>lpstat -r</c>), die übersetzte Meldung dazu; sonst null (auch wenn sich das nicht
    /// feststellen lässt).
    /// </summary>
    private string? SchedulerProblem()
    {
        var result = Run(_commands.Value.Lpstat!, ["-r"]);
        return !result.TimedOut && CupsOutput.IsSchedulerNotRunning(result.StandardOutput + "\n" + result.StandardError)
            ? Format(PrinterStrings.Cups_SchedulerNotRunning, _systemName)
            : null;
    }

    /// <summary>Standard über <c>lpstat -d</c>; null ohne Standard oder bei einem Fehler.</summary>
    private string? QueryDefault()
    {
        var result = Run(_commands.Value.Lpstat!, ["-d"]);
        return result.TimedOut || result.ExitCode != 0 ? null : CupsOutput.ParseDefault(result.StandardOutput);
    }

    /// <summary>
    /// Befehl synchron ausführen (für <see cref="List"/> und <see cref="DefaultPrinterName"/>). Läuft im Thread-Pool,
    /// damit ein SynchronizationContext des Aufrufers (Oberfläche) nicht blockiert.
    /// </summary>
    private CommandResult Run(string command, string[] arguments) => Run(command, arguments, QueryTimeout);

    /// <summary>Wie <see cref="Run(string, string[])"/>, mit eigener Höchstdauer.</summary>
    private CommandResult Run(string command, string[] arguments, TimeSpan timeout) =>
        Task.Run(() => _runner.RunAsync(command, arguments, null, timeout, CancellationToken.None)).GetAwaiter().GetResult();

    /// <summary>Meldung des Befehls (stderr, sonst stdout) in einer Zeile, sonst „keine weiteren Angaben“.</summary>
    private static string Details(CommandResult result) =>
        CupsOutput.OneLine(result.StandardError) ?? CupsOutput.OneLine(result.StandardOutput) ?? PrinterStrings.Cups_NoDetails;

    /// <summary>Fehler beim Start eines Befehls (kein Programmierfehler).</summary>
    private static bool IsStartProblem(Exception ex) =>
        ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or PlatformNotSupportedException;

    private static int Seconds(TimeSpan time) => (int)Math.Ceiling(time.TotalSeconds);

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}

/// <summary>Reine Logik für CUPS: Argumente für <c>lp</c> und Auswertung der Ausgaben von <c>lpstat</c> (Sprache „C“; Standard und Dienststatus auch deutsch).</summary>
public static partial class CupsOutput
{
    /// <summary>Längste Meldung eines Befehls, die in eine Fehlermeldung übernommen wird.</summary>
    private const int MaxDetailsLength = 300;

    /// <summary>Argumente für <c>lp</c>: <c>-d {queue} -o raw [-t {jobName}]</c>; die Daten kommen über stdin.</summary>
    /// <remarks>Steuerzeichen im Auftragsnamen werden zu Leerzeichen; ein leerer Name lässt <c>-t</c> weg.</remarks>
    public static string[] SendArguments(string queueName, string? jobName)
    {
        var title = new string((jobName ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return title.Length == 0 ? ["-d", queueName, "-o", "raw"] : ["-d", queueName, "-o", "raw", "-t", title];
    }

    /// <summary>
    /// Gültiger Name für <c>lp -d</c>: nicht leer, ohne Leer- und Steuerzeichen, ohne „#“, nicht mit „-“ am Anfang (wäre
    /// eine Option). „Name/Instanz“ ist erlaubt.
    /// </summary>
    public static bool IsValidQueueName(string queueName) =>
        !string.IsNullOrEmpty(queueName) && queueName[0] != '-' && queueName.Length <= 255
        && !queueName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '#');

    /// <summary>Namen aus der Ausgabe von <c>lpstat -e</c> (ein Name je Zeile), ohne Doppelte, sortiert.</summary>
    public static IReadOnlyList<string> ParseDestinations(string output) =>
        Lines(output).Where(IsValidQueueName).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase).ThenBy(name => name, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Standard aus der Ausgabe von <c>lpstat -d</c>: „system default destination: NAME“ (C/en) bzw. die deutsche Fassung
    /// „…: NAME“ – der Name steht nach dem ersten Doppelpunkt. „no system default destination“ (ohne Doppelpunkt) → null.
    /// </summary>
    public static string? ParseDefault(string output)
    {
        foreach (var line in Lines(output))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0) continue;
            var name = line[(colon + 1)..].Trim();
            return IsValidQueueName(name) ? name : null;
        }
        return null;
    }

    /// <summary>
    /// Meldet <c>lpstat -r</c>, dass der CUPS-Dienst nicht läuft? Erkannt wird „scheduler is not running“ (Sprache „C“)
    /// und, falls CUPS die feste Sprache nicht beachtet, eine deutsche Zeile mit „läuft“ und „nicht“ (z. B. „… läuft
    /// nicht“). Die Antwort „scheduler is running“ bzw. „… läuft“ und jede andere Ausgabe ergeben false.
    /// </summary>
    /// <remarks>
    /// Der Exitcode wird nicht ausgewertet: Die Hilfe zu <c>lpstat</c> legt ihn für <c>-r</c> nicht fest, und ein
    /// Exitcode ungleich 0 kann auch einen anderen Fehler bedeuten.
    /// </remarks>
    public static bool IsSchedulerNotRunning(string output) =>
        Lines(output).Any(line => line.Contains("not running", StringComparison.OrdinalIgnoreCase)
            || (line.Contains("läuft", StringComparison.OrdinalIgnoreCase)
                && line.Contains("nicht", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Text in einer Zeile (Zeilenumbrüche zu Leerzeichen), gekürzt; null wenn leer.</summary>
    public static string? OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var joined = string.Join(" ", Lines(text));
        return joined.Length <= MaxDetailsLength ? joined : string.Concat(joined.AsSpan(0, MaxDetailsLength - 1), "…");
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
