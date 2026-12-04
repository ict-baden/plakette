// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Plakette.Core.Catalog;
using Plakette.Core.Devices;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.UI.Catalog;

/// <summary>Eine Seite des Assistenten bzw. ein Reiter der Etiketteigenschaften.</summary>
internal abstract class PropertyPage(LabelProperties model)
{
    private Control? _view;

    /// <summary>Die bearbeiteten Eigenschaften.</summary>
    protected LabelProperties Model { get; } = model;

    /// <summary>Kennung der Seite (Tests, Sprung).</summary>
    public abstract string Key { get; }

    /// <summary>Überschrift in der Seitenliste.</summary>
    public abstract string Title { get; }

    /// <summary>Der Inhalt (einmal aufgebaut).</summary>
    public Control View => _view ??= Build();

    /// <summary>Baut den Inhalt.</summary>
    protected abstract Control Build();

    /// <summary>Werte neu anzeigen (eine andere Seite hat etwas geändert).</summary>
    public virtual void Refresh() { }

    /// <summary>Übernimmt laufende Eingaben; ein Fehler (übersetzt) hält Weiter/OK auf.</summary>
    public virtual string? Commit() => null;

    /// <summary>Ein Stapel mit Abstand für den Inhalt.</summary>
    protected static StackPanel Stack() => new() { Spacing = 2 };

    /// <summary>Alle Längenfelder übernehmen; der erste Fehler.</summary>
    protected static string? CommitAll(IEnumerable<LengthBox> boxes)
    {
        string? first = null;
        foreach (var box in boxes)
            if (!box.Commit()) first ??= box.ErrorText;
        return first;
    }
}

/// <summary>
/// Erweiterungspunkt: weitere Reiter der Etiketteigenschaften (z. B. Druckoptionen und Schneidwerk von B10,
/// Hintergrundbild von B7, Stapeldruck von B19). Jeder Eintrag baut eine Seite für die bearbeiteten Eigenschaften.
/// </summary>
internal static class LabelPropertyPages
{
    /// <summary>
    /// Weitere Reiter in Reihenfolge (nach Drucker, Etikettmaße, Papier, Katalog, Stil, Info). Seit dem Zusammenführen:
    /// Schneidwerk und eigene Befehle (B10), Stapeldruck (B19) – LabelPropertyExtras.cs.
    /// </summary>
    public static List<Func<LabelProperties, PropertyPage>> Extra { get; } =
    [
        model => new CutterPropertyPage(model),
        model => new CustomCodePropertyPage(model),
        model => new BatchPropertyPage(model),
    ];

    /// <summary>Weitere Felder im Reiter „Stil“ (z. B. Hintergrundbild, B7).</summary>
    public static List<Func<LabelProperties, Control>> StyleExtras { get; } = [];
}

// ================= Drucker =================

/// <summary>Drucker, Auflösung und Material (Assistent Schritt 1, Reiter „Drucker“; UI-736, UI-737).</summary>
internal sealed class PrinterPage(LabelProperties model, bool wizard) : PropertyPage(model)
{
    private ComboBox? _printer, _dpi, _media;
    private TextBlock? _hint;

    public override string Key => "printer";
    public override string Title => CatalogStrings.Catalog_Page_Printer;

    protected override Control Build()
    {
        var stack = Stack();
        stack.Children.Add(CatalogUi.Text(wizard ? CatalogStrings.Catalog_Wizard_PrinterText : CatalogStrings.Catalog_Props_PrinterText, "caption"));
        var printers = new List<(string, PrinterDefinition?)> { (CatalogStrings.Catalog_Printer_Program, null) };
        printers.AddRange(Model.Settings.Printers.Select(p => (string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Printer_Entry, p.Name, p.Dpi), (PrinterDefinition?)p)));
        _printer = CatalogUi.Choice(printers, Model.Printer, Choose);
        stack.Children.Add(CatalogUi.Labeled(CatalogStrings.Catalog_Field_Printer, _printer));
        _hint = CatalogUi.Text(Model.Settings.Printers.Count == 0 ? CatalogStrings.Catalog_Printer_None : "", "caption");
        stack.Children.Add(_hint);
        _dpi = CatalogUi.Choice(Units.SupportedDpi.Select(d => (string.Format(CultureInfo.CurrentCulture, DesignerStrings.Designer_Props_Dpi, d), d)), Model.Setup.Dpi,
            dpi => Model.Change(l => l.Setup.Dpi = dpi));
        stack.Children.Add(CatalogUi.Labeled(DesignerStrings.Designer_Props_Resolution, _dpi));
        _media = CatalogUi.Choice(
        [
            (DesignerStrings.Designer_Media_Gap, MediaType.Gap),
            (DesignerStrings.Designer_Media_Continuous, MediaType.Continuous),
            (DesignerStrings.Designer_Media_BlackMark, MediaType.BlackMark),
        ], Model.Setup.Media, media => Model.Change(l => l.Setup.Media = media));
        stack.Children.Add(CatalogUi.Labeled(DesignerStrings.Designer_Props_Media, _media));
        return stack;
    }

    /// <summary>Wählt einen Drucker nach Kennung (Tests); null = Drucker des Programms.</summary>
    public void Choose(string? id) => Choose(id is null ? null : Model.Settings.Printers.First(p => p.Id == id));

    /// <summary>
    /// Bindet an den Drucker; im Assistenten bekommt das neue Etikett dazu das Format seiner eingelegten Rolle
    /// (<see cref="LoadedFormats.For"/>) vorausgewählt – Größe und Material lassen sich in den nächsten Schritten ändern.
    /// </summary>
    private void Choose(PrinterDefinition? printer)
    {
        Model.SetPrinter(printer, fallbackToRoll: wizard);
        if (wizard && printer is not null && LoadedFormats.For(printer, Model.Catalog.Entries) is { } format)
            Model.Change(label => PrinterFamilies.Apply(label, null, format));
    }

    public override void Refresh()
    {
        if (_printer is null) return;
        CatalogUi.Select(_printer, Model.Printer);
        CatalogUi.Select(_dpi!, Model.Setup.Dpi);
        CatalogUi.Select(_media!, Model.Setup.Media);
    }
}

