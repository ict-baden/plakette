// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Resources;

namespace Plakette.Platform.Linux;

/// <summary>
/// USB-Drucker ohne Warteschlange (macOS, Linux): CUPS sieht das Gerät (<c>lpinfo --include-schemes usb -v</c>), es gibt
/// aber keine Warteschlange dafür (<c>lpstat -v</c>). Plakette legt sie auf Wunsch mit <c>lpadmin</c> an (CUPS-Handbuch
/// „lpadmin(8)“): unter Linux als Raw-Warteschlange (<c>-m raw</c>), sonst – und unter macOS immer, weil macOS keine
/// Raw-Warteschlangen mehr anlegt („Raw queues are no longer supported on macOS“) – mit dem bei CUPS mitgelieferten
/// Treiber <c>drv:///sample.drv/zebra.ppd</c>. Gedruckt wird ohnehin mit <c>lp -o raw</c> am Treiber vorbei.
/// </summary>
/// <remarks>
/// CUPS erklärt PPD-Treiber für veraltet (Warnung „Printer drivers are deprecated …“); der Weg hat also ein Ablaufdatum
/// (<c>docs/limitations.md</c>). Unter macOS darf ein Administrator <c>lpadmin</c> ohne Passwort aufrufen; lehnt CUPS
/// ab („Forbidden“), fragt Plakette über <c>osascript … with administrator privileges</c> das System nach dem Passwort –
/// Plakette sieht es nie.
/// </remarks>
public sealed partial class CupsPrinters : IUsbQueueSetup
{
    /// <summary>Der Treiber für Warteschlangen, wenn es keine Raw-Warteschlangen gibt (bei CUPS mitgeliefert).</summary>
    public const string FallbackModel = "drv:///sample.drv/zebra.ppd";

    /// <summary>
    /// Höchstdauer für <c>lpinfo</c>. Kurz, weil die Liste nur ein Angebot ist: Unter Linux darf sie je nach System nur ein
    /// Administrator abfragen, dann bleibt sie ohne Meldung leer.
    /// </summary>
    public static TimeSpan DeviceTimeout { get; } = TimeSpan.FromSeconds(5);

    /// <summary>Höchstdauer für <c>lpadmin</c>.</summary>
    public static TimeSpan SetupTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Höchstdauer für die Passwortabfrage des Systems (der Benutzer tippt).</summary>
    public static TimeSpan AdministratorTimeout { get; } = TimeSpan.FromMinutes(5);

    /// <summary>Legt <c>lpadmin</c> Raw-Warteschlangen an (Linux: ja, macOS: nein)?</summary>
    public bool RawQueues { get; init; } = true;

    /// <summary>Bei „Forbidden“ das System nach dem Passwort eines Administrators fragen (macOS: <c>osascript</c>)?</summary>
    public bool AskForAdministrator { get; init; }

    /// <inheritdoc/>
    public bool CanCreateQueues => IsSupported && _runner.FindExecutable("lpinfo") is not null && _runner.FindExecutable("lpadmin") is not null;

    /// <inheritdoc/>
    public IReadOnlyList<UsbQueueDevice> ListUsbDevicesWithoutQueue()
    {
        if (!IsSupported || _runner.FindExecutable("lpinfo") is not { } lpinfo) return [];
        try
        {
            var devices = Run(lpinfo, ["--include-schemes", "usb", "-v"], DeviceTimeout);
            if (devices.TimedOut || devices.ExitCode != 0) return [];
            var found = CupsOutput.ParseUsbDevices(devices.StandardOutput);
            if (found.Count == 0) return [];
            var queues = Run(_commands.Value.Lpstat!, ["-v"], DeviceTimeout);
            // Ohne Antwort ist nicht bekannt, welche Geräte schon eine Warteschlange haben: lieber nichts anbieten als eine zweite
            if (queues.TimedOut) return [];
            var used = CupsOutput.ParseQueueDevices(queues.StandardOutput).Values;
            return found.Where(d => !used.Any(uri => UsbQueueDevice.SameDevice(uri, d.Uri))).ToList();
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            System.Diagnostics.Trace.TraceWarning($"Plakette: USB-Geräte nicht lesbar: {ex.Message}");
            return [];
        }
    }

