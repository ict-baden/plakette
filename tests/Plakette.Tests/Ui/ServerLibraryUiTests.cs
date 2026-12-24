// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Library;
using Plakette.UI.Server;

namespace Plakette.Tests.Ui;

/// <summary>Seite <i>Bibliothek</i> mit einer Setzerei: Quelle, Liste, Vorgänge mit Gründen, Fassungen, Ordnen, Störungen, einfache Ansicht, Tastatur.</summary>
public sealed class ServerLibraryUiTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly FakeLibrary _library;
    private readonly MemorySecretStore _secrets = new();

    public ServerLibraryUiTests() => _library = new FakeLibrary(_server);

    public void Dispose() => _temp.Dispose();

    private AppState State(bool signedIn = true, string url = FakeSetzerei.Url)
    {
        if (signedIn) _server.SignIn(_secrets);
        var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        if (url.Length > 0) state.UpdateSettings(s => s with { ServerUrl = url });
        state.UseServer(() => _secrets, _server.Handler);
        return state;
    }

    /// <summary>Öffnet die Seite, führt <paramref name="test"/> aus und schließt das Fenster.</summary>
    private void OnPage(Func<AppState, MainWindow, LibraryPage, Task> test, bool signedIn = true, string url = FakeSetzerei.Url, ViewMode mode = ViewMode.Full) => UiSession.Run(async () =>
    {
        using var state = State(signedIn, url);
        state.UpdateSettings(s => s with { ViewMode = mode });
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("bibliothek");
        try { await test(state, window, (LibraryPage)window.PageFor("bibliothek")); }
        finally { window.CloseDiscarding(); }
    });

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition());
    }

    private static async Task<ServerLibraryView> Loaded(LibraryPage page, int count)
    {
        await Until(() => page.Server?.Files.Count == count);
        return page.Server!;
    }

    private static async Task Select(ServerLibraryView view, FakeFile file)
    {
        view.Select(file.Id);
        await Until(() => view.View?.File.Id == file.Id);
    }

    private static Button Tagged(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Tag, tag));

    private static bool Offers(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().Any(b => Equals(b.Tag, tag) && b.IsEffectivelyVisible);

    private static string Text(Control root, string tag) => root.GetLogicalDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, tag)).Text ?? "";

    [Fact]
    public void Ohne_Server_nur_das_Angebot_und_keine_Anfrage() => OnPage(async (state, _, page) =>
    {
        await Task.Delay(50);
        Assert.Null(page.Server);
        Assert.True(Offers(page, ServerStrings.Server_Connect_Offer));
        // Daneben steht, dass niemand einen Server braucht
        Assert.Equal(ServerStrings.Server_Options_Desc, Text(page, "serverOptional"));
        Assert.True(Offers(page, LibraryStrings.Library_Ui_CreateLibrary));
        Assert.False(Offers(page, ServerStrings.Server_Upload_Menu));
        Assert.Empty(_server.Requests);
        // Nach dem Verbinden ist die Setzerei gewählt
        page.Connect = () =>
        {
            _server.SignIn(_secrets);
            state.UpdateSettings(s => s with { ServerUrl = FakeSetzerei.Url });
            return Task.FromResult(true);
        };
        _server.AddLabel("Paket.plakette");
        await page.ConnectServerAsync();
        await Loaded(page, 1);
        Assert.False(Offers(page, ServerStrings.Server_Connect_Offer));
        Assert.False(Offers(page, LibraryStrings.Library_Ui_CreateLibrary));
    }, signedIn: false, url: "");

    [Fact]
    public void Abgeschaltet_wird_nichts_angeboten() => OnPage((state, _, page) =>
    {
        state.UpdateSettings(s => s with { ServerDisabled = true });
        page.Reload();
        Assert.False(Offers(page, ServerStrings.Server_Connect_Offer));
        return Task.CompletedTask;
    }, signedIn: false, url: "");

    [Fact]
    public void Ordner_Suche_und_eigene_Bibliothek_nebeneinander() => OnPage(async (state, _, page) =>
    {
        _server.AddLabel("Lager/Regal.plakette");
        _server.AddLabel("Versand/Paket.plakette");
        _server.AddLabel("Versand/Ausland/Zoll.plakette");
        await page.Server!.ReloadAsync();
        var view = await Loaded(page, 3);
        view.Folders.Select("d-Versand");
        await Loaded(page, 2);
        var search = view.Tools.OfType<TextBox>().Single();
        search.Text = "zoll";
        await Loaded(page, 1);
        search.Text = "gibt es nicht";
        await Loaded(page, 0);
        Assert.Contains("gibt es nicht", Text(view, "noItems"));

        // Eine Bibliothek in einem Ordner daneben: beide in der Auswahl, die lokale arbeitet wie immer
        page.AddLibraryFolder(_temp.File("lokal"), create: true);
        Assert.Null(page.Server);
        Assert.NotNull(page.Library);
        Assert.True(Offers(page, LibraryStrings.Library_Ui_SaveCurrent));
        page.SelectServer();
        Assert.NotNull(page.Server);
        Assert.Null(page.Library);
        Assert.False(Offers(page, LibraryStrings.Library_Ui_SaveCurrent));
        Assert.True(Offers(page, ServerStrings.Server_Upload_Menu));
    });

    [Fact]
    public void Zwischen_zwei_eigenen_Bibliotheken_wechseln() => OnPage((_, _, page) =>
    {
        page.AddLibraryFolder(_temp.File("eins"), create: true);
        page.AddLibraryFolder(_temp.File("zwei"), create: true);
        var choice = page.GetLogicalDescendants().OfType<ComboBox>().Single(c => Equals(c.Tag, "libraries"));
        choice.SelectedIndex = 0;
        Assert.Equal(_temp.File("eins"), page.Library?.Root);
        choice.SelectedIndex = 1;
        Assert.Equal(_temp.File("zwei"), page.Library?.Root);
        return Task.CompletedTask;
    }, signedIn: false, url: "");

    [Fact]
    public void Wer_nirgends_ablegen_darf_bekommt_es_gesagt()
    {
        _server.AddLabel("Lager/Regal.plakette");
        _library.ReadOnly.UnionWith(["", "Lager"]);
        OnPage(async (_, _, page) =>
        {
            await Loaded(page, 1);
            var save = Tagged(page, ServerStrings.Server_Upload_Menu);
            Assert.False(save.IsEnabled);
            Assert.Equal(ServerStrings.Server_Library_NoWrite, ToolTip.GetTip(save));
            var folder = page.Server!.Tools.OfType<Button>().Single(b => Equals(b.Tag, LibraryStrings.Library_Ui_NewFolder));
            Assert.False(folder.IsEnabled);
            Assert.Equal(ServerStrings.Server_Library_FolderReadOnly, ToolTip.GetTip(folder));
        });
    }

    [Fact]
    public void Im_Designer_nur_mit_Server_und_Recht_zu_speichern() => UiSession.Run(() =>
    {
        using var state = State(url: "");
        var page = new UI.Pages.DesignerPage(state);
        bool Offered() => page.ExportPaletteCommands().Any(c => c.Name == ServerStrings.Server_Upload_Menu);
        Assert.False(Offered());
        state.UpdateSettings(s => s with { ServerUrl = FakeSetzerei.Url });
        Assert.True(Offered());
        state.UpdateSettings(s => s with { OperatorMode = OperatorMode.NoSave });
        Assert.False(Offered());
    });

    [Fact]
    public void Verweigertes_ist_aus_und_nennt_den_Grund()
    {
        var file = _server.AddLabel("Lager/Regal.plakette");
        file.CheckOutDenied = "library.keinRecht";
        _library.Denied["rename"] = _library.Denied["move"] = _library.Denied["delete"] = "library.nurLesen";
        _library.Steps[file.Id] = "pruefung";
        OnPage(async (_, _, page) =>
        {
            var view = await Loaded(page, 1);
            await Select(view, file);
            foreach (var (tag, reason) in new[]
            {
                (ServerStrings.Server_CheckOut_Button, "library.keinRecht"), (ServerStrings.Server_Library_Rename, "library.nurLesen"),
                (ServerStrings.Server_Library_Move, "library.nurLesen"), (LibraryStrings.Library_Ui_Delete, "library.nurLesen"), ("Zurückweisen", "approval.vierAugen"),
            })
            {
                var button = Tagged(view, tag);
                Assert.False(button.IsEnabled, tag);
                Assert.Equal("Text zu " + reason, ToolTip.GetTip(button));
                Assert.True(ToolTip.GetShowOnDisabled(button));
                Assert.Equal("Text zu " + reason, AutomationProperties.GetHelpText(button));
            }
            Assert.True(Tagged(view, LibraryStrings.Library_Ui_Open).IsEnabled);
            // Jeder Grund steht einmal da
            var reasons = view.GetLogicalDescendants().OfType<TextBlock>().Where(t => Equals(t.Tag, "reason")).Select(t => t.Text).ToList();
            Assert.Equal(["Text zu library.keinRecht", "Text zu approval.vierAugen", "Text zu library.nurLesen"], reasons);
            // Mit Unterschrift geht es im Browser weiter
            Uri? opened = null;
            view.OpenLink = uri => { opened = uri; return null; };
            Tagged(view, string.Format(ServerStrings.Server_Library_TransitionBrowser, "Freigeben")).RaiseEvent(new(Button.ClickEvent));
            await Until(() => opened is not null);
            Assert.StartsWith(FakeSetzerei.Url, opened!.AbsoluteUri);
            Assert.Equal("pruefung", _library.Steps[file.Id]);
        });
    }

    [Fact]
    public void Auschecken_einchecken_und_verwerfen()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        OnPage(async (state, window, page) =>
        {
            var view = await Loaded(page, 1);
            await Select(view, file);
            Tagged(view, ServerStrings.Server_CheckOut_Button).RaiseEvent(new(Button.ClickEvent));
            await Until(() => file.LockedBy == "Greta" && state.CurrentServerDocument is { IsCheckedOut: true } && state.EditLock == EditLockReason.None);
            ((TextItem)state.Document.Items[0]).Content = "Geändert";
            state.MarkEdited();

            window.ShowPage("bibliothek");
            await Until(() => page.Server?.View?.File.CheckedOut is { Mine: true });
            view.AskText = (_, _, _) => Task.FromResult<string?>("fertig");
            await view.CheckInAsync(view.View!.File);
            Assert.Equal((null, 2, "fertig"), (file.LockedBy, file.Revisions.Count, file.Latest.Comment));
            Assert.Contains("Geändert", System.Text.Encoding.UTF8.GetString(file.Latest.Content));
            await Until(() => view.View?.File.CheckedOut is null && view.View?.Revisions.Count == 2);

            // Noch einmal, diesmal ohne offenen Reiter verwerfen; Nein lässt alles stehen
            Assert.True(await state.CloseTabAsync(state.ActiveTab));
            (file.LockedBy, file.LockedSince) = ("Greta", DateTimeOffset.Now);
            file.Version++;
            await view.ReloadAsync();
            await Until(() => view.View?.File.CheckedOut is not null);
            view.Confirm = (_, _) => Task.FromResult(false);
            await view.DiscardAsync(view.View!.File);
            Assert.Equal("Greta", file.LockedBy);
            view.Confirm = (_, _) => Task.FromResult(true);
            await view.DiscardAsync(view.View!.File);
            Assert.Null(file.LockedBy);
            Assert.Equal(2, file.Revisions.Count);
        });
    }

    [Fact]
    public void Fassungen_ansehen_vergleichen_zurueckholen()
    {
        var file = _server.AddLabel("Versand/Paket.plakette", "Eins");
        _server.AddRevision(file, FakeSetzerei.Label("Zwei"));
        OnPage(async (state, _, page) =>
        {
            var view = await Loaded(page, 1);
            await Select(view, file);
            Assert.False(Tagged(view, ServerStrings.Server_Library_RevisionView).IsEnabled);
            Assert.False(Tagged(view, ServerStrings.Server_Library_RevisionRestore).IsEnabled);
            view.SelectRevisions("1.0");
            Assert.True(Tagged(view, ServerStrings.Server_Library_RevisionView).IsEnabled);
            Assert.True(Tagged(view, ServerStrings.Server_Library_RevisionRestore).IsEnabled);

            LabelComparison? shown = null;
            view.ShowComparison = (_, comparison) => { shown = comparison; return Task.CompletedTask; };
            await view.CompareAsync(view.View!.File);
            Assert.NotNull(shown);
            Assert.False(shown.Same);

            int tabs = state.Tabs.Count;
            await view.ViewRevisionAsync(view.View!.File);
            Assert.Equal(tabs + 1, state.Tabs.Count);
            Assert.Null(state.DocumentPath);
            Assert.False(state.IsDirty);
            Assert.Equal("Eins", ((TextItem)state.Document.Items[0]).Content);

            string? suggested = null;
            view.AskText = (_, _, initial) => Task.FromResult<string?>(suggested = initial);
            view.SelectRevisions("1.0");
            await view.RestoreAsync(view.View!.File);
            Assert.Equal(3, file.Revisions.Count);
            Assert.Equal((suggested, file.Revisions[0].Sha256), (file.Latest.Comment, file.Latest.Sha256));
        });
    }

    [Fact]
    public void Umbenennen_verschieben_loeschen_und_Ordner()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        _server.AddLabel("Lager/Regal.plakette");
        OnPage(async (state, _, page) =>
        {
            var view = await Loaded(page, 2);
            Assert.True(await state.OpenServerFileAsync(file.Id));
            await Select(view, file);
            view.AskText = (_, _, _) => Task.FromResult<string?>("Päckchen");
            await view.RenameAsync(view.View!.File);
            Assert.Equal("Versand/Päckchen.plakette", file.Path);
            // Der offene Reiter kennt den neuen Namen
            Assert.Equal("Versand/Päckchen.plakette", state.CurrentServerDocument!.ServerPath);

            await Until(() => view.View?.File.Name == "Päckchen.plakette");
            view.AskFolder = (tree, _) => Task.FromResult<ServerFolderChoice?>(new(tree.Items.Single(f => f.Name == "Lager")));
            await view.MoveAsync(view.View!.File);
            Assert.Equal("Lager/Päckchen.plakette", file.Path);

            await Until(() => view.View?.File.Path == "Lager/Päckchen.plakette");
            view.Confirm = (_, _) => Task.FromResult(false);
            await view.DeleteAsync(view.View!.File);
            Assert.Empty(_library.Trash);
            view.Confirm = (_, _) => Task.FromResult(true);
            await view.DeleteAsync(view.View!.File);
            Assert.Equal([file], _library.Trash);
            await Loaded(page, 1);
            Assert.Null(view.View);

            view.AskText = (_, _, _) => Task.FromResult<string?>("Neu");
            view.Folders.Select("d-Lager");
            await view.NewFolderAsync();
            Assert.Equal("Lager/Neu", view.Folders.Folder?.Path);
        });
    }

    [Fact]
    public void Uebergang_ohne_Unterschrift_mit_Kommentar()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        _library.Steps[file.Id] = "entwurf";
        OnPage(async (_, _, page) =>
        {
            var view = await Loaded(page, 1);
            await Select(view, file);
            string? label = null;
            view.AskText = (_, l, _) => { label = l; return Task.FromResult<string?>("Bitte prüfen"); };
            var draft = view.View!.ActiveApproval!;
            await view.TransitAsync(view.View.File, draft, draft.Transitions[0]);
            Assert.Equal(ServerStrings.Server_Library_CommentRequired, label);
            Assert.Equal(("pruefung", "Bitte prüfen"), (_library.Steps[file.Id], _library.Comments.Single()));
        });
    }

    [Fact]
    public void Aenderungen_anderer_erscheinen_ohne_Auswahl_Rollstand_und_Fokus_zu_verlieren()
    {
        var files = Enumerable.Range(10, 40).Select(i => _server.AddLabel($"Etikett {i}.plakette")).ToList();
        OnPage(async (state, window, page) =>
        {
            var view = await Loaded(page, 40);
            Assert.Contains(state.Server.DisplayName, window.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "PageSubtitle").Text);
            await Select(view, files[2]);
            var list = view.GetLogicalDescendants().OfType<ListBox>().First(l => Equals(l.Tag, "serverItems"));
            Dispatcher.UIThread.RunJobs();
            list.Scroll!.Offset = new Vector(0, 900);
            Dispatcher.UIThread.RunJobs();
            var button = Tagged(view, ServerStrings.Server_Library_Rename);
            button.Focus();
            Assert.True(button.IsFocused);

            _server.AddLabel("Etikett 05.plakette");
            await state.ApplyServerChangesAsync([new() { Id = "neu", Kind = "file", Name = "Etikett 05.plakette", Change = "created", Available = true }]);
            await Until(() => view.Files.Count == 41);
            await view.Running;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(files[2].Id, view.Selected?.Id);
            Assert.Equal(900, list.Scroll!.Offset.Y);
            var again = Tagged(view, ServerStrings.Server_Library_Rename);
            Assert.NotSame(button, again);
            await Until(() => again.IsFocused);

            // Nicht zu sehen: keine Anfrage, der nächste Besuch holt den Stand
            window.ShowPage("designer");
            int before = _server.Requests.Count;
            await state.ApplyServerChangesAsync([]);
            await Task.Delay(50);
            Assert.Equal(before, _server.Requests.Count);
        });
    }

    [Fact]
    public void Offline_bleibt_die_Liste_und_kommt_wieder()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        OnPage(async (_, _, page) =>
        {
            var view = await Loaded(page, 1);
            await Select(view, file);
            var banner = view.GetLogicalDescendants().OfType<Border>().Single(b => Equals(b.Tag, "banner"));
            Assert.False(banner.IsVisible);
            _server.Offline = true;
            await view.ReloadAsync();
            Assert.True(banner.IsVisible);
            Assert.Single(view.Files);
            Assert.False(Tagged(view, ServerStrings.Server_CheckOut_Button).IsEnabled);
            Assert.False(Tagged(view, LibraryStrings.Library_Ui_Delete).IsEnabled);
            Assert.True(Tagged(view, LibraryStrings.Library_Ui_Open).IsEnabled);
            Assert.False(Tagged(page, ServerStrings.Server_Upload_Menu).IsEnabled);

            _server.Offline = false;
            Tagged(view, "retry").RaiseEvent(new(Button.ClickEvent));
            await Until(() => !banner.IsVisible);
            await Until(() => Tagged(view, ServerStrings.Server_CheckOut_Button).IsEnabled);
        });
    }

    [Fact]
    public void Von_Anfang_an_offline_nur_die_Meldung()
    {
        _server.AddLabel("Versand/Paket.plakette");
        _server.Offline = true;
        OnPage(async (_, _, page) =>
        {
            var view = page.Server!;
            await Until(() => Offers(view, "messageButton"));
            Assert.NotEmpty(Text(view, "messageText"));
            _server.Offline = false;
            Tagged(view, "messageButton").RaiseEvent(new(Button.ClickEvent));
            await Loaded(page, 1);
            Assert.False(Offers(view, "messageButton"));
        });
    }

    [Fact]
    public void Abgemeldet_bietet_Anmelden_und_zeigt_nichts_vom_alten_Stand()
    {
        _server.AddLabel("Versand/Paket.plakette");
        OnPage(async (state, _, page) =>
        {
            var view = await Loaded(page, 1);
            await state.Server.SignOutAsync();
            await Until(() => Offers(view, "messageButton"));
            Assert.Empty(view.Files);
            Assert.Equal(ServerStrings.Server_SignIn_Button, Tagged(view, "messageButton").Content);
            Assert.DoesNotContain(view.Tools, t => t.IsVisible);
        });
    }

    [Fact]
    public void Einfache_Ansicht_schlichte_Liste_nur_mit_Server()
    {
        Assert.False(SimpleView.ShowsPage("bibliothek", simple: true));
        Assert.True(SimpleView.ShowsPage("bibliothek", simple: true, server: true));
        Assert.False(SimpleView.ShowsPage("verlauf", simple: true, server: true));
        var file = _server.AddLabel("Versand/Paket.plakette");
        OnPage(async (state, window, page) =>
        {
            Assert.Equal("bibliothek", window.CurrentSlug);
            var view = await Loaded(page, 1);
            Assert.False(view.Folders.IsEffectivelyVisible);
            Assert.False(Offers(page, ServerStrings.Server_Upload_Menu));
            view.Select(file.Id);
            Assert.False(Offers(view, ServerStrings.Server_CheckOut_Button));
            var open = view.Tools.OfType<Button>().Single(b => Equals(b.Tag, LibraryStrings.Library_Ui_Open));
            Assert.True(open is { IsVisible: true, IsEnabled: true });
            open.RaiseEvent(new(Button.ClickEvent));
            await Until(() => state.CurrentServerDocument?.Id == file.Id);
            // Ohne Server verschwindet die Seite wieder
            window.ShowPage("bibliothek");
            state.UpdateSettings(s => s with { ServerUrl = "" });
            await Until(() => window.CurrentSlug == "start");
        }, mode: ViewMode.Simple);
    }

    [Fact]
    public void Tastatur_Suche_Liste_umbenennen_loeschen_oeffnen()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        OnPage(async (state, window, page) =>
        {
            var view = await Loaded(page, 1);
            Assert.True(page.FocusSearch());
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            await Until(() => view.View?.File.Id == file.Id && window.FocusManager?.GetFocusedElement() is ListBoxItem);
            var asked = new List<string>();
            view.AskText = (title, _, _) => { asked.Add(title); return Task.FromResult<string?>(null); };
            view.Confirm = (title, _) => { asked.Add(title); return Task.FromResult(false); };
            window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Assert.Equal([ServerStrings.Server_Library_Rename.TrimEnd('…'), LibraryStrings.Library_Ui_Delete], asked);
            int before = _server.Requests.Count(r => r.StartsWith("GET library/folders", StringComparison.Ordinal));
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            await Until(() => _server.Requests.Count(r => r.StartsWith("GET library/folders", StringComparison.Ordinal)) > before);
            await view.Running;
            await Until(() => window.FocusManager?.GetFocusedElement() is ListBoxItem);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => state.CurrentServerDocument?.Id == file.Id && window.CurrentSlug == "designer");
        });
    }

    [Fact]
    public void Kleines_Fenster_Ordner_im_Klappfeld_und_nichts_ragt_hinaus()
    {
        var file = _server.AddLabel("Versand/Ein ziemlich langer Name für ein Etikett.plakette");
        OnPage(async (_, window, page) =>
        {
            var view = await Loaded(page, 1);
            await Select(view, file);
            Assert.False(view.IsNarrow);
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            await Until(() => view.IsNarrow);
            Assert.True(view.Tools.OfType<DropDownButton>().Single().IsVisible);
            foreach (var tool in view.Tools.Where(t => t.IsVisible))
                Assert.True(tool.TranslatePoint(new(tool.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width);
            window.Width = 1400;
            await Until(() => !view.IsNarrow && view.Folders.IsEffectivelyVisible);
        });
    }

    [Fact]
    public void Neu_auf_den_Server_im_selben_Reiter_und_beim_vergebenen_Namen_bleibt_der_Dialog() => UiSession.Run(async () =>
    {
        var taken = _server.AddLabel("Versand/Paket.plakette", "Alt");
        using var state = State();
        var local = _temp.File("Paket.plakette");
        File.WriteAllBytes(local, FakeSetzerei.Label("Neu"));
        Assert.True(state.OpenFile(local));
        var view = new ServerSaveView(state, (await state.DraftForServerAsync())!, "d-Versand");
        var window = new Window { Content = view, Width = 560, Height = 600 };
        window.Show();
        try
        {
            bool done = false;
            view.Done += () => done = true;
            view.Begin();
            await view.Running;
            var name = view.GetLogicalDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "name"));
            Assert.Equal("Paket", name.Text);
            Tagged(view, "save").RaiseEvent(new(Button.ClickEvent));
            await view.Running;
            Assert.False(done);
            Assert.Equal(string.Format(ServerStrings.Server_Upload_Taken, "Versand/Paket.plakette"), Text(view, "hint"));
            Assert.Single(taken.Revisions);

            name.Text = "Paket neu";
            Tagged(view, "save").RaiseEvent(new(Button.ClickEvent));
            await view.Running;
            Assert.True(done);
            Assert.Equal("Versand/Paket neu.plakette", view.Saved?.Path);
            Assert.Single(state.Tabs);
            Assert.Equal(view.Saved!.Id, state.CurrentServerDocument?.Id);
            Assert.Equal(EditLockReason.NotCheckedOut, state.EditLock);
            // Die Datei auf diesem Computer bleibt
            Assert.Equal(FakeSetzerei.Label("Neu"), File.ReadAllBytes(local));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Hinweis_auf_mehr_Vorlagen_bleibt_nach_dem_Oeffnen()
    {
        var content = FakeSetzerei.Label("Text");
        for (int i = 0; i <= ServerLibrary.MaxFiles; i++) _server.Add($"Paket {i:0000}.plakette", content);
        OnPage(async (_, _, page) =>
        {
            var view = await Loaded(page, ServerLibrary.MaxFiles);
            var more = string.Format(ServerStrings.Server_Library_More, ServerLibrary.MaxFiles);
            Assert.Equal(more, Text(view, "serverStatus"));
            await view.OpenAsync(view.Files[0]);
            Assert.Equal(more, Text(view, "serverStatus"));
        });
    }

    [Fact]
    public void Dialog_zeigt_woher_eine_Datei_kommt_und_hakt_fremde_nicht_an() => UiSession.Run(async () =>
    {
        using var elsewhere = new TempFolder();
        var foreign = elsewhere.File("Logo.csv");
        File.WriteAllText(foreign, "Nr\n1\n");
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.PrimaryLabel.Databases.Add(new Core.Data.DatabaseSource { Name = "A", Connection = new Core.Data.DatabaseConnection { FilePath = foreign } });
        document.PrimaryLabel.Databases.Add(new Core.Data.DatabaseSource { Name = "B", Connection = new Core.Data.DatabaseConnection { FilePath = "Artikel.csv" } });
        document.Items.Add(new TracingImageItem { Id = "vorlage1", Path = foreign });
        File.WriteAllText(_temp.File("Artikel.csv"), "Nr\n1\n");
        var local = _temp.File("Fremd.plakette");
        File.WriteAllBytes(local, LabelFile.SerializeToUtf8(document));
        using var state = State();
        Assert.True(state.OpenFile(local));
        var view = new ServerSaveView(state, (await state.DraftForServerAsync())!, null);
        var window = new Window { Content = view, Width = 560, Height = 600 };
        window.Show();
        try
        {
            var boxes = view.GetLogicalDescendants().OfType<CheckBox>().ToDictionary(b => ((TextBlock)b.Content!).Text!, b => b.IsChecked);
            Assert.Equal(new Dictionary<string, bool?> { ["Artikel.csv"] = true, ["Logo.csv\n" + foreign] = false }, boxes);
            Assert.Contains(view.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == string.Format(ServerStrings.Server_Upload_LinkNotImage, foreign));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Fassung_mit_Tabelle_laesst_sich_woanders_speichern() => UiSession.Run(async () =>
    {
        var table = _server.Add("Lager/Artikel.csv", "Nr\n1\n"u8.ToArray());
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.PrimaryLabel.Databases.Add(new Core.Data.DatabaseSource { Name = "A", Connection = new Core.Data.DatabaseConnection { FilePath = "Artikel.csv" } });
        var file = _server.Add("Lager/Regal.plakette", LabelFile.SerializeToUtf8(document));
        file.References.Add(("Artikel.csv", table.Id));
        using var state = State();
        Assert.True(await state.OpenServerRevisionAsync(file.Id, "1.0"));
        var target = _temp.File("neu/Regal.plakette");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Assert.True(state.SaveTo(target));
        var copied = state.Document.PrimaryLabel.Databases[0].Connection!.FilePath!;
        Assert.Equal(Path.Combine(Path.GetDirectoryName(target)!, "Artikel.csv"), Path.GetFullPath(copied, Path.GetDirectoryName(target)!));
        Assert.Equal(table.Latest.Content, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(target)!, "Artikel.csv")));
    });
}
