// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;

namespace Plakette.Core.Import.Raster;

/// <summary>
/// Eingebauter Import von Bilddateien als neues Etikett (Spezifikation §7 C18c): PNG, BMP, JPEG, GIF (erstes Bild), TIFF,
/// WebP und PDF. Jede Seite (TIFF, PDF) wird ein Etikett in der Größe des Bildes mit dem Bild als eingebettetem Bildobjekt
/// an (0, 0). Das ist kein Ersatz für das Einfügen eines Bildes im Designer: Es entsteht ein neues Etikett.
/// </summary>
/// <remarks>
/// <para>
/// Größe: aus der Auflösung der Datei (PNG <c>pHYs</c>, JPEG JFIF, BMP, TIFF; PDF aus der Seitengröße). Nennt die Datei
/// keine, gilt die Einstellung <c>dpi</c> bzw. 203 dpi, mit Hinweis im Bericht. Größer als das größte Etikett
/// (<see cref="LabelSetup.MaxWidthMm"/> × <see cref="LabelSetup.MaxHeightMm"/>) wird proportional verkleinert, kleiner als
/// das kleinste Etikett vergrößert nur das Etikett – beides mit Hinweis.
/// </para>
/// <para>
/// Gelesen wird mit den Bildlesern von Plakette (<see cref="LabelImages"/>; PDF über PDFium, das ohnehin für PDF-Bilder
/// dabei ist). Einstellungen: <c>dpi</c> (203, 300, 600) = Auflösung des Etiketts und – ohne Angabe in der Datei – des
/// Bildes; <c>label</c> = nur diese Seite (ab 1); <c>fit</c>, <c>crop</c>, <c>rotate</c> und <c>margin</c> bringen die Seiten
/// auf eine Etikettengröße (<see cref="PageFitOptions"/>) – ohne sie bleibt das Etikett so groß wie die Seite.
/// </para>
/// </remarks>
public sealed class ImageFileImporter : ILabelImporter, IImportMessages
{
    /// <summary>Kennung des Importers.</summary>
    public const string ImporterId = "image";

    /// <summary>Schlüssel der Einstellung für die Auflösung.</summary>
    public const string DpiSetting = "dpi";

    /// <summary>Schlüssel der Einstellung für die Auswahl einer Seite.</summary>
    public const string LabelSetting = "label";

    /// <summary>Auflösung, wenn weder Datei noch Einstellung eine nennen.</summary>
    public const int DefaultDpi = 203;

    /// <summary>Höchstzahl der Seiten (TIFF, PDF), die Etiketten werden.</summary>
    public const int MaxPages = 100;

    /// <summary>Die Formate, die dieser Importer liest.</summary>
    private static readonly ImageFormat[] s_formats =
        [ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp, ImageFormat.Gif, ImageFormat.Tiff, ImageFormat.WebP, ImageFormat.Pdf];

    /// <inheritdoc/>
    public string Id => ImporterId;

    /// <inheritdoc/>
    public string DisplayName => PrinterImportStrings.PrinterImport_Image_DisplayName;

    /// <inheritdoc/>
    public IReadOnlyList<string> Extensions { get; } = [.. s_formats.SelectMany(ImageFormats.ExtensionsOf).Where(e => e != "rle").Select(e => "." + e)];

    /// <inheritdoc/>
    public IImportMessages? Messages => this;

    /// <summary>Meldet den Importer im Katalog an (beim Start der App, in Tests).</summary>
    public static void Register(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        catalog.AddImporter(new ImageFileImporter());
    }

    /// <inheritdoc/>
    /// <remarks>Am Inhalt erkannt (Kennung der Datei, <see cref="ImageFormats.Detect"/>), nicht an der Endung allein.</remarks>
    public bool CanImport(string fileName, ReadOnlySpan<byte> header) => s_formats.Contains(ImageFormats.Detect(header, fileName));