    /// <inheritdoc/>
    public async Task<string> CreateQueueAsync(UsbQueueDevice device, string? queueName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(device);
        ct.ThrowIfCancellationRequested();
        if (!CanCreateQueues || _runner.FindExecutable("lpadmin") is not { } lpadmin)
            throw new IOException(Format(PrinterStrings.Cups_QueueSetupUnavailable, _systemName));
        if (!device.Uri.StartsWith("usb://", StringComparison.OrdinalIgnoreCase) || !UsbQueueDevice.IsSafeUri(device.Uri))
            throw new IOException(Format(PrinterStrings.Cups_DeviceAddressRefused, device.Description));

        var existing = await Task.Run(List, ct).ConfigureAwait(false);
        var name = CupsOutput.FreeQueueName(queueName ?? device.SuggestQueueName(), existing.Select(q => q.Name));
        var description = CupsOutput.SafeDescription(device.Description);
        var models = RawQueues ? new[] { "raw", FallbackModel } : [FallbackModel];
        string details = PrinterStrings.Cups_NoDetails;
        bool forbidden = false;
        foreach (var model in models)
        {
            var result = await RunSetupAsync(lpadmin, CupsOutput.QueueArguments(name, device.Uri, model, description), SetupTimeout, ct).ConfigureAwait(false);
            if (!result.TimedOut && result.ExitCode == 0) return name;
            details = result.TimedOut ? Format(PrinterStrings.Cups_Timeout, "lpadmin", Seconds(SetupTimeout)) : Details(result);
            forbidden |= CupsOutput.IsForbidden(result.StandardError + "\n" + result.StandardOutput);
            // Ohne Rechte hilft der zweite Treiber nicht
            if (forbidden) break;
        }

        if (forbidden && AskForAdministrator && _runner.FindExecutable("osascript") is { } osascript)
        {
            var command = CupsOutput.ShellCommand(lpadmin, CupsOutput.QueueArguments(name, device.Uri, models[^1], description));
            var result = await RunSetupAsync(osascript, ["-e", CupsOutput.AdministratorScript(command)], AdministratorTimeout, ct).ConfigureAwait(false);
            if (!result.TimedOut && result.ExitCode == 0) return name;
            if (CupsOutput.IsUserCanceled(result.StandardError)) throw new OperationCanceledException(PrinterStrings.Cups_QueueSetupCanceled);
            details = result.TimedOut ? Format(PrinterStrings.Cups_Timeout, "osascript", Seconds(AdministratorTimeout)) : Details(result);
        }
        // Fehlten die Rechte, ist nur der erste Treiber versucht; im Terminal geht er mit sudo
        var manual = CupsOutput.ShellCommand(forbidden ? "sudo lpadmin" : "lpadmin",
            CupsOutput.QueueArguments(name, device.Uri, forbidden ? models[0] : models[^1], description));
        throw new IOException(Format(PrinterStrings.Cups_QueueCreateFailed, device.Description, details, manual));
    }

    private async Task<CommandResult> RunSetupAsync(string command, string[] arguments, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await _runner.RunAsync(command, arguments, null, timeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            if (ex.CancellationToken == ct) throw;
            throw new OperationCanceledException(ex.Message, ex, ct);
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            throw new IOException(Format(PrinterStrings.Cups_StartFailed, Path.GetFileName(command), ex.Message), ex);
        }
    }
}

/// <summary>Reine Logik für USB-Geräte ohne Warteschlange: Ausgaben von <c>lpinfo</c>/<c>lpstat -v</c>, Argumente für <c>lpadmin</c>.</summary>
public static partial class CupsOutput
{
    /// <summary>
    /// USB-Drucker aus <c>lpinfo -v</c>: je Zeile „Klasse Adresse“ (z. B. „direct usb://MFLABEL/DT426B?serial=…“). Nur
    /// Adressen mit <c>usb://</c>, ohne Doppelte.
    /// </summary>
    public static IReadOnlyList<UsbQueueDevice> ParseUsbDevices(string output)
    {
        var result = new List<UsbQueueDevice>();
        foreach (var line in Lines(output ?? ""))
        {
            var uri = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(t => t.StartsWith("usb://", StringComparison.OrdinalIgnoreCase));
            if (UsbQueueDevice.FromUri(uri) is { } device && !result.Any(d => UsbQueueDevice.SameDevice(d.Uri, device.Uri))) result.Add(device);
        }
        return result;
    }

