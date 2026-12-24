// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Rendering;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Policies;
using TextBlock = Avalonia.Controls.TextBlock;
using RenderOptions = Plakette.Core.Rendering.RenderOptions;
using Plakette.UI.Print;
using Plakette.UI.Rendering;
using SkiaSharp;

namespace Plakette.UI.Pages;

/// <summary>Welche Seite die Vorschau zeigt (B10).</summary>
internal enum PreviewPart
{
    /// <summary>Vorderseite (bei mehreren Etiketten je Seite die ganze Seite).</summary>
    Front,
    /// <summary>Rückseite.</summary>
    Back,
    /// <summary>Kopfetikett bzw. Kopf des Belegs.</summary>
    Header,
    /// <summary>Fußetikett bzw. Fuß des Belegs.</summary>
    Footer,
}

// B10: Druckdialog vollständig – Mengenart (Etiketten, Seiten, unbegrenzt), Sätze, übersprungene Etiketten, Etikett der
// Datei, Druckereinstellungen nur für diesen Auftrag, Druck in Datei mit Anhängen, Testdruck, Werte laden/speichern,
// Store/Recall, Druckerstatus, Vorschau mit Seiten (mehrere Etiketten je Seite) und Vorder-/Rückseite/Kopf/Fuß,
// Rückfragen bei eigenen Befehlen, dauerhaften RFID-Sperren und dauerhaftem Speichern im Drucker
public partial class PrintPage
{
    /// <summary>Rückfragen dieser Seite (Tests: feste Antwort); Standard: Dialog.</summary>
    internal static Func<Visual, string, string, Task<bool>>? JobConfirm { get; set; }

