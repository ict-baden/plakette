// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Catalog;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Databases;

namespace Plakette.UI.Catalog;

/// <summary>Bausteine der Fenster von B11 (Assistent, Etiketteigenschaften, Katalog, Prüfung).</summary>
internal static class CatalogUi
{
    /// <summary>Ein Dialogfenster im Stil der Anwendung; Esc ruft <paramref name="onEscape"/> (Standard: schließen).</summary>
    public static Window NewWindow(string title, double width, double height, Action? onEscape = null)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            MinWidth = Math.Min(width, 480),
            MinHeight = Math.Min(height, 360),
            CanMinimize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        window.SetResource(TemplatedControl.BackgroundProperty, "ApplicationBackgroundBrush");
        window.SetResource(TemplatedControl.FontFamilyProperty, "UiFont");
        window.SetResource(TemplatedControl.ForegroundProperty, "TextFillColorPrimaryBrush");
        window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            if (onEscape is not null) onEscape();
            else window.Close();
        };
        // Kleiner Bildschirm, hohe Skalierung: auf den Arbeitsbereich verkleinern, damit die Knöpfe unten erreichbar bleiben
        window.Opened += (_, _) => Options.WindowOptions.FitToScreen(window);
        return window;
    }

    /// <summary>Zeigt das Fenster modal über <paramref name="owner"/> und wartet.</summary>
    public static Task ShowAsync(Window window, Visual owner) => DatabaseUi.ShowAsync(window, owner);

    /// <summary>Knopf mit optionalem Symbol.</summary>
    public static Button Button(string text, string? glyph = null, bool accent = false, string? tip = null) => DatabaseUi.Button(text, glyph, accent, tip);

    /// <summary>Text in einer Klasse des Themas.</summary>
    public static TextBlock Text(string text, string cssClass = "body", bool wrap = true) => DatabaseUi.Text(text, cssClass, wrap);

    /// <summary>Beschriftung über einem Feld.</summary>
    public static StackPanel Labeled(string label, Control control, string? hint = null) => DatabaseUi.Labeled(label, control, hint);

    /// <summary>Zwei Felder nebeneinander.</summary>
    public static Grid Pair(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>Eine Überschrift eines Abschnitts.</summary>
    public static TextBlock Section(string text)
    {
        var block = Text(text, "bodyStrong");
        block.Margin = new Thickness(0, 8, 0, 8);
        return block;
    }

    /// <summary>Hinweis mit Symbol (Warnung gelb, Info blau); leer = unsichtbar.</summary>
    public static (Border Box, TextBlock Text) Notice(bool warning)
    {
        var icon = new TextBlock { Text = warning ? "\ue7ba" : "\ue946", Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.Classes.Add("icon");
        icon.SetResource(TextBlock.ForegroundProperty, warning ? "SystemFillColorCautionBrush" : "AccentTextFillColorPrimaryBrush");
        var text = Text("", "caption");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var box = new Border { Child = grid, Padding = new Thickness(10, 8), Margin = new Thickness(0, 4, 0, 10), CornerRadius = new CornerRadius(4), IsVisible = false };
        box.SetResource(Border.BackgroundProperty, warning ? "SystemFillColorCautionBackgroundBrush" : "SystemFillColorAttentionBackgroundBrush");
        return (box, text);
    }

    /// <summary>Zeigt bzw. verbirgt einen Hinweis.</summary>
    public static void Show(this (Border Box, TextBlock Text) notice, string? message)
    {
        notice.Text.Text = message ?? "";
        notice.Box.IsVisible = !string.IsNullOrEmpty(message);
    }

    /// <summary>Auswahlliste mit Einträgen (Text, Wert).</summary>
    public static ComboBox Choice<T>(IEnumerable<(string Text, T Value)> entries, T selected, Action<T> changed)
    {
        var box = new ComboBox { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (text, value) in entries) box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        Select(box, selected);
        box.SelectionChanged += (_, _) =>
        {
            if (box.Tag is "sync") return;
            if (box.SelectedItem is not ComboBoxItem item) return;
            if (item.Tag is T value) changed(value);
            else if (item.Tag is null && default(T) is null) changed(default!);
        };
        return box;
    }

    /// <summary>Wählt den Eintrag mit dem Wert, ohne das Ereignis auszulösen.</summary>
    public static void Select<T>(ComboBox box, T value)
    {
        var old = box.Tag;
        box.Tag = "sync";
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is T v ? EqualityComparer<T>.Default.Equals(v, value) : i.Tag is null && value is null);
        box.Tag = old;
    }

    /// <summary>Die Einheiten als Auswahlliste.</summary>
    public static IEnumerable<(string, DisplayUnit)> UnitChoices() => DisplayUnits.All.Select(u => (DisplayUnits.DisplayName(u), u));

    /// <summary>Kurzer Text einer Fläche „100 × 50 mm“ in der Einheit.</summary>
    public static string Size(double widthMm, double heightMm, DisplayUnit unit, int dpi) =>
        string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Stock_Size,
            DisplayUnits.Format(widthMm, unit, dpi, CultureInfo.CurrentCulture), DisplayUnits.Format(heightMm, unit, dpi, CultureInfo.CurrentCulture), DisplayUnits.Symbol(unit));
}

