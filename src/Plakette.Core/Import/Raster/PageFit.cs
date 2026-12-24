// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Import.Raster;

/// <summary>Ein Rechteck auf einer Seite in mm ab ihrer oberen linken Ecke.</summary>
/// <param name="X">Linke Kante.</param>
/// <param name="Y">Obere Kante.</param>
/// <param name="Width">Breite.</param>
/// <param name="Height">Höhe.</param>
public readonly record struct PageArea(double X, double Y, double Width, double Height);

/// <summary>Welcher Teil einer Seite aufs Etikett kommt.</summary>
public enum PageCropMode
{
    /// <summary>Je Seite der bedruckte Teil (<see cref="PagePicture.Content"/>).</summary>
    Content,
    /// <summary>Die ganze Seite.</summary>
    Page,
    /// <summary>Ein festes Rechteck (<see cref="PageFitOptions.Area"/>), auf jeder Seite dasselbe.</summary>
    Area,
}

/// <summary>
/// Wie eine PDF-Seite oder ein Bild beim Import aufs Etikett kommt: Größe des Etiketts, Ausschnitt, Drehung, Rand. Kommt als
/// Einstellungen des Bild-Imports (<see cref="ImageFileImporter"/>) aus Oberfläche, Befehlszeile und KI-Assistenten; ohne sie
/// wird das Etikett so groß wie die Seite.
/// </summary>
public sealed record PageFitOptions
{
    /// <summary>Schlüssel der Einstellung für die Größe des Etiketts: <c>100x150</c> oder <c>62</c> (Länge nach Inhalt), in mm.</summary>
    public const string FitSetting = "fit";

    /// <summary>Schlüssel der Einstellung für den Ausschnitt: <c>auto</c>, <c>page</c> oder <c>x,y,breite,höhe</c> in mm.</summary>
    public const string CropSetting = "crop";

    /// <summary>Schlüssel der Einstellung für die Drehung im Uhrzeigersinn: <c>auto</c>, <c>0</c>, <c>90</c>, <c>180</c>, <c>270</c>.</summary>
    public const string RotateSetting = "rotate";

    /// <summary>Schlüssel der Einstellung für den freien Rand in mm.</summary>
    public const string MarginSetting = "margin";

    /// <summary>Die Schlüssel aller Einstellungen.</summary>
    public static IReadOnlyList<string> Settings { get; } = [FitSetting, CropSetting, RotateSetting, MarginSetting];

    /// <summary>Größter Rand in mm.</summary>
    public const double MaxMarginMm = 50;

    /// <summary>Kleinste Seite eines Ausschnitts in mm.</summary>
    public const double MinAreaMm = 1;

    /// <summary>Breite des Etiketts in mm; null = so breit wie der Ausschnitt.</summary>
    public double? WidthMm { get; init; }

    /// <summary>Höhe des Etiketts in mm; null = so hoch wie der Ausschnitt (mit <see cref="WidthMm"/>: Endlosmaterial).</summary>
    public double? HeightMm { get; init; }

    /// <summary>Welcher Teil der Seite.</summary>
    public PageCropMode Crop { get; init; } = PageCropMode.Content;

    /// <summary>Das Rechteck bei <see cref="PageCropMode.Area"/>.</summary>
    public PageArea Area { get; init; }

    /// <summary>
    /// Drehung im Uhrzeigersinn in Vierteldrehungen; null = automatisch: gedreht wird nur, wenn dadurch weniger verkleinert
    /// werden muss.
    /// </summary>
    public int? QuarterTurns { get; init; }

    /// <summary>
    /// Freier Rand rundum in mm; null = automatisch: keiner, solange der Ausschnitt in Originalgröße passt, sonst
    /// <see cref="PageFit.DefaultMarginMm"/>.
    /// </summary>
    public double? MarginMm { get; init; }

    /// <summary>Nennt <paramref name="options"/> eine der Einstellungen?</summary>
    public static bool IsRequested(ImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Settings.Any(key => Setting(options, key) is not null);
    }

