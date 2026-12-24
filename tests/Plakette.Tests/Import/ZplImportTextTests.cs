// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Xunit.Abstractions;
using static Plakette.Tests.Import.ZplImportSupport;

namespace Plakette.Tests.Import;

/// <summary>B12: Felder mit Text – Ursprung, Schriften, Feldblock, Textblock, Zeichensätze, Maskierung, Invertieren.</summary>
public sealed class ZplImportTextTests(ITestOutputHelper output)
{
    private static double Mm(int dots, int dpi = 203) => Units.ToMm(dots, dpi);

    private static T Single<T>(string zpl, int dpi = 203) where T : LabelItem => Assert.IsType<T>(Assert.Single(ImportZpl(zpl, dpi).Document.Items));

    [Fact]
    public void Skalierbare_Schrift_mit_Lage_Groesse_und_Drehung()
    {
        var text = Single<TextItem>("^XA^PW400^LL200^FO40,30^A0R,40,30^FDHallo^FS^XZ");
        Assert.Equal("Hallo", text.Content);
        Assert.Equal(TextFont.Printer, text.Font);
        Assert.Null(text.PrinterFont);
        Assert.Equal(Mm(40), text.FontHeightMm, 9);
        Assert.Equal(Mm(30), text.FontWidthMm!.Value, 9);
        Assert.Equal(90, text.Angle);
        Assert.Equal(Mm(40), text.X, 9);
        Assert.Equal(Mm(30), text.Y, 9);
    }

