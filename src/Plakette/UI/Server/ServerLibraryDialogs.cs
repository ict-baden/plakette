// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Resources;
using Plakette.Services.Server;
using Plakette.UI.Library;
using Setzerei.Client;

namespace Plakette.UI.Server;

/// <summary>Ein gewählter Ordner auf dem Server.</summary>
/// <param name="Folder">Ordner; null = oberste Ebene.</param>
internal sealed record ServerFolderChoice(FolderItem? Folder);

/// <summary>Dialoge der Seite <i>Bibliothek</i> für die Setzerei: Text mit Pflicht, Zielordner, „Auf dem Server speichern“.</summary>
internal static class ServerLibraryDialogs
{
    /// <summary>Fragt einen Text: einen Namen (eine Zeile) oder einen Kommentar. null = abgebrochen.</summary>
    /// <param name="owner">Darüber steht der Dialog.</param>
    /// <param name="title">Titel.</param>
    /// <param name="label">Beschriftung des Felds.</param>
    /// <param name="info">Satz darüber; null = keiner.</param>
    /// <param name="initial">Vorgabe; bei einem Dateinamen ist der Teil vor der Endung markiert.</param>
    /// <param name="ok">Text des Knopfs.</param>
    /// <param name="required">Leer geht nicht.</param>
    /// <param name="lines">Mehrere Zeilen.</param>
    public static async Task<string?> AskAsync(Visual owner, string title, string label, string? info, string initial, string ok, bool required, bool lines)
    {
        var window = LibraryDialogs.NewWindow(title, 480);
        var (content, result) = AskView(label, info, initial, ok, required, lines, window.Close);
        window.Content = content;
        await LibraryDialogs.ShowAsync(owner, window);
        return result();
    }

    /// <summary>Inhalt von <see cref="AskAsync"/> (auch für Tests).</summary>
    internal static (Control Content, Func<string?> Result) AskView(string label, string? info, string initial, string okText, bool required, bool lines, Action close)
    {
        string? result = null;
        var root = new StackPanel { Margin = new Thickness(24, 20) };
        if (info is not null)
        {
            var text = ServerDialogs.Body(info);
            text.Margin = new Thickness(0, 0, 0, 14);
            root.Children.Add(text);
        }
        root.Children.Add(LibraryDialogs.Caption(label));
        var box = new TextBox { Text = initial, AcceptsReturn = lines, TextWrapping = lines ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxLength = lines ? 2000 : 200, Tag = "text" };
        if (lines) box.MinHeight = 72;
        AutomationProperties.SetName(box, label);
        root.Children.Add(box);
        var ok = LibraryDialogs.Button(okText, accent: true);
        ok.Tag = "ok";
        ok.IsDefault = !lines;
        void Check() => ok.IsEnabled = !required || !string.IsNullOrWhiteSpace(box.Text);
        box.TextChanged += (_, _) => Check();
        Check();
        ok.Click += (_, _) =>
        {
            result = box.Text?.Trim() ?? "";
            close();
        };
        root.Children.Add(LibraryDialogs.ButtonRow(ok, Cancel(close)));
        root.AttachedToVisualTree += (_, _) =>
        {
            box.Focus();
            if (lines) return;
            box.SelectionStart = 0;
            box.SelectionEnd = Path.GetFileNameWithoutExtension(initial).Length;
        };
        return (root, () => result);
    }

    /// <summary>Fragt den Zielordner zum Verschieben; null = abgebrochen.</summary>
    public static async Task<ServerFolderChoice?> AskFolderAsync(Visual owner, FolderTree folders, FileItem file)
    {
        var window = LibraryDialogs.NewWindow(ServerStrings.Server_Library_MoveButton, 440, 460);
        var (content, result) = FolderView(folders, file, window.Close);
        window.Content = content;
        await LibraryDialogs.ShowAsync(owner, window);
        return result();
    }