    /// <summary>
    /// Geräteadressen der Warteschlangen aus <c>lpstat -v</c>: „device for NAME: ADRESSE“ (Sprache „C“; in anderen
    /// Sprachen steht der Name ebenfalls vor dem ersten „: “ als letztes Wort, die Adresse danach).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseQueueDevices(string output)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Lines(output ?? ""))
        {
            int colon = line.IndexOf(": ", StringComparison.Ordinal);
            if (colon <= 0) continue;
            var name = line[..colon].Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            var uri = line[(colon + 2)..].Trim();
            if (name is not null && uri.Contains("://", StringComparison.Ordinal)) result[name] = uri;
        }
        return result;
    }

    /// <summary>
    /// Argumente für <c>lpadmin</c>: <c>-p NAME -E -v ADRESSE -m TREIBER -D BESCHREIBUNG -o printer-is-shared=false</c>
    /// (anlegen, freigeben und Aufträge annehmen; nicht im Netz teilen).
    /// </summary>
    public static string[] QueueArguments(string name, string uri, string model, string description) =>
        ["-p", name, "-E", "-v", uri, "-m", model, "-D", description, "-o", "printer-is-shared=false"];

    /// <summary>
    /// Ein freier Name für eine neue Warteschlange: nur Buchstaben, Ziffern, „_“ und „-“ (sonst „_“), höchstens 100
    /// Zeichen; ist er vergeben, mit „_2“, „_3“ …
    /// </summary>
    public static string FreeQueueName(string wanted, IEnumerable<string> existing)
    {
        var clean = new string([.. (wanted ?? "").Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')]).Trim('_', '-');
        if (clean.Length == 0) clean = "USB_Label_Printer";
        if (clean.Length > 100) clean = clean[..100];
        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(clean)) return clean;
        for (int i = 2; ; i++)
            if (!taken.Contains(clean + "_" + i.ToString(CultureInfo.InvariantCulture))) return clean + "_" + i.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Beschreibung der Warteschlange: nur Buchstaben, Ziffern, Leerzeichen, „-“, „_“, „.“, höchstens 80 Zeichen.</summary>
    public static string SafeDescription(string? text)
    {
        var clean = new string([.. (text ?? "").Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : ' ')]).Trim();
        if (clean.Length > 80) clean = clean[..80].TrimEnd();
        return clean.Length == 0 ? "USB" : clean;
    }

    /// <summary>Lehnt CUPS wegen fehlender Rechte ab („Forbidden“, „not authorized“, „Unauthorized“)?</summary>
    public static bool IsForbidden(string output) =>
        output.Contains("forbidden", StringComparison.OrdinalIgnoreCase)
        || output.Contains("not authorized", StringComparison.OrdinalIgnoreCase)
        || output.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
        || output.Contains("not permitted", StringComparison.OrdinalIgnoreCase);

    /// <summary>Hat der Benutzer die Passwortabfrage von <c>osascript</c> abgebrochen (Fehler -128)?</summary>
    public static bool IsUserCanceled(string output) =>
        output.Contains("-128", StringComparison.Ordinal) || output.Contains("canceled", StringComparison.OrdinalIgnoreCase)
        || output.Contains("cancelled", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Eine Befehlszeile mit jedem Argument in einfachen Anführungszeichen (für die Meldung und für <c>do shell script</c>).
    /// Argumente mit einfachen oder doppelten Anführungszeichen bzw. Backslash werden abgelehnt.
    /// </summary>
    /// <exception cref="ArgumentException">Ein Argument enthält ein Zeichen, das sich so nicht sicher setzen lässt.</exception>
    public static string ShellCommand(string command, IEnumerable<string> arguments)
    {
        var parts = new List<string> { command };
        foreach (var argument in arguments)
        {
            if (argument.Any(c => c is '\'' or '"' or '\\' || char.IsControl(c))) throw new ArgumentException(argument, nameof(arguments));
            parts.Add(argument.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '=' or '.' or '/' or ':') ? argument : "'" + argument + "'");
        }
        return string.Join(" ", parts);
    }

    /// <summary>AppleScript, das <paramref name="shellCommand"/> mit Administratorrechten ausführt (das System fragt nach dem Passwort).</summary>
    /// <exception cref="ArgumentException">Der Befehl enthält doppelte Anführungszeichen oder Backslash.</exception>
    public static string AdministratorScript(string shellCommand)
    {
        if (shellCommand.Any(c => c is '"' or '\\' || char.IsControl(c))) throw new ArgumentException(shellCommand, nameof(shellCommand));
        return "do shell script \"" + shellCommand + "\" with administrator privileges";
    }
}
