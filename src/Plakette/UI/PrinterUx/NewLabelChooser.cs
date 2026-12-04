// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Plakette.Core.Catalog;
using Plakette.Core.Devices;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Catalog;

namespace Plakette.UI.PrinterUx;

/// <summary>Die Stufen der Auswahl „Neues Etikett“ auf der Startseite.</summary>
internal enum ChooserStep
{
    /// <summary>„Für welchen Drucker?“: eigene Drucker und Druckerarten.</summary>
    Printer,
    /// <summary>Passende Formate der gewählten Familie.</summary>
    Format,
    /// <summary>Wie bisher: Breite, Höhe, Auflösung, gängige Größen, Assistent („Überspringen“).</summary>
    Classic,
}

/// <summary>
/// „Neues Etikett: Drucker zuerst“ auf der Startseite (Spezifikation 0.3 §7 C15 Nr. 1). Schritt 1 fragt „Für welchen
/// Drucker?“ – oben die eingerichteten Drucker mit Typsymbol und Anschluss, darunter eine Kachel je Druckerart (Symbol,
/// Hersteller, Material mit Symbol, kurzer Satz) und „Weiß ich nicht“. Schritt 2 zeigt nur passende Formate
/// (P-touch: Bänder mit Länge, Brother QL: Medien der Tabelle, sonst Einträge des Etikettenkatalogs) und legt das Etikett
/// mit Druckersprache bzw. Druckerbindung an. „Überspringen“ führt zum bisherigen Bereich mit Breite, Höhe und Auflösung.
/// </summary>
internal sealed class NewLabelChooser
{
    /// <summary>Höchstzahl der Formate als Knopf; die übrigen stehen in „Weitere Formate“.</summary>
    internal const int MaxFormatChips = 8;

    private readonly AppState _state;
    private readonly StackPanel _host;
    private readonly Control _classic;
    private readonly TextBlock _intro;
    private readonly ContentControl _switchHost;
    private readonly string _classicIntro;

