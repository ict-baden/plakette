// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.UI.Pages;
using Plakette.UI.Theme;

namespace Plakette.UI;

/// <summary>Hauptfenster (Spezifikation §9.2): Navigation links, Seiten rechts, Meldungen unten.</summary>
public partial class MainWindow : Window
{
    private sealed record PageEntry(NavButton Nav, string Slug, string Title, string Subtitle, UserControl Page);

    /// <summary>Seiten in der Reihenfolge, in der <c>--screenshots</c> sie aufnimmt (Dateiname = Kürzel).</summary>
    internal static readonly string[] PageSlugs = ["start", "designer", "formulare", "bibliothek", "datenquellen", "drucken", "drucker", "verlauf", "einstellungen", "info"];

    private readonly AppState _state = null!;
    private readonly bool _screenshot;
    private readonly PageEntry[] _pages = [];
    private readonly DispatcherTimer _infoTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Func<Task<UnsavedChoice>>? _askUnsaved;
    private readonly Func<Services.Server.ServerDocument, Task<LocalOnlyChoice>>? _askLocalOnly;
    private readonly Func<Import.PictureSizeRequest, Task<Import.PictureSizeChoice?>>? _askPictureSize;
    private readonly Func<Avalonia.Platform.Storage.IStorageProvider?>? _storage;
    private PageEntry? _current;
    private bool _pageVisible;
    private bool _closeConfirmed;

    /// <summary>Für den XAML-Vorschauer.</summary>
    public MainWindow() => InitializeComponent();

