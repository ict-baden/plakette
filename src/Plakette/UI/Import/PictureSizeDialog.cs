// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Plakette.Core.Import.Raster;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.UI.Catalog;
using Plakette.UI.Rendering;

namespace Plakette.UI.Import;

/// <summary>
/// „Größe des Etiketts“: Ein PDF oder Bild passt nicht auf die Etiketten des Druckers. Links die Seite mit dem Rahmen des
/// Ausschnitts, rechts Originalgröße oder Einpassen, Etikett, Drehung und Ausschnitt in mm, darunter der Maßstab. Vorgewählt
/// ist das Übliche – der bedruckte Teil der Seite auf die eingelegten Etiketten –, „Importieren“ genügt dann.
/// </summary>
internal sealed class PictureSizeDialog
{
    /// <summary>Längere Kante der Vorschau in Pixeln.</summary>
    private const int PreviewSide = 1000;

    private readonly PictureSizeRequest _request;
    private readonly RadioButton _original = new() { Name = "SizeOriginal", GroupName = "PictureSize" }, _fit = new() { Name = "SizeFit", GroupName = "PictureSize", IsChecked = true };
    private readonly ComboBox _target, _rotation;
    private readonly NumericUpDown _labelWidth, _labelHeight, _left, _top, _width, _height;
    private readonly StackPanel _settings = new();
    private readonly Grid _ownSize;
    private readonly PageCropView _view = new() { Name = "SizeFrame" };
    private readonly TextBlock _scale = CatalogUi.Text("", "bodyStrong"), _pages = CatalogUi.Text("", "caption"), _pageText = CatalogUi.Text("", "caption", wrap: false);
    private readonly (Border Box, TextBlock Text) _warning = CatalogUi.Notice(warning: true);
    private readonly Button _previous, _next;
    private PagePicture? _page;
    private PageCropMode _mode = PageCropMode.Content;
    private PageArea _area;
    private bool _syncing;

    /// <summary>Für ein PDF oder Bild, das nicht passt.</summary>
    public PictureSizeDialog(PictureSizeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _request = request;
        Window = CatalogUi.NewWindow(PrinterImportStrings.PrinterImport_Size_Title, 900, 640);
        Window.MinWidth = 600;
        Window.Closed += (_, _) =>
        {
            _view.Release();
            _page?.Dispose();
            _page = null;
        };

        var entries = request.Targets.Select(t => (t.Name, (PictureTarget?)t)).Append((PrinterImportStrings.PrinterImport_Size_Own, null));
        _target = CatalogUi.Choice(entries, request.Targets.Count > 0 ? request.Targets[0] : null, _ => TargetChanged());
        _target.Name = "SizeTarget";
        AutomationProperties.SetName(_target, PrinterImportStrings.PrinterImport_Size_Target);
        string Degrees(int value) => string.Format(CultureInfo.CurrentCulture, PrinterImportStrings.PrinterImport_Size_RotationDegrees, value);
        _rotation = CatalogUi.Choice<int?>([(PrinterImportStrings.PrinterImport_Size_RotationAuto, null), (PrinterImportStrings.PrinterImport_Size_RotationNone, 0),
            (Degrees(90), 1), (Degrees(180), 2), (Degrees(270), 3)], null, _ => Update());
        _rotation.Name = "SizeRotation";
        AutomationProperties.SetName(_rotation, PrinterImportStrings.PrinterImport_Size_Rotation);

        _labelWidth = Number("SizeLabelWidth", PrinterImportStrings.PrinterImport_Size_LabelWidth, LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm, PictureSizeRequest.DefaultWidthMm, Update);
        _labelHeight = Number("SizeLabelHeight", PrinterImportStrings.PrinterImport_Size_LabelHeight, LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm, PictureSizeRequest.DefaultHeightMm, Update);
        _left = Number("SizeLeft", PrinterImportStrings.PrinterImport_Size_Left, 0, 1, 0, FieldChanged);
        _top = Number("SizeTop", PrinterImportStrings.PrinterImport_Size_Top, 0, 1, 0, FieldChanged);
        _width = Number("SizeWidth", PrinterImportStrings.PrinterImport_Size_Width, PageFitOptions.MinAreaMm, 1, 1, FieldChanged);
        _height = Number("SizeHeight", PrinterImportStrings.PrinterImport_Size_Height, PageFitOptions.MinAreaMm, 1, 1, FieldChanged);
        _view.AreaChanged += area => SetArea(area);

        _previous = PageButton("SizePrevious", "‹", PrinterImportStrings.PrinterImport_Size_Previous, -1);
        _next = PageButton("SizeNext", "›", PrinterImportStrings.PrinterImport_Size_Next, 1);
        _ownSize = CatalogUi.Pair(Labeled(PrinterImportStrings.PrinterImport_Size_LabelWidth, _labelWidth), Labeled(PrinterImportStrings.PrinterImport_Size_LabelHeight, _labelHeight));
        BuildContent();
        ShowPage(1);
        TargetChanged();
    }

