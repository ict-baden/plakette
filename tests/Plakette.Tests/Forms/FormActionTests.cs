// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using static Plakette.Tests.Forms.FormTest;

namespace Plakette.Tests.Forms;

/// <summary>Jede Aktion des Katalogs einzeln (Kapitel 14 FO-229 … FO-287, DF-363 … DF-371, DR-255 … DR-264).</summary>
public sealed class FormActionTests
{
    private static FormAction Set(string variable, string value) => A(FormActionTypes.SetVariable, ("variable", variable), ("value", value));

    private static async Task<string> Message(FormSession session, TestHost host, params FormAction[] actions)
    {
        await session.Run(actions);
        return host.Messages.Count > 0 ? host.Messages[^1].Text : "";
    }

    // ================= Allgemein, Drucker =================

    [Fact]
    public async Task Etikett_oeffnen_nach_Kennung_Name_oder_Datei_und_drucken()
    {
        using var folder = new TempFolder();
        var file = folder.File("extern.plakette");
        var external = Document();
        external.PrimaryLabel.Name = "Extern";
        LabelFile.Save(external, file);
        var (session, host, printing) = Session();

        await session.Run(Open(A(FormActionTypes.PrintLabel)),
            A(FormActionTypes.OpenLabel, [("label", "Artikel")], A(FormActionTypes.PrintLabel)),
            A(FormActionTypes.OpenLabel, [("label", file)], A(FormActionTypes.PrintLabel)));

        NoMessages(host);
        Assert.Equal(3, printing.Sent.Count);
        Assert.Contains("Nr. 4711", printing.Text(0), StringComparison.Ordinal);
        Assert.Contains("^PQ1,0,1,Y", printing.Text(0), StringComparison.Ordinal);
        Assert.Contains("Nr. 4711", printing.Text(2), StringComparison.Ordinal);

        await session.Run(A(FormActionTypes.OpenLabel, [("label", "gibt-es-nicht")], A(FormActionTypes.PrintLabel)));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Drucken_ohne_Etikett_oeffnen_ist_ein_Fehler()
    {
        var (session, host, printing) = Session();
        await session.Run(A(FormActionTypes.PrintLabel));
        Assert.Single(host.Messages);
        Assert.Empty(printing.Sent);
    }

    [Fact]
    public async Task Etikett_drucken_Menge_fest_aus_Variable_Kopien_Saetze_uebersprungen_Metadaten()
    {
        var (session, _, printing) = Session();
        await session.SetValueAsync("Menge", "4", CancellationToken.None);
        await session.Run(Open(
            A(FormActionTypes.PrintLabel, ("quantity", "3"), ("copies", "2")),
            A(FormActionTypes.PrintLabel, ("quantityMode", "variable"), ("quantityVariable", "Menge")),
            A(FormActionTypes.PrintLabel, ("sets", "2"), ("skip", "2"), ("metadata", "Charge 7")),
            A(FormActionTypes.PrintLabel, ("quantityMode", "none"))));

        Assert.Contains("^PQ6,0,1,Y", printing.Text(0), StringComparison.Ordinal);
        Assert.Contains("^PQ4,0,1,Y", printing.Text(1), StringComparison.Ordinal);
        var third = printing.Text(2);
        Assert.Contains("^XA^PQ2,0,1,Y^XZ", third, StringComparison.Ordinal);
        Assert.Contains("^FXCharge 7", third, StringComparison.Ordinal);
        Assert.Equal(2, third.Split("Nr. 4711").Length - 1);
        Assert.Contains("^PQ1,0,1,Y", printing.Text(3), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Etikett_drucken_unbegrenzt_druckt_alle_Datensaetze()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("artikel.csv"), "Nr\n1\n2\n3\n");
        var document = Document();
        document.PrimaryLabel.Databases.Add(new DatabaseSource
        {
            Name = "Db", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = folder.File("artikel.csv") },
            Tables = [new DatabaseTable { Fields = [new DatabaseField { Name = "Nr" }] }],
        });
        document.PrimaryLabel.MainPage.Items.Add(new TextItem { Id = "t2", Content = "{Db.Nr}", X = 5, Y = 15 });
        var (session, host, printing) = Session(document);

        await session.Run(Open(A(FormActionTypes.PrintLabel, ("quantityMode", "unlimited"))));
        NoMessages(host);
        Assert.Equal(3, printing.Text().Split("^XZ").Length - 1);

        var (plain, plainHost, _) = Session();
        await plain.Run(Open(A(FormActionTypes.PrintLabel, ("quantityMode", "unlimited"))));
        Assert.Single(plainHost.Messages);
    }

