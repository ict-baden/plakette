// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.UI.Options;

namespace Plakette.UI.Server;

/// <summary>
/// Karte „Setzerei“ der Seite Einstellungen: verbinden, angemeldet als, abmelden, Server entfernen und Etiketten, die nur auf
/// diesem Computer liegen. Ist die Verbindung per Richtlinie abgeschaltet, sagt die Karte nur das.
/// </summary>
internal static class ServerOptions
{
    /// <summary>Baut die Karte in die Seite Einstellungen.</summary>
    public static void Build(OptionsBuilder b, AppState state)
    {
        var card = new ServerCard(state) { Tag = "server" };
        b.OnLoad(_ => card.Refresh());
        b.Group("", ServerStrings.Server_Options_Title, ServerStrings.Server_Options_Desc, card);
    }
}

/// <summary>Inhalt der Karte „Setzerei“.</summary>
internal sealed class ServerCard : StackPanel
{
    private readonly AppState _state;
    private int _generation;
    private string? _running;
    private bool _focusLost;

    /// <summary>Karte für den Zustand; aktualisiert sich, solange sie sichtbar ist.</summary>
    public ServerCard(AppState state)
    {
        _state = state;
        Spacing = 8;
        this.WhileAttached(() => { _state.ServerChanged += Refresh; Refresh(); }, () => _state.ServerChanged -= Refresh);
    }

