// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Catalog;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;

namespace Plakette.Core.Devices;

/// <summary>Die Geräteart einer Druckerfamilie (Spezifikation 0.3 §7 C15 Nr. 0): bestimmt Symbol, Gruppe und Medienansicht.</summary>
public enum DeviceType
{
    /// <summary>Industrie-Etikettendrucker (großes Gehäuse, lange Rollen).</summary>
    Industrial,
    /// <summary>Desktop-Etikettendrucker.</summary>
    Desktop,
    /// <summary>Etikettenrollendrucker wie Brother QL (Endlosband und gestanzte Etiketten).</summary>
    LabelRoll,
    /// <summary>Beschriftungsgerät für laminiertes Band wie Brother P-touch.</summary>
    TapeLabeler,
    /// <summary>Mobil- und Belegdrucker.</summary>
    Mobile,
    /// <summary>Büro- und Systemdrucker (Laser, Tinte) über den Treiber.</summary>
    Office,
}

/// <summary>Das Material einer Druckerfamilie (Spezifikation 0.3 §7 C15 Nr. 0).</summary>
public enum MediaKind
{
    /// <summary>Etiketten auf Trägerband (mit Lücke oder Schwarzmarke), auch Endlosmaterial.</summary>
    LinerLabels,
    /// <summary>Endlosrolle und gestanzte Etiketten (Brother QL).</summary>
    RollMedia,
    /// <summary>Laminiertes Band (Brother P-touch, TZe).</summary>
    LaminatedTape,
    /// <summary>Etikettenbögen und Papier (Bürodrucker).</summary>
    Paper,
}

/// <summary>Wie eine Familie angeschlossen wird (mehrere möglich).</summary>
[Flags]
public enum ConnectionKinds
{
    /// <summary>Keiner.</summary>
    None = 0,
    /// <summary>USB bzw. Warteschlange des Systems (Treiber).</summary>
    SystemQueue = 1,
    /// <summary>Netzwerk (TCP, Port 9100).</summary>
    Network = 2,
    /// <summary>Druck in eine Datei.</summary>
    File = 4,
    /// <summary>Serieller Anschluss.</summary>
    Serial = 8,
}

/// <summary>In welcher Richtung ein Format eine freie Länge hat.</summary>
public enum LengthAxis
{
    /// <summary>Feste Größe.</summary>
    None,
    /// <summary>Die Etikettenbreite ist die Länge (Band quer, Brother P-touch).</summary>
    Width,
    /// <summary>Die Etikettenhöhe ist die Länge (Endlosrolle, Brother QL).</summary>
    Height,
}

/// <summary>
/// Ein passendes Format einer Familie für ein neues Etikett (Spezifikation 0.3 §7 C15 Nr. 1, Schritt 2): ein Band, ein Medium
/// der Brother-QL-Tabelle oder ein Eintrag des Etikettenkatalogs.
/// </summary>
/// <param name="Key">Eindeutiger Schlüssel innerhalb der Familie (z. B. „tape-12“, „ql-62x29“, Kennung des Katalogeintrags).</param>
/// <param name="Name">Anzeigename in der Sprache der Oberfläche.</param>
/// <param name="WidthMm">Etikettenbreite in mm (bei <see cref="LengthAxis.Width"/> die vorgeschlagene Länge).</param>
/// <param name="HeightMm">Etikettenhöhe in mm (bei <see cref="LengthAxis.Height"/> die vorgeschlagene Länge).</param>
/// <param name="Media">Materialart.</param>
/// <param name="Length">Richtung der freien Länge; <see cref="LengthAxis.None"/> = feste Größe.</param>
/// <param name="Stock">Der Katalogeintrag, aus dem das Format stammt; null = aus einer Medientabelle.</param>
public sealed record FamilyFormat(string Key, string Name, double WidthMm, double HeightMm, MediaType Media, LengthAxis Length, LabelStock? Stock)
{
    /// <summary>Die Bandbreite (P-touch) bzw. Rollenbreite (QL) quer zur Länge; sonst die Breite.</summary>
    public double CrossMm => Length == LengthAxis.Width ? HeightMm : WidthMm;

    /// <summary>Die Länge entlang des Materials (freie Länge bzw. feste Größe in Laufrichtung).</summary>
    public double LengthMm => Length == LengthAxis.Width ? WidthMm : HeightMm;
}