// ================= Seitengröße =================

/// <summary>Wie die Seite entsteht (Assistent Schritt 2; UI-739 … UI-744).</summary>
internal enum PageSizeMode
{
    /// <summary>Etiketten auf einer Rolle: Seitengröße folgt dem Etikett.</summary>
    Roll,
    /// <summary>Bogen: feste Papiergröße.</summary>
    Sheet,
    /// <summary>Aus einer Vorlage des Katalogs.</summary>
    Stock,
    /// <summary>Beleg mit variabler Länge.</summary>
    Receipt,
}

/// <summary>
/// Seitengröße: Rolle, Bogen (Einheit, Papierformat, Breite, Höhe), Vorlage aus dem Katalog mit Angaben und Warnung bei
/// abweichenden Maßen, Beleg (Assistent Schritt 2; im Reiter „Papier“ ohne Katalog und Beleg).
/// </summary>
internal sealed class PageSizePage(LabelProperties model, bool wizard) : PropertyPage(model)
{
    private readonly Dictionary<PageSizeMode, RadioButton> _modes = [];
    private StackPanel? _sheet, _stockPanel;
    private ComboBox? _unit, _format;
    private LengthBox? _width, _height;
    private StockPicker? _picker;
    private (Border Box, TextBlock Text) _stockInfo, _mismatch;
    private PageSizeMode _mode;

    public override string Key => "pageSize";
    public override string Title => wizard ? CatalogStrings.Catalog_Page_PageSize : CatalogStrings.Catalog_Page_Paper;

    /// <summary>Die gewählte Art (Tests).</summary>
    public PageSizeMode Mode => _mode;

    /// <summary>Die Vorlagenauswahl (nur im Assistenten).</summary>
    public StockPicker? Picker => _picker;

    protected override Control Build()
    {
        _mode = Model.IsReceipt ? PageSizeMode.Receipt
            : wizard && Model.Label.StockId is not null ? PageSizeMode.Stock
            : Model.Setup.Paper?.Kind == PaperKind.Sheet ? PageSizeMode.Sheet : PageSizeMode.Roll;
        var stack = Stack();
        void Mode(PageSizeMode mode, string text)
        {
            var radio = new RadioButton { Content = text, GroupName = "pageSize" + GetHashCode(), IsChecked = _mode == mode, Margin = new Thickness(0, 0, 0, 6) };
            AutomationProperties.SetName(radio, text);
            radio.IsCheckedChanged += (_, _) =>
            {
                if (radio.IsChecked == true) SetMode(mode);
            };
            _modes[mode] = radio;
            stack.Children.Add(radio);
        }
        Mode(PageSizeMode.Roll, CatalogStrings.Catalog_PageSize_Roll);
        Mode(PageSizeMode.Sheet, CatalogStrings.Catalog_PageSize_Sheet);
        _sheet = new StackPanel { Margin = new Thickness(28, 0, 0, 8) };
        _unit = CatalogUi.Choice(CatalogUi.UnitChoices(), Model.Unit, SetUnit);
        _sheet.Children.Add(CatalogUi.Labeled(CatalogStrings.Catalog_Field_Unit, _unit));
        var formats = new List<(string, PaperFormat?)> { (CatalogStrings.Catalog_Paper_Custom, null) };
        formats.AddRange(PaperFormats.All.Select(f => (f.Name, (PaperFormat?)f)));
        _format = CatalogUi.Choice(formats, PaperFormats.Find(Model.Setup.Paper?.FormatName), Model.SetPaperFormat);
        _sheet.Children.Add(CatalogUi.Labeled(CatalogStrings.Catalog_Field_PaperFormat, _format));
        _width = new LengthBox(CatalogStrings.Catalog_Field_PaperWidth, LabelSetup.MinWidthMm, 2000, () => Model.Setup.Paper?.WidthMm ?? 210,
            v => Model.Change(l => { var p = l.Setup.Paper ??= new PaperSettings(); p.WidthMm = v; p.FormatName = PaperFormats.Match(v, p.HeightMm ?? 0)?.Name; }), Model.Unit, Model.Dpi);
        _height = new LengthBox(CatalogStrings.Catalog_Field_PaperHeight, LabelSetup.MinHeightMm, 2000, () => Model.Setup.Paper?.HeightMm ?? 297,
            v => Model.Change(l => { var p = l.Setup.Paper ??= new PaperSettings(); p.HeightMm = v; p.FormatName = PaperFormats.Match(p.WidthMm ?? 0, v)?.Name; }), Model.Unit, Model.Dpi);
        _sheet.Children.Add(CatalogUi.Pair(_width, _height));
        stack.Children.Add(_sheet);
        _stockInfo = CatalogUi.Notice(warning: false);
        _mismatch = CatalogUi.Notice(warning: true);
        if (wizard)
        {
            Mode(PageSizeMode.Stock, CatalogStrings.Catalog_PageSize_Stock);
            _stockPanel = new StackPanel { Margin = new Thickness(28, 0, 0, 8) };
            _picker = new StockPicker(Model.Catalog, Model.Label.StockId) { Height = 300 };
            _picker.SelectionChanged += stock =>
            {
                if (stock is not null && _mode == PageSizeMode.Stock) Model.ApplyStock(stock);
            };
            _stockPanel.Children.Add(_picker);
            stack.Children.Add(_stockPanel);
            Mode(PageSizeMode.Receipt, CatalogStrings.Catalog_PageSize_Receipt);
        }
        stack.Children.Add(_stockInfo.Box);
        stack.Children.Add(_mismatch.Box);
        Refresh();
        return stack;
    }

