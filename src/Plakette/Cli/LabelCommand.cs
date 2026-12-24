// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Rendering;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Zpl;

namespace Plakette.Cli;

/// <summary>Die beiden Befehle, die ein Etikett verarbeiten.</summary>
internal enum LabelCommandKind
{
    /// <summary><c>drucken</c>/<c>print</c>: über den Druckdienst an einen Drucker, ins Netz oder in eine Datei.</summary>
    Print,
    /// <summary><c>umwandeln</c>/<c>convert</c>: das ZPL in eine Datei oder nach stdout.</summary>
    Convert,
    /// <summary>B13: <c>exportieren</c>/<c>export</c>: PDF, PNG, SVG (oder Format eines Moduls) in eine Datei oder nach stdout.</summary>
    Export,
}

/// <summary>Falscher Aufruf: Meldung, dazu die Aufrufzeile des Befehls (falls bekannt) und der Hinweis auf die Hilfe.</summary>
internal sealed class UsageException(string message, string? usage = null) : Exception(message)
{
    /// <summary>„Aufruf: Plakette.exe drucken …“ oder null.</summary>
    public string? Usage { get; } = usage;
}

/// <summary>
/// Die Angaben zu <c>drucken</c> bzw. <c>umwandeln</c>, streng geprüft: unbekannte und doppelte Optionen, fehlende
/// Werte, Menge und Kopien außerhalb ihres Bereichs, <c>--var</c>/<c>--start</c> ohne „=“, mehr als ein Ziel und
/// überzählige Argumente sind Fehler (<see cref="UsageException"/>).
/// </summary>
internal sealed partial class LabelCommandOptions
{
    private enum Option { Printer, Network, File, Quantity, Copies, Var, Start, Records, Search, Values, Set, Csv, DataSource }

    /// <summary>Optionen deutsch und englisch; die Ziele gibt es nur bei <c>drucken</c>.</summary>
    private static readonly (string Name, Option Option, bool PrintOnly)[] Options =
    [
        ("--drucker", Option.Printer, true), ("--printer", Option.Printer, true),
        ("--netzwerk", Option.Network, true), ("--network", Option.Network, true),
        ("--datei", Option.File, true), ("--file", Option.File, true),
        ("--menge", Option.Quantity, false), ("--quantity", Option.Quantity, false),
        ("--kopien", Option.Copies, false), ("--copies", Option.Copies, false),
        ("--var", Option.Var, false),
        ("--start", Option.Start, false),
        // B9: Datensätze der Datenbanken
        ("--datensaetze", Option.Records, false), ("--datensätze", Option.Records, false), ("--records", Option.Records, false),
        ("--suche", Option.Search, false), ("--search", Option.Search, false),
        // Gespeicherte Datenquelle (Seite Datenquellen) für eine Datenbank des Etiketts, nur für diesen Lauf
        ("--datenquelle", Option.DataSource, false), ("--data-source", Option.DataSource, false),
        // B13: Druckwerte aus einer Datei (.values, .defaults, .plakette-values)
        ("--werte", Option.Values, false), ("--values", Option.Values, false),
        // B14: Inhalte nur für diesen Lauf (IC-601), CSV-Datei (IC-496), Kurznamen --ip und --anzahl (IC-573)
        ("--setzen", Option.Set, false), ("--set", Option.Set, false),
        ("--csv", Option.Csv, false),
        ("--ip", Option.Network, true),
        ("--anzahl", Option.Quantity, false),
    ];

    /// <summary>Welcher Befehl.</summary>
    public LabelCommandKind Kind { get; private init; }

    /// <summary>Nur die Hilfe zeigen; die übrigen Angaben sind dann nicht geprüft.</summary>
    public bool Help { get; private init; }

    /// <summary>Die Etikettdatei (voller Pfad).</summary>
    public string LabelPath { get; private init; } = "";

    /// <summary><c>umwandeln</c>: Ausgabedatei (voller Pfad), null = stdout („-“).</summary>
    public string? OutputPath { get; private init; }

    /// <summary><c>drucken --drucker</c>: Name oder Kennung eines eingerichteten Druckers.</summary>
    public string? PrinterName { get; private init; }

    /// <summary><c>drucken --netzwerk</c>: geprüfte Adresse „host“ oder „host:port“.</summary>
    public string? NetworkAddress { get; private init; }

    /// <summary><c>drucken --datei</c>: Zieldatei (voller Pfad).</summary>
    public string? FilePath { get; private init; }

    /// <summary>Menge (1 … <see cref="ZplWriter.MaxQuantity"/>).</summary>
    public int Quantity { get; private init; } = 1;

    /// <summary>Kopien je Etikett (1 … <see cref="ZplWriter.MaxCopies"/>).</summary>
    public int Copies { get; private init; } = 1;

    /// <summary><c>--var</c>: Name → Wert in der Reihenfolge der Angabe, Namen ohne Groß-/Kleinschreibung eindeutig.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Variables { get; private init; } = [];

    /// <summary><c>--start</c>: Zähler → Startwert, Namen ohne Groß-/Kleinschreibung eindeutig.</summary>
    public IReadOnlyList<KeyValuePair<string, long>> Starts { get; private init; } = [];

    /// <summary>
    /// SEC-029: <c>--netz-erlauben</c>/<c>--allow-remote</c> – Dateien auf anderen Rechnern und Datenbankserver, die nicht
    /// dieser Rechner sind, ohne Rückfrage öffnen. Ohne die Option gelten sie wie im Designer ohne Bestätigung als gesperrt.
    /// </summary>
    public bool AllowRemote { get; private init; }

    /// <summary>SEC-005: <c>--sql-erlauben</c>/<c>--allow-sql</c> – die eigene SQL-Abfrage des Etiketts ausführen (nur lesend).</summary>
    public bool AllowSql { get; private init; }


    /// <summary>Wurde <c>--menge</c> angegeben? Sonst bestimmen Datenbanken die Menge (B9).</summary>
    public bool QuantityGiven { get; private init; }

    /// <summary><c>--datensaetze</c>: Datenbank (null = alle Hauptquellen) → gewählte Datensätze (0-basiert).</summary>
    public IReadOnlyList<KeyValuePair<string?, IReadOnlyList<int>>> Records { get; private init; } = [];

    /// <summary><c>--suche</c>: Datenbank (null = alle mit Suchfeld) → Schlüssel.</summary>
    public IReadOnlyList<KeyValuePair<string?, string>> Searches { get; private init; } = [];

    /// <summary><c>--datenquelle</c>: Datenbank des Etiketts (null = die einzige führende) → Name der gespeicherten Datenquelle.</summary>
    public IReadOnlyList<KeyValuePair<string?, string>> DataSources { get; private init; } = [];

    /// <summary>B13: <c>--werte</c>: Datei mit Druckwerten (voller Pfad); null = keine.</summary>
    public string? ValuesPath { get; private init; }

    /// <summary>B13: die Angaben von <c>exportieren</c>; null bei den anderen Befehlen.</summary>
    public ExportArguments? Export { get; private init; }
    /// <summary>B14 <c>--setzen</c>/<c>--set</c>: Objekt oder Konstante → Inhalt nur für diesen Lauf (die Datei bleibt unverändert).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Sets { get; private init; } = [];

    /// <summary>B14 <c>--csv</c>: CSV-Datei, je Zeile ein Etikett (Spalten = Eingaben); null = keine.</summary>
    public string? CsvPath { get; private init; }

    /// <summary>
    /// Spezifikation 0.3 §7 C1 Nr. 8: <c>umwandeln --druckersprache</c>/<c>convert --printer-language</c> – die Sprache der
    /// Ausgabe statt der des Etiketts; null = die des Etiketts.
    /// </summary>
    public PrinterLanguage? LanguageOverride { get; private init; }

    /// <summary>Die Namen der Option <see cref="LanguageOverride"/> (nur <c>umwandeln</c>).</summary>
    internal static readonly string[] LanguageOptionNames = ["--druckersprache", "--printer-language"];

    /// <summary>
    /// 1.5: <c>umwandeln --vorlage</c>/<c>convert --template</c> – eine ZPL-Vorlage mit Feldern (<c>^DF</c> mit <c>^FN</c>, die
    /// Zuordnung als <c>^FX</c>-Kommentare) statt der Druckdaten; Formatname und Speicher wie bei <c>--speichern</c>.
    /// </summary>
    public bool Template { get; private init; }

    /// <summary>Die Namen der Option <see cref="Template"/> (nur <c>umwandeln</c>, ohne Wert).</summary>
    internal static readonly string[] TemplateOptionNames = ["--vorlage", "--template"];

