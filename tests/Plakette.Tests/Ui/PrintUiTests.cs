// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// Seite Drucken ohne Bildschirm (Spezifikation §9.3, §11 „Drucken in Datei-Drucker“): Datei-Drucker nur im eigenen
/// Temp-Ordner, nie ein echter Drucker.
/// </summary>
public sealed class PrintUiTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 8, 30, 0, TimeSpan.FromHours(1));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>50 × 25 mm mit Pflichteingabe „Name“ und Zähler „Nr“ (3 Stellen) in einem Text.</summary>
    private static LabelDocument CounterLabel()
    {
        var doc = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        doc.Variables.Add(new PromptVariable { Name = "Name", Prompt = "Name des Kunden", Required = true, DefaultValue = "Muster" });
        doc.Variables.Add(new CounterVariable { Name = "Nr", Digits = 3 });
        doc.Items.Add(new TextItem { Name = "Zeile", Content = "{Name} {Nr}", X = 2, Y = 2 });
        return doc;
    }

    /// <summary>
    /// Öffnet das Hauptfenster mit <paramref name="document"/> und einem Datei-Drucker nach <paramref name="output"/>
    /// (null = ohne Drucker), zeigt die Seite Drucken und führt <paramref name="test"/> aus.
    /// </summary>
    private static void WithPrintPage(LabelDocument document, string? output, Func<AppState, MainWindow, PrintPage, Task> test, int printerDpi = 203)
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with
            {
                Printers = output is null ? [] : [new PrinterDefinition("datei", "Ablage", PrinterKind.File, output, printerDpi)],
                DefaultPrinterId = output is null ? null : "datei",
            });
            state.ReplaceDocument(document, edited: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                var page = (PrintPage)window.PageFor("drucken");
                page.Clock = new FixedClock(Now);
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                await test(state, window, page);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Bild_neben_der_gespeicherten_Datei_wird_gedruckt()
    {
        using var dir = new TempFolder();
        Printing.LabelPictureFolderTests.WithPictures(dir);
        WithPrintPage(new LabelDocument(), dir.File("aus.zpl"), async (state, window, page) =>
        {
            Assert.True(state.OpenFile(dir.File("bilder.plakette")));
            Settle(page);
            Assert.False(page.HasErrors);
            await page.PrintAsync();
            Assert.Contains("^GF", File.ReadAllText(dir.File("aus.zpl")), StringComparison.Ordinal);
        });
    }

    /// <summary>Tippt <paramref name="text"/> in das Textfeld eines Zahlenfelds und bestätigt mit der Eingabetaste.</summary>
    private static void TypeInto(NumericUpDown box, string text)
    {
        var input = box.GetVisualDescendants().OfType<TextBox>().First();
        input.Focus();
        input.Text = text;
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
    }

    private static void Settle(PrintPage page)
    {
        Dispatcher.UIThread.RunJobs();
        page.RefreshNow();
    }

    private static string Expected(LabelDocument doc, int quantity, int copies, Dictionary<string, string> prompts, Dictionary<string, long>? starts = null) =>
        ZplWriter.WriteJob(new PrintJob(doc, quantity, copies, prompts, starts ?? new Dictionary<string, long>()), new FixedClock(Now));

    // ---------- Drucken in Datei-Drucker (§11) ----------

    [Fact]
    public void Drucken_in_Datei_Drucker_schreibt_den_ganzen_Auftrag()
    {
        using var temp = new TempFolder();
        var output = temp.File("auftrag.zpl");
        var doc = CounterLabel();
        WithPrintPage(doc, output, async (state, window, page) =>
        {
            var card = Assert.Single(page.Cards);
            Assert.Equal("Name des Kunden", card.Header);
            Assert.Equal("Muster", card.TextBox!.Text);
            card.TextBox.Text = "Grüße ^~\\";
            page.QuantityBox.Value = 2;
            page.CopiesBox.Value = 3;
            Settle(page);
            Assert.Equal("Ablage", page.SelectedPrinter?.Name);
            Assert.True(page.PrintButton.IsEnabled);
            Assert.Equal("Insgesamt 6 Etikett(en): 2 × 3 Kopie(n)", page.SummaryText.Text);

            Click(page.PrintButton);
            await page.Running;

            var written = File.ReadAllText(output, Encoding.UTF8);
            Assert.Equal(Expected(doc, 2, 3, new() { ["Name"] = "Grüße ^~\\" }), written);
            Assert.Contains("^FDGrüße \\5E\\7E\\5C 001^FS", written);
            Assert.Contains("^FDGrüße \\5E\\7E\\5C 002^FS", written);
            Assert.Equal(2, written.Split("^PQ3,0,1,Y").Length - 1);
            Assert.True(window.InfoBar.IsVisible);
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_Saved, 6, output), window.InfoText.Text);
            Assert.False(page.IsBusy);
            Assert.True(page.PrintButton.IsEnabled);
            Assert.False(page.CancelButton.IsVisible);
        });
    }

    [Fact]
    public void Nach_unklarem_Ausgang_bleiben_Seriennummern_verbraucht()
    {
        using var temp = new TempFolder();
        using var printer = new ResettingPrinter(reset: true);
        using var away = new UnreachablePrinter();
        var store = new GlobalVariableStore(temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        var doc = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        doc.Variables.Add(new GlobalVariableReference { Name = "Serie" });
        doc.Items.Add(new TextItem { Name = "Zeile", Content = "SN{Serie}", X = 2, Y = 2 });
        WithPrintPage(doc, null, async (state, window, page) =>
        {
            foreach (var (target, expected) in new[] { (away.Definition, "500"), (printer.Definition, "502") })
            {
                state.UpdateSettings(s => s with { GlobalVariablesPath = store.Path, CheckPrinterStatus = false, Printers = [target], DefaultPrinterId = target.Id });
                page.QuantityBox.Value = 2;
                Settle(page);
                Assert.Equal(target.Id, page.SelectedPrinter?.Id);
                Click(page.PrintButton);
                await page.Running;
                Assert.Equal(expected, store.Load().Single().Value);
            }
            Assert.Contains("SN501", printer.Received, StringComparison.Ordinal);
            Assert.Contains("ist unklar", window.InfoText.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Datenfehler_verhindern_den_Druck_und_es_wird_nichts_geschrieben()
    {
        using var temp = new TempFolder();
        var output = temp.File("auftrag.zpl");
        WithPrintPage(CounterLabel(), output, async (state, window, page) =>
        {
            var card = Assert.Single(page.Cards);
            card.TextBox!.Text = "   ";
            Settle(page);
            Assert.NotEqual("", card.ErrorText);
            Assert.Empty(page.GeneralErrors);
            Assert.True(page.HasErrors);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.SaveZplButton.IsEnabled);

            // Auch ohne Knopf (z. B. Tastatur) wird nichts gedruckt oder gespeichert
            await page.PrintAsync();
            Assert.False(File.Exists(output));
            Assert.Equal(PrintStrings.Print_Page_FixErrors, window.InfoText.Text);
            var zpl = temp.File("datei.zpl");
            await page.SaveZplToAsync(zpl);
            Assert.False(File.Exists(zpl));
            Assert.Empty(temp.FileNames());

            card.TextBox.Text = "Anna";
            Settle(page);
            Assert.Equal("", card.ErrorText);
            Assert.True(page.PrintButton.IsEnabled);
        });
    }

    [Fact]
    public void Datei_Drucker_und_Als_ZPL_speichern_schreiben_nie_in_eine_Etikettdatei()
    {
        // Ein Datei-Drucker aus älteren Einstellungen zeigt auf das offene Etikett selbst: Drucken lehnt ab, das Etikett bleibt
        using var temp = new TempFolder();
        var label = temp.File("offen.plakette");
        WithPrintPage(CounterLabel(), label, async (state, window, page) =>
        {
            Assert.True(state.SaveTo(label));
            var before = await File.ReadAllBytesAsync(label);
            Settle(page);
            Assert.False(page.HasErrors);

            await page.PrintAsync();
            Assert.Equal(before, await File.ReadAllBytesAsync(label));
            Assert.Contains(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_File_TargetIsLabelFile, label), window.InfoText.Text, StringComparison.Ordinal);

            // „Als ZPL speichern“ in eine Etikettdatei: abgelehnt, nichts geschrieben
            var other = temp.File("anderes.PLAKETTE");
            await page.SaveZplToAsync(other);
            Assert.False(File.Exists(other));
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_File_TargetIsLabelFile, other), window.InfoText.Text);
            Assert.Equal(before, await File.ReadAllBytesAsync(label));
            Assert.Equal(["offen.plakette"], temp.FileNames());
        });
    }

    [Fact]
    public void Fehler_eines_anderen_Etiketts_beim_Speichern_kommen_in_die_Liste_und_nichts_wird_geschrieben()
    {
        // Etikett 1 ist ein gültiger EAN-8-Inhalt (7 Ziffern), bei Etikett 2 stimmt die Prüfziffer der 8 Ziffern nicht
        using var temp = new TempFolder();
        var doc = new LabelDocument { Setup = { WidthMm = 60, HeightMm = 30 } };
        doc.Variables.Add(new CounterVariable { Name = "Nr", Start = 1234567, Step = 9000000 });
        doc.Items.Add(new BarcodeItem { Name = "Code", Symbology = Symbology.Ean8, Content = "{Nr}", X = 2, Y = 2 });
        WithPrintPage(doc, temp.File("drucker.zpl"), async (state, window, page) =>
        {
            page.QuantityBox.Value = 2;
            Settle(page);
            Assert.False(page.HasErrors); // gezeigt wird Etikett 1 (gültig)

            var zpl = temp.File("datei.zpl");
            await page.SaveZplToAsync(zpl);
            Assert.False(File.Exists(zpl));
            var error = Assert.Single(page.GeneralErrors);
            Assert.Contains("Code", error);
            Assert.True(page.ErrorCard.IsVisible);
            Assert.StartsWith("Es wurde nichts gespeichert:", window.InfoText.Text);
            Assert.False(page.PrintButton.IsEnabled);
        });
    }

    [Fact]
    public void Fehler_eines_anderen_Etiketts_beim_Drucken_kommen_in_die_Liste_und_sperren_den_Druck()
    {
        // Wie beim Speichern: Etikett 1 gültig, Etikett 2 mit falscher EAN-8-Prüfziffer
        using var temp = new TempFolder();
        var output = temp.File("drucker.zpl");
        var doc = new LabelDocument { Setup = { WidthMm = 60, HeightMm = 30 } };
        doc.Variables.Add(new CounterVariable { Name = "Nr", Start = 1234567, Step = 9000000 });
        doc.Items.Add(new BarcodeItem { Name = "Code", Symbology = Symbology.Ean8, Content = "{Nr}", X = 2, Y = 2 });
        WithPrintPage(doc, output, async (state, window, page) =>
        {
            page.QuantityBox.Value = 2;
            Settle(page);
            Assert.False(page.HasErrors);
            Assert.True(page.PrintButton.IsEnabled);

            Click(page.PrintButton);
            await page.Running;
            Assert.False(File.Exists(output));
            var error = Assert.Single(page.GeneralErrors);
            Assert.Contains("Code", error);
            Assert.True(page.ErrorCard.IsVisible);
            Assert.StartsWith("Es wurde nichts gedruckt:", window.InfoText.Text);
            Assert.False(page.IsBusy);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.SaveZplButton.IsEnabled);

            // Eine Eingabe später gilt wieder die Prüfung der Vorschau
            page.QuantityBox.Value = 1;
            Settle(page);
            Assert.Empty(page.GeneralErrors);
            Assert.True(page.PrintButton.IsEnabled);
        });
    }

    [Fact]
    public void Scheitert_nur_das_Senden_bleibt_die_Liste_leer()
    {
        // Datei-Drucker in einen Ordner, den es nicht gibt: der Druck scheitert, die Daten sind in Ordnung
        using var temp = new TempFolder();
        var output = Path.Combine(temp.File("fehlt"), "auftrag.zpl");
        WithPrintPage(CounterLabel(), output, async (state, window, page) =>
        {
            Settle(page);
            Click(page.PrintButton);
            await page.Running;
            Assert.False(File.Exists(output));
            Assert.Empty(page.GeneralErrors);
            Assert.False(page.HasErrors);
            Assert.StartsWith("Drucken auf „Ablage“ ist gescheitert:", window.InfoText.Text);
            Assert.True(page.PrintButton.IsEnabled);
        });
    }

    [Fact]
    public void Alle_fehlerhaften_Objekte_stehen_in_der_Liste()
    {
        var doc = new LabelDocument { Setup = { WidthMm = 80, HeightMm = 50 } };
        doc.Items.Add(new TextItem { Name = "Kopf", Content = "{Unbekannt}", X = 2, Y = 2 });
        doc.Items.Add(new BarcodeItem { Name = "EAN-A", Symbology = Symbology.Ean8, Content = "abc", X = 2, Y = 10 });
        doc.Items.Add(new BarcodeItem { Name = "EAN-B", Symbology = Symbology.Ean8, Content = "xyz", X = 2, Y = 28 });
        using var temp = new TempFolder();
        WithPrintPage(doc, temp.File("x.zpl"), (state, window, page) =>
        {
            Settle(page);
            Assert.Contains(page.GeneralErrors, e => e.Contains("EAN-A", StringComparison.Ordinal));
            Assert.Contains(page.GeneralErrors, e => e.Contains("EAN-B", StringComparison.Ordinal));
            Assert.Contains(page.GeneralErrors, e => e.Contains("Unbekannt", StringComparison.Ordinal));
            Assert.Equal(page.GeneralErrors.Count, page.ErrorList.ItemCount);
            Assert.False(page.PrintButton.IsEnabled);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Vorschau_folgt_der_Uhr_und_der_Druck_verwendet_den_Zeitpunkt_der_Vorschau()
    {
        using var temp = new TempFolder();
        var output = temp.File("zeit.zpl");
        var doc = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        doc.Variables.Add(new DateTimeVariable { Name = "Zeit", Format = "HH:mm" });
        doc.Items.Add(new TextItem { Content = "Um {Zeit}", X = 2, Y = 2 });
        WithPrintPage(doc, output, async (state, window, page) =>
        {
            Assert.Equal("08:30", page.PreviewValues!.Values["Zeit"]);

            // Die Seite bleibt offen, die Zeit läuft weiter: die Vorschau zieht nach, ohne Eingabe
            page.Clock = new FixedClock(Now.AddMinutes(7));
            page.RefreshIfTimeChanged();
            Assert.Equal("08:37", page.PreviewValues!.Values["Zeit"]);

            Click(page.PrintButton);
            await page.Running;
            Assert.Contains("^FDUm 08:37^FS", File.ReadAllText(output, Encoding.UTF8));
        });
    }

    [Fact]
    public void Als_ZPL_speichern_schreibt_den_Auftrag_auch_ohne_Drucker()
    {
        using var temp = new TempFolder();
        var doc = CounterLabel();
        WithPrintPage(doc, null, async (state, window, page) =>
        {
            Assert.True(page.NoPrinterNotice.IsVisible);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.True(page.SaveZplButton.IsEnabled);
            page.QuantityBox.Value = 3;
            Settle(page);

            var zpl = temp.File("export.zpl");
            await page.SaveZplToAsync(zpl);
            Assert.Equal(Expected(doc, 3, 1, new() { ["Name"] = "Muster" }), File.ReadAllText(zpl, Encoding.UTF8));
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_Saved, 3, zpl), window.InfoText.Text);
        });
    }

    // ---------- Karten ----------

    [Fact]
    public void Validierung_steht_an_der_jeweiligen_Karte_und_Objektfehler_in_der_Liste()
    {
        var doc = new LabelDocument { Setup = { WidthMm = 80, HeightMm = 40 } };
        doc.Variables.Add(new PromptVariable { Name = "Kurz", MaxLength = 3, DefaultValue = "abc" });
        doc.Variables.Add(new PromptVariable { Name = "Ziffern", Allowed = AllowedCharacters.Digits, DefaultValue = "1234567" });
        doc.Variables.Add(new PromptVariable { Name = "Wort", Allowed = AllowedCharacters.Alphanumeric, Required = true, DefaultValue = "Gut" });
        doc.Variables.Add(new DateTimeVariable { Name = "Datum" });
        doc.Items.Add(new TextItem { Name = "Text", Content = "{Kurz} {Wort} {Datum}", X = 2, Y = 2 });
        doc.Items.Add(new BarcodeItem { Name = "EAN", Symbology = Symbology.Ean8, Content = "{Ziffern}", X = 2, Y = 12 });
        using var temp = new TempFolder();
        WithPrintPage(doc, temp.File("x.zpl"), (state, window, page) =>
        {
            // Datum/Uhrzeit hat keine Karte
            Assert.Equal(["Kurz", "Ziffern", "Wort"], page.Cards.Select(c => c.Name));
            Assert.Contains("höchstens 3 Zeichen", page.Cards[0].Card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.False(page.HasErrors);
            Assert.Equal("27.11.2026", page.PreviewValues!.Values["Datum"]);

            page.Cards[0].TextBox!.Text = "abcd";
            page.Cards[1].TextBox!.Text = "12x";
            page.Cards[2].TextBox!.Text = "";
            Settle(page);
            Assert.NotEqual("", page.Cards[0].ErrorText);
            Assert.NotEqual("", page.Cards[1].ErrorText);
            Assert.NotEqual("", page.Cards[2].ErrorText);
            Assert.NotEqual(page.Cards[0].ErrorText, page.Cards[1].ErrorText);
            // Der Barcode-Fehler gehört zum Objekt, nicht zur Karte: Liste
            Assert.Contains(page.GeneralErrors, e => e.Contains("EAN", StringComparison.Ordinal));
            Assert.False(page.PrintButton.IsEnabled);

            page.Cards[0].TextBox!.Text = "xyz";
            page.Cards[1].TextBox!.Text = "1234565"; // EAN-8 ohne Prüfziffer
            page.Cards[2].TextBox!.Text = "Straße";
            Settle(page);
            Assert.All(page.Cards, c => Assert.Equal("", c.ErrorText));
            Assert.Empty(page.GeneralErrors);
            Assert.False(page.ErrorCard.IsVisible);
            Assert.True(page.PrintButton.IsEnabled);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Zaehler_mit_abgefragtem_Start_hat_eine_Karte_und_wirkt_in_Vorschau_und_Druck()
    {
        using var temp = new TempFolder();
        var output = temp.File("start.zpl");
        var doc = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        doc.Variables.Add(new CounterVariable { Name = "Lauf", Start = 1, Step = 2, PromptForStart = true, Description = "Laufnummer" });
        doc.Items.Add(new TextItem { Content = "Nr. {Lauf}", X = 2, Y = 2 });
        WithPrintPage(doc, output, async (state, window, page) =>
        {
            var card = Assert.Single(page.Cards);
            Assert.Equal("Startwert des Zählers Lauf", card.Header);
            Assert.Equal(1L, card.Start);
            card.StartBox!.Value = 10;
            page.QuantityBox.Value = 3;
            Settle(page);
            page.ShowLabel(2);
            Assert.Equal("14", page.PreviewValues!.Values["Lauf"]);

            card.StartBox.Value = null;
            Settle(page);
            Assert.Equal(PrintStrings.Print_Page_StartInvalid, card.ErrorText);
            Assert.False(page.PrintButton.IsEnabled);

            card.StartBox.Value = -3;
            Settle(page);
            Assert.Equal("", card.ErrorText);
            Click(page.PrintButton);
            await page.Running;
            Assert.Equal(Expected(doc, 3, 1, new(), new() { ["Lauf"] = -3 }), File.ReadAllText(output, Encoding.UTF8));
            Assert.Contains("^FDNr. 1^FS", File.ReadAllText(output, Encoding.UTF8));
        });
    }

    [Fact]
    public void Eingaben_bleiben_beim_selben_Etikett_und_beginnen_bei_einem_neuen_von_vorn()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("x.zpl"), (state, window, page) =>
        {
            page.Cards[0].TextBox!.Text = "Bernd";
            // Änderung im Designer (Variable dazu): Karten neu, Eingabe bleibt
            state.Document.Variables.Add(new PromptVariable { Name = "Ort", DefaultValue = "Baden" });
            state.MarkEdited();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["Name", "Ort"], page.Cards.Select(c => c.Name));
            Assert.Equal("Bernd", page.Cards[0].TextBox!.Text);
            Assert.Equal("Baden", page.Cards[1].TextBox!.Text);

            // Rückgängig im Designer (anderes Objekt, ungespeichert): Eingabe bleibt
            state.ReplaceDocument(CounterLabel(), edited: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Bernd", Assert.Single(page.Cards).TextBox!.Text);

            // Neues Etikett: keine Karten mehr
            state.NewDocument();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(page.Cards);
            Assert.True(page.NoInputsText.IsVisible);

            // Ein anderes Etikett mit „Name“: Standardwert statt der alten Eingabe
            state.ReplaceDocument(CounterLabel(), edited: false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Muster", Assert.Single(page.Cards).TextBox!.Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Eingaben_bleiben_beim_ersten_Speichern_und_beim_Speichern_unter()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("x.zpl"), (state, window, page) =>
        {
            page.QuantityBox.Value = 5;
            Settle(page);
            page.Cards[0].TextBox!.Text = "Bernd";
            page.ShowLabel(3);
            Assert.Null(state.DocumentPath);

            // Erstes Speichern des unbenannten Etiketts: neuer Pfad, dasselbe Etikett
            Assert.True(state.SaveTo(temp.File("etikett.plakette")));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Bernd", Assert.Single(page.Cards).TextBox!.Text);
            Assert.True(page.Cards[0].IsModified);
            Assert.Equal(3, page.PreviewIndex);

            // „Speichern unter“ einen anderen Namen: ebenso
            Assert.True(state.SaveTo(temp.File("kopie.plakette")));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Bernd", Assert.Single(page.Cards).TextBox!.Text);
            Assert.Equal(3, page.PreviewIndex);
            Assert.Equal(("Bernd", "004"), (page.PreviewValues!.Values["Name"], page.PreviewValues.Values["Nr"]));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Nur_Objektfehler_werden_nach_dem_Druck_noch_einmal_erzeugt()
    {
        string Fmt(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
        Assert.True(PrintPage.IsObjectFailure(Fmt(PrintStrings.Print_Service_NotPrinted, "Barcode „Nr“: zu lang")));
        // Größengrenze des ganzen Auftrags: die Meldung genügt, der riesige Auftrag wird nicht noch einmal erzeugt
        Assert.False(PrintPage.IsObjectFailure(Fmt(PrintStrings.Print_Service_NotPrinted, Fmt(PrintStrings.Print_Zpl_JobTooLarge, 512))));
        // Senden gescheitert
        Assert.False(PrintPage.IsObjectFailure(Fmt(PrintStrings.Print_Service_Failed, "Ablage", "Zugriff verweigert")));
    }

    // ---------- Menge, Kopien, Blättern ----------

    [Fact]
    public void Menge_und_Kopien_haben_die_Grenzen_der_Spezifikation()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("x.zpl"), (state, window, page) =>
        {
            Assert.Equal(1m, page.QuantityBox.Minimum);
            Assert.Equal(ZplWriter.MaxQuantity, (int)page.QuantityBox.Maximum);
            Assert.Equal(1m, page.CopiesBox.Minimum);
            Assert.Equal(ZplWriter.MaxCopies, (int)page.CopiesBox.Maximum);

            page.QuantityBox.Value = 99999;
            page.CopiesBox.Value = 999;
            Settle(page);
            Assert.Equal((99999, 999), (page.Quantity, page.Copies));
            Assert.False(page.AmountError.IsVisible);
            Assert.True(page.PrintButton.IsEnabled);

            // Darüber oder darunter getippt: ungültig (nicht still begrenzt), kein Druck
            TypeInto(page.QuantityBox, "123456");
            Settle(page);
            Assert.Equal((null, 999), (page.Quantity, page.Copies));
            Assert.True(page.AmountError.IsVisible);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.SaveZplButton.IsEnabled);

            // Beim Verlassen setzt das Feld auf den letzten gültigen Wert zurück – mit Meldung
            TypeInto(page.CopiesBox, "-5");
            Settle(page);
            Assert.Equal((99999, null), (page.Quantity, page.Copies));
            Assert.Equal("Menge: „123456“ ist nicht gültig – zurückgesetzt auf 99999.", window.InfoText.Text);
            Assert.True(page.AmountError.IsVisible);
            Assert.False(page.PrintButton.IsEnabled);
            page.PrinterBox.Focus();
            Settle(page);
            Assert.Equal((99999, 999), (page.Quantity, page.Copies));
            Assert.Equal("Kopien je Etikett: „-5“ ist nicht gültig – zurückgesetzt auf 999.", window.InfoText.Text);
            Assert.False(page.AmountError.IsVisible);
            Assert.True(page.PrintButton.IsEnabled);
            Assert.Equal("Insgesamt 99899001 Etikett(en): 99999 × 999 Kopie(n)", page.SummaryText.Text);

            // Darüber oder darunter gesetzt (ohne Begrenzung durch das Feld): Fehler an den Feldern, nie gedruckt
            page.QuantityBox.Value = 100000;
            page.CopiesBox.Value = 0;
            Settle(page);
            Assert.Equal((null, null), (page.Quantity, page.Copies));
            Assert.True(page.AmountError.IsVisible);
            Assert.Contains("1 bis 99999", page.AmountError.Text);
            Assert.Contains("1 bis 999 ein", page.AmountError.Text);
            Assert.True(page.HasErrors);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.SaveZplButton.IsEnabled);

            page.QuantityBox.Value = null;
            page.CopiesBox.Value = 2.5m;
            Settle(page);
            Assert.Null(page.Quantity);
            Assert.Null(page.Copies);
            Assert.True(page.AmountError.IsVisible);
            Assert.Contains("1 bis 99999", page.AmountError.Text);
            Assert.Contains("1 bis 999 ein", page.AmountError.Text);
            Assert.False(page.PrintButton.IsEnabled);
            Assert.False(page.SaveZplButton.IsEnabled);
            Assert.Equal("", page.SummaryText.Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Getippte_Mengen_gelten_mit_Tausendertrennzeichen_und_unlesbarer_Text_sperrt_den_Druck()
    {
        using var temp = new TempFolder();
        var output = temp.File("menge.zpl");
        WithPrintPage(CounterLabel(), output, async (state, window, page) =>
        {
            page.QuantityBox.Value = 5;
            Settle(page);

            // Deutsches Tausendertrennzeichen: 1000 Etiketten, nicht der alte Wert
            TypeInto(page.QuantityBox, "1.000");
            Settle(page);
            Assert.Equal(1000, page.Quantity);
            Assert.False(page.AmountError.IsVisible);

            // Unlesbar oder zu groß: Fehler am Feld, Drucken und Speichern gesperrt – der alte Wert gilt nicht still weiter
            // Tausendertrennzeichen an falscher Stelle: nicht still 15 bzw. 100, sondern ungültig
            foreach (var text in new[] { "12abc", "1,000", "1.5", "1.0.0", "10.00", "100000" })
            {
                TypeInto(page.QuantityBox, text);
                Settle(page);
                Assert.Null(page.Quantity);
                Assert.True(page.AmountError.IsVisible);
                Assert.Contains("1 bis 99999", page.AmountError.Text);
                Assert.False(page.PrintButton.IsEnabled);
                Assert.False(page.SaveZplButton.IsEnabled);
            }
            // Auch ein Druck ohne Knopf druckt nichts
            await page.PrintAsync();
            Assert.False(File.Exists(output));

            // Verlassen: zurück auf 1000, mit Meldung; dann wird genau das gedruckt
            page.CopiesBox.Focus();
            Settle(page);
            Assert.Equal("1000", page.QuantityBox.Text);
            Assert.Equal("Menge: „100000“ ist nicht gültig – zurückgesetzt auf 1000.", window.InfoText.Text);
            Assert.Equal(1000, page.Quantity);
            Assert.True(page.PrintButton.IsEnabled);
            Click(page.PrintButton);
            await page.Running;
            Assert.Equal(Expected(CounterLabel(), 1000, 1, new() { ["Name"] = "Muster" }), File.ReadAllText(output, Encoding.UTF8));
        });
    }

    [Fact]
    public void Unlesbarer_Startwert_steht_als_Fehler_an_der_Karte()
    {
        using var temp = new TempFolder();
        var doc = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        doc.Variables.Add(new CounterVariable { Name = "Lauf", Start = 1, PromptForStart = true });
        doc.Items.Add(new TextItem { Content = "Nr. {Lauf}", X = 2, Y = 2 });
        WithPrintPage(doc, temp.File("x.zpl"), (state, window, page) =>
        {
            var card = Assert.Single(page.Cards);
            TypeInto(card.StartBox!, "2.000");
            Settle(page);
            Assert.Equal(2000L, card.Start);
            Assert.Equal("2000", page.PreviewValues!.Values["Lauf"]);

            foreach (var text in new[] { "2.5", "1.0.0" })
            {
                TypeInto(card.StartBox!, text);
                Settle(page);
                Assert.Null(card.Start);
                Assert.Equal(PrintStrings.Print_Page_StartInvalid, card.ErrorText);
                Assert.False(page.PrintButton.IsEnabled);
            }

            TypeInto(card.StartBox!, "7x");
            Settle(page);
            Assert.Null(card.Start);
            Assert.Equal(PrintStrings.Print_Page_StartInvalid, card.ErrorText);
            Assert.False(page.PrintButton.IsEnabled);

            page.QuantityBox.Focus();
            Settle(page);
            Assert.Equal(2000L, card.Start);
            Assert.Equal("", card.ErrorText);
            Assert.Equal("Startwert des Zählers Lauf: „7x“ ist nicht gültig – zurückgesetzt auf 2000.", window.InfoText.Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Ein_neues_Etikett_beginnt_mit_Standardwerten_auch_wenn_die_Seite_verborgen_war()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("x.zpl"), (state, window, page) =>
        {
            page.QuantityBox.Value = 5;
            Settle(page);
            page.Cards[0].TextBox!.Text = "Bernd";
            page.ShowLabel(3);
            Assert.Null(state.DocumentPath);

            // Verborgen: neues unbenanntes Etikett, im Designer bearbeitet, mit gleichnamiger Variable
            window.ShowPage("start");
            Dispatcher.UIThread.RunJobs();
            state.NewDocument();
            state.Document.Variables.Add(new PromptVariable { Name = "Name", DefaultValue = "NeuStandard" });
            state.MarkEdited();
            Dispatcher.UIThread.RunJobs();

            window.ShowPage("drucken");
            Dispatcher.UIThread.RunJobs();
            var card = Assert.Single(page.Cards);
            Assert.Equal("NeuStandard", card.TextBox!.Text);
            Assert.False(card.IsModified);
            Assert.Equal(0, page.PreviewIndex);

            // Verborgen: Rückgängig im Designer (anderes Objekt, ungespeichert) – dasselbe Etikett, Eingabe bleibt
            card.TextBox.Text = "Erika";
            window.ShowPage("start");
            Dispatcher.UIThread.RunJobs();
            state.ReplaceDocument(NameOnly(), edited: true);
            window.ShowPage("drucken");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Erika", Assert.Single(page.Cards).TextBox!.Text);

            // Verborgen: Speichern und danach Rückgängig – weiter dasselbe Etikett
            window.ShowPage("start");
            Assert.True(state.SaveTo(temp.File("neu.plakette")));
            state.ReplaceDocument(NameOnly(), edited: true);
            window.ShowPage("drucken");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Erika", Assert.Single(page.Cards).TextBox!.Text);

            // Verborgen: eine Datei geöffnet – Standardwert
            window.ShowPage("start");
            Assert.True(state.OpenFile(temp.File("neu.plakette")));
            window.ShowPage("drucken");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("NeuStandard", Assert.Single(page.Cards).TextBox!.Text);
            return Task.CompletedTask;
        });

        static LabelDocument NameOnly()
        {
            var doc = new LabelDocument();
            doc.Variables.Add(new PromptVariable { Name = "Name", DefaultValue = "NeuStandard" });
            return doc;
        }
    }

    [Fact]
    public void Blaettern_zeigt_den_Zaehlerstand_des_jeweiligen_Etiketts()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("x.zpl"), (state, window, page) =>
        {
            Assert.Equal("Etikett 1 von 1", page.PositionText.Text);
            Assert.False(page.PreviousButton.IsEnabled);
            Assert.False(page.NextButton.IsEnabled);
            Assert.NotNull(page.PreviewImage.Source);

            page.QuantityBox.Value = 5;
            Settle(page);
            Assert.Equal("001", page.PreviewValues!.Values["Nr"]);
            Click(page.NextButton);
            Click(page.NextButton);
            Assert.Equal(2, page.PreviewIndex);
            Assert.Equal("Etikett 3 von 5", page.PositionText.Text);
            Assert.Equal("003", page.PreviewValues!.Values["Nr"]);
            Assert.True(page.PreviousButton.IsEnabled);
            Click(page.PreviousButton);
            Assert.Equal("002", page.PreviewValues!.Values["Nr"]);

            page.ShowLabel(99);
            Assert.Equal("Etikett 5 von 5", page.PositionText.Text);
            Assert.False(page.NextButton.IsEnabled);

            // Weniger Etiketten: die Vorschau rückt nach
            page.QuantityBox.Value = 2;
            Settle(page);
            Assert.Equal("Etikett 2 von 2", page.PositionText.Text);

            // Höchstens 999 berechnet
            page.QuantityBox.Value = 5000;
            Settle(page);
            Assert.Equal(PrintPage.MaxPreviewLabels, page.PreviewCount);
            page.ShowLabel(5000);
            Assert.Equal("Etikett 999 von 999", page.PositionText.Text);
            Assert.Equal("999", page.PreviewValues!.Values["Nr"]);
            Assert.True(page.PreviewLimitText.IsVisible);
            Assert.Equal("Die Vorschau zeigt die ersten 999 von 5000 Etiketten.", page.PreviewLimitText.Text);
            return Task.CompletedTask;
        });
    }

    // ---------- Drucker ----------

    [Fact]
    public void Ohne_Drucker_fuehrt_der_Hinweis_zur_Seite_Drucker_und_ein_neuer_Drucker_wird_gewaehlt()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), null, (state, window, page) =>
        {
            Assert.True(page.NoPrinterNotice.IsVisible);
            Assert.Null(page.SelectedPrinter);
            Assert.Equal(0, page.PrinterBox.ItemCount);
            Click(page.SetUpPrinterButton);
            Assert.Equal("drucker", window.CurrentSlug);

            state.UpdateSettings(s => s with { Printers = [new PrinterDefinition("n", "Lager", PrinterKind.File, temp.File("l.zpl"))] });
            window.ShowPage("drucken");
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.NoPrinterNotice.IsVisible);
            Assert.Equal("Lager", page.SelectedPrinter?.Name);
            Assert.True(page.PrintButton.IsEnabled);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Hinweis_wenn_das_Etikett_nicht_zur_eingelegten_Rolle_passt()
    {
        using var temp = new TempFolder();
        var label = new LabelDocument { Setup = { WidthMm = 60, HeightMm = 40 } };
        WithPrintPage(label, temp.File("a.zpl"), async (state, window, page) =>
        {
            Assert.False(page.DpiNotice.IsVisible);
            void Load(double width, double length) => state.UpdateSettings(s => s with
            {
                Printers = [.. s.Printers.Select(p => p.Id == "datei" ? p with { LoadedMedia = new LoadedMedia { WidthMm = width, LengthMm = length, Media = MediaType.Gap } } : p)],
            });
            Load(100, 50);
            Settle(page);
            Assert.True(page.DpiNotice.IsVisible);
            Assert.Contains("60 × 40 mm", page.DpiText.Text, StringComparison.Ordinal);
            Assert.Contains("100 × 50 mm", page.DpiText.Text, StringComparison.Ordinal);

            // Nur ein Hinweis: Drucken geht, und die Meldung danach nennt ihn auch
            Assert.True(page.PrintButton.IsEnabled);
            Click(page.PrintButton);
            await page.Running;
            Assert.True(File.Exists(temp.File("a.zpl")));
            Assert.Contains("100 × 50 mm", window.InfoText.Text, StringComparison.Ordinal);

            // Eine Gruppe nennt den Hinweis ihres Mitglieds
            state.UpdateSettings(s => s with
            {
                Printers = [.. s.Printers, new PrinterDefinition("gruppe", "Gruppe", PrinterKind.Group, "") { Members = ["datei"] }],
                DefaultPrinterId = "gruppe",
            });
            Settle(page);
            Assert.Equal("gruppe", page.SelectedPrinter?.Id);
            Assert.Contains("100 × 50 mm", page.DpiText.Text, StringComparison.Ordinal);

            Load(60, 40);
            Settle(page);
            Assert.False(page.DpiNotice.IsVisible);
        });
    }

    [Fact]
    public void Druckerwahl_folgt_dem_aktiven_Drucker_bis_man_selbst_waehlt()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("a.zpl"), (state, window, page) =>
        {
            var second = new PrinterDefinition("zwei", "Zweiter", PrinterKind.Network, "127.0.0.1:9", 300);
            state.UpdateSettings(s => s with { Printers = [.. s.Printers, second] });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("datei", page.SelectedPrinter?.Id);
            Assert.Equal(2, page.PrinterBox.ItemCount);

            state.UpdateSettings(s => s with { DefaultPrinterId = "zwei" });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("zwei", page.SelectedPrinter?.Id);
            // Anderes dpi als das Etikett: Hinweis, gedruckt wird mit dem dpi des Etiketts
            Assert.True(page.DpiNotice.IsVisible);
            Assert.Equal("Etikett ist für 203 dpi angelegt, Drucker hat 300 dpi. Gedruckt wird mit den 203 dpi des Etiketts.", page.DpiText.Text);

            // Eigene Wahl bleibt, auch wenn sich der Standarddrucker ändert
            page.PrinterBox.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.DpiNotice.IsVisible);
            state.UpdateSettings(s => s with { DefaultPrinterId = "zwei", GridMm = 2 });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("datei", page.SelectedPrinter?.Id);
            return Task.CompletedTask;
        });
    }

    // ---------- Abbrechen, Tastenkürzel ----------

    [Fact]
    public void Abbrechen_waehrend_des_Erzeugens_schreibt_nichts()
    {
        using var temp = new TempFolder();
        var output = temp.File("abbruch.zpl");
        WithPrintPage(CounterLabel(), output, async (state, window, page) =>
        {
            page.QuantityBox.Value = 5;
            Settle(page);
            bool sawBusy = false;
            page.CreatePrintService = clock => new PrintService(clock)
            {
                // Vor dem zweiten Etikett: „Abbrechen“ klicken wie der Benutzer (auf dem UI-Thread)
                BeforeBlock = i =>
                {
                    if (i != 1) return;
                    Dispatcher.UIThread.Invoke(() =>
                    {
                        sawBusy = page.IsBusy && page.CancelButton.IsVisible && !page.PrintButton.IsEnabled && !page.OptionsCard.IsEnabled;
                        Click(page.CancelButton);
                    });
                },
            };
            Click(page.PrintButton);
            await page.Running;

            Assert.True(sawBusy);
            Assert.False(File.Exists(output));
            Assert.Equal(PrintStrings.Print_Page_PrintCancelled, window.InfoText.Text);
            Assert.False(page.IsBusy);
            Assert.True(page.PrintButton.IsEnabled);
            Assert.True(page.OptionsCard.IsEnabled);
        });
    }

    [Fact]
    public void Strg_P_zeigt_die_Seite_Drucken_mit_Vorschau()
    {
        using var temp = new TempFolder();
        WithPrintPage(CounterLabel(), temp.File("x.zpl"), (state, window, page) =>
        {
            window.ShowPage("start");
            var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPressQwerty(PhysicalKey.P, command);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("drucken", window.CurrentSlug);
            Assert.NotNull(page.PreviewImage.Source);
            Assert.False(page.PreviewMessage.IsVisible);
            return Task.CompletedTask;
        });
    }
}
