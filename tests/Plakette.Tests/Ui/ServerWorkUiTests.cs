// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Extensibility;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Library;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// Setzerei in der App bei zwei offenen Fenstern, nach einem Absturz und bei einem Server, der nicht antwortet: Kein Stand verschwindet
/// still, und nichts, was wartet, hält die Bedienung auf.
/// </summary>
public sealed class ServerWorkUiTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly List<string> _notices = [];

    public ServerWorkUiTests() => _server.SignIn(_secrets);

    public void Dispose() => _temp.Dispose();

    private AppState State()
    {
        var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        if (state.Settings.ServerUrl != FakeSetzerei.Url) state.UpdateSettings(s => s with { ServerUrl = FakeSetzerei.Url });
        state.UseServer(() => _secrets, _server.Handler);
        state.Notice += (_, text) => _notices.Add(text);
        return state;
    }

    private void InWindow(Func<AppState, MainWindow, Task> test, string page = "designer") => UiSession.Run(async () =>
    {
        using var state = State();
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage(page);
        try { await test(state, window); }
        finally
        {
            _server.Before = null;
            window.CloseDiscarding();
        }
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

    private static async Task Settle()
    {
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static string? Text(AppState state) => ((TextItem)state.Document.Items[0]).Content;

    private static void Edit(AppState state, string text)
    {
        ((TextItem)state.Document.Items[0]).Content = text;
        state.MarkEdited();
    }

    private static Button? Find(Control root, string text) =>
        root.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && (Equals(b.Tag, text) || Equals(b.Content, text)));

    private static void Click(Control root, string text) => Find(root, text)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string Banner(DesignerPage page) => page.ServerBanner.GetLogicalDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, "serverText")).Text ?? "";

    /// <summary>Der Server antwortet auf passende Anfragen nicht, bis <paramref name="release"/> fertig ist.</summary>
    private void Hang(Task release, string? path = null) => _server.Before = request => path is null || request.Path.Contains(path, StringComparison.Ordinal) ? release : Task.CompletedTask;

    // ================= Mehrere Fenster =================

    [Fact]
    public void Checkt_ein_anderes_Fenster_ein_laedt_der_Reiter_neu_und_gilt_vorher_nicht_als_unveraendert() => InWindow(async (a, window) =>
    {
        var file = _server.AddLabel("Paket.plakette", "Erste");
        using var b = State();
        Assert.True(await a.OpenServerFileAsync(file.Id));
        Assert.True(a.IsUnchangedServerRevision);
        Assert.True(await b.OpenServerFileAsync(file.Id));
        Assert.True(await b.CheckOutServerAsync());
        Edit(b, "Zweite");
        Assert.True(await b.CheckInServerAsync(null));
        // Das erste Fenster fragt nach dem Zustand (Änderungen auf dem Server oder „Aktualisieren“)
        await a.RefreshServerDocumentAsync();
        Assert.False(a.IsUnchangedServerRevision && Text(a) == "Erste");
        await Settle();
        Assert.Equal("Zweite", Text(a));
        Assert.True(a.IsUnchangedServerRevision);
        Assert.Contains(string.Format(ServerStrings.Server_Window_Reloaded, "Paket.plakette"), _notices);
    });

    [Fact]
    public void Kommt_das_Fenster_nach_vorn_sieht_es_nach_ohne_den_Server_zu_fragen() => InWindow(async (a, _) =>
    {
        var file = _server.AddLabel("Paket.plakette", "Erste");
        using var b = State();
        await a.OpenServerFileAsync(file.Id);
        await b.OpenServerFileAsync(file.Id);
        await b.CheckOutServerAsync();
        Edit(b, "Zweite");
        Assert.True(await b.SaveAsync());
        _server.ForgetRequests();
        await a.LookAtServerFilesAsync();
        Assert.Equal("Zweite", Text(a));
        Assert.Equal(EditLockReason.None, a.EditLock);
        Assert.Empty(_server.Requests);
    });

    /// <summary>Der laufende Vorgang kann die Begleitdatei gelesen haben, bevor das andere Fenster gespeichert hat: Nachsehen wartet auf ihn.</summary>
    [Fact]
    public void Nachsehen_wartet_auf_einen_laufenden_Vorgang() => InWindow(async (a, _) =>
    {
        var file = _server.AddLabel("Paket.plakette", "Erste");
        using var b = State();
        await a.OpenServerFileAsync(file.Id);
        await b.OpenServerFileAsync(file.Id);
        await b.CheckOutServerAsync();
        var gate = a.CurrentServerDocument!.Gate;
        await gate.WaitAsync();
        Edit(b, "Zweite");
        Assert.True(await b.SaveAsync());
        var look = a.LookAtServerFilesAsync();
        await Task.Delay(100);
        gate.Release();
        await look;
        Assert.Equal("Zweite", Text(a));

        // Ein Vorgang, der hängt, hält das Fenster nicht auf
        await gate.WaitAsync();
        try { await a.LookAtServerFilesAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { gate.Release(); }
    });

    [Fact]
    public void Ungespeichertes_bleibt_und_die_Leiste_bietet_Auswege() => InWindow(async (a, window) =>
    {
        var page = (DesignerPage)window.PageFor("designer");
        var file = _server.AddLabel("Paket.plakette", "Erste");
        using var b = State();
        await a.OpenServerFileAsync(file.Id);
        await a.CheckOutServerAsync();
        await b.OpenServerFileAsync(file.Id);
        Edit(a, "Aus A");
        Edit(b, "Aus B");
        Assert.True(await b.SaveAsync());
        await a.LookAtServerFilesAsync();
        await Settle();
        Assert.Equal(("Aus A", true), (Text(a), a.IsDirty));
        Assert.Contains(string.Format(ServerStrings.Server_Window_Differs, "Paket.plakette"), Banner(page));
        Assert.NotNull(Find(page.ServerBanner, ServerStrings.Server_Conflict_SaveAs));
        // Nein lässt alles stehen
        page.ConfirmServer = (_, _) => Task.FromResult(false);
        Click(page.ServerBanner, ServerStrings.Server_Window_Load);
        await Settle();
        Assert.Equal("Aus A", Text(a));
        page.ConfirmServer = (_, _) => Task.FromResult(true);
        Click(page.ServerBanner, ServerStrings.Server_Window_Load);
        await Until(() => Text(a) == "Aus B");
        Assert.False(a.IsDirty);
        // Ab jetzt lässt sich wieder speichern
        Edit(a, "Weiter");
        Assert.True(await a.SaveAsync());
        Assert.Contains("Weiter", System.Text.Encoding.UTF8.GetString(file.Working!));
    });

    [Fact]
    public void Als_neue_Datei_gespeichert_bleibt_was_ein_anderes_Fenster_waehrend_des_Dialogs_gespeichert_hat() => InWindow(async (a, _) =>
    {
        var file = _server.AddLabel("Paket.plakette", "Erste");
        await a.OpenServerFileAsync(file.Id);
        await a.CheckOutServerAsync();
        Edit(a, "Meins");
        Assert.True(await a.SaveAsync());
        string work = a.DocumentPath!, copy = _temp.File("kopie.plakette");
        var b = State();
        await b.OpenServerFileAsync(file.Id);
        FakeSetzerei.Release(file);
        await a.RefreshServerDocumentAsync();
        Assert.Equal(ServerConflict.LockLost, a.CurrentServerDocument!.Conflict);
        await a.SaveConflictAsNewFileAsync(async () =>
        {
            // Der Dialog ist offen; das andere Fenster speichert und schließt
            Edit(b, "Neuer");
            await b.SaveAsync();
            b.Dispose();
            return a.SaveTo(copy);
        });
        Assert.Equal("Meins", ((TextItem)Core.Format.LabelFile.Load(copy).Items[0]).Content);
        Assert.Equal("Neuer", ((TextItem)Core.Format.LabelFile.Load(work).Items[0]).Content);
        Assert.Contains(await a.ServerDocuments.PendingAsync(), d => d.WorkFile == work);
    });

    [Fact]
    public void Wiederherstellung_ersetzt_nicht_was_ein_anderes_Fenster_seither_gespeichert_hat() => UiSession.Run(async () =>
    {
        var file = _server.AddLabel("Paket.plakette");
        var folder = _temp.File("Wiederherstellung");
        using var other = State();
        using (var state = State())
        {
            state.EnableRecovery(folder, startTimer: false);
            await state.OpenServerFileAsync(file.Id);
            await state.CheckOutServerAsync();
            await other.OpenServerFileAsync(file.Id);
            Edit(state, "Vor dem Absturz");
            Assert.Equal(1, state.SaveRecovery());
            Edit(other, "Aus dem anderen Fenster");
            Assert.True(await other.SaveAsync());
        }
        using var after = State();
        after.EnableRecovery(folder, startTimer: false);
        Assert.Equal(("Vor dem Absturz", true), (Text(after), after.IsDirty));
        Assert.False(await after.SaveAsync());
        Assert.True(after.IsDirty);
        Assert.Contains("Aus dem anderen Fenster", System.Text.Encoding.UTF8.GetString(file.Working!));
    });

    [Fact]
    public void Neu_laden_ohne_Netz_behaelt_das_Ungespeicherte() => UiSession.Run(async () =>
    {
        var file = _server.AddLabel("Paket.plakette", "Erste");
        using var state = State();
        await state.OpenServerFileAsync(file.Id);
        await state.CheckOutServerAsync();
        Edit(state, "Ungespeichert");
        state.AskUnsaved = () => Task.FromResult(UnsavedChoice.Discard);
        _server.Offline = true;
        Assert.False(await state.ReloadAsync());
        Assert.Equal(("Ungespeichert", true), (Text(state), state.IsDirty));
        _server.Offline = false;
        Assert.True(await state.ReloadAsync());
        Assert.Equal(("Erste", false), (Text(state), state.IsDirty));
    });

    // ================= Ein Server, der nicht antwortet =================

    [Fact]
    public void Zuletzt_verwendet_bei_haengendem_Server_oeffnet_die_Kopie_oder_bricht_ab() => InWindow(async (state, window) =>
    {
        var file = _server.AddLabel("Paket.plakette", "Kopie");
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var path = state.DocumentPath!;
        await state.CloseTabAsync(state.ActiveTab);
        window.ShowPage("start");
        var release = new TaskCompletionSource();
        Hang(release.Task);

        // Abbrechen
        var opening = state.OpenRecentAsync(path);
        await Until(() => Find(window, Strings.App_Unsaved_Cancel) is not null);
        Click(window, Strings.App_Unsaved_Cancel);
        Assert.False(await opening);
        Assert.Null(state.DocumentPath);
        await Settle();
        Assert.Null(Find(window, Strings.App_Unsaved_Cancel));

        // Die Kopie
        opening = state.OpenRecentAsync(path);
        await Until(() => Find(window, ServerStrings.Server_Open_Copy) is not null);
        Click(window, ServerStrings.Server_Open_Copy);
        Assert.True(await opening);
        Assert.Equal("Kopie", Text(state));
        Assert.Equal(EditLockReason.NotCheckedOut, state.EditLock);
        Assert.Contains(string.Format(ServerStrings.Server_Open_CopyShown, "Paket.plakette"), _notices);

        // Schon offen: sofort dorthin
        state.NewTab();
        var again = state.OpenRecentAsync(path);
        await Task.WhenAny(again, Task.Delay(5000));
        Assert.True(again.IsCompletedSuccessfully);
        Assert.Equal("Kopie", Text(state));
        // Der Abgleich wird nachgeholt
        _server.AddRevision(file, FakeSetzerei.Label("Neu"));
        release.SetResult();
        await Until(() => state.CurrentServerDocument!.NewerRevision == "1.1");
        Assert.Equal("Kopie", Text(state));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auschecken_laesst_sich_abbrechen_und_nennt_was_der_Server_schon_getan_hat(bool done) => InWindow(async (state, window) =>
    {
        var page = (DesignerPage)window.PageFor("designer");
        var file = _server.AddLabel("Paket.plakette");
        await state.OpenServerFileAsync(file.Id);
        var release = new TaskCompletionSource();
        bool arrived = false;
        _server.Before = async request =>
        {
            if (!request.Path.EndsWith("checkout", StringComparison.OrdinalIgnoreCase)) return;
            if (done) (file.LockedBy, file.LockedSince, file.Version) = ("Greta", DateTimeOffset.UtcNow, file.Version + 1);
            arrived = true;
            await release.Task;
        };
        var work = state.CheckOutServerAsync();
        await Until(() => arrived && Find(page.ServerBanner, Strings.App_Unsaved_Cancel) is not null);
        Click(page.ServerBanner, Strings.App_Unsaved_Cancel);
        await Task.WhenAny(work, Task.Delay(10000));
        Assert.True(work.IsCompletedSuccessfully);
        Assert.False(await work);
        Assert.Equal(done ? EditLockReason.None : EditLockReason.NotCheckedOut, state.EditLock);
        Assert.Contains(string.Format(ServerStrings.Server_Work_Cancelled, "Paket.plakette"), _notices);
        release.SetResult();
    });

    [Fact]
    public void Nach_dem_Abbrechen_wartet_niemand_auf_einen_Server_der_gar_nicht_antwortet() => InWindow(async (state, window) =>
    {
        var file = _server.AddLabel("Paket.plakette");
        await state.OpenServerFileAsync(file.Id);
        await state.CheckOutServerAsync();
        Edit(state, "Meins");
        state.CancelledRefresh = TimeSpan.FromMilliseconds(100);
        var release = new TaskCompletionSource();
        Hang(release.Task);
        var work = state.CheckInServerAsync(null);
        await Until(() => state.CanCancelServerWork);
        // Auf einer anderen Seite steht der Vorgang unter der Seite
        window.ShowPage("start");
        await Until(() => Find(window, Strings.App_Unsaved_Cancel) is not null);
        Click(window, Strings.App_Unsaved_Cancel);
        await Task.WhenAny(work, Task.Delay(10000));
        Assert.False(await work);
        Assert.Contains(string.Format(ServerStrings.Server_Work_CancelledUnknown, "Paket.plakette"), _notices);
        Assert.Equal("Meins", Text(state));
        Assert.True(state.HasUnsaved);
        release.SetResult();
    });

    [Fact]
    public void Der_Tastaturfokus_bleibt_in_der_Leiste() => InWindow(async (state, window) =>
    {
        var page = (DesignerPage)window.PageFor("designer");
        var file = _server.AddLabel("Paket.plakette");
        await state.OpenServerFileAsync(file.Id);
        await Settle();

        string? Focused() => window.FocusManager?.GetFocusedElement() is Control { Tag: string tag } control && page.ServerBanner.IsLogicalAncestorOf(control) ? tag : null;

        Find(page.ServerBanner, LibraryStrings.Library_Ui_Refresh)!.Focus(NavigationMethod.Tab);
        Assert.Equal(LibraryStrings.Library_Ui_Refresh, Focused());
        await state.RefreshServerDocumentAsync();
        await Settle();
        Assert.Equal(LibraryStrings.Library_Ui_Refresh, Focused());

        Find(page.ServerBanner, ServerStrings.Server_CheckOut_Button)!.Focus(NavigationMethod.Tab);
        Assert.True(await state.CheckOutServerAsync());
        await Settle();
        Assert.Equal(ServerStrings.Server_CheckIn_Menu, Focused());
    });

    // ================= Bibliothek =================

    [Fact]
    public void Oeffnen_aus_der_Bibliothek_reisst_nicht_von_einer_anderen_Seite_weg() => InWindow(async (state, window) =>
    {
        _ = new FakeLibrary(_server);
        var file = _server.AddLabel("Paket.plakette", "Vom Server");
        var view = ((LibraryPage)window.PageFor("bibliothek")).Server!;
        await view.ReloadAsync();
        await Until(() => view.Files.Count == 1);
        var release = new TaskCompletionSource();
        Hang(release.Task, "content");
        var opening = view.OpenAsync(view.Files[0]);
        await Until(() => Find(window, Strings.App_Unsaved_Cancel) is not null);
        window.ShowPage("einstellungen");
        release.SetResult();
        await opening;
        await Settle();
        Assert.Equal("einstellungen", window.CurrentSlug);
        Assert.Equal("Vom Server", Text(state));
        Assert.Contains(string.Format(ServerStrings.Server_Open_Aside, "Paket.plakette"), _notices);
        // Das Etikett von vorher ist noch da
        Assert.Equal(2, state.Tabs.Count);

        // Ohne Seitenwechsel geht es wie bisher zum Etikett
        window.ShowPage("bibliothek");
        await state.CloseTabAsync(state.ActiveTab);
        await view.OpenAsync(view.Files[0]);
        Assert.Equal("designer", window.CurrentSlug);
    }, page: "bibliothek");
}
