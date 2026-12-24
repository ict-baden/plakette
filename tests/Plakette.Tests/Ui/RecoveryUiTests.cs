// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using Plakette.UI;

namespace Plakette.Tests.Ui;

/// <summary>Wiederherstellung und das Schließen des Hauptfensters.</summary>
public sealed class RecoveryUiTests
{
    private static (AppState State, MainWindow Window) Open(TempFolder temp, bool startTimer = false)
    {
        var state = AppState.OpenWith(temp.File("einstellungen.json"));
        state.EnableRecovery(temp.File("Wiederherstellung"), startTimer);
        var window = new MainWindow(state) { Width = 1200, Height = 800 };
        window.Show();
        state.Document.Items.Add(new TextItem { Content = "verworfen" });
        state.MarkEdited();
        Assert.Equal(1, state.SaveRecovery());
        return (state, window);
    }

    private static async Task CloseAsync(MainWindow window)
    {
        window.Close();
        for (int i = 0; i < 200 && window.IsVisible; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.False(window.IsVisible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Verworfene_Etiketten_kommen_nicht_zurueck(bool working) => UiSession.Run(async () =>
    {
        using var temp = new TempFolder();
        var (state, window) = Open(temp);
        using (state)
        {
            state.AskUnsaved = () => Task.FromResult(UnsavedChoice.Discard);
            window.ConfirmStopWork = () => Task.FromResult(true);
            IDisposable? work = null;
            if (working) work = state.BeginWork(() => { work!.Dispose(); return Task.CompletedTask; });
            await CloseAsync(window);
        }
        using var next = AppState.OpenWith(temp.File("einstellungen.json"));
        next.EnableRecovery(temp.File("Wiederherstellung"), startTimer: false);
        Assert.Null(next.StartupProblem);
        Assert.False(next.AnyDirty);
    });

    /// <summary>Ein Absturz gleich nach dem Druck: Die Nummer liegt schon neben der Sicherung, nicht erst mit dem nächsten Takt.</summary>
    [Fact]
    public void Gedruckte_Nummern_sind_sofort_gesichert() => UiSession.Run(async () =>
    {
        static string Print(AppState state)
        {
            var job = DataJob.Prepare(state.Document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(DateTimeOffset.Now),
                new DataJobOptions { LabelFilePath = state.DocumentPath, Unsaved = state.ActiveTab.Counters }, reserve: true);
            job.Complete();
            return job.Engine.Resolve(0).Values["Nr"];
        }
        using var temp = new TempFolder();
        AppState Start()
        {
            var state = AppState.OpenWith(temp.File("einstellungen.json"));
            state.EnableRecovery(temp.File("Wiederherstellung"), startTimer: true);
            return state;
        }
        using (var state = Start())
        {
            state.Document.Variables.Add(new CounterVariable { Name = "Nr", Start = 1, RememberLastValue = true });
            state.Document.Items.Add(new TextItem { Content = "{Nr}" });
            state.MarkEdited();
            Assert.Equal(1, state.SaveRecovery());
            Assert.Equal("1", await Task.Run(() => Print(state)));
            Dispatcher.UIThread.RunJobs();
        }
        // Auch gleich nach dem Wiederherstellen
        using (var state = Start())
        {
            Assert.Equal("2", await Task.Run(() => Print(state)));
            Dispatcher.UIThread.RunJobs();
        }
        using (var state = Start()) Assert.Equal("3", Print(state));
    });

    [Fact]
    public void Angehaltenes_Schliessen_laesst_die_Wiederherstellung_an() => UiSession.Run(async () =>
    {
        using var temp = new TempFolder();
        var (state, window) = Open(temp, startTimer: true);
        using (state)
        {
            // Nichts ungespeichert, aber etwas anderes hält das Schließen an (etwa eine Eingabe, die erst jetzt gilt)
            Assert.True(state.SaveTo(temp.File("e.plakette")));
            void Stop(object? sender, WindowClosingEventArgs e) => e.Cancel = true;
            window.Closing += Stop;
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
            Assert.Empty(Directory.GetFiles(temp.File("Wiederherstellung"), "reiter-*", SearchOption.AllDirectories));
            Assert.True(state.RecoveryRunning);
            window.Closing -= Stop;
            await CloseAsync(window);
        }
    });
}
