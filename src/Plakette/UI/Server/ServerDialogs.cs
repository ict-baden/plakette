// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.UI.Library;
using Setzerei.Client;

namespace Plakette.UI.Server;

/// <summary>Dialoge für die Verbindung zur Setzerei: verbinden und anmelden, einchecken, verwerfen, nur lokal gespeicherter Stand.</summary>
internal static class ServerDialogs
{
    /// <summary>
    /// „Mit einer Setzerei verbinden“: fragt die Adresse (wenn noch keine eingetragen ist), prüft den Server, trägt ihn ein und meldet
    /// an. Ist schon ein Server eingetragen, beginnt gleich die Anmeldung. true = angemeldet.
    /// </summary>
    /// <param name="owner">Fenster, über dem der Dialog steht.</param>
    /// <param name="state">Zustand mit der Verbindung.</param>
    /// <param name="address">Vorschlag für die Adresse; eingetragen wird sie erst, wenn der Benutzer „Verbinden“ wählt.</param>
    public static async Task<bool> ConnectAsync(Visual owner, AppState state, string? address = null)
    {
        var view = new ServerSignInView(state, address);
        var window = LibraryDialogs.NewWindow(ServerStrings.Server_Connect_Title, 520);
        window.Content = view;
        view.Done += window.Close;
        window.Closed += (_, _) => view.Cancel();
        window.Opened += (_, _) => view.Begin();
        await LibraryDialogs.ShowAsync(owner, window);
        return view.SignedIn;
    }

    /// <summary>Kommentar zum Einchecken; Pflicht, wenn der Server es verlangt. null = abgebrochen.</summary>
    public static async Task<string?> AskCheckInAsync(Visual owner, string path, bool required)
    {
        var window = LibraryDialogs.NewWindow(ServerStrings.Server_CheckIn_Title, 480);
        var (content, result) = CheckInView(path, required, window.Close);
        window.Content = content;
        await LibraryDialogs.ShowAsync(owner, window);
        return result();
    }

    /// <summary>Inhalt des Dialogs zum Einchecken (auch für Tests): Ansicht und das Ergebnis nach dem Schließen.</summary>
    internal static (Control Content, Func<string?> Result) CheckInView(string path, bool required, Action close)
    {
        string? result = null;
        var root = new StackPanel { Margin = new Thickness(24, 20) };
        root.Children.Add(Body(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_CheckIn_Info, path)));
        var caption = LibraryDialogs.Caption(required ? ServerStrings.Server_CheckIn_CommentRequired : ServerStrings.Server_CheckIn_Comment);
        caption.Margin = new Thickness(0, 14, 0, 4);
        root.Children.Add(caption);
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxLength = 2000, Tag = "comment" };
        AutomationProperties.SetName(box, ServerStrings.Server_CheckIn_Comment);
        root.Children.Add(box);
        var ok = LibraryDialogs.Button(ServerStrings.Server_CheckIn_Button, accent: true);
        ok.Tag = "ok";
        ok.IsEnabled = !required;
        box.TextChanged += (_, _) => ok.IsEnabled = !required || !string.IsNullOrWhiteSpace(box.Text);
        ok.Click += (_, _) =>
        {
            result = box.Text?.Trim() ?? "";
            close();
        };
        var cancel = LibraryDialogs.Button(LibraryStrings.Library_Ui_Cancel);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => close();
        root.Children.Add(LibraryDialogs.ButtonRow(ok, cancel));
        root.AttachedToVisualTree += (_, _) => box.Focus();
        return (root, () => result);
    }

    /// <summary>„Nur auf diesem Computer gespeichert“ vor dem Schließen: erneut übertragen (vorgewählt), liegen lassen, abbrechen.</summary>
    public static async Task<LocalOnlyChoice> AskLocalOnlyAsync(Visual owner, ServerDocument document)
    {
        var text = string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_LocalOnly_Text, document.ServerPath)
            + (document.Problem is { Length: > 0 } problem ? "\n\n" + problem : "");
        var retry = new Button { Content = ServerStrings.Server_Sync_Retry, MinWidth = 96, IsDefault = true };
        retry.Classes.Add("accent");
        var keep = new Button { Content = ServerStrings.Server_LocalOnly_Keep, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = Strings.App_Unsaved_Cancel, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        return (LocalOnlyChoice)await Dialogs.ShowAsync(owner, ServerStrings.Server_LocalOnly_Title, text, warning: true,
            [(retry, (int)LocalOnlyChoice.Retry), (keep, (int)LocalOnlyChoice.Keep), (cancel, (int)LocalOnlyChoice.Cancel)], focus: retry, cancel: (int)LocalOnlyChoice.Cancel);
    }

    internal static TextBlock Body(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("body");
        return block;
    }
}

