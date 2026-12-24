// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Export;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Cli;

/// <summary>
/// Die Angaben, die nur <c>exportieren</c>/<c>export</c> kennt (B13): Format, Auflösung, Etikett der Datei und die
/// Einstellungen der Exporter (<see cref="ExportKeys"/>), deutsch und englisch. Doppelte Angaben sind ein Fehler.
/// </summary>
internal sealed class ExportArguments
{
    /// <summary>Optionen mit Wert → Schlüssel der Einstellungen (oder eigene Kennung mit „:“ davor).</summary>
    private static readonly (string Name, string Key)[] ValueOptions =
    [
        ("--format", ":format"),
        ("--dpi", ":dpi"),
        ("--etikett", ":label"), ("--label", ":label"),
        ("--einstellung", ":setting"), ("--setting", ":setting"),
        ("--modus", ExportKeys.Mode), ("--mode", ExportKeys.Mode),
        ("--farbe", ExportKeys.Foreground), ("--color", ExportKeys.Foreground), ("--colour", ExportKeys.Foreground),
        ("--hintergrund", ExportKeys.Background), ("--background", ExportKeys.Background),
        ("--bogen", ExportKeys.Sheet), ("--sheet", ExportKeys.Sheet),
        ("--ausrichtung", ExportKeys.Orientation), ("--orientation", ExportKeys.Orientation),
        ("--spalten", ExportKeys.Columns), ("--columns", ExportKeys.Columns),
        ("--zeilen", ExportKeys.Rows), ("--rows", ExportKeys.Rows),
        ("--rand-links", ExportKeys.MarginLeft), ("--margin-left", ExportKeys.MarginLeft),
        ("--rand-oben", ExportKeys.MarginTop), ("--margin-top", ExportKeys.MarginTop),
        ("--abstand-x", ExportKeys.GapX), ("--gap-x", ExportKeys.GapX),
        ("--abstand-y", ExportKeys.GapY), ("--gap-y", ExportKeys.GapY),
        ("--titel", ExportKeys.Title), ("--title", ExportKeys.Title),
        ("--proof-datum", ExportKeys.ProofDate), ("--proof-date", ExportKeys.ProofDate),
    ];

    /// <summary>Schalter ohne Wert → Schlüssel (Wert „true“).</summary>
    private static readonly (string Name, string Key)[] Flags =
    [
        ("--umriss", ExportKeys.Outline), ("--outline", ExportKeys.Outline),
        ("--proof", ExportKeys.Proof),
        ("--pdfa", ExportKeys.PdfA),
    ];

    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _settings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Kennung bzw. Endung des Formats; null = aus der Endung der Ausgabe.</summary>
    public string? Format { get; private set; }

    /// <summary>Auflösung; null = die des Etiketts.</summary>
    public int? Dpi { get; private set; }

    /// <summary>Etikett der Datei (0-basiert).</summary>
    public int LabelIndex { get; private set; }

    /// <summary>Die Einstellungen für den Exporter.</summary>
    public IReadOnlyDictionary<string, string> Settings => _settings;

    /// <summary>Nimmt die Option einen Wert?</summary>
    public static bool TakesValue(string name) => ValueOptions.Any(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ist die Option ein Schalter ohne Wert?</summary>
    public static bool IsFlag(string name) => Flags.Any(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Setzt einen Schalter.</summary>
    public void SetFlag(string name, string usage)
    {
        var key = Flags.First(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Key;
        if (!_seen.Add(key)) throw new UsageException(Text(CliStrings.Cli_DuplicateOption, name), usage);
        _settings[key] = "true";
    }

    /// <summary>Setzt eine Option mit Wert (geprüft).</summary>
    public void Set(string name, string value, string usage)
    {
        var key = ValueOptions.First(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Key;
        if (key != ":setting" && !_seen.Add(key)) throw new UsageException(Text(CliStrings.Cli_DuplicateOption, name), usage);
        string trimmed = value.Trim();
        switch (key)
        {
            case ":format":
                Format = trimmed.TrimStart('.').ToLowerInvariant();
                break;
            case ":dpi":
                if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out int dpi) || !Units.SupportedDpi.Contains(dpi))
                    throw new UsageException(Text(ExportStrings.Export_Cli_DpiInvalid, name, value, string.Join(", ", Units.SupportedDpi)), usage);
                Dpi = dpi;
                break;
            case ":label":
                if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out int label) || label < 1)
                    throw new UsageException(Text(ExportStrings.Export_Cli_LabelInvalid, name, value), usage);
                LabelIndex = label - 1;
                break;
            case ":setting":
            {
                int eq = value.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0 || value[..eq].Trim().Length == 0) throw new UsageException(Text(CliStrings.Cli_AssignmentNeedsEquals, name, value), usage);
                string setting = value[..eq].Trim();
                if (!_seen.Add(setting)) throw new UsageException(Text(CliStrings.Cli_AssignmentDuplicate, name, setting), usage);
                _settings[setting] = value[(eq + 1)..];
                break;
            }
            default:
                _settings[key] = trimmed;
                break;
        }
    }

    private static string Text(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}

