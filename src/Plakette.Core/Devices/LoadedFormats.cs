// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Catalog;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;

namespace Plakette.Core.Devices;

/// <summary>
/// Verbindet die gemerkte eingelegte Rolle eines Druckers (<see cref="PrinterDefinition.LoadedMedia"/>) mit den passenden
/// Formaten seiner Familie (<see cref="PrinterFamilies.Formats"/>): beim Anlegen eines Druckers wird aus einem gewählten
/// Format die eingelegte Rolle, und ein neues Etikett für diesen Drucker bekommt das Format der eingelegten Rolle
/// vorausgewählt (<see cref="For"/>). Ohne gemerkte Rolle gibt es keine Vorauswahl.
/// </summary>
public static class LoadedFormats
{
    /// <summary>Schlüssel eines Formats, das nur aus den Maßen der eingelegten Rolle entsteht (kein Eintrag der Liste passt).</summary>
    public const string LoadedKey = "loaded";

    /// <summary>Spielraum beim Vergleich der Maße in mm.</summary>
    private const double ToleranceMm = 0.6;

    /// <summary>
    /// Das vorausgewählte Format eines neuen Etiketts für <paramref name="printer"/>: das Format seiner Familie, das zur
    /// gemerkten eingelegten Rolle passt (<see cref="Match"/>); null = keine Rolle gemerkt, keine Familie (z. B. eine
    /// Druckergruppe) oder die Angaben reichen nicht (z. B. nur das Druckverfahren). Gedacht für jede Oberfläche, die ein
    /// neues Etikett für einen Drucker anlegt (Startseite, einfache Ansicht, Assistent).
    /// </summary>
    /// <param name="printer">Der eingerichtete Drucker.</param>
    /// <param name="stocks">Der Etikettenkatalog (z. B. <c>AppState.Stocks.Entries</c>).</param>
    public static FamilyFormat? For(PrinterDefinition printer, IEnumerable<LabelStock> stocks)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(stocks);
        if (printer.LoadedMedia is null || PrinterFamilies.ForPrinter(printer) is not { } family) return null;
        return Match(family, PrinterFamilies.Formats(family, stocks), printer.LoadedMedia);
    }

    /// <summary>
    /// Das Format aus <paramref name="formats"/>, das zur eingelegten Rolle <paramref name="media"/> passt: zuerst nach der
    /// Bezeichnung (so wie <see cref="ToMedia"/> sie setzt), dann nach den Maßen – Band bzw. Endlosrolle nach der Breite,
    /// Einzeletiketten nach Breite, Länge und Materialart (falls die Rolle eine nennt). Passt keins, aber die Maße
    /// reichen, ein eigenes Format mit dem Schlüssel <see cref="LoadedKey"/> (nicht bei Band und Brother QL: dort gilt nur
    /// die Tabelle). null = keine Rolle oder zu wenig Angaben.
    /// </summary>
    public static FamilyFormat? Match(PrinterFamily family, IReadOnlyList<FamilyFormat> formats, LoadedMedia? media)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(formats);
        if (media is null) return null;
        if (media.Name is { } name && formats.FirstOrDefault(f => string.Equals(LoadedMedia.CleanName(f.Name), name, StringComparison.CurrentCultureIgnoreCase)) is { } named
            && Fits(named, media))
            return named;
        if (media.WidthMm is not { } width) return null;
        switch (family.Type)
        {
            case DeviceType.TapeLabeler:
            {
                var tape = BrotherPtMedia.Find(width);
                return formats.FirstOrDefault(f => Near(f.CrossMm, width) || tape is not null && Near(f.CrossMm, tape.NominalMm));
            }
            case DeviceType.LabelRoll:
                return media.Media == MediaType.Continuous || media.LengthMm is null
                    ? formats.FirstOrDefault(f => f.Length == LengthAxis.Height && Near(f.WidthMm, width))
                    : formats.FirstOrDefault(f => f.Length == LengthAxis.None && Near(f.WidthMm, width) && Near(f.HeightMm, media.LengthMm.Value));
        }
        if (media.Media == MediaType.Continuous)
        {
            return formats.FirstOrDefault(f => f.Media == MediaType.Continuous && Near(f.WidthMm, width))
                ?? Own(width, PrinterFamilies.DefaultLengthMm, MediaType.Continuous, media);
        }
        if (media.LengthMm is not { } length) return null;
        // Gleiche Größe und – falls bekannt – gleiche Materialart (eine Schwarzmarkenrolle ist kein Format mit Lücke)
        var sameSize = formats.Where(f => f.Media != MediaType.Continuous && Near(f.WidthMm, width) && Near(f.HeightMm, length)).ToList();
        var match = media.Media is { } kind ? sameSize.FirstOrDefault(f => f.Media == kind) : sameSize.FirstOrDefault(f => f.Media == MediaType.Gap) ?? sameSize.FirstOrDefault();
        return match ?? Own(width, length, media.Media ?? MediaType.Gap, media);
    }

    /// <summary>
    /// Die eingelegte Rolle zu einem gewählten Format (Quelle: der Benutzer): Band bzw. Endlosrolle mit ihrer Breite, sonst
    /// Breite und Länge eines Etiketts mit der Materialart des Formats; die Bezeichnung ist der Name des Formats.
    /// <paramref name="method"/> übernimmt ein vom Drucker gemeldetes Druckverfahren.
    /// </summary>
    public static LoadedMedia ToMedia(FamilyFormat format, PrintMethod? method = null)
    {
        ArgumentNullException.ThrowIfNull(format);
        bool continuous = format.Length != LengthAxis.None || format.Media == MediaType.Continuous;
        var media = LoadedMedia.Normalize(new LoadedMedia
        {
            WidthMm = format.CrossMm,
            LengthMm = continuous ? null : format.HeightMm,
            Media = continuous ? MediaType.Continuous : format.Media,
            Method = method,
            Name = format.Key == LoadedKey ? null : format.Name,
            Source = LoadedMediaSource.User,
        });
        return media ?? new LoadedMedia { Name = LoadedMedia.CleanName(format.Name) };
    }

    /// <summary>Passt ein Format nach Namen auch in der Breite (falls die Rolle eine nennt)?</summary>
    private static bool Fits(FamilyFormat format, LoadedMedia media) => media.WidthMm is not { } width || Near(format.CrossMm, width);

    private static bool Near(double a, double b) => Math.Abs(a - b) <= ToleranceMm;

    /// <summary>Ein Format nur aus den Maßen der Rolle (Name: die Bezeichnung der Rolle, sonst die Maße).</summary>
    private static FamilyFormat Own(double width, double length, MediaType kind, LoadedMedia media)
    {
        string size = string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_TestFormat_Size, Mm(width), Mm(length));
        string name = media.Name ?? (kind == MediaType.Continuous
            ? string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Format_Continuous, Mm(width) + " mm")
            : size);
        return new FamilyFormat(LoadedKey, name, width, length, kind, LengthAxis.None, null);
    }

    private static string Mm(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
}
