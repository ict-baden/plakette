// SPDX-License-Identifier: MIT
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing;

/// <summary>
/// <c>--etikett alle</c> an der Befehlszeile: Drucker je Etikett (Bindung), Druckergruppen, gemischte Sprachen, Startwerte,
/// Rückfragen und Export. Gedruckt wird nur in Dateien und an 127.0.0.1.
/// </summary>
[Collection(Production.ProductionCollection.Name)]
public sealed class AllLabelsCommandTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public AllLabelsCommandTests() => Printers();

    public void Dispose() => _temp.Dispose();

    /// <summary>Richtet die Drucker ein; der erste ist der Standarddrucker.</summary>
    private void Printers(params PrinterDefinition[] printers) =>
        SettingsStore.Save(new PlaketteSettings { Printers = printers, DefaultPrinterId = printers.FirstOrDefault()?.Id ?? "", CheckPrinterStatus = false }, _temp.File("einstellungen.json"));

    private PrinterDefinition FilePrinter(string id, string file, PrinterLanguage language = PrinterLanguage.Zpl) =>
        new(id, "Drucker " + id, PrinterKind.File, _temp.File(file)) { Language = language };

    private string Save(LabelDocument document)
    {
        var path = _temp.File("drei.plakette");
        LabelFile.Save(LabelValidator.Normalize(document), path);
        return path;
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"), Clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero)),
            Layers = SettingsLayers.Empty, Platform = () => new UnsupportedPlatform(), Production = false, Modules = AppModules.Catalog,
        };
        return (CommandLine.Run(args, context), output.ToString(), error.ToString());
    }

    private List<string> Pages(string file) => AllLabelsTests.Pages(File.ReadAllText(_temp.File(file)));

    /// <summary>Zähler, der nach dem Startwert fragt und seinen letzten Wert merkt.</summary>
    internal static void Asked(LabelDefinition label, bool remember = true)
    {
        label.Variables.Add(new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = remember, PromptForStart = true });
        label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "SN{Serie}", FontHeightMm = 3 });
    }

    // ================= Erst alle prüfen =================

    [Fact]
    public void Eigene_Befehle_im_letzten_Etikett_ohne_Schalter_drucken_nichts()
    {
        Printers(FilePrinter("A", "a.zpl"));
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            Asked(label);
            if (i == 3) label.Setup.ZplBefore = new CustomCode { Enabled = true, Code = "^FXhallo" };
        }));
        var (code, output, error) = Run("drucken", path, "--etikett", "alle");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Equal("", output);
        Assert.False(File.Exists(_temp.File("a.zpl")));
        Assert.Contains("Es wurde nichts gedruckt:", error, StringComparison.Ordinal);
        Assert.Contains("Etikett 3 „Blatt 3“: ", error, StringComparison.Ordinal);
        Assert.Contains("--eigene-zpl-erlauben", error, StringComparison.Ordinal);

        // Mit dem Schalter drucken alle, und der abgelehnte Lauf hat keine Nummer verbraucht
        (code, _, error) = Run("drucken", path, "--etikett", "alle", "--eigene-zpl-erlauben");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], Pages("a.zpl"));
        Assert.Contains("^FXhallo", File.ReadAllText(_temp.File("a.zpl")), StringComparison.Ordinal);
    }

    [Fact]
    public void Gesperrter_Drucker_eines_Etiketts_druckt_auch_die_uebrigen_nicht()
    {
        var blocked = FilePrinter("B", "b.zpl");
        SettingsStore.Save(new PlaketteSettings { Printers = [FilePrinter("A", "a.zpl"), blocked], DefaultPrinterId = "A", CheckPrinterStatus = false, BlockedPrinters = [blocked.Name] }, _temp.File("einstellungen.json"));
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            if (i == 3) label.Setup.Printer = new PrinterBinding { PrinterId = "B", PrinterName = blocked.Name };
        }));
        var (code, output, error) = Run("drucken", path, "--etikett", "alle");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Equal("", output);
        Assert.Contains("Etikett 3 „Blatt 3“: ", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("a.zpl")));
    }

    // ================= Startwerte =================

    [Theory]
    [InlineData("drucken")]
    [InlineData("umwandeln")]
    public void Startwert_gilt_fuer_den_Anfang_der_Folge(string command)
    {
        var path = Save(AllLabelsTests.Three((label, _) => Asked(label)));
        string[] target = command == "drucken" ? ["--datei", _temp.File("aus.zpl")] : [_temp.File("aus.zpl")];
        var (code, _, error) = Run([command, path, .. target, "--etikett", "alle", "--start", "Serie=700", "--menge", "2"]);
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1 SN700", "Seite 1 SN701", "Seite 2 SN702", "Seite 2 SN703", "Seite 3 SN704", "Seite 3 SN705"], Pages("aus.zpl"));
    }

    [Fact]
    public void Startwert_aus_der_Wertedatei_zaehlt_ebenso_weiter()
    {
        var path = Save(AllLabelsTests.Three((label, _) => Asked(label)));
        File.WriteAllText(_temp.File("werte.values"), "Serie=300\n");
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"), "--werte", _temp.File("werte.values"));
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1 SN300", "Seite 2 SN301", "Seite 3 SN302"], Pages("aus.zpl"));
        // Ohne Angabe geht es nach dem Druck dort weiter
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl")).Code);
        Assert.Equal(["Seite 1 SN303", "Seite 2 SN304", "Seite 3 SN305"], Pages("aus.zpl"));
    }

    [Fact]
    public void Ein_Zaehler_der_nichts_merkt_beginnt_je_Etikett_mit_dem_Startwert()
    {
        var path = Save(AllLabelsTests.Three((label, i) => Asked(label, remember: i > 1)));
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"), "--start", "Serie=700");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1 SN700", "Seite 2 SN700", "Seite 3 SN701"], Pages("aus.zpl"));
    }

    // ================= Exportieren =================

    private int PdfPages(string file) =>
        System.Text.RegularExpressions.Regex.Count(System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(_temp.File(file))), "/Type\\s*/Page[^s]");

    [Fact]
    public void Export_schreibt_alle_Etiketten_in_ein_PDF()
    {
        var path = Save(AllLabelsTests.Three((label, _) => Asked(label)));
        File.WriteAllText(_temp.File("alle.pdf"), "altes PDF");
        var (code, output, error) = Run("exportieren", path, _temp.File("alle.pdf"), "--etikett", "alle", "--menge", "2", "--dpi", "300", "--start", "Serie=700");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.StartsWith("%PDF", File.ReadAllText(_temp.File("alle.pdf")), StringComparison.Ordinal);
        Assert.Equal(6, PdfPages("alle.pdf"));
        Assert.StartsWith("6 Etikett(en) exportiert", output, StringComparison.Ordinal);

        // Die Angaben des Exports gelten: auf Bogen A4, je Größe ein Bogen (Menge 2 passt zusammen darauf)
        (code, _, error) = Run("exportieren", path, _temp.File("alle.pdf"), "--etikett", "alle", "--menge", "2", "--bogen", "A4");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(3, PdfPages("alle.pdf"));
    }

    [Theory]
    [InlineData(".svg", "<svg")]
    [InlineData(".png", "PNG")]
    public void Export_schreibt_je_Etikett_ein_Bild_mit_seinem_Inhalt(string extension, string mark)
    {
        var path = Save(AllLabelsTests.Three());
        var (code, output, error) = Run("export", path, _temp.File("blatt" + extension), "--label", "all", "--set", "Text=Neu");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.StartsWith("3 Etikett(en) als 3 Dateien exportiert", output, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("blatt" + extension)));
        for (int i = 1; i <= 3; i++)
        {
            // Genau das, was der Export des einzelnen Etiketts ergibt
            Assert.Equal(CommandLine.ExitOk, Run("export", path, _temp.File("eins" + extension), "--label", i.ToString(System.Globalization.CultureInfo.InvariantCulture), "--set", "Text=Neu").Code);
            var one = File.ReadAllText(_temp.File($"blatt-000{i}{extension}"));
            Assert.Contains(mark, one, StringComparison.Ordinal);
            // Die Nummern der Ausschnitte im SVG zählt SkiaSharp über das ganze Programm
            static string Same(string text) => System.Text.RegularExpressions.Regex.Replace(text, "cl_[0-9a-f]+", "cl");
            Assert.Equal(Same(File.ReadAllText(_temp.File("eins" + extension))), Same(one));
        }
    }

    [Fact]
    public void Export_eines_fehlerhaften_Etiketts_laesst_die_Datei_wie_sie_war()
    {
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            if (i == 2) label.MainPage.Items.Add(new BarcodeItem { Id = "b", Symbology = Symbology.Ean13, Content = "ABC", X = 2, Y = 20 });
        }));
        File.WriteAllText(_temp.File("alle.pdf"), "altes PDF");
        Assert.Equal(CommandLine.ExitError, Run("exportieren", path, _temp.File("alle.pdf"), "--etikett", "alle").Code);
        Assert.Equal("altes PDF", File.ReadAllText(_temp.File("alle.pdf")));
        // Mehrere Bilder passen nicht nach stdout
        var (code, output, error) = Run("exportieren", path, "-", "--format", "svg", "--etikett", "alle");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Equal("", output);
        Assert.Contains("3", error, StringComparison.Ordinal);
    }

    // ================= Verschieden eingestellte Zähler =================

    /// <summary>Drei Etiketten mit dem gemerkten Zähler „Serie“; <paramref name="change"/> stellt ihn je Etikett anders ein.</summary>
    private string SaveCounters(Action<CounterVariable, int> change) => Save(AllLabelsTests.Three((label, i) =>
    {
        Asked(label);
        change((CounterVariable)label.Variables[0], i);
    }));

    [Theory]
    [InlineData("drucken")]
    [InlineData("umwandeln")]
    public void Abfrage_Beschreibung_und_Startwert_trennen_gemerkte_Zaehler_nicht(string command)
    {
        var path = SaveCounters((counter, i) => (counter.PromptForStart, counter.Description, counter.Start) = (i > 1, "Nummer " + i, 100 * i));
        string[] target = command == "drucken" ? ["--datei", _temp.File("aus.zpl")] : [_temp.File("aus.zpl")];
        var (code, _, error) = Run([command, path, .. target, "--etikett", "alle"]);
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], Pages("aus.zpl"));
        // Nur der Druck verbraucht die Nummern; danach zählt auch ein einzelnes Etikett weiter
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "3", "--datei", _temp.File("aus.zpl")).Code);
        Assert.Equal([command == "drucken" ? "Seite 3 SN103" : "Seite 3 SN300"], Pages("aus.zpl"));
    }

    [Theory]
    [InlineData("--start", "Serie=700")]
    [InlineData("--werte", "werte.values")]
    public void Der_Startwert_gehoert_zum_ersten_Etikett_mit_dem_Zaehler(string option, string value)
    {
        File.WriteAllText(_temp.File("werte.values"), "Serie=700\n");
        if (option == "--werte") value = _temp.File(value);
        var path = SaveCounters((counter, i) => counter.PromptForStart = i == 1);
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"), option, value);
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1 SN700", "Seite 2 SN701", "Seite 3 SN702"], Pages("aus.zpl"));
    }

    [Theory]
    [InlineData("--start", "Serie=700", false)]
    [InlineData("--start", "Serie=700", true)]
    [InlineData("--werte", "werte.values", false)]
    public void Etiketten_die_den_Zaehler_nicht_drucken_geht_der_Startwert_nichts_an(string option, string value, bool switchedOff)
    {
        // Etikett 1 fragt nicht und hat ihn nur in der Variablenliste bzw. ausgeschaltet
        File.WriteAllText(_temp.File("werte.values"), "Serie=700\n");
        if (option == "--werte") value = _temp.File(value);
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            Asked(label);
            if (i > 1) return;
            var counter = (CounterVariable)label.Variables[0];
            (counter.PromptForStart, counter.Enabled) = (false, !switchedOff);
            if (!switchedOff) label.MainPage.Items.RemoveAt(1);
        }));
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"), option, value);
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1", "Seite 2 SN700", "Seite 3 SN701"], Pages("aus.zpl"));
        Assert.Equal("702", DynamicValues.Read(path)["Serie"].Value);
    }

    [Fact]
    public void Ein_Zaehler_der_bei_Aenderung_neu_beginnt_beginnt_im_Etikett_mit_anderem_Wert_neu()
    {
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            Asked(label);
            label.Variables.Add(new ConstantVariable { Name = "Ort", Value = i < 3 ? "Lager" : "Versand" });
            ((CounterVariable)label.Variables[0]).ResetOnChangeOf = "Ort";
        }));
        for (int run = 0; run < 2; run++)
        {
            var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--menge", "2", "--datei", _temp.File("aus.zpl"));
            Assert.True(code == CommandLine.ExitOk, error);
            // Das erste Etikett schließt wie ein einzelner Druck an den gemerkten Stand an
            int first = 100 + 2 * run;
            Assert.Equal([$"Seite 1 SN{first}", $"Seite 1 SN{first + 1}", $"Seite 2 SN{first + 2}", $"Seite 2 SN{first + 3}", "Seite 3 SN100", "Seite 3 SN101"], Pages("aus.zpl"));
        }
    }

    [Fact]
    public void Erreicht_ein_Etikett_genau_das_Maximum_druckt_das_naechste_keine_Nummer_doppelt()
    {
        var path = SaveCounters((counter, _) => counter.Maximum = "101");
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"));
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("Etikett 3 „Blatt 3“: Zähler „Serie“ überschreitet bei Etikett 1 das Maximum 101.", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("aus.zpl")));
    }

    [Fact]
    public void Startwert_fuer_eine_Folge_deren_erstes_Etikett_nicht_fragt_wird_abgelehnt()
    {
        var path = SaveCounters((counter, i) => counter.PromptForStart = i > 1);
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"), "--start", "Serie=700");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("Etikett 1 „Blatt 1“: Zähler „Serie“ hat einen festen Startwert", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("aus.zpl")));
    }

    [Theory]
    [InlineData("drucken", "--datei", "aus.zpl")]
    [InlineData("umwandeln", null, "aus.zpl")]
    [InlineData("exportieren", null, "aus.pdf")]
    public void Verschieden_zaehlende_Zaehler_werden_abgelehnt_bevor_etwas_geschrieben_ist(string command, string? option, string file)
    {
        var path = SaveCounters((counter, i) => (counter.Step, counter.PromptForStart) = (i == 2 ? -1 : 1, false));
        string[] target = option is null ? [_temp.File(file)] : [option, _temp.File(file)];
        var (code, _, error) = Run([command, path, .. target, "--etikett", "alle"]);
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("in Etikett 2 „Blatt 2“ zählt er aber anders als in Etikett 1 „Blatt 1“: Schrittweite", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File(file)));
        Assert.Empty(DynamicValues.Read(path));
        // Einzeln geht es
        Assert.Equal(CommandLine.ExitOk, Run([command, path, .. target, "--etikett", "2"]).Code);
    }

    [Fact]
    public void Globaler_Zaehler_zaehlt_unter_verschiedenen_Namen_weiter_und_ein_gemerkter_gleichen_Namens_fuer_sich()
    {
        var store = new GlobalVariableStore(_temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        SettingsStore.Save(new PlaketteSettings { GlobalVariablesPath = store.Path, CheckPrinterStatus = false }, _temp.File("einstellungen.json"));
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            if (i == 2) Asked(label);
            else
            {
                label.Variables.Add(new GlobalVariableReference { Name = i == 1 ? "Serie" : "Nummer", GlobalName = "Serie", Description = "Blatt " + i });
                label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = i == 1 ? "SN{Serie}" : "SN{Nummer}", FontHeightMm = 3 });
            }
        }));
        Assert.Equal(CommandLine.ExitOk, Run("umwandeln", path, _temp.File("aus.zpl"), "--etikett", "alle").Code);
        Assert.Equal(["Seite 1 SN500", "Seite 2 SN100", "Seite 3 SN501"], Pages("aus.zpl"));
        for (int run = 0; run < 2; run++)
        {
            var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", _temp.File("aus.zpl"));
            Assert.True(code == CommandLine.ExitOk, error);
            Assert.Equal([$"Seite 1 SN{500 + 2 * run}", $"Seite 2 SN{100 + run}", $"Seite 3 SN{501 + 2 * run}"], Pages("aus.zpl"));
        }
        Assert.Equal("504", store.Load().Single().Value);
    }

    // ================= Drucker =================

    [Fact]
    public void Jedes_Etikett_geht_an_den_Drucker_an_den_es_gebunden_ist()
    {
        Printers(FilePrinter("A", "a.zpl"), FilePrinter("B", "b.zpl"));
        File.WriteAllText(_temp.File("b.zpl"), "alter Inhalt");
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            if (i >= 2) label.Setup.Printer = new PrinterBinding { PrinterId = "B", PrinterName = "Drucker B" };
        }));
        var (code, output, error) = Run("drucken", path, "--etikett", "alle");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1"], Pages("a.zpl"));
        // Das erste Etikett an B ersetzt dessen Datei, das nächste hängt an
        Assert.Equal(["Seite 2", "Seite 3"], Pages("b.zpl"));
        Assert.DoesNotContain("alter Inhalt", File.ReadAllText(_temp.File("b.zpl")), StringComparison.Ordinal);
        Assert.Equal(1, output.Split(_temp.File("a.zpl")).Length - 1);
        Assert.Equal(2, output.Split(_temp.File("b.zpl")).Length - 1);

        // Ein angegebener Drucker gilt für alle
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "alle", "--drucker", "A").Code);
        Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], Pages("a.zpl"));
        Assert.Equal(["Seite 2", "Seite 3"], Pages("b.zpl"));
    }

    [Fact]
    public void Reihum_ersetzt_jedes_Mitglied_seine_Datei_nur_einmal()
    {
        Printers(new PrinterDefinition("G", "Gruppe", PrinterKind.Group, "") { Members = ["A", "B"], GroupMode = PrinterGroupMode.RoundRobin }, FilePrinter("A", "a.zpl"), FilePrinter("B", "b.zpl"));
        File.WriteAllText(_temp.File("a.zpl"), "alter Inhalt");
        File.WriteAllText(_temp.File("b.zpl"), "alter Inhalt");
        var (code, _, error) = Run("drucken", Save(AllLabelsTests.Three()), "--etikett", "alle", "--drucker", "Gruppe");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], Pages("a.zpl").Concat(Pages("b.zpl")).Order());
        Assert.DoesNotContain("alter Inhalt", File.ReadAllText(_temp.File("a.zpl")) + File.ReadAllText(_temp.File("b.zpl")), StringComparison.Ordinal);
    }

    [Fact]
    public void Gruppe_deren_Drucker_ein_PDF_schreibt_wird_abgelehnt_bevor_etwas_geschrieben_ist()
    {
        Printers(new PrinterDefinition("G", "Gruppe", PrinterKind.Group, "") { Members = ["P"] }, FilePrinter("P", "p.pdf", PrinterLanguage.Raster));
        var (code, output, error) = Run("drucken", Save(AllLabelsTests.Three()), "--etikett", "alle", "--drucker", "Gruppe");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Equal("", output);
        Assert.Contains("„Drucker P“ schreibt ein PDF", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("p.pdf")));
    }

    [Fact]
    public void PDF_als_Ersatz_in_der_Gruppe_ueberschreibt_kein_gedrucktes_Etikett()
    {
        // Der erste Drucker der Gruppe ist aus: Das PDF nimmt das erste Etikett, ein zweites ersetzte es
        using var away = new UnreachablePrinter();
        Printers(new PrinterDefinition("G", "Gruppe", PrinterKind.Group, "") { Members = [away.Definition.Id, "P"] }, away.Definition, FilePrinter("P", "p.pdf", PrinterLanguage.Raster));
        var path = Save(AllLabelsTests.Three());
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--drucker", "Gruppe", "--ohne-status");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("1 von 3 Etiketten der Datei gesendet. Etikett 2 „Blatt 2“: ", error, StringComparison.Ordinal);
        Assert.Contains("schreibt ein PDF", error, StringComparison.Ordinal);
        byte[] first = File.ReadAllBytes(_temp.File("p.pdf"));
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "1", "--drucker", "Gruppe", "--ohne-status").Code);
        Assert.Equal(first, File.ReadAllBytes(_temp.File("p.pdf")));
    }

    [Fact]
    public void Ein_einzelnes_Etikett_darf_an_seinen_PDF_Drucker()
    {
        Printers(FilePrinter("A", "a.zpl"), FilePrinter("P", "p.pdf", PrinterLanguage.Raster));
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            if (i == 2) label.Setup.Printer = new PrinterBinding { PrinterId = "P", PrinterName = "Drucker P" };
        }));
        var (code, _, error) = Run("drucken", path, "--etikett", "alle");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1", "Seite 3"], Pages("a.zpl"));
        Assert.StartsWith("%PDF", File.ReadAllText(_temp.File("p.pdf")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--drucker", "Drucker A")]
    [InlineData("--datei", null)]
    public void Verschiedene_Druckersprachen_kommen_nicht_in_eine_Datei(string option, string? value)
    {
        Printers(FilePrinter("A", "a.zpl"));
        var path = Save(AllLabelsTests.Three((label, i) =>
        {
            if (i == 2) label.Setup.Printer = new PrinterBinding { Language = PrinterLanguage.Tspl };
        }));
        File.WriteAllText(_temp.File("a.zpl"), "bleibt");
        var (code, output, error) = Run("drucken", path, "--etikett", "alle", option, value ?? _temp.File("a.zpl"));
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Equal("", output);
        Assert.Contains("verschiedene Druckersprachen", error, StringComparison.Ordinal);
        Assert.Equal("bleibt", File.ReadAllText(_temp.File("a.zpl")));
    }
}