    /// <summary>Wählt die Art der Seite (Tests und Auswahlknöpfe).</summary>
    public void SetMode(PageSizeMode mode)
    {
        _mode = mode;
        switch (mode)
        {
            case PageSizeMode.Roll: Model.SetPaperKind(PaperKind.Roll); break;
            case PageSizeMode.Sheet: Model.SetPaperKind(PaperKind.Sheet); break;
            case PageSizeMode.Receipt: Model.SetReceipt(true); break;
            case PageSizeMode.Stock:
                if (Model.IsReceipt) Model.SetReceipt(false);
                if (_picker?.Selected is { } stock) Model.ApplyStock(stock);
                break;
        }
        Refresh();
    }

    private void SetUnit(DisplayUnit unit) => Model.Change(l => l.Setup.DisplayUnit = unit == DisplayUnits.FromSetting(Model.Settings.Unit) ? null : unit);

    public override void Refresh()
    {
        if (_sheet is null) return;
        foreach (var (mode, radio) in _modes) radio.IsChecked = mode == _mode;
        _sheet.IsVisible = _mode == PageSizeMode.Sheet;
        if (_stockPanel is not null) _stockPanel.IsVisible = _mode == PageSizeMode.Stock;
        CatalogUi.Select(_unit!, Model.Unit);
        CatalogUi.Select(_format!, PaperFormats.Find(Model.Setup.Paper?.FormatName));
        _width!.SetUnit(Model.Unit, Model.Dpi);
        _height!.SetUnit(Model.Unit, Model.Dpi);
        var stock = Model.Stock;
        _stockInfo.Show(stock is null ? Model.Label.StockName is { } name ? string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Missing, name) : null
            : string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Current, stock.DisplayName));
        _mismatch.Show(Model.StockMismatch ? CatalogStrings.Catalog_Stock_Mismatch : null);
    }

    public override string? Commit() => _mode == PageSizeMode.Sheet ? CommitAll([_width!, _height!]) : null;
}

// ================= Seitenlayout =================

/// <summary>Ausrichtung, um 180° gedreht und Vorschau Bildschirm/Drucker (Assistent Schritt 3; UI-745 … UI-748, UI-805 … UI-807).</summary>
internal sealed class OrientationPage(LabelProperties model) : PropertyPage(model)
{
    private RadioButton? _portrait, _landscape;
    private CheckBox? _rotated;
    private readonly OrientationPreview _screen = new(), _printer = new();
    private (Border Box, TextBlock Text) _hint;

    public override string Key => "layout";
    public override string Title => CatalogStrings.Catalog_Page_Layout;

    /// <summary>Die Vorschau „wie aus dem Drucker“ (Tests).</summary>
    public OrientationPreview PrinterPreview => _printer;

