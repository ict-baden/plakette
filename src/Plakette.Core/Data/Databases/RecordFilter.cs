// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Plakette.Core.Resources;

namespace Plakette.Core.Data.Databases;

/// <summary>
/// Filter und Sortierung im Speicher für Dateien (CSV, Excel, dBASE) – mit derselben Bedeutung wie die SQL-Abfrage: Zahlen-
/// und Datumsfelder vergleichen als Zahl bzw. Datum, Text ohne Groß-/Kleinschreibung in der Kultur, LIKE mit „%“ und „_“,
/// „leer“ heißt fehlend oder leerer Text.
/// </summary>
public static class RecordFilter
{
    /// <summary>Filtert und sortiert die Datensätze (Spalten = Feldnamen, siehe <see cref="RecordSet.Project"/>).</summary>
    /// <exception cref="DatabaseException">Filterwert mit unbekanntem Platzhalter oder unpassend zum Datentyp.</exception>
    public static RecordSet Apply(RecordSet records, DatabaseSource source, IReadOnlyDictionary<string, string> values, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(source);
        var fields = SqlQueryBuilder.AllFields(source);
        IEnumerable<int> rows = Enumerable.Range(0, records.Count);
        if (source.Filter is { } filter && !SqlQueryBuilder.IsEmpty(filter))
        {
            var test = Compile(filter, records, fields, values, culture);
            try
            {
                rows = rows.Where(test).ToList();
            }
            catch (RegexMatchTimeoutException ex)
            {
                // SEC-030: ein LIKE, das zu lange rechnet, ist ein Fehler der Datenbank (sonst ginge er am Fang der Aufrufer vorbei)
                throw new DatabaseException(DatabaseErrorKind.Timeout, string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Error_FilterTimeout, source.Name), ex);
            }
        }
        var order = (source.Sort ?? []).Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Field)).ToList();
        if (order.Count > 0)
        {
            var keys = order.Select(s => (Column: records.IndexOf(s.Field), s.Descending, Field: fields.FirstOrDefault(f => string.Equals(f.Name, s.Field, StringComparison.OrdinalIgnoreCase)))).ToList();
            var list = rows.ToList();
            // Stabil sortieren: bei Gleichheit bleibt die Reihenfolge der Datei
            var indexed = list.Select((row, position) => (row, position)).ToList();
            indexed.Sort((a, b) =>
            {
                foreach (var key in keys)
                {
                    int c = Compare(records.Value(a.row, key.Column), records.Value(b.row, key.Column), key.Field, culture);
                    if (c != 0) return key.Descending ? -c : c;
                }
                return a.position.CompareTo(b.position);
            });
            rows = indexed.Select(x => x.row);
        }
        return records.Select(rows);
    }

    private static Func<int, bool> Compile(FilterGroup group, RecordSet records, List<DatabaseField> fields, IReadOnlyDictionary<string, string> values, CultureInfo culture)
    {
        var tests = new List<Func<int, bool>>();
        foreach (var condition in group.Conditions ?? [])
            if (condition is not null) tests.Add(Condition(condition, records, fields, values, culture));
        foreach (var child in group.Groups ?? [])
            if (child is not null && !SqlQueryBuilder.IsEmpty(child)) tests.Add(Compile(child, records, fields, values, culture));
        Func<int, bool> body = tests.Count == 0 ? _ => true : group.Logic switch
        {
            FilterLogic.Or => row => tests.Any(t => t(row)),
            FilterLogic.Xor => row => tests.Count(t => t(row)) % 2 == 1,
            _ => row => tests.All(t => t(row)),
        };
        return group.Negate ? row => !body(row) : body;
    }

    private static Func<int, bool> Condition(FilterCondition condition, RecordSet records, List<DatabaseField> fields, IReadOnlyDictionary<string, string> values, CultureInfo culture)
    {
        int column = records.IndexOf(condition.Field);
        var field = fields.FirstOrDefault(f => string.Equals(f.Name, condition.Field, StringComparison.OrdinalIgnoreCase));
        switch (condition.Operator)
        {
            case FilterOperator.IsEmpty:
                return row => string.IsNullOrEmpty(records.Value(row, column));
            case FilterOperator.IsNotEmpty:
                return row => !string.IsNullOrEmpty(records.Value(row, column));
        }
        var text = SqlQueryBuilder.Render(condition.Value, values, condition.Field ?? "");
        if (condition.Operator == FilterOperator.Like)
        {
            var regex = LikePattern(text);
            return row => records.Value(row, column) is { } value && regex.IsMatch(value);
        }
        // Der Wert muss zum Datentyp passen (wie beim Parameter einer SQL-Abfrage)
        SqlQueryBuilder.Typed(text, field, culture);
        return row =>
        {
            var value = records.Value(row, column);
            if (value is null) return condition.Operator == FilterOperator.NotEqual;
            int c = Compare(value, text, field, culture);
            return condition.Operator switch
            {
                FilterOperator.NotEqual => c != 0,
                FilterOperator.Greater => c > 0,
                FilterOperator.GreaterOrEqual => c >= 0,
                FilterOperator.Less => c < 0,
                FilterOperator.LessOrEqual => c <= 0,
                _ => c == 0,
            };
        };
    }

    /// <summary>LIKE als regulärer Ausdruck: „%“ = beliebig viele, „_“ = ein Zeichen, ohne Groß-/Kleinschreibung.</summary>
    internal static Regex LikePattern(string pattern)
    {
        var sb = new StringBuilder("^");
        foreach (char c in pattern)
        {
            sb.Append(c switch
            {
                '%' => ".*",
                '_' => ".",
                _ => Regex.Escape(c.ToString()),
            });
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    }

    /// <summary>Vergleicht zwei Werte im Datentyp des Felds; fehlende Werte zuerst, Text ohne Groß-/Kleinschreibung.</summary>
    public static int Compare(string? a, string? b, DatabaseField? field, CultureInfo culture)
    {
        if (a is null || b is null) return a is null ? (b is null ? 0 : -1) : 1;
        switch (field?.Type)
        {
            case DatabaseFieldType.Number when TryNumber(a, culture, out var x) && TryNumber(b, culture, out var y):
                return x.CompareTo(y);
            case DatabaseFieldType.Date when TryDate(a, field.DateFormat, culture, out var d) && TryDate(b, field.DateFormat, culture, out var e):
                return d.CompareTo(e);
            case DatabaseFieldType.Boolean when TryBoolean(a, out var p) && TryBoolean(b, out var q):
                return p.CompareTo(q);
        }
        return culture.CompareInfo.Compare(a, b, CompareOptions.IgnoreCase);
    }

    /// <summary>Zahl in der Kultur, sonst invariant.</summary>
    public static bool TryNumber(string text, CultureInfo culture, out decimal value) =>
        BasicFunctions.TryNumber(text, culture, out value);

    /// <summary>Datum mit dem Format des Felds, sonst in der Kultur, sonst ISO 8601.</summary>
    public static bool TryDate(string text, string? format, CultureInfo culture, out DateTime value)
    {
        var t = text.Trim();
        if (!string.IsNullOrEmpty(format) && DateTime.TryParseExact(t, format, culture, DateTimeStyles.AllowWhiteSpaces, out value)) return true;
        return DateTime.TryParse(t, culture, DateTimeStyles.AllowWhiteSpaces, out value)
            || DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out value);
    }

    /// <summary>Wahrheitswert: true/false, wahr/falsch, ja/nein, yes/no, 1/0, x (ohne Groß-/Kleinschreibung).</summary>
    public static bool TryBoolean(string text, out bool value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "true" or "wahr" or "ja" or "yes" or "1" or "x" or "-1" or "y" or "j":
                value = true;
                return true;
            case "false" or "falsch" or "nein" or "no" or "0" or "n" or "":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }
}