    internal MainWindow(AppState state, bool screenshotMode = false)
    {
        InitializeComponent();
        _state = state;
        _screenshot = screenshotMode;
        _pages =
        [
            new(NavStart, "start", Strings.App_Nav_Start, Strings.App_Page_StartSubtitle, new StartPage(state)),
            new(NavDesigner, "designer", Strings.App_Nav_Designer, Strings.App_Page_DesignerSubtitle, new DesignerPage(state)),
            // B16: Formulare, Aktionen, Solutions
            new(NavForms, "formulare", FormStrings.Form_Ui_NavPage, FormStrings.Form_Ui_NavSubtitle, new Forms.FormsPage(state)),
            // B14: Vorlagenbibliothek
            new(NavLibrary, "bibliothek", Core.Resources.LibraryStrings.Library_Nav, Core.Resources.LibraryStrings.Library_Page_Subtitle, new Library.LibraryPage(state)),
            // Gespeicherte Datenquellen: anlegen, testen, in Etiketten verwenden
            new(NavDataSources, "datenquellen", DatabaseStrings.Database_Saved_Nav, DatabaseStrings.Database_Saved_Subtitle, new DataSources.DataSourcesPage(state)),
            new(NavPrint, "drucken", Strings.App_Nav_Print, Strings.App_Page_PrintSubtitle, new PrintPage(state)),
            new(NavPrinters, "drucker", Strings.App_Nav_Printers, Strings.App_Page_PrintersSubtitle, new PrintersPage(state)),
            // B19: Verlauf
            new(NavHistory, "verlauf", ProductionStrings.Production_Nav_History, ProductionStrings.Production_Page_HistorySubtitle, new Production.HistoryPage(state)),
            new(NavSettings, "einstellungen", Strings.App_Nav_Settings, Strings.App_Page_SettingsSubtitle, new SettingsPage(state)),
            new(NavInfo, "info", Strings.App_Nav_Info, Strings.App_Page_InfoSubtitle, new InfoPage(state)),
        ];
        foreach (var page in _pages) page.Nav.IsCheckedChanged += Nav_Checked;
        ((Library.LibraryPage)PageFor("bibliothek")).SubtitleChanged += () => { if (_current is { } entry) PageSubtitle.Text = SubtitleOf(entry); };

        _infoTimer.Tick += (_, _) =>
        {
            _infoTimer.Stop();
            InfoBar.IsVisible = false;
        };

        // Rückfragen und Dateidialoge gehen über dieses Fenster (nicht in Screenshots: dort fragt niemand)
        if (!screenshotMode)
        {
            _askUnsaved = () => Dialogs.AskUnsavedAsync(this, _state.DocumentName);
            _storage = () => StorageProvider;
            state.AskUnsaved = _askUnsaved;
            _askLocalOnly = document => Server.ServerDialogs.AskLocalOnlyAsync(this, document);
            state.AskLocalOnly = _askLocalOnly;
            _askPictureSize = request => Import.PictureSizeDialog.ShowAsync(this, request);
            state.AskPictureSize = _askPictureSize;
            state.Storage = _storage;
        }

        state.Notice += ShowNotice;
        state.PageRequested += ShowPage;
        state.SettingsChanged += OnSettingsChanged;
        state.DocumentChanged += UpdateTitle;
        // B17: Grafikmodus des Etiketts in der Statuskarte
        state.DocumentChanged += UpdateStatus;
        // SEC-001: Rückfrage, wenn ein Dokument Dateien auf anderen Rechnern nennt
        var remoteFiles = new RemoteFilesPrompt(state, this);
        remoteFiles.Attach();
        state.TabsChanged += UpdateTitle;
        state.ServerOpeningChanged += ShowServerWork;
        state.LibraryChanged += ShowServerWork;
        state.ServerChanged += ShowServerWork;
        // Ein anderes Fenster kann ein offenes Dokument vom Server inzwischen geändert haben
        if (!screenshotMode) Activated += (_, _) => Ui.Run(state, state.LookAtServerFilesAsync, ServerStrings.Server_Options_Title);
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _infoTimer.Stop();
            state.Notice -= ShowNotice;
            state.PageRequested -= ShowPage;
            state.SettingsChanged -= OnSettingsChanged;
            state.DocumentChanged -= UpdateTitle;
            state.DocumentChanged -= UpdateStatus;
            remoteFiles.Detach();
            state.TabsChanged -= UpdateTitle;
            state.ServerOpeningChanged -= ShowServerWork;
            state.LibraryChanged -= ShowServerWork;
            state.ServerChanged -= ShowServerWork;
            if (ReferenceEquals(state.AskUnsaved, _askUnsaved)) state.AskUnsaved = null;
            if (ReferenceEquals(state.AskLocalOnly, _askLocalOnly)) state.AskLocalOnly = null;
            if (ReferenceEquals(state.AskPictureSize, _askPictureSize)) state.AskPictureSize = null;
            if (ReferenceEquals(state.Storage, _storage)) state.Storage = null;
        };

        Opened += (_, _) =>
        {
            // Screenshots: kein Mica (gibt es in Bildern nicht), normaler Hintergrund aus dem Theme
            if (!_screenshot) ThemeManager.ApplyWindowChrome(this);
            if (state.StartupProblem is { } problem) ShowNotice(NoticeKind.Warning, problem);
            if (_screenshot) return;
            // Die Abfrage der Ansicht (falls eingestellt)
            var prompt = StartPrompt;
            StartPrompt = null;
            // Ein PDF vom Start, das erst nach seiner Größe fragt (AppState.OpenOnStart) – nach der Abfrage der Ansicht
            var picture = state.PendingPicture;
            state.PendingPicture = null;
            if (prompt is not null || picture is not null) Ui.Run(state, async () =>
            {
                if (prompt is not null) await prompt();
                if (picture is not null && await state.OpenPendingPictureAsync(picture)) ShowPage("designer");
            }, Strings.App_Command_Open);
        };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        // B18: F1 (Hilfe), Strg+, (Einstellungen), Dateien aufs Fenster ziehen, Lage des Fensters merken
        Options.WindowOptions.Attach(this, state, screenshotMode);
        // B14: Nur-Drucken-Modus (ohne Designer), Entwickler-Konsole (Strg+Umschalt+F12)
        AttachLibrary();
        // Einfache Ansicht: Navigation und Schalter unten links (MainWindow.ViewMode.cs)
        AttachViewMode();
        // Schmales Fenster: Navigation nur mit Symbolen (MainWindow.Compact.cs)
        AttachCompact();
        // C10: Live-Verbindung der KI (Anzeige in der Fußleiste, Server nach ai.live)
        Ai.AiIndicator.Attach(this, state, screenshotMode);
        if (state.IsDemo && !screenshotMode) AppTitle.Text = Strings.App_Main_DemoName;