    /// <summary>
    /// Nennen die Argumente ausdrücklich eine Druckersprache (<see cref="LanguageOptionNames"/>, auch mit „=“)? Dann ist
    /// <c>umwandeln</c> nie die Bildausgabe, auch nicht bei einem Ziel <c>.pdf</c>/<c>.png</c>/<c>.svg</c>: Die ausdrücklich
    /// gewählte Sprache gilt (Raster in <c>.pdf</c> = das PDF des Auftrags).
    /// </summary>
    internal static bool NamesLanguage(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        foreach (var arg in args)
        {
            var text = arg.Trim();
            int equals = text.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? text : text[..equals];
            if (LanguageOptionNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Die Aufrufzeile des Befehls in der Sprache der Oberfläche.</summary>
    public static string Usage(LabelCommandKind kind) =>
        Format(kind switch
        {
            LabelCommandKind.Print => CliStrings.Cli_UsagePrint,
            LabelCommandKind.Export => ExportStrings.Export_Cli_Usage,
            _ => CliStrings.Cli_UsageConvert,
        }, CommandLine.CommandName)
        + (kind == LabelCommandKind.Convert ? " " + DeviceStrings.Device_Cli_UsageLanguage + " " + ExportStrings.Export_Cli_UsageTemplate : "")
        + " " + DatabaseStrings.Database_Cli_Usage + " " + DatabaseStrings.Database_Cli_UsageSaved + " " + DatabaseStrings.Database_Cli_UsageTrust;

    /// <summary>Liest die Argumente nach dem Befehlswort.</summary>
    /// <param name="kind">Der Befehl.</param>
    /// <param name="command">Das Befehlswort, wie es eingegeben wurde (für Meldungen).</param>
    /// <param name="args">Die Argumente nach dem Befehlswort.</param>
    /// <exception cref="UsageException">Falscher Aufruf.</exception>
    public static LabelCommandOptions Parse(LabelCommandKind kind, string command, IReadOnlyList<string> args)
    {
        // Ein Hilfewort irgendwo (außer als Wert einer Option) zeigt die Hilfe – vor jeder anderen Prüfung
        if (AsksForHelp(kind, args)) return new LabelCommandOptions { Kind = kind, Help = true };

        var usage = Usage(kind);
        var positional = new List<string>();
        var seen = new HashSet<Option>();
        string? printer = null, network = null, file = null;
        int quantity = 1, copies = 1;
        var variables = new List<KeyValuePair<string, string>>();
        var starts = new List<KeyValuePair<string, long>>();
        var records = new List<KeyValuePair<string?, IReadOnlyList<int>>>();
        var searches = new List<KeyValuePair<string?, string>>();
        var dataSources = new List<KeyValuePair<string?, string>>();
        var job = new JobArguments();
        var seenJob = new HashSet<string>(StringComparer.Ordinal);
        string? values = null;
        var export = kind == LabelCommandKind.Export ? new ExportArguments() : null;
        var sets = new List<KeyValuePair<string, string>>();
        string? csv = null;
        bool allowRemote = false, allowSql = false;
        PrinterLanguage? languageOverride = null;
        bool template = false;

        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            if (arg.Length == 0) continue;
            // „-“ allein ist ein Argument (stdout bei umwandeln), alles andere mit „-“ eine Option
            if (arg.Length == 1 || arg[0] != '-')
            {
                positional.Add(arg);
                continue;
            }

            // --menge 5 oder --menge=5. Der Name kommt aus dem getrimmten Argument, der Wert nach dem ersten „=“ aus dem
            // ungetrimmten – wie bei der getrennten Form („--var“ „Kunde=a b “) bleibt Leerraum im Wert erhalten
            string name = arg;
            string? value = null;
            int eq = arg.IndexOf('=', StringComparison.Ordinal);
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = arg[..eq];
                var raw = args[i];
                value = raw[(raw.IndexOf('=', StringComparison.Ordinal) + 1)..];
            }
            // SEC-029/SEC-005: Vertrauen in die Datei nur ausdrücklich (Schalter ohne Wert)
            if (value is null && name.ToLowerInvariant() is "--netz-erlauben" or "--allow-remote")
            {
                allowRemote = true;
                continue;
            }
            if (value is null && name.ToLowerInvariant() is "--sql-erlauben" or "--allow-sql")
            {
                allowSql = true;
                continue;
            }
            // 1.5: ZPL-Vorlage mit Feldern (nur umwandeln, Schalter ohne Wert)
            if (kind == LabelCommandKind.Convert && value is null && TemplateOptionNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                if (template) throw new UsageException(Format(CliStrings.Cli_DuplicateOption, name), usage);
                template = true;
                continue;
            }
            // Spezifikation 0.3 §7 C1 Nr. 8: Sprache der Ausgabe (nur umwandeln), Kürzel = JSON-Name ohne Groß-/Kleinschreibung
            if (kind == LabelCommandKind.Convert && LanguageOptionNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                if (languageOverride is not null) throw new UsageException(Format(CliStrings.Cli_DuplicateOption, name), usage);
                if (value is null)
                {
                    if (i + 1 >= args.Count || args[i + 1].TrimStart().StartsWith("--", StringComparison.Ordinal))
                        throw new UsageException(Format(CliStrings.Cli_MissingValue, name), usage);
                    value = args[++i];
                }
                languageOverride = ParseLanguage(value, usage);
                continue;
            }
            // B10: Optionen des Auftrags (LabelCommand.Job.cs), Schalter ohne Wert
            if (JobOption(name, kind) is { } jobOption)
            {
                if (!seenJob.Add(jobOption.Key)) throw new UsageException(Format(CliStrings.Cli_DuplicateOption, name), usage);
                if (!jobOption.Flag && value is null)
                {
                    if (i + 1 >= args.Count || args[i + 1].TrimStart().StartsWith("--", StringComparison.Ordinal))
                        throw new UsageException(Format(CliStrings.Cli_MissingValue, name), usage);
                    value = args[++i];
                }
                if (!jobOption.Flag && value!.Trim().Length == 0) throw new UsageException(Format(CliStrings.Cli_MissingValue, name), usage);
                ApplyJobOption(job, jobOption.Key, name, value, usage);
                continue;
            }
            var match = Options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (kind == LabelCommandKind.Print || !o.PrintOnly));
            // B13: Schalter und Optionen nur für exportieren
            if (match.Name is null && export is not null && value is null && ExportArguments.IsFlag(name))
            {
                export.SetFlag(name, usage);
                continue;
            }
            bool exportOption = match.Name is null && export is not null && ExportArguments.TakesValue(name);
            if (match.Name is null && !exportOption) throw new UsageException(Format(CliStrings.Cli_UnknownOption, name, command), usage);
            if (value is null)
            {
                // Eine folgende Option ist kein Wert: „--menge --kopien 2“ meldet den fehlenden Wert statt „--kopien“ zu lesen
                if (i + 1 >= args.Count || args[i + 1].TrimStart().StartsWith("--", StringComparison.Ordinal))
                    throw new UsageException(Format(CliStrings.Cli_MissingValue, name), usage);
                value = args[++i];
            }
            if (value.Trim().Length == 0) throw new UsageException(Format(CliStrings.Cli_MissingValue, name), usage);
            if (exportOption)
            {
                export!.Set(name, value, usage);
                continue;
            }

            bool repeatable = match.Option is Option.Var or Option.Start or Option.Records or Option.Search or Option.Set or Option.DataSource;
            if (!repeatable && !seen.Add(match.Option)) throw new UsageException(Format(CliStrings.Cli_DuplicateOption, name), usage);
            switch (match.Option)
            {
                case Option.Printer: printer = value.Trim(); break;
                case Option.Network: network = value.Trim(); break;
                case Option.File: file = value.Trim(); break;
                case Option.Quantity: quantity = ParseCount(name, value, ZplWriter.MaxQuantity, usage); break;
                case Option.Copies: copies = ParseCount(name, value, ZplWriter.MaxCopies, usage); break;
                case Option.Var:
                {
                    var (key, text) = ParseAssignment(name, value, variables.Select(v => v.Key), usage);
                    variables.Add(new(key, text));
                    break;
                }
                case Option.Start:
                {
                    var (key, text) = ParseAssignment(name, value, starts.Select(s => s.Key), usage);
                    if (!long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var start))
                        throw new UsageException(Format(CliStrings.Cli_StartNotNumber, key, text), usage);
                    starts.Add(new(key, start));
                    break;
                }
                case Option.Records:
                {
                    var (database, list) = DatabaseTarget(value);
                    records.Add(new(database, ParseRecords(name, list, usage)));
                    break;
                }
                case Option.Search:
                {
                    var (database, key) = DatabaseTarget(value);
                    searches.Add(new(database, key));
                    break;
                }
                case Option.DataSource:
                {
                    var (database, source) = DatabaseTarget(value);
                    dataSources.Add(new(database, source.Trim()));
                    break;
                }
                case Option.Values: values = FullPath(value.Trim(), usage); break;
                case Option.Set:
                {
                    var (key, text) = ParseAssignment(name, value, sets.Select(v => v.Key), usage);
                    sets.Add(new(key, text));
                    break;
                }
                case Option.Csv: csv = FullPath(value.Trim(), usage); break;
            }
        }

