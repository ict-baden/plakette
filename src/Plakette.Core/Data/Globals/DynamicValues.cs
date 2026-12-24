// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Plakette.Core.Data;

/// <summary>
/// Dynamischer Wert (Kapitel 14 DA-250 … DA-257, DF-586 … DF-590): die zuletzt verwendeten Werte der Variablen mit
/// <see cref="Variable.RememberLastValue"/> in der Datei <c>Name.dvv</c> neben dem Etikett. Ist der Ordner des Etiketts
/// nicht beschreibbar, liegt sie im Ordner <c>Plakette/dynamic-values</c> der lokalen Anwendungsdaten. Nur für gespeicherte
/// Etiketten; je Etikett, kein Ersatz für globale Variablen. Bei einer Vorlage vom Server liegt die Datei nicht neben der
/// Arbeitsdatei, sondern je Server und Datei im Datenordner (<see cref="Library.ServerFiles.ValuesPath"/>).
/// </summary>
/// <remarks>
/// Je Variable eine Zeile, Felder durch Tabulator getrennt: Name, Wert (nur ASCII, andere Zeichen als „?“), Stand der
/// Wiederholung (−1 = Wert verbraucht, der Zähler ist zu Ende), Datum und Uhrzeit des letzten Laufs (<c>yyyy-MM-dd</c>, <c>HH:mm:ss</c>, Ortszeit mit Versatz als
/// sechstes Feld), Wert vollständig (UTF-8); bei einem Zähler mit „Zurücksetzen bei Änderung“ als achtes Feld das Kennzeichen der
/// Datenquelle (<see cref="RememberedValue.ResetSource"/>, Versionen bis 1.6.0 übergehen es). Tabulatoren und Zeilenumbrüche im Wert stehen als
/// <c>&lt;HT&gt;</c>/<c>&lt;CR&gt;</c>/<c>&lt;LF&gt;</c> (Sonderzeichen-Syntax). Beim Lesen gilt der vollständige
/// Wert, sonst der ASCII-Wert. Die Datei ist UTF-8 ohne BOM.
/// </remarks>
public static class DynamicValues
{
    /// <summary>Endung der Datei.</summary>
    public const string Extension = ".dvv";

    /// <summary>Die Datei neben dem Etikett.</summary>
    public static string PathNextTo(string labelPath) => Path.ChangeExtension(Path.GetFullPath(labelPath), Extension);

