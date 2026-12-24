// SPDX-License-Identifier: MIT
using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Library;
using Plakette.UI.Pages;
using Plakette.UI.Print;
using Plakette.UI.Server;
using Setzerei.Client;

namespace Plakette.Tests.Ui;

/// <summary>
/// Der ganze Weg mit der wirklichen App gegen eine laufende Setzerei: Fenster, Dialoge, Bibliothek, Designer und Druck, dazu ein
/// Server, der mitten im Speichern und Drucken ausfällt. Was nachzählt oder den Server anhält, braucht dessen Steuerung
/// (<see cref="LiveSetzereiControlFactAttribute"/>). Der Testserver hat die Drucker „Halle 203“ (100 × 50 mm eingelegt) und „Labor 203“,
/// einen Ordner <c>Freigabe</c> (Vorlegen, dann Freigeben mit Unterschrift einer zweiten Person) und einen Ordner <c>Intern</c>.
/// </summary>
[Collection(LiveSetzerei.Collection)]
public sealed class ServerEndToEndLiveTests : IDisposable
{
    private const string Printer = "Halle 203";

    private readonly TempFolder _temp = new();
    private readonly string _run = LiveSetzerei.NewFolderName("probe-");

    public void Dispose() => _temp.Dispose();

    /// <summary>Ein laufendes Plakette: Fenster, Einstellungen und Anmeldung in einem eigenen Ordner. Ein zweites mit demselben Ordner ist der nächste Start.</summary>
    private sealed class App : IDisposable
    {
        private readonly List<string> _notices = [];