    protected override Control Build()
    {
        var stack = Stack();
        stack.Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Field_Orientation, "caption"));
        _portrait = new RadioButton { Content = CatalogStrings.Catalog_Orientation_Portrait, GroupName = "orientation" + GetHashCode() };
        _landscape = new RadioButton { Content = CatalogStrings.Catalog_Orientation_Landscape, GroupName = "orientation" + GetHashCode() };
        _portrait.IsCheckedChanged += (_, _) => { if (_portrait.IsChecked == true) SetOrientation(PaperOrientation.Portrait); };
        _landscape.IsCheckedChanged += (_, _) => { if (_landscape.IsChecked == true) SetOrientation(PaperOrientation.Landscape); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 4, 0, 8) };
        row.Children.Add(_portrait);
        row.Children.Add(_landscape);
        stack.Children.Add(row);
        _rotated = new CheckBox { Content = CatalogStrings.Catalog_Field_Rotated, Margin = new Thickness(0, 0, 0, 8) };
        _rotated.IsCheckedChanged += (_, _) =>
        {
            bool on = _rotated.IsChecked == true;
            if (on != Model.Setup.Rotate180) Model.Change(l => l.Setup.Rotate180 = on);
        };
        stack.Children.Add(_rotated);
        _hint = CatalogUi.Notice(warning: false);
        stack.Children.Add(_hint.Box);
        var previews = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*"), Margin = new Thickness(0, 8, 0, 0) };
        previews.Children.Add(Preview(CatalogStrings.Catalog_Preview_Screen, _screen));
        var printer = Preview(CatalogStrings.Catalog_Preview_Printer, _printer);
        Grid.SetColumn(printer, 2);
        previews.Children.Add(printer);
        stack.Children.Add(previews);
        Refresh();
        return stack;
    }

    private static Control Preview(string title, OrientationPreview preview)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(CatalogUi.Text(title, "caption"));
        var border = new Border { Child = preview, Padding = new Thickness(8), Height = 150 };
        border.Classes.Add("card");
        panel.Children.Add(border);
        return panel;
    }

    /// <summary>Setzt die Ausrichtung (Tests und Auswahlknöpfe).</summary>
    public void SetOrientation(PaperOrientation orientation)
    {
        if ((Model.Setup.Paper?.Orientation ?? PaperOrientation.Portrait) == orientation) return;
        Model.Change(l => (l.Setup.Paper ??= new PaperSettings()).Orientation = orientation);
    }

    public override void Refresh()
    {
        if (_portrait is null) return;
        bool landscape = Model.Setup.Paper?.Orientation == PaperOrientation.Landscape;
        _portrait.IsChecked = !landscape;
        _landscape!.IsChecked = landscape;
        _rotated!.IsChecked = Model.Setup.Rotate180;
        _screen.Show(Model.Setup, printerLayout: false);
        _printer.Show(Model.Setup, printerLayout: true);
        // UI-748: Druckereinstellungen des Druckers statt des Etiketts – die Drehung legt dann der Drucker fest
        _hint.Show(Model.Setup.Printer?.IgnoreStoredSettings == true ? CatalogStrings.Catalog_Layout_PrinterDefines : null);
    }
}

// ================= Etikettmaße =================

/// <summary>
/// Maße: Einheit, Breite, Höhe (bzw. beim Beleg Breite und unterer Abstand), Ränder (rechts/unten beim Blatt berechnet,
/// bei der Rolle gesperrt), Eckenradien, Etiketten nebeneinander/untereinander mit Abständen und Reihenfolge (Assistent
/// Schritt 4, Reiter „Etikettmaße“; UI-749 … UI-761, UI-785 … UI-790, OB-037 … OB-044, OB-155).
/// </summary>
internal sealed class DimensionsPage(LabelProperties model) : PropertyPage(model)
{
    private readonly List<LengthBox> _lengths = [];
    private ComboBox? _unit, _order;
    private LengthBox? _width, _height, _right, _bottom, _bottomGap, _radiusX, _radiusY;
    private CountBox? _columns, _rows;
    private StackPanel? _normal, _receipt;
    private TextBlock? _description;

    public override string Key => "dimensions";
    public override string Title => CatalogStrings.Catalog_Page_Dimensions;

    /// <summary>Ein Längenfeld nach Beschriftung (Tests).</summary>
    public LengthBox Length(string label) => _lengths.First(b => AutomationProperties.GetName(b.Box) == label);

    /// <summary>Die Felder der Anzahl (Tests).</summary>
    public (CountBox Columns, CountBox Rows) Counts => (_columns!, _rows!);

    /// <summary>Die Beschreibung des Layouts je Richtung (Tests).</summary>
    public string LayoutText => _description?.Text ?? "";

    private LengthBox Box(string label, double min, double max, Func<double> get, Action<double> set)
    {
        var box = new LengthBox(label, min, max, get, set, Model.Unit, Model.Dpi);
        _lengths.Add(box);
        return box;
    }

    private PageLayoutSettings Layout(LabelDefinition label) => label.Setup.Layout ??= new PageLayoutSettings();