    private readonly StackPanel _printerStep = new();
    private readonly WrapPanel _myPrinters = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _myPrintersHeading = PrinterUxUi.Heading(PrinterUxStrings.PrinterUx_Start_MyPrinters);
    private readonly TileGrid _types = new();
    private readonly StackPanel _formatStep = new();
    private readonly Dictionary<DeviceType, Button> _typeTiles = [];
    private readonly Dictionary<string, ToggleButton> _formatChips = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToggleButton> _familyChips = new(StringComparer.Ordinal);
    private readonly Button _skip, _choose, _back, _create;
    private readonly NumericUpDown _length = Number(PrinterUxStrings.PrinterUx_Start_Length);
    private readonly NumericUpDown _width = Number(PageStrings.Page_Start_Width);
    private readonly NumericUpDown _height = Number(PageStrings.Page_Start_Height);
    private readonly ComboBox _dpi = new() { Width = 120 };
    private readonly ComboBox _more = new() { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _summary = PrinterUxUi.Text("", "caption");
    private IReadOnlyList<FamilyFormat> _formats = [];
    private FamilyFormat? _loaded;
    private ToggleButton? _loadedChip;
    private bool _syncing;

    /// <summary>Hängt die Auswahl in <paramref name="host"/> ein; <paramref name="classic"/> ist der bisherige Bereich.</summary>
    public NewLabelChooser(AppState state, StackPanel host, Control classic, TextBlock intro, ContentControl switchHost)
    {
        _state = state;
        _host = host;
        _classic = classic;
        _intro = intro;
        _switchHost = switchHost;
        _classicIntro = intro.Text ?? "";

        _skip = PrinterUxUi.Link(PrinterUxStrings.PrinterUx_Start_Skip, back: false);
        ToolTip.SetTip(_skip, PrinterUxStrings.PrinterUx_Start_SkipTip);
        _skip.Click += (_, _) => Show(ChooserStep.Classic);
        _choose = PrinterUxUi.Link(PrinterUxStrings.PrinterUx_Start_ChoosePrinter, back: true);
        _choose.Click += (_, _) => Show(ChooserStep.Printer);
        _back = PrinterUxUi.Link(PrinterUxStrings.PrinterUx_Start_Back, back: true);
        _back.Click += (_, _) => Show(ChooserStep.Printer);
        _create = CatalogUi.Button(PageStrings.Page_Start_Create, "", accent: true);
        _create.VerticalAlignment = VerticalAlignment.Bottom;
        _create.Click += (_, _) => Ui.Run(_state, async () =>
        {
            if (await CreateAsync()) _state.RequestPage("designer");
        }, Strings.App_Command_New);

        _length.ValueChanged += (_, _) => FieldsChanged(lengthChanged: true);
        _width.ValueChanged += (_, _) => FieldsChanged(lengthChanged: false);
        _height.ValueChanged += (_, _) => FieldsChanged(lengthChanged: false);
        _dpi.SelectionChanged += (_, _) => UpdateSummary();
        _more.SelectionChanged += (_, _) =>
        {
            if (_syncing || _more.SelectedItem is not ComboBoxItem { Tag: FamilyFormat format }) return;
            SelectFormat(format);
        };
        AutomationProperties.SetName(_dpi, PageStrings.Page_Start_Resolution);
        AutomationProperties.SetName(_more, PrinterUxStrings.PrinterUx_Start_More);

        BuildPrinterStep();
        _host.Children.Add(_printerStep);
        _host.Children.Add(_formatStep);
        Show(ChooserStep.Printer);
    }

    // ================= Zustand (auch für Tests) =================

    /// <summary>Die gezeigte Stufe.</summary>
    public ChooserStep Step { get; private set; }

    /// <summary>Die gewählte Familie; null = keine (Stufe 1 oder bisheriger Bereich).</summary>
    public PrinterFamily? Family { get; private set; }

    /// <summary>Der gewählte eingerichtete Drucker; null = eine Druckerart statt eines Druckers.</summary>
    public PrinterDefinition? Printer { get; private set; }

    /// <summary>Das gewählte Format; null = eigene Maße.</summary>
    public FamilyFormat? Format { get; private set; }

    /// <summary>Die Formate der gewählten Familie.</summary>
    public IReadOnlyList<FamilyFormat> Formats => _formats;

    /// <summary>
    /// Das Format der eingelegten Rolle des gewählten Druckers (<see cref="LoadedFormats.Match"/>); es steht oben als
    /// „Eingelegt“ und ist vorausgewählt. null = kein Drucker, keine gemerkte Rolle oder kein passendes Format.
    /// </summary>
    public FamilyFormat? LoadedFormat => _loaded;

    /// <summary>Der Knopf des Formats der eingelegten Rolle; null = keiner (Tests).</summary>
    internal ToggleButton? LoadedChip => _loadedChip;

    /// <summary>„Überspringen“ (Tests).</summary>
    internal Button SkipButton => _skip;

    /// <summary>„Drucker wählen“ im bisherigen Bereich (Tests).</summary>
    internal Button ChooseButton => _choose;

    /// <summary>„Anderer Drucker“ (Tests).</summary>
    internal Button BackButton => _back;

    /// <summary>„Etikett anlegen“ (Tests).</summary>
    internal Button CreateButton => _create;

    /// <summary>Die Kacheln der Druckerarten (Tests).</summary>
    internal IReadOnlyDictionary<DeviceType, Button> TypeTiles => _typeTiles;

    /// <summary>„Weiß ich nicht – allgemeines Etikett“ (Tests).</summary>
    internal Button UnknownTile { get; private set; } = null!;

    /// <summary>Die Knöpfe der eingerichteten Drucker (Tests).</summary>
    internal IReadOnlyList<Button> PrinterButtons => [.. _myPrinters.Children.OfType<Button>()];

    /// <summary>Die Knöpfe der Formate nach Schlüssel (Tests).</summary>
    internal IReadOnlyDictionary<string, ToggleButton> FormatChips => _formatChips;

    /// <summary>Die Knöpfe der Familien einer Druckerart nach Kennung (Tests).</summary>
    internal IReadOnlyDictionary<string, ToggleButton> FamilyChips => _familyChips;

    /// <summary>Das Feld der Länge (Band, Endlosrolle).</summary>
    internal NumericUpDown LengthBox => _length;

    /// <summary>Die Felder der eigenen Maße.</summary>
    internal (NumericUpDown Width, NumericUpDown Height) SizeBoxes => (_width, _height);

    /// <summary>Die Zusammenfassung über „Etikett anlegen“.</summary>
    internal string SummaryText => _summary.Text ?? "";

    // ================= Stufen =================

    /// <summary>Zeigt eine Stufe; die Formate brauchen eine gewählte Familie.</summary>
    public void Show(ChooserStep step)
    {
        if (step == ChooserStep.Format && Family is null) step = ChooserStep.Printer;
        Step = step;
        if (step == ChooserStep.Printer) RefreshPrinters();
        _printerStep.IsVisible = step == ChooserStep.Printer;
        _formatStep.IsVisible = step == ChooserStep.Format;
        _classic.IsVisible = step == ChooserStep.Classic;
        _intro.Text = step switch
        {
            ChooserStep.Printer => PrinterUxStrings.PrinterUx_Start_Text,
            ChooserStep.Format => PrinterUxStrings.PrinterUx_Start_FormatText,
            _ => _classicIntro,
        };
        _switchHost.Content = step switch
        {
            ChooserStep.Printer => _skip,
            ChooserStep.Classic => _choose,
            _ => null,
        };
    }

    /// <summary>Eine Druckerart: die erste Familie dieser Art; mehrere Familien stehen dann zur Wahl.</summary>
    public void ChooseType(DeviceType type)
    {
        Printer = null;
        ChooseFamily(PrinterFamilies.All.First(f => f.Type == type));
    }

    /// <summary>Ein eingerichteter Drucker: seine Familie, Bindung an ihn.</summary>
    public void ChoosePrinter(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        Printer = printer;
        ChooseFamily(PrinterFamilies.ForPrinter(printer) ?? PrinterFamilies.All[0], keepPrinter: true);
    }

    /// <summary>Eine Familie wählen und ihre Formate zeigen.</summary>
    public void ChooseFamily(PrinterFamily family, bool keepPrinter = false)
    {
        ArgumentNullException.ThrowIfNull(family);
        if (!keepPrinter) Printer = null;
        Family = family;
        BuildFormatStep();
        Show(ChooserStep.Format);
        // Die eingelegte Rolle ist vorausgewählt: der Fokus steht auf ihr, die anderen Formate erreicht man mit Tab
        _loadedChip?.Focus();
    }

    /// <summary>„Weiß ich nicht“: allgemeines Etikett – der bisherige Bereich mit Größe und Auflösung.</summary>
    public void ChooseUnknown()
    {
        Family = null;
        Printer = null;
        Show(ChooserStep.Classic);
    }

    // ================= Stufe 1 =================

    private void BuildPrinterStep()
    {
        _printerStep.Children.Add(_myPrintersHeading);
        _printerStep.Children.Add(_myPrinters);
        _printerStep.Children.Add(PrinterUxUi.Heading(PrinterUxStrings.PrinterUx_Start_AllTypes));
        foreach (var type in PrinterFamilies.Types)
        {
            var families = PrinterFamilies.All.Where(f => f.Type == type).ToList();
            var makers = string.Join(", ", families.Select(f => f.ManufacturerName).Distinct());
            var tile = PrinterUxUi.Tile(type, PrinterFamilies.TypeName(type), makers, PrinterFamilies.TypeSummary(type), families[0].Media);
            tile.Click += (_, _) => ChooseType(type);
            _typeTiles[type] = tile;
            _types.Children.Add(tile);
        }
        UnknownTile = PrinterUxUi.Tile(null, PrinterUxStrings.PrinterUx_Start_Unknown, PrinterUxStrings.PrinterUx_Start_UnknownText, null);
        UnknownTile.Click += (_, _) => ChooseUnknown();
        _types.Children.Add(UnknownTile);
        _printerStep.Children.Add(_types);
        // Nr. 4: die Übersicht aller unterstützten Drucker
        OverviewButton = PrinterUxUi.Link(PrinterUxStrings.PrinterUx_Overview_Open, back: false);
        OverviewButton.Margin = new Thickness(-6, 8, 0, 0);
        OverviewButton.Click += (_, _) => Ui.Run(_state, ShowOverview ?? (() => SupportedPrintersWindow.ShowAsync(_host, _state)), PrinterUxStrings.PrinterUx_Overview_Title);
        _printerStep.Children.Add(OverviewButton);
    }

    /// <summary>Rollt die Startseite so, dass „Neues Etikett“ oben steht (Screenshots).</summary>
    internal void ScrollIntoView()
    {
        if (_host.FindAncestorOfType<ScrollViewer>() is not { Content: Visual content } scroller) return;
        if (_intro.TranslatePoint(new Point(0, 0), content) is { } at) scroller.Offset = new Vector(0, Math.Max(0, at.Y - 64));
    }

    /// <summary>„Alle unterstützten Drucker …“ (Tests).</summary>
    internal Button OverviewButton { get; private set; } = null!;

    /// <summary>Öffnet die Übersicht „Unterstützte Drucker“ (Tests ersetzen das Fenster).</summary>
    internal Func<Task>? ShowOverview { get; set; }

    /// <summary>
    /// Die eingerichteten Drucker neu aufbauen (nach Änderungen der Einstellungen). Steht schon der Formatschritt eines
    /// Druckers da, der sich inzwischen geändert hat (z. B. eben gemerkte eingelegte Etiketten), wird er mit dem aktuellen
    /// Eintrag neu aufgebaut; ist der Drucker weg, geht es zurück zu „Für welchen Drucker?“.
    /// </summary>
    public void RefreshPrinters()
    {
        _myPrinters.Children.Clear();
        foreach (var printer in _state.Settings.Printers)
        {
            if (printer.Kind == PrinterKind.Group || PrinterFamilies.ForPrinter(printer) is not { } family) continue;
            _myPrinters.Children.Add(PrinterButton(printer, family));
        }
        _myPrintersHeading.IsVisible = _myPrinters.Children.Count > 0;
        _myPrinters.IsVisible = _myPrinters.Children.Count > 0;
        if (Step == ChooserStep.Format && Printer is { } shown) RefreshFormatStep(shown);
    }

    /// <summary>Baut den Formatschritt für den aktuellen Eintrag von <paramref name="shown"/> neu, falls er sich geändert hat.</summary>
    private void RefreshFormatStep(PrinterDefinition shown)
    {
        var current = _state.Settings.Printers.FirstOrDefault(p => string.Equals(p.Id, shown.Id, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(current, shown)) return;
        if (current is null || current.Kind == PrinterKind.Group || PrinterFamilies.ForPrinter(current) is not { } family)
        {
            Show(ChooserStep.Printer);
            return;
        }
        // Eine eigene Wahl bleibt, solange die eingelegte Rolle dieselbe ist; eine neue Rolle ist wieder vorgewählt
        var keep = Equals(current.LoadedMedia, shown.LoadedMedia) ? Format?.Key : null;
        Printer = current;
        Family = family;
        BuildFormatStep();
        if (keep is not null) SelectFormatKey(keep);
    }

    /// <summary>Wählt das Format mit dem Schlüssel <paramref name="key"/> aus den gezeigten; false = keins mit diesem Schlüssel.</summary>
    internal bool SelectFormatKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_formats.FirstOrDefault(f => f.Key == key) is not { } format) return false;
        SelectFormat(format);
        return true;
    }