        public App(string folder, IModuleSecretStore secrets, string? url = null)
        {
            State = AppState.OpenWith(Path.Combine(folder, "einstellungen.json"));
            State.UpdateSettings(s => s with { ServerUrl = url ?? s.ServerUrl, Printers = [] });
            State.UseServer(() => secrets, address => new Cable(this) { InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) } });
            State.Notice += (_, text) => _notices.Add(text);
            Window = new MainWindow(State) { Width = 1400, Height = 1000 };
            Window.Show();
            State.WatchServer(TimeSpan.FromMilliseconds(500));
        }

        public AppState State { get; }

        public MainWindow Window { get; }

        public string Notices => string.Join("\n", _notices);

        /// <summary>Läuft einmal vor einer Anfrage, die passt; danach geht sie weiter.</summary>
        public (Func<HttpRequestMessage, bool> Matches, Func<Task> Work)? Before { get; set; }

        /// <summary>Läuft einmal, wenn der Server geantwortet hat; danach ist die Antwort verloren.</summary>
        public (Func<HttpRequestMessage, bool> Matches, Func<Task> Work)? After { get; set; }

        public DesignerPage Designer => (DesignerPage)Window.PageFor("designer");

        public PrintPage Print => (PrintPage)Window.PageFor("drucken");

        public string Banner => Texts(Designer.ServerBanner);

        public ServerDocument Document => State.CurrentServerDocument ?? throw new InvalidOperationException("Kein Dokument vom Server offen.");

        public void Edit(string text)
        {
            ((TextItem)State.Document.Items[0]).Content = text;
            State.MarkEdited();
        }

        /// <summary>Speichern wie mit Strg+S; übertragen wird im Hintergrund.</summary>
        public bool Save() => State.SaveTo(State.DocumentPath!);

        public string Shown => ((TextItem)State.Document.Items[0]).Content;

        public void Dispose()
        {
            State.StopWatchingServer();
            Window.CloseDiscarding();
            State.Dispose();
        }

        private sealed class Cable(App app) : DelegatingHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (app.Before is { } before && before.Matches(request))
                {
                    app.Before = null;
                    await before.Work();
                }
                var answer = await base.SendAsync(request, cancellationToken);
                if (app.After is not { } after || !after.Matches(request)) return answer;
                app.After = null;
                answer.Dispose();
                await after.Work();
                throw new HttpRequestException("Verbindung vor der Antwort weg (Test).");
            }
        }
    }

    private App Start(string name, IModuleSecretStore secrets, string? url = null)
    {
        Directory.CreateDirectory(_temp.File(name));
        return new App(_temp.File(name), secrets, url);
    }

    /// <summary>Startet Plakette und meldet <paramref name="person"/> im Hintergrund an.</summary>
    private async Task<App> StartSignedInAsync(string name, LiveSetzerei person, IModuleSecretStore? secrets = null)
    {
        var app = Start(name, secrets ?? new MemorySecretStore(), LiveSetzerei.Url);
        Assert.NotNull(await app.State.Server.SignInAsync(p => person.ApproveAsync(p.Code)));
        return app;
    }

    /// <summary>100 × 50 mm mit festem Text, Eingabe „Kennwort“ und einem Zähler.</summary>
    private static byte[] Label(string text)
    {
        var document = new LabelDocument { Setup = { WidthMm = 100, HeightMm = 50 } };
        document.Variables.Add(new PromptVariable { Name = "Kennwort", Required = true });
        document.Variables.Add(new CounterVariable { Name = "Nr", Digits = 3 });
        document.Items.Add(new TextItem { Id = "text0001", Name = "Titel", Content = text, X = 4, Y = 4 });
        document.Items.Add(new TextItem { Id = "text0002", Name = "Zeile", Content = "{Kennwort} {Nr}", X = 4, Y = 20 });
        return LabelFile.SerializeToUtf8(document);
    }

    private static async Task Until(Func<bool> condition, Func<string> what, int seconds = 30)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < end)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "Nicht eingetreten: " + what());
    }

    private static IEnumerable<T> All<T>(Control root) => root.GetLogicalDescendants().OfType<T>();

    private static string Texts(Control root) => string.Join("\n", All<TextBlock>(root).Select(t => t.Text));

    private static Button Button(Control root, string tag) => All<Button>(root).First(b => Equals(b.Tag, tag));

    private static bool Offers(Control root, string tag) => All<Button>(root).Any(b => Equals(b.Tag, tag) && b.IsEffectivelyEnabled);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled, "Knopf ist aus: " + button.Tag);
        button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    }

    private static async Task<Window> DialogAsync(App app)
    {
        await Until(() => app.Window.OwnedWindows.Any(w => w.IsVisible), () => "Dialog");
        return app.Window.OwnedWindows.First(w => w.IsVisible);
    }

    /// <summary>Knopf der Leiste im Designer; wartet, bis es ihn gibt.</summary>
    private static async Task BannerAsync(App app, string tag)
    {
        await Until(() => Offers(app.Designer.ServerBanner, tag), () => $"Knopf „{tag}“ (Leiste: {app.Banner})");
        Click(Button(app.Designer.ServerBanner, tag));
    }

    private static async Task CheckOutAsync(App app)
    {
        await BannerAsync(app, ServerStrings.Server_CheckOut_Button);
        await Until(() => app.State.EditLock == EditLockReason.None, () => "ausgecheckt: " + app.Notices);
    }

    /// <summary>„Einchecken …“ in der Leiste und der Dialog mit dem Kommentar.</summary>
    private static async Task CheckInAsync(App app, string comment)
    {
        await BannerAsync(app, ServerStrings.Server_CheckIn_Menu);
        var dialog = await DialogAsync(app);
        All<TextBox>(dialog).Single(b => Equals(b.Tag, "comment")).Text = comment;
        Click(Button(dialog, "ok"));
        await Until(() => app.Document is { IsCheckedOut: false, IsUnchangedRevision: true } && app.State.EditLock == EditLockReason.NotCheckedOut, () => "eingecheckt: " + app.Notices);
    }

    private static async Task<ServerLibraryView> LibraryAsync(App app)
    {
        app.Window.ShowPage("bibliothek");
        var page = (LibraryPage)app.Window.PageFor("bibliothek");
        await Until(() => page.Server is { Files.Count: > 0 }, () => "Liste der Bibliothek");
        return page.Server!;
    }

    /// <summary>Sucht die Vorlage in der Bibliothek, bis genau sie dasteht, und wählt sie.</summary>
    private static async Task<ServerLibraryView> FindAsync(App app, string search, string id)
    {
        var view = await LibraryAsync(app);
        view.Tools.OfType<TextBox>().Single().Text = search;
        await Until(() => view.Files.Count == 1 && view.Files[0].Id == id, () => $"„{search}“ in der Liste");
        view.Select(id);
        await Until(() => view.View?.File.Id == id, () => "Einzelheiten");
        return view;
    }

    private static async Task OpenAsync(App app, string search, string id)
    {
        var view = await FindAsync(app, search, id);
        Click(Button(view, LibraryStrings.Library_Ui_Open));
        await Until(() => app.State.CurrentServerDocument?.Id == id && app.Window.CurrentSlug == "designer", () => "Vorlage im Designer: " + app.Notices);
    }

    /// <summary>Seite „Drucken“ mit gewähltem Drucker und Kennwort.</summary>
    private static async Task<PrintPage> PrintPageAsync(App app, string mark, int quantity)
    {
        var page = app.Print;
        page.ConfirmServerPrint = text => throw new InvalidOperationException("Unerwartete Rückfrage: " + text);
        page.ServerClickPause = TimeSpan.Zero;
        app.Window.ShowPage("drucken");
        await Until(() => Printers(page).Contains(Printer), () => "Drucker der Setzerei");
        page.PrinterBox.SelectedItem = page.PrinterBox.ItemsSource!.OfType<PrinterEntry>().First(e => e.Label == Printer);
        page.Cards.First(c => c.Name == "Kennwort").TextBox!.Text = mark;
        page.QuantityBox.Value = quantity;
        Dispatcher.UIThread.RunJobs();
        page.RefreshNow();
        return page;
    }

    private static List<string> Printers(PrintPage page) => [.. page.PrinterBox.ItemsSource!.OfType<ServerPrinterChoice>().Where(e => e.Printer is not null).Select(e => e.Printer!.Name)];

    private static async Task PressPrintAsync(PrintPage page)
    {
        Assert.Null(page.ServerPrintBlocked);
        Click(page.PrintButton);
        await page.Running;
        await page.ReadServerJobsAsync();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Zählt beim simulierten Drucker, bis die erwartete Zahl da ist; danach darf nichts mehr dazukommen. Fehlt etwas, stehen die Meldungen dabei.</summary>
    private static async Task AssertLabelsAsync(App app, string mark, int expected)
    {
        int count = 0;
        for (int i = 0; i < 20 && (count = await LiveSetzerei.LabelsAsync(mark)) < expected; i++) await Task.Delay(500);
        await Task.Delay(1500);
        count = await LiveSetzerei.LabelsAsync(mark);
        Assert.True(expected == count, $"„{mark}“: {count} Etiketten gedruckt, erwartet {expected}. Meldungen: {app.Notices}");
    }

    private static bool IsPrint(HttpRequestMessage request) => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/print/jobs", StringComparison.Ordinal);

    private static bool IsWorkingCopy(HttpRequestMessage request) => request.Method == HttpMethod.Put && request.RequestUri!.AbsolutePath.EndsWith("/working-copy", StringComparison.Ordinal);

    private async Task<(FolderItem Folder, FileItem File)> UploadAsync(App app, string text)
    {
        var folder = await app.State.Server.RunAsync((c, ct) => c.Library.CreateFolderAsync(null, _run, ct));
        var file = (await app.State.Server.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, _run + ".plakette", Label(text), UploadConflict.Error, null, ct))).File;
        return (folder, file);
    }

    private static async Task<byte[]> WorkingCopyAsync(App app, string id) => (await app.State.Server.RunAsync((c, ct) => c.Library.DownloadAsync(id, "working", null, ct)))!.Bytes;

    [LiveSetzereiControlFact]
    public void Von_der_Anmeldung_bis_zum_Etikett_aus_dem_Drucker()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var approver = await LiveSetzerei.SignInAsync("zweitgestalter");
            using var app = Start("a", new MemorySecretStore());
            string? id = null;
            try
            {
                // Adresse eintippen, Code im Browser bestätigen
                var signIn = new ServerSignInView(app.State) { OpenLink = _ => null };
                var dialog = new Window { Content = signIn, Width = 520, Height = 400 };
                dialog.Show(app.Window);
                signIn.Begin();
                All<TextBox>(signIn).Single(b => Equals(b.Tag, "address")).Text = LiveSetzerei.Url!.TrimEnd('/');
                Click(Button(signIn, "connect"));
                var code = All<SelectableTextBlock>(signIn).Single(b => Equals(b.Tag, "code"));
                await Until(() => !string.IsNullOrEmpty(code.Text), () => "Code: " + Texts(signIn));
                await person.ApproveAsync(code.Text!);
                await signIn.Running;
                dialog.Close();
                Assert.True(signIn.SignedIn);
                Assert.Equal(LiveSetzerei.Url, app.State.Settings.ServerUrl);

                // Ein Etikett von diesem Computer auf den Server, in den Ordner mit Freigabe
                var local = _temp.File("Entwurf.plakette");
                File.WriteAllBytes(local, Label("Erster Stand"));
                Assert.True(app.State.OpenFile(local));
                var folder = (await app.State.ServerLibrary.FoldersAsync()).Items.Single(f => f.Path == "Freigabe");
                var saved = await app.State.SaveNewOnServerAsync((await app.State.DraftForServerAsync())!, folder, _run);
                id = saved.Id;
                app.State.NewTab();

                // Öffnen über die Bibliothek, auschecken, ändern, speichern, einchecken
                await OpenAsync(app, _run, id);
                Assert.Equal(EditLockReason.NotCheckedOut, app.State.EditLock);
                await CheckOutAsync(app);
                app.Edit("Zweiter Stand");
                Assert.True(app.Save());
                await Until(() => app.Document.Sync == ServerSync.Transferred, () => "übertragen: " + app.Notices);
                Assert.Equal(File.ReadAllBytes(app.Document.WorkFile), await WorkingCopyAsync(app, id));
                await CheckInAsync(app, "Titel geändert");
                var revisions = await app.State.Server.RunAsync((c, ct) => c.Library.RevisionsAsync(id, ct));
                Assert.Equal((2, "Titel geändert"), (revisions.Count, revisions[0].Comment));

                // Noch nicht freigegeben: Der Grund steht vor dem Klick da
                var page = await PrintPageAsync(app, _run + "-1", 2);
                await Until(() => page.ServerPrintBlocked is not null, () => "Grund, warum nicht gedruckt wird");
                Assert.False(string.IsNullOrWhiteSpace(page.ServerPrintBlocked!.Text));

                // Vorlegen aus Plakette, freigeben mit Unterschrift einer zweiten Person im Browser
                var view = await FindAsync(app, _run, id);
                view.AskText = (_, _, _) => Task.FromResult<string?>("Bitte prüfen");
                await Until(() => view.View?.File.Revision == app.Document.Info.Revision && Offers(view, "Vorlegen"), () => "Vorlegen angeboten: " + Texts(view));
                Click(Button(view, "Vorlegen"));
                await view.Running;
                Assert.EndsWith(string.Format(ServerStrings.Server_Library_TransitionDone, view.View!.File.Path, "Vorlegen"), app.Notices);
                await approver.ApprovalAsync(id, "Freigeben");
                await Until(() => view.View?.File.PublishedRevision is not null, () => "Freigabe erscheint von selbst in der Bibliothek");

                // Drucken und beim Drucker nachzählen
                page = await PrintPageAsync(app, _run + "-1", 2);
                await Until(() => page.ServerPrintBlocked is null, () => "druckbar: " + page.ServerPrintBlocked?.Text);
                await PressPrintAsync(page);
                Assert.Empty(app.State.ServerPrinting.Jobs());
                await AssertLabelsAsync(app, _run + "-1", 2);
                await PressPrintAsync(page);
                await AssertLabelsAsync(app, _run + "-1", 4);
            }
            finally
            {
                using var admin = await LiveSetzerei.SignInAsync("admin");
                if (id is not null) await admin.DeleteFilesAsync(id);
                await app.State.Server.SignOutAsync();
            }
        });
    }

    [LiveSetzereiFact]
    public void Freigabe_waehrend_die_Seite_Drucken_offen_ist_und_Verweis_auf_eine_ungeoeffnete_Vorlage()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var approver = await LiveSetzerei.SignInAsync("zweitgestalter");
            using var admin = await LiveSetzerei.SignInAsync("admin");
            using var app = Start("a", new MemorySecretStore());
            var secrets = new MemorySecretStore();
            using var other = new ServerConnection(_temp.File("b"), () => secrets);
            string? id = null;
            try
            {
                other.Configure(new PlaketteSettings { ServerUrl = LiveSetzerei.Url! });
                await other.SignInAsync(p => admin.ApproveAsync(p.Code));
                var folder = (await other.RunAsync((c, ct) => c.Library.FoldersAsync(ct))).Items.Single(f => f.Path == "Freigabe");
                id = (await other.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, _run + ".plakette", Label("Verweis"), UploadConflict.Error, null, ct))).File.Id;

                // Der Verweis trifft auf ein Plakette, das den Server noch nicht kennt: Es fragt, verbindet und öffnet
                var asked = new List<string>();
                app.Window.AskLink = (text, _) => { asked.Add(text); return Task.FromResult(true); };
                app.Window.ConnectForLink = async address =>
                {
                    app.State.UpdateSettings(s => s with { ServerUrl = address! });
                    return (await app.State.Server.SignInAsync(p => person.ApproveAsync(p.Code))).Length > 0;
                };
                app.Window.OpenLink(ServerLink.Parse($"plakette:open?server={WebUtility.UrlEncode(LiveSetzerei.Url!.TrimEnd('/'))}&file={id}"));
                await app.Window.LinkWork;
                Assert.Contains(LiveSetzerei.Url!.TrimEnd('/'), Assert.Single(asked));
                Assert.Equal(id, app.State.CurrentServerDocument?.Id);
                Assert.Equal(("designer", "Verweis"), (app.Window.CurrentSlug, app.Shown));

                var page = await PrintPageAsync(app, _run, 1);
                await Until(() => page.ServerPrintBlocked is not null, () => "gesperrt, weil nicht freigegeben");
                await person.ApprovalAsync(id, "Vorlegen");
                await approver.ApprovalAsync(id, "Freigeben");
                // Ohne Klick und ohne Seitenwechsel
                await Until(() => page.ServerPrintBlocked is null, () => "nach der Freigabe druckbar: " + page.ServerPrintBlocked?.Text);
            }
            finally
            {
                if (id is not null) await admin.DeleteFilesAsync(id);
                await other.SignOutAsync();
                await app.State.Server.SignOutAsync();
            }
        });
    }

    [LiveSetzereiFact]
    public void Zwei_Personen_am_selben_Dokument()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var second = await LiveSetzerei.SignInAsync("zweitgestalter");
            using var admin = await LiveSetzerei.SignInAsync("admin");
            using var a = await StartSignedInAsync("a", person);
            using var b = await StartSignedInAsync("b", second);
            var (folder, file) = await UploadAsync(a, "Eins");
            try
            {
                await OpenAsync(a, _run, file.Id);
                await OpenAsync(b, _run, file.Id);
                await CheckOutAsync(a);
                a.Edit("Zwei");
                Assert.True(a.Save());

                // Die zweite Person sieht die Sperre von selbst und kann nichts ändern
                await Until(() => b.State.EditLock == EditLockReason.CheckedOutByOther, () => "Sperre erscheint");
                await Until(() => b.Banner.Contains("Greta Gestalter", StringComparison.Ordinal), () => "Name in der Leiste: " + b.Banner);
                Assert.False(Offers(b.Designer.ServerBanner, ServerStrings.Server_CheckOut_Button));
                Assert.Equal("Eins", b.Shown);

                // Eingecheckt: gemeldet, aber nicht untergeschoben
                await CheckInAsync(a, "Zwei");
                await BannerAsync(b, ServerStrings.Server_LoadNewer);
                await Until(() => b.Shown == "Zwei", () => "neue Fassung geladen");
                Assert.Contains(_run, b.Notices);

                // Die zweite Person arbeitet, die Verwaltung löst ihre Sperre, die erste legt eine neue Fassung ab
                await CheckOutAsync(b);
                b.Edit("Von Zoe");
                await Until(() => a.State.EditLock == EditLockReason.CheckedOutByOther, () => "Sperre bei der ersten Person");
                await admin.ReleaseAsync(file.Id);
                await CheckOutAsync(a);
                a.Edit("Drei");
                await CheckInAsync(a, "Drei");
                b.Save();
                await Until(() => b.Document.Conflict == ServerConflict.NewRevision, () => "Konflikt: " + b.Notices);
                Assert.Equal("Von Zoe", b.Shown);
                Assert.True(Offers(b.Designer.ServerBanner, ServerStrings.Server_Conflict_Compare));
                Assert.True(b.State.HasUnsaved);
                Assert.Equal(3, (await a.State.Server.RunAsync((c, ct) => c.Library.RevisionsAsync(file.Id, ct))).Count);

                // Eigener Stand als neue Datei, die Vorlage danach wieder wie auf dem Server
                var target = _temp.File("Von Zoe.plakette");
                Assert.True(await b.State.SaveConflictAsNewFileAsync(() => Task.FromResult(b.State.SaveTo(target))));
                Assert.Equal("Von Zoe", ((TextItem)LabelFile.Load(target).Items[0]).Content);
                await OpenAsync(b, _run, file.Id);
                Assert.Equal("Drei", b.Shown);
                Assert.False(b.State.HasUnsaved);
            }
            finally
            {
                await admin.CleanUpAsync(folder.Id, [file.Id]);
                await a.State.Server.SignOutAsync();
                await b.State.Server.SignOutAsync();
            }
        });
    }

    [LiveSetzereiControlFact]
    public void Server_faellt_beim_Speichern_aus_und_Plakette_startet_neu()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            var secrets = new MemorySecretStore();
            var first = await StartSignedInAsync("a", person, secrets);
            var (folder, file) = await UploadAsync(first, "Eins");
            App? next = null;
            try
            {
                await OpenAsync(first, _run, file.Id);
                await CheckOutAsync(first);

                // Der Server geht aus, während der Stand unterwegs ist
                first.Before = (IsWorkingCopy, () => LiveSetzerei.StopAsync());
                first.Edit("Während des Ausfalls");
                Assert.True(first.Save());
                await Until(() => first.Document is { Sync: ServerSync.LocalOnly, Problem: not null }, () => "nur auf diesem Computer: " + first.Banner, 90);
                Assert.True(first.State.HasUnsaved);
                Assert.True(Offers(first.Designer.ServerBanner, ServerStrings.Server_Sync_Retry));
                // Weiterarbeiten geht
                first.Edit("Ohne Server weiter");
                Assert.True(first.Save());
                await Until(() => first.Document.Sync == ServerSync.LocalOnly, () => "wieder nur auf diesem Computer", 90);
                await LiveSetzerei.StartAsync();
                await Until(() => first.Document is { IsLocalOnly: false, Sync: ServerSync.Transferred }, () => "von selbst übertragen: " + first.Notices, 120);
                Assert.Equal(File.ReadAllBytes(first.Document.WorkFile), await WorkingCopyAsync(first, file.Id));
                Assert.False(first.State.HasUnsaved);

                // Noch ein Ausfall; diesmal wird Plakette mit dem liegengebliebenen Stand geschlossen
                first.Before = (IsWorkingCopy, () => LiveSetzerei.StopAsync(0));
                first.Edit("Vor dem Neustart");
                Assert.True(first.Save());
                await Until(() => first.Document is { Sync: ServerSync.LocalOnly, Problem: not null }, () => "nur auf diesem Computer", 90);
                var bytes = File.ReadAllBytes(first.Document.WorkFile);
                first.Dispose();

                // Neuer Start ohne Server: Hinweis, nichts verloren, und danach geht der Stand von selbst hinüber
                next = Start("a", secrets);
                await next.State.StartServerAsync();
                Assert.Contains(string.Format(ServerStrings.Server_Pending_Notice, 1), next.Notices);
                Assert.Single(await next.State.ServerDocuments.PendingAsync());
                await LiveSetzerei.StartAsync();
                for (int i = 0; i < 300 && (await next.State.ServerDocuments.PendingAsync()).Count > 0; i++) await Task.Delay(200);
                Assert.Empty(await next.State.ServerDocuments.PendingAsync());
                Assert.Equal(bytes, await WorkingCopyAsync(next, file.Id));
                await OpenAsync(next, _run, file.Id);
                Assert.Equal(("Vor dem Neustart", EditLockReason.None), (next.Shown, next.State.EditLock));
                await CheckInAsync(next, "Nach dem Neustart");
                Assert.Equal(2, (await next.State.Server.RunAsync((c, ct) => c.Library.RevisionsAsync(file.Id, ct))).Count);
            }
            finally
            {
                await LiveSetzerei.StartAsync();
                await person.CleanUpAsync(folder.Id, [file.Id]);
                if (next is null) first.Dispose();
                else
                {
                    await next.State.Server.SignOutAsync();
                    next.Dispose();
                }
            }
        });
    }

    [LiveSetzereiControlFact]
    public void Server_faellt_beim_Drucken_aus_und_nichts_kommt_doppelt()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var app = await StartSignedInAsync("a", person);
            var (folder, file) = await UploadAsync(app, "Ausfall");
            try
            {
                await OpenAsync(app, _run, file.Id);

                // Der Auftrag kommt nie an
                var page = await PrintPageAsync(app, _run + "-vorher", 2);
                app.Before = (IsPrint, () => LiveSetzerei.StopAsync());
                await PressPrintAsync(page);
                Assert.True(Assert.Single(app.State.ServerPrinting.Jobs()).IsOpen);
                await LiveSetzerei.StartAsync();
                await AskAsync(app, page);
                await AssertLabelsAsync(app, _run + "-vorher", 2);

                // Angenommen, aber die Antwort kommt nicht mehr
                page = await PrintPageAsync(app, _run + "-nachher", 3);
                app.After = (IsPrint, () => LiveSetzerei.StopAsync());
                await PressPrintAsync(page);
                Assert.True(Assert.Single(app.State.ServerPrinting.Jobs()).IsOpen);
                await LiveSetzerei.StartAsync();
                await AskAsync(app, page);
                Assert.Contains(ServerStrings.Server_Print_Repeated, app.Notices);
                await AssertLabelsAsync(app, _run + "-nachher", 3);

                // Absturz im selben Augenblick: höchstens einmal, und das Ergebnis stimmt mit dem Drucker überein
                page = await PrintPageAsync(app, _run + "-absturz", 5);
                var stop = Task.CompletedTask;
                app.Before = (IsPrint, () => { stop = LiveSetzerei.StopAsync(0); return Task.Delay(300); });
                await PressPrintAsync(page);
                await stop;
                await LiveSetzerei.StartAsync();
                if (app.State.ServerPrinting.Jobs().Any(j => j.IsOpen)) await AskAsync(app, page, unclear: true);
                int printed = await LiveSetzerei.LabelsAsync(_run + "-absturz");
                Assert.True(printed is 0 or 5, "Nach dem Absturz gedruckt: " + printed);
                if (app.State.ServerPrinting.Jobs().Count == 0) await AssertLabelsAsync(app, _run + "-absturz", 5);
            }
            finally
            {
                await LiveSetzerei.StartAsync();
                await person.CleanUpAsync(folder.Id, [file.Id]);
                await app.State.Server.SignOutAsync();
            }
        });
    }

    /// <summary>„Erneut nachfragen“ in der Liste der offenen Aufträge, bis das Ergebnis da ist.</summary>
    private static async Task AskAsync(App app, PrintPage page, bool unclear = false)
    {
        await Until(() => page.ServerJobsCard.IsVisible && Offers(page.ServerJobsCard, ServerStrings.Server_Print_Ask), () => "offener Auftrag in der Liste");
        Click(Button(page.ServerJobsCard, ServerStrings.Server_Print_Ask));
        await page.Running;
        for (int i = 0; i < 30 && app.State.ServerPrinting.Jobs() is [{ IsRunning: true } job]; i++) await app.State.ServerPrinting.FollowAsync(job, TimeSpan.FromSeconds(2));
        var left = app.State.ServerPrinting.Jobs();
        Assert.True(left.Count == 0 || (unclear && left is [{ State: PrintJobState.Unclear }]), "Ergebnis fehlt: " + app.Notices);
    }

    [LiveSetzereiControlFact]
    public void Leser_sieht_und_Drucker_druckt_nur_was_sie_duerfen()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var operatorPerson = await LiveSetzerei.SignInAsync("drucker");
            using var reader = await LiveSetzerei.SignInAsync("leser");
            using var designer = await StartSignedInAsync("a", person);
            using var prints = await StartSignedInAsync("b", operatorPerson);
            using var reads = await StartSignedInAsync("c", reader);
            var (folder, file) = await UploadAsync(designer, "Rechte");
            try
            {
                foreach (var app in new[] { prints, reads })
                {
                    var list = await LibraryAsync(app);
                    Assert.DoesNotContain(list.Files, f => f.Path.StartsWith("Intern/", StringComparison.Ordinal) || f.Name is "Nur Entwurf.plakette" or "Wartet auf Freigabe.plakette");
                    await OpenAsync(app, _run, file.Id);
                    Assert.Equal(("Rechte", EditLockReason.NotCheckedOut), (app.Shown, app.State.EditLock));
                    // Der Grund steht da, statt eines Knopfs, der scheitert
                    Assert.False(Offers(app.Designer.ServerBanner, ServerStrings.Server_CheckOut_Button));
                    Assert.False(string.IsNullOrWhiteSpace(app.Document.Info.CheckOutProblem));
                    Assert.Contains(app.Document.Info.CheckOutProblem!, app.Banner);
                }

                reads.Window.ShowPage("drucken");
                // Ohne Druckrecht kein Drucker, sondern der Grund
                await Until(() => reads.Print.PrinterBox.ItemsSource!.OfType<ServerPrinterChoice>().Any(e => e.Printer is null && e.Text != ServerStrings.Server_Print_Loading), () => "Grund für den Leser");
                reads.Print.PrinterBox.SelectedItem = reads.Print.PrinterBox.ItemsSource!.OfType<ServerPrinterChoice>().Single();
                Dispatcher.UIThread.RunJobs();
                reads.Print.RefreshNow();
                Assert.Contains("Recht", reads.Print.ServerPrintBlocked?.Text);
                Assert.False(reads.Print.PrintButton.IsEnabled);
                Assert.Empty(Printers(reads.Print));

                var page = await PrintPageAsync(prints, _run, 3);
                Assert.Contains("Halle 300", Printers(page));
                Assert.DoesNotContain("Labor 203", Printers(page));
                await PressPrintAsync(page);
                await AssertLabelsAsync(prints, _run, 3);
            }
            finally
            {
                await person.CleanUpAsync(folder.Id, [file.Id]);
                foreach (var app in new[] { designer, prints, reads }) await app.State.Server.SignOutAsync();
            }
        });
    }
}