    /// <summary>Das Fenster.</summary>
    public Window Window { get; }

    /// <summary>Die Antwort; null, solange nicht „Importieren“ gewählt wurde.</summary>
    public PictureSizeChoice? Result { get; private set; }

    /// <summary>Der Rahmen auf der Seite (Tests).</summary>
    internal PageCropView View => _view;

    /// <summary>Wo der Ausschnitt der gezeigten Seite auf dem Etikett liegt; null = Originalgröße (Tests).</summary>
    internal PagePlacement? Placement { get; private set; }

    /// <summary>Zeigt den Dialog und wartet auf die Antwort; null = abgebrochen.</summary>
    public static async Task<PictureSizeChoice?> ShowAsync(Visual owner, PictureSizeRequest request)
    {
        PictureSizeDialog dialog;
        try
        {
            dialog = new PictureSizeDialog(request);
        }
        catch (Exception ex) when (ex is ImageDecodeException or InsufficientMemoryException or InvalidOperationException)
        {
            // Zu groß für die Vorschau: ohne Rückfrage in Originalgröße, eine Meldung kommt vom Import
            System.Diagnostics.Trace.TraceWarning($"Plakette: Vorschau zum Einpassen nicht möglich: {ex.GetType().Name} {ex.Message}");
            return new PictureSizeChoice(null, null, request.Dpi);
        }
        await CatalogUi.ShowAsync(dialog.Window, owner);
        return dialog.Result;
    }

    // ================= Aufbau =================

