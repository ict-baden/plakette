// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Model;
using SkiaSharp;

namespace Plakette.Core.Rendering.Images;

/// <summary>Eigenschaften eines gelesenen Bildes (für Designer und Befehlszeile).</summary>
/// <param name="Format">Format der Datei.</param>
/// <param name="PixelWidth">Breite in Pixeln (Vektor: bei 96 dpi).</param>
/// <param name="PixelHeight">Höhe in Pixeln (Vektor: bei 96 dpi).</param>
/// <param name="WidthMm">Natürliche Breite in mm (Auflösung der Datei, sonst 96 dpi).</param>
/// <param name="HeightMm">Natürliche Höhe in mm.</param>
/// <param name="PageCount">Seiten der Datei (TIFF, PDF), sonst 1.</param>
/// <param name="IsVector">Vektorbild (SVG, PDF, EMF/WMF): in jeder Größe scharf.</param>
public sealed record ImageInfo(ImageFormat Format, int PixelWidth, int PixelHeight, double WidthMm, double HeightMm, int PageCount, bool IsVector);

/// <summary>
/// Bilder eines Etiketts verwalten (B7): lesen und prüfen, einbetten (gemeinsamer, deduplizierter Speicher
/// <see cref="LabelDocument.Assets"/>), verknüpfen (Pfad relativ zum Ordner des Etiketts, wenn möglich), eingebettete
/// Daten als Datei speichern oder entfernen, relative Pfade beim Speichern an einem anderen Ort anpassen. Gilt für
/// Bildobjekte und den Hintergrund.
/// </summary>
public static class LabelImages
{
    /// <summary>Ordner, gegen den relative Bildpfade von <paramref name="document"/> aufgelöst werden; null = keiner.</summary>
    public static string? BaseDirectory(LabelDocument document) => ImageSources.BaseDirectory(document);

    /// <summary>
    /// Setzt den Ordner für relative Bildpfade (der Ordner der Etikettdatei; null bei einem nie gespeicherten Etikett).
    /// <see cref="Format.LabelFile.Load"/> setzt ihn selbst; die Oberfläche setzt ihn nach Speichern unter und Rückgängig.
    /// </summary>
    public static void SetBaseDirectory(LabelDocument document, string? directory)
    {
        ArgumentNullException.ThrowIfNull(document);
        ImageSources.SetBaseDirectory(document, directory);
    }

