// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Options;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// Einfache Ansicht in der Oberfläche: Navigation, Schalter unten links, Designer, Drucken, Abfrage beim Start
/// („Nicht mehr anzeigen“, X/Esc, Begrüßung beim ersten Start) und wann sie überhaupt kommt.
/// </summary>
public sealed class ViewModeUiTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SetMode(AppState state, ViewMode mode)
    {
        state.UpdateSettings(s => s with { ViewMode = mode });
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Navigation_zeigt_in_der_einfachen_Ansicht_nur_die_Grundseiten()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                window.ShowPage("bibliothek");
                Dispatcher.UIThread.RunJobs();
                Assert.False(window.ViewModeSwitch.IsChecked);

                SetMode(state, ViewMode.Simple);

                // Wer auf einer ausgeblendeten Seite stand, ist jetzt auf der Seite Start
                Assert.Equal("start", window.CurrentSlug);
                Assert.True(window.ViewModeSwitch.IsChecked);
                Assert.False(window.NavForms.IsVisible);
                Assert.False(window.NavLibrary.IsVisible);
                Assert.False(window.NavHistory.IsVisible);
                foreach (var nav in new[] { window.NavStart, window.NavDesigner, window.NavPrint, window.NavPrinters, window.NavSettings, window.NavInfo })
                    Assert.True(nav.IsVisible);

                // Der Schalter unten links stellt sofort zurück
                window.ViewModeSwitch.IsChecked = false;
                Click(window.ViewModeSwitch);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(ViewMode.Full, state.Settings.ViewMode);
                Assert.True(window.NavForms.IsVisible && window.NavLibrary.IsVisible && window.NavHistory.IsVisible);
                Assert.True(window.InfoBar.IsVisible);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Richtlinie_sperrt_den_Schalter()
    {
        var policy = JsonNode.Parse("""{ "ui.viewMode": "Simple" }""")!.AsObject();
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("HKLM", policy)]);
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false, layers);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(window.ViewModeSwitch.IsChecked);
                Assert.False(window.ViewModeSwitch.IsEnabled);

                SimpleView.Switch(state, ViewMode.Full);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(ViewMode.Simple, state.Settings.ViewMode);
                Assert.False(window.NavForms.IsVisible);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Designer_zeigt_in_der_einfachen_Ansicht_nur_das_Grundlegende()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.NewDocument();
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                var page = (DesignerPage)window.PageFor("designer");
                int fullCards = page.Properties.Children.Count;
                Assert.True(page.ToolboxPanel.ShowsTool(ItemKind.Table));
                Assert.True(page.DatabasePanel.IsVisible);

                SetMode(state, ViewMode.Simple);

                Assert.True(page.SimpleViewActive);
                foreach (var kind in SimpleView.Tools) Assert.True(page.ToolboxPanel.ShowsTool(kind), kind.ToString());
                foreach (var kind in new[] { ItemKind.Table, ItemKind.Rfid, ItemKind.TextBox, ItemKind.Polygon }) Assert.False(page.ToolboxPanel.ShowsTool(kind), kind.ToString());
                Assert.False(page.DatabasePanel.IsVisible);
                Assert.False(page.Zpl.IsVisible);
                // Befehlsleiste: Export, Ausrichten, Gruppieren … fehlen, Drucken bleibt
                Assert.False(page.CommandPanel.Include!(page.ExportButton));
                Assert.False(page.CommandPanel.Include!(page.AlignButton));
                Assert.True(page.CommandPanel.Include!(page.PrintButton));
                // Eigenschaften des Etiketts: nur die Karte mit Größe, Auflösung und Medium
                Assert.True(page.Properties.Children.Count < fullCards);
                Assert.True(page.Properties.Simple);

                // Ein schlichtes Etikett braucht keinen Hinweis, eines mit Variable schon
                Assert.False(page.FullFeaturesBar.IsVisible);
                page.Session.AddVariable(VariableKind.Prompt);
                Dispatcher.UIThread.RunJobs();
                Assert.True(page.FullFeaturesBar.IsVisible);
                Click(page.ShowFullButton);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(ViewMode.Full, state.Settings.ViewMode);
                Assert.False(page.FullFeaturesBar.IsVisible);
                Assert.True(page.ToolboxPanel.ShowsTool(ItemKind.Table));
                Assert.False(page.Properties.Simple);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Drucken_zeigt_in_der_einfachen_Ansicht_Drucker_Anzahl_und_Drucken()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                var page = (PrintPage)window.PageFor("drucken");
                page.CopiesBox.Value = 3;
                Assert.True(page.JobHost.IsVisible);

                SetMode(state, ViewMode.Simple);

                Assert.True(page.SimpleViewActive);
                Assert.True(page.PrinterBox.IsVisible && page.QuantityBox.IsVisible && page.PrintButton.IsVisible);
                Assert.False(page.CopiesBox.IsVisible);
                Assert.False(page.JobHost.IsVisible);
                Assert.False(page.SaveZplButton.IsVisible);
                Assert.False(page.SavePdfButton.IsVisible);
                // Verborgene Kopien drucken nicht still mit
                Assert.Equal(1, page.Copies);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Einfache_Ansicht_behaelt_die_Wahl_des_Etiketts()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.NewDocument();
            var document = state.Document;
            var second = new LabelDefinition { Id = "zwei", Name = "Zweites" };
            second.MainPage.Items.Add(new TextItem { Id = "z", Content = "Zwei", FontHeightMm = 3 });
            document.Labels.Add(second);
            state.ReplaceDocument(document, edited: false);
            // Mehrere Etiketten lassen sich auch in der einfachen Ansicht wählen: kein Hinweis auf die vollständige
            Assert.False(SimpleView.UsesFullFeatures(state.Document));
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                var page = (PrintPage)window.PageFor("drucken");
                page.JobControls.Label.SelectedIndex = 2;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("zwei", page.SourceDocument.PrimaryLabel.Id);

                SetMode(state, ViewMode.Simple);

                // Die Wahl ist weiter zu sehen und gilt weiter
                Assert.True(page.LabelField.IsEffectivelyVisible);
                Assert.False(page.CopiesBox.IsVisible);
                Assert.Equal(2, page.JobControls.Label.SelectedIndex);
                Assert.Equal("zwei", page.SourceDocument.PrimaryLabel.Id);

                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                Assert.False(((DesignerPage)window.PageFor("designer")).FullFeaturesBar.IsVisible);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Ausgeblendete_Befehle_sind_nicht_per_Tab_erreichbar()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.NewDocument();
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                var page = (DesignerPage)window.PageFor("designer");
                var excluded = new Control[] { page.ExportButton, page.AlignButton };

                SetMode(state, ViewMode.Simple);
                Dispatcher.UIThread.RunJobs();

                // Nur außerhalb angeordnet reicht nicht: Tab und Enter lösten sonst unsichtbare Befehle aus
                foreach (var command in excluded) Assert.False(KeyboardNavigation.GetIsTabStop(command));
                Assert.True(KeyboardNavigation.GetIsTabStop(page.PrintButton));

                SetMode(state, ViewMode.Full);
                Dispatcher.UIThread.RunJobs();
                foreach (var command in excluded)
                    Assert.Equal(!page.CommandPanel.Hidden.Contains(command), KeyboardNavigation.GetIsTabStop(command));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Abfrage_kommt_nur_beim_normalen_Start_und_bis_nicht_mehr_anzeigen()
    {
        UiSession.Run(() =>
        {
            using (var state = AppState.OpenWith(_temp.File("einstellungen.json")))
            {
                var normal = new StartOptions(AppMode.Normal);
                Assert.True(ViewModePrompt.ShouldAsk(normal, state));
                Assert.True(ViewModePrompt.ShouldAsk(normal with { FilePath = _temp.File("a.plakette") }, state));
                foreach (var mode in new[] { AppMode.Demo, AppMode.Screenshots, AppMode.CommandLine, AppMode.Mcp })
                    Assert.False(ViewModePrompt.ShouldAsk(new StartOptions(mode), state));
                Assert.False(ViewModePrompt.ShouldAsk(normal with { FormOnly = "station" }, state));
                Assert.False(ViewModePrompt.ShouldAsk(normal with { RunForm = "station" }, state));
                Assert.False(ViewModePrompt.ShouldAsk(normal with { PrintStation = true }, state));
                Assert.False(ViewModePrompt.ShouldAsk(normal with { NewWindow = true }, state));

                // Geschlossen mit X/Esc: die Ansicht bleibt, die Abfrage kommt beim nächsten Start wieder
                ViewModePrompt.Apply(state, new ViewModeAnswer(null, DontShowAgain: false));
                Assert.Equal(ViewMode.Full, state.Settings.ViewMode);
                Assert.True(ViewModePrompt.ShouldAsk(normal, state));
                // Die Abfrage war zugleich die Begrüßung
                Assert.True(state.Settings.FirstRunDone);

                ViewModePrompt.Apply(state, new ViewModeAnswer(ViewMode.Simple, DontShowAgain: true));
                Assert.Equal(ViewMode.Simple, state.Settings.ViewMode);
                Assert.False(ViewModePrompt.ShouldAsk(normal, state));
            }

            // Neustart: Wahl und „Nicht mehr anzeigen“ stehen in der Datei
            using (var state = AppState.OpenWith(_temp.File("einstellungen.json")))
            {
                Assert.Equal(ViewMode.Simple, state.Settings.ViewMode);
                Assert.True(state.Settings.HideViewModePrompt);
                Assert.False(ViewModePrompt.ShouldAsk(new StartOptions(AppMode.Normal), state));
                // In den Einstellungen wieder einschalten
                state.UpdateSettings(s => s with { HideViewModePrompt = false });
                Assert.True(ViewModePrompt.ShouldAsk(new StartOptions(AppMode.Normal), state));
            }

            // Per Richtlinie festgelegte Ansicht: keine Abfrage
            var layers = SettingsLayers.Load([], [new FixedSettingsSource("HKLM", JsonNode.Parse("""{ "ui.viewMode": "Full" }""")!.AsObject())]);
            using (var state = AppState.OpenWith(_temp.File("richtlinie.json"), layers))
                Assert.False(ViewModePrompt.ShouldAsk(new StartOptions(AppMode.Normal), state));
        });
    }

    [Fact]
    public void Dialog_waehlt_vor_und_beantwortet_Weiter_und_Esc()
    {
        UiSession.Run(() =>
        {
            var dialog = new ViewModeDialog(ViewMode.Full, firstRun: true);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ViewMode.Full, dialog.Selected);
            Assert.False(dialog.DontShowBox.IsChecked);

            Click(dialog.CardFor(ViewMode.Simple));
            dialog.DontShowBox.IsChecked = true;
            Click(dialog.ContinueButton);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new ViewModeAnswer(ViewMode.Simple, true), dialog.Answer);

            var escape = new ViewModeDialog(ViewMode.Simple, firstRun: false);
            escape.Show();
            Dispatcher.UIThread.RunJobs();
            Click(escape.CardFor(ViewMode.Full));
            escape.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new ViewModeAnswer(null, false), escape.Answer);
        });
    }

    [Fact]
    public void Abfrage_laeuft_beim_Oeffnen_des_Fensters_vor_allem_anderen()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            ViewModeDialog? shown = null;
            ViewModePrompt.ShowDialog = dialog =>
            {
                shown = dialog;
                dialog.Show();
                dialog.Select(ViewMode.Simple);
                dialog.Confirm();
                return Task.CompletedTask;
            };
            try
            {
                window.StartPrompt = () => ViewModePrompt.AskAsync(window, state);
                window.Show();
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(shown);
                Assert.Equal(ViewMode.Simple, state.Settings.ViewMode);
                Assert.False(state.Settings.HideViewModePrompt);
                Assert.False(window.NavForms.IsVisible);
            }
            finally
            {
                ViewModePrompt.ShowDialog = null;
                window.CloseDiscarding();
            }
        });
    }
}
