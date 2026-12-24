// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Plakette.Cli.Batch;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.UI.Server;

namespace Plakette.UI.Library;

/// <summary>
/// Seite <i>Bibliothek</i> (E11, Kapitel 14 IC-602 … IC-610, UI-030, UI-056, UI-061, UI-175 … UI-178, UI-936 … UI-938):
/// links die Ordner, in der Mitte die Vorlagen mit Vorschaubild, Version, Zustand und Schlagwörtern (Suche und Filter),
/// rechts die gewählte Vorlage mit Öffnen, Aus-/Einchecken, Freigeben, Schlagwörtern, Beschreibung, Verlauf (Vergleich,
/// Zurückrollen) und Papierkorb. Oben die Wahl der Bibliothek (mehrere möglich, lokal oder Netzlaufwerk) und die
/// Verbindungsprüfung. Ist eine Setzerei eingerichtet, steht sie als weitere Quelle in der Auswahl; ihre Vorlagen zeigt
/// <see cref="ServerLibraryView"/>. Die einfache Ansicht zeigt nur diese.
/// </summary>
internal sealed class LibraryPage : UserControl, IPage, ISearchPage
{
    private readonly AppState _state;
    private readonly ComboBox _libraries = new() { MinWidth = 240, Tag = "libraries" };
    private readonly TextBox _search = new() { Width = 220, Tag = "search" };
    private readonly ComboBox _tag = new() { MinWidth = 140, Tag = "tag" };
    private readonly ToggleButton _trashToggle = new() { Tag = "trashToggle" };
    private readonly ListBox _folders = new() { Tag = "folders" };
    private readonly ListBox _items = new() { Tag = "items" };
    private readonly StackPanel _details = new() { Spacing = 6, Tag = "details" };
    private readonly ListBox _versions = new() { SelectionMode = SelectionMode.Multiple, MaxHeight = 220, Tag = "versions" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Tag = "status" };
    private readonly StackPanel _empty = new() { Spacing = 8, Tag = "empty" };
    private readonly Grid _body;
    private readonly ServerLibraryView _server;
    private readonly List<Control> _localTools = [];
    private readonly Button _connect;
    private bool _serverShown;
    private bool _loading;
    private bool _shown;

    /// <inheritdoc/>
    public bool FocusSearch()
    {
        if (_serverShown) return _server.FocusSearch();
        if (!_search.IsEffectivelyVisible || !_search.IsEffectivelyEnabled) return false;
        _search.Focus();
        _search.SelectAll();
        return true;
    }

    internal LibraryPage(AppState state)
    {
        _state = state;
        Focusable = false;
        _search.PlaceholderText = LibraryStrings.Library_Ui_SearchHint;
        Avalonia.Automation.AutomationProperties.SetName(_search, LibraryStrings.Library_Ui_Search);
        Avalonia.Automation.AutomationProperties.SetName(_libraries, LibraryStrings.Library_Ui_Library);
        Avalonia.Automation.AutomationProperties.SetName(_tag, LibraryStrings.Library_Ui_TagFilter);
        _trashToggle.Content = LibraryStrings.Library_Ui_Trash;
        ToolTip.SetTip(_trashToggle, LibraryStrings.Library_Ui_TrashTip);

        var bar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        bar.Children.Add(_libraries);
        bar.Children.Add(ToolButton("\ue72c", LibraryStrings.Library_Ui_Refresh, () => Reload()));
        bar.Children.Add(ToolButton("\ue838", LibraryStrings.Library_Ui_AddLibrary, () => Ui.Run(_state, AddLibraryAsync, LibraryStrings.Library_Ui_AddLibrary)));
        bar.Children.Add(ToolButton("\ue73e", LibraryStrings.Library_Ui_Test, TestConnection));
        bar.Children.Add(_search);
        bar.Children.Add(_tag);
        bar.Children.Add(ToolButton("\ue74e", LibraryStrings.Library_Ui_SaveCurrent, () => Ui.Run(_state, SaveCurrentAsync, LibraryStrings.Library_Ui_SaveCurrent)));
        bar.Children.Add(ToolButton("\ue710", LibraryStrings.Library_Ui_NewFolder, () => Ui.Run(_state, NewFolderAsync, LibraryStrings.Library_Ui_NewFolder)));
        bar.Children.Add(_trashToggle);
        _localTools.AddRange(bar.Children.Skip(1));
        _connect = ToolButton("\ue71b", ServerStrings.Server_Connect_Offer, () => Ui.Run(_state, ConnectServerAsync, ServerStrings.Server_Connect_Title));
        // Ein Angebot, keine Lücke: Der Hinweis sagt, dass Plakette auch ohne Server vollständig ist
        ToolTip.SetTip(_connect, ServerStrings.Server_Options_Desc);
        bar.Children.Add(_connect);
        _server = new ServerLibraryView(state) { IsVisible = false };
        bar.Children.AddRange(_server.Tools);
        var barCard = new Border { Child = bar, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 10) };
        barCard.Classes.Add("card");

