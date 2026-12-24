// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Plakette.Core.Extensibility;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Secrets;

namespace Plakette.Core.Production;

/// <summary>Fehler am Druckprotokoll, an der Freigabeliste oder am Archiv (übersetzte Meldung).</summary>
public sealed class ProductionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Ergebnis von <see cref="ProductionLog.Verify(CancellationToken)"/>.</summary>
/// <param name="Valid">Kette lückenlos und unverändert.</param>
/// <param name="Entries">Geprüfte Einträge.</param>
/// <param name="Files">Geprüfte Dateien.</param>
/// <param name="LastSequence">Laufende Nummer des letzten Eintrags (0 = leer).</param>
/// <param name="LastHash">Kontrollwert des letzten Eintrags (notieren bzw. nach außen geben: so fällt auch ein abgeschnittenes Ende auf).</param>
/// <param name="Problem">Erster Fehler (übersetzt) mit Datei und Zeile; null = gültig.</param>
public sealed record LogVerification(bool Valid, long Entries, int Files, long LastSequence, string LastHash, string? Problem)
{
    /// <summary>Einträge ohne Schlüssel (SHA-256 wie vor SEC-020): wer Schreibrecht hat, kann sie samt Kette neu berechnen.</summary>
    public long UnkeyedEntries { get; init; }

    /// <summary>
    /// Einträge mit dem Schlüssel eines anderen Kontos (gemeinsames Protokoll mehrerer Benutzer) oder ohne lesbaren
    /// Schlüssel: Verkettung und Nummern geprüft, ihr HMAC aber nicht.
    /// </summary>
    public long UnverifiedEntries { get; init; }

    /// <summary>Wurde jeder Eintrag mit dem Schlüssel dieses Kontos geprüft?</summary>
    public bool FullyVerified => Valid && UnkeyedEntries == 0 && UnverifiedEntries == 0;
}

/// <summary>
/// Verkettetes Druckprotokoll (Kapitel 14 IC-587, IC-619, SE-223): je Monat eine Datei <c>druckprotokoll-JJJJ-MM.jsonl</c>
/// im Ordner des Protokolls, je Zeile ein Eintrag <c>{"prev":"…","kid":"…","mac":"…","entry":{…}}</c>. <c>mac</c> =
/// HMAC-SHA256 mit dem Schlüssel des Protokolls über <c>prev</c>, einen Zeilenwechsel und den Text von <c>entry</c> genau
/// so, wie er in der Datei steht; <c>kid</c> nennt den Schlüssel. Der erste Eintrag hat <c>prev</c> = 64 × „0“. Die Kette
/// läuft über die Monatsdateien hinweg; die laufende Nummer zählt lückenlos. Zeilen älterer Fassungen (<c>"hash"</c> =
/// SHA-256 ohne Schlüssel) bleiben lesbar und werden als „ohne Schlüssel“ gezählt.
/// </summary>
/// <remarks>
/// <para>SEC-020: Der Schlüssel liegt nicht in der Datei, sondern im geschützten Geheimnisspeicher des Kontos (Windows
/// DPAPI, Schlüsselbund) und entsteht beim ersten Eintrag. Wer nur die Datei ändert und die Kette mit SHA-256 neu
/// berechnet, fällt auf; ebenso Zeilen ohne Schlüssel nach dem ersten mit Schlüssel. Grenze: Das Konto, das das Protokoll
/// schreibt, kann seinen eigenen Schlüssel lesen – gegen einen entschlossenen Bediener mit diesem Konto helfen nur ein
/// eigenes Dienstkonto für den Druck und der regelmäßig nach außen gegebene Kontrollwert
/// (<see cref="Verify(string?, CancellationToken)"/>).</para>
/// <para>Schreiben unter einer Sperrdatei (mehrere Prozesse: Oberfläche, Dienst, Befehlszeile). Ändert jemand eine Zeile,
/// löscht oder vertauscht Einträge, meldet <see cref="Verify(CancellationToken)"/> die Stelle. Ein abgeschnittenes Ende
/// erkennt nur, wer einen späteren Kontrollwert kennt.</para>
/// </remarks>
public sealed partial class ProductionLog
{
    /// <summary>Anfang der Dateinamen.</summary>
    public const string FilePrefix = "druckprotokoll-";

    /// <summary>Endung der Dateien.</summary>
    public const string FileExtension = ".jsonl";

    /// <summary>Modul im Geheimnisspeicher für die Schlüssel der Produktion.</summary>
    public const string SecretModule = "production";

