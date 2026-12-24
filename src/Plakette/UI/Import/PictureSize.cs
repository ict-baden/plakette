// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Devices;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Raster;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.UI.PrinterUx;

namespace Plakette.UI.Import;

/// <summary>Eine Etikettengröße, die der Dialog „Größe des Etiketts“ anbietet.</summary>
/// <param name="Name">Text der Auswahl.</param>
/// <param name="WidthMm">Breite in mm.</param>
/// <param name="HeightMm">Höhe in mm; null = Endlosmaterial, die Länge ergibt sich aus dem Inhalt.</param>
/// <param name="Format">Das Format des Druckers (Material, Katalogeintrag); null = nur die Maße.</param>
internal sealed record PictureTarget(string Name, double WidthMm, double? HeightMm, FamilyFormat? Format);

/// <summary>Die Antwort des Dialogs.</summary>
/// <param name="Fit">Größe, Ausschnitt und Drehung; null = Originalgröße (Import wie ohne Rückfrage).</param>
/// <param name="Format">Das gewählte Format des Druckers; null = eigene Größe.</param>
/// <param name="Dpi">Auflösung des Etiketts.</param>
internal sealed record PictureSizeChoice(PageFitOptions? Fit, FamilyFormat? Format, int Dpi);

/// <summary>
/// Ein PDF oder Bild, das nicht auf die Etiketten des aktiven Druckers passt, mit den Größen, die zur Wahl stehen – die Frage
/// an den Dialog <see cref="PictureSizeDialog"/>. Gefragt wird nur dann (<see cref="For"/>); alles andere öffnet ohne
/// Zwischenfrage in seiner Größe.
/// </summary>
internal sealed class PictureSizeRequest
{
    /// <summary>Größe, die ohne eingelegte Etiketten vorgewählt ist: die üblichen Versandetiketten.</summary>
    internal const double DefaultWidthMm = 100, DefaultHeightMm = 150;

    /// <summary>So viele mm darf die Seite größer sein, ohne dass gefragt wird (wie der Hinweis vor dem Druck).</summary>
    private const double ToleranceMm = MediaFit.ToleranceMm;

    private readonly byte[] _data;

    private PictureSizeRequest(string path, byte[] data, PrinterDefinition printer, PagePicture first, int dpi, double? marginMm, IReadOnlyList<PictureTarget> targets)
    {
        Path = path;
        _data = data;
        Printer = printer;
        WidthMm = first.WidthMm;
        HeightMm = first.HeightMm;
        PageCount = Math.Min(first.PageCount, ImageFileImporter.MaxPages);
        Dpi = dpi;
        MarginMm = marginMm;
        Targets = targets;
    }

    /// <summary>Die Datei.</summary>
    public string Path { get; }

    /// <summary>Der Drucker, auf dessen Etiketten die Seite nicht passt.</summary>
    public PrinterDefinition Printer { get; }

    /// <summary>Breite der ersten Seite in Originalgröße in mm.</summary>
    public double WidthMm { get; }

    /// <summary>Höhe der ersten Seite in mm.</summary>
    public double HeightMm { get; }

    /// <summary>Zahl der Seiten, die Etiketten werden.</summary>
    public int PageCount { get; }

    /// <summary>Auflösung des neuen Etiketts (die des Druckers).</summary>
    public int Dpi { get; }

    /// <summary>Rand, den der Drucker nicht bedrucken kann; null = keiner nötig.</summary>
    public double? MarginMm { get; }

    /// <summary>Die Größen zur Wahl; die erste ist vorgewählt.</summary>
    public IReadOnlyList<PictureTarget> Targets { get; }

    /// <summary>
    /// Liest Seite <paramref name="page"/>. Nennt ein Bild keine Auflösung, gilt die des Druckers: ein Bildpunkt wird ein
    /// Druckpunkt.
    /// </summary>
    /// <exception cref="ImageDecodeException">Die Seite lässt sich nicht lesen.</exception>
    public PagePicture Open(int page) => PagePicture.Open(_data, System.IO.Path.GetFileName(Path), page, Dpi);