    private readonly RadioButton _labelsMode = new() { GroupName = "b10-quantity", IsChecked = true };
    private readonly RadioButton _pagesMode = new() { GroupName = "b10-quantity" };
    private readonly RadioButton _unlimitedMode = new() { GroupName = "b10-quantity" };
    private readonly NumericUpDown _pagesBox = Number(1, ZplWriterMaxQuantity);
    private Control? _pagesField;
    private readonly NumericUpDown _setsBox = Number(1, JobSettings.MaxSets);
    private readonly NumericUpDown _skippedBox = Number(0, JobSettings.MaxSkipped, 0);
    private readonly ComboBox _modeBox = new() { MinWidth = 180 };
    private readonly NumericUpDown _darknessBox = Number(0, Core.Format.LabelValidator.MaxDarkness, null);
    private readonly NumericUpDown _speedBox = Number(Core.Format.LabelValidator.MinSpeedIps, Core.Format.LabelValidator.MaxSpeedIps, null);
    private readonly CheckBox _toFileBox = new();
    private readonly CheckBox _appendBox = new() { IsEnabled = false };
    private readonly ComboBox _storageBox = new() { MinWidth = 160 };
    private readonly TextBox _formatNameBox = new() { MinWidth = 160 };
    private readonly CheckBox _recallBox = new();
    private readonly Button _storeButton = new();
    private readonly Button _testButton = new();
    private readonly Button _statusButton = new();
    private readonly TextBlock _statusText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _quantityNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
    private readonly ComboBox _partBox = new() { MinWidth = 150, Margin = new Thickness(0, 14, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Expander _moreExpander = new();
    private readonly Expander _settingsExpander = new();
    private readonly Expander _storeExpander = new();
    private bool _testPrint;
    private bool _storing;
    private QuantityResult? _quantityResult;
    private readonly TextBlock _singleOnly = new() { Text = JobStrings.Job_All_SingleOnly, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };

    private const int ZplWriterMaxQuantity = Core.Zpl.ZplWriter.MaxQuantity;

    private static NumericUpDown Number(decimal min, decimal max, decimal? value = 1) => new()
    {
        Minimum = min, Maximum = max, Increment = 1, Value = value, FormatString = "0", Width = 140, AllowSpin = true,
    };

    // ================= Aufbau =================

    /// <summary>Baut die Bedienelemente des Auftrags (im Konstruktor aufgerufen).</summary>
    private void BuildJobControls()
    {
        Label(_labelsMode, JobStrings.Job_Page_ModeLabels);
        Label(_pagesMode, JobStrings.Job_Page_ModePages);
        Label(_unlimitedMode, JobStrings.Job_Page_ModeUnlimited);
        foreach (var radio in new[] { _labelsMode, _pagesMode, _unlimitedMode })
        {
            radio.Margin = new Thickness(0, 0, 16, 0);
            radio.IsCheckedChanged += (_, _) => RequestRefresh();
        }
        foreach (var box in new[] { _pagesBox, _setsBox, _skippedBox, _darknessBox, _speedBox }) box.ValueChanged += (_, _) => RequestRefresh();
        _modeBox.ItemsSource = new[] { DesignerStrings.Designer_Props_PrinterDefault }.Concat(Designer.PropertyPanel.PrintModeChoices.Select(c => c.Label)).ToList();
        _modeBox.SelectedIndex = 0;
        _modeBox.SelectionChanged += (_, _) => RequestRefresh();
        _toFileBox.Content = JobStrings.Job_Page_ToFile;
        _appendBox.Content = JobStrings.Job_Page_Append;
        _toFileBox.IsCheckedChanged += (_, _) => _appendBox.IsEnabled = _toFileBox.IsChecked == true;
        _storageBox.ItemsSource = new[] { JobStrings.Job_Ui_Storage_Ram, JobStrings.Job_Ui_Storage_Flash, JobStrings.Job_Ui_Storage_Card };
        _storageBox.SelectedIndex = 0;
        _recallBox.Content = JobStrings.Job_Page_Recall;
        _recallBox.IsCheckedChanged += (_, _) => RequestRefresh();
        Glyph(_storeButton, "", JobStrings.Job_Page_Store);
        _storeButton.Click += (_, _) => Ui.Run(State, StoreAsync, JobStrings.Job_Page_Store);
        Glyph(_testButton, "", JobStrings.Job_Page_TestPrint);
        _testButton.Click += (_, _) => Ui.Run(State, TestPrintAsync, JobStrings.Job_Page_TestPrint);
        Glyph(_statusButton, "", JobStrings.Job_Page_Status);
        _statusButton.Click += (_, _) => Ui.Run(State, QueryStatusAsync, JobStrings.Job_Page_Status);
        _partBox.SelectionChanged += (_, _) => RequestRefresh();
        Avalonia.Automation.AutomationProperties.SetName(_partBox, JobStrings.Job_Page_PreviewPart);

        var modes = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        modes.Children.Add(_labelsMode);
        modes.Children.Add(_pagesMode);
        modes.Children.Add(_unlimitedMode);
        // UX-025: Feld und Beschriftung „Seiten“ werden gemeinsam aus- und eingeblendet
        _pagesField = Labeled(JobStrings.Job_Page_Pages, _pagesBox, inline: true);
        modes.Children.Add(_pagesField);

        var more = new WrapPanel();
        more.Children.Add(Labeled(JobStrings.Job_Page_Sets, _setsBox));
        more.Children.Add(Labeled(JobStrings.Job_Page_Skipped, _skippedBox));
        _moreExpander.Header = JobStrings.Job_Page_More;
        _moreExpander.Content = more;
        _moreExpander.HorizontalAlignment = HorizontalAlignment.Stretch;
        _moreExpander.Margin = new Thickness(0, 10, 0, 0);

        var settings = new StackPanel();
        var settingsRow = new WrapPanel();
        settingsRow.Children.Add(Labeled(JobStrings.Job_Page_Darkness, _darknessBox));
        settingsRow.Children.Add(Labeled(JobStrings.Job_Page_Speed, _speedBox));
        settingsRow.Children.Add(Labeled(JobStrings.Job_Ui_PrintMode, _modeBox));
        settings.Children.Add(settingsRow);
        settings.Children.Add(Caption(JobStrings.Job_Page_SettingsHint));
        var fileRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _toFileBox.Margin = new Thickness(0, 0, 16, 0);
        fileRow.Children.Add(_toFileBox);
        fileRow.Children.Add(_appendBox);
        settings.Children.Add(fileRow);
        var statusRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _testButton.Margin = new Thickness(0, 0, 8, 6);
        _statusButton.Margin = new Thickness(0, 0, 8, 6);
        statusRow.Children.Add(_testButton);
        statusRow.Children.Add(_statusButton);
        settings.Children.Add(statusRow);
        settings.Children.Add(_statusText);
        _settingsExpander.Header = JobStrings.Job_Page_Settings;
        _settingsExpander.Content = settings;
        _settingsExpander.HorizontalAlignment = HorizontalAlignment.Stretch;
        _settingsExpander.Margin = new Thickness(0, 8, 0, 0);

        var store = new StackPanel();
        var storeRow = new WrapPanel();
        storeRow.Children.Add(Labeled(JobStrings.Job_Ui_Storage, _storageBox));
        storeRow.Children.Add(Labeled(JobStrings.Job_Ui_FormatName, _formatNameBox));
        store.Children.Add(storeRow);
        var storeButtons = new WrapPanel();
        _storeButton.Margin = new Thickness(0, 0, 16, 0);
        storeButtons.Children.Add(_storeButton);
        storeButtons.Children.Add(_recallBox);
        store.Children.Add(storeButtons);
        store.Children.Add(Caption(JobStrings.Job_Page_StoreHint));
        _storeExpander.Header = JobStrings.Job_Ui_StoreCard;
        _storeExpander.Content = store;
        _storeExpander.HorizontalAlignment = HorizontalAlignment.Stretch;
        _storeExpander.Margin = new Thickness(0, 8, 0, 0);

        var panel = new StackPanel();
        panel.Children.Add(modes);
        panel.Children.Add(_quantityNote);
        panel.Children.Add(_singleOnly);
        panel.Children.Add(_moreExpander);
        panel.Children.Add(_settingsExpander);
        panel.Children.Add(_storeExpander);
        JobHost.Content = panel;
        PreviewPartHost.Content = _partBox;
        _quantityNote.Classes.Add("caption");
        _singleOnly.Classes.Add("caption");
        _statusText.Classes.Add("caption");
    }

    private static void Label(RadioButton radio, string text)
    {
        radio.Content = text;
        Avalonia.Automation.AutomationProperties.SetName(radio, text);
    }

    private static void Glyph(Button button, string glyph, string text)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = glyph };
        icon.Classes.Add("glyph");
        content.Children.Add(icon);
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        button.Content = content;
        Avalonia.Automation.AutomationProperties.SetName(button, text);
    }

