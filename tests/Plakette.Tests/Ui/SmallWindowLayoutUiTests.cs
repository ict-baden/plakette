// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>Kleines Fenster und lange Beschriftungen: Nichts überlappt und nichts wird abgeschnitten.</summary>
public sealed class SmallWindowLayoutUiTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static Rect Bounds(Visual control, Visual within) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(within)!.Value);

    private static async Task Settle()
    {
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void Navigation_rollt_statt_zu_ueberlappen() => UiSession.Run(async () =>
    {
        using var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        var window = new MainWindow(state) { Width = 640, Height = 480 };
        window.Show();
        try
        {
            await Settle();
            var pages = window.FindControl<ScrollViewer>("NavScroller")!;
            var info = window.FindControl<Control>("NavInfo")!;
            var simple = window.FindControl<Control>("ViewModeSwitch")!;
            Assert.True(Bounds(pages, window).Bottom <= Bounds(simple, window).Top + 0.5);
            Assert.True(Bounds(info, window).Bottom <= window.ClientSize.Height);

            // Auch die letzte Seite ist erreichbar und nach dem Wechsel zu sehen
            window.ShowPage("einstellungen");
            await Settle();
            var settings = Bounds(window.FindControl<Control>("NavSettings")!, pages);
            Assert.InRange(settings.Bottom, 0, pages.Bounds.Height + 0.5);

            // Erst groß, dann klein gezogen: ebenso
            window.Height = 860;
            await Settle();
            window.Height = 480;
            await Settle();
            settings = Bounds(window.FindControl<Control>("NavSettings")!, pages);
            Assert.InRange(settings.Bottom, 0, pages.Bounds.Height + 0.5);
        }
        finally
        {
            window.CloseDiscarding();
        }
    });

    [Fact]
    public void Seite_Drucken_ordnet_schmal_untereinander_an() => UiSession.Run(async () =>
    {
        using var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        var window = new MainWindow(state) { Width = 640, Height = 480 };
        window.Show();
        try
        {
            window.ShowPage("drucken");
            var page = (PrintPage)window.PageFor("drucken");
            await Settle();
            Assert.True(page.IsNarrow);
            var card = new Rect(page.OptionsCard.Bounds.Size);
            Control[] fields = [page.PrinterBox, page.QuantityBox, page.CopiesBox];
            foreach (var field in fields) Assert.True(card.Contains(Bounds(field, page.OptionsCard)), field.Name);
            Assert.True(Bounds(page.PrinterBox, page.OptionsCard).Bottom <= Bounds(page.QuantityBox, page.OptionsCard).Top);
            Assert.False(Bounds(page.QuantityBox, page.OptionsCard).Intersects(Bounds(page.CopiesBox, page.OptionsCard)));
            Assert.True(page.SummaryText.Bounds.Width > 200);
            Assert.True(new Rect(page.SummaryRow.Bounds.Size).Contains(Bounds(page.PrintButton, page.SummaryRow)));

            window.Width = 1280;
            await Settle();
            Assert.False(page.IsNarrow);
            Assert.Equal(Bounds(page.PrinterBox, page).Center.Y, Bounds(page.CopiesBox, page).Center.Y, 1.0);
        }
        finally
        {
            window.CloseDiscarding();
        }
    });

    [Fact]
    public void Rueckfrage_zeigt_auch_drei_lange_Knoepfe_ganz() => UiSession.Run(async () =>
    {
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        try
        {
            Button[] buttons =
            [
                new() { Content = "Noch einmal übertragen", MinWidth = 96 },
                new() { Content = "Auf diesem Computer lassen und später übertragen", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) },
                new() { Content = "Abbrechen", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) },
            ];
            var answer = Dialogs.ShowAsync(owner, "Titel", "Eine längere Frage, die über mehrere Zeilen läuft. " + new string('x', 30) + " Und noch ein Satz.",
                warning: true, [.. buttons.Select((b, i) => (b, i))], buttons[0], cancel: 2);
            await Settle();
            var dialog = Assert.Single(owner.OwnedWindows);
            foreach (var button in buttons)
                Assert.True(new Rect(dialog.ClientSize).Contains(Bounds(button, dialog)), $"{button.Content}: {Bounds(button, dialog)} in {dialog.ClientSize}");
            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, await answer);
        }
        finally
        {
            owner.Close();
        }
    });

    [Theory]
    [InlineData(640, 480)]
    [InlineData(800, 600)]
    public void Arbeitsflaeche_bleibt_bei_Dokumenten_vom_Server_brauchbar(int width, int height) => UiSession.Run(async () =>
    {
        var server = new FakeSetzerei();
        var secrets = new Plakette.Core.Extensibility.MemorySecretStore();
        server.SignIn(secrets);
        var file = server.AddLabel("Versand/Ein recht langer Name für ein Etikett.plakette");
        using var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        state.UpdateSettings(s => s with { ServerUrl = FakeSetzerei.Url });
        state.UseServer(() => secrets, server.Handler);
        var window = new MainWindow(state) { Width = width, Height = height };
        window.Show();
        try
        {
            window.ShowPage("designer");
            var page = (DesignerPage)window.PageFor("designer");
            var canvas = page.FindControl<ScrollViewer>("CanvasScroller")!;

            void Usable(string when)
            {
                Assert.True(canvas.Bounds.Height >= 75, $"{when}: {canvas.Bounds.Height}");
                Assert.True(new Rect(window.ClientSize).Contains(Bounds(canvas, window)), when);
                // Der Hauptknopf der Leiste ist ganz zu sehen, der Satz steht vollständig im Tooltip
                if (!page.ServerBanner.IsVisible) return;
                var button = page.ServerBanner.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible);
                Assert.True(new Rect(page.ServerBanner.Bounds.Size).Contains(Bounds(button, page.ServerBanner)), when);
                var text = page.ServerBanner.GetVisualDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, "serverText"));
                Assert.Equal(text.Text, ToolTip.GetTip(text));
            }

            await Settle();
            Usable("ohne Datei");
            Assert.True(await state.OpenServerFileAsync(file.Id));
            await Settle();
            Usable("nicht ausgecheckt");
            Assert.True(await state.CheckOutServerAsync());
            await Settle();
            Usable("ausgecheckt");
            ((Plakette.Core.Model.TextItem)state.Document.Items[0]).Content = "Hier";
            state.MarkEdited();
            await Settle();
            Usable("geändert");
            FakeSetzerei.Release(file);
            server.AddRevision(file, FakeSetzerei.Label("Dort"));
            Assert.False(await state.SaveAsync());
            Assert.NotEqual(Plakette.Services.Server.ServerConflict.None, state.CurrentServerDocument!.Conflict);
            await Settle();
            Usable("Konflikt");
        }
        finally
        {
            window.CloseDiscarding();
        }
    });
}
