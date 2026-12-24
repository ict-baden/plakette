// SPDX-License-Identifier: MIT
using Avalonia.Interactivity;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.Tests.Ui;
using Plakette.UI;
using Plakette.UI.Pages;
using Plakette.UI.Print;
using Setzerei.Client;

namespace Plakette.Tests.Server;

/// <summary>
/// Drucken über eine laufende Setzerei (nur mit den Umgebungsvariablen aus <see cref="LiveSetzereiFactAttribute"/>), mit gestörter
/// Verbindung. Jeder Fall druckt ein eigenes Kennwort <c>drucken-…-Fall</c>; damit lassen sich die Etiketten in den Druckdaten zählen.
/// </summary>
[Collection(LiveSetzerei.Collection)]
public sealed class ServerPrintLiveTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly Wire _wire = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>Die Leitung zum Server mit einer Störung bei Druckaufträgen.</summary>
    private sealed class Wire
    {
        public bool DropBefore { get; set; }
        public bool LoseAnswer { get; set; }
        public int Sent { get; private set; }
        /// <summary>Hält Druckaufträge auf der Leitung fest, bis diese Aufgabe fertig ist.</summary>
        public Task Hold { get; set; } = Task.CompletedTask;

        public HttpMessageHandler Handler(Uri address) => new Cable(this) { InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false } };

        private sealed class Cable(Wire wire) : DelegatingHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                bool print = request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/print/jobs", StringComparison.Ordinal);
                if (print) wire.Sent++;
                if (print) await wire.Hold.WaitAsync(cancellationToken);
                if (print && wire.DropBefore) throw new HttpRequestException("Verbindung vor der Anfrage weg (Test).");
                var answer = await base.SendAsync(request, cancellationToken);
                if (!print || !wire.LoseAnswer) return answer;
                answer.Dispose();
                throw new HttpRequestException("Verbindung vor der Antwort weg (Test).");
            }
        }
    }

    private static byte[] Label()
    {
        var document = new LabelDocument { Setup = { WidthMm = 100, HeightMm = 50 } };
        document.Variables.Add(new PromptVariable { Name = "Kennwort", Required = true });
        document.Variables.Add(new CounterVariable { Name = "Nr", Digits = 3, PromptForStart = true, RememberLastValue = true });
        document.Items.Add(new TextItem { Id = "zeile001", Name = "Zeile", Content = "{Kennwort} {Nr}", X = 2, Y = 2 });
        return LabelFile.SerializeToUtf8(document);
    }

    private async Task<(ServerConnection Connection, ServerPrinting Printing)> WindowAsync(string folder)
    {
        var connection = new ServerConnection(folder, () => _secrets, _wire.Handler);
        connection.Configure(new PlaketteSettings { ServerUrl = LiveSetzerei.Url! });
        await connection.LoadSignInAsync();
        return (connection, new ServerPrinting(connection, folder));
    }

    [LiveSetzereiFact]
    public async Task Jeder_Weg_druckt_genau_einmal()
    {
        using var person = await LiveSetzerei.SignInAsync("gestalter");
        var (connection, printing) = await WindowAsync(_temp.File("a"));
        using var _ = connection;
        Assert.NotNull(await connection.SignInAsync(p => person.ApproveAsync(p.Code)));
        string run = LiveSetzerei.NewFolderName("drucken-");
        var folder = await connection.RunAsync((c, ct) => c.Library.CreateFolderAsync(null, run, ct));
        var file = (await connection.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, "drucken-Probe.plakette", Label(), UploadConflict.Error, null, ct))).File;
        try
        {
            var printer = (await printing.PrintersAsync(100, 50)).First(p => p.Name == "Halle 203");
            var form = await printing.FormAsync(file.Id, "1");
            PrintOrder Order(string mark, int quantity = 1) => new()
            {
                Template = file.Id, Revision = form.Revision, Printer = printer.Id, Quantity = quantity, Computer = "Plakette-Test",
                Values = new Dictionary<string, string> { ["Kennwort"] = run + "-" + mark }, CounterStarts = new Dictionary<string, long> { ["Nr"] = 7 },
            };
            Task<ServerPrintResult> Print(ServerPrinting window, PrintOrder order) => window.PrintAsync(order, "drucken-Probe.plakette", printer.Name);
            async Task Done(ServerPrintJob job)
            {
                job = await printing.FollowAsync(job, TimeSpan.FromSeconds(30));
                Assert.True(job.State is PrintJobState.Sent or PrintJobState.Printed, job.State + " " + job.Error);
            }

            Assert.Equal(2, (await printing.CheckAsync(Order("normal", 2))).Labels);
            var result = await Print(printing, Order("normal", 2));
            Assert.Equal((ServerPrintOutcome.Accepted, false, 2), (result.Outcome, result.Repeated, result.Job.Labels));
            await Done(result.Job);

            // Datensätze bestimmt der Server: eine Menge, drei Etiketten (nur geprüft, nicht gedruckt)
            Assert.Equal(3, (await printing.CheckAsync(new PrintOrder { Template = "Lager/Artikel.plakette", Printer = printer.Id })).Labels);

            // Nur die gezeigte Fassung: Eine andere lehnt der Server ab, und nichts bleibt offen
            Assert.True(connection.Has("expectedRevision"));
            var shown = Assert.Single(await connection.RunAsync((c, ct) => c.Library.RevisionsAsync(file.Id, ct)));
            Assert.Equal(1, (await printing.CheckAsync(Order("fassung") with { ExpectedRevisionId = shown.Id })).Labels);
            var other = await Assert.ThrowsAsync<ServerException>(() => Print(printing, Order("fassung") with { ExpectedRevisionId = "ausgetauscht" }));
            Assert.Equal(SetzereiErrors.RevisionChanged, Assert.IsType<SetzereiException>(other.InnerException).Code);
            Assert.Empty(printing.Jobs());

            // Antwort verloren: angenommen, aber hier weiß es niemand
            _wire.LoseAnswer = true;
            Assert.Equal(ServerPrintOutcome.Open, (await Print(printing, Order("antwort-weg"))).Outcome);
            _wire.LoseAnswer = false;
            await Assert.ThrowsAsync<ServerPrintPendingException>(() => Print(printing, Order("antwort-weg")));
            result = await printing.AskAgainAsync(Assert.Single(printing.Jobs()));
            Assert.True(result.Repeated);
            await Done(result.Job);

            // Anfrage nie angekommen
            _wire.DropBefore = true;
            Assert.Equal(ServerPrintOutcome.Open, (await Print(printing, Order("anfrage-weg"))).Outcome);
            _wire.DropBefore = false;
            result = await printing.AskAgainAsync(Assert.Single(printing.Jobs()));
            Assert.False(result.Repeated);
            await Done(result.Job);

            // Neustart nach einem Absturz, dazu ein zweites Fenster, das zugleich nachfragt
            _wire.LoseAnswer = true;
            await Print(printing, Order("absturz"));
            _wire.LoseAnswer = false;
            var (again, first) = await WindowAsync(_temp.File("a"));
            var (more, second) = await WindowAsync(_temp.File("a"));
            using (again)
            using (more)
            {
                var open = Assert.Single(first.Jobs());
                var asked = new[] { first, second }.Select(w => w.AskAgainAsync(open)).ToArray();
                foreach (var task in asked) await Task.WhenAny(task);
                Assert.Contains(asked, t => t.IsCompletedSuccessfully);
                Assert.All(asked, t => Assert.True(t.IsCompletedSuccessfully ? t.Result.Repeated : t.Exception!.InnerException is ServerException));
                await Done(asked.First(t => t.IsCompletedSuccessfully).Result.Job);
            }

            // Zwei Fenster, derselbe Auftrag im selben Augenblick
            var (x, one) = await WindowAsync(_temp.File("a"));
            using (x)
            {
                // Das zweite dürfte nur dann auch drucken, wenn das erste schon fertig war: Die Leitung wartet, bis eines aufgegeben hat
                var refused = new TaskCompletionSource();
                _wire.Hold = refused.Task;
                var both = new[] { Print(printing, Order("zwei-fenster")), Print(one, Order("zwei-fenster")) };
                await Task.WhenAny(Task.WhenAny(both), Task.Delay(TimeSpan.FromSeconds(10)));
                refused.SetResult();
                foreach (var task in both) await Task.WhenAny(task);
                var done = both.Where(t => t.IsCompletedSuccessfully).ToList();
                var only = Assert.Single(done);
                await Done((await only).Job);
            }
            Assert.Empty(printing.Jobs());
        }
        finally
        {
            await person.CleanUpAsync(folder.Id, [file.Id]);
        }
        await connection.SignOutAsync();
    }

    [LiveSetzereiFact]
    public void Doppelklick_auf_der_Seite_Drucken_druckt_einmal()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var state = AppState.OpenWith(_temp.File("einstellungen.json"));
            state.UpdateSettings(s => s with { ServerUrl = LiveSetzerei.Url!, Printers = [] });
            state.UseServer(() => _secrets, _wire.Handler);
            Assert.NotNull(await state.Server.SignInAsync(p => person.ApproveAsync(p.Code)));
            string run = LiveSetzerei.NewFolderName("drucken-");
            var folder = await state.Server.RunAsync((c, ct) => c.Library.CreateFolderAsync(null, run, ct));
            var file = (await state.Server.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, "drucken-Seite.plakette", Label(), UploadConflict.Error, null, ct))).File;
            var notices = new List<string>();
            state.Notice += (_, text) => notices.Add(text);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                Assert.True(await state.OpenServerFileAsync(file.Id));
                var page = (PrintPage)window.PageFor("drucken");
                page.ConfirmServerPrint = _ => Task.FromResult(true);
                window.ShowPage("drucken");
                for (int i = 0; i < 1000 && !page.PrinterBox.ItemsSource!.OfType<ServerPrinterChoice>().Any(e => e.Printer is not null); i++) await Task.Delay(10);
                page.PrinterBox.SelectedItem = page.PrinterBox.ItemsSource!.OfType<PrinterEntry>().First(e => e.Label == "Halle 203");
                page.Cards.First(c => c.Name == "Kennwort").TextBox!.Text = run + "-seite";
                Dispatcher.UIThread.RunJobs();
                page.RefreshNow();
                Assert.Null(page.ServerPrintBlocked);
                Assert.True(page.PrintButton.IsEnabled);
                for (int i = 0; i < 2; i++) page.PrintButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                await page.Running;
                Assert.Equal(1, _wire.Sent);
                Assert.Contains("drucken-Seite.plakette", notices[^1]);
                Assert.Empty(state.ServerPrinting.Jobs());

                // Der Zähler geht dort weiter, wo der Server steht: die Karte zeigt es, und keine Nummer kommt zweimal
                for (int next = 2; next <= 3; next++)
                {
                    for (int i = 0; i < 1000 && page.Cards.First(c => c.Name == "Nr").Start != next; i++) await Task.Delay(10);
                    Assert.Equal(next, page.Cards.First(c => c.Name == "Nr").Start);
                    if (next == 3) break;
                    await Task.Delay(page.ServerClickPause);
                    page.PrintButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                    await page.Running;
                    Assert.Equal(next, _wire.Sent);
                }
            }
            finally
            {
                window.CloseDiscarding();
                await person.CleanUpAsync(folder.Id, [file.Id]);
            }
            await state.Server.SignOutAsync();
        });
    }
}