    /// <inheritdoc/>
    public ImportResult Import(Stream input, string sourceName, ImportOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        var culture = options.Culture ?? CultureInfo.CurrentUICulture;
        byte[] data = ImportFiles.ReadAll(input, Math.Min(options.MaxInputBytes, ImageLimits.MaxFileBytes), sourceName, culture);
        int? setting = ImportFiles.Dpi(options, DpiSetting, culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_Error_Dpi), culture));
        var fit = PageFitOptions.From(options, culture);
        var format = ImageFormats.Detect(data, sourceName);
        if (!s_formats.Contains(format))
            throw new LabelImportException(string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_Error_Read), culture), sourceName,
                ImageStrings.ResourceManager.GetString(nameof(ImageStrings.Image_Error_Format), culture) ?? ImageStrings.Image_Error_Format));

        var report = new ImportReport(Id, sourceName);
        var document = new LabelDocument { Labels = [] };
        string name = Path.GetFileNameWithoutExtension(sourceName);
        try
        {
            if (fit is not null)
            {
                FitPages(document, data, sourceName, format, fit, setting, name, report, culture, cancellationToken);
                ImportFiles.SelectLabel(document, options, LabelSetting, culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_Error_Label), culture));
                return new ImportResult(document, report);
            }
            var first = LabelImages.Read(data, sourceName, 1);
            int pages = Math.Min(first.PageCount, MaxPages);
            if (first.PageCount > MaxPages)
                report.Add(ImportOutcome.Missing, "limit.pages", null, null, Number(MaxPages, culture), Number(first.PageCount, culture));
            var fileDpi = FileDpi(data, format, first);
            for (int page = 1; page <= pages; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = page == 1 ? first : LabelImages.Read(data, sourceName, page);
                string? where = first.PageCount > 1 ? string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_LocationPage), culture), page) : null;
                document.Labels.Add(Label(document, data, sourceName, info, format, page, page == 1 ? fileDpi : FileDpi(data, format, info), setting,
                    first.PageCount > 1 ? string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_LabelNamePage), culture), name, page) : name, where, report, culture));
            }
        }
        catch (ImageDecodeException ex)
        {
            throw new LabelImportException(string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_Error_Read), culture), sourceName, ex.Message), ex);
        }
        catch (Exception ex) when (ex.GetType() == typeof(Exception) || ex is InvalidOperationException or ArgumentException or InsufficientMemoryException)
        {
            // SEC-017: Skia meldet fehlenden Speicher für ein Bild als System.Exception – ein Fehler der Datei, kein Absturz
            System.Diagnostics.Trace.TraceWarning($"Plakette: Import des Bildes „{sourceName}“ abgebrochen: {ex.GetType().Name} {ex.Message}");
            // Der Typname steht nur im Trace; der Benutzer bekommt einen übersetzten Grund
            throw new LabelImportException(string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_Error_Resources), culture), sourceName), ex);
        }
        ImportFiles.SelectLabel(document, options, LabelSetting, culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_Error_Label), culture));
        return new ImportResult(document, report);
    }

    /// <summary>Ein Etikett mit dem Bild einer Seite in Originalgröße.</summary>
    private static LabelDefinition Label(LabelDocument document, byte[] data, string sourceName, ImageInfo info, ImageFormat format, int page,
        double? fileDpi, int? setting, string name, string? where, ImportReport report, CultureInfo culture)
    {
        double width = info.WidthMm, height = info.HeightMm;
        if (info.IsVector || fileDpi is not null)
        {
            if (!info.IsVector) report.Add(ImportOutcome.Taken, "dpi.file", where, null, Number(Math.Round(fileDpi!.Value), culture));
        }
        else
        {
            // Ohne Angabe in der Datei: Einstellung bzw. 203 dpi
            int dpi = setting ?? DefaultDpi;
            width = info.PixelWidth * Units.MmPerInch / dpi;
            height = info.PixelHeight * Units.MmPerInch / dpi;
            report.Add(ImportOutcome.Approximated, "dpi.assumed", where, null, Number(dpi, culture));
        }

        // Originalgröße des Bildes, wie der Importer sie bestimmt hat (vor dem Verkleinern): „Originalgröße“ im Designer
        // stellt dann genau diese Größe wieder her, auch ohne Auflösung in der Datei (der Bildleser nähme 96 dpi an)
        double originalWidth = Round(width), originalHeight = Round(height);
        double scale = Math.Min(1, Math.Min(LabelSetup.MaxWidthMm / width, LabelSetup.MaxHeightMm / height));
        if (scale < 1)
        {
            report.Add(ImportOutcome.Approximated, "scaled", where, null, Mm(width, culture), Mm(height, culture), Mm(width * scale, culture), Mm(height * scale, culture));
            width *= scale;
            height *= scale;
        }
        width = Math.Max(Round(width), LabelValidator.MinSizeMm);
        height = Math.Max(Round(height), LabelValidator.MinSizeMm);
        double labelWidth = Math.Max(width, LabelSetup.MinWidthMm), labelHeight = Math.Max(height, LabelSetup.MinHeightMm);
        if (labelWidth > width || labelHeight > height)
            report.Add(ImportOutcome.Approximated, "small", where, null, Mm(width, culture), Mm(height, culture), Mm(labelWidth, culture), Mm(labelHeight, culture));

        int labelDpi = LabelDpi(setting, fileDpi);
        var label = new LabelDefinition
        {
            Name = name,
            OriginalFileName = sourceName,
            Setup = new LabelSetup { WidthMm = labelWidth, HeightMm = labelHeight, Dpi = labelDpi },
        };
        var item = new ImageItem { X = 0, Y = 0, WidthMm = width, HeightMm = height, KeepAspectRatio = true, Page = page };
        LabelImages.Embed(document, item, data, sourceName);
        item.OriginalWidthMm = originalWidth;
        item.OriginalHeightMm = originalHeight;
        label.MainPage.Items.Add(item);
        report.Add(ImportOutcome.Taken, info.IsVector ? "vector" : "image", where, item.Id,
            Number(info.PixelWidth, culture), Number(info.PixelHeight, culture), FormatName(format), Mm(width, culture), Mm(height, culture));
        return label;
    }

    /// <summary>Auflösung des Etiketts: Einstellung, sonst die der Datei, wenn Plakette sie kennt, sonst 203 dpi.</summary>
    private static int LabelDpi(int? setting, double? fileDpi) =>
        setting ?? (fileDpi is { } d && Units.SupportedDpi.FirstOrDefault(s => Math.Abs(s - d) < 1) is var known and > 0 ? known : DefaultDpi);

    /// <summary>
    /// Alle Seiten auf die Etikettengröße gebracht (<see cref="PageFit"/>): je Seite ein Etikett mit dem Ausschnitt in der
    /// Mitte. Ein PDF bleibt Vektor – seine Seiten bekommen nur einen anderen sichtbaren Bereich –, ein Rasterbild behält
    /// seine Pixel. In Druckpunkte gewandelt wird erst beim Drucken, genau einmal.
    /// </summary>
    private static void FitPages(LabelDocument document, byte[] data, string sourceName, ImageFormat format, PageFitOptions fit, int? setting,
        string name, ImportReport report, CultureInfo culture, CancellationToken cancellationToken)
    {
        var crops = new List<PdfPageCrop>();
        var items = new List<ImageItem>();
        int pages = 1;
        for (int page = 1; page <= pages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var picture = PagePicture.Open(data, sourceName, page, setting);
            bool several = picture.PageCount > 1;
            if (page == 1)
            {
                pages = Math.Min(picture.PageCount, MaxPages);
                if (picture.PageCount > MaxPages)
                    report.Add(ImportOutcome.Missing, "limit.pages", null, null, Number(MaxPages, culture), Number(picture.PageCount, culture));
            }
            string? where = several ? string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_LocationPage), culture), page) : null;
            if (picture.AssumedDpi is { } assumed) report.Add(ImportOutcome.Approximated, "dpi.assumed", where, null, Number(assumed, culture));
            else if (picture.FileDpi is { } fileDpi) report.Add(ImportOutcome.Taken, "dpi.file", where, null, Number(Math.Round(fileDpi), culture));

            int dpi = LabelDpi(setting, picture.FileDpi);
            var place = PageFit.Place(fit, picture.WidthMm, picture.HeightMm, SectionOf(picture, fit, where, report, culture), dpi, picture.OriginalScale(dpi));
            var label = new LabelDefinition
            {
                Name = several ? string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Image_LabelNamePage), culture), name, page) : name,
                OriginalFileName = sourceName,
                Setup = new LabelSetup { WidthMm = place.LabelWidthMm, HeightMm = place.LabelHeightMm, Dpi = dpi },
            };
            // Nur die Breite vorgegeben: Die Länge ergibt sich aus dem Inhalt, das geht nur auf Endlosmaterial
            if (fit is { WidthMm: not null, HeightMm: null }) label.Setup.Media = MediaType.Continuous;
            var item = new ImageItem
            {
                X = place.X,
                Y = place.Y,
                WidthMm = place.Width,
                HeightMm = place.Height,
                KeepAspectRatio = true,
                DitherMode = picture.IsHalftone ? DitherMode.Auto : DitherMode.Threshold,
            };
            label.MainPage.Items.Add(item);
            document.Labels.Add(label);
            if (picture.IsVector)
            {
                item.Page = page;
                items.Add(item);
                if (place.QuarterTurns != 0 || !Covers(place.Area, picture))
                    crops.Add(new PdfPageCrop(page, place.Area.X, place.Area.Y, place.Area.Width, place.Area.Height, place.QuarterTurns));
            }
            else if (picture.CropPixels(place) is { } png) LabelImages.Embed(document, item, png, Path.ChangeExtension(sourceName, ".png"));
            else
            {
                item.Page = page;
                LabelImages.Embed(document, item, data, sourceName);
                item.OriginalWidthMm = Round(picture.WidthMm);
                item.OriginalHeightMm = Round(picture.HeightMm);
            }
            Describe(place, item, where, report, culture);
        }
        if (items.Count == 0) return;
        // Erst jetzt, alle Seiten in einem Zug: Die Etiketten teilen sich eine eingebettete Datei
        byte[] cropped = crops.Count == 0 ? data : PdfDecoder.Crop(data, crops);
        foreach (var item in items) LabelImages.Embed(document, item, cropped, sourceName);
    }

    /// <summary>Der Teil der Seite, der aufs Etikett kommt; ein leeres Blatt bleibt ganz.</summary>
    /// <exception cref="LabelImportException">Das vorgegebene Rechteck liegt nicht auf der Seite.</exception>
    private static PageArea SectionOf(PagePicture picture, PageFitOptions fit, string? where, ImportReport report, CultureInfo culture)
    {
        if (fit.Crop == PageCropMode.Page) return picture.Whole;
        if (fit.Crop == PageCropMode.Content)
        {
            if (picture.Content is { } content) return content;
            report.Add(ImportOutcome.Approximated, "fit.empty", where, null);
            return picture.Whole;
        }
        var area = fit.Area;
        double width = Math.Min(area.X + area.Width, picture.WidthMm) - area.X, height = Math.Min(area.Y + area.Height, picture.HeightMm) - area.Y;
        if (width < PageFitOptions.MinAreaMm || height < PageFitOptions.MinAreaMm)
            throw new LabelImportException(string.Format(culture, ImportFiles.Text(nameof(PrinterImportStrings.PrinterImport_Fit_Error_Outside), culture),
                picture.Page, Mm(picture.WidthMm, culture), Mm(picture.HeightMm, culture)));
        return area with { Width = width, Height = height };
    }

    /// <summary>Ist der Ausschnitt die ganze Seite (bis auf Bruchteile eines Druckpunkts)?</summary>
    private static bool Covers(PageArea area, PagePicture picture) =>
        area.X < 0.05 && area.Y < 0.05 && area.X + area.Width > picture.WidthMm - 0.05 && area.Y + area.Height > picture.HeightMm - 0.05;

    /// <summary>Was mit einer eingepassten Seite geschah (Bericht).</summary>
    private static void Describe(PagePlacement place, ImageItem item, string? where, ImportReport report, CultureInfo culture)
    {
        report.Add(ImportOutcome.Taken, "fit", where, item.Id, Mm(place.Area.Width, culture), Mm(place.Area.Height, culture),
            Mm(place.LabelWidthMm, culture), Mm(place.LabelHeightMm, culture), Number(place.Percent, culture));
        if (place.QuarterTurns != 0) report.Add(ImportOutcome.Taken, "fit.turned", where, item.Id, Number(place.QuarterTurns * 90, culture));
        if (place.TrimmedMm > 0) report.Add(ImportOutcome.Taken, "fit.trimmed", where, item.Id, Mm(place.TrimmedMm, culture));
        if (place.Percent < PageFit.ReadablePercent) report.Add(ImportOutcome.Approximated, "fit.small", where, item.Id, Number(place.Percent, culture));
    }

    /// <summary>
    /// Die Auflösung, die die Datei selbst nennt; null = keine. PNG, JPEG und BMP aus dem Kopf; TIFF über die Größe, die der
    /// Leser aus dem Tag berechnet hat (ohne Tag nimmt er 96 dpi an – das gilt hier als „keine Angabe“).
    /// </summary>
    internal static double? FileDpi(byte[] data, ImageFormat format, ImageInfo info)
    {
        if (info.IsVector) return null;
        if (format is ImageFormat.Png or ImageFormat.Jpeg or ImageFormat.Bmp) return ImageDecoder.Resolution(data, format).X;
        if (format != ImageFormat.Tiff || info.WidthMm <= 0) return null;
        double dpi = info.PixelWidth * Units.MmPerInch / info.WidthMm;
        return Math.Abs(dpi - ImageLimits.DefaultDpi) < 0.01 ? null : dpi;
    }

    /// <inheritdoc/>
    public string? Format(string code, IReadOnlyList<string> arguments, CultureInfo culture) =>
        ImportFiles.Format("PrinterImport_Image_Report_", code, arguments, culture);

    /// <summary>Alle Codes des Berichts (Tests prüfen, dass jeder einen Text in allen Sprachen hat).</summary>
    internal static IReadOnlyList<string> Codes { get; } = ["image", "vector", "dpi.file", "dpi.assumed", "scaled", "small", "limit.pages",
        "fit", "fit.turned", "fit.trimmed", "fit.small", "fit.empty"];

    private static string FormatName(ImageFormat format) => format == ImageFormat.Jpeg ? "JPEG" : format.ToString().ToUpperInvariant();

    private static string Number(double value, CultureInfo culture) => value.ToString("0", culture);

    private static string Mm(double value, CultureInfo culture) => value.ToString("0.##", culture);

    /// <summary>mm auf 2 Nachkommastellen (Etikettengröße wie im Designer).</summary>
    private static double Round(double mm) => Math.Round(mm, 2, MidpointRounding.AwayFromZero);
}