/// <summary>
/// Eine Druckerfamilie für die Oberfläche (Spezifikation 0.3 §7 C15 Nr. 0): wie ein Anwender einen Drucker kennt –
/// Name, Hersteller, Geräteart, Material, Anschluss –, abgeleitet aus den Profilen des Profilkatalogs. Sprachen,
/// Auflösungen und der Prüfstand an echten Druckern werden aus den Profilen gelesen, nicht doppelt gepflegt (den Prüfstand
/// zeigt seit C16c nur die Doku, nicht die Oberfläche).
/// </summary>
/// <param name="Id">Feste Kennung (z. B. „brother-pt“).</param>
/// <param name="Manufacturer">Hersteller als beschreibender Text (nicht übersetzt); leer = alle Hersteller (Treiber).</param>
/// <param name="Type">Geräteart.</param>
/// <param name="Media">Material.</param>
/// <param name="ProfileIds">Die Profile der Familie; das erste ist das Standardprofil eines neuen Etiketts.</param>
/// <param name="NativeLanguages">Die Sprachen, deren Heimat diese Familie ist (jede Sprache genau einmal im Katalog).</param>
/// <param name="Connections">Anschlüsse.</param>
public sealed record PrinterFamily(string Id, string Manufacturer, DeviceType Type, MediaKind Media, IReadOnlyList<string> ProfileIds,
    IReadOnlyList<PrinterLanguage> NativeLanguages, ConnectionKinds Connections)
{
    /// <summary>Anzeigename in der Sprache der Oberfläche.</summary>
    public string DisplayName => PrinterFamilies.Text("Name", Id);

    /// <summary>Ein kurzer Satz: wofür die Familie da ist.</summary>
    public string Summary => PrinterFamilies.Text("Summary", Id);

    /// <summary>Wie verbunden wird und was Plakette dafür braucht.</summary>
    public string SetupText => PrinterFamilies.Text("Setup", Id);

    /// <summary>Der Hersteller für die Anzeige („Alle Hersteller“ bei leerem <see cref="Manufacturer"/>).</summary>
    public string ManufacturerName => Manufacturer.Length > 0 ? Manufacturer : PrinterUxStrings.PrinterUx_Manufacturer_Any;

    /// <summary>Die Profile der Familie in ihrer Reihenfolge (nur die, die der Katalog kennt).</summary>
    public IReadOnlyList<PrinterProfile> Profiles => [.. ProfileIds.Select(PrinterProfiles.Find).OfType<PrinterProfile>()];

    /// <summary>Das Standardprofil (das erste).</summary>
    public PrinterProfile DefaultProfile => Profiles[0];

    /// <summary>Die Sprache eines neuen Etiketts dieser Familie (die des Standardprofils).</summary>
    public PrinterLanguage LabelLanguage => DefaultProfile.Language;

    /// <summary>Alle Sprachen der Profile: die eigenen zuerst, dann die Emulationen in der Reihenfolge des Sprachkatalogs.</summary>
    public IReadOnlyList<PrinterLanguage> Languages =>
        [.. PrinterLanguageCatalog.All.Select(i => i.Language).Where(l => Profiles.Any(p => p.Language == l)).OrderBy(l => NativeLanguages.Contains(l) ? 0 : 1)];

    /// <summary>Die Auflösungen aller Profile, aufsteigend.</summary>
    public IReadOnlyList<int> Resolutions => [.. Profiles.SelectMany(p => p.Resolutions).Distinct().Order()];

    /// <summary>Größte Druckbreite der Profile in mm; null = durch das Papier begrenzt (Bürodrucker).</summary>
    public double? MaxPrintWidthMm => Profiles.Any(p => p.MaxPrintWidthMm is null) ? null : Profiles.Max(p => p.MaxPrintWidthMm);

    /// <summary>
    /// Ist ein Profil der Familie „nicht an echten Druckern geprüft“ (<see cref="ProfileNotes.NotCheckedOnHardware"/>)? Nur
    /// für Doku und Tests; die Oberfläche zeigt es nicht (Spezifikation 0.3 §7 C16c).
    /// </summary>
    public bool NotCheckedOnHardware => Profiles.Any(p => p.Notes?.NotCheckedOnHardware == true);

    /// <summary>Die Namen der Sprachen, durch Komma getrennt.</summary>
    public string LanguageText => string.Join(", ", Languages.Select(PrinterLanguages.DisplayName));

    /// <summary>Die Auflösungen als Text („203, 300, 600 dpi“).</summary>
    public string ResolutionText => string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Resolutions, string.Join(", ", Resolutions));

    /// <summary>Der Name der Geräteart.</summary>
    public string TypeName => PrinterFamilies.TypeName(Type);

    /// <summary>Der Name des Materials.</summary>
    public string MediaName => PrinterFamilies.MediaName(Media);

    /// <summary>Die Anschlüsse als Text („USB/Warteschlange, Netzwerk, Datei“).</summary>
    public string ConnectionText => PrinterFamilies.ConnectionText(Connections);
}

