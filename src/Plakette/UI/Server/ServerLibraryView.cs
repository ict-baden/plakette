// SPDX-License-Identifier: MIT
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Services.Server;
using Plakette.UI.Library;
using Setzerei.Client;

namespace Plakette.UI.Server;

/// <summary>
/// Die Vorlagen der Setzerei auf der Seite <i>Bibliothek</i>: links die Ordner, in der Mitte die Vorlagen mit Bild, rechts die gewählte
/// mit Öffnen, Aus- und Einchecken, Freigabe, Fassungen und Ordnen. Was der Server verweigert, ist aus und nennt den Grund. In der
/// einfachen Ansicht bleibt nur die Liste. Alle Anfragen laufen im Hintergrund; eine neue Auswahl bricht die alte ab.
/// </summary>
internal sealed class ServerLibraryView : UserControl
{
    /// <summary>Darunter rücken die Ordner in ein Klappfeld der Werkzeugleiste.</summary>
    internal const double NarrowBelow = 760;

    private const int ThumbnailPixels = 112, PicturePixels = 560;

    private readonly AppState _state;
    private readonly ServerFolderTree _folders = new(LibraryStrings.Library_Ui_AllFolders);
    private readonly Border _folderFrame;
    private readonly DropDownButton _folderButton;
    private readonly TextBlock _folderName = new() { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Flyout _folderFlyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new() { Width = 220, Tag = "serverSearch" };
    private readonly Button _refresh, _saveCurrent, _newFolder, _open;
    private readonly ListBox _items = new() { Tag = "serverItems", AutoScrollToSelectedItem = false }; // sonst risse eine neue Zeile darüber die Liste zur Auswahl zurück
    private readonly TextBlock _noItems = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), IsVisible = false, Tag = "noItems" };
    private readonly StackPanel _details = new() { Spacing = 6, Tag = "serverDetails" };
    private readonly ScrollViewer _detailScroll;
    private readonly Border _detailFrame;
    private readonly ListBox _revisions = new() { SelectionMode = SelectionMode.Multiple, MaxHeight = 220, Tag = "revisions" };
    private readonly Border _banner;
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Tag = "bannerText" };
    private readonly StackPanel _message = new() { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 640, Tag = "message", Margin = new Thickness(2, 0) };
    private readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, Tag = "messageText" };
    private readonly Button _messageButton;
    private readonly Grid _body = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Tag = "serverStatus" };
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private CancellationTokenSource? _loadWork, _detailWork;
    private FolderTree? _tree;
    private ObservableCollection<FileItem> _rows = [];
    private bool _redraw;
    private (string? Address, string? User) _account;
    private ServerState _lastState;
    private string? _problem;
    private bool _loaded, _loading, _filling, _acting, _shown, _narrow, _simple, _toolsShown, _more;

    /// <summary>Ansicht für den Zustand; geladen wird erst mit <see cref="OnShown"/>.</summary>
    public ServerLibraryView(AppState state)
    {
        _state = state;
        _search.PlaceholderText = ServerStrings.Server_Library_SearchHint;
        AutomationProperties.SetName(_search, LibraryStrings.Library_Ui_Search);
        AutomationProperties.SetName(_items, ServerStrings.Server_Library_List);
        AutomationProperties.SetName(_revisions, ServerStrings.Server_Library_Revisions);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_messageText, AutomationLiveSetting.Polite);
        _noItems.Classes.Add("caption");
        _messageText.Classes.Add("body");
        _bannerText.Classes.Add("body");

        // ---- Werkzeuge (stehen in der Leiste der Seite) ----
        _refresh = Tool("\ue72c", LibraryStrings.Library_Ui_Refresh, () => Start(ReloadAllAsync));
        _saveCurrent = Tool("\ue74e", ServerStrings.Server_Upload_Menu, () => Ui.Run(_state, SaveCurrentAsync, ServerStrings.Server_Upload_Title));
        _newFolder = Tool("\ue710", LibraryStrings.Library_Ui_NewFolder, () => Ui.Run(_state, NewFolderAsync, LibraryStrings.Library_Ui_NewFolder));
        _open = Tool("\ue838", LibraryStrings.Library_Ui_Open, () => { if (Selected is { } file) Ui.Run(_state, () => OpenAsync(file), LibraryStrings.Library_Ui_Open); });
        var folderContent = new StackPanel { Orientation = Orientation.Horizontal };
        var folderGlyph = new TextBlock { Text = "\ue838" };
        folderGlyph.Classes.Add("glyph");
        folderContent.Children.Add(folderGlyph);
        folderContent.Children.Add(_folderName);
        _folderButton = new DropDownButton { Content = folderContent, Flyout = _folderFlyout, Tag = "folderButton", IsVisible = false };
        Tools = [_folderButton, _search, _open, _refresh, _saveCurrent, _newFolder];

        // ---- Ohne Liste: anmelden, erneut versuchen ----
        _messageButton = LibraryDialogs.Button("", accent: true);
        _messageButton.HorizontalAlignment = HorizontalAlignment.Left;
        _messageButton.Tag = "messageButton";
        _messageButton.Click += (_, _) => Ui.Run(_state, RecoverAsync, ServerStrings.Server_Connect_Title);
        _message.Children.Add(_messageText);
        _message.Children.Add(_messageButton);

        // ---- Hinweis über der Liste ----
        var again = Options.OptionsBuilder.Button("\ue72c", ServerStrings.Server_Connect_Again, () => Start(ReloadAllAsync));
        again.Tag = "retry";
        again.Margin = new Thickness(12, 0, 0, 0);
        var bannerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        bannerRow.Children.Add(_bannerText);
        Grid.SetColumn(again, 1);
        bannerRow.Children.Add(again);
        _banner = new Border { Child = bannerRow, Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 0, 10), IsVisible = false, Tag = "banner" };
        _banner.Classes.Add("card");
        _banner.SetResource(Border.BackgroundProperty, "SystemFillColorCautionBackgroundBrush");

        // ---- Ordner, Liste, Einzelheiten ----
        _items.Background = _revisions.Background = Brushes.Transparent;
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_revisions, ScrollBarVisibility.Disabled);
        // Platz für die Laufleiste
        _details.Margin = new Thickness(0, 0, 10, 0);
        ShowRows();
        _items.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < _rows.Count) AutomationProperties.SetName(e.Container, ServerConnection.Clean(_rows[e.Index].Path));
        };
        _folderFrame = Card(_folders);
        _detailScroll = new ScrollViewer { Content = _details, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _detailFrame = Card(_detailScroll);
        var listFrame = Card(new Panel { Children = { _items, _noItems } });
        Grid.SetColumn(listFrame, 2);
        Grid.SetColumn(_detailFrame, 4);
        _body.Children.Add(_folderFrame);
        _body.Children.Add(listFrame);
        _body.Children.Add(_detailFrame);
        var root = new DockPanel();
        ServerLibraryDialogs.Dock(root, _banner, Dock.Top);
        ServerLibraryDialogs.Dock(root, _status, Dock.Bottom);
        root.Children.Add(new Panel { Children = { _message, _body } });
        Content = root;

        _folders.FolderChanged += () =>
        {
            UpdateTools();
            if (_narrow) _folderFlyout.Hide();
            Start(LoadFilesAsync);
        };
        _items.SelectionChanged += (_, _) => { if (!_filling) SelectionMade(); };
        _items.DoubleTapped += (_, _) => OpenSelected();
        // Vor der Liste selbst: Sie nimmt die Eingabetaste sonst für die Auswahl
        _items.AddHandler(KeyDownEvent, OnListKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _revisions.SelectionChanged += (_, _) => UpdateRevisionButtons();
        _search.TextChanged += (_, _) =>
        {
            _typing.Stop();
            _typing.Start();
        };
        _search.KeyDown += OnSearchKey;
        _typing.Tick += (_, _) =>
        {
            _typing.Stop();
            if (_loaded) Start(LoadFilesAsync);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.F5 || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            Start(ReloadAllAsync);
        };
        SizeChanged += (_, e) => Arrange(e.NewSize.Width < NarrowBelow);
        this.WhileAttached(() =>
        {
            _state.ServerChanged += OnServerChanged;
            _state.ServerFilesChanged += OnFilesChanged;
        }, () =>
        {
            _state.ServerChanged -= OnServerChanged;
            _state.ServerFilesChanged -= OnFilesChanged;
            Stop();
        });
        Arrange(narrow: false, force: true);
        UpdateState();
    }

    // ================= Zustand (auch für Tests) =================

    /// <summary>Knöpfe und Suchfeld für die Werkzeugleiste der Seite.</summary>
    public IReadOnlyList<Control> Tools { get; }

    /// <summary>Die angezeigten Vorlagen.</summary>
    internal IReadOnlyList<FileItem> Files => _rows;

    /// <summary>Die gewählte Vorlage.</summary>
    internal FileItem? Selected => _items.SelectedItem as FileItem;

    /// <summary>Einzelheiten der gewählten Vorlage, sobald sie da sind.</summary>
    internal ServerFileView? View { get; private set; }

    /// <summary>Der letzte begonnene Vorgang (Tests warten darauf).</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Nur die Ordner im Klappfeld (Tests).</summary>
    internal bool IsNarrow => _narrow;

    /// <summary>Der Ordnerbaum (Tests).</summary>
    internal ServerFolderTree Folders => _folders;

    /// <summary>Fragt einen Text: Titel, Beschriftung, Vorgabe (Tests: feste Antwort).</summary>
    internal Func<string, string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Rückfrage Ja/Nein (Tests: feste Antwort).</summary>
    internal Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Fragt den Zielordner (Tests: feste Antwort).</summary>
    internal Func<FolderTree, FileItem, Task<ServerFolderChoice?>>? AskFolder { get; set; }

    /// <summary>Vergleichsfenster (Tests: ohne Fenster).</summary>
    internal Func<string, LabelComparison, Task>? ShowComparison { get; set; }

    /// <summary>Öffnet eine Adresse im Browser; liefert ein Problem als Satz (Tests: nichts).</summary>
    internal Func<Uri, string?> OpenLink { get; set; } = Services.Shell.OpenLink;

    /// <summary>„Auf dem Server speichern“ (Tests: ohne Fenster).</summary>
    internal Func<string?, Task<FileItem?>>? SaveDialog { get; set; }

    /// <summary>Wählt eine Vorlage nach ihrer Kennung.</summary>
    internal void Select(string? id)
    {
        _items.SelectedItem = Files.FirstOrDefault(f => f.Id == id);
        if (Selected is { } file) _items.ScrollIntoView(file);
    }

    /// <summary>Wählt Fassungen nach ihren Nummern (Tests).</summary>
    internal void SelectRevisions(params string[] numbers)
    {
        _revisions.SelectedItems?.Clear();
        foreach (var item in _revisions.Items.OfType<ListBoxItem>().Where(i => i.Tag is RevisionItem r && numbers.Contains(r.Number))) _revisions.SelectedItems?.Add(item);
    }

    private List<RevisionItem> SelectedRevisions => [.. (_revisions.SelectedItems ?? Array.Empty<object>()).OfType<ListBoxItem>().Select(i => i.Tag).OfType<RevisionItem>().OrderBy(r => r.CreatedAt)];

    private void ShowRows() => _items.ItemTemplate = new FuncDataTemplate<FileItem>((file, _) => file is null ? null : Row(file));

    /// <summary>Einfache Ansicht: nur die Liste.</summary>
    public bool Simple
    {
        get => _simple;
        set
        {
            if (_simple == value) return;
            _simple = value;
            ShowRows(); // die Zeilen sehen anders aus
            Arrange(_narrow, force: true);
            if (!value && Selected is not null) SelectionMade();
        }
    }

    /// <summary>Setzt den Fokus in das Suchfeld.</summary>
    public bool FocusSearch()
    {
        if (!_search.IsEffectivelyVisible || !_search.IsEffectivelyEnabled) return false;
        _search.Focus();
        _search.SelectAll();
        return true;
    }

    /// <summary>Zeigt die Werkzeuge in der Leiste der Seite oder nimmt sie heraus.</summary>
    public void ShowTools(bool on)
    {
        _toolsShown = on;
        UpdateTools();
    }

    /// <summary>Die Ansicht ist zu sehen: Stand holen.</summary>
    public void OnShown()
    {
        _shown = true;
        Start(() => ReloadAsync());
    }

    /// <summary>Nicht mehr zu sehen: laufende Anfragen abbrechen.</summary>
    public void OnHidden()
    {
        _shown = false;
        Stop();
    }

    private void Stop()
    {
        _typing.Stop();
        _loadWork?.Cancel();
        _detailWork?.Cancel();
    }

    /// <summary>
    /// Holt Ordner und Liste neu; Auswahl, Ordner und Suche bleiben. Auch für Änderungen, die andere gemacht haben. Wirft nicht.
    /// </summary>
    /// <param name="stay">Die Liste bleibt, wohin gerollt wurde; sonst rückt die gewählte Vorlage ins Bild.</param>
    public async Task ReloadAsync(bool stay = false)
    {
        if (!_state.Server.IsConfigured) return;
        var ct = Renew(ref _loadWork);
        try
        {
            await _state.Server.LoadSignInAsync();
            if (ct.IsCancellationRequested) return;
            CheckAccount();
            if (_state.Server.State == ServerState.SignedOut) return;
            _loading = true;
            UpdateState();
            var tree = await _state.ServerLibrary.FoldersAsync(ct);
            ct.ThrowIfCancellationRequested();
            CheckAccount(); // erst mit der ersten Antwort ist sicher, wer angemeldet ist
            _tree = tree;
            _folders.Fill(tree);
            await FillAsync(ct, stay);
            _loaded = true;
            _problem = null;
        }
        catch (ServerException ex)
        {
            _problem = ex.Message;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _loading = false;
                UpdateState();
            }
        }
    }

    private Task ReloadAllAsync()
    {
        // Ausdrücklich neu: auch Bilder, denn ein verknüpftes Logo kann sich geändert haben
        _state.ServerLibrary.ForgetPreviews();
        return ReloadAsync();
    }

    private async Task LoadFilesAsync()
    {
        if (!_loaded)
        {
            await ReloadAsync();
            return;
        }
        var ct = Renew(ref _loadWork);
        try
        {
            _status.Text = ServerStrings.Server_Library_Loading;
            await FillAsync(ct);
            _problem = null;
        }
        catch (ServerException ex)
        {
            _problem = ex.Message;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ct.IsCancellationRequested) UpdateState();
    }

    private async Task FillAsync(CancellationToken ct, bool stay = false)
    {
        var text = _search.Text?.Trim() ?? "";
        var (files, more) = await _state.ServerLibrary.TemplatesAsync(_folders.Folder?.Id, text, ct);
        ct.ThrowIfCancellationRequested();
        var keep = Selected?.Id;
        bool focused = _items.IsKeyboardFocusWithin;
        _filling = true;
        try
        {
            if (stay) UpdateRows(files);
            else _items.ItemsSource = _rows = new(files);
            _items.SelectedItem = _rows.FirstOrDefault(f => f.Id == keep);
        }
        finally
        {
            _filling = false;
        }
        if (!stay && Selected is { } file) _items.ScrollIntoView(file);
        if (focused) FocusList();
        _noItems.IsVisible = files.Count == 0;
        _noItems.Text = text.Length > 0 ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_NothingFound, text) : ServerStrings.Server_Library_Empty;
        _more = more;
        ShowCount();
        SelectionMade();
    }

    /// <summary>Wie viele Vorlagen die Liste zeigt – oder dass es mehr gibt, als sie zeigen kann.</summary>
    private void ShowCount() => _status.Text = _more ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_More, ServerLibrary.MaxFiles)
        : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Count, Files.Count, _state.Server.DisplayName);

    /// <summary>Gleicht die Zeilen einzeln ab: Unveränderte bleiben stehen, die Liste springt und flackert nicht.</summary>
    private void UpdateRows(IReadOnlyList<FileItem> files)
    {
        var ids = files.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        for (int i = _rows.Count - 1; i >= 0; i--)
            if (!ids.Contains(_rows[i].Id)) _rows.RemoveAt(i);
        for (int i = 0; i < files.Count; i++)
        {
            int at = i;
            while (at < _rows.Count && _rows[at].Id != files[i].Id) at++;
            if (at == _rows.Count)
            {
                _rows.Insert(i, files[i]);
                continue;
            }
            if (at != i) _rows.Move(at, i);
            if (_redraw || !Same(_rows[i], files[i])) _rows[i] = files[i];
        }
        _redraw = false;

        static bool Same(FileItem a, FileItem b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
    }

    /// <summary>Anderer Server oder andere Person: nichts vom alten Stand stehen lassen.</summary>
    private void CheckAccount()
    {
        var account = (_state.Server.Address?.AbsoluteUri, _state.Server.User?.Id);
        if (account == _account) return;
        // Dieselbe Person, deren Name gerade erst bekannt wurde, ist kein Wechsel
        bool changed = _account.Address is not null && (_account.Address != account.AbsoluteUri || _account.User is not null);
        _account = account;
        if (!changed) return;
        _loaded = false;
        _tree = null;
        _problem = null;
        _items.ItemsSource = _rows = [];
        _state.ServerLibrary.ForgetPreviews();
        ShowDetails(null, null);
    }

    private void OnServerChanged()
    {
        var state = _state.Server.State;
        var before = _account;
        CheckAccount();
        bool back = state == ServerState.Connected && _lastState is ServerState.Offline or ServerState.Incompatible or ServerState.SignedOut;
        _lastState = state;
        // Eigene Anfragen melden sich hier auch; neu geladen wird nur, wenn sich wirklich etwas geändert hat
        if (_shown && !_loading && _state.Server.IsConfigured && state != ServerState.SignedOut && (before != _account && !_loaded || back)) Start(() => ReloadAsync());
        else UpdateState();
    }

    /// <summary>
    /// Auf dem Server hat sich etwas geändert: Die Liste zeigt es, ohne dass Auswahl, Fokus oder Rollstand verloren gehen. Ein anderes Bild
    /// kann auch Vorlagen anders aussehen lassen, deren eigener Inhalt gleich blieb.
    /// </summary>
    private void OnFilesChanged(IReadOnlyList<LibraryChange> changes)
    {
        if (!_shown || !_state.Server.IsConfigured || _state.Server.State == ServerState.SignedOut) return;
        if (changes.Any(c => c.Kind != "file" || !c.Name.EndsWith(".plakette", StringComparison.OrdinalIgnoreCase)))
        {
            _state.ServerLibrary.ForgetPreviews();
            _redraw = true;
        }
        Start(() => ReloadAsync(stay: true));
    }

    // ================= Aussehen =================

    private void Arrange(bool narrow, bool force = false)
    {
        if (narrow == _narrow && !force) return;
        _narrow = narrow;
        bool folders = !narrow && !_simple;
        if (folders)
        {
            _folderFlyout.Content = null;
            _folderFrame.Child = _folders;
            _folders.Width = double.NaN;
            _folders.ClearValue(MaxHeightProperty);
        }
        else
        {
            _folderFrame.Child = null;
            _folders.Width = 280;
            _folders.MaxHeight = 320;
            _folderFlyout.Content = _folders;
        }
        _folderFrame.IsVisible = folders;
        _detailFrame.IsVisible = !_simple;
        _body.ColumnDefinitions = new ColumnDefinitions(_simple ? "0,0,*,0,0" : narrow ? "0,0,*,10,270" : "200,10,*,10,300");
        UpdateTools();
    }

    private void UpdateTools()
    {
        // Ohne Anmeldung gibt es nichts zu suchen und zu speichern; dort steht nur der Knopf zum Anmelden
        bool shown = _toolsShown && _state.Server.State != ServerState.SignedOut;
        _search.IsVisible = _refresh.IsVisible = shown;
        // Im kleinen Fenster nur Symbole; der Text steht im Hinweis
        foreach (var tool in (Button[])[_refresh, _saveCurrent, _newFolder])
            if (tool.Content is Panel { Children: [_, TextBlock text] }) text.IsVisible = !_narrow || _simple;
        bool canSave = OperatorRules.CanSave(_state.OperatorMode), usable = _loaded && _state.Server.State is not (ServerState.SignedOut or ServerState.Incompatible);
        bool online = usable && _state.Server.State != ServerState.Offline;
        _folderButton.IsVisible = shown && _narrow && !_simple;
        _folderName.Text = _folders.Folder is { } folder ? ServerConnection.Clean(folder.Name) : LibraryStrings.Library_Ui_AllFolders;
        AutomationProperties.SetName(_folderButton, ServerStrings.Server_Library_Folder + ": " + _folderName.Text);
        _open.IsVisible = shown && _simple;
        _open.IsEnabled = Selected is not null && !_acting;
        _saveCurrent.IsVisible = _newFolder.IsVisible = shown && canSave && !_simple;
        _folderButton.IsEnabled = _search.IsEnabled = usable;
        _refresh.IsEnabled = !_loading && _state.Server.State != ServerState.SignedOut;
        bool writes = _tree is { } tree && (tree.RootRights.Contains(FolderRight.Write) || tree.Items.Any(f => f.Rights.Contains(FolderRight.Write)));
        Refuse(_saveCurrent, !online ? _state.Server.Problem ?? "" : writes ? null : ServerStrings.Server_Library_NoWrite);
        Refuse(_newFolder, !online ? _state.Server.Problem ?? "" : _folders.CanWrite ? null : ServerStrings.Server_Library_FolderReadOnly);
    }

    /// <summary>Zeigt Liste, Hinweis oder die Meldung, die an ihrer Stelle steht.</summary>
    private void UpdateState()
    {
        var server = _state.Server;
        (string Text, string? Button)? message = server.State switch
        {
            ServerState.SignedOut => (string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_SignedOut, server.DisplayName), ServerStrings.Server_SignIn_Button),
            ServerState.Incompatible => (server.Problem ?? "", ServerStrings.Server_Connect_Again),
            _ when _loaded => null,
            _ when _problem is { } problem && !_loading => (problem, ServerStrings.Server_Connect_Again),
            _ => (string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Connecting, server.DisplayName), null),
        };
        _message.IsVisible = message is not null;
        _body.IsVisible = _status.IsVisible = message is null;
        if (message is { } shown)
        {
            _messageText.Text = shown.Text;
            _messageButton.Content = shown.Button;
            AutomationProperties.SetName(_messageButton, shown.Button);
            _messageButton.IsVisible = shown.Button is not null;
        }
        var trouble = server.State == ServerState.Offline ? server.Problem ?? _problem : _problem;
        _banner.IsVisible = message is null && trouble is not null;
        _bannerText.Text = trouble is null ? "" : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_LastKnown, trouble);
        UpdateTools();
        // Ohne Verbindung geht in den Einzelheiten nur noch das Öffnen der Kopie auf diesem Computer
        if (View is { } view && _offlineShown != IsOffline) ShowDetails(view.File, view);
    }

    private bool _offlineShown;

    private bool IsOffline => _state.Server.State == ServerState.Offline;

    /// <summary>Anmelden oder noch einmal versuchen, je nachdem, was fehlt.</summary>
    private async Task RecoverAsync()
    {
        if (_state.Server.State == ServerState.SignedOut && !await ServerDialogs.ConnectAsync(this, _state)) return;
        if (_state.Server.State == ServerState.Incompatible) await _state.Server.ConnectAsync(again: true);
        await (Running = ReloadAsync());
    }

    private Control Row(FileItem file)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 2) };
        grid.Children.Add(Picture(file, ThumbnailPixels, new Size(60, 48)));
        var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = DisplayName(file), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
        name.Classes.Add("bodyStrong");
        text.Children.Add(name);
        var folder = FolderOf(file);
        text.Children.Add(Small(_simple ? folder : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Line, folder, StateLine(file)), wrap: false));
        if (file.CheckedOut is { } held && !_simple) text.Children.Add(LockLine(held.Mine ? ServerStrings.Server_Library_LockMine : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_LockOther, ServerConnection.Clean(held.By?.Name))));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private static string DisplayName(FileItem file) => Path.GetFileNameWithoutExtension(ServerConnection.Clean(file.Name));

    private static string FolderOf(FileItem file)
    {
        var path = ServerConnection.Clean(file.Path);
        return path.LastIndexOf('/') is > 0 and var cut ? path[..cut] : ServerStrings.Server_Library_Root;
    }

    /// <summary>Nummer der Fassung, danach Schritt der Freigabe und „stillgelegt“.</summary>
    private static string StateLine(FileItem file) => string.Join(" · ", new[]
    {
        ServerConnection.Clean(file.Revision), ServerConnection.Clean(file.State?.StepName), file.Retired ? ServerStrings.Server_Library_Retired : "",
    }.Where(p => p.Length > 0));

    private static Grid LockLine(string text)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 5 };
        var icon = new TextBlock { Text = "\ue72e", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        icon.Classes.Add("icon");
        line.Children.Add(icon);
        var words = Small(text);
        Grid.SetColumn(words, 1);
        line.Children.Add(words);
        return line;
    }

    /// <summary>Bild einer Vorlage auf weißem Grund; geholt wird es, wenn es zu sehen ist.</summary>
    private Border Picture(FileItem file, int pixels, Size box)
    {
        var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        var frame = new Border { Child = image, Background = Brushes.White, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(3), Width = box.Width, Height = box.Height };
        frame.SetResource(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        CancellationTokenSource? work = null;
        frame.AttachedToVisualTree += (_, _) =>
        {
            if (image.Source is null) _ = LoadAsync(Renew(ref work));
        };
        frame.DetachedFromVisualTree += (_, _) => work?.Cancel();
        return frame;

        async Task LoadAsync(CancellationToken ct)
        {
            try
            {
                if (await _state.ServerLibrary.PreviewAsync(file, pixels, ct) is not { } png) return;
                var bitmap = await Task.Run(() =>
                {
                    using var stream = new MemoryStream(png);
                    return new Bitmap(stream);
                }, ct);
                if (!ct.IsCancellationRequested) image.Source = bitmap;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is ServerException or ArgumentException or InvalidOperationException)
            {
                // Kein lesbares Bild: Der Name sagt genug
            }
        }
    }

    // ================= Einzelheiten =================

    private void SelectionMade()
    {
        UpdateTools();
        if (_simple) return;
        var file = Selected;
        if (file is null)
        {
            _detailWork?.Cancel();
            ShowDetails(null, null);
            return;
        }
        // Dieselbe Datei noch einmal: Das Alte bleibt stehen, bis das Neue da ist
        if (View?.File.Id != file.Id) ShowDetails(file, null);
        var ct = Renew(ref _detailWork);
        Running = Task.WhenAll(Running, LoadAsync());

        async Task LoadAsync()
        {
            try
            {
                var view = await _state.ServerLibrary.ViewAsync(file.Id, ct);
                if (!ct.IsCancellationRequested) ShowDetails(view.File, view);
            }
            catch (ServerException ex)
            {
                if (!ct.IsCancellationRequested && View is null) ShowDetails(file, null, ex.Message);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private Button? _view, _compare, _restore;
    private string? _restoreRefusal;

    /// <summary>Baut die rechte Seite: ohne <paramref name="view"/> nur Bild und Name, solange die Einzelheiten unterwegs sind.</summary>
    private void ShowDetails(FileItem? file, ServerFileView? view, string? problem = null)
    {
        bool focused = _details.IsKeyboardFocusWithin, same = View is not null && View.File.Id == file?.Id;
        var pressed = focused ? (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button)?.Tag as string : null;
        var chosen = same ? SelectedRevisions.Select(r => r.Number).ToArray() : [];
        var offset = _detailScroll.Offset;
        View = view;
        _offlineShown = IsOffline;
        _details.Children.Clear();
        _revisions.Items.Clear();
        _view = _compare = _restore = null;
        if (file is null)
        {
            _details.Children.Add(Small(LibraryStrings.Library_Ui_SelectTemplate));
            return;
        }
        var picture = Picture(file, PicturePixels, new Size(double.NaN, _narrow ? 90 : 150));
        picture.HorizontalAlignment = HorizontalAlignment.Stretch;
        _details.Children.Add(picture);
        var name = new TextBlock { Text = DisplayName(file), TextWrapping = TextWrapping.Wrap, Tag = "detailName" };
        name.Classes.Add("bodyStrong");
        _details.Children.Add(name);
        _details.Children.Add(Small(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Line, FolderOf(file), StateLine(file))));
        if (file.CheckedOut is { } held)
            _details.Children.Add(LockLine(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_LockSince,
                held.Mine ? ServerStrings.Server_Library_LockMine : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_LockOther, ServerConnection.Clean(held.By?.Name)), Local(held.Since))));

        bool canSave = OperatorRules.CanSave(_state.OperatorMode);
        var offline = IsOffline ? _state.Server.Problem ?? "" : null;
        string? Refusal(string action) => offline ?? (view!.File.Can(action) ? null : view.Reasons.GetValueOrDefault(action) ?? "");
        _details.Children.Add(Act("\ue838", LibraryStrings.Library_Ui_Open, () => OpenAsync(file), null));
        if (view is null)
        {
            _details.Children.Add(Small(problem ?? ServerStrings.Server_Library_Loading));
            return;
        }
        file = view.File;
        if (canSave && file.CheckedOut is { Mine: true })
        {
            _details.Children.Add(Act("\ue73e", ServerStrings.Server_CheckIn_Menu, () => CheckInAsync(file), Refusal("checkIn")));
            _details.Children.Add(Act("\ue711", ServerStrings.Server_Discard_Button, () => DiscardAsync(file), Refusal("discard")));
            Explain(Refusal("checkIn"), Refusal("discard"));
        }
        else if (canSave)
        {
            _details.Children.Add(Act("\ue72e", ServerStrings.Server_CheckOut_Button, () => CheckOutAsync(file), Refusal("checkOut")));
            // Wer die Datei hat, steht schon oben
            if (file.CheckedOut is null) Explain(Refusal("checkOut"));
        }
        _details.Children.Add(Act("\ue71b", ServerStrings.Server_Library_Browser, () => BrowseAsync(file), offline));

        // Freigabe
        if (view.Approval is { } approval)
        {
            _details.Children.Add(Section(ServerStrings.Server_Library_Approval));
            if (view.ActiveApproval is { } active)
            {
                _details.Children.Add(Small(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_ApprovalStep, ServerConnection.Clean(active.Revision), ServerConnection.Clean(active.Step.Name), Local(active.Since))));
                if (active.Comment is { Length: > 0 } comment) _details.Children.Add(Small("„" + ServerConnection.Clean(comment) + "“"));
            }
            _details.Children.Add(Small(file.PublishedRevision is { } published ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_ApprovalPublished, ServerConnection.Clean(published)) : ServerStrings.Server_Library_ApprovalNone));
            if (canSave && view.ActiveApproval is { } moving)
            {
                var refusals = new List<string?>();
                foreach (var transition in moving.Transitions)
                {
                    var label = ServerConnection.Clean(transition.Name);
                    if (transition.Signature) label = string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_TransitionBrowser, label);
                    var refusal = offline ?? (transition.Refusal is null ? null : view.TransitionReasons.GetValueOrDefault(transition.To) ?? "");
                    refusals.Add(refusal);
                    _details.Children.Add(Act(transition.Signature ? "\ue71b" : "\ue8fd", label, () => transition.Signature ? BrowseAsync(file) : TransitAsync(file, moving, transition), refusal));
                }
                Explain([.. refusals]);
            }
        }

        // Fassungen
        _details.Children.Add(Section(ServerStrings.Server_Library_Revisions));
        foreach (var revision in view.Revisions) _revisions.Items.Add(RevisionRow(revision, view.Approval is not null));
        _details.Children.Add(_revisions);
        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        _view = Act("\ue8a5", ServerStrings.Server_Library_RevisionView, () => ViewRevisionAsync(file), null, stretch: false);
        _compare = Act("\ue8c8", LibraryStrings.Library_Ui_Compare, () => CompareAsync(file), null, stretch: false);
        buttons.Children.Add(_view);
        buttons.Children.Add(_compare);
        _restoreRefusal = Refusal("rollback");
        if (canSave)
        {
            _restore = Act("\ue81c", ServerStrings.Server_Library_RevisionRestore, () => RestoreAsync(file), null, stretch: false);
            buttons.Children.Add(_restore);
        }
        _details.Children.Add(buttons);
        if (canSave && view.Revisions.Count > 1) Explain(_restoreRefusal);

        // Ordnen
        if (canSave)
        {
            _details.Children.Add(Section(LibraryStrings.Library_Ui_Organize));
            _details.Children.Add(Act("\ue8a5", ServerStrings.Server_Library_Rename, () => RenameAsync(file), Refusal("rename")));
            _details.Children.Add(Act("\ue838", ServerStrings.Server_Library_Move, () => MoveAsync(file), Refusal("move")));
            _details.Children.Add(Act("\ue74d", LibraryStrings.Library_Ui_Delete, () => DeleteAsync(file), Refusal("delete")));
            Explain(Refusal("rename"), Refusal("move"), Refusal("delete"));
        }
        SelectRevisions(chosen);
        UpdateRevisionButtons();
        _details.IsEnabled = !_acting;
        if (!same) _detailScroll.Offset = default;
        else Dispatcher.UIThread.Post(() => _detailScroll.Offset = offset, DispatcherPriority.Loaded);
        // Der Knopf mit dem Fokus ist neu; gibt es ihn nicht mehr, geht es in der Liste mit der Tastatur weiter
        if (!focused) return;
        if (same && pressed is not null && _details.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Tag, pressed)) is { IsEffectivelyEnabled: true } button)
            Dispatcher.UIThread.Post(() => button.Focus(), DispatcherPriority.Loaded);
        else FocusList();
    }

    private static ListBoxItem RevisionRow(RevisionItem revision, bool approval)
    {
        var head = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = string.Join(" · ", new[] { ServerConnection.Clean(revision.Number), revision.Latest ? ServerStrings.Server_Library_RevisionLatest : "", approval && revision is { Published: true, State: null } ? ServerStrings.Server_Library_RevisionPublished : "", ServerConnection.Clean(revision.State?.StepName) }.Where(p => p.Length > 0)),
        };
        head.Classes.Add("bodyStrong");
        var text = new StackPanel { Children = { head, Small(ServerConnection.Clean(revision.CreatedBy?.Name) + " · " + Local(revision.CreatedAt)) } };
        if (revision.Comment is { Length: > 0 } comment) text.Children.Add(Small(ServerConnection.Clean(comment)));
        var row = new ListBoxItem { Content = text, Tag = revision, Padding = new Thickness(8, 5) };
        AutomationProperties.SetName(row, head.Text + " " + ServerConnection.Clean(revision.Comment));
        return row;
    }

    private void UpdateRevisionButtons()
    {
        if (_view is null || _compare is null) return;
        var chosen = SelectedRevisions;
        var offline = IsOffline ? _state.Server.Problem ?? "" : null;
        Refuse(_view, offline ?? (chosen.Count == 1 ? null : ServerStrings.Server_Library_PickOne));
        Refuse(_compare, offline ?? (chosen.Count == 2 || chosen is [{ Latest: false }] ? null : ServerStrings.Server_Library_PickCompare));
        if (_restore is not null) Refuse(_restore, _restoreRefusal ?? (chosen is [{ Latest: false }] ? null : ServerStrings.Server_Library_PickOlder));
    }

    /// <summary>Schaltet einen Knopf aus und nennt den Grund im Hinweis, auch für Vorlesehilfen; null = an.</summary>
    private static void Refuse(Button button, string? reason)
    {
        button.IsEnabled = reason is null;
        var text = AutomationProperties.GetName(button);
        ToolTip.SetTip(button, string.IsNullOrEmpty(reason) ? text : reason);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetHelpText(button, reason ?? "");
    }

    /// <summary>Die Gründe unter den Knöpfen, jeden einmal.</summary>
    private void Explain(params string?[] reasons)
    {
        if (IsOffline) return; // steht schon über der Liste
        foreach (var reason in reasons.Where(r => !string.IsNullOrEmpty(r)).Distinct())
        {
            var line = Small(reason!);
            line.Tag = "reason";
            line.Margin = new Thickness(2, 0, 0, 0);
            _details.Children.Add(line);
        }
    }

    private Button Act(string glyph, string text, Func<Task> work, string? refusal, bool stretch = true)
    {
        var button = Options.OptionsBuilder.Button(glyph, text, () => Ui.Run(_state, () => Running = work(), text));
        button.Tag = text;
        if (stretch)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
        }
        if (refusal is not null) Refuse(button, refusal);
        return button;
    }

    // ================= Befehle =================

    /// <summary>
    /// Führt eine Änderung auf dem Server aus: solange sind die Einzelheiten aus, danach kommt der neue Stand. Ein Problem wird gemeldet.
    /// </summary>
    private async Task DoAsync(Func<Task> work)
    {
        if (_acting) return;
        _acting = true;
        bool focused = _details.IsKeyboardFocusWithin;
        _details.IsEnabled = false;
        UpdateTools();
        try
        {
            await work();
        }
        catch (ServerException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
        finally
        {
            _acting = false;
            _details.IsEnabled = true;
        }
        // Auch nach einem Fehler: Meist passt dann der gezeigte Stand nicht mehr
        await ReloadAsync();
        if (focused) FocusList();
    }

    private void OpenSelected()
    {
        if (Selected is { } file) Ui.Run(_state, () => Running = OpenAsync(file), LibraryStrings.Library_Ui_Open);
    }

    /// <summary>Öffnet die Vorlage im Designer (bzw. zum Drucken, wenn es keinen gibt).</summary>
    internal async Task OpenAsync(FileItem file)
    {
        if (_acting) return;
        _acting = true;
        UpdateTools();
        _status.Text = ServerStrings.Server_Library_Loading;
        var from = _state.CurrentPage;
        try
        {
            if (await _state.OpenServerFileAsync(file.Id)) _state.ShowOpened(from);
        }
        finally
        {
            _acting = false;
            ShowCount();
            UpdateTools();
        }
    }

    /// <summary>„Auschecken und bearbeiten“: öffnet die Vorlage und checkt sie aus.</summary>
    internal async Task CheckOutAsync(FileItem file)
    {
        var from = _state.CurrentPage;
        if (!await _state.OpenServerFileAsync(file.Id)) return;
        if (await _state.CheckOutServerAsync()) _state.ShowOpened(from);
        else await ReloadAsync();
    }

    /// <summary>Checkt ein, nach der Frage nach dem Kommentar.</summary>
    internal async Task CheckInAsync(FileItem file)
    {
        var path = ServerConnection.Clean(file.Path);
        var comment = AskText is { } ask ? await ask(ServerStrings.Server_CheckIn_Title, ServerStrings.Server_CheckIn_Comment, "") : await ServerDialogs.AskCheckInAsync(this, path, _state.Server.CommentRequired);
        if (comment is null) return;
        await DoAsync(() => _state.CheckInServerFileAsync(file.Id, comment));
    }

    /// <summary>Verwirft nach Rückfrage die eigenen Änderungen.</summary>
    internal async Task DiscardAsync(FileItem file)
    {
        if (!await AskConfirm(ServerStrings.Server_Discard_Button, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Discard_Text, ServerConnection.Clean(file.Path)))) return;
        await DoAsync(() => _state.DiscardServerFileAsync(file.Id));
    }

    /// <summary>Öffnet die Seite der Datei im Browser.</summary>
    internal async Task BrowseAsync(FileItem file)
    {
        try
        {
            if (OpenLink(await _state.ServerLibrary.PageOfAsync(file)) is { } problem) _state.Report(NoticeKind.Error, problem);
        }
        catch (ServerException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
    }

    /// <summary>Ein Übergang der Freigabe, der keine Unterschrift braucht.</summary>
    internal async Task TransitAsync(FileItem file, RevisionApproval revision, Transition transition)
    {
        var name = ServerConnection.Clean(transition.Name);
        var path = ServerConnection.Clean(file.Path);
        var comment = await Ask(name, transition.CommentRequired ? ServerStrings.Server_Library_CommentRequired : LibraryStrings.Library_Ui_Comment,
            string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_TransitionInfo, path, ServerConnection.Clean(revision.Revision), name), "", name, transition.CommentRequired, lines: true);
        if (comment is null) return;
        await DoAsync(async () =>
        {
            await _state.ServerLibrary.TransitAsync(file.Id, revision, transition, comment);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_TransitionDone, path, name));
            await _state.RefreshServerTabAsync(file.Id);
        });
    }

    /// <summary>Öffnet die gewählte Fassung als neues Etikett.</summary>
    internal async Task ViewRevisionAsync(FileItem file)
    {
        if (SelectedRevisions is not [{ } revision]) return;
        var from = _state.CurrentPage;
        if (await _state.OpenServerRevisionAsync(file.Id, revision.Number)) _state.ShowOpened(from);
    }

    /// <summary>Vergleicht zwei gewählte Fassungen oder eine ältere mit der neuesten.</summary>
    internal async Task CompareAsync(FileItem file)
    {
        var chosen = SelectedRevisions;
        var before = chosen.Count > 0 ? chosen[0].Number : null;
        var after = chosen.Count == 2 ? chosen[1].Number : View?.Revisions.FirstOrDefault(r => r.Latest)?.Number;
        if (before is null || after is null || before == after) return;
        if (await _state.CompareServerRevisionsAsync(file.Id, before, after) is not { } comparison) return;
        var title = string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_CompareTitle, DisplayName(file), before, after);
        if (ShowComparison is { } show) await show(title, comparison);
        else await LibraryDialogs.ShowComparisonAsync(this, title, comparison);
    }

    /// <summary>Macht den Inhalt der gewählten Fassung zur neuesten.</summary>
    internal async Task RestoreAsync(FileItem file)
    {
        if (SelectedRevisions is not [{ Latest: false } revision]) return;
        var (path, number) = (ServerConnection.Clean(file.Path), ServerConnection.Clean(revision.Number));
        var comment = await Ask(ServerStrings.Server_Library_RevisionRestore.TrimEnd('…'), _state.Server.CommentRequired ? ServerStrings.Server_Library_CommentRequired : LibraryStrings.Library_Ui_Comment,
            string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_RestoreInfo, path, number),
            string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_RestoreComment, number), ServerStrings.Server_Library_RevisionRestore.TrimEnd('…'), _state.Server.CommentRequired, lines: true);
        if (comment is null) return;
        await DoAsync(async () =>
        {
            var now = await _state.ServerLibrary.RollbackAsync(file.Id, revision.Number, comment);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Restored, path, number, ServerConnection.Clean(now.Revision)));
            await _state.RefreshServerTabAsync(file.Id);
        });
    }

    /// <summary>Benennt die Datei um; die Endung darf fehlen.</summary>
    internal async Task RenameAsync(FileItem file)
    {
        var old = ServerConnection.Clean(file.Name);
        var typed = await Ask(ServerStrings.Server_Library_Rename.TrimEnd('…'), ServerStrings.Server_Library_NewName, null, old, ServerStrings.Server_Library_Rename.TrimEnd('…'), required: true, lines: false);
        if (string.IsNullOrWhiteSpace(typed) || typed.Trim() == old) return;
        await DoAsync(async () =>
        {
            var now = await _state.ServerLibrary.RenameAsync(file, typed);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Renamed, old, ServerConnection.Clean(now.Name)));
            await _state.RefreshServerTabAsync(file.Id);
        });
    }

    /// <summary>Verschiebt die Datei in einen anderen Ordner.</summary>
    internal async Task MoveAsync(FileItem file)
    {
        if (_tree is not { } tree) return;
        var choice = AskFolder is { } ask ? await ask(tree, file) : await ServerLibraryDialogs.AskFolderAsync(this, tree, file);
        if (choice is null || choice.Folder?.Id == file.FolderId) return;
        await DoAsync(async () =>
        {
            var now = await _state.ServerLibrary.MoveAsync(file.Id, choice.Folder?.Id);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Moved, ServerConnection.Clean(file.Name), ServerConnection.Clean(now.Path)));
            await _state.RefreshServerTabAsync(file.Id);
        });
    }

    /// <summary>Legt die Datei nach Rückfrage in den Papierkorb des Servers.</summary>
    internal async Task DeleteAsync(FileItem file)
    {
        var path = ServerConnection.Clean(file.Path);
        if (!await AskConfirm(LibraryStrings.Library_Ui_Delete, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_DeleteText, path))) return;
        await DoAsync(async () =>
        {
            await _state.ServerLibrary.DeleteAsync(file);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Deleted, path));
            await _state.RefreshServerTabAsync(file.Id);
        });
    }

    /// <summary>Neuer Ordner im gewählten.</summary>
    internal async Task NewFolderAsync()
    {
        var name = await Ask(LibraryStrings.Library_Ui_NewFolder.TrimEnd('…'), LibraryStrings.Library_Ui_FolderName, null, "", LibraryStrings.Library_Ui_Ok, required: true, lines: false);
        if (string.IsNullOrWhiteSpace(name)) return;
        string? created = null;
        await DoAsync(async () =>
        {
            var folder = await _state.ServerLibrary.CreateFolderAsync(_folders.Folder?.Id, name);
            created = folder.Id;
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_FolderCreated, ServerConnection.Clean(folder.Path)));
        });
        if (created is not null) _folders.Select(created);
    }

    /// <summary>Das offene Etikett als neue Datei in den gewählten Ordner.</summary>
    internal async Task SaveCurrentAsync()
    {
        var folder = _folders.CanWrite ? _folders.Folder?.Id : null;
        var saved = SaveDialog is { } dialog ? await dialog(folder) : await ServerLibraryDialogs.SaveAsync(this, _state, folder);
        if (saved is null) return;
        await ReloadAsync();
        Select(saved.Id);
    }

    // ================= Tastatur =================

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || Selected is not { } file) return;
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelected();
                break;
            case Key.F2 when Offers("rename"):
                Ui.Run(_state, () => Running = RenameAsync(View!.File), ServerStrings.Server_Library_Rename);
                break;
            case Key.Delete when Offers("delete"):
                Ui.Run(_state, () => Running = DeleteAsync(View!.File), LibraryStrings.Library_Ui_Delete);
                break;
            default:
                return;
        }
        e.Handled = true;

        bool Offers(string action) => !_simple && !IsOffline && OperatorRules.CanSave(_state.OperatorMode) && View is { } view && view.File.Id == file.Id && view.File.Can(action);
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(_search.Text)) _search.Text = "";
        else if (e.Key == Key.Down && Files.Count > 0)
        {
            if (Selected is null) _items.SelectedIndex = 0;
            FocusList();
        }
        else return;
        e.Handled = true;
    }

    /// <summary>Fokus auf die gewählte Vorlage, sobald die Liste steht.</summary>
    private void FocusList() => Dispatcher.UIThread.Post(() =>
    {
        _items.UpdateLayout(); // die Zeilen entstehen erst beim Anordnen
        if (Selected is { } file && _items.ContainerFromItem(file) is { } row) row.Focus();
        else _items.Focus();
    }, DispatcherPriority.Loaded);

    // ================= Hilfen =================

    /// <summary>Beginnt eine Anfrage, deren Ergebnis die Ansicht selbst zeigt.</summary>
    private void Start(Func<Task> work) => Ui.Run(_state, () => Running = work(), ServerStrings.Server_Library_List);

    private static CancellationToken Renew(ref CancellationTokenSource? work)
    {
        work?.Cancel();
        work = new CancellationTokenSource();
        return work.Token;
    }

    private Task<string?> Ask(string title, string label, string? info, string initial, string ok, bool required, bool lines) =>
        AskText is { } ask ? ask(title, label, initial) : ServerLibraryDialogs.AskAsync(this, title, label, info, initial, ok, required, lines);

    private Task<bool> AskConfirm(string title, string text) => Confirm is { } confirm ? confirm(title, text) : Dialogs.ConfirmAsync(this, title, text, warning: true);

    private static string Local(DateTimeOffset time) => time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static Button Tool(string glyph, string text, Action click)
    {
        var button = Options.OptionsBuilder.Button(glyph, text, click);
        button.Tag = text;
        ToolTip.SetTip(button, text);
        return button;
    }

    private static Border Card(Control content)
    {
        var border = new Border { Child = content, Padding = new Thickness(6) };
        border.Classes.Add("card");
        return border;
    }

    private static TextBlock Small(string text, bool wrap = true)
    {
        var block = new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis };
        block.Classes.Add("caption");
        return block;
    }

    private static TextBlock Section(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 2) };
        block.Classes.Add("bodyStrong");
        return block;
    }
}
