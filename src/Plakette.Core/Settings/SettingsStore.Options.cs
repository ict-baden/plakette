// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Settings;

/// <summary>Bereinigen und Bezeichnungen der Einstellungen aus B18 (Optionen).</summary>
public static partial class SettingsStore
{
    /// <summary>Kleinste Strichstärke neuer Objekte in mm.</summary>
    public const double MinThicknessMm = 0.05;
    /// <summary>Größte Strichstärke neuer Objekte in mm.</summary>
    public const double MaxThicknessMm = 50;
    /// <summary>Größter Versatz des Rasters in mm.</summary>
    public const double MaxGridOffsetMm = 100;
    /// <summary>Größte Seitenzahl der Druckvorschau.</summary>
    public const int MaxPreviewPages = 10000;
    /// <summary>Größte Schwelle für die Rückfrage vor großen Drucken.</summary>
    public const int MaxConfirmPrintAbove = 1_000_000;
    /// <summary>Kleinste und größte Breite eines Fensters, die gemerkt wird.</summary>
    private const double MinWindowSize = 200, MaxWindowSize = 20000;

    /// <summary>Die bekannten Schlüssel der Hilfe-Links (<see cref="PlaketteSettings.Links"/>).</summary>
    public static IReadOnlyList<string> LinkKeys { get; } = ["UserGuide", "Training", "KnowledgeBase", "Support", "HomePage", "Download"];

    /// <summary>Setzt <paramref name="folder"/> an den Anfang der zuletzt verwendeten Ordner (ohne Doppelte, höchstens 10).</summary>
    public static IReadOnlyList<string> WithRecentFolder(IReadOnlyList<string>? recent, string folder) =>
        NormalizeRecent([folder, .. recent ?? []]);

