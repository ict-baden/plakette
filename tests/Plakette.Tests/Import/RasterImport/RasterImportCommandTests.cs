// SPDX-License-Identifier: MIT
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Import.Raster;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Import.RasterImport;

/// <summary>Spezifikation §7 C18c: <c>import</c> von Brother-Rasterdaten und Bildern über die Befehlszeile.</summary>
public sealed class RasterImportCommandTests : IDisposable
{
    private readonly TempFolder _temp = new();

    private static readonly ModuleCatalog s_modules = Modules();

    private static ModuleCatalog Modules()
    {
        // Die eingebauten Importer wie nach dem Start (Program.cs), ohne den Katalog des Prozesses zu ändern
        var catalog = new ModuleCatalog();
        Core.Import.Zpl.ZplImporter.Register(catalog);
        BrotherRasterImporter.Register(catalog);
        ImageFileImporter.Register(catalog);
        return catalog;
    }

    public void Dispose() => _temp.Dispose();

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"),
            Platform = () => new UnsupportedPlatform(),
            Clock = new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)),
            Modules = () => s_modules,
        };
        var code = CommandLine.Run(args, context);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void Import_von_QL_Rasterdaten_schreibt_ein_Etikett_mit_Bindung_und_Medium()
    {
        var item = LanguageCases.Get("brotherQl", "diecut29x90");
        var bytes = PrinterLanguages.WriteJob(item.Job(), new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)), PrinterLanguage.BrotherQl);
        File.WriteAllBytes(_temp.File("versand.bin"), bytes);
        var (code, _, error) = Run("importieren", _temp.File("versand.bin"));
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal("", error);
        var doc = LabelFile.Load(_temp.File("versand.plakette"));
        Assert.Equal(PrinterLanguage.BrotherQl, doc.Setup.Printer!.Language);
        Assert.Equal((29.0, 90.0), (doc.Setup.WidthMm, doc.Setup.HeightMm));
        // Gespeichert und wieder geladen druckt das Etikett dieselben Bytes
        Assert.Equal(bytes, PrinterLanguages.WriteJob(new PrintJob(doc, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>()),
            new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)), PrinterLanguage.BrotherQl));
    }

    [Fact]
    public void Import_eines_Bildes_mit_Aufloesung_aus_der_Option()
    {
        using var bitmap = new SkiaSharp.SKBitmap(406, 203);
        bitmap.Erase(SkiaSharp.SKColors.White);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        File.WriteAllBytes(_temp.File("logo.png"), image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray());
        var (code, _, error) = Run("import", _temp.File("logo.png"), "--dpi", "203");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal("", error);
        var doc = LabelFile.Load(_temp.File("logo.plakette"));
        Assert.Equal((50.8, 25.4, 203), (doc.Setup.WidthMm, doc.Setup.HeightMm, doc.Setup.Dpi));
        Assert.Single(doc.Items.OfType<ImageItem>());
    }

    [Fact]
    public void Import_eines_A4_PDF_auf_die_Etikettengroesse()
    {
        File.WriteAllBytes(_temp.File("paket.pdf"), ShippingSheet.A4(20, 30, sideways: true));
        var (code, output, error) = Run("importieren", _temp.File("paket.pdf"), "--einpassen", "100x150", "--bericht");
        Assert.Equal((CommandLine.ExitOk, ""), (code, error));
        var doc = LabelFile.Load(_temp.File("paket.plakette"));
        Assert.Equal((100.0, 150.0), (doc.Setup.WidthMm, doc.Setup.HeightMm));
        Assert.Contains("zu 100 % auf ein Etikett 100 × 150 mm", output, StringComparison.Ordinal);
        Assert.Contains("Um 90° gedreht", output, StringComparison.Ordinal);

        // Englische Namen, alle Schalter, JSON
        (code, output, _) = Run("import", _temp.File("paket.pdf"), _temp.File("teil"), "--fit=80x60", "--crop", "20,30,50,40", "--rotate", "180", "--margin", "5", "--dpi", "300", "--json");
        Assert.Equal(CommandLine.ExitOk, code);
        var entries = System.Text.Json.Nodes.JsonNode.Parse(output)!["result"]!["files"]![0]!["entries"]!.AsArray();
        Assert.Contains(entries, e => (string?)e!["code"] == "fit.turned");
        doc = LabelFile.Load(_temp.File("teil.plakette"));
        Assert.Equal((80.0, 60.0, 300), (doc.Setup.WidthMm, doc.Setup.HeightMm, doc.Setup.Dpi));
        Assert.Equal((50.0, 40.0), (doc.Items.OfType<ImageItem>().Single().WidthMm, doc.Items.OfType<ImageItem>().Single().HeightMm));
    }

    [Theory]
    [InlineData("--einpassen", "gross")]
    [InlineData("--ausschnitt", "1,2,3")]
    [InlineData("--drehen", "45")]
    [InlineData("--rand", "2")]
    public void Falsche_Angaben_zum_Einpassen_enden_mit_Exitcode_3_und_schreiben_nichts(string option, string value)
    {
        File.WriteAllBytes(_temp.File("paket.pdf"), ShippingSheet.A4());
        var (code, _, error) = Run("importieren", _temp.File("paket.pdf"), option, value);
        Assert.Equal(CommandLine.ExitError, code);
        Assert.NotEqual("", error);
        Assert.False(File.Exists(_temp.File("paket.plakette")));
    }

    [Fact]
    public void Einpassen_gibt_es_nur_fuer_ein_PDF_oder_Bild()
    {
        File.WriteAllText(_temp.File("alt.zpl"), "^XA^FO10,10^A0N,30,30^FDTest^FS^XZ");
        var (code, _, error) = Run("importieren", _temp.File("alt.zpl"), "--einpassen", "100x150");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("alt.zpl", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("alt.plakette")));
        // Ein Ordner lässt PDF und Bilder aus: abgelehnt statt still ohne Wirkung
        foreach (var args in new[] { new[] { "importieren", _temp.Path }, ["umwandeln", "--stapel", _temp.Path, _temp.File("ziel")] })
        {
            (code, _, error) = Run([.. args, "--einpassen", "100x150"]);
            Assert.Equal(CommandLine.ExitError, code);
            Assert.Contains(_temp.Path, error, StringComparison.Ordinal);
        }
        Assert.False(Directory.Exists(_temp.File("ziel")));
        Assert.False(File.Exists(_temp.File("alt.plakette")));
    }

    [Fact]
    public void Hilfe_nennt_die_Schalter_zum_Einpassen()
    {
        var (_, help, _) = Run("importieren", "--help");
        foreach (var option in new[] { "--einpassen", "--ausschnitt", "--drehen", "--rand", "--fit", "--crop", "--rotate", "--margin" })
            Assert.Contains(option, help, StringComparison.Ordinal);
    }
}
