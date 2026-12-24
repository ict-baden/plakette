// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Tests.Printing;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;
using Plakette.UI.Print;

namespace Plakette.Tests.Ui;

/// <summary>
/// Karte eines Zählers mit „Letzten Wert merken“ und abgefragtem Startwert auf der Seite Drucken: Sie zeigt die nächste Nummer, jeder
/// Druck zählt fort, und eine eingegebene Nummer gilt für einen Druck.
/// </summary>
[Collection(Production.ProductionCollection.Name)]
public sealed class NextNumberUiTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 8, 30, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Path => _temp.File("serie.plakette");

    private string Target => _temp.File("aus.zpl");

    private string? Remembered => DynamicValues.Read(Path).GetValueOrDefault("Serie")?.Value;

    /// <summary>Öffnet eine Datei mit drei Etiketten und dem Zähler „Serie“ (Startwert 100); nicht gespeichert, wenn <paramref name="saved"/> false ist.</summary>
    private void WithPage(Func<AppState, PrintPage, Task> test, Action<CounterVariable, int>? change = null, bool saved = true, PrinterDefinition? printer = null,
        Action<LabelDocument>? prepare = null) => UiSession.Run(async () =>
    {
        var document = LabelValidator.Normalize(AllLabelsTests.Three((label, i) =>
        {
            AllLabelsCommandTests.Asked(label);
            change?.Invoke((CounterVariable)label.Variables[0], i);
        }));
        prepare?.Invoke(document);
        using var state = AppState.OpenDemo(strict: false);
        printer ??= new PrinterDefinition("datei", "Ablage", PrinterKind.File, Target);
        state.UpdateSettings(s => s with { Printers = [printer], DefaultPrinterId = printer.Id, CheckPrinterStatus = false });
        if (saved)
        {
            LabelFile.Save(document, Path);
            Assert.True(state.OpenFile(Path));
        }
        else state.ReplaceDocument(document, edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        try
        {
            var page = (PrintPage)window.PageFor("drucken");
            page.Clock = new FixedClock(Now);
            window.ShowPage("drucken");
            Dispatcher.UIThread.RunJobs();
            await test(state, page);
        }
        finally
        {
            window.CloseDiscarding();
        }
    });

    private static void Choose(PrintPage page, int? label)
    {
        page.ChooseLabel(label);
        Dispatcher.UIThread.RunJobs();
    }

    private static InputCard Card(PrintPage page) => Assert.Single(page.Cards);

    private static void Enter(PrintPage page, long number)
    {
        Card(page).StartBox!.Value = number;
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Druckt und nennt die Nummern („100,101“); „-“ = nichts gedruckt.</summary>
    private async Task<string> PrintAsync(PrintPage page, Func<Task>? print = null)
    {
        File.Delete(Target);
        await (print ?? page.PrintAsync)();
        Dispatcher.UIThread.RunJobs();
        return File.Exists(Target) ? Numbers(File.ReadAllText(Target)) : "-";
    }

    private static string Numbers(string zpl) => string.Join(',', AllLabelsTests.Pages(zpl).Select(p => p[(p.IndexOf("SN", StringComparison.Ordinal) + 2)..]));

    // ================= Fortzählen =================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Jeder_Druck_ohne_Aenderung_zaehlt_fort_einzeln_und_fuer_alle(bool saved)
    {
        WithPage(async (state, page) =>
        {
            Assert.Equal(100, Card(page).Start);
            Assert.Equal("100", await PrintAsync(page));
            Assert.Equal(101, Card(page).Start);
            Assert.Equal("101", page.PreviewValues!.Values["Serie"]);
            Assert.Equal("101", await PrintAsync(page));
            Choose(page, null);
            Assert.Equal(102, Card(page).Start);
            Assert.Equal("102,103,104", await PrintAsync(page));
            Assert.Equal("105,106,107", await PrintAsync(page));
            Choose(page, 2);
            Assert.Equal(108, Card(page).Start);
            Assert.Equal("108", await PrintAsync(page));
            Assert.Equal(saved ? "109" : null, Remembered);

            // Auch nach dem Wechsel des Reiters und nach dem ersten Speichern
            var tab = state.ActiveTab;
            state.NewTab();
            Dispatcher.UIThread.RunJobs();
            state.SwitchTab(tab);
            Assert.True(state.SaveTo(Path));
            Choose(page, 0);
            Assert.Equal(109, Card(page).Start);
            Assert.Equal("109", await PrintAsync(page));
            Assert.Equal("110", Remembered);
            Assert.Empty(tab.Counters.Snapshot());

            // Neu geöffnet steht die nächste Nummer da, nicht der eingestellte Startwert
            Assert.True(state.OpenFile(Path));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(110, Card(page).Start);
        }, saved: saved);
    }

    [Fact]
    public void Vor_dem_Speichern_gedruckte_Nummern_gelten_auch_nach_dem_Speichern_und_Oeffnen()
    {
        WithPage(async (state, page) =>
        {
            Assert.Equal("100", await PrintAsync(page));
            // Ein Formular der noch nicht gespeicherten Datei zählt mit der Seite, auch neu geöffnet
            async Task<string> Form()
            {
                var (session, _, printing) = Forms.FormTest.Session(state.Document, services: s => Plakette.UI.Forms.FormAppServices.For(state) with { Printing = s.Printing, Clock = s.Clock });
                await Forms.FormTest.Run(session, Forms.FormTest.A(Core.Forms.FormActionTypes.OpenLabel, [("label", "l1")],
                    Forms.FormTest.A(Core.Forms.FormActionTypes.PrintLabel, ("quantityMode", "fixed"), ("quantity", "1"))));
                return Numbers(((Forms.TestPrinting)printing).Text(0));
            }
            Assert.Equal("101", await Form());
            Assert.Equal("102", await Form());
            page.RefreshNow();
            Assert.Equal("103", await PrintAsync(page));
            Assert.Null(Remembered);

            Assert.True(state.SaveTo(Path));
            Assert.Equal("104", Remembered);
            Assert.True(state.OpenFile(Path));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(104, Card(page).Start);
            Assert.Equal("104", await PrintAsync(page));
        }, saved: false);
    }

    [Theory]
    [InlineData("555", "555")]
    [InlineData("50", "101")]
    public void Beim_Speichern_ueber_eine_andere_Datei_gilt_der_hoehere_Stand(string there, string next)
    {
        WithPage(async (state, page) =>
        {
            DynamicValues.Write(Path, new Dictionary<string, RememberedValue> { ["Serie"] = new(there, 0, Now) });
            Assert.Equal("100", await PrintAsync(page));
            Assert.True(state.SaveTo(Path));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(next, Remembered);
            Assert.Equal(next, await PrintAsync(page));
        }, saved: false);
    }

    [Fact]
    public void Wird_die_Datei_waehrend_des_Drucks_gespeichert_zaehlt_sie_nach_dem_Druck_weiter()
    {
        WithPage(async (state, page) =>
        {
            var previous = page.CreatePrintService;
            page.CreatePrintService = clock => new Saving(previous(clock), () => Assert.True(state.SaveTo(Path)));
            Assert.Equal("100", await PrintAsync(page));
            page.CreatePrintService = previous;
            Assert.Equal("101", Remembered);
            Assert.Equal("101", await PrintAsync(page));
        }, saved: false);
    }

    /// <summary>Jemand speichert, während der Druck läuft.</summary>
    private sealed class Saving(IPrintService inner, Action save) : IPrintService
    {
        public async Task<PrintResult> PrintAsync(PrintJob job, PrinterDefinition printer, CancellationToken ct)
        {
            Dispatcher.UIThread.Invoke(save);
            return await inner.PrintAsync(job, printer, ct);
        }
    }

    [Fact]
    public void Nach_dem_Ende_des_Zaehlers_hilft_der_eingeschaltete_Neubeginn()
    {
        WithPage(async (state, page) =>
        {
            page.QuantityBox.Value = 3;
            Assert.Equal("100,101,102", await PrintAsync(page));
            page.QuantityBox.Value = 1;
            Assert.Equal("-", await PrintAsync(page));
            Assert.Equal(103, Card(page).Start);
            ((CounterVariable)state.Document.Labels[0].Variables[0]).RolloverAtLimits = true;
            state.MarkEdited();
            Dispatcher.UIThread.RunJobs();
            page.RefreshNow();
            Assert.Equal(100, Card(page).Start);
            Assert.Equal("100", await PrintAsync(page));
            // Ein Nachdruck der letzten Nummer vor dem Neubeginn lässt die Folge, wo sie ist
            Assert.Equal("101", await PrintAsync(page));
        }, (counter, _) => (counter.Minimum, counter.Maximum) = ("100", "102"));
    }

    [Fact]
    public void Die_Karte_steht_beim_ersten_Etikett_das_den_Zaehler_druckt()
    {
        WithPage(async (state, page) =>
        {
            Choose(page, null);
            Enter(page, 700);
            Assert.Equal("700,701", string.Join(',', (await PrintAsync(page)).Split(',').Skip(1)));
            // Wird er im ersten eingesetzt, beginnt die Folge dort
            state.Document.Labels[0].MainPage.Items.OfType<TextItem>().Last().Content = "SN{Serie}";
            state.MarkEdited();
            page.RefreshNow();
            Enter(page, 800);
            Assert.Equal("800,801,802", await PrintAsync(page));
        }, (counter, i) => counter.Description = "Nummer " + i, prepare: d => d.Labels[0].MainPage.Items.OfType<TextItem>().Last().Content = "SN0");
    }

    [Fact]
    public void Zaehler_ueber_Text_zaehlt_fort_und_nimmt_einen_Nachdruck_an()
    {
        WithPage(async (_, page) =>
        {
            Assert.Equal("098", await PrintAsync(page));
            Assert.Equal("099", await PrintAsync(page));
            Assert.Equal("SN100", Card(page).TextBox!.Text);
            Card(page).TextBox!.Text = "SN098";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("098", await PrintAsync(page));
            Assert.Equal("SN100", Card(page).TextBox!.Text);
            Assert.Equal("100", await PrintAsync(page));
        }, (counter, _) => (counter.Mode, counter.StartText, counter.Suffix, counter.Prefix) = (CounterMode.Smart, "SN098", null, null), printer: null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Jeder_Wert_gilt_fuer_zwei_Etiketten_auch_ueber_mehrere_Drucke(bool saved)
    {
        WithPage(async (_, page) =>
        {
            var printed = new List<string>();
            for (int i = 0; i < 5; i++) printed.Add(await PrintAsync(page));
            Assert.Equal(["100", "100", "101", "101", "102"], printed);
        }, (counter, _) => counter.RepeatEach = 2, saved);
    }

    [Fact]
    public void Ein_Druck_auf_einem_anderen_Weg_zaehlt_mit()
    {
        WithPage(async (_, page) =>
        {
            Assert.Equal("100", await PrintAsync(page));
            DynamicValues.Write(Path, new Dictionary<string, RememberedValue> { ["Serie"] = new("200", 0, Now) });
            Assert.Equal("200", await PrintAsync(page));
            Assert.Equal(201, Card(page).Start);
        });
    }

    [Fact]
    public void Gewoehnlicher_Zaehler_beginnt_jeden_Druck_mit_dem_Wert_der_Karte()
    {
        WithPage(async (_, page) =>
        {
            Assert.Equal("100", await PrintAsync(page));
            Assert.Equal("100", await PrintAsync(page));
            Enter(page, 7);
            Assert.Equal("7", await PrintAsync(page));
            Assert.Equal("7", await PrintAsync(page));
            Choose(page, null);
            Assert.Equal("7,7,7", await PrintAsync(page));
            Assert.Null(Remembered);
        }, (counter, _) => counter.RememberLastValue = false);
    }

    [Fact]
    public void Ohne_Abfrage_zaehlt_auch_eine_nicht_gespeicherte_Datei_fort()
    {
        WithPage(async (_, page) =>
        {
            Assert.Empty(page.Cards);
            Assert.Equal("100", await PrintAsync(page));
            Choose(page, null);
            Assert.Equal("101,102,103", await PrintAsync(page));
            Assert.Equal("104,105,106", await PrintAsync(page));
        }, (counter, _) => counter.PromptForStart = false, saved: false);
    }

    [Fact]
    public void Druckprotokoll_nennt_die_Nummer_mit_der_jeder_Druck_begann()
    {
        var previous = ProductionMonitor.Current;
        var monitor = new ProductionMonitor(new ProductionSettings { LogFolder = _temp.File("protokoll") }, new FixedClock(Now), "anna", "PC1");
        ProductionMonitor.Use(monitor);
        try
        {
            WithPage(async (_, page) =>
            {
                await PrintAsync(page);
                await PrintAsync(page);
                Enter(page, 100);
                await PrintAsync(page);
                Choose(page, null);
                await PrintAsync(page);
            });
            Assert.Equal([100, 101, 100, 102, 103, 104], monitor.Log.Read().Select(e => e.CounterStarts!["Serie"]));
        }
        finally
        {
            ProductionMonitor.Use(previous);
        }
    }

    // ================= Eingegebene Nummer =================

    [Theory]
    [InlineData(1, 101, "101", 106)]
    [InlineData(1, 105, "105,106,107", 108)]
    [InlineData(1, 500, "500", 501)]
    [InlineData(-1, 99, "99", 94)]
    [InlineData(-1, 95, "95,94,93", 92)]
    public void Eine_eingegebene_Nummer_gilt_fuer_einen_Druck(int step, long entered, string printed, long next)
    {
        // Nach 6 Etiketten ist 106 (abwärts 94) frei; ein Nachdruck setzt den Zähler nicht zurück, außer er reicht darüber hinaus
        WithPage(async (_, page) =>
        {
            page.QuantityBox.Value = 6;
            await PrintAsync(page);
            page.QuantityBox.Value = printed.Split(',').Length;
            Enter(page, entered);
            Assert.Equal(printed.Split(',')[0], page.PreviewValues!.Values["Serie"]);
            Assert.Equal(printed, await PrintAsync(page));
            Assert.Equal(next, Card(page).Start);
            Assert.Equal(next.ToString(CultureInfo.InvariantCulture), Remembered);
            page.QuantityBox.Value = 1;
            Assert.Equal(next.ToString(CultureInfo.InvariantCulture), await PrintAsync(page));
        }, (counter, _) => counter.Step = step);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nachdruck_aller_Etiketten_setzt_den_Zaehler_nicht_zurueck(bool saved)
    {
        WithPage(async (_, page) =>
        {
            Choose(page, null);
            Assert.Equal("100,101,102", await PrintAsync(page));
            Assert.Equal("103,104,105", await PrintAsync(page));
            Enter(page, 101);
            Assert.Equal("101,102,103", await PrintAsync(page));
            Assert.Equal(106, Card(page).Start);
            Enter(page, 105);
            Assert.Equal("105,106,107", await PrintAsync(page));
            Assert.Equal("108,109,110", await PrintAsync(page));
        }, saved: saved);
    }

    [Fact]
    public void Eingegebener_Startwert_uebersteht_eine_Aenderung_im_Designer_auch_wenn_er_der_eingestellte_ist()
    {
        WithPage(async (state, page) =>
        {
            Assert.Equal("100", await PrintAsync(page));
            Enter(page, 100);
            state.Document.Labels[0].Variables.Add(new PromptVariable { Name = "Ort" });
            state.MarkEdited();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, page.Cards.Count);
            Assert.Equal(100, page.Cards[0].Start);
            Assert.Equal("100", await PrintAsync(page));
            Assert.Equal(101, page.Cards[0].Start);
        });
    }

    [Fact]
    public void Gespeicherte_Werte_enthalten_die_gezeigte_Nummer_und_gelten_geladen_als_Eingabe()
    {
        WithPage(async (_, page) =>
        {
            await PrintAsync(page);
            var values = _temp.File("werte.plakette-values");
            await page.SaveValuesToAsync(values);
            Assert.Contains("101", File.ReadAllText(values), StringComparison.Ordinal);
            Assert.Equal("101", await PrintAsync(page));
            Assert.Equal(1, await page.LoadValuesFromAsync(values));
            Assert.Equal("101", await PrintAsync(page));
            Assert.Equal("102", await PrintAsync(page));
        });
    }

    // ================= Vorschau, Speichern, Testdruck =================

    [Fact]
    public void Vorschau_verbraucht_nichts_Speichern_zaehlt_wie_ein_Druck()
    {
        WithPage(async (_, page) =>
        {
            page.ShowLabel(0);
            page.RefreshNow();
            Assert.Null(Remembered);
            Assert.Equal("100", await PrintAsync(page, () => page.SaveZplToAsync(Target)));
            Assert.Equal(101, Card(page).Start);
            await page.SavePdfToAsync(_temp.File("aus.pdf"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(102, Card(page).Start);
            Choose(page, null);
            Assert.Equal("102,103,104", await PrintAsync(page, () => page.SaveZplToAsync(Target)));
            await page.SavePdfToAsync(_temp.File("aus.pdf"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(108, Card(page).Start);
            // Eine eingegebene Nummer ist mit dem Speichern verbraucht
            Enter(page, 100);
            Assert.Equal("100,101,102", await PrintAsync(page, () => page.SaveZplToAsync(Target)));
            Assert.Equal("108", Remembered);
            Assert.Equal(108, Card(page).Start);
        });
    }

    [Fact]
    public void Testdruck_nimmt_die_naechste_Nummer_und_laesst_die_Eingabe_stehen()
    {
        WithPage(async (_, page) =>
        {
            Assert.Equal("100", await PrintAsync(page));
            Enter(page, 500);
            Assert.Equal("101", await PrintAsync(page, page.TestPrintAsync));
            Assert.Equal("102", Remembered);
            Assert.Equal(500, Card(page).Start);
            Assert.Equal("500", await PrintAsync(page));
            Assert.Equal("501", await PrintAsync(page, page.TestPrintAsync));
            Assert.Equal(502, Card(page).Start);
        });
    }

    // ================= Fehler und Abbruch =================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ohne_Senden_bleiben_Nummer_und_Eingabe(bool all)
    {
        using var away = new UnreachablePrinter();
        WithPage(async (_, page) =>
        {
            if (all) Choose(page, null);
            await PrintAsync(page);
            Assert.Equal(100, Card(page).Start);
            Enter(page, 500);
            await PrintAsync(page);
            Assert.Equal(500, Card(page).Start);
            Assert.Null(Remembered);
        }, printer: away.Definition);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(500)]
    public void Nach_unklarem_Ausgang_gelten_die_Nummern_als_vergeben(int? entered)
    {
        using var printer = new ResettingPrinter(reset: true);
        WithPage(async (_, page) =>
        {
            page.QuantityBox.Value = 2;
            if (entered is { } number) Enter(page, number);
            await PrintAsync(page);
            Assert.Equal((entered ?? 100) + 2, Card(page).Start);
            Assert.False(Card(page).IsEntered);
        }, printer: printer.Definition);
    }

    [Theory]
    [InlineData(SendState.NotSent, 500, null)]
    [InlineData(SendState.Unclear, 501, "501")]
    public void Abbruch_verbraucht_die_Nummer_nur_nach_dem_Beginn_des_Sendens(SendState state, long shown, string? remembered)
    {
        WithPage(async (_, page) =>
        {
            page.CreatePrintService = _ => new Canceling(page, state);
            Enter(page, 500);
            await PrintAsync(page);
            Assert.Equal(shown, Card(page).Start);
            Assert.Equal(remembered, Remembered);
        });
    }

    [Theory]
    [InlineData(1, 502)]
    [InlineData(0, 501)]
    public void Alle_Etiketten_Halt_beim_unklaren_Etikett_zaehlt_hinter_ihm_weiter(int good, long next)
    {
        using var printer = new ResettingPrinter(reset: true, good: good);
        WithPage(async (_, page) =>
        {
            Choose(page, null);
            Enter(page, 500);
            await PrintAsync(page);
            Assert.Equal(next, Card(page).Start);
            Assert.Equal(next.ToString(CultureInfo.InvariantCulture), Remembered);
        }, printer: printer.Definition);
    }

    [Fact]
    public void Eingabe_bleibt_wenn_die_Folge_vor_ihrem_Etikett_anhaelt()
    {
        // Etikett 1 zählt gewöhnlich, der gemerkte Zähler beginnt mit Etikett 2; der Drucker bricht schon beim ersten ab
        using var printer = new ResettingPrinter(reset: true);
        WithPage(async (_, page) =>
        {
            Choose(page, null);
            page.Cards[1].StartBox!.Value = 500;
            Dispatcher.UIThread.RunJobs();
            await PrintAsync(page);
            Assert.Equal([100, 500], page.Cards.Select(c => c.Start));
            Assert.Null(Remembered);
        }, (counter, i) => counter.RememberLastValue = i > 1, printer: printer.Definition);
    }

    // ================= Grenzen und Rücksetzen =================

    [Fact]
    public void Am_Maximum_druckt_die_Seite_nicht_noch_einmal_dieselben_Nummern()
    {
        WithPage(async (_, page) =>
        {
            page.QuantityBox.Value = 3;
            Assert.Equal("100,101,102", await PrintAsync(page));
            Assert.Contains("das Maximum 102", Card(page).ErrorText, StringComparison.Ordinal);
            Assert.False(page.PrintButton.IsEnabled);
            // Ein Nachdruck bleibt möglich
            page.QuantityBox.Value = 1;
            Enter(page, 101);
            Assert.Equal("101", await PrintAsync(page));
            Assert.False(page.PrintButton.IsEnabled);
        }, (counter, _) => counter.Maximum = "102");
    }

    [Fact]
    public void Neubeginn_mit_dem_Datum_zeigt_wieder_den_Startwert()
    {
        WithPage(async (_, page) =>
        {
            Assert.Equal("100", await PrintAsync(page));
            page.Clock = new FixedClock(Now.AddDays(1));
            page.RefreshNow();
            Assert.Equal(100, Card(page).Start);
            Assert.False(Card(page).IsEntered);
            Assert.Equal("100", await PrintAsync(page));
            Assert.Equal("101", await PrintAsync(page));
        }, (counter, _) => counter.DateReset = new CounterDateReset());
    }

    [Fact]
    public void Gemerkter_Wert_einer_anderen_Zaehlart_sperrt_die_Karte_nicht()
    {
        DynamicValues.Write(Path, new Dictionary<string, RememberedValue> { ["Serie"] = new("AB7", 0, Now) });
        WithPage(async (_, page) =>
        {
            Assert.Equal(100, Card(page).Start);
            Assert.Equal("100", await PrintAsync(page));
            Assert.Equal("101", await PrintAsync(page));
        });
    }

    /// <summary>Der Benutzer bricht während des Druckens ab, vor oder nach dem Beginn des Sendens.</summary>
    private sealed class Canceling(PrintPage page, SendState state) : IPrintService
    {
        public Task<PrintResult> PrintAsync(PrintJob job, PrinterDefinition printer, CancellationToken ct)
        {
            Dispatcher.UIThread.Invoke(() => page.CancelButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)));
            throw state == SendState.NotSent ? new OperationCanceledException(ct) : new SendCanceledException(null, ct);
        }
    }
}
