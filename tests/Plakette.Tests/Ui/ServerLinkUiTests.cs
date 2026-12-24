// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;
using Plakette.UI.Server;
using Setzerei.Client;

namespace Plakette.Tests.Ui;

/// <summary>
/// Verweise aus dem Browser im Fenster: öffnen nur vom eingerichteten Server, fragen vor Verbinden und Anmelden, lassen das offene
/// Etikett in Ruhe. Dazu Änderungen auf dem Server bei offenen Dokumenten.
/// </summary>
public sealed class ServerLinkUiTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly List<(NoticeKind Kind, string Text)> _notices = [];

    public void Dispose() => _temp.Dispose();

    private AppState State(string url = FakeSetzerei.Url, SettingsLayers? layers = null)
    {
        var state = AppState.OpenWith(_temp.File("einstellungen.json"), layers);
        if (state.Settings.ServerUrl != url && url.Length > 0) state.UpdateSettings(s => s with { ServerUrl = url });
        state.UseServer(() => _secrets, _server.Handler);
        state.Notice += (kind, text) => _notices.Add((kind, text));
        return state;
    }

    private static MainWindow Show(AppState state)
    {
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static ServerLink Link(string id, string server = FakeSetzerei.Url) => ServerLink.Parse($"plakette:open?server={Uri.EscapeDataString(server)}&file={id}")!;

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Oeffnet_die_Vorlage_und_laesst_das_offene_Etikett_in_seinem_Reiter()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Versand/Paket.plakette");
            _server.SignIn(_secrets);
            using var state = State();
            var window = Show(state);
            try
            {
                window.AskLink = (_, _) => throw new InvalidOperationException("Hier gibt es nichts zu fragen.");
                // Ein leeres, unberührtes Etikett weicht
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Equal("Versand/Paket.plakette", state.CurrentServerDocument?.ServerPath);
                Assert.Equal("designer", window.CurrentSlug);
                Assert.Single(state.Tabs);

                // Eine angefangene Arbeit bleibt offen, ohne Frage
                state.NewTab();
                state.MarkEdited();
                var work = state.ActiveTab;
                var second = _server.AddLabel("Lager/Regal.plakette");
                state.AskUnsaved = () => throw new InvalidOperationException("Das offene Etikett ist nicht betroffen.");
                window.OpenLink(Link(second.Id));
                await window.LinkWork;
                Assert.Equal("Lager/Regal.plakette", state.CurrentServerDocument?.ServerPath);
                Assert.Equal(3, state.Tabs.Count);
                Assert.True(state.TabDirty(work));

                // Schon offen: nur dorthin wechseln
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Equal(3, state.Tabs.Count);
                Assert.Equal(file.Id, state.CurrentServerDocument?.Id);

                // Nur gelesen: nichts ausgecheckt, geändert oder gedruckt
                Assert.All(_server.Requests, r => Assert.StartsWith("GET ", r));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Unbrauchbarer_Verweis_und_fremder_Server_oeffnen_nichts_und_fragen_niemanden()
    {
        UiSession.Run(async () =>
        {
            _server.SignIn(_secrets);
            using var state = State();
            var window = Show(state);
            try
            {
                window.AskLink = (_, _) => throw new InvalidOperationException("Ein anderer Server wird nicht angeboten.");
                window.OpenLink(null);
                Assert.Equal((NoticeKind.Warning, ServerStrings.Server_Link_Invalid), _notices.Last());
                window.OpenLink(Link("f1", "https://evil.example/"));
                await window.LinkWork;
                Assert.Equal(NoticeKind.Warning, _notices.Last().Kind);
                Assert.Contains("https://evil.example/", _notices.Last().Text);
                Assert.Empty(_server.Requests);
                Assert.Equal(FakeSetzerei.Url, state.Settings.ServerUrl);
                Assert.Null(state.DocumentPath);

                // Datei gibt es nicht (mehr)
                window.OpenLink(Link("gibtsnicht"));
                await window.LinkWork;
                Assert.Equal(NoticeKind.Error, _notices.Last().Kind);
                Assert.Null(state.DocumentPath);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Ohne_Server_wird_erst_gefragt_und_nichts_von_selbst_eingetragen()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var state = State("");
            var window = Show(state);
            try
            {
                string? asked = null, offered = null;
                bool answer = false;
                window.AskLink = (text, _) => { asked = text; return Task.FromResult(answer); };
                window.ConnectForLink = address =>
                {
                    offered = address;
                    return Task.FromResult(false);
                };
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Contains(FakeSetzerei.Url, asked);
                Assert.Null(offered);

                // Ja: der Dialog mit der Adresse als Vorschlag; auch danach steht nichts in den Einstellungen
                answer = true;
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Equal(FakeSetzerei.Url, offered);
                Assert.Equal("", state.Settings.ServerUrl);
                Assert.Empty(_server.Requests);

                // Verbunden mit einem anderen Server als dem des Verweises: nicht öffnen
                window.ConnectForLink = _ =>
                {
                    state.UpdateSettings(s => s with { ServerUrl = "https://anders.example/" });
                    return Task.FromResult(true);
                };
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Null(state.DocumentPath);
                Assert.Empty(_server.Requests);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Der_Dialog_schlaegt_die_Adresse_nur_vor()
    {
        UiSession.Run(() =>
        {
            using var state = State("");
            var view = new ServerSignInView(state, "https://labels.example/") { OpenLink = _ => throw new InvalidOperationException("Kein Browser ohne Klick.") };
            var window = new Window { Content = view };
            window.Show();
            view.Begin();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("https://labels.example/", view.GetLogicalDescendants().OfType<TextBox>().Single(b => Equals(b.Tag, "address")).Text);
            Assert.True(view.Running.IsCompleted);
            Assert.Empty(_server.Requests);
            Assert.Equal("", state.Settings.ServerUrl);
            window.Close();
        });
    }

    [Fact]
    public void Abgemeldet_wird_gefragt_und_nach_dem_Anmelden_geoeffnet()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var state = State();
            var window = Show(state);
            try
            {
                bool answer = false;
                int connects = 0;
                window.AskLink = (_, button) =>
                {
                    Assert.Equal(ServerStrings.Server_SignIn_Button, button);
                    return Task.FromResult(answer);
                };
                window.ConnectForLink = async address =>
                {
                    Assert.Null(address);
                    connects++;
                    return (await state.Server.SignInAsync(_ => Task.CompletedTask)).Length > 0;
                };
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Equal(0, connects);
                Assert.Empty(_server.Requests);

                answer = true;
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Equal(1, connects);
                Assert.Equal(file.Id, state.CurrentServerDocument?.Id);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Per_Richtlinie_abgeschaltet_oeffnet_kein_Verweis()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            _server.SignIn(_secrets);
            using var state = State();
            state.UpdateSettings(s => s with { ServerDisabled = true });
            var window = Show(state);
            try
            {
                window.AskLink = (_, _) => throw new InvalidOperationException("Abgeschaltet heißt: nichts anbieten.");
                window.OpenLink(Link(file.Id));
                await window.LinkWork;
                Assert.Equal((NoticeKind.Warning, ServerStrings.Server_Options_Disabled), _notices.Last());
                Assert.Empty(_server.Requests);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Wartet_auf_offene_Dialoge_und_nimmt_den_letzten_Verweis()
    {
        UiSession.Run(async () =>
        {
            var first = _server.AddLabel("Eins.plakette");
            var last = _server.AddLabel("Zwei.plakette");
            _server.SignIn(_secrets);
            using var state = State();
            var window = Show(state);
            try
            {
                var dialog = new Window { Width = 200, Height = 100 };
                var closed = dialog.ShowDialog(window);
                window.OpenLink(Link(first.Id));
                window.OpenLink(Link(last.Id));
                await Task.Delay(300);
                Assert.Empty(_server.Requests);
                Assert.Null(state.DocumentPath);
                dialog.Close();
                await closed;
                await window.LinkWork;
                Assert.Equal(last.Id, state.CurrentServerDocument?.Id);
                Assert.Single(state.Tabs);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Arbeit_waehrend_des_Ladens_wird_nicht_ersetzt()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            _server.SignIn(_secrets);
            using var state = State();
            var window = Show(state);
            try
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _server.Before = r => r.Path.EndsWith("/content", StringComparison.Ordinal) ? gate.Task : Task.CompletedTask;
                var opening = state.OpenServerFileAsync(file.Id);
                state.Document.Items.Add(new TextItem { Name = "Neu", Content = "Inzwischen getippt" });
                state.MarkEdited();
                var work = state.ActiveTab;
                gate.SetResult();
                Assert.True(await opening);
                Assert.Equal(2, state.Tabs.Count);
                Assert.True(state.TabDirty(work));
                Assert.Equal(file.Id, state.CurrentServerDocument?.Id);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    // ----- Änderungen verfolgen -----

    private static LibraryChange Change(string id, string kind = "file") => new() { Id = id, Kind = kind, Name = id, Change = "revised", Available = true };

    [Fact]
    public void Neuere_Fassung_wird_angeboten_aber_nie_von_selbst_geladen()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Versand/Paket.plakette", "Alt");
            var other = _server.AddLabel("Andere.plakette");
            _server.SignIn(_secrets);
            using var state = State();
            var window = Show(state);
            try
            {
                var seen = new List<IReadOnlyList<LibraryChange>>();
                state.ServerFilesChanged += seen.Add;
                Assert.True(await state.OpenServerFileAsync(file.Id));
                window.ShowPage("designer");
                _server.AddRevision(file, FakeSetzerei.Label("Neu"));
                int before = _server.Requests.Count;
                await state.ApplyServerChangesAsync([Change(other.Id)]);
                Assert.Equal(before, _server.Requests.Count);
                Assert.Single(seen);

                await state.ApplyServerChangesAsync([Change(file.Id)]);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Alt", ((TextItem)state.Document.Items[0]).Content);
                Assert.Equal((NoticeKind.Info, string.Format(ServerStrings.Server_Watch_Newer, "Versand/Paket.plakette", file.Latest.Number)), _notices.Last());
                var page = (DesignerPage)window.PageFor("designer");
                Assert.Contains(page.ServerBanner.GetLogicalDescendants().OfType<Button>(), b => Equals(b.Tag, ServerStrings.Server_LoadNewer));

                // Dieselbe Fassung meldet es nur einmal, auch bei Änderungen am Ordner darüber
                int notices = _notices.Count;
                await state.ApplyServerChangesAsync([Change("d-Versand", "folder")]);
                await state.ApplyServerChangesAsync([]);
                Assert.Equal(notices, _notices.Count);

                Assert.True(await state.LoadServerStateAsync());
                Assert.Equal("Neu", ((TextItem)state.Document.Items[0]).Content);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Verlorene_Sperre_laesst_die_eigene_Arbeit_stehen()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette", "Alt");
            _server.SignIn(_secrets);
            using var state = State();
            var window = Show(state);
            try
            {
                Assert.True(await state.OpenServerFileAsync(file.Id));
                Assert.True(await state.CheckOutServerAsync());
                ((TextItem)state.Document.Items[0]).Content = "Meins";
                state.MarkEdited();
                FakeSetzerei.Release(file);
                _server.AddRevision(file, FakeSetzerei.Label("Von Otto"));
                await state.ApplyServerChangesAsync([Change(file.Id)]);
                Assert.Equal("Meins", ((TextItem)state.Document.Items[0]).Content);
                Assert.True(state.IsDirty);
                Assert.False(state.CurrentServerDocument!.IsCheckedOut);
                Assert.Contains("Von Otto", System.Text.Encoding.UTF8.GetString(file.Latest.Content));

                // „Neuere Fassung laden“ ersetzt Ungespeichertes nur nach Rückfrage
                Dispatcher.UIThread.RunJobs();
                var page = (DesignerPage)window.PageFor("designer");
                window.ShowPage("designer");
                int asked = 0;
                page.ConfirmServer = (_, _) => { asked++; return Task.FromResult(false); };
                page.ServerBanner.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, ServerStrings.Server_LoadNewer)).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Until(() => asked == 1);
                Assert.Equal("Meins", ((TextItem)state.Document.Items[0]).Content);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Beobachter_meldet_im_Thread_der_Oberflaeche_und_endet_mit_dem_Fenster()
    {
        UiSession.Run(async () =>
        {
            _server.SignIn(_secrets);
            using var state = State();
            var seen = new List<bool>();
            state.ServerFilesChanged += _ => seen.Add(Dispatcher.UIThread.CheckAccess());
            state.WatchServer(TimeSpan.FromMilliseconds(20));
            await state.Server.LoadSignInAsync();
            await Until(() => seen.Count == 1);
            Assert.True(seen[0]);
            state.StopWatchingServer();
            await Task.Delay(100);
            int asked = _server.Requests.Count;
            await Task.Delay(200);
            Assert.Equal(asked, _server.Requests.Count);
        });
    }
}
