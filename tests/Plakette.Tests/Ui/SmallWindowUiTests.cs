// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Settings;
using Plakette.UI;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// Kleine Bildschirme: Fensterbreiten in Bildpunkten, wie sie ein Bildschirm mit 1024 Pixeln Breite bei 100 % (1024),
/// 125 % (819) und 150 % (683) Skalierung liefert. Avalonia rechnet die Oberfläche in Bildpunkten – Skalierung heißt
/// für das Layout nur: weniger Bildpunkte. „Drucken“ im Designer bleibt immer sichtbar, was nicht passt, steht unter
/// „…“, und auf den übrigen Seiten wird nichts rechts abgeschnitten.
/// </summary>
public sealed class SmallWindowUiTests
{
    internal static void WithWindow(string language, double width, double height, Action<AppState, MainWindow> test)
    {
        UiSession.Run(() =>
        {
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            try
            {
                using var state = AppState.OpenDemo(strict: false);
                var window = new MainWindow(state) { SizeToContent = SizeToContent.Manual, Width = width, Height = height };
                window.Show();
                try
                {
                    test(state, window);
                }
                finally
                {
                    window.CloseDiscarding();
                }
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }
        });
    }

    private static Rect InWindow(Visual visual, Window window) =>
        visual.TranslatePoint(default, window) is { } at ? new Rect(at, visual.Bounds.Size) : throw new InvalidOperationException($"{visual.GetType().Name} nicht im Fenster");

    /// <summary>Breite, die der Text ohne Begrenzung bräuchte.</summary>
    private static double NaturalWidth(TextBlock text)
    {
        var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
        probe.Measure(Size.Infinity);
        return probe.DesiredSize.Width;
    }

    /// <summary>Was auf <paramref name="page"/> rechts abgeschnitten ist (leer = nichts).</summary>
    internal static List<string> CutOff(Window window, Control page)
    {
        var cut = new List<string>();
        foreach (var control in page.GetVisualDescendants().OfType<Control>())
        {
            if (control is not (Button or TextBlock or TextBox or ComboBox) || !control.IsEffectivelyVisible || control.Bounds.Width <= 0) continue;
            // Teile von Bildlaufleisten und Schiebereglern liegen absichtlich unter dem Rand
            if (control.FindAncestorOfType<Track>() is not null || control.FindAncestorOfType<ScrollBar>() is not null) continue;
            if (control.TranslatePoint(default, window) is not { } at || at.X < -1000) continue;
            // Rechter Rand: das Fenster bzw. das nächste Element, das seinen Inhalt abschneidet
            double right = window.Bounds.Width;
            foreach (var ancestor in control.GetVisualAncestors().OfType<Control>())
                if (ancestor.ClipToBounds && ancestor.TranslatePoint(default, window) is { } a)
                    right = Math.Min(right, a.X + ancestor.Bounds.Width);
            // Ein gestreckter Text ist breiter als seine Zeichen – zählt, wie weit die Zeichen reichen
            double width = control is TextBlock text ? Math.Min(text.Bounds.Width, NaturalWidth(text)) : control.Bounds.Width;
            if (at.X + width > right + 0.5)
                cut.Add($"{control.GetType().Name} {control.Name} „{(control as TextBlock)?.Text}“ ({at.X:0} + {control.Bounds.Width:0} > {right:0})");
        }
        return cut;
    }