/// <summary>
/// Eingabe einer Länge in der Anzeigeeinheit (mm, cm, Zoll, Punkte, Pixel, Punkt, mil) mit Bereichsprüfung: der Wert
/// bleibt in mm, ein ungültiger Text zeigt einen Fehler und ändert nichts.
/// </summary>
internal sealed class LengthBox : StackPanel
{
    private readonly TextBox _box = new() { MinWidth = 110 };
    private readonly TextBlock _unit = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _error = Designer.FieldLayout.ErrorLine();
    private readonly double _min, _max;
    private readonly Func<double> _get;
    private readonly Action<double> _set;
    private DisplayUnit _displayUnit;
    private int _dpi;
    private bool _refreshing;

    /// <summary>Mit Beschriftung, Bereich in mm, Lesen und Schreiben des Werts in mm.</summary>
    public LengthBox(string label, double min, double max, Func<double> get, Action<double> set, DisplayUnit unit, int dpi)
    {
        _min = min;
        _max = max;
        _get = get;
        _set = set;
        _displayUnit = unit;
        _dpi = dpi;
        Margin = new Thickness(0, 0, 0, 10);
        _unit.Classes.Add("caption");
        var caption = CatalogUi.Text(label, "caption");
        caption.Margin = new Thickness(0, 0, 0, 4);
        Children.Add(caption);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(_box);
        Grid.SetColumn(_unit, 1);
        row.Children.Add(_unit);
        Children.Add(row);
        Children.Add(_error);
        AutomationProperties.SetName(_box, label);
        _box.LostFocus += (_, _) => Commit();
        _box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Commit();
        };
        Refresh();
    }

    /// <summary>Das Eingabefeld (Tests, Fokus).</summary>
    public TextBox Box => _box;

    /// <summary>Der angezeigte Fehler; leer = keiner.</summary>
    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";

    /// <summary>Nur anzeigen (z. B. berechneter Rand).</summary>
    public bool ReadOnly
    {
        get => _box.IsReadOnly;
        set => _box.IsReadOnly = value;
    }

    /// <summary>Andere Einheit bzw. Auflösung: Wert neu anzeigen.</summary>
    public void SetUnit(DisplayUnit unit, int dpi)
    {
        _displayUnit = unit;
        _dpi = dpi;
        Refresh();
    }

    /// <summary>Wert neu anzeigen.</summary>
    public void Refresh()
    {
        _refreshing = true;
        _box.Text = DisplayUnits.Format(_get(), _displayUnit, _dpi, CultureInfo.CurrentCulture);
        _unit.Text = DisplayUnits.Symbol(_displayUnit);
        _error.IsVisible = false;
        _refreshing = false;
    }

    /// <summary>Text übernehmen; false bei ungültigem Wert (mit Fehler).</summary>
    public bool Commit()
    {
        if (_refreshing || _box.IsReadOnly) return true;
        var text = _box.Text;
        if (!Designer.DesignerUnits.TryParseNumber(text, CultureInfo.CurrentCulture, out var value))
        {
            ShowError(CatalogStrings.Catalog_Field_NotANumber);
            return false;
        }
        double mm = DisplayUnits.ToMm(value, _displayUnit, _dpi);
        double tolerance = DisplayUnits.ToMm(0.5 * Math.Pow(10, -DisplayUnits.Decimals(_displayUnit)), _displayUnit, _dpi);
        if (mm < _min - tolerance || mm > _max + tolerance)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Field_Range,
                DisplayUnits.Format(_min, _displayUnit, _dpi, CultureInfo.CurrentCulture), DisplayUnits.Format(_max, _displayUnit, _dpi, CultureInfo.CurrentCulture), DisplayUnits.Symbol(_displayUnit)));
            return false;
        }
        mm = Math.Round(Math.Clamp(mm, _min, _max), 4);
        _error.IsVisible = false;
        if (Math.Abs(mm - _get()) > 1e-9) _set(mm);
        return true;
    }

    /// <summary>Text setzen und übernehmen (Tests).</summary>
    public bool Enter(string text)
    {
        _box.Text = text;
        return Commit();
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }
}

