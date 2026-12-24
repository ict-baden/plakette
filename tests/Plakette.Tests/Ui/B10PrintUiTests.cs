// SPDX-License-Identifier: MIT
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>B10: Druckdialog (Mengenart, Sätze, übersprungene Etiketten, Store/Recall, Rückfragen, Vorschau) und Etiketteinstellungen im Designer.</summary>
public sealed class B10PrintUiTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 8, 30, 0, TimeSpan.FromHours(1));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static LabelDocument CounterLabel()
    {
        var doc = new LabelDocument { Setup = { WidthMm = 40, HeightMm = 20 } };
        doc.Variables.Add(new PromptVariable { Name = "Name", DefaultValue = "Muster" });
        doc.Variables.Add(new CounterVariable { Name = "Nr", Start = 1, Maximum = "30" });
        doc.Items.Add(new TextItem { Id = "t", Content = "{Name} {Nr}", X = 2, Y = 2, FontHeightMm = 3 });
        return doc;
    }

    private static void WithPrintPage(LabelDocument document, string output, Func<AppState, PrintPage, Task> test)
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { Printers = [new PrinterDefinition("datei", "Ablage", PrinterKind.File, output)], DefaultPrinterId = "datei" });
            state.ReplaceDocument(document, edited: false);
            var window = new MainWindow(state);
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
                PrintPage.JobConfirm = null;
            }
        });
    }

    [Fact]
    public void Unbegrenzt_druckt_bis_zur_Zaehlergrenze_und_zeigt_den_Hinweis()
    {
        using var temp = new TempFolder();
        var output = temp.File("u.zpl");
        WithPrintPage(CounterLabel(), output, async (state, page) =>
        {
            page.SetQuantityMode(QuantityMode.Unlimited);
            Assert.Equal(30, page.EffectiveQuantity);
            Assert.True(page.JobControls.QuantityNote.IsVisible);
            Click(page.PrintButton);
            await page.Running;
            string zpl = File.ReadAllText(output, Encoding.UTF8);
            Assert.Contains("Muster 30", zpl, StringComparison.Ordinal);
            Assert.Equal(30, zpl.Split("^XA").Length - 1);
        });
    }

    [Fact]
    public void Seiten_Saetze_und_uebersprungene_Etiketten_mit_Seitenvorschau()
    {
        using var temp = new TempFolder();
        var output = temp.File("s.zpl");
        var doc = CounterLabel();
        doc.Setup.Layout = new PageLayoutSettings { Columns = 3, Rows = 2 };
        WithPrintPage(doc, output, async (state, page) =>
        {
            Assert.True(page.JobControls.Pages.IsVisible);
            page.JobControls.Pages.Value = 2;
            page.JobControls.Skipped.Value = 1;
            page.SetQuantityMode(QuantityMode.Pages);
            // 2 Seiten × 6 Plätze − 1 übersprungen = 11 Etiketten
            Assert.Equal(11, page.EffectiveQuantity);
            Assert.Equal(2, page.PreviewCount);
            Assert.StartsWith("Seite 1 von 2", page.PositionText.Text, StringComparison.Ordinal);
            Assert.NotNull(page.PreviewImage.Source);
            Click(page.PrintButton);
            await page.Running;
            string zpl = File.ReadAllText(output, Encoding.UTF8);
            Assert.Contains("Muster 11", zpl, StringComparison.Ordinal);
            Assert.DoesNotContain("Muster 12", zpl, StringComparison.Ordinal);

            page.SetQuantityMode(QuantityMode.Labels);
            page.QuantityBox.Value = 2;
            page.JobControls.Sets.Value = 2;
            page.RefreshNow();
            Click(page.PrintButton);
            await page.Running;
            Assert.Equal(2, File.ReadAllText(output, Encoding.UTF8).Split("Muster 1^FS").Length - 1);
        });
    }

    [Fact]
    public void Einstellungen_nur_fuer_diesen_Auftrag_und_Testdruck()
    {
        using var temp = new TempFolder();
        var output = temp.File("t.zpl");
        var doc = CounterLabel();
        WithPrintPage(doc, output, async (state, page) =>
        {
            page.JobControls.Darkness.Value = 22;
            page.JobControls.Mode.SelectedIndex = 3;
            page.Cards[0].TextBox!.Text = "Eingabe";
            page.QuantityBox.Value = 5;
            page.RefreshNow();
            await page.TestPrintAsync();
            string zpl = File.ReadAllText(output, Encoding.UTF8);
            Assert.StartsWith("~SD22", zpl, StringComparison.Ordinal);
            Assert.Contains("^MMC", zpl, StringComparison.Ordinal);
            // Testdruck: ein Etikett mit den Anfangswerten
            Assert.Equal(1, zpl.Split("^XA").Length - 1);
            Assert.Contains("Muster 1", zpl, StringComparison.Ordinal);
            Assert.Null(doc.Setup.Darkness);
        });
    }

    [Fact]
    public void Store_und_Recall_mit_Rueckfrage_bei_Flash()
    {
        using var temp = new TempFolder();
        var output = temp.File("store.zpl");
        WithPrintPage(CounterLabel(), output, async (state, page) =>
        {
            var asked = new List<string>();
            PrintPage.JobConfirm = (_, title, _) => { asked.Add(title); return Task.FromResult(false); };
            page.JobControls.Storage.SelectedIndex = 1;
            page.JobControls.FormatName.Text = "kunde";
            await page.StoreAsync();
            Assert.Single(asked);
            Assert.False(File.Exists(output));

            PrintPage.JobConfirm = (_, _, _) => Task.FromResult(true);
            await page.StoreAsync();
            Assert.Contains("^DFE:KUNDE.ZPL^FS", File.ReadAllText(output, Encoding.UTF8), StringComparison.Ordinal);

            page.JobControls.Recall.IsChecked = true;
            page.RefreshNow();
            Click(page.PrintButton);
            await page.Running;
            Assert.StartsWith("^XA\n^XFE:KUNDE.ZPL^FS", File.ReadAllText(output, Encoding.UTF8), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Eigene_Befehle_einer_fremden_Datei_brauchen_eine_Bestaetigung()
    {
        using var temp = new TempFolder();
        var output = temp.File("c.zpl");
        var doc = CounterLabel();
        doc.Setup.ZplBefore = new CustomCode { Code = "^MD5" };
        WithPrintPage(doc, output, async (state, page) =>
        {
            int asked = 0;
            PrintPage.JobConfirm = (_, _, text) => { asked++; Assert.Contains("^MD5", text, StringComparison.Ordinal); return Task.FromResult(asked > 1); };
            Click(page.PrintButton);
            await page.Running;
            Assert.False(File.Exists(output));
            Click(page.PrintButton);
            await page.Running;
            Assert.Contains("^MD5", File.ReadAllText(output, Encoding.UTF8), StringComparison.Ordinal);
            // Bestätigt: kein weiteres Nachfragen für dieselben Befehle
            Click(page.PrintButton);
            await page.Running;
            Assert.Equal(2, asked);
        });
    }

    [Fact]
    public void Werte_laden_und_speichern()
    {
        using var temp = new TempFolder();
        var output = temp.File("v.zpl");
        WithPrintPage(CounterLabel(), output, async (state, page) =>
        {
            var values = temp.File("werte.values");
            File.WriteAllText(values, "Name=Aus Datei\nAnders=1\n");
            // Zusammenführung B10/B13: eine Umsetzung der Druckwerte (Export/PrintValues)
            Assert.Equal(1, await page.LoadValuesFromAsync(values));
            Assert.Equal("Aus Datei", page.Cards[0].TextBox!.Text);
            var saved = temp.File("gespeichert.values");
            await page.SaveValuesToAsync(saved);
            Assert.Equal("Name=Aus Datei\n", File.ReadAllText(saved));
        });
    }

    [Fact]
    public void Andere_Seite_und_anderes_Etikett_der_Datei()
    {
        using var temp = new TempFolder();
        var output = temp.File("p.zpl");
        var doc = CounterLabel();
        doc.PrimaryLabel.Pages.Add(new LabelPage { Id = "r", Side = PageSide.Back, Items = [new TextItem { Id = "h", Content = "Hinten", FontHeightMm = 3 }] });
        doc.Setup.Print.Duplex = DuplexMode.Duplex;
        var second = new LabelDefinition { Id = "zwei", Name = "Zweites" };
        second.MainPage.Items.Add(new TextItem { Id = "z", Content = "Zwei", FontHeightMm = 3 });
        doc.Labels.Add(second);
        WithPrintPage(doc, output, async (state, page) =>
        {
            Assert.True(page.JobControls.Part.IsVisible);
            page.JobControls.Part.SelectedIndex = 1;
            page.RefreshNow();
            Assert.Equal(PreviewPart.Back, page.SelectedPart);
            Assert.NotNull(page.PreviewImage.Source);
            Assert.Empty(page.GeneralErrors);
            Assert.True(page.PrintButton.IsEnabled);
            Click(page.PrintButton);
            await page.Running;
            Assert.Contains("Hinten", File.ReadAllText(output, Encoding.UTF8), StringComparison.Ordinal);

            // Zuerst „Alle Etiketten“, darunter die einzelnen
            page.JobControls.Label.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            page.RefreshNow();
            Assert.Empty(page.Cards);
            Click(page.PrintButton);
            await page.Running;
            Assert.Contains("^FDZwei^FS", File.ReadAllText(output, Encoding.UTF8), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Gebundener_Drucker_wird_vorgewaehlt()
    {
        UiSession.Run(async () =>
        {
            using var temp = new TempFolder();
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with
            {
                Printers = [new PrinterDefinition("a", "Erster", PrinterKind.File, temp.File("a.zpl")), new PrinterDefinition("b", "Zweiter", PrinterKind.File, temp.File("b.zpl"))],
                DefaultPrinterId = "a",
            });
            var doc = CounterLabel();
            doc.Setup.Printer = new PrinterBinding { PrinterName = "zweiter" };
            state.ReplaceDocument(doc, edited: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                var page = (PrintPage)window.PageFor("drucken");
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("b", page.SelectedPrinter?.Id);
                await Task.CompletedTask;
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Designer_zeigt_die_Druckeinstellungen_des_Etiketts_und_des_Objekts()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var doc = CounterLabel();
            doc.Items.Add(new RfidTagItem { Id = "r", Fields = [new RfidDataField { Data = "3000" }] });
            state.ReplaceDocument(doc, edited: false);
            var session = new DesignerSession(state);
            var panel = new PropertyPanel(session);
            Assert.NotNull(panel.Field<CheckField>(Core.Resources.JobStrings.Job_Ui_CutterEnabled));
            Assert.NotNull(panel.Field<CheckField>(Core.Resources.JobStrings.Job_Ui_IdenticalAsCopies));
            panel.Field<CheckField>(Core.Resources.JobStrings.Job_Ui_CutterEnabled)!.CheckBox.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(state.Document.Setup.Cutter);

            session.Select(["t"]);
            panel.Rebuild();
            Assert.NotNull(panel.Field<CheckField>(Core.Resources.JobStrings.Job_Ui_ReadAndPrint));
            session.Select(["r"]);
            panel.Rebuild();
            Assert.Contains(panel.Fields, f => f is ChoiceField<RfidLockAction>);
            return Task.CompletedTask;
        });
    }
}
