// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;
using Plakette.UI.Server;

namespace Plakette.Tests.Ui;

/// <summary>
/// Dokumente vom Server in der App: Sperre und Leiste im Designer, Speichern gilt erst auf dem Server, Schließen, Konflikte,
/// „Speichern unter“, zuletzt verwendet, Wiederherstellung, Einstellungen und Anmeldedialog.
/// </summary>
public sealed class ServerUiTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();

    public void Dispose() => _temp.Dispose();

    private AppState State(bool signedIn = true, string url = FakeSetzerei.Url, SettingsLayers? layers = null)
    {
        if (signedIn && !_secrets.Contains(ServerTokenStore.Module, ServerTokenStore.KeyFor(new Uri(FakeSetzerei.Url)))) _server.SignIn(_secrets);
        var state = AppState.OpenWith(_temp.File("einstellungen.json"), layers);
        if (state.Settings.ServerUrl != url && url.Length > 0) state.UpdateSettings(s => s with { ServerUrl = url });
        state.UseServer(() => _secrets, _server.Handler);
        return state;
    }

    private static MainWindow Show(AppState state)
    {
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static Button Tagged(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Tag, tag));

    private static bool Offers(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().Any(b => Equals(b.Tag, tag));

    private static string BannerText(DesignerPage page) => page.ServerBanner.GetLogicalDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, "serverText")).Text ?? "";

    private static void Edit(AppState state, string text)
    {
        ((TextItem)state.Document.Items[0]).Content = text;
        state.MarkEdited();
    }

    /// <summary>Wartet, bis <paramref name="condition"/> gilt (Antworten kommen über den Thread der Oberfläche zurück).</summary>
    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Voller_Kreis_im_Designer_mit_ehrlicher_Leiste()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Versand/Paket.plakette");
            using var state = State();
            var window = Show(state);
            try
            {
                var page = (DesignerPage)window.PageFor("designer");
                Assert.False(page.ServerBanner.IsVisible);
                Assert.True(await state.OpenServerFileAsync(file.Id));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(EditLockReason.NotCheckedOut, state.EditLock);
                Assert.True(page.ServerBanner.IsVisible);
                Assert.Contains("Versand/Paket.plakette", BannerText(page));
                Assert.True(Offers(page.ServerBanner, ServerStrings.Server_CheckOut_Button));
                Assert.True(Offers(page.ServerBanner, Strings.App_Nav_Print));
                Assert.False(page.LockBanner.IsVisible);
                Assert.DoesNotContain("server" + Path.DirectorySeparatorChar, window.Title);
                Assert.Contains("Paket.plakette", window.Title);
                // Nicht ausgecheckt: nicht speichern
                Assert.False(state.SaveTo(state.DocumentPath!));

                Assert.True(await state.CheckOutServerAsync());
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(EditLockReason.None, state.EditLock);
                Assert.True(Offers(page.ServerBanner, ServerStrings.Server_CheckIn_Menu));

                Edit(state, "Neu");
                Assert.True(state.AnyDirty);
                Assert.True(await state.SaveAsync());
                Assert.False(state.AnyDirty);
                Assert.Contains("Neu", System.Text.Encoding.UTF8.GetString(file.Working!));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(string.Format(ServerStrings.Server_Sync_Mine, "Versand/Paket.plakette", "1.0"), BannerText(page));

                Edit(state, "Noch neuer");
                Assert.True(await state.CheckInServerAsync("fertig"));
                Assert.Equal((2, "fertig"), (file.Revisions.Count, file.Latest.Comment));
                Assert.Contains("Noch neuer", System.Text.Encoding.UTF8.GetString(file.Latest.Content));
                Assert.Equal(EditLockReason.NotCheckedOut, state.EditLock);
                Assert.True(state.IsUnchangedServerRevision);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Nur_lokal_gespeichert_gilt_nie_als_gespeichert()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var state = State();
            var window = Show(state);
            try
            {
                var page = (DesignerPage)window.PageFor("designer");
                await state.OpenServerFileAsync(file.Id);
                await state.CheckOutServerAsync();
                var notices = new List<(NoticeKind Kind, string Text)>();
                state.Notice += (kind, text) => notices.Add((kind, text));
                _server.Offline = true;
                Edit(state, "Unterwegs");
                Assert.False(await state.SaveAsync());
                Dispatcher.UIThread.RunJobs();
                Assert.False(state.IsDirty);
                Assert.True(state.HasUnsaved);
                Assert.True(state.AnyDirty);
                Assert.Contains("*", window.Title);
                Assert.DoesNotContain(notices, n => n.Kind == NoticeKind.Success);
                Assert.Contains(notices, n => n.Kind == NoticeKind.Warning);
                Assert.True(Offers(page.ServerBanner, ServerStrings.Server_Sync_Retry));
                // Weiter bearbeiten geht auch ohne Netz
                Assert.Equal(EditLockReason.None, state.EditLock);

                // Beim Schließen: abbrechen, liegen lassen, erneut übertragen
                var answers = new Queue<LocalOnlyChoice>([LocalOnlyChoice.Cancel, LocalOnlyChoice.Retry, LocalOnlyChoice.Keep]);
                state.AskLocalOnly = _ => Task.FromResult(answers.Dequeue());
                Assert.False(await state.ConfirmLeaveAllAsync());
                Assert.True(await state.ConfirmLeaveAllAsync());
                Assert.Empty(answers);
                state.AskLocalOnly = _ =>
                {
                    _server.Offline = false;
                    return Task.FromResult(LocalOnlyChoice.Retry);
                };
                Assert.True(await state.ConfirmLeaveAllAsync());
                Assert.False(state.AnyDirty);
                Assert.NotNull(file.Working);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Ist_der_Server_wieder_da_wird_von_selbst_uebertragen()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            var other = _server.AddLabel("Regal.plakette");
            using var state = State();
            await state.OpenServerFileAsync(file.Id);
            await state.CheckOutServerAsync();
            await state.OpenServerFileAsync(other.Id, newTab: true);
            await state.CheckOutServerAsync();
            _server.Offline = true;
            Edit(state, "Regal unterwegs");
            Assert.False(await state.SaveAsync());
            state.SwitchTab(state.Tabs[0]);
            Edit(state, "Paket unterwegs");
            Assert.False(await state.SaveAsync());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((null, null), (file.Working, other.Working));

            // Irgendeine Anfrage erreicht ihn wieder, etwa die des Beobachters
            _server.Offline = false;
            await state.Server.ConnectAsync(again: true);
            await Until(() => file.Working is not null && other.Working is not null && !state.AnyDirty);
            Assert.Contains("Paket unterwegs", System.Text.Encoding.UTF8.GetString(file.Working!));
            Assert.Contains("Regal unterwegs", System.Text.Encoding.UTF8.GetString(other.Working!));
        });
    }

    [Fact]
    public void Speichern_in_der_Rueckfrage_vor_dem_Schliessen_fragt_bei_fehlendem_Netz_noch_einmal()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var state = State();
            await state.OpenServerFileAsync(file.Id);
            await state.CheckOutServerAsync();
            Edit(state, "Neu");
            _server.Offline = true;
            state.AskUnsaved = () => Task.FromResult(UnsavedChoice.Save);
            int asked = 0;
            state.AskLocalOnly = _ => { asked++; return Task.FromResult(LocalOnlyChoice.Cancel); };
            Assert.False(await state.CloseTabAsync(state.ActiveTab));
            Assert.Equal(1, asked);
            state.AskLocalOnly = _ => Task.FromResult(LocalOnlyChoice.Keep);
            Assert.True(await state.CloseTabAsync(state.ActiveTab));

            // Nach dem Neustart: Hinweis, dann von selbst übertragen
            using var later = State();
            string? notice = null;
            later.Notice += (kind, text) => { if (kind == NoticeKind.Warning) notice = text; };
            await later.StartServerAsync();
            Assert.Equal(string.Format(ServerStrings.Server_Pending_Notice, 1), notice);
            _server.Offline = false;
            await later.StartServerAsync();
            Assert.Contains("Neu", System.Text.Encoding.UTF8.GetString(file.Working!));
        });
    }

    [Fact]
    public void Konflikt_sperrt_bietet_Auswege_und_sichert_den_eigenen_Stand()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Versand/Paket.plakette");
            using var state = State();
            var window = Show(state);
            try
            {
                var page = (DesignerPage)window.PageFor("designer");
                await state.OpenServerFileAsync(file.Id);
                await state.CheckOutServerAsync();
                Edit(state, "Meins");
                FakeSetzerei.Release(file);
                _server.AddRevision(file, FakeSetzerei.Label("Von Otto"));
                Assert.False(await state.SaveAsync());
                Dispatcher.UIThread.RunJobs();
                Assert.True(state.IsEditLocked);
                Assert.True(Offers(page.ServerBanner, ServerStrings.Server_Conflict_Compare));
                Assert.True(Offers(page.ServerBanner, ServerStrings.Server_Conflict_LoadServer));
                Assert.False(Offers(page.ServerBanner, ServerStrings.Server_Conflict_CheckOutAgain));
                var comparison = await state.CompareWithServerAsync();
                Assert.False(comparison!.Same);

                // Dialog abgebrochen oder inzwischen ein anderer Reiter vorn: Der eigene Stand bleibt
                Assert.False(await state.SaveConflictAsNewFileAsync(() => Task.FromResult(true)));
                var tab = state.ActiveTab;
                Assert.False(await state.SaveConflictAsNewFileAsync(() => { state.NewTab(); return Task.FromResult(true); }));
                state.SwitchTab(tab);
                Assert.Equal(ServerConflict.NewRevision, state.CurrentServerDocument!.Conflict);

                var target = _temp.File("gesichert.plakette");
                Assert.True(await state.SaveConflictAsNewFileAsync(() => Task.FromResult(state.SaveTo(target))));
                Assert.Equal("Meins", ((TextItem)LabelFile.Load(target).Items[0]).Content);
                Assert.Null(state.CurrentServerDocument);
                Assert.Empty(await state.ServerDocuments.PendingAsync(all: true));
                Assert.Equal(2, file.Revisions.Count);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Verlorene_Sperre_mit_ungespeicherten_Aenderungen_ersetzt_nichts()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var state = State();
            await state.OpenServerFileAsync(file.Id);
            await state.CheckOutServerAsync();
            Edit(state, "Meins");
            FakeSetzerei.Release(file);
            await state.RefreshServerDocumentAsync();
            Assert.Equal(EditLockReason.NotCheckedOut, state.EditLock);
            _server.AddRevision(file, FakeSetzerei.Label("Von Otto"));
            // Auschecken lädt nicht Ottos Fassung über das Ungespeicherte
            Assert.False(await state.CheckOutServerAsync());
            Assert.Equal("Meins", ((TextItem)state.Document.Items[0]).Content);
            Assert.Equal(ServerConflict.NewRevision, state.CurrentServerDocument!.Conflict);
            Assert.True(await state.LoadServerStateAsync());
            Assert.Equal("Von Otto", ((TextItem)state.Document.Items[0]).Content);
        });
    }

    [Fact]
    public void Verwerfen_fragt_nach_und_laedt_die_Fassung_vom_Server()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette", "Alt");
            using var state = State();
            var window = Show(state);
            try
            {
                var page = (DesignerPage)window.PageFor("designer");
                await state.OpenServerFileAsync(file.Id);
                await state.CheckOutServerAsync();
                Edit(state, "Neu");
                await state.SaveAsync();
                page.ConfirmServer = (_, _) => Task.FromResult(false);
                await page.DiscardServerAsync();
                Assert.Equal("Greta", file.LockedBy);
                page.ConfirmServer = (_, _) => Task.FromResult(true);
                await page.DiscardServerAsync();
                Assert.Null(file.LockedBy);
                Assert.Equal("Alt", ((TextItem)state.Document.Items[0]).Content);
                Assert.False(state.AnyDirty);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Zweites_Fenster_ueberschreibt_nicht()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var a = State();
            using var b = State();
            await a.OpenServerFileAsync(file.Id);
            await a.CheckOutServerAsync();
            await b.OpenServerFileAsync(file.Id);
            Edit(b, "Aus B");
            Assert.True(await b.SaveAsync());
            Edit(a, "Aus A");
            Assert.False(await a.SaveAsync());
            Assert.True(a.IsDirty);
            Assert.Contains("Aus B", System.Text.Encoding.UTF8.GetString(file.Working!));
        });
    }

    [Fact]
    public void Speichern_unter_nimmt_Bilder_und_Tabellen_mit_und_ueberschreibt_nichts()
    {
        UiSession.Run(async () =>
        {
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
            var logo = _server.Add("Bilder/Logo.png", png);
            var table = _server.Add("Versand/Artikel.csv", "Nr;Name\n1;Apfel"u8.ToArray());
            var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
            document.Items.Add(new ImageItem { Id = "bild0001", Name = "Logo", Path = "../Bilder/Logo.png", WidthMm = 10, HeightMm = 10 });
            document.PrimaryLabel.Databases.Add(new Core.Data.DatabaseSource { Name = "Artikel", Kind = Core.Data.DatabaseKind.Csv, Connection = new Core.Data.DatabaseConnection { FilePath = "Artikel.csv" } });
            var file = _server.Add("Versand/Paket.plakette", LabelFile.SerializeToUtf8(document));
            file.References.AddRange([("../Bilder/Logo.png", logo.Id), ("Artikel.csv", table.Id)]);
            using var state = State();
            Assert.True(await state.OpenServerFileAsync(file.Id));
            Assert.NotNull(Core.Rendering.Images.LabelImages.Inspect(state.Document, (ImageItem)state.Document.Items[0], null, out var error));
            Assert.Null(error);

            var folder = _temp.File("ziel");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Artikel.csv"), "etwas anderes");
            Assert.True(state.SaveTo(Path.Combine(folder, "Kopie.plakette")));
            Assert.Null(state.CurrentServerDocument);
            Assert.Equal("etwas anderes", File.ReadAllText(Path.Combine(folder, "Artikel.csv")));
            var saved = LabelFile.Load(Path.Combine(folder, "Kopie.plakette"));
            Assert.Equal("Artikel (2).csv", saved.PrimaryLabel.Databases[0].Connection!.FilePath);
            Assert.DoesNotContain("server", File.ReadAllText(Path.Combine(folder, "Kopie.plakette")));
            await state.CleanServerFilesAsync();
            Assert.NotNull(Core.Rendering.Images.LabelImages.Inspect(saved, (ImageItem)saved.Items[0], null, out error));
        });
    }

    [Fact]
    public void Zuletzt_verwendet_und_Reiter_zeigen_den_Pfad_auf_dem_Server()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Versand/Paket.plakette");
            using var state = State();
            var window = Show(state);
            try
            {
                await state.OpenServerFileAsync(file.Id, newTab: true);
                Assert.Equal("etiketten.example/Versand/Paket.plakette", state.DocumentDisplayPath);
                Assert.Equal("", state.Settings.LastFolder);
                Assert.Empty(state.Settings.RecentFolders);
                var tab = state.ActiveTab;
                // Ein zweites Öffnen wechselt nur den Reiter
                state.NewTab();
                Assert.True(await state.OpenServerFileAsync(file.Id));
                Assert.Same(tab, state.ActiveTab);
                window.ShowPage("start");
                List<string> Texts() => [.. window.PageFor("start").GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];
                // Die Angaben hinter dem Ordner kommen mit dem Vorschaubild aus dem Hintergrund
                await Until(() => Texts().Any(t => t.StartsWith("etiketten.example/Versand · ", StringComparison.Ordinal)));
                var texts = Texts();
                Assert.DoesNotContain(texts, t => t.Contains(state.CurrentServerDocument!.Id + Path.DirectorySeparatorChar, StringComparison.Ordinal));

                var recent = Assert.Single(state.Settings.RecentFiles);
                Assert.True(await state.CloseTabAsync(state.ActiveTab));
                Assert.True(await state.OpenRecentAsync(recent));
                Assert.Equal("Versand/Paket.plakette", state.CurrentServerDocument?.ServerPath);
                await state.CloseTabAsync(state.ActiveTab);
                state.NewDocument();
                await state.CleanServerFilesAsync();
                Assert.Empty(state.Settings.RecentFiles);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Wiederherstellung_verbindet_wieder_mit_dem_Server()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            var folder = _temp.File("Wiederherstellung");
            using (var state = State())
            {
                state.EnableRecovery(folder, startTimer: false);
                await state.OpenServerFileAsync(file.Id);
                await state.CheckOutServerAsync();
                Edit(state, "Vor dem Absturz");
                Assert.Equal(1, state.SaveRecovery());
            }
            using var after = State();
            after.EnableRecovery(folder, startTimer: false);
            Assert.True(after.IsDirty);
            Assert.Equal("Paket.plakette", after.DocumentName);
            Assert.Equal(EditLockReason.None, after.EditLock);
            Assert.True(await after.SaveAsync());
            Assert.Contains("Vor dem Absturz", System.Text.Encoding.UTF8.GetString(file.Working!));
            // Gespeichert: Der nächste Takt räumt die Sicherung samt Herkunft weg
            Assert.Equal(0, after.SaveRecovery());
            Assert.Empty(Directory.EnumerateFiles(folder, "reiter-*", SearchOption.AllDirectories));
        });
    }

    /// <summary>Eine ältere Fassung zum Nachsehen ist ohne Namen offen: Auch nach einem Absturz speichert nichts in die Arbeitsdatei oder nennt sie.</summary>
    [Fact]
    public void Wiederherstellung_einer_aelteren_Fassung_bleibt_ohne_Namen()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            _server.AddRevision(file, FakeSetzerei.Label("Neuer"));
            var folder = _temp.File("Wiederherstellung");
            using (var state = State())
            {
                state.EnableRecovery(folder, startTimer: false);
                Assert.True(await state.OpenServerRevisionAsync(file.Id, "1.0"));
                Assert.NotNull(state.ActiveTab.ServerSource);
                Edit(state, "Vor dem Absturz");
                Assert.Equal(1, state.SaveRecovery());
            }
            using var after = State();
            after.EnableRecovery(folder, startTimer: false);
            Assert.True(after.IsDirty);
            Assert.Equal((null, null, null), (after.DocumentPath, after.CurrentServerDocument, after.DocumentDisplayPath));
            Assert.Equal(file.Id, after.ActiveTab.ServerSource?.Id);
            Assert.Equal(2, file.Revisions.Count);
            Assert.Null(file.Working);
        });
    }

    [Fact]
    public void Ohne_Server_aendert_sich_nichts_ausser_dem_Angebot()
    {
        UiSession.Run(async () =>
        {
            using var state = State(signedIn: false, url: "");
            var window = Show(state);
            try
            {
                await state.StartServerAsync();
                Assert.False(((DesignerPage)window.PageFor("designer")).ServerBanner.IsVisible);
                window.ShowPage("einstellungen");
                Dispatcher.UIThread.RunJobs();
                var card = window.PageFor("einstellungen").GetLogicalDescendants().OfType<ServerCard>().Single();
                Assert.Equal("connect", Assert.Single(card.GetLogicalDescendants().OfType<Button>()).Tag);
                Assert.Empty(_server.Requests);
                Assert.False(Directory.Exists(_temp.File("server")));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Verbinden_prueft_traegt_ein_und_zeigt_den_Code()
    {
        UiSession.Run(async () =>
        {
            using var state = State(signedIn: false, url: "");
            var opened = new List<Uri>();
            var view = new ServerSignInView(state) { OpenLink = uri => { opened.Add(uri); return null; } };
            bool done = false;
            view.Done += () => done = true;
            var window = new Window { Content = view };
            window.Show();
            view.Begin();
            var address = view.GetLogicalDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "address"));
            address.Text = "http://etiketten.example";
            Tagged(view, "connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await view.Running;
            Assert.Equal("", state.Settings.ServerUrl);
            Assert.Equal(ServerStrings.Server_Error_Unencrypted, view.GetLogicalDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, "status")).Text);

            address.Text = "etiketten.example";
            _server.Approves = null;
            Tagged(view, "connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => opened.Count == 1);
            Assert.Equal("WXYZ-1234", view.GetLogicalDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, "code")).Text);
            _server.Approves = "Greta";
            await view.Running;
            Assert.True(done && view.SignedIn);
            Assert.Equal((FakeSetzerei.Url, "Greta", ServerState.Connected), (state.Settings.ServerUrl, state.Server.User?.Name, state.Server.State));
            Assert.DoesNotContain("sza_", File.ReadAllText(_temp.File("einstellungen.json")));
            window.Close();
        });
    }

    [Fact]
    public void Anmeldung_an_einer_anderen_Adresse_oeffnet_den_Browser_erst_auf_Klick() => UiSession.Run(async () =>
    {
        using var state = State(signedIn: false);
        var opened = new List<Uri>();
        var view = new ServerSignInView(state) { OpenLink = uri => { opened.Add(uri); return null; } };
        var window = new Window { Content = view };
        window.Show();
        string Text(string tag) => view.GetLogicalDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, tag)).Text ?? "";
        // Unverschlüsselt: ein Satz statt einer Seite
        _server.SignInPage = "http://etiketten.example/geraet";
        view.Begin();
        await view.Running;
        Assert.Equal(string.Format(ServerStrings.Server_Error_SignInAddress, "etiketten.example"), Text("status"));
        // Unbrauchbar: dasselbe, und der Knopf versucht es neu
        _server.SignInPage = "geraet";
        Tagged(view, "connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await view.Running;
        Assert.Equal(string.Format(ServerStrings.Server_Error_SignInAddress, "etiketten.example"), Text("status"));
        Assert.True(Tagged(view, "connect").IsEffectivelyVisible && Tagged(view, "connect").IsEnabled);

        _server.Approves = null;
        _server.SignInPage = "https://konto.fremd.example/geraet";
        Tagged(view, "connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Tagged(view, "browser").IsVisible);
        Assert.Empty(opened);
        Assert.Contains("konto.fremd.example", Text("info"));
        Assert.Contains("konto.fremd.example", Tagged(view, "browser").Content as string);
        Tagged(view, "browser").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("konto.fremd.example", Assert.Single(opened).Host);
        _server.Approves = "Greta";
        await view.Running;
        Assert.True(view.SignedIn);
        window.Close();
    });

    [Fact]
    public void Abmelden_wirkt_sofort_zeigt_den_Vorgang_und_sendet_einmal() => UiSession.Run(async () =>
    {
        using var state = State();
        var window = Show(state);
        try
        {
            Assert.True(await state.Server.ConnectAsync());
            window.ShowPage("einstellungen");
            Dispatcher.UIThread.RunJobs();
            var card = window.PageFor("einstellungen").GetLogicalDescendants().OfType<ServerCard>().Single();
            card.Confirm = (_, _) => Task.FromResult(true);
            string? Running() => card.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, "running"))?.Text;
            // Verbindung prüfen: Der Server lässt sich Zeit
            var answer = new TaskCompletionSource();
            int asked = 0;
            _server.Before = r => { if (r.Path == "client/compatibility") Interlocked.Increment(ref asked); return answer.Task; };
            Tagged(card, "check").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => asked == 1);
            Assert.Equal(ServerStrings.Server_Connect_Checking, Running());
            Assert.False(Tagged(card, "check").IsEffectivelyEnabled || Tagged(card, "signOut").IsEffectivelyEnabled || Tagged(card, "remove").IsEffectivelyEnabled);
            Tagged(card, "check").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            answer.SetResult();
            await Until(() => Running() is null);
            Assert.Equal(1, asked);

            // Abmelden: Er antwortet gar nicht
            int ended = 0;
            _server.Before = r => { if (r.Method == "DELETE") Interlocked.Increment(ref ended); return new TaskCompletionSource().Task; };
            state.Server.SignOutLimit = TimeSpan.FromMilliseconds(700);
            var first = card.SignOutAsync();
            var second = card.SignOutAsync();
            await Until(() => ended == 1);
            Assert.Equal(ServerStrings.Server_SignOut_Running, Running());
            Assert.Null(new ServerTokenStore(() => _secrets, new Uri(FakeSetzerei.Url)).Read());
            await Task.WhenAll(first, second);
            Assert.Equal((1, ServerState.SignedOut), (ended, state.Server.State));
            Assert.Null(Running());
        }
        finally { window.CloseDiscarding(); }
    });

    [Fact]
    public void Einstellungen_melden_ab_und_entfernen_den_Server_aber_nie_eigene_Arbeit()
    {
        UiSession.Run(async () =>
        {
            var file = _server.AddLabel("Paket.plakette");
            using var state = State();
            var window = Show(state);
            try
            {
                await state.OpenServerFileAsync(file.Id);
                await state.CheckOutServerAsync();
                _server.Offline = true;
                Edit(state, "Meins");
                await state.SaveAsync();
                var work = state.DocumentPath!;
                window.ShowPage("einstellungen");
                Dispatcher.UIThread.RunJobs();
                var card = window.PageFor("einstellungen").GetLogicalDescendants().OfType<ServerCard>().Single();
                await Until(() => card.GetLogicalDescendants().OfType<StackPanel>().Any(p => Equals(p.Tag, "pending")));
                string? question = null;
                card.Confirm = (_, text) => { question = text; return Task.FromResult(true); };
                await card.RemoveAsync();
                Assert.Contains(string.Format(ServerStrings.Server_Pending_Stays, 1), question);
                Assert.Equal(("", ServerState.None), (state.Settings.ServerUrl, state.Server.State));
                Assert.Equal(EditLockReason.ServerOther, state.EditLock);
                Assert.Contains("Meins", File.ReadAllText(work));
                Assert.Single(await state.ServerDocuments.PendingAsync(all: true));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Richtlinie_legt_den_Server_fest_oder_schaltet_ihn_ab()
    {
        UiSession.Run(() =>
        {
            File.WriteAllText(_temp.File("richtlinie.json"), "{ \"server.url\": \"https://etiketten.example\" }");
            using (var state = State(url: "", layers: SettingsLayers.Load([], [new JsonFileSettingsSource(_temp.File("richtlinie.json"))])))
            {
                Assert.True(state.Server.IsConfigured);
                Assert.True(state.IsLocked(nameof(PlaketteSettings.ServerUrl)));
                state.UpdateSettings(s => s with { ServerUrl = "https://anderswo.example" });
                Assert.Equal(FakeSetzerei.Url, state.Server.Address?.AbsoluteUri);
                var card = new ServerCard(state);
                card.Refresh();
                Assert.False(Offers(card, "remove"));
            }
            File.WriteAllText(_temp.File("richtlinie.json"), "{ \"server.disabled\": true }");
            using (var state = State(url: "", layers: SettingsLayers.Load([], [new JsonFileSettingsSource(_temp.File("richtlinie.json"))])))
            {
                state.UpdateSettings(s => s with { ServerUrl = FakeSetzerei.Url });
                Assert.False(state.Server.IsConfigured);
                var card = new ServerCard(state);
                card.Refresh();
                Assert.Empty(card.GetLogicalDescendants().OfType<Button>());
            }
        });
    }

    [Fact]
    public void Einchecken_verlangt_den_Kommentar_nur_wenn_der_Server_es_will()
    {
        UiSession.Run(() =>
        {
            bool closed = false;
            var (view, result) = ServerDialogs.CheckInView("Paket.plakette", required: true, () => closed = true);
            var box = view.GetLogicalDescendants().OfType<TextBox>().Single();
            var ok = Tagged(view, "ok");
            Assert.False(ok.IsEnabled);
            box.Text = "  ";
            Assert.False(ok.IsEnabled);
            box.Text = " Grund ";
            var window = new Window { Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(ok.IsEnabled);
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal((true, "Grund"), (closed, result()));
            window.Close();
            Assert.True(Tagged(ServerDialogs.CheckInView("x", required: false, () => { }).Content, "ok").IsEnabled);
        });
    }
}