/// <summary>Eingabe einer ganzen Zahl (Anzahl nebeneinander/untereinander) mit Bereich.</summary>
internal sealed class CountBox : StackPanel
{
    private readonly NumericUpDown _box;

    /// <summary>Mit Beschriftung und Bereich.</summary>
    public CountBox(string label, int min, int max, Func<int> get, Action<int> set)
    {
        Margin = new Thickness(0, 0, 0, 10);
        var caption = CatalogUi.Text(label, "caption");
        caption.Margin = new Thickness(0, 0, 0, 4);
        Children.Add(caption);
        _box = new NumericUpDown { Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Value = get(), MinWidth = 110, ParsingNumberStyle = NumberStyles.Integer };
        AutomationProperties.SetName(_box, label);
        _box.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } value && (int)value != get()) set((int)Math.Clamp(value, min, max));
        };
        Children.Add(_box);
        Get = get;
    }

    private Func<int> Get { get; }

    /// <summary>Das Feld (Tests).</summary>
    public NumericUpDown Box => _box;

    /// <summary>Wert neu anzeigen.</summary>
    public void Refresh() => _box.Value = Get();
}

/// <summary>
/// Vorschau des Seitenlayouts (UI-747, UI-807): das Etikett wie auf dem Bildschirm oder wie es aus dem Drucker kommt
/// (Querformat um 90° gedreht, „gedreht“ um 180°), mit Pfeil in Vorschubrichtung.
/// </summary>
internal sealed class OrientationPreview : Control
{
    private LabelSetup? _setup;
    private bool _printer;

    /// <summary>Zeigt die Einrichtung; <paramref name="printerLayout"/> = wie aus dem Drucker.</summary>
    public void Show(LabelSetup setup, bool printerLayout)
    {
        _setup = setup;
        _printer = printerLayout;
        InvalidateVisual();
    }

    /// <summary>Drehung der Druckerdarstellung in Grad (Tests).</summary>
    internal int PrinterAngle => _setup is null ? 0
        : ((_setup.Paper?.Orientation == PaperOrientation.Landscape ? 90 : 0) + (_setup.Rotate180 ? 180 : 0)) % 360;

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => new(160, 130);

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        if (_setup is null) return;
        var size = Bounds.Size;
        double w = Math.Max(1, _setup.WidthMm), h = Math.Max(1, _setup.HeightMm);
        int angle = _printer ? PrinterAngle : 0;
        bool swap = angle % 180 != 0;
        double bw = swap ? h : w, bh = swap ? w : h;
        double scale = Math.Min((size.Width - 30) / bw, (size.Height - 30) / bh);
        double rw = bw * scale, rh = bh * scale;
        var rect = new Rect((size.Width - rw) / 2, (size.Height - rh) / 2, rw, rh);
        var ink = TextElement.GetForeground(this) ?? Brushes.Gray;
        context.FillRectangle(Brushes.White, rect);
        context.DrawRectangle(new Pen(ink, 1), rect);
        // Ein großes „A“ zeigt die Leserichtung des Entwurfs
        var text = new FormattedText("A", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, Math.Max(10, Math.Min(rw, rh) * 0.6), Brushes.Black);
        using (context.PushTransform(Matrix.CreateTranslation(-text.Width / 2, -text.Height / 2) * Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(rect.Center.X, rect.Center.Y)))
            context.DrawText(text, new Point(0, 0));
        if (!_printer) return;
        // Vorschub: das Etikett kommt oben aus dem Drucker
        var pen = new Pen(ink, 1.5);
        double x = rect.Right + 10;
        context.DrawLine(pen, new Point(x, rect.Bottom), new Point(x, rect.Top));
        context.DrawLine(pen, new Point(x - 4, rect.Top + 6), new Point(x, rect.Top));
        context.DrawLine(pen, new Point(x + 4, rect.Top + 6), new Point(x, rect.Top));
    }
}