    protected override Control Build()
    {
        var stack = Stack();
        _unit = CatalogUi.Choice(CatalogUi.UnitChoices(), Model.Unit,
            unit => Model.Change(l => l.Setup.DisplayUnit = unit == DisplayUnits.FromSetting(Model.Settings.Unit) ? null : unit));
        stack.Children.Add(CatalogUi.Labeled(CatalogStrings.Catalog_Field_Unit, _unit));

        _width = Box(CatalogStrings.Catalog_Field_Width, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm, () => Model.Setup.WidthMm, v => Model.Change(l => l.Setup.WidthMm = v));
        _height = Box(CatalogStrings.Catalog_Field_Height, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm, () => Model.Setup.HeightMm, v => Model.Change(l => l.Setup.HeightMm = v));
        stack.Children.Add(CatalogUi.Pair(_width, _height));
        _receipt = new StackPanel();
        _bottomGap = Box(CatalogStrings.Catalog_Field_BottomOffset, 0, 100, () => Model.Setup.VariableLength?.BottomGapMm ?? 2,
            v => Model.Change(l => (l.Setup.VariableLength ??= new VariableLengthSettings()).BottomGapMm = v));
        _receipt.Children.Add(_bottomGap);
        _receipt.Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Receipt_Hint, "caption"));
        stack.Children.Add(_receipt);

        _normal = new StackPanel();
        _normal.Children.Add(CatalogUi.Section(CatalogStrings.Catalog_Section_Margins));
        var left = Box(CatalogStrings.Catalog_Field_MarginLeft, 0, LabelSetup.MaxWidthMm, () => Model.Setup.Layout?.MarginLeftMm ?? 0, v => Model.Change(l => Layout(l).MarginLeftMm = v));
        var top = Box(CatalogStrings.Catalog_Field_MarginTop, 0, LabelSetup.MaxHeightMm, () => Model.Setup.Layout?.MarginTopMm ?? 0, v => Model.Change(l => Layout(l).MarginTopMm = v));
        _right = Box(CatalogStrings.Catalog_Field_MarginRight, -10000, 10000, () => StockLayout.ComputedMargins(Model.Setup).Right, _ => { });
        _bottom = Box(CatalogStrings.Catalog_Field_MarginBottom, -10000, 10000, () => StockLayout.ComputedMargins(Model.Setup).Bottom, _ => { });
        _right.ReadOnly = _bottom.ReadOnly = true;
        _normal.Children.Add(CatalogUi.Pair(left, top));
        _normal.Children.Add(CatalogUi.Pair(_right, _bottom));
        _normal.Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Margins_Hint, "caption"));

        _normal.Children.Add(CatalogUi.Section(CatalogStrings.Catalog_Section_Radius));
        _radiusX = Box(CatalogStrings.Catalog_Field_RadiusX, 0, LabelSetup.MaxWidthMm / 2, () => Model.Setup.Layout?.CornerRadiusXMm ?? 0,
            v => Model.Change(l => Layout(l).CornerRadiusXMm = Math.Min(v, l.Setup.WidthMm / 2)));
        _radiusY = Box(CatalogStrings.Catalog_Field_RadiusY, 0, LabelSetup.MaxHeightMm / 2, () => Model.Setup.Layout?.CornerRadiusYMm ?? 0,
            v => Model.Change(l => Layout(l).CornerRadiusYMm = Math.Min(v, l.Setup.HeightMm / 2)));
        _normal.Children.Add(CatalogUi.Pair(_radiusX, _radiusY));

        _normal.Children.Add(CatalogUi.Section(CatalogStrings.Catalog_Section_Across));
        _columns = new CountBox(CatalogStrings.Catalog_Field_Columns, 1, StockCatalogFile.MaxAcross, () => Model.Setup.Layout?.Columns ?? 1, v => Model.Change(l => Layout(l).Columns = v));
        _rows = new CountBox(CatalogStrings.Catalog_Field_Rows, 1, StockCatalogFile.MaxAcross, () => Model.Setup.Layout?.Rows ?? 1, v => Model.Change(l => Layout(l).Rows = v));
        _normal.Children.Add(CatalogUi.Pair(_columns, _rows));
        var gapX = Box(CatalogStrings.Catalog_Field_GapX, 0, LabelSetup.MaxWidthMm, () => Model.Setup.Layout?.HorizontalGapMm ?? 0, v => Model.Change(l => Layout(l).HorizontalGapMm = v));
        var gapY = Box(CatalogStrings.Catalog_Field_GapY, 0, LabelSetup.MaxHeightMm, () => Model.Setup.Layout?.VerticalGapMm ?? 0, v => Model.Change(l => Layout(l).VerticalGapMm = v));
        _normal.Children.Add(CatalogUi.Pair(gapX, gapY));
        _order = CatalogUi.Choice(Orders(), (Model.Setup.Layout?.Order ?? LayoutOrder.Horizontal, Model.Setup.Layout?.StartCorner ?? LayoutCorner.TopLeft),
            v => Model.Change(l => { Layout(l).Order = v.Item1; Layout(l).StartCorner = v.Item2; }));
        _normal.Children.Add(CatalogUi.Labeled(CatalogStrings.Catalog_Field_Order, _order));
        _description = CatalogUi.Text("", "caption");
        _normal.Children.Add(_description);
        stack.Children.Add(_normal);
        Refresh();
        return stack;
    }

    /// <summary>Die 8 Reihenfolgen (waagerecht/senkrecht × Startecke, UI-760).</summary>
    internal static IEnumerable<(string, (LayoutOrder, LayoutCorner))> Orders()
    {
        foreach (var order in new[] { LayoutOrder.Horizontal, LayoutOrder.Vertical })
            foreach (var corner in new[] { LayoutCorner.TopLeft, LayoutCorner.TopRight, LayoutCorner.BottomLeft, LayoutCorner.BottomRight })
                yield return (string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Order_Entry,
                    order == LayoutOrder.Horizontal ? CatalogStrings.Catalog_Order_Horizontal : CatalogStrings.Catalog_Order_Vertical,
                    corner switch
                    {
                        LayoutCorner.TopRight => CatalogStrings.Catalog_Corner_TopRight,
                        LayoutCorner.BottomLeft => CatalogStrings.Catalog_Corner_BottomLeft,
                        LayoutCorner.BottomRight => CatalogStrings.Catalog_Corner_BottomRight,
                        _ => CatalogStrings.Catalog_Corner_TopLeft,
                    }), (order, corner));
    }

    public override void Refresh()
    {
        if (_unit is null) return;
        CatalogUi.Select(_unit, Model.Unit);
        foreach (var box in _lengths) box.SetUnit(Model.Unit, Model.Dpi);
        bool receipt = Model.IsReceipt;
        _receipt!.IsVisible = receipt;
        _normal!.IsVisible = !receipt;
        _columns!.Refresh();
        _rows!.Refresh();
        CatalogUi.Select(_order!, (Model.Setup.Layout?.Order ?? LayoutOrder.Horizontal, Model.Setup.Layout?.StartCorner ?? LayoutCorner.TopLeft));
        var (h, v) = StockLayout.Describe(Model.Setup);
        _description!.Text = Axis(CatalogStrings.Catalog_Layout_Horizontal, h) + Environment.NewLine + Axis(CatalogStrings.Catalog_Layout_Vertical, v);
    }

    private string Axis(string name, AxisLayout axis)
    {
        var culture = CultureInfo.CurrentCulture;
        string F(double mm) => DisplayUnits.Format(mm, Model.Unit, Model.Dpi, culture);
        return string.Format(culture, CatalogStrings.Catalog_Layout_Axis, name, F(axis.FirstMarginMm), axis.Count, F(axis.LabelMm), Math.Max(0, axis.Count - 1),
            F(axis.GapMm), F(axis.LastMarginMm), F(axis.TotalMm), DisplayUnits.Symbol(Model.Unit));
    }

    public override string? Commit() => CommitAll(_lengths.Where(b => !b.ReadOnly && b.IsEffectivelyVisible));
}

