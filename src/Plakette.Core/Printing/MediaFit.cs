// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Model;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;

namespace Plakette.Core.Printing;

/// <summary>
/// Passt das Etikett auf das Material und unter den Druckkopf? Nur Hinweise vor und nach dem Druck (Seite Drucken,
/// Befehlszeile, KI-Assistenten, Druckprotokoll) – gesperrt wird nichts, denn die Angabe auf der Druckerkarte kann veraltet
/// sein. Keine Prüfung bei Bögen und Druck über den Treiber (dort entscheidet der Treiber) und bei Druckergruppen (ihre
/// Mitglieder werden einzeln geprüft).
/// </summary>
public static class MediaFit
{
    /// <summary>Code: Das Etikett hat eine andere Größe als das eingelegte Material.</summary>
    public const string MediaCode = "print.mediaSize";

    /// <summary>Code: Der Druck ist breiter als der Druckkopf.</summary>
    public const string HeadCode = "print.headWidth";

    /// <summary>So viel darf ein Maß abweichen, ohne dass es ein Hinweis wird (Rundung, 4 Zoll = 101,6 mm auf einer 102er-Rolle).</summary>
    public const double ToleranceMm = 1;

    /// <summary>
    /// Die Hinweise für einen Druck von <paramref name="document"/> auf <paramref name="printer"/>: eingelegtes Material
    /// (<see cref="PrinterDefinition.LoadedMedia"/>, Endlosmaterial nur nach der Breite) und größte Druckbreite (Druckköpfe,
    /// sonst Druckerfamilie). Leer = passt oder nicht bekannt.
    /// </summary>
    public static IReadOnlyList<PrintWarning> Check(LabelDocument document, PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(printer);
        if (document.Setup is not { } setup || printer.Kind == PrinterKind.Group || setup.Paper?.Kind == PaperKind.Sheet) return [];
        var language = PrinterLanguages.Resolve(document, printer);
        if (!PrinterLanguages.IsRaw(language)) return [];

        var result = new List<PrintWarning>(2);
        string name = string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;
        // Auf der Rolle ist jede Reihe ein eigenes Format: gedruckt wird die Breite aller Etiketten nebeneinander
        var page = JobGeometry.For(setup);
        if (printer.LoadedMedia is { } media && Mismatch(setup, page, media, language) is { } path)
            result.Add(new PrintWarning(MediaCode, Format(PrintStrings.Print_Media_SizeMismatch,
                Format(DeviceStrings.Device_Media_Size, Mm(setup.WidthMm), Mm(setup.HeightMm)), name, Describe(media)), path));
        if (HeadWidth(printer, language) is { } head && page.PageWidthMm > head + ToleranceMm)
            result.Add(new PrintWarning(HeadCode, Format(PrintStrings.Print_Media_HeadTooNarrow, Mm(page.PageWidthMm), name, Mm(head)), "setup.widthMm"));
        return result;
    }

    /// <summary>
    /// Die größte Druckbreite von <paramref name="printer"/> in mm für ein Etikett ohne eigene Druckersprache; null = nicht
    /// bekannt oder ohne Bedeutung (Druck über den Treiber, Druckergruppe, Band, Brother QL).
    /// </summary>
    internal static double? MaxPrintWidthMm(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (printer.Kind == PrinterKind.Group) return null;
        var language = PrinterLanguages.Resolve(new LabelDocument(), printer);
        return PrinterLanguages.IsRaw(language) ? HeadWidth(printer, language) : null;
    }

    /// <summary>Welches Maß des Etiketts nicht zum eingelegten Material passt (Pfad im Etikett); null = passt oder unbekannt.</summary>
    private static string? Mismatch(LabelSetup setup, JobGeometry page, LoadedMedia media, PrinterLanguage language)
    {
        // Brother P-touch: Die Höhe des Etiketts ist die Breite des Bandes, die Länge ist frei
        if (language == PrinterLanguage.BrotherPt) return media.WidthMm is { } tape && !Near(setup.HeightMm, tape) ? "setup.heightMm" : null;
        // Mehrere Etiketten nebeneinander: Die Karte nennt die ganze Bahn oder ein einzelnes Etikett
        if (media.WidthMm is { } width && !Near(setup.WidthMm, width) && !Near(page.PageWidthMm, width)) return "setup.widthMm";
        if (media.Media == MediaType.Continuous || media.LengthMm is not { } length || setup.VariableLength is not null) return null;
        return Near(setup.HeightMm, length) || Near(page.PageHeightMm, length) ? null : "setup.heightMm";
    }

    /// <summary>
    /// Die größte Druckbreite in mm; null = nicht bekannt: Ziel ohne eingerichteten Drucker, durch das Papier begrenzt oder
    /// Brother (dort gibt es nur die Bänder und Rollen der Medientabelle, der Druck lehnt andere Maße ab).
    /// </summary>
    private static double? HeadWidth(PrinterDefinition printer, PrinterLanguage language)
    {
        if (printer.AdHoc || language is PrinterLanguage.BrotherPt or PrinterLanguage.BrotherQl) return null;
        // Ein ZPL-Drucker druckt auch Etiketten in einer anderen Sprache – dann gilt deren Standardprofil
        var profile = PrinterProfiles.For(printer.Language == language ? printer : printer with { Language = language, ProfileId = null });
        return (printer.HeadWidthMm ?? profile.MaxPrintWidthMm) * Math.Max(1, printer.Heads);
    }

    /// <summary>Nur die Maße des Materials („62 mm endlos“, „100 × 50 mm“), ohne Druckverfahren und Bezeichnung.</summary>
    private static string Describe(LoadedMedia media) =>
        new LoadedMedia { WidthMm = media.WidthMm, LengthMm = media.LengthMm, Media = media.Media == MediaType.Continuous ? MediaType.Continuous : null }.Describe();

    private static bool Near(double a, double b) => Math.Abs(a - b) <= ToleranceMm + 1e-9;

    private static string Mm(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
