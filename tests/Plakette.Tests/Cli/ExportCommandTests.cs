// SPDX-License-Identifier: MIT
using System.Text;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Export;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using SkiaSharp;

namespace Plakette.Tests.Cli;

/// <summary>Befehl <c>exportieren</c>/<c>export</c> und <c>--werte</c> (B13).</summary>
[Collection(GlobalModulesCollection.Name)]
public sealed class ExportCommandTests : IDisposable
{
    private static readonly IClock Clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
    private readonly TempFolder _temp = new();
    private readonly MemoryStream _stdout = new();

    public void Dispose()
    {
        _stdout.Dispose();
        _temp.Dispose();
    }

    private (int Code, string Out, string Err) Run(params string[] args) => RunWith(null, args);

    /// <summary>Mit eigenem Modulkatalog in der Umgebung (ohne den globalen Zustand anzufassen).</summary>
    private (int Code, string Out, string Err) RunWith(Core.Extensibility.ModuleCatalog? modules, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"),
            Clock = Clock,
            OpenStandardOutput = () => _stdout,
            Modules = modules is null ? () => Core.Extensibility.PlaketteModules.Current : () => modules,
        };
        int code = CommandLine.Run(args, context);
        return (code, output.ToString(), error.ToString());
    }

    private string SaveLabel(LabelDocument? doc = null, string name = "etikett.plakette")
    {
        var path = _temp.File(name);
        LabelFile.Save(doc ?? Doc(), path);
        return path;
    }

    private static LabelDocument Doc()
    {
        var doc = new LabelDocument { Setup = { WidthMm = 40, HeightMm = 20 } };
        doc.Variables.Add(new PromptVariable { Name = "Kunde", DefaultValue = "Standard" });
        doc.Variables.Add(new CounterVariable { Name = "Nr", PromptForStart = true });
        doc.Items.Add(new TextItem { Name = "Text", Content = "{Kunde} {Nr}", X = 2, Y = 2 });
        return doc;
    }

    private static ResolvedLabel Values(string kunde, string nr) => new(new Dictionary<string, string> { ["Kunde"] = kunde, ["Nr"] = nr });

    private static int PdfPages(string path) => System.Text.RegularExpressions.Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(path)), @"/Type\s*/Page[^s]").Count;

    [Fact]
    public void Exportieren_als_PDF_mit_Menge_und_Kopien_als_Seiten()
    {
        var label = SaveLabel();
        var target = _temp.File("ausgabe.pdf");
        var (code, output, error) = Run("exportieren", label, target, "--menge", "2", "--kopien", "2", "--var", "Kunde=Meier");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal("", error);
        Assert.Contains("4", output, StringComparison.Ordinal);
        Assert.Contains(target, output, StringComparison.Ordinal);
        Assert.Equal(4, PdfPages(target));
    }

    [Fact]
    public void Export_als_PNG_je_Etikett_eine_Datei_gleich_dem_Druckraster()
    {
        var label = SaveLabel();
        var (code, output, _) = Run("export", label, _temp.File("bild.png"), "--quantity", "2", "--start", "Nr=7", "--var", "Kunde=K");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Contains("bild-0001.png", string.Join(",", _temp.FileNames()), StringComparison.Ordinal);
        Assert.True(File.Exists(_temp.File("bild-0002.png")));
        Assert.Contains("2", output, StringComparison.Ordinal);

        var doc = LabelFile.Load(label);
        using var expected = ExportTestRaster(doc, Values("K", "8"));
        using var actual = SKBitmap.Decode(_temp.File("bild-0002.png"));
        Assert.Equal(0, Export.ExportTestSupport.Difference(expected, actual));
    }

    /// <summary>
    /// 1.7: Mit den Modulen des Programms liest der Bildimport .png – <c>export … label.png</c> lehnte das Bild deshalb als
    /// Etikettdatei ab. Druckdaten (<c>print --file</c>) kommen weiterhin nie in eine Bilddatei.
    /// </summary>
    [Fact]
    public void Export_als_PNG_auch_mit_den_eingebauten_Importern()
    {
        var previous = Core.Extensibility.PlaketteModules.Current;
        Core.Extensibility.PlaketteModules.Use(AppModules.Catalog());
        try
        {
            var label = SaveLabel();
            foreach (var name in new[] { "bild.png", "bild.pdf", "bild.svg" })
            {
                var (code, _, error) = Run("export", label, _temp.File(name));
                Assert.True(code == CommandLine.ExitOk, error);
                Assert.True(File.Exists(_temp.File(name)), name);
            }
            Assert.Equal(CommandLine.ExitError, Run("print", label, "--file", _temp.File("druck.png")).Code);
            Assert.False(File.Exists(_temp.File("druck.png")));
            Assert.Equal(CommandLine.ExitError, Run("export", label, _temp.File("fremd.plakette"), "--format", "png").Code);
            Assert.False(File.Exists(_temp.File("fremd.plakette")));
        }
        finally
        {
            Core.Extensibility.PlaketteModules.Use(previous);
        }
    }

    private static SKBitmap ExportTestRaster(LabelDocument doc, ResolvedLabel data) => Export.ExportTestSupport.Raster(doc, data);

    [Fact]
    public void Export_mit_dpi_Modus_Bogen_und_allen_Schaltern()
    {
        var label = SaveLabel();
        var target = _temp.File("bogen.pdf");
        var (code, _, error) = Run("export", label, target, "--menge", "5", "--bogen", "A4", "--spalten", "2", "--rand-links", "5", "--abstand-y=2",
            "--modus", "gedruckt", "--farbe", "#000080", "--hintergrund", "#FFFFFF", "--umriss", "--proof", "--proof-datum", "28.11.2026", "--titel", "Proof", "--pdfa", "--dpi", "300");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal("", error);
        Assert.Equal(1, PdfPages(target));

        var png = _temp.File("hoch.png");
        Assert.Equal(CommandLine.ExitOk, Run("export", label, png, "--dpi", "600").Code);
        using var bitmap = SKBitmap.Decode(png);
        // 40 mm bei 600 dpi = 24 Punkte je mm
        Assert.Equal(960, bitmap.Width);
    }

    [Fact]
    public void Export_SVG_und_nach_stdout_mit_Format()
    {
        var label = SaveLabel();
        Assert.Equal(CommandLine.ExitOk, Run("export", label, _temp.File("a.svg")).Code);
        Assert.Contains("<svg", File.ReadAllText(_temp.File("a.svg")), StringComparison.Ordinal);

        var (code, output, _) = Run("export", label, "-", "--format", "pdf");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal("", output);
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(_stdout.ToArray()), StringComparison.Ordinal);

        // Ohne Format bei stdout, mehrere PNG nach stdout
        Assert.Equal(CommandLine.ExitError, Run("export", label, "-").Code);
        var (many, _, manyError) = Run("export", label, "-", "--format", "png", "--menge", "2");
        Assert.Equal(CommandLine.ExitError, many);
        Assert.Contains("2", manyError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--dpi", "96")]
    [InlineData("--etikett", "0")]
    [InlineData("--format", "doc")]
    [InlineData("--modus", "bunt")]
    [InlineData("--bogen", "A9")]
    [InlineData("--einstellung", "ohneGleich")]
    public void Falsche_Angaben_sind_Fehler(string option, string value)
    {
        var label = SaveLabel();
        var (code, _, error) = Run("export", label, _temp.File("x.pdf"), option, value);
        Assert.Equal(CommandLine.ExitError, code);
        Assert.StartsWith("Fehler", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("x.pdf")));
    }

    [Fact]
    public void Doppelte_Schalter_unbekannte_Endung_und_fehlende_Ausgabe()
    {
        var label = SaveLabel();
        Assert.Equal(CommandLine.ExitError, Run("export", label, _temp.File("x.pdf"), "--umriss", "--umriss").Code);
        var (code, _, error) = Run("export", label, _temp.File("x.doc"));
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("pdf", error, StringComparison.Ordinal);
        Assert.Equal(CommandLine.ExitError, Run("export", label).Code);
        Assert.Equal(CommandLine.ExitError, Run("export", label, _temp.File("anderes.plakette")).Code);
        // Schalter von exportieren gibt es bei umwandeln nicht
        Assert.Equal(CommandLine.ExitError, Run("umwandeln", label, _temp.File("x.zpl"), "--umriss").Code);
    }

    [Fact]
    public void Objektfehler_und_zweites_Etikett_der_Datei()
    {
        var doc = Doc();
        doc.Items.Add(new BarcodeItem { Name = "EAN", Symbology = Symbology.Ean13, Content = "ABC" });
        var second = new LabelDefinition { Id = "label-2", Setup = { WidthMm = 10, HeightMm = 10 } };
        second.MainPage.Items.Add(new RectangleItem { Id = "q", WidthMm = 10, HeightMm = 10, Filled = true });
        doc.Labels.Add(second);
        var label = SaveLabel(doc);
        var (code, _, error) = Run("export", label, _temp.File("x.pdf"));
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("EAN", error, StringComparison.Ordinal);

        Assert.Equal(CommandLine.ExitOk, Run("export", label, _temp.File("zwei.png"), "--etikett", "2").Code);
        using var bitmap = SKBitmap.Decode(_temp.File("zwei.png"));
        Assert.Equal(80, bitmap.Width);
        Assert.Equal(CommandLine.ExitError, Run("export", label, _temp.File("drei.png"), "--label", "3").Code);
    }

    [Fact]
    public void Werte_aus_Datei_fuer_umwandeln_und_exportieren_var_geht_vor()
    {
        var label = SaveLabel();
        var values = _temp.File("druck.values");
        File.WriteAllText(values, "<variables><variable name=\"Kunde\">AusDatei</variable><variable name=\"Nr\">40</variable><variable name=\"Fremd\">x</variable></variables>");
        var zpl = _temp.File("a.zpl");
        var (code, _, error) = Run("umwandeln", label, zpl, "--werte", values);
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Contains("Fremd", error, StringComparison.Ordinal);
        string text = File.ReadAllText(zpl);
        Assert.Contains("AusDatei 40", text, StringComparison.Ordinal);

        Assert.Equal(CommandLine.ExitOk, Run("convert", label, zpl, "--values", values, "--var", "Kunde=Direkt").Code);
        Assert.Contains("Direkt 40", File.ReadAllText(zpl), StringComparison.Ordinal);

        File.WriteAllText(_temp.File("kaputt.values"), "ohne gleich");
        Assert.Equal(CommandLine.ExitError, Run("umwandeln", label, zpl, "--werte", _temp.File("kaputt.values")).Code);
        Assert.Equal(CommandLine.ExitOk, Run("export", label, _temp.File("w.svg"), "--werte", values).Code);
    }

    [Fact]
    public void Datei_eines_Importmoduls_wird_offline_gerendert()
    {
        var previous = Core.Extensibility.PlaketteModules.Current;
        var catalog = new Core.Extensibility.ModuleCatalog();
        catalog.AddImporter(new BoxImporter());
        Core.Extensibility.PlaketteModules.Use(catalog);
        try
        {
            var source = _temp.File("fremd.box");
            File.WriteAllText(source, "20x10");
            var (code, _, error) = Run("export", source, _temp.File("fremd.png"));
            Assert.Equal(CommandLine.ExitOk, code);
            Assert.Contains("fremd.box", error, StringComparison.Ordinal);
            using var bitmap = SKBitmap.Decode(_temp.File("fremd.png"));
            Assert.Equal(160, bitmap.Width);
            Assert.Equal(80, bitmap.Height);
            Assert.Equal(160 * 80, Export.ExportTestSupport.BlackCount(bitmap));

            File.WriteAllText(source, "kaputt");
            Assert.Equal(CommandLine.ExitError, Run("export", source, _temp.File("x.png")).Code);
        }
        finally
        {
            Core.Extensibility.PlaketteModules.Use(previous);
        }
    }

    [Fact]
    public void ZPL_Datei_wird_mit_dem_eingebauten_Import_zu_PDF_und_PNG()
    {
        // Zusammenführung B12/B13: Vorschau aus ZPL – exportieren rendert eine ZPL-Datei über den eingebauten Import
        var catalog = new Core.Extensibility.ModuleCatalog();
        Core.Import.Zpl.ZplImporter.Register(catalog);
        Core.Export.LabelExport.Register(catalog);
        var source = _temp.File("versand.zpl");
        File.WriteAllText(source, "^XA^PW406^LL203^FO20,20^GB200,100,100^FS^XZ");
        var (code, _, error) = RunWith(catalog, "export", source, _temp.File("versand.png"));
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Contains("versand.zpl", error, StringComparison.Ordinal);
        using (var bitmap = SKBitmap.Decode(_temp.File("versand.png")))
        {
            Assert.Equal(406, bitmap.Width);
            Assert.Equal(203, bitmap.Height);
            Assert.Equal(200 * 100, Export.ExportTestSupport.BlackCount(bitmap));
        }
        Assert.Equal(CommandLine.ExitOk, RunWith(catalog, "export", source, _temp.File("versand.pdf")).Code);
        Assert.StartsWith("%PDF", File.ReadAllText(_temp.File("versand.pdf")), StringComparison.Ordinal);
    }

    /// <summary>Ein Importer: „BxH“ in mm wird ein schwarzes Etikett dieser Größe (mit einem angenäherten Eintrag im Bericht).</summary>
    private sealed class BoxImporter : Core.Extensibility.ILabelImporter
    {
        public string Id => "box";
        public string DisplayName => "Box";
        public IReadOnlyList<string> Extensions { get; } = [".box"];
        public Core.Extensibility.IImportMessages? Messages => null;
        public bool CanImport(string fileName, ReadOnlySpan<byte> header) => true;

        public Core.Extensibility.ImportResult Import(Stream input, string sourceName, Core.Extensibility.ImportOptions options, CancellationToken cancellationToken)
        {
            var parts = new StreamReader(input).ReadToEnd().Trim().Split('x');
            if (parts.Length != 2) throw new Core.Extensibility.LabelImportException("Box: ungültig");
            double w = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), h = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            var doc = new LabelDocument { Setup = { WidthMm = w, HeightMm = h } };
            doc.Items.Add(new RectangleItem { Id = "f", WidthMm = w, HeightMm = h, Filled = true });
            var report = new Core.Extensibility.ImportReport(Id, sourceName);
            report.Add(Core.Extensibility.ImportOutcome.Approximated, "box.size");
            return new Core.Extensibility.ImportResult(doc, report);
        }
    }

    [Fact]
    public void Hilfe_nennt_exportieren()
    {
        var (code, output, _) = Run("--hilfe");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Contains("exportieren", output, StringComparison.Ordinal);
        Assert.Contains("--werte", output, StringComparison.Ordinal);
        var (helpCode, help, _) = Run("export", "--help");
        Assert.Equal(CommandLine.ExitOk, helpCode);
        Assert.Contains("--bogen", help, StringComparison.Ordinal);
        Assert.Equal(AppMode.CommandLine, StartOptions.Parse(["export"]).Mode);
    }
}
