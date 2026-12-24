// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.Core.Catalog;

/// <summary>
/// Eine Katalogdatei (E7): offenes JSON mit Kennung <c>"format": "plakette-label-catalog"</c>, Version und der Liste der
/// Einträge. Dasselbe Format für den eingebauten Katalog, den Firmenkatalog, die eigenen Einträge und Import/Export.
/// </summary>
public sealed class StockCatalogDocument
{
    /// <summary>Kennung des Formats.</summary>
    public string Format { get; set; } = StockCatalogFile.FormatName;

    /// <summary>Version des Formats.</summary>
    public int Version { get; set; } = StockCatalogFile.CurrentVersion;

    /// <summary>Name des Katalogs (z. B. der Firma); null = keiner.</summary>
    public string? Name { get; set; }

    /// <summary>Die Einträge.</summary>
    public List<LabelStock> Stocks { get; set; } = [];

    /// <summary>Unbekannte Felder (auch „$comment“); bleiben erhalten.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Eine Katalogdatei ist nicht lesbar oder nicht schreibbar (übersetzte Meldung).</summary>
public sealed class StockCatalogException : Exception
{
    /// <summary>Mit übersetzter Meldung.</summary>
    public StockCatalogException(string message) : base(message) { }

    /// <summary>Mit übersetzter Meldung und Ursache.</summary>
    public StockCatalogException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Ohne Meldung (nur für Serialisierer und Tests).</summary>
    public StockCatalogException() : base(CatalogStrings.Catalog_Error_Unreadable) { }
}

/// <summary>Lesen, Prüfen und Schreiben von Katalogdateien.</summary>
public static class StockCatalogFile
{
    /// <summary>Kennung des Formats in jeder Katalogdatei.</summary>
    public const string FormatName = "plakette-label-catalog";

    /// <summary>Version, die diese Plakette schreibt und höchstens liest.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Größte Katalogdatei (16 MiB).</summary>
    public const long MaxBytes = 16L * 1024 * 1024;

    /// <summary>Höchstzahl der Einträge einer Datei.</summary>
    public const int MaxEntries = 20000;

    /// <summary>Größte Zahl der Etiketten nebeneinander bzw. untereinander.</summary>
    public const int MaxAcross = 100;

    /// <summary>Optionen: camelCase, Aufzählungen als Text, Standardwerte weggelassen, tolerant beim Lesen.</summary>
    internal static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
            IndentSize = 2,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver { Modifiers = { OmitDefaults } },
            NumberHandling = JsonNumberHandling.Strict,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = 32,
        };
        options.Converters.Add(new TolerantEnumConverterFactory());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>
    /// Standardwerte weglassen wie im Dateiformat der Etiketten: eine Eigenschaft mit dem Wert eines neu angelegten
    /// Eintrags (auch leere Texte und Listen) wird nicht geschrieben; fehlt sie beim Lesen, gilt der Standard.
    /// Kennung, Format und Version stehen immer in der Datei.
    /// </summary>
    private static void OmitDefaults(System.Text.Json.Serialization.Metadata.JsonTypeInfo info)
    {
        if (info.Kind != System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object || info.Type == typeof(StockCatalogDocument)) return;
        if (info.Type != typeof(LabelStock) && info.Type != typeof(StockPrinterHints) && info.Type != typeof(StockBackground) && info.Type != typeof(StockInventory)) return;
        var standard = Activator.CreateInstance(info.Type)!;
        foreach (var property in info.Properties)
        {
            if (property.Get is not { } get || property.Name == "id") continue;
            var fallback = get(standard);
            property.ShouldSerialize = (_, value) => value switch
            {
                null => false,
                string text => text.Length > 0 && !Equals(text, fallback),
                System.Collections.ICollection list => list.Count > 0,
                _ => !Equals(value, fallback),
            };
        }
    }

