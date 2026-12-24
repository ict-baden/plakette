// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Devices;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages.Raster;
using Plakette.Core.Resources;

namespace Plakette.Platform.Linux;

/// <summary>
/// B17: Rasterdruck über CUPS (das Etikett als PDF mit genauer Seitengröße an <c>lp</c>, CUPS wandelt es für den Treiber
/// um) und die Treiberfunktionen ohne eigenen Dialog: Treiberangaben (<c>lpoptions -p</c>) und Treiberoptionen
/// (<c>lpoptions -p … -l</c>), die als „name=wert“ im Etikett gespeichert und beim Druck mitgegeben werden.
/// </summary>
public sealed partial class CupsPrinters : IRasterPrinterProvider, IPrinterDriverSettings
{
    private string? _lpoptionsPath;
    private volatile bool _lpoptionsSearched;

    /// <summary>Der Befehl <c>lpoptions</c>, null wenn er fehlt (einmal gesucht).</summary>
    private string? LpOptions
    {
        get
        {
            if (!_lpoptionsSearched)
            {
                _lpoptionsPath = _runner.FindExecutable("lpoptions");
                _lpoptionsSearched = true;
            }
            return _lpoptionsPath;
        }
    }

    /// <inheritdoc/>
    public string DriverDataFormat => DriverDataFormats.CupsOptions;

    /// <inheritdoc/>
    public bool HasDialog => false;

    /// <inheritdoc/>
    public byte[]? ShowDialog(string queueName, byte[]? current, nint owner) => null;

    /// <inheritdoc/>
    public bool ShowPrinterProperties(string queueName, nint owner) => false;