    /// <summary>Liest die Einstellungen; null = keine angegeben (das Etikett wird so groß wie die Seite).</summary>
    /// <exception cref="LabelImportException">Ein Wert ist ungültig (übersetzte Meldung).</exception>
    public static PageFitOptions? From(ImportOptions options, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(culture);
        if (!IsRequested(options)) return null;
        string? fit = Setting(options, FitSetting), crop = Setting(options, CropSetting), rotate = Setting(options, RotateSetting), margin = Setting(options, MarginSetting);
        LabelImportException Invalid(string key, params object[] args) => new(string.Format(culture, ImportFiles.Text(key, culture), args));

        // Ohne Größe und Ausschnitt (nur Drehung) bleibt es bei der ganzen Seite
        var result = new PageFitOptions { Crop = fit is null ? PageCropMode.Page : PageCropMode.Content };
        if (fit is not null)
        {
            if (!TrySize(fit, out double width, out double? height))
                throw Invalid(nameof(PrinterImportStrings.PrinterImport_Fit_Error_Size), fit, Text(LabelSetup.MinWidthMm), Text(LabelSetup.MaxWidthMm), Text(LabelSetup.MinHeightMm), Text(LabelSetup.MaxHeightMm));
            result = result with { WidthMm = width, HeightMm = height };
        }
        if (crop is not null)
        {
            if (Is(crop, "auto")) result = result with { Crop = PageCropMode.Content };
            else if (Is(crop, "page", "seite")) result = result with { Crop = PageCropMode.Page };
            else if (TryArea(crop, out var area)) result = result with { Crop = PageCropMode.Area, Area = area };
            else throw Invalid(nameof(PrinterImportStrings.PrinterImport_Fit_Error_Crop), crop);
        }
        if (rotate is not null)
        {
            if (Is(rotate, "auto")) result = result with { QuarterTurns = null };
            else if (int.TryParse(rotate, NumberStyles.None, CultureInfo.InvariantCulture, out int degrees) && degrees is 0 or 90 or 180 or 270)
                result = result with { QuarterTurns = degrees / 90 };
            else throw Invalid(nameof(PrinterImportStrings.PrinterImport_Fit_Error_Rotate), rotate);
        }
        if (margin is not null)
        {
            if (result.WidthMm is not { } width) throw Invalid(nameof(PrinterImportStrings.PrinterImport_Fit_Error_MarginAlone));
            if (!TryNumber(margin, out double mm) || mm > MaxMarginMm || 2 * mm > Math.Min(width, result.HeightMm ?? width) - MinAreaMm)
                throw Invalid(nameof(PrinterImportStrings.PrinterImport_Fit_Error_Margin), margin);
            result = result with { MarginMm = mm };
        }
        return result;

        string Text(double value) => value.ToString("0.##", culture);
    }