    /// <summary>Liest Bilddaten und gibt ihre Eigenschaften zurück.</summary>
    /// <exception cref="ImageDecodeException">Die Daten lassen sich nicht lesen (übersetzte Meldung).</exception>
    public static ImageInfo Read(byte[] data, string? fileName, int page = 1)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var image = ImageDecoder.Decode(data, fileName, page);
        return InfoOf(image);
    }

    /// <summary>
    /// Eigenschaften des Bildes, das <paramref name="item"/> zeigt (ein Pfad mit Platzhaltern mit den Werten
    /// <paramref name="data"/>); null mit Fehler in <paramref name="error"/>.
    /// </summary>
    public static ImageInfo? Inspect(LabelDocument document, ImageItem item, ResolvedLabel? data, out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        using var scope = ImageContext.Enter(document);
        string? path = null;
        if (ImageSources.UsesPath(item))
        {
            path = LabelRenderer.ResolveContent(item, data ?? ResolvedLabel.Empty, out error);
            if (error is not null) return null;
        }
        var source = ImageSources.Resolve(item, path, out error);
        return source is null ? null : Inspect(source, out error);
    }

    /// <summary>Eigenschaften des Hintergrundbilds; null ohne Bild oder mit Fehler in <paramref name="error"/>.</summary>
    public static ImageInfo? Inspect(LabelDocument document, LabelBackground background, out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(background);
        using var scope = ImageContext.Enter(document);
        var source = ImageSources.Resolve(background, out error);
        return source is null ? null : Inspect(source, out error);
    }

    private static ImageInfo? Inspect(ImageSourceRef source, out string? error)
    {
        error = null;
        try
        {
            using var lease = ImageCache.Get(source.Key, source.Page, source.Load);
            return InfoOf(lease.Image);
        }
        catch (ImageDecodeException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    internal static ImageInfo InfoOf(DecodedImage image) =>
        new(image.Format, image.PixelWidth, image.PixelHeight, image.WidthMm, image.HeightMm, image.PageCount, image.IsVector);

    /// <summary>
    /// Bettet <paramref name="data"/> in das Bildobjekt ein (als eingebettete Datei, gleiche Daten nur einmal) und merkt
    /// Dateiname und Originalgröße; Pfad und alte eingebettete Daten fallen weg (eine nicht mehr benutzte Datei wird
    /// entfernt). Die Daten müssen sich lesen lassen.
    /// </summary>
    /// <exception cref="ImageDecodeException">Die Daten lassen sich nicht lesen.</exception>
    public static ImageInfo Embed(LabelDocument document, ImageItem item, byte[] data, string? fileName)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        var info = Read(data, fileName, item.Page);
        string? old = item.AssetId;
        item.AssetId = LabelAssets.Add(document, data, ImageFormats.MediaType(info.Format), fileName);
        item.ImageBase64 = "";
        item.Path = null;
        item.OriginalFileName = fileName;
        item.OriginalWidthMm = Round(info.WidthMm);
        item.OriginalHeightMm = Round(info.HeightMm);
        if (old != item.AssetId) PruneAsset(document, old);
        return info;
    }

    /// <summary>
    /// Verknüpft das Bildobjekt mit der Datei <paramref name="fullPath"/> (relativ zum Ordner des Etiketts, wenn sie darin
    /// liegt) und merkt die Originalgröße; eingebettete Daten fallen weg. Die Datei muss sich lesen lassen.
    /// </summary>
    /// <exception cref="ImageDecodeException">Die Datei lässt sich nicht lesen.</exception>
    public static ImageInfo Link(LabelDocument document, ImageItem item, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        var info = Read(ImageSources.ReadFile(fullPath), fullPath, item.Page);
        string? old = item.AssetId;
        item.Path = Template.Escape(LinkPath(BaseDirectory(document), fullPath));
        item.ImageBase64 = "";
        item.AssetId = null;
        item.OriginalFileName = Path.GetFileName(fullPath);
        item.OriginalWidthMm = Round(info.WidthMm);
        item.OriginalHeightMm = Round(info.HeightMm);
        PruneAsset(document, old);
        return info;
    }

    /// <summary>Bettet das Hintergrundbild ein (eingebettete Datei); ein verknüpfter Pfad fällt weg.</summary>
    /// <exception cref="ImageDecodeException">Die Daten lassen sich nicht lesen.</exception>
    public static ImageInfo Embed(LabelDocument document, LabelBackground background, byte[] data, string? fileName)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(background);
        var info = Read(data, fileName, background.Page);
        string? old = background.AssetId;
        background.AssetId = LabelAssets.Add(document, data, ImageFormats.MediaType(info.Format), fileName);
        background.ImageBase64 = "";
        background.ImagePath = null;
        if (old != background.AssetId) PruneAsset(document, old);
        return info;
    }

    /// <summary>Verknüpft das Hintergrundbild mit einer Datei (relativ zum Ordner des Etiketts, wenn möglich).</summary>
    /// <exception cref="ImageDecodeException">Die Datei lässt sich nicht lesen.</exception>
    public static ImageInfo Link(LabelDocument document, LabelBackground background, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(background);
        var info = Read(ImageSources.ReadFile(fullPath), fullPath, background.Page);
        string? old = background.AssetId;
        background.ImagePath = LinkPath(BaseDirectory(document), fullPath);
        background.ImageBase64 = "";
        background.AssetId = null;
        PruneAsset(document, old);
        return info;
    }

    /// <summary>
    /// Die eingebetteten Daten des Bildobjekts und ein Dateiname dafür („als Datei speichern“); null, wenn es keine
    /// eingebetteten Daten hat.
    /// </summary>
    public static (byte[] Data, string FileName)? EmbeddedData(LabelDocument document, ImageItem item)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        if (!string.IsNullOrWhiteSpace(item.ImageBase64)) return Named(ImageSources.DecodeBase64(item.ImageBase64), item.OriginalFileName);
        if (LabelAssets.Find(document, item.AssetId) is { } asset) return Named(ImageSources.DecodeBase64(asset.Data), asset.FileName ?? item.OriginalFileName);
        return null;
    }

    /// <summary>Die eingebetteten Daten des Hintergrundbilds und ein Dateiname dafür; null ohne eingebettete Daten.</summary>
    public static (byte[] Data, string FileName)? EmbeddedData(LabelDocument document, LabelBackground background)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(background);
        if (!string.IsNullOrWhiteSpace(background.ImageBase64)) return Named(ImageSources.DecodeBase64(background.ImageBase64), null);
        if (LabelAssets.Find(document, background.AssetId) is { } asset) return Named(ImageSources.DecodeBase64(asset.Data), asset.FileName);
        return null;
    }

    /// <summary>Entfernt die eingebetteten Daten des Bildobjekts (eine nicht mehr benutzte eingebettete Datei auch aus der Datei).</summary>
    public static void RemoveEmbedded(LabelDocument document, ImageItem item)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        string? old = item.AssetId;
        item.ImageBase64 = "";
        item.AssetId = null;
        PruneAsset(document, old);
    }

    /// <summary>Entfernt das eingebettete Hintergrundbild.</summary>
    public static void RemoveEmbedded(LabelDocument document, LabelBackground background)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(background);
        string? old = background.AssetId;
        background.ImageBase64 = "";
        background.AssetId = null;
        PruneAsset(document, old);
    }

    /// <summary>
    /// Entfernt die eingebettete Datei <paramref name="id"/>, wenn kein Bildobjekt, Vorlagenbild oder Hintergrund eines
    /// Etiketts der Datei sie mehr nutzt.
    /// </summary>
    public static void PruneAsset(LabelDocument document, string? id)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrEmpty(id) || IsUsed(document, id)) return;
        document.Assets?.RemoveAll(a => a is not null && string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsUsed(LabelDocument document, string id)
    {
        foreach (var label in document.Labels ?? [])
            if (label?.Setup?.Background?.AssetId is { } b && string.Equals(b, id, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var location in ItemTree.All(document))
        {
            string? used = location.Item switch
            {
                ImageItem image => image.AssetId,
                TracingImageItem tracing => tracing.AssetId,
                _ => null,
            };
            if (used is not null && string.Equals(used, id, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// Kennung des Bildes eines Vorlagenbilds (für einen Cache der Oberfläche: gleiche Kennung = gleiches Bild; eine
    /// geänderte verknüpfte Datei hat eine neue); null, wenn es kein Bild hat.
    /// </summary>
    public static string? TracingImageKey(LabelDocument document, TracingImageItem item)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        using var context = ImageContext.Enter(document);
        return ImageSources.Resolve(item, out _)?.Key;
    }

    /// <summary>
    /// Das Bild eines Vorlagenbilds als PNG für die Arbeitsfläche (R1-Rest zu E2): jedes lesbare Format (auch verknüpfte
    /// Dateien und eingebettete Dateien des Dokuments), mit Transparenz, höchstens <paramref name="maxSide"/> Pixel an der
    /// längeren Seite (Vektorbilder genau so groß). Null mit übersetzter Meldung in <paramref name="error"/>.
    /// </summary>
    public static byte[]? TracingPreview(LabelDocument document, TracingImageItem item, int maxSide, out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, 16);
        using var context = ImageContext.Enter(document);
        var source = ImageSources.Resolve(item, out error);
        if (source is null) return null;
        try
        {
            using var lease = ImageCache.Get(source.Key, source.Page, source.Load);
            var image = lease.Image;
            double w = image.IsVector ? image.WidthMm : image.PixelWidth, h = image.IsVector ? image.HeightMm : image.PixelHeight;
            double longer = Math.Max(1e-3, Math.Max(w, h));
            double scale = image.IsVector ? maxSide / longer : Math.Min(1, maxSide / longer);
            int width = Math.Max(1, (int)Math.Round(w * scale)), height = Math.Max(1, (int)Math.Round(h * scale));
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                image.Draw(canvas, SKRect.Create(0, 0, width, height));
            }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
        catch (ImageDecodeException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Verknüpft ein Vorlagenbild mit der Datei <paramref name="fullPath"/> (relativ zum Ordner des Etiketts, wenn sie darin
    /// liegt); eingebettete Daten fallen weg. Die Datei muss sich als Bild lesen lassen.
    /// </summary>
    /// <exception cref="ImageDecodeException">Die Datei lässt sich nicht lesen.</exception>
    public static ImageInfo Link(LabelDocument document, TracingImageItem item, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        var info = Read(ImageSources.ReadFile(fullPath), fullPath);
        string? old = item.AssetId;
        item.Path = LinkPath(BaseDirectory(document), fullPath);
        item.ImageBase64 = "";
        item.AssetId = null;
        PruneAsset(document, old);
        return info;
    }

    /// <summary>
    /// Pfad für eine Verknüpfung: relativ zu <paramref name="baseDirectory"/>, wenn die Datei darin (oder darunter) liegt,
    /// sonst absolut.
    /// </summary>
    public static string LinkPath(string? baseDirectory, string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        string full = Path.GetFullPath(fullPath);
        if (baseDirectory is null) return full;
        string relative = Path.GetRelativePath(Path.GetFullPath(baseDirectory), full);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? full : relative;
    }

    /// <summary>
    /// Ein Etikett wird an einem anderen Ort gespeichert: feste relative Pfade (Bildobjekte, Vorlagenbilder, Hintergründe)
    /// zeigen danach auf dieselben Dateien wie vorher. Pfade mit Platzhaltern bleiben, wie sie sind.
    /// </summary>
    public static void Rebase(LabelDocument document, string? oldDirectory, string? newDirectory)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (oldDirectory is null || newDirectory is null) return;
        string? Move(string? path, bool template)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            string literal = path;
            if (template)
            {
                var parsed = Template.Parse(path);
                if (!parsed.IsValid || parsed.HasPlaceholders) return path;
                literal = parsed.Render(ResolvedLabel.Empty.Values);
            }
            if (Path.IsPathFullyQualified(literal) || ImageSources.LooksLikeBase64(literal) || literal.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return path;
            string moved = LinkPath(newDirectory, Path.Combine(oldDirectory, literal));
            return template ? Template.Escape(moved) : moved;
        }
        foreach (var label in document.Labels ?? [])
            if (label?.Setup?.Background is { } background) background.ImagePath = Move(background.ImagePath, false);
        foreach (var location in ItemTree.All(document))
        {
            switch (location.Item)
            {
                case ImageItem image when ImageSources.UsesPath(image):
                    image.Path = Move(image.Path, true);
                    break;
                case TracingImageItem tracing when tracing.Path is not null:
                    tracing.Path = Move(tracing.Path, false);
                    break;
            }
        }
    }

    /// <summary>Die Dateimuster aller lesbaren Bildformate für Dateidialoge („*.png“ …).</summary>
    public static IReadOnlyList<string> FilePatterns { get; } = [.. ImageFormats.Extensions.Select(e => "*." + e)];

    private static (byte[] Data, string FileName) Named(byte[] data, string? fileName)
    {
        var format = ImageFormats.Detect(data, fileName);
        string name = string.IsNullOrWhiteSpace(fileName) ? "image" + ImageFormats.DefaultExtension(format) : Path.GetFileName(fileName);
        if (Path.GetExtension(name).Length == 0) name += ImageFormats.DefaultExtension(format);
        return (data, name);
    }

    private static double Round(double mm) => Math.Round(mm, 3, MidpointRounding.AwayFromZero);
}
