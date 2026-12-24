// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Production;

namespace Plakette.Tests.Production;

/// <summary>
/// Auftragsdateien (Kapitel 14 FO-227, FO-228, FO-265 … FO-267, DA-316, DA-319, DA-320, DA-629 … DA-633, DF-624): CSV,
/// feste Breite, JSON, XML-Befehle, Zeilenbefehle, Oracle WMS, SAP AII, beliebiges XML, Name=Wert-Blöcke.
/// </summary>
public sealed class CommandFileTests
{
    private static Dictionary<string, string> Values(ProductionJob job) => job.Variables.ToDictionary(v => v.Key, v => v.Value);

    [Fact]
    public void CSV_mit_Kopfzeile_und_Steuerspalten()
    {
        const string csv = "_FORMAT;_PRINTERNAME;_QUANTITY;Artikel;Charge\nversand;Lager;3;4711;L1\n;; ;4712;L2\n";

        var jobs = CommandFiles.Parse(csv, "auftrag.csv", CommandFileFormat.Auto);

        Assert.Equal(2, jobs.Count);
        Assert.Equal("versand", jobs[0].Template);
        Assert.Equal("Lager", jobs[0].Printer);
        Assert.Equal(3, jobs[0].Quantity);
        Assert.Equal(new Dictionary<string, string> { ["Artikel"] = "4711", ["Charge"] = "L1" }, Values(jobs[0]));
        Assert.Null(jobs[1].Template);
        Assert.Null(jobs[1].Quantity);
        Assert.False(jobs[1].Strict);
        Assert.Equal("Datensatz 2 (Zeile 3)", jobs[1].Location);
    }

    [Fact]
    public void Textfilter_mit_fester_Breite_und_Startzeile()
    {
        var options = new HotfolderDefinition
        {
            Text = new TextFileSettings { Structure = TextFileStructure.FixedWidth, HeaderRow = false, StartRow = 2 },
            FixedFields = [new DatabaseField { Name = "Artikel", Offset = 0, Width = 5 }, new DatabaseField { Name = "Text", Offset = 5, Width = 10 }],
        };

        var jobs = CommandFiles.Parse("Kopf der Liste\n4711 Schraube  \n4712 Mutter\n", "liste.txt", CommandFileFormat.Csv, options);

        Assert.Equal(2, jobs.Count);
        Assert.Equal("4711", Values(jobs[0])["Artikel"].Trim());
        Assert.Equal("Mutter", Values(jobs[1])["Text"].Trim());
    }

    [Fact]
    public void JSON_einzeln_Liste_jobs_und_records()
    {
        var single = CommandFiles.ParseJson("""{ "label": "a", "printer": "P", "quantity": 2, "copies": 3, "jobName": "J", "variables": { "X": "1", "N": 5 } }""");
        var list = CommandFiles.ParseJson("""[ { "label": "a" }, { "label": "b", "printToFile": "b.zpl" } ]""");
        var jobs = CommandFiles.ParseJson("""{ "printer": "P", "jobs": [ { "label": "a", "variables": { "X": "1" } } ] }""");
        var records = CommandFiles.ParseJson("""{ "label": "a", "records": [ { "Artikel": "1", "_QUANTITY": 2 }, { "Artikel": "2" } ] }""");
        var flat = CommandFiles.ParseJson("""{ "label": "a", "Artikel": "4711", "Preis": 1.5, "Neu": true }""");

        Assert.Equal(("a", "P", 2, 3, "J"), (single[0].Template, single[0].Printer, single[0].Quantity, single[0].Copies, single[0].JobName));
        Assert.Equal("5", Values(single[0])["N"]);
        Assert.Equal(["a", "b"], list.Select(j => j.Template));
        Assert.Equal("b.zpl", list[1].PrintToFile);
        Assert.Equal("P", jobs[0].Printer);
        Assert.Equal(2, records.Count);
        Assert.Equal("a", records[1].Template);
        Assert.Equal(2, records[0].Quantity);
        Assert.Equal("2", Values(records[1])["Artikel"]);
        Assert.Equal(new Dictionary<string, string> { ["Artikel"] = "4711", ["Preis"] = "1.5", ["Neu"] = "true" }, Values(flat[0]));
        Assert.Throws<CommandFileException>(() => CommandFiles.ParseJson("""{ "quantity": 0 }"""));
        Assert.Throws<CommandFileException>(() => CommandFiles.ParseJson("""{ "variables": [1] }"""));
        Assert.Throws<CommandFileException>(() => CommandFiles.ParseJson("{ kaputt"));
    }