/// <summary>
/// <c>exportieren</c>/<c>export</c> (B13, E6): das Etikett mit denselben Daten wie <c>umwandeln</c> (Menge, Kopien,
/// <c>--var</c>, <c>--start</c>, <c>--werte</c>, Datensätze) als PDF, PNG oder SVG – oder mit jedem Exporter eines
/// installierten Moduls. PDF bekommt alle Etiketten als Seiten bzw. auf einem Bogen; PNG und SVG je Etikett eine Datei.
/// Ein Etikett, das ein Importmodul öffnen kann (z. B. ZPL mit dem ZPL-Import), wird genauso exportiert.
/// </summary>
internal static class ExportCommand
{
    /// <summary>Exportiert den geprüften Auftrag; Exitcode 0 oder 3.</summary>
    /// <param name="options">Die Angaben der Befehlszeile.</param>
    /// <param name="document">Das Etikett bzw. bei <c>--etikett alle</c> die Datei.</param>
    /// <param name="jobs">Daten und Menge je Etikett von <paramref name="document"/>, in seiner Reihenfolge.</param>
    /// <param name="context">Umgebung.</param>
    public static int Run(LabelCommandOptions options, LabelDocument document, IReadOnlyList<(LabelDataEngine Engine, int Quantity)> jobs, CliContext context)
    {
        var ct = context.CancellationToken;
        var arguments = options.Export!;
        // Zusammenführung B13/B14: die Module der Umgebung (Tests ohne globalen Zustand)
        var catalog = context.Modules();
        string? wanted = arguments.Format ?? (options.OutputPath is { } path ? Path.GetExtension(path) : null);
        if (wanted is null || wanted.Length == 0)
        {
            WriteError(context, ExportStrings.Export_Cli_FormatMissing);
            return CommandLine.ExitError;
        }
        var exporter = arguments.Format is { } format
            ? LabelExport.Find(catalog, format) ?? LabelExport.Find(catalog, "." + format)
            : LabelExport.Find(catalog, options.OutputPath!);
        if (exporter is null)
        {
            WriteError(context, string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Cli_FormatUnknown, wanted,
                string.Join(CliStrings.Cli_ListSeparator, LabelExport.Available(catalog).Select(e => e.Id))));
            return CommandLine.ExitError;
        }