        int expected = kind == LabelCommandKind.Print ? 1 : 2;
        if (positional.Count == 0) throw new UsageException(CliStrings.Cli_NoLabelFile, usage);
        if (positional.Count < expected) throw new UsageException(kind == LabelCommandKind.Export ? ExportStrings.Export_Cli_NoOutput : CliStrings.Cli_NoOutputFile, usage);
        if (positional.Count > expected) throw new UsageException(Format(CliStrings.Cli_UnexpectedArgument, positional[expected]), usage);
        if ((printer is null ? 0 : 1) + (network is null ? 0 : 1) + (file is null ? 0 : 1) > 1)
            throw new UsageException(CliStrings.Cli_OneTarget, usage);
        // „-“ heißt nur bei umwandeln stdout; bei --datei entstünde still eine Datei namens „-“
        if (file == "-") throw new UsageException(Format(CliStrings.Cli_FileDashNotStdout, CommandLine.CommandName), usage);
        if (network is not null && NetworkTransport.ParseAddress(network) is null)
            throw new UsageException(Format(CliStrings.Cli_InvalidNetworkAddress, network), usage);

        var labelPath = FullPath(positional[0], usage);
        string? outputPath = null;
        if (kind is LabelCommandKind.Convert or LabelCommandKind.Export && positional[1] != "-") outputPath = FullPath(positional[1], usage);
        string? filePath = file is null ? null : FullPath(file, usage);
        // Das ZPL darf das Etikett nie überschreiben, und auch kein anderes Etikett (Endung .plakette)
        foreach (var target in new[] { outputPath, filePath })
        {
            if (target is null) continue;
            if (SettingsStore.PathComparer.Equals(target, labelPath)) throw new UsageException(Format(DeviceStrings.Device_File_TargetIsOwnLabel, target), usage);
            // Spezifikation 0.3 §4.2: auch keine andere Datei, die Plakette als Etikett öffnet (Endungen der Importmodule);
            // ein Bild ist beim Export ein erlaubtes Ziel, obwohl Plakette Bilder importiert
            if (kind == LabelCommandKind.Export ? Core.Export.LabelExport.IsLabelTarget(target) : Core.Printing.Languages.PrintToFile.IsLabelTarget(target)) throw new UsageException(Format(DeviceStrings.Device_File_TargetIsLabelFile, target), usage);
        }

        if (job.Store == StoreMode.Store && job.Mode != QuantityMode.Labels) throw new UsageException(JobStrings.Job_Cli_StoreQuantity, usage);
        if (template && job.Store == StoreMode.Recall) throw new UsageException(ExportStrings.Export_Cli_TemplateRecall, usage);
        return new LabelCommandOptions
        {
            Job = job,
            ValuesPath = values,
            Export = export,
            QuantityGiven = seen.Contains(Option.Quantity),
            AllowRemote = allowRemote,
            AllowSql = allowSql,
            Records = records,
            Searches = searches,
            DataSources = dataSources,
            Kind = kind,
            LabelPath = labelPath,
            OutputPath = outputPath,
            PrinterName = printer,
            NetworkAddress = network,
            FilePath = filePath,
            Quantity = quantity,
            Copies = copies,
            Variables = variables,
            Starts = starts,
            Sets = sets,
            CsvPath = csv,
            LanguageOverride = languageOverride,
            Template = template,
        };
    }

    /// <summary>
    /// Ein Kürzel einer gedruckten Druckersprache (JSON-Name, z. B. „epl2“, ohne Groß-/Kleinschreibung); unbekannt oder
    /// noch nicht gedruckt ist ein Bedienfehler mit der Liste der Kürzel.
    /// </summary>
    /// <exception cref="UsageException">Unbekannt oder noch nicht gedruckt.</exception>
    internal static PrinterLanguage ParseLanguage(string value, string usage)
    {
        var info = Core.Printing.Languages.PrinterLanguageCatalog.Find(value);
        if (info is { Implemented: true }) return info.Language;
        string keys = string.Join(", ", Core.Printing.Languages.PrinterLanguageCatalog.Implemented.Select(i => i.Key));
        throw new UsageException(Format(info is null ? DeviceStrings.Device_Cli_LanguageUnknown : DeviceStrings.Device_Cli_LanguageNotPrinted, value.Trim(), keys), usage);
    }

    /// <summary>
    /// Steht ein Hilfewort (<see cref="CommandLine.HelpWords"/>) in <paramref name="args"/>? Nicht mitgezählt wird der
    /// Wert einer Option in getrennter Form (<c>--drucker hilfe</c> meint einen Drucker namens „hilfe“); unbekannte
    /// Optionen nehmen keinen Wert, ihr Fehler käme erst nach der Hilfe.
    /// </summary>
    private static bool AsksForHelp(LabelCommandKind kind, IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            if (CommandLine.IsHelpWord(arg)) return true;
            bool takesValue = arg.StartsWith("--", StringComparison.Ordinal) && !arg.Contains('=', StringComparison.Ordinal)
                && (Options.Any(o => o.Name.Equals(arg, StringComparison.OrdinalIgnoreCase) && (kind == LabelCommandKind.Print || !o.PrintOnly))
                    || kind == LabelCommandKind.Convert && LanguageOptionNames.Contains(arg, StringComparer.OrdinalIgnoreCase)
                    || JobOption(arg, kind) is { Flag: false }
                    || kind == LabelCommandKind.Export && ExportArguments.TakesValue(arg));
            if (takesValue && i + 1 < args.Count && !args[i + 1].TrimStart().StartsWith("--", StringComparison.Ordinal)) i++;
        }
        return false;
    }

    /// <summary>„Datenbank=Wert“ oder nur „Wert“ (gilt für alle Datenbanken); der Name muss ein gültiger Name sein.</summary>
    private static (string? Database, string Value) DatabaseTarget(string value)
    {
        int eq = value.IndexOf('=', StringComparison.Ordinal);
        if (eq > 0 && Core.Data.Variable.IsValidName(value[..eq].Trim())) return (value[..eq].Trim(), value[(eq + 1)..]);
        return (null, value);
    }

    /// <summary>Datensätze „1-10,15“ (1-basiert, Bereiche mit „-“) als 0-basierte Indizes in Reihenfolge.</summary>
    internal static IReadOnlyList<int> ParseRecords(string option, string list, string usage)
    {
        var result = new List<int>();
        foreach (var part in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length is not (1 or 2)
                || !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from) || from < 1)
                throw new UsageException(Format(DatabaseStrings.Database_Cli_RecordsInvalid, option, list), usage);
            int to = from;
            if (range.Length == 2 && (!int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out to) || to < from))
                throw new UsageException(Format(DatabaseStrings.Database_Cli_RecordsInvalid, option, list), usage);
            if ((long)result.Count + (to - from + 1) > ZplWriter.MaxQuantity)
                throw new UsageException(Format(DatabaseStrings.Database_Cli_RecordsInvalid, option, list), usage);
            for (int n = from; n <= to; n++) result.Add(n - 1);
        }
        if (result.Count == 0) throw new UsageException(Format(DatabaseStrings.Database_Cli_RecordsInvalid, option, list), usage);
        return result;
    }

    private static int ParseCount(string option, string value, int max, string usage)
    {
        if (int.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= max) return n;
        throw new UsageException(Format(CliStrings.Cli_NumberOutOfRange, option, value, 1, max), usage);
    }

    /// <summary>„Name=Wert“: Name ohne Leerraum am Rand, der Wert unverändert (auch leer).</summary>
    private static (string Name, string Value) ParseAssignment(string option, string value, IEnumerable<string> earlier, string usage)
    {
        int eq = value.IndexOf('=', StringComparison.Ordinal);
        if (eq < 0) throw new UsageException(Format(CliStrings.Cli_AssignmentNeedsEquals, option, value), usage);
        var name = value[..eq].Trim();
        if (name.Length == 0) throw new UsageException(Format(CliStrings.Cli_AssignmentNeedsName, option, value), usage);
        if (earlier.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new UsageException(Format(CliStrings.Cli_AssignmentDuplicate, option, name), usage);
        return (name, value[(eq + 1)..]);
    }

    private static string FullPath(string path, string usage)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new UsageException(Format(CliStrings.Cli_InvalidPath, path), usage);
        }
    }

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}

/// <summary>
/// <c>drucken</c> und <c>umwandeln</c> (Spezifikation §9.1): Etikett mit <see cref="LabelFile"/> laden (sein dpi gilt),
/// <c>--var</c>/<c>--start</c> den Variablen zuordnen, mit <see cref="LabelDataEngine.Validate(int)"/> für die Menge
/// prüfen, dann über den <see cref="PrintService"/> drucken bzw. das ZPL schreiben.
/// </summary>
/// <remarks>
/// Fehler gehen nach stderr, jeder einzeln mit Bezug auf die Variable bzw. das Objekt; der Erfolg mit der Zahl der
/// Etiketten nach stdout. Ein unbekannter Name bei <c>--var</c>/<c>--start</c> ist ein Fehler (kein stiller Druck mit dem
/// Standardwert wegen eines Tippfehlers). Die Einstellungen werden nur gelesen, und nur, wenn der Drucker aus ihnen kommt.
/// </remarks>
internal static class LabelCommand
{
    private const string Indent = "  ";

