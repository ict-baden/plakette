// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Data.Databases;

/// <summary>Auswahl beim Druck für eine Datenbank (Drucken-Seite, Datensatz-Browser, Befehlszeile).</summary>
public sealed class DatabaseSelection
{
    /// <summary>Gewählte Datensätze als Index in den gefilterten und sortierten Datensätzen (0-basiert, in dieser Reihenfolge); null = keine Auswahl.</summary>
    public IReadOnlyList<int>? Rows { get; init; }

    /// <summary>Schlüssel zum Nachschlagen im Suchfeld (<see cref="DatabaseSource.SearchField"/>); null = keiner.</summary>
    public string? Search { get; init; }

    /// <summary>Etiketten je Datensatz, wenn sie beim Druck änderbar sind (<see cref="RecordSelection.CopiesChangeableAtPrint"/>); null = wie eingestellt.</summary>
    public int? Copies { get; init; }

    /// <summary>Gibt es eine Auswahl (Datensätze oder Suche)?</summary>
    public bool HasChoice => Rows is not null || !string.IsNullOrWhiteSpace(Search);
}

/// <summary>Eine geladene Datenbank: die Datensätze (gefiltert, sortiert, unter den Feldnamen) oder der Fehler.</summary>
/// <param name="Source">Die Datenbank des Etiketts.</param>
/// <param name="Records">Die Datensätze; null bei einem Fehler.</param>
/// <param name="Error">Übersetzter Fehler; null = geladen.</param>
/// <param name="ErrorKind">Art des Fehlers.</param>
public sealed record LoadedDatabase(DatabaseSource Source, RecordSet? Records, string? Error, DatabaseErrorKind? ErrorKind);

/// <summary>Die Daten aller Datenbanken eines Etiketts für einen Auftrag (einmal geladen, dann unveränderlich).</summary>
public sealed class DatabaseData
{
    private DatabaseData(IReadOnlyDictionary<string, LoadedDatabase> databases) => Databases = databases;

    /// <summary>Ohne Datenbanken.</summary>
    public static DatabaseData Empty { get; } = new(new Dictionary<string, LoadedDatabase>(StringComparer.OrdinalIgnoreCase));

    /// <summary>Name → geladene Datenbank (ohne Groß-/Kleinschreibung).</summary>
    public IReadOnlyDictionary<string, LoadedDatabase> Databases { get; }

    /// <summary>
    /// Lädt alle Datenbanken des ersten Etiketts. Fehler einer Datenbank halten die anderen nicht auf; sie stehen in
    /// <see cref="LoadedDatabase.Error"/>. Filterwerte und Parameter werden einmal mit <paramref name="values"/> eingesetzt.
    /// </summary>
    /// <param name="document">Das Etikett.</param>
    /// <param name="context">Ordner, Anmeldungen, Grenzen.</param>
    /// <param name="values">Werte der Variablen (erstes Etikett des Auftrags).</param>
    /// <param name="ct">Abbruch.</param>
    /// <param name="limit">Höchstzahl je Datenbank (Vorschau im Designer); null = alle.</param>
    public static DatabaseData Load(LabelDocument document, DatabaseContext context, IReadOnlyDictionary<string, string> values, CancellationToken ct, int? limit = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(values);
        var result = new Dictionary<string, LoadedDatabase>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in document.PrimaryLabel.Databases ?? [])
        {
            if (source is null || string.IsNullOrEmpty(source.Name) || result.ContainsKey(source.Name)) continue;
            ct.ThrowIfCancellationRequested();
            // Verweis auf eine gespeicherte Datenquelle: deren Verbindung gilt (die geladene Datenbank nennt sie)
            var (effective, effectiveContext, _) = context.Effective(source);
            try
            {
                var records = DatabaseReader.Read(effective, effectiveContext, values, limit, ct);
                result[source.Name] = new LoadedDatabase(effective, records, null, null);
            }
            catch (DatabaseException ex)
            {
                result[source.Name] = new LoadedDatabase(effective, null, ex.Message, ex.Kind);
            }
        }
        return new DatabaseData(result);
    }

    /// <summary>Aus schon gelesenen Datensätzen (Tests, Zwischenspeicher der Oberfläche).</summary>
    public static DatabaseData From(IEnumerable<LoadedDatabase> databases)
    {
        var result = new Dictionary<string, LoadedDatabase>(StringComparer.OrdinalIgnoreCase);
        foreach (var database in databases) result.TryAdd(database.Source.Name, database);
        return new DatabaseData(result);
    }
}