    /// <summary>Inhalt von <see cref="AskFolderAsync"/> (auch für Tests).</summary>
    internal static (Control Content, Func<ServerFolderChoice?> Result) FolderView(FolderTree folders, FileItem file, Action close)
    {
        ServerFolderChoice? result = null;
        var tree = new ServerFolderTree(ServerStrings.Server_Library_Root);
        tree.Fill(folders);
        tree.Select(file.FolderId);
        var ok = LibraryDialogs.Button(ServerStrings.Server_Library_MoveButton, accent: true);
        ok.Tag = "ok";
        ok.IsDefault = true;
        var hint = Hint();
        void Check()
        {
            hint.Text = tree.Folder?.Id == file.FolderId ? ServerStrings.Server_Library_SameFolder : tree.CanWrite ? "" : ServerStrings.Server_Library_FolderReadOnly;
            ok.IsEnabled = hint.Text.Length == 0;
        }
        tree.FolderChanged += Check;
        Check();
        ok.Click += (_, _) =>
        {
            result = new ServerFolderChoice(tree.Folder);
            close();
        };
        var root = new DockPanel { Margin = new Thickness(24, 20) };
        var text = ServerDialogs.Body(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_MoveText, ServerConnection.Clean(file.Name)));
        text.Margin = new Thickness(0, 0, 0, 12);
        Dock(root, text, Avalonia.Controls.Dock.Top);
        Dock(root, LibraryDialogs.ButtonRow(ok, Cancel(close)), Avalonia.Controls.Dock.Bottom);
        Dock(root, hint, Avalonia.Controls.Dock.Bottom);
        root.Children.Add(Frame(tree));
        root.AttachedToVisualTree += (_, _) => (tree.SelectedItem as Control ?? tree).Focus();
        return (root, () => result);
    }

    /// <summary>
    /// „Auf dem Server speichern…“: Name, Ordner und was mitgeht. Meldet vorher an, wenn nötig. Liefert die neue Datei; null = abgebrochen
    /// oder nicht möglich (mit Meldung).
    /// </summary>
    public static async Task<FileItem?> SaveAsync(Visual owner, AppState state, string? folderId = null)
    {
        await state.Server.LoadSignInAsync();
        if (state.Server.State == ServerState.SignedOut && !await ServerDialogs.ConnectAsync(owner, state)) return null;
        if (await state.DraftForServerAsync() is not { } draft) return null;
        var view = new ServerSaveView(state, draft, folderId);
        var window = LibraryDialogs.NewWindow(ServerStrings.Server_Upload_Title, 560, draft.Links.Count > 0 ? 640 : 520);
        window.MinWidth = 400;
        window.MinHeight = 380;
        // Passt auch auf einen kleinen Bildschirm
        if (TopLevel.GetTopLevel(owner) is { } parent) window.Height = Math.Min(window.Height, Math.Max(window.MinHeight, parent.Bounds.Height - 20));
        window.Content = view;
        view.Done += window.Close;
        window.Closed += (_, _) => view.Cancel();
        window.Opened += (_, _) => view.Begin();
        await LibraryDialogs.ShowAsync(owner, window);
        return view.Saved;
    }

    internal static void Dock(DockPanel panel, Control child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }

    internal static Border Frame(Control child)
    {
        var frame = new Border { Child = child, Padding = new Thickness(4) };
        frame.Classes.Add("card");
        return frame;
    }

    internal static TextBlock Hint()
    {
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MinHeight = 18, Tag = "hint" };
        hint.Classes.Add("caption");
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        return hint;
    }

    internal static Button Cancel(Action close)
    {
        var cancel = LibraryDialogs.Button(LibraryStrings.Library_Ui_Cancel);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => close();
        return cancel;
    }
}