    [Fact]
    public async Task Etikett_drucken_mit_Kopf_und_Fussetikett_und_Werten_aus_dem_Formular()
    {
        var document = Document();
        var head = SolutionOps.AddLabel(document);
        head.Id = "kopf";
        head.MainPage.Items.Add(new TextItem { Id = "k", Content = "KOPF", X = 1, Y = 1 });
        var (session, _, printing) = Session(document);
        await session.SetValueAsync("Artikel", "0815", CancellationToken.None);
        await session.Run(Open(A(FormActionTypes.PrintLabel, ("headerLabel", "kopf"), ("footerLabel", "kopf"))));

        var text = printing.Text();
        Assert.Equal(2, text.Split("KOPF").Length - 1);
        Assert.True(text.IndexOf("KOPF", StringComparison.Ordinal) < text.IndexOf("Nr. 0815", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Drucker_setzen_und_unbekannter_Drucker()
    {
        var (session, host, printing) = Session();
        await session.Run(Open(A(FormActionTypes.SetPrinter, ("printer", "p2")), A(FormActionTypes.PrintLabel)));
        Assert.Equal("Lager", printing.Sent[0].Printer.Name);
        await session.Run(Open(A(FormActionTypes.SetPrinter, ("printer", "Fehlt"))));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Druck_in_Datei_umleiten_mit_Anhaengen_nur_einmal_und_Nachfrage()
    {
        using var folder = new TempFolder();
        var file = folder.File("druck.zpl");
        var (session, host, printing) = Session();
        await session.Run(Open(A(FormActionTypes.RedirectToFile, ("fileName", file), ("append", "true")), A(FormActionTypes.PrintLabel), A(FormActionTypes.PrintLabel)));
        Assert.Equal(2, File.ReadAllText(file).Split("^XZ").Length - 1);
        Assert.Empty(printing.Sent);

        await session.Run(Open(A(FormActionTypes.RedirectToFile, ("fileName", file), ("allFollowing", "false")), A(FormActionTypes.PrintLabel), A(FormActionTypes.PrintLabel)));
        Assert.Single(printing.Sent);

        host.BrowseResult = folder.File("gefragt.zpl");
        await session.Run(Open(A(FormActionTypes.RedirectToFile, ("askFileName", "true")), A(FormActionTypes.PrintLabel)));
        Assert.True(File.Exists(host.BrowseResult));

        var (blocked, blockedHost, _) = Session(services: s => s with { PrintToFileAllowed = false });
        await blocked.Run(Open(A(FormActionTypes.RedirectToFile, ("fileName", file))));
        Assert.Single(blockedHost.Messages);
    }

    [Fact]
    public async Task Druckereinstellungen_festlegen_oeffnet_den_Dialog_des_Druckers()
    {
        var (session, host, _) = Session();
        await session.Run(Open(A(FormActionTypes.SetPrinter, ("printer", "Lager")), A(FormActionTypes.DefinePrinterSettings)));
        Assert.Equal(["Lager"], host.EditedPrinters);
        host.EditPrinterResult = false;
        await session.Run(Open(A(FormActionTypes.DefinePrinterSettings), Set("Ergebnis", "nie")));
        Assert.Equal("", session.Values.Get("Ergebnis"));
        NoMessages(host);
    }

    [Fact]
    public async Task Etikett_im_Drucker_speichern_Store_Recall_Datei_und_Prüfungen()
    {
        using var folder = new TempFolder();
        var (session, host, printing) = Session();
        await session.Run(Open(A(FormActionTypes.StoreLabel, ("storedName", "ART1"), ("storeVariant", "R:"), ("mode", "storeRecall"), ("resultVariable", "Ergebnis"))));
        NoMessages(host);
        var stored = printing.Text();
        Assert.Contains("^DFR:ART1.ZPL^FS", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("^PQ", stored, StringComparison.Ordinal);
        Assert.Contains("^XFR:ART1.ZPL^FS", session.Values.Get("Ergebnis"), StringComparison.Ordinal);

        await session.Run(Open(A(FormActionTypes.StoreLabel, ("storedName", "ART2"), ("mode", "storeRecall"), ("recallFormat", "xml"), ("resultVariable", "Ergebnis"))));
        Assert.Contains("_FORMAT=\"E:ART2.ZPL\"", session.Values.Get("Ergebnis"), StringComparison.Ordinal);
        Assert.Contains("<variable name=\"Artikel\">", session.Values.Get("Ergebnis"), StringComparison.Ordinal);

        var file = folder.File("store.zpl");
        await session.SetValueAsync("Ergebnis", "file", CancellationToken.None);
        await session.Run(Open(A(FormActionTypes.StoreLabel, ("storedName", "ART3"), ("method", "{Ergebnis}"), ("fileName", file), ("mode", "printStream"))));
        Assert.Contains("^PQ1", File.ReadAllText(file), StringComparison.Ordinal);

        await session.Run(Open(A(FormActionTypes.StoreLabel, ("storedName", "zu-lang-name"))));
        Assert.Single(host.Messages);
        // Zusammenführung B10/B16: Store über B10 – Felder mit ^FN, geladene Schriften mitspeichern geht jetzt
        await session.Run(Open(A(FormActionTypes.StoreLabel, ("storedName", "A"), ("storeFonts", "true"))));
        Assert.Single(host.Messages);

        // Die Kopie für die mitgespeicherten Schriften kennt den Ordner der Datei weiter (Bild mit relativem Pfad)
        var pictures = folder.File("bilder.plakette");
        Printing.LabelPictureFolderTests.WithPictures(folder);
        await session.Run(A(FormActionTypes.OpenLabel, [("label", pictures)], A(FormActionTypes.StoreLabel, ("storedName", "B"), ("storeFonts", "true"))));
        Assert.Single(host.Messages);
        Assert.Contains("^GF", printing.Text(), StringComparison.Ordinal);

        var (blocked, blockedHost, _) = Session(services: s => s with { StoreAllowed = false });
        await blocked.Run(Open(A(FormActionTypes.StoreLabel, ("storedName", "A"))));
        Assert.Single(blockedHost.Messages);
    }

    [Fact]
    public async Task Dokument_oder_Programm_oeffnen_nur_mit_Richtlinie_und_vorhandener_Datei()
    {
        using var folder = new TempFolder();
        var file = folder.File("hilfe.txt");
        File.WriteAllText(file, "x");
        var started = new List<(ProcessStartInfo Info, bool Wait)>();
        var (session, host, _) = Session(services: s => s with { StartProcess = (info, wait, _) => { started.Add((info, wait)); return Task.FromResult(3); } },
            policy: FormActionPolicy.ConfirmAll);
        await session.Run(A(FormActionTypes.OpenDocument, ("file", file), ("waitForExit", "true"), ("hideWindow", "true"), ("exitCodeVariable", "Ergebnis")));

        var (info, wait) = Assert.Single(started);
        Assert.Equal(file, info.FileName);
        Assert.True(wait);
        Assert.Equal(ProcessWindowStyle.Hidden, info.WindowStyle);
        Assert.Equal("3", session.Values.Get("Ergebnis"));
        Assert.Equal(FormRisk.StartProgram, Assert.Single(host.Confirms).Risk);

        await session.Run(A(FormActionTypes.OpenDocument, ("file", folder.File("fehlt.exe"))));
        await session.Run(A(FormActionTypes.OpenDocument, ("file", "javascript:alert(1)")));
        Assert.Single(started);
        Assert.Equal(2, host.Messages.Count);
    }

    [Fact]
    public async Task Meldung_mit_Titel_Text_Schaltflaechen_Symbol_und_Antwort()
    {
        var (session, host, _) = Session();
        host.Answer = "yes";
        await session.Run(A(FormActionTypes.Message, ("title", "Frage"), ("text", "Menge {Menge}?"), ("buttons", "yesNo"), ("icon", "question"), ("resultVariable", "Ergebnis")));
        Assert.Equal(("Frage", "Menge 1?", "yesNo", "question"), Assert.Single(host.Messages));
        Assert.Equal("yes", session.Values.Get("Ergebnis"));
    }

    [Fact]
    public async Task Skript_ausfuehren_ist_eine_Formel_Python_wird_uebersetzt()
    {
        var (session, host, _) = Session();
        await session.Run(A(FormActionTypes.ExecuteScript, ("script", "Menge*6"), ("resultVariable", "Ergebnis")));
        Assert.Equal("6", session.Values.Get("Ergebnis"));
        await session.Run(A(FormActionTypes.ExecuteScript, ("scriptLanguage", "python"), ("script", "str(Menge) + \"x\""), ("resultVariable", "Ergebnis")));
        NoMessages(host);
        Assert.Equal("1x", session.Values.Get("Ergebnis"));
        await session.Run(A(FormActionTypes.ExecuteScript, ("scriptLanguage", "python"), ("script", "import os\nos.system('calc')")));
        Assert.Single(host.Messages);
    }

    // ================= Variablen =================

    [Fact]
    public async Task Variable_setzen_mit_Wert_Schrittweite_und_Wiederholung()
    {
        var (session, _, _) = Session();
        await session.Run(Set("Ergebnis", "A-{Menge}"));
        Assert.Equal("A-1", session.Values.Get("Ergebnis"));

        var step = A(FormActionTypes.SetVariable, ("variable", "Menge"), ("step", "5"), ("repeat", "2"));
        await session.Run(A(FormActionTypes.ForLoop, [("start", "1"), ("end", "4")], step));
        Assert.Equal("11", session.Values.Get("Menge"));
    }

    [Theory]
    [InlineData("1,5", "2.5")]
    [InlineData("1.5", "2.5")]
    [InlineData("1.234,5", "1235.5")]
    public async Task Schrittweite_auf_einer_Zahl_mit_Nachkommastellen(string value, string expected)
    {
        var (session, host, _) = Session();
        await session.Run(Set("Ergebnis", value), A(FormActionTypes.SetVariable, ("variable", "Ergebnis"), ("step", "1")));
        NoMessages(host);
        Assert.Equal(expected, session.Values.Get("Ergebnis"));
    }

    [Fact]
    public async Task Variablen_leeren_nur_innerhalb_Etikett_oeffnen()
    {
        var (session, host, _) = Session();
        await session.Run(Open(A(FormActionTypes.ClearVariables)));
        Assert.Equal("", session.Values.Get("Artikel"));
        await session.Run(Set("Menge", "3"), Open(A(FormActionTypes.ClearVariables, ("variables", "Menge"))));
        Assert.Equal("", session.Values.Get("Menge"));
        await session.Run(A(FormActionTypes.ClearVariables));
        Assert.Single(host.Messages);
    }

    [Theory]
    [InlineData("trim", " ab ", "", "", 0, 0, "ab")]
    [InlineData("trimStart", "00ab", "0", "", 0, 0, "ab")]
    [InlineData("trimEnd", "ab--", "-", "", 0, 0, "ab")]
    [InlineData("upper", "ab", "", "", 0, 0, "AB")]
    [InlineData("lower", "AB", "", "", 0, 0, "ab")]
    [InlineData("padLeft", "7", "", "", 0, 3, "  7")]
    [InlineData("replace", "a-b-c", "-", "+", 0, 0, "a+b+c")]
    [InlineData("remove", "abcdef", "", "", 1, 2, "adef")]
    [InlineData("insert", "abef", "cd", "", 2, 0, "abcdef")]
    [InlineData("substring", "abcdef", "", "", 2, 3, "cde")]
    public async Task Zeichenkette_bearbeiten(string operation, string value, string text, string with, int position, int length, string expected)
    {
        var (session, _, _) = Session();
        await session.SetValueAsync("Ergebnis", value, CancellationToken.None);
        await session.Run(A(FormActionTypes.StringManipulation, ("variables", "Ergebnis"), ("operation", operation), ("text", text), ("replaceWith", with),
            ("position", position.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("length", length.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Equal(expected, session.Values.Get("Ergebnis"));
    }

    [Fact]
    public async Task Variablenwerte_speichern_und_laden()
    {
        using var folder = new TempFolder();
        var file = folder.File("werte.csv");
        var (session, _, _) = Session();
        await session.SetValueAsync("Menge", "5", CancellationToken.None);
        await session.SetValueAsync("Ergebnis", "a,b", CancellationToken.None);
        await session.Run(A(FormActionTypes.SaveVariableData, ("file", file), ("variables", "Menge,Ergebnis")));
        Assert.Equal("Menge,Ergebnis\n5,\"a,b\"\n", File.ReadAllText(file));
        await session.SetValueAsync("Menge", "6", CancellationToken.None);
        await session.Run(A(FormActionTypes.SaveVariableData, ("file", file), ("variables", "Menge,Ergebnis"), ("createNew", "false")));
        Assert.Equal("Menge,Ergebnis\n5,\"a,b\"\n6,\"a,b\"\n", File.ReadAllText(file));

        var (other, _, _) = Session();
        await other.Run(A(FormActionTypes.LoadVariableData, ("file", file)));
        Assert.Equal("6", other.Values.Get("Menge"));
        Assert.Equal("a,b", other.Values.Get("Ergebnis"));
        File.WriteAllText(folder.File("paare.txt"), "Menge=9\nArtikel=1234\n");
        await other.Run(A(FormActionTypes.LoadVariableData, ("file", folder.File("paare.txt")), ("variables", "Menge")));
        Assert.Equal("9", other.Values.Get("Menge"));
        Assert.Equal("4711", other.Values.Get("Artikel"));
    }

    [Fact]
    public async Task Druckparameter_setzen_Schwaerzung_Geschwindigkeit_Versatz()
    {
        var (session, _, printing) = Session();
        session.Tracing = true;
        await session.Run(Open(A(FormActionTypes.SetPrintParameter, ("darkness", "20"), ("speed", "5"), ("offsetX", "1,5"), ("paperBin", "2")), A(FormActionTypes.PrintLabel)));
        var text = printing.Text();
        Assert.Contains("~SD20", text, StringComparison.Ordinal);
        Assert.Contains("^PR5", text, StringComparison.Ordinal);
        Assert.Contains(session.Trace, t => t.Kind == FormTraceKind.Warning);
        // Die Kopie des geöffneten Etiketts ändert sich, nicht die Datei
        Assert.Null(session.Document.PrimaryLabel.Setup.Darkness);
    }

    // ================= Stapeldruck =================

    [Fact]
    public async Task PDF_Dokument_drucken_eine_Seite_je_Etikett()
    {
        using var folder = new TempFolder();
        var file = folder.File("lieferschein.pdf");
        File.WriteAllBytes(file, Plakette.Tests.Rendering.Images.ImageFixtures.Pdf(pages: 2));
        var (session, host, printing) = Session();
        await session.Run(A(FormActionTypes.PrintPdf, ("file", file)));
        NoMessages(host);
        Assert.Equal(2, printing.Text().Split("^XZ").Length - 1);
        Assert.Contains("^GFA", printing.Text(), StringComparison.Ordinal);

        File.WriteAllText(folder.File("kein.pdf"), "nein");
        await session.Run(A(FormActionTypes.PrintPdf, ("file", folder.File("kein.pdf"))));
        Assert.Single(host.Messages);
    }

    private sealed class FakePdf : ILabelExporter
    {
        public List<string> Labels { get; } = [];
        public string Id => "pdf";
        public string DisplayName => "PDF";
        public IReadOnlyList<string> Extensions => [".pdf"];
        public ExportResult Export(LabelDocument document, Stream output, ExportOptions options, CancellationToken cancellationToken)
        {
            var text = options.Data?.Values.GetValueOrDefault("Artikel") ?? "";
            Labels.Add(text);
            output.Write(Encoding.ASCII.GetBytes("%PDF " + text));
            return new ExportResult(output.Length, []);
        }
    }

    [Fact]
    public async Task Druck_in_PDF_umleiten_mit_dem_PDF_Export()
    {
        using var folder = new TempFolder();
        var pdf = new FakePdf();
        var (session, host, printing) = Session(services: s => s with { FindExporter = id => id == "pdf" ? pdf : null });
        await session.Run(Open(A(FormActionTypes.RedirectToPdf, ("fileName", folder.File("a.pdf"))), A(FormActionTypes.PrintLabel, ("quantity", "2"))));
        NoMessages(host);
        Assert.Empty(printing.Sent);
        Assert.Equal(2, pdf.Labels.Count);
        Assert.Equal(2, folder.FileNames().Length);

        var (without, withoutHost, _) = Session(services: s => s with { FindExporter = _ => null });
        await without.Run(Open(A(FormActionTypes.RedirectToPdf, ("fileName", folder.File("b.pdf")))));
        Assert.Single(withoutHost.Messages);
    }

    [Fact]
    public async Task Etikettenvorschau_als_Bild_in_Variable_oder_Datei()
    {
        using var folder = new TempFolder();
        var (session, host, _) = Session();
        await session.Run(Open(A(FormActionTypes.PreviewLabel, ("variable", "Ergebnis"), ("width", "200"))));
        var png = Convert.FromBase64String(session.Values.Get("Ergebnis")!);
        Assert.Equal(0x89, png[0]);
        using (var bitmap = SkiaSharp.SKBitmap.Decode(png)) Assert.InRange(bitmap.Width, 195, 205);
        await session.Run(Open(A(FormActionTypes.PreviewLabel, ("target", "file"), ("fileName", folder.File("v.jpg")), ("format", "jpg"))));
        Assert.Equal(0xFF, File.ReadAllBytes(folder.File("v.jpg"))[0]);
        await session.Run(Open(A(FormActionTypes.PreviewLabel, ("backSide", "true"), ("variable", "Ergebnis"))));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Etikettangaben_abrufen_als_JSON()
    {
        var (session, _, _) = Session();
        await session.SetValueAsync("Artikel", "42", CancellationToken.None);
        await session.Run(Open(A(FormActionTypes.GetLabelInfo, ("variable", "Ergebnis"))));
        var info = JsonNode.Parse(session.Values.Get("Ergebnis")!)!;
        Assert.Equal("etikett", (string?)info["id"]);
        Assert.Equal(100, (double?)info["widthMm"]);
        Assert.Equal("Artikel", (string?)info["variables"]![0]!["name"]);
        Assert.Equal("42", (string?)info["variables"]![0]!["value"]);
        Assert.Equal("Zebra", (string?)info["printer"]);
    }

    [Fact]
    public async Task Etikett_Variante_erzeugen_feste_Werte_ausser_den_Druckzeit_Variablen()
    {
        using var folder = new TempFolder();
        var document = Document();
        document.PrimaryLabel.Variables.Add(new PromptVariable { Name = "Charge" });
        var (session, _, _) = Session(document);
        await session.SetValueAsync("Artikel", "77", CancellationToken.None);
        await session.Run(Open(A(FormActionTypes.CreateLabelVariant, ("fileName", folder.File("variante")), ("printTimeVariables", "Charge"))));
        var variant = LabelFile.Load(folder.File("variante.plakette"));
        Assert.Equal("77", Assert.IsType<ConstantVariable>(variant.Variables[0]).Value);
        Assert.IsType<PromptVariable>(variant.Variables[1]);
    }

    [Fact]
    public async Task Sitzungsdruck_sammelt_alle_Druckvorgaenge_in_einem_Auftrag()
    {
        var (session, _, printing) = Session();
        await session.Run(Open(A(FormActionTypes.SessionPrint, [], A(FormActionTypes.PrintLabel), Set("Artikel", "2"), A(FormActionTypes.PrintLabel))));
        var sent = Assert.Single(printing.Sent);
        var text = Encoding.UTF8.GetString(sent.Data);
        Assert.Contains("Nr. 4711", text, StringComparison.Ordinal);
        Assert.Contains("Nr. 2", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Druckerstatus_in_Variablen()
    {
        var document = Document();
        foreach (var name in new[] { "Status", "Bereit", "Papier", "Kopf" }) document.SolutionVariables.Add(new PromptVariable { Name = name });
        var (session, host, printing) = Session(document);
        printing.StatusAnswer = "\u0002030,1,0,0245,000,0,0,0,000,0,0,0\u0003\r\n\u0002000,0,1,0,0,2,4,0,00000000,1,000\u0003\r\n\u00021234,0\u0003\r\n";
        await session.Run(A(FormActionTypes.PrinterStatus, ("statusVariable", "Status"), ("readyVariable", "Bereit"), ("paperOutVariable", "Papier"), ("headOpenVariable", "Kopf")));
        NoMessages(host);
        Assert.Equal("false", session.Values.Get("Bereit"));
        Assert.Equal("true", session.Values.Get("Papier"));
        Assert.Equal("true", session.Values.Get("Kopf"));
        Assert.Contains(Plakette.Core.Resources.FormStrings.Form_Status_PaperOut, session.Values.Get("Status"), StringComparison.Ordinal);

        printing.StatusAnswer = null;
        await session.Run(A(FormActionTypes.PrinterStatus, ("statusVariable", "Status")));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Eigene_Befehle_senden_und_per_Schalter_abschalten()
    {
        var (session, _, printing) = Session();
        await session.Run(Open(A(FormActionTypes.SendCustomCommands, ("commands", "~JA<CR>"))));
        Assert.Equal("~JA\r", printing.Text());

        var (blocked, host, _) = Session(services: s => s with { CustomZplAllowed = false });
        await blocked.Run(Open(A(FormActionTypes.SendCustomCommands, ("commands", "~JA"))));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Daten_an_Drucker_senden_eigene_Daten_Variable_Datei()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("a.zpl"), "^XA^XZ");
        var (session, _, printing) = Session();
        await session.SetValueAsync("Ergebnis", "^XA^FDvar^XZ", CancellationToken.None);
        await session.Run(A(FormActionTypes.SendDataToPrinter, ("data", "^XA^FD{Menge}^XZ"), ("printer", "Lager")),
            A(FormActionTypes.SendDataToPrinter, ("source", "variable"), ("variable", "Ergebnis")),
            A(FormActionTypes.SendDataToPrinter, ("source", "file"), ("file", folder.File("a.zpl"))));
        Assert.Equal("^XA^FD1^XZ", printing.Text(0));
        Assert.Equal("Lager", printing.Sent[0].Printer.Name);
        Assert.Equal("^XA^FDvar^XZ", printing.Text(1));
        Assert.Equal("^XA^XZ", printing.Text(2));
    }

    [Fact]
    public async Task Netzwerkdrucker_einrichten()
    {
        var (session, host, _) = Session();
        await session.Run(A(FormActionTypes.AddNetworkPrinter, ("name", "Neu"), ("host", "10.0.0.9"), ("port", "6101"), ("dpi", "300")));
        var printer = Assert.Single(host.AddedPrinters);
        Assert.Equal(("Neu", "10.0.0.9:6101", 300), (printer.Name, printer.Address, printer.Dpi));
        await session.Run(A(FormActionTypes.AddNetworkPrinter, ("name", "X"), ("host", "h"), ("dpi", "100")));
        Assert.Single(host.Messages);
    }

    // ================= Konnektivität =================

    [Fact]
    public async Task Daten_an_TCP_Port_senden_mit_Antwort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[100];
            int read = await stream.ReadAsync(buffer);
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("OK:" + text));
            return text;
        });
        try
        {
            var (session, host, _) = Session();
            await session.Run(A(FormActionTypes.SendTcp, ("host", "127.0.0.1"), ("port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("data", "Menge {Menge}"), ("waitForReply", "true"), ("replyVariable", "Ergebnis")));
            NoMessages(host);
            Assert.Equal("Menge 1", await server);
            Assert.Equal("OK:Menge 1", session.Values.Get("Ergebnis"));
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return await answer(request);
        }
    }

    private sealed class Secrets(string key, string value) : ISecretSource
    {
        public SecretValue? Get(string moduleId, string k) => moduleId == "forms" && k == key ? new SecretValue(value) : null;
    }

    [Fact]
    public async Task HTTP_Anfrage_mit_Methode_Inhalt_Kopffeldern_Anmeldung_Status_und_Antwort()
    {
        var handler = new FakeHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("angelegt") }));
        var (session, host, _) = Session(services: s => s with { HttpHandler = () => handler, Secrets = new Secrets("erp:erp.example:443", "geheim") });
        await session.Run(A(FormActionTypes.HttpRequest, ("url", "https://erp.example/api/{Menge}"), ("method", "POST"), ("content", "{{\"m\":{Menge}}}"),
            ("contentType", "application/json"), ("headers", "X-Station: 7"), ("user", "label"), ("credentialKey", "erp"),
            ("statusVariable", "Ergebnis"), ("responseVariable", "Fehler")));

        NoMessages(host);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://erp.example/api/1", request.RequestUri!.ToString());
        Assert.Equal("{\"m\":1}", body);
        Assert.Equal("7", request.Headers.GetValues("X-Station").Single());
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("label:geheim")), request.Headers.Authorization!.ToString());
        Assert.Equal("201", session.Values.Get("Ergebnis"));
        Assert.Equal("angelegt", session.Values.Get("Fehler"));

        await session.Run(A(FormActionTypes.HttpRequest, ("url", "file:///etc/passwd")));
        await session.Run(A(FormActionTypes.HttpRequest, ("url", "https://user:pw@erp.example/")));
        await session.Run(A(FormActionTypes.HttpRequest, ("url", "https://erp.example/"), ("credentialKey", "fehlt")));
        Assert.Equal(3, host.Messages.Count);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Webdienst_SOAP_mit_Parametern_und_Ergebnis()
    {
        var handler = new FakeHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><PreisResponse xmlns=\"urn:x\"><PreisResult>9,90</PreisResult></PreisResponse></s:Body></s:Envelope>"),
        }));
        var (session, host, _) = Session(services: s => s with { HttpHandler = () => handler });
        await session.Run(A(FormActionTypes.WebService, ("url", "https://erp.example/svc"), ("method", "Preis"), ("namespace", "urn:x"), ("parameters", "Artikel={Artikel}"),
            ("resultVariable", "Ergebnis")));

        NoMessages(host);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Contains("<Artikel>4711</Artikel>", body, StringComparison.Ordinal);
        Assert.Equal("\"urn:x/Preis\"", request.Headers.GetValues("SOAPAction").Single());
        Assert.Equal("9,90", session.Values.Get("Ergebnis"));
        await session.Run(A(FormActionTypes.WebService, ("url", "https://erp.example/svc"), ("method", "a b")));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Serielle_Schnittstelle_senden_und_lesen_mit_Filter()
    {
        var serial = new TestSerial { Reply = Encoding.ASCII.GetBytes("ST,GS,  12.50kg\r\n") };
        var (session, host, _) = Session(services: s => s with { Serial = serial });
        await session.Run(A(FormActionTypes.SendSerial, ("port", "COM3"), ("baudRate", "19200"), ("parity", "even"), ("data", "P<CR>")),
            A(FormActionTypes.ReadSerial, ("port", "COM3"), ("initData", "W"), ("filterStart", "GS,"), ("filterEnd", "<CR>"), ("variable", "Ergebnis")));
        NoMessages(host);
        Assert.Equal(("COM3", 19200, "even"), (serial.Opened[0].Port, serial.Opened[0].BaudRate, serial.Opened[0].Parity));
        Assert.Equal("P\r", Encoding.ASCII.GetString(serial.Written[0]));
        Assert.Equal("W", Encoding.ASCII.GetString(serial.Written[1]));
        Assert.Equal("  12.50kg", session.Values.Get("Ergebnis"));

        var (without, withoutHost, _) = Session();
        await without.Run(A(FormActionTypes.SendSerial, ("port", "COM3")));
        Assert.Single(withoutHost.Messages);
    }

    private static (LabelDocument Document, string Path) SqliteDocument(TempFolder folder)
    {
        var path = folder.File("lager.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Artikel (Nr TEXT PRIMARY KEY, Menge INTEGER); INSERT INTO Artikel VALUES ('4711', 5), ('0815', 2);";
            command.ExecuteNonQuery();
        }
        var document = Document();
        var form = new FormDefinition { Id = "f", Databases = [new DatabaseSource { Name = "Lager", Kind = DatabaseKind.Sqlite, Connection = new DatabaseConnection { FilePath = path } }] };
        document.Forms.Add(form);
        document.StartFormId = "f";
        return (document, path);
    }

    [Fact]
    public async Task SQL_Anweisung_mit_Platzhaltern_als_Parameter_Abfrage_und_Aenderung()
    {
        using var folder = new TempFolder();
        var (document, _) = SqliteDocument(folder);
        var (session, host, _) = Session(document, policy: FormActionPolicy.ConfirmAll);
        await session.OpenAsync("f", false, CancellationToken.None);
        await session.SetValueAsync("Ergebnis", "x'); DROP TABLE Artikel; --", CancellationToken.None);
        await session.Run(A(FormActionTypes.ExecuteSql, ("database", "Lager"), ("mode", "execute"), ("sql", "INSERT INTO Artikel VALUES ({Ergebnis}, {Menge})")),
            A(FormActionTypes.ExecuteSql, ("database", "Lager"), ("sql", "SELECT COUNT(*) FROM Artikel"), ("resultVariable", "Fehler")));
        NoMessages(host);
        Assert.Equal("3", session.Values.Get("Fehler"));
        // SEC-005: auch die Abfrage (Modus query) führt SQL der Datei aus und gilt als Datenbankzugriff
        Assert.Equal([FormRisk.Database, FormRisk.Database], host.Confirms.Select(c => c.Risk));

        await session.Run(A(FormActionTypes.ExecuteSql, ("database", "Lager"), ("sql", "SELECT Nr, Menge FROM Artikel WHERE Nr = {Artikel}"), ("resultVariable", "Fehler")));
        Assert.Equal("Nr,Menge\n4711,5", session.Values.Get("Fehler"));
        await session.Run(A(FormActionTypes.ExecuteSql, ("database", "Fehlt"), ("sql", "SELECT 1")));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Datensatz_aendern_oder_loeschen_ueber_Schluesselfeld()
    {
        using var folder = new TempFolder();
        var (document, _) = SqliteDocument(folder);
        var (session, host, _) = Session(document);
        await session.OpenAsync("f", false, CancellationToken.None);
        await session.Run(A(FormActionTypes.ExecuteTriggerSql, ("database", "Lager"), ("table", "Artikel"), ("field", "Menge"), ("value", "9"), ("keyField", "Nr"), ("keyValue", "{Artikel}")),
            A(FormActionTypes.ExecuteTriggerSql, ("database", "Lager"), ("kind", "deleteRecord"), ("table", "Artikel"), ("keyField", "Nr"), ("keyValue", "0815")),
            A(FormActionTypes.ExecuteSql, ("database", "Lager"), ("sql", "SELECT Nr, Menge FROM Artikel"), ("resultVariable", "Ergebnis")));
        NoMessages(host);
        Assert.Equal("Nr,Menge\n4711,9", session.Values.Get("Ergebnis"));
    }

    // ================= Dateien, XML, Datenfilter =================

    [Fact]
    public async Task Datei_lesen_speichern_anhaengen_und_loeschen()
    {
        using var folder = new TempFolder();
        var file = folder.File("sub", "daten.txt");
        var (session, host, _) = Session();
        await session.Run(A(FormActionTypes.SaveFile, ("file", file), ("content", "A{Menge}")),
            A(FormActionTypes.SaveFile, ("file", file), ("content", "B"), ("createNew", "false")),
            A(FormActionTypes.ReadFile, ("file", file), ("variable", "Ergebnis")));
        Assert.Equal("A1B", session.Values.Get("Ergebnis"));
        await session.Run(A(FormActionTypes.DeleteFile, ("file", file)));
        Assert.False(File.Exists(file));
        NoMessages(host);
    }

    [Fact]
    public async Task Datei_lesen_wiederholt_bis_die_Datei_da_ist()
    {
        using var folder = new TempFolder();
        var file = folder.File("spaeter.txt");
        var (session, host, _) = Session();
        var writer = Task.Run(async () => { await Task.Delay(150); File.WriteAllText(file, "da"); });
        await session.Run(A(FormActionTypes.ReadFile, ("file", file), ("variable", "Ergebnis"), ("retries", "20"), ("retryIntervalMs", "50")));
        await writer;
        NoMessages(host);
        Assert.Equal("da", session.Values.Get("Ergebnis"));
    }

    [Fact]
    public async Task Datei_oder_Ordner_auswaehlen_Abbruch_endet_still()
    {
        var (session, host, _) = Session();
        host.BrowseResult = "C:\\neu.txt";
        await session.Run(A(FormActionTypes.BrowseFile, ("variable", "Ergebnis"), ("allowNonExisting", "true"), ("filter", "*.txt")));
        Assert.Equal("C:\\neu.txt", session.Values.Get("Ergebnis"));
        Assert.Equal((false, "*.txt"), (host.Browses[0].Folder, host.Browses[0].Filter));
        host.BrowseResult = null;
        await session.Run(A(FormActionTypes.BrowseFile, ("type", "folder"), ("variable", "Ergebnis")), Set("Ergebnis", "nie"));
        Assert.Equal("C:\\neu.txt", session.Values.Get("Ergebnis"));
        NoMessages(host);
    }

    [Fact]
    public async Task XML_umwandeln_ohne_Skripte()
    {
        const string xslt = "<xsl:stylesheet version=\"1.0\" xmlns:xsl=\"http://www.w3.org/1999/XSL/Transform\"><xsl:output method=\"text\"/>"
            + "<xsl:template match=\"/\"><xsl:value-of select=\"/a/b\"/></xsl:template></xsl:stylesheet>";
        var (session, host, _) = Session();
        await session.Run(A(FormActionTypes.XmlTransform, ("source", "<a><b>{Menge}</b></a>"), ("xslt", xslt), ("variable", "Ergebnis")));
        Assert.Equal("1", session.Values.Get("Ergebnis"));
        const string script = "<xsl:stylesheet version=\"1.0\" xmlns:xsl=\"http://www.w3.org/1999/XSL/Transform\" xmlns:msxsl=\"urn:schemas-microsoft-com:xslt\" xmlns:u=\"urn:u\">"
            + "<msxsl:script language=\"C#\" implements-prefix=\"u\">public string X() { return \"böse\"; }</msxsl:script>"
            + "<xsl:template match=\"/\"><xsl:value-of select=\"u:X()\"/></xsl:template></xsl:stylesheet>";
        await session.Run(A(FormActionTypes.XmlTransform, ("source", "<a/>"), ("xslt", script), ("variable", "Ergebnis")));
        Assert.NotEqual("böse", session.Values.Get("Ergebnis"));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Datenfilter_und_fuer_jeden_Datenblock()
    {
        var (session, host, _) = Session();
        var loop = A(FormActionTypes.ForEachDataBlock, [], Set("Ergebnis", "{Ergebnis}{Artikel}/{Menge};"));
        await session.Run(A(FormActionTypes.UseDataFilter, [("data", "Nr;Anzahl\n11;2\n12;3"), ("separator", ";"), ("mapping", "Nr=Artikel\nAnzahl=Menge")], loop));
        Assert.Equal("11/2;12/3;", session.Values.Get("Ergebnis"));

        await session.SetValueAsync("Ergebnis", "", CancellationToken.None);
        await session.Run(A(FormActionTypes.UseDataFilter, [("filterKind", "regex"), ("data", "A=1 A=2 A=3"), ("pattern", "A=(?<Menge>\\d)")],
            A(FormActionTypes.ForEachDataBlock, [], Set("Ergebnis", "{Ergebnis}{Menge}"))));
        Assert.Equal("123", session.Values.Get("Ergebnis"));
        await session.Run(A(FormActionTypes.ForEachDataBlock));
        Assert.Single(host.Messages);
    }

    // ================= Ablaufsteuerung =================

    [Fact]
    public async Task Fuer_jeden_Datensatz_mit_Zuordnung_und_Nummer()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("a.csv"), "Nr,Anzahl\n7,1\n8,2\n");
        var document = Document();
        document.Forms.Add(new FormDefinition { Id = "f", Databases = [new DatabaseSource { Name = "A", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = folder.File("a.csv") } }] });
        var (session, host, printing) = Session(document);
        await session.OpenAsync("f", false, CancellationToken.None);
        var loop = A(FormActionTypes.ForEachRecord, [("database", "A"), ("mapping", "Nr=Artikel"), ("indexVariable", "Menge")],
            Set("Ergebnis", "{Ergebnis}{Menge}:{Artikel}:{A.Anzahl} "), Open(A(FormActionTypes.PrintLabel)));
        await session.Run(loop);
        NoMessages(host);
        Assert.Equal("1:7:1 2:8:2 ", session.Values.Get("Ergebnis"));
        Assert.Contains("Nr. 8", printing.Text(1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zaehlschleife_abwaerts_und_Grenzen()
    {
        var (session, host, _) = Session();
        await session.Run(A(FormActionTypes.ForLoop, [("start", "5"), ("end", "1"), ("step", "-2"), ("variable", "Menge")], Set("Ergebnis", "{Ergebnis}{Menge}")));
        Assert.Equal("531", session.Values.Get("Ergebnis"));
        await session.Run(A(FormActionTypes.ForLoop, ("step", "0")));
        await session.Run(A(FormActionTypes.ForLoop, ("start", "1"), ("end", "99999999")));
        Assert.Equal(2, host.Messages.Count);
    }

    // ================= Formular =================

    private static FormDefinition TableForm(string csv)
    {
        var form = new FormDefinition { Id = "f", Databases = [new DatabaseSource { Name = "Kunden", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = csv } }] };
        var table = FormAccess.NewObject(form, FormObjectTypes.DatabaseTable, 10, 10);
        table.Id = "tab";
        table.Set("database", "Kunden");
        table.Columns.Add(new FormTableColumn { Field = "Name", Variable = "Ergebnis" });
        form.Objects.Add(table);
        var edit = FormAccess.NewObject(form, FormObjectTypes.EditField, 10, 300);
        edit.Id = "edit";
        form.Objects.Add(edit);
        return form;
    }

    [Fact]
    public async Task Tabellenzeilen_waehlen_abrufen_durchlaufen_aktualisieren_importieren()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("k.csv"), "Nr,Name\n1,Anna\n2,Bert\n3,Carl\n");
        var (session, host, _) = Session();
        await OpenForm(session, TableForm(folder.File("k.csv")));

        await session.Run(A(FormActionTypes.SelectTableRow, ("table", "tab"), ("field", "Name"), ("value", "bert")),
            A(FormActionTypes.GetSelectedTableRow, ("table", "tab"), ("variable", "Menge")),
            A(FormActionTypes.GetSelectedTableRow, ("table", "tab"), ("mode", "field"), ("field", "Name"), ("variable", "Fehler")));
        Assert.Equal("2", session.Values.Get("Menge"));
        Assert.Equal("Bert", session.Values.Get("Fehler"));
        Assert.Contains("tab", host.ObjectChanges);

        await session.Run(A(FormActionTypes.SelectTableRow, ("table", "tab"), ("rowNumber", "3"), ("selection", "add")),
            A(FormActionTypes.ForEveryTableRecord, [("table", "tab")], Set("Fehler", "{Fehler}+{Ergebnis}")));
        Assert.Equal("Bert+Bert+Carl", session.Values.Get("Fehler"));

        await session.SetValueAsync("Fehler", "", CancellationToken.None);
        await session.Run(A(FormActionTypes.ForEveryTableRecord, [("table", "tab"), ("selectedOnly", "false")], Set("Fehler", "{Fehler}{Kunden.Nr}")));
        Assert.Equal("123", session.Values.Get("Fehler"));

        File.WriteAllText(folder.File("k.csv"), "Nr,Name\n9,Zoe\n");
        await session.Run(A(FormActionTypes.RefreshTable, ("table", "tab")));
        Assert.Equal(1, session.Database("Kunden")!.Records.Count);

        File.WriteAllText(folder.File("neu.csv"), "Nr,Name\n5,Eva\n6,Finn\n");
        await session.Run(A(FormActionTypes.ImportIntoTable, ("table", "tab"), ("file", folder.File("neu.csv"))));
        Assert.Equal(["Nr", "Name"], session.Database("Kunden")!.Records.Columns);
        Assert.Equal(2, session.Database("Kunden")!.Records.Count);

        await session.Run(A(FormActionTypes.SelectTableRow, ("table", "tab"), ("field", "Name"), ("value", "niemand")));
        await session.Run(A(FormActionTypes.GetSelectedTableRow, ("table", "edit"), ("variable", "Menge")));
        Assert.Equal(2, host.Messages.Count);
    }

    [Fact]
    public async Task Fokus_verschieben_auf_erstes_oder_bestimmtes_Objekt()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("k.csv"), "Nr\n1\n");
        var (session, host, _) = Session();
        await OpenForm(session, TableForm(folder.File("k.csv")));
        await session.Run(A(FormActionTypes.MoveFocus), A(FormActionTypes.MoveFocus, ("target", "object"), ("object", "edit")));
        Assert.Equal([null, "edit"], host.Focus);
        await session.Run(A(FormActionTypes.MoveFocus, ("target", "object"), ("object", "fehlt")));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Anderes_Formular_oeffnen_mit_Verlauf_und_Zuruecksetzen()
    {
        var document = Document();
        document.Forms.Add(new FormDefinition { Id = "eins", Name = "Eins" });
        document.Forms.Add(new FormDefinition { Id = "zwei", Name = "Zwei", Events = [new FormEventBinding { Event = FormEvents.Loaded, Actions = [Set("Ergebnis", "geladen")] }] });
        var (session, host, _) = Session(document);
        await session.OpenAsync("eins", false, CancellationToken.None);
        await session.SetValueAsync("Menge", "9", CancellationToken.None);
        await session.Run(A(FormActionTypes.OpenForm, ("form", "zwei"), ("returnToPrevious", "true"), ("resetValues", "true")));

        Assert.Equal("zwei", session.Current!.Id);
        Assert.Equal("geladen", session.Values.Get("Ergebnis"));
        Assert.Equal("1", session.Values.Get("Menge"));
        Assert.Equal(["eins"], session.History);
        Assert.True(await session.ReturnAsync(CancellationToken.None));
        Assert.Equal("eins", session.Current!.Id);
        Assert.False(await session.ReturnAsync(CancellationToken.None));
        await session.Run(A(FormActionTypes.OpenForm, ("form", "fehlt")));
        Assert.Single(host.Messages);
    }

    [Fact]
    public async Task Formular_uebersetzen_ersetzt_Beschriftungen()
    {
        var form = new FormDefinition { Id = "f" };
        form.Set("translations", "en|Drucken=Print\nfr|Drucken=Imprimer");
        form.Set("title", "Drucken");
        var button = FormAccess.NewObject(form, FormObjectTypes.Button, 0, 0);
        button.Set("caption", "Drucken");
        form.Objects.Add(button);
        var (session, host, _) = Session();
        var current = await OpenForm(session, form);
        await session.Run(A(FormActionTypes.TranslateForm, ("language", "fr")));

        Assert.Equal("Imprimer", current.Objects[0].Get("caption"));
        Assert.Equal("Imprimer", current.Get("title"));
        Assert.Equal("fr", session.Language);
        Assert.Equal("Drucken", form.Objects[0].Get("caption"));
        Assert.Contains(button.Id, host.ObjectChanges);
    }

    [Fact]
    public async Task Objekteigenschaft_setzen_prueft_Art_und_Wert()
    {
        var form = new FormDefinition { Id = "f" };
        var edit = FormAccess.NewObject(form, FormObjectTypes.EditField, 0, 0);
        form.Objects.Add(edit);
        var (session, host, _) = Session();
        var current = await OpenForm(session, form);
        await session.Run(A(FormActionTypes.SetObjectProperty, ("object", edit.Id), ("property", "visible"), ("value", "0")),
            A(FormActionTypes.SetObjectProperty, ("object", edit.Id), ("property", "tooltip"), ("value", "Menge {Menge}")));
        Assert.Equal("false", current.Objects[0].Get("visible"));
        Assert.Equal("Menge 1", current.Objects[0].Get("tooltip"));
        Assert.Equal(2, host.ObjectChanges.Count(id => id == edit.Id));

        await session.Run(A(FormActionTypes.SetObjectProperty, ("object", edit.Id), ("property", "gibtsnicht"), ("value", "1")));
        await session.Run(A(FormActionTypes.SetObjectProperty, ("object", edit.Id), ("property", "alignment"), ("value", "schief")));
        Assert.Equal(2, host.Messages.Count);
    }

    [Fact]
    public async Task Jede_Aktionsart_hat_eine_Ausfuehrung()
    {
        // Keine Art darf in die Meldung „Aktionsart gibt es nicht“ laufen
        foreach (var descriptor in FormCatalog.Actions)
        {
            var (session, host, _) = Session();
            var action = A(descriptor.Type);
            action.IgnoreErrors = true;
            await session.Run(descriptor.Flags.HasFlag(FormActionFlags.Internal) || descriptor.Type == FormActionTypes.Quit ? A(FormActionTypes.Group) : action);
            Assert.DoesNotContain(session.Trace, t => t.Text.Contains(string.Format(Plakette.Core.Resources.FormStrings.Form_Run_ActionUnknown, descriptor.Type), StringComparison.Ordinal));
            Assert.DoesNotContain(host.Messages, m => m.Title == Plakette.Core.Resources.FormStrings.Form_Run_ErrorTitle);
        }
    }
}
