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