/// <summary>Woher ein Etikett seine Datenbankwerte hat (für Vorschau und Datensatz-Browser).</summary>
/// <param name="Records">Datenbank → Index des Datensatzes (in den gefilterten Datensätzen) der Hauptquellen.</param>
/// <param name="Values">Name „Datenbank.Feld“ → Wert.</param>
public sealed record DatabaseLabel(IReadOnlyDictionary<string, int> Records, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Der Plan eines Auftrags mit Datenbanken: welche Etiketten mit welchen Datenbankwerten gedruckt werden.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Hauptquellen sind die Datenbanken, die in keiner Verknüpfung Detail sind. Je Hauptquelle gelten Überspringen,
/// Auswahl (alle, erster, letzter, gewählte, genau einer) bzw. die Auswahl beim Druck (Datensätze oder Suche im Suchfeld)
/// und die Etiketten je Datensatz (Zahl oder Platzhalter, z. B. aus einem Feld; 0 = Datensatz überspringen).</item>
/// <item>Detailquellen (<see cref="DatabaseLink"/>): zu jedem Datensatz der Hauptquelle die Datensätze mit gleichem
/// Schlüssel, je einer ein Etikett (gesammelt: alle auf einem); ohne Treffer bleiben ihre Felder leer.</item>
/// <item>Mehrere Hauptquellen laufen nebeneinander (Etikett i nimmt je Quelle ihr Etikett i); die kleinste Zahl gewinnt.
/// „Gleicher Datensatz für den ganzen Auftrag“ bestimmt die Menge nicht.</item>
/// <item>Datensätze sammeln: mehrere Datensätze in einem Etikett, je Feld die Werte mit Trennzeichen; höchstens
/// <see cref="CollectRecords.Limit"/> je Etikett, mit „über mehrere Etiketten“ geht es auf dem nächsten weiter.</item>
/// </list>
/// Fehler (Datenbank nicht geladen, keine Datensätze, Überspringen zu groß, Auswahl fehlt, Kopien ungültig) stehen in
/// <see cref="Errors"/> und verhindern den Druck.
/// </remarks>
public sealed class DatabaseJob
{
    private readonly List<DatabaseLabel> _labels;
    private readonly DatabaseLabel? _fixed;

    private DatabaseJob(DatabaseData data, List<DatabaseLabel> labels, DatabaseLabel? fixedValues, bool drives, List<DataError> errors)
    {
        Data = data;
        _labels = labels;
        _fixed = fixedValues;
        DrivesQuantity = drives;
        Errors = errors;
    }

    /// <summary>Die geladenen Daten.</summary>
    public DatabaseData Data { get; }

    /// <summary>Bestimmen die Datenbanken die Zahl der Etiketten (sonst gilt die Menge des Auftrags)?</summary>
    public bool DrivesQuantity { get; }

    /// <summary>Zahl der Etiketten aus den Datenbanken (nur wenn <see cref="DrivesQuantity"/>; sonst 0).</summary>
    public int LabelCount => DrivesQuantity ? _labels.Count : 0;

    /// <summary>Fehler, die den Druck verhindern (übersetzt, an der Datenbank).</summary>
    public IReadOnlyList<DataError> Errors { get; }

    /// <summary>Die Werte für Etikett <paramref name="index"/>; null, wenn es das Etikett nicht gibt.</summary>
    public DatabaseLabel? Label(int index)
    {
        if (!DrivesQuantity) return _fixed;
        return index >= 0 && index < _labels.Count ? _labels[index] : null;
    }

    /// <summary>Ändern sich die Werte von Etikett zu Etikett?</summary>
    public bool VariesByIndex => DrivesQuantity && _labels.Count > 1;

    /// <summary>Ohne Datenbanken.</summary>
    public static DatabaseJob None { get; } = new(DatabaseData.Empty, [], null, false, []);

    /// <summary>
    /// Lädt die Datenbanken und baut den Plan: Filterwerte, Parameter und Kopien je Datensatz bekommen die Werte der
    /// Variablen des ersten Etiketts (Eingaben, Zählerstart, Datum zum Zeitpunkt der Uhr). Ohne Datenbanken <see cref="None"/>.
    /// </summary>
    public static DatabaseJob Load(LabelDocument document, DatabaseContext context, IReadOnlyDictionary<string, string> promptValues,
        IReadOnlyDictionary<string, long> counterStarts, IClock clock, IReadOnlyDictionary<string, DatabaseSelection>? selections, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!HasDatabases(document)) return None;
        var values = VariableValues(document, promptValues, counterStarts, clock);
        var data = DatabaseData.Load(document, context, values, ct);
        return Build(document, data, values, selections);
    }

    /// <summary>
    /// Ein Plan für den Entwurf, solange die Datenbanken nicht geladen sind (oder nicht geöffnet werden sollen): jedes
    /// Feld zeigt seinen Platzhalter (z. B. „{Artikel.Name}“) als Text, ohne Fehler; die Menge bestimmt er nicht.
    /// </summary>
    public static DatabaseJob Placeholders(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var records = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in document.PrimaryLabel.Databases ?? [])
        {
            if (source is null || string.IsNullOrEmpty(source.Name)) continue;
            records.TryAdd(source.Name, -1);
            foreach (var field in SqlQueryBuilder.AllFields(source))
            {
                var name = source.Name + "." + field.Name;
                values.TryAdd(name, Template.Placeholder(name));
            }
        }
        return new DatabaseJob(DatabaseData.Empty, [], new DatabaseLabel(records, values), false, []);
    }

    /// <summary>Hat das erste Etikett Datenbanken?</summary>
    public static bool HasDatabases(LabelDocument document) => (document?.PrimaryLabel.Databases ?? []).Any(d => d is not null);

    /// <summary>Die Werte der Variablen für Etikett 1 (ohne Datenbankfelder).</summary>
    public static IReadOnlyDictionary<string, string> VariableValues(LabelDocument document, IReadOnlyDictionary<string, string> promptValues,
        IReadOnlyDictionary<string, long> counterStarts, IClock clock) =>
        new LabelDataEngine(document, promptValues, counterStarts, clock, None).Resolve(0).Values;

    /// <summary>Baut den Plan aus den geladenen Daten.</summary>
    /// <param name="document">Das Etikett (Datenbanken und Verknüpfungen des ersten Etiketts).</param>
    /// <param name="data">Die geladenen Datensätze.</param>
    /// <param name="values">Werte der Variablen (für Kopien je Datensatz mit Platzhaltern).</param>
    /// <param name="selections">Auswahl beim Druck je Datenbank (Name ohne Groß-/Kleinschreibung); null = keine.</param>
    public static DatabaseJob Build(LabelDocument document, DatabaseData data, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, DatabaseSelection>? selections)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(values);
        var label = document.PrimaryLabel;
        var errors = new List<DataError>();
        var sources = (label.Databases ?? []).Where(d => d is not null && !string.IsNullOrEmpty(d.Name))
            .GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        if (sources.Count == 0) return None;

        var links = (label.DatabaseLinks ?? []).Where(l => l is not null
            && sources.Any(s => string.Equals(s.Name, l.Master, StringComparison.OrdinalIgnoreCase))
            && sources.Any(s => string.Equals(s.Name, l.Detail, StringComparison.OrdinalIgnoreCase))
            && !string.Equals(l.Master, l.Detail, StringComparison.OrdinalIgnoreCase)).ToList();
        var detailNames = new HashSet<string>(links.Select(l => l.Detail), StringComparer.OrdinalIgnoreCase);

        foreach (var source in sources)
        {
            if (!data.Databases.TryGetValue(source.Name, out var loaded))
                errors.Add(Error(source, Format(DatabaseStrings.Database_Error_NotOpened, source.Name)));
            else if (loaded.Error is { } message)
                errors.Add(Error(source, Format(DatabaseStrings.Database_Error_Source, source.Name, message)));
        }
        if (errors.Count > 0) return new DatabaseJob(data, [], null, false, errors);

        var roots = sources.Where(s => !detailNames.Contains(s.Name)).ToList();
        if (roots.Count == 0)
        {
            // Nur Kreise aus Verknüpfungen: ohne Hauptquelle lässt sich nichts drucken
            errors.Add(new DataError(null, null, DatabaseStrings.Database_Error_LinkCycle));
            return new DatabaseJob(data, [], null, false, errors);
        }

        var driving = new List<List<DatabaseLabel>>();
        var fixedParts = new List<DatabaseLabel>();
        foreach (var root in roots)
        {
            var records = data.Databases[root.Name].Records!;
            var selection = selections is not null && selections.TryGetValue(root.Name, out var s) ? s : null;
            var rows = SelectRows(root, records, selection, errors);
            if (rows is null) continue;
            var settings = root.Records ?? new RecordSelection();
            if (settings.SameRecordForJob)
            {
                var expanded = Expand(root, records, rows.Take(1).ToList(), data, links, sources, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                fixedParts.Add(expanded.FirstOrDefault() ?? Blank(root, rows.FirstOrDefault()));
                continue;
            }
            var labels = new List<DatabaseLabel>();
            var groups = Groups(settings.Collect, rows);
            foreach (var group in groups)
            {
                int copies = Copies(root, records, group[0], selection, values, errors);
                if (copies <= 0) continue;
                var expanded = Expand(root, records, group, data, links, sources, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                foreach (var entry in expanded)
                {
                    for (int c = 0; c < copies; c++) labels.Add(entry);
                    if (labels.Count > Zpl.ZplWriter.MaxQuantity)
                    {
                        errors.Add(Error(root, Format(DatabaseStrings.Database_Error_TooManyLabels, root.Name, Zpl.ZplWriter.MaxQuantity)));
                        return new DatabaseJob(data, [], null, false, errors);
                    }
                }
            }
            driving.Add(labels);
        }
        if (errors.Count > 0) return new DatabaseJob(data, [], null, false, errors);

        var fixedValues = Merge(fixedParts);
        if (driving.Count == 0) return new DatabaseJob(data, [], fixedValues, false, errors);

        int count = driving.Min(l => l.Count);
        if (count == 0)
        {
            errors.Add(new DataError(null, null, DatabaseStrings.Database_Error_NoLabels));
            return new DatabaseJob(data, [], null, false, errors);
        }
        var result = new List<DatabaseLabel>(count);
        for (int i = 0; i < count; i++)
        {
            var parts = new List<DatabaseLabel>(driving.Count + fixedParts.Count);
            parts.AddRange(fixedParts);
            foreach (var list in driving) parts.Add(list[i]);
            result.Add(parts.Count == 1 ? parts[0] : Merge(parts));
        }
        return new DatabaseJob(data, result, null, true, errors);
    }

    /// <summary>
    /// Die Datensätze einer Hauptquelle: Auswahl beim Druck (Datensätze oder Suche) vor der Einstellung; sonst
    /// Überspringen und Modus. Null bei einem Fehler (steht in <paramref name="errors"/>).
    /// </summary>
    internal static List<int>? SelectRows(DatabaseSource source, RecordSet records, DatabaseSelection? selection, List<DataError> errors)
    {
        var settings = source.Records ?? new RecordSelection();
        if (records.Count == 0)
        {
            errors.Add(Error(source, Format(DatabaseStrings.Database_Error_NoRecords, source.Name)));
            return null;
        }
        List<int>? rows = null;
        if (selection?.Search is { } key && !string.IsNullOrWhiteSpace(key))
        {
            rows = Search(source, records, key);
            if (rows.Count == 0)
            {
                errors.Add(Error(source, Format(DatabaseStrings.Database_Error_SearchNotFound, source.Name, key.Trim(), source.SearchField ?? "")));
                return null;
            }
        }
        if (selection?.Rows is { } chosen)
        {
            var valid = chosen.Where(i => i >= 0 && i < records.Count).Distinct().ToList();
            rows = rows is null ? valid : rows.Intersect(valid).ToList();
        }
        if (rows is not null)
        {
            if (rows.Count == 0)
            {
                errors.Add(Error(source, Format(DatabaseStrings.Database_Error_NoneSelected, source.Name)));
                return null;
            }
            if (settings.Mode == RecordSelectionMode.SingleSelected && rows.Count != 1)
            {
                errors.Add(Error(source, Format(DatabaseStrings.Database_Error_SingleSelected, source.Name, rows.Count)));
                return null;
            }
            return rows;
        }

        if (settings.Skip >= records.Count)
        {
            errors.Add(Error(source, Format(DatabaseStrings.Database_Error_SkipTooLarge, source.Name, settings.Skip, records.Count)));
            return null;
        }
        var all = Enumerable.Range(settings.Skip, records.Count - settings.Skip).ToList();
        switch (settings.Mode)
        {
            case RecordSelectionMode.First:
                return all.Take(1).ToList();
            case RecordSelectionMode.Last:
                return all.TakeLast(1).ToList();
            case RecordSelectionMode.Selected or RecordSelectionMode.SingleSelected:
                errors.Add(Error(source, Format(DatabaseStrings.Database_Error_SelectAtPrint, source.Name)));
                return null;
            default:
                return all;
        }
    }

    /// <summary>Datensätze, deren Suchfeld den Schlüssel hat (ohne Leerraum am Rand, ohne Groß-/Kleinschreibung); ohne Suchfeld leer.</summary>
    public static List<int> Search(DatabaseSource source, RecordSet records, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(records);
        var result = new List<int>();
        int column = records.IndexOf(source.SearchField);
        if (column < 0) return result;
        var wanted = (key ?? "").Trim();
        for (int i = 0; i < records.Count; i++)
            if (string.Equals((records.Value(i, column) ?? "").Trim(), wanted, StringComparison.OrdinalIgnoreCase)) result.Add(i);
        return result;
    }

    /// <summary>Gruppen von Datensätzen je Etikett (ohne Sammeln: je Datensatz eine).</summary>
    private static List<List<int>> Groups(CollectRecords? collect, List<int> rows)
    {
        if (collect is null) return rows.Select(r => new List<int> { r }).ToList();
        int size = collect.Limit is > 0 and var limit ? limit : int.MaxValue;
        if (!collect.SpanLabels) return [rows.Take(size).ToList()];
        var groups = new List<List<int>>();
        for (int i = 0; i < rows.Count; i += Math.Min(size, rows.Count)) groups.Add(rows.Skip(i).Take(size).ToList());
        return groups;
    }

    /// <summary>Etiketten je Datensatz: Auswahl beim Druck, sonst die Einstellung mit Werten des Datensatzes und der Variablen.</summary>
    private static int Copies(DatabaseSource source, RecordSet records, int row, DatabaseSelection? selection, IReadOnlyDictionary<string, string> values, List<DataError> errors)
    {
        var settings = source.Records ?? new RecordSelection();
        if (settings.CopiesChangeableAtPrint && selection?.Copies is { } chosen) return Math.Max(0, chosen);
        var template = Template.Parse(string.IsNullOrWhiteSpace(settings.CopiesPerRecord) ? "1" : settings.CopiesPerRecord);
        var scope = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < records.Columns.Count; c++) scope[source.Name + "." + records.Columns[c]] = records.Value(row, c) ?? "";
        string text;
        try
        {
            text = template.Render(scope).Trim();
        }
        catch (TemplateException ex)
        {
            AddOnce(errors, Error(source, Format(DatabaseStrings.Database_Error_CopiesTemplate, source.Name, ex.Message)));
            return 0;
        }
        if (text.Length == 0) return 0;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies) && copies >= 0 && copies <= Zpl.ZplWriter.MaxQuantity)
            return copies;
        if (BasicFunctions.TryNumber(text, CultureInfo.CurrentCulture, out var number) && number == decimal.Truncate(number) && number >= 0 && number <= Zpl.ZplWriter.MaxQuantity)
            return (int)number;
        errors.Add(Error(source, Format(DatabaseStrings.Database_Error_CopiesInvalid, source.Name, text, row + 1, Zpl.ZplWriter.MaxQuantity)));
        return 0;
    }

    /// <summary>
    /// Die Etiketten zu einer Gruppe von Datensätzen der Quelle, mit ihren Detailquellen (rekursiv, Kreise ausgeschlossen).
    /// Mehrere Detailquellen ergeben alle Kombinationen.
    /// </summary>
    private static List<DatabaseLabel> Expand(DatabaseSource source, RecordSet records, List<int> group, DatabaseData data,
        List<DatabaseLink> links, List<DatabaseSource> sources, HashSet<string> visiting)
    {
        var own = Values(source, records, group);
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [source.Name] = group.Count > 0 ? group[0] : -1 };
        var results = new List<DatabaseLabel> { new(indices, own) };
        if (!visiting.Add(source.Name)) return results;
        foreach (var link in links.Where(l => string.Equals(l.Master, source.Name, StringComparison.OrdinalIgnoreCase)))
        {
            var detail = sources.First(s => string.Equals(s.Name, link.Detail, StringComparison.OrdinalIgnoreCase));
            if (visiting.Contains(detail.Name)) continue;
            var detailRecords = data.Databases[detail.Name].Records!;
            int masterColumn = records.IndexOf(link.MasterField);
            int detailColumn = detailRecords.IndexOf(link.DetailField);
            var key = group.Count > 0 && masterColumn >= 0 ? records.Value(group[0], masterColumn) : null;
            var matches = new List<int>();
            if (key is not null && detailColumn >= 0)
                for (int i = 0; i < detailRecords.Count; i++)
                    if (SameKey(key, detailRecords.Value(i, detailColumn))) matches.Add(i);
            List<DatabaseLabel> detailLabels;
            if (matches.Count == 0) detailLabels = [Blank(detail, null, detailRecords)];
            else if (detail.Records?.Collect is { } collect) detailLabels = Groups(collect, matches).SelectMany(g => Expand(detail, detailRecords, g, data, links, sources, new HashSet<string>(visiting, StringComparer.OrdinalIgnoreCase))).ToList();
            else detailLabels = matches.SelectMany(m => Expand(detail, detailRecords, [m], data, links, sources, new HashSet<string>(visiting, StringComparer.OrdinalIgnoreCase))).ToList();
            results = results.SelectMany(r => detailLabels.Select(d => Merge([r, d]))).ToList();
        }
        return results;
    }

    /// <summary>Gleiche Schlüssel: als Zahl, wenn beide Zahlen sind, sonst Text ohne Leerraum am Rand und ohne Groß-/Kleinschreibung.</summary>
    internal static bool SameKey(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var x = a.Trim();
        var y = b.Trim();
        if (decimal.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && decimal.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            return m == n;
        return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Werte „Datenbank.Feld“ einer Gruppe; mehrere Datensätze (Sammeln) mit dem Trennzeichen verbunden.</summary>
    private static Dictionary<string, string> Values(DatabaseSource source, RecordSet records, List<int> group)
    {
        var delimiter = source.Records?.Collect?.Delimiter ?? ", ";
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < records.Columns.Count; c++)
        {
            var name = source.Name + "." + records.Columns[c];
            values[name] = group.Count == 1 ? records.Value(group[0], c) ?? "" : string.Join(delimiter, group.Select(r => records.Value(r, c) ?? ""));
        }
        return values;
    }

    /// <summary>Leere Werte für alle Felder (Detailquelle ohne Treffer).</summary>
    private static DatabaseLabel Blank(DatabaseSource source, int? row, RecordSet? records = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var names = records?.Columns ?? (IReadOnlyList<string>)SqlQueryBuilder.AllFields(source).Where(f => f.Include).Select(f => f.Name).ToList();
        foreach (var name in names) values[source.Name + "." + name] = "";
        return new DatabaseLabel(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [source.Name] = row ?? -1 }, values);
    }

    private static DatabaseLabel Merge(IReadOnlyList<DatabaseLabel> parts)
    {
        var records = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            foreach (var (name, index) in part.Records) records.TryAdd(name, index);
            foreach (var (name, value) in part.Values) values.TryAdd(name, value);
        }
        return new DatabaseLabel(records, values);
    }

    private static DataError Error(DatabaseSource source, string message) => new(source.Name, null, message);

    private static void AddOnce(List<DataError> errors, DataError error)
    {
        if (!errors.Any(e => e.Message == error.Message)) errors.Add(error);
    }

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