/// <summary>
/// Der Katalog der Druckerfamilien (Spezifikation 0.3 §7 C15 Nr. 0). Jede Sprache des Sprachkatalogs ist in genau einer
/// Familie zu Hause (<see cref="PrinterFamily.NativeLanguages"/>), jedes Profil des Profilkatalogs steht in genau einer
/// Familie (Test <c>PrinterFamiliesTests</c>). Herstellernamen stehen nur beschreibend als Text, ohne Logos.
/// </summary>
public static class PrinterFamilies
{
    private const ConnectionKinds Wired = ConnectionKinds.SystemQueue | ConnectionKinds.Network | ConnectionKinds.File | ConnectionKinds.Serial;

    /// <summary>Vorgeschlagene Länge eines neuen Etiketts auf Band bzw. Endlosrolle in mm.</summary>
    public const double DefaultLengthMm = 50;

    /// <summary>Alle Familien in der Reihenfolge der Übersicht (nach Geräteart, innerhalb nach Bekanntheit).</summary>
    public static IReadOnlyList<PrinterFamily> All { get; } =
    [
        new("zpl", "Zebra", DeviceType.Industrial, MediaKind.LinerLabels, ["zpl-4in", "zpl-6in", "zpl-8in"], [PrinterLanguage.Zpl], Wired),
        new("cab", "cab", DeviceType.Industrial, MediaKind.LinerLabels, ["jscript-4in", "jscript-2in", "jscript-6in", "jscript-8in", "cab-zpl"], [PrinterLanguage.Jscript], Wired),
        new("honeywell", "Honeywell (Datamax)", DeviceType.Industrial, MediaKind.LinerLabels, ["dpl", "honeywell-dsim", "honeywell-zsim"], [PrinterLanguage.Dpl], Wired),
        new("sato", "SATO", DeviceType.Industrial, MediaKind.LinerLabels, ["sbpl", "sato-szpl"], [PrinterLanguage.Sbpl], Wired),
        new("toshiba", "Toshiba", DeviceType.Industrial, MediaKind.LinerLabels, ["toshiba-ba400-zpl"], [], Wired),
        new("printronix", "Printronix", DeviceType.Industrial, MediaKind.LinerLabels, ["printronix-zgl"], [], Wired),
        new("epl", "Zebra", DeviceType.Desktop, MediaKind.LinerLabels, ["epl2"], [PrinterLanguage.Epl2], Wired),
        new("tspl", "TSC, Xprinter/MFLabel", DeviceType.Desktop, MediaKind.LinerLabels, ["tspl"], [PrinterLanguage.Tspl], Wired),
        new("brother-td", "Brother", DeviceType.Desktop, MediaKind.LinerLabels, ["brother-td-zpl"], [], Wired),
        new("bixolon", "Bixolon", DeviceType.Desktop, MediaKind.LinerLabels, ["bixolon-bplz"], [], Wired),
        new("godex", "Godex", DeviceType.Desktop, MediaKind.LinerLabels, ["godex-gzpl"], [], Wired),
        new("citizen", "Citizen", DeviceType.Desktop, MediaKind.LinerLabels, ["citizen-zpl"], [], Wired),
        new("brother-ql", "Brother", DeviceType.LabelRoll, MediaKind.RollMedia, [PrinterProfiles.BrotherQl62Id], [PrinterLanguage.BrotherQl],
            ConnectionKinds.SystemQueue | ConnectionKinds.Network | ConnectionKinds.File),
        new("brother-pt", "Brother", DeviceType.TapeLabeler, MediaKind.LaminatedTape, [PrinterProfiles.BrotherPtP710btId], [PrinterLanguage.BrotherPt],
            ConnectionKinds.SystemQueue | ConnectionKinds.File),
        new("mobile", "Zebra", DeviceType.Mobile, MediaKind.LinerLabels, ["zpl-mobile", "cpcl-mobile"], [PrinterLanguage.Cpcl], Wired),
        new("office", "", DeviceType.Office, MediaKind.Paper, ["raster"], [PrinterLanguage.Raster], ConnectionKinds.SystemQueue | ConnectionKinds.File),
    ];

