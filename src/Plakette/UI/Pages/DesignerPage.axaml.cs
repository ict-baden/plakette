// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Designer;
using Plakette.UI.Options;

namespace Plakette.UI.Pages;

/// <summary>
/// Designer (Spezifikation §9.3): Reiter der offenen Dateien, Befehlsleiste, links Werkzeugkasten, Objektbaum und
/// Variablen, in der Mitte die Arbeitsfläche mit Linealen und Seitenleiste, rechts die Eigenschaften der Auswahl.
/// Rückgängig/Wiederholen kommen auch über die Tastenkürzel des Hauptfensters (<see cref="AppState.UndoRequested"/>,
/// <see cref="AppState.RedoRequested"/>). Ebenen und Anordnung (B2) stehen in <c>Designer/Arrange/DesignerPage.Arrange.cs</c>,
/// Arbeitsfläche, Zwischenablage, Ansicht und Reiter (B3) in <c>Designer/Canvas/DesignerPage.Canvas.cs</c>.
/// </summary>
public partial class DesignerPage : UserControl, IPage
{
    private readonly AppState _state = null!;
    private readonly DesignerSession _session = null!;
    private readonly PropertyPanel _panel = null!;
    private readonly ObjectTree _tree = null!;
    private readonly Toolbox _toolbox = null!;
    private readonly DocumentTabs _tabs = null!;
    private readonly PageTabs _pageTabs = null!;
    private bool _shown, _fitPending = true, _autoFit, _syncing;
    private string _variableSignature = "";
    private Window? _window;
    private Core.Data.Databases.SavedDataSourceEntry? _pendingDataSource;