    /// <summary>Diese Angaben als Einstellungen des Bild-Imports (Umkehrung von <see cref="From"/>).</summary>
    public Dictionary<string, string> ToSettings()
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [CropSetting] = Crop switch
            {
                PageCropMode.Page => "page",
                PageCropMode.Area => string.Join(",", Number(Area.X), Number(Area.Y), Number(Area.Width), Number(Area.Height)),
                _ => "auto",
            },
            [RotateSetting] = QuarterTurns is { } turns ? (((turns % 4 + 4) % 4) * 90).ToString(CultureInfo.InvariantCulture) : "auto",
        };
        if (WidthMm is { } width) settings[FitSetting] = HeightMm is { } height ? Number(width) + "x" + Number(height) : Number(width);
        if (MarginMm is { } margin) settings[MarginSetting] = Number(margin);
        return settings;

        static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string? Setting(ImportOptions options, string key) =>
        options.Settings.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static bool Is(string text, params string[] words) => words.Contains(text, StringComparer.OrdinalIgnoreCase);

    /// <summary>„100x150“ oder „62“ (nur die Breite), mit Punkt oder Komma.</summary>
    private static bool TrySize(string text, out double width, out double? height)
    {
        height = null;
        var parts = text.Split(['x', 'X', '×', '*']);
        if (parts.Length > 2 || !TryNumber(parts[0], out width) || width < LabelSetup.MinWidthMm || width > LabelSetup.MaxWidthMm)
        {
            width = 0;
            return false;
        }
        if (parts.Length == 1) return true;
        if (!TryNumber(parts[1], out double mm) || mm < LabelSetup.MinHeightMm || mm > LabelSetup.MaxHeightMm) return false;
        height = mm;
        return true;
    }

    /// <summary>„10,20,100,150“ bzw. mit Strichpunkten „10,5;20;100;150“ (dann auch mit Dezimalkomma).</summary>
    private static bool TryArea(string text, out PageArea area)
    {
        area = default;
        var parts = text.Split(text.Contains(';', StringComparison.Ordinal) ? ';' : ',');
        if (parts.Length != 4) return false;
        var values = new double[4];
        for (int i = 0; i < 4; i++)
            if (!TryNumber(parts[i], out values[i])) return false;
        if (values[2] < MinAreaMm || values[3] < MinAreaMm) return false;
        area = new PageArea(values[0], values[1], values[2], values[3]);
        return true;
    }

    /// <summary>Eine Zahl ab 0 mit Punkt oder Komma, ohne Tausendertrenner und Exponent.</summary>
    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value <= 100_000;
}

/// <summary>Wo der Ausschnitt einer Seite auf dem Etikett liegt.</summary>
/// <param name="Area">Der Ausschnitt auf der Seite (vor dem Drehen).</param>
/// <param name="QuarterTurns">Vierteldrehungen im Uhrzeigersinn (0 … 3).</param>
/// <param name="Scale">Maßstab gegenüber der Seite.</param>
/// <param name="Percent">Maßstab für die Anzeige in ganzen Prozent; 100 = Originalgröße.</param>
/// <param name="LabelWidthMm">Breite des Etiketts.</param>
/// <param name="LabelHeightMm">Höhe des Etiketts.</param>
/// <param name="X">Linke Kante des Bildes auf dem Etikett.</param>
/// <param name="Y">Obere Kante.</param>
/// <param name="Width">Breite des Bildes.</param>
/// <param name="Height">Höhe des Bildes.</param>
/// <param name="TrimmedMm">So viel fehlt an den Kanten zusammen, damit es bei 100 % bleibt; 0 = nichts.</param>
public sealed record PagePlacement(PageArea Area, int QuarterTurns, double Scale, int Percent, double LabelWidthMm, double LabelHeightMm,
    double X, double Y, double Width, double Height, double TrimmedMm);

/// <summary>
/// Bringt den Ausschnitt einer Seite auf die Etikettengröße. Es wird nie vergrößert und nur verkleinert, wenn der Ausschnitt
/// sonst nicht passt: Barcodes behalten so die Breite ihrer Striche.
/// </summary>
public static class PageFit
{
    /// <summary>Freier Rand in mm, wenn der Ausschnitt verkleinert werden muss (bei kleinen Etiketten höchstens 5 % der kürzeren Seite).</summary>
    public const double DefaultMarginMm = 2;

    /// <summary>
    /// So viel darf der Ausschnitt größer sein als der Platz, ohne dass er verkleinert wird (beide Kanten zusammen): Ein
    /// Rahmen am Rand eines Etiketts ist mit seiner Linie etwas größer als das Etikett selbst. Der Überstand fällt weg.
    /// </summary>
    public const double ToleranceMm = 1;

    /// <summary>Unter diesem Maßstab weist der Bericht auf die Lesbarkeit der Barcodes hin.</summary>
    public const int ReadablePercent = 80;

