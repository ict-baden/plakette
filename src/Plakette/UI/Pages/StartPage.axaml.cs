// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.UI.Pages;

/// <summary>
/// Start (Spezifikation §9.3): neues Etikett mit Breite, Höhe und dpi oder aus einer gängigen Größe, Öffnen, zuletzt
/// verwendete Dateien. In der einfachen Ansicht stattdessen nur wenige große Schritte (<see cref="SimpleStart"/>): Drucker
/// einrichten, neues Etikett mit einem Klick, Öffnen, Import und die letzten Dateien.
/// </summary>
public partial class StartPage : UserControl, IPage
{
    /// <summary>Gängige Größen in mm; die letzte ist 4 × 6 Zoll.</summary>
    internal static readonly (double Width, double Height, bool Inch)[] Templates =
    [
        (100, 50, false), (100, 150, false), (57, 32, false), (50, 25, false), (101.6, 152.4, true),
    ];

    /// <summary>Höchstzahl der zuletzt verwendeten Dateien in der einfachen Ansicht.</summary>
    internal const int SimpleRecentCount = 5;

    private readonly AppState _state = null!;
    private MeasureUnit _unit;
    private bool _simple;
    private bool _expanded;

    /// <summary>Für den XAML-Vorschauer.</summary>
    public StartPage() => InitializeComponent();

