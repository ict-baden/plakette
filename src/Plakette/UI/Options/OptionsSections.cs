// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Core.Settings.Secrets;
using Plakette.Services.Options;

namespace Plakette.UI.Options;

/// <summary>
/// Die Abschnitte der Seite Einstellungen aus B18 (Kapitel 14 UI-838 … UI-1155, IC-369, IC-379): Darstellung, Ordner,
/// Standards für neue Objekte und Etiketten, Raster und Fangen, Designer, Drucken, Start, Bestätigungen, Datenschutz und
/// Updates, geheime Werte, Verwaltung. Alles wirkt sofort und steht in <c>einstellungen.json</c>.
/// </summary>
internal sealed partial class OptionsSections
{
    private readonly AppState _state;
    private readonly OptionsBuilder _b;
    private readonly StackPanel _secretList = new() { Spacing = 4 };
    private readonly TextBlock _secretStatus = new() { TextWrapping = TextWrapping.Wrap };

    private readonly TextBlock _updateText = new() { TextWrapping = TextWrapping.Wrap };

    public OptionsSections(AppState state, Panel host)
    {
        _state = state;
        _b = new OptionsBuilder(state, host);
        BuildAppearance();
        BuildFolders();
        BuildNewObjects();
        BuildGrid();
        BuildDesigner();
        BuildPrinting();
        // B19: Produktion und Automatisierung (Protokoll, Freigaben, Nur-lesen, Hotfolder, Druck-API)
        Production.ProductionOptions.Build(_state, _b);
        BuildForms();
        BuildStart();
        BuildConfirmations();
        BuildPrivacy();
        BuildSecrets();
        // B14: Bibliothek und Betrieb (UI/Library/LibraryOptions.cs)
        Library.LibraryOptions.Build(_b, _state);
        // Verbindung zur Setzerei (UI/Server/ServerOptions.cs)
        Server.ServerOptions.Build(_b, _state);
        BuildAdministration();
    }

    /// <summary>Die Abschnitte für die Sprungmarken.</summary>
    public IReadOnlyList<(string Id, string Title, TextBlock Header)> Sections => _b.Sections;

    /// <summary>Alle Felder auf die geltenden Einstellungen.</summary>
    public void Load()
    {
        _b.Load(_state.Settings);
        LoadSecrets();
        ShowUpdate();
    }

    // ================= Darstellung =================

    private void BuildAppearance()
    {
        _b.Section("appearance", OptionsStrings.Options_Section_Appearance);
        _b.Card("", OptionsStrings.Options_Field_Theme, OptionsStrings.Options_Desc_Theme,
            _b.Choice(nameof(PlaketteSettings.Theme), [(ThemePreference.System, OptionsStrings.Options_Theme_System),
                (ThemePreference.Light, OptionsStrings.Options_Theme_Light), (ThemePreference.Dark, OptionsStrings.Options_Theme_Dark)],
                s => s.Theme, (s, v) => s with { Theme = v }), nameof(PlaketteSettings.Theme));
        _b.Card("", OptionsStrings.Options_Field_Accent, OptionsStrings.Options_Desc_Accent,
            _b.Choice(nameof(PlaketteSettings.Accent), [(AccentPreference.System, OptionsStrings.Options_Accent_System),
                (AccentPreference.Plakette, OptionsStrings.Options_Accent_Plakette)],
                s => s.Accent, (s, v) => s with { Accent = v }), nameof(PlaketteSettings.Accent));
        // Einfache Ansicht (wie der Schalter unten links; wirkt sofort)
        _b.Card("\ue7f4", OptionsStrings.Options_Field_ViewMode, OptionsStrings.Options_Desc_ViewMode,
            _b.Choice(nameof(PlaketteSettings.ViewMode), [(ViewMode.Full, OptionsStrings.Options_View_FullTitle),
                (ViewMode.Simple, OptionsStrings.Options_View_SimpleTitle)],
                s => s.ViewMode, (s, v) => s with { ViewMode = v }), nameof(PlaketteSettings.ViewMode));
    }

    // ================= Ordner =================

    private void BuildFolders()
    {
        _b.Section("folders", OptionsStrings.Options_Section_Folders);
        _b.Note(OptionsStrings.Options_Folders_Note);
        Folder(nameof(PlaketteSettings.LabelsFolder), OptionsStrings.Options_Field_LabelsFolder, s => s.LabelsFolder, (s, v) => s with { LabelsFolder = v });
        Folder(nameof(PlaketteSettings.PicturesFolder), OptionsStrings.Options_Field_PicturesFolder, s => s.PicturesFolder, (s, v) => s with { PicturesFolder = v });
        Folder(nameof(PlaketteSettings.DatabaseFolder), OptionsStrings.Options_Field_DatabaseFolder, s => s.DatabaseFolder, (s, v) => s with { DatabaseFolder = v });
        Folder(nameof(PlaketteSettings.FormsFolder), OptionsStrings.Options_Field_FormsFolder, s => s.FormsFolder, (s, v) => s with { FormsFolder = v });
        BuildGlobalVariablesPath();

        var recent = new StackPanel { Spacing = 2 };
        var clear = OptionsBuilder.Button("", OptionsStrings.Options_RecentFolders_Clear,
            () => _state.UpdateSettings(s => s with { RecentFolders = [] }));
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(recent);
        panel.Children.Add(clear);
        _b.Group("", OptionsStrings.Options_Field_RecentFolders, OptionsStrings.Options_Desc_RecentFolders, panel, nameof(PlaketteSettings.RecentFolders));
        _b.OnLoad(s =>
        {
            recent.Children.Clear();
            foreach (var folder in s.RecentFolders)
            {
                var text = new TextBlock { Text = folder, TextTrimming = TextTrimming.CharacterEllipsis };
                text.Classes.Add("caption");
                recent.Children.Add(text);
            }
            if (s.RecentFolders.Count == 0)
            {
                var none = new TextBlock { Text = OptionsStrings.Options_RecentFolders_None };
                none.Classes.Add("caption");
                recent.Children.Add(none);
            }
            clear.IsVisible = s.RecentFolders.Count > 0;
        });
    }