    /// <summary>
    /// Der Import vermisst jeden Text (Lage der Tinte). Vorher wuchs der Aufwand quadratisch mit der Länge: 24.000 Zeichen
    /// ohne Leerzeichen brauchten hier 21 s statt 0,1 s. Die Grenze ist großzügig (Testrechner unter Last).
    /// </summary>
    [Fact]
    public void Langer_Text_ohne_Leerzeichen_haelt_den_Import_nicht_auf()
    {
        var content = string.Concat(Enumerable.Repeat("ABCDEFGHIJKLMNOPQRSTUVWX", 2000));
        ImportZpl("^XA^FO1,1^A0N,30,30^FDx^FS^XZ"); // Schriften laden
        var watch = Stopwatch.StartNew();
        var text = Single<TextItem>("^XA^PW800^LL400^FO10,10^A0N,30,30^FD" + content + "^FS^XZ");
        watch.Stop();
        output.WriteLine($"{content.Length} Zeichen: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(content, text.Content);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{content.Length} Zeichen brauchten {watch.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public void Gleiche_Hoehe_und_Breite_lassen_die_Breite_offen()
    {
        var text = Single<TextItem>("^XA^FO1,1^A0N,30,30^FDx^FS^XZ");
        Assert.Null(text.FontWidthMm);
        var only = Single<TextItem>("^XA^FO1,1^A0N,30^FDx^FS^XZ");
        Assert.Null(only.FontWidthMm);
        Assert.Equal(Mm(30), only.FontHeightMm, 9);
    }

    [Fact]
    public void Bitmap_Schriften_A_bis_H_werden_uebernommen_andere_angenaehert()
    {
        var result = ImportZpl("^XA^FO1,1^ADN,36,20^FDd^FS^FO1,60^AQN,30,30^FDq^FS^FO1,100^A5N,30,30^FD5^FS^XZ");
        var items = result.Document.Items.Cast<TextItem>().ToList();
        Assert.Equal("D", items[0].PrinterFont);
        Assert.Equal(Mm(36), items[0].FontHeightMm, 9);
        Assert.Null(items[1].PrinterFont);
        Assert.Null(items[2].PrinterFont);
        Assert.Equal(2, result.Report.Entries.Count(e => e.Code == "text.font" && e.Outcome == ImportOutcome.Approximated));
    }

    [Fact]
    public void Standardschrift_aus_CF_und_Orientierung_aus_FW()
    {
        var text = Single<TextItem>("^XA^CF0,50^FWB^FO10,10^FDStandard^FS^XZ");
        Assert.Null(text.PrinterFont);
        Assert.Equal(Mm(50), text.FontHeightMm, 9);
        Assert.Equal(270, text.Angle);
        // Ohne ^CF: Schrift A, 9 × 5
        var plain = Single<TextItem>("^XA^FO10,10^FDStandard^FS^XZ");
        Assert.Equal("A", plain.PrinterFont);
        Assert.Equal(Mm(9), plain.FontHeightMm, 9);
    }

    [Fact]
    public void Feldblock_mit_Zeilen_Abstand_und_Ausrichtung()
    {
        var text = Single<TextItem>(@"^XA^FO10,10^A0N,30,30^FB400,3,5,C,0^FDEins\&Zwei^FS^XZ");
        Assert.Equal("Eins\nZwei", text.Content);
        Assert.Equal(Mm(400), text.BoxWidthMm!.Value, 9);
        Assert.Equal(3, text.MaxLines);
        Assert.Equal(Mm(5), text.LineSpacingMm, 9);
        Assert.Equal(TextAlign.Center, text.Alignment);
    }

    [Fact]
    public void Textblock_wird_Textfeld_mit_festem_Rahmen()
    {
        var box = Single<TextBoxItem>("^XA^FO10,10^A0N,24,24^TBN,300,100^FDLanger Text im Rahmen^FS^XZ");
        Assert.Equal(Mm(300), box.WidthMm, 9);
        Assert.Equal(Mm(100), box.HeightMm, 9);
        Assert.True(box.IgnoreOverflow);
    }

    [Fact]
    public void FT_setzt_die_Grundlinie_um_und_meldet_angenaehert()
    {
        var result = ImportZpl("^XA^FT40,100^A0N,40,40^FDGrund^FS^XZ");
        var text = Assert.IsType<TextItem>(Assert.Single(result.Document.Items));
        Assert.True(text.Y < Mm(100) && text.Y > Mm(55), text.Y.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Mm(40), text.X, 9);
        Assert.Contains(result.Report.Entries, e => e.Code == "text.typeset" && e.Outcome == ImportOutcome.Approximated);
    }

    [Fact]
    public void FH_und_CI28_ergeben_Unicode()
    {
        var text = Single<TextItem>("^XA^CI28^FO1,1^A0N,30,30^FH^FDK_C3_B6ln_7E^FS^XZ");
        Assert.Equal("Köln~", text.Content);
        var own = Single<TextItem>(@"^XA^CI28^FO1,1^A0N,30,30^FH\^FD\5E Dach^FS^XZ");
        Assert.Equal("^ Dach", own.Content);
    }

    [Fact]
    public void Codepage_850_ist_der_Standard_und_1252_mit_CI27()
    {
        var cp850 = ImportZpl([.. "^XA^FO1,1^A0N,30,30^FD"u8.ToArray(), 0x8E, .. "^FS^XZ"u8.ToArray()]).Document.Items[0];
        Assert.Equal("Ä", ((TextItem)cp850).Content);
        var cp1252 = ImportZpl([.. "^XA^CI27^FO1,1^A0N,30,30^FD"u8.ToArray(), 0x80, .. "^FS^XZ"u8.ToArray()]).Document.Items[0];
        Assert.Equal("€", ((TextItem)cp1252).Content);
    }

    [Fact]
    public void Klammern_und_Sonderzeichen_bleiben_fester_Text()
    {
        var doc = ImportZpl("^XA^CI28^FO1,1^A0N,30,30^FD{Name} <CR>^FS^XZ").Document;
        var text = (TextItem)doc.Items[0];
        Assert.Equal("{{Name}} <<CR>", text.Content);
        Assert.Empty(doc.Variables);
        Assert.Empty(Errors(doc));
    }

    [Fact]
    public void FR_und_LR_invertieren()
    {
        var items = ImportZpl("^XA^FO1,1^FR^A0N,30,30^FDa^FS^LRY^FO1,50^A0N,30,30^FDb^FS^LRN^FO1,90^A0N,30,30^FDc^FS^XZ").Document.Items;
        Assert.Equal([true, true, false], items.Select(i => i.Inverted));
    }

    [Fact]
    public void LH_wird_Ursprung_der_Einrichtung_spaetere_Aenderungen_gehen_in_die_Lage()
    {
        var doc = ImportZpl("^XA^LH20,10^FO5,5^A0N,30,30^FDa^FS^LH40,10^FO5,5^A0N,30,30^FDb^FS^XZ").Document;
        Assert.Equal(Mm(20), doc.Setup.OffsetXMm, 9);
        Assert.Equal(Mm(10), doc.Setup.OffsetYMm, 9);
        Assert.Equal(Mm(5), doc.Items[0].X, 9);
        Assert.Equal(Mm(25), doc.Items[1].X, 9);
    }

    [Fact]
    public void MU_in_Millimetern()
    {
        var text = Single<TextItem>("^XA^MUM^FO10,5^A0N,5,5^FDmm^FS^XZ");
        Assert.Equal(10, text.X, 1);
        Assert.Equal(5, text.Y, 1);
        Assert.Equal(5, text.FontHeightMm, 1);
    }

    [Fact]
    public void Geladene_Schrift_und_CW_als_Verweis()
    {
        var result = ImportZpl("^XA^CWZ,E:HAUS.TTF^FO1,1^A@N,30,30,E:ARIAL.TTF^FDa^FS^FO1,40^AZN,30,30^FDz^FS^XZ");
        var items = result.Document.Items.Cast<TextItem>().ToList();
        Assert.Equal("E:ARIAL.TTF", items[0].PrinterFont);
        Assert.Equal("E:HAUS.TTF", items[1].PrinterFont);
        Assert.Contains(result.Report.Entries, e => e.Code == "font.alias");
        Assert.Equal(2, result.Report.Entries.Count(e => e.Code == "text.loadedFont"));
    }

    [Fact]
    public void FO_rechtsbuendig_endet_am_Ursprung()
    {
        var left = Single<TextItem>("^XA^FO300,10^A0N,30,30^FDRechts^FS^XZ");
        var right = Single<TextItem>("^XA^FO300,10,1^A0N,30,30^FDRechts^FS^XZ");
        Assert.True(right.X < left.X);
    }

    [Fact]
    public void Grafiksymbol_als_Text()
    {
        var result = ImportZpl("^XA^FO10,10^GSN,40,40^FDA^FS^FO60,10^GSN,40,40^FDD^FS^XZ");
        var text = Assert.IsType<TextItem>(Assert.Single(result.Document.Items));
        Assert.Equal("®", text.Content);
        Assert.Contains(result.Report.Entries, e => e.Code == "symbol.unsupported" && e.Outcome == ImportOutcome.Missing);
    }

    [Fact]
    public void Zeichenabstand_und_gestapelt_aus_FP()
    {
        var items = ImportZpl("^XA^FO1,1^FPH,4^A0N,30,30^FDab^FS^FO1,50^FPV^A0N,30,30^FDcd^FS^XZ").Document.Items.Cast<TextItem>().ToList();
        Assert.Equal(Mm(4), items[0].CharacterSpacingMm, 9);
        Assert.True(items[1].Stacked);
    }
}