    private void BuildContent()
    {
        var root = new Grid
        {
            Margin = new Thickness(20),
            ColumnDefinitions = new ColumnDefinitions("*,20,300"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
        };
        var intro = CatalogUi.Text(string.Format(CultureInfo.CurrentCulture, PrinterImportStrings.PrinterImport_Size_Intro, Path.GetFileName(_request.Path),
            Mm(_request.WidthMm), Mm(_request.HeightMm), _request.Printer.Name));
        intro.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetColumnSpan(intro, 3);
        root.Children.Add(intro);

        // Links: die Seite, darunter das Blättern
        var left = new DockPanel();
        var pager = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,Auto,8,Auto"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), IsVisible = _request.PageCount > 1 };
        _pageText.VerticalAlignment = VerticalAlignment.Center;
        pager.Children.Add(_previous);
        Grid.SetColumn(_pageText, 2);
        pager.Children.Add(_pageText);
        Grid.SetColumn(_next, 4);
        pager.Children.Add(_next);
        DockPanel.SetDock(pager, Dock.Bottom);
        left.Children.Add(pager);
        left.Children.Add(_view);
        Grid.SetRow(left, 1);
        root.Children.Add(left);

        // Rechts: Größe, Drehung, Ausschnitt
        _original.Content = Wrapped(PrinterImportStrings.PrinterImport_Size_Original);
        _fit.Content = Wrapped(PrinterImportStrings.PrinterImport_Size_Fit);
        _fit.IsCheckedChanged += (_, _) => Update();
        _settings.Margin = new Thickness(0, 8, 0, 8);
        _settings.Children.Add(CatalogUi.Labeled(PrinterImportStrings.PrinterImport_Size_Target, _target));
        _settings.Children.Add(_ownSize);
        _settings.Children.Add(CatalogUi.Labeled(PrinterImportStrings.PrinterImport_Size_Rotation, _rotation));
        _settings.Children.Add(CatalogUi.Section(PrinterImportStrings.PrinterImport_Size_Section));
        var detect = CatalogUi.Button(PrinterImportStrings.PrinterImport_Size_Detect, tip: PrinterImportStrings.PrinterImport_Size_DetectTip);
        detect.Name = "SizeDetect";
        detect.Click += (_, _) => SetMode(PageCropMode.Content);
        var whole = CatalogUi.Button(PrinterImportStrings.PrinterImport_Size_Whole);
        whole.Name = "SizeWhole";
        whole.Click += (_, _) => SetMode(PageCropMode.Page);
        _settings.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 10), Children = { detect, whole } });
        _settings.Children.Add(CatalogUi.Pair(Labeled(PrinterImportStrings.PrinterImport_Size_Left, _left), Labeled(PrinterImportStrings.PrinterImport_Size_Top, _top)));
        _settings.Children.Add(CatalogUi.Pair(Labeled(PrinterImportStrings.PrinterImport_Size_Width, _width), Labeled(PrinterImportStrings.PrinterImport_Size_Height, _height)));
        _settings.Children.Add(_pages);
        var options = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        options.Children.Add(_fit);
        options.Children.Add(_original);
        options.Children.Add(_settings);
        var right = new DockPanel();
        var result = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _scale, _warning.Box } };
        DockPanel.SetDock(result, Dock.Bottom);
        right.Children.Add(result);
        right.Children.Add(new ScrollViewer { Content = options, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 2);
        root.Children.Add(right);

        var import = CatalogUi.Button(PrinterImportStrings.PrinterImport_Size_Import, accent: true);
        import.Name = "SizeImport";
        import.IsDefault = true;
        import.Click += (_, _) => Accept();
        var cancel = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Cancel);
        cancel.Name = "SizeCancel";
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Window.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { import, cancel } };
        Grid.SetRow(buttons, 2);
        Grid.SetColumnSpan(buttons, 3);
        root.Children.Add(buttons);
        Window.Content = root;
        Window.Opened += (_, _) => import.Focus();
    }

    private static TextBlock Wrapped(string text) => CatalogUi.Text(text);

    private static Control Labeled(string label, Control field)
    {
        var panel = CatalogUi.Labeled(label, field);
        panel.VerticalAlignment = VerticalAlignment.Bottom;
        return panel;
    }

    private static NumericUpDown Number(string name, string label, double min, double max, double value, Action changed)
    {
        var box = new NumericUpDown
        {
            Name = name,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ParsingNumberStyle = NumberStyles.Float,
            FormatString = "0.#",
            Increment = 1,
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Value = (decimal)value,
        };
        AutomationProperties.SetName(box, label);
        box.ValueChanged += (_, _) => changed();
        return box;
    }

    /// <summary>Blättern wie in der Vorschau der Seite Drucken.</summary>
    private Button PageButton(string name, string sign, string label, int step)
    {
        var button = new Button { Name = name, Content = sign, FontSize = 18, Padding = new Thickness(10, 0, 10, 2) };
        button.Classes.Add("ghost");
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        button.Click += (_, _) => ShowPage((_page?.Page ?? 1) + step);
        return button;
    }

    private static string Mm(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    // ================= Seite und Ausschnitt =================

    private void ShowPage(int page)
    {
        page = Math.Clamp(page, 1, _request.PageCount);
        PagePicture next;
        try
        {
            next = _request.Open(page);
        }
        catch (Exception ex) when (_page is not null && ex is ImageDecodeException or InsufficientMemoryException)
        {
            // Eine kaputte Seite mittendrin: die gezeigte bleibt, der Import meldet den Grund
            System.Diagnostics.Trace.TraceWarning($"Plakette: Seite {page} nicht lesbar: {ex.Message}");
            return;
        }
        _page?.Dispose();
        _page = next;
        using (var picture = next.Render(PreviewSide)) _view.ShowPage(PreviewBitmap.ToAvalonia(picture), next.WidthMm, next.HeightMm);
        _pageText.Text = string.Format(CultureInfo.CurrentCulture, PrinterImportStrings.PrinterImport_Size_Page, page, _request.PageCount);
        _previous.IsEnabled = page > 1;
        _next.IsEnabled = page < _request.PageCount;
        SetMode(_mode);
    }

    /// <summary>„Inhalt erkennen“ bzw. „Ganze Seite“; ein eigenes Rechteck bleibt auch auf der nächsten Seite.</summary>
    private void SetMode(PageCropMode mode)
    {
        if (_page is null) return;
        _mode = mode;
        if (mode == PageCropMode.Content) _area = _page.Content ?? _page.Whole;
        else if (mode == PageCropMode.Page) _area = _page.Whole;
        ShowArea();
    }

    /// <summary>Ein eigenes Rechteck (Maus, Pfeiltasten, Felder): gilt für alle Seiten.</summary>
    private void SetArea(PageArea area)
    {
        _mode = PageCropMode.Area;
        _area = area;
        ShowArea();
    }

    private void ShowArea()
    {
        if (_page is null) return;
        _syncing = true;
        try
        {
            _left.Maximum = (decimal)Math.Max(0, _page.WidthMm - PageFitOptions.MinAreaMm);
            _top.Maximum = (decimal)Math.Max(0, _page.HeightMm - PageFitOptions.MinAreaMm);
            _width.Maximum = (decimal)Math.Max(PageFitOptions.MinAreaMm, _page.WidthMm);
            _height.Maximum = (decimal)Math.Max(PageFitOptions.MinAreaMm, _page.HeightMm);
            _left.Value = Value(_area.X, _left);
            _top.Value = Value(_area.Y, _top);
            _width.Value = Value(_area.Width, _width);
            _height.Value = Value(_area.Height, _height);
        }
        finally
        {
            _syncing = false;
        }
        Update();

        static decimal Value(double mm, NumericUpDown box) => Math.Clamp((decimal)Math.Round(mm, 1, MidpointRounding.AwayFromZero), box.Minimum, box.Maximum);
    }

    /// <summary>Eine Zahl wurde eingegeben: Der Ausschnitt bleibt auf der Seite.</summary>
    private void FieldChanged()
    {
        if (_syncing || _page is null || _left.Value is not { } x || _top.Value is not { } y || _width.Value is not { } width || _height.Value is not { } height) return;
        double left = Math.Max(0, (double)x), top = Math.Max(0, (double)y);
        SetArea(new PageArea(left, top, Math.Max(PageFitOptions.MinAreaMm, Math.Min((double)width, _page.WidthMm - left)), Math.Max(PageFitOptions.MinAreaMm, Math.Min((double)height, _page.HeightMm - top))));
    }

    // ================= Ergebnis =================

    private PictureTarget? Target => (_target.SelectedItem as ComboBoxItem)?.Tag as PictureTarget;

    private void TargetChanged()
    {
        _ownSize.IsVisible = Target is null;
        Update();
    }

    /// <summary>Die Angaben für den Import; null = Originalgröße.</summary>
    private PageFitOptions? Options()
    {
        if (_fit.IsChecked != true) return null;
        var target = Target;
        return new PageFitOptions
        {
            WidthMm = target?.WidthMm ?? (double)(_labelWidth.Value ?? (decimal)PictureSizeRequest.DefaultWidthMm),
            HeightMm = target is null ? (double)(_labelHeight.Value ?? (decimal)PictureSizeRequest.DefaultHeightMm) : target.HeightMm,
            Crop = _mode,
            Area = _mode == PageCropMode.Area ? _area : default,
            QuarterTurns = (_rotation.SelectedItem as ComboBoxItem)?.Tag as int?,
            MarginMm = _request.MarginMm,
        };
    }

    /// <summary>Rahmen, Maßstab und Hinweise nach jeder Änderung.</summary>
    private void Update()
    {
        if (_syncing || _page is null) return;
        var options = Options();
        _settings.IsEnabled = options is not null;
        _view.Area = options is null ? null : _area;
        _view.Focusable = options is not null;
        _pages.IsVisible = options is not null && _request.PageCount > 1;
        _pages.Text = string.Format(CultureInfo.CurrentCulture, _mode == PageCropMode.Content ? PrinterImportStrings.PrinterImport_Size_EachPage : PrinterImportStrings.PrinterImport_Size_AllPages, _request.PageCount);
        Placement = options is null ? null : PageFit.Place(options, _page.WidthMm, _page.HeightMm, _area, _request.Dpi, _page.OriginalScale(_request.Dpi));
        _scale.Text = Placement is not { Percent: < 100 } place ? PrinterImportStrings.PrinterImport_Size_ScaleOriginal
            : string.Format(CultureInfo.CurrentCulture, PrinterImportStrings.PrinterImport_Size_Scale, place.Percent);
        _warning.Show(options is not null && _mode == PageCropMode.Content && _page.Content is null ? PrinterImportStrings.PrinterImport_Size_Empty
            : Placement is { Percent: < PageFit.ReadablePercent } ? PrinterImportStrings.PrinterImport_Size_Small : null);
    }

    private void Accept()
    {
        Result = new PictureSizeChoice(Options(), Target?.Format, _request.Dpi);
        Window.Close();
    }
}