    /// <summary>
    /// SEC-026: Nutzt das Etikett Funktionen, die Einstellung bzw. Richtlinie abschalten (<see cref="Core.Settings.Policies.FeatureSwitches"/>)?
    /// Dann Fehler auf stderr und true.
    /// </summary>
    internal static bool RefuseDisabled(LabelDocument document, string path, CliContext context)
    {
        var used = Core.Settings.Policies.FeatureSwitches.UsedDisabled(document, PrintGate.CurrentSettings);
        if (used.Count == 0) return false;
        WriteError(context, Format(OptionsStrings.Options_Feature_Disabled, Path.GetFileName(path),
            string.Join(", ", used.Select(Core.Settings.Policies.FeatureSwitches.DisplayName))));
        return true;
    }

    /// <summary>Führt den Befehl aus; Exitcode 0 oder 3.</summary>
    /// <exception cref="OperationCanceledException">Abbruch über <see cref="CliContext.CancellationToken"/>.</exception>
    public static int Run(LabelCommandOptions options, CliContext context)
    {
        var ct = context.CancellationToken;
        ct.ThrowIfCancellationRequested();
        // SEC-029: Dateien auf anderen Rechnern (Bilder, verknüpfte Dateien) nur mit --netz-erlauben
        using var trustRemote = options.AllowRemote ? Core.Security.PathGuard.TrustRemote() : null;
        // B14: je Zeile einer CSV-Datei ein Etikett
        if (options.CsvPath is not null) return Batch.CsvRun.Run(options, context);

        LabelDocument document;
        try
        {
            // B13: exportieren liest auch Dateien, die ein Importmodul öffnet (z. B. ZPL) – offline gerendert
            document = options.Kind == LabelCommandKind.Export && ExportCommand.ImportedLabel(options.LabelPath, context) is { } imported
                ? imported
                : LabelFile.Load(options.LabelPath);
            // UX-003: Meldungen mit lesbaren Namen (nur im Speicher, die Datei bleibt unverändert)
            ItemNames.Register(document);
        }
        catch (LabelFileException ex)
        {
            // Die Meldung nennt die Datei und den Grund (fehlt, kaputt, zu neu)
            WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        catch (Core.Extensibility.LabelImportException ex)
        {
            WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        // SEC-026: wie das Öffnen in der Oberfläche – eine Datei mit abgeschalteten Funktionen wird nicht verarbeitet
        if (RefuseDisabled(document, options.LabelPath, context)) return CommandLine.ExitError;

        // B13: ein anderes Etikett der Datei exportieren
        if (options.Export is { LabelIndex: > 0 } exportLabel)
        {
            try
            {
                document = Core.Export.LabelExport.View(document, exportLabel.LabelIndex, null);
            }
            catch (Core.Extensibility.LabelExportException ex)
            {
                WriteError(context, ex.Message);
                return CommandLine.ExitError;
            }
        }

        // B10: ein bestimmtes Etikett der Datei bzw. alle nacheinander (--etikett)
        int labelCount = Math.Max(1, (document.Labels ?? []).Count(l => l is not null));
        if (options.Job.Label is { } selection)
        {
            if (selection >= labelCount)
            {
                WriteError(context, Format(JobStrings.Job_Cli_LabelMissing, selection + 1, labelCount));
                return CommandLine.ExitError;
            }
            if (selection == -1 && labelCount > 1) return RunAll(options, document, context);
            if (labelCount > 1) return RunLabel(options, JobPreparation.ForLabel(document, selection), context, new JobSource(document, selection));
        }
        return RunLabel(options, document, context, null);
    }

    /// <summary>
    /// <c>--etikett alle</c>: erst alle Etiketten der Datei vorbereiten und prüfen – ein Fehler druckt bzw. schreibt nichts und
    /// nennt das Etikett –, dann der Reihe nach drucken (<see cref="LabelSequence"/>), in eine Ausgabe schreiben bzw. zusammen
    /// exportieren.
    /// </summary>
    private static int RunAll(LabelCommandOptions options, LabelDocument file, CliContext context)
    {
        var labels = LabelSequence.Split(file);
        // Werte gelten für die Etiketten, die sie abfragen; ein Name, den keines kennt, ist ein Tippfehler
        var problems = new List<string>();
        var known = new LabelDocument();
        known.Variables.AddRange(labels.SelectMany(l => l.Variables).Where(v => v is not null).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase));
        ResolvePrompts(known, [.. options.Variables.Where(v => Find(known, v.Key) is null)], problems);
        ResolveStarts(known, [.. options.Starts.Where(s => Find(known, s.Key) is null)], problems);
        if (problems.Count > 0)
        {
            foreach (var problem in problems) WriteError(context, problem);
            return CommandLine.ExitError;
        }
        // Ein gemerkter Zähler, der in den Etiketten verschieden zählt: nur einzeln, sonst käme eine Nummer doppelt vor
        var counters = new SequenceCounters(labels);
        if (counters.Refusal() is { } refusal)
        {
            WriteError(context, refusal);
            return CommandLine.ExitError;
        }

        var sequence = new LabelSequence();
        try
        {
            var prepared = new List<PreparedLabel>();
            for (int index = 0; index < labels.Count; index++)
            {
                var label = labels[index];
                string title = LabelSequence.Title(label, index);
                int current = index;
                if (PrepareLabel(options, label, context, new JobSource(file, index), new SequencePlace(sequence.Chain, title, name => counters.Continues(current, name), counters.Idle(index)), out var one) is { } failed)
                    return failed;
                prepared.Add(one!);
                sequence.Add(new LabelSequenceItem(title, one!.Job, one.Data, one.Printer));
            }
            return options.Kind switch
            {
                LabelCommandKind.Print => PrintAll(options, prepared, sequence, context),
                LabelCommandKind.Export => ExportAll(options, file, prepared, context),
                _ => ConvertAll(options, prepared, context),
            };
        }
        finally
        {
            // Nach dem Senden ohne Wirkung; sonst die reservierten Zähler zurückgeben
            sequence.Abort();
        }
    }

    /// <summary>Druckt alle Etiketten, jedes an seinen Drucker: ohne <c>--drucker</c> den, an den es gebunden ist, sonst den Standarddrucker.</summary>
    private static int PrintAll(LabelCommandOptions options, List<PreparedLabel> prepared, LabelSequence sequence, CliContext context)
    {
        var ct = context.CancellationToken;
        var devices = Batch.B14Commands.Settings(context);
        if (LabelSequence.Refusal(prepared.Select(p => (p.Job.Document, p.Printer!)), devices.Printers) is { } refusal)
        {
            WriteError(context, refusal);
            return CommandLine.ExitError;
        }
        // Rückfragen (nur über Schalter) und gesperrte Drucker vor dem ersten Etikett: Beim Senden abgelehnt, wären die vorigen schon gedruckt
        var confirmation = new CliPrintConfirmation(options.Job, context);
        var route = new PrintRoute { Platform = context.Platform, Settings = devices, Restrictions = () => UI.Devices.DeviceSettings.Restrictions(devices), Directory = () => devices.Printers };
        for (int i = 0; i < sequence.Items.Count; i++)
        {
            var item = sequence.Items[i];
            var (denied, approved) = Task.Run(() => PrintGate.ApproveAsync(item.Job, confirmation, ct, devices), ct).GetAwaiter().GetResult();
            if ((denied ?? PrintGate.Blocked(item.Printer!, route)) is { } reason)
            {
                context.Error.WriteLine(Format(CliStrings.Cli_Error, CliStrings.Cli_NotPrinted));
                WriteIndented(context, At(item.Title, Format(PrintStrings.Print_Service_Failed, item.Printer!.Name, reason)));
                return CommandLine.ExitError;
            }
            sequence.Approve(i, approved);
        }
        var problems = Task.Run(() => sequence.Check(devices.Printers, null, ct), ct).GetAwaiter().GetResult();
        if (problems.Count > 0)
        {
            context.Error.WriteLine(Format(CliStrings.Cli_Error, CliStrings.Cli_NotPrinted));
            foreach (var problem in problems)
                foreach (var error in problem.Errors) WriteIndented(context, Format(JobStrings.Job_All_At, sequence.Items[problem.Index].Title, error.Message));
            return CommandLine.ExitError;
        }
        foreach (var label in prepared) NoteResolution(label, context);
        var service = Service(options, context);
        // Jedes Etikett meldet sich gleich nach dem Senden wie bisher; der Druckdienst läuft auf dem Threadpool
        var result = Task.Run(() => sequence.SendAsync(async (job, printer, token) =>
        {
            var one = await service.PrintAsync(job, printer, token).ConfigureAwait(false);
            if (one.Success)
            {
                context.Output.WriteLine(one.Message);
                ReportWarnings(context, one.Warnings);
            }
            return one;
        }, null, ct), CancellationToken.None).GetAwaiter().GetResult();
        foreach (var note in sequence.Notes) context.Error.WriteLine(Format(CliStrings.Cli_Note, note));
        if (result.Canceled is { } canceled)
        {
            if (result.Sent.Count > 0) context.Error.WriteLine(Format(CliStrings.Cli_Note, result.Message));
            throw new OperationCanceledException(canceled.Message, canceled, ct);
        }
        if (result.Failure is { } failure)
        {
            WriteError(context, result.Message);
            return failure.Refused ? CommandLine.ExitRefused : CommandLine.ExitError;
        }
        return result.Sent.Any(r => r.PrinterState == PrinterState.Error) ? CommandLine.ExitPartial : CommandLine.ExitOk;
    }

    /// <summary>Exportiert alle Etiketten zusammen: ein PDF mit allen Seiten, PNG und SVG je Etikett eine Datei.</summary>
    private static int ExportAll(LabelCommandOptions options, LabelDocument file, List<PreparedLabel> prepared, CliContext context)
    {
        // Die vorbereiteten Etiketten, nicht die der Datei: --setzen und Einstellungen nur für diesen Lauf stehen in ihnen
        var document = new LabelDocument
        {
            Labels = [.. prepared.Select(p => p.Job.Document.PrimaryLabel)],
            Assets = file.Assets,
            Forms = file.Forms,
            SolutionVariables = file.SolutionVariables,
        };
        Core.Rendering.Images.LabelImages.SetBaseDirectory(document, Core.Rendering.Images.LabelImages.BaseDirectory(file));
        return ExportCommand.Run(options, document, [.. prepared.Select(p => (p.Data.Engine, p.Job.Quantity))], context);
    }

    /// <summary>Wandelt alle Etiketten um: erst alle Daten erzeugen, dann hintereinander in die Ausgabe schreiben.</summary>
    private static int ConvertAll(LabelCommandOptions options, List<PreparedLabel> prepared, CliContext context)
    {
        // Ein PDF (Raster) lässt sich nicht an ein anderes anhängen – die Datei wäre kaputt
        if (options.OutputPath is not null && prepared.Any(p => !Core.Printing.Languages.PrinterLanguages.IsRaw(OutputLanguage(options, p.Job.Document))))
        {
            WriteError(context, DeviceStrings.Device_File_PdfNotAppended);
            return CommandLine.ExitError;
        }
        var data = new List<ConvertedData>();
        foreach (var label in prepared)
        {
            if (ConvertData(options, label.Job, label.Data.Engine, context, label.Title) is not { } bytes) return CommandLine.ExitError;
            data.Add(bytes);
        }
        for (int i = 0; i < data.Count; i++)
            if (WriteConverted(options, prepared[i].Job, data[i], context, i > 0 || options.Job.Append) is var code and not CommandLine.ExitOk) return code;
        return CommandLine.ExitOk;
    }

    /// <summary>Ein Etikett drucken bzw. umwandeln; <paramref name="source"/> = die Datei mit mehreren Etiketten, aus der es stammt.</summary>
    private static int RunLabel(LabelCommandOptions options, LabelDocument document, CliContext context, JobSource? source)
    {
        if (PrepareLabel(options, document, context, source, null, out var prepared) is { } failed) return failed;
        return options.Kind switch
        {
            LabelCommandKind.Convert => Convert(options, prepared!, context),
            LabelCommandKind.Export => ExportCommand.Run(options, prepared!.Job.Document, [(prepared.Data.Engine, prepared.Job.Quantity)], context),
            _ => Print(options, prepared!, context),
        };
    }

    /// <summary>Ein Etikett, bereit zum Drucken bzw. Umwandeln.</summary>
    /// <param name="Job">Der Auftrag.</param>
    /// <param name="Data">Seine Daten (beim Drucken mit reservierten Zählern).</param>
    /// <param name="Printer">Der Drucker; null beim Umwandeln.</param>
    /// <param name="FromSettings">Kommt der Drucker aus den Einstellungen?</param>
    /// <param name="Title">Das Etikett in Meldungen bei <c>--etikett alle</c>; null = ein einzelnes.</param>
    private sealed record PreparedLabel(PrintJob Job, DataJob Data, PrinterDefinition? Printer, bool FromSettings, string? Title);

    /// <summary>Ein Etikett bei <c>--etikett alle</c>.</summary>
    /// <param name="Chain">Die Zählerstände nach den vorigen Etiketten.</param>
    /// <param name="Title">Das Etikett in Meldungen (<see cref="LabelSequence.Title"/>).</param>
    /// <param name="Continues">Zählt der Zähler mit diesem Namen nach einem früheren Etikett weiter (<see cref="SequenceCounters.Continues"/>)?</param>
    /// <param name="Idle">Zähler, deren Stand dieses Etikett nicht fortschreibt (<see cref="SequenceCounters.Idle"/>).</param>
    private sealed record SequencePlace(DataJobChain Chain, string Title, Func<string, bool> Continues, IReadOnlyCollection<string> Idle);

    /// <summary>
    /// Bereitet ein Etikett vor und prüft es: Eingaben, Drucker, Datenbanken, Menge, Zähler, Daten- und Objektfehler. Bei einem
    /// Fehler steht er auf stderr (bei <c>--etikett alle</c> mit dem Etikett davor), und der Exitcode kommt zurück; sonst null.
    /// </summary>
    private static int? PrepareLabel(LabelCommandOptions options, LabelDocument document, CliContext context, JobSource? source, SequencePlace? place, out PreparedLabel? prepared)
    {
        prepared = null;
        string? title = place?.Title;
        var ct = context.CancellationToken;
        var settings = options.Job.Settings with
        {
            // Druck in Datei bei Stapeln: Trennkommentare HEADER, BODY, FOOTER (DR-115)
            SectionComments = (options.Kind == LabelCommandKind.Convert || options.FilePath is not null) && document.Setup.Print?.Batch is not null,
        };
        // B10: Druckereinstellungen nur für diesen Auftrag, gespeicherte übergehen
        document = JobPreparation.ApplyOverrides(document, settings.Overrides);
        var problems = new List<string>();
        // Zusammenführung B10/B14/B18: Store und Recall (auch ablegen und --gespeichert) nur, wenn Einstellung und Richtlinie es erlauben
        // 1.5: Die Vorlage (--vorlage) schreibt nur eine Datei, sie speichert nichts im Drucker
        if (settings.Store != StoreMode.None && !options.Template && !Core.Settings.Policies.FeatureSwitches.StoreAllowed(Batch.B14Commands.Settings(context)))
            problems.Add(JobStrings.Job_Page_StoreNotAllowed);
        // B14: --setzen ändert Inhalte nur im Speicher
        Batch.ContentOverrides.Apply(document, options.Sets, problems);
        // --etikett alle: nur die Werte, nach denen dieses Etikett fragt (dass ein anderes die übrigen kennt, ist geprüft)
        IReadOnlyList<KeyValuePair<string, string>> variables = title is null ? options.Variables : [.. options.Variables.Where(v => Find(document, v.Key) is not null)];
        // Ein Startwert ist der Anfang der Folge: Gemerkte Zähler zählen in den weiteren Etiketten von dort weiter, auch wenn diese nicht fragen
        IReadOnlyList<KeyValuePair<string, long>> given = place is null ? options.Starts : [.. options.Starts.Where(s => Find(document, s.Key) is not null && !place.Continues(s.Key))];
        var prompts = ResolvePrompts(document, variables, problems);
        var starts = ResolveStarts(document, given, problems);
        // B10/B13: Druckwerte aus einer Datei (.values, .defaults, .plakette-values); --var und --start gehen vor
        if (options.ValuesPath is { } valuesPath) ExportCommand.ApplyValues(document, valuesPath, prompts, starts, variables, given, context, problems);
        if (place is not null)
            foreach (var name in starts.Keys.Where(place.Continues).ToList()) starts.Remove(name);
        // B17: Variablen mit serieller Eingabe („beim Druck lesen“), die weder --var noch die Wertedatei angibt, vom Gerät lesen
        DeviceCommand.ReadSerial(document, prompts, context, problems);
        PrinterDefinition? printer = null;
        bool fromSettings = false;
        if (options.Kind == LabelCommandKind.Print) (printer, fromSettings) = ResolvePrinter(options, document, context, problems);
        // Auch ein Datei-Drucker aus den Einstellungen darf das Etikett nicht mit ZPL überschreiben (--datei prüft Parse)
        if (fromSettings && printer is { Kind: PrinterKind.File } filePrinter)
        {
            if (WritesInto(filePrinter.Address, options.LabelPath))
                problems.Add(Format(CliStrings.Cli_PrinterFileIsLabel, filePrinter.Name, options.LabelPath));
            // Auch kein anderes Etikett: eine Datei mit Endung .plakette bekommt nie ZPL
            else if (!string.IsNullOrWhiteSpace(filePrinter.Address) && LabelFile.IsLabelPath(filePrinter.Address))
                problems.Add(Format(CliStrings.Cli_PrinterFileIsLabelFile, filePrinter.Name, filePrinter.Address.Trim()));
        }
        if (problems.Count > 0)
        {
            foreach (var problem in problems) WriteError(context, At(title, problem));
            return CommandLine.ExitError;
        }

        // B9: Datenbanken laden (relative Pfade ab dem Ordner des Etiketts); sie bestimmen die Menge, wenn --menge fehlt
        var databases = CliDatabases.Load(document, options, prompts, starts, context, problems);
        if (problems.Count > 0)
        {
            foreach (var problem in problems) WriteError(context, At(title, problem));
            return CommandLine.ExitError;
        }
        int quantity = !options.QuantityGiven && databases is { DrivesQuantity: true, LabelCount: > 0 } ? databases.LabelCount : options.Quantity;
        int copies = options.Copies;
        // B10: Testdruck – ein Etikett mit den Anfangswerten, Pflichtangaben nicht geprüft
        // 1.5: die Vorlage ist ein Format mit Beispielwerten – ein Etikett, Pflichtangaben wie beim Testdruck nicht geprüft
        if (settings.TestPrint || options.Template) (quantity, copies) = (1, 1);
        // Umgebung der Daten (B8): gemerkte Werte, globale Variablen (beim Druck reserviert), Drucker für Sondervariablen
        DataJob dataJob;
        try
        {
            var dataOptions = new DataJobOptions
            {
                LabelFilePath = Path.GetFullPath(options.LabelPath),
                GlobalVariablesPath = GlobalVariablesPath(document, context),
                PrinterName = printer?.Name ?? "",
                Databases = databases,
                Options = settings.TestPrint || options.Template ? DataEngineOptions.Default with { SkipRequiredCheck = true } : DataEngineOptions.Default,
                // --etikett alle: Zähler laufen von Etikett zu Etikett weiter (beim Umwandeln nur im Speicher)
                Chain = place?.Chain,
                Idle = place?.Idle ?? [],
            };
            // B10: Menge aus Seiten bzw. unbegrenzt; Zähler mit Grenze kürzen Aufträge aus Datenbanken
            if (!settings.TestPrint && !options.Template && settings.Store != StoreMode.Store)
            {
                var probe = DataJob.Prepare(document, quantity, copies, prompts, starts, context.Clock, dataOptions, reserve: false);
                var resolved = JobPreparation.ResolveQuantity(document, settings, quantity, copies,
                    !options.QuantityGiven && databases is { DrivesQuantity: true } ? databases.LabelCount : null, probe.Engine);
                probe.Abort();
                quantity = resolved.Quantity;
                if (resolved.Source != QuantitySource.Requested || resolved.Shortened) context.Error.WriteLine(Format(CliStrings.Cli_Note, resolved.Note));
            }
            dataJob = DataJob.Prepare(document, quantity, copies, prompts, starts, context.Clock, dataOptions, reserve: options.Kind == LabelCommandKind.Print);
        }
        catch (GlobalVariableException ex)
        {
            WriteError(context, At(title, ex.Message));
            return CommandLine.ExitError;
        }
        var job = new PrintJob(document, quantity, copies, prompts, starts)
        {
            Data = dataJob.Context,
            Databases = databases,
            Settings = settings,
            Source = source,
            // B19: Herkunft für das Druckprotokoll
            Origin = new Core.Production.PrintOrigin { Source = Core.Production.ProductionSource.CommandLine, DocumentPath = options.LabelPath, Agent = Core.Automation.AiPrintAgent.CommandLine(context.Environment) },
        };
        var engine = dataJob.Engine;
        var dataErrors = engine.Validate(quantity);
        // Objektfehler (Barcode-Inhalt, Bilddaten, Lage) fände der ZPL-Erzeuger erst beim Schreiben, und nur den ersten:
        // Hier kommen sie für alle Objekte zusammen mit den Datenfehlern, damit ein Lauf alles nennt
        // Beim Export prüft der Exporter die Objekte selbst (Einstellungen des Druckers spielen dort keine Rolle)
        var errors = dataErrors.Concat(options.Kind == LabelCommandKind.Export ? [] : CheckItems(document, engine, quantity, dataErrors, ct)).ToList();
        string header = options.Kind switch
        {
            LabelCommandKind.Print => CliStrings.Cli_NotPrinted,
            LabelCommandKind.Export => ExportStrings.Export_Cli_NotExported,
            _ => NotConvertedHeader(options, document),
        };
        if (errors.Count > 0)
        {
            dataJob.Abort();
            WriteErrorList(context, header, title is null ? errors : [.. errors.Select(e => e with { Message = At(title, e.Message) })], document);
            return CommandLine.ExitError;
        }

        prepared = new PreparedLabel(job, dataJob, printer, fromSettings, title);
        return null;
    }

    private static string At(string? title, string message) => title is null ? message : Format(JobStrings.Job_All_At, title, message);

    /// <summary>
    /// Wie die Seite Drucker: das dpi des Dokuments gilt, ein anderes dpi des Druckers ist nur ein Hinweis
    /// (Spezifikation 0.3 §7 C14: Brother P-touch druckt immer mit 180 dpi – dort zählt der Unterschied nicht).
    /// </summary>
    private static void NoteResolution(PreparedLabel label, CliContext context)
    {
        var document = label.Job.Document;
        if (label.FromSettings && label.Printer is { } printer && printer.Dpi != document.Setup.Dpi
            && !Core.Printing.Languages.BrotherPtLanguage.IgnoresLabelDpi(Core.Printing.Languages.PrinterLanguages.Resolve(document, printer)))
            context.Error.WriteLine(Format(CliStrings.Cli_Note, At(label.Title, Format(CliStrings.Cli_DpiMismatch, document.Setup.Dpi, printer.Name, printer.Dpi))));
    }

    /// <summary>B17: Sperrliste und Druckergruppen aus den Einstellungen (mit Richtlinien); SEC-026: Rückfragen nur über Schalter.</summary>
    private static PrintService Service(LabelCommandOptions options, CliContext context)
    {
        var deviceSettings = Batch.B14Commands.Settings(context);
        return new PrintService(context.Clock, context.Platform)
        {
            Restrictions = () => UI.Devices.DeviceSettings.Restrictions(deviceSettings),
            Directory = () => deviceSettings.Printers,
            Settings = deviceSettings,
            Confirmation = new CliPrintConfirmation(options.Job, context),
            // UX-007: Zustand des Netzwerkdruckers vor und nach dem Senden (Einstellung, abschaltbar mit --ohne-status)
            CheckStatus = deviceSettings.CheckPrinterStatus && !options.Job.NoStatusCheck,
        };
    }

    /// <summary>Druckt ein vorbereitetes Etikett.</summary>
    private static int Print(LabelCommandOptions options, PreparedLabel prepared, CliContext context)
    {
        var ct = context.CancellationToken;
        var (job, dataJob, printer) = (prepared.Job, prepared.Data, prepared.Printer);
        NoteResolution(prepared, context);
        var service = Service(options, context);
        // Auf dem Threadpool: Main ist ein STA-Thread, und der Druckdienst soll nicht auf ihn zurückmüssen
        PrintResult result;
        try
        {
            result = Task.Run(() => service.PrintAsync(job, printer!, ct), ct).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // Abbruch: reservierte globale Zähler zurückgeben, wenn sicher nichts gesendet ist
            dataJob.Settle(SendStates.Of(ex));
            throw;
        }
        if (!result.Success)
        {
            dataJob.Settle(result.SendState);
            WriteError(context, result.Message);
            // UX-014: von Richtlinie, Bedienermodus oder Freigabesperre abgelehnt – Exitcode 4 wie in der Hilfe
            return result.Refused ? CommandLine.ExitRefused : CommandLine.ExitError;
        }
        try
        {
            dataJob.Complete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Error.WriteLine(Format(CliStrings.Cli_Note, ex.Message));
        }
        context.Output.WriteLine(result.Message);
        // Spezifikation 0.3 §4.4: Profilwarnungen (nicht ausgewertete Einstellungen, ungeprüfte Befehle) auf stderr bzw. in --json
        ReportWarnings(context, result.Warnings);
        // UX-007: gesendet, aber der Drucker meldet danach einen Fehler – teilweise erledigt
        return result.PrinterState == Core.Printing.Jobs.PrinterState.Error ? CommandLine.ExitPartial : CommandLine.ExitOk;
    }

    /// <summary>
    /// Überschrift der Fehlerliste von <c>umwandeln</c>: „Es wurde kein ZPL geschrieben“ nur, wenn ZPL geschrieben worden wäre
    /// (<see cref="LabelCommandOptions.LanguageOverride"/> bzw. die Sprache des Etiketts), sonst sprachneutral (Spezifikation 0.3 §4.2).
    /// </summary>
    internal static string NotConvertedHeader(LabelCommandOptions options, LabelDocument document) =>
        Core.Printing.Languages.PrinterLanguages.NotWrittenHeader(options.LanguageOverride ?? Core.Printing.Languages.PrinterLanguages.Resolve(document, null));

    /// <summary>Die Sprache der Ausgabe von <c>umwandeln</c>: <c>--druckersprache</c>, sonst die des Etiketts.</summary>
    private static PrinterLanguage OutputLanguage(LabelCommandOptions options, LabelDocument document) =>
        options.LanguageOverride ?? Core.Printing.Languages.PrinterLanguages.Resolve(document, null);

    private static int Convert(LabelCommandOptions options, PreparedLabel prepared, CliContext context)
    {
        // Ein PDF (Raster) lässt sich nicht an ein anderes anhängen – die Datei wäre kaputt; das erste bleibt stehen
        if (options.Job.Append && options.OutputPath is not null && !Core.Printing.Languages.PrinterLanguages.IsRaw(OutputLanguage(options, prepared.Job.Document)))
        {
            WriteError(context, DeviceStrings.Device_File_PdfNotAppended);
            return CommandLine.ExitError;
        }
        return ConvertData(options, prepared.Job, prepared.Data.Engine, context, null) is { } data
            ? WriteConverted(options, prepared.Job, data, context, options.Job.Append)
            : CommandLine.ExitError;
    }

    /// <summary>Die Daten eines umgewandelten Etiketts; mit <c>--vorlage</c> dazu die Felder der Vorlage.</summary>
    private sealed record ConvertedData(byte[] Bytes, Core.Zpl.ZplTemplateResult? Template);

    /// <summary>Erzeugt die Daten eines Etiketts; null bei einem Fehler (steht auf stderr).</summary>
    private static ConvertedData? ConvertData(LabelCommandOptions options, PrintJob job, LabelDataEngine engine, CliContext context, string? title)
    {
        var ct = context.CancellationToken;
        var document = job.Document;
        byte[] data;
        Core.Zpl.ZplTemplateResult? template = null;
        try
        {
            // 1.5: ZPL-Vorlage mit Feldern (Store mit Zuordnung) – nur in ZPL
            if (options.Template)
            {
                if (options.LanguageOverride is { } other && Core.Zpl.ZplTemplate.Refusal(other) is { } refusal) throw ZplException.General(refusal);
                template = Task.Run(() => Core.Zpl.ZplTemplate.Write(job, engine, null, ct), ct).GetAwaiter().GetResult();
                data = template.Bytes;
            }
            else
            {
                // Derselbe Erzeuger wie im Druckdienst; seine Fehler kommen hier einzeln (ZplException.Errors)
                // B17: in der Druckersprache des Etiketts (ZPL, EPL2, CPCL, TSPL, DPL, SBPL; Raster als PDF)
                // Spezifikation 0.3 §7 C1 Nr. 8: --druckersprache wählt die Sprache der Ausgabe
                var language = options.LanguageOverride;
                data = Task.Run(() => Core.Printing.Languages.PrinterLanguages.ConvertJobBytes(job, engine, ZplWriter.MaxJobBytes, ct, language), ct).GetAwaiter().GetResult();
            }
        }
        catch (ZplException ex)
        {
            WriteErrorList(context, NotConvertedHeader(options, document), title is null ? ex.Errors : [.. ex.Errors.Select(e => e with { Message = At(title, e.Message) })], document);
            return null;
        }
        catch (InsufficientMemoryException ex)
        {
            WriteError(context, At(title, ex.Message));
            return null;
        }
        catch (OutOfMemoryException ex)
        {
            Trace.TraceWarning($"Plakette: ZPL für die Befehlszeile ohne Speicher: {ex.Message}");
            WriteError(context, At(title, PrintStrings.Print_Service_OutOfMemory));
            return null;
        }
        ct.ThrowIfCancellationRequested();
        return new ConvertedData(data, template);
    }

    /// <summary>Schreibt die Daten in die Ausgabedatei (<paramref name="append"/>: hinter das, was schon darin steht) bzw. nach stdout.</summary>
    private static int WriteConverted(LabelCommandOptions options, PrintJob job, ConvertedData converted, CliContext context, bool append)
    {
        var ct = context.CancellationToken;
        var (data, template) = (converted.Bytes, converted.Template);
        // 1.5: was die Vorlage nicht als Feld abbildet, als Hinweis auf stderr (auch bei „-“)
        foreach (var note in template?.Notes ?? []) context.Error.WriteLine(Format(CliStrings.Cli_Note, note));

        if (options.OutputPath is null)
        {
            // „-“: nur das ZPL nach stdout, keine Erfolgsmeldung (sie gehörte sonst zum ZPL)
            if (context.StandardOutputIsConsole)
            {
                context.Output.Write(Encoding.UTF8.GetString(data));
                context.Output.Flush();
            }
            else
            {
                var stdout = context.OpenStandardOutput();
                stdout.Write(data);
                stdout.Flush();
            }
            return CommandLine.ExitOk;
        }

        try
        {
            // Atomar wie ein Datei-Drucker; ein fehlender Ordner wird gemeldet, nicht angelegt
            // B10: weitere Etiketten der Datei bzw. --anhaengen hängen an
            Task.Run(() => append ? FileTransport.AppendAsync(options.OutputPath, data, ct) : FileTransport.WriteAsync(options.OutputPath, data, ct), ct).GetAwaiter().GetResult();
        }
        catch (IOException ex)
        {
            WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        context.Output.WriteLine(template is not null
            ? Format(ExportStrings.Export_Template_Saved, template.Fields.Count, options.OutputPath)
            : ConvertedMessage(job.Quantity * job.Copies, options.OutputPath, OutputLanguage(options, job.Document)));
        return CommandLine.ExitOk;
    }

    /// <summary>Erfolgsmeldung von <c>umwandeln</c> mit der Sprache, in der geschrieben wurde (nicht immer ZPL).</summary>
    internal static string ConvertedMessage(long labels, string path, PrinterLanguage language) =>
        Format(DeviceStrings.Device_File_Saved, labels, path, Core.Printing.Languages.PrinterLanguages.DataName(language));

    /// <summary>
    /// Spezifikation 0.3 §4.4: Warnungen zum Druck auf stderr (jede einmal, als Hinweis mit Code) und – bei <c>--json</c> – ins
    /// Feld <c>warnings</c> (<see cref="CliContext.PrintWarnings"/>). Nie still weggelassen.
    /// </summary>
    internal static void ReportWarnings(CliContext context, IEnumerable<Core.Devices.Profiles.PrintWarning> warnings)
    {
        foreach (var warning in warnings.Distinct())
        {
            context.Error.WriteLine(Format(CliStrings.Cli_Note, warning.ToString()));
            context.PrintWarnings?.Add(warning);
        }
    }

    /// <summary>
    /// Prüft jedes Objekt so, wie der ZPL-Erzeuger es schreibt (<see cref="ZplWriter.Write"/> mit dem Objekt allein), und
    /// sammelt alle Fehler statt nur des ersten: bei Etikett 1 und – hängen Inhalte von Zählern ab – bei Etikett
    /// <paramref name="quantity"/> für die Objekte, deren Inhalt sich dort ändert. Ist die Einrichtung ungültig, kommen nur
    /// ihre Fehler.
    /// </summary>
    /// <remarks>
    /// Objekte mit einem Datenfehler oder mit Platzhaltern einer fehlerhaften Variablen werden übergangen (ihr Fehler ist
    /// schon gemeldet, ein Folgefehler wie „Inhalt leer“ verwirrte nur). Fehler bei Etiketten dazwischen meldet weiterhin
    /// der Erzeuger beim Schreiben. Reicht der Speicher für ein Objekt nicht, meldet das ebenfalls der Erzeuger.
    /// </remarks>
    internal static List<DataError> CheckItems(LabelDocument document, LabelDataEngine engine, int quantity, IReadOnlyList<DataError> dataErrors, CancellationToken ct)
    {
        var errors = new List<DataError>();
        var first = engine.Resolve(0);
        try
        {
            ZplWriter.Write(new LabelDocument { Setup = document.Setup, Variables = document.Variables }, first, 1);
        }
        catch (ZplException ex)
        {
            errors.AddRange(ex.Errors);
            return errors;
        }

        var reported = dataErrors.Select(e => e.ItemId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var badVariables = dataErrors.Select(e => e.VariableName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var last = engine.DependsOnIndex && quantity > 1 ? engine.Resolve(quantity - 1) : null;
        foreach (var item in document.Items ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (item is null || reported.Contains(item.Id) || UsesAny(item, badVariables)) continue;
            if (CheckItem(document, item, first) is { } error)
            {
                errors.Add(error);
                continue;
            }
            if (last is null) continue;
            // Nur was sich beim letzten Etikett ändert, noch einmal (Bilder und feste Inhalte nicht)
            var before = LabelRenderer.ResolveContent(item, first, out _);
            var after = LabelRenderer.ResolveContent(item, last, out _);
            if (!string.Equals(before, after, StringComparison.Ordinal) && CheckItem(document, item, last) is { } lastError)
                errors.Add(lastError with { Message = Format(CliStrings.Cli_AtLabel, quantity, lastError.Message) });
        }
        return errors;
    }

    /// <summary>Der Fehler eines Objekts beim Schreiben, sonst null (auch wenn der Speicher nicht reicht – das meldet der Erzeuger).</summary>
    private static DataError? CheckItem(LabelDocument document, LabelItem item, ResolvedLabel data)
    {
        try
        {
            ZplWriter.Write(ItemSlice.ForItem(document, item), data, 1);
            return null;
        }
        catch (ZplException ex)
        {
            return ex.Errors[0];
        }
        catch (InsufficientMemoryException)
        {
            return null;
        }
        catch (OutOfMemoryException ex)
        {
            Trace.TraceWarning($"Plakette: Objekt „{item.Name}“ für die Befehlszeile ohne Speicher geprüft: {ex.Message}");
            return null;
        }
    }

    /// <summary>Verwendet der Inhalt des Objekts eine der Variablen?</summary>
    private static bool UsesAny(LabelItem item, HashSet<string> names)
    {
        if (names.Count == 0) return false;
        string? source = item switch
        {
            TextItem text => text.Content,
            BarcodeItem barcode => barcode.Content,
            _ => null,
        };
        return source is not null && Template.Parse(source).ReferencedNames.Any(names.Contains);
    }

    /// <summary><c>--var</c> den Eingabe-Variablen zuordnen (Schreibweise wie im Etikett).</summary>
    internal static Dictionary<string, string> ResolvePrompts(LabelDocument document, IReadOnlyList<KeyValuePair<string, string>> given, List<string> problems)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var promptNames = document.Variables.OfType<PromptVariable>().Select(v => v.Name).ToList();
        foreach (var (name, value) in given)
        {
            switch (Find(document, name))
            {
                case PromptVariable prompt:
                    result[prompt.Name] = value;
                    break;
                case CounterVariable counter:
                    problems.Add(Format(CliStrings.Cli_VarIsCounter, counter.Name));
                    break;
                case DateTimeVariable date:
                    problems.Add(Format(CliStrings.Cli_VarIsDateTime, date.Name));
                    break;
                default:
                    problems.Add(promptNames.Count == 0
                        ? Format(CliStrings.Cli_VarUnknownNoPrompts, name)
                        : Format(CliStrings.Cli_VarUnknown, name, string.Join(CliStrings.Cli_ListSeparator, promptNames)));
                    break;
            }
        }
        return result;
    }

    /// <summary><c>--start</c> den Zählern zuordnen; nur Zähler, die ihren Startwert beim Druck abfragen.</summary>
    internal static Dictionary<string, long> ResolveStarts(LabelDocument document, IReadOnlyList<KeyValuePair<string, long>> given, List<string> problems)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var counterNames = document.Variables.OfType<CounterVariable>().Select(v => v.Name).ToList();
        foreach (var (name, value) in given)
        {
            switch (Find(document, name))
            {
                case CounterVariable { PromptForStart: true } counter:
                    result[counter.Name] = value;
                    break;
                case CounterVariable counter:
                    // Die Engine übergeht den Wert sonst still – gedruckt würde ab dem festen Start
                    problems.Add(Format(CliStrings.Cli_StartFixed, counter.Name, counter.Start.ToString(CultureInfo.InvariantCulture)));
                    break;
                case { } other:
                    problems.Add(Format(CliStrings.Cli_StartNotCounter, other.Name));
                    break;
                default:
                    problems.Add(counterNames.Count == 0
                        ? Format(CliStrings.Cli_StartUnknownNoCounters, name)
                        : Format(CliStrings.Cli_StartUnknown, name, string.Join(CliStrings.Cli_ListSeparator, counterNames)));
                    break;
            }
        }
        return result;
    }

    /// <summary>
    /// Schriebe ein Datei-Drucker mit dieser Adresse in <paramref name="labelPath"/>? Die Adresse wird wie in
    /// <see cref="FileTransport.WriteAsync"/> aufgelöst; eine ungültige Adresse meldet später der Druckdienst.
    /// </summary>
    private static bool WritesInto(string? address, string labelPath)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        try
        {
            return SettingsStore.PathComparer.Equals(Path.GetFullPath(address.Trim()), labelPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Bei doppelten Namen gilt wie in der Engine die erste Variable.</summary>
    private static Variable? Find(LabelDocument document, string name) =>
        document.Variables.FirstOrDefault(v => v is not null && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Das Ziel von <c>drucken</c>: <c>--netzwerk</c> oder <c>--datei</c> direkt, sonst ein eingerichteter Drucker aus den
    /// Einstellungen – genannt mit <c>--drucker</c> (Kennung, sonst Name) oder der Standarddrucker wie in der Oberfläche
    /// (<c>DefaultPrinterId</c>, sonst der erste).
    /// </summary>
    /// <summary>Datei der globalen Variablen aus den Einstellungen – gelesen nur, wenn das Etikett globale Variablen verwendet.</summary>
    internal static string? GlobalVariablesPath(LabelDocument document, CliContext context)
    {
        if (!document.Variables.OfType<GlobalVariableReference>().Any()) return null;
        var settings = SettingsStore.Load(context.SettingsPath, out _);
        return settings.GlobalVariablesPath;
    }

    internal static (PrinterDefinition? Printer, bool FromSettings) ResolvePrinter(LabelCommandOptions options, LabelDocument document, CliContext context, List<string> problems)
    {
        if (options.NetworkAddress is { } address) return (new PrinterDefinition("cli-network", address, PrinterKind.Network, address) { AdHoc = true }, false);
        if (options.FilePath is { } file) return (new PrinterDefinition("cli-file", file, PrinterKind.File, file) { AdHoc = true }, false);

        var settings = SettingsStore.Load(context.SettingsPath, out var settingsProblem);
        if (settingsProblem is not null) context.Error.WriteLine(Format(CliStrings.Cli_Note, settingsProblem));
        var printers = settings.Printers;

        if (options.PrinterName is null)
        {
            // B10: der Drucker, an den das Etikett gebunden ist (auch Ersatzdrucker), sonst der Standarddrucker
            var standard = PrinterBindings.Find(document.Setup, printers, settings.DefaultPrinterId)
                ?? printers.FirstOrDefault(p => p.Id == settings.DefaultPrinterId) ?? printers.FirstOrDefault();
            if (standard is null) problems.Add(CliStrings.Cli_NoPrinter);
            return (standard, true);
        }

        var wanted = options.PrinterName;
        var byId = printers.FirstOrDefault(p => p.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return (byId, true);
        var byName = printers.Where(p => p.Name.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1) return (byName[0], true);
        if (byName.Count > 1) problems.Add(Format(CliStrings.Cli_PrinterAmbiguous, wanted, Entries(byName)));
        else if (printers.Count == 0) problems.Add(Format(CliStrings.Cli_PrinterUnknownNoPrinters, wanted));
        else problems.Add(Format(CliStrings.Cli_PrinterUnknown, wanted, Entries(printers)));
        return (null, true);

        static string Entries(IEnumerable<PrinterDefinition> list) =>
            string.Join(CliStrings.Cli_ListSeparator, list.Select(p => Format(CliStrings.Cli_PrinterEntry, p.Name, p.Id)));
    }

    /// <summary>„Fehler: Es wurde nichts gedruckt:“, darunter jeder Fehler eingerückt; bei Eingaben der Hinweis auf <c>--var</c>.</summary>
    internal static void WriteErrorList(CliContext context, string header, IReadOnlyList<DataError> errors, LabelDocument document)
    {
        context.Error.WriteLine(Format(CliStrings.Cli_Error, header));
        foreach (var error in errors) WriteIndented(context, error.Message);
        bool aboutPrompt = errors.Any(e => e.VariableName is { } name && Find(document, name) is PromptVariable);
        if (aboutPrompt) context.Error.WriteLine(Format(CliStrings.Cli_Note, CliStrings.Cli_VarHint));
    }

    /// <summary>Eine Meldung nach stderr; weitere Zeilen (z. B. die Fehlerliste des Druckdienstes) eingerückt darunter.</summary>
    internal static void WriteError(CliContext context, string message)
    {
        var lines = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        context.Error.WriteLine(Format(CliStrings.Cli_Error, lines[0]));
        foreach (var line in lines.Skip(1)) WriteIndented(context, line);
    }

    private static void WriteIndented(CliContext context, string message)
    {
        foreach (var line in message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            if (line.Length > 0) context.Error.WriteLine(Indent + line);
    }

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
