// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Designer;

namespace Plakette.UI.Pages;

/// <summary>
/// Arbeitsfläche (B3): Zwischenablage, Format übertragen, Text direkt bearbeiten, Zoom 10–3000 %, Ansicht drehen, Lineale mit
/// Hilfslinien, Ansichtsmenü (Fang, Raster, Objektmarker), Kontextmenüs, Hinweisleiste, Mausposition und Reiter.
/// </summary>
public partial class DesignerPage
{
    private TextBox? _inline;
    private CommandPalette _palette = null!;
    private string? _inlineId;
    private int _viewAngle;

    private void InitializeCanvas()
    {
        Canvas.Command += OnCanvasCommand;
        Canvas.PanBy += delta =>
        {
            var max = new Vector(Math.Max(0, CanvasScroller.Extent.Width - CanvasScroller.Viewport.Width), Math.Max(0, CanvasScroller.Extent.Height - CanvasScroller.Viewport.Height));
            var next = CanvasScroller.Offset + delta;
            CanvasScroller.Offset = new Vector(Math.Clamp(next.X, 0, max.X), Math.Clamp(next.Y, 0, max.Y));
        };
        Canvas.PointerPosition += position => PositionText.Text = position is { } p
            ? string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Status_Position, DesignerUnits.Format(p.X, _session.Unit, CultureInfo.CurrentCulture),
                DesignerUnits.Format(p.Y, _session.Unit, CultureInfo.CurrentCulture), DesignerUnits.Symbol(_session.Unit),
                DesignerUnits.Format(_session.GridMm, _session.Unit, CultureInfo.CurrentCulture))
            : "";
        Canvas.GestureHint += hint =>
        {
            if (hint is null) UpdateHint();
            else HintText.Text = hint;
        };
        Canvas.ToolFinished += () =>
        {
            _toolbox.ArmedKind = null;
            UpdateHint();
        };
        _toolbox.Armed += _ => HintText.Text = CanvasStrings.Canvas_Hint_Tool;
        Canvas.FormatPainterFinished += () => FormatPainterButton.IsChecked = false;
        TopRuler.IsHitTestVisible = true;
        LeftRuler.IsHitTestVisible = true;
        TopRuler.PointerPressed += (_, e) => BeginGuide(top: true, e);
        LeftRuler.PointerPressed += (_, e) => BeginGuide(top: false, e);
        ToolTip.SetTip(TopRuler, CanvasStrings.Canvas_Ruler_Tip);
        ToolTip.SetTip(LeftRuler, CanvasStrings.Canvas_Ruler_Tip);
        ViewMenu.Opening += (_, _) => FillViewMenu();
        FillViewMenu();
        UndoListMenu.Opening += (_, _) => FillHistoryMenu(UndoListMenu, undo: true);
        RedoListMenu.Opening += (_, _) => FillHistoryMenu(RedoListMenu, undo: false);
        ZoomBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ApplyZoomText();
            e.Handled = true;
        };
        ZoomBox.LostFocus += (_, _) => ApplyZoomText();
        ZoomSlider.ValueChanged += (_, e) =>
        {
            if (_syncing) return;
            SetZoom(SliderToZoom(e.NewValue), null);
        };
        _palette = new CommandPalette(PageRoot, PaletteCommands);
        // Strg+K öffnet die Befehlspalette (vor allen anderen Tasten der Seite)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.K || e.KeyModifiers != PrimaryKey) return;
            _palette.Open();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        UpdateHint();
    }

    /// <summary>Die Befehlspalette (Tests).</summary>
    internal CommandPalette Palette => _palette;

    /// <summary>Stellung des Zoom-Schiebereglers (0 … 1, logarithmisch) für einen Zoom.</summary>
    internal static double ZoomToSlider(double zoom) => Math.Log(Math.Clamp(zoom, LabelCanvas.MinZoom, LabelCanvas.MaxZoom) / LabelCanvas.MinZoom) / Math.Log(LabelCanvas.MaxZoom / LabelCanvas.MinZoom);

    /// <summary>Zoom für eine Stellung des Schiebereglers.</summary>
    internal static double SliderToZoom(double value) => LabelCanvas.MinZoom * Math.Pow(LabelCanvas.MaxZoom / LabelCanvas.MinZoom, Math.Clamp(value, 0, 1));

    private void Print_Click(object? sender, RoutedEventArgs e) => _state.RequestPage("drucken");

    /// <summary>Alle Befehle des Designers für die Befehlspalette (Namen wie in Menüs und Tooltips).</summary>
    internal IReadOnlyList<PaletteCommand> PaletteCommands()
    {
        string P(string key) => (OperatingSystem.IsMacOS() ? "⌘" : CanvasStrings.Canvas_Key_Ctrl + "+") + key;
        var list = new List<PaletteCommand>
        {
            new(DesignerStrings.Designer_Command_New, P("N"), () => Ui.Run(_state, () => _state.NewAsync(), Strings.App_Command_New)),
            new(DesignerStrings.Designer_Command_Open, P("O"), () => Ui.Run(_state, () => _state.OpenAsync(), Strings.App_Command_Open)),
            new(PrinterImportStrings.PrinterImport_Picture_Title, "", () => global::Plakette.UI.Import.PictureImportUi.Start(this, _state)),
            new(DesignerStrings.Designer_Command_Save, P("S"), () => Ui.Run(_state, () => _state.SaveAsync(), Strings.App_Command_Save)),
            new(CanvasStrings.Canvas_Tabs_New, "", () => _state.NewTab()),
            new(CanvasStrings.Canvas_Tabs_OpenInTab, "", () => Ui.Run(_state, () => _state.OpenInNewTabAsync(), Strings.App_Command_Open)),
            new(CanvasStrings.Canvas_Tabs_Reload, "", () => Ui.Run(_state, () => _state.ReloadAsync(), CanvasStrings.Canvas_Tabs_Reload)),
            new(DesignerStrings.Designer_Command_Undo, P("Z"), Undo),
            new(DesignerStrings.Designer_Command_Redo, P("Y"), Redo),
            new(CanvasStrings.Canvas_Command_Cut, P("X"), () => Ui.Run(_state, CutAsync, CanvasStrings.Canvas_Command_Cut)),
            new(CanvasStrings.Canvas_Command_Copy, P("C"), () => Ui.Run(_state, CopyAsync, CanvasStrings.Canvas_Command_Copy)),
            new(CanvasStrings.Canvas_Command_Paste, P("V"), () => Ui.Run(_state, () => PasteAsync(null), CanvasStrings.Canvas_Command_Paste)),
            new(CanvasStrings.Canvas_Command_CopyFormat, P("Shift+C"), () => _session.PickFormat()),
            new(CanvasStrings.Canvas_Command_ApplyFormat, P("Shift+V"), () => _session.ApplyFormat()),
            new(CanvasStrings.Canvas_Command_CopyDocument, "", () => Ui.Run(_state, CopyDocumentAsync, CanvasStrings.Canvas_Command_CopyDocument)),
            new(DesignerStrings.Designer_Command_SelectAll, P("A"), _session.SelectAll),
            new(DesignerStrings.Designer_Command_Duplicate, P("D"), () => _session.DuplicateSelection()),
            new(DesignerStrings.Designer_Command_Delete, "Del", () => _session.DeleteSelection()),
            new(DesignerStrings.Designer_Command_Rotate, P("R"), () => _session.RotateSelection()),
            new(ArrangeStrings.Arrange_Command_Group, P("G"), () => _session.GroupSelection()),
            new(ArrangeStrings.Arrange_Command_Ungroup, P("Shift+G"), () => _session.UngroupSelection()),
            new(ArrangeStrings.Arrange_Command_Front, P("PgUp"), () => _session.BringToFront()),
            new(DesignerStrings.Designer_Command_Forward, "PgUp", () => _session.MoveInOrder(true)),
            new(DesignerStrings.Designer_Command_Backward, "PgDn", () => _session.MoveInOrder(false)),
            new(ArrangeStrings.Arrange_Command_Back, P("PgDn"), () => _session.SendToBack()),
            new(ArrangeStrings.Arrange_Command_Lock + " / " + ArrangeStrings.Arrange_Command_Unlock, P("L"), () => _session.ToggleLocked()),
            new(ArrangeStrings.Arrange_Command_DistributeH, "", () => _session.Distribute(DistributeMode.Horizontal, false)),
            new(ArrangeStrings.Arrange_Command_DistributeV, "", () => _session.Distribute(DistributeMode.Vertical, false)),
            new(ArrangeStrings.Arrange_Command_NewLayer, "", () => _session.AddLayer()),
            new(ArrangeStrings.Arrange_Command_ShowAll, "", () => _session.ShowAllLayers()),
            new(ArrangeStrings.Arrange_Command_UnlockAll, "", () => _session.UnlockAllLayers()),
            new(CanvasStrings.Canvas_Command_EditText, "F2", StartInlineEdit),
            new(CanvasStrings.Canvas_Command_Properties, "F4", () => ShowProperties()),
            new(CanvasStrings.Canvas_Command_ZoomIn, P("+"), () => SetZoom(Canvas.Zoom * LabelCanvas.StepFactor, null)),
            new(CanvasStrings.Canvas_Command_ZoomOut, P("−"), () => SetZoom(Canvas.Zoom / LabelCanvas.StepFactor, null)),
            new(CanvasStrings.Canvas_Command_FitTip, P("0"), Fit),
            new(CanvasStrings.Canvas_Command_FitObjects, "", FitObjects),
            new(CanvasStrings.Canvas_Command_RotateView, "", RotateView),
            new(CanvasStrings.Canvas_View_ClearGuides, "", () => { _session.Guides.Clear(); _session.SaveGuides(); Canvas.InvalidateOverlay(); }),
            new(CanvasStrings.Canvas_Command_Print, P("P"), () => _state.RequestPage("drucken")),
        };
        foreach (var (header, mode) in AlignModes)
        {
            list.Add(new PaletteCommand(DesignerStrings.Designer_Command_Align + ": " + header, "", () => _session.Align(mode)));
            list.Add(new PaletteCommand(DesignerStrings.Designer_Command_Align + " (" + ArrangeStrings.Arrange_Command_ToLabel + "): " + header, "", () => _session.Align(mode, toLabel: true)));
        }
        foreach (var (kind, _) in Toolbox.Kinds)
            list.Add(new PaletteCommand(CanvasStrings.Canvas_Menu_NewObject + ": " + Toolbox.KindLabel(kind), "", () => Insert(kind)));
        // B13: Exportieren
        list.AddRange(ExportPaletteCommands());
        return list;
    }

    private void OnTabsChanged()
    {
        _tabs.Rebuild();
        _pageTabs.Rebuild();
    }

    // ================= Befehle der Fläche =================

    private void OnCanvasCommand(CanvasCommand command)
    {
        switch (command)
        {
            case CanvasCommand.Copy: Ui.Run(_state, CopyAsync, CanvasStrings.Canvas_Command_Copy); break;
            case CanvasCommand.Cut: Ui.Run(_state, CutAsync, CanvasStrings.Canvas_Command_Cut); break;
            case CanvasCommand.Paste: Ui.Run(_state, () => PasteAsync(Canvas.LastPointerMm), CanvasStrings.Canvas_Command_Paste); break;
            case CanvasCommand.CopyFormat: _session.PickFormat(); UpdateHint(); break;
            case CanvasCommand.ApplyFormat: _session.ApplyFormat(); break;
            case CanvasCommand.InlineEdit: StartInlineEdit(); break;
            case CanvasCommand.EditContent: EditContent(Canvas.EditPoint); break;
            case CanvasCommand.Properties: ShowProperties(); break;
            case CanvasCommand.ToggleProperties: ToggleProperties(); break;
            case CanvasCommand.ZoomIn: SetZoom(Canvas.Zoom * LabelCanvas.StepFactor, null); break;
            case CanvasCommand.ZoomOut: SetZoom(Canvas.Zoom / LabelCanvas.StepFactor, null); break;
            case CanvasCommand.ZoomFit: Fit(); break;
        }
    }

    // ================= Zwischenablage =================

    private void Cut_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, CutAsync, CanvasStrings.Canvas_Command_Cut);

    private void Copy_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, CopyAsync, CanvasStrings.Canvas_Command_Copy);

    private void Paste_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, () => PasteAsync(null), CanvasStrings.Canvas_Command_Paste);

    /// <summary>Kopiert die Auswahl (eigenes Format und als Text die Inhalte der Texte).</summary>
    internal async Task CopyAsync()
    {
        if (_session.CopySelection() is not { } items) return;
        await Clipboard.SetAsync(new ClipboardContent(Items: items, Text: PlainText(_session.TopmostOfSelection())));
    }

    /// <summary>Schneidet die Auswahl aus.</summary>
    internal async Task CutAsync()
    {
        string? text = PlainText(_session.TopmostOfSelection());
        if (_session.CutSelection() is not { } items) return;
        await Clipboard.SetAsync(new ClipboardContent(Items: items, Text: text));
    }

    /// <summary>Kopiert eine Ebene mit ihren Objekten (Einfügen legt eine neue Ebene an).</summary>
    private async Task CopyLayerAsync(Layer layer)
    {
        if (_session.CopyLayer(layer) is { } items) await Clipboard.SetAsync(new ClipboardContent(Items: items));
    }

    /// <summary>Kopiert das ganze Etikett (Datei) in die Zwischenablage (UI-541).</summary>
    internal Task CopyDocumentAsync() => Clipboard.SetAsync(new ClipboardContent(Document: _session.CopyDocument(), Text: null));

    private static string? PlainText(IEnumerable<LabelItem> items)
    {
        var lines = items.Select(i => i switch { TextItemBase t => t.Content, BarcodeItem b => b.Content, _ => null }).OfType<string>().ToList();
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Fügt ein: eigene Objekte, ein ganzes Etikett (in einem neuen Reiter), ein Bild (eingebettetes Bildobjekt), HTML oder
    /// Text (Textobjekt). Mit <paramref name="at"/> (mm) an dieser Stelle, sonst an der alten bzw. mitten.
    /// </summary>
    internal async Task PasteAsync((double X, double Y)? at)
    {
        var content = await Clipboard.GetAsync();
        if (content.Items is { } items) _session.PasteItems(items, at);
        else if (content.Document is { } document)
        {
            LabelDocument pasted;
            try { pasted = LabelFile.Deserialize(document); }
            catch (LabelFileException ex)
            {
                _state.Report(NoticeKind.Error, ex.Message);
                return;
            }
            _state.NewTab();
            _state.ReplaceDocument(pasted);
        }
        else if (content.Image is { } image) _session.PasteImage(image, at);
        else if (!string.IsNullOrEmpty(content.Html) && string.IsNullOrEmpty(content.Text)) _session.PasteHtml(content.Html, at);
        else if (!string.IsNullOrEmpty(content.Text)) _session.PasteText(content.Text, at);
        else _state.Report(NoticeKind.Info, CanvasStrings.Canvas_Paste_Nothing);
        Canvas.Focus();
    }

    // ================= Format übertragen =================

    private void FormatPainter_Click(object? sender, RoutedEventArgs e)
    {
        bool on = FormatPainterButton.IsChecked == true;
        if (on && _session.PickFormat() is null && _state.View.Format is null)
        {
            // Ohne Vorlage kein Pinsel: erst ein Objekt wählen
            FormatPainterButton.IsChecked = false;
            _state.Report(NoticeKind.Info, CanvasStrings.Canvas_FormatPainter_PickFirst);
            return;
        }
        Canvas.FormatPainterArmed = on;
        HintText.Text = on ? CanvasStrings.Canvas_Hint_FormatPainter : HintText.Text;
        if (!on) UpdateHint();
        Canvas.Focus();
    }

    // ================= Text direkt bearbeiten =================

    /// <summary>Das Eingabefeld auf der Fläche (Tests), sonst null.</summary>
    internal TextBox? InlineEditor => _inline;

    /// <summary>
    /// Den Inhalt des gewählten Objekts bearbeiten (Doppelklick auf der Fläche oder in der Objektliste): Text, Textfeld und
    /// Bogentext direkt auf der Fläche (mit <paramref name="at"/> steht der Cursor an der Klickstelle, sonst am Ende),
    /// formatierter Text im Editor, alles andere in den Eigenschaften mit dem Inhaltsfeld (bzw. dem ersten Feld).
    /// </summary>
    internal void EditContent(Point? at = null)
    {
        if (_session.SingleItem is not { } item) return;
        bool locked = _session.IsLocked(item);
        if (!locked && DesignerSession.CanEditInline(item)) BeginInlineEdit(at ?? new Point(double.NaN, double.NaN));
        else if (!locked && item is RichTextItem rich && _panel.EditRichText is { } edit) edit(rich);
        else ShowProperties(focusContent: true);
    }

    /// <summary>
    /// Doppelklick in der Objektliste: ein Objekt bearbeitet den Inhalt wie auf der Fläche (Cursor am Ende), eine Gruppe
    /// wird betreten, eine Ebene zeigt ihre Eigenschaften.
    /// </summary>
    private void OnTreeActivated(object tag)
    {
        if (tag is Layer layer)
        {
            _session.SelectLayer(layer);
            ShowProperties();
        }
        else if (tag is string id && _session.Find(id)?.Item is { } item)
        {
            if (item is GroupItem group)
            {
                _session.EnterGroup(group);
                return;
            }
            _session.Select([item.Id]);
            EditContent();
        }
    }

    /// <summary>
    /// Text direkt auf der Fläche bearbeiten (F2, Doppelklick): ein Eingabefeld über dem Objekt; Eingabe übernimmt
    /// (Umschalt+Eingabe: neue Zeile), Esc und Klick daneben beenden die Bearbeitung. Ohne <paramref name="caretAt"/>
    /// (F2) ist der ganze Text gewählt; mit einem Punkt der Fläche steht der Cursor dort (NaN: am Ende).
    /// </summary>
    internal void StartInlineEdit() => BeginInlineEdit(null);

    private void BeginInlineEdit(Point? caretAt)
    {
        if (_session.SingleItem is not TextItemBase text || _session.IsLocked(text) || _session.Analysis.For(text) is not { } info) return;
        CancelInlineEdit();
        var rect = Canvas.ToScreen(info.BoundsMm);
        var box = new TextBox
        {
            Text = text.Content,
            AcceptsReturn = true,
            PlaceholderText = CanvasStrings.Canvas_Inline_Placeholder,
            MinWidth = Math.Max(80, rect.Width + 8),
            MinHeight = Math.Max(28, rect.Height + 6),
            FontSize = Math.Clamp(text.FontHeightMm * Canvas.PixelsPerMm * 0.7, 11, 48),
            Padding = new Thickness(4, 2),
        };
        Avalonia.Automation.AutomationProperties.SetName(box, CanvasStrings.Canvas_Inline_Name);
        // Vor dem Textfeld (es nimmt Eingabe sonst als neue Zeile)
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && (e.KeyModifiers & KeyModifiers.Shift) == 0)
            {
                FinishInlineEdit(commit: true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                FinishInlineEdit(commit: true);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        box.LostFocus += (_, _) => FinishInlineEdit(commit: true);
        _inline = box;
        _inlineId = text.Id;
        PlaceInlineEdit();
        OverlayLayer.Children.Add(box);
        HintText.Text = CanvasStrings.Canvas_Hint_Inline;
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            if (caretAt is not { } point) box.SelectAll();
            else
            {
                int caret = CaretAt(box, point) ?? box.Text?.Length ?? 0;
                box.SelectionStart = box.SelectionEnd = box.CaretIndex = caret;
            }
        });
    }

    /// <summary>Legt das Eingabefeld über sein Objekt – auch wenn die Fläche während der Bearbeitung eine andere Größe bekommt.</summary>
    private void PlaceInlineEdit()
    {
        if (_inline is not { } box || _session.Find(_inlineId)?.Item is not { } item || _session.Analysis.For(item) is not { } info) return;
        var rect = Canvas.ToScreen(info.BoundsMm);
        Avalonia.Controls.Canvas.SetLeft(box, rect.X - 4);
        Avalonia.Controls.Canvas.SetTop(box, rect.Y - 3);
    }

    /// <summary>Zeichenposition im Eingabefeld unter dem Punkt <paramref name="point"/> der Fläche; null, wenn keine.</summary>
    private int? CaretAt(TextBox box, Point point)
    {
        if (double.IsNaN(point.X) || double.IsNaN(point.Y)) return null;
        box.UpdateLayout();
        if (box.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault() is not { } presenter) return null;
        if (Canvas.TranslatePoint(point, presenter) is not { } inside) return null;
        var hit = presenter.TextLayout.HitTestPoint(inside);
        return Math.Clamp(hit.TextPosition + (hit.IsTrailing ? 1 : 0), 0, box.Text?.Length ?? 0);
    }

    /// <summary>Beendet die Bearbeitung auf der Fläche; mit <paramref name="commit"/> wird der Text ein Schritt „Textinhalt setzen“.</summary>
    internal void FinishInlineEdit(bool commit)
    {
        if (_inline is not { } box) return;
        _inline = null;
        string? id = _inlineId;
        _inlineId = null;
        OverlayLayer.Children.Remove(box);
        if (commit && _session.Find(id)?.Item is TextItemBase text) _session.SetTextContent(text, box.Text ?? "");
        Canvas.Focus();
        UpdateHint();
        FitAfterEdit();
    }

    /// <summary>
    /// Holt das Einpassen nach, das während der Bearbeitung auf der Fläche ausgefallen ist – nicht mitten in einem Zug mit
    /// der Maus (der Klick, der die Bearbeitung beendet, kann schon das nächste Objekt anfassen), dann beim Loslassen.
    /// </summary>
    private void FitAfterEdit()
    {
        if (!_fitPending) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_fitPending && _inline is null && !Canvas.IsPointerBusy) FitIfPossible();
        });
    }

    private void CancelInlineEdit()
    {
        if (_inline is null) return;
        OverlayLayer.Children.Remove(_inline);
        _inline = null;
        _inlineId = null;
    }

    // ================= Eigenschaften =================

    /// <summary>
    /// Eigenschaften zeigen (Eingabe, Kontextmenü, Doppelklick auf Objekte ohne Bearbeitung auf der Fläche): rechts
    /// einblenden und das erste Feld fokussieren – mit <paramref name="focusContent"/> das Inhaltsfeld, falls es eins gibt.
    /// </summary>
    internal void ShowProperties(bool focusContent = false)
    {
        if (!PropertyScroller.IsVisible) ToggleProperties();
        PropertyScroller.Offset = default;
        Dispatcher.UIThread.Post(() =>
        {
            var box = (focusContent ? _panel.ContentField?.TextBox : null) ?? _panel.Fields.OfType<TextBoxField>().FirstOrDefault()?.TextBox;
            if (box is null) return;
            box.Focus();
            if (focusContent && ReferenceEquals(box, _panel.ContentField?.TextBox))
            {
                box.BringIntoView();
                box.SelectAll();
            }
        });
    }

    /// <summary>F4: Eigenschaften ein- bzw. ausblenden (die Fläche wird breiter).</summary>
    internal void ToggleProperties()
    {
        bool show = !PropertyScroller.IsVisible;
        PropertyScroller.IsVisible = show;
        BodyGrid.ColumnDefinitions[4].Width = show ? new GridLength(256) : new GridLength(0);
        BodyGrid.ColumnDefinitions[3].Width = show ? new GridLength(8) : new GridLength(0);
    }

    // ================= Zoom =================

    /// <summary>Text eines Zooms („125 %“).</summary>
    private static string ZoomText(double zoom) =>
        string.Format(CultureInfo.CurrentCulture, DesignerStrings.Designer_Zoom_Percent, (int)Math.Round(zoom * 100));

    private void Zoom_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing || ZoomBox.SelectedItem is not ComboBoxItem { Tag: double zoom }) return;
        SetZoom(zoom, null);
    }

    /// <summary>Eine getippte Zahl im Zoomfeld übernehmen (10 … 3000, mit oder ohne „%“).</summary>
    private void ApplyZoomText()
    {
        if (_syncing) return;
        var text = (ZoomBox.Text ?? "").Replace("%", "", StringComparison.Ordinal).Trim();
        if (DesignerUnits.TryParseNumber(text, CultureInfo.CurrentCulture, out var percent) && percent > 0) SetZoom(percent / 100, null);
        else SyncZoomBox();
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => SetZoom(Canvas.Zoom * LabelCanvas.StepFactor, null);

    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => SetZoom(Canvas.Zoom / LabelCanvas.StepFactor, null);

    private void Fit_Click(object? sender, RoutedEventArgs e) => Fit();

    /// <summary>Das ganze Etikett in die Fläche einpassen (Strg+0, auch beim Öffnen).</summary>
    internal void Fit()
    {
        _fitPending = false;
        SetZoom(Canvas.FitZoom(Viewport()), null);
        CanvasScroller.Offset = default;
        // Eingepasst bleibt eingepasst: wächst die Fläche danach (Fenster wird erst nach dem ersten Layout groß, z. B. unter
        // Linux beim Maximieren durch den Fenstermanager), passt Plakette erneut ein – bis jemand den Zoom selbst wählt
        _autoFit = true;
        _fitArea = CanvasScroller.Bounds.Size;
        _fitFooter = FooterHeight;
    }

    // Fläche und Fußzeilen des Hauptfensters beim letzten Einpassen
    private Size _fitArea;
    private double _fitFooter;

    private double FooterHeight => (_window as MainWindow)?.FooterHeight ?? 0;

    /// <summary>
    /// Hat sich die Fläche seit dem letzten Einpassen wirklich geändert? Eine Meldung, die unten erscheint, nimmt nur für
    /// ein paar Sekunden Höhe weg – der Zoom soll deswegen nicht springen. Größer als beim Einpassen zählt immer (es war
    /// eingepasst, solange eine Meldung zu sehen war).
    /// </summary>
    private bool AreaChanged()
    {
        var area = CanvasScroller.Bounds.Size;
        return Math.Abs(area.Width - _fitArea.Width) >= 1 || area.Height >= _fitArea.Height + 1
            || Math.Abs(area.Height + FooterHeight - _fitArea.Height - _fitFooter) >= 1;
    }

    /// <summary>Alle Objekte in die Fläche einpassen (UI-152) und dorthin rollen.</summary>
    internal void FitObjects()
    {
        var items = _session.Analysis.Items.Where(i => i.Depth == 0).Select(i => i.BoundsMm).ToList();
        if (items.Count == 0)
        {
            Fit();
            return;
        }
        var area = RectMm.Union(items);
        SetZoom(LabelCanvas.FitZoom(Viewport(), area), null);
        CanvasScroller.UpdateLayout();
        var target = Canvas.ToScreen(area);
        CanvasScroller.Offset = new Vector(Math.Max(0, target.X - LabelCanvas.Pad), Math.Max(0, target.Y - LabelCanvas.Pad));
    }

    private Size Viewport()
    {
        var viewport = CanvasScroller.Viewport;
        if (viewport.Width <= 0 || viewport.Height <= 0) viewport = CanvasScroller.Bounds.Size;
        return _viewAngle % 180 == 0 ? viewport : new Size(viewport.Height, viewport.Width);
    }

    private void FitIfPossible()
    {
        if (CanvasScroller.Bounds.Width > 0 && CanvasScroller.Bounds.Height > 0) Fit();
    }

    /// <summary>Zoom setzen (10 … 3000 %); mit <paramref name="anchor"/> (Flächenkoordinaten) bleibt dieser Punkt unter der Maus.</summary>
    internal void SetZoom(double zoom, Point? anchor)
    {
        // Ein gewählter Zoom gilt; ein noch ausstehendes Einpassen (neues Etikett, Fläche ändert die Größe) entfällt
        _fitPending = false;
        _autoFit = false;
        CancelInlineEdit();
        double oldZoom = Canvas.Zoom;
        var oldOrigin = Canvas.LabelOrigin;
        var oldOffset = CanvasScroller.Offset;
        Canvas.Zoom = zoom;
        SyncZoomBox();
        if (anchor is { } at && oldZoom != Canvas.Zoom && _viewAngle == 0)
        {
            CanvasScroller.UpdateLayout();
            double ratio = Canvas.Zoom / oldZoom;
            var origin = Canvas.LabelOrigin;
            var viewportPoint = at - oldOffset;
            var target = new Point(origin.X + (at.X - oldOrigin.X) * ratio, origin.Y + (at.Y - oldOrigin.Y) * ratio);
            CanvasScroller.Offset = new Vector(Math.Max(0, target.X - viewportPoint.X), Math.Max(0, target.Y - viewportPoint.Y));
        }
        UpdateRulers();
    }

    private void SyncZoomBox()
    {
        _syncing = true;
        try
        {
            ZoomBox.SelectedItem = ZoomBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is double z && Math.Abs(z - Canvas.Zoom) < 1e-9);
            ZoomBox.Text = ZoomText(Canvas.Zoom);
            ZoomSlider.Value = ZoomToSlider(Canvas.Zoom);
        }
        finally { _syncing = false; }
    }

    // ================= Ansicht drehen, Lineale, Hilfslinien =================

    /// <summary>Dreht die Ansicht um 90° im Uhrzeigersinn (Fläche und Lineale; der Druck bleibt unverändert).</summary>
    internal void RotateView()
    {
        CancelInlineEdit();
        _viewAngle = (_viewAngle + 90) % 360;
        ViewRotation.LayoutTransform = _viewAngle == 0 ? null : new RotateTransform(_viewAngle);
        CanvasScroller.UpdateLayout();
        UpdateRulers();
    }

    /// <summary>Drehung der Ansicht in Grad (Tests).</summary>
    internal int ViewAngle => _viewAngle;

    private void UpdateRulers()
    {
        var (width, height) = Canvas.LabelSizeMm;
        var unit = _session.Unit;
        var selection = _session.SelectedItems.Select(i => _session.Analysis.For(i)?.BoundsMm).OfType<RectMm>().ToList();
        var marked = selection.Count == 0 ? (RectMm?)null : RectMm.Union(selection);
        // Welche Achse des Etiketts zeigt das Lineal und in welche Richtung (Ansicht gedreht)?
        bool topShowsX = _viewAngle % 180 == 0;
        bool topReversed = _viewAngle is 90 or 180, leftReversed = _viewAngle is 180 or 270;
        if (Canvas.TranslatePoint(Canvas.LabelOrigin, TopRuler) is { } top)
            TopRuler.Update(top.X, Canvas.PixelsPerMm, topShowsX ? width : height, unit, topReversed,
                marked is { } m1 ? (topShowsX ? (m1.X, m1.Right) : (m1.Y, m1.Bottom)) : null);
        if (Canvas.TranslatePoint(Canvas.LabelOrigin, LeftRuler) is { } left)
            LeftRuler.Update(left.Y, Canvas.PixelsPerMm, topShowsX ? height : width, unit, leftReversed,
                marked is { } m2 ? (topShowsX ? (m2.Y, m2.Bottom) : (m2.X, m2.Right)) : null);
    }

    /// <summary>Aus dem Lineal ziehen: eine neue Hilfslinie (oben: waagerecht, links: senkrecht – bei gedrehter Ansicht umgekehrt).</summary>
    private void BeginGuide(bool top, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        bool horizontal = top ^ (_viewAngle % 180 != 0);
        Canvas.BeginGuide(horizontal, e.Pointer, e.GetPosition(Canvas));
        e.Handled = true;
    }

    // ================= Menüs =================

    private void FillViewMenu()
    {
        var view = _state.View;
        ViewMenu.Items.Clear();
        MenuItem Radio(string header, SnapMode mode)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "snap", IsChecked = view.Snap == mode };
            item.Click += (_, _) => view.Snap = mode;
            return item;
        }
        MenuItem Check(string header, bool value, Action<bool> set)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = value };
            item.Click += (_, _) =>
            {
                set(!value);
                view.Notify();
                Canvas.InvalidateLabel();
            };
            return item;
        }
        var snap = new MenuItem { Header = CanvasStrings.Canvas_View_Snap };
        snap.Items.Add(Radio(CanvasStrings.Canvas_Snap_Objects, SnapMode.Objects));
        snap.Items.Add(Radio(CanvasStrings.Canvas_Snap_Grid, SnapMode.Grid));
        snap.Items.Add(Radio(CanvasStrings.Canvas_Snap_None, SnapMode.None));
        snap.Items.Add(new Separator());
        snap.Items.Add(Check(CanvasStrings.Canvas_View_ShowGrid, _state.Settings.ShowGrid, v => _state.UpdateSettings(s => s with { ShowGrid = v })));
        ViewMenu.Items.Add(snap);
        var markers = new MenuItem { Header = CanvasStrings.Canvas_View_Markers };
        markers.Items.Add(Check(CanvasStrings.Canvas_Markers_Name, view.ShowNames, v => view.ShowNames = v));
        markers.Items.Add(Check(CanvasStrings.Canvas_Markers_PrinterElement, view.ShowPrinterElements, v => view.ShowPrinterElements = v));
        markers.Items.Add(Check(CanvasStrings.Canvas_Markers_Events, view.ShowEvents, v => view.ShowEvents = v));
        markers.Items.Add(Check(CanvasStrings.Canvas_Markers_DataSource, view.ShowDataSources, v => view.ShowDataSources = v));
        markers.Items.Add(Check(CanvasStrings.Canvas_Markers_Counter, view.ShowCounters, v => view.ShowCounters = v));
        markers.Items.Add(Check(CanvasStrings.Canvas_Markers_Locked, view.ShowLocked, v => view.ShowLocked = v));
        ViewMenu.Items.Add(markers);
        ViewMenu.Items.Add(Check(CanvasStrings.Canvas_View_PartialFrame, view.PartialFrame, v => view.PartialFrame = v));
        ViewMenu.Items.Add(Check(CanvasStrings.Canvas_View_PrintArea, view.ShowPrintArea, v => view.ShowPrintArea = v));
        ViewMenu.Items.Add(Check(CanvasStrings.Canvas_View_PixelView, view.PixelView, v => view.PixelView = v));
        ViewMenu.Items.Add(Check(CanvasStrings.Canvas_View_ToolboxLabels, view.ToolboxLabels, v => _toolbox.ShowLabels(v)));
        ViewMenu.Items.Add(new Separator());
        ViewMenu.Items.Add(Entry(CanvasStrings.Canvas_Command_FitObjects, FitObjects));
        ViewMenu.Items.Add(Entry(CanvasStrings.Canvas_Command_RotateView, RotateView));
        ViewMenu.Items.Add(Entry(CanvasStrings.Canvas_View_ClearGuides, () =>
        {
            _session.Guides.Clear();
            _session.SaveGuides();
            Canvas.InvalidateOverlay();
        }, _session.Guides.Count > 0));
        ViewMenu.Items.Add(Entry(CanvasStrings.Canvas_Command_CopyDocument, () => Ui.Run(_state, CopyDocumentAsync, CanvasStrings.Canvas_Command_CopyDocument)));
    }

    private void FillHistoryMenu(MenuFlyout menu, bool undo)
    {
        menu.Items.Clear();
        var steps = undo ? _session.History.UndoDescriptions : _session.History.RedoDescriptions;
        for (int i = 0; i < Math.Min(steps.Count, 30); i++)
        {
            int count = i + 1;
            menu.Items.Add(Entry(steps[i], () =>
            {
                FocusCanvasIfEditing();
                if (undo) _session.Undo(count);
                else _session.Redo(count);
            }));
        }
    }

    /// <summary>Kontextmenü der Fläche: auf Objekten die Objektbefehle, im Leeren Einfügen, Ausrichten am Raster, Marker, Zoom.</summary>
    private void Canvas_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        CanvasMenu().Open(Canvas);
    }

    /// <summary>Das Kontextmenü der Fläche für die jetzige Auswahl (Tests: ohne es zu öffnen).</summary>
    internal ContextMenu CanvasMenu()
    {
        var menu = new ContextMenu();
        if (_session.Selection.Count > 0) FillObjectMenu(menu.Items);
        else
        {
            // Ohne Auswahl gibt es nichts zu kopieren: die Einträge stehen ausgegraut da (UI-570 … UI-573)
            menu.Items.Add(Entry(CanvasStrings.Canvas_Command_Copy, () => { }, false, Primary("C")));
            menu.Items.Add(Entry(CanvasStrings.Canvas_Command_Cut, () => { }, false, Primary("X")));
            menu.Items.Add(Entry(CanvasStrings.Canvas_Command_Paste, () => Ui.Run(_state, () => PasteAsync(Canvas.ContextPointMm), CanvasStrings.Canvas_Command_Paste),
                true, Primary("V")));
            menu.Items.Add(Entry(DesignerStrings.Designer_Command_Delete, () => { }, false, "Delete"));
            var insert = new MenuItem { Header = CanvasStrings.Canvas_Menu_NewObject };
            foreach (var (kind, _) in Toolbox.Kinds)
                insert.Items.Add(Entry(Toolbox.KindLabel(kind), () =>
                {
                    if (Toolbox.NeedsDialog(kind) || Canvas.ContextPointMm is not { } at) Insert(kind);
                    else if (NewItem(kind) is { } item) _session.InsertAt(item, at.X, at.Y);
                }));
            menu.Items.Add(insert);
            menu.Items.Add(Entry(DesignerStrings.Designer_Command_SelectAll, _session.SelectAll, _session.Items.Count > 0, Primary("A")));
            menu.Items.Add(new Separator());
            FillViewMenu();
            foreach (var entry in ViewMenu.Items.OfType<MenuItem>().Take(2).ToList())
            {
                ViewMenu.Items.Remove(entry);
                menu.Items.Add(entry);
            }
            var zoom = new MenuItem { Header = DesignerStrings.Designer_Zoom };
            zoom.Items.Add(Entry(CanvasStrings.Canvas_Command_FitTip, Fit, true, Primary("0")));
            zoom.Items.Add(Entry(CanvasStrings.Canvas_Command_FitObjects, FitObjects));
            menu.Items.Add(zoom);
            if (_session.Layers.Count > 0 || _session.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Entry(ArrangeStrings.Arrange_Command_NewLayer, () => _session.AddLayer()));
            }
            // B11: Etiketteigenschaften (UI-569)
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry(CatalogStrings.Catalog_Command_PropertiesMenu, () => ShowLabelProperties(null)));
        }
        return menu;
    }

    // ================= Hinweisleiste =================

    /// <summary>Hinweis unter der Fläche je nach Auswahl (UI-526 … UI-532).</summary>
    private void UpdateHint()
    {
        if (Canvas.Tool is not null)
        {
            HintText.Text = CanvasStrings.Canvas_Hint_Tool;
            return;
        }
        if (Canvas.FormatPainterArmed)
        {
            HintText.Text = CanvasStrings.Canvas_Hint_FormatPainter;
            return;
        }
        var single = _session.SingleItem;
        HintText.Text = _session.Selection.Count == 0 ? CanvasStrings.Canvas_Hint_Nothing
            : single is not null && DesignerSession.CanEditInline(single) ? CanvasStrings.Canvas_Hint_Text
            : single is GroupItem ? CanvasStrings.Canvas_Hint_Group
            : CanvasStrings.Canvas_Hint_Selected;
    }

    /// <summary>Der Text der Hinweisleiste (Tests).</summary>
    internal string? Hint => HintText.Text;
}
