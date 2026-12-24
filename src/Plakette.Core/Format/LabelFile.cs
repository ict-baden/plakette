// SPDX-License-Identifier: MIT
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.Core.Format;

/// <summary>Eine Etikettendatei ließ sich nicht lesen oder schreiben; die Meldung ist in der Sprache der Oberfläche.</summary>
public sealed class LabelFileException : Exception
{
    /// <summary>Mit Meldung.</summary>
    public LabelFileException(string message) : base(message) { }

    /// <summary>Mit Meldung und Ursache.</summary>
    public LabelFileException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Das Dateiformat <c>.plakette</c> (Spezifikation §5): UTF-8-JSON ohne BOM, eingerückt, Eigenschaften in camelCase,
/// Aufzählungen als Text (camelCase), null-Werte weggelassen. Unbekannte Felder bleiben erhalten, fehlende bekommen
/// ihren Standardwert, eine zu neue <see cref="LabelDocument.FormatVersion"/> wird abgelehnt. Nach dem Lesen bringt
/// <see cref="LabelValidator.Normalize"/> alle Werte in gültige Bereiche.
/// </summary>
public static class LabelFile
{
    /// <summary>Dateiendung.</summary>
    public const string Extension = ".plakette";

    /// <summary>
    /// Endet <paramref name="path"/> auf <see cref="Extension"/> (Groß-/Kleinschreibung egal)? Geprüft am vollen Pfad,
    /// denn unter Windows wird aus „a.plakette.“ beim Schreiben „a.plakette“. In eine solche Datei kommt nie ZPL –
    /// weder aus der Befehlszeile noch aus der Oberfläche (Datei-Drucker, „Als ZPL speichern“).
    /// </summary>
    public static bool IsLabelPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var text = path.Trim();
        try
        {
            text = Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Ungültiger Pfad: dann zählt der Text, wie er ist (das Schreiben scheitert ohnehin)
        }
        return Path.GetExtension(text).Equals(Extension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>MIME-Typ.</summary>
    public const string MimeType = "application/x-plakette+json";

    /// <summary>Die JSON-Einstellungen des Formats (auch für Schnappschüsse des Designers).</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            // Gleiche Bytes auf jedem System (Rückgängig-Schnappschüsse, Tests, Versionsverwaltung)
            NewLine = "\n",
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            // Lesen tolerant: Groß-/Kleinschreibung egal, Kommentare und Kommas am Ende erlaubt, „type“ an beliebiger Stelle
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            AllowOutOfOrderMetadataProperties = true,
            // Umlaute und Sonderzeichen lesbar halten; die Datei landet nie in HTML
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // Aufzählungen als Text in camelCase; ein unbekannter Text wird beim Normalisieren zum Standard (§5)
            // Spezifikation 0.3 §5.1: eine unbekannte Druckersprache (Text) bleibt beim Speichern derselbe Text
            Converters = { new PrinterLanguageConverter(), new TolerantEnumConverterFactory() },
            // Standardwerte weglassen: kleine Dateien, Diffs nur bei echten Änderungen (Standards gehören zur Formatversion)
            TypeInfoResolver = CreateResolver(),
        };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// Der Typ-Resolver des Formats (Standardwerte weglassen) mit weiteren Modifiern, z. B. für Schnappschüsse des
    /// Designers ohne Bilddaten.
    /// </summary>
    internal static DefaultJsonTypeInfoResolver CreateResolver(params Action<JsonTypeInfo>[] extra)
    {
        var resolver = new DefaultJsonTypeInfoResolver { Modifiers = { DefaultValues.Order, DefaultValues.Modify, WriteRequiredVersion } };
        foreach (var modifier in extra) resolver.Modifiers.Add(modifier);
        return resolver;
    }

    /// <summary>
    /// Spezifikation 0.3 E1: Jede Schreibstelle (Datei, Zwischenablage, Schnappschüsse, Bibliothek) schreibt als
    /// <c>formatVersion</c> die kleinste nötige Version (<see cref="RequiredVersion"/>), nicht den gelesenen Wert.
    /// </summary>
    private static void WriteRequiredVersion(JsonTypeInfo info)
    {
        if (info.Type != typeof(LabelDocument)) return;
        foreach (var property in info.Properties)
            if (property.Name == "formatVersion") property.Get = owner => RequiredVersion((LabelDocument)owner);
    }

