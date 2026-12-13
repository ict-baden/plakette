// SPDX-License-Identifier: MIT
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Plakette.Core.Format;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Core.Settings;

/// <summary>Einstellungen als JSON in <c>einstellungen.json</c> (Ordner siehe <see cref="AppPaths"/>).</summary>
/// <remarks>
/// Laden ist tolerant: fehlende Felder bekommen den Standardwert, unbekannte werden ignoriert, ein einzelnes
/// unbrauchbares Feld (falscher Typ) fällt auf seinen Standard zurück, ohne die übrigen zu verlieren; in Listen
/// (Drucker, zuletzt verwendete Dateien) werden nur die unbrauchbaren Elemente verworfen. Danach werden alle Werte in
/// gültige Bereiche gebracht (<see cref="Normalize"/>). Gespeichert wird atomar (Temp-Datei + Ersetzen).
/// </remarks>
public static partial class SettingsStore
{
    /// <summary>Kleinster Rasterabstand in mm.</summary>
    public const double MinGridMm = 0.1;
    /// <summary>Größter Rasterabstand in mm.</summary>
    public const double MaxGridMm = 20;
    /// <summary>So viele zuletzt verwendete Dateien werden gemerkt.</summary>
    public const int MaxRecentFiles = 10;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        // Pfade und Namen lesbar halten (sonst würden z. B. Umlaute maskiert); die Datei landet nie in HTML
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Spezifikation 0.3 §5.3: Druckereinträge mit unbekannter Sprache bleiben erhalten (PrinterEntryConverter)
        Converters = { new JsonStringEnumConverter(), new PrinterEntryConverter(() => Json!) },
    };

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Alle Einstellungen, die aus der Datei übernommen werden (öffentlich, mit init/set).</summary>
    private static readonly PropertyInfo[] SettingsProperties = typeof(PlaketteSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
        .ToArray();

    private static readonly Lock SaveGate = new();

    /// <summary>Windows: %LocalAppData%\Plakette\einstellungen.json; Linux: ~/.config/plakette; macOS: ~/Library/Application Support/Plakette.</summary>
    public static string DefaultPath => Path.Combine(AppPaths.ConfigDirectory, "einstellungen.json");

    /// <summary>Vergleich von Pfaden: unter Windows und macOS ohne Groß-/Kleinschreibung, unter Linux genau.</summary>
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Fehlt die Datei oder ist sie kaputt: Standardwerte (eine kaputte Datei wird nicht überschrieben, bis gespeichert wird).</summary>
    public static PlaketteSettings Load(string? path = null) => Load(path, out _, out _);

    /// <summary>
    /// Wie <see cref="Load(string?)"/>; <paramref name="problem"/> beschreibt, was nicht stimmte (Datei kaputt, nicht
    /// lesbar, einzelne Werte ersetzt), sonst null. Wirft nie wegen der Datei.
    /// </summary>
    public static PlaketteSettings Load(string? path, out string? problem) => Load(path, out problem, out _);

    /// <summary>
    /// Wie <see cref="Load(string?, out string?)"/>; <paramref name="state"/> sagt zusätzlich, wie die Datei vorgefunden
    /// wurde – wichtig, bevor gespeichert wird: Eine kaputte (<see cref="SettingsFileState.Broken"/>) oder nicht lesbare
    /// (<see cref="SettingsFileState.Unreadable"/>) Datei darf nicht einfach mit Standardwerten überschrieben werden. Das
    /// übernimmt <see cref="SettingsFile"/>.
    /// </summary>
    public static PlaketteSettings Load(string? path, out string? problem, out SettingsFileState state) =>
        Load(path, out problem, out state, null);

    /// <summary>
    /// Wie <see cref="Load(string?, out string?, out SettingsFileState)"/>, aber fehlende Werte kommen aus
    /// <paramref name="defaults"/> (Vorgaben des Rechners, <see cref="Policies.SettingsLayers.Defaults"/>) statt aus den
    /// eingebauten Standardwerten; null = eingebaute.
    /// </summary>
    public static PlaketteSettings Load(string? path, out string? problem, out SettingsFileState state, PlaketteSettings? defaults)
    {
        var empty = defaults ?? new PlaketteSettings();
        problem = null;
        state = SettingsFileState.Missing;
        var file = ResolvePath(path);

        byte[] bytes;
        try
        {
            bytes = AtomicFile.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return empty;
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            state = SettingsFileState.Unreadable;
            problem = string.Format(Strings.Core_Settings_ReadError, file, FileProblems.Describe(ex));
            return empty;
        }

        var json = SkipUtf8Bom(bytes);
        if (IsBlank(json)) return empty;

        try
        {
            var replaced = new List<string>();
            var filtered = new List<string>();
            var settings = Parse(json, replaced, filtered, empty);
            state = SettingsFileState.Loaded;
            if (replaced.Count > 0 || filtered.Count > 0)
            {
                state = SettingsFileState.Repaired;
                problem = string.Format(Strings.Core_Settings_SomeInvalid, file);
                if (replaced.Count > 0) problem += " " + string.Format(Strings.Core_Settings_DefaultUsedFor, DisplayNames(replaced));
                if (filtered.Count > 0) problem += " " + string.Format(Strings.Core_Settings_EntriesRemovedFrom, DisplayNames(filtered));
            }
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException)
        {
            state = SettingsFileState.Broken;
            problem = ex is JsonException { LineNumber: { } line }
                ? string.Format(Strings.Core_Settings_BrokenAtLine, file, line + 1)
                : string.Format(Strings.Core_Settings_Broken, file);
            return empty;
        }
    }

    /// <summary>
    /// Speichert atomar (Ordner wird angelegt). Die Werte werden vorher mit <see cref="Normalize"/> bereinigt.
    /// Kann die Datei nicht geschrieben werden, kommt eine <see cref="IOException"/> mit übersetzter Meldung –
    /// wer das nicht abfangen will, nimmt <see cref="TrySave"/>.
    /// </summary>
    public static void Save(PlaketteSettings settings, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var file = ResolvePath(path);
        try
        {
            SaveCore(settings, file);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new IOException(SaveError(file, ex), ex);
        }
    }

    /// <summary>Wie <see cref="Save"/>, aber ohne Ausnahme: false und Meldung in <paramref name="error"/>, wenn es nicht klappt.</summary>
    public static bool TrySave(PlaketteSettings settings, out string? error, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var file = ResolvePath(path);
        try
        {
            SaveCore(settings, file);
            error = null;
            return true;
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            error = SaveError(file, ex);
            return false;
        }
    }

    /// <summary>
    /// Bringt alle Werte in gültige Bereiche: Sprache nur aus der Liste, Einheit bekannt, Raster 0,1 … 20 mm, Drucker
    /// ohne Kennung, Name oder gültige Art weg (doppelte Kennungen: der erste gilt, dpi auf 203/300/600), Standarddrucker
    /// nur, wenn es ihn gibt, zuletzt verwendete Dateien ohne Leere und Doppelte (höchstens 10), null-Texte → "".
    /// </summary>
    public static PlaketteSettings Normalize(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var printers = NormalizePrinters(settings.Printers);
        var defaultId = settings.DefaultPrinterId?.Trim();
        return NormalizeOptions(settings with
        {
            Language = Localization.UiLanguage.Normalize(settings.Language),
            Unit = Enum.IsDefined(settings.Unit) ? settings.Unit : MeasureUnit.Millimeter,
            GridMm = double.IsFinite(settings.GridMm) ? Math.Clamp(settings.GridMm, MinGridMm, MaxGridMm) : 1.0,
            Printers = printers,
            DefaultPrinterId = printers.FirstOrDefault(p => p.Id.Equals(defaultId, StringComparison.OrdinalIgnoreCase))?.Id,
            RecentFiles = NormalizeRecent(settings.RecentFiles),
            LastFolder = settings.LastFolder?.Trim() ?? "",
            // B5: nur Druckerschriften mit Vorschau als Standard, sonst 0
            DefaultPrinterFont = Rendering.PrinterFonts.Find(settings.DefaultPrinterFont) is { Kind: not Rendering.PrinterFontKind.NotYetShown } font ? font.Name : "0",
            SystemFonts = Enum.IsDefined(settings.SystemFonts) ? settings.SystemFonts : SystemFontsMode.Optional,
            // B14: Betriebsart und Bibliotheken
            OperatorMode = Enum.IsDefined(settings.OperatorMode) ? settings.OperatorMode : Library.OperatorMode.Full,
            LibraryFolders = NormalizeLibraryFolders(settings.LibraryFolders),
            LibraryUserName = settings.LibraryUserName?.Trim() ?? "",
            // B19: Produktion (Protokoll, Freigaben, Hotfolder, Druck-API)
            Production = Production.ProductionSettings.Normalize(settings.Production),
        });
    }

    /// <summary>B14: Bibliotheksordner ohne leere und doppelte Einträge (höchstens 20), Reihenfolge bleibt.</summary>
    private static IReadOnlyList<string> NormalizeLibraryFolders(IReadOnlyList<string>? folders) =>
        (folders ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Distinct(PathComparer).Take(20).ToArray();

    /// <summary>Setzt <paramref name="path"/> an den Anfang der zuletzt verwendeten Dateien (ohne Doppelte, höchstens 10).</summary>
    public static IReadOnlyList<string> WithRecent(IReadOnlyList<string>? recent, string path) =>
        NormalizeRecent([path, .. recent ?? []]);

    internal static string ResolvePath(string? path) => Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? DefaultPath : path);

    /// <summary>Gleiche Werte nach dem Bereinigen (Listen nach Inhalt – die Record-Gleichheit vergleicht sie nur als Verweis).</summary>
    public static bool SameValues(PlaketteSettings a, PlaketteSettings b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return ReferenceEquals(a, b) || JsonNode.DeepEquals(ToNode(a), ToNode(b));
    }

    /// <summary>
    /// Legt die Änderungen von <paramref name="from"/> nach <paramref name="to"/> feldweise auf <paramref name="target"/>:
    /// Jedes Feld, das sich geändert hat, kommt aus <paramref name="to"/>, alle übrigen bleiben wie in <paramref name="target"/>.
    /// </summary>
    internal static PlaketteSettings ApplyChanges(PlaketteSettings target, PlaketteSettings from, PlaketteSettings to)
    {
        JsonObject result = ToNode(target), before = ToNode(from), after = ToNode(to);
        foreach (var property in SettingsProperties)
        {
            var old = before[property.Name];
            var now = after[property.Name];
            if (!JsonNode.DeepEquals(old, now)) result[property.Name] = now?.DeepClone();
        }
        return Normalize(result.Deserialize<PlaketteSettings>(Json) ?? new PlaketteSettings());
    }

    private static JsonObject ToNode(PlaketteSettings settings) => JsonSerializer.SerializeToNode(Normalize(settings), Json)!.AsObject();

    private static void SaveCore(PlaketteSettings settings, string file)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Normalize(settings), Json);
        // Gleichzeitiges Speichern aus mehreren Threads nacheinander – die Datei ist danach immer eine vollständige Fassung
        lock (SaveGate)
        {
            AtomicFile.Write(file, bytes);
        }
    }

    private static string SaveError(string file, Exception ex) =>
        string.Format(Strings.Core_Settings_SaveError, file, FileProblems.Describe(ex));

    /// <summary>
    /// Legt die Datei feldweise über die Standardwerte: Jedes bekannte Feld wird nur übernommen, wenn es sich in
    /// den Zieltyp lesen lässt; bei Listen wird elementweise gefiltert.
    /// </summary>
    private static PlaketteSettings Parse(ReadOnlySpan<byte> json, List<string> replaced, List<string> filtered, PlaketteSettings defaults)
    {
        var root = JsonNode.Parse(json, NodeOptions, DocumentOptions);
        if (root is not JsonObject file)
            throw new JsonException("Die Datei enthält kein JSON-Objekt.");
        return Overlay(defaults, file, replaced, filtered);
    }

    /// <summary>
    /// Legt die Werte aus <paramref name="file"/> feldweise über <paramref name="baseSettings"/>: Jedes bekannte Feld wird
    /// nur übernommen, wenn es sich in den Zieltyp lesen lässt; bei Listen wird elementweise gefiltert. Namen ohne
    /// Groß-/Kleinschreibung.
    /// </summary>
    internal static PlaketteSettings Overlay(PlaketteSettings baseSettings, JsonObject file, List<string> replaced, List<string> filtered)
    {
        var merged = JsonSerializer.SerializeToNode(baseSettings, Json)!.AsObject();
        foreach (var property in SettingsProperties)
        {
            if (!TryGetIgnoreCase(file, property.Name, out var value)) continue;

            if (value is JsonArray array && TryGetListElementType(property.PropertyType, out var elementType))
            {
                var kept = new JsonArray();
                foreach (var item in array)
                {
                    if (item is not null && CanRead(item, elementType)) kept.Add(item.DeepClone());
                }
                if (kept.Count != array.Count) filtered.Add(property.Name);
                merged[property.Name] = kept;
            }
            else if (CanRead(value, property.PropertyType))
            {
                merged[property.Name] = value?.DeepClone();
            }
            else
            {
                replaced.Add(property.Name);
            }
        }

        var settings = merged.Deserialize<PlaketteSettings>(Json) ?? new PlaketteSettings();
        return Normalize(settings);
    }

    private static bool TryGetIgnoreCase(JsonObject file, string name, out JsonNode? value)
    {
        if (file.TryGetPropertyValue(name, out value)) return true;
        foreach (var (key, node) in file)
        {
            if (!key.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            value = node;
            return true;
        }
        value = null;
        return false;
    }

    /// <summary>Bezeichnungen der Felder für Hinweise (wie in den Einstellungen der App), in der Sprache der Oberfläche.</summary>
    private static string FieldName(string property) => property switch
    {
        nameof(PlaketteSettings.Language) => Strings.Core_Settings_Field_Language,
        nameof(PlaketteSettings.Unit) => Strings.Core_Settings_Field_Unit,
        nameof(PlaketteSettings.GridMm) => Strings.Core_Settings_Field_GridMm,
        nameof(PlaketteSettings.ShowGrid) => Strings.Core_Settings_Field_ShowGrid,
        nameof(PlaketteSettings.SnapToGrid) => Strings.Core_Settings_Field_SnapToGrid,
        nameof(PlaketteSettings.Printers) => Strings.Core_Settings_Field_Printers,
        nameof(PlaketteSettings.DefaultPrinterId) => Strings.Core_Settings_Field_DefaultPrinterId,
        nameof(PlaketteSettings.RecentFiles) => Strings.Core_Settings_Field_RecentFiles,
        nameof(PlaketteSettings.LastFolder) => Strings.Core_Settings_Field_LastFolder,
        nameof(PlaketteSettings.OpenLastOnStart) => Strings.Core_Settings_Field_OpenLastOnStart,
        nameof(PlaketteSettings.DefaultPrinterFont) => TextStrings.Text_Settings_Field_DefaultPrinterFont,
        nameof(PlaketteSettings.PrinterFontsOnly) => TextStrings.Text_Settings_Field_PrinterFontsOnly,
        nameof(PlaketteSettings.SystemFonts) => TextStrings.Text_Settings_Field_SystemFonts,
        // B17: Druckwege und Hardware
        nameof(PlaketteSettings.AllowedPrinters) => DeviceStrings.Device_Settings_AllowedPrinters,
        nameof(PlaketteSettings.BlockedPrinters) => DeviceStrings.Device_Settings_BlockedPrinters,
        nameof(PlaketteSettings.DiscoveryMdns) => DeviceStrings.Device_Settings_DiscoveryMdns,
        nameof(PlaketteSettings.DiscoverySnmp) => DeviceStrings.Device_Settings_DiscoverySnmp,
        nameof(PlaketteSettings.SnmpCommunity) => DeviceStrings.Device_Settings_SnmpCommunity,
        nameof(PlaketteSettings.CheckPrinterStatus) => PrintStrings.Print_Settings_CheckStatus,
        // C8: KI-Assistenten (Spezifikation 0.3 §6.6)
        nameof(PlaketteSettings.AiEnabled) => AutomationStrings.Automation_Settings_AiEnabled,
        nameof(PlaketteSettings.AiAllowWrite) => AutomationStrings.Automation_Settings_AiAllowWrite,
        nameof(PlaketteSettings.AiFolders) => AutomationStrings.Automation_Settings_AiFolders,
        nameof(PlaketteSettings.AiReadData) => AutomationStrings.Automation_Settings_AiReadData,
        nameof(PlaketteSettings.AiAllowPrint) => AutomationStrings.Automation_Settings_AiAllowPrint,
        nameof(PlaketteSettings.AiMaxQuantity) => AutomationStrings.Automation_Settings_AiMaxQuantity,
        nameof(PlaketteSettings.AiLive) => AutomationStrings.Automation_Settings_AiLive,
        nameof(PlaketteSettings.AiLiveTrusted) => AutomationStrings.Automation_Settings_AiLiveTrusted,
        _ => OptionFieldName(property),
    };

    private static string DisplayNames(IEnumerable<string> properties) =>
        string.Join(", ", properties.Select(FieldName));

    private static bool CanRead(JsonNode? value, Type type)
    {
        try
        {
            var read = value.Deserialize(type, Json);
            // Ein Drucker ohne Kennung oder Namen ist kein Drucker (ein Record wird sonst mit null-Feldern angelegt)
            return read is not PrinterDefinition printer || IsUsable(printer);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException
                                       or ArgumentException or OverflowException)
        {
            return false;
        }
    }

    private static bool TryGetListElementType(Type type, out Type elementType)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() is var definition
            && (definition == typeof(IReadOnlyList<>) || definition == typeof(IList<>) || definition == typeof(List<>)
                || definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyCollection<>)))
        {
            elementType = type.GetGenericArguments()[0];
            return true;
        }
        if (type.IsArray)
        {
            elementType = type.GetElementType()!;
            return true;
        }
        elementType = typeof(object);
        return false;
    }

    private static bool IsUsable(PrinterDefinition? printer) =>
        printer is not null && !string.IsNullOrWhiteSpace(printer.Id) && !string.IsNullOrWhiteSpace(printer.Name) && Enum.IsDefined(printer.Kind);

    private static PrinterDefinition[] NormalizePrinters(IReadOnlyList<PrinterDefinition>? printers)
    {
        var result = new List<PrinterDefinition>();
        foreach (var printer in printers ?? [])
        {
            if (!IsUsable(printer)) continue;
            var id = printer.Id.Trim();
            if (result.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(printer with
            {
                Id = id,
                Name = printer.Name.Trim(),
                Address = printer.Address?.Trim() ?? "",
                Dpi = LabelValidator.NearestDpi(printer.Dpi),
                // B17: Sprache, Gruppe, Mehrkopf, TLS, gelesene Schriften
                // Spezifikation 0.3 §5.3: eine unbekannte Sprache (spätere Version) bleibt – nie still ZPL; der Drucker druckt nicht
                Language = printer.Language,
                ProfileId = string.IsNullOrWhiteSpace(printer.ProfileId) ? null : printer.ProfileId.Trim(),
                CertificateSha256 = Devices.TlsTransport.NormalizeFingerprint(printer.CertificateSha256),
                Members = (printer.Members ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim())
                    .Where(m => !m.Equals(id, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                GroupMode = Enum.IsDefined(printer.GroupMode) ? printer.GroupMode : PrinterGroupMode.Failover,
                Heads = Math.Clamp(printer.Heads, 1, 8),
                HeadWidthMm = printer.HeadWidthMm is { } head && double.IsFinite(head) && head >= 10 && head <= 400 ? head : null,
                Fonts = (printer.Fonts ?? []).Where(f => Rendering.PrinterFonts.IsLoadedName(f)).Select(Rendering.PrinterFonts.Normalize).Distinct(StringComparer.Ordinal).ToArray(),
                // Einrichtung durch die KI: geladene Rolle nur mit gültigen Werten
                LoadedMedia = LoadedMedia.Normalize(printer.LoadedMedia),
            });
        }
        return result.ToArray();
    }

    private static string[] NormalizeRecent(IReadOnlyList<string>? recent)
    {
        var result = new List<string>();
        foreach (var raw in recent ?? [])
        {
            var path = raw?.Trim();
            if (string.IsNullOrEmpty(path) || result.Contains(path, PathComparer)) continue;
            result.Add(path);
            if (result.Count == MaxRecentFiles) break;
        }
        return result.ToArray();
    }

    internal static ReadOnlySpan<byte> SkipUtf8Bom(byte[] bytes) =>
        bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes.AsSpan(3) : bytes;

    internal static bool IsBlank(ReadOnlySpan<byte> json)
    {
        foreach (var b in json)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) return false;
        }
        return true;
    }
}