/// <summary>
/// Inhalt des Dialogs „Mit einer Setzerei verbinden“: erst die Adresse, dann der Code. Der Browser öffnet sich von selbst mit der
/// Seite des Servers; dort bestätigt die Person, dass der Code derselbe ist.
/// </summary>
internal sealed class ServerSignInView : StackPanel
{
    private readonly AppState _state;
    private readonly StackPanel _addressPanel = new();
    private readonly StackPanel _codePanel = new() { IsVisible = false };
    private readonly TextBox _address = new() { PlaceholderText = "https://etiketten.example.com", Tag = "address" };
    private readonly SelectableTextBlock _code = new() { FontSize = 30, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14), Tag = "code" };
    private readonly SelectableTextBlock _page = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Tag = "page" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), IsVisible = false, Tag = "status" };
    private readonly TextBlock _info = ServerDialogs.Body(ServerStrings.Server_SignIn_Info);
    private readonly Button _go;
    private readonly Button _browser;
    private CancellationTokenSource? _work;
    private Uri? _link;

    /// <summary>Baut die Ansicht; <see cref="Begin"/> startet sie.</summary>
    /// <param name="state">Zustand mit der Verbindung.</param>
    /// <param name="address">Vorschlag für die Adresse.</param>
    public ServerSignInView(AppState state, string? address = null)
    {
        _state = state;
        _address.Text = address;
        Margin = new Thickness(24, 20);
        _addressPanel.Children.Add(ServerDialogs.Body(ServerStrings.Server_Connect_Info));
        var caption = LibraryDialogs.Caption(ServerStrings.Server_Connect_Address);
        caption.Margin = new Thickness(0, 14, 0, 4);
        _addressPanel.Children.Add(caption);
        AutomationProperties.SetName(_address, ServerStrings.Server_Connect_Address);
        _addressPanel.Children.Add(_address);
        Children.Add(_addressPanel);

        _info.Tag = "info";
        _codePanel.Children.Add(_info);
        AutomationProperties.SetName(_code, ServerStrings.Server_SignIn_Code);
        _codePanel.Children.Add(_code);
        _page.Classes.Add("caption");
        _codePanel.Children.Add(_page);
        Children.Add(_codePanel);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Children.Add(_status);

        _go = LibraryDialogs.Button(ServerStrings.Server_Connect_Button, accent: true);
        _go.IsDefault = true;
        _go.Tag = "connect";
        _go.Click += (_, _) => Start();
        _browser = LibraryDialogs.Button(ServerStrings.Server_SignIn_OpenBrowser);
        _browser.IsVisible = false;
        _browser.Tag = "browser";
        _browser.Click += (_, _) => OpenBrowser();
        var cancel = LibraryDialogs.Button(LibraryStrings.Library_Ui_Cancel);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Done?.Invoke();
        Children.Add(LibraryDialogs.ButtonRow(_browser, _go, cancel));
    }

    /// <summary>Fertig oder abgebrochen: Fenster schließen.</summary>
    public event Action? Done;

    /// <summary>Jemand ist angemeldet.</summary>
    public bool SignedIn { get; private set; }

    /// <summary>Öffnet die Seite des Servers (Tests: nichts).</summary>
    internal Func<Uri, string?> OpenLink { get; set; } = Services.Shell.OpenLink;

    /// <summary>Der laufende Vorgang (Tests).</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Beginnt: mit eingetragenem Server gleich die Anmeldung, sonst die Adresse.</summary>
    public void Begin()
    {
        if (_state.Server.IsConfigured) Start();
        else _address.Focus();
    }

    /// <summary>Bricht ab, was noch läuft.</summary>
    public void Cancel() => _work?.Cancel();

    private void Start() => Running = RunAsync();

    private async Task RunAsync()
    {
        _work?.Dispose();
        var work = _work = new CancellationTokenSource();
        _go.IsEnabled = _address.IsEnabled = false;
        try
        {
            if (!_state.Server.IsConfigured)
            {
                Show(ServerStrings.Server_Connect_Checking);
                var url = await _state.Server.ProbeAsync(_address.Text ?? "", work.Token);
                _state.UpdateSettings(s => s with { ServerUrl = url });
                if (!_state.Server.IsConfigured) throw new ServerException(ServerProblem.NotConfigured, ServerStrings.Server_Error_NotConfigured);
            }
            _addressPanel.IsVisible = false;
            Show(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_SignIn_Starting, _state.Server.DisplayName));
            var name = await _state.Server.SignInAsync(ShowCode, work.Token);
            SignedIn = true;
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_SignIn_Done, name, _state.Server.DisplayName));
            Done?.Invoke();
        }
        catch (ServerException ex)
        {
            // Der Code gilt nicht mehr: noch einmal versuchen beginnt mit einem neuen
            _codePanel.IsVisible = _browser.IsVisible = false;
            _addressPanel.IsVisible = !_state.Server.IsConfigured;
            _go.Content = ServerStrings.Server_Connect_Again;
            _go.IsVisible = true;
            Show(ex.Message, problem: true);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _go.IsEnabled = _address.IsEnabled = true;
        }
    }

    private Task ShowCode(SignInPrompt prompt)
    {
        _link = prompt.Link;
        _code.Text = ServerConnection.Clean(prompt.Code);
        _page.Text = prompt.Page.AbsoluteUri;
        _codePanel.IsVisible = _browser.IsVisible = true;
        _go.IsVisible = false;
        Show(ServerStrings.Server_SignIn_Waiting);
        _info.Text = !prompt.OtherHost ? ServerStrings.Server_SignIn_Info
            : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_SignIn_OtherHost, _state.Server.DisplayName, prompt.Link.IdnHost);
        _browser.Content = prompt.OtherHost ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_SignIn_OpenOther, prompt.Link.IdnHost) : ServerStrings.Server_SignIn_OpenBrowser;
        // Dort gibt die Person ihr Kennwort ein: eine fremde Adresse sieht sie, bevor der Browser sie öffnet
        if (!prompt.OtherHost) OpenBrowser();
        return Task.CompletedTask;
    }

    private void OpenBrowser()
    {
        if (_link is { } link && OpenLink(link) is { } problem) Show(problem, problem: true);
    }

    private void Show(string text, bool problem = false)
    {
        _status.Text = text;
        _status.IsVisible = true;
        _status.SetResource(TextBlock.ForegroundProperty, problem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }
}