        _body = new Grid { ColumnDefinitions = new ColumnDefinitions("180,10,*,10,300") };
        _body.Children.Add(Card(_folders, 0));
        _body.Children.Add(Card(_items, 2));
        _body.Children.Add(Card(new ScrollViewer { Content = _details, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 4));

        var root = new DockPanel { Margin = new Thickness(36, 0, 24, 16) };
        DockPanel.SetDock(barCard, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(barCard);
        root.Children.Add(_status);
        root.Children.Add(new Panel { Children = { _server, _empty, _body } });
        Content = root;

        _libraries.SelectionChanged += (_, _) => { if (!_loading) Reload(keepLibrary: true); };
        _search.TextChanged += (_, _) => { if (!_loading) FillItems(); };
        _tag.SelectionChanged += (_, _) => { if (!_loading) FillItems(); };
        _folders.SelectionChanged += (_, _) => { if (!_loading) FillItems(); };
        _items.SelectionChanged += (_, _) => { if (!_loading) ShowDetails(); };
        _trashToggle.IsCheckedChanged += (_, _) => { if (!_loading) FillItems(); };
        _items.DoubleTapped += (_, _) => { if (SelectedEntry is not null) Ui.Run(_state, () => OpenAsync(SelectedEntry, checkOut: false), LibraryStrings.Library_Ui_Open); };
        this.WhileAttached(() => _state.LibraryChanged += OnLibraryChanged, () => _state.LibraryChanged -= OnLibraryChanged);
        SimpleView.Watch(this, _state, simple =>
        {
            _server.Simple = simple;
            if (_shown) Reload();
        });
    }

    // ================= Zustand (auch für Tests) =================

    /// <summary>Die Vorlagen der Setzerei; null, wenn eine andere Quelle gewählt ist.</summary>
    internal ServerLibraryView? Server => _serverShown ? _server : null;

    /// <summary>Die gewählte Bibliothek; null = keine eingerichtet bzw. nicht erreichbar.</summary>
    internal TemplateLibrary? Library { get; private set; }

    /// <summary>Die angezeigten Vorlagen.</summary>
    internal IReadOnlyList<LibraryEntry> Entries { get; private set; } = [];

    /// <summary>Die angezeigten Einträge des Papierkorbs.</summary>
    internal IReadOnlyList<LibraryTrashEntry> TrashEntries { get; private set; } = [];

    /// <summary>Die gewählte Vorlage.</summary>
    internal LibraryEntry? SelectedEntry => _items.SelectedItem is Control { Tag: LibraryEntry entry } ? entry : null;

    /// <summary>Der gewählte Eintrag im Papierkorb.</summary>
    internal LibraryTrashEntry? SelectedTrash => _items.SelectedItem is Control { Tag: LibraryTrashEntry entry } ? entry : null;

    /// <summary>Die gewählten Versionen im Verlauf (aufsteigend).</summary>
    internal IReadOnlyList<int> SelectedVersions => _versions.SelectedItems?.OfType<Control>().Select(c => c.Tag).OfType<LibraryVersion>()
        .Select(v => v.Number).Order().ToList() ?? [];

    /// <summary>Ordner für „Verknüpfung zum Drucken“ (Standard: der Desktop; Tests: ein Temp-Ordner).</summary>
    internal string DesktopFolder { get; set; } = ShortcutWriter.DesktopFolder;

    /// <summary>Kommentar-Abfrage (Tests: feste Antwort statt Fenster).</summary>
    internal Func<string, string, string?, Task<string?>>? AskText { get; set; }

    /// <summary>Rückfrage Ja/Nein (Tests: feste Antwort).</summary>
    internal Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Wählt eine Vorlage aus (Tests, Suche).</summary>
    internal void Select(string path)
    {
        var item = _items.Items.OfType<Control>().FirstOrDefault(c => c.Tag is LibraryEntry e && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        _items.SelectedItem = item;
    }

    /// <summary>Setzt den Suchtext (Tests).</summary>
    internal void SetSearch(string text) => _search.Text = text;

    /// <summary>Zeigt den Papierkorb bzw. die Vorlagen (Tests).</summary>
    internal void ShowTrash(bool on) => _trashToggle.IsChecked = on;

    /// <summary>Wählt Versionen im Verlauf (Tests).</summary>
    internal void SelectVersions(params int[] numbers)
    {
        _versions.SelectedItems?.Clear();
        foreach (var item in _versions.Items.OfType<Control>().Where(c => c.Tag is LibraryVersion v && numbers.Contains(v.Number)))
            _versions.SelectedItems?.Add(item);
    }

    // ================= Seite =================

    /// <inheritdoc/>
    public void OnShown()
    {
        _shown = true;
        Reload(keepLibrary: true);
    }

    /// <inheritdoc/>
    public void OnHidden()
    {
        _shown = false;
        if (_serverShown) _server.OnHidden();
        _serverShown = false;
    }

    /// <inheritdoc/>
    public Task PrepareScreenshotAsync()
    {
        Reload(keepLibrary: true);
        return _serverShown ? _server.Running : Ui.IdleAsync();
    }

    private void OnLibraryChanged()
    {
        if (_shown) Reload(keepLibrary: true);
    }

    /// <summary>Liest Bibliotheken, Ordner und Vorlagen neu (die Auswahl bleibt, wo es geht).</summary>
    internal void Reload(bool keepLibrary = true)
    {
        _loading = true;
        try
        {
            var previous = keepLibrary ? (_libraries.SelectedItem as ComboBoxItem)?.Tag : null;
            var folders = _state.Settings.LibraryFolders;
            bool server = _state.Server.IsConfigured, serverOnly = server && SimpleView.IsSimple(_state.Settings);
            List<(string Text, object Tag)> sources = [.. folders.Select(f => (f, (object)f))];
            if (server) sources.Add((string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Source, _state.Server.DisplayName), ServerSource));
            // Nur bei einer Änderung neu füllen: Mitten im Wechsel der Auswahl verträgt die Liste das nicht
            if (!sources.SequenceEqual(_libraries.Items.OfType<ComboBoxItem>().Select(i => ((string)i.Content!, i.Tag!))))
            {
                _libraries.Items.Clear();
                foreach (var source in sources) _libraries.Items.Add(new ComboBoxItem { Content = source.Text, Tag = source.Tag });
            }
            _libraries.SelectedItem = _libraries.Items.OfType<ComboBoxItem>().FirstOrDefault(i => serverOnly && i.Tag == ServerSource)
                ?? _libraries.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, previous))
                ?? _libraries.Items.OfType<ComboBoxItem>().FirstOrDefault();
            Library = null;
            string? problem = null;
            bool fromServer = (_libraries.SelectedItem as ComboBoxItem)?.Tag == ServerSource;
            _libraries.IsVisible = !serverOnly;
            foreach (var tool in _localTools) tool.IsVisible = !fromServer;
            _connect.IsVisible = OffersServer && folders.Count > 0;
            ShowServer(fromServer);
            if (fromServer)
            {
                _empty.IsVisible = _body.IsVisible = _status.IsVisible = false;
                Entries = [];
                TrashEntries = [];
                return;
            }
            if (_libraries.SelectedItem is ComboBoxItem { Tag: string root })
            {
                try
                {
                    Library = TemplateLibrary.IsLibrary(root) ? _state.OpenLibrary(root) : null;
                    if (Library is null) problem = TemplateLibrary.Check(root).Problem;
                }
                catch (LibraryException ex) { problem = ex.Message; }
            }
            BuildEmpty(folders.Count == 0 ? null : problem);
            _empty.IsVisible = Library is null;
            _body.IsVisible = _status.IsVisible = Library is not null;
            if (Library is null) { Entries = []; return; }

            var selectedFolder = (_folders.SelectedItem as ListBoxItem)?.Tag as string;
            _folders.Items.Clear();
            _folders.Items.Add(new ListBoxItem { Content = LibraryStrings.Library_Ui_AllFolders, Tag = "" });
            try
            {
                foreach (var folder in Library.Folders())
                    _folders.Items.Add(new ListBoxItem { Content = new string(' ', 3 * folder.Count(c => c == '/')) + Path.GetFileName(folder), Tag = folder });
            }
            catch (LibraryException ex) { _status.Text = ex.Message; }
            _folders.SelectedItem = _folders.Items.OfType<ListBoxItem>().FirstOrDefault(i => Equals(i.Tag, selectedFolder)) ?? _folders.Items[0];

            var tag = (_tag.SelectedItem as ComboBoxItem)?.Tag as string;
            _tag.Items.Clear();
            _tag.Items.Add(new ComboBoxItem { Content = LibraryStrings.Library_Ui_AllTags, Tag = null });
            try { foreach (var t in Library.AllTags()) _tag.Items.Add(new ComboBoxItem { Content = t, Tag = t }); }
            catch (LibraryException ex) { _status.Text = ex.Message; }
            _tag.SelectedItem = _tag.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag)) ?? _tag.Items[0];
        }
        finally
        {
            _loading = false;
        }
        FillItems();
    }

    // ================= Setzerei =================

    /// <summary>Kennzeichen der Setzerei in der Auswahl; Bibliotheken in Ordnern haben ihren Pfad.</summary>
    private static readonly object ServerSource = new();

    /// <summary>Wird die Verbindung mit einer Setzerei angeboten? Nur, wenn es noch keine gibt und die Richtlinien es erlauben.</summary>
    private bool OffersServer => !_state.Server.IsConfigured && !_state.Settings.ServerDisabled && !_state.IsLocked(nameof(Core.Settings.PlaketteSettings.ServerUrl));

    private void ShowServer(bool on)
    {
        _server.IsVisible = on;
        _server.ShowTools(on);
        if (on == _serverShown || on && !_shown) return;
        _serverShown = on;
        if (on) _server.OnShown();
        else _server.OnHidden();
        SubtitleChanged?.Invoke();
    }

    /// <summary>Unterzeile der Seite, wenn die Setzerei gewählt ist; null = die übliche.</summary>
    internal string? Subtitle => _serverShown ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_Subtitle, _state.Server.DisplayName) : null;

    /// <summary><see cref="Subtitle"/> kann anders lauten.</summary>
    internal event System.Action? SubtitleChanged;

    /// <summary>„Mit einer Setzerei verbinden“; danach ist sie gewählt.</summary>
    internal async Task ConnectServerAsync()
    {
        if (!await (Connect is { } connect ? connect() : ServerDialogs.ConnectAsync(this, _state))) return;
        Reload();
        SelectServer();
    }

    /// <summary>Verbinden-Dialog (Tests: ohne Fenster).</summary>
    internal Func<Task<bool>>? Connect { get; set; }

    /// <summary>Wählt die Setzerei als Quelle.</summary>
    internal void SelectServer() => _libraries.SelectedItem = _libraries.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag == ServerSource) ?? _libraries.SelectedItem;

    /// <summary>Ohne Bibliothek: einrichten oder hinzufügen; mit Problem: die Meldung.</summary>
    private void BuildEmpty(string? problem)
    {
        _empty.Children.Clear();
        var text = new TextBlock { Text = problem ?? LibraryStrings.Library_Ui_NoLibrary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
        text.Classes.Add("body");
        _empty.Children.Add(text);
        var create = OptionsButton("\ue710", LibraryStrings.Library_Ui_CreateLibrary, () => Ui.Run(_state, CreateLibraryAsync, LibraryStrings.Library_Ui_CreateLibrary));
        create.Classes.Add("accent");
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        row.Children.Add(create);
        row.Children.Add(OptionsButton("\ue838", LibraryStrings.Library_Ui_AddLibrary, () => Ui.Run(_state, AddLibraryAsync, LibraryStrings.Library_Ui_AddLibrary)));
        if (OffersServer) row.Children.Add(OptionsButton("\ue71b", ServerStrings.Server_Connect_Offer, () => Ui.Run(_state, ConnectServerAsync, ServerStrings.Server_Connect_Title)));
        _empty.Children.Add(row);
        var note = new TextBlock { Text = LibraryStrings.Library_Ui_NoLibraryNote, TextWrapping = TextWrapping.Wrap };
        note.Classes.Add("caption");
        _empty.Children.Add(note);
        if (!OffersServer) return;
        var server = new TextBlock { Text = ServerStrings.Server_Options_Desc, TextWrapping = TextWrapping.Wrap, Tag = "serverOptional" };
        server.Classes.Add("caption");
        _empty.Children.Add(server);
    }

    /// <summary>Die Liste in der Mitte: Vorlagen (Ordner, Suche, Schlagwort) oder der Papierkorb.</summary>
    private void FillItems()
    {
        if (Library is null) return;
        var keep = SelectedEntry?.Path ?? SelectedTrash?.Id;
        _loading = true;
        try
        {
            _items.Items.Clear();
            if (_trashToggle.IsChecked == true)
            {
                TrashEntries = Library.Trash();
                Entries = [];
                foreach (var entry in TrashEntries) _items.Items.Add(TrashCard(entry));
                if (TrashEntries.Count == 0) _items.Items.Add(new ListBoxItem { Content = LibraryStrings.Library_Trash_Empty, IsEnabled = false });
                _status.Text = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_TrashCount, TrashEntries.Count);
            }
            else
            {
                var folder = (_folders.SelectedItem as ListBoxItem)?.Tag as string ?? "";
                var tag = (_tag.SelectedItem as ComboBoxItem)?.Tag as string;
                var query = _search.Text ?? "";
                IEnumerable<LibraryEntry> entries = query.Trim().Length > 0 || tag is not null
                    ? Library.Search(query, tag is null ? null : [tag])
                    : Library.List();
                if (folder.Length > 0) entries = entries.Where(e => e.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)
                    || e.Folder.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));
                Entries = entries.ToList();
                TrashEntries = [];
                foreach (var entry in Entries) _items.Items.Add(EntryCard(entry));
                if (Entries.Count == 0) _items.Items.Add(new ListBoxItem { Content = LibraryStrings.Library_Ui_NoTemplates, IsEnabled = false });
                _status.Text = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_ListSummary, Entries.Count) + " · " + Library.Root;
            }
        }
        catch (LibraryException ex)
        {
            _status.Text = ex.Message;
        }
        finally
        {
            _loading = false;
        }
        var again = _items.Items.OfType<Control>().FirstOrDefault(c => c.Tag is LibraryEntry e && e.Path == keep || c.Tag is LibraryTrashEntry t && t.Id == keep);
        _items.SelectedItem = again;
        ShowDetails();
    }

    private Control EntryCard(LibraryEntry entry)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("64,*"), Margin = new Thickness(0, 2) };
        var image = new Image { Width = 56, Height = 56, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
        if (Library!.Thumbnail(entry.Path, maxSize: 112) is { } png)
        {
            using var stream = new MemoryStream(png);
            image.Source = new Bitmap(stream);
        }
        grid.Children.Add(image);
        var text = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        var name = new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        name.Classes.Add("bodyStrong");
        text.Children.Add(name);
        text.Children.Add(Small(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_EntryLine,
            entry.Folder.Length == 0 ? LibraryStrings.Library_Ui_TopFolder : entry.Folder, entry.Latest?.Number ?? 0, LibraryCommand.Status(entry))));
        if (entry.Tags.Count > 0) text.Children.Add(Small("# " + string.Join("  # ", entry.Tags)));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return new ListBoxItem { Content = grid, Tag = entry };
    }

    private static Control TrashCard(LibraryTrashEntry entry)
    {
        var text = new StackPanel();
        var name = new TextBlock { Text = entry.OriginalPath, TextTrimming = TextTrimming.CharacterEllipsis };
        name.Classes.Add("bodyStrong");
        text.Children.Add(name);
        text.Children.Add(Small(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_TrashLine, entry.DeletedBy, LibraryCommand.Local(entry.DeletedAt), entry.Versions)));
        return new ListBoxItem { Content = text, Tag = entry };
    }

    // ================= Rechts: die gewählte Vorlage =================

    private void ShowDetails()
    {
        _details.Children.Clear();
        _versions.Items.Clear();
        if (SelectedTrash is { } trash)
        {
            _details.Children.Add(Title(trash.OriginalPath));
            _details.Children.Add(Small(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_TrashLine, trash.DeletedBy, LibraryCommand.Local(trash.DeletedAt), trash.Versions)));
            _details.Children.Add(Action("\ue81c", LibraryStrings.Library_Ui_Restore, () => Run(() => { var path = Library!.Restore(trash.Id); Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Restored, path)); })));
            _details.Children.Add(Action("\ue74d", LibraryStrings.Library_Ui_Purge, () => Ui.Run(_state, async () =>
            {
                if (!await AskConfirm(LibraryStrings.Library_Ui_Purge, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_PurgeConfirm, trash.OriginalPath))) return;
                Run(() => { Library!.Purge(trash.Id); Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Purged, 1)); });
            }, LibraryStrings.Library_Ui_Purge)));
            return;
        }
        if (_trashToggle.IsChecked == true && Library is not null)
        {
            _details.Children.Add(Action("\ue74d", LibraryStrings.Library_Ui_EmptyTrash, () => Ui.Run(_state, async () =>
            {
                if (!await AskConfirm(LibraryStrings.Library_Ui_EmptyTrash, LibraryStrings.Library_Ui_EmptyTrashConfirm)) return;
                Run(() => Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Purged, Library!.EmptyTrash())));
            }, LibraryStrings.Library_Ui_EmptyTrash)));
            return;
        }
        if (SelectedEntry is not { } entry || Library is null)
        {
            _details.Children.Add(Small(LibraryStrings.Library_Ui_SelectTemplate));
            return;
        }
        if (Library.Thumbnail(entry.Path, maxSize: 280) is { } png)
        {
            using var stream = new MemoryStream(png);
            var image = new Image { Source = new Bitmap(stream), Stretch = Stretch.Uniform, MaxHeight = 200, HorizontalAlignment = HorizontalAlignment.Left };
            var frame = new Border { Child = image, Background = Brushes.White, Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };
            _details.Children.Add(frame);
        }
        _details.Children.Add(Title(entry.Name));
        _details.Children.Add(Small(entry.Path));
        _details.Children.Add(Small(LibraryCommand.Status(entry)));
        if (entry.Approval is { } approval)
            _details.Children.Add(Small(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_ApprovedBy, approval.Version, approval.User, LibraryCommand.Local(approval.Time))));

        bool mine = entry.CheckOut is { } c && Library.User.Same(c.User, c.Machine);
        bool canSave = OperatorRules.CanSave(_state.OperatorMode);
        _details.Children.Add(Action("\ue838", LibraryStrings.Library_Ui_Open, () => Ui.Run(_state, () => OpenAsync(entry, checkOut: false), LibraryStrings.Library_Ui_Open)));
        if (canSave && entry.CheckOut is null)
            _details.Children.Add(Action("\ue72e", LibraryStrings.Library_Ui_CheckOutOpen, () => Ui.Run(_state, () => OpenAsync(entry, checkOut: true), LibraryStrings.Library_Ui_CheckOutOpen)));
        if (canSave && (mine || entry.Latest is null || entry.Modified && entry.CheckOut is null))
            _details.Children.Add(Action("\ue73e", LibraryStrings.Library_Ui_CheckIn, () => Ui.Run(_state, () => CheckInAsync(entry), LibraryStrings.Library_Ui_CheckIn)));
        if (canSave && mine)
            _details.Children.Add(Action("\ue711", LibraryStrings.Library_Ui_Discard, () => Run(() => { Library.DiscardCheckOut(entry.Path); ReloadOpen(entry.Path); Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Discarded, entry.Path)); })));
        if (canSave && entry.CheckOut is not null && !mine)
            _details.Children.Add(Action("\ue8d7", LibraryStrings.Library_Ui_Unlock, () => Ui.Run(_state, async () =>
            {
                if (!await AskConfirm(LibraryStrings.Library_Ui_Unlock, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_UnlockConfirm, entry.Path, entry.CheckOut.User))) return;
                Run(() => { Library.ReleaseCheckOut(entry.Path); Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Unlocked, entry.Path)); });
            }, LibraryStrings.Library_Ui_Unlock)));
        if (canSave && entry.Latest is not null)
            _details.Children.Add(Action("\ue8fd", entry.LatestApproved ? LibraryStrings.Library_Ui_Revoke : LibraryStrings.Library_Ui_Approve,
                () => Ui.Run(_state, () => ApproveAsync(entry), LibraryStrings.Library_Ui_Approve)));
        if (entry.Approval is not null)
            _details.Children.Add(Action("\ue8a5", LibraryStrings.Library_Ui_OpenApproved, () => OpenVersion(entry, entry.Approval.Version)));
        _details.Children.Add(Action("\ue71b", LibraryStrings.Library_Ui_Shortcut, () => CreateShortcut(entry)));

        // Schlagwörter und Beschreibung
        _details.Children.Add(Section(LibraryStrings.Library_Ui_Tags));
        var tags = new TextBox { Text = string.Join(", ", entry.Tags), Tag = "tags", IsEnabled = canSave };
        Avalonia.Automation.AutomationProperties.SetName(tags, LibraryStrings.Library_Ui_Tags);
        _details.Children.Add(tags);
        var description = new TextBox { Text = entry.Description, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, Tag = "description", IsEnabled = canSave };
        Avalonia.Automation.AutomationProperties.SetName(description, LibraryStrings.Library_Ui_Description);
        _details.Children.Add(Small(LibraryStrings.Library_Ui_Description));
        _details.Children.Add(description);
        if (canSave)
            _details.Children.Add(Action("\ue74e", LibraryStrings.Library_Ui_SaveTags, () => Run(() =>
            {
                Library.SetTags(entry.Path, (tags.Text ?? "").Split(','));
                Library.SetDescription(entry.Path, description.Text ?? "");
                Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Described, entry.Path));
            })));

        // Verlauf
        _details.Children.Add(Section(LibraryStrings.Library_Ui_History));
        foreach (var version in entry.Versions.Reverse())
            _versions.Items.Add(new ListBoxItem { Content = new TextBlock { Text = LibraryCommand.VersionLine(version, entry.Approval), TextWrapping = TextWrapping.Wrap }, Tag = version });
        if (entry.Versions.Count == 0) _details.Children.Add(Small(LibraryStrings.Library_Ui_NoVersions));
        else _details.Children.Add(_versions);
        var historyButtons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        historyButtons.Children.Add(OptionsButton("\ue8c8", LibraryStrings.Library_Ui_Compare, () => Ui.Run(_state, () => CompareAsync(entry), LibraryStrings.Library_Ui_Compare)));
        if (canSave) historyButtons.Children.Add(OptionsButton("\ue81c", LibraryStrings.Library_Ui_Rollback, () => Ui.Run(_state, () => RollbackAsync(entry), LibraryStrings.Library_Ui_Rollback)));
        historyButtons.Children.Add(OptionsButton("\ue8a5", LibraryStrings.Library_Ui_OpenVersion, () =>
        {
            if (SelectedVersions.Count == 1) OpenVersion(entry, SelectedVersions[0]);
            else _state.Report(NoticeKind.Warning, LibraryStrings.Library_Ui_PickOneVersion);
        }));
        historyButtons.Children.Add(OptionsButton("\ue8c8", LibraryStrings.Library_Ui_CopyHistory, () => Ui.Run(_state, () => CopyHistoryAsync(entry), LibraryStrings.Library_Ui_CopyHistory)));
        _details.Children.Add(historyButtons);

        // Ordnen
        if (canSave)
        {
            _details.Children.Add(Section(LibraryStrings.Library_Ui_Organize));
            _details.Children.Add(Action("\ue838", LibraryStrings.Library_Ui_Move, () => Ui.Run(_state, () => MoveAsync(entry), LibraryStrings.Library_Ui_Move)));
            _details.Children.Add(Action("\ue74d", LibraryStrings.Library_Ui_Delete, () => Ui.Run(_state, async () =>
            {
                if (!await AskConfirm(LibraryStrings.Library_Ui_Delete, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_DeleteConfirm, entry.Path))) return;
                Run(() => { var t = Library.Delete(entry.Path); Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Deleted, entry.Path, t.Id)); });
            }, LibraryStrings.Library_Ui_Delete)));
        }
    }

    // ================= Befehle =================

    /// <summary>Öffnet die Vorlage im Designer (vorher auf Wunsch auschecken).</summary>
    internal async Task OpenAsync(LibraryEntry entry, bool checkOut)
    {
        if (Library is null) return;
        if (checkOut && !RunOk(() => Library.CheckOut(entry.Path))) return;
        if (await _state.OpenPathAsync(Library.FullPath(entry.Path))) _state.RequestPage(OperatorRules.ShowsDesigner(_state.OperatorMode) ? "designer" : "drucken");
        _state.NotifyLibraryChanged();
    }

    /// <summary>Einchecken mit Kommentar (UI-936); ist die Vorlage gerade offen und geändert, wird sie vorher gespeichert.</summary>
    internal async Task CheckInAsync(LibraryEntry entry)
    {
        if (Library is null) return;
        var comment = await Ask(LibraryStrings.Library_Ui_CheckInTitle, LibraryStrings.Library_Ui_Comment,
            string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_CheckInInfo, entry.Path, Library.User.Name));
        if (comment is null) return;
        var full = Library.FullPath(entry.Path);
        if (_state.DocumentPath is { } open && Core.Settings.SettingsStore.PathComparer.Equals(open, full))
        {
            if (entry.CheckOut is null) Run(() => Library.CheckOut(entry.Path));
            _state.CheckInCurrent(comment);
            Reload();
            return;
        }
        Run(() =>
        {
            LibraryVersion? version;
            if (entry.CheckOut is null) version = Library.Commit(entry.Path, comment);
            else version = Library.CheckIn(entry.Path, comment);
            Done(version is null ? string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CheckedInUnchanged, entry.Path)
                : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CheckedIn, entry.Path, version.Number));
        });
    }

    /// <summary>Freigeben (Name und Zeit) bzw. die Freigabe widerrufen.</summary>
    internal async Task ApproveAsync(LibraryEntry entry)
    {
        if (Library is null || entry.Latest is not { } latest) return;
        bool revoke = entry.LatestApproved;
        var info = string.Format(CultureInfo.CurrentCulture, revoke ? LibraryStrings.Library_Ui_RevokeInfo : LibraryStrings.Library_Ui_ApproveInfo,
            entry.Path, latest.Number, Library.User.Name, LibraryCommand.Local(DateTimeOffset.Now));
        var comment = await Ask(revoke ? LibraryStrings.Library_Ui_Revoke : LibraryStrings.Library_Ui_Approve, LibraryStrings.Library_Ui_Comment, info);
        if (comment is null) return;
        // UX-013: E-Signatur light wie auf der Seite Verlauf und auf der Befehlszeile – der Anmeldename noch einmal
        string login = Core.Production.Signature.CurrentUser();
        var typed = await Ask(revoke ? LibraryStrings.Library_Ui_Revoke : LibraryStrings.Library_Ui_Approve,
            string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_ConfirmName, login), info);
        if (typed is null) return;
        if (!Core.Production.Signature.Confirms(typed, login) && !Core.Production.Signature.Confirms(typed, Library.User.Name))
        {
            _state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Approval_SignatureWrong, login));
            return;
        }
        if (entry.Modified) _state.Report(NoticeKind.Warning, LibraryStrings.Library_Ui_ApproveModified);
        Run(() =>
        {
            if (revoke)
            {
                var r = Library.Revoke(entry.Path, comment);
                Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Revoked, entry.Path, r.Version));
            }
            else
            {
                var a = Library.Approve(entry.Path, latest.Number, comment);
                Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Approved, entry.Path, a.Version, a.User, LibraryCommand.Local(a.Time)));
            }
        });
    }

    /// <summary>Vergleich: zwei gewählte Versionen, eine gewählte mit der aktuellen Datei, sonst die letzte mit der aktuellen Datei.</summary>
    internal async Task CompareAsync(LibraryEntry entry)
    {
        if (Library is null) return;
        var versions = SelectedVersions;
        int? before = versions.Count >= 1 ? versions[0] : entry.Latest?.Number;
        int? after = versions.Count >= 2 ? versions[^1] : null;
        if (before is null) { _state.Report(NoticeKind.Warning, LibraryStrings.Library_Ui_NoVersions); return; }
        LabelComparison comparison;
        try { comparison = Library.Compare(entry.Path, before.Value, after); }
        catch (LibraryException ex) { _state.Report(NoticeKind.Error, ex.Message); return; }
        LastComparison = comparison;
        var title = string.Format(CultureInfo.CurrentCulture, after is null ? LibraryStrings.Library_Ui_CompareTitleCurrent : LibraryStrings.Library_Ui_CompareTitle, entry.Name, before, after);
        if (ShowComparison is { } show) await show(title, comparison);
        else await LibraryDialogs.ShowComparisonAsync(this, title, comparison);
    }

    /// <summary>Der zuletzt gezeigte Vergleich (Tests).</summary>
    internal LabelComparison? LastComparison { get; private set; }

    /// <summary>Vergleichsfenster (Tests: ohne Fenster).</summary>
    internal Func<string, LabelComparison, Task>? ShowComparison { get; set; }

    /// <summary>Zurückrollen auf die gewählte Version (wird die neue, letzte Version).</summary>
    internal async Task RollbackAsync(LibraryEntry entry)
    {
        if (Library is null) return;
        if (SelectedVersions.Count != 1) { _state.Report(NoticeKind.Warning, LibraryStrings.Library_Ui_PickOneVersion); return; }
        int number = SelectedVersions[0];
        var comment = await Ask(LibraryStrings.Library_Ui_Rollback, LibraryStrings.Library_Ui_Comment,
            string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_RollbackInfo, entry.Path, number),
            string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Version_RolledBack, number));
        if (comment is null) return;
        Run(() =>
        {
            var version = Library.Rollback(entry.Path, number, comment);
            ReloadOpen(entry.Path);
            Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_RolledBack, entry.Path, number, version.Number));
        });
    }

    /// <summary>Eine Version als neues, unbenanntes Etikett in einem eigenen Reiter (die Bibliothek bleibt unverändert).</summary>
    internal void OpenVersion(LibraryEntry entry, int number)
    {
        if (Library is null) return;
        try
        {
            var document = Library.LoadVersion(entry.Path, number);
            _state.NewTab();
            _state.ReplaceDocument(document, edited: false);
            _state.Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_VersionOpened, entry.Path, number));
            _state.RequestPage(OperatorRules.ShowsDesigner(_state.OperatorMode) ? "designer" : "drucken");
        }
        catch (LibraryException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
    }

    private async Task CopyHistoryAsync(LibraryEntry entry)
    {
        if (Library is null) return;
        var text = LibraryDialogs.HistoryText(entry, Library.Approvals(entry.Path));
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
            _state.Report(NoticeKind.Success, LibraryStrings.Library_Ui_HistoryCopied);
        }
        LastHistoryText = text;
    }

    /// <summary>Der zuletzt kopierte Verlauf (Tests).</summary>
    internal string? LastHistoryText { get; private set; }

    private async Task MoveAsync(LibraryEntry entry)
    {
        if (Library is null) return;
        var target = await Ask(LibraryStrings.Library_Ui_Move, LibraryStrings.Library_Ui_MoveTarget, null, entry.Path);
        if (target is null || target.Trim() == entry.Path) return;
        Run(() => { Library.Move(entry.Path, target); Done(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Moved, entry.Path, LibraryPaths.Normalize(target, true))); });
    }

    /// <summary>„Verknüpfung zum Drucken erstellen“ (UI-108) für die Vorlage.</summary>
    internal void CreateShortcut(LibraryEntry entry)
    {
        if (Library is null) return;
        try
        {
            var path = ShortcutWriter.Create(Library.FullPath(entry.Path), DesktopFolder, ShortcutWriter.Executable, PrintShortcut.ForThisSystem);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Shortcut_Created, path));
        }
        catch (IOException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
    }

    /// <summary>„Speichern unter › Bibliothek“ (UI-061): das offene Etikett als neue Vorlage (Version 1) in den gewählten Ordner.</summary>
    internal async Task SaveCurrentAsync()
    {
        if (Library is null) { _state.Report(NoticeKind.Warning, LibraryStrings.Library_Ui_NoLibrary); return; }
        var folder = (_folders.SelectedItem as ListBoxItem)?.Tag as string ?? "";
        var suggested = (folder.Length > 0 ? folder + "/" : "") + (_state.DocumentPath is { } p ? Path.GetFileName(p) : Core.Resources.Strings.App_Document_Untitled + Core.Format.LabelFile.Extension);
        var target = await Ask(LibraryStrings.Library_Ui_SaveCurrent, LibraryStrings.Library_Ui_MoveTarget, null, suggested);
        if (target is null) return;
        string path;
        try { path = LibraryPaths.Normalize(target, template: true); }
        catch (LibraryException ex) { _state.Report(NoticeKind.Error, ex.Message); return; }
        var full = Library.FullPath(path);
        if (File.Exists(full)) { _state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_Exists, path)); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (_state.SaveTo(full)) Reload();
    }

    private async Task NewFolderAsync()
    {
        if (Library is null) return;
        var name = await Ask(LibraryStrings.Library_Ui_NewFolder, LibraryStrings.Library_Ui_FolderName, null);
        if (string.IsNullOrWhiteSpace(name)) return;
        var parent = (_folders.SelectedItem as ListBoxItem)?.Tag as string ?? "";
        Run(() => { Library.CreateFolder(parent.Length > 0 ? parent + "/" + name.Trim() : name.Trim()); Done(null); });
    }

    /// <summary>Neue Bibliothek in einem gewählten Ordner einrichten und in die Einstellungen aufnehmen.</summary>
    private async Task CreateLibraryAsync()
    {
        var folder = await _state.PickFolderAsync();
        if (folder is null) return;
        AddLibraryFolder(folder, create: true);
    }

    /// <summary>Vorhandene Bibliothek (z. B. auf dem Netzlaufwerk) hinzufügen; ist der Ordner noch keine, wird sie eingerichtet.</summary>
    private async Task AddLibraryAsync()
    {
        var folder = await _state.PickFolderAsync();
        if (folder is null) return;
        AddLibraryFolder(folder, create: !TemplateLibrary.IsLibrary(folder));
    }

    /// <summary>Nimmt einen Ordner als Bibliothek in die Einstellungen auf (auf Wunsch eingerichtet) und wählt ihn.</summary>
    internal void AddLibraryFolder(string folder, bool create)
    {
        if (_state.IsLocked(nameof(Core.Settings.PlaketteSettings.LibraryFolders)))
        {
            _state.Report(NoticeKind.Warning, OptionsStrings.Options_Policy_LockedTip);
            return;
        }
        try
        {
            var library = create ? TemplateLibrary.Create(folder, _state.LibraryUser) : _state.OpenLibrary(folder);
            _state.UpdateSettings(s => s with { LibraryFolders = [.. s.LibraryFolders.Where(f => !Core.Settings.SettingsStore.PathComparer.Equals(f, library.Root)), library.Root] });
            Reload(keepLibrary: false);
            _libraries.SelectedItem = _libraries.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, library.Root));
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Created, library.Root));
        }
        catch (LibraryException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
    }

    /// <summary>Verbindungsprüfung (UI-937) der gewählten Bibliothek.</summary>
    internal void TestConnection()
    {
        if (_libraries.SelectedItem is not ComboBoxItem { Tag: string root })
        {
            _state.Report(NoticeKind.Warning, LibraryStrings.Library_Ui_NoLibrary);
            return;
        }
        var check = TemplateLibrary.Check(root);
        if (check.Problem is { } problem) _state.Report(NoticeKind.Error, problem);
        else _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_TestOk, root, check.Templates, check.Milliseconds));
    }

    // ================= Hilfen =================

    /// <summary>Ist die Vorlage gerade offen und ungeändert, wird sie neu geladen (nach Zurückrollen, Verwerfen).</summary>
    private void ReloadOpen(string path)
    {
        if (Library is null || _state.DocumentPath is not { } open || _state.IsDirty) return;
        if (Core.Settings.SettingsStore.PathComparer.Equals(open, Library.FullPath(path))) _state.OpenFile(open);
    }

    private Task<string?> Ask(string title, string label, string? info, string initial = "") =>
        AskText is { } ask ? ask(title, label, initial) : LibraryDialogs.AskTextAsync(this, title, label, info, initial);

    private Task<bool> AskConfirm(string title, string text) => Confirm is { } confirm ? confirm(title, text) : Dialogs.ConfirmAsync(this, title, text, warning: true);

    /// <summary>Führt eine Änderung aus; Fehler der Bibliothek kommen als Meldung.</summary>
    private void Run(Action action) => RunOk(action);

    private bool RunOk(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (LibraryException ex)
        {
            _state.Report(ex.Kind is LibraryErrorKind.Locked or LibraryErrorKind.NotCheckedOut ? NoticeKind.Warning : NoticeKind.Error, ex.Message);
            _state.NotifyLibraryChanged();
            Reload();
            return false;
        }
    }

    private void Done(string? message)
    {
        if (message is not null) _state.Report(NoticeKind.Success, message);
        _state.NotifyLibraryChanged();
        Reload();
    }

    private static Border Card(Control content, int column)
    {
        var border = new Border { Child = content, Padding = new Thickness(6) };
        border.Classes.Add("card");
        Grid.SetColumn(border, column);
        return border;
    }

    private static TextBlock Small(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("caption");
        return block;
    }

    private static TextBlock Title(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("bodyStrong");
        return block;
    }

    private static TextBlock Section(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 2) };
        block.Classes.Add("bodyStrong");
        return block;
    }

    private static Button Action(string glyph, string text, System.Action click)
    {
        var button = OptionsButton(glyph, text, click);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    private static Button OptionsButton(string glyph, string text, System.Action click)
    {
        var button = Options.OptionsBuilder.Button(glyph, text, click);
        button.Tag = text;
        Avalonia.Automation.AutomationProperties.SetName(button, text);
        return button;
    }

    private static Button ToolButton(string glyph, string text, System.Action click)
    {
        var button = OptionsButton(glyph, text, click);
        ToolTip.SetTip(button, text);
        return button;
    }
}