    /// <summary>
    /// Die Frage zu <paramref name="path"/>, wenn die erste Seite größer ist als die eingelegten Etiketten des aktiven Druckers
    /// oder breiter, als er drucken kann. null = nicht fragen: kein PDF oder Bild, kein Drucker, ein Bürodrucker, Band, die
    /// Seite passt – oder die Datei lässt sich nicht lesen (das meldet dann der Import).
    /// </summary>
    public static PictureSizeRequest? For(AppState state, string path)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(path);
        if (state.ActivePrinter is null) return null;
        try
        {
            return Read(path) is { } data ? For(state, path, data) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ImageDecodeException
            or InsufficientMemoryException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Wie <see cref="For(AppState, string)"/> für schon gelesene Bytes eines PDF oder Bildes.</summary>
    /// <exception cref="ImageDecodeException">Die Datei lässt sich nicht lesen.</exception>
    internal static PictureSizeRequest? For(AppState state, string path, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(data);
        if (state.ActivePrinter is not { } printer || PrinterFamilies.ForPrinter(printer) is not { } family || family.Type == DeviceType.TapeLabeler) return null;
        var formats = PrinterFamilies.Formats(family, state.Stocks.Entries);
        var loaded = state.LoadedFormat(printer);
        // Brother QL: die breiteste Rolle der Medientabelle
        double? widest = MediaFit.MaxPrintWidthMm(printer) ?? (family.Type == DeviceType.LabelRoll && formats.Count > 0 ? formats.Max(f => f.CrossMm) : null);
        if (loaded is null && widest is null) return null;
        using var first = PagePicture.Open(data, System.IO.Path.GetFileName(path), 1);
        bool fits = (widest is not { } head || first.WidthMm <= head + ToleranceMm)
            && (loaded is null || first.WidthMm <= loaded.WidthMm + ToleranceMm && (IsContinuous(loaded) || first.HeightMm <= loaded.HeightMm + ToleranceMm));
        if (fits) return null;
        // Brother QL: Die Kanten der Rolle erreicht der Druckkopf nicht, deshalb immer mit Rand
        return new PictureSizeRequest(path, data, printer, first, NewLabelChooser.PreferredDpi(family, printer),
            family.Type == DeviceType.LabelRoll ? PageFit.DefaultMarginMm : null, TargetsFor(formats, loaded, widest));
    }

    /// <summary>Die Bytes, wenn der Bild-Import die Datei liest; sonst null.</summary>
    private static byte[]? Read(string path)
    {
        var catalog = PlaketteModules.Current;
        if (!LabelImport.HasImporterFor(catalog, path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > ImageLimits.MaxFileBytes) return null;
        var header = new byte[(int)Math.Min(LabelImport.HeaderBytes, stream.Length)];
        stream.ReadExactly(header);
        if (!string.Equals(catalog.FindImporter(path, header)?.Id, ImageFileImporter.ImporterId, StringComparison.OrdinalIgnoreCase)) return null;
        var data = new byte[stream.Length];
        stream.Position = 0;
        stream.ReadExactly(data);
        return data;
    }

    /// <summary>Die eingelegten Etiketten, 100 × 150 mm (wenn der Drucker so breit druckt), dann die übrigen Formate des Druckers.</summary>
    private static List<PictureTarget> TargetsFor(IReadOnlyList<FamilyFormat> formats, FamilyFormat? loaded, double? widest)
    {
        var targets = new List<PictureTarget>();
        if (loaded is not null) targets.Add(Target(loaded, string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_LoadedName, loaded.Name)));
        var shipping = formats.FirstOrDefault(f => !IsContinuous(f) && Near(f.WidthMm, DefaultWidthMm) && Near(f.HeightMm, DefaultHeightMm));
        if (widest is null || widest >= DefaultWidthMm - ToleranceMm)
            targets.Add(shipping is not null ? Target(shipping, shipping.Name) : new PictureTarget(
                string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Media_Size, DefaultWidthMm, DefaultHeightMm), DefaultWidthMm, DefaultHeightMm, null));
        var others = formats.Where(f => !ReferenceEquals(f, shipping) && f.Key != loaded?.Key).ToList();
        // Schmale Drucker ohne Angabe zur Rolle: das größte Format, das hineinpasst – Endlosmaterial in voller Breite zuerst
        if (targets.Count == 0 && others.Count > 0)
        {
            var largest = others.OrderByDescending(f => f.CrossMm).ThenByDescending(IsContinuous).ThenByDescending(f => f.HeightMm).First();
            targets.Add(Target(largest, largest.Name));
            others.Remove(largest);
        }
        targets.AddRange(others.Select(f => Target(f, f.Name)));
        return targets;
    }

    private static PictureTarget Target(FamilyFormat format, string name)
    {
        if (IsContinuous(format))
            return new PictureTarget(string.Format(CultureInfo.CurrentCulture, PrinterImportStrings.PrinterImport_Size_Continuous, WithSize(Mm(format.WidthMm) + " mm")), format.WidthMm, null, format);
        return new PictureTarget(WithSize(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Media_Size, Mm(format.WidthMm), Mm(format.HeightMm))), format.WidthMm, format.HeightMm, format);

        // „4 × 6 Zoll“, „A6“: Die Seite ist in mm genannt, also auch das Etikett
        string WithSize(string size) => name.Contains(size, StringComparison.OrdinalIgnoreCase) ? name : name + " (" + size + ")";
    }

    private static string Mm(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    private static bool IsContinuous(FamilyFormat format) => format.Length == LengthAxis.Height || format.Media == MediaType.Continuous;

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.5;

    /// <summary>
    /// Übernimmt Material und Katalogeintrag des gewählten Formats in die Etiketten von <paramref name="document"/>; die Maße
    /// bleiben die des Imports (bei Endlosmaterial die Länge des Inhalts).
    /// </summary>
    internal static void ApplyFormat(LabelDocument document, FamilyFormat format)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(format);
        foreach (var label in document.Labels)
        {
            double width = label.Setup.WidthMm, height = label.Setup.HeightMm;
            PrinterFamilies.Apply(label, null, format, format.Length == LengthAxis.Height ? height : null);
            label.Setup.WidthMm = width;
            // Die kürzeste Länge, die Brother QL auf Endlosmaterial schneidet
            label.Setup.HeightMm = format.Length == LengthAxis.Height ? Math.Max(height, BrotherQlMedia.MinContinuousMm) : height;
            PrinterFamilies.KeepMatchingStock(label, format.Stock);
        }
    }
}
