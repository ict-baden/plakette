// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Import.Raster;
using Plakette.Core.Model;
using Plakette.Core.Rendering;
using Plakette.Core.Rendering.Images;
using Plakette.Tests.Barcodes;
using SkiaSharp;

namespace Plakette.Tests.Import.RasterImport;

/// <summary>
/// PDF-Seiten und Bilder beim Import auf die Etikettengröße bringen: Ein Versandetikett auf einem A4-Blatt wird ein Etikett
/// 100 × 150 mm in Originalgröße, seine Barcodes lassen sich aus dem Druckbild lesen.
/// </summary>
public sealed class PageFitImportTests
{
    private static ImportResult Import(byte[] data, string name, params (string Key, string Value)[] settings)
    {
        var result = new ImageFileImporter().Import(new MemoryStream(data), name,
            new ImportOptions { Culture = CultureInfo.InvariantCulture, Settings = settings.ToDictionary(s => s.Key, s => s.Value) }, CancellationToken.None);
        LabelValidator.Normalize(result.Document);
        return result;
    }

    /// <summary>Das Druckbild des Etiketts <paramref name="index"/>: ein Pixel je Druckpunkt, schwarz-weiß.</summary>
    private static SKBitmap Print(LabelDocument document, int index = 0) =>
        LabelRenderer.Render(new LabelDocument { Labels = [document.Labels[index]], Assets = document.Assets }, ResolvedLabel.Empty, new RenderOptions { MonochromeThreshold = 128 });

    private static void AssertCodes(LabelDocument document, int index = 0)
    {
        using var print = Print(document, index);
        Assert.Contains(BarcodeTestReader.Read(print, Symbology.Code128), c => c.Text == ShippingSheet.Parcel);
        Assert.Contains(BarcodeTestReader.Read(print, Symbology.QrCode), c => c.Text == ShippingSheet.Url);
    }