    internal static void Show(MainWindow window, string slug)
    {
        window.ShowPage(slug);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    public static TheoryData<string, double, bool> DesignerCases()
    {
        var data = new TheoryData<string, double, bool>();
        foreach (var language in new[] { "de", "en", "es", "fr", "zh-Hans" })
            foreach (var width in new double[] { 683, 819, 1024 })
                foreach (var simple in new[] { false, true })
                    data.Add(language, width, simple);
        return data;
    }

    [Theory]
    [MemberData(nameof(DesignerCases))]
    public void Drucken_bleibt_im_Designer_sichtbar_und_ganz_im_Fenster(string language, double width, bool simple)
    {
        WithWindow(language, width, 600, (state, window) =>
        {
            if (simple)
            {
                state.UpdateSettings(s => s with { ViewMode = ViewMode.Simple });
                Dispatcher.UIThread.RunJobs();
            }
            Show(window, "designer");
            var page = (DesignerPage)window.PageFor("designer");
            var bar = page.CommandPanel;
            var print = page.PrintButton;

            Assert.True(print.IsEffectivelyVisible, "Drucken ist nicht sichtbar");
            Assert.DoesNotContain(print, bar.Hidden);
            Assert.Contains(print, bar.PinnedShown);
            var at = InWindow(print, window);
            Assert.True(at.Left >= 0 && at.Right <= window.Bounds.Width + 0.5, $"Drucken liegt nicht im Fenster ({at}, Fenster {window.Bounds.Width})");
            Assert.True(InWindow(bar, window).Contains(at), $"Drucken ragt aus der Befehlsleiste ({at} / {InWindow(bar, window)})");
            Assert.False(at.Intersects(InWindow(page.ZoomPanel, window)), "Drucken überlappt das Zoomfeld");
            // Rechts angeheftet: der letzte Befehl der Leiste
            Assert.True(InWindow(bar, window).Right - at.Right < 3, "Drucken steht nicht rechts am Ende der Leiste");
            Assert.True(bar.Bounds.Height < 60, $"Befehlsleiste hat mehrere Zeilen ({bar.Bounds.Height})");
            // Kein anderer sichtbarer Befehl liegt unter „Drucken“ oder außerhalb der Leiste
            foreach (var command in bar.Children.Where(c => c.IsEffectivelyVisible && !bar.Hidden.Contains(c) && !ReferenceEquals(c, print)))
            {
                var rect = InWindow(command, window);
                if (rect.Left < -1000) continue; // ausgelassen (einfache Ansicht)
                Assert.False(rect.Intersects(at), $"{command.Name} überlappt Drucken");
                Assert.True(rect.Right <= at.Left + 0.5, $"{command.Name} steht rechts von Drucken");
            }
            // Was nicht passt, steht verlässlich unter „…“
            if (bar.Hidden.Count > 0)
            {
                Assert.True(bar.MoreButton.IsEffectivelyVisible && bar.MoreButton.Bounds.Width > 0);
                Assert.True(InWindow(bar.MoreButton, window).Right <= at.Left + 0.5, "„…“ überlappt Drucken");
                bar.MoreButton.Flyout!.ShowAt(bar.MoreButton);
                Dispatcher.UIThread.RunJobs();
                var menu = Assert.IsType<MenuFlyout>(bar.MoreButton.Flyout);
                Assert.Equal(bar.Hidden.Count(c => c is not Border), menu.Items.OfType<MenuItem>().Count());
                menu.Hide();
            }
        });
    }

    [Theory]
    [InlineData("de", 683)]
    [InlineData("de", 819)]
    [InlineData("en", 683)]
    [InlineData("es", 683)]
    [InlineData("es", 819)]
    [InlineData("fr", 683)]
    [InlineData("fr", 819)]
    [InlineData("fr", 1024)]
    [InlineData("zh-Hans", 683)]
    public void Seiten_schneiden_bei_kleinem_Fenster_nichts_ab(string language, double width)
    {
        WithWindow(language, width, 600, (state, window) =>
        {
            foreach (var slug in new[] { "designer", "drucken", "drucker", "formulare", "bibliothek", "start", "einstellungen", "verlauf" })
            {
                Show(window, slug);
                var cut = CutOff(window, window.PageFor(slug));
                Assert.True(cut.Count == 0, $"{slug}: abgeschnitten: {string.Join("; ", cut.Take(5))}");
            }
        });
    }

    [Theory]
    [InlineData(683, true)]
    [InlineData(819, true)]
    [InlineData(900, false)]
    [InlineData(1100, false)]
    public void Navigation_zeigt_bei_schmalem_Fenster_nur_Symbole(double width, bool compact)
    {
        WithWindow("de", width, 600, (state, window) =>
        {
            Show(window, "start");
            Assert.Equal(compact, window.IsCompact);
            Assert.Equal(compact, window.NavDesigner.Classes.Contains("compact"));
            // Ohne sichtbaren Namen steht er im Tooltip
            Assert.Equal(compact ? Plakette.Core.Resources.Strings.App_Nav_Designer : null, ToolTip.GetTip(window.NavDesigner) as string);
            // Breiter: wieder mit Namen
            window.Width = 1100;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.IsCompact);
            Assert.Null(ToolTip.GetTip(window.NavDesigner));
        });
    }

    [Fact]
    public void Fenster_passt_sich_dem_Arbeitsbereich_an()
    {
        // 1024 × 768 bei 150 %: Arbeitsbereich etwa 683 × 480 Bildpunkte
        var size = Plakette.UI.Options.WindowOptions.FitSize(1100, 740, 683, 480, 640, 480);
        Assert.Equal(new Size(683, 480), size);
        // Nie unter die Mindestgröße
        Assert.Equal(new Size(640, 480), Plakette.UI.Options.WindowOptions.FitSize(1100, 740, 600, 400, 640, 480));
        // Passt es, bleibt es
        Assert.Equal(new Size(1100, 740), Plakette.UI.Options.WindowOptions.FitSize(1100, 740, 1920, 1040, 640, 480));
    }

    [Fact]
    public void Angehefteter_Befehl_bleibt_auch_in_einer_sehr_schmalen_Leiste()
    {
        UiSession.Run(() =>
        {
            var strip = new OverflowStrip();
            var buttons = Enumerable.Range(0, 8).Select(i => new Button { Name = "B" + i, Width = 40, Content = "B" + i }).ToList();
            foreach (var button in buttons) strip.Children.Add(button);
            strip.Children.Add(new Border { Classes = { "toolSeparator" }, Width = 1 });
            var pinned = new Button { Name = "Pinned", Width = 80, Content = "P" };
            OverflowStrip.SetPinned(pinned, true);
            strip.Children.Add(pinned);
            var window = new Window { Content = strip, Width = 220, Height = 60, SizeToContent = SizeToContent.Manual };
            window.Show();
            try
            {
                window.UpdateLayout();
                Assert.Contains(pinned, strip.PinnedShown);
                Assert.DoesNotContain(pinned, strip.Hidden);
                Assert.NotEmpty(strip.Hidden);
                Assert.True(Math.Abs(pinned.Bounds.Right - strip.Bounds.Width) < 0.5, $"{pinned.Bounds} / {strip.Bounds}");
                // Der Trenner vor dem angehefteten Befehl stünde allein – er fällt weg
                Assert.DoesNotContain(strip.Children.OfType<Border>().Single(), strip.Children.Where(c => c.Bounds.X >= 0 && c is Border));
                foreach (var button in buttons.Where(b => !strip.Hidden.Contains(b)))
                    Assert.True(button.Bounds.Right <= strip.MoreButton.Bounds.Left + 0.5 && strip.MoreButton.Bounds.Right <= pinned.Bounds.Left + 0.5);

                // Breit genug: alles sichtbar, kein „…“
                window.Width = 1000;
                window.UpdateLayout();
                Assert.Empty(strip.Hidden);
                Assert.True(Math.Abs(pinned.Bounds.Right - strip.Bounds.Width) < 0.5);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
