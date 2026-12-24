// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Tests.Production;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Pages;
using Plakette.UI.Production;

namespace Plakette.Tests.Ui;

/// <summary>
/// B19 in der Oberfläche: Seite Verlauf (Baum nach Tagen, Nachdruck mit Begründung, Prüfen, Freigeben mit Bestätigung),
/// Abschnitt der Einstellungen, Stapeldruck am Etikett, Hinweis auf der Seite Drucken, Variablen aus Auftragsdatei.
/// </summary>
[Collection(ProductionCollection.Name)]
public sealed class ProductionUiTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly ProductionMonitor? _previous = ProductionMonitor.Current;

    public void Dispose()
    {
        ProductionDialogs.Answer = null;
        ProductionMonitor.Use(_previous);
        _temp.Dispose();
    }

    private ProductionMonitor Monitor(ProductionSettings? settings = null)
    {
        var monitor = new ProductionMonitor((settings ?? new ProductionSettings()) with { LogFolder = _temp.File("protokoll") },
            new FixedClock(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.FromHours(1))), "ICT\\anna", "PC1");
        ProductionMonitor.Use(monitor);
        return monitor;
    }

    private static MainWindow Show(AppState state, string page)
    {
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage(page);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>Ein freier Port für die API (sie nimmt keinen Port 0); belegt ihn vorher ein anderer Test, zählt der nächste Versuch.</summary>
    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        return ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
    }

    [Fact]
    public void Verlauf_zeigt_eine_unerwartet_beendete_Druck_API_nicht_als_laufend()
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var api = new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash("geheimes-token"), TemplateFolder = _temp.Path };
            state.UpdateSettings(s => s with { Production = new ProductionSettings { LogFolder = _temp.File("protokoll") } });
            state.StartProduction(readOnly: false);
            try
            {
                for (int attempt = 0; attempt < 5 && state.Production!.Api is null; attempt++)
                {
                    state.UpdateSettings(s => s with { Production = new ProductionSettings { LogFolder = _temp.File("protokoll"), Api = api with { Port = FreePort() } } });
                    for (int i = 0; i < 200 && state.Production.Api is null && state.Production.ApiProblem is null; i++) await Task.Delay(20);
                }
                var server = state.Production!.Api!;
                var window = Show(state, "verlauf");
                try
                {
                    var page = (HistoryPage)window.PageFor("verlauf");
                    // Die Karte „Automatisierung“; die Einträge im Verlauf darunter nennen Start und Ende auch
                    bool Shows(string text) => page.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "HistoryAutomation")
                        .GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith(text, StringComparison.Ordinal) == true);
                    page.Refresh();
                    Assert.True(Shows("Druck-API an Port"));

                    server.Listeners[0].Stop();
                    for (int i = 0; i < 300 && server.Running; i++) await Task.Delay(100);
                    page.Refresh();
                    Assert.False(Shows("Druck-API an Port"));
                    Assert.True(Shows("Druck-API beendet."));
                }
                finally
                {
                    window.CloseDiscarding();
                }
            }
            finally
            {
                await state.StopProductionAsync();
            }
        });
    }

    [Fact]
    public async Task Verlauf_zeigt_Drucke_nach_Tagen_und_druckt_mit_Begruendung_nach()
    {
        var monitor = Monitor();
        var printer = new PrinterDefinition("datei", "Datei", PrinterKind.File, _temp.File("a.zpl"));
        var job = new PrintJob(ProductionMonitorTests.Document(), 1, 1, new Dictionary<string, string> { ["Charge"] = "V1" }, new Dictionary<string, long>());
        Assert.True((await new PrintService(monitor.Clock).PrintAsync(job, printer, CancellationToken.None)).Success);

        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { Printers = [printer], DefaultPrinterId = printer.Id });
            var window = Show(state, "verlauf");
            try
            {
                var page = (HistoryPage)window.PageFor("verlauf");
                Assert.Single(page.Entries);
                Assert.Contains(page.GetLogicalDescendants().OfType<Expander>(), e => (e.Header as string)?.Contains("1 Einträge", StringComparison.Ordinal) == true);
                Assert.True(page.Verify()!.Valid);

                ProductionDialogs.Answer = (title, fields) => (["Etikett zerkratzt"], printer);
                var reprint = page.GetLogicalDescendants().OfType<Button>().First(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Nachdruck …"));
                reprint.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await page.Running;
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(2, page.Entries.Count);
                Assert.Equal(ProductionEventKind.Reprinted, page.Entries[0].Kind);
                Assert.Equal("Etikett zerkratzt", page.Entries[0].Reason);

                // Filter
                var filter = page.GetLogicalDescendants().OfType<TextBox>().First();
                filter.Text = "zerkratzt";
                Dispatcher.UIThread.RunJobs();
                Assert.Single(page.Shown);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Freigeben_auf_der_Seite_Verlauf_mit_Anmeldenamen()
    {
        var monitor = Monitor(new ProductionSettings { ApprovalLock = true });
        var path = _temp.File("vorlage.plakette");
        LabelFile.Save(ProductionMonitorTests.Document(), path);

        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            Assert.True(state.OpenFile(path));
            var window = Show(state, "drucken");
            try
            {
                var print = (PrintPage)window.PageFor("drucken");
                Assert.Contains("nicht freigegeben", print.ProductionNoticeMessage);

                window.ShowPage("verlauf");
                Dispatcher.UIThread.RunJobs();
                var page = (HistoryPage)window.PageFor("verlauf");
                ProductionDialogs.Answer = (title, fields) => (["Freigegeben für Linie 1", "anna"], null);
                await page.ApproveAsync();

                Assert.True(monitor.Approvals.IsApproved(TemplateHash.OfFile(path)));
                Assert.Equal(ProductionEventKind.Approved, page.Entries[0].Kind);

                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                Assert.Null(print.ProductionNoticeMessage);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Freigegebene_Datei_druckt_jedes_ihrer_Etiketten_einzeln_und_zusammen()
    {
        var monitor = Monitor(new ProductionSettings { ApprovalLock = true });
        var path = _temp.File("drei.plakette");
        LabelFile.Save(LabelValidator.Normalize(Printing.AllLabelsTests.Three()), path);
        monitor.Approve(path, LabelFile.Load(path), "anna", "geprüft");
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var target = _temp.File("aus.zpl");
            state.UpdateSettings(s => s with { Printers = [new PrinterDefinition("d", "Ablage", PrinterKind.File, target)], DefaultPrinterId = "d" });
            Assert.True(state.OpenFile(path));
            var window = Show(state, "drucken");
            try
            {
                var print = (PrintPage)window.PageFor("drucken");
                foreach (var (label, expected) in new[] { ((int?)1, new[] { "Seite 2" }), (null, ["Seite 1", "Seite 2", "Seite 3"]) })
                {
                    print.ChooseLabel(label);
                    Dispatcher.UIThread.RunJobs();
                    await print.PrintAsync();
                    Assert.Equal(expected, Printing.AllLabelsTests.Pages(File.ReadAllText(target)));
                }

                // Geändert und nicht wieder freigegeben: gesperrt
                File.Delete(target);
                state.Document.Labels[1].MainPage.Items[0].X = 5;
                await print.PrintAsync();
                Assert.False(File.Exists(target));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Protokoll_legt_eine_Datei_mit_mehreren_Etiketten_einmal_ab_und_der_Verlauf_nennt_das_Etikett()
    {
        var monitor = Monitor(new ProductionSettings());
        var path = _temp.File("drei.plakette");
        LabelFile.Save(LabelValidator.Normalize(Printing.AllLabelsTests.Three()), path);
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { Printers = [new PrinterDefinition("d", "Ablage", PrinterKind.File, _temp.File("aus.zpl"))], DefaultPrinterId = "d" });
            Assert.True(state.OpenFile(path));
            var window = Show(state, "drucken");
            try
            {
                var print = (PrintPage)window.PageFor("drucken");
                foreach (int? label in new int?[] { 1, null })
                {
                    print.ChooseLabel(label);
                    Dispatcher.UIThread.RunJobs();
                    await print.PrintAsync();
                }
                Assert.Equal([2, 1, 2, 3], monitor.Log.Read().Select(e => e.Label));
                Assert.All(monitor.Log.Read(), e => Assert.Equal(TemplateHash.OfFile(path), e.TemplateHash));
                Assert.Single(Directory.GetFiles(Path.Combine(monitor.Log.Folder, "vorlagen")));

                window.ShowPage("verlauf");
                Dispatcher.UIThread.RunJobs();
                var lines = window.PageFor("verlauf").GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Equal(2, lines.Count(l => l == path + " · Etikett 2"));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Nur_lesen_zeigt_den_Hinweis_auf_der_Seite_Drucken()
    {
        Monitor(new ProductionSettings { ReadOnly = true });
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = Show(state, "drucken");
            try
            {
                Assert.Contains("Nur-lesen-Modus", ((PrintPage)window.PageFor("drucken")).ProductionNoticeMessage);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Abschnitt_Produktion_der_Einstellungen_wirkt_sofort()
    {
        var path = _temp.File("einstellungen.json");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenWith(path);
            var window = Show(state, "einstellungen");
            try
            {
                var page = (SettingsPage)window.PageFor("einstellungen");
                CheckBox Toggle(string tag) => page.GetLogicalDescendants().OfType<CheckBox>().First(c => Equals(c.Tag, tag));
                Toggle("Production.ApprovalLock").IsChecked = true;
                Toggle("Production.ReadOnly").IsChecked = true;
                Toggle("Production.StoreValues").IsChecked = false;
                Toggle("Production.Api.Enabled").IsChecked = true;

                Assert.True(state.Settings.Production.ApprovalLock);
                Assert.True(state.Settings.Production.ReadOnly);
                Assert.False(state.Settings.Production.StoreValues);
                Assert.True(state.Settings.Production.Api.Enabled);

                var add = page.GetLogicalDescendants().OfType<Button>().First(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Hotfolder hinzufügen"));
                add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Single(state.Settings.Production.Hotfolders);
                var folder = page.GetLogicalDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "Production.Hotfolders.Folder"));
                folder.Text = _temp.Path;
                folder.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
                Assert.Equal(_temp.Path, state.Settings.Production.Hotfolders[0].Folder);

                var token = page.GetLogicalDescendants().OfType<Button>().First(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Neues Token erzeugen"));
                token.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var shown = page.GetLogicalDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "Production.Api.Token"));
                Assert.True(ApiToken.Matches(shown.Text, state.Settings.Production.Api.TokenHash));
            }
            finally
            {
                window.CloseDiscarding();
            }
            using var again = AppState.OpenWith(path);
            Assert.True(again.Settings.Production.ApprovalLock);
            Assert.Single(again.Settings.Production.Hotfolders);
            Assert.True(ApiToken.IsHash(again.Settings.Production.Api.TokenHash));
        });
    }

    [Fact]
    public void Stapeldruck_und_Variablen_aus_Auftragsdatei_am_Etikett()
    {
        var xml = _temp.File("wms.xml");
        File.WriteAllText(xml, """<labels _FORMAT="x"><label><variable name="LPN">1</variable><variable name="Artikel">2</variable></label></labels>""");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = Show(state, "designer");
            try
            {
                var page = (DesignerPage)window.PageFor("designer");
                page.Session.Select([]);
                Dispatcher.UIThread.RunJobs();
                var enable = page.Properties.Field<CheckField>("Kopf- und Fußetikett je Stapel")!;
                enable.CheckBox.IsChecked = true;
                page.Properties.Rebuild();
                Assert.NotNull(state.Document.Setup.Print?.Batch);
                var mode = page.Properties.Field<ChoiceField<BatchMode>>("Ein Stapel ist")!;
                mode.ComboBox.SelectedIndex = 1;
                page.Properties.Rebuild();
                Assert.Equal(BatchMode.FixedCount, state.Document.Setup.Print!.Batch!.Mode);
                var action = page.Properties.Field<ChoiceField<BatchAction>>("Druckeraktion nach jedem Stapel")!;
                action.ComboBox.SelectedIndex = 2;
                Assert.Equal(BatchAction.FeedBlank, state.Document.Setup.Print!.Batch!.Action);

                int added = page.Properties.ImportVariablesFrom(xml);
                Assert.Equal(2, added);
                Assert.Contains(state.Document.Variables, v => v is PromptVariable { Name: "LPN" });
                Assert.Equal(0, page.Properties.ImportVariablesFrom(xml));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }
}