    /// <summary>Die Gerätearten in der Reihenfolge der Übersicht.</summary>
    public static IReadOnlyList<DeviceType> Types { get; } =
        [DeviceType.Industrial, DeviceType.Desktop, DeviceType.LabelRoll, DeviceType.TapeLabeler, DeviceType.Mobile, DeviceType.Office];

    /// <summary>Familie mit der Kennung; null = unbekannt.</summary>
    public static PrinterFamily? Find(string? id) =>
        id is null ? null : All.FirstOrDefault(f => f.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Die Familie, in der das Profil steht; null = keins der Familien (z. B. ein Testprofil).</summary>
    public static PrinterFamily? ForProfile(string? profileId) =>
        profileId is null ? null : All.FirstOrDefault(f => f.ProfileIds.Contains(profileId, StringComparer.OrdinalIgnoreCase));

    /// <summary>Die Familie, in der eine Sprache zu Hause ist; null = unbekannte Sprache.</summary>
    public static PrinterFamily? ForLanguage(PrinterLanguage language) => All.FirstOrDefault(f => f.NativeLanguages.Contains(language));

    /// <summary>
    /// Die Familie eines eingerichteten Druckers: die seines Profils (<see cref="PrinterProfiles.For"/>), sonst die seiner
    /// Sprache; null = unbekannte Sprache (Eintrag einer neueren Plakette) oder eine Druckergruppe (ihre Mitglieder können
    /// verschiedenen Familien angehören, die Sprache der Gruppe selbst ist nur der Standard).
    /// </summary>
    public static PrinterFamily? ForPrinter(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (printer.Kind == PrinterKind.Group || printer.FromNewerVersion || !PrinterLanguageCatalog.IsImplemented(printer.Language)) return null;
        return ForProfile(PrinterProfiles.For(printer).Id) ?? ForLanguage(printer.Language);
    }

    /// <summary>Name einer Geräteart.</summary>
    public static string TypeName(DeviceType type) => Text("Type", type.ToString());

    /// <summary>Kurzer Satz zu einer Geräteart (Kachel „Drucker hinzufügen“).</summary>
    public static string TypeSummary(DeviceType type) => Text("TypeSummary", type.ToString());

    /// <summary>Name eines Materials.</summary>
    public static string MediaName(MediaKind media) => Text("Media", media.ToString());

    /// <summary>Die Anschlüsse als Text, durch Komma getrennt.</summary>
    public static string ConnectionText(ConnectionKinds connections) =>
        string.Join(", ", Enum.GetValues<ConnectionKinds>().Where(c => c != ConnectionKinds.None && connections.HasFlag(c)).Select(c => Text("Connection", c.ToString())));

    /// <summary>Text <c>PrinterUx_&lt;bereich&gt;_&lt;schlüssel&gt;</c> (Bindestriche fallen weg); fehlt er, der Schlüssel selbst.</summary>
    internal static string Text(string area, string key) =>
        PrinterUxStrings.ResourceManager.GetString("PrinterUx_" + area + "_" + key.Replace("-", "", StringComparison.Ordinal), PrinterUxStrings.Culture) ?? key;

    // ================= Formate =================

    /// <summary>
    /// Die passenden Formate einer Familie für ein neues Etikett (Spezifikation 0.3 §7 C15 Nr. 1): bei Brother P-touch die
    /// Bänder der Bandtabelle (mit Länge), bei Brother QL die Medien der Medientabelle, sonst die Einträge des
    /// Etikettenkatalogs, die zur Familie passen (<see cref="Fits"/>).
    /// </summary>
    public static IReadOnlyList<FamilyFormat> Formats(PrinterFamily family, IEnumerable<LabelStock> stocks)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(stocks);
        var list = stocks.ToList();
        switch (family.Type)
        {
            case DeviceType.TapeLabeler:
                // §7 C14: Etikettenhöhe = Bandbreite, Etikettenbreite = Länge entlang des Bandes
                return [.. BrotherPtMedia.Offered.Select(tape => new FamilyFormat(
                    TapeKey(tape), tape.DisplayName, DefaultLengthMm, tape.NominalMm, MediaType.Continuous,
                    LengthAxis.Width, list.FirstOrDefault(s => IsTape(s) && BrotherPtMedia.Find(s.HeightMm) == tape)))];
            case DeviceType.LabelRoll:
                // §7 C4: Endlosband (Breite fest, Länge frei) und gestanzte Etiketten der Medientabelle
                return [.. BrotherQlMedia.All.Select(m => m.DieCut
                    ? new FamilyFormat(QlKey(m), m.DisplayName, m.NominalWidthMm, m.NominalLengthMm, MediaType.Gap, LengthAxis.None, null)
                    : new FamilyFormat(QlKey(m), m.DisplayName, m.NominalWidthMm, DefaultLengthMm, MediaType.Continuous, LengthAxis.Height, null))];
            default:
                return [.. list.Where(s => Fits(family, s)).Select(s => new FamilyFormat(s.Id, StockName(s), s.WidthMm, s.HeightMm, s.Media, LengthAxis.None, s))];
        }
    }