    /// <summary>
    /// Legt <paramref name="area"/> einer Seite <paramref name="pageWidth"/> × <paramref name="pageHeight"/> mm aufs Etikett,
    /// mittig und auf ganze Punkte der Auflösung <paramref name="dpi"/>. <paramref name="original"/> ist der Maßstab, der als
    /// Originalgröße gilt (<see cref="PagePicture.OriginalScale"/>).
    /// </summary>
    public static PagePlacement Place(PageFitOptions options, double pageWidth, double pageHeight, PageArea area, int dpi, double original = 1)
    {
        ArgumentNullException.ThrowIfNull(options);
        double dots = Units.DotsPerMm(dpi);
        // Wo keine Größe vorgegeben ist, begrenzt nur das größte Etikett
        double maxWidth = options.WidthMm ?? LabelSetup.MaxWidthMm, maxHeight = options.HeightMm ?? LabelSetup.MaxHeightMm;
        double shrinkMargin = options.MarginMm ?? (options.WidthMm is null ? 0 : Math.Min(DefaultMarginMm, 0.05 * Math.Min(maxWidth, options.HeightMm ?? maxWidth)));

        int turns = options.QuarterTurns is { } fixedTurns ? ((fixedTurns % 4) + 4) % 4 : Scale(1) > Scale(0) + 1e-6 ? 1 : 0;
        bool turned = turns % 2 == 1;
        double scale = Scale(turns);
        double margin = scale < original ? shrinkMargin : options.MarginMm ?? 0;
        double contentWidth = (turned ? area.Height : area.Width) * scale, contentHeight = (turned ? area.Width : area.Height) * scale;
        double labelWidth = options.WidthMm ?? Label(contentWidth, LabelSetup.MinWidthMm, maxWidth);
        double labelHeight = options.HeightMm ?? Label(contentHeight, LabelSetup.MinHeightMm, maxHeight);

        // Ganze Punkte: Dann wird der Ausschnitt im Druck genau 1 : 1 gerastert und nicht noch einmal um einen Punkt gestreckt
        double width = WholeDots(contentWidth, labelWidth), height = WholeDots(contentHeight, labelHeight);
        double trimmed = Math.Max(contentWidth - labelWidth, contentHeight - labelHeight);
        var (x, cropWidth) = Along(area.X, area.Width, (turned ? height : width) / scale, pageWidth);
        var (y, cropHeight) = Along(area.Y, area.Height, (turned ? width : height) / scale, pageHeight);
        int percent = scale >= original ? 100 : Math.Clamp((int)Math.Floor(scale / original * 100 + 1e-6), 1, 99);
        return new PagePlacement(new PageArea(x, y, cropWidth, cropHeight), turns, scale, percent, labelWidth, labelHeight,
            Round((labelWidth - width) / 2), Round((labelHeight - height) / 2), Round(width), Round(height), trimmed > 0.05 ? Round(trimmed) : 0);

        double Scale(int quarterTurns)
        {
            double w = quarterTurns % 2 == 1 ? area.Height : area.Width, h = quarterTurns % 2 == 1 ? area.Width : area.Height;
            double free = 2 * (options.MarginMm ?? 0) - ToleranceMm;
            if (w * original <= maxWidth - free && h * original <= maxHeight - free) return original;
            return Math.Min(original, Math.Min((maxWidth - 2 * shrinkMargin) / w, (maxHeight - 2 * shrinkMargin) / h));
        }

        double Label(double content, double min, double max) => Math.Clamp(Round(content + 2 * margin), min, max);

        double WholeDots(double mm, double max) => Math.Max(1, Math.Min(Math.Round(mm * dots, MidpointRounding.AwayFromZero), Math.Floor(max * dots + 1e-6))) / dots;
    }

    /// <summary>
    /// Der Ausschnitt entlang einer Kante mit der Länge <paramref name="wanted"/> statt <paramref name="size"/>, mittig und
    /// innerhalb der Seite.
    /// </summary>
    private static (double Start, double Size) Along(double start, double size, double wanted, double page)
    {
        double length = Math.Min(wanted, page);
        return (Math.Clamp(start + (size - length) / 2, 0, page - length), length);
    }

    /// <summary>mm auf 2 Nachkommastellen (wie im Designer).</summary>
    private static double Round(double mm) => Math.Round(mm, 2, MidpointRounding.AwayFromZero);
}
