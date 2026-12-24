// SPDX-License-Identifier: MIT
using Plakette.Core.Barcodes.Symbologies;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Zpl;
using Plakette.Core.Model;
using static Plakette.Tests.Import.ZplImportSupport;

namespace Plakette.Tests.Import;

/// <summary>B12: jeder Barcode-Befehl, den Plakette kennt, mit ^BY, Klarschrift, Lage und Inhalt.</summary>
public sealed class ZplImportBarcodeTests
{
    private static double Mm(int dots) => Units.ToMm(dots, 203);

    private static BarcodeItem Barcode(string field, string by = "^BY2,3,80")
    {
        var doc = ImportZpl("^XA^PW812^LL800" + by + "^FO100,100" + field + "^FS^XZ").Document;
        Assert.Empty(Errors(doc));
        return Assert.IsType<BarcodeItem>(Assert.Single(doc.Items));
    }

    [Theory]
    [InlineData("^BCN,80,Y,N,N^FD12345", Symbology.Code128)]
    [InlineData("^B3N,N,80,Y,N^FDABC", Symbology.Code39)]
    [InlineData("^BLN,80,N^FDABC", Symbology.Code39)]
    [InlineData("^BAN,80,Y,N^FDABC", Symbology.Code93)]
    [InlineData("^BEN,80,Y,N^FD400638133393", Symbology.Ean13)]
    [InlineData("^B8N,80,Y,N^FD5512345", Symbology.Ean8)]
    [InlineData("^BUN,80,Y,N^FD03600029145", Symbology.UpcA)]
    [InlineData("^B9N,80,Y,N^FD1234500007", Symbology.UpcE)]
    [InlineData("^B2N,80,Y,N^FD123456", Symbology.Interleaved2of5)]
    [InlineData("^BKN,N,80,Y,N,A,B^FD123", Symbology.Codabar)]
    [InlineData("^BMN,B,80,Y,N^FD1234", Symbology.Msi)]
    [InlineData("^BPN,N,80,Y,N^FD1234", Symbology.Plessey)]
    [InlineData("^BZN,40,N,N,0^FD12345", Symbology.Postnet)]
    [InlineData("^B5N,40,N,N^FD12345678901", Symbology.Planet)]
    [InlineData("^BRN,1,2,1,40^FD0001234567890", Symbology.Gs1DataBar)]
    [InlineData("^BQN,2,4^FDMA,QR", Symbology.QrCode)]
    [InlineData("^BXN,5,200^FDDM", Symbology.DataMatrix)]
    [InlineData("^B7N,6,3,4,0,N^FDPDF", Symbology.Pdf417)]
    [InlineData("^BFN,8^FDMICRO", Symbology.MicroPdf417)]
    [InlineData("^BON,4,N,0,N^FDAZ", Symbology.Aztec)]
    [InlineData("^BD4,1,1^FDMAXICODE", Symbology.MaxiCode)]
    public void Barcode_Befehl_ergibt_die_Symbologie(string field, Symbology expected)
    {
        var item = Barcode(field);
        Assert.Equal(expected, item.Symbology);
    }

    [Fact]
    public void Logmars_ist_Code39_mit_Pruefzeichen_und_Klarschrift()
    {
        var below = Barcode("^BLN,100,N^FDAIRCRAFT");
        Assert.Equal((Symbology.Code39, "AIRCRAFT"), (below.Symbology, below.Content));
        Assert.True(below.CheckDigit);
        Assert.Equal(CheckDigits.Mod43, below.CheckDigitAlgorithm);
        Assert.Equal(Mm(100), below.HeightMm, 9);
        Assert.Equal(HumanReadablePosition.Below, below.HumanReadable);
        Assert.Equal(HumanReadablePosition.Above, Barcode("^BLN,100,Y^FDAIRCRAFT").HumanReadable);
        Assert.Equal(HumanReadablePosition.Below, Barcode("^BL^FDAIRCRAFT").HumanReadable);

        // Der Befehl hält die übrigen Etiketten der Datei nicht auf
        var document = ImportZpl("^XA^FO50,50^BLN,100,N^FDAIRCRAFT^FS^XZ^XA^FO50,50^A0N,30,30^FDZwei^FS^XZ").Document;
        Assert.Equal(2, document.Labels.Count);
        Assert.Equal("Zwei", Assert.IsType<TextItem>(Assert.Single(document.Labels[1].MainPage.Items)).Content);
    }