    /// <summary>Der Ausweichort für ein Etikett, dessen Ordner nicht beschreibbar ist.</summary>
    public static string FallbackPath(string labelPath)
    {
        var full = Path.GetFullPath(labelPath);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant())))[..12].ToLowerInvariant();
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return Path.Combine(root, "Plakette", "dynamic-values", Path.GetFileNameWithoutExtension(full) + "-" + hash + Extension);
    }

    /// <summary>
    /// Wo die Werte des Etiketts liegen: neben ihm und am Ausweichort. Bei einer Vorlage vom Server liegen beide Dateien im Datenordner; die
    /// zweite nimmt den Stand auf, wenn ein anderes Programm die erste nach dem Druck gerade offen hält.
    /// </summary>
    private static (string Next, string Fallback) PathsFor(string labelPath) =>
        Library.ServerFiles.ValuesPath(labelPath) is { } server ? (server, Path.ChangeExtension(server, "2" + Extension)) : (PathNextTo(labelPath), FallbackPath(labelPath));

    /// <summary>Die Datei, in der die Werte des Etiketts stehen sollen (für Meldungen).</summary>
    internal static string FileOf(string labelPath) => PathsFor(labelPath).Next;

    /// <summary>
    /// Liest die gemerkten Werte des Etiketts; fehlt die Datei, leer. Gibt es neben dem Etikett und am Ausweichort eine
    /// (neben dem Etikett ließ sich zeitweise nicht schreiben), gilt je Variable der jüngere Eintrag – sonst bliebe der
    /// Zähler auf dem Stand der nicht beschreibbaren Datei stehen.
    /// </summary>
    public static IReadOnlyDictionary<string, RememberedValue> Read(string labelPath) => Read(labelPath, out _);

    /// <summary>
    /// Wie <see cref="Read(string)"/>; <paramref name="problem"/> sagt, warum die Datei neben dem Etikett oder die am Ausweichort nicht
    /// lesbar war (die Werte sind dann unvollständig); null = alles gelesen. Kurze Sperren sind schon abgewartet.
    /// </summary>
    internal static IReadOnlyDictionary<string, RememberedValue> Read(string labelPath, out Exception? problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(labelPath);
        var (next, fallback) = PathsFor(labelPath);
        return Read(next, fallback, out problem);
    }

    /// <summary>Wie <see cref="Read(string)"/> mit beiden Dateien (Tests: eigener Ausweichort).</summary>
    internal static IReadOnlyDictionary<string, RememberedValue> Read(string next, string fallback) => Read(next, fallback, out _);

    private static Dictionary<string, RememberedValue> Read(string next, string fallback, out Exception? problem)
    {
        // Zuerst der Ausweichort: Geht er währenddessen in der Datei neben dem Etikett auf (Write), stehen seine Werte schon dort
        var (other, otherWritten) = ReadFile(fallback, out var otherProblem);
        var (values, written) = ReadFile(next, out problem);
        problem ??= otherProblem;
        foreach (var (name, value) in other)
        {
            // Zeitpunkt des Auftrags; fehlt er oder ist er gleich, die Schreibzeit der Datei
            if (!values.TryGetValue(name, out var mine)
                || (value.ResetTime is { } time && mine.ResetTime is { } mineTime && time != mineTime ? time > mineTime : otherWritten > written))
                values[name] = value;
        }
        return values;
    }

    private static (Dictionary<string, RememberedValue> Values, DateTime Written) ReadFile(string path, out Exception? problem)
    {
        problem = null;
        try
        {
            // Wartet kurze Sperren ab (Virenscanner, Sicherung, ein anderer Druck schreibt gerade)
            using var reader = new StreamReader(new MemoryStream(Settings.AtomicFile.ReadAllBytes(path)), Encoding.UTF8);
            return (new Dictionary<string, RememberedValue>(Parse(reader.ReadToEnd()), StringComparer.OrdinalIgnoreCase), File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or PathTooLongException)
        {
            // Noch nichts gemerkt
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex;
            Trace.TraceWarning($"Plakette: gemerkte Werte „{path}“ nicht lesbar: {ex.GetType().Name}");
        }
        return (new Dictionary<string, RememberedValue>(StringComparer.OrdinalIgnoreCase), DateTime.MinValue);
    }

    /// <summary>
    /// Schreibt die Werte (ersetzt vorhandene Zeilen derselben Namen, andere bleiben). Gelingt es neben dem Etikett nicht,
    /// am Ausweichort. Liefert den Pfad; null, wenn nirgends geschrieben werden konnte.
    /// </summary>
    /// <remarks>
    /// SEC-032: Lesen, Zusammenführen und Schreiben geschehen unter einer Sperrdatei (parallele Läufe verlieren keine
    /// Aktualisierung); geschrieben wird atomar über eine Temp-Datei, ein Absturz hinterlässt nie eine leere Datei.
    /// Gelingt es neben dem Etikett, geht ein Stand am Ausweichort darin auf und wird entfernt (unter seiner Sperre). Ist die Datei
    /// neben dem Etikett nicht lesbar, wird sie nicht überschrieben (die Stände der übrigen Zähler gingen verloren).
    /// </remarks>
    public static string? Write(string labelPath, IReadOnlyDictionary<string, RememberedValue> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(labelPath);
        var (next, fallback) = PathsFor(labelPath);
        return Write(next, fallback, values);
    }

    /// <summary>Wie <see cref="Write(string, IReadOnlyDictionary{string, RememberedValue})"/> mit beiden Dateien (Tests: eigener Ausweichort).</summary>
    internal static string? Write(string next, string fallback, IReadOnlyDictionary<string, RememberedValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0) return null;
        foreach (var path in new[] { next, fallback })
        {
            try
            {
                using var gate = Settings.FileLock.Acquire(path, LockTimeout);
                using var other = path == next && File.Exists(fallback) ? Settings.FileLock.Acquire(fallback, LockTimeout) : null;
                var merged = Read(next, fallback, out var problem);
                if (path == next && problem is not null) throw new IOException(problem.Message, problem);
                foreach (var (name, value) in values) merged[name] = value;
                Settings.FileLock.Replace(path, new UTF8Encoding(false).GetBytes(Serialize(merged)));
                if (other is not null) Remove(fallback);
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Plakette: gemerkte Werte „{path}“ nicht schreibbar: {ex.GetType().Name}");
            }
        }
        return null;
    }

    private static void Remove(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bleibt sie liegen, gewinnen beim Lesen weiter die jüngeren Einträge
            Trace.TraceWarning($"Plakette: gemerkte Werte „{path}“ nicht entfernt: {ex.GetType().Name}");
        }
    }

    /// <summary>Wie lange auf die Sperre der Datei gewartet wird.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Der Inhalt einer Datei (sortiert nach Namen, deterministisch).</summary>
    public static string Serialize(IReadOnlyDictionary<string, RememberedValue> values)
    {
        var sb = new StringBuilder();
        foreach (var (name, value) in values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
        {
            string full = SpecialCharacters.Encode(value.Value);
            string ascii = new(full.Select(c => c <= '\u007F' ? c : '?').ToArray());
            string date = "", time = "", offset = "";
            if (value.ResetTime is { } t)
            {
                date = t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                time = t.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                offset = t.ToString("zzz", CultureInfo.InvariantCulture);
            }
            sb.Append(name).Append('\t').Append(ascii).Append('\t').Append(CounterValue.Stored(value.Repeat).ToString(CultureInfo.InvariantCulture))
              .Append('\t').Append(date).Append('\t').Append(time).Append('\t').Append(offset).Append('\t').Append(full);
            if (value.ResetSource is { } source) sb.Append('\t').Append(source);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Liest den Inhalt einer Datei; kaputte Zeilen fallen weg.</summary>
    public static IReadOnlyDictionary<string, RememberedValue> Parse(string text)
    {
        var result = new Dictionary<string, RememberedValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var fields = line.Split('\t');
            if (fields.Length < 2 || !Variable.IsValidName(fields[0])) continue;
            string value = SpecialCharacters.Decode(fields.Length >= 7 && fields[6].Length > 0 ? fields[6] : fields[1]);
            int repeat = fields.Length >= 3 && int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? CounterValue.Read(r) : 0;
            DateTimeOffset? reset = null;
            if (fields.Length >= 5 && fields[3].Length > 0)
            {
                string stamp = fields[3] + "T" + (fields[4].Length > 0 ? fields[4] : "00:00:00") + (fields.Length >= 6 ? fields[5] : "");
                if (DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)) reset = parsed;
            }
            string? source = fields.Length >= 8 && fields[7].Length == RememberedValue.MarkLength && fields[7].All(char.IsAsciiHexDigitLower) ? fields[7] : null;
            result[fields[0]] = new RememberedValue(value, repeat, reset, source);
        }
        return result;
    }
}