    /// <summary>
    /// Die Formatversion, die <paramref name="document"/> braucht (Spezifikation 0.3 §5.1, Entscheidung E1):
    /// <c>max(2, MinFormatVersion je gebundener Sprache)</c>, gebunden über <c>setup.printer.language</c> und
    /// <c>setup.alternativePrinters[].language</c> jedes Etiketts. Nur cab JScript und Brother QL brauchen 3; Plakette 0.2
    /// lehnt solche Dateien dann ab, statt sie still als ZPL zu drucken. Die Regel steht nur hier.
    /// </summary>
    public static int RequiredVersion(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int version = LabelDocument.BaseFormatVersion;
        foreach (var label in document.Labels ?? [])
        {
            if (label?.Setup is not { } setup) continue;
            if (setup.Printer is { } printer) version = Math.Max(version, Printing.Languages.PrinterLanguageCatalog.MinFormatVersion(printer.Language));
            foreach (var alternative in setup.AlternativePrinters ?? [])
                if (alternative is not null) version = Math.Max(version, Printing.Languages.PrinterLanguageCatalog.MinFormatVersion(alternative.Language));
        }
        return version;
    }

    /// <summary>Liest und normalisiert eine Datei. Jeder Fehler kommt als <see cref="LabelFileException"/> mit Dateiname.</summary>
    public static LabelDocument Load(string path) => Load(path, out _);