    /// <summary>Anfang des Namens des Schlüssels im Geheimnisspeicher (je Ordner ein Schlüssel, dahinter ein Kürzel des Ordners).</summary>
    public const string LogKeyPrefix = "log-mac-key-";

    /// <summary>Wie lange auf die Sperre gewartet wird.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Vorgänger des ersten Eintrags.</summary>
    public static readonly string Genesis = new('0', 64);

    /// <summary>Größte Länge einer Zeile (Schutz vor kaputten Dateien beim Lesen).</summary>
    internal const int MaxLineBytes = 4 * 1024 * 1024;

    private readonly IModuleSecretStore _secrets;

    /// <summary>Lesen und Schreiben der Einträge (camelCase, Aufzählungen als Text, ohne leere Felder, Umlaute lesbar).</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Mit dem Ordner des Protokolls (wird beim ersten Eintrag angelegt) und dem Geheimnisspeicher für den Schlüssel
    /// (null = <see cref="PlaketteSecrets.Current"/>).
    /// </summary>
    public ProductionLog(string folder, IModuleSecretStore? secrets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Folder = Path.GetFullPath(folder);
        _secrets = secrets ?? PlaketteSecrets.Current;
        KeyName = LogKeyPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Folder.TrimEnd('/', '\\').ToLowerInvariant())), 0, 8);
    }

    /// <summary>Name des Schlüssels dieses Protokolls im Geheimnisspeicher (Modul <see cref="SecretModule"/>).</summary>
    public string KeyName { get; }

    /// <summary>Der Ordner des Protokolls.</summary>
    public string Folder { get; }

    /// <summary>Die Dateien des Protokolls in Reihenfolge (älteste zuerst).</summary>
    public IReadOnlyList<string> Files()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.GetFiles(Folder, FilePrefix + "*" + FileExtension).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Hängt einen Eintrag an: vergibt laufende Nummer und (fehlt sie) Kennung, verkettet ihn mit dem letzten Eintrag.
    /// </summary>
    /// <returns>Der gespeicherte Eintrag.</returns>
    /// <exception cref="ProductionException">Ordner nicht beschreibbar, gesperrt oder das Ende des Protokolls ist beschädigt.</exception>
    public ProductionEvent Append(ProductionEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return WithLock(() =>
        {
            var (sequence, previous, last) = LastEntry();
            var stored = entry with
            {
                Sequence = sequence + 1,
                Id = string.IsNullOrEmpty(entry.Id) ? NewId() : entry.Id,
                Values = Sorted(entry.Values),
                CounterStarts = Sorted(entry.CounterStarts),
            };
            string json = JsonSerializer.Serialize(stored, JsonOptions);
            string line = Line(previous, json, KeyForWriting(stored.Sequence));
            // Nie hinter die Datei des letzten Eintrags zurück: Gelesen und geprüft wird in der Reihenfolge der Monate, und ein
            // Rechner mit leicht nachgehender (oder zurückgestellter) Uhr schriebe nach dem Monatswechsel sonst in den alten Monat –
            // die Kette gälte als manipuliert. Die Zeit im Eintrag bleibt, wie sie ist
            string file = FileFor(stored.Time);
            if (last is not null && MonthFile().IsMatch(Path.GetFileName(last)) && string.CompareOrdinal(Path.GetFileName(last), Path.GetFileName(file)) > 0) file = last;
            try
            {
                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
                var bytes = Encoding.UTF8.GetBytes(line + "\n");
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ProductionException(Format(ProductionStrings.Production_Log_WriteFailed, file, ex.Message), ex);
            }
            return stored;
        });
    }

    /// <summary>Lässt sich anhängen (Ordner beschreibbar, Ende lesbar)? Sonst steht der Grund in <paramref name="problem"/>.</summary>
    public bool CanAppend(out string? problem)
    {
        try
        {
            WithLock(() => LastEntry());
            problem = null;
            return true;
        }
        catch (ProductionException ex)
        {
            problem = ex.Message;
            return false;
        }
    }

    /// <summary>Alle lesbaren Einträge (älteste zuerst), wahlweise ab bzw. bis zu einem Zeitpunkt. Beschädigte Zeilen meldet nur <see cref="Verify(CancellationToken)"/>.</summary>
    public IReadOnlyList<ProductionEvent> Read(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default)
    {
        var result = new List<ProductionEvent>();
        foreach (var file in Files())
        {
            ct.ThrowIfCancellationRequested();
            foreach (var (_, line) in Lines(file))
            {
                if (!TryParse(line, out var row)) continue;
                ProductionEvent? entry;
                try { entry = JsonSerializer.Deserialize<ProductionEvent>(row.Entry, JsonOptions); }
                catch (JsonException) { continue; }
                if (entry is null) continue;
                if (from is { } f && entry.Time < f) continue;
                if (to is { } t && entry.Time > t) continue;
                result.Add(entry);
            }
        }
        return result;
    }

    /// <summary>Der Eintrag mit der Kennung, sonst null.</summary>
    public ProductionEvent? Find(string id) =>
        string.IsNullOrWhiteSpace(id) ? null : Read().LastOrDefault(e => string.Equals(e.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Prüft die ganze Kette (<c>log verify</c>, IC-566, IC-620): jede Zeile lesbar, HMAC (bzw. bei alten Zeilen der Hash)
    /// stimmt, Vorgänger passt, laufende Nummer lückenlos, nach dem ersten Eintrag mit Schlüssel keiner mehr ohne. Hört beim
    /// ersten Fehler auf.
    /// </summary>
    public LogVerification Verify(CancellationToken ct = default) => Verify(null, ct);

    /// <summary>
    /// Wie <see cref="Verify(CancellationToken)"/>; mit <paramref name="expectedHash"/> (ein früher notierter bzw. nach außen
    /// gegebener Kontrollwert) muss dieser Wert in der Kette vorkommen – sonst wurde das Protokoll gekürzt oder ersetzt.
    /// </summary>
    public LogVerification Verify(string? expectedHash, CancellationToken ct = default)
    {
        string previous = Genesis;
        long sequence = 0, entries = 0, unkeyed = 0, unverified = 0;
        bool keyedSeen = false;
        string expected = expectedHash?.Trim().ToLowerInvariant() ?? "";
        bool expectedSeen = expected.Length == 0 || expected == Genesis;
        var key = ReadKey();
        var files = Files();
        foreach (var file in files)
        {
            foreach (var (number, line) in Lines(file))
            {
                ct.ThrowIfCancellationRequested();
                string where = Format(ProductionStrings.Production_Log_Where, Path.GetFileName(file), number);
                if (!TryParse(line, out var row))
                    return Broken(ProductionStrings.Production_Log_LineUnreadable);
                if (!string.Equals(row.Previous, previous, StringComparison.Ordinal))
                    return Broken(ProductionStrings.Production_Log_ChainBroken);
                long current;
                try
                {
                    using var document = JsonDocument.Parse(row.Entry);
                    current = document.RootElement.TryGetProperty("sequence", out var s) && s.TryGetInt64(out var n) ? n : -1;
                }
                catch (JsonException)
                {
                    return Broken(ProductionStrings.Production_Log_LineUnreadable);
                }
                if (row.KeyId is null)
                {
                    // Ohne Schlüssel: nur vor dem ersten Eintrag mit Schlüssel und vor dem Beginn des eigenen Schlüssels gültig
                    if (keyedSeen || (key is not null && current >= key.Start))
                        return Broken(ProductionStrings.Production_Log_KeyDowngrade);
                    if (!string.Equals(row.Hash, Hash(row.Previous, row.Entry), StringComparison.Ordinal))
                        return Broken(ProductionStrings.Production_Log_HashMismatch);
                    unkeyed++;
                }
                else
                {
                    keyedSeen = true;
                    if (key is not null && string.Equals(row.KeyId, key.Id, StringComparison.Ordinal))
                    {
                        if (!string.Equals(row.Hash, Mac(key.Key, row.Previous, row.Entry), StringComparison.Ordinal))
                            return Broken(ProductionStrings.Production_Log_HashMismatch);
                    }
                    else unverified++;
                }
                if (current != sequence + 1)
                    return Broken(Format(ProductionStrings.Production_Log_SequenceGap, sequence + 1, current));
                sequence = current;
                previous = row.Hash;
                entries++;
                if (!expectedSeen && string.Equals(previous, expected, StringComparison.Ordinal)) expectedSeen = true;

                LogVerification Broken(string reason) =>
                    new(false, entries, files.Count, sequence, previous, Format(ProductionStrings.Production_Log_Broken, where, reason))
                    {
                        UnkeyedEntries = unkeyed,
                        UnverifiedEntries = unverified,
                    };
            }
        }
        if (!expectedSeen)
            return new LogVerification(false, entries, files.Count, sequence, previous, Format(ProductionStrings.Production_Log_ExpectedMissing, expected))
            {
                UnkeyedEntries = unkeyed,
                UnverifiedEntries = unverified,
            };
        return new LogVerification(true, entries, files.Count, sequence, previous, null) { UnkeyedEntries = unkeyed, UnverifiedEntries = unverified };
    }

    /// <summary>Neue Kennung (32 Hex-Zeichen).</summary>
    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Hash einer alten Zeile ohne Schlüssel: SHA-256 über Vorgänger, Zeilenwechsel und Eintrag (UTF-8), Hex in Kleinbuchstaben.</summary>
    internal static string Hash(string previous, string entryJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(previous + "\n" + entryJson)));

    /// <summary>HMAC-SHA256 einer Zeile mit dem Schlüssel des Protokolls, Hex in Kleinbuchstaben.</summary>
    internal static string Mac(byte[] key, string previous, string entryJson) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(previous + "\n" + entryJson)));

    private static string Line(string previous, string entryJson, LogKey? key) => key is null
        ? "{\"prev\":\"" + previous + "\",\"hash\":\"" + Hash(previous, entryJson) + "\",\"entry\":" + entryJson + "}"
        : "{\"prev\":\"" + previous + "\",\"kid\":\"" + key.Id + "\",\"mac\":\"" + Mac(key.Key, previous, entryJson) + "\",\"entry\":" + entryJson + "}";

    /// <summary>Eine zerlegte Zeile; <see cref="Hash"/> = HMAC bzw. bei alten Zeilen SHA-256, <see cref="KeyId"/> null = ohne Schlüssel.</summary>
    private readonly record struct Row(string Previous, string Hash, string? KeyId, string Entry);

    /// <summary>Zerlegt eine Zeile; der Eintrag kommt als Text genau aus der Zeile (Grundlage des Hashs).</summary>
    private static bool TryParse(string line, out Row row)
    {
        row = default;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("prev", out var p) || p.ValueKind != JsonValueKind.String) return false;
            if (!root.TryGetProperty("entry", out var e) || e.ValueKind != JsonValueKind.Object) return false;
            string? keyId = null;
            string? hash;
            if (root.TryGetProperty("mac", out var m))
            {
                if (m.ValueKind != JsonValueKind.String || root.TryGetProperty("hash", out _)) return false;
                if (!root.TryGetProperty("kid", out var k) || k.ValueKind != JsonValueKind.String) return false;
                keyId = k.GetString();
                hash = m.GetString();
            }
            else
            {
                if (!root.TryGetProperty("hash", out var h) || h.ValueKind != JsonValueKind.String) return false;
                hash = h.GetString();
            }
            if (p.GetString() is not { } previous || hash is null || keyId is { Length: 0 }) return false;
            row = new Row(previous, hash, keyId, e.GetRawText());
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Der Schlüssel des Protokolls: Bytes, Kennung (16 Hex-Zeichen seines SHA-256), erste laufende Nummer mit ihm.</summary>
    private sealed record LogKey(byte[] Key, string Id, long Start);

    /// <summary>Der Schlüssel aus dem Geheimnisspeicher; null = keiner bzw. nicht lesbar.</summary>
    private LogKey? ReadKey()
    {
        SecretValue? value;
        try { value = _secrets.Get(SecretModule, KeyName); }
        catch (Exception ex) when (ex is SecretStoreException or IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: Schlüssel des Druckprotokolls nicht lesbar ({ex.GetType().Name})");
            return null;
        }
        if (value is null) return null;
        using (value)
        {
            // „v1:<Base64>:<erste laufende Nummer>“
            var parts = value.Use(text => text.ToString()).Split(':');
            if (parts.Length != 3 || parts[0] != "v1"
                || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long start)) return null;
            byte[] key;
            try { key = Convert.FromBase64String(parts[1]); }
            catch (FormatException) { return null; }
            return key.Length < 32 ? null : new LogKey(key, KeyIdOf(key), start);
        }
    }

    /// <summary>
    /// Der Schlüssel zum Schreiben des Eintrags <paramref name="sequence"/>; fehlt er, wird er angelegt (gilt ab diesem
    /// Eintrag). Ist einer gespeichert, aber nicht lesbar, oder lässt sich keiner ablegen: ohne Schlüssel (die Prüfung meldet das).
    /// </summary>
    private LogKey? KeyForWriting(long sequence)
    {
        if (ReadKey() is { } key) return key;
        try
        {
            // Nie einen gespeicherten, aber gerade nicht lesbaren Schlüssel ersetzen – sonst wären alle Einträge davor unprüfbar
            if (_secrets.Contains(SecretModule, KeyName))
            {
                Trace.TraceWarning("Plakette: Schlüssel des Druckprotokolls vorhanden, aber nicht lesbar – Eintrag ohne Schlüssel");
                return null;
            }
            var bytes = RandomNumberGenerator.GetBytes(32);
            var text = "v1:" + Convert.ToBase64String(bytes) + ":" + sequence.ToString(CultureInfo.InvariantCulture);
            CryptographicOperations.ZeroMemory(bytes);
            _secrets.Set(SecretModule, KeyName, text);
            return ReadKey();
        }
        catch (Exception ex) when (ex is SecretStoreException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.TraceWarning($"Plakette: Schlüssel des Druckprotokolls nicht angelegt ({ex.GetType().Name}) – Eintrag ohne Schlüssel");
            return null;
        }
    }

    private static string KeyIdOf(byte[] key) => Convert.ToHexStringLower(SHA256.HashData(key), 0, 8);

    /// <summary>Die Zeilen einer Datei mit Nummer (ab 1); leere Zeilen werden übergangen.</summary>
    private static IEnumerable<(int Number, string Line)> Lines(string file)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(file, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProductionException(Format(ProductionStrings.Production_Log_ReadFailed, file, ex.Message), ex);
        }
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Length > 0) yield return (i + 1, lines[i]);
    }

    /// <summary>Laufende Nummer, Kontrollwert und Datei des letzten Eintrags (0, <see cref="Genesis"/> und null bei leerem Protokoll).</summary>
    private (long Sequence, string Hash, string? File) LastEntry()
    {
        foreach (var file in Files().Reverse())
        {
            var line = LastLine(file);
            if (line is null) continue;
            if (!TryParse(line, out var row))
                throw new ProductionException(Format(ProductionStrings.Production_Log_TailBroken, file));
            try
            {
                using var document = JsonDocument.Parse(row.Entry);
                if (document.RootElement.TryGetProperty("sequence", out var s) && s.TryGetInt64(out var n)) return (n, row.Hash, file);
            }
            catch (JsonException)
            {
            }
            throw new ProductionException(Format(ProductionStrings.Production_Log_TailBroken, file));
        }
        return (0, Genesis, null);
    }

    /// <summary>Die letzte nicht leere Zeile einer Datei, von hinten gelesen; null = leer.</summary>
    private static string? LastLine(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long end = stream.Length;
            // Zeilenwechsel am Ende übergehen
            var one = new byte[1];
            while (end > 0)
            {
                stream.Position = end - 1;
                stream.ReadExactly(one);
                if (one[0] is not ((byte)'\n' or (byte)'\r')) break;
                end--;
            }
            if (end == 0) return null;
            long start = end;
            var buffer = new byte[8192];
            while (start > 0)
            {
                int count = (int)Math.Min(buffer.Length, start);
                stream.Position = start - count;
                stream.ReadExactly(buffer, 0, count);
                int newline = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count);
                if (newline >= 0)
                {
                    start = start - count + newline + 1;
                    break;
                }
                start -= count;
                if (end - start > MaxLineBytes) throw new ProductionException(Format(ProductionStrings.Production_Log_TailBroken, file));
            }
            var line = new byte[end - start];
            stream.Position = start;
            stream.ReadExactly(line);
            return Encoding.UTF8.GetString(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProductionException(Format(ProductionStrings.Production_Log_ReadFailed, file, ex.Message), ex);
        }
    }

    /// <summary>Der Name einer Monatsdatei, die Plakette selbst anlegt.</summary>
    [GeneratedRegex(@"^druckprotokoll-\d{4}-\d{2}\.jsonl\z", RegexOptions.CultureInvariant)]
    private static partial Regex MonthFile();

    private string FileFor(DateTimeOffset time) =>
        Path.Combine(Folder, FilePrefix + time.ToString("yyyy-MM", CultureInfo.InvariantCulture) + FileExtension);

    /// <summary>Führt <paramref name="action"/> unter der Sperrdatei des Ordners aus (andere Prozesse warten bis <see cref="LockTimeout"/>).</summary>
    internal T WithLock<T>(Func<T> action)
    {
        try
        {
            Directory.CreateDirectory(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ProductionException(Format(ProductionStrings.Production_Log_FolderFailed, Folder, ex.Message), ex);
        }
        string lockPath = Path.Combine(Folder, "protokoll.lock");
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            FileStream? gate = null;
            try
            {
                gate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (stopwatch.Elapsed < LockTimeout)
            {
                Thread.Sleep(25);
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ProductionException(Format(ProductionStrings.Production_Log_Locked, Folder), ex);
            }
            using (gate)
            {
                return action();
            }
        }
    }

    private static IReadOnlyDictionary<string, T>? Sorted<T>(IReadOnlyDictionary<string, T>? values) =>
        values is null ? null : new SortedDictionary<string, T>(values.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal), StringComparer.Ordinal);

    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