// ================= Katalog =================

/// <summary>
/// Reiter „Katalog“ (UI-808 … UI-815): Vorlage wählen und übernehmen, auf die Maße der Vorlage zurücksetzen, lösen, als
/// eigene Vorlage speichern bzw. eine eigene aus den Maßen aktualisieren (OB-154), Katalog verwalten (UI-926).
/// </summary>
internal sealed class StockPage(LabelProperties model, Func<Task<StockCatalog?>>? manage) : PropertyPage(model)
{
    private StockPicker? _picker;
    private (Border Box, TextBlock Text) _current, _mismatch, _message;
    private Button? _apply, _revert, _clear, _saveAs, _update;

    public override string Key => "stock";
    public override string Title => CatalogStrings.Catalog_Page_Stock;

    /// <summary>Die Auswahl (Tests).</summary>
    public StockPicker Picker => _picker!;

    protected override Control Build()
    {
        var stack = Stack();
        _current = CatalogUi.Notice(warning: false);
        _mismatch = CatalogUi.Notice(warning: true);
        _message = CatalogUi.Notice(warning: false);
        stack.Children.Add(_current.Box);
        stack.Children.Add(_mismatch.Box);
        _picker = new StockPicker(Model.Catalog, Model.Label.StockId) { Height = 320 };
        _picker.SelectionChanged += _ => Refresh();
        _picker.Chosen += Model.ApplyStock;
        stack.Children.Add(_picker);
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        _apply = Add(CatalogStrings.Catalog_Stock_Apply, () => { if (_picker.Selected is { } s) Model.ApplyStock(s); });
        _revert = Add(CatalogStrings.Catalog_Stock_Revert, () => { if (Model.Stock is { } s) Model.ApplyStock(s); });
        _clear = Add(CatalogStrings.Catalog_Stock_Clear, Model.ClearStock);
        _saveAs = Add(CatalogStrings.Catalog_Stock_SaveAs, () => SaveAs());
        _update = Add(CatalogStrings.Catalog_Stock_Update, () => UpdateOwn());
        if (manage is not null) Add(CatalogStrings.Catalog_Stock_Manage, () => _ = ManageAsync());
        Button Add(string text, Action action)
        {
            var button = CatalogUi.Button(text);
            button.Margin = new Thickness(0, 0, 8, 8);
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
            return button;
        }
        stack.Children.Add(buttons);
        stack.Children.Add(_message.Box);
        Refresh();
        return stack;
    }

    private async Task ManageAsync()
    {
        if (manage is null || await manage() is not { } catalog) return;
        _picker!.SetCatalog(catalog, Model.Label.StockId);
        Refresh();
    }