        int copies = options.Copies;
        long total = jobs.Sum(j => (long)j.Quantity * copies);
        if (total > LabelExport.MaxLabels)
        {
            WriteError(context, string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_TooManyLabels, total, LabelExport.MaxLabels));
            return CommandLine.ExitError;
        }
        var labels = new List<ExportLabel>((int)total);
        for (int label = 0; label < jobs.Count; label++)
        {
            var (engine, quantity) = jobs[label];
            ResolvedLabel? same = engine.DependsOnIndex ? null : engine.Resolve(0);
            for (int i = 0; i < quantity; i++)
            {
                ct.ThrowIfCancellationRequested();
                var data = same ?? engine.Resolve(i);
                for (int c = 0; c < copies; c++) labels.Add(new ExportLabel(label, data));
            }
        }
        var exportOptions = new ExportOptions { Dpi = arguments.Dpi, Settings = arguments.Settings, Labels = labels };

        try
        {
            if (options.OutputPath is null)
            {
                // „-“: nur eine Datei nach stdout, keine Erfolgsmeldung
                if (exporter is not IMultiLabelExporter && labels.Count > 1)
                {
                    WriteError(context, string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Cli_StdoutOneFile, exporter.DisplayName, labels.Count));
                    return CommandLine.ExitError;
                }
                using var buffer = new MemoryStream();
                var result = Task.Run(() => exporter.Export(document, buffer, exportOptions, ct), ct).GetAwaiter().GetResult();
                WriteWarnings(context, result.Warnings);
                var stdout = context.OpenStandardOutput();
                buffer.Position = 0;
                buffer.CopyTo(stdout);
                stdout.Flush();
                return CommandLine.ExitOk;
            }
            var files = Task.Run(() => LabelExport.WriteFiles(exporter, document, options.OutputPath, exportOptions, ct), ct).GetAwaiter().GetResult();
            WriteWarnings(context, files.Warnings);
            context.Output.WriteLine(files.Paths.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Cli_Done, labels.Count, files.Paths[0], exporter.DisplayName)
                : string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Cli_DoneFiles, labels.Count, files.Paths.Count, Path.GetDirectoryName(files.Paths[0]), exporter.DisplayName));
            return CommandLine.ExitOk;
        }
        catch (LabelExportException ex)
        {
            WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        catch (IOException ex)
        {
            WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        catch (OutOfMemoryException ex)
        {
            Trace.TraceWarning($"Plakette: Export für die Befehlszeile ohne Speicher: {ex.Message}");
            WriteError(context, PrintStrings.Print_Service_OutOfMemory);
            return CommandLine.ExitError;
        }
    }

    /// <summary>
    /// Öffnet eine Datei, die keine <c>.plakette</c> ist, mit einem installierten Importmodul (z. B. ZPL); null = keine
    /// solche Datei (dann liest der Aufrufer sie als Etikett). Der Importbericht geht als Hinweis nach stderr.
    /// </summary>
    /// <exception cref="LabelImportException">Das Modul kann die Datei nicht lesen (übersetzte Meldung).</exception>
    public static LabelDocument? ImportedLabel(string path, CliContext context)
    {
        var catalog = context.Modules();
        if (Core.Format.LabelFile.IsLabelPath(path) || !LabelImport.HasImporterFor(catalog, path)) return null;
        // Geheime Werte eines Moduls nur aus der geschützten Ablage
        var options = new ImportOptions { SourcePath = path, Secrets = context.Secrets() };
        var result = LabelImport.ImportFile(catalog, path, options, context.CancellationToken);
        int approximated = result.Report.Count(ImportOutcome.Approximated), missing = result.Report.Count(ImportOutcome.Missing);
        if (approximated + missing > 0)
            context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note,
                string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Cli_Imported, Path.GetFileName(path), approximated, missing)));
        Core.Rendering.Images.LabelImages.SetBaseDirectory(result.Document, Path.GetDirectoryName(Path.GetFullPath(path)));
        return result.Document;
    }

    /// <summary>
    /// <c>--werte</c>: Werte aus einer Datei (<c>.values</c>, <c>.defaults</c>, <c>.plakette-values</c>) den Eingaben und
    /// abgefragten Zählern zuordnen; <c>--var</c>/<c>--start</c> gehen vor. Namen ohne passende Variable sind ein Hinweis.
    /// </summary>
    public static void ApplyValues(LabelDocument document, string path, Dictionary<string, string> prompts, Dictionary<string, long> starts,
        IReadOnlyList<KeyValuePair<string, string>> explicitVars, IReadOnlyList<KeyValuePair<string, long>> explicitStarts, CliContext context, List<string> problems)
    {
        PrintValueSet set;
        try
        {
            set = PrintValues.Load(path);
        }
        catch (PrintValueException ex)
        {
            problems.Add(ex.Message);
            return;
        }
        var match = PrintValues.Match(document, set);
        foreach (var (name, value) in match.Prompts)
            if (!explicitVars.Any(v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase))) prompts[name] = value;
        foreach (var (name, value) in match.Starts)
            if (!explicitStarts.Any(v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase))) starts[name] = value;
        foreach (var (name, value) in match.Invalid)
            problems.Add(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_StartNotNumber, name, value));
        if (match.Unused.Count > 0)
            context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note,
                string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Values_Unused, string.Join(CliStrings.Cli_ListSeparator, match.Unused))));
    }

    private static void WriteWarnings(CliContext context, IReadOnlyList<string> warnings)
    {
        foreach (var warning in warnings) context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note, warning));
    }

    private static void WriteError(CliContext context, string message)
    {
        var lines = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, lines[0]));
        foreach (var line in lines.Skip(1))
            if (line.Length > 0) context.Error.WriteLine("  " + line);
    }
}
