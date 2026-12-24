// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Services.Server;
using Plakette.UI.Library;
using Plakette.UI.Server;

namespace Plakette.UI.Pages;

/// <summary>
/// Dokumente vom Server im Designer: die Leiste über der Arbeitsfläche sagt, ob die Datei ausgecheckt ist und wo ihr Stand liegt
/// (auf dem Server oder nur auf diesem Computer), und bietet an, was gerade geht – auschecken, einchecken, verwerfen, erneut
/// übertragen, bei einem Konflikt vergleichen, als neue Datei speichern oder den anderen Stand laden. In einem niedrigen Fenster
/// bleibt sie einzeilig: der Satz gekürzt (ganz im Tooltip), der erste Knopf und die übrigen im Menü „Mehr“.
/// </summary>
public partial class DesignerPage
{
    private readonly TextBlock _serverText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Tag = "serverText" };
    private readonly WrapPanel _serverButtons = new() { ItemSpacing = 6, LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private sealed record ServerAction(string Glyph, string Text, Func<Task> Work);

    private IReadOnlyList<ServerAction> _serverActions = [];
    private string? _serverButtonsShown, _serverFocus;
    private bool _serverFocusLost;

    private readonly TextBlock _serverIcon = new() { FontSize = 18, Margin = new Thickness(4, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Fragt vor dem Verwerfen nach (Tests: feste Antwort).</summary>
    internal Func<string, string, Task<bool>>? ConfirmServer { get; set; }

    /// <summary>Die Leiste für Dokumente vom Server (Tests).</summary>
    internal Border ServerBanner => ServerBar;

    private void InitializeServerBar()
    {
        _serverText.Classes.Add("body");
        _serverIcon.Classes.Add("icon");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(_serverIcon);
        Grid.SetColumn(_serverText, 1);
        grid.Children.Add(_serverText);
        Grid.SetColumn(_serverButtons, 2);
        grid.Children.Add(_serverButtons);
        ServerBar.Child = grid;
        // Viele Knöpfe brechen um, statt den Satz zu einer schmalen Spalte zu drücken
        ServerBar.SizeChanged += (_, e) => _serverButtons.MaxWidth = Math.Max(160, e.NewSize.Width * 0.55);
        SizeChanged += (_, e) => ApplyLow(e.NewSize.Height < LowBelow);
    }

    /// <summary>Unter dieser Höhe der Seite (Bildpunkte) gehört der Platz der Arbeitsfläche: Server-Leiste einzeilig, Befunde eingeklappt.</summary>
    internal const double LowBelow = 640;

    private bool _low;

    private void ApplyLow(bool low)
    {
        if (_low == low) return;
        _low = low;
        _check.Collapsed = low;
        if (HintText.Parent is Control hint) hint.IsVisible = !low;
        ServerBar.Padding = low ? new Thickness(8, 4) : new Thickness(10, 8);
        ServerBar.Margin = new Thickness(0, 0, 0, low ? 4 : 8);
        _serverText.TextWrapping = low ? TextWrapping.NoWrap : TextWrapping.Wrap;
        _serverText.TextTrimming = low ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        UpdateServerBar(_state.EditLock);
    }

    /// <summary>Zeigt die Leiste für das offene Dokument vom Server; ohne ein solches ist sie weg.</summary>
    private void UpdateServerBar(EditLockReason reason)
    {
        var document = _state.CurrentServerDocument;
        ServerBar.IsVisible = document is not null;
        if (document is null)
        {
            _serverText.Text = "";
            ShowServerActions([]);
            return;
        }
        _serverText.Text = ServerText(document, reason);
        ToolTip.SetTip(_serverText, _serverText.Text);
        ShowServerActions(ServerActions(document, reason));

        bool conflict = document.Conflict != ServerConflict.None || document.IsOutdated;
        bool caution = conflict || document.Sync == ServerSync.LocalOnly || reason is not (EditLockReason.None or EditLockReason.ServerBusy);
        ServerBar.SetResource(Border.BackgroundProperty, caution ? "SystemFillColorCautionBackgroundBrush" : "CardBackgroundFillColorDefaultBrush");
        _serverIcon.Text = conflict || document.Sync == ServerSync.LocalOnly ? "" : reason == EditLockReason.None ? "" : "";
    }

    /// <summary>Was gerade angeboten wird, das Wichtigste zuerst.</summary>
    private List<ServerAction> ServerActions(ServerDocument document, EditLockReason reason)
    {
        var actions = new List<ServerAction>();
        void Add(string glyph, string text, Func<Task> work) => actions.Add(new ServerAction(glyph, text, work));
        if (reason == EditLockReason.ServerBusy)
        {
            if (_state.CanCancelServerWork) Add("\ue711", Strings.App_Unsaved_Cancel, () =>
            {
                _state.CancelServerWork();
                return Task.CompletedTask;
            });
            return actions;
        }
        Offer();
        // Gesperrt gibt es keine Befehlsleiste, drucken geht trotzdem
        if (reason is not (EditLockReason.None or EditLockReason.Operator or EditLockReason.Protected)) Add("\ue768", Strings.App_Nav_Print, () =>
        {
            _state.RequestPage("drucken");
            return Task.CompletedTask;
        });
        return actions;

        void Offer()
        {
            bool canSave = OperatorRules.CanSave(_state.OperatorMode);
            if (reason == EditLockReason.ServerOther)
            {
                if (canSave) Add("", ServerStrings.Server_Conflict_SaveAs, SaveAsAsync);
                return;
            }
            if (!_state.Server.IsSignedIn) Add("", ServerStrings.Server_SignIn_Button, async () =>
            {
                if (await ServerDialogs.ConnectAsync(this, _state)) await _state.RefreshServerDocumentAsync();
            });
            else if (document.IsOutdated)
            {
                Add("\ue72c", ServerStrings.Server_Window_Load, LoadOtherWindowAsync);
                if (canSave) Add("", ServerStrings.Server_Conflict_SaveAs, SaveAsAsync);
            }
            else if (document.Conflict != ServerConflict.None)
            {
                if (document.Conflict != ServerConflict.Gone) Add("", ServerStrings.Server_Conflict_Compare, CompareServerAsync);
                if (canSave) Add("", ServerStrings.Server_Conflict_SaveAs, () => _state.SaveConflictAsNewFileAsync(async () =>
                {
                    await SaveAsAsync();
                    return true;
                }));
                if (document.Conflict == ServerConflict.LockLost && canSave && document.Info.CanCheckOut) Add("", ServerStrings.Server_Conflict_CheckOutAgain, _state.CheckOutServerAsync);
                if (document.Conflict != ServerConflict.Gone) Add("", ServerStrings.Server_Conflict_LoadServer, LoadServerAsync);
            }
            else
            {
                if (document.IsLocalOnly && document.Sync != ServerSync.Transferring) Add("", ServerStrings.Server_Sync_Retry, () => _state.ServerTransferAsync(document));
                if (document.IsCheckedOut)
                {
                    if (canSave)
                    {
                        Add("", ServerStrings.Server_CheckIn_Menu, CheckInServerAsync);
                        Add("", ServerStrings.Server_Discard_Button, DiscardServerAsync);
                    }
                }
                else
                {
                    if (canSave && document.Info.Lock is null && (document.Info.CanCheckOut || document.Info.CheckOutProblem is null))
                        Add("", ServerStrings.Server_CheckOut_Button, _state.CheckOutServerAsync);
                    if (document.NewerRevision is not null) Add("", ServerStrings.Server_LoadNewer, LoadServerAsync);
                    Add("", LibraryStrings.Library_Ui_Refresh, _state.RefreshServerDocumentAsync);
                }
            }
        }
    }

    /// <summary>
    /// Zeigt die Knöpfe, in einem niedrigen Fenster nur den ersten und die übrigen im Menü. Neu gebaut werden sie nur, wenn sich das
    /// Angebot ändert; der Tastaturfokus bleibt dann in der Leiste.
    /// </summary>
    private void ShowServerActions(IReadOnlyList<ServerAction> actions)
    {
        _serverActions = actions;
        var shown = _low + "\n" + string.Join('\n', actions.Select(a => a.Text));
        if (shown == _serverButtonsShown) return;
        _serverButtonsShown = shown;
        bool focused = _serverFocusLost || _serverButtons.IsKeyboardFocusWithin;
        // Auch über einen Vorgang hinweg, solange dessen einziger Knopf „Abbrechen“ ist
        if (_serverButtons.Children.FirstOrDefault(b => b.IsKeyboardFocusWithin)?.Tag is string tag && tag != Strings.App_Unsaved_Cancel) _serverFocus = tag;
        _serverButtons.Children.Clear();
        var direct = _low && actions.Count > 1 ? actions.Take(1) : actions;
        foreach (var action in direct) _serverButtons.Children.Add(BannerButton(action.Glyph, action.Text, () => RunServerAction(action.Text)));
        if (_low && actions.Count > 1)
        {
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            foreach (var action in actions.Skip(1))
            {
                var item = MenuItem(action.Text, () => RunServerAction(action.Text));
                item.Tag = action.Text;
                menu.Items.Add(item);
            }
            _serverButtons.Children.Add(new DropDownButton { Content = ServerStrings.Server_Bar_More, Tag = ServerStrings.Server_Bar_More, Flyout = menu });
        }
        if (!focused || _serverFocusLost) return;
        _serverFocusLost = true;
        Dispatcher.UIThread.Post(() =>
        {
            _serverFocusLost = false;
            // Inzwischen kann der Benutzer woanders sein
            if (_serverButtons.Children.Count == 0 || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control and not TopLevel) return;
            (_serverButtons.Children.FirstOrDefault(b => Equals(b.Tag, _serverFocus)) ?? _serverButtons.Children[0]).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Führt aus, was die Leiste gerade unter diesem Namen anbietet.</summary>
    private void RunServerAction(string text)
    {
        if (_serverActions.FirstOrDefault(a => a.Text == text) is { } action) Ui.Run(_state, action.Work, text);
    }

    private string ServerText(ServerDocument document, EditLockReason reason)
    {
        string Text(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, [document.ServerPath, .. args]);
        if (reason == EditLockReason.ServerBusy) return ServerStrings.Server_Lock_Busy;
        if (reason == EditLockReason.ServerOther) return Text(ServerStrings.Server_Lock_Other, new Uri(document.Info.Server).Authority, document.Info.UserName);
        if (document.IsOutdated) return Text(ServerStrings.Server_Window_Differs);
        if (document.Conflict != ServerConflict.None) return ServerDocuments.ConflictText(document) + (document.IsLocalOnly ? " " + ServerStrings.Server_Conflict_Safe : "");
        if (document.Sync == ServerSync.Transferring) return Text(ServerStrings.Server_Sync_Transferring);
        if (document.Sync == ServerSync.LocalOnly) return Text(ServerStrings.Server_Sync_LocalOnly) + (document.Problem is { } problem ? " " + problem : "");
        if (document.IsCheckedOut) return Text(_state.IsDirty ? ServerStrings.Server_Sync_Unsaved : ServerStrings.Server_Sync_Mine, document.Info.Revision);
        if (document.Info.Lock is { } held) return Text(ServerStrings.Server_Lock_ByOther, held.By, held.Since.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), document.Info.Revision);
        var text = Text(ServerStrings.Server_Lock_NotCheckedOut, document.Info.Revision);
        if (document.Info.CheckOutProblem is { } cannot) text += " " + cannot;
        if (document.NewerRevision is { } newer) text += " " + string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Newer, newer);
        return text;
    }

    /// <summary>„Einchecken …“: fragt den Kommentar und legt den Stand als neue Fassung auf den Server.</summary>
    internal async Task CheckInServerAsync()
    {
        if (_state.CurrentServerDocument is not { } document) return;
        if (await ServerDialogs.AskCheckInAsync(this, document.ServerPath, _state.Server.CommentRequired) is { } comment) await _state.CheckInServerAsync(comment);
    }

    /// <summary>„Verwerfen“: gibt nach Rückfrage die eigenen Änderungen und die Sperre auf.</summary>
    internal async Task DiscardServerAsync()
    {
        if (_state.CurrentServerDocument is not { } document) return;
        if (await AskServerAsync(ServerStrings.Server_Discard_Button, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Discard_Text, document.ServerPath))) await _state.DiscardServerAsync();
    }

    private async Task LoadServerAsync()
    {
        if (_state.CurrentServerDocument is not { } document) return;
        // Ohne Eigenes gibt es nichts zu verlieren
        if (!_state.HasUnsaved) await _state.LoadServerStateAsync();
        else if (await AskServerAsync(ServerStrings.Server_Conflict_LoadServer, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Conflict_LoadText, document.ServerPath))) await _state.LoadServerStateAsync();
    }

    private async Task LoadOtherWindowAsync()
    {
        if (_state.CurrentServerDocument is not { } document) return;
        if (!_state.IsDirty || await AskServerAsync(ServerStrings.Server_Window_Load, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Window_LoadText, document.ServerPath))) _state.LoadOtherWindow();
    }

    private async Task CompareServerAsync()
    {
        if (await _state.CompareWithServerAsync() is { } comparison) await LibraryDialogs.ShowComparisonAsync(this, ServerStrings.Server_Conflict_CompareTitle, comparison);
    }

    private Task<bool> AskServerAsync(string title, string text) => ConfirmServer?.Invoke(title, text) ?? Dialogs.ConfirmAsync(this, title, text, warning: true);

    /// <summary>Einträge für Dokumente vom Server im Menü „Schutz und Bibliothek“.</summary>
    private void FillServerMenu(MenuFlyout menu)
    {
        if (_state.CurrentServerDocument is not { } document || !OperatorRules.CanSave(_state.OperatorMode) || _state.EditLock is EditLockReason.ServerBusy or EditLockReason.ServerOther) return;
        menu.Items.Add(new Separator());
        if (document.IsCheckedOut)
        {
            menu.Items.Add(MenuItem(ServerStrings.Server_CheckIn_Menu, () => Ui.Run(_state, CheckInServerAsync, ServerStrings.Server_CheckIn_Menu)));
            menu.Items.Add(MenuItem(ServerStrings.Server_Discard_Button, () => Ui.Run(_state, DiscardServerAsync, ServerStrings.Server_Discard_Button)));
        }
        else if (document.Info.Lock is null) menu.Items.Add(MenuItem(ServerStrings.Server_CheckOut_Button, () => Ui.Run(_state, _state.CheckOutServerAsync, ServerStrings.Server_CheckOut_Button)));
    }
}
