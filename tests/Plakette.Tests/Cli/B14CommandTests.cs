// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Import.Sample;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Cli;

/// <summary>
/// B14 Befehlszeile (Kapitel 14 IC-556 ff.): Stapel-Umwandlung, Import, Migration, Prüfen, Bild, Status, Bibliothek,
/// Vergleich, Verknüpfung, Kennwortschutz, <c>--setzen</c>, <c>--csv</c>, <c>--json</c> und die festen Exitcodes.
/// </summary>
public sealed class B14CommandTests : IDisposable
{
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
    private readonly TempFolder _temp = new();
    private readonly MemoryStream _stdout = new();

    public void Dispose()
    {
        _stdout.Dispose();
        _temp.Dispose();
    }

    private static ModuleCatalog Catalog()
    {
        var catalog = new ModuleCatalog();
        catalog.AddImporter(new SampleImporter());
        return catalog;
    }

    private (int Code, string Out, string Err) Run(string[] args, string? stdin = null, SettingsLayers? layers = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"),
            Clock = Clock,
            OpenStandardOutput = () => _stdout,
            Input = new StringReader(stdin ?? ""),
            Layers = layers ?? SettingsLayers.Empty,
            Modules = Catalog,
            DesktopFolder = _temp.Path,
            ExecutablePath = OperatingSystem.IsWindows() ? @"C:\Programme\Plakette\Plakette.exe" : "/usr/bin/plakette",
        };
        var code = CommandLine.Run(args, context);
        return (code, output.ToString(), error.ToString());
    }

    private (int Code, string Out, string Err) Run(params string[] args) => Run(args, null);

    private static JsonObject Json(string output) => JsonNode.Parse(output)!.AsObject();

    private string Label(string name = "etikett.plakette", string content = "{Kunde}", Action<LabelDocument>? change = null)
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Kunde", DefaultValue = "Muster" });
        document.Items.Add(new TextItem { Name = "Titel", Content = content, X = 2, Y = 2 });
        change?.Invoke(document);
        var path = _temp.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        LabelFile.Save(document, path);
        return path;
    }

    private string Sample(string relative, string text = "text:Hallo")
    {
        var path = _temp.File(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "SAMPLE\n" + text + "\n");
        return path;
    }

    private static SettingsLayers Policy(string key, JsonNode value) =>
        SettingsLayers.Load([], [new FixedSettingsSource("test", new JsonObject { [key] = value })]);

    // ================= Stapel-Umwandlung, Import, Migration =================

    [Fact]
    public void Stapel_Umwandlung_mit_Bericht_je_Datei_und_Exitcode_0()
    {
        Sample("alt/a.sample");
        Sample("alt/unter/b.sample", "text:B\nfont:Arial\nscript:x");
        File.WriteAllText(_temp.File("alt", "notiz.txt"), "nicht lesbar");

        var (code, output, error) = Run("umwandeln", "--stapel", _temp.File("alt"), _temp.File("neu"), "--rekursiv");

        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.True(File.Exists(_temp.File("neu", "a.plakette")));
        Assert.True(File.Exists(_temp.File("neu", "unter", "b.plakette")));
        Assert.Contains("Schrift Arial durch Inter ersetzt", output);
        Assert.Contains("Skript nicht übernommen", output);
        Assert.Contains("2", output);
    }

    [Fact]
    public void Stapel_Umwandlung_als_JSON_mit_teilweise_gescheiterten_Dateien_endet_mit_1()
    {
        Sample("alt/a.sample");
        Sample("alt/b.sample", "locked");
        var (code, output, _) = Run("convert", "--batch", _temp.File("alt"), _temp.File("neu"), "--json");

        Assert.Equal(CommandLine.ExitPartial, code);
        var json = Json(output);
        Assert.Equal("convert.batch", (string?)json["command"]);
        Assert.Equal("partial", (string?)json["status"]);
        Assert.Equal(1, (int)json["result"]!["converted"]!);
        Assert.Equal(1, (int)json["result"]!["failed"]!);
        var files = json["result"]!["files"]!.AsArray();
        Assert.Contains(files, f => (string?)f!["status"] == "failed");
        Assert.Contains(json["messages"]!.AsArray(), m => (string?)m!["code"] == "import.failed");

        // UX-011: Vorhandene Ziele bleiben ohne --ueberschreiben und gelten als übersprungen, nicht als Fehler – nur „b“
        // scheitert wieder → teilweise (1)
        var again = Run("convert", "--batch", _temp.File("alt"), _temp.File("neu"), "--json");
        Assert.Equal(CommandLine.ExitPartial, again.Code);
        var second = Json(again.Out);
        Assert.Equal(1, (int)second["result"]!["skippedExisting"]!);
        Assert.Equal(0, (int)second["result"]!["converted"]!);
        Assert.Contains(second["result"]!["files"]!.AsArray(), f => (string?)f!["status"] == "exists");
    }

    [Fact]
    public void Stapel_Umwandlung_in_die_Bibliothek_legt_Version_1_an()
    {
        Sample("alt/a.sample");
        var root = _temp.File("bib");
        TemplateLibrary.Create(root, new LibraryUser("t", "pc"));

        var (code, _, error) = Run("umwandeln", "--stapel", _temp.File("alt"), "Import", "--bibliothek", root);

        Assert.Equal(0, code);
        Assert.Equal("", error);
        var entry = TemplateLibrary.Open(root, new LibraryUser("t", "pc")).Get("Import/a");
        Assert.Equal(LibraryVersionKind.Import, Assert.Single(entry.Versions).Kind);
    }

    [Fact]
    public void Importieren_einer_Datei_ohne_passendes_Modul_meldet_die_lesbaren_Endungen()
    {
        // Seit B12 liest Plakette ZPL selbst; eine Endung, die kein Modul kennt
        var zpl = _temp.File("x.unbekannt");
        File.WriteAllText(zpl, "^XA^XZ");
        var (code, _, error) = Run("importieren", zpl);
        Assert.Equal(3, code);
        Assert.Contains(".sample", error);

        var sample = Sample("ein.sample");
        Assert.Equal(0, Run("import", sample).Code);
        Assert.True(File.Exists(_temp.File("ein.plakette")));
        Assert.Equal(3, Run("import", sample).Code);
        Assert.Equal(0, Run("import", sample, "--overwrite").Code);
    }

    [Fact]
    public void Migrieren_bringt_Formatversion_1_auf_2_mit_Sicherung()
    {
        var old = _temp.File("alt.plakette");
        File.WriteAllText(old, """{ "formatVersion": 1, "setup": { "widthMm": 40, "heightMm": 20 }, "items": [ { "type": "text", "content": "x" } ] }""");
        Label("neu.plakette");

        var (code, output, _) = Run("migrieren", _temp.Path, "--json");

        Assert.Equal(0, code);
        var json = Json(output);
        Assert.Equal(1, (int)json["result"]!["migrated"]!);
        Assert.Equal(1, (int)json["result"]!["current"]!);
        Assert.Contains("\"formatVersion\": 2", File.ReadAllText(old));
        Assert.True(File.Exists(old + ".v1.bak"));

        // Probe ändert nichts
        File.WriteAllText(_temp.File("alt2.plakette"), """{ "formatVersion": 1, "items": [] }""");
        Assert.Equal(0, Run("migrate", _temp.File("alt2.plakette"), "--dry-run").Code);
        Assert.Contains("\"formatVersion\": 1", File.ReadAllText(_temp.File("alt2.plakette")));
    }

    // ================= Prüfen, Bild =================

    /// <summary>Ein Etikett, dessen Prüfung eine Meldung mit „ und “ ergibt.</summary>
    private string Quoted() => Label("schlecht.plakette", change: d => d.Items.Add(new BarcodeItem { Name = "Prüfcode → €", Symbology = Symbology.Ean13, Content = "abc" }));

    private static List<string> ProblemTexts(string json) => Json(json)["result"]!["files"]![0]!["problems"]!.AsArray().Select(p => (string)p!["text"]!).ToList();

    [Theory]
    [InlineData(850)]
    [InlineData(437)]
    [InlineData(1252)]
    public void Json_uebersteht_jede_Codepage_der_Konsole(int codePage)
    {
        var (code, output, _) = Run("check", Quoted(), "--json");
        Assert.Equal(CommandLine.ExitFound, code);
        Assert.DoesNotContain(output, c => c >= '\u0080');
        // So kommt die Ausgabe durch eine Pipe: in der Codepage der Konsole geschrieben und gelesen
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var encoding = System.Text.Encoding.GetEncoding(codePage);
        Assert.Contains(ProblemTexts(encoding.GetString(encoding.GetBytes(output))), p => p.Contains("„Prüfcode → €“", StringComparison.Ordinal));
    }

    [Fact]
    public void Json_als_ASCII_ist_gleichwertig()
    {
        const string text = "„5 €“ \"x\" \\ C:\\Größe 😀 \u2028";
        var json = CliJson.Write(new System.Text.Json.Nodes.JsonObject { ["Schlüssel"] = text });
        Assert.DoesNotContain(json, c => c >= '\u0080');
        Assert.Equal(text, (string?)Json(json)["Schlüssel"]);
    }

    /// <summary>
    /// Der Weg eines Skripts: cmd mit Codepage 850, einmal in eine Datei und einmal durch eine Pipe
    /// (<c>check</c> liest nur, auch die Einstellungen des Rechners).
    /// </summary>
    [ExeBuiltFact(windowsOnly: true)]
    public void Json_des_Programms_in_Datei_und_Pipe_ist_gueltig()
    {
        Quoted();
        File.WriteAllText(_temp.File("lauf.cmd"), """
            @echo off
            chcp 850 > nul
            cd /d "%~dp0"
            "%PLAKETTE_EXE%" check schlecht.plakette --json > datei.json
            "%PLAKETTE_EXE%" check schlecht.plakette --json | findstr "^" > pipe.json
            "%PLAKETTE_EXE%" --version > version.txt
            """.ReplaceLineEndings("\r\n"));
        // Der Pfad des Programms über die Umgebung: Die Stapeldatei liest cmd in der Codepage 850
        var info = new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/d", "/c", _temp.File("lauf.cmd")]) { CreateNoWindow = true, UseShellExecute = false };
        info.Environment["PLAKETTE_EXE"] = ExeBuiltFactAttribute.ExecutablePath();
        using var process = System.Diagnostics.Process.Start(info)!;
        Assert.True(process.WaitForExit(120_000), "Das Programm endet nicht.");
        foreach (var name in new[] { "datei.json", "pipe.json" })
        {
            var bytes = File.ReadAllBytes(_temp.File(name));
            Assert.NotEmpty(bytes);
            Assert.Equal((byte)'{', bytes[0]);
            Assert.DoesNotContain(bytes, b => b >= 0x80);
            Assert.Contains(ProblemTexts(System.Text.Encoding.ASCII.GetString(bytes)), p => p.Contains("„Prüfcode → €“", StringComparison.Ordinal));
        }
        // Text für Menschen behält in einer Datei das BOM
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(_temp.File("version.txt"))[..3]);
    }

    [Fact]
    public void Pruefen_meldet_0_ohne_Fehler_und_2_mit_Fehlern_ohne_zu_drucken()
    {
        var good = Label();
        var bad = Label("schlecht.plakette", change: d => d.Items.Add(new BarcodeItem { Name = "EAN", Symbology = Symbology.Ean13, Content = "abc" }));

        Assert.Equal(0, Run("pruefen", good).Code);
        var (code, output, _) = Run("check", good, bad, "--json");
        Assert.Equal(CommandLine.ExitFound, code);
        var files = Json(output)["result"]!["files"]!.AsArray();
        Assert.Equal("ok", (string?)files[0]!["status"]);
        Assert.Equal("problems", (string?)files[1]!["status"]);
        Assert.Contains("EAN", files[1]!["problems"]!.ToJsonString());
        Assert.Equal(3, Run("validate", _temp.File("fehlt.plakette")).Code);
    }

    [Fact]
    public void Bild_schreibt_das_Druckbild_als_PNG_und_umwandeln_nach_png_ebenso()
    {
        var label = Label();
        var (code, output, error) = Run("bild", label, _temp.File("a.png"), "--var", "Kunde=Beta", "--json");
        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.Equal(Units.ToDots(50, 203), (int)Json(output)["result"]!["width"]!);
        Assert.Equal(0x89, File.ReadAllBytes(_temp.File("a.png"))[0]);

        Assert.Equal(0, Run("umwandeln", label, _temp.File("b.png")).Code);
        Assert.True(File.Exists(_temp.File("b.png")));
        // PDF braucht einen Exporter (B13); der Katalog dieses Tests hat keinen
        var pdf = Run("convert", label, _temp.File("c.pdf"));
        Assert.Equal(3, pdf.Code);
        Assert.Contains(".pdf", pdf.Err);
    }

    [Fact]
    public void Bild_rechnet_im_Punktraster_der_gebundenen_Sprache()
    {
        // Spezifikation 0.3 §4.6: cab JScript hat echte 300 dpi (dpi / 25,4), ZPL 12 Punkte/mm
        var zpl = Label("zpl.plakette", change: d => d.Setup.Dpi = 300);
        var jscript = Label("jscript.plakette", change: d =>
        {
            d.Setup.Dpi = 300;
            d.Setup.Printer = new PrinterBinding { Language = PrinterLanguage.Jscript };
        });

        var a = Run("bild", zpl, _temp.File("zpl.png"), "--json");
        var b = Run("bild", jscript, _temp.File("jscript.png"), "--json");

        Assert.Equal(0, a.Code);
        Assert.Equal(0, b.Code);
        Assert.Equal(600, (int)Json(a.Out)["result"]!["width"]!);
        Assert.Equal((int)Math.Round(50 * 300 / 25.4, MidpointRounding.AwayFromZero), (int)Json(b.Out)["result"]!["width"]!);
    }

    // ================= --setzen, --csv, --ip/--anzahl, --json =================

    [Fact]
    public void Setzen_aendert_den_Inhalt_nur_fuer_diesen_Lauf_und_nie_die_Datei()
    {
        var label = Label(content: "fest");
        var before = File.ReadAllBytes(label);

        Assert.Equal(0, Run("umwandeln", label, _temp.File("a.zpl"), "--setzen", "Titel=Nur heute").Code);

        Assert.Contains("Nur heute", File.ReadAllText(_temp.File("a.zpl")));
        Assert.Equal(before, File.ReadAllBytes(label));
        var unknown = Run("convert", label, _temp.File("b.zpl"), "--set", "Fehlt=x");
        Assert.Equal(3, unknown.Code);
        Assert.Contains("Titel", unknown.Err);
    }

    [Fact]
    public void Csv_druckt_je_Zeile_ein_Etikett_mit_den_Spalten_als_Eingaben()
    {
        var label = Label();
        File.WriteAllText(_temp.File("daten.csv"), "Kunde;Bemerkung\nAlpha;x\nBeta;y\nGamma;z\n");

        var (code, _, error) = Run("umwandeln", label, _temp.File("a.zpl"), "--csv", _temp.File("daten.csv"), "--kopien", "2");

        Assert.Equal(0, code);
        Assert.Contains("Bemerkung", error);
        var zpl = File.ReadAllText(_temp.File("a.zpl"));
        Assert.Contains("Alpha", zpl);
        Assert.Contains("Beta", zpl);
        Assert.Contains("Gamma", zpl);
        Assert.Equal(3, zpl.Split("^XA").Length - 1);
    }

    [Fact]
    public async Task Ip_und_Anzahl_sind_Kurznamen_fuer_Netzwerk_und_Menge()
    {
        var label = Label();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            return await reader.ReadToEndAsync();
        });

        // Der Testempfänger beantwortet keine Statusabfrage (UX-007): ohne sie
        var (code, _, error) = Run("drucken", label, "--ip", "127.0.0.1:" + port, "--anzahl", "3", "--ohne-status");

        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.Contains("^PQ3", await received);
    }

    [Fact]
    public void Json_fuer_drucken_und_umwandeln_mit_Meldungen_und_Exitcode()
    {
        var label = Label();
        var ok = Run("umwandeln", label, _temp.File("a.zpl"), "--json");
        Assert.Equal(0, ok.Code);
        var json = Json(ok.Out);
        Assert.Equal("convert", (string?)json["command"]);
        Assert.Equal("ok", (string?)json["status"]);
        Assert.Single(json["result"]!["output"]!.AsArray());

        var bad = Run("drucken", label, "--var", "Fehlt=1", "--datei", _temp.File("b.zpl"), "--json");
        Assert.Equal(3, bad.Code);
        Assert.Equal("", bad.Err);
        var error = Json(bad.Out);
        Assert.Equal("error", (string?)error["status"]);
        Assert.Contains(error["messages"]!.AsArray(), m => (string?)m!["level"] == "error" && ((string?)m["text"])!.Contains("Fehlt"));
        Assert.Equal(3, Run("convert", label, "-", "--json").Code);
    }

    // ================= Status =================

    [Fact]
    public async Task Status_liest_die_Antwort_auf_HS_und_meldet_Probleme_mit_2()
    {
        static string Answer(char paperOut, char headOpen) =>
            $"\u0002030,{paperOut},0,1218,000,0,0,0,000,0,0,0\u0003\r\n\u0002001,0,{headOpen},0,0,2,4,0,00000005,1,000\u0003\r\n\u00021234,0\u0003\r\n";
        foreach (var (answer, expected, ready) in new[] { (Answer('0', '0'), 0, true), (Answer('1', '1'), 2, false) })
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buffer = new byte[3];
                await stream.ReadExactlyAsync(buffer);
                Assert.Equal("~HS", Encoding.ASCII.GetString(buffer));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
                await Task.Delay(200);
            });

            var (code, output, _) = Run("status", "--netzwerk", "127.0.0.1:" + port, "--json");
            await server;

            Assert.Equal(expected, code);
            var result = Json(output)["result"]!;
            Assert.Equal(ready, (bool)result["ready"]!);
            Assert.Equal(!ready, (bool)result["paperOut"]!);
            Assert.Equal(!ready, (bool)result["headOpen"]!);
            Assert.Equal(5, (int)result["labelsRemaining"]!);
            Assert.Equal(1218, (int)result["labelLengthDots"]!);
        }
    }

    [Fact]
    public void Status_ohne_Antwort_endet_mit_3()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () => { using var client = await listener.AcceptTcpClientAsync(); await Task.Delay(1500); });
        var (code, _, error) = Run("status", "--network", "127.0.0.1:" + port, "--timeout", "1");
        Assert.Equal(3, code);
        Assert.NotEqual("", error);
        Assert.Throws<FormatException>(() => Core.Printing.Jobs.PrinterStatus.ParseHostStatus("irgendwas"));
    }

    // ================= Bibliothek =================

    [Fact]
    public void Bibliothek_von_der_Befehlszeile_einrichten_hinzufuegen_auschecken_einchecken_vergleichen_zurueckrollen()
    {
        var root = _temp.File("bib");
        Assert.Equal(0, Run("bibliothek", "einrichten", root).Code);
        var label = Label(content: "eins");
        Assert.Equal(0, Run("library", "add", label, "Versand/Paket", "--comment", "erste", "--tag", "versand", "--library", root).Code);
        Assert.Equal(0, Run("library", "checkout", "Versand/Paket", "--library", root).Code);

        var library = TemplateLibrary.Open(root, LibraryUser.Current());
        var document = LabelFile.Load(library.FullPath("Versand/Paket.plakette"));
        ((TextItem)document.Items[0]).Content = "zwei";
        LabelFile.Save(document, library.FullPath("Versand/Paket.plakette"));
        var checkin = Run("library", "checkin", "Versand/Paket", "--comment", "geändert", "--library", root, "--json");
        Assert.Equal(0, checkin.Code);
        Assert.True((bool)Json(checkin.Out)["result"]!["newVersion"]!);

        var diff = Run("library", "diff", "Versand/Paket", "1", "2", "--bild", _temp.File("diff.png"), "--library", root, "--json");
        Assert.Equal(CommandLine.ExitFound, diff.Code);
        Assert.Contains("zwei", Json(diff.Out)["result"]!["changes"]!.ToJsonString());
        Assert.True(File.Exists(_temp.File("diff.png")));

        // UX-013: ohne Bestätigung des Anmeldenamens abgelehnt (4), mit ihr freigegeben
        Assert.Equal(CommandLine.ExitRefused, Run("library", "approve", "Versand/Paket", "--version", "1", "--library", root).Code);
        Assert.Equal(0, Run("library", "approve", "Versand/Paket", "--version", "1", "--library", root, "--confirm", Core.Production.Signature.CurrentUser()).Code);
        Assert.Equal(0, Run("library", "rollback", "Versand/Paket", "1", "--library", root).Code);
        var history = Json(Run("library", "history", "Versand/Paket", "--library", root, "--json").Out);
        Assert.Equal(3, history["result"]!["versions"]!.AsArray().Count);
        Assert.Equal("rollback", (string?)history["result"]!["versions"]![2]!["kind"]);
        Assert.Single(history["result"]!["approvals"]!.AsArray());

        Assert.Equal(0, Run("library", "get", "Versand/Paket", _temp.File("frei.plakette"), "--approved", "--library", root).Code);
        Assert.Equal("eins", ((TextItem)LabelFile.Load(_temp.File("frei.plakette")).Items[0]).Content);

        var list = Json(Run("library", "list", "--library", root, "--json").Out);
        var entry = list["result"]!["templates"]![0]!;
        Assert.Equal("Versand/Paket.plakette", (string?)entry["path"]);
        Assert.Equal(3, (int)entry["latestVersion"]!);
        Assert.Equal("versand", (string?)entry["tags"]![0]);
        Assert.Single(Json(Run("library", "search", "eins", "--library", root, "--json").Out)["result"]!["templates"]!.AsArray());
    }

    [Fact]
    public void Bibliothek_Papierkorb_Schlagwoerter_Verschieben_und_Verbindung()
    {
        var root = _temp.File("bib");
        Run("library", "init", root);
        Run("library", "add", Label(), "a", "--library", root);
        Assert.Equal(0, Run("library", "tags", "a", "--add", "x", "--add", "y", "--library", root).Code);
        Assert.Equal(0, Run("library", "tags", "a", "--remove", "x", "--library", root).Code);
        Assert.Equal(["y"], TemplateLibrary.Open(root, LibraryUser.Current()).Get("a").Tags);
        Assert.Equal(0, Run("library", "move", "a", "Ordner/b", "--library", root).Code);
        Assert.Equal(0, Run("library", "delete", "Ordner/b", "--library", root).Code);
        var trash = Json(Run("library", "trash", "--library", root, "--json").Out)["result"]!["trash"]!.AsArray();
        var id = (string)trash.Single()!["id"]!;
        Assert.Equal(0, Run("library", "restore", id, "--library", root).Code);
        Assert.True(File.Exists(Path.Combine(root, "Ordner", "b.plakette")));
        Assert.Equal(0, Run("library", "test", "--library", root).Code);
        Assert.Equal(3, Run("library", "test", "--library", _temp.File("fehlt")).Code);
        Assert.Equal(3, Run("library", "unbekannt", "--library", root).Code);
        // Ohne --bibliothek gilt die erste Bibliothek der Einstellungen
        SettingsStore.Save(new PlaketteSettings { LibraryFolders = [root] }, _temp.File("einstellungen.json"));
        Assert.Equal(0, Run("library", "list").Code);
    }

    [Fact]
    public void Gesperrte_Vorlage_und_Betriebsart_ohne_Speichern_verweigern_mit_4()
    {
        var root = _temp.File("bib");
        var other = TemplateLibrary.Create(root, new LibraryUser("kollege", "anderer-pc"));
        other.Add("a", LabelFile.SerializeToUtf8(new LabelDocument()), "");
        other.CheckOut("a");

        var locked = Run("library", "checkin", "a", "--library", root, "--json");
        Assert.Equal(CommandLine.ExitRefused, locked.Code);
        Assert.Equal("refused", (string?)Json(locked.Out)["status"]);
        Assert.Equal("library.locked", (string?)Json(locked.Out)["messages"]![0]!["code"]);

        var policy = Policy("operator.mode", "ReadOnly");
        Assert.Equal(CommandLine.ExitRefused, Run(["library", "add", Label(), "b", "--library", root], layers: policy).Code);
        Assert.Equal(CommandLine.ExitRefused, Run(["migrate", _temp.Path], layers: policy).Code);
        // Lesen bleibt erlaubt
        Assert.Equal(0, Run(["library", "list", "--library", root], layers: policy).Code);
    }

    // ================= Vergleich, Verknüpfung, Schutz =================

    [Fact]
    public void Vergleichen_zweier_Etiketten_mit_Unterschiedsbild_und_Abnahmebericht()
    {
        var a = Label("a.plakette", content: "alt");
        var b = Label("b.plakette", content: "neu");
        Assert.Equal(0, Run("vergleichen", a, a).Code);
        var (code, output, _) = Run("compare", a, b, "--image", _temp.File("d.png"), "--report", _temp.File("bericht.md"));
        Assert.Equal(2, code);
        Assert.Contains("alt", output);
        Assert.True(File.Exists(_temp.File("d.png")));
        var report = File.ReadAllText(_temp.File("bericht.md"));
        Assert.StartsWith("# ", report);
        Assert.Contains("d.png", report);
        // Eine fremde Datei über ein Import-Modul
        Assert.Equal(2, Run("compare", a, Sample("x.sample", "text:alt")).Code);
    }

    [Fact]
    public void Verknuepfung_zum_Drucken_auf_den_Desktop()
    {
        var label = Label();
        var (code, output, _) = Run("verknuepfung", label, "--json");
        Assert.Equal(0, code);
        var path = (string)Json(output)["result"]!["shortcut"]!;
        Assert.True(File.Exists(path));
        Assert.StartsWith(_temp.Path, path);
        Assert.Equal(3, Run("shortcut", _temp.File("fehlt.plakette")).Code);
    }

    [Fact]
    public void Schuetzen_liest_das_Kennwort_aus_stdin_und_aufheben_braucht_es()
    {
        var label = Label();
        Assert.Equal(0, Run(["schuetzen", label], stdin: "Geheim\n").Code);
        var document = LabelFile.Load(label);
        Assert.True(DocumentProtector.Verify(document, "Geheim"));
        Assert.DoesNotContain("Geheim", File.ReadAllText(label));

        Assert.Equal(CommandLine.ExitRefused, Run(["protect", label, "--remove"], stdin: "falsch\n").Code);
        Assert.Equal(0, Run(["protect", label, "--remove"], stdin: "Geheim\n").Code);
        Assert.Null(LabelFile.Load(label).Protection);
    }

    [Fact]
    public void Hilfe_nennt_die_Befehle_und_Exitcodes_und_falscher_Aufruf_mit_json_antwortet_als_JSON()
    {
        var (code, output, _) = Run("--hilfe");
        Assert.Equal(0, code);
        Assert.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture, Core.Resources.LibraryStrings.Library_Cli_Help, CommandLine.CommandName), output);
        Assert.Contains("--json", output);
        Assert.Equal(0, Run("library", "--help").Code);

        var bad = Run("bibliothek", "--json", "--quatsch");
        Assert.Equal(3, bad.Code);
        var json = Json(bad.Out);
        Assert.Equal("usage", (string?)json["messages"]![0]!["code"]);
        Assert.Equal(3, (int)json["exitCode"]!);
    }

    // ================= Fünf Abläufe Ende-zu-Ende (IC-636) =================

    [Fact]
    public void Ablaeufe_Ende_zu_Ende_SSCC_aus_Excel_CSV_600_dpi_Werkbank_und_Befehlszeile()
    {
        // SSCC aus Excel: Datenbank im Etikett, je Datensatz ein Etikett
        TestWorkbooks.Articles(_temp.File("artikel.xlsx"));
        var sscc = Label("sscc.plakette", "Nr {Artikel.Nr}", d =>
        {
            d.PrimaryLabel.Databases.Add(new DatabaseSource
            {
                Name = "Artikel", Kind = DatabaseKind.Excel, Connection = new DatabaseConnection { FilePath = "artikel.xlsx" },
                Tables = [new DatabaseTable { Name = "Artikel", Fields = [new DatabaseField { Name = "Nr" }, new DatabaseField { Name = "Name" }, new DatabaseField { Name = "Menge" }] }],
            });
            d.Items.Add(new BarcodeItem { Name = "SSCC", Symbology = Symbology.Sscc18, Content = "004012345600{Artikel.Nr}", Y = 8 });
        });
        // Die Prüfung findet den Datensatz mit zu kurzer Nummer, bevor gedruckt wird
        var checkSscc = Run("pruefen", sscc);
        Assert.Equal(CommandLine.ExitFound, checkSscc.Code);
        Assert.Contains("SSCC", checkSscc.Out);
        Assert.Equal(0, Run("pruefen", sscc, "--datensaetze", "1,3").Code);
        Assert.Equal(0, Run("umwandeln", sscc, _temp.File("sscc.zpl"), "--datensaetze", "1,3").Code);
        Assert.Contains("00401234560000123", File.ReadAllText(_temp.File("sscc.zpl")));

        // Laborröhrchen aus CSV bei 600 dpi
        var tubes = Label("roehrchen.plakette", "{Kunde}", d => { d.Setup.Dpi = 600; d.Items.Add(new BarcodeItem { Name = "Code", Symbology = Symbology.DataMatrix, Content = "{Kunde}" }); });
        File.WriteAllText(_temp.File("proben.csv"), "Kunde\nP-001\nP-002\n");
        Assert.Equal(0, Run("umwandeln", tubes, _temp.File("proben.zpl"), "--csv", _temp.File("proben.csv")).Code);
        Assert.Contains("P-002", File.ReadAllText(_temp.File("proben.zpl")));
        // Werkbank: Etikett gegen sich selbst nach Umwandlung und Prüfung
        Assert.Equal(0, Run("pruefen", tubes).Code);
        Assert.Equal(0, Run("vergleichen", tubes, tubes, "--bericht", _temp.File("abnahme.md")).Code);
        // Befehlszeile für die Aufgabenplanung: JSON und Exitcode
        Assert.Equal(0, Run("bild", tubes, _temp.File("r.png"), "--json").Code);
    }
}
