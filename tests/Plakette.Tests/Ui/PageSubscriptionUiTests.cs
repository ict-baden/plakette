// SPDX-License-Identifier: MIT
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using Plakette.Core.Model;
using Plakette.UI;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// Die Seiten Designer, Drucken und Drucker hören nur auf den Zustand, solange sie im Baum hängen: Lösen meldet ab,
/// Anhängen meldet wieder an (genau einmal) und holt Verpasstes nach.
/// </summary>
public sealed class PageSubscriptionUiTests
{
    private static readonly string[] Events = ["DocumentChanged", "SettingsChanged", "UndoRequested", "RedoRequested", "Notice"];

    /// <summary>Wie oft hört <paramref name="listener"/> (die Seite oder ihr Designer-Arbeitsstand) auf ein Ereignis des Zustands?</summary>
    private static int Listening(AppState state, object listener)
    {
        int count = 0;
        foreach (var name in Events)
        {
            var field = typeof(AppState).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (field.GetValue(state) is Delegate handler)
                count += handler.GetInvocationList().Count(d => ReferenceEquals(d.Target, listener));
        }
        return count;
    }

    [Fact]
    public void Seiten_melden_sich_beim_Loesen_ab_und_beim_Anhaengen_genau_einmal_wieder_an()
    {
        UiSession.Run(() =>
        {
            var state = AppState.OpenDemo(strict: true);
            using var owner = state;
            var window = new MainWindow(state);
            window.Show();
            var designer = (DesignerPage)window.PageFor("designer");
            var print = (PrintPage)window.PageFor("drucken");
            var printers = (PrintersPage)window.PageFor("drucker");
            try
            {
                foreach (var (slug, page) in new (string, object)[] { ("designer", designer), ("drucken", print), ("drucker", printers) })
                {
                    window.ShowPage(slug);
                    Dispatcher.UIThread.RunJobs();
                    int attached = Listening(state, page);
                    Assert.True(attached > 0, slug);

                    // Andere Seite: gelöst, keine Abos mehr; zurück: dieselben Abos wie vorher, nicht doppelt
                    window.ShowPage("info");
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(0, Listening(state, page));
                    window.ShowPage(slug);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(attached, Listening(state, page));
                }

                // Etikett gewechselt, während Designer und Drucken gelöst waren: beim Anhängen erkannt
                Assert.Equal(0, Listening(state, designer.Session));
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, Listening(state, designer.Session));
                designer.Session.Nudge(1, 0, fine: false);
                designer.Session.Select([state.Document.Items[1].Id]);
                designer.Session.Nudge(1, 0, fine: false);
                Assert.True(designer.Session.History.CanUndo);
                window.ShowPage("info");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, Listening(state, designer.Session));
                state.NewDocument(new LabelSetup { WidthMm = 60, HeightMm = 30 });
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                Assert.Same(state.Document, designer.Session.Document);
                Assert.False(designer.Session.History.CanUndo); // Rückgängig gilt nicht über Etikettengrenzen
                Assert.Empty(designer.Session.Selection);
            }
            finally
            {
                window.CloseDiscarding();
            }

            // Fenster zu: keine Seite hängt mehr am Zustand
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Listening(state, designer));
            Assert.Equal(0, Listening(state, designer.Session));
            Assert.Equal(0, Listening(state, print));
            Assert.Equal(0, Listening(state, printers));
        });
    }

    [Fact]
    public void Nie_gezeigter_Designer_haelt_den_Zustand_nicht_fest()
    {
        UiSession.Run(() =>
        {
            var state = AppState.OpenDemo(strict: true);
            using var owner = state;
            var window = new MainWindow(state);
            window.Show();
            var designer = (DesignerPage)window.PageFor("designer");
            try
            {
                // Start, dann Drucken – der Designer kommt nie in den Baum und hört deshalb auch nicht zu
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, Listening(state, designer));
                Assert.Equal(0, Listening(state, designer.Session));
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, Listening(state, designer.Session));

                // Inzwischen ein anderes Etikett: beim ersten Zeigen holt der Designer es nach
                state.NewDocument(new LabelSetup { WidthMm = 60, HeightMm = 30 });
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, Listening(state, designer.Session));
                Assert.Same(state.Document, designer.Session.Document);
                Assert.False(designer.Session.History.CanUndo);
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                window.CloseDiscarding();
            }

            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Listening(state, designer));
            Assert.Equal(0, Listening(state, designer.Session));
        });
    }

    [Fact]
    public void Fenster_zu_ohne_den_Designer_je_zu_zeigen_laesst_keine_Abos_zurueck()
    {
        UiSession.Run(() =>
        {
            var state = AppState.OpenDemo(strict: true);
            using var owner = state;
            var window = new MainWindow(state);
            window.Show();
            var designer = (DesignerPage)window.PageFor("designer");
            var printers = (PrintersPage)window.PageFor("drucker");
            try
            {
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                window.CloseDiscarding();
            }

            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Listening(state, designer));
            Assert.Equal(0, Listening(state, designer.Session));
            Assert.Equal(0, Listening(state, printers));
        });
    }

    /// <summary>Alle statischen Ereignisse von Plakette mit den Empfängern aus der Oberfläche, die gerade darauf hören.</summary>
    private static List<(string Event, object Listener)> StaticListeners() =>
        [.. from type in typeof(AppState).Assembly.GetTypes().Concat(typeof(LabelSetup).Assembly.GetTypes())
            where !type.ContainsGenericParameters
            from field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            where typeof(Delegate).IsAssignableFrom(field.FieldType) && type.GetEvent(field.Name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) is not null
            from handler in (field.GetValue(null) as Delegate)?.GetInvocationList() ?? []
            where handler.Target?.GetType().FullName?.StartsWith("Plakette.UI.", StringComparison.Ordinal) == true
            select ($"{type.Name}.{field.Name}", handler.Target!)];

    [Fact]
    public void Geschlossenes_Fenster_hoert_auf_kein_statisches_Ereignis_mehr()
    {
        UiSession.Run(() =>
        {
            var before = StaticListeners().Select(l => l.Listener).ToHashSet(ReferenceEqualityComparer.Instance);
            using var state = AppState.OpenDemo(strict: true);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                foreach (var slug in MainWindow.PageSlugs)
                {
                    window.ShowPage(slug);
                    Dispatcher.UIThread.RunJobs();
                    // Gegenprobe: Der Hinweis auf neue Versionen kommt in den Einstellungen an, solange sie zu sehen sind
                    if (slug == "einstellungen")
                        Assert.Contains(StaticListeners(), l => l.Event == "UpdateNotice.Changed" && !before.Contains(l.Listener));
                }
            }
            finally
            {
                window.CloseDiscarding();
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([], StaticListeners().Where(l => !before.Contains(l.Listener)).Select(l => $"{l.Event}: {l.Listener.GetType().Name}"));
        });
    }

    /// <summary>
    /// Ein festgehaltenes Fenster kostet mit seinen Seiten rund 30 MB; der Testlauf in einem Prozess wuchs so auf über 11 GB.
    /// </summary>
    [Fact]
    public void Geschlossene_Fenster_gibt_der_Speicher_wieder_frei()
    {
        const int Count = 3;
        var windows = new List<WeakReference>();
        for (int i = 0; i < Count; i++) UiSession.Run(() => windows.Add(OpenAndClose()));
        int alive = Count;
        for (int attempt = 0; attempt < 10 && alive > 1; attempt++)
        {
            UiSession.Run(() => Dispatcher.UIThread.RunJobs());
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            alive = windows.Count(w => w.IsAlive);
        }
        // Das zuletzt gezeigte Fenster darf der Renderer ohne Bildschirm noch halten, bis das nächste zeichnet
        Assert.True(alive <= 1, $"{alive} von {Count} geschlossenen Fenstern sind noch im Speicher");

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference OpenAndClose()
        {
            using var state = AppState.OpenDemo(strict: true);
            var window = new MainWindow(state);
            window.Show();
            foreach (var slug in MainWindow.PageSlugs)
            {
                window.ShowPage(slug);
                Dispatcher.UIThread.RunJobs();
            }
            window.CloseDiscarding();
            Dispatcher.UIThread.RunJobs();
            return new WeakReference(window);
        }
    }
}