    private Button PrinterButton(PrinterDefinition printer, PrinterFamily family)
    {
        // C16c: Symbol der Druckerart mit dem Abzeichen des Anschlusses (USB, Netzwerk, Datei, Seriell)
        var icon = DeviceIcons.Circle(family.Type, 34, connection: DeviceIcons.ConnectionOf(printer.Kind));
        icon.VerticalAlignment = VerticalAlignment.Center;
        var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = PrinterUxUi.Text(printer.Name, "body", wrap: false);
        name.MaxWidth = 220;
        text.Children.Add(name);
        var detail = PrinterUxUi.Text(family.DisplayName, "caption", wrap: false);
        detail.MaxWidth = 220;
        text.Children.Add(detail);
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, text } },
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 0, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        button.Classes.Add("card");
        button.Classes.Add("tile");
        var tip = string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_PrinterTip, printer.Name);
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Tag = printer;
        button.Click += (_, _) => ChoosePrinter(printer);
        return button;
    }

    // ================= Stufe 2 =================

    private void BuildFormatStep()
    {
        var family = Family!;
        foreach (var reused in new Control[] { _back, _length, _width, _height, _dpi, _create, _more, _summary }) Detach(reused);
        _formatStep.Children.Clear();
        _formatChips.Clear();
        _familyChips.Clear();
        _formatStep.Children.Add(new Border { Child = _back, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 10) });
        _formatStep.Children.Add(PrinterUxUi.FamilyHeader(family, Printer?.Name));

        // Mehrere Familien derselben Art (z. B. Industrie: Zebra, cab, Honeywell …): Hersteller und Sprache wählen
        var siblings = PrinterFamilies.All.Where(f => f.Type == family.Type).ToList();
        if (Printer is null && siblings.Count > 1)
        {
            _formatStep.Children.Add(PrinterUxUi.Heading(PrinterUxStrings.PrinterUx_Start_FamilyChoice));
            var row = new WrapPanel();
            foreach (var sibling in siblings)
            {
                var chip = PrinterUxUi.Chip(sibling.DisplayName, sibling.DisplayName);
                chip.IsChecked = sibling == family;
                ToolTip.SetTip(chip, PrinterUxUi.Join(sibling.LanguageText, sibling.Summary));
                chip.Click += (_, _) => ChooseFamily(sibling);
                _familyChips[sibling.Id] = chip;
                row.Children.Add(chip);
            }
            _formatStep.Children.Add(row);
        }

        _formats = FormatsFor(family, _state.Stocks.Entries);
        // Die eingelegte Rolle des gewählten Druckers (Druckerkarte bzw. Abfrage beim Anlegen); ein Format nur aus ihren
        // Maßen kommt vorne dazu
        _loaded = Printer is { LoadedMedia: { } media } ? LoadedFormats.Match(family, _formats, media) : null;
        if (_loaded is not null && !_formats.Contains(_loaded)) _formats = [_loaded, .. _formats];
        _loadedChip = null;
        AddFormatGroups(family);

        // Maße, Auflösung, Zusammenfassung und „Etikett anlegen“
        var fields = new WrapPanel { Orientation = Orientation.Horizontal };
        fields.Children.Add(Labeled(PrinterUxStrings.PrinterUx_Start_Length, _length, Strings.App_Unit_Mm));
        fields.Children.Add(Labeled(PageStrings.Page_Start_Width, _width, Strings.App_Unit_Mm));
        fields.Children.Add(Labeled(PageStrings.Page_Start_Height, _height, Strings.App_Unit_Mm));
        FillDpi(family);
        fields.Children.Add(Labeled(PageStrings.Page_Start_Resolution, _dpi, null));
        var fixedDpi = FixedDpiText(family);
        if (fixedDpi is not null) fields.Children.Add(Labeled(PageStrings.Page_Start_Resolution, PrinterUxUi.Text(fixedDpi, "body"), null));
        SetVisible(_dpi, fixedDpi is null);
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 14, 0, 0) };
        bottom.Children.Add(fields);
        Grid.SetColumn(_create, 1);
        bottom.Children.Add(_create);
        _formatStep.Children.Add(bottom);
        _summary.Margin = new Thickness(0, 6, 0, 0);
        _formatStep.Children.Add(_summary);

        SelectFormat(_loaded ?? DefaultFormat(family, _formats));
    }

    /// <summary>
    /// Das vorgewählte Format: 12-mm-Band, 62-mm-Endlosband, beim Bürodrucker ein typischer Bogen mit mehreren Etiketten
    /// (A4 3 × 8, sonst der erste mit mehreren), sonst das erste.
    /// </summary>
    internal static FamilyFormat? DefaultFormat(PrinterFamily family, IReadOnlyList<FamilyFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(formats);
        string? key = family.Type switch
        {
            DeviceType.TapeLabeler => "tape-12",
            DeviceType.LabelRoll => "ql-62",
            DeviceType.Office => "plakette.a4.3x8",
            _ => null,
        };
        var several = family.Type == DeviceType.Office ? formats.FirstOrDefault(f => f.Stock is { } s && Math.Max(1, s.Columns) * Math.Max(1, s.Rows) > 1) : null;
        return formats.FirstOrDefault(f => f.Key == key) ?? several ?? formats.FirstOrDefault();
    }

    /// <summary>Die Formate nach Gruppen: Bänder, Endlosband und gestanzte Etiketten, Bögen bzw. Katalog.</summary>
    private void AddFormatGroups(PrinterFamily family)
    {
        // Oben die eingelegte Rolle, darunter alle anderen passenden Formate (ohne sie noch einmal)
        if (_loaded is not null) AddLoaded(_loaded);
        var others = _formats.Where(f => !ReferenceEquals(f, _loaded)).ToList();
        switch (family.Type)
        {
            case DeviceType.TapeLabeler:
                AddChips(PrinterUxStrings.PrinterUx_Start_Tapes, others);
                return;
            case DeviceType.LabelRoll:
                AddChips(PrinterUxStrings.PrinterUx_Start_Continuous, [.. others.Where(f => f.Length != LengthAxis.None)]);
                AddChips(PrinterUxStrings.PrinterUx_Start_DieCut, [.. others.Where(f => f.Length == LengthAxis.None)]);
                return;
        }
        string heading = family.Type == DeviceType.Office ? PrinterUxStrings.PrinterUx_Start_Sheets : PrinterUxStrings.PrinterUx_Start_Formats;
        AddChips(heading, [.. others.Take(MaxFormatChips)]);
        _syncing = true;
        _more.Items.Clear();
        foreach (var format in others.Skip(MaxFormatChips)) _more.Items.Add(new ComboBoxItem { Content = format.Name, Tag = format });
        _more.SelectedItem = null;
        _more.PlaceholderText = string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_MoreCount, _more.Items.Count);
        _syncing = false;
        if (_more.Items.Count > 0)
        {
            _more.Margin = new Thickness(0, 0, 0, 4);
            _formatStep.Children.Add(_more);
        }
    }

    /// <summary>„Eingelegt in …“: das Format der eingelegten Rolle als eigener Knopf mit ihrer Beschreibung daneben.</summary>
    private void AddLoaded(FamilyFormat format)
    {
        var printer = Printer!;
        var heading = PrinterUxUi.Heading(string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_Loaded, printer.Name));
        _formatStep.Children.Add(heading);
        var chip = PrinterUxUi.Chip(ChipContent(format), string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_LoadedName, format.Name));
        ToolTip.SetTip(chip, PrinterUxStrings.PrinterUx_Start_LoadedTip);
        chip.Click += (_, _) => SelectFormat(format);
        _formatChips[format.Key] = chip;
        _loadedChip = chip;
        var media = printer.LoadedMedia!;
        var text = media.Describe();
        if (media.Source == LoadedMediaSource.Printer) text += " (" + DeviceStrings.Device_Media_FromPrinter + ")";
        var detail = PrinterUxUi.Text(text, "caption");
        detail.VerticalAlignment = VerticalAlignment.Center;
        detail.Margin = new Thickness(4, 0, 0, 8);
        _formatStep.Children.Add(new WrapPanel { Children = { chip, detail } });
    }

    private void AddChips(string heading, IReadOnlyList<FamilyFormat> formats)
    {
        if (formats.Count == 0) return;
        _formatStep.Children.Add(PrinterUxUi.Heading(heading));
        var row = new WrapPanel();
        foreach (var format in formats)
        {
            var chip = PrinterUxUi.Chip(ChipContent(format), format.Name);
            chip.Click += (_, _) => SelectFormat(format);
            _formatChips[format.Key] = chip;
            row.Children.Add(chip);
        }
        _formatStep.Children.Add(row);
    }

    /// <summary>Knopfinhalt: kleine Form des Etiketts bzw. Bandes im Verhältnis, daneben der Name.</summary>
    private Control ChipContent(FamilyFormat format)
    {
        Control shape;
        if (Family?.Type == DeviceType.TapeLabeler)
        {
            // Band: gleiche Länge, Höhe nach Bandbreite (24 mm = 26 Punkte)
            shape = new Border { Width = 36, Height = Math.Max(5, format.CrossMm * 26 / 24), CornerRadius = new CornerRadius(1.5), BorderThickness = new Thickness(1) };
            shape.SetResource(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            shape.SetResource(Border.BorderBrushProperty, "TextFillColorTertiaryBrush");
        }
        else
        {
            // Endlosrolle: Streifen nach Rollenbreite (62 mm = 22 Punkte); sonst die Form des Etiketts im Verhältnis
            double w, h;
            if (format.Length == LengthAxis.Height) (w, h) = (Math.Max(4, format.WidthMm * 22 / 62), 22);
            else
            {
                double scale = 22 / Math.Max(format.WidthMm, format.HeightMm);
                (w, h) = (Math.Max(4, format.WidthMm * scale), Math.Max(4, format.HeightMm * scale));
            }
            shape = new Border
            {
                Width = w,
                Height = h,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(format.Media == MediaType.Continuous ? 0 : 2),
            };
            shape.SetResource(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            shape.SetResource(Border.BorderBrushProperty, "TextFillColorTertiaryBrush");
        }
        shape.VerticalAlignment = VerticalAlignment.Center;
        var box = new Border { Width = 38, Height = 26, Child = shape };
        var name = new TextBlock { Text = format.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { box, name } };
    }

    /// <summary>
    /// Die Formate einer Familie in der Reihenfolge der Auswahl (Bänder und Medien wie in ihrer Tabelle, Katalogformate
    /// mit den gängigen Größen zuerst).
    /// </summary>
    internal static IReadOnlyList<FamilyFormat> FormatsFor(PrinterFamily family, IEnumerable<LabelStock> stocks)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(stocks);
        var formats = PrinterFamilies.Formats(family, stocks);
        return family.Type is DeviceType.TapeLabeler or DeviceType.LabelRoll ? formats : Ordered(formats);
    }

    /// <summary>Katalogformate: die gängigen Größen der Startseite zuerst, dann in der Reihenfolge des Katalogs.</summary>
    private static IReadOnlyList<FamilyFormat> Ordered(IReadOnlyList<FamilyFormat> formats)
    {
        int Rank(FamilyFormat f)
        {
            for (int i = 0; i < Pages.StartPage.Templates.Length; i++)
            {
                var t = Pages.StartPage.Templates[i];
                if (Math.Abs(t.Width - f.WidthMm) < 0.05 && Math.Abs(t.Height - f.HeightMm) < 0.05 && f.Stock?.Columns <= 1) return i;
            }
            return int.MaxValue;
        }
        // Gleiche Größe nur einmal (z. B. 4 × 6 Zoll als Rolle und als Versandetikett)
        return [.. formats.Select((f, i) => (f, i)).OrderBy(x => Rank(x.f)).ThenBy(x => x.i).Select(x => x.f)
            .DistinctBy(f => (Math.Round(f.WidthMm, 2), Math.Round(f.HeightMm, 2), f.Media, f.Stock?.Columns, f.Stock?.Rows, f.Stock?.Paper))];
    }


    /// <summary>Wählt ein Format (null = eigene Maße) und füllt die Felder.</summary>
    public void SelectFormat(FamilyFormat? format)
    {
        Format = format;
        _syncing = true;
        try
        {
            foreach (var (key, chip) in _formatChips) chip.IsChecked = format is not null && key == format.Key;
            if (_more.SelectedItem is ComboBoxItem { Tag: FamilyFormat chosen } && chosen != format) _more.SelectedItem = null;
            if (format is not null && _more.Items.OfType<ComboBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, format)) is { } item) _more.SelectedItem = item;
            bool tapeOrRoll = Family?.Type is DeviceType.TapeLabeler or DeviceType.LabelRoll;
            bool hasLength = format is { Length: not LengthAxis.None };
            SetVisible(_length, tapeOrRoll && hasLength);
            SetVisible(_width, !tapeOrRoll);
            SetVisible(_height, !tapeOrRoll);
            if (format is not null)
            {
                if (hasLength)
                {
                    _length.Minimum = (decimal)(format.Length == LengthAxis.Width ? BrotherPtMedia.MinLengthMm : BrotherQlMedia.MinContinuousMm);
                    _length.Maximum = (decimal)(format.Length == LengthAxis.Width ? BrotherPtMedia.MaxLengthMm : Math.Min(BrotherQlMedia.MaxContinuousMm, LabelSetup.MaxHeightMm));
                    _length.Value ??= (decimal)format.LengthMm;
                    _length.Value = Math.Clamp(_length.Value.Value, _length.Minimum, _length.Maximum);
                }
                _width.Value = (decimal)Math.Round(format.WidthMm, 2);
                _height.Value = (decimal)Math.Round(format.HeightMm, 2);
            }
        }
        finally
        {
            _syncing = false;
        }
        UpdateSummary();
    }

    private void FieldsChanged(bool lengthChanged)
    {
        if (_syncing) return;
        // Eigene Breite oder Höhe: ein Katalogformat passt nicht mehr (die Länge eines Bandes bleibt beim Band)
        if (!lengthChanged && Format is { Length: LengthAxis.None } && (Differs(_width, Format.WidthMm) || Differs(_height, Format.HeightMm)))
        {
            _syncing = true;
            foreach (var chip in _formatChips.Values) chip.IsChecked = false;
            _more.SelectedItem = null;
            _syncing = false;
            Format = null;
        }
        UpdateSummary();
    }

    private static bool Differs(NumericUpDown box, double value) => box.Value is not { } v || Math.Abs((double)v - value) > 0.005;

    private void FillDpi(PrinterFamily family)
    {
        _syncing = true;
        _dpi.Items.Clear();
        var choices = family.Resolutions.Where(Units.SupportedDpi.Contains).ToList();
        if (choices.Count == 0) choices = [.. Units.SupportedDpi];
        foreach (var dpi in choices)
            _dpi.Items.Add(new ComboBoxItem { Content = string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_Dpi, dpi), Tag = dpi });
        int preferred = PreferredDpi(family, Printer);
        _dpi.SelectedItem = _dpi.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag! == preferred) ?? _dpi.Items[0];
        _syncing = false;
    }

    /// <summary>
    /// Die vorgewählte Auflösung: die des Druckers, wenn die Familie und das Etikettmodell sie kennen, sonst
    /// <see cref="PrinterFamilies.LabelDpi"/>.
    /// </summary>
    internal static int PreferredDpi(PrinterFamily family, PrinterDefinition? printer)
    {
        ArgumentNullException.ThrowIfNull(family);
        var choices = family.Resolutions.Where(Units.SupportedDpi.Contains).ToList();
        if (choices.Count == 0) choices = [.. Units.SupportedDpi];
        return printer is not null && choices.Contains(printer.Dpi) ? printer.Dpi : PrinterFamilies.LabelDpi(family);
    }

    /// <summary>„Druckt immer mit 180 dpi“ bei P-touch und QL (eine Auflösung, keine Wahl); null = Wahl.</summary>
    private static string? FixedDpiText(PrinterFamily family) =>
        family.Type is DeviceType.TapeLabeler or DeviceType.LabelRoll && family.Resolutions.Count == 1
            ? string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_FixedDpi, family.Resolutions[0])
            : null;

    private int Dpi => _dpi.SelectedItem is ComboBoxItem { Tag: int dpi } ? dpi : Units.SupportedDpi[0];

    /// <summary>Die Größe des neuen Etiketts in mm (Breite, Höhe) aus Format, Länge und eigenen Maßen.</summary>
    internal (double Width, double Height) SizeMm()
    {
        if (Family?.Type is DeviceType.TapeLabeler or DeviceType.LabelRoll && Format is { } format)
        {
            double length = _length.Value is { } l ? (double)l : format.LengthMm;
            return format.Length switch
            {
                LengthAxis.Width => (length, format.HeightMm),
                LengthAxis.Height => (format.WidthMm, length),
                _ => (format.WidthMm, format.HeightMm),
            };
        }
        double width = _width.Value is { } w ? (double)w : Format?.WidthMm ?? 100;
        double height = _height.Value is { } h ? (double)h : Format?.HeightMm ?? 50;
        return (Math.Clamp(width, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm), Math.Clamp(height, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm));
    }

    private void UpdateSummary()
    {
        if (Family is not { } family) return;
        var (width, height) = SizeMm();
        // Bögen heißen „Etikettenbögen und Papier“ (wie der Chip im Designer), sonst die Materialart des Formats
        string media = Format?.Stock?.Paper == PaperKind.Sheet ? PrinterFamilies.MediaName(MediaKind.Paper) : StockPicker.Media(Format?.Media ?? MediaType.Gap);
        // Ein Drucker mit eigener Sprache druckt in ihr, sonst gilt die Sprache der Familie (wie PrinterLanguages.Resolve)
        var language = Printer is { } printer && PrinterLanguages.Fixed(printer) is { } own ? own : family.LabelLanguage;
        _summary.Text = string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_Summary,
            Mm(width), Mm(height), media, PrinterLanguages.DisplayName(language));
    }

    private static string Mm(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    // ================= Anlegen =================

    /// <summary>Die Eigenschaften des neuen Etiketts aus der Auswahl (Bindung, Format, Länge, Auflösung).</summary>
    internal LabelProperties BuildProperties()
    {
        var (width, height) = SizeMm();
        return Properties(_state, Printer, Family, Format, width, height, Dpi);
    }

    /// <summary>
    /// Die Eigenschaften eines neuen Etiketts für <paramref name="printer"/> ohne die Auswahl (einfache Startseite,
    /// <see cref="AppState.NewForPrinterAsync(PrinterDefinition, FamilyFormat?)"/>): im Format <paramref name="format"/>
    /// (null = die gemerkte Größe für neue Etiketten) mit der vorgewählten Auflösung der Auswahl
    /// (<see cref="PreferredDpi"/>), gebunden an den Drucker – dasselbe wie „Etikett anlegen“ der vollständigen Auswahl.
    /// </summary>
    internal static LabelProperties PropertiesFor(AppState state, PrinterDefinition printer, FamilyFormat? format)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(printer);
        var settings = state.Settings;
        var family = PrinterFamilies.ForPrinter(printer);
        int dpi = family is not null ? PreferredDpi(family, printer) : Units.SupportedDpi.Contains(printer.Dpi) ? printer.Dpi : settings.NewLabelDpi;
        double width = Math.Clamp(format?.WidthMm ?? settings.NewLabelWidthMm, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm);
        double height = Math.Clamp(format?.HeightMm ?? settings.NewLabelHeightMm, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm);
        return Properties(state, printer, family, format, width, height, dpi);
    }

    /// <summary>
    /// Die Eigenschaften eines neuen Etiketts für einen Drucker bzw. eine Familie, ein Format (null = eigene Maße), die Größe
    /// in mm (bei Band und Endlosband mit der freien Länge) und die Auflösung – wie „Etikett anlegen“ der Auswahl (auch für
    /// die einfache Startseite).
    /// </summary>
    internal static LabelProperties Properties(AppState state, PrinterDefinition? printer, PrinterFamily? chosenFamily, FamilyFormat? format,
        double width, double height, int dpi)
    {
        ArgumentNullException.ThrowIfNull(state);
        var settings = state.Settings;
        var setup = Options.NewObjectDefaults.Setup(settings, new LabelSetup { WidthMm = width, HeightMm = height, Dpi = dpi });
        var model = new LabelProperties(new LabelDefinition { Setup = setup }, settings, state.Stocks);
        // Gebunden wird nur der gewählte Drucker – nie der zuletzt verwendete, dessen Sprache nicht zur Familie passen muss
        model.SetPrinter(printer, fallbackToRoll: false);
        var family = printer is null ? chosenFamily : null;
        bool ownSize = chosenFamily?.Type is not (DeviceType.TapeLabeler or DeviceType.LabelRoll);
        model.Change(label =>
        {
            PrinterFamilies.Apply(label, family, format, format is { Length: not LengthAxis.None } ? (format.Length == LengthAxis.Width ? width : height) : null, dpi);
            if (ownSize && format is null)
            {
                label.Setup.WidthMm = width;
                label.Setup.HeightMm = height;
            }
        });
        return model;
    }

    /// <summary>Legt das Etikett an (nach Rückfrage bei ungespeicherten Änderungen); false, wenn nichts angelegt wurde.</summary>
    public Task<bool> CreateAsync() => _state.NewForPrinterAsync(BuildProperties());

    // ================= Felder =================

    private static NumericUpDown Number(string name)
    {
        var box = new NumericUpDown { Width = 130, ParsingNumberStyle = NumberStyles.Float, FormatString = "0.##", Increment = 1, Minimum = 1, Maximum = 1000 };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static StackPanel Labeled(string label, Control field, string? unit)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(field);
        if (unit is not null)
        {
            var symbol = PrinterUxUi.Text(unit, "caption");
            symbol.FontSize = 13;
            symbol.VerticalAlignment = VerticalAlignment.Center;
            symbol.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(symbol);
        }
        var caption = PrinterUxUi.Text(label, "caption");
        caption.Margin = new Thickness(0, 0, 0, 4);
        return new StackPanel { Margin = new Thickness(0, 0, 16, 8), Children = { caption, row }, VerticalAlignment = VerticalAlignment.Bottom };
    }

    /// <summary>Löst ein wiederverwendetes Element von seinem bisherigen Platz.</summary>
    private static void Detach(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel: panel.Children.Remove(control); break;
            case Decorator decorator: decorator.Child = null; break;
            case ContentControl content: content.Content = null; break;
        }
    }

    private static void SetVisible(Control field, bool visible)
    {
        // Das Feld steckt in Zeile und Beschriftung (Labeled): die ganze Gruppe ein- bzw. ausblenden
        if (field.Parent?.Parent is Control group) group.IsVisible = visible;
        else field.IsVisible = visible;
    }
}