    private static Control Labeled(string label, Control editor, bool inline = false)
    {
        var caption = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) };
        caption.Classes.Add("caption");
        Avalonia.Automation.AutomationProperties.SetName(editor, label);
        if (inline)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0) };
            caption.VerticalAlignment = VerticalAlignment.Center;
            caption.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(caption);
            row.Children.Add(editor);
            return row;
        }
        var stack = new StackPanel { Margin = new Thickness(0, 6, 16, 6) };
        stack.Children.Add(caption);
        stack.Children.Add(editor);
        return stack;
    }

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        block.Classes.Add("caption");
        return block;
    }

    // ================= Zustand =================

    /// <summary>Die Mengenart.</summary>
    internal QuantityMode QuantityMode =>
        _unlimitedMode.IsChecked == true ? QuantityMode.Unlimited : _pagesMode.IsChecked == true && _pagesMode.IsVisible ? QuantityMode.Pages : QuantityMode.Labels;

    /// <summary>Setzt die Mengenart (Tests).</summary>
    internal void SetQuantityMode(QuantityMode mode)
    {
        (mode == QuantityMode.Pages ? _pagesMode : mode == QuantityMode.Unlimited ? _unlimitedMode : _labelsMode).IsChecked = true;
        RefreshNow();
    }

    /// <summary>Die Bedienelemente des Auftrags (Tests).</summary>
    internal (NumericUpDown Pages, NumericUpDown Sets, NumericUpDown Skipped, ComboBox Label, ComboBox Mode, NumericUpDown Darkness, NumericUpDown Speed,
        CheckBox ToFile, CheckBox Append, ComboBox Storage, TextBox FormatName, CheckBox Recall, ComboBox Part, TextBlock Status, TextBlock QuantityNote) JobControls =>
        (_pagesBox, _setsBox, _skippedBox, LabelBox, _modeBox, _darknessBox, _speedBox, _toFileBox, _appendBox, _storageBox, _formatNameBox, _recallBox, _partBox, _statusText, _quantityNote);

    /// <summary>Die Menge der Etiketten nach Mengenart (Seiten, unbegrenzt) – so viele druckt der Auftrag.</summary>
    internal int EffectiveQuantity => _quantityResult?.Quantity ?? Quantity ?? 1;

    /// <summary>Die Einstellungen nur für diesen Auftrag.</summary>
    private PrinterOverrides Overrides => new()
    {
        Darkness = (int?)_darknessBox.Value,
        SpeedIps = (int?)_speedBox.Value,
        PrintMode = _modeBox.SelectedIndex > 0 ? Designer.PropertyPanel.PrintModeChoices[_modeBox.SelectedIndex - 1].Value : null,
    };

    /// <summary>Die Einstellungen des Auftrags aus den Bedienelementen.</summary>
    internal JobSettings CurrentJobSettings(bool forStore = false) => new()
    {
        Mode = _testPrint || forStore ? QuantityMode.Labels : QuantityMode,
        Pages = (int)(_pagesBox.Value ?? 1),
        Sets = _testPrint || forStore ? 1 : (int)Math.Clamp(_setsBox.Value ?? 1, 1, JobSettings.MaxSets),
        SkippedLabels = _testPrint || forStore ? 0 : (int)Math.Clamp(_skippedBox.Value ?? 0, 0, JobSettings.MaxSkipped),
        Overrides = Overrides.IsEmpty ? null : Overrides,
        Store = forStore ? StoreMode.Store : _recallBox.IsChecked == true ? StoreMode.Recall : StoreMode.None,
        Storage = _storageBox.SelectedIndex switch { 1 => PrinterStorage.Flash, 2 => PrinterStorage.Card, _ => _recallBox.IsChecked == true || forStore ? PrinterStorage.Ram : null },
        FormatName = string.IsNullOrWhiteSpace(_formatNameBox.Text) ? null : _formatNameBox.Text.Trim().ToUpperInvariant(),
        TestPrint = _testPrint,
        AppendToFile = _appendBox.IsChecked == true && _toFileBox.IsChecked == true,
        // Druck in Datei bei Stapeln: Trennkommentare HEADER, BODY, FOOTER (DR-115)
        SectionComments = _toFileBox.IsChecked == true && SourceDocument.Setup.Print?.Batch is not null,
    };

    /// <summary>Nach jedem Abgleich mit dem Etikett: Auswahl der Etiketten, Seitenteile, sichtbare Mengenarten, Name im Drucker.</summary>
    private void SyncJobControls(LabelDocument document)
    {
        SyncLabelBox();
        bool all = AllLabels;
        // „Alle Etiketten“: was nur für ein Etikett Sinn hat, gilt mit seiner Vorgabe und ist gesperrt
        if (all)
        {
            _labelsMode.IsChecked = true;
            _setsBox.Value = 1;
            _skippedBox.Value = 0;
            _recallBox.IsChecked = false;
        }
        _singleOnly.IsVisible = all;
        _pagesMode.IsEnabled = _unlimitedMode.IsEnabled = _pagesBox.IsEnabled = _setsBox.IsEnabled = !all;
        _testButton.IsEnabled = _recallBox.IsEnabled = _storageBox.IsEnabled = _formatNameBox.IsEnabled = !all;

        var geometry = JobGeometry.For(document.Setup);
        _pagesMode.IsVisible = _pagesBox.IsVisible = geometry.CellsPerPage > 1 || geometry.Sheet;
        if (_pagesField is not null) _pagesField.IsVisible = _pagesBox.IsVisible;
        _skippedBox.IsEnabled = !all && (geometry.CellsPerPage > 1 || geometry.Sheet);

        var label = document.PrimaryLabel;
        var parts = new List<(string, PreviewPart)> { (JobStrings.Job_Page_PartFront, PreviewPart.Front) };
        if (!all && label.FindPage(PageRole.Body, PageSide.Back) is { } back && back.Items.Count > 0) parts.Add((JobStrings.Job_Page_PartBack, PreviewPart.Back));
        if (!all && label.FindPage(PageRole.Header, PageSide.Front) is { } header && header.Items.Count > 0) parts.Add((JobStrings.Job_Page_PartHeader, PreviewPart.Header));
        if (!all && label.FindPage(PageRole.Footer, PageSide.Front) is { } footer && footer.Items.Count > 0) parts.Add((JobStrings.Job_Page_PartFooter, PreviewPart.Footer));
        var partNames = parts.Select(p => p.Item1).ToList();
        if (_partBox.ItemsSource is not List<string> shown || !shown.SequenceEqual(partNames))
        {
            int selected = Math.Clamp(_partBox.SelectedIndex, 0, partNames.Count - 1);
            _partBox.ItemsSource = partNames;
            _partBox.SelectedIndex = selected;
            _parts = parts.Select(p => p.Item2).ToList();
        }
        _partBox.IsVisible = partNames.Count > 1;
        if (label.Setup.Print.Recall is { } recall && !_recallBox.IsChecked.GetValueOrDefault() && _formatNameBox.Text is null or "")
        {
            _formatNameBox.Text = recall.Name;
            _storageBox.SelectedIndex = (int)recall.Storage;
        }
        if (string.IsNullOrEmpty(_formatNameBox.Text)) _formatNameBox.PlaceholderText = Core.Zpl.ZplWriter.SuggestFormatName(label.Name);
        // Ein Etikett für das Speichern im Drucker öffnet den Bereich Store (Store-Formular)
        if (label.UseStoreForm) _storeExpander.IsExpanded = true;
        _storeButton.IsEnabled = FeatureSwitches.StoreAllowed(State.Settings) && !IsBusy && !all;
    }

    private List<PreviewPart> _parts = [PreviewPart.Front];

    /// <summary>Der Teil, den die Vorschau zeigt.</summary>
    internal PreviewPart SelectedPart => _partBox.SelectedIndex >= 0 && _partBox.SelectedIndex < _parts.Count ? _parts[_partBox.SelectedIndex] : PreviewPart.Front;

    /// <summary>
    /// Die Menge nach Mengenart (Seiten, unbegrenzt; Zähler mit Grenze kürzen Datenbank-Aufträge) und der Hinweis dazu.
    /// </summary>
    private int ResolveQuantity(LabelDocument document, int requested, int copies, Core.Data.Databases.DatabaseJob? databases, DataContext context)
    {
        if (_testPrint) return 1;
        bool driven = databases is { DrivesQuantity: true, Errors.Count: 0 };
        if (QuantityMode == QuantityMode.Labels && !driven)
        {
            _quantityResult = null;
            _quantityNote.IsVisible = false;
            return requested;
        }
        var probe = new LabelDataEngine(document, PromptValues(), CounterStarts(), new FixedClock(_previewTime), context with { Quantity = requested, Copies = copies });
        _quantityResult = JobPreparation.ResolveQuantity(document, CurrentJobSettings(), requested, copies, driven ? databases!.LabelCount : null, probe);
        _quantityNote.Text = _quantityResult.Note;
        _quantityNote.IsVisible = _quantityResult.Note.Length > 0;
        return _quantityResult.Quantity;
    }

    // ================= Vorschau =================

    /// <summary>
    /// Vorschau als Seite (B10, DR-110, FO-029/030): mehrere Etiketten je Seite an ihren Plätzen mit übersprungenen Plätzen,
    /// Kopien und Sätzen; Rückseite, Kopf und Fuß als eigene Seite; ein Beleg mit variabler Länge als Kopf, Rumpf und Fuß.
    /// Null = die Vorschau von Plakette 0.1 (ein Etikett, Vorderseite).
    /// </summary>
    private SKBitmap? RenderJobPreview(LabelDocument document, ResolvedLabel values, LabelDataEngine engine, int maxSide)
    {
        var setup = document.Setup;
        int dpi = setup.Dpi;
        var label = document.PrimaryLabel;
        var part = SelectedPart;
        if (part != PreviewPart.Front)
        {
            var page = part switch
            {
                PreviewPart.Back => label.FindPage(PageRole.Body, PageSide.Back),
                PreviewPart.Header => label.FindPage(PageRole.Header, PageSide.Front),
                _ => label.FindPage(PageRole.Footer, PageSide.Front),
            };
            if (page is null) return null;
            double pageScale = PreviewBitmap.ScaleFor(LabelLayout.Dots(setup.WidthMm, dpi), LabelLayout.Dots(page.HeightMm ?? setup.HeightMm, dpi), maxSide);
            return LabelRenderer.RenderPage(document, page, values, new RenderOptions { Scale = pageScale, ShowErrors = true });
        }
        var geometry = JobGeometry.For(setup);
        if (setup.VariableLength is not null) return RenderReceipt(document, values, maxSide);
        if (!geometry.IsLayout) return null;

        // Seite mit mehreren Etiketten: Plätze der Folge (übersprungen, Kopien, Sätze), Etikett je Platz
        double scale = PreviewBitmap.ScaleFor(LabelLayout.Dots(geometry.PageWidthMm, dpi), LabelLayout.Dots(geometry.PreviewHeightMm, dpi), maxSide);
        int width = Math.Max(1, (int)Math.Ceiling(LabelLayout.Dots(geometry.PageWidthMm, dpi) * scale));
        int height = Math.Max(1, (int)Math.Ceiling(LabelLayout.Dots(geometry.PreviewHeightMm, dpi) * scale));
        var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        int copies = Copies ?? 1, quantity = EffectiveQuantity;
        long perSet = (long)quantity * copies;
        int skipped = (int)Math.Clamp(_skippedBox.Value ?? 0, 0, JobSettings.MaxSkipped);
        bool reverse = setup.Print?.ReverseOrder == true;
        float dotsPerMm = (float)(Units.DotsPerMm(dpi) * scale);
        using var outline = new SKPaint { Color = new SKColor(0xB0, 0xB0, 0xB0), IsStroke = true, StrokeWidth = 1, IsAntialias = true };
        var rendered = new Dictionary<int, SKBitmap>();
        try
        {
            for (int cell = 0; cell < geometry.CellsPerPage; cell++)
            {
                long slot = (long)LabelPreviewIndex * geometry.CellsPerPage + cell - skipped;
                var (column, row) = geometry.Place(cell);
                var (x, y) = geometry.PreviewOrigin(column, row);
                var rect = SKRect.Create((float)x * dotsPerMm, (float)y * dotsPerMm, (float)setup.WidthMm * dotsPerMm, (float)setup.HeightMm * dotsPerMm);
                float rx = (float)(setup.Layout?.CornerRadiusXMm ?? 0) * dotsPerMm, ry = (float)(setup.Layout?.CornerRadiusYMm ?? 0) * dotsPerMm;
                canvas.DrawRoundRect(rect, rx, ry, outline);
                if (slot < 0 || slot >= perSet * Math.Max(1, (int)(_setsBox.Value ?? 1))) continue;
                int index = (int)(slot % perSet / copies);
                if (reverse) index = quantity - 1 - index;
                if (!rendered.TryGetValue(index, out var image))
                {
                    if (rendered.Count > 64) break;
                    image = LabelRenderer.Render(document, engine.Resolve(index), new RenderOptions { Scale = scale, ShowErrors = true });
                    rendered[index] = image;
                }
                canvas.DrawBitmap(image, rect.Left, rect.Top);
            }
            canvas.Flush();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        finally
        {
            foreach (var image in rendered.Values) image.Dispose();
        }
    }

    /// <summary>Beleg mit variabler Länge: Kopf, Rumpf und Fuß untereinander (Länge wie im ZPL, ohne Vorschübe).</summary>
    private static SKBitmap? RenderReceipt(LabelDocument document, ResolvedLabel values, int maxSide)
    {
        var setup = document.Setup;
        var label = document.PrimaryLabel;
        var pages = new[] { label.FindPage(PageRole.Header, PageSide.Front), label.MainPage, label.FindPage(PageRole.Footer, PageSide.Front) }
            .OfType<LabelPage>().ToList();
        double totalMm = pages.Sum(p => p.HeightMm ?? setup.HeightMm);
        double scale = PreviewBitmap.ScaleFor(LabelLayout.Dots(setup.WidthMm, setup.Dpi), LabelLayout.Dots(totalMm, setup.Dpi), maxSide);
        var images = pages.Select(p => LabelRenderer.RenderPage(document, p, values, new RenderOptions { Scale = scale, ShowErrors = true })).ToList();
        try
        {
            var bitmap = new SKBitmap(images.Max(i => i.Width), Math.Max(1, images.Sum(i => i.Height)), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            float y = 0;
            foreach (var image in images)
            {
                canvas.DrawBitmap(image, 0, y);
                y += image.Height;
            }
            canvas.Flush();
            return bitmap;
        }
        finally
        {
            foreach (var image in images) image.Dispose();
        }
    }

    /// <summary>Zahl der Seiten, durch die die Vorschau blättert (mehrere Etiketten je Seite); sonst null.</summary>
    private int? PreviewPages(LabelDocument document)
    {
        var geometry = JobGeometry.For(document.Setup);
        if (!geometry.IsLayout || SelectedPart != PreviewPart.Front) return null;
        long slots = (long)EffectiveQuantity * (Copies ?? 1) * Math.Max(1, (int)(_setsBox.Value ?? 1)) + (long)Math.Clamp(_skippedBox.Value ?? 0, 0, JobSettings.MaxSkipped);
        return (int)Math.Clamp((slots + geometry.CellsPerPage - 1) / geometry.CellsPerPage, 1, MaxPreviewLabels);
    }

    // ================= Rückfragen =================

    private Task<bool> Ask(string title, string text) =>
        (JobConfirm ?? ((owner, t, x) => Dialogs.ConfirmAsync(owner, t, x, warning: true)))(this, title, text);

    /// <summary>
    /// Rückfragen vor dem Senden über den gemeinsamen Druckweg (<see cref="PrintGate.ApproveAsync"/>): eigene Befehle aus einer
    /// fremden Datei (IC-596, je Fingerabdruck einmal je Sitzung), dauerhafte RFID-Sperren (IC-548), dauerhaftes Speichern im
    /// Drucker (Flash, Karte; IC-550). null = nicht senden (abgelehnt; eine Sperre durch Einstellungen kommt als Meldung).
    /// </summary>
    private async Task<PrintJob?> ConfirmJobAsync(PrintJob job)
    {
        var confirmation = new PageConfirmation(this);
        var (refusal, approved) = await PrintGate.ApproveAsync(job, confirmation, CancellationToken.None, State.Settings);
        if (refusal is null) return approved;
        if (!confirmation.Declined) State.Report(NoticeKind.Error, refusal);
        return null;
    }

    /// <summary>Die Rückfragen der Druckseite: Dialog; bestätigte eigene Befehle merkt sich der Zustand der App.</summary>
    private sealed class PageConfirmation(PrintPage page) : IPrintConfirmation
    {
        public bool Declined { get; private set; }

        public async Task<bool> ConfirmAsync(PrintConfirmationRequest request, CancellationToken ct)
        {
            string? fingerprint = request.Risk == PrintRisk.CustomCode ? request.Key : null;
            if (fingerprint is not null && page.State.IsCustomCodeTrusted(fingerprint)) return true;
            if (!await page.Ask(request.Title, request.Text))
            {
                Declined = true;
                return false;
            }
            if (fingerprint is not null) page.State.TrustCustomCode(fingerprint);
            return true;
        }
    }

    // ================= Testdruck, Store =================

    /// <summary>Testdruck (UI-101, DR-014): ein Etikett mit den Anfangswerten, Pflichtangaben nicht geprüft.</summary>
    internal async Task TestPrintAsync()
    {
        if (IsBusy || AllLabels) return;
        _testPrint = true;
        try
        {
            await PrintAsync();
        }
        finally
        {
            _testPrint = false;
            RefreshNow();
        }
    }

    /// <summary>Speichert das Etikett im Drucker (Store, DR-226 ff.); nur, wenn die Richtlinie es erlaubt.</summary>
    internal async Task StoreAsync()
    {
        if (IsBusy || AllLabels) return;
        if (!FeatureSwitches.StoreAllowed(State.Settings))
        {
            State.Report(NoticeKind.Error, JobStrings.Job_Page_StoreNotAllowed);
            return;
        }
        _storing = true;
        try
        {
            // Store in Datei wie im Druckdialog (DR-254, FO-047)
            if (PrintsToFile) await SaveZplAsync();
            else await PrintAsync();
        }
        finally
        {
            _storing = false;
        }
    }

    // ================= Druckerstatus =================

    /// <summary>
    /// Fragt den Zustand des gewählten Netzwerkdruckers ab und zeigt ihn an – Spezifikation 0.3 §4.5: mit dem Statusprotokoll
    /// seiner Sprache (ZPL: ~HS/~HQES), nie bei unbekannter bzw. noch nicht gedruckter Sprache oder einer Sprache bzw. einem
    /// Profil ohne Abfrage (dann nennt die Seite den Grund und sendet nichts).
    /// </summary>
    internal async Task QueryStatusAsync()
    {
        if (SelectedPrinter is not { } printer) return;
        if (printer.Kind != PrinterKind.Network)
        {
            _statusText.Text = JobStrings.Job_Status_NotNetwork;
            return;
        }
        if (Core.Devices.PrinterQuery.StatusRefusal(printer) is { } refusal)
        {
            _statusText.Text = refusal;
            return;
        }
        _statusText.Text = JobStrings.Job_Page_StatusQuerying;
        PrinterStatus status;
        try
        {
            status = await Core.Devices.PrinterQuery.QueryStatusAsync(printer, PrinterStatusQuery.Timeout, CancellationToken.None);
        }
        catch (IOException ex)
        {
            _statusText.Text = ex.Message;
            return;
        }
        _statusText.Text = string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Page_StatusLine, printer.Name, status.Summary);
        _statusText.SetResource(TextBlock.ForegroundProperty, status.State switch
        {
            PrinterState.Ready => "SystemFillColorSuccessBrush",
            PrinterState.Warning => "SystemFillColorCautionBrush",
            PrinterState.Error => "SystemFillColorCriticalBrush",
            _ => "TextFillColorSecondaryBrush",
        });
        Trace.TraceInformation($"Plakette: Zustand von {printer.Name}: {status.State}");
    }

    /// <summary>
    /// Spezifikation 0.3 §4.5: Der Knopf „Status“ ist gesperrt, wenn der gewählte Netzwerkdrucker nicht abgefragt werden darf
    /// (Sprache bzw. Profil ohne Abfrage, unbekannte bzw. noch nicht gedruckte Sprache); der Tooltip nennt den Grund – als
    /// Hinweis vor jedem Versuch, nicht als Meldung „es wurde nichts gesendet“.
    /// </summary>
    private void UpdateStatusButton()
    {
        string? refusal = SelectedPrinter is { Kind: PrinterKind.Network } printer ? Core.Devices.PrinterQuery.StatusUnavailableHint(printer) : null;
        _statusButton.IsEnabled = refusal is null;
        ToolTip.SetTip(_statusButton, refusal);
        ToolTip.SetShowOnDisabled(_statusButton, true);
    }

    /// <summary>Der Knopf „Status“ (Tests).</summary>
    internal Button StatusButton => _statusButton;

    /// <summary>Der Druckweg dieses Auftrags: „in Datei“ fragt nach der Datei (FO-007), sonst der gewählte Drucker.</summary>
    private bool PrintsToFile => _toFileBox.IsChecked == true;

    /// <summary>Ist der gewählte Drucker an das Etikett gebunden? Dann wählt die Seite ihn vor (OB-087, UI-429).</summary>
    private PrinterDefinition? BoundPrinter => PrinterBindings.Find((AllLabels ? State.Document : SourceDocument).Setup, State.Settings.Printers, State.Settings.DefaultPrinterId);
}