    static DesignerPage()
    {
        // Vor den Tastenkürzeln des Hauptfensters (dessen Tunnel-Handler am Fenster): Klassen-Handler laufen je Element
        // vor den Handlern der Instanz. So speichert/druckt Strg+S/P den Wert, der gerade im Eingabefeld steht.
        KeyDownEvent.AddClassHandler<TopLevel>(OnTopLevelKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Für den XAML-Vorschauer.</summary>
    public DesignerPage() => InitializeComponent();

    internal DesignerPage(AppState state, IClock? clock = null)
    {
        InitializeComponent();
        _state = state;
        _session = new DesignerSession(state, clock);
        Canvas.Session = _session;
        _panel = new PropertyPanel(_session)
        {
            LoadImage = image => Ui.Run(_state, () => LoadImageAsync(image), DesignerStrings.Designer_Props_LoadImage),
            // B7: Dateidialoge, Zwischenablage und Bild-Editor der Bildseite (DesignerPage.Images.cs)
            ImageRequest = (kind, image) => Ui.Run(_state, () => HandleImageRequestAsync(kind, image), DesignerStrings.Designer_Props_LoadImage),
        };
        PropertyHost.Content = _panel;
        // B5: Schrift in den Drucker laden, Strg+B/I/U für Texte
        _panel.DownloadFont = text => Ui.Run(_state, () => FontDownloadDialog.ShowAsync(this, _state, _session, text), TextStrings.Text_Props_DownloadFont);
        KeyDown += (_, e) => TextShortcuts.OnKeyDown(_session, e);
        // Objektarten von B4 (Designer/Objects/DesignerPage.Objects.cs)
        AttachObjects();
        AttachSymbols();
        // Datenquellen von B8 (Designer/Data/DesignerPage.Data.cs)
        SetUpDataSources();
        // Export und Austausch von B13 (UI/Export/DesignerPage.Export.cs)
        SetUpExport();
        _tree = new ObjectTree(_session, ObjectList);
        _tree.Activated += OnTreeActivated;
        _toolbox = new Toolbox(_session, () => Canvas, Insert) { Create = NewItem };
        ToolboxHost.Content = _toolbox;
        _tabs = new DocumentTabs(state, (task, title) => Ui.Run(_state, task, title));
        TabsHost.Content = _tabs;
        _pageTabs = new PageTabs(_session);
        PageTabsHost.Content = _pageTabs;
        Clipboard = new SystemClipboard(() => TopLevel.GetTopLevel(this)?.Clipboard);

        foreach (var zoom in LabelCanvas.ZoomLevels)
            ZoomBox.Items.Add(new ComboBoxItem { Content = ZoomText(zoom), Tag = zoom });
        SyncZoomBox();
        NoVariablesText.Text = string.Format(CultureInfo.CurrentCulture, DesignerStrings.Designer_Variables_Empty,
            Core.Data.Template.Placeholder(DesignerStrings.Designer_Props_Name));

        // „Alle Etiketten“: Die Seite Drucken wählt das Etikett vor, das der Designer zeigt
        state.DesignerLabel = () => _session.ShownLabelIndex;

        _session.Edited += OnEdited;
        _session.Replaced += OnReplaced;
        _session.Switched += () => _fitPending = true;
        _session.SelectionChanged += OnSelectionChanged;
        _session.HistoryChanged += UpdateCommands;
        _session.PageChanged += () => _fitPending = true;
        // B18: zuletzt benutzter Stil wird Vorgabe, Trenner merken ihre Lage
        _session.RememberStyles();
        Options.PanelMemory.Attach(this, state, BodyGrid, SideGrid, [LeftSplitter, RightSplitter, SideSplitter]);
        // Abos am Zustand nur, solange die Seite im Baum hängt (verborgene Seiten sind gelöst); beim Anhängen holen
        // Etikett und Einstellungen nach, was sie inzwischen verpasst haben
        var seen = state.Settings;
        this.WhileAttached(() =>
        {
            state.SettingsChanged += OnSettingsChanged;
            state.UndoRequested += OnUndoRequested;
            state.RedoRequested += OnRedoRequested;
            state.TabsChanged += OnTabsChanged;
            state.DocumentChanged += OnTabsChanged;
            _session.Attach();
            OnTabsChanged();
            if (!ReferenceEquals(seen, state.Settings)) OnSettingsChanged(seen, state.Settings);
            // Seite Datenquellen: „Im Designer verwenden“, während der Designer nicht zu sehen war
            if (_pendingDataSource is { } pending)
            {
                _pendingDataSource = null;
                DatabasePanel.AddSaved(pending);
            }
        }, () =>
        {
            state.SettingsChanged -= OnSettingsChanged;
            state.UndoRequested -= OnUndoRequested;
            state.RedoRequested -= OnRedoRequested;
            state.TabsChanged -= OnTabsChanged;
            state.DocumentChanged -= OnTabsChanged;
            _session.Detach();
            seen = state.Settings;
        });

        // B9: Datenbanken links, Felder per Ziehen aufs Etikett
        DatabasePanel.Attach(_session, Canvas, point => Canvas.ToMm(point));
        // Gespeicherte Datenquelle ins Etikett (Seite Datenquellen); ist der Designer nicht zu sehen, beim Anzeigen
        state.UseDataSourceRequested += entry =>
        {
            if (this.IsAttachedToVisualTree()) DatabasePanel.AddSaved(entry);
            else _pendingDataSource = entry;
        };
        _session.DataRefreshed += () =>
        {
            Canvas.InvalidateLabel();
            _panel.Refresh();
            _tree.UpdateErrors();
            UpdateSummary();
        };
        _session.Edited += () => DatabasePanel.Refresh();
        _session.Replaced += () => DatabasePanel.Refresh(force: true);

        Canvas.ViewChanged += UpdateRulers;
        Canvas.ViewChanged += PlaceInlineEdit;
        Canvas.WheelZoom += (factor, at) => SetZoom(Canvas.Zoom * factor, at);
        Canvas.ContextRequested += Canvas_ContextRequested;
        CanvasScroller.ScrollChanged += (_, _) => UpdateRulers();
        CanvasScroller.SizeChanged += (_, _) =>
        {
            if (_fitPending || _autoFit && AreaChanged())
            {
                // Einpassen beendet die Bearbeitung auf der Fläche: danach nachholen (FitAfterEdit)
                if (_inline is null) FitIfPossible();
                else _fitPending = true;
            }
            UpdateRulers();
        };
        Canvas.AddHandler(PointerReleasedEvent, (_, _) => FitAfterEdit(), RoutingStrategies.Bubble, handledEventsToo: true);

        Canvas.Rendered += UpdateSummary;
        AttachedToVisualTree += (_, _) =>
        {
            _window = TopLevel.GetTopLevel(this) as Window;
            if (_window is not null) _window.Closing += OnWindowClosing;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_window is not null) _window.Closing -= OnWindowClosing;
            _window = null;
        };

        InitializeArrange();
        InitializeCanvas();
        // UX-018: F6 bzw. Umschalt+F6 wechselt zwischen Objektliste, Arbeitsfläche und Eigenschaften (Tab bleibt auf der Fläche)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.F6 || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
            CycleRegion(backwards: e.KeyModifiers == KeyModifiers.Shift);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // UX-005: die Hinweiszeile ist einzeilig – gekürzt steht der ganze Hinweis im Tooltip
        HintText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) ToolTip.SetTip(HintText, HintText.Text);
        };
        // B11: Etiketteigenschaften, Assistent, Prüfung und ZPL-Ansicht (Catalog/DesignerPage.Catalog.cs)
        InitializeCatalog();
        // B14: Sperre beim Bearbeiten, Kennwortschutz, Ein-/Auschecken (Library/DesignerPage.Library.cs)
        InitializeLibrary();
        // PDF oder Bild als neues Etikett, gleich hinter „Öffnen“ – auch in der einfachen Ansicht (Import/PictureImportUi.cs)
        PictureImportButton = global::Plakette.UI.Import.PictureImportUi.ToolButton(this, state);
        CommandPanel.Children.Insert(CommandPanel.Children.IndexOf(OpenButton) + 1, PictureImportButton);
        // Einfache Ansicht: Befehle, Werkzeuge, linke Spalte, ZPL-Ansicht, Eigenschaften (DesignerPage.ViewMode.cs)
        InitializeViewMode();
        // Spezifikation 0.3 §7 C15: Chip mit Druckerfamilie und Medium (PrinterUx/DesignerPrinterChip.cs)
        MediaChip = new PrinterUx.DesignerPrinterChip(state, _session, Canvas, MediaChipHost, () => ShowLabelProperties(null));
        RebuildLists();
        UpdateSummary();
        UpdateCommands();
    }

    /// <summary>Der Arbeitsstand (Tests).</summary>
    internal DesignerSession Session => _session;

    /// <summary>„PDF importieren“ in der Befehlsleiste (Tests).</summary>
    internal Button PictureImportButton { get; } = null!;

    /// <summary>Spezifikation 0.3 §7 C15: der Chip mit Druckerfamilie und Medium (Tests).</summary>
    internal PrinterUx.DesignerPrinterChip MediaChip { get; } = null!;

    /// <summary>
    /// UX-018: Fokus in den nächsten (bzw. vorigen) Bereich – Objektliste, Arbeitsfläche, Eigenschaften – wie F6 in Office;
    /// in den Eigenschaften auf das erste Eingabefeld.
    /// </summary>
    internal void CycleRegion(bool backwards)
    {
        Control[] regions = [ObjectList, Canvas, PropertyHost];
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        int current = Array.FindIndex(regions, r => focused is not null && (ReferenceEquals(focused, r) || r.IsVisualAncestorOf(focused)));
        int n = regions.Length, start = current >= 0 ? current : backwards ? 0 : n - 1;
        for (int step = 1; step <= n; step++)
        {
            int next = ((start + (backwards ? -step : step)) % n + n) % n;
            var target = regions[next];
            if (ReferenceEquals(target, PropertyHost))
            {
                var field = PropertyHost.GetVisualDescendants().OfType<InputElement>()
                    .FirstOrDefault(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
                if (field?.Focus() == true) return;
                continue;
            }
            // Die Liste über ihre gewählte (sonst erste) Zeile – die Liste selbst nimmt den Fokus nicht immer
            if (ReferenceEquals(target, ObjectList) && ObjectList.ItemCount > 0
                && ObjectList.ContainerFromIndex(Math.Max(0, ObjectList.SelectedIndex)) is { } row && row.Focus()) return;
            if (target.Focus()) return;
        }
    }

    /// <summary>Die Eigenschaften rechts (Tests).</summary>
    internal PropertyPanel Properties => _panel;

    /// <summary>Der Objektbaum (Tests).</summary>
    internal ObjectTree Tree => _tree;

    /// <summary>Der Werkzeugkasten (Tests).</summary>
    internal Toolbox ToolboxPanel => _toolbox;

    /// <summary>Die Reiter der offenen Dateien (Tests).</summary>
    internal DocumentTabs Tabs => _tabs;

    /// <summary>Die Seitenleiste unter der Fläche (Tests).</summary>
    internal PageTabs Pages => _pageTabs;

    /// <summary>Die Zwischenablage (Tests: im Speicher).</summary>
    internal IDesignerClipboard Clipboard { get; set; } = new MemoryClipboard();

    // Die Menüs der Klappknöpfe (Flyouts bekommen kein eigenes Feld aus dem XAML)
    private MenuFlyout AlignMenu => (MenuFlyout)AlignButton.Flyout!;
    private MenuFlyout ArrangeMenu => (MenuFlyout)ArrangeButton.Flyout!;
    private MenuFlyout ViewMenu => (MenuFlyout)ViewButton.Flyout!;
    private MenuFlyout UndoListMenu => (MenuFlyout)UndoListButton.Flyout!;
    private MenuFlyout RedoListMenu => (MenuFlyout)RedoListButton.Flyout!;

    /// <inheritdoc/>
    public void OnShown()
    {
        _shown = true;
        UpdateSummary();
        if (_fitPending) FitIfPossible();
    }

    /// <inheritdoc/>
    public void OnHidden()
    {
        _shown = false;
        CommitPendingInput();
        if (_session.InGesture) _session.EndGesture();
        _session.EndMerge();
    }

    /// <inheritdoc/>
    public async Task PrepareScreenshotAsync()
    {
        // Ein aussagekräftiger Zustand: das Demo-Etikett eingepasst, der EAN-13-Barcode gewählt (zeigt seine Karten)
        var barcode = _session.Items.OfType<BarcodeItem>().FirstOrDefault(b => b.Symbology == Symbology.Ean13)
                      ?? _session.Items.FirstOrDefault();
        _session.Select(barcode is null ? [] : [barcode.Id]);
        await Ui.IdleAsync();
        UpdateLayout();
        Fit();
        Canvas.RenderLabel();
        UpdateSummary();
        await Ui.IdleAsync();
        UpdateRulers();
    }

    /// <summary>Größe, dpi und Anzahl der Objekte und Variablen in der eingestellten Einheit (Statuszeile unter der Fläche).</summary>
    internal string Summary { get; private set; } = "";

    private void UpdateSummary()
    {
        var setup = _session.Setup;
        var (width, height) = _session.PageSizeMm;
        // B11: Anzeigeeinheit des Etiketts (mm, Zoll, cm, Punkte …)
        var unit = _session.Unit;
        string Size(double mm) => DesignerUnits.Format(mm, unit, CultureInfo.CurrentCulture);
        Summary = string.Format(CultureInfo.CurrentCulture, DesignerStrings.Designer_DocumentSummary,
            Size(width), Size(height), DesignerUnits.Symbol(unit),
            SummaryDpi(setup), _session.AllItems.Count(), _session.Variables.Count);
        SummaryText.Text = Canvas.RenderError is { } error ? Summary + " · " + error : Summary;
        // UX-005: bei schmaler Fläche gekürzt – der ganze Text als Tooltip
        ToolTip.SetTip(SummaryText, SummaryText.Text);
    }

    /// <summary>
    /// Die Auflösung in der Statuszeile: die des Etiketts, bei Brother P-touch aber die 180 dpi des Kopfs, mit denen
    /// gedruckt wird (Spezifikation 0.3 §7 C16a Nr. 4; die Sprache wie beim Druck und im Chip über
    /// <see cref="PrinterUx.MediaView"/>). Nur Anzeige – Etikett und Druckbild bleiben unverändert.
    /// </summary>
    private int SummaryDpi(LabelSetup setup) =>
        _state is not null && Core.Printing.Languages.BrotherPtLanguage.IgnoresLabelDpi(PrinterUx.MediaView.For(_state, setup).Language)
            ? Core.Printing.Languages.BrotherPtMedia.Dpi
            : setup.Dpi;

    // ================= Laufende Eingaben =================

    /// <summary>Tastenkürzel, vor denen eine laufende Eingabe übernommen wird: Neu, Öffnen, Speichern (unter), Drucken.</summary>
    internal static bool CommitsInput(Key key, KeyModifiers modifiers)
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (modifiers != primary && modifiers != (primary | KeyModifiers.Shift)) return false;
        return key is Key.N or Key.O or Key.S or Key.P or Key.L;
    }

    private static void OnTopLevelKeyDown(TopLevel top, KeyEventArgs e)
    {
        if (!CommitsInput(e.Key, e.KeyModifiers)) return;
        if (top.FocusManager?.GetFocusedElement() is TextBox box && box.FindAncestorOfType<DesignerPage>() is { } page) page.CommitPendingInput();
    }

    /// <summary>
    /// Übernimmt, was im Eingabefeld mit dem Fokus steht (Eigenschaft, Umbenennen oder Text auf der Fläche), ohne den Fokus
    /// zu verschieben; false, wenn nichts zu übernehmen war oder die Eingabe ungültig ist (dann mit Fehler am Feld).
    /// </summary>
    internal bool CommitPendingInput()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox box
            || box.FindAncestorOfType<DesignerPage>() != this) return false;
        if (TextBoxField.For(box) is { } field) return field.Commit();
        if (_tree.CommitRename(box)) return true;
        if (ReferenceEquals(box, InlineEditor))
        {
            FinishInlineEdit(commit: true);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Fenster schließen (Benutzer): Eine Änderung im Eingabefeld erst übernehmen. Fragt das Hauptfenster schon nach dem
    /// Speichern, speichert es damit den neuen Wert; war das Etikett bisher gespeichert, wird das Schließen neu
    /// angestoßen, damit das Hauptfenster wie gewohnt fragt.
    /// </summary>
    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (e.IsProgrammatic || e.CloseReason == WindowCloseReason.OSShutdown) return;
        bool wasDirty = _state.IsDirty;
        if (!CommitPendingInput() || wasDirty || e.Cancel || !_state.IsDirty) return;
        e.Cancel = true;
        var window = _window;
        Dispatcher.UIThread.Post(() => window?.Close());
    }

    // ================= Ereignisse des Arbeitsstands =================

    private void OnEdited()
    {
        Canvas.InvalidateLabel();
        _panel.Refresh();
        RefreshLists();
        UpdateSummary();
        UpdateCommands();
        _tabs.Rebuild();
    }

    private void OnReplaced()
    {
        CancelInlineEdit();
        Canvas.InvalidateLabel();
        _panel.Rebuild();
        RebuildLists();
        _pageTabs.Rebuild();
        UpdateSummary();
        UpdateCommands();
        if (_fitPending) FitIfPossible();
    }

    private void OnSelectionChanged()
    {
        Canvas.InvalidateOverlay();
        _panel.Rebuild();
        SyncListSelection();
        UpdateCommands();
        UpdateHint();
        UpdateRulers();
    }

    private void OnUndoRequested()
    {
        if (_shown) Undo();
    }

    private void OnRedoRequested()
    {
        if (_shown) Redo();
    }

    private void OnSettingsChanged(PlaketteSettings old, PlaketteSettings now)
    {
        if (old.Unit != now.Unit) _panel.Rebuild();
        // Einheit; C16a: auch die Drucker (Bindung bzw. aktiver Drucker bestimmen, ob die Statuszeile 180 dpi zeigt)
        UpdateSummary();
        Canvas.InvalidateOverlay();
        UpdateRulers();
    }

    private void UpdateCommands()
    {
        bool any = _session.Selection.Count > 0;
        bool movable = _session.MovableSelection.Count > 0;
        UndoButton.IsEnabled = _session.History.CanUndo;
        UndoListButton.IsEnabled = _session.History.CanUndo;
        RedoButton.IsEnabled = _session.History.CanRedo;
        RedoListButton.IsEnabled = _session.History.CanRedo;
        DeleteButton.IsEnabled = any;
        DuplicateButton.IsEnabled = any;
        CutButton.IsEnabled = any;
        CopyButton.IsEnabled = any;
        ForwardButton.IsEnabled = any;
        BackwardButton.IsEnabled = any;
        ArrangeButton.IsEnabled = any;
        GroupButton.IsEnabled = _session.CanGroup;
        UngroupButton.IsEnabled = _session.CanUngroup;
        RotateButton.IsEnabled = movable;
        AlignButton.IsEnabled = movable;
        DeleteVariableButton.IsEnabled = _session.SelectedSource is not null;
    }

    // ================= Befehle =================

    private void Undo()
    {
        FocusCanvasIfEditing();
        _session.Undo();
    }

    private void Redo()
    {
        FocusCanvasIfEditing();
        _session.Redo();
    }

    /// <summary>Vor Rückgängig: eine laufende Eingabe in den Eigenschaften abschließen.</summary>
    private void FocusCanvasIfEditing()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox box && box.FindAncestorOfType<PropertyPanel>() is not null) Canvas.Focus();
        _session.EndMerge();
    }

    private void New_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, () => _state.NewAsync(), Strings.App_Command_New);

    private void Open_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, () => _state.OpenAsync(), Strings.App_Command_Open);

    private void Save_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, () => _state.SaveAsync(), Strings.App_Command_Save);

    private void Undo_Click(object? sender, RoutedEventArgs e) => Undo();

    private void Redo_Click(object? sender, RoutedEventArgs e) => Redo();

    /// <summary>Fügt ein Objekt der Art mitten ein (Bild: mit Dateidialog).</summary>
    internal void Insert(ItemKind kind)
    {
        // Spezifikation 0.3 §7 C16b: Symbol über die Symbolbibliothek (Designer/Symbols/DesignerPage.Symbols.cs)
        if (InsertSymbol(kind)) return;
        // B4: Vorlagenbild, formatierter Text aus der Zwischenablage, Formen mit der letzten Einstellung
        if (InsertObject(kind)) return;
        if (kind == ItemKind.Image)
        {
            Ui.Run(_state, async () =>
            {
                if (await PickImageAsync() is { } file) _session.InsertImage(file.Data, file.Name);
            }, DesignerStrings.Designer_Insert_Image);
            return;
        }
        if (NewItem(kind) is { } item) _session.Insert(item);
        Canvas.Focus();
    }

    /// <summary>
    /// Ein neues Objekt mit den Vorgaben: Stil und Schrift aus den Einstellungen (B18), Druckerschrift neuer Texte (B5),
    /// Stil der letzten Form derselben Art auf dem Etikett (B4, solange „zuletzt benutzten Stil merken“ an ist); null
    /// (mit Meldung), wenn eine Richtlinie die Objektart abgeschaltet hat.
    /// </summary>
    internal LabelItem? NewItem(ItemKind kind)
    {
        if (_session.CreateNew(kind) is not { } item) return null;
        item = TextDefaults.Apply(item, _state.Settings);
        if (_state.Settings.RememberLastStyle) ObjectKinds.TakeStyle(item, _session.Items);
        return item;
    }

    private void InsertText_Click(object? sender, RoutedEventArgs e) => Insert(ItemKind.Text);
    private void InsertBarcode_Click(object? sender, RoutedEventArgs e) => Insert(ItemKind.Barcode);
    private void InsertLine_Click(object? sender, RoutedEventArgs e) => Insert(ItemKind.Line);
    private void InsertRectangle_Click(object? sender, RoutedEventArgs e) => Insert(ItemKind.Rectangle);
    private void InsertEllipse_Click(object? sender, RoutedEventArgs e) => Insert(ItemKind.Ellipse);
    private void InsertImage_Click(object? sender, RoutedEventArgs e) => Insert(ItemKind.Image);

    private void Rotate_Click(object? sender, RoutedEventArgs e) => _session.RotateSelection();
    private void Duplicate_Click(object? sender, RoutedEventArgs e) => _session.DuplicateSelection();
    private void Delete_Click(object? sender, RoutedEventArgs e) => _session.DeleteSelection();

    private void AddPrompt_Click(object? sender, RoutedEventArgs e) => _session.AddVariable(VariableKind.Prompt);
    private void AddCounter_Click(object? sender, RoutedEventArgs e) => _session.AddVariable(VariableKind.Counter);
    private void AddDate_Click(object? sender, RoutedEventArgs e) => _session.AddVariable(VariableKind.DateTime);

    private void DeleteVariable_Click(object? sender, RoutedEventArgs e)
    {
        _session.DeleteSelectedSource();
    }

    // ================= Bilder: DesignerPage.Images.cs (B7) =================

    // ================= Listen =================

    /// <summary>Listen neu aufbauen, wenn sich Objekte, Reihenfolge, Ebenen oder Namen geändert haben.</summary>
    private void RefreshLists()
    {
        _tree.Refresh();
        NoObjectsText.IsVisible = _session.Items.Count == 0 && _session.Layers.Count == 0;
        if (VariableSignature() != _variableSignature) RebuildVariableList();
    }

    private void RebuildLists()
    {
        _tree.Rebuild();
        NoObjectsText.IsVisible = _session.Items.Count == 0 && _session.Layers.Count == 0;
        RebuildVariableList();
    }

    private void SyncListSelection()
    {
        _tree.SyncSelection();
        _syncing = true;
        try
        {
            var source = _session.SelectedSource;
            VariableList.SelectedItem = VariableList.Items.OfType<ListBoxItem>().FirstOrDefault(r => ReferenceEquals(r.Tag, source));
        }
        finally { _syncing = false; }
    }

    /// <summary>Umbenennen im Objektbaum (Objekt oder Ebene).</summary>
    internal void StartRename() => _tree.StartRename();

    /// <summary>Das Eingabefeld des Umbenennens, sonst null (Tests).</summary>
    internal TextBox? RenameBox => _tree.RenameBox;

    // ================= Variablenliste =================

    private string VariableSignature() => DataSignature();

    private void RebuildVariableList()
    {
        _variableSignature = VariableSignature();
        _syncing = true;
        try
        {
            VariableList.Items.Clear();
            foreach (var variable in _session.Variables) VariableList.Items.Add(VariableRow(variable));
            AddFunctionRows();
        }
        finally { _syncing = false; }
        NoVariablesText.IsVisible = _session.Variables.Count == 0 && _session.Functions.Count == 0;
        SyncListSelection();
    }

    private ListBoxItem VariableRow(Variable variable)
    {
        var row = VariableRow(variable.Name, PropertyPanel.VariableTypeLabel(variable), _session.Analysis.VariableError(variable));
        row.Tag = variable;
        return row;
    }

    private static ListBoxItem VariableRow(string sourceName, string typeLabel, string? error)
    {
        var name = new TextBlock { Text = sourceName, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        var type = new TextBlock { Text = typeLabel };
        type.Classes.Add("listCaption");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(type);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(10, 3, 8, 3) };
        grid.Children.Add(text);
        var row = new ListBoxItem { Content = grid };
        if (error is not null)
        {
            var marker = new TextBlock { Text = "", FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            marker.Classes.Add("icon");
            marker.SetResource(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
            Grid.SetColumn(marker, 1);
            grid.Children.Add(marker);
            ToolTip.SetTip(row, error);
        }
        Avalonia.Automation.AutomationProperties.SetName(row, sourceName);
        return row;
    }

    private void VariableList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        switch ((VariableList.SelectedItem as ListBoxItem)?.Tag)
        {
            case Core.Data.DataFunction function:
                _session.SelectFunction(function);
                break;
            case Variable variable:
                _session.SelectVariable(variable);
                break;
            default:
                _session.SelectVariable(null);
                _session.SelectFunction(null);
                break;
        }
    }
}
