// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json.Nodes;
using Plakette.Ai;
using Plakette.Core.Automation;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Resources;
using Plakette.Tests.Production;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Ai.Print;

/// <summary>
/// C11 Abnahme 1 – 4 (Spezifikation 0.3 §7 C11): <c>print</c> und <c>printer_status</c> über den MCP-Server im Prozess. Gedruckt
/// wird nur in Dateien im Temp-Ordner (<c>FileTransport</c>), nie an einen echten Drucker; das Druckprotokoll liegt im
/// Temp-Ordner. Die Tests setzen den globalen Monitor der Produktion und laufen deshalb allein.
/// </summary>
[Collection(ProductionCollection.Name)]
public sealed class AiPrintToolTests : IDisposable
{
    private readonly AiPrintHost _print = new();

    public void Dispose() => _print.Dispose();

    private static string Code(JsonObject error) => (string?)error["code"] ?? "";

    // ================= Abnahme 1: Bytes wie drucken, logId mit Agent =================

    [Theory]
    [InlineData("2025-11-25")]
    [InlineData("2026-07-28")]
    public async Task Druck_in_Datei_ist_gleich_drucken_und_steht_mit_Agent_im_Protokoll(string protocol)
    {
        var printer = _print.FilePrinter();
        await using var host = await _print.StartAsync(_print.Settings(printer), protocol);
        var label = _print.Save(AiPrintHost.Document());

        var result = await host.CallAsync("print", new { path = label, printerId = "datei", quantity = 2, values = new { Charge = "V7" }, reason = "Muster\nfür Linie 1" });

        Assert.True(result.IsError != true, McpTestHost.Text(result));
        var structured = result.StructuredContent!.Value;
        var tools = await host.Client.ListToolsAsync();
        Assert.Empty(SchemaCheck.Mismatches(structured, tools.Single(t => t.Name == "print").ProtocolTool.OutputSchema!.Value));
        Assert.True(structured.GetProperty("sent").GetBoolean());
        Assert.Equal(2, structured.GetProperty("labels").GetInt32());
        var printed = File.ReadAllBytes(printer.Address);
        Assert.Equal(printed.Length, structured.GetProperty("bytes").GetInt32());
        Assert.Equal("zpl", structured.GetProperty("language").GetString());
        Assert.True(structured.GetProperty("confirmed").GetBoolean());

        // Dieselben Bytes wie „drucken“ der Befehlszeile mit denselben Angaben
        File.Delete(printer.Address);
        var (code, error) = AiPrintHost.RunCli(host, null, false, "drucken", label, "--drucker", "datei", "--menge", "2", "--var", "Charge=V7", "--ohne-status");
        Assert.True(code == 0, error);
        Assert.Equal(File.ReadAllBytes(printer.Address), printed);

        // logId zeigt auf den Eintrag mit Agent; die Herkunft bleibt die Befehlszeile (kein neuer Wert in ProductionSource)
        var logId = structured.GetProperty("logId").GetString();
        var entry = Assert.Single(_print.Log());
        Assert.Equal(logId, entry.Id);
        Assert.Equal(ProductionEventKind.Printed, entry.Kind);
        Assert.Equal(ProductionSource.CommandLine, entry.Source);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Print_Agent, "plakette-tests 0.3"), entry.Agent);
        Assert.Equal(2, entry.Labels);
        Assert.Equal(Path.GetFullPath(label), entry.Template);
        Assert.Equal("Muster für Linie 1", entry.Reason);
        Assert.Equal("V7", entry.Values!["Charge"]);
        Assert.True(new ProductionLog(_print.LogFolder).Verify().Valid);
        // Im Aktivitätsprotokoll ohne Werte
        var line = host.LogLines().Single(l => (string?)l["tool"] == "print");
        Assert.Equal("ok", (string?)line["code"]);
        Assert.DoesNotContain("V7", line.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Druck_eines_geoeffneten_Dokuments_mit_Kopien_und_Etikett()
    {
        var printer = _print.FilePrinter();
        await using var host = await _print.StartAsync(_print.Settings(printer));
        var label = _print.Save(AiPrintHost.Document());
        var document = (string)(await host.OkAsync("label_open", new { path = label }))["document"]!;

        var result = await host.OkAsync("print", new { document, printerId = "datei", quantity = 1, copies = 3, label = 0 });

        Assert.Equal(3, (int)result["labels"]!);
        Assert.True(File.Exists(printer.Address));
        var entry = Assert.Single(_print.Log());
        Assert.Equal((string?)result["logId"], entry.Id);
        Assert.Equal(1, entry.Quantity);
        Assert.Equal(3, entry.Copies);
        Assert.Equal(Path.GetFullPath(label), entry.Template);
        Assert.Equal(AutomationCodes.OperationNotFound, Code(await host.FailAsync("print", new { document, printerId = "datei", quantity = 1, label = 3 })));
        Assert.Equal(AutomationCodes.Argument, Code(await host.FailAsync("print", new { document, printerId = "gibt-es-nicht", quantity = 1 })));
        Assert.Equal(AutomationCodes.Argument, Code(await host.FailAsync("print", new { document, printerId = "datei", quantity = 1, values = new { Unbekannt = "x" } })));
        Assert.Equal(AutomationCodes.Argument, Code(await host.FailAsync("print", new { document, printerId = "datei" })));
    }

    [Fact]
    public async Task Alle_Etiketten_der_Datei_zaehlen_zusammen_und_stehen_einzeln_im_Protokoll()
    {
        var printer = _print.FilePrinter();
        await using var host = await _print.StartAsync(_print.Settings(printer) with { AiMaxQuantity = 5 });
        var label = _print.Save(Printing.AllLabelsTests.Three((l, i) =>
        {
            if (i == 2) l.Variables.Add(new PromptVariable { Name = "Charge" });
        }));

        // Drei Etiketten × 2 = 6 sind mehr als ai.maxQuantity
        Assert.Equal(AutomationCodes.PrintQuantity, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 2, allLabels = true })));
        Assert.Equal(AutomationCodes.Argument, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1, allLabels = true, label = 1 })));
        Assert.False(File.Exists(printer.Address));

        // „Charge“ kennt nur das zweite Etikett
        var result = await host.CallAsync("print", new { path = label, printerId = "datei", quantity = 1, allLabels = true, values = new { Charge = "V7" } });
        Assert.True(result.IsError != true, McpTestHost.Text(result));
        var structured = result.StructuredContent!.Value;
        var tools = await host.Client.ListToolsAsync();
        Assert.Empty(SchemaCheck.Mismatches(structured, tools.Single(t => t.Name == "print").ProtocolTool.OutputSchema!.Value));
        Assert.Equal(3, structured.GetProperty("labels").GetInt32());
        Assert.Equal(3, structured.GetProperty("labelsOfFile").GetInt32());
        Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], Printing.AllLabelsTests.Pages(File.ReadAllText(printer.Address)));
        var log = _print.Log();
        Assert.Equal(3, log.Count);
        Assert.Equal(log.Select(e => e.Id), structured.GetProperty("logIds").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(log[^1].Id, structured.GetProperty("logId").GetString());

        // Ohne allLabels bleibt es beim ersten
        await host.OkAsync("print", new { path = label, printerId = "datei", quantity = 1 });
        Assert.Equal(["Seite 1"], Printing.AllLabelsTests.Pages(File.ReadAllText(printer.Address)));
    }

    [Fact]
    public async Task Alle_Etiketten_zaehlen_gemerkte_Zaehler_durch_oder_drucken_nichts()
    {
        var printer = _print.FilePrinter();
        await using var host = await _print.StartAsync(_print.Settings(printer));
        string Save(Action<CounterVariable, int> change) => _print.Save(Printing.AllLabelsTests.Three((label, i) =>
        {
            Printing.AllLabelsCommandTests.Asked(label);
            change((CounterVariable)label.Variables[0], i);
        }));
        await host.OkAsync("print", new { path = Save((c, i) => (c.PromptForStart, c.Description) = (i > 1, "Blatt " + i)), printerId = "datei", quantity = 1, allLabels = true });
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], Printing.AllLabelsTests.Pages(File.ReadAllText(printer.Address)));

        File.Delete(printer.Address);
        var failed = await host.FailAsync("print", new { path = Save((c, i) => c.Step = i == 2 ? -1 : 1), printerId = "datei", quantity = 1, allLabels = true });
        Assert.Equal(AutomationCodes.Argument, Code(failed));
        Assert.False(File.Exists(printer.Address));
    }

    [Fact]
    public async Task Hinweis_auf_eine_andere_eingelegte_Rolle_steht_in_warnings_und_in_label_check()
    {
        var printer = _print.FilePrinter() with { LoadedMedia = new LoadedMedia { WidthMm = 100, LengthMm = 150, Media = MediaType.Gap } };
        await using var host = await _print.StartAsync(_print.Settings(printer));
        var label = _print.Save(AiPrintHost.Document());

        var result = await host.OkAsync("print", new { path = label, printerId = "datei", quantity = 1 });
        Assert.True((bool)result["sent"]!);
        Assert.StartsWith(MediaFit.MediaCode + ": ", (string)Assert.Single(result["warnings"]!.AsArray())!, StringComparison.Ordinal);

        var check = await host.OkAsync("label_check", new { path = label, printerId = "datei" });
        Assert.Contains(check["issues"]!.AsArray(), i => (string?)i!["code"] == MediaFit.MediaCode && (string?)i["severity"] == "warning");
    }

    [Fact]
    public async Task Nach_unklarem_Ausgang_bleiben_Seriennummern_verbraucht()
    {
        using var printer = new ResettingPrinter(reset: true, "unklar");
        using var away = new UnreachablePrinter("weg");
        await using var host = await _print.StartAsync(_print.Settings(printer.Definition, away.Definition) with { CheckPrinterStatus = false });
        var store = new GlobalVariableStore(host.Environment.GlobalVariablesPath!);
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        var document = AiPrintHost.Document();
        document.Variables.Add(new GlobalVariableReference { Name = "Serie" });
        document.Items.Add(new TextItem { Name = "Nummer", Content = "SN{Serie}", X = 2, Y = 15 });
        var label = _print.Save(document);

        Assert.Equal(AutomationCodes.Io, Code(await host.FailAsync("print", new { path = label, printerId = "weg", quantity = 3, values = new { Charge = "V7" } })));
        Assert.Equal("500", store.Load().Single().Value);

        Assert.Equal(AutomationCodes.Io, Code(await host.FailAsync("print", new { path = label, printerId = "unklar", quantity = 3, values = new { Charge = "V7" } })));
        Assert.Contains("SN502", printer.Received, StringComparison.Ordinal);
        Assert.Equal("503", store.Load().Single().Value);
    }

    // ================= Abnahme 2 und 4: Liste, Annotationen, _meta =================

    [Fact]
    public async Task Mit_ai_allowPrint_beim_Start_stehen_beide_Werkzeuge_mit_Annotationen_und_meta_in_der_Liste()
    {
        await using var host = await _print.StartAsync(_print.Settings());
        var tools = await host.Client.ListToolsAsync();
        var names = tools.Select(t => t.Name).ToList();
        // Feste Reihenfolge von §6.4: nach library_open, den Werkzeugen der Einrichtung und datasource_list, vor den live_*-Werkzeugen
        var table = McpProtocolTests.Table.Select(t => t.Name).ToList();
        var live = table.Where(n => n.StartsWith("live_", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(live);
        Assert.Equal([.. table.Where(n => !n.StartsWith("live_", StringComparison.Ordinal)), "printer_status", "print", .. live], names);
        Assert.Equal(names.IndexOf("printer_media_set") + 1, names.IndexOf("datasource_list"));
        Assert.Equal(names.IndexOf("datasource_list") + 1, names.IndexOf("printer_status"));
        Assert.Equal(names.IndexOf("printer_status") + 1, names.IndexOf("print"));
        Assert.Equal(names.IndexOf("print") + 1, names.IndexOf("live_status"));

        var status = tools.Single(t => t.Name == "printer_status").ProtocolTool;
        var print = tools.Single(t => t.Name == "print").ProtocolTool;
        Assert.Equal((true, false, true, true), (status.Annotations!.ReadOnlyHint, status.Annotations.DestructiveHint, status.Annotations.IdempotentHint, status.Annotations.OpenWorldHint));
        Assert.Equal((false, true, false, true), (print.Annotations!.ReadOnlyHint, print.Annotations.DestructiveHint, print.Annotations.IdempotentHint, print.Annotations.OpenWorldHint));
        foreach (var tool in new[] { status, print })
        {
            Assert.Matches("^[A-Za-z0-9_.-]{1,128}$", tool.Name);
            Assert.Equal(tool.Title, tool.Annotations!.Title);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            Assert.Empty(SchemaCheck.Problems(tool.InputSchema));
            if (tool.OutputSchema is { } output) Assert.Empty(SchemaCheck.Problems(output));
        }
        // §7 C11 Nr. 2, Abnahme 4: Bestätigung je Aufruf nur bei print
        Assert.True((bool)print.Meta![PlaketteTools.RequiresUserInteractionKey]!);
        Assert.Null(status.Meta?[PlaketteTools.RequiresUserInteractionKey]);
        Assert.NotNull(print.OutputSchema);
        Assert.Null(status.OutputSchema);
        // Kein Passwortfeld
        Assert.DoesNotContain("pass", print.InputSchema.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Ohne_ai_allowPrint_fehlen_beide_Werkzeuge_und_spaeter_eingeschaltet_bleiben_sie_weg()
    {
        var settings = _print.Settings() with { AiAllowPrint = false };
        await using var host = await _print.StartAsync(settings);
        var names = (await host.Client.ListToolsAsync()).Select(t => t.Name).ToList();
        Assert.DoesNotContain("print", names);
        Assert.DoesNotContain("printer_status", names);
        // Zur Laufzeit eingeschaltet: tools/list steht fest (neu verbinden mit /mcp)
        host.WriteSettings(settings with { AiAllowPrint = true });
        Assert.DoesNotContain("print", (await host.Client.ListToolsAsync()).Select(t => t.Name));
        Assert.Contains("/mcp", ServerInstructions.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zur_Laufzeit_abgeschaltet_antworten_beide_mit_ai_print_disabled_und_nichts_wird_gesendet()
    {
        var printer = _print.FilePrinter();
        var settings = _print.Settings(printer);
        await using var host = await _print.StartAsync(settings);
        var label = _print.Save(AiPrintHost.Document());
        host.WriteSettings(settings with { AiAllowPrint = false });

        Assert.Equal(AutomationCodes.PrintDisabled, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 })));
        Assert.Equal(AutomationCodes.PrintDisabled, Code(await host.FailAsync("printer_status", new { printerId = "datei" })));
        Assert.False(File.Exists(printer.Address));
        // Organisation schaltet die KI ganz ab
        host.WriteSettings(settings with { AiEnabled = false });
        Assert.Equal(AutomationCodes.Disabled, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 })));
        // Wieder an: ohne Neustart
        host.WriteSettings(settings);
        await host.OkAsync("print", new { path = label, printerId = "datei", quantity = 1 });
        Assert.True(File.Exists(printer.Address));
    }

    // ================= Abnahme 3: Sperren =================

    [Fact]
    public async Task Mengengrenze_gilt_vor_dem_Senden_mit_Kopien_und_ConfirmPrintAbove()
    {
        var printer = _print.FilePrinter();
        var settings = _print.Settings(printer);
        await using var host = await _print.StartAsync(settings);
        var label = _print.Save(AiPrintHost.Document());

        var eleven = await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 11 });
        Assert.Equal(AutomationCodes.PrintQuantity, Code(eleven));
        Assert.Equal(10, (int)eleven["maxQuantity"]!);
        Assert.Equal(AutomationCodes.PrintQuantity, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 5, copies = 3 })));
        Assert.False(File.Exists(printer.Address));
        // Genau an der Grenze geht es
        Assert.Equal(10, (int)(await host.OkAsync("print", new { path = label, printerId = "datei", quantity = 5, copies = 2 }))["labels"]!);
        File.Delete(printer.Address);

        // Höhere Grenze, aber die Rückfrage für große Aufträge kann die KI nicht beantworten
        host.WriteSettings(settings with { AiMaxQuantity = 1000, ConfirmPrintAbove = 20 });
        var confirm = await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 21 });
        Assert.Equal(AutomationCodes.PrintQuantity, Code(confirm));
        Assert.Equal(20, (int)confirm["confirmPrintAbove"]!);
        Assert.False(File.Exists(printer.Address));
        Assert.Equal(20, (int)(await host.OkAsync("print", new { path = label, printerId = "datei", quantity = 20 }))["labels"]!);
        // Ohne Rückfrage (0) gilt nur ai.maxQuantity
        host.WriteSettings(settings with { AiMaxQuantity = 30, ConfirmPrintAbove = 0 });
        Assert.Equal(AutomationCodes.PrintQuantity, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 31 })));
        // Abgelehnte Mengen stehen nicht im Druckprotokoll (nichts wurde versucht)
        Assert.Equal(2, _print.Log().Count);
    }

    [Fact]
    public async Task Jede_Rueckfrage_wird_abgelehnt_und_nichts_gesendet()
    {
        var printer = _print.FilePrinter();
        await using var host = await _print.StartAsync(_print.Settings(printer));

        // Eigene Druckerbefehle aus der Datei
        var custom = AiPrintHost.Document();
        custom.Setup.ZplBefore = new CustomCode { Code = "^XA^JUS^XZ" };
        var customError = await host.FailAsync("print", new { path = _print.Save(custom, "eigen.plakette"), printerId = "datei", quantity = 1 });
        Assert.Equal(AutomationCodes.PrintRisk, Code(customError));
        Assert.Equal(["customCode"], customError["risks"]!.AsArray().Select(r => (string?)r));

        // Dauerhafte RFID-Sperre
        var rfid = AiPrintHost.Document();
        rfid.Items.Add(new RfidTagItem { Id = "c11rfid1", Fields = [new RfidDataField { Data = "3000", Lock = RfidLockAction.PermanentLock }] });
        var rfidError = await host.FailAsync("print", new { path = _print.Save(rfid, "rfid.plakette"), printerId = "datei", quantity = 1 });
        Assert.Equal(AutomationCodes.PrintRisk, Code(rfidError));
        Assert.Equal(["permanentRfidLock"], rfidError["risks"]!.AsArray().Select(r => (string?)r));

        Assert.False(File.Exists(printer.Address));
        Assert.Empty(_print.Log());
    }

    [Fact]
    public async Task Gesperrter_Drucker_Freigabesperre_und_Funktionsschalter_lehnen_ab()
    {
        var printer = _print.FilePrinter();
        var settings = _print.Settings(printer);
        await using var host = await _print.StartAsync(settings);
        var label = _print.Save(AiPrintHost.Document());

        host.WriteSettings(settings with { BlockedPrinters = ["Datei*"] });
        Assert.Equal(AutomationCodes.PrintBlocked, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 })));
        Assert.Equal(AutomationCodes.PrintBlocked, Code(await host.FailAsync("printer_status", new { printerId = "datei" })));
        host.WriteSettings(settings with { AllowedPrinters = ["Lager*"] });
        Assert.Equal(AutomationCodes.PrintBlocked, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 })));
        // Druck in Datei abgeschaltet (Funktionsschalter des Druckwegs)
        host.WriteSettings(settings with { DisabledFeatures = [Core.Settings.Policies.FeatureSwitches.PrintToFile] });
        Assert.Equal(AutomationCodes.PrintBlocked, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 })));
        Assert.False(File.Exists(printer.Address));

        // Freigabesperre: der Druckweg lehnt ab und schreibt den gesperrten Versuch mit Agent ins Protokoll
        host.WriteSettings(settings with { Production = settings.Production with { ApprovalLock = true } });
        var locked = await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 });
        Assert.Equal(AutomationCodes.PrintBlocked, Code(locked));
        Assert.False(File.Exists(printer.Address));
        var blocked = Assert.Single(_print.Log());
        Assert.Equal(ProductionEventKind.Blocked, blocked.Kind);
        Assert.NotNull(blocked.Agent);

        // Freigegeben: dieselbe Fassung druckt (auch mit label 0 und über die Kennung eines geöffneten Dokuments)
        var monitor = new ProductionMonitor(settings.Production with { ApprovalLock = true }, new Core.Data.FixedClock(McpTestHost.Now));
        monitor.Approve(label, Core.Format.LabelFile.Load(label), monitor.User, "Test");
        var document = (string)(await host.OkAsync("label_open", new { path = label }))["document"]!;
        await host.OkAsync("print", new { document, printerId = "datei", quantity = 1, label = 0 });
        Assert.True(File.Exists(printer.Address));
        Assert.Equal(ProductionEventKind.Printed, _print.Log()[^1].Kind);
    }

    [Fact]
    public async Task Abgeschaltete_Objektart_wird_nicht_gedruckt()
    {
        var printer = _print.FilePrinter();
        var settings = _print.Settings(printer);
        await using var host = await _print.StartAsync(settings);
        var document = (string)(await host.OkAsync("label_open", new { path = _print.Save(AiPrintHost.Document()) }))["document"]!;
        host.WriteSettings(settings with { DisabledFeatures = ["object.text"] });
        Assert.Equal(AutomationCodes.OperationFeatureDisabled, Code(await host.FailAsync("print", new { document, printerId = "datei", quantity = 1 })));
        Assert.False(File.Exists(printer.Address));
    }

    [Theory]
    [InlineData(OperatorMode.ReadOnly, false)]
    [InlineData(OperatorMode.NoSave, true)]
    [InlineData(OperatorMode.PrintOnly, true)]
    [InlineData(OperatorMode.Full, true)]
    public async Task Betriebsarten_nach_Paragraf_6_6(OperatorMode mode, bool prints)
    {
        var printer = _print.FilePrinter();
        var settings = _print.Settings(printer) with { OperatorMode = mode };
        await using var host = await _print.StartAsync(settings);
        var label = _print.Save(AiPrintHost.Document());
        var result = await host.CallAsync("print", new { path = label, printerId = "datei", quantity = 1 });
        Assert.Equal(prints, result.IsError != true);
        Assert.Equal(prints, File.Exists(printer.Address));
        if (!prints) Assert.Equal(AutomationCodes.Mode, (string?)JsonNode.Parse(McpTestHost.Text(result))!["code"]);
    }

    [Fact]
    public async Task Datensatz_nur_mit_ai_readData_und_Etiketten_mit_Datenbank_nur_mit_Datensatz()
    {
        var printer = _print.FilePrinter();
        var settings = _print.Settings(printer);
        await using var host = await _print.StartAsync(settings);
        var csv = _print.Temp.File("kunden.csv");
        File.WriteAllText(csv, "Name\nErster Kunde\nZweiter Kunde\n");
        var document = C8Documents.Simple();
        document.PrimaryLabel.Databases.Add(new DatabaseSource
        {
            Name = "Kunden", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = csv },
            Tables = [new DatabaseTable { Name = "kunden", Fields = [new DatabaseField { Name = "Name" }] }],
        });
        document.Items.Add(new TextItem { Id = "c11kunde", X = 3, Y = 30, Content = "{Kunden.Name}", FontHeightMm = 3 });
        var label = _print.Save(document, "kunden.plakette");

        // Ohne Datensatz: nie Platzhalter aufs Papier
        var needs = await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1 });
        Assert.Equal(AutomationCodes.Argument, Code(needs));
        Assert.Contains("Kunden", (string?)needs["message"], StringComparison.Ordinal);
        // Mit Datensatz, aber ohne ai.readData
        Assert.Equal(AutomationCodes.DataDisabled, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1, record = 2 })));
        Assert.False(File.Exists(printer.Address));

        host.WriteSettings(settings with { AiReadData = true });
        var printed = await host.OkAsync("print", new { path = label, printerId = "datei", quantity = 1, copies = 2, record = 2 });
        Assert.Equal(2, (int)printed["labels"]!);
        Assert.Contains("Zweiter Kunde", File.ReadAllText(printer.Address), StringComparison.Ordinal);
        // Die Datenbank bestimmt die Etiketten des Datensatzes: mehr nur über copies
        Assert.Equal(AutomationCodes.Argument, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 2, record = 2 })));
        Assert.Equal(AutomationCodes.DataError, Code(await host.FailAsync("print", new { path = label, printerId = "datei", quantity = 1, record = 9 })));
    }

    [Fact]
    public async Task Datenfehler_werden_vor_dem_Senden_gemeldet()
    {
        var printer = _print.FilePrinter();
        await using var host = await _print.StartAsync(_print.Settings(printer));
        var document = AiPrintHost.Document();
        document.Items.Add(new BarcodeItem { Id = "c11code1", X = 2, Y = 10, Symbology = Symbology.Ean13, Content = "nicht-numerisch" });
        var error = await host.FailAsync("print", new { path = _print.Save(document, "fehler.plakette"), printerId = "datei", quantity = 1 });
        Assert.Contains(Code(error), new[] { AutomationCodes.DataError, AutomationCodes.ItemError });
        Assert.False(File.Exists(printer.Address));
        Assert.Empty(_print.Log());
    }

    [Fact]
    public async Task Fehler_beim_Senden_kommt_als_io_mit_logId()
    {
        // Ein Datei-Drucker in einem Ordner, den es nicht gibt (unter einer Datei): Senden scheitert, Protokoll hält es fest
        var blocker = _print.Temp.File("datei-statt-ordner");
        File.WriteAllText(blocker, "x");
        var printer = new PrinterDefinition("kaputt", "Kaputt", PrinterKind.File, Path.Combine(blocker, "druck.zpl"));
        await using var host = await _print.StartAsync(_print.Settings(printer));
        var error = await host.FailAsync("print", new { path = _print.Save(AiPrintHost.Document()), printerId = "kaputt", quantity = 1 });
        Assert.Equal(AutomationCodes.Io, Code(error));
        var entry = Assert.Single(_print.Log());
        Assert.Equal(ProductionEventKind.Failed, entry.Kind);
        Assert.Equal(entry.Id, (string?)error["logId"]);
    }

    [Fact]
    public async Task Bestaetiger_lehnt_jede_Rueckfrage_ab()
    {
        var confirmation = new AiPrintConfirmation();
        foreach (var risk in Enum.GetValues<PrintRisk>())
            Assert.False(await confirmation.ConfirmAsync(new PrintConfirmationRequest(risk, "k" + risk, "T", "Text"), CancellationToken.None));
        Assert.Equal(Enum.GetValues<PrintRisk>(), confirmation.Refused.Select(r => r.Risk));
        // Dauerhaftes Speichern im Drucker (Auftragseinstellung, über die KI nicht wählbar) wäre ebenso abgelehnt
        var store = AiPrintConfirmation.RiskDenial(AiPrintHost.Document(), new Core.Printing.Jobs.JobSettings { Store = Core.Printing.Jobs.StoreMode.Store, Storage = PrinterStorage.Flash })!;
        Assert.Equal(AutomationCodes.PrintRisk, store.Code);
        Assert.Equal("permanentStore", (string?)store.Details!["risks"]![0]);
        Assert.Null(AiPrintConfirmation.RiskDenial(AiPrintHost.Document(), null));
        // Mengen: Menge × Kopien gegen ai.maxQuantity und ConfirmPrintAbove
        var settings = new Core.Settings.PlaketteSettings();
        Assert.Null(AiPrintConfirmation.QuantityDenial(10, settings));
        Assert.Equal(AutomationCodes.PrintQuantity, AiPrintConfirmation.QuantityDenial(11, settings)!.Code);
        Assert.Equal(AutomationCodes.PrintQuantity, AiPrintConfirmation.QuantityDenial(1001, settings with { AiMaxQuantity = 5000 })!.Code);
        Assert.Null(AiPrintConfirmation.QuantityDenial(5000, settings with { AiMaxQuantity = 5000, ConfirmPrintAbove = 0 }));
    }

    [Fact]
    public void Kennzeichnung_ohne_Steuerzeichen_und_gekuerzt()
    {
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Print_Agent, "claude-code 2.1"), AiPrintAgent.Mcp("claude-code 2.1"));
        Assert.Equal(AiStrings.Ai_Print_AgentUnknown, AiPrintAgent.Mcp(null));
        Assert.Equal(AiStrings.Ai_Print_AgentUnknown, AiPrintAgent.Mcp(" \u0007 "));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Print_Agent, "a b"), AiPrintAgent.Mcp("a\r\n\tb​"));
        var longName = AiPrintAgent.Mcp(new string('x', 500));
        Assert.Contains(new string('x', AiPrintAgent.MaxClientChars), longName, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', AiPrintAgent.MaxClientChars + 1), longName, StringComparison.Ordinal);
        Assert.Equal(AiStrings.Ai_Print_AgentCommandLine, AiPrintAgent.CommandLine(n => n == "CLAUDECODE" ? "1" : null));
        Assert.Null(AiPrintAgent.CommandLine(n => n == "CLAUDECODE" ? "0" : null));
        Assert.Null(AiPrintAgent.CommandLine(_ => null));
        Assert.Equal("a b", PlaketteTools.Reason(" a\nb "));
        Assert.Null(PlaketteTools.Reason(" \n "));
        Assert.Equal(200, PlaketteTools.Reason(new string('y', 300))!.Length);
    }

    [Fact]
    public void Codes_von_C11_stehen_in_AutomationCodes()
    {
        // §6.7: ai.print.disabled, ai.print.quantity, ai.print.risk, ai.print.blocked (von C8 angelegt, von C11 genutzt)
        Assert.Equal(["ai.print.disabled", "ai.print.quantity", "ai.print.risk", "ai.print.blocked"],
            new[] { AutomationCodes.PrintDisabled, AutomationCodes.PrintQuantity, AutomationCodes.PrintRisk, AutomationCodes.PrintBlocked });
    }
}