    /// <summary>Liest eine Katalogdatei; ungültige Einträge werden übergangen und in <paramref name="problems"/> genannt.</summary>
    /// <exception cref="StockCatalogException">Datei fehlt, ist zu groß, kaputt oder von einer neueren Version.</exception>
    public static StockCatalogDocument Read(string path, List<string>? problems = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_NotFound, path));
            if (info.Length > MaxBytes) throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_TooLarge, path, MaxBytes / (1024 * 1024)));
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_ReadFailed, path, FileProblems.Describe(ex)), ex);
        }
        return Parse(bytes, path, problems);
    }

    /// <summary>Liest eine Katalogdatei aus UTF-8-Bytes (<paramref name="sourceName"/> erscheint in den Meldungen).</summary>
    /// <exception cref="StockCatalogException">Kaputt oder von einer neueren Version.</exception>
    public static StockCatalogDocument Parse(ReadOnlySpan<byte> utf8, string sourceName, List<string>? problems = null)
    {
        if (utf8.Length > MaxBytes) throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_TooLarge, sourceName, MaxBytes / (1024 * 1024)));
        if (utf8.StartsWith(Encoding.UTF8.Preamble)) utf8 = utf8[3..];
        StockCatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<StockCatalogDocument>(utf8, Options);
        }
        catch (JsonException ex)
        {
            throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_Broken, sourceName, ex.LineNumber + 1 ?? 1), ex);
        }
        if (document is null || !string.Equals(document.Format?.Trim(), FormatName, StringComparison.OrdinalIgnoreCase))
            throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_NotACatalog, sourceName));
        if (document.Version > CurrentVersion) throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_Newer, sourceName, document.Version));
        document.Format = FormatName;
        document.Version = CurrentVersion;
        var stocks = new List<LabelStock>();
        foreach (var stock in document.Stocks ?? [])
        {
            if (stock is null) continue;
            if (stocks.Count >= MaxEntries)
            {
                problems?.Add(Format(CatalogStrings.Catalog_Error_TooManyEntries, sourceName, MaxEntries));
                break;
            }
            Normalize(stock);
            if (Problem(stock) is { } problem)
            {
                problems?.Add(Format(CatalogStrings.Catalog_Error_EntrySkipped, sourceName, stock.Id.Length > 0 ? stock.Id : stock.DisplayName, problem));
                continue;
            }
            stocks.Add(stock);
        }
        document.Stocks = stocks;
        return document;
    }

    /// <summary>Der Text einer Katalogdatei (UTF-8 ohne BOM, Zeilenende <c>\n</c>, zwei Leerzeichen Einzug).</summary>
    public static string Serialize(StockCatalogDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Format = FormatName;
        document.Version = CurrentVersion;
        return JsonSerializer.Serialize(document, Options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    /// <summary>Schreibt eine Katalogdatei atomar (erst Temp-Datei, dann umbenennen).</summary>
    /// <exception cref="StockCatalogException">Nicht schreibbar.</exception>
    public static void Write(string path, StockCatalogDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = new UTF8Encoding(false).GetBytes(Serialize(document));
        try
        {
            Library.ServerFiles.RefuseWrite(path);
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            AtomicFile.Write(path, bytes, ownerOnly: false);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new StockCatalogException(Format(CatalogStrings.Catalog_Error_WriteFailed, path, FileProblems.Describe(ex)), ex);
        }
    }

    /// <summary>Bringt Texte und Listen in Ordnung (null → leer, Leerraum am Rand weg, Radien höchstens halbe Größe).</summary>
    public static void Normalize(LabelStock stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        stock.Id = stock.Id?.Trim() ?? "";
        stock.Name = stock.Name?.Trim() ?? "";
        stock.Family = stock.Family?.Trim() ?? "";
        stock.Manufacturer = stock.Manufacturer?.Trim() ?? "";
        stock.PartNumber = stock.PartNumber?.Trim() ?? "";
        stock.Title = stock.Title?.Trim() ?? "";
        stock.Description = stock.Description ?? "";
        stock.Author = stock.Author?.Trim() ?? "";
        stock.Flags = stock.Flags?.Select(f => f?.Trim() ?? "").Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (stock.Flags is { Count: 0 }) stock.Flags = null;
        if (!Enum.IsDefined(stock.Unit)) stock.Unit = DisplayUnit.Millimeter;
        if (!Enum.IsDefined(stock.Media)) stock.Media = MediaType.Gap;
        if (!Enum.IsDefined(stock.Paper)) stock.Paper = PaperKind.Roll;
        if (!Enum.IsDefined(stock.Orientation)) stock.Orientation = PaperOrientation.Portrait;
        if (!Enum.IsDefined(stock.Order)) stock.Order = LayoutOrder.Horizontal;
        if (!Enum.IsDefined(stock.StartCorner)) stock.StartCorner = LayoutCorner.TopLeft;
        if (string.IsNullOrWhiteSpace(stock.PaperFormat)) stock.PaperFormat = null;
        else stock.PaperFormat = stock.PaperFormat.Trim();
        if (stock.Dpi is { } dpi && !Units.SupportedDpi.Contains(dpi)) stock.Dpi = null;
        if (double.IsFinite(stock.CornerRadiusXMm) && double.IsFinite(stock.WidthMm)) stock.CornerRadiusXMm = Math.Clamp(stock.CornerRadiusXMm, 0, Math.Max(0, stock.WidthMm / 2));
        if (double.IsFinite(stock.CornerRadiusYMm) && double.IsFinite(stock.HeightMm)) stock.CornerRadiusYMm = Math.Clamp(stock.CornerRadiusYMm, 0, Math.Max(0, stock.HeightMm / 2));
    }

    /// <summary>Was an einem Eintrag nicht stimmt (übersetzt), sonst null.</summary>
    public static string? Problem(LabelStock stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        var culture = CultureInfo.CurrentCulture;
        if (string.IsNullOrWhiteSpace(stock.Id)) return CatalogStrings.Catalog_Error_IdMissing;
        if (!InRange(stock.WidthMm, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm) || !InRange(stock.HeightMm, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm))
            return string.Format(culture, CatalogStrings.Catalog_Error_Size, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm);
        if (stock.Columns is < 1 or > MaxAcross || stock.Rows is < 1 or > MaxAcross)
            return string.Format(culture, CatalogStrings.Catalog_Error_Across, MaxAcross);
        foreach (var value in new[] { stock.MarginLeftMm, stock.MarginTopMm, stock.MarginRightMm, stock.MarginBottomMm, stock.HorizontalGapMm, stock.VerticalGapMm, stock.CornerRadiusXMm, stock.CornerRadiusYMm })
            if (!InRange(value, 0, LabelSetup.MaxHeightMm)) return CatalogStrings.Catalog_Error_Negative;
        foreach (var value in new[] { stock.PrintOffsetXMm, stock.PrintOffsetYMm })
            if (value is { } offset && !InRange(offset, 0, LabelValidator.MaxOffsetMm)) return string.Format(culture, CatalogStrings.Catalog_Error_Offset, LabelValidator.MaxOffsetMm);
        foreach (var value in new[] { stock.PaperWidthMm, stock.PaperHeightMm })
            if (value is { } size && !InRange(size, LabelSetup.MinWidthMm, 2000)) return CatalogStrings.Catalog_Error_PaperSize;
        if (stock.Paper == PaperKind.Sheet && (stock.PaperWidthMm is null || stock.PaperHeightMm is null)) return CatalogStrings.Catalog_Error_PaperSize;
        return null;
    }

    private static bool InRange(double value, double min, double max) => double.IsFinite(value) && value >= min && value <= max;

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