/// <summary>Inhalt des Dialogs „Auf dem Server speichern“. Bei einem Fehler (Name vergeben, keine Verbindung) bleibt er offen und sagt, warum.</summary>
internal sealed class ServerSaveView : DockPanel
{
    private readonly AppState _state;
    private readonly ServerSaveDraft _draft;
    private readonly string? _folderId;
    private readonly TextBox _name = new() { MaxLength = 200, Tag = "name" };
    private readonly ServerFolderTree _folders = new(ServerStrings.Server_Library_Root);
    private readonly TextBlock _hint = ServerLibraryDialogs.Hint();
    private readonly Button _save;
    private readonly Button _newFolder;
    private readonly CancellationTokenSource _closed = new();
    private bool _busy;

    /// <summary>Baut die Ansicht; <see cref="Begin"/> lädt die Ordner.</summary>
    /// <param name="state">Zustand der App.</param>
    /// <param name="draft">Was gespeichert wird.</param>
    /// <param name="folderId">Vorgewählter Ordner.</param>
    public ServerSaveView(AppState state, ServerSaveDraft draft, string? folderId)
    {
        (_state, _draft, _folderId) = (state, draft, folderId);
        Margin = new Thickness(24, 20);

        var top = new StackPanel();
        top.Children.Add(LibraryDialogs.Caption(ServerStrings.Server_Upload_Name));
        _name.Text = Path.GetFileNameWithoutExtension(state.DocumentPath is null ? Strings.App_Document_Untitled : state.DocumentName);
        AutomationProperties.SetName(_name, ServerStrings.Server_Upload_Name);
        top.Children.Add(_name);
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 4) };
        _newFolder = Options.OptionsBuilder.Button("\ue710", LibraryStrings.Library_Ui_NewFolder, () => Ui.Run(_state, NewFolderAsync, LibraryStrings.Library_Ui_NewFolder));
        _newFolder.Tag = "newFolder";
        ServerLibraryDialogs.Dock(row, _newFolder, Avalonia.Controls.Dock.Right);
        var caption = LibraryDialogs.Caption(ServerStrings.Server_Library_Folder);
        caption.VerticalAlignment = VerticalAlignment.Bottom;
        row.Children.Add(caption);
        top.Children.Add(row);
        ServerLibraryDialogs.Dock(this, top, Avalonia.Controls.Dock.Top);

        _save = LibraryDialogs.Button(ServerStrings.Server_Upload_Button, accent: true);
        _save.IsDefault = true;
        _save.Tag = "save";
        _save.Click += (_, _) => Running = SaveAsync();
        ServerLibraryDialogs.Dock(this, LibraryDialogs.ButtonRow(_save, ServerLibraryDialogs.Cancel(() => Done?.Invoke())), Avalonia.Controls.Dock.Bottom);
        ServerLibraryDialogs.Dock(this, _hint, Avalonia.Controls.Dock.Bottom);
        if (draft.Links.Count > 0) ServerLibraryDialogs.Dock(this, LinkList(), Avalonia.Controls.Dock.Bottom);
        Children.Add(ServerLibraryDialogs.Frame(_folders));

        _name.TextChanged += (_, _) => Check();
        _folders.FolderChanged += Check;
        Check();
    }

    /// <summary>Fertig oder abgebrochen: Fenster schließen.</summary>
    public event Action? Done;

    /// <summary>Die neue Datei; null, solange nichts gespeichert ist.</summary>
    public FileItem? Saved { get; private set; }

    /// <summary>Der laufende Vorgang (Tests).</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Fragt den Namen eines neuen Ordners (Tests: feste Antwort).</summary>
    internal Func<Task<string?>>? AskFolderName { get; set; }

    /// <summary>Beginnt: lädt die Ordner.</summary>
    public void Begin()
    {
        _name.Focus();
        _name.SelectAll();
        Running = LoadAsync(_folderId);
    }

    /// <summary>Bricht ab, was noch läuft.</summary>
    public void Cancel() => _closed.Cancel();

    private Control LinkList()
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var link in _draft.Links)
        {
            if (link.Place is ServerLinkPlace.Local or ServerLinkPlace.Remote)
            {
                var text = link.Place == ServerLinkPlace.Local ? link.Name : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_LinkRemote, link.Name);
                // Woher sie kommt, gehört in die Zeile: Der Name allein verrät nicht, dass es eine fremde Datei ist
                if (!link.Beside) text += "\n" + ServerConnection.Clean(link.File);
                var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = link.Upload, Tag = link };
                AutomationProperties.SetName(box, text);
                ToolTip.SetTip(box, link.File);
                box.IsCheckedChanged += (_, _) => link.Upload = box.IsChecked == true;
                list.Children.Add(box);
                continue;
            }
            var line = ServerDialogs.Body(string.Format(CultureInfo.CurrentCulture, link.Place switch
            {
                ServerLinkPlace.OnServer => ServerStrings.Server_Upload_LinkOnServer,
                ServerLinkPlace.ByValue => ServerStrings.Server_Upload_LinkByValue,
                ServerLinkPlace.NotImage => ServerStrings.Server_Upload_LinkNotImage,
                _ => ServerStrings.Server_Upload_LinkMissing,
            }, link.Place == ServerLinkPlace.NotImage ? ServerConnection.Clean(link.File) : link.Name));
            line.Margin = new Thickness(0, 4);
            list.Children.Add(line);
        }
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Tag = "links" };
        var title = new TextBlock { Text = ServerStrings.Server_Upload_Links };
        title.Classes.Add("bodyStrong");
        panel.Children.Add(title);
        if (_draft.Links.Any(l => l.Place is ServerLinkPlace.Local or ServerLinkPlace.Remote)) panel.Children.Add(LibraryDialogs.Caption(ServerStrings.Server_Upload_LinksInfo));
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 130, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return panel;
    }

    private void Check()
    {
        bool folder = _folders.Items.Count > 0;
        _save.IsEnabled = !_busy && folder && _folders.CanWrite && !string.IsNullOrWhiteSpace(_name.Text);
        _newFolder.IsEnabled = !_busy && folder && _folders.CanWrite;
        if (!_busy) Say(folder && !_folders.CanWrite ? ServerStrings.Server_Library_FolderReadOnly : "");
    }

    private void Say(string text, bool problem = false)
    {
        _hint.Text = text;
        _hint.SetResource(TextBlock.ForegroundProperty, problem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private Task LoadAsync(string? select) => WorkAsync(ServerStrings.Server_Library_Loading, async ct =>
    {
        _folders.Fill(await _state.ServerLibrary.FoldersAsync(ct));
        if (select is not null) _folders.Select(select);
    });

    private async Task NewFolderAsync()
    {
        var name = AskFolderName is { } ask ? await ask()
            : await ServerLibraryDialogs.AskAsync(this, LibraryStrings.Library_Ui_NewFolder, LibraryStrings.Library_Ui_FolderName, null, "", LibraryStrings.Library_Ui_Ok, required: true, lines: false);
        if (string.IsNullOrWhiteSpace(name)) return;
        await WorkAsync(ServerStrings.Server_Library_Loading, async ct =>
        {
            var created = await _state.ServerLibrary.CreateFolderAsync(_folders.Folder?.Id, name, ct);
            _folders.Fill(await _state.ServerLibrary.FoldersAsync(ct));
            _folders.Select(created.Id);
        });
    }

    private Task SaveAsync() => WorkAsync(ServerStrings.Server_Upload_Working, async ct =>
    {
        Saved = await _state.SaveNewOnServerAsync(_draft, _folders.Folder, _name.Text ?? "", ct);
        Done?.Invoke();
    });

    /// <summary>Eine Anfrage; solange sind die Knöpfe aus. Ein Problem bleibt im Dialog stehen.</summary>
    private async Task WorkAsync(string text, Func<CancellationToken, Task> work)
    {
        if (_busy) return;
        _busy = true;
        Check();
        Say(text);
        string? problem = null;
        try
        {
            await work(_closed.Token);
        }
        catch (ServerException ex)
        {
            problem = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _busy = false;
            Check();
            if (problem is not null) Say(problem, problem: true);
        }
    }
}