    private static PlaketteSettings NormalizeOptions(PlaketteSettings s) => s with
    {
        LabelsFolder = s.LabelsFolder?.Trim() ?? "",
        PicturesFolder = s.PicturesFolder?.Trim() ?? "",
        DatabaseFolder = s.DatabaseFolder?.Trim() ?? "",
        FormsFolder = s.FormsFolder?.Trim() ?? "",
        // B16: Raster und Schrift der Formulare, Richtlinie der Formularaktionen, Ordner der Druckstation
        FormGridX = Math.Clamp(s.FormGridX, 1, 200),
        FormGridY = Math.Clamp(s.FormGridY, 1, 200),
        FormFontName = string.IsNullOrWhiteSpace(s.FormFontName) ? "Segoe UI" : s.FormFontName.Trim(),
        FormActionsStartPrograms = Permission(s.FormActionsStartPrograms),
        FormActionsWriteFiles = Permission(s.FormActionsWriteFiles),
        FormActionsNetwork = Permission(s.FormActionsNetwork),
        FormActionsPrinter = Permission(s.FormActionsPrinter),
        FormActionsDevices = Permission(s.FormActionsDevices),
        FormActionsDatabases = Permission(s.FormActionsDatabases),
        PrintStationFolder = s.PrintStationFolder?.Trim() ?? "",
        RecentFolders = NormalizeRecent(s.RecentFolders),
        Theme = Enum.IsDefined(s.Theme) ? s.Theme : ThemePreference.System,
        Accent = Enum.IsDefined(s.Accent) ? s.Accent : AccentPreference.System,
        NewTextFont = Enum.IsDefined(s.NewTextFont) ? s.NewTextFont : TextFont.Printer,
        NewTextFontFamily = s.NewTextFontFamily?.Trim() ?? "",
        NewTextHeightMm = Clamp(s.NewTextHeightMm, TextItemBase.MinFontMm, TextItemBase.MaxFontMm, 4.0),
        NewLineThicknessMm = Clamp(s.NewLineThicknessMm, MinThicknessMm, MaxThicknessMm, 0.5),
        NewLineStyle = Enum.IsDefined(s.NewLineStyle) ? s.NewLineStyle : LineStyle.Solid,
        NewLineColor = Color(s.NewLineColor),
        NewRectangleThicknessMm = Clamp(s.NewRectangleThicknessMm, MinThicknessMm, MaxThicknessMm, 0.5),
        NewRectangleOutlineStyle = Enum.IsDefined(s.NewRectangleOutlineStyle) ? s.NewRectangleOutlineStyle : LineStyle.Solid,
        NewRectangleFillStyle = Enum.IsDefined(s.NewRectangleFillStyle) ? s.NewRectangleFillStyle : FillStyle.None,
        NewRectangleLineColor = Color(s.NewRectangleLineColor),
        NewRectangleFillColor = Color(s.NewRectangleFillColor),
        NewRectangleRounding = Math.Clamp(s.NewRectangleRounding, 0, RectangleItem.MaxRounding),
        NewEllipseThicknessMm = Clamp(s.NewEllipseThicknessMm, MinThicknessMm, MaxThicknessMm, 0.5),
        NewEllipseOutlineStyle = Enum.IsDefined(s.NewEllipseOutlineStyle) ? s.NewEllipseOutlineStyle : LineStyle.Solid,
        NewEllipseFillStyle = Enum.IsDefined(s.NewEllipseFillStyle) ? s.NewEllipseFillStyle : FillStyle.None,
        NewEllipseLineColor = Color(s.NewEllipseLineColor),
        NewEllipseFillColor = Color(s.NewEllipseFillColor),
        NewLabelWidthMm = Clamp(s.NewLabelWidthMm, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm, 100),
        NewLabelHeightMm = Clamp(s.NewLabelHeightMm, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm, 50),
        NewLabelDpi = Units.SupportedDpi.Contains(s.NewLabelDpi) ? s.NewLabelDpi : Format.LabelValidator.NearestDpi(s.NewLabelDpi),
        VariablePrefix = NormalizePrefix(s.VariablePrefix),
        GridYMm = s.GridYMm is { } y ? Clamp(y, MinGridMm, MaxGridMm, 1.0) : null,
        GridOffsetXMm = Clamp(s.GridOffsetXMm, 0, MaxGridOffsetMm, 0),
        GridOffsetYMm = Clamp(s.GridOffsetYMm, 0, MaxGridOffsetMm, 0),
        RubberBand = Enum.IsDefined(s.RubberBand) ? s.RubberBand : RubberBandMode.Enclosed,
        NewLabelPrinterId = s.NewLabelPrinterId is { } id && s.Printers.Any(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase))
            ? s.Printers.First(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase)).Id
            : null,
        PrinterSettingsSource = Enum.IsDefined(s.PrinterSettingsSource) ? s.PrinterSettingsSource : PrinterSettingsSource.Label,
        PreviewMaxPages = Math.Clamp(s.PreviewMaxPages, 1, MaxPreviewPages),
        UpdateFeedUrl = NormalizeHttps(s.UpdateFeedUrl),
        ConfirmPrintAbove = Math.Clamp(s.ConfirmPrintAbove, 0, MaxConfirmPrintAbove),
        DisabledFeatures = (s.DisabledFeatures ?? [])
            .Select(f => f?.Trim().ToLowerInvariant() ?? "").Where(f => f.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        Links = NormalizeLinks(s.Links),
        MainWindow = NormalizeWindow(s.MainWindow),
        Panels = NormalizePanels(s.Panels),
        ProxyAddress = NormalizeProxy(s.ProxyAddress),
        ProxyUser = s.ProxyUser?.Trim() ?? "",
        // R1-Rest: Hilfslinien je Datei und Namen der geheimen Werte (ViewMemory)
        Guides = ViewMemory.NormalizeGuides(s.Guides),
        SecretNames = ViewMemory.NormalizeSecretNames(s.SecretNames),
        // B11: Kataloge der Etikettenvorlagen
        CompanyStockCatalog = s.CompanyStockCatalog?.Trim() ?? "",
        UserStockCatalog = s.UserStockCatalog?.Trim() ?? "",
        // C8: KI-Assistenten (Spezifikation 0.3 §6.6)
        AiMaxQuantity = Math.Clamp(s.AiMaxQuantity, MinAiMaxQuantity, MaxAiMaxQuantity),
        AiFolders = NormalizeAiFolders(s.AiFolders),
        AiLiveTrusted = NormalizeAiLiveTrusted(s.AiLiveTrusted),
        ServerUrl = NormalizeServerUrl(s.ServerUrl),
        // Einfache Ansicht: unbekannte Werte gelten als vollständige Ansicht
        ViewMode = Enum.IsDefined(s.ViewMode) ? s.ViewMode : ViewMode.Full,
    };

    /// <summary>Nur http(s)-Adressen ohne Benutzerangaben (die kommen getrennt), sonst "".</summary>
    private static string NormalizeProxy(string? proxy)
    {
        var text = proxy?.Trim() ?? "";
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && uri.UserInfo.Length == 0
            ? uri.GetLeftPart(UriPartial.Authority)
            : "";
    }

    private static Forms.FormActionPermission Permission(Forms.FormActionPermission value) =>
        Enum.IsDefined(value) ? value : Forms.FormActionPermission.Confirm;

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    /// <summary>Farbe als „#RRGGBB“/„#AARRGGBB“ in Großbuchstaben, sonst "" (schwarz).</summary>
    private static string Color(string? value)
    {
        var text = value?.Trim() ?? "";
        return LabelColor.TryParse(text, out _) ? text.ToUpperInvariant() : "";
    }

    /// <summary>Ein Präfix gilt nur, wenn „Präfix1“ ein gültiger Name einer Datenquelle ist.</summary>
    private static string NormalizePrefix(string? prefix)
    {
        var text = prefix?.Trim() ?? "";
        return text.Length > 0 && Variable.IsValidName(text + "1") ? text : "";
    }

    /// <summary>Nur absolute https-Adressen ohne Benutzerangaben, sonst "".</summary>
    internal static string NormalizeHttps(string? url)
    {
        var text = url?.Trim() ?? "";
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
            ? uri.AbsoluteUri
            : "";
    }

    /// <summary>Höchstlänge der Adresse des Servers.</summary>
    public const int MaxServerUrlLength = 500;

    /// <summary>
    /// Adresse eines Servers der Setzerei mit Schrägstrich am Ende: https, http nur zu diesem Rechner (<c>localhost</c>,
    /// <c>127.0.0.1</c>, <c>[::1]</c>), ohne Benutzerangaben; Angaben hinter dem Pfad fallen weg. Alles andere ergibt "".
    /// </summary>
    public static string NormalizeServerUrl(string? url)
    {
        var text = url?.Trim() ?? "";
        if (text.Length is 0 or > MaxServerUrlLength || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return "";
        if (uri.UserInfo.Length > 0 || uri.Host.Length == 0) return "";
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
    }

    private static Dictionary<string, string> NormalizeLinks(IReadOnlyDictionary<string, string>? links)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in links ?? new Dictionary<string, string>())
        {
            var known = LinkKeys.FirstOrDefault(k => k.Equals(key?.Trim(), StringComparison.OrdinalIgnoreCase));
            var url = NormalizeHttps(value);
            if (known is not null && url.Length > 0) result[known] = url;
        }
        return result;
    }

    private static WindowPlacement? NormalizeWindow(WindowPlacement? window)
    {
        if (window is null || !double.IsFinite(window.Width) || !double.IsFinite(window.Height)) return null;
        if (window.Width < MinWindowSize || window.Height < MinWindowSize) return null;
        return window with { Width = Math.Min(window.Width, MaxWindowSize), Height = Math.Min(window.Height, MaxWindowSize) };
    }

    private static Dictionary<string, double> NormalizePanels(IReadOnlyDictionary<string, double>? panels)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, value) in panels ?? new Dictionary<string, double>())
        {
            var name = key?.Trim() ?? "";
            if (name.Length == 0 || name.Length > 64 || !double.IsFinite(value) || value < 0 || value > MaxWindowSize) continue;
            result[name] = Math.Round(value, 3);
        }
        return result;
    }

    /// <summary>Bezeichnung einer Einstellung für Hinweise (wie auf der Seite Einstellungen), in der Sprache der Oberfläche.</summary>
    internal static string FieldDisplayName(string property) => FieldName(property);

    /// <summary>Bezeichnung einer Einstellung aus B18 für Hinweise (Schlüssel <c>Options_Field_&lt;Name&gt;</c>), sonst ihr Name.</summary>
    internal static string OptionFieldName(string property) =>
        OptionsStrings.ResourceManager.GetString("Options_Field_" + property, OptionsStrings.Culture) is { Length: > 0 } name ? name : property;

    /// <summary>C8: Kleinste Höchstzahl der Etiketten je Druck über die KI.</summary>
    public const int MinAiMaxQuantity = 1;

    /// <summary>C8: Größte Höchstzahl der Etiketten je Druck über die KI.</summary>
    public const int MaxAiMaxQuantity = 1_000_000;

    /// <summary>C8: Höchstzahl der Schreibordner der KI.</summary>
    public const int MaxAiFolders = 20;

    /// <summary>
    /// C8: Schreibordner der KI ohne leere, relative und doppelte Einträge (höchstens <see cref="MaxAiFolders"/>), ohne
    /// Trenner am Ende; die Reihenfolge bleibt. Ein relativer Pfad hinge vom Arbeitsordner ab und wäre keine feste Grenze.
    /// </summary>
    private static string[] NormalizeAiFolders(IReadOnlyList<string>? folders) =>
        (folders ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim())
            .Where(f => Path.IsPathFullyQualified(f) || (!OperatingSystem.IsWindows() && f.StartsWith('/')))
            .Select(f => f.Length > 3 ? f.TrimEnd('\\', '/') : f)
            .Distinct(PathComparer).Take(MaxAiFolders).ToArray();

    /// <summary>Höchstzahl der vertrauten Programme der Live-Verbindung.</summary>
    public const int MaxAiLiveTrusted = 20;

    /// <summary>Größte Länge eines vertrauten Programms (wie der Name in der Rückfrage).</summary>
    public const int MaxAiLiveTrustedLength = 80;

    /// <summary>
    /// Vertraute Programme der Live-Verbindung: ohne Leerraum an den Enden, ohne leere, zu lange (über
    /// <see cref="MaxAiLiveTrustedLength"/> Zeichen), mit Steuerzeichen und doppelte Einträge (Groß-/Kleinschreibung egal),
    /// höchstens <see cref="MaxAiLiveTrusted"/>; die Reihenfolge bleibt.
    /// </summary>
    private static string[] NormalizeAiLiveTrusted(IReadOnlyList<string>? names) =>
        (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
            .Where(n => n.Length <= MaxAiLiveTrustedLength && !n.Any(char.IsControl))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAiLiveTrusted).ToArray();
}