        UpdateTitle();
        UpdateStatus();
        NavStart.IsChecked = true;
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == WindowStateProperty) SyncPageVisibility();
    }

    // ================= Navigation =================

    private void Nav_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not NavButton { IsChecked: true } nav || _pages.FirstOrDefault(p => p.Nav == nav) is not { } entry || entry == _current) return;
        if (_current is not null && _pageVisible) ((IPage)_current.Page).OnHidden();
        _pageVisible = false;
        _current = entry;
        _state.CurrentPage = entry.Slug;
        ShowServerWork();
        PageHost.Content = entry.Page;
        PageTitle.Text = entry.Title;
        PageSubtitle.Text = SubtitleOf(entry);
        // UX-005: Im Designer gehört die Höhe der Arbeitsfläche – Reiter und Befehlsleiste sagen genug
        if (PageTitle.Parent is Control header) header.IsVisible = entry.Slug != "designer";
        SyncPageVisibility();
    }

    private static string SubtitleOf(PageEntry entry) => (entry.Page as Library.LibraryPage)?.Subtitle ?? entry.Subtitle;

    /// <summary>Zur Seite mit dem Kürzel (unbekannt: Start).</summary>
    public void ShowPage(string slug)
    {
        var entry = _pages.FirstOrDefault(p => p.Slug == slug) ?? _pages[0];
        if (entry.Nav.IsChecked == true) SyncPageVisibility();
        else entry.Nav.IsChecked = true;
        // Niedriges Fenster: die gewählte Seite kann aus der Navigation gerollt sein
        entry.Nav.BringIntoView();
    }

    /// <summary>Kürzel der angezeigten Seite.</summary>
    internal string CurrentSlug => _current?.Slug ?? "";

    /// <summary>Die aktuelle Seite erfährt, ob sie zu sehen ist.</summary>
    private void SyncPageVisibility()
    {
        if (_current is null) return;
        bool visible = _screenshot || (IsVisible && WindowState != WindowState.Minimized);
        if (visible == _pageVisible) return;
        _pageVisible = visible;
        if (visible) ((IPage)_current.Page).OnShown();
        else ((IPage)_current.Page).OnHidden();
    }

    private void StatusCard_Click(object? sender, RoutedEventArgs e) => ShowPage("drucker");

    // ================= Tastenkürzel =================

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // Primärtaste: Strg, unter macOS die Befehlstaste
        var primary = Shortcuts.Primary;
        // Rückgängig und Wiederholen in einem Eingabefeld gehören dem Feld
        bool inText = FocusManager?.GetFocusedElement() is TextBox;
        // Reiter wechseln mit Ctrl+Tab auf jedem System: unter macOS gehört ⌘Tab dem System (Programmumschalter)
        if (e.Key == Key.Tab && (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            NextTab(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == primary)
        {
            switch (e.Key)
            {
                case Key.N: NewDocument(); break;
                // B11: neues Etikett mit dem Assistenten (UI-635) – immer; Sperren hat Strg+Umschalt+L (UX-004)
                case Key.L: NewWithWizard(); break;
                case Key.O: OpenDocument(); break;
                case Key.S: SaveDocument(); break;
                case Key.P: ShowPage("drucken"); break;
                // B13: Exportieren (Dialog)
                case Key.E: ExportDocument(); break;
                case Key.Z when !inText: _state.RequestUndo(); break;
                case Key.Y when !inText: _state.RequestRedo(); break;
                // Reiter (B3): Strg+F4 schließt, Strg+Tab wechselt zum nächsten
                case Key.F4: CloseTab(); break;
                // UX-037: Strg+W schließt den Reiter wie Strg+F4
                case Key.W: CloseTab(); break;
                case Key.Tab: NextTab(); break;
                // Suchen: das Suchfeld der Seite (Einstellungen, Bibliothek); Seiten ohne Suchfeld lassen die Taste durch
                case Key.F when _current?.Page is ISearchPage search && search.FocusSearch(): break;
                default: return;
            }
        }
        else if (e.KeyModifiers == (primary | KeyModifiers.Shift))
        {
            switch (e.Key)
            {
                case Key.S: SaveDocumentAs(); break;
                case Key.Z when !inText: _state.RequestRedo(); break;
                // Neues leeres Etikett bzw. Öffnen in einem neuen Reiter (der bisherige bleibt offen)
                case Key.N: NewTab(); break;
                case Key.O: OpenInNewTab(); break;
                case Key.Tab: NextTab(-1); break;
                default: return;
            }
        }
        else return;
        e.Handled = true;
    }

    /// <summary>Neues Etikett (nach Rückfrage), dann zum Designer.</summary>
    internal void NewDocument() => Ui.Run(_state, async () =>
    {
        if (await _state.NewAsync()) ShowPage("designer");
    }, Strings.App_Command_New);

    /// <summary>Neues Etikett mit dem Assistenten (B11, Strg+L), dann zum Designer.</summary>
    internal void NewWithWizard() => Ui.Run(_state, async () =>
    {
        if (await _state.NewWithWizardAsync(this)) ShowPage("designer");
    }, Strings.App_Command_New);

    /// <summary>Öffnen mit Dialog (nach Rückfrage), dann zum Designer.</summary>
    internal void OpenDocument() => Ui.Run(_state, async () =>
    {
        if (await _state.OpenAsync()) ShowPage("designer");
    }, Strings.App_Command_Open);

    /// <summary>
    /// Eine Datei, die das System übergibt, während Plakette läuft (macOS: Doppelklick im Finder, „Öffnen mit“): Fenster
    /// nach vorn, Rückfrage bei ungespeicherten Änderungen, dann zum Designer – wie „Öffnen“ über die Oberfläche.
    /// </summary>
    internal void OpenFromSystem(string path) => Ui.Run(_state, async () =>
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (await _state.OpenPathAsync(path)) ShowPage("designer");
    }, Strings.App_Command_Open);

    internal void SaveDocument() => Ui.Run(_state, () => _state.SaveAsync(), Strings.App_Command_Save);

    /// <summary>Neues Etikett in einem neuen Reiter, dann zum Designer.</summary>
    internal void NewTab()
    {
        _state.NewTab();
        ShowPage("designer");
    }

    /// <summary>Öffnen in einem neuen Reiter (Dateidialog), dann zum Designer.</summary>
    internal void OpenInNewTab() => Ui.Run(_state, async () =>
    {
        if (await _state.OpenInNewTabAsync()) ShowPage("designer");
    }, Strings.App_Command_Open);

    /// <summary>Den aktiven Reiter schließen (nach Rückfrage).</summary>
    internal void CloseTab() => Ui.Run(_state, () => _state.CloseTabAsync(_state.ActiveTab), Strings.App_Command_Close);

    /// <summary>Zum nächsten (bzw. vorigen) Reiter.</summary>
    internal void NextTab(int step = 1)
    {
        var tabs = _state.Tabs;
        if (tabs.Count < 2) return;
        int index = tabs.ToList().IndexOf(_state.ActiveTab);
        _state.SwitchTab(tabs[(index + step + tabs.Count) % tabs.Count]);
    }

    /// <summary>
    /// „Speichern unter“ (Strg+Umschalt+S): mit allen Dateitypen über den Designer (1.5: ZPL-Vorlage, Druckdaten, PDF, SVG,
    /// PNG als Export); ohne Designer (nur Drucken) nur als .plakette.
    /// </summary>
    internal void SaveDocumentAs()
    {
        if (_pages.Any(p => p.Slug == "designer") && PageFor("designer") is DesignerPage designer)
            Ui.Run(_state, designer.SaveAsAsync, Strings.App_Command_SaveAs);
        else Ui.Run(_state, () => _state.SaveAsAsync(), Strings.App_Command_SaveAs);
    }

    // ================= Titel und Status =================

    private void UpdateTitle() => Title = _state.WindowTitle;

    private void OnSettingsChanged(Core.Settings.PlaketteSettings old, Core.Settings.PlaketteSettings now) => UpdateStatus();

    private void UpdateStatus()
    {
        if (_state.ActivePrinter is { } printer)
        {
            StatusTitle.Text = printer.Name;
            // B17: Sprache und Grafikmodus des Druckwegs (Ersatz für „Windows-Modus“ in der Statusleiste)
            StatusDetail.Text = Devices.DeviceUi.StatusDetail(KindLabel(printer.Kind), printer, _state.Document);
            StatusGlyph.Text = Printers.PrinterCard.GlyphFor(printer.Kind);
            StatusCircle.SetResource(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            StatusGlyph.SetResource(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        }
        else
        {
            StatusTitle.Text = PrinterStrings.Printers_None;
            StatusDetail.Text = PrinterStrings.Printers_SetUp;
            StatusGlyph.Text = Printers.PrinterCard.GlyphFor(PrinterKind.System);
            StatusCircle.SetResource(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            StatusGlyph.SetResource(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        }
    }

    /// <summary>Art eines Druckers in der Sprache der Oberfläche.</summary>
    internal static string KindLabel(PrinterKind kind) => kind switch
    {
        PrinterKind.System => PrinterStrings.Printers_Kind_System,
        PrinterKind.Network => PrinterStrings.Printers_Kind_Network,
        // B17: serielle Drucker und Druckergruppen
        PrinterKind.Serial => DeviceStrings.Device_Kind_Serial,
        PrinterKind.Group => DeviceStrings.Device_Kind_Group,
        _ => PrinterStrings.Printers_Kind_File,
    };

    // ================= Meldungen =================

    private void ShowNotice(NoticeKind kind, string text)
    {
        var (glyph, iconBrush, background) = kind switch
        {
            NoticeKind.Error => ("", "SystemFillColorCriticalBrush", "SystemFillColorCriticalBackgroundBrush"),
            NoticeKind.Warning => ("", "SystemFillColorCautionBrush", "SystemFillColorCautionBackgroundBrush"),
            NoticeKind.Success => ("", "SystemFillColorSuccessBrush", "SystemFillColorSuccessBackgroundBrush"),
            _ => ("", "AccentTextFillColorPrimaryBrush", (string?)null),
        };
        InfoIcon.Text = glyph;
        InfoText.Text = text;
        InfoIcon.SetResource(TextBlock.ForegroundProperty, iconBrush);
        if (background is null)
        {
            InfoBar.ClearValue(Border.BackgroundProperty);
            InfoBar.Background = Brushes.Transparent;
        }
        else InfoBar.SetResource(Border.BackgroundProperty, background);
        InfoBar.IsVisible = true;

        // Erfolg und Hinweise verschwinden von selbst, Fehler und Warnungen bleiben bis zum Schließen
        _infoTimer.Stop();
        if (kind is NoticeKind.Info or NoticeKind.Success) _infoTimer.Start();
    }

    /// <summary>
    /// Höhe der Zeilen, die unter der Seite kommen und gehen, ohne dass jemand das Fenster ändert (Meldung, „KI
    /// verbunden“): Der Designer passt ihretwegen das Etikett nicht neu ein.
    /// </summary>
    internal double FooterHeight => InfoBar.Parent is Grid footer
        ? footer.Children.Where(c => c.IsVisible && Grid.GetRow(c) >= Grid.GetRow(InfoBar)).Sum(c => c.DesiredSize.Height)
        : 0;

    private void CloseInfo_Click(object? sender, RoutedEventArgs e)
    {
        _infoTimer.Stop();
        InfoBar.IsVisible = false;
    }

    // ================= Schließen und Screenshots =================

    /// <summary>Ungespeicherte Änderungen: erst fragen (Speichern / Verwerfen / Abbrechen), dann schließen.</summary>
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (CloseWhileWorking(e)) return;
        // Nichts ungespeichert: das löscht alle Sicherungen. Der Takt läuft weiter, denn das Schließen kann noch jemand anhalten
        if (!_closeConfirmed && !_screenshot && !_state.AnyDirty) _state.SaveRecovery();
        if (_closeConfirmed || _screenshot || !_state.AnyDirty || e.CloseReason == WindowCloseReason.OSShutdown) return;
        e.Cancel = true;
        // Nach diesem Ereignis fragen: Während „Closing“ soll kein weiteres Close() laufen; jeder Reiter mit Änderungen fragt
        Dispatcher.UIThread.Post(() => Ui.Run(_state, async () =>
        {
            if (!await _state.ConfirmLeaveAllAsync()) return;
            // Ordentliches Ende: nichts mehr wiederherzustellen
            _state.ClearRecovery();
            _closeConfirmed = true;
            Close();
        }, Strings.App_Command_Close));
    }

    /// <summary>Schließen ohne Rückfrage (Tests).</summary>
    internal void CloseDiscarding()
    {
        _closeConfirmed = true;
        Close();
    }

    internal UserControl PageFor(string slug) => (_pages.FirstOrDefault(p => p.Slug == slug) ?? _pages[0]).Page;

    internal async Task PrepareScreenshotAsync(string slug)
    {
        _infoTimer.Stop();
        InfoBar.IsVisible = false;
        ShowPage(slug);
        await ((IPage)_current!.Page).PrepareScreenshotAsync();
    }

    // ===== Start, Beenden und Rückfragen =====

    /// <summary>
    /// Nach dem Start: Wurde ein Etikett geladen (Datei aus der Befehlszeile oder zuletzt verwendetes), gleich zum
    /// Designer – wie nach „Öffnen“ über die Oberfläche; sonst bleibt die Seite Start.
    /// </summary>
    internal void ShowStartDocument()
    {
        if (_state.DocumentPath is not null) ShowPage("designer");
    }

    /// <summary>
    /// Fragt, ob laufende Arbeit (Druck oder „Als ZPL speichern“ auf der Seite Drucken, Testetikett auf der Seite
    /// Drucker) abgebrochen werden soll, damit das Fenster schließen kann; null = Rückfrage über dieses Fenster (Tests:
    /// feste Antwort).
    /// </summary>
    internal Func<Task<bool>>? ConfirmStopWork { get; set; }

    /// <summary>
    /// Läuft beim Schließen durch den Benutzer noch ein Auftrag (<see cref="AppState.IsWorking"/>), endet der Prozess
    /// nicht mitten darin: erst fragen, bei Ja den Auftrag abbrechen und auf sein Ende warten, dann wie gewohnt nach
    /// ungespeicherten Änderungen fragen und schließen. true, wenn das Schließen dafür angehalten wurde.
    /// </summary>
    private bool CloseWhileWorking(WindowClosingEventArgs e)
    {
        if (_closeConfirmed || _screenshot || e.CloseReason == WindowCloseReason.OSShutdown || !_state.IsWorking) return false;
        e.Cancel = true;
        // Nach diesem Ereignis fragen: Während „Closing“ soll kein weiteres Close() laufen
        Dispatcher.UIThread.Post(() => Ui.Run(_state, async () =>
        {
            var confirm = ConfirmStopWork ?? (() => Dialogs.ConfirmAsync(this, PrintStrings.Print_Page_CloseWhileBusyTitle, PrintStrings.Print_Page_CloseWhileBusy, warning: true));
            if (!await confirm()) return;
            if (_state.IsWorking) await _state.StopWorkAsync();
            if (!await _state.ConfirmLeaveAllAsync()) return;
            // Wie in OnClosing: verworfene Etiketten kommen beim nächsten Start nicht zurück
            _state.ClearRecovery();
            _closeConfirmed = true;
            Close();
        }, Strings.App_Command_Close));
        return true;
    }
}
