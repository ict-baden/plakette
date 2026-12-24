// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.UI.Server;

namespace Plakette.UI;

/// <summary>
/// Verweise aus dem Browser (<see cref="ServerLink"/>). Sie öffnen eine Vorlage des eingerichteten Servers und sonst nichts: Vor dem
/// Verbinden mit einem Server und vor dem Anmelden fragt Plakette, das offene Etikett bleibt in seinem Reiter.
/// </summary>
public partial class MainWindow
{
    private ServerLink? _nextLink;
    private ServerLink? _currentLink;

    /// <summary>Fragt vor dem Verbinden und Anmelden: Text und Beschriftung des Knopfs (Tests: feste Antwort).</summary>
    internal Func<string, string, Task<bool>>? AskLink { get; set; }

    /// <summary>Verbindet und meldet an, mit der Adresse als Vorschlag (Tests: ohne Dialog).</summary>
    internal Func<string?, Task<bool>>? ConnectForLink { get; set; }

    /// <summary>Das Öffnen der Verweise (Tests).</summary>
    internal Task LinkWork { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Ein Verweis, den das System übergibt: Fenster nach vorn, dann die Vorlage öffnen. null = der Verweis war unbrauchbar. Einer nach
    /// dem anderen; kommen mehrere, während noch einer offen ist, gilt der letzte.
    /// </summary>
    internal void OpenLink(ServerLink? link)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (link is null)
        {
            _state.Report(NoticeKind.Warning, ServerStrings.Server_Link_Invalid);
            return;
        }
        // Zweimal geklickt
        if (link == _currentLink) return;
        _nextLink = link;
        if (LinkWork.IsCompleted) Ui.Run(_state, () => LinkWork = OpenLinksAsync(), ServerStrings.Server_Link_Title);
    }

    private async Task OpenLinksAsync()
    {
        while (_nextLink is { } link && IsVisible)
        {
            // Ein offener Dialog gehört zum jetzigen Etikett: Erst danach darf sich etwas anderes öffnen
            if (OwnedWindows.Any(w => w is { IsDialog: true, IsVisible: true }))
            {
                await Task.Delay(200);
                continue;
            }
            (_currentLink, _nextLink) = (link, null);
            try { await OpenLinkAsync(link); }
            finally { _currentLink = null; }
        }
    }

    private async Task OpenLinkAsync(ServerLink link)
    {
        var server = _state.Server;
        if (_state.IsDemo || _state.Settings.ServerDisabled || (!server.IsConfigured && _state.IsLocked(nameof(PlaketteSettings.ServerUrl))))
        {
            _state.Report(NoticeKind.Warning, ServerStrings.Server_Options_Disabled);
            return;
        }
        if (!server.IsConfigured)
        {
            // Nie selbst eintragen: Die Adresse steht danach als Vorschlag im Dialog, verbinden muss der Benutzer
            if (!await AskLinkAsync(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Link_Unknown, link.Server), ServerStrings.Server_Link_Connect)) return;
            if (!await ConnectAsync(link.Server)) return;
        }
        if (!link.IsFor(server.Address))
        {
            _state.Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Link_OtherServer, link.Server, server.Address?.AbsoluteUri));
            return;
        }
        await server.LoadSignInAsync();
        if (!server.IsSignedIn && server.State != ServerState.Incompatible)
        {
            if (!await AskLinkAsync(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Link_SignIn, server.DisplayName), ServerStrings.Server_SignIn_Button)) return;
            if (!await ConnectAsync(null)) return;
        }
        _state.Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Link_Opening, server.DisplayName));
        var from = _state.CurrentPage;
        // Ein leeres, unberührtes Etikett darf weichen, sonst ein eigener Reiter
        if (await _state.OpenServerFileAsync(link.FileId, newTab: _state.DocumentPath is not null || _state.IsDirty))
            _state.ShowOpened(from);
    }

    private Task<bool> ConnectAsync(string? address) => ConnectForLink?.Invoke(address) ?? ServerDialogs.ConnectAsync(this, _state, address);

    private async Task<bool> AskLinkAsync(string text, string button)
    {
        if (AskLink is { } ask) return await ask(text, button);
        var go = new Button { Content = button, MinWidth = 96 };
        var cancel = new Button { Content = Strings.App_Unsaved_Cancel, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsCancel = true, IsDefault = true };
        cancel.Classes.Add("accent");
        return await Dialogs.ShowAsync(this, ServerStrings.Server_Link_Title, text, warning: true, [(go, 1), (cancel, 0)], focus: cancel, cancel: 0) == 1;
    }
}