    /// <summary>Name eines Katalogformats; Endlosmaterial und Schwarzmarke mit Zusatz, damit gleich große Formate unterscheidbar sind.</summary>
    private static string StockName(LabelStock stock) => stock.Media switch
    {
        MediaType.Continuous => string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Format_Continuous, stock.DisplayName),
        MediaType.BlackMark => string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Format_BlackMark, stock.DisplayName),
        _ => stock.DisplayName,
    };

    /// <summary>
    /// Der Schlüssel des Bandes bzw. Mediums, zu dem eine Einrichtung passt (Brother P-touch bzw. QL); null = keins oder eine
    /// andere Familie.
    /// </summary>
    public static string? FormatKey(PrinterFamily family, LabelSetup setup)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(setup);
        return family.Type switch
        {
            DeviceType.TapeLabeler => BrotherPtMedia.Find(setup) is { } tape ? TapeKey(tape) : null,
            DeviceType.LabelRoll => BrotherQlMedia.Find(setup) is { } medium ? QlKey(medium) : null,
            _ => null,
        };
    }

    private static string TapeKey(PtTape tape) => "tape-" + tape.NominalMm.ToString(CultureInfo.InvariantCulture);

    private static string QlKey(QlMedium medium) => medium.DieCut
        ? string.Create(CultureInfo.InvariantCulture, $"ql-{medium.NominalWidthMm}x{medium.NominalLengthMm}{(medium.Round ? "r" : "")}")
        : string.Create(CultureInfo.InvariantCulture, $"ql-{medium.NominalWidthMm}");

    /// <summary>
    /// Passt ein Eintrag des Etikettenkatalogs zur Familie? Bürodrucker: Bögen. Brother P-touch: die Bänder. Brother QL: was
    /// die Medientabelle kennt. Sonst: Rollenware bis zur größten Druckbreite der Familie, mit einer Auflösung der Familie
    /// (falls der Eintrag eine nennt), ohne P-touch-Bänder und – außer bei Mobildruckern – ohne Belege.
    /// </summary>
    public static bool Fits(PrinterFamily family, LabelStock stock)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(stock);
        switch (family.Type)
        {
            case DeviceType.Office:
                return stock.Paper == PaperKind.Sheet;
            case DeviceType.TapeLabeler:
                return IsTape(stock);
            case DeviceType.LabelRoll:
                return stock.Paper == PaperKind.Roll && BrotherQlMedia.Find(new LabelSetup { WidthMm = stock.WidthMm, HeightMm = stock.HeightMm, Media = stock.Media }) is not null;
        }
        if (stock.Paper != PaperKind.Roll || IsTape(stock)) return false;
        if (family.Type != DeviceType.Mobile && string.Equals(stock.Family, "receipt", StringComparison.OrdinalIgnoreCase)) return false;
        double across = stock.WidthMm * Math.Max(1, stock.Columns) + stock.HorizontalGapMm * Math.Max(0, stock.Columns - 1) + stock.MarginLeftMm + stock.MarginRightMm;
        if (family.MaxPrintWidthMm is { } max && across > max + StockLayout.ToleranceMm) return false;
        return stock.Dpi is not { } dpi || family.Resolutions.Contains(dpi);
    }

    /// <summary>Ist der Eintrag ein P-touch-Band (Endlosmaterial, Höhe = eine Bandbreite der Bandtabelle)?</summary>
    public static bool IsTape(LabelStock stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        return stock.Paper == PaperKind.Roll && stock.Media == MediaType.Continuous && stock.Columns <= 1 && stock.Rows <= 1
            && string.Equals(stock.Family, "continuous", StringComparison.OrdinalIgnoreCase) && BrotherPtMedia.Find(stock.HeightMm) is not null;
    }

    /// <summary>
    /// Die Auflösung eines neuen Etiketts der Familie: die erste Auflösung des Standardprofils, die das Etikettmodell
    /// kennt (Brother P-touch druckt immer mit 180 dpi, das Etikett bekommt dann die kleinste Auflösung des Modells).
    /// </summary>
    public static int LabelDpi(PrinterFamily family)
    {
        ArgumentNullException.ThrowIfNull(family);
        foreach (var dpi in family.DefaultProfile.Resolutions)
            if (Units.SupportedDpi.Contains(dpi)) return dpi;
        return Units.SupportedDpi[0];
    }

    /// <summary>
    /// Hält die Bindung an die Etikettenvorlage stimmig, nachdem Größe oder Material geändert wurden (Spezifikation 0.3 §7 C15
    /// Nr. 1 und 2): gebunden wird an den ersten Eintrag aus <paramref name="candidates"/>, zu dem die Maße des Etiketts
    /// passen (<see cref="StockLayout.Matches"/>); passt keiner, wird eine bestehende Bindung gelöst. So meldet die Prüfung
    /// kein „check.stock.mismatch“, dessen Korrektur die Wahl des Benutzers (Band, Länge) zurücknähme.
    /// </summary>
    /// <param name="label">Das Etikett.</param>
    /// <param name="candidates">Mögliche Einträge in Vorrangfolge (null-Einträge werden übergangen).</param>
    public static void KeepMatchingStock(LabelDefinition label, params LabelStock?[] candidates)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(candidates);
        var setup = label.Setup ??= new LabelSetup();
        foreach (var stock in candidates)
        {
            if (stock is null || !StockLayout.Matches(setup, stock)) continue;
            label.StockId = stock.Id;
            label.StockName = stock.DisplayName;
            return;
        }
        if (label.StockId is null) return;
        label.StockId = null;
        label.StockName = null;
    }

    /// <summary>Die Sprache einer Druckerbindung ohne Angabe (Standard des Dateiformats).</summary>
    private static readonly PrinterLanguage DefaultBindingLanguage = new PrinterBinding().Language;

    /// <summary>
    /// Richtet ein neues Etikett für ein Format ein (Spezifikation 0.3 §7 C15 Nr. 1): Größe (mit <paramref name="lengthMm"/>
    /// als freier Länge), Material, Auflösung und – bei einer Familie – die Druckersprache in der Bindung. Ein Format aus
    /// dem Katalog übernimmt den Eintrag (Layout, Papier); an den Eintrag gebunden bleibt das Etikett nur, solange seine
    /// Maße dazu passen (eine eigene Länge löst die Bindung, sonst meldete die Prüfung „check.stock.mismatch“ und ihre
    /// Korrektur setzte die Länge zurück). Ohne Format bleibt die Größe.
    /// </summary>
    /// <param name="label">Das neue Etikett.</param>
    /// <param name="family">Die Familie; null = allgemeines Etikett ohne Sprache.</param>
    /// <param name="format">Das Format; null = nur Sprache und Auflösung.</param>
    /// <param name="lengthMm">Die freie Länge bei <see cref="LengthAxis"/> ≠ None; null = die vorgeschlagene.</param>
    /// <param name="dpi">Auflösung; null = <see cref="LabelDpi"/> der Familie (ohne Familie unverändert).</param>
    public static void Apply(LabelDefinition label, PrinterFamily? family, FamilyFormat? format, double? lengthMm = null, int? dpi = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        var setup = label.Setup ??= new LabelSetup();
        if (format is not null)
        {
            if (format.Stock is { } stock) StockLayout.Apply(label, stock);
            setup.WidthMm = format.WidthMm;
            setup.HeightMm = format.HeightMm;
            setup.Media = format.Media;
            if (lengthMm is { } length && double.IsFinite(length))
            {
                if (format.Length == LengthAxis.Width) setup.WidthMm = Math.Clamp(length, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm);
                else if (format.Length == LengthAxis.Height) setup.HeightMm = Math.Clamp(length, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm);
            }
            if (format.Stock is { } bound) KeepMatchingStock(label, bound);
        }
        if (dpi is { } own && Units.SupportedDpi.Contains(own)) setup.Dpi = own;
        else if (family is not null) setup.Dpi = LabelDpi(family);
        if (family is null) return;
        if (family.LabelLanguage == DefaultBindingLanguage)
        {
            // Die Sprache ist der Standard der Bindung: keine Bindung nur dafür anlegen (eine leere wird nicht gespeichert)
            if (setup.Printer is { } binding) binding.Language = DefaultBindingLanguage;
            return;
        }
        (setup.Printer ??= new PrinterBinding()).Language = family.LabelLanguage;
    }
}