    [Fact]
    public void BY_und_Hoehe_und_Klarschrift()
    {
        var item = Barcode("^BCN,60,Y,Y,N^FDABC", "^BY3,2.5,90");
        Assert.Equal(3, item.ModuleWidthDots);
        Assert.Equal(2.5, item.Ratio);
        Assert.Equal(Mm(60), item.HeightMm, 9);
        Assert.Equal(HumanReadablePosition.Above, item.HumanReadable);
        // Klarschrift oben: die Striche liegen am Ursprung, das Objekt beginnt darüber
        Assert.True(item.Y < Mm(100));
        var noText = Barcode("^BCN,,N^FDABC", "^BY2,3,70");
        Assert.Equal(HumanReadablePosition.None, noText.HumanReadable);
        Assert.Equal(Mm(70), noText.HeightMm, 9);
        Assert.Equal(Mm(100), noText.Y, 9);
    }

    [Fact]
    public void Code128_Modus_N_kodiert_die_Umschaltfolgen_wie_der_Drucker()
    {
        var item = Barcode("^BCN,60,N,N,N,N^FD>;1234>6AB");
        Assert.Equal(Code128Mode.Manual, item.Code128Mode);
        Assert.Equal(">;1234>6AB", item.Content);
        var gs1 = Barcode("^BCN,60,Y,N,N,D^FD(01)09501101530003(10)AB>8(21)1");
        Assert.Equal(Symbology.Gs1_128, gs1.Symbology);
        Assert.Equal("(01)09501101530003(10)AB(21)1", gs1.Content);
    }

    [Fact]
    public void QR_Code_Fehlerkorrektur_aus_den_Daten_und_Lage_um_die_BY_Hoehe_tiefer()
    {
        var item = Barcode("^BQN,2,6^FDHA,https://example.com", "^BY2,3,10");
        Assert.Equal(QrErrorCorrection.H, item.QrErrorCorrection);
        Assert.Equal("https://example.com", item.Content);
        Assert.Equal(6, item.ModuleWidthDots);
        Assert.Equal(Mm(110), item.Y, 9);
        var manual = Barcode("^BQN,2,3^FDMM,N0123456789");
        Assert.Equal("0123456789", manual.Content);
        Assert.Equal(QrEncoding.Numeric, manual.QrEncoding);
    }

    [Fact]
    public void GS1_DataMatrix_aus_FNC1_Folgen()
    {
        var item = Barcode("^BXN,5,200,0,0,1,_^FD_10104012345678901_1101234");
        Assert.Equal(Symbology.Gs1DataMatrix, item.Symbology);
        Assert.Equal("(01)04012345678901(10)1234", item.Content);
        // Escape-Folgen von ^BX → Tilde-Folgen von Plakette
        var tilde = Barcode("^BXN,5,200^FDA~d065~MB");
        Assert.True(tilde.TildeEscapes);
        Assert.Equal("A~d065~d013B", tilde.Content);
        Assert.Equal("x~~y~d066", ZplInterpreter.DataMatrixEscapes("x~y_d066", '_', _ => { }));
    }

    [Fact]
    public void PDF417_mit_Zeilenhoehe_Sicherheit_Spalten_und_Zeilen()
    {
        var item = Barcode("^B7N,9,4,5,12,Y^FDPDF417", "^BY3");
        Assert.Equal(3.0, item.Pdf417RowHeightFactor);
        Assert.Equal(4, item.Pdf417Security);
        Assert.Equal(5, item.Pdf417Columns);
        Assert.Equal(12, item.Pdf417Rows);
        Assert.True(item.Pdf417Truncated);
    }

    [Fact]
    public void Aztec_Groesse_und_Fehlerkorrektur()
    {
        Assert.Equal(25, Barcode("^BON,4,N,25,N^FDAZ").AztecErrorCorrectionPercent);
        var compact = Barcode("^BON,4,N,102,N^FDAZ");
        Assert.Equal(AztecFormat.Compact, compact.AztecFormat);
        Assert.Equal(2, compact.AztecLayers);
    }

    [Fact]
    public void Noch_nicht_dargestellte_Symbologie_bleibt_mit_Hinweis()
    {
        var result = ImportZpl("^XA^FO10,10^BBN,10,30,2,2,F^FDCODABLOCK^FS^XZ");
        var item = Assert.IsType<BarcodeItem>(Assert.Single(result.Document.Items));
        Assert.Equal(Symbology.CodablockF, item.Symbology);
        Assert.Contains(result.Report.Entries, e => e.Code == "barcode.notShown" && e.Outcome == ImportOutcome.Approximated);
    }