    private static int Black(SKBitmap bitmap)
    {
        int count = 0;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).Red < 128) count++;
        return count;
    }

    private static string[] Codes(ImportResult result) => [.. result.Report.Entries.Select(e => e.Code)];

    [Theory]
    [InlineData(203, 8, 8)]
    [InlineData(300, 8, 8)]
    [InlineData(600, 8, 8)]
    // Das Etikett liegt nicht im Raster der Druckpunkte
    [InlineData(203, 8.07, 11.19)]
    [InlineData(300, 13.04, 7.71)]
    public void Versandetikett_auf_A4_wird_ein_Etikett_in_Originalgroesse(int dpi, double x, double y)
    {
        var result = Import(ShippingSheet.A4(x, y), "paket.pdf", ("fit", "100x150"), ("dpi", dpi.ToString(CultureInfo.InvariantCulture)));
        var label = Assert.Single(result.Document.Labels);
        Assert.Equal((100.0, 150.0, dpi), (label.Setup.WidthMm, label.Setup.HeightMm, label.Setup.Dpi));
        var entry = Assert.Single(result.Report.Entries, e => e.Code == "fit");
        Assert.Equal("100", entry.Arguments[4]);
        Assert.DoesNotContain("fit.small", Codes(result));
        AssertCodes(result.Document);
        // Der Rahmen des Etiketts liegt am Rand des neuen Etiketts, nichts ragt hinaus
        var item = Assert.IsType<ImageItem>(Assert.Single(label.MainPage.Items));
        Assert.InRange(item.X, 0, 0.3);
        Assert.InRange(item.Y, 0, 0.3);
        Assert.InRange(item.X + item.WidthMm, 99.7, 100);
        Assert.InRange(item.Y + item.HeightMm, 149.7, 150);
        Assert.Equal(DitherMode.Threshold, item.DitherMode);
        Assert.Empty(LabelCheckErrors(result.Document));
    }

    [Theory]
    [InlineData(203, 3)]
    [InlineData(600, 9)]
    public void Striche_des_Barcodes_behalten_ihre_Breite_in_ganzen_Punkten(int dpi, int module)
    {
        // Das Blatt liegt nie genau im Raster der Druckpunkte; Striche und Lücken bleiben trotzdem Vielfache der Modulbreite
        // von 0,375 mm. Eine Kante genau zwischen zwei Punkten darf einmal anders fallen (zwei Nachbarn, je ein Punkt)
        for (int step = 0; step < 6; step++)
        {
            var result = Import(ShippingSheet.A4(8 + step * 0.023, 9 + step * 0.031), "paket.pdf", ("fit", "100x150"), ("dpi", dpi.ToString(CultureInfo.InvariantCulture)));
            using var print = Print(result.Document);
            var runs = new List<int>();
            int y = print.Height * 105 / 150, length = 1;
            for (int x = print.Width / 20; x < print.Width * 19 / 20; x++)
            {
                if ((print.GetPixel(x, y).Red < 128) == (print.GetPixel(x - 1, y).Red < 128)) length++;
                else
                {
                    runs.Add(length);
                    length = 1;
                }
            }
            Assert.True(runs.Count > 60, $"{runs.Count} Wechsel");
            var odd = runs.Skip(1).Where(run => run % module != 0).ToList();
            Assert.True(odd.Count <= 2 && odd.All(run => run % module == 1 || run % module == module - 1), string.Join(" ", runs));
        }
    }

    private static List<string> LabelCheckErrors(LabelDocument document) => [.. LabelValidator.Validate(document).Select(i => i.ToString()!)];

    [Fact]
    public void Quer_auf_dem_Blatt_dreht_die_Automatik_das_Etikett()
    {
        var result = Import(ShippingSheet.A4(20, 30, sideways: true), "paket.pdf", ("fit", "100x150"));
        Assert.Equal("90", Assert.Single(result.Report.Entries, e => e.Code == "fit.turned").Arguments[0]);
        Assert.Equal("100", Assert.Single(result.Report.Entries, e => e.Code == "fit").Arguments[4]);
        AssertCodes(result.Document);
        // Richtig herum: Der Balken für die Anschrift liegt oben links
        using var print = Print(result.Document);
        Assert.True(print.GetPixel(20 * 8, 8 * 8).Red < 128);
        Assert.True(print.GetPixel(20 * 8, 142 * 8).Red > 128);
        // Fest eingestellt: ohne Drehung muss verkleinert werden, um 270° steht es auf dem Kopf
        Assert.True(int.Parse(Import(ShippingSheet.A4(20, 30, sideways: true), "paket.pdf", ("fit", "100x150"), ("rotate", "0"))
            .Report.Entries.Single(e => e.Code == "fit").Arguments[4], CultureInfo.InvariantCulture) < 80);
        using var upsideDown = Print(Import(ShippingSheet.A4(20, 30, sideways: true), "paket.pdf", ("fit", "100x150"), ("rotate", "270")).Document);
        Assert.True(upsideDown.GetPixel(80 * 8, 142 * 8).Red < 128);
    }

    [Fact]
    public void Gedrehte_und_verschobene_Seiten_eines_PDF_werden_richtig_ausgeschnitten()
    {
        // Eine schon einmal zugeschnittene und gedrehte Seite hat /Rotate und eine /CropBox mit eigenem Nullpunkt
        var once = PdfDecoder.Crop(ShippingSheet.A4(20, 30, sideways: true), [new PdfPageCrop(1, 10, 20, 180, 130, 3)]);
        using (var page = PagePicture.Open(once, "paket.pdf", 1))
            Assert.Equal((130.0, 180.0), (Math.Round(page.WidthMm, 1), Math.Round(page.HeightMm, 1)));
        var result = Import(once, "paket.pdf", ("fit", "100x150"));
        Assert.Equal("100", Assert.Single(result.Report.Entries, e => e.Code == "fit").Arguments[4]);
        AssertCodes(result.Document);
        // So gedreht steht es auf dem Kopf. Eine weitere Drehung kommt zu der der Seite dazu: um 180° steht es richtig
        var upright = Import(once, "paket.pdf", ("fit", "100x150"), ("rotate", "180"));
        AssertCodes(upright.Document);
        using (var print = Print(upright.Document)) Assert.True(print.GetPixel(20 * 8, 8 * 8).Red < 128);
        // Rechteck auf der gedrehten Seite: nur der untere Teil mit dem Strichcode oder dem QR-Code, nicht beide
        using var half = Print(Import(once, "paket.pdf", ("fit", "130x90"), ("crop", "0,0,130,90"), ("rotate", "0")).Document);
        int codes = BarcodeTestReader.Read(half, Symbology.Code128).Count + BarcodeTestReader.Read(half, Symbology.QrCode).Count;
        Assert.Equal(1, codes);
    }

    [Fact]
    public void Passt_der_Ausschnitt_nicht_wird_verkleinert_mit_Rand_und_Hinweis()
    {
        var result = Import(ShippingSheet.Pdf((210, 297, canvas => ShippingSheet.Block(canvas, 5, 5, 200, 280))), "voll.pdf", ("fit", "100x150"));
        var item = result.Document.Items.OfType<ImageItem>().Single();
        // 200 × 280 mm auf 96 × 146 mm (2 mm Rand): 48 %
        Assert.Equal("47", Assert.Single(result.Report.Entries, e => e.Code == "fit").Arguments[4]);
        Assert.Equal(ImportOutcome.Approximated, Assert.Single(result.Report.Entries, e => e.Code == "fit.small").Outcome);
        Assert.InRange(item.X, 1.9, 2.1);
        Assert.Equal(100, item.X * 2 + item.WidthMm, 1);
        Assert.Equal(150, item.Y * 2 + item.HeightMm, 1);
        // Seitenverhältnis bleibt
        Assert.InRange(item.WidthMm / item.HeightMm, 200.2 / 280.2 - 0.005, 200.2 / 280.2 + 0.005);
    }

    [Fact]
    public void Verkleinert_auf_ein_kleineres_Etikett_bleiben_grosse_Codes_lesbar()
    {
        // 100 × 150 mm auf 80 × 120 mm bei 300 dpi: 76 %, der Hinweis erscheint
        var result = Import(ShippingSheet.A4(), "paket.pdf", ("fit", "80x120"), ("dpi", "300"));
        Assert.Contains("fit.small", Codes(result));
        AssertCodes(result.Document);
    }

    [Fact]
    public void Rechteck_als_Ausschnitt_zeigt_nichts_von_ausserhalb()
    {
        var pdf = ShippingSheet.Pdf((210, 297, canvas =>
        {
            ShippingSheet.Block(canvas, 20, 20, 30, 10);
            ShippingSheet.Block(canvas, 20, 60, 100, 100);
        }));
        var result = Import(pdf, "blatt.pdf", ("fit", "100x150"), ("crop", "10,10,50,30"));
        using var print = Print(result.Document);
        // Nur der kleine Balken: 30 × 10 mm = 240 × 80 Punkte, in der Mitte des Etiketts
        Assert.InRange(Black(print), 239 * 79, 241 * 81);
        Assert.True(print.GetPixel(print.Width / 2, print.Height / 2).Red < 128);
        // Ohne Größe: das Etikett wird so groß wie der Ausschnitt
        var alone = Import(pdf, "blatt.pdf", ("crop", "10,10,50,30"));
        Assert.Equal((50.0, 30.0), (alone.Document.Setup.WidthMm, alone.Document.Setup.HeightMm));
        Assert.Equal("100", Assert.Single(alone.Report.Entries, e => e.Code == "fit").Arguments[4]);
        // Ein Rechteck neben der Seite ist ein Fehler, eins über den Rand hinaus endet am Rand
        Assert.Throws<LabelImportException>(() => Import(pdf, "blatt.pdf", ("crop", "300,10,50,30")));
        Assert.InRange(Import(pdf, "blatt.pdf", ("crop", "190,10,50,30")).Document.Setup.WidthMm, 19.8, 20);
    }

    [Fact]
    public void Mehrere_Seiten_werden_gleich_grosse_Etiketten_und_eine_leere_Seite_stoert_nicht()
    {
        var pdf = ShippingSheet.Pdf((210, 297, canvas => ShippingSheet.Label(canvas, 8, 8)), (210, 297, null), (210, 297, canvas => ShippingSheet.Label(canvas, 100, 140)));
        var result = Import(pdf, "pakete.pdf", ("fit", "100x150"));
        Assert.Equal(3, result.Document.Labels.Count);
        Assert.All(result.Document.Labels, l => Assert.Equal((100.0, 150.0), (l.Setup.WidthMm, l.Setup.HeightMm)));
        Assert.Equal([1, 2, 3], result.Document.Labels.Select(l => l.MainPage.Items.OfType<ImageItem>().Single().Page));
        // Eine Datei für alle Etiketten, jede Seite mit ihrem eigenen Ausschnitt
        Assert.Single(result.Document.Assets);
        AssertCodes(result.Document, 0);
        AssertCodes(result.Document, 2);
        using var empty = Print(result.Document, 1);
        Assert.Equal(0, Black(empty));
        var entry = Assert.Single(result.Report.Entries, e => e.Code == "fit.empty");
        Assert.Equal((ImportOutcome.Approximated, "page 2"), (entry.Outcome, entry.Location));
        // Eine Seite auswählen geht weiterhin
        var only = Import(pdf, "pakete.pdf", ("fit", "100x150"), ("label", "3"));
        AssertCodes(only.Document);
        Assert.Single(only.Document.Labels);
    }

    [Theory]
    // Ein Scan in der Auflösung des Druckers (8 bzw. 12 Punkte je mm) und einer mit 600 dpi, mit und ohne Angabe in der Datei
    [InlineData(203, 8, 203.0)]
    [InlineData(203, 8, null)]
    [InlineData(300, 12, 300.0)]
    [InlineData(203, 23.622, 600.0)]
    public void Bild_eines_Bogens_wird_zugeschnitten_und_bleibt_lesbar(int dpi, double dotsPerMm, double? fileDpi)
    {
        var png = ShippingSheet.Scan(ShippingSheet.A4(20, 30, sideways: true), dotsPerMm, fileDpi);
        var result = Import(png, "scan.png", ("fit", "100x150"), ("dpi", dpi.ToString(CultureInfo.InvariantCulture)));
        Assert.Equal((100.0, 150.0), (result.Document.Setup.WidthMm, result.Document.Setup.HeightMm));
        Assert.Equal("100", Assert.Single(result.Report.Entries, e => e.Code == "fit").Arguments[4]);
        AssertCodes(result.Document);
        // Eingebettet ist nur der Ausschnitt, hochkant
        var item = result.Document.Items.OfType<ImageItem>().Single();
        var data = LabelImages.EmbeddedData(result.Document, item)!.Value;
        var info = LabelImages.Read(data.Data, data.FileName);
        Assert.True(info.PixelHeight > info.PixelWidth);
        Assert.InRange(info.PixelWidth, 99 * dotsPerMm, 101 * dotsPerMm);
        Assert.Equal("scan.png", data.FileName);
    }

    [Fact]
    public void Bild_in_Druckeraufloesung_kommt_Punkt_fuer_Punkt_aufs_Etikett()
    {
        // 1 Pixel breite Striche im Abstand von 2 Pixeln: jede Umrechnung macht daraus Grau oder ungleiche Striche
        using var bitmap = new SKBitmap(new SKImageInfo(900, 700, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black };
            for (int x = 50; x < 850; x += 2) canvas.DrawRect(x, 50, 1, 600, paint);
        }
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        // Ganz passt es nicht (900 Pixel = 112,5 mm), der bedruckte Teil schon
        var result = Import(encoded.ToArray(), "striche.png", ("fit", "101x90"));
        Assert.Equal("100", Assert.Single(result.Report.Entries, e => e.Code == "fit").Arguments[4]);
        using var print = Print(result.Document);
        Assert.Equal(400 * 600, Black(print));
        int middle = print.Height / 2;
        for (int x = 40; x < 760; x += 2) Assert.NotEqual(print.GetPixel(x, middle).Red < 128, print.GetPixel(x + 1, middle).Red < 128);
    }

    [Fact]
    public void Foto_wird_gerastert_Text_und_Barcode_nicht()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(1200, 900, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(1200, 900), [SKColors.Black, SKColors.White], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = shader })
            canvas.DrawRect(0, 0, 1200, 900, paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Assert.Equal(DitherMode.Auto, Import(encoded.ToArray(), "foto.png", ("fit", "100x75")).Document.Items.OfType<ImageItem>().Single().DitherMode);
    }

    [Fact]
    public void Nur_die_Breite_gibt_ein_Etikett_auf_Endlosmaterial_mit_passender_Laenge()
    {
        var result = Import(ShippingSheet.A4(), "paket.pdf", ("fit", "110"));
        Assert.Equal((110.0, MediaType.Continuous), (result.Document.Setup.WidthMm, result.Document.Setup.Media));
        Assert.InRange(result.Document.Setup.HeightMm, 150, 151);
        AssertCodes(result.Document);
        // Auf 62 mm: verkleinert, Länge im selben Verhältnis und mit demselben Rand
        var narrow = Import(ShippingSheet.A4(), "paket.pdf", ("fit", "62"), ("dpi", "300"));
        Assert.Equal(62.0, narrow.Document.Setup.WidthMm);
        Assert.InRange(narrow.Document.Setup.HeightMm, 90, 92);
    }

    [Fact]
    public void Ganze_Seite_und_Originalgroesse_betten_die_Datei_unveraendert_ein()
    {
        var pdf = ShippingSheet.Pdf((80, 60, canvas => ShippingSheet.Block(canvas, 10, 10, 20, 20)));
        var result = Import(pdf, "klein.pdf", ("fit", "100x150"), ("crop", "seite"), ("rotate", "0"));
        var item = result.Document.Items.OfType<ImageItem>().Single();
        // Skia rundet die Seite auf ganze pt
        Assert.Equal((10.0, 45.0, 80.0, 60.0), (Math.Round(item.X), Math.Round(item.Y), Math.Round(item.WidthMm), Math.Round(item.HeightMm)));
        Assert.Equal(pdf, LabelImages.EmbeddedData(result.Document, item)!.Value.Data);
    }

    [Fact]
    public void Ohne_die_Einstellungen_bleibt_der_Import_wie_er_war()
    {
        var pdf = ShippingSheet.A4();
        var result = Import(pdf, "paket.pdf");
        Assert.Equal((210.0, 297.0), (Math.Round(result.Document.Setup.WidthMm), Math.Round(result.Document.Setup.HeightMm)));
        var item = result.Document.Items.OfType<ImageItem>().Single();
        Assert.Equal(DitherMode.FloydSteinberg, item.DitherMode);
        Assert.Equal(pdf, LabelImages.EmbeddedData(result.Document, item)!.Value.Data);
        Assert.DoesNotContain(Codes(result), c => c.StartsWith("fit", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fit", "100")]
    [InlineData("fit", "100x150")]
    [InlineData("crop", "auto")]
    [InlineData("rotate", "90")]
    public void Druckdaten_lehnen_die_Einstellungen_ab(string key, string value)
    {
        var path = Path.Combine(Path.GetTempPath(), "plakette-fit-" + Guid.NewGuid().ToString("N") + ".zpl");
        File.WriteAllText(path, "^XA^FO10,10^A0N,30,30^FDTest^FS^XZ");
        try
        {
            var catalog = Plakette.Tests.TestSupport.AppModules.Catalog();
            var ex = Assert.Throws<LabelImportException>(() => LabelImport.ImportFile(catalog, path,
                new ImportOptions { Settings = new Dictionary<string, string> { [key] = value } }, CancellationToken.None));
            Assert.Contains(Path.GetFileName(path), ex.Message, StringComparison.Ordinal);
            // Ohne die Einstellung liest der ZPL-Import die Datei
            Assert.NotEmpty(LabelImport.ImportFile(catalog, path, new ImportOptions(), CancellationToken.None).Document.Items);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Druck_an_einen_ZPL_Drucker_bleibt_in_der_Breite_des_Etiketts()
    {
        // 1.6.0: A4 verlangt 1680 Punkte; eingepasst sind es 800
        var result = Import(ShippingSheet.A4(), "paket.pdf", ("fit", "100x150"));
        var zpl = Core.Zpl.ZplWriter.Write(result.Document, ResolvedLabel.Empty, 1);
        Assert.Contains("^PW800", zpl, StringComparison.Ordinal);
        Assert.Contains("^LL1200", zpl, StringComparison.Ordinal);
    }
}