    /// <summary>Speichert die Maße des Etiketts als eigene Vorlage und bindet das Etikett daran (OB-154).</summary>
    internal LabelStock? SaveAs(string? name = null)
    {
        var stock = StockLayout.FromLabel(Model.Label, name: name ?? "", family: Model.Stock?.Family ?? "");
        stock.Author = Environment.UserName;
        try
        {
            var saved = Model.Catalog.Save(stock);
            Model.ApplyStock(saved);
            _picker!.SetCatalog(Model.Catalog, saved.Id);
            _message.Show(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Saved, saved.DisplayName));
            return saved;
        }
        catch (StockCatalogException ex)
        {
            _message.Show(ex.Message);
            return null;
        }
    }

    /// <summary>Aktualisiert die gewählte eigene Vorlage mit den Maßen des Etiketts (OB-154).</summary>
    internal bool UpdateOwn()
    {
        if (Model.Stock is not { Source: StockSource.User } own) return false;
        var copy = own.Clone();
        StockLayout.Update(copy, Model.Label);
        try
        {
            var saved = Model.Catalog.Save(copy);
            Model.ApplyStock(saved);
            _message.Show(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Saved, saved.DisplayName));
            return true;
        }
        catch (StockCatalogException ex)
        {
            _message.Show(ex.Message);
            return false;
        }
    }

    public override void Refresh()
    {
        if (_picker is null) return;
        var stock = Model.Stock;
        _current.Show(stock is not null ? string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Current, stock.DisplayName)
            : Model.Label.StockName is { } name ? string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Missing, name)
            : CatalogStrings.Catalog_Stock_NoneChosen);
        _mismatch.Show(Model.StockMismatch ? CatalogStrings.Catalog_Stock_Mismatch : null);
        _apply!.IsEnabled = _picker.Selected is not null;
        _revert!.IsEnabled = Model.StockMismatch;
        _clear!.IsEnabled = Model.Label.StockId is not null;
        _saveAs!.IsEnabled = Model.Catalog.CanEdit;
        _update!.IsEnabled = stock is { Source: StockSource.User } && Model.StockMismatch;
    }
}

// ================= Stil =================

/// <summary>Reiter „Stil“: Hintergrundfarbe des Etiketts (UI-816, OB-158), dazu Felder anderer Bausteine.</summary>
internal sealed class StylePage(LabelProperties model) : PropertyPage(model)
{
    private TextBox? _color;
    private TextBlock? _error;

    /// <summary>Feste Farben zur schnellen Wahl (Materialfarben).</summary>
    internal static readonly string[] Swatches = ["#FFFFFF", "#FFF8DC", "#FFFF99", "#CCE5FF", "#D5F5D5", "#FFD6D6", "#E6E6E6"];

    public override string Key => "style";
    public override string Title => CatalogStrings.Catalog_Page_Style;

    /// <summary>Das Farbfeld (Tests).</summary>
    public TextBox ColorBox => _color!;

    protected override Control Build()
    {
        var stack = Stack();
        stack.Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Style_Text, "caption"));
        _color = new TextBox { PlaceholderText = CatalogStrings.Catalog_Style_None, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
        _error = Designer.FieldLayout.ErrorLine();
        _color.LostFocus += (_, _) => Commit();
        stack.Children.Add(CatalogUi.Labeled(CatalogStrings.Catalog_Field_Background, _color));
        stack.Children.Add(_error);
        var swatches = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var swatch in Swatches)
        {
            var button = new Button { Width = 28, Height = 28, Margin = new Thickness(0, 0, 6, 6), Background = Avalonia.Media.Brush.Parse(swatch) };
            AutomationProperties.SetName(button, swatch);
            ToolTip.SetTip(button, swatch);
            button.Click += (_, _) => SetColor(swatch == "#FFFFFF" ? null : swatch);
            swatches.Children.Add(button);
        }
        stack.Children.Add(swatches);
        foreach (var extra in LabelPropertyPages.StyleExtras) stack.Children.Add(extra(Model));
        Refresh();
        return stack;
    }

    /// <summary>Setzt die Hintergrundfarbe (null = weiß).</summary>
    public void SetColor(string? color) => Model.Change(l =>
    {
        if (color is null)
        {
            if (l.Setup.Background is { } background) background.Color = null;
            return;
        }
        (l.Setup.Background ??= new LabelBackground()).Color = color.ToUpperInvariant();
    });

    public override string? Commit()
    {
        var text = _color?.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            if (Model.Setup.Background?.Color is not null) SetColor(null);
            _error!.IsVisible = false;
            return null;
        }
        if (!LabelColor.TryParse(text, out _))
        {
            _error!.Text = CatalogStrings.Catalog_Style_Invalid;
            _error.IsVisible = true;
            return _error.Text;
        }
        _error!.IsVisible = false;
        if (!string.Equals(Model.Setup.Background?.Color, text, StringComparison.OrdinalIgnoreCase)) SetColor(text);
        return null;
    }

    public override void Refresh()
    {
        if (_color is null) return;
        var color = Model.Setup.Background?.Color ?? "";
        if (!string.Equals(_color.Text ?? "", color, StringComparison.OrdinalIgnoreCase)) _color.Text = color;
    }
}