    internal StartPage(AppState state)
    {
        InitializeComponent();
        _state = state;
        foreach (var dpi in Units.SupportedDpi)
            DpiBox.Items.Add(new ComboBoxItem { Content = string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_Dpi, dpi), Tag = dpi });
        DpiBox.SelectedIndex = 0;
        foreach (var template in Templates) TemplatePanel.Children.Add(TemplateButton(template));
        // B11: neues Etikett mit Assistent und Etikettenkatalog
        WizardButton = Catalog.StartCatalog.Attach(this, state, TemplatePanel);
        _unit = state.Settings.Unit;
        ApplyUnit();
        // B18: Größe und Auflösung wie zuletzt angelegt (Einstellungen › Neue Etiketten)
        SetSize(state.Settings.NewLabelWidthMm, state.Settings.NewLabelHeightMm);
        DpiBox.SelectedItem = DpiBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int d && d == state.Settings.NewLabelDpi) ?? DpiBox.Items[0];
        state.SettingsChanged += OnSettingsChanged;
        Options.StartExtras.Attach(this, state, WelcomeHost, ExtrasHost);
        Import.ZplImportUi.AttachStart(this, state, ImportHost);
        // PDF oder Bild als neues Etikett – gleich unter „Öffnen“, in beiden Ansichten dieselbe Karte (in der einfachen Ansicht
        // ist der Import von Druckdaten dazwischen ausgeblendet, sie folgt also auch dort direkt auf „Öffnen“)
        PictureImportCard = Import.PictureImportUi.Card(this, state);
        PictureImportHost.Children.Add(PictureImportCard);
        // Etikett aus Datenquelle drucken (in der einfachen Ansicht nur, wenn es gespeicherte Datenquellen gibt)
        DataSourceCard = DataSources.DataSourceStartCard.Attach(this, state, DataSourceHost);
        // B14: aus der Bibliothek öffnen, alte Vorlagen umwandeln
        Library.StartCards.Attach(this, state, LibraryHost);
        // Einfache Ansicht: neues Etikett, Öffnen, PDF oder Bild importieren, Datenquelle, zuletzt verwendet – ohne Import von
        // Druckdaten, Mitschnitt, Bibliothek, Beispiele, Lernen und Softwareinformation
        SimpleView.HideInSimple(state, ImportHost, LibraryHost, ExtrasHost);
        // Spezifikation 0.3 §7 C15: Neues Etikett – Drucker zuerst; „Überspringen“ zeigt den bisherigen Bereich
        Chooser = new PrinterUx.NewLabelChooser(state, ChooserHost, ClassicPanel, NewText, ChooserSwitchHost);
        // Einfache Ansicht: Drucker einrichten und neues Etikett mit einem Klick statt der Druckerarten
        Simple = new SimpleStart(state, SimpleSetupHost, SimpleNewHost);
        Simple.OtherRequested += () => Expand(true);
        SimpleBackLink = PrinterUx.PrinterUxUi.Link(PageStrings.Page_Start_Simple_Back, back: true);
        SimpleBackLink.Margin = new Thickness(-6, 8, 0, 0);
        SimpleBackLink.HorizontalAlignment = HorizontalAlignment.Left;
        SimpleBackLink.Click += (_, _) => Expand(false);
        SimpleBackHost.Children.Add(SimpleBackLink);
        SimpleView.Watch(this, state, simple =>
        {
            // Aufgeklappt umgeschaltet: die vollständige Ansicht beginnt wie gewohnt mit „Für welchen Drucker?“
            if (_expanded && !simple) Chooser.Show(PrinterUx.ChooserStep.Printer);
            _simple = simple;
            _expanded = false;
            ApplyView();
            BuildRecent();
        });
        BuildRecent();
    }

    /// <summary>Die Seite Start der einfachen Ansicht (Tests, Screenshots).</summary>
    internal SimpleStart Simple { get; } = null!;

    /// <summary>„Zurück zur einfachen Auswahl“ (Tests).</summary>
    internal Button SimpleBackLink { get; } = null!;

    /// <summary>Zeigt in der einfachen Ansicht die vollständige Auswahl „Neues Etikett“ (true) bzw. wieder die einfache.</summary>
    internal void Expand(bool expanded)
    {
        _expanded = expanded && _simple;
        if (_expanded)
        {
            // Mit Drucker gleich dessen Formate (dort „Anderer Drucker“) mit dem in der einfachen Ansicht gewählten Format,
            // sonst „Für welchen Drucker?“
            if (Simple.Printer is { } printer)
            {
                Chooser.ChoosePrinter(printer);
                if (Simple.Format is { } format) Chooser.SelectFormatKey(format.Key);
            }
            else Chooser.Show(PrinterUx.ChooserStep.Printer);
        }
        ApplyView();
    }

    /// <summary>Blendet die Bereiche der einfachen bzw. vollständigen Ansicht ein.</summary>
    private void ApplyView()
    {
        SimpleSetupHost.IsVisible = _simple;
        SimpleNewHost.IsVisible = _simple && !_expanded;
        SimpleBackHost.IsVisible = _simple && _expanded;
        FullNewPanel.IsVisible = !_simple || _expanded;
        if (_simple) Simple.Refresh();
    }

    /// <summary>Spezifikation 0.3 §7 C15: „Für welchen Drucker?“ (Tests, Screenshots).</summary>
    internal PrinterUx.NewLabelChooser Chooser { get; } = null!;

    /// <summary>Karte „PDF oder Bild als Etikett“ (Tests).</summary>
    internal Control PictureImportCard { get; } = null!;

    /// <summary>Karte „Etikett aus Datenquelle drucken“ (Tests).</summary>
    internal Control DataSourceCard { get; } = null!;

    /// <summary>„Neues Etikett mit Assistent …“ (B11, Tests).</summary>
    internal Button WizardButton { get; } = null!;

    /// <inheritdoc/>
    public void OnShown()
    {
        BuildRecent();
        Chooser?.RefreshPrinters();
        // Einfache Ansicht: beim Zurückkommen wieder die einfache Auswahl mit dem aktuellen Drucker
        if (_simple && _expanded) Expand(false);
        else if (_simple) Simple?.Refresh();
    }

    /// <inheritdoc/>
    public void OnHidden() { }

    /// <inheritdoc/>
    public Task PrepareScreenshotAsync()
    {
        BuildRecent();
        if (_simple)
        {
            Expand(false);
            return Ui.IdleAsync();
        }
        // C15: das Bild zeigt „Für welchen Drucker?“
        Chooser.Show(PrinterUx.ChooserStep.Printer);
        return Ui.IdleAsync();
    }

    private void OnSettingsChanged(PlaketteSettings old, PlaketteSettings now)
    {
        if (old.Unit != now.Unit)
        {
            var (width, height) = SizeMm();
            _unit = now.Unit;
            ApplyUnit();
            SetSize(width, height);
        }
        BuildRecent();
        if (!ReferenceEquals(old.Printers, now.Printers)) Chooser?.RefreshPrinters();
        // Einfache Ansicht: Drucker, Standarddrucker, Drucker für neue Etiketten oder zuletzt angelegte Größe geändert
        if (_simple && old.ViewMode == now.ViewMode && Simple is not null
            && (!ReferenceEquals(old.Printers, now.Printers) || old.DefaultPrinterId != now.DefaultPrinterId || old.NewLabelPrinterId != now.NewLabelPrinterId
                || old.NewLabelWidthMm != now.NewLabelWidthMm || old.NewLabelHeightMm != now.NewLabelHeightMm))
            Simple.Refresh();
    }

    // ================= Neues Etikett =================

    private bool Inch => _unit == MeasureUnit.Inch;

    /// <summary>Grenzen, Schritt und Einheit der beiden Felder für die eingestellte Einheit.</summary>
    private void ApplyUnit()
    {
        var symbol = Inch ? Strings.App_Unit_Inch : Strings.App_Unit_Mm;
        WidthUnit.Text = symbol;
        HeightUnit.Text = symbol;
        foreach (var (box, min, max) in new[] { (WidthBox, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm), (HeightBox, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm) })
        {
            box.Minimum = Display(min);
            box.Maximum = Display(max);
            box.Increment = Inch ? 0.1m : 1m;
            box.FormatString = Inch ? "0.###" : "0.##";
        }
    }

    private decimal Display(double mm) => (decimal)Math.Round(Inch ? Units.MmToInch(mm) : mm, 3);

    private double ToMm(decimal value) => Inch ? Units.InchToMm((double)value) : (double)value;

    private void SetSize(double widthMm, double heightMm)
    {
        WidthBox.Value = Math.Clamp(Display(widthMm), WidthBox.Minimum, WidthBox.Maximum);
        HeightBox.Value = Math.Clamp(Display(heightMm), HeightBox.Minimum, HeightBox.Maximum);
    }

    /// <summary>Die eingegebene Größe in mm, in den erlaubten Grenzen (leeres Feld: Standard).</summary>
    internal (double Width, double Height) SizeMm()
    {
        double width = WidthBox.Value is { } w ? ToMm(w) : 100;
        double height = HeightBox.Value is { } h ? ToMm(h) : 50;
        return (Math.Clamp(width, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm), Math.Clamp(height, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm));
    }

    /// <summary>Die Einrichtung für das neue Etikett aus den Feldern.</summary>
    internal LabelSetup NewSetup()
    {
        var (width, height) = SizeMm();
        int dpi = DpiBox.SelectedItem is ComboBoxItem { Tag: int value } ? value : Units.SupportedDpi[0];
        return new LabelSetup { WidthMm = Math.Round(width, 3), HeightMm = Math.Round(height, 3), Dpi = dpi };
    }

    private Button TemplateButton((double Width, double Height, bool Inch) template)
    {
        var text = template.Inch
            ? string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_SizeInch, Number(Units.MmToInch(template.Width)), Number(Units.MmToInch(template.Height)))
            : string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_SizeMm, Number(template.Width), Number(template.Height));
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
        ToolTip.SetTip(button, string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_TemplateTip, text));
        button.Click += (_, _) => SetSize(template.Width, template.Height);
        return button;
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    private void Create_Click(object? sender, RoutedEventArgs e)
    {
        var setup = NewSetup();
        _state.UpdateSettings(s => s with { NewLabelWidthMm = setup.WidthMm, NewLabelHeightMm = setup.HeightMm, NewLabelDpi = setup.Dpi });
        Ui.Run(_state, async () =>
        {
            if (await _state.NewAsync(setup)) _state.RequestPage("designer");
        }, Strings.App_Command_New);
    }

    private void Open_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, async () =>
    {
        if (await _state.OpenAsync()) _state.RequestPage("designer");
    }, Strings.App_Command_Open);

    // ================= Zuletzt verwendet =================

    private void BuildRecent()
    {
        RecentPanel.Children.Clear();
        // Aufgeräumte Arbeitsdateien des Servers nicht zeigen: Übrig wäre nur ein interner Pfad
        var known = _state.Settings.RecentFiles.Where(p => !_state.IsForgotten(p));
        var recent = _simple ? known.Take(SimpleRecentCount) : known;
        foreach (var path in recent) RecentPanel.Children.Add(RecentButton(path));
        NoRecentText.IsVisible = RecentPanel.Children.Count == 0;
    }

    private Button RecentButton(string path)
    {
        var server = _state.ServerDocuments.Find(path);
        var name = server?.Name ?? Path.GetFileName(path);
        var shown = server?.DisplayPath ?? path;
        var icon = new TextBlock { Text = "", FontSize = 18, Margin = new Thickness(2, 0, 14, 0) };
        icon.Classes.Add("icon");
        var title = new TextBlock { Text = name, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
        title.Classes.Add("body");
        var folder = new TextBlock { Text = server is null ? Path.GetDirectoryName(path) ?? "" : shown[..Math.Max(0, shown.LastIndexOf('/'))], TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
        folder.Classes.Add("caption");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(folder);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        // B18: Vorschaubild statt Symbol (zwischengespeichert, Einstellung „Vorschaubilder“)
        grid.Children.Add(Options.StartExtras.RecentImage(_state, path, icon, folder));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var tip = string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_RecentTip, name);
        var button = new Button { Content = grid };
        button.Classes.Add("card");
        ToolTip.SetTip(button, shown);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => Ui.Run(_state, async () =>
        {
            var from = _state.CurrentPage;
            if (await _state.OpenRecentAsync(path)) _state.ShowOpened(from);
        }, Strings.App_Command_Open);
        return button;
    }
}