    private void Folder(string property, string header, Func<PlaketteSettings, string> get, Func<PlaketteSettings, string, PlaketteSettings> set)
    {
        var choose = OptionsBuilder.Button("", PageStrings.Page_Settings_FolderChoose, () => Ui.Run(_state, async () =>
        {
            if (await _state.PickFolderAsync() is { } folder) _state.UpdateSettings(s => set(s, folder));
        }, Strings.App_Command_ChooseFolder));
        var reset = OptionsBuilder.Button("", OptionsStrings.Options_Folder_Reset, () => _state.UpdateSettings(s => set(s, "")));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(reset);
        buttons.Children.Add(choose);
        var card = _b.Card("", header, null, buttons, property);
        _b.OnLoad(s =>
        {
            var value = get(s);
            card.Description = value.Length == 0 ? OptionsStrings.Options_Folder_Default : value;
            reset.IsVisible = value.Length > 0;
        });
    }

    /// <summary>Datei der globalen Variablen (B8, <see cref="PlaketteSettings.GlobalVariablesPath"/>): wählen oder auf den Standard zurück.</summary>
    private void BuildGlobalVariablesPath()
    {
        var choose = OptionsBuilder.Button("", OptionsStrings.Options_GlobalVariables_Choose, () => Ui.Run(_state, async () =>
        {
            if (_state.Storage?.Invoke() is not { CanSave: true } storage)
            {
                _state.Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
                return;
            }
            var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = OptionsStrings.Options_Field_GlobalVariablesPath,
                SuggestedFileName = Path.GetFileName(Core.Data.GlobalVariableStore.DefaultPath),
                DefaultExtension = Path.GetExtension(Core.Data.GlobalVariableStore.DefaultPath).TrimStart('.'),
                ShowOverwritePrompt = false,
                FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(OptionsStrings.Options_GlobalVariables_FileType)
                {
                    Patterns = ["*" + Path.GetExtension(Core.Data.GlobalVariableStore.DefaultPath)],
                }],
            });
            if (file?.TryGetLocalPath() is { } path) _state.UpdateSettings(s => s with { GlobalVariablesPath = path });
        }, OptionsStrings.Options_Field_GlobalVariablesPath));
        var reset = OptionsBuilder.Button("", OptionsStrings.Options_Folder_Reset, () => _state.UpdateSettings(s => s with { GlobalVariablesPath = "" }));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(reset);
        buttons.Children.Add(choose);
        var card = _b.Card("", OptionsStrings.Options_Field_GlobalVariablesPath, null, buttons, nameof(PlaketteSettings.GlobalVariablesPath));
        _b.OnLoad(s =>
        {
            card.Description = s.GlobalVariablesPath.Length == 0
                ? string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Desc_GlobalVariablesPath, Core.Data.GlobalVariableStore.DefaultPath)
                : s.GlobalVariablesPath;
            reset.IsVisible = s.GlobalVariablesPath.Length > 0;
        });
    }

    // ================= Neue Objekte =================

    private static readonly (TextFont, string)[] Fonts = [(TextFont.Printer, DesignerStrings.Designer_Font_Printer), (TextFont.Graphic, DesignerStrings.Designer_Font_Graphic)];

    private static (LineStyle, string)[] LineStyles() =>
        Enum.GetValues<LineStyle>().Select(v => (v, Name("Options_LineStyle_", v.ToString()))).ToArray();

    private static (FillStyle, string)[] FillStyles() =>
        Enum.GetValues<FillStyle>().Select(v => (v, Name("Options_FillStyle_", v.ToString()))).ToArray();

    private static string Name(string prefix, string value) => OptionsStrings.ResourceManager.GetString(prefix + value, OptionsStrings.Culture) ?? value;

    /// <summary>1 pt = 25,4/72 mm – die Oberfläche zeigt Schriftgrößen in Punkt.</summary>
    private const double MmPerPoint = 25.4 / 72;

    private void BuildNewObjects()
    {
        _b.Section("defaults", OptionsStrings.Options_Section_Defaults, "designer");
        _b.Card("", OptionsStrings.Options_Field_RememberLastStyle, OptionsStrings.Options_Desc_RememberLastStyle,
            _b.Toggle(nameof(PlaketteSettings.RememberLastStyle), s => s.RememberLastStyle, (s, v) => s with { RememberLastStyle = v }),
            nameof(PlaketteSettings.RememberLastStyle));

        const string mm = "0.0#", mmUnit = "mm";
        _b.Group("", OptionsStrings.Options_Group_Text, null, OptionsBuilder.Row(
            (DesignerStrings.Designer_Props_Font, _b.Choice(nameof(PlaketteSettings.NewTextFont), Fonts, s => s.NewTextFont, (s, v) => s with { NewTextFont = v }, 160)),
            (DesignerStrings.Designer_Props_FontFamily, _b.Text(nameof(PlaketteSettings.NewTextFontFamily), s => s.NewTextFontFamily,
                (s, v) => s with { NewTextFontFamily = v }, "Inter", 160)),
            (OptionsStrings.Options_Label_SizePt, _b.Number(nameof(PlaketteSettings.NewTextHeightMm), TextItemBase.MinFontMm / MmPerPoint,
                TextItemBase.MaxFontMm / MmPerPoint, 1, "0.#", "pt", s => Math.Round(s.NewTextHeightMm / MmPerPoint, 1),
                (s, v) => s with { NewTextHeightMm = Math.Round(v * MmPerPoint, 3) }, 110)),
            (OptionsStrings.Options_Label_Bold, _b.Toggle(nameof(PlaketteSettings.NewTextBold), s => s.NewTextBold, (s, v) => s with { NewTextBold = v })),
            (OptionsStrings.Options_Label_Italic, _b.Toggle(nameof(PlaketteSettings.NewTextItalic), s => s.NewTextItalic, (s, v) => s with { NewTextItalic = v }))),
            nameof(PlaketteSettings.NewTextFont), nameof(PlaketteSettings.NewTextHeightMm));

        _b.Group("", OptionsStrings.Options_Group_Line, null, OptionsBuilder.Row(
            (OptionsStrings.Options_Label_Thickness, _b.Number(nameof(PlaketteSettings.NewLineThicknessMm), SettingsStore.MinThicknessMm, SettingsStore.MaxThicknessMm,
                0.1, mm, mmUnit, s => s.NewLineThicknessMm, (s, v) => s with { NewLineThicknessMm = v }, 110)),
            (OptionsStrings.Options_Label_LineStyle, _b.Choice(nameof(PlaketteSettings.NewLineStyle), LineStyles(), s => s.NewLineStyle, (s, v) => s with { NewLineStyle = v }, 160)),
            (OptionsStrings.Options_Label_LineColor, ColorBox(nameof(PlaketteSettings.NewLineColor), s => s.NewLineColor, (s, v) => s with { NewLineColor = v }))),
            nameof(PlaketteSettings.NewLineThicknessMm), nameof(PlaketteSettings.NewLineStyle), nameof(PlaketteSettings.NewLineColor));

        _b.Group("", OptionsStrings.Options_Group_Rectangle, null, OptionsBuilder.Row(
            (OptionsStrings.Options_Label_Thickness, _b.Number(nameof(PlaketteSettings.NewRectangleThicknessMm), SettingsStore.MinThicknessMm, SettingsStore.MaxThicknessMm,
                0.1, mm, mmUnit, s => s.NewRectangleThicknessMm, (s, v) => s with { NewRectangleThicknessMm = v }, 110)),
            (OptionsStrings.Options_Label_LineStyle, _b.Choice(nameof(PlaketteSettings.NewRectangleOutlineStyle), LineStyles(), s => s.NewRectangleOutlineStyle,
                (s, v) => s with { NewRectangleOutlineStyle = v }, 160)),
            (OptionsStrings.Options_Label_FillStyle, _b.Choice(nameof(PlaketteSettings.NewRectangleFillStyle), FillStyles(), s => s.NewRectangleFillStyle,
                (s, v) => s with { NewRectangleFillStyle = v }, 180)),
            (OptionsStrings.Options_Label_LineColor, ColorBox(nameof(PlaketteSettings.NewRectangleLineColor), s => s.NewRectangleLineColor, (s, v) => s with { NewRectangleLineColor = v })),
            (OptionsStrings.Options_Label_FillColor, ColorBox(nameof(PlaketteSettings.NewRectangleFillColor), s => s.NewRectangleFillColor, (s, v) => s with { NewRectangleFillColor = v })),
            (OptionsStrings.Options_Label_Rounding, _b.Number(nameof(PlaketteSettings.NewRectangleRounding), 0, RectangleItem.MaxRounding, 1, "0", null,
                s => s.NewRectangleRounding, (s, v) => s with { NewRectangleRounding = (int)Math.Round(v) }, 90))),
            nameof(PlaketteSettings.NewRectangleThicknessMm), nameof(PlaketteSettings.NewRectangleFillStyle));

        _b.Group("", OptionsStrings.Options_Group_Ellipse, null, OptionsBuilder.Row(
            (OptionsStrings.Options_Label_Thickness, _b.Number(nameof(PlaketteSettings.NewEllipseThicknessMm), SettingsStore.MinThicknessMm, SettingsStore.MaxThicknessMm,
                0.1, mm, mmUnit, s => s.NewEllipseThicknessMm, (s, v) => s with { NewEllipseThicknessMm = v }, 110)),
            (OptionsStrings.Options_Label_LineStyle, _b.Choice(nameof(PlaketteSettings.NewEllipseOutlineStyle), LineStyles(), s => s.NewEllipseOutlineStyle,
                (s, v) => s with { NewEllipseOutlineStyle = v }, 160)),
            (OptionsStrings.Options_Label_FillStyle, _b.Choice(nameof(PlaketteSettings.NewEllipseFillStyle), FillStyles(), s => s.NewEllipseFillStyle,
                (s, v) => s with { NewEllipseFillStyle = v }, 180)),
            (OptionsStrings.Options_Label_LineColor, ColorBox(nameof(PlaketteSettings.NewEllipseLineColor), s => s.NewEllipseLineColor, (s, v) => s with { NewEllipseLineColor = v })),
            (OptionsStrings.Options_Label_FillColor, ColorBox(nameof(PlaketteSettings.NewEllipseFillColor), s => s.NewEllipseFillColor, (s, v) => s with { NewEllipseFillColor = v }))),
            nameof(PlaketteSettings.NewEllipseThicknessMm), nameof(PlaketteSettings.NewEllipseFillStyle));

        _b.Group("", OptionsStrings.Options_Group_Label, OptionsStrings.Options_Desc_NewLabel, OptionsBuilder.Row(
            (PageStrings.Page_Start_Width, _b.Number(nameof(PlaketteSettings.NewLabelWidthMm), LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm, 1, "0.##", mmUnit,
                s => s.NewLabelWidthMm, (s, v) => s with { NewLabelWidthMm = v }, 120)),
            (PageStrings.Page_Start_Height, _b.Number(nameof(PlaketteSettings.NewLabelHeightMm), LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm, 1, "0.##", mmUnit,
                s => s.NewLabelHeightMm, (s, v) => s with { NewLabelHeightMm = v }, 120)),
            (PageStrings.Page_Start_Resolution, _b.Choice(nameof(PlaketteSettings.NewLabelDpi),
                Units.SupportedDpi.Select(d => (d, string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_Dpi, d))).ToArray(),
                s => s.NewLabelDpi, (s, v) => s with { NewLabelDpi = v }, 120))),
            nameof(PlaketteSettings.NewLabelWidthMm), nameof(PlaketteSettings.NewLabelHeightMm), nameof(PlaketteSettings.NewLabelDpi));

        _b.Card("", OptionsStrings.Options_Field_VariablePrefix, OptionsStrings.Options_Desc_VariablePrefix,
            _b.Text(nameof(PlaketteSettings.VariablePrefix), s => s.VariablePrefix, (s, v) => s with { VariablePrefix = v }, OptionsStrings.Options_VariablePrefix_None, 160),
            nameof(PlaketteSettings.VariablePrefix));
    }

    /// <summary>Farbe als „#RRGGBB“ (leer = schwarz); eine ungültige Eingabe wird verworfen.</summary>
    private TextBox ColorBox(string property, Func<PlaketteSettings, string> get, Func<PlaketteSettings, string, PlaketteSettings> set) =>
        _b.Text(property, get, set, OptionsStrings.Options_Color_Black, 110);

    // ================= Raster und Fangen =================

    private void BuildGrid()
    {
        _b.Section("grid", OptionsStrings.Options_Section_GridMore, "designer");
        var sameY = _b.Toggle(nameof(PlaketteSettings.GridYMm), s => s.GridYMm is null, (s, v) => s with { GridYMm = v ? null : s.GridMm });
        var yBox = _b.Number(nameof(PlaketteSettings.GridYMm), SettingsStore.MinGridMm, SettingsStore.MaxGridMm, 0.5, "0.0#", "mm",
            s => s.GridYMm ?? s.GridMm, (s, v) => s with { GridYMm = v }, 120);
        _b.OnLoad(s => yBox.IsEnabled = s.GridYMm is not null && !_state.IsLocked(nameof(PlaketteSettings.GridYMm)));
        _b.Group("", OptionsStrings.Options_Field_GridYMm, OptionsStrings.Options_Desc_GridYMm,
            OptionsBuilder.Row((OptionsStrings.Options_Label_SameAsHorizontal, sameY), (OptionsStrings.Options_Field_GridYMm, yBox)), nameof(PlaketteSettings.GridYMm));
        _b.Group("", OptionsStrings.Options_Group_GridOffset, OptionsStrings.Options_Desc_GridOffset, OptionsBuilder.Row(
            (OptionsStrings.Options_Label_Horizontal, _b.Number(nameof(PlaketteSettings.GridOffsetXMm), 0, SettingsStore.MaxGridOffsetMm, 0.5, "0.0#", "mm",
                s => s.GridOffsetXMm, (s, v) => s with { GridOffsetXMm = v }, 120)),
            (OptionsStrings.Options_Label_Vertical, _b.Number(nameof(PlaketteSettings.GridOffsetYMm), 0, SettingsStore.MaxGridOffsetMm, 0.5, "0.0#", "mm",
                s => s.GridOffsetYMm, (s, v) => s with { GridOffsetYMm = v }, 120))),
            nameof(PlaketteSettings.GridOffsetXMm), nameof(PlaketteSettings.GridOffsetYMm));
        _b.Card("", OptionsStrings.Options_Field_SnapToObjects, OptionsStrings.Options_Desc_SnapToObjects,
            _b.Toggle(nameof(PlaketteSettings.SnapToObjects), s => s.SnapToObjects, (s, v) => s with { SnapToObjects = v }), nameof(PlaketteSettings.SnapToObjects));
    }

    // ================= Designer =================

    private void BuildDesigner()
    {
        _b.Section("designer", OptionsStrings.Options_Section_Designer, "designer");
        _b.Card("", OptionsStrings.Options_Field_RubberBand, OptionsStrings.Options_Desc_RubberBand,
            _b.Choice(nameof(PlaketteSettings.RubberBand), [(RubberBandMode.Enclosed, OptionsStrings.Options_RubberBand_Enclosed),
                (RubberBandMode.Touching, OptionsStrings.Options_RubberBand_Touching)], s => s.RubberBand, (s, v) => s with { RubberBand = v }),
            nameof(PlaketteSettings.RubberBand));
        _b.Group("", OptionsStrings.Options_Group_Markers, OptionsStrings.Options_Desc_Markers, OptionsBuilder.Row(
            (OptionsStrings.Options_Marker_Name, _b.Toggle(nameof(PlaketteSettings.ShowNameMarker), s => s.ShowNameMarker, (s, v) => s with { ShowNameMarker = v })),
            (OptionsStrings.Options_Marker_PrinterElement, _b.Toggle(nameof(PlaketteSettings.ShowPrinterElementMarker), s => s.ShowPrinterElementMarker, (s, v) => s with { ShowPrinterElementMarker = v })),
            (OptionsStrings.Options_Marker_DataSource, _b.Toggle(nameof(PlaketteSettings.ShowDataSourceMarker), s => s.ShowDataSourceMarker, (s, v) => s with { ShowDataSourceMarker = v })),
            (OptionsStrings.Options_Marker_Counter, _b.Toggle(nameof(PlaketteSettings.ShowCounterMarker), s => s.ShowCounterMarker, (s, v) => s with { ShowCounterMarker = v })),
            (OptionsStrings.Options_Marker_Locked, _b.Toggle(nameof(PlaketteSettings.ShowLockedMarker), s => s.ShowLockedMarker, (s, v) => s with { ShowLockedMarker = v })),
            (OptionsStrings.Options_Marker_Events, _b.Toggle(nameof(PlaketteSettings.ShowEventsMarker), s => s.ShowEventsMarker, (s, v) => s with { ShowEventsMarker = v }))),
            nameof(PlaketteSettings.ShowNameMarker));
        _b.Card("", OptionsStrings.Options_Field_ShowToolboxLabels, OptionsStrings.Options_Desc_ShowToolboxLabels,
            _b.Toggle(nameof(PlaketteSettings.ShowToolboxLabels), s => s.ShowToolboxLabels, (s, v) => s with { ShowToolboxLabels = v }), nameof(PlaketteSettings.ShowToolboxLabels));
        _b.Card("", OptionsStrings.Options_Field_PrinterFontsOnly, OptionsStrings.Options_Desc_PrinterFontsOnly,
            _b.Toggle(nameof(PlaketteSettings.PrinterFontsOnly), s => s.PrinterFontsOnly, (s, v) => s with { PrinterFontsOnly = v }), nameof(PlaketteSettings.PrinterFontsOnly));
        // B5: Systemschriften in der Schriftliste und Druckerschrift neuer Texte
        _b.Card("", TextStrings.Text_Settings_Field_SystemFonts, TextStrings.Text_Settings_Desc_SystemFonts,
            _b.Choice(nameof(PlaketteSettings.SystemFonts), [(SystemFontsMode.Optional, TextStrings.Text_Settings_SystemFonts_Optional),
                (SystemFontsMode.AlwaysHide, TextStrings.Text_Settings_SystemFonts_AlwaysHide), (SystemFontsMode.NeverHide, TextStrings.Text_Settings_SystemFonts_NeverHide)],
                s => s.SystemFonts, (s, v) => s with { SystemFonts = v }), nameof(PlaketteSettings.SystemFonts));
        _b.Card("", TextStrings.Text_Settings_Field_DefaultPrinterFont, TextStrings.Text_Settings_Desc_DefaultPrinterFont,
            _b.Choice(nameof(PlaketteSettings.DefaultPrinterFont), PrinterFontChoices(), s => s.DefaultPrinterFont, (s, v) => s with { DefaultPrinterFont = v }),
            nameof(PlaketteSettings.DefaultPrinterFont));
        // Ansicht der Arbeitsfläche, die sich Plakette merkt
        _b.Card("", OptionsStrings.Options_Field_ShowPrintArea, OptionsStrings.Options_Desc_ShowPrintArea,
            _b.Toggle(nameof(PlaketteSettings.ShowPrintArea), s => s.ShowPrintArea, (s, v) => s with { ShowPrintArea = v }), nameof(PlaketteSettings.ShowPrintArea));
        var guidesText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        guidesText.Classes.Add("caption");
        var clearGuides = OptionsBuilder.Button("", OptionsStrings.Options_Guides_Clear, () => _state.UpdateSettings(s => s with { Guides = [] }));
        var guidesPanel = new StackPanel { Spacing = 6 };
        guidesPanel.Children.Add(guidesText);
        guidesPanel.Children.Add(clearGuides);
        _b.Group("", OptionsStrings.Options_Field_Guides, OptionsStrings.Options_Desc_Guides, guidesPanel, nameof(PlaketteSettings.Guides));
        _b.OnLoad(s =>
        {
            guidesText.Text = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Guides_Count, s.Guides.Count);
            clearGuides.IsVisible = s.Guides.Count > 0;
        });
    }

    /// <summary>Druckerschriften für neue Texte: die eingebauten mit Vorschau (0, A … H).</summary>
    private static (string, string)[] PrinterFontChoices() => Core.Rendering.PrinterFonts.BuiltIn
        .Where(f => f.Kind != Core.Rendering.PrinterFontKind.NotYetShown)
        .Select(f => (f.Name, f.Kind == Core.Rendering.PrinterFontKind.Scalable ? f.Name
            : string.Format(CultureInfo.CurrentCulture, TextStrings.Text_Settings_PrinterFont, f.Name, f.Family)))
        .ToArray();

    // ================= Drucken =================

    private void BuildPrinting()
    {
        _b.Section("print", OptionsStrings.Options_Section_Printing, "print");
        var printer = new ComboBox { Width = 220, Tag = nameof(PlaketteSettings.NewLabelPrinterId) };
        printer.SelectionChanged += (_, _) =>
        {
            if (_b.Loading || printer.SelectedItem is not ComboBoxItem item) return;
            _state.UpdateSettings(s => s with { NewLabelPrinterId = item.Tag as string });
        };
        _b.OnLoad(s =>
        {
            printer.Items.Clear();
            printer.Items.Add(new ComboBoxItem { Content = OptionsStrings.Options_NewLabelPrinter_None, Tag = null });
            foreach (var p in s.Printers) printer.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
            printer.SelectedItem = printer.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == s.NewLabelPrinterId) ?? printer.Items[0];
        });
        _b.Card("", OptionsStrings.Options_Field_NewLabelPrinterId, OptionsStrings.Options_Desc_NewLabelPrinterId, printer, nameof(PlaketteSettings.NewLabelPrinterId));
        _b.Card("", OptionsStrings.Options_Field_PrinterSettingsSource, OptionsStrings.Options_Desc_PrinterSettingsSource,
            _b.Choice(nameof(PlaketteSettings.PrinterSettingsSource), [(PrinterSettingsSource.Label, OptionsStrings.Options_PrinterSettings_Label),
                (PrinterSettingsSource.Printer, OptionsStrings.Options_PrinterSettings_Printer)], s => s.PrinterSettingsSource,
                (s, v) => s with { PrinterSettingsSource = v }, 260), nameof(PlaketteSettings.PrinterSettingsSource));
        _b.Card("", OptionsStrings.Options_Field_PreviewMaxPages, OptionsStrings.Options_Desc_PreviewMaxPages,
            _b.Number(nameof(PlaketteSettings.PreviewMaxPages), 1, SettingsStore.MaxPreviewPages, 10, "0", null, s => s.PreviewMaxPages,
                (s, v) => s with { PreviewMaxPages = (int)Math.Round(v) }), nameof(PlaketteSettings.PreviewMaxPages));
        _b.Card("", OptionsStrings.Options_Field_AllowStoreInPrinter, OptionsStrings.Options_Desc_AllowStoreInPrinter,
            _b.Toggle(nameof(PlaketteSettings.AllowStoreInPrinter), s => s.AllowStoreInPrinter, (s, v) => s with { AllowStoreInPrinter = v }),
            nameof(PlaketteSettings.AllowStoreInPrinter));
        _b.Card("\ue8b9", OptionsStrings.Options_Field_TestLabelBranding, OptionsStrings.Options_Desc_TestLabelBranding,
            _b.Toggle(nameof(PlaketteSettings.TestLabelBranding), s => s.TestLabelBranding, (s, v) => s with { TestLabelBranding = v }),
            nameof(PlaketteSettings.TestLabelBranding));
    }

    // ================= Start =================

    private void BuildStart()
    {
        _b.Section("start", OptionsStrings.Options_Section_Start, "start");
        _b.Card("", OptionsStrings.Options_Field_ShowStartPage, OptionsStrings.Options_Desc_ShowStartPage,
            _b.Toggle(nameof(PlaketteSettings.ShowStartPage), s => s.ShowStartPage, (s, v) => s with { ShowStartPage = v }), nameof(PlaketteSettings.ShowStartPage));
        _b.Card("", OptionsStrings.Options_Field_ShowThumbnails, OptionsStrings.Options_Desc_ShowThumbnails,
            _b.Toggle(nameof(PlaketteSettings.ShowThumbnails), s => s.ShowThumbnails, (s, v) => s with { ShowThumbnails = v }), nameof(PlaketteSettings.ShowThumbnails));
        _b.Card("", OptionsStrings.Options_Field_OpenInNewWindow, OptionsStrings.Options_Desc_OpenInNewWindow,
            _b.Toggle(nameof(PlaketteSettings.OpenInNewWindow), s => s.OpenInNewWindow, (s, v) => s with { OpenInNewWindow = v }), nameof(PlaketteSettings.OpenInNewWindow));
        _b.Card("", OptionsStrings.Options_Field_SingleInstance, OptionsStrings.Options_Desc_SingleInstance,
            _b.Toggle(nameof(PlaketteSettings.SingleInstance), s => s.SingleInstance, (s, v) => s with { SingleInstance = v }), nameof(PlaketteSettings.SingleInstance));
        _b.Card("", OptionsStrings.Options_Field_FirstRunDone, OptionsStrings.Options_Desc_FirstRunDone,
            OptionsBuilder.Button("", OptionsStrings.Options_FirstRun_Show, () =>
            {
                _state.UpdateSettings(s => s with { FirstRunDone = false });
                _state.RequestPage("start");
            }), nameof(PlaketteSettings.FirstRunDone));
        // Einfache Ansicht: die Abfrage beim Start wieder anzeigen (an) bzw. nicht mehr (aus = „Nicht mehr anzeigen“)
        _b.Card("\ue946", OptionsStrings.Options_Field_HideViewModePrompt, OptionsStrings.Options_Desc_HideViewModePrompt,
            _b.Toggle(nameof(PlaketteSettings.HideViewModePrompt), s => !s.HideViewModePrompt, (s, v) => s with { HideViewModePrompt = !v }),
            nameof(PlaketteSettings.HideViewModePrompt));
    }

    // ================= Bestätigungen =================

    private void BuildConfirmations()
    {
        _b.Section("confirm", OptionsStrings.Options_Section_Confirmations);
        _b.Card("", OptionsStrings.Options_Field_ConfirmRemovePrinter, OptionsStrings.Options_Desc_ConfirmRemovePrinter,
            _b.Toggle(nameof(PlaketteSettings.ConfirmRemovePrinter), s => s.ConfirmRemovePrinter, (s, v) => s with { ConfirmRemovePrinter = v }),
            nameof(PlaketteSettings.ConfirmRemovePrinter));
        _b.Card("", OptionsStrings.Options_Field_ConfirmPrintAbove, OptionsStrings.Options_Desc_ConfirmPrintAbove,
            _b.Number(nameof(PlaketteSettings.ConfirmPrintAbove), 0, SettingsStore.MaxConfirmPrintAbove, 100, "0", OptionsStrings.Options_Unit_Labels,
                s => s.ConfirmPrintAbove, (s, v) => s with { ConfirmPrintAbove = (int)Math.Round(v) }), nameof(PlaketteSettings.ConfirmPrintAbove));
    }

    // ================= Datenschutz und Updates =================

    private void BuildPrivacy()
    {
        _b.Section("privacy", OptionsStrings.Options_Section_Privacy, "privacy");
        _b.Note(OptionsStrings.Options_Privacy_Note);
        if (UpdateNotice.Forbidden(_state))
        {
            _b.Card("", OptionsStrings.Options_Field_CheckForUpdates, OptionsStrings.Options_Update_Disabled, new TextBlock(), nameof(PlaketteSettings.CheckForUpdates));
            return;
        }
        _b.Card("", OptionsStrings.Options_Field_CheckForUpdates, OptionsStrings.Options_Desc_CheckForUpdates,
            _b.Toggle(nameof(PlaketteSettings.CheckForUpdates), s => s.CheckForUpdates, (s, v) => s with { CheckForUpdates = v }),
            nameof(PlaketteSettings.CheckForUpdates));
        var panel = new StackPanel { Spacing = 6 };
        _updateText.Classes.Add("caption");
        panel.Children.Add(_updateText);
        // Statisches Ereignis: Dauerhaft angemeldet hielte es die Seite samt Fenster und Zustand fest, auch nach dem Schließen
        _updateText.WhileAttached(() =>
        {
            UpdateNotice.Changed += ShowUpdate;
            ShowUpdate();
        }, () => UpdateNotice.Changed -= ShowUpdate);
        panel.Children.Add(OptionsBuilder.Button("", OptionsStrings.Options_Update_CheckNow,
            () => Ui.Run(_state, async () => await UpdateNotice.CheckNowAsync(_state), OptionsStrings.Options_Update_CheckNow)));
        _b.Group("", OptionsStrings.Options_Update_Title, OptionsStrings.Options_Update_WhatIsSent, panel);
        BuildProxy();
    }

    /// <summary>Eigener Proxy (Kapitel 14 SE-145): Adresse und Benutzer in den Einstellungen, Passwort bei den geheimen Werten.</summary>
    private void BuildProxy()
    {
        var password = new TextBox { Width = 180, PasswordChar = '•', PlaceholderText = OptionsStrings.Options_Secrets_Value };
        var save = OptionsBuilder.Button("", OptionsStrings.Options_Secrets_Save, () =>
        {
            try
            {
                if (string.IsNullOrEmpty(password.Text)) PlaketteSecrets.Current.Remove(UpdateNotice.ProxyModule, UpdateNotice.ProxyKey);
                else PlaketteSecrets.Current.Set(UpdateNotice.ProxyModule, UpdateNotice.ProxyKey, password.Text.AsSpan());
                _state.Report(NoticeKind.Success, OptionsStrings.Options_Proxy_PasswordSaved);
            }
            catch (SecretStoreException ex)
            {
                _state.Report(NoticeKind.Error, ex.Message);
            }
            finally
            {
                password.Text = "";
            }
            LoadSecrets();
        });
        _b.Group("", OptionsStrings.Options_Proxy_Title, OptionsStrings.Options_Proxy_Text, OptionsBuilder.Row(
            (OptionsStrings.Options_Field_ProxyAddress, _b.Text(nameof(PlaketteSettings.ProxyAddress), s => s.ProxyAddress, (s, v) => s with { ProxyAddress = v },
                OptionsStrings.Options_Proxy_System, 220)),
            (OptionsStrings.Options_Field_ProxyUser, _b.Text(nameof(PlaketteSettings.ProxyUser), s => s.ProxyUser, (s, v) => s with { ProxyUser = v }, null, 160)),
            (OptionsStrings.Options_Proxy_Password, password), ("", save)),
            nameof(PlaketteSettings.ProxyAddress), nameof(PlaketteSettings.ProxyUser));
    }

    private void ShowUpdate() => _updateText.Text = UpdateNotice.Last?.Message ?? OptionsStrings.Options_Update_NotChecked;

    // ================= Geheime Werte =================

    private void BuildSecrets()
    {
        _b.Section("secrets", OptionsStrings.Options_Section_Secrets, "settings");
        _b.Note(OptionsStrings.Options_Secrets_Note);
        var status = new StackPanel { Spacing = 6 };
        _secretStatus.Classes.Add("caption");
        status.Children.Add(_secretStatus);
        status.Children.Add(_secretList);
        _b.Group("", OptionsStrings.Options_Secrets_Stored, null, status, nameof(PlaketteSettings.AllowUnprotectedSecrets));

        var module = new ComboBox { Width = 200 };
        var key = new TextBox { Width = 180, PlaceholderText = OptionsStrings.Options_Secrets_Key, Tag = "secretKey" };
        var value = new TextBox { Width = 200, PasswordChar = '•', PlaceholderText = OptionsStrings.Options_Secrets_Value, RevealPassword = false, Tag = "secretValue" };
        foreach (var (id, label) in Modules()) module.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        module.SelectedIndex = 0;
        var save = OptionsBuilder.Button("", OptionsStrings.Options_Secrets_Save, () =>
        {
            if (module.SelectedItem is not ComboBoxItem { Tag: string moduleId }) return;
            var keyText = key.Text?.Trim() ?? "";
            if (!ProtectedSecretStore.IsValidName(keyText) || string.IsNullOrEmpty(value.Text))
            {
                _state.Report(NoticeKind.Warning, OptionsStrings.Options_Secrets_InvalidName);
                return;
            }
            try
            {
                PlaketteSecrets.Current.Set(moduleId, keyText, value.Text.AsSpan());
                _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Secrets_Saved, keyText));
            }
            catch (SecretStoreException ex)
            {
                _state.Report(NoticeKind.Error, ex.Message);
            }
            finally
            {
                // Das Feld zeigt den Wert nie wieder – auch nicht nach dem Speichern
                value.Text = "";
            }
            LoadSecrets();
        });
        save.Tag = "secretSave";
        _b.Group("", OptionsStrings.Options_Secrets_Override, OptionsStrings.Options_Secrets_OverrideText, OptionsBuilder.Row(
            (OptionsStrings.Options_Secrets_Module, module), (OptionsStrings.Options_Secrets_Key, key), (OptionsStrings.Options_Secrets_Value, value), ("", save)));
    }

    /// <summary>Wählbare Bereiche: Datenquellen und die installierten Module (mit ihren erklärten Schlüsseln).</summary>
    private static IEnumerable<(string Id, string Label)> Modules()
    {
        yield return (PlaketteSecrets.DatabaseModule, OptionsStrings.Options_Secrets_Databases);
        // SEC-014: Anmeldungen der Formulare, Name „credentialKey:rechner:port“
        yield return (Core.Forms.FormRun.SecretModule, OptionsStrings.Options_Secrets_Forms);
        var catalog = Core.Extensibility.PlaketteModules.Current;
        foreach (var importer in catalog.Importers) yield return (importer.Id, importer.DisplayName);
        foreach (var exporter in catalog.Exporters) yield return (exporter.Id, exporter.DisplayName);
    }

    private void LoadSecrets()
    {
        _secretList.Children.Clear();
        var store = (PlaketteSecrets.Current as LazySecretStore)?.Store ?? PlaketteSecrets.Current as ProtectedSecretStore;
        if (store is null)
        {
            _secretStatus.Text = OptionsStrings.Options_Secrets_Protection_MemoryOnly;
            return;
        }
        var protection = OptionsStrings.ResourceManager.GetString("Options_Secrets_Protection_" + store.Protection, OptionsStrings.Culture) ?? store.Protection.ToString();
        _secretStatus.Text = store.Warning is { } warning ? protection + " – " + warning : protection;
        IReadOnlyList<SecretEntry> entries;
        try { entries = store.Entries; }
        catch (SecretStoreException ex)
        {
            _secretStatus.Text = ex.Message;
            return;
        }
        foreach (var entry in entries)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = new TextBlock { Text = SecretLabel(entry), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(text, entry.Module + " · " + entry.Key);
            text.Classes.Add("body");
            var remove = OptionsBuilder.Button("", OptionsStrings.Options_Secrets_Remove, () =>
            {
                try
                {
                    PlaketteSecrets.Current.Remove(entry.Module, entry.Key);
                }
                catch (SecretStoreException ex) { _state.Report(NoticeKind.Error, ex.Message); }
                LoadSecrets();
            });
            Grid.SetColumn(remove, 1);
            row.Children.Add(text);
            row.Children.Add(remove);
            _secretList.Children.Add(row);
        }
        if (entries.Count == 0)
        {
            var none = new TextBlock { Text = OptionsStrings.Options_Secrets_None };
            none.Classes.Add("caption");
            _secretList.Children.Add(none);
        }
    }

    /// <summary>
    /// Verständlicher Name eines geheimen Werts: Bereich (Datenquellen, Modul) und der gemerkte Name (Datenbank: Art,
    /// Server, Datenbank, Benutzer); ohne Namen bei Datenbanken der Name der Anmeldung ohne Prüfwert, sonst der Schlüssel.
    /// </summary>
    private string SecretLabel(SecretEntry entry)
    {
        string area = Modules().FirstOrDefault(m => m.Id == entry.Module).Label ?? entry.Module;
        if (ViewMemory.SecretName(_state.Settings, entry.Module, entry.Key) is { } name) return area + " · " + name;
        if (entry.Module == PlaketteSecrets.DatabaseModule && entry.Key.LastIndexOf(':') is > 0 and int colon) return area + " · " + entry.Key[..colon];
        return area + " · " + entry.Key;
    }

    // ================= Verwaltung =================

    private void BuildAdministration()
    {
        _b.Section("admin", OptionsStrings.Options_Section_Administration, "admin");
        _b.Note(OptionsStrings.Options_Admin_Note);
        var layers = _state.Layers;
        var lines = new StackPanel { Spacing = 4 };
        void Add(string text)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            block.Classes.Add("caption");
            lines.Children.Add(block);
        }
        Add(layers.PolicySources.Count == 0 ? OptionsStrings.Options_Admin_NoPolicies
            : string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Admin_Policies, string.Join(", ", layers.PolicySources)));
        if (layers.HasPolicies)
            Add(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Admin_Locked,
                string.Join(", ", layers.LockedSettings.Select(SettingsStore.FieldDisplayName))));
        Add(layers.DefaultSources.Count == 0 ? OptionsStrings.Options_Admin_NoDefaults
            : string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Admin_Defaults, string.Join(", ", layers.DefaultSources)));
        foreach (var problem in layers.Problems) Add(problem);
        var disabled = new TextBlock { TextWrapping = TextWrapping.Wrap };
        disabled.Classes.Add("caption");
        lines.Children.Add(disabled);
        _b.OnLoad(s => disabled.Text = s.DisabledFeatures.Count == 0 ? OptionsStrings.Options_Admin_NoDisabled
            : string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Admin_Disabled, string.Join(", ", s.DisabledFeatures.Select(FeatureSwitches.DisplayName))));
        Add(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Admin_MachineFolder, SystemSettings.MachineFolder));
        _b.Group("", OptionsStrings.Options_Admin_Title, null, lines);
    }
}