    /// <inheritdoc/>
    public PrinterDriverInfo? DriverInfo(string queueName)
    {
        if (!IsSupported || LpOptions is not { } command || !CupsOutput.IsValidQueueName(queueName)) return null;
        try
        {
            var result = Run(command, ["-p", queueName]);
            if (result.TimedOut || result.ExitCode != 0) return null;
            var values = CupsOutput.ParseOptionValues(result.StandardOutput);
            values.TryGetValue("printer-make-and-model", out var model);
            values.TryGetValue("device-uri", out var uri);
            return new PrinterDriverInfo(queueName, model, null, uri, model);
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<DriverOption> Options(string queueName)
    {
        if (!IsSupported || LpOptions is not { } command || !CupsOutput.IsValidQueueName(queueName)) return [];
        try
        {
            var result = Run(command, ["-p", queueName, "-l"]);
            return result.TimedOut || result.ExitCode != 0 ? [] : CupsOutput.ParseOptionList(result.StandardOutput);
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            return [];
        }
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">CUPS fehlt (Grund in der Meldung).</exception>
    /// <exception cref="IOException">Ungültiger Name, <c>lp</c> nicht startbar, Zeitüberschreitung oder Auftrag abgelehnt.</exception>
    public async Task PrintRasterAsync(string queueName, RasterDocument document, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        ct.ThrowIfCancellationRequested();
        if (!IsSupported) throw new NotSupportedException(UnsupportedReason);
        if (string.IsNullOrWhiteSpace(queueName)) throw new IOException(PrinterStrings.Transport_Queue_Missing);
        if (!CupsOutput.IsValidQueueName(queueName)) throw new IOException(Format(PrinterStrings.Cups_InvalidQueueName, queueName));
        var pdf = await Task.Run(() => RasterPdf.Write(document), ct).ConfigureAwait(false);
        var arguments = CupsOutput.RasterArguments(queueName, document.JobName, document, CupsOutput.StoredOptions(document));
        CommandResult result;
        try
        {
            result = await _runner.RunAsync(_commands.Value.Lp!, arguments, pdf, SendTimeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            throw new SendCanceledException(ex, ct);
        }
        catch (Exception ex) when (IsStartProblem(ex))
        {
            throw new IOException(Format(PrinterStrings.Cups_StartFailed, "lp", ex.Message), ex);
        }
        if (result.TimedOut) throw new TransportException(Format(PrinterStrings.Cups_Timeout, "lp", Seconds(SendTimeout)), SendState.Unclear);
        if (result.ExitCode != 0) throw new IOException(Format(PrinterStrings.Cups_SendFailed, queueName, Details(result), result.ExitCode));
    }
}

/// <summary>B17: Argumente für den Rasterdruck und Auswertung von <c>lpoptions</c>.</summary>
public static partial class CupsOutput
{
    /// <summary>
    /// Argumente für <c>lp</c> mit einem PDF auf stdin: <c>-d {queue} [-t {title}] -o media=… -o sides=… -o
    /// print-scaling=none</c>, dazu die gespeicherten Treiberoptionen (nur gültige Namen und Werte).
    /// </summary>
    public static string[] RasterArguments(string queueName, string? jobName, RasterDocument document, IReadOnlyList<KeyValuePair<string, string>> stored)
    {
        ArgumentNullException.ThrowIfNull(document);
        var args = new List<string> { "-d", queueName };
        var title = new string((jobName ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        if (title.Length > 0) args.AddRange(["-t", title]);
        string media = document.PaperName ?? string.Create(CultureInfo.InvariantCulture, $"Custom.{document.PageWidthMm:0.##}x{document.PageHeightMm:0.##}mm");
        if (document.Borderless) media += ".Borderless";
        args.AddRange(["-o", "media=" + media]);
        args.AddRange(["-o", document.Duplex ? "sides=two-sided-long-edge" : "sides=one-sided"]);
        args.AddRange(["-o", "print-scaling=none"]);
        if (!string.IsNullOrWhiteSpace(document.MediaType) && IsOptionValue(document.MediaType.Trim())) args.AddRange(["-o", "MediaType=" + document.MediaType.Trim()]);
        foreach (var (key, value) in stored)
            if (IsOptionName(key) && IsOptionValue(value)) args.AddRange(["-o", key + "=" + value]);
        return args.ToArray();
    }

    /// <summary>Die im Etikett gespeicherten CUPS-Optionen (Base64 aus „name=wert“-Zeilen); leer, wenn es andere oder keine sind.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> StoredOptions(RasterDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.DriverDataFormat != DriverDataFormats.CupsOptions || string.IsNullOrEmpty(document.DriverData)) return [];
        try
        {
            return ParseStored(Encoding.UTF8.GetString(Convert.FromBase64String(document.DriverData)));
        }
        catch (FormatException)
        {
            return [];
        }
    }

    /// <summary>„name=wert“ je Zeile (leere Zeilen und Zeilen ohne „=“ zählen nicht).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseStored(string text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2 && IsOptionName(parts[0]) && IsOptionValue(parts[1]))
            .Select(parts => new KeyValuePair<string, string>(parts[0], parts[1]))
            .ToList();

    /// <summary>Optionen als „name=wert“-Zeilen für das Etikett (UTF-8, Base64).</summary>
    public static string StoreOptions(IEnumerable<KeyValuePair<string, string>> options) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", options.Where(o => IsOptionName(o.Key) && IsOptionValue(o.Value)).Select(o => o.Key + "=" + o.Value))));

    /// <summary>
    /// Die Ausgabe von <c>lpoptions -p {queue} -l</c>: je Zeile „Name/Anzeigename: wert1 *wert2 wert3“ (der aktuelle Wert
    /// mit Stern).
    /// </summary>
    public static IReadOnlyList<DriverOption> ParseOptionList(string output)
    {
        var result = new List<DriverOption>();
        foreach (var line in (output ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var head = line[..colon].Trim();
            int slash = head.IndexOf('/', StringComparison.Ordinal);
            string key = slash < 0 ? head : head[..slash], label = slash < 0 ? head : head[(slash + 1)..];
            if (!IsOptionName(key)) continue;
            var choices = new List<DriverChoice>();
            string current = "";
            foreach (var token in line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var value = token.StartsWith('*') ? token[1..] : token;
                if (!IsOptionValue(value)) continue;
                if (token.StartsWith('*')) current = value;
                choices.Add(new DriverChoice(value, value));
            }
            if (choices.Count > 0) result.Add(new DriverOption(key, label.Trim(), choices, current.Length > 0 ? current : choices[0].Value));
        }
        return result;
    }

    /// <summary>Werte aus <c>lpoptions -p {queue}</c>: „name=wert name='wert mit Leerzeichen'“.</summary>
    public static IReadOnlyDictionary<string, string> ParseOptionValues(string output)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = output ?? "";
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            int keyStart = i;
            while (i < text.Length && text[i] != '=' && !char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] != '=') { while (i < text.Length && !char.IsWhiteSpace(text[i])) i++; continue; }
            string key = text[keyStart..i];
            i++;
            var value = new StringBuilder();
            if (i < text.Length && text[i] is '\'' or '"')
            {
                char quote = text[i++];
                while (i < text.Length && text[i] != quote) value.Append(text[i++]);
                i++;
            }
            else
            {
                while (i < text.Length && !char.IsWhiteSpace(text[i])) value.Append(text[i++]);
            }
            if (key.Length > 0) result[key] = value.ToString();
        }
        return result;
    }

    /// <summary>Gültiger Name einer Option: Buchstaben, Ziffern, „-“, „_“, „.“ (kein „=“, kein Leerraum).</summary>
    public static bool IsOptionName(string name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 64 && name[0] != '-' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>Gültiger Wert einer Option: nicht leer, ohne Leer- und Steuerzeichen, ohne Anführungszeichen.</summary>
    public static bool IsOptionValue(string value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 128 && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\'' or '"' or '\\');
}