    [Fact]
    public void Eigene_XML_Befehlsdatei_mit_label_print_job_variable_print_to_file()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <commands>
              <label name="versand.plakette"/>
              <printer name="Lager"/>
              <print_job quantity="2"><variable name="Kunde">Muster GmbH</variable></print_job>
              <print_job label="andere.plakette" copies="3"><variable name="Kunde">B</variable><print_to_file>b.zpl</print_to_file></print_job>
            </commands>
            """;

        var jobs = CommandFiles.Parse(xml, "befehle.xml", CommandFileFormat.Auto);

        Assert.Equal(CommandFileFormat.Xml, CommandFiles.Detect("befehle.xml", xml));
        Assert.Equal(2, jobs.Count);
        Assert.Equal(("versand.plakette", "Lager", 2), (jobs[0].Template, jobs[0].Printer, jobs[0].Quantity));
        Assert.Equal("Muster GmbH", Values(jobs[0])["Kunde"]);
        Assert.Equal(("andere.plakette", 3, "b.zpl"), (jobs[1].Template, jobs[1].Copies, jobs[1].PrintToFile));
    }

    [Fact]
    public void Oracle_WMS_erbt_Attribute_und_Menge_ist_ohne_Angabe_1()
    {
        const string xml = """
            <?xml version="1.0" standalone="no"?>
            <!DOCTYPE labels SYSTEM "label.dtd">
            <labels _FORMAT="lpn" _PRINTERNAME="Rampe 1" _JOBNAME="Welle 7">
              <label>
                <variable name="LPN">00123</variable>
                <variable name="Artikel">4711</variable>
              </label>
              <label _FORMAT="karton" _QUANTITY="4">
                <variable name="LPN">00124</variable>
              </label>
            </labels>
            """;

        var jobs = CommandFiles.Parse(xml, "wms.xml", CommandFileFormat.Auto);

        Assert.Equal(CommandFileFormat.OracleXml, CommandFiles.Detect("wms.xml", xml));
        Assert.Equal(2, jobs.Count);
        Assert.Equal(("lpn", "Rampe 1", 1, "Welle 7"), (jobs[0].Template, jobs[0].Printer, jobs[0].Quantity, jobs[0].JobName));
        Assert.Equal(("karton", "Rampe 1", 4), (jobs[1].Template, jobs[1].Printer, jobs[1].Quantity));
        Assert.Equal(["LPN", "Artikel"], CommandFiles.VariableNames(xml, "wms.xml"));
    }

    [Fact]
    public void SAP_AII_wird_wie_Oracle_WMS_gelesen_auch_ohne_Unterstrich()
    {
        const string xml = """<Labels FORMAT="palette" PRINTERNAME="P1"><Label QUANTITY="2"><Variable name="SSCC">1</Variable></Label></Labels>""";

        var jobs = CommandFiles.Parse(xml, "sap.xml", CommandFileFormat.SapXml);

        Assert.Equal(("palette", "P1", 2), (jobs[0].Template, jobs[0].Printer, jobs[0].Quantity));
        Assert.Equal("1", Values(jobs[0])["SSCC"]);
    }

    [Fact]
    public void Beliebiges_XML_jedes_Kindelement_ist_ein_Datensatz()
    {
        const string xml = """<lieferung><position nr="1"><artikel>4711</artikel><_QUANTITY>2</_QUANTITY></position><position nr="2"><artikel>4712</artikel></position></lieferung>""";

        var jobs = CommandFiles.Parse(xml, "daten.xml", CommandFileFormat.Auto);

        Assert.Equal(CommandFileFormat.XmlRecords, CommandFiles.Detect("daten.xml", xml));
        Assert.Equal(2, jobs.Count);
        Assert.Equal(new Dictionary<string, string> { ["nr"] = "1", ["artikel"] = "4711" }, Values(jobs[0]));
        Assert.Equal(2, jobs[0].Quantity);
        Assert.False(jobs[0].Strict);
    }

    [Fact]
    public void XML_ohne_DTD_und_externe_Verweise()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE labels [ <!ENTITY xxe SYSTEM "file:///c:/windows/win.ini"> ]>
            <labels _FORMAT="a"><label><variable name="X">&xxe;</variable></label></labels>
            """;