    [Fact]
    public void Codabar_bekommt_Start_und_Stopp_in_den_Inhalt()
    {
        Assert.Equal("C123D", Barcode("^BKN,N,60,Y,N,C,D^FD123").Content);
    }

    [Fact]
    public void Pruefziffern_aus_den_Befehlen()
    {
        var code39 = Barcode("^B3N,Y,60,Y,N^FDABC");
        Assert.True(code39.CheckDigit);
        Assert.Equal(CheckDigits.Mod43, code39.CheckDigitAlgorithm);
        var msi = Barcode("^BMN,C,60,Y,N^FD1234");
        Assert.Equal(CheckDigits.Mod1010, msi.CheckDigitAlgorithm);
        var itf = Barcode("^B2N,60,Y,N,Y^FD1234567");
        Assert.True(itf.CheckDigit);
    }

    [Theory]
    [InlineData("1200000345", "0123450")]
    [InlineData("1230000045", "0123453")]
    [InlineData("1234000006", "0123464")]
    [InlineData("1234500007", "0123457")]
    [InlineData("01234500007", "0123457")]
    [InlineData("1234512345", null)]
    public void UPC_E_wird_aus_UPC_A_komprimiert(string data, string? expected)
    {
        Assert.Equal(expected, ZplInterpreter.UpcE(data));
    }

    [Fact]
    public void MaxiCode_Modus_2_Primaernachricht()
    {
        Assert.Equal("123456789\u001D840\u001D001\u001DREST", ZplInterpreter.MaxiCodeContent(2, "001840123456789REST"));
        var item = Barcode("^BD2,1,1^FD001840123456789REST");
        Assert.Equal(2, item.MaxiCodeMode);
    }

    [Fact]
    public void Zusatzcode_BS_rechts_neben_EAN_13_wird_angefuegt()
    {
        var doc = ImportZpl("^XA^PW812^LL400^BY2^FO50,50^BEN,80,N,N^FD400638133393^FS^FO260,50^BSN,80,N,N^FD12^FS^XZ").Document;
        var item = Assert.IsType<BarcodeItem>(Assert.Single(doc.Items));
        Assert.Equal(Symbology.Ean13Plus2, item.Symbology);
        Assert.Equal("400638133393 12", item.Content);
        var alone = ImportZpl("^XA^FO50,50^BSN,80,N,N^FD12^FS^XZ^XA^FO1,1^A0N,30,30^FDx^FS^XZ");
        Assert.Contains(alone.Report.Entries, e => e.Code == "barcode.addOnAlone");
    }

    [Fact]
    public void Unbekannte_Barcode_Befehle_stehen_im_Bericht()
    {
        var result = ImportZpl("^XA^FO10,10^B1N,N,60,Y,N^FD123^FS^FO10,100^A0N,30,30^FDText^FS^XZ");
        Assert.IsType<TextItem>(Assert.Single(result.Document.Items));
        var entry = Assert.Single(result.Report.Entries, e => e.Code == "barcode.unsupported");
        Assert.Equal(ImportOutcome.Missing, entry.Outcome);
        Assert.Equal("^B1", entry.Arguments[0]);
        Assert.NotNull(entry.Location);
    }

    [Fact]
    public void FT_setzt_den_Barcode_mit_der_Unterkante_der_Striche()
    {
        var item = Barcode("^BCN,60,N^FD123", "^BY2,3,60").Y;
        var typeset = ImportZpl("^XA^BY2,3,60^FT100,160^BCN,60,N^FD123^FS^XZ").Document.Items[0];
        Assert.Equal(item, typeset.Y, 9);
    }

    [Fact]
    public void Feldnummer_im_Barcode_wird_Variable()
    {
        var doc = ImportZpl("^XA^FO10,10^BCN,60,Y^FN7^FD4711^FS^XZ").Document;
        var item = Assert.IsType<BarcodeItem>(Assert.Single(doc.Items));
        Assert.Equal("{FN7}", item.Content);
        var variable = Assert.IsType<Plakette.Core.Data.PromptVariable>(Assert.Single(doc.Variables));
        Assert.Equal("4711", variable.DefaultValue);
        Assert.Empty(Errors(doc));
    }
}