// ================= Info =================

/// <summary>Reiter „Info“: Name, Beschreibung (UI-835, OB-077), Autor und Kommentare.</summary>
internal sealed class InfoPage(LabelProperties model) : PropertyPage(model)
{
    private readonly List<(TextBox Box, Func<string> Get)> _fields = [];

    public override string Key => "info";
    public override string Title => CatalogStrings.Catalog_Page_Info;

    /// <summary>Ein Feld nach Beschriftung (Tests).</summary>
    public TextBox Field(string label) => _fields.First(f => AutomationProperties.GetName(f.Box) == label).Box;

    protected override Control Build()
    {
        var stack = Stack();
        Add(stack, CatalogStrings.Catalog_Field_Name, () => Model.Label.Name, (l, v) => l.Name = v, false);
        Add(stack, CatalogStrings.Catalog_Field_Description, () => Model.Label.Description, (l, v) => l.Description = v, true);
        Add(stack, CatalogStrings.Catalog_Field_Author, () => Model.Label.Author, (l, v) => l.Author = v, false);
        Add(stack, CatalogStrings.Catalog_Field_Comments, () => Model.Label.Comments, (l, v) => l.Comments = v, true);
        return stack;
    }

    private void Add(StackPanel stack, string label, Func<string> get, Action<LabelDefinition, string> set, bool multiline)
    {
        var box = new TextBox { Text = get(), AcceptsReturn = multiline, TextWrapping = multiline ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap, MinHeight = multiline ? 70 : 0 };
        // Jede Änderung des Texts sofort (auch ohne Fokus, z. B. eingefügt)
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            var text = box.Text ?? "";
            if (!string.Equals(text, get(), StringComparison.Ordinal)) Model.Change(l => set(l, text));
        };
        stack.Children.Add(CatalogUi.Labeled(label, box));
        _fields.Add((box, get));
    }

    public override void Refresh()
    {
        foreach (var (box, get) in _fields)
            if (!string.Equals(box.Text ?? "", get(), StringComparison.Ordinal)) box.Text = get();
    }
}

// ================= Zusammenfassung =================

/// <summary>Zusammenfassung des Assistenten (UI-762): Drucker, Etikettmaße, Papier, Vorlage, Einheit.</summary>
internal sealed class SummaryPage(LabelProperties model) : PropertyPage(model)
{
    private TextBlock? _text;

    public override string Key => "summary";
    public override string Title => CatalogStrings.Catalog_Page_Summary;

    /// <summary>Der Text (Tests).</summary>
    public string Text => _text?.Text ?? "";

    protected override Control Build()
    {
        var stack = Stack();
        stack.Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Summary_Text, "caption"));
        _text = CatalogUi.Text("", "body");
        _text.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(_text);
        Refresh();
        return stack;
    }

    public override void Refresh()
    {
        if (_text is null) return;
        _text.Text = Describe(Model);
    }

    /// <summary>Die Zusammenfassung als Text.</summary>
    internal static string Describe(LabelProperties model)
    {
        var culture = CultureInfo.CurrentCulture;
        var setup = model.Setup;
        var unit = model.Unit;
        var lines = new List<string>
        {
            string.Format(culture, CatalogStrings.Catalog_Summary_Printer, model.Printer?.Name ?? CatalogStrings.Catalog_Printer_Program, setup.Dpi),
            string.Format(culture, CatalogStrings.Catalog_Summary_Label, CatalogUi.Size(setup.WidthMm, setup.HeightMm, unit, model.Dpi), StockPicker.Media(setup.Media)),
        };
        var layout = setup.Layout ?? new PageLayoutSettings();
        if (layout.Columns > 1 || layout.Rows > 1) lines.Add(string.Format(culture, CatalogStrings.Catalog_Summary_Across, layout.Columns, layout.Rows));
        var (h, v) = StockLayout.Describe(setup);
        if (StockLayout.PaperSize(setup) is { } paper)
            lines.Add(string.Format(culture, CatalogStrings.Catalog_Summary_Sheet, setup.Paper?.FormatName ?? CatalogStrings.Catalog_Paper_Custom, CatalogUi.Size(paper.Width, paper.Height, unit, model.Dpi)));
        else if (model.IsReceipt) lines.Add(CatalogStrings.Catalog_Summary_Receipt);
        else lines.Add(string.Format(culture, CatalogStrings.Catalog_Summary_Roll, CatalogUi.Size(h.TotalMm, v.TotalMm, unit, model.Dpi)));
        if (setup.Paper?.Orientation == PaperOrientation.Landscape) lines.Add(CatalogStrings.Catalog_Orientation_Landscape);
        if (setup.Rotate180) lines.Add(CatalogStrings.Catalog_Field_Rotated);
        if (model.Label.StockName is { } stock) lines.Add(string.Format(culture, CatalogStrings.Catalog_Summary_Stock, stock));
        lines.Add(string.Format(culture, CatalogStrings.Catalog_Summary_Unit, DisplayUnits.DisplayName(unit)));
        return string.Join(Environment.NewLine, lines);
    }
}