    /// <summary>Fragt vor dem Entfernen und Abmelden nach (Tests: feste Antwort).</summary>
    internal Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Zeigt den aktuellen Zustand.</summary>
    public void Refresh()
    {
        bool focused = IsKeyboardFocusWithin;
        Children.Clear();
        int generation = ++_generation;
        var server = _state.Server;
        if (_state.Settings.ServerDisabled)
        {
            Children.Add(Line(ServerStrings.Server_Options_Disabled));
            return;
        }
        if (!server.IsConfigured)
        {
            Children.Add(ConnectButton(ServerStrings.Server_Connect_Offer));
            _ = ShowPendingAsync(generation);
            return;
        }
        Children.Add(Line(server.Address!.AbsoluteUri, strong: true));
        Children.Add(Line(server.State switch
        {
            ServerState.SignedOut => ServerStrings.Server_State_SignedOut,
            ServerState.Connected => string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_State_Connected, server.User?.Name, server.Info?.ServerVersion),
            ServerState.Offline or ServerState.Incompatible => server.Problem ?? "",
            _ => server.User is { } user ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_State_SignedIn, user.Name) : ServerStrings.Server_State_Unknown,
        }, warning: server.State is ServerState.Offline or ServerState.Incompatible));

        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        if (server.State == ServerState.SignedOut) buttons.Children.Add(ConnectButton(ServerStrings.Server_SignIn_Button));
        else
        {
            buttons.Children.Add(Tagged("check", OptionsBuilder.Button("", ServerStrings.Server_Options_Check, () => Ui.Run(_state, CheckAsync, ServerStrings.Server_Options_Check))));
            buttons.Children.Add(Tagged("signOut", OptionsBuilder.Button("", ServerStrings.Server_SignOut_Button, () => Ui.Run(_state, SignOutAsync, ServerStrings.Server_SignOut_Button))));
        }
        if (_state.IsLocked(nameof(PlaketteSettings.ServerUrl))) Children.Add(Line(OptionsStrings.Options_Policy_Locked));
        else buttons.Children.Add(Tagged("remove", OptionsBuilder.Button("", ServerStrings.Server_Options_Remove, () => Ui.Run(_state, RemoveAsync, ServerStrings.Server_Options_Remove))));
        Children.Add(buttons);
        if (_running is { } running)
        {
            _focusLost |= focused;
            buttons.IsEnabled = false;
            var line = Line(running);
            line.Tag = "running";
            AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
            Children.Add(line);
        }
        else if (focused || _focusLost)
        {
            _focusLost = false;
            buttons.Children[0].Focus();
        }
        _ = ShowPendingAsync(generation);
    }

    /// <summary>Etiketten, die nur auf diesem Computer liegen, mit „Öffnen“ und „Erneut übertragen“.</summary>
    private async Task ShowPendingAsync(int generation)
    {
        var pending = await _state.ServerDocuments.PendingAsync(all: true);
        if (generation != _generation || pending.Count == 0) return;
        var list = new StackPanel { Spacing = 4, Tag = "pending" };
        list.Children.Add(Line(ServerStrings.Server_Pending_Title, strong: true));
        foreach (var document in pending)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = Line(document.DisplayPath + " (" + document.Info.UserName + ")" + (document.Problem is { Length: > 0 } problem ? "\n" + problem : ""));
            row.Children.Add(text);
            var open = OptionsBuilder.Button("", ServerStrings.Server_Pending_Open, () => Ui.Run(_state, async () =>
            {
                var from = _state.CurrentPage;
                if (await _state.OpenPathAsync(document.WorkFile)) _state.ShowOpened(from);
            }, ServerStrings.Server_Pending_Open));
            open.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(open, 1);
            row.Children.Add(open);
            list.Children.Add(row);
        }
        if (_state.Server.IsSignedIn)
        {
            var retry = Tagged("retry", OptionsBuilder.Button("", ServerStrings.Server_Sync_Retry, () => Ui.Run(_state, async () =>
            {
                int left = await _state.ServerDocuments.TransferPendingAsync();
                if (left > 0) _state.Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Pending_Notice, left));
                else _state.Report(NoticeKind.Success, ServerStrings.Server_Pending_Done);
            }, ServerStrings.Server_Sync_Retry)));
            retry.HorizontalAlignment = HorizontalAlignment.Left;
            list.Children.Add(retry);
        }
        Children.Add(list);
    }

    private Button ConnectButton(string text) =>
        Tagged("connect", OptionsBuilder.Button("", text, () => Ui.Run(_state, () => ServerDialogs.ConnectAsync(this, _state), text)));

    private static Button Tagged(string tag, Button button)
    {
        button.Tag = tag;
        return button;
    }

    /// <summary>Zeigt, was gerade läuft, und sperrt so lange die Knöpfe. Läuft schon etwas, geschieht nichts.</summary>
    private async Task WorkAsync(string text, Func<Task> work)
    {
        if (_running is not null) return;
        _running = text;
        Refresh();
        try { await work(); }
        finally
        {
            _running = null;
            Refresh();
        }
    }

    private Task CheckAsync() => WorkAsync(ServerStrings.Server_Connect_Checking, CheckNowAsync);

    private async Task CheckNowAsync()
    {
        if (await _state.Server.ConnectAsync(again: true))
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_State_Connected, _state.Server.User?.Name, _state.Server.Info?.ServerVersion));
        else if (_state.Server.Problem is { } problem) _state.Report(NoticeKind.Warning, problem);
    }

    /// <summary>Meldet ab. Nicht übertragene Etiketten bleiben auf diesem Computer.</summary>
    internal async Task SignOutAsync()
    {
        if (!await AskAsync(ServerStrings.Server_SignOut_Button, ServerStrings.Server_SignOut_Text)) return;
        await WorkAsync(ServerStrings.Server_SignOut_Running, async () =>
        {
            await _state.Server.SignOutAsync();
            await _state.CleanServerFilesAsync();
        });
    }

    /// <summary>Meldet ab und trägt den Server aus. Nicht übertragene Etiketten bleiben auf diesem Computer.</summary>
    internal async Task RemoveAsync()
    {
        if (!await AskAsync(ServerStrings.Server_Options_Remove, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Options_RemoveText, _state.Server.DisplayName))) return;
        await WorkAsync(ServerStrings.Server_SignOut_Running, async () =>
        {
            await _state.Server.SignOutAsync();
            _state.UpdateSettings(s => s with { ServerUrl = "" });
            await _state.CleanServerFilesAsync();
        });
    }

    private async Task<bool> AskAsync(string title, string text)
    {
        var pending = await _state.ServerDocuments.PendingAsync();
        if (pending.Count > 0) text += "\n\n" + string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Pending_Stays, pending.Count);
        return await (Confirm?.Invoke(title, text) ?? Dialogs.ConfirmAsync(this, title, text, warning: pending.Count > 0));
    }

    private static TextBlock Line(string text, bool strong = false, bool warning = false)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        line.Classes.Add(strong ? "body" : "caption");
        if (warning) line.SetResource(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        return line;
    }
}