    /// <summary>Wie <see cref="Load(string)"/>, dazu die gelesenen Bytes: So gilt ein Prüfwert sicher für genau diesen Inhalt.</summary>
    internal static LabelDocument Load(string path, out byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var name = Path.GetFileName(path);
        try
        {
            bytes = AtomicFile.ReadAllBytes(path);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_LoadFailed, name, FileProblems.Describe(ex)), ex);
        }
        LabelDocument document;
        try
        {
            document = Deserialize(bytes);
        }
        catch (LabelFileException ex)
        {
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_LoadFailed, name, ex.Message), ex);
        }
        // B7: relative Bildpfade gelten zum Ordner der Datei
        Rendering.Images.LabelImages.SetBaseDirectory(document, Path.GetDirectoryName(Path.GetFullPath(path)));
        return document;
    }

    /// <summary>Schreibt atomar (erst Temp-Datei, dann Ersetzen). Fehler als <see cref="LabelFileException"/> mit Dateiname.</summary>
    public static void Save(LabelDocument document, string path)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        // Arbeitsdateien vom Server ändert nur die App über ihren Dienst (SaveServerFile), sonst ginge es an der Sperre dort vorbei
        if (Library.ServerFiles.Contains(path)) throw new LabelFileException(ServerStrings.Server_Save_Internal);
        Write(document, path);
    }

    /// <summary>Wie <see cref="Save"/> für die Arbeitsdatei eines Dokuments vom Server; liefert die geschriebenen Bytes.</summary>
    internal static byte[] SaveServerFile(LabelDocument document, string path) => Write(document, path);

    private static byte[] Write(LabelDocument document, string path)
    {
        var bytes = SerializeToUtf8(document);
        try
        {
            // Ein Dokument des Benutzers an selbst gewähltem Ort: Rechte wie jede andere Datei (umask), nicht nur für den Benutzer
            AtomicFile.Write(path, bytes, ownerOnly: false);
            return bytes;
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_SaveFailed, Path.GetFileName(path), FileProblems.Describe(ex)), ex);
        }
    }

    /// <summary>Das Dokument als JSON-Text (ohne es zu verändern), mit Zeilenende am Schluss.</summary>
    public static string Serialize(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, JsonOptions) + "\n";
    }

    /// <summary>Wie <see cref="Serialize"/> als UTF-8 ohne BOM.</summary>
    public static byte[] SerializeToUtf8(LabelDocument document) => Encoding.UTF8.GetBytes(Serialize(document));

    /// <summary>Liest JSON-Text und normalisiert das Ergebnis. Fehler als <see cref="LabelFileException"/>.</summary>
    public static LabelDocument Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Deserialize(Encoding.UTF8.GetBytes(json));
    }

    /// <summary>
    /// Liest JSON-Text ohne <see cref="LabelValidator.Normalize"/> – für Kopien eines geladenen Etiketts (Drucken), die
    /// genau gleich bleiben sollen. Fehler als <see cref="LabelFileException"/>.
    /// </summary>
    internal static LabelDocument DeserializeExact(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Deserialize(Encoding.UTF8.GetBytes(json), normalize: false);
    }

    private static LabelDocument Deserialize(byte[] bytes, bool normalize = true)
    {
        var json = SkipBom(bytes);
        if (IsBlank(json)) throw new LabelFileException(Strings.Core_Format_Empty);

        // Erst der Baum: Version prüfen, ältere Versionen umstellen, „$“-Felder herausnehmen
        var root = ParseTree(json);
        foreach (var (key, value) in root)
            if (key.Equals("formatVersion", StringComparison.OrdinalIgnoreCase)) CheckVersion(value);
        int sourceVersion = FormatMigration.SourceVersion(root);
        try
        {
            FormatMigration.Migrate(root, sourceVersion);
        }
        catch (FormatMigrationException ex)
        {
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_InvalidContent,
                string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_DetailAt, ex.Path)), ex);
        }

        var document = ReadTree<LabelDocument>(root, path => FormatMigration.MapPath(path, sourceVersion));
        if (normalize) LabelValidator.Normalize(document);
        return document;
    }

    /// <summary>
    /// Liest einen Baum als <typeparamref name="T"/>. Felder mit „$“ am Anfang (z. B. <c>$comment</c>) lehnt der JSON-Leser
    /// bei Typen mit Typkennung ab; sie werden aus jedem Objekt mit „type“ herausgenommen und nach dem Lesen als unbekannte
    /// Felder wieder eingesetzt. Fehler als <see cref="LabelFileException"/>; <paramref name="mapPath"/> übersetzt den
    /// JSON-Pfad einer Meldung in die Stelle der Originaldatei.
    /// </summary>
    private static T ReadTree<T>(JsonNode root, Func<string, string>? mapPath = null) where T : class
    {
        List<(object[] Path, List<KeyValuePair<string, JsonNode?>> Fields)> dollar;
        T? result;
        try
        {
            dollar = StripDollarFields(root);
            result = root.Deserialize<T>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or ArgumentException)
        {
            Trace.TraceWarning($"Plakette: Etikett nicht lesbar: {ex.GetType().Name} {ex.Message}");
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_InvalidContent, Detail(ex, mapPath)), ex);
        }
        if (result is null)
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_InvalidContent, Strings.Core_Format_DetailStructure));
        foreach (var (path, fields) in dollar) RestoreDollarFields(result, path, fields);
        return result;
    }

    /// <summary>Der JSON-Text als Baum; die Wurzel muss ein Objekt sein.</summary>
    private static JsonObject ParseTree(ReadOnlySpan<byte> json)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json, documentOptions: s_documentOptions);
        }
        catch (JsonException ex)
        {
            throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_InvalidJson, (ex.LineNumber ?? 0) + 1), ex);
        }
        try
        {
            // Doppelte Namen bemerkt der Baum erst beim Durchlaufen
            if (node is JsonObject root && root.Count >= 0) return root;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Trace.TraceWarning($"Plakette: Etikett nicht lesbar: {ex.GetType().Name} {ex.Message}");
        }
        throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_InvalidContent, Strings.Core_Format_DetailStructure));
    }

    private static readonly JsonDocumentOptions s_documentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Eine tiefe Kopie eines Objekts über das Dateiformat (gleiche Kennungen; <see cref="LabelItem.Clone"/> vergibt neue).
    /// </summary>
    internal static LabelItem CloneItem(LabelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var node = JsonSerializer.SerializeToNode<LabelItem>(item, JsonOptions) ?? throw new InvalidOperationException(nameof(item));
        return ReadTree<LabelItem>(node);
    }

    /// <summary>
    /// Nimmt aus jedem Objekt mit einem Feld „type“ (Objekte, Variablen, Funktionen …) die Felder mit „$“ am Anfang heraus,
    /// mit dem Weg dorthin (Feldnamen und Listenstellen).
    /// </summary>
    private static List<(object[] Path, List<KeyValuePair<string, JsonNode?>> Fields)> StripDollarFields(JsonNode root)
    {
        var found = new List<(object[], List<KeyValuePair<string, JsonNode?>>)>();
        var path = new List<object>();
        void Visit(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    if (obj.Any(p => p.Key.Equals("type", StringComparison.OrdinalIgnoreCase)))
                    {
                        var fields = obj.Where(p => p.Key.StartsWith('$')).ToList();
                        if (fields.Count > 0)
                        {
                            foreach (var field in fields) obj.Remove(field.Key);
                            found.Add((path.ToArray(), fields));
                        }
                    }
                    foreach (var (key, value) in obj.ToList())
                    {
                        path.Add(key);
                        Visit(value);
                        path.RemoveAt(path.Count - 1);
                    }
                    break;
                case JsonArray array:
                    for (int i = 0; i < array.Count; i++)
                    {
                        path.Add(i);
                        Visit(array[i]);
                        path.RemoveAt(path.Count - 1);
                    }
                    break;
            }
        }
        Visit(root);
        return found;
    }

    /// <summary>
    /// Setzt herausgenommene „$“-Felder als unbekannte Felder (<c>Extra</c>) in das gelesene Objekt ein; der Weg folgt den
    /// JSON-Namen der Eigenschaften (ohne Groß-/Kleinschreibung) und den Listenstellen vor dem Normalisieren.
    /// </summary>
    private static void RestoreDollarFields(object root, object[] path, List<KeyValuePair<string, JsonNode?>> fields)
    {
        object? current = root;
        foreach (var step in path)
        {
            current = (step, current) switch
            {
                (int index, IList list) => index < list.Count ? list[index] : null,
                (string name, not null and not IList) => PropertyValue(current, name),
                _ => null,
            };
            if (current is null) return;
        }
        var property = current.GetType().GetProperty("Extra");
        if (property is null || property.PropertyType != typeof(Dictionary<string, JsonElement>)) return;
        if (property.GetValue(current) is not Dictionary<string, JsonElement> extra)
        {
            if (!property.CanWrite) return;
            extra = [];
            property.SetValue(current, extra);
        }
        foreach (var (key, value) in fields)
            extra[key] = value is null ? s_jsonNull : JsonSerializer.SerializeToElement(value);
    }

    private static readonly JsonElement s_jsonNull = JsonDocument.Parse("null").RootElement.Clone();

    private static object? PropertyValue(object owner, string jsonName)
    {
        foreach (var property in JsonOptions.GetTypeInfo(owner.GetType()).Properties)
            if (property.Name.Equals(jsonName, StringComparison.OrdinalIgnoreCase) && property.Get is { } get) return get(owner);
        return null;
    }

    /// <summary>
    /// Eine Version über der aktuellen wird abgelehnt – auch als Bruch („3.5“), als sehr große Zahl oder als Zahl in
    /// Anführungszeichen; sonst käme statt „neuere Plakette“ nur „kein Plakette-Etikett“. Eine Zahl, die für
    /// <see cref="double"/> zu groß ist (z. B. <c>1e999</c>), liest .NET als +∞ – auch sie ist zu neu; nur die
    /// Schreibweisen „Infinity“ und „NaN“ selbst sind keine Zahl. Alles andere liest <see cref="FormatVersionConverter"/>.
    /// </summary>
    private static void CheckVersion(JsonNode? value)
    {
        string? text = value?.GetValueKind() switch
        {
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.String => value.GetValue<string>().Trim(),
            _ => null,
        };
        if (text is null || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var version))
            return;
        bool tooNew = double.IsFinite(version)
            ? version > LabelDocument.CurrentFormatVersion
            : double.IsPositiveInfinity(version) && text.Any(char.IsAsciiDigit);
        if (!tooNew)
            return;
        throw new LabelFileException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_TooNew, text, LabelDocument.CurrentFormatVersion));
    }

    /// <summary>
    /// Kurze, übersetzte Angabe zur Ursache: nur der JSON-Pfad (z. B. <c>$.items[0].widthMm</c>), nie der englische
    /// Text des JSON-Lesers mit internen Typnamen – der steht nur im Trace.
    /// </summary>
    private static string Detail(Exception ex, Func<string, string>? mapPath) =>
        ex is JsonException { Path: { Length: > 1 } path }
            ? string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_DetailAt, mapPath is null ? path : mapPath(path))
            : Strings.Core_Format_DetailStructure;

    private static ReadOnlySpan<byte> SkipBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes.AsSpan(3) : bytes;

    private static bool IsBlank(ReadOnlySpan<byte> json)
    {
        foreach (var b in json)
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) return false;
        return true;
    }
}