        // Mit ignorierter DTD ist die Entität unbekannt: Fehler statt Datei lesen
        Assert.Throws<CommandFileException>(() => CommandFiles.Parse(xml, "boese.xml", CommandFileFormat.OracleXml));
    }

    [Fact]
    public void Zeilenbefehle_LABEL_SET_PRINT_PORT_CLEAR()
    {
        const string job = """"
            ; Kommentar
            LABEL "versand.plakette"
            PRINTER "Lager"
            SET Kunde="Muster ""GmbH"""
            SET Ort=Baden
            QUANTITY 2
            PRINT
            CLEAR
            SET Kunde=B
            PORT "b.zpl"
            PRINT 5 2
            """";

        var jobs = CommandFiles.Parse(job, "auftrag.job", CommandFileFormat.Auto);

        Assert.Equal(CommandFileFormat.Job, CommandFiles.Detect("auftrag.txt", job));
        Assert.Equal(2, jobs.Count);
        Assert.Equal(("versand.plakette", "Lager", 2, (string?)null), (jobs[0].Template, jobs[0].Printer, jobs[0].Quantity, jobs[0].PrintToFile));
        Assert.Equal(new Dictionary<string, string> { ["Kunde"] = "Muster \"GmbH\"", ["Ort"] = "Baden" }, Values(jobs[0]));
        Assert.Equal((5, 2, "b.zpl"), (jobs[1].Quantity!.Value, jobs[1].Copies!.Value, jobs[1].PrintToFile));
        Assert.Equal(new Dictionary<string, string> { ["Kunde"] = "B" }, Values(jobs[1]));
        var error = Assert.Throws<CommandFileException>(() => CommandFiles.Parse("LABEL a\nZAUBERN\n", "x.job", CommandFileFormat.Job));
        Assert.Contains("Zeile 2", error.Message);
    }

    [Fact]
    public void Name_Wert_Bloecke_je_Block_ein_Auftrag()
    {
        const string text = "Artikel: 4711\nCharge=L1\n\nArtikel: 4712\n_QUANTITY: 3\n";

        var jobs = CommandFiles.Parse(text, "daten.txt", CommandFileFormat.Auto);

        Assert.Equal(CommandFileFormat.KeyValue, CommandFiles.Detect("daten.txt", text));
        Assert.Equal(2, jobs.Count);
        Assert.Equal(new Dictionary<string, string> { ["Artikel"] = "4711", ["Charge"] = "L1" }, Values(jobs[0]));
        Assert.Equal(3, jobs[1].Quantity);
    }

    [Fact]
    public void Erkennung_nach_Endung_und_Inhalt()
    {
        Assert.Equal(CommandFileFormat.Json, CommandFiles.Detect("x.txt", "  [ {} ]"));
        Assert.Equal(CommandFileFormat.Csv, CommandFiles.Detect("x.csv", "a;b\n1;2"));
        Assert.Equal(CommandFileFormat.Job, CommandFiles.Detect("x.cmd", "irgendwas"));
        Assert.Equal("ab", CommandFiles.Decode([0xEF, 0xBB, 0xBF, (byte)'a', (byte)'b']));
        Assert.Equal("ä", CommandFiles.Decode([0xE4]));
    }

    [Fact]
    public void Ansi_und_Unicode_kommen_unveraendert_an()
    {
        const string text = "Preis;Größe\n5 €;„Größe“ – M\n";
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var utf8 = new System.Text.UTF8Encoding(false);
        Assert.Equal(text, CommandFiles.Decode(System.Text.Encoding.GetEncoding(1252).GetBytes(text)));
        Assert.Equal(text, CommandFiles.Decode(utf8.GetBytes(text)));
        foreach (var encoding in new[] { System.Text.Encoding.UTF8, System.Text.Encoding.Unicode, System.Text.Encoding.BigEndianUnicode })
            Assert.Equal(text, CommandFiles.Decode([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]));
        // Bis zum Wert des Auftrags
        var jobs = CommandFiles.Parse(CommandFiles.Decode(System.Text.Encoding.GetEncoding(1252).GetBytes(text)), "daten.csv", CommandFileFormat.Auto);
        Assert.Equal(new Dictionary<string, string> { ["Preis"] = "5 €", ["Größe"] = "„Größe“ – M" }, Values(Assert.Single(jobs)));
        Assert.Equal("", CommandFiles.Decode([]));
    }
}
