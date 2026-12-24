// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Settings;
using Plakette.Tests.Printing;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;
using SkiaSharp;

namespace Plakette.Tests.Ui;

/// <summary>
/// Seite Drucken mit einer Datei mit mehreren Etiketten: das Feld „Etikett der Datei“ in beiden Ansichten, die Vorgabe nach dem
/// Import mehrerer Seiten, Vorschau und Summe über alle, Eingaben je Etikett, Fehler, Abbruch, Speichern.
/// </summary>
[Collection(GlobalModulesCollection.Name)]
public sealed class AllLabelsUiTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 8, 30, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();
    private readonly List<(NoticeKind Kind, string Text)> _notices = [];

    public void Dispose() => _temp.Dispose();

    private string Target => _temp.File("aus.zpl");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private void WithPage(LabelDocument? document, Func<AppState, MainWindow, PrintPage, Task> test, PrinterDefinition? printer = null) =>
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            printer ??= new PrinterDefinition("datei", "Ablage", PrinterKind.File, Target);
            state.UpdateSettings(s => s with { Printers = [printer], DefaultPrinterId = printer.Id, CheckPrinterStatus = false, GlobalVariablesPath = _temp.File("global.json") });
            if (document is not null) state.ReplaceDocument(document, edited: false);
            state.Notice += (kind, text) => _notices.Add((kind, text));
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                var page = (PrintPage)window.PageFor("drucken");
                page.Clock = new FixedClock(Now);
                window.ShowPage("drucken");
                Settle(page);
                await test(state, window, page);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });

    private static void Settle(PrintPage page)
    {
        Dispatcher.UIThread.RunJobs();
        page.RefreshNow();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<string> PrintAsync(PrintPage page, string target)
    {
        Assert.True(page.PrintButton.IsEnabled, string.Join(" | ", page.GeneralErrors));
        Click(page.PrintButton);
        await page.Running;
        Dispatcher.UIThread.RunJobs();
        return File.ReadAllText(target);
    }

    /// <summary>Ein PDF mit <paramref name="pages"/> verschiedenen Seiten, 4 × 3 Zoll.</summary>
    private static byte[] Pdf(int pages)
    {
        using var stream = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(stream))
        {
            using var paint = new SKPaint { Color = SKColors.Black };
            for (int i = 1; i <= pages; i++)
            {
                pdf.BeginPage(288, 216).DrawRect(10, 10, 60 * i, 40, paint);
                pdf.EndPage();
            }
            pdf.Close();
        }
        return stream.ToArray();
    }

    // ================= Wahl =================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mehrseitiges_PDF_druckt_nach_dem_Import_alle_Seiten_in_beiden_Ansichten(bool simple)
    {
        var path = _temp.File("scheine.pdf");
        File.WriteAllBytes(path, Pdf(3));
        var previous = PlaketteModules.Current;
        PlaketteModules.Use(AppModules.Catalog());
        try
        {
            WithPage(null, async (state, window, page) =>
            {
                state.UpdateSettings(s => s with { ViewMode = simple ? ViewMode.Simple : ViewMode.Full });
                Assert.True(state.OpenFile(path));
                Settle(page);
                Assert.True(page.LabelField.IsEffectivelyVisible);
                Assert.Equal(simple, !page.CopiesBox.IsVisible);
                Assert.True(page.AllLabels);
                Assert.Equal("Alle Etiketten der Datei (3)", page.LabelBox.SelectedItem);
                Assert.Equal(3, page.PreviewCount);
                Assert.Equal("Insgesamt 3 Etikett(en): 3 Etiketten der Datei × 1 × 1 Kopie(n)", page.SummaryText.Text);
                page.ShowLabel(2);
                Assert.Equal("Etikett 3 von 3: scheine – Seite 3", page.PositionText.Text);

                var all = await PrintAsync(page, Target);
                Assert.Equal((NoticeKind.Success, $"3 Etikett(en) als ZPL in „{Target}“ gespeichert."), _notices[^1]);

                // Genau das, was die Seiten einzeln ergeben, in ihrer Reihenfolge
                var single = "";
                for (int i = 0; i < 3; i++)
                {
                    page.ChooseLabel(i);
                    Settle(page);
                    single += await PrintAsync(page, Target);
                }
                Assert.Equal(single, all);
                Assert.Equal(3, all.Split("^XA").Skip(1).Distinct().Count());
            });
        }
        finally
        {
            PlaketteModules.Use(previous);
        }
    }

    [Fact]
    public void Ohne_Wahl_gilt_das_Etikett_des_Designers_und_eine_Wahl_bleibt_beim_Reiter()
    {
        WithPage(AllLabelsTests.Three(), (state, window, page) =>
        {
            Assert.False(page.AllLabels);
            Assert.Equal("Blatt 1", page.LabelBox.SelectedItem);
            window.ShowPage("designer");
            Dispatcher.UIThread.RunJobs();
            var designer = (DesignerPage)window.PageFor("designer");
            designer.Session.SelectPage(2, null);
            window.ShowPage("drucken");
            Settle(page);
            Assert.Equal("Blatt 3", page.LabelBox.SelectedItem);
            Assert.Equal("l3", page.SourceDocument.PrimaryLabel.Id);

            page.LabelBox.SelectedIndex = 0;
            Settle(page);
            Assert.True(page.AllLabels);
            // Ein anderer Reiter hat seine eigene Wahl; zurück gilt wieder „Alle“
            var first = state.ActiveTab;
            state.NewTab();
            Settle(page);
            Assert.False(page.LabelField.IsVisible);
            Assert.False(page.AllLabels);
            state.SwitchTab(first);
            Settle(page);
            Assert.True(page.AllLabels);

            // Ein einzelnes gewähltes Etikett gilt, bis man im Designer ein anderes bearbeitet
            page.LabelBox.SelectedIndex = 2;
            Settle(page);
            Assert.Equal("l2", page.SourceDocument.PrimaryLabel.Id);
            window.ShowPage("designer");
            Dispatcher.UIThread.RunJobs();
            designer.Session.SelectPage(0, null);
            window.ShowPage("drucken");
            Settle(page);
            Assert.Equal("l1", page.SourceDocument.PrimaryLabel.Id);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Vorschau_und_Summe_ueber_zehn_Etiketten_mit_Menge()
    {
        var document = new LabelDocument { Labels = [] };
        for (int i = 1; i <= 10; i++)
        {
            var label = new LabelDefinition { Id = "l" + i, Name = "Blatt " + i, Setup = { WidthMm = 40 + i, HeightMm = 20 } };
            label.Variables.Add(new CounterVariable { Name = "Nr", Digits = 2 });
            label.MainPage.Items.Add(new TextItem { Id = "t", X = 2, Y = 2, Content = "Seite " + i + " SN{Nr}", FontHeightMm = 3 });
            document.Labels.Add(label);
        }
        WithPage(document, async (_, _, page) =>
        {
            page.ChooseLabel(null);
            page.QuantityBox.Value = 2;
            page.CopiesBox.Value = 3;
            Settle(page);
            Assert.Equal(20, page.PreviewCount);
            Assert.Equal("Insgesamt 60 Etikett(en): 10 Etiketten der Datei × 2 × 3 Kopie(n)", page.SummaryText.Text);
            page.ShowLabel(5);
            Assert.Equal("Etikett 6 von 20: Blatt 3", page.PositionText.Text);
            Assert.Equal("l3", page.SourceDocument.PrimaryLabel.Id);
            Assert.Equal("02", page.PreviewValues!.Values["Nr"]);
            page.ShowLabel(19);
            Assert.Equal("Etikett 20 von 20: Blatt 10", page.PositionText.Text);
            Assert.False(page.NextButton.IsEnabled);

            var printed = AllLabelsTests.Pages(await PrintAsync(page, Target));
            Assert.Equal(20, printed.Count);
            Assert.Equal(["Seite 1 SN01", "Seite 1 SN02", "Seite 2 SN01"], printed.Take(3));
        });
    }

    [Fact]
    public void Nur_fuer_ein_Etikett_sinnvolle_Einstellungen_sind_bei_Alle_gesperrt()
    {
        WithPage(AllLabelsTests.Three(), (_, _, page) =>
        {
            page.SetQuantityMode(QuantityMode.Unlimited);
            page.JobControls.Sets.Value = 4;
            page.JobControls.Recall.IsChecked = true;
            page.ChooseLabel(null);
            Settle(page);
            Assert.Equal(QuantityMode.Labels, page.QuantityMode);
            Assert.Equal(1, page.JobControls.Sets.Value);
            Assert.False(page.JobControls.Sets.IsEnabled);
            Assert.False(page.JobControls.Recall.IsEnabled);
            Assert.False(page.CurrentJobSettings().Store != StoreMode.None);
            Assert.Contains(page.JobHost.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text!.StartsWith("Nur für ein einzelnes Etikett", StringComparison.Ordinal));
            page.ChooseLabel(1);
            Settle(page);
            Assert.True(page.JobControls.Sets.IsEnabled);
            Assert.True(page.JobControls.Recall.IsEnabled);
            return Task.CompletedTask;
        });
    }

    // ================= Eingaben =================

    [Fact]
    public void Gleiche_Variable_fragt_einmal_verschiedene_gleichen_Namens_einzeln()
    {
        var document = AllLabelsTests.Three((label, i) =>
        {
            label.Variables.Add(new PromptVariable { Name = "Charge", DefaultValue = "SN1" });
            // „Ort“ hat im dritten Etikett einen anderen Standardwert
            label.Variables.Add(new PromptVariable { Name = "Ort", DefaultValue = i == 3 ? "SN33" : "SN3" });
            label.MainPage.Items.Add(new TextItem { Id = "c", X = 2, Y = 10, Content = "{Charge} {Ort}", FontHeightMm = 3 });
        });
        WithPage(document, async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            Assert.Equal(["Charge", "Ort", "Ort"], page.Cards.Select(c => c.Name));
            Assert.Equal([3, 2, 1], page.Cards.Select(c => c.Labels.Count));
            Assert.Contains(page.Cards[2].Card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Etikett 3 „Blatt 3“");
            page.Cards[0].TextBox!.Text = "SN7";
            Settle(page);
            Assert.Equal(["Seite 1 SN7 SN3", "Seite 2 SN7 SN3", "Seite 3 SN7 SN33"], AllLabelsTests.Pages(await PrintAsync(page, Target)));

            // Der Wert bleibt, wenn man auf ein einzelnes Etikett wechselt
            page.ChooseLabel(1);
            Settle(page);
            Assert.Equal("SN7", page.Cards[0].TextBox!.Text);
            Assert.Equal(["Seite 2 SN7 SN3"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
        });
    }

    [Fact]
    public void Gemerkter_Zaehler_zaehlt_in_der_Vorschau_wie_im_Druck_weiter()
    {
        var path = _temp.File("drei.plakette");
        LabelFile.Save(AllLabelsTests.Three((label, _) =>
        {
            label.Variables.Add(new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true });
            label.Variables.Add(new DateTimeVariable { Name = "Tag", Format = "yyyy" });
            label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "SN{Serie}", FontHeightMm = 3 });
        }), path);
        WithPage(null, async (state, _, page) =>
        {
            Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            page.ShowLabel(2);
            Assert.Equal("102", page.PreviewValues!.Values["Serie"]);
            // Die Uhr zeichnet nicht jede Sekunde neu
            var values = page.PreviewValues;
            page.RefreshIfTimeChanged();
            Assert.Same(values, page.PreviewValues);
            Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
            Settle(page);
            page.ShowLabel(0);
            Assert.Equal("103", page.PreviewValues!.Values["Serie"]);
        });
    }

    [Fact]
    public void Etikett_mit_Datenbank_nennt_den_Weg_und_druckt_einzeln()
    {
        WithPage(AllLabelsTests.Three((label, i) =>
        {
            if (i == 2) label.Databases.Add(new DatabaseSource { Name = "Artikel", Connection = new DatabaseConnection { FilePath = _temp.File("fehlt.csv") } });
        }), (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            Assert.Equal(["Etikett 2 „Blatt 2“: liest Datensätze aus einer Datenbank und lässt sich nur einzeln drucken. Wählen Sie oben dieses Etikett."], page.GeneralErrors);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.Records.IsVisible);
            page.ChooseLabel(1);
            Settle(page);
            Assert.True(page.Records.IsVisible);
            return Task.CompletedTask;
        });
    }

    // ================= Fehler =================

    [Fact]
    public void Fehler_an_einem_nicht_gezeigten_Etikett_druckt_nichts_und_nennt_es()
    {
        WithPage(AllLabelsTests.Three((label, i) =>
        {
            if (i == 2) label.MainPage.Items.Add(new BarcodeItem { Id = "b", Name = "Code", Symbology = Symbology.Ean13, Content = "ABC", X = 2, Y = 20 });
        }), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            // Die Vorschau zeigt Etikett 1: Der Fehler fällt erst vor dem Senden auf
            Assert.True(page.PrintButton.IsEnabled);
            Click(page.PrintButton);
            await page.Running;
            Dispatcher.UIThread.RunJobs();
            Assert.False(File.Exists(Target));
            Assert.Equal(NoticeKind.Error, _notices[^1].Kind);
            Assert.Contains("Etikett 2 „Blatt 2“: ", _notices[^1].Text, StringComparison.Ordinal);
            Assert.StartsWith("Etikett 2 „Blatt 2“: ", Assert.Single(page.GeneralErrors), StringComparison.Ordinal);
            Assert.False(page.PrintButton.IsEnabled);
        });
    }

    [Fact]
    public void Etikett_Pruefung_sieht_die_gedruckten_Etiketten_an_und_behebt_am_richtigen()
    {
        var before = UI.Catalog.PrintCheck.Confirm;
        try
        {
            WithPage(AllLabelsTests.Three((label, i) => { if (i == 2) ((TextItem)label.MainPage.Items[0]).FontHeightMm = 0.8; }), async (state, _, page) =>
            {
                state.UpdateSettings(s => s with { CheckBeforePrint = true });
                List<string> asked = [];
                UI.Catalog.PrintCheck.Confirm = (_, list) =>
                {
                    asked.AddRange(list.Issues.Select(i => i.Message));
                    return Task.FromResult(true);
                };
                // Etikett 1 hat keinen Befund, Etikett 2 schon
                await PrintAsync(page, Target);
                Assert.Empty(asked);
                page.ChooseLabel(1);
                Settle(page);
                await PrintAsync(page, Target);
                Assert.Single(asked);
                asked.Clear();
                UI.Catalog.PrintCheck.Confirm = (_, list) =>
                {
                    asked.AddRange(list.Issues.Select(i => i.Message));
                    Assert.True(list.Fix(list.Issues.Single()));
                    Assert.Empty(list.Issues);
                    return Task.FromResult(false);
                };
                page.ChooseLabel(null);
                Settle(page);
                Click(page.PrintButton);
                await page.Running;
                Assert.StartsWith("Etikett 2 „Blatt 2“: ", Assert.Single(asked), StringComparison.Ordinal);
                Assert.Equal([3, 1.5, 3], state.Document.Labels.Select(l => ((TextItem)l.MainPage.Items[0]).FontHeightMm));
            });
        }
        finally
        {
            UI.Catalog.PrintCheck.Confirm = before;
        }
    }

    [Fact]
    public void Raster_prueft_die_Inhalte_auch()
    {
        // Ein falscher Barcode bricht das Zeichnen für den Treiber nicht ab – ohne eigene Prüfung fehlte er auf dem Papier
        WithPage(AllLabelsTests.Three((label, i) =>
        {
            label.Setup.Printer = new PrinterBinding { Language = PrinterLanguage.Raster };
            if (i == 3) label.MainPage.Items.Add(new BarcodeItem { Id = "b", Symbology = Symbology.Ean13, Content = "ABC", X = 2, Y = 20 });
        }), async (state, _, page) =>
        {
            state.Platform = () => new PrintersUiTests.FakePlatform();
            page.ChooseLabel(null);
            Settle(page);
            Click(page.PrintButton);
            await page.Running;
            Assert.Contains("Etikett 3 „Blatt 3“: ", _notices[^1].Text, StringComparison.Ordinal);
        }, new PrinterDefinition("q", "Büro", PrinterKind.System, "Warteschlange"));
    }

    [Fact]
    public void Verbindungsabbruch_beim_zweiten_haelt_an_und_nennt_den_Stand()
    {
        using var printer = new ResettingPrinter(reset: true, good: 1);
        var store = new GlobalVariableStore(_temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        WithPage(AllLabelsTests.Three((label, _) =>
        {
            label.Variables.Add(new GlobalVariableReference { Name = "Serie" });
            label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "SN{Serie}", FontHeightMm = 3 });
        }), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            Click(page.PrintButton);
            await page.Running;
            Assert.Equal(NoticeKind.Error, _notices[^1].Kind);
            Assert.StartsWith("1 von 3 Etiketten der Datei gesendet. Etikett 2 „Blatt 2“: ", _notices[^1].Text, StringComparison.Ordinal);
            Assert.Equal("502", store.Load().Single().Value);
            Assert.False(page.IsBusy);
        }, printer.Definition);
    }

    [Fact]
    public void Hinweise_stehen_je_Meldung_einmal_vor_und_nach_dem_Druck()
    {
        var printer = new PrinterDefinition("datei", "Ablage", PrinterKind.File, Target) { LoadedMedia = new LoadedMedia { WidthMm = 100, LengthMm = 50, Media = MediaType.Gap } };
        WithPage(AllLabelsTests.Three((label, i) => { if (i == 3) label.Setup.WidthMm = 80; }), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            // Etikett 2 und 3 sind 80 mm breit: ein Hinweis
            Assert.True(page.DpiNotice.IsVisible);
            Assert.Single(page.DpiText.Text!.Split(Environment.NewLine));
            await PrintAsync(page, Target);
            Assert.Equal(NoticeKind.Warning, _notices[^1].Kind);
            Assert.Equal(2, _notices[^1].Text.Split(Environment.NewLine).Length);
        }, printer);
    }

    // ================= Speichern =================

    [Fact]
    public void Druckdaten_und_PDF_enthalten_alle_Etiketten()
    {
        WithPage(AllLabelsTests.Three(), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            var zpl = _temp.File("alle.zpl");
            await page.SaveZplToAsync(zpl);
            Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], AllLabelsTests.Pages(File.ReadAllText(zpl)));
            Assert.Equal((NoticeKind.Success, $"3 Etikett(en) als ZPL in „{zpl}“ gespeichert."), _notices[^1]);

            var pdf = _temp.File("alle.pdf");
            await page.SavePdfToAsync(pdf);
            Assert.Equal(3, Core.Rendering.Images.LabelImages.Read(File.ReadAllBytes(pdf), "alle.pdf", 1).PageCount);
        });
    }

    [Fact]
    public void Datei_Drucker_fuer_PDF_druckt_nicht_alle_sondern_nennt_den_Weg()
    {
        var printer = new PrinterDefinition("pdf", "PDF", PrinterKind.File, _temp.File("aus.pdf")) { Language = PrinterLanguage.Raster };
        WithPage(AllLabelsTests.Three(), (_, _, page) =>
        {
            Assert.True(page.PrintButton.IsEnabled);
            page.ChooseLabel(null);
            Settle(page);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.SaveZplButton.IsEnabled);
            Assert.True(page.SavePdfButton.IsEnabled);
            Assert.StartsWith("„PDF“ schreibt ein PDF", page.DpiText.Text, StringComparison.Ordinal);
            return Task.CompletedTask;
        }, printer);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Gemerkter_Zaehler_mit_Startwert_vergibt_keine_Nummer_zweimal(bool saved, bool asks)
    {
        // Gespeichert reicht die Kette den Wert aus der Datei daneben weiter, ungespeichert (z. B. ein importiertes PDF) nur im Speicher
        var document = LabelValidator.Normalize(AllLabelsTests.Three((label, _) =>
        {
            label.Variables.Add(new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true, PromptForStart = asks });
            label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "SN{Serie}", FontHeightMm = 3 });
        }));
        var path = _temp.File("serie.plakette");
        LabelFile.Save(document, path);
        WithPage(saved ? null : document, async (state, _, page) =>
        {
            if (saved) Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            if (asks) Assert.Equal(3, Assert.Single(page.Cards).Labels.Count);
            page.ShowLabel(2);
            Assert.Equal("102", page.PreviewValues!.Values["Serie"]);
            Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], AllLabelsTests.Pages(await PrintAsync(page, Target)));

            if (!asks) return;
            page.Cards[0].StartBox!.Value = 500;
            Settle(page);
            Assert.Equal("502", page.PreviewValues!.Values["Serie"]);
            Assert.Equal(["Seite 1 SN500", "Seite 2 SN501", "Seite 3 SN502"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
        });
    }

    /// <summary>Drei Etiketten mit dem gemerkten Zähler „Serie“ (Startwert 100, fragt danach); <paramref name="change"/> stellt ihn je Etikett anders ein.</summary>
    private static LabelDocument Remembered(Action<CounterVariable, int> change) => LabelValidator.Normalize(AllLabelsTests.Three((label, i) =>
    {
        AllLabelsCommandTests.Asked(label);
        change((CounterVariable)label.Variables[0], i);
    }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fragen_nur_spaetere_Etiketten_nach_dem_Startwert_zaehlt_der_gemerkte_Zaehler_weiter(bool saved)
    {
        var document = Remembered((counter, i) => counter.PromptForStart = i > 1);
        var path = _temp.File("serie.plakette");
        LabelFile.Save(document, path);
        WithPage(saved ? null : document, async (state, _, page) =>
        {
            if (saved) Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            // Das erste Etikett gibt den Anfang vor und fragt nicht: Eine Karte hätte keine Wirkung
            Assert.Empty(page.Cards);
            page.ShowLabel(2);
            Assert.Equal("102", page.PreviewValues!.Values["Serie"]);
            Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
            if (!saved) return;
            Settle(page);
            Assert.Equal(["Seite 1 SN103", "Seite 2 SN104", "Seite 3 SN105"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
            Assert.Equal("106", DynamicValues.Read(path)["Serie"].Value);

            // Ein einzelnes Etikett fragt weiterhin
            page.ChooseLabel(1);
            Settle(page);
            Assert.Equal("Serie", Assert.Single(page.Cards).Name);
        });
    }

    [Fact]
    public void Andere_Beschreibung_oder_anderer_Startwert_trennt_gemerkte_Zaehler_nicht()
    {
        var path = _temp.File("serie.plakette");
        LabelFile.Save(Remembered((counter, i) =>
        {
            counter.Description = "Nummer auf Blatt " + i;
            counter.Start = 100 * i;
        }), path);
        WithPage(null, async (state, _, page) =>
        {
            Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            // Eine Karte für die ganze Folge: Zwei Startwerte für einen Merkwert gibt es nicht
            var card = Assert.Single(page.Cards);
            Assert.Equal([0, 1, 2], card.Labels.Order());
            Assert.Equal(100, card.Start);
            page.ShowLabel(2);
            Assert.Equal("102", page.PreviewValues!.Values["Serie"]);
            Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], AllLabelsTests.Pages(await PrintAsync(page, Target)));

            card.StartBox!.Value = 500;
            page.QuantityBox.Value = 2;
            Settle(page);
            Assert.Equal(["Seite 1 SN500", "Seite 1 SN501", "Seite 2 SN502", "Seite 2 SN503", "Seite 3 SN504", "Seite 3 SN505"],
                AllLabelsTests.Pages(await PrintAsync(page, Target)));
            Assert.Equal("506", DynamicValues.Read(path)["Serie"].Value);
        });
    }

    [Theory]
    [InlineData(CounterMode.Numeric, "500", "Seite 1 SN500", "Seite 2 SN501", "Seite 3 SN502")]
    [InlineData(CounterMode.Smart, "SN098", "Seite 1 SN098", "Seite 2 SN099", "Seite 3 SN100")]
    public void Fragt_nur_das_erste_Etikett_gilt_sein_Startwert_fuer_die_ganze_Folge(CounterMode mode, string start, params string[] expected)
    {
        var path = _temp.File("serie.plakette");
        var document = Remembered((counter, i) => (counter.Mode, counter.StartText, counter.PromptForStart, counter.Description) = (mode, mode == CounterMode.Smart ? "SN007" : null, i == 1, "Blatt " + i));
        if (mode == CounterMode.Smart) document.Labels.ForEach(l => ((TextItem)l.MainPage.Items[1]).Content = "{Serie}");
        LabelFile.Save(document, path);
        WithPage(null, async (state, _, page) =>
        {
            Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            var card = Assert.Single(page.Cards);
            if (mode == CounterMode.Smart) card.TextBox!.Text = start;
            else card.StartBox!.Value = decimal.Parse(start, System.Globalization.CultureInfo.InvariantCulture);
            Settle(page);
            Assert.Equal(expected, AllLabelsTests.Pages(await PrintAsync(page, Target)));
            // Danach einzeln: Etikett 2 fragt nicht und zählt hinter der Folge weiter
            page.ChooseLabel(1);
            Settle(page);
            Assert.Empty(page.Cards);
            Assert.Equal([mode == CounterMode.Smart ? "Seite 2 SN101" : "Seite 2 SN503"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
        });
    }

    [Fact]
    public void Verschieden_zaehlende_gemerkte_Zaehler_sperren_Alle_und_drucken_einzeln()
    {
        var path = _temp.File("serie.plakette");
        LabelFile.Save(Remembered((counter, i) => (counter.PromptForStart, counter.Step) = (false, i == 3 ? 10 : 1)), path);
        WithPage(null, async (state, _, page) =>
        {
            Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            var error = Assert.Single(page.GeneralErrors);
            Assert.Contains("in Etikett 3 „Blatt 3“ zählt er aber anders als in Etikett 1 „Blatt 1“: Schrittweite.", error, StringComparison.Ordinal);
            Assert.Contains("Wählen Sie ein einzelnes Etikett", error, StringComparison.Ordinal);
            Assert.Equal([false, false, false], new[] { page.PrintButton, page.SaveZplButton, page.SavePdfButton }.Select(b => b.IsEnabled));
            // Auch nicht über einen Aufruf am Knopf vorbei
            await page.PrintAsync();
            await page.SaveZplToAsync(Target);
            await page.SavePdfToAsync(_temp.File("aus.pdf"));
            Assert.False(File.Exists(Target));
            Assert.False(File.Exists(_temp.File("aus.pdf")));
            Assert.Empty(DynamicValues.Read(path));

            var printed = new List<string>();
            foreach (int label in new[] { 0, 2, 1 })
            {
                page.ChooseLabel(label);
                Settle(page);
                Assert.Empty(page.GeneralErrors);
                printed.AddRange(AllLabelsTests.Pages(await PrintAsync(page, Target)));
            }
            Assert.Equal(["Seite 1 SN100", "Seite 3 SN101", "Seite 2 SN111"], printed);
        });
    }

    [Fact]
    public void Ein_gewoehnlicher_Zaehler_gleichen_Namens_hat_seine_eigene_Karte()
    {
        WithPage(Remembered((counter, i) => counter.RememberLastValue = i > 1), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            Assert.Equal(["0", "1,2"], page.Cards.Select(c => string.Join(',', c.Labels.Order())));
            page.Cards[1].StartBox!.Value = 500;
            Settle(page);
            Assert.Equal(["Seite 1 SN100", "Seite 2 SN500", "Seite 3 SN501"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
        });
    }

    [Fact]
    public void Gemischte_gemerkte_Zaehler_zaehlen_auch_beim_Speichern_als_ZPL_und_PDF()
    {
        var path = _temp.File("serie.plakette");
        LabelFile.Save(Remembered((counter, i) => (counter.PromptForStart, counter.Description) = (i == 2, "Blatt " + i)), path);
        WithPage(null, async (state, _, page) =>
        {
            Assert.True(state.OpenFile(path));
            page.ChooseLabel(null);
            Settle(page);
            await page.SaveZplToAsync(Target);
            Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], AllLabelsTests.Pages(File.ReadAllText(Target)));
            await page.SavePdfToAsync(_temp.File("aus.pdf"));
            Assert.Equal("106", DynamicValues.Read(path)["Serie"].Value);
        });
    }

    [Fact]
    public void Globaler_Zaehler_zaehlt_unter_verschiedenen_Namen_und_Ausgaben_weiter()
    {
        var store = new GlobalVariableStore(_temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        WithPage(AllLabelsTests.Three((label, i) =>
        {
            label.Variables.Add(new GlobalVariableReference { Name = "Nr" + i, GlobalName = "Serie", Description = "Blatt " + i, Prefix = i == 2 ? "SN" : null });
            label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = i == 2 ? "{Nr2}" : $"SN{{Nr{i}}}", FontHeightMm = 3 });
        }), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            page.ShowLabel(2);
            Assert.Equal("502", page.PreviewValues!.Values["Nr3"]);
            Assert.Equal(["Seite 1 SN500", "Seite 2 SN501", "Seite 3 SN502"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
            Assert.Equal("503", store.Load().Single().Value);
        });
    }

    [Fact]
    public void Gemerkter_Zaehler_ueber_Text_zaehlt_vom_eingegebenen_Startwert_weiter()
    {
        WithPage(AllLabelsTests.Three((label, _) =>
        {
            label.Variables.Add(new CounterVariable { Name = "Serie", Mode = CounterMode.Smart, StartText = "SN007", RememberLastValue = true, PromptForStart = true });
            label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "{Serie}", FontHeightMm = 3 });
        }), async (_, _, page) =>
        {
            page.ChooseLabel(null);
            Settle(page);
            Assert.Single(page.Cards).TextBox!.Text = "SN098";
            Settle(page);
            Assert.Equal(["Seite 1 SN098", "Seite 2 SN099", "Seite 3 SN100"], AllLabelsTests.Pages(await PrintAsync(page, Target)));
        });
    }

    [Fact]
    public void Gruppe_mit_PDF_Drucker_druckt_nicht_alle()
    {
        WithPage(AllLabelsTests.Three(), (state, _, page) =>
        {
            var pdf = new PrinterDefinition("pdf", "PDF", PrinterKind.File, _temp.File("aus.pdf")) { Language = PrinterLanguage.Raster };
            state.UpdateSettings(s => s with { Printers = [.. s.Printers, pdf] });
            page.ChooseLabel(null);
            Settle(page);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.Contains("„PDF“ schreibt ein PDF", page.DpiText.Text, StringComparison.Ordinal);
            return Task.CompletedTask;
        }, new PrinterDefinition("gruppe", "Gruppe", PrinterKind.Group, "") { Members = ["pdf"] });
    }

    // ================= Darstellung =================

    [Fact]
    public void Datei_mit_einem_Etikett_sieht_aus_wie_bisher()
    {
        WithPage(null, (_, _, page) =>
        {
            Assert.False(page.LabelField.IsVisible);
            Assert.False(page.AllLabels);
            Assert.StartsWith("Etikett 1 von ", page.PositionText.Text, StringComparison.Ordinal);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("zh-Hans")]
    public void Bei_800_x_600_ist_nichts_abgeschnitten(string language)
    {
        SmallWindowUiTests.WithWindow(language, 800, 600, (state, window) =>
        {
            state.ReplaceDocument(AllLabelsTests.Three((label, i) =>
            {
                label.Name = "Versandschein mit einem sehr langen Namen, der in kein Feld passt (Seite " + i + ")";
                label.Variables.Add(new PromptVariable { Name = "Ort", DefaultValue = "Ort " + i });
            }), edited: false);
            foreach (var mode in new[] { ViewMode.Full, ViewMode.Simple })
            {
                state.UpdateSettings(s => s with { ViewMode = mode });
                var page = (PrintPage)window.PageFor("drucken");
                SmallWindowUiTests.Show(window, "drucken");
                page.ChooseLabel(null);
                SmallWindowUiTests.Show(window, "drucken");
                Assert.True(page.LabelField.IsEffectivelyVisible);
                Assert.Empty(SmallWindowUiTests.CutOff(window, page));
            }
        });
    }
}
