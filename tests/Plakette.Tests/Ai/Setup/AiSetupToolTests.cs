// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Plakette.Ai;
using Plakette.Core.Automation;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.Printers.Discovery;
using Plakette.Tests.Security;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Ai.Setup;

/// <summary>
/// Einrichtung durch die KI: <c>setup_guide</c>, <c>printer_discover</c>, <c>printer_add</c>, <c>printer_media_query</c> und
/// <c>printer_media_set</c> im MCP-Server im Prozess. Drucker sind nur das Test-Doppel am USB (<see cref="FakeUsbPlatform"/>)
/// und Simulatoren auf 127.0.0.1; Einstellungen liegen im Temp-Ordner des Tests – nie ein echtes Gerät, nie das Netz.
/// </summary>
[Collection(PathGuardCollection.Name)]
public sealed class AiSetupToolTests
{
    private const string Stx = "\u0002", Etx = "\u0003";

    /// <summary>Startet den Server mit dem Test-Doppel am USB und der Suche nur auf 127.0.0.1 (Port ohne Dienst, wenn keiner genannt).</summary>
    private static async Task<(McpTestHost Host, FakeUsbPlatform Platform)> StartAsync(PlaketteSettings? settings = null, int? port = null)
    {
        var host = await McpTestHost.StartAsync(settings);
        var platform = new FakeUsbPlatform();
        host.Tools.PrintPlatform = () => platform;
        host.Tools.DiscoveryAddresses = [IPAddress.Loopback];
        host.Tools.DiscoveryPort = port ?? FreePort();
        host.Tools.DiscoveryMdns = _ => Task.FromResult<IReadOnlyList<Core.Devices.Discovery.DiscoveredPrinter>>([]);
        return (host, platform);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static PlaketteSettings Saved(McpTestHost host) => SettingsStore.Load(host.SettingsPath);

    [Fact]
    public async Task Setup_guide_nennt_die_drei_Schritte_und_den_Stand()
    {
        var (host, _) = await StartAsync();
        await using (host)
        {
            var guide = await host.OkAsync("setup_guide");
            var steps = guide["steps"]!.AsArray();
            Assert.Equal([1, 2, 3], steps.Select(s => (int)s!["step"]!));
            Assert.Contains("printer_discover", steps[0]!["tools"]!.AsArray().Select(t => (string?)t));
            Assert.Contains("printer_media_set", steps[1]!["tools"]!.AsArray().Select(t => (string?)t));
            Assert.Contains("testLabel: true", (string)steps[2]!["do"]!, StringComparison.Ordinal);
            Assert.Contains("label_preview", (string)steps[2]!["do"]!, StringComparison.Ordinal);
            Assert.True((bool)guide["canAddPrinters"]!);
            Assert.False((bool)guide["allowPrint"]!);
            Assert.Empty(guide["printers"]!.AsArray());
        }
    }

    [Fact]
    public async Task Suche_findet_USB_und_Netz_ohne_Adressen_und_Hinzufuegen_traegt_den_Drucker_ein()
    {
        using var simulator = new RawPortSimulator();
        var (host, _) = await StartAsync(port: simulator.Port);
        await using (host)
        {
            var found = await host.OkAsync("printer_discover");
            var printers = found["printers"]!.AsArray().Select(p => p!.AsObject()).ToList();
            var usb = Assert.Single(printers, p => (string?)p["connection"] == "usb");
            Assert.Equal("Brother PT-P710BT", (string?)usb["name"]);
            Assert.Equal("brotherPt", (string?)usb["language"]);
            Assert.False((bool)usb["alreadySetUp"]!);
            Assert.True((bool)usb["canAdd"]!);
            var network = Assert.Single(printers, p => (string?)p["connection"] == "network");
            Assert.True((bool)found["network"]!["searched"]!);
            Assert.False((bool)found["bluetooth"]!);
            // Adressen gehen nie an die KI (wie printer_list)
            Assert.DoesNotContain("127.0.0.1", found.ToJsonString(), StringComparison.Ordinal);
            Assert.StartsWith("cand_", (string)network["candidate"]!, StringComparison.Ordinal);

            // printer_add: Claude Code fragt vor jedem Aufruf
            var tool = (await host.Client.ListToolsAsync()).Single(t => t.Name == "printer_add").ProtocolTool;
            Assert.True((bool)tool.Meta![PlaketteTools.RequiresUserInteractionKey]!);

            var added = await host.OkAsync("printer_add", new { candidate = (string)usb["candidate"]! });
            Assert.True((bool)added["added"]!);
            Assert.True((bool)added["default"]!);
            Assert.True((bool)added["canReportMedia"]!);
            // Wie in der Oberfläche: gleich danach die eingelegten Etiketten klären (Hinweis, nichts gespeichert)
            Assert.Contains("printer_media_query", (string)added["nextStep"]!, StringComparison.Ordinal);
            Assert.Null(Assert.Single(Saved(host).Printers).LoadedMedia);
            var printer = Assert.Single(Saved(host).Printers);
            Assert.Equal((string)added["printerId"]!, printer.Id);
            Assert.Equal(PrinterKind.System, printer.Kind);
            Assert.Equal("Brother PT-P710BT", printer.Address);
            Assert.Equal(PrinterLanguage.BrotherPt, printer.Language);

            // Zweimal: schon eingerichtet, nichts doppelt
            var again = await host.OkAsync("printer_add", new { candidate = (string)usb["candidate"]! });
            Assert.False((bool)again["added"]!);
            Assert.True((bool)again["alreadySetUp"]!);
            Assert.Single(Saved(host).Printers);

            // Nach der nächsten Suche steht er als eingerichtet da
            var second = await host.OkAsync("printer_discover", new { network = false });
            var known = second["printers"]!.AsArray().Single(p => (string?)p!["connection"] == "usb")!;
            Assert.True((bool)known["alreadySetUp"]!);
            Assert.Equal(printer.Id, (string?)known["printerId"]);
            Assert.False((bool)second["network"]!["searched"]!);

            // Eine unbekannte Kennung (z. B. aus einer früheren Suche)
            Assert.Equal("ai.argument", (string?)(await host.FailAsync("printer_add", new { candidate = "cand_000000000000" }))["code"]);
        }
    }

    [Fact]
    public async Task Netzwerkdrucker_aus_der_Suche_wird_mit_eigenem_Namen_eingetragen()
    {
        using var simulator = new RawPortSimulator();
        var (host, _) = await StartAsync(port: simulator.Port);
        await using (host)
        {
            var found = await host.OkAsync("printer_discover");
            var network = found["printers"]!.AsArray().Single(p => (string?)p!["connection"] == "network")!;
            var added = await host.OkAsync("printer_add", new { candidate = (string)network["candidate"]!, name = "Lager", makeDefault = true });
            Assert.True((bool)added["added"]!);
            var printer = Saved(host).Printers.Single(p => p.Kind == PrinterKind.Network);
            Assert.Equal("Lager", printer.Name);
            Assert.Equal("127.0.0.1:" + simulator.Port.ToString(CultureInfo.InvariantCulture), printer.Address);
            Assert.Equal(printer.Id, Saved(host).DefaultPrinterId);
        }
    }

    [Fact]
    public async Task Schreibende_Werkzeuge_halten_Betriebsart_allowWrite_und_Richtlinie_ein()
    {
        var printer = new PrinterDefinition("datei", "Datei", PrinterKind.File, Path.Combine(Path.GetTempPath(), "plakette-test-nie.zpl"));
        var (host, _) = await StartAsync(new PlaketteSettings { Printers = [printer] });
        await using (host)
        {
            var found = await host.OkAsync("printer_discover", new { network = false });
            var candidate = (string)found["printers"]!.AsArray()[0]!["candidate"]!;

            host.WriteSettings(new PlaketteSettings { Printers = [printer], OperatorMode = OperatorMode.ReadOnly });
            Assert.Equal("ai.mode", (string?)(await host.FailAsync("printer_add", new { candidate }))["code"]);
            Assert.Equal("ai.mode", (string?)(await host.FailAsync("printer_media_set", new { printerId = "datei", widthMm = 50 }))["code"]);

            host.WriteSettings(new PlaketteSettings { Printers = [printer], AiAllowWrite = false });
            Assert.Equal("ai.write.disabled", (string?)(await host.FailAsync("printer_add", new { candidate }))["code"]);

            host.WriteSettings(new PlaketteSettings { Printers = [printer] });
            host.Layers = SettingsLayers.Load([], [new FixedSettingsSource("HKLM", JsonNode.Parse("""{ "Printers": [ { "Id": "datei", "Name": "Datei", "Kind": "File", "Address": "x.zpl" } ] }""")!.AsObject())]);
            Assert.True(host.Layers.IsLocked(nameof(PlaketteSettings.Printers)));
            Assert.Equal("ai.setup.locked", (string?)(await host.FailAsync("printer_add", new { candidate }))["code"]);
            Assert.Equal("ai.setup.locked", (string?)(await host.FailAsync("printer_media_set", new { printerId = "datei", widthMm = 50 }))["code"]);
            var guide = await host.OkAsync("setup_guide");
            Assert.False((bool)guide["canAddPrinters"]!);
            host.Layers = SettingsLayers.Empty;
            // Nichts wurde geschrieben
            Assert.Equal(["datei"], Saved(host).Printers.Select(p => p.Id));
        }
    }

    [Fact]
    public async Task P_touch_meldet_sein_Band_ueber_USB_und_die_Rolle_wird_gemerkt()
    {
        var queue = new PrinterDefinition("pt", "Brother PT-P710BT", PrinterKind.System, "Brother PT-P710BT") { Language = PrinterLanguage.BrotherPt, ProfileId = "brother-pt-p710bt" };
        var (host, platform) = await StartAsync(new PlaketteSettings { Printers = [queue] });
        platform.Printer.WidthMm = 24;
        await using (host)
        {
            var query = await host.OkAsync("printer_media_query", new { printerId = "pt" });
            Assert.True((bool)query["queried"]!);
            Assert.True((bool)query["widthReported"]!);
            Assert.Equal(24, (double)query["reported"]!["widthMm"]!);
            Assert.Equal("continuous", (string?)query["reported"]!["media"]);
            Assert.Equal("printer", (string?)query["reported"]!["source"]);
            Assert.Equal(0, platform.Printer.Pages);
            Assert.Null(query["loadedMedia"]);

            var set = await host.OkAsync("printer_media_set", new { printerId = "pt", widthMm = 24, media = "continuous", name = "TZe-251", fromPrinter = true });
            Assert.Equal(24, (double)set["loadedMedia"]!["widthMm"]!);
            var stored = Saved(host).Printers.Single().LoadedMedia!;
            Assert.Equal(24, stored.WidthMm);
            Assert.Equal(MediaType.Continuous, stored.Media);
            Assert.Equal("TZe-251", stored.Name);
            Assert.Equal(LoadedMediaSource.Printer, stored.Source);

            // printer_list zeigt sie, printer_media_query nennt sie
            var list = await host.OkAsync("printer_list");
            Assert.Equal("TZe-251", (string?)list["printers"]![0]!["loadedMedia"]!["name"]);
            Assert.NotNull((await host.OkAsync("printer_media_query", new { printerId = "pt" }))["loadedMedia"]);

            var cleared = await host.OkAsync("printer_media_set", new { printerId = "pt", clear = true });
            Assert.Null(cleared["loadedMedia"]);
            Assert.Null(Saved(host).Printers.Single().LoadedMedia);
            Assert.Equal("ai.argument", (string?)(await host.FailAsync("printer_media_set", new { printerId = "pt" }))["code"]);
            Assert.Equal("ai.argument", (string?)(await host.FailAsync("printer_media_set", new { printerId = "pt", widthMm = 1 }))["code"]);
            Assert.Equal("ai.argument", (string?)(await host.FailAsync("printer_media_set", new { printerId = "fehlt", widthMm = 50 }))["code"]);
        }
    }

    [Fact]
    public async Task Testetikett_der_Einrichtung_nimmt_die_gemerkte_Rolle_als_Groesse()
    {
        // Schritt 3 von setup_guide: label_new mit testLabel ohne Größe nimmt die geladene Rolle des Druckers
        var printer = new PrinterDefinition("datei", "Datei", PrinterKind.File, Path.Combine(Path.GetTempPath(), "plakette-test-nie.zpl"))
        {
            LoadedMedia = new LoadedMedia { WidthMm = 100, LengthMm = 50, Media = MediaType.Gap },
        };
        var (host, _) = await StartAsync(new PlaketteSettings { Printers = [printer] });
        await using (host)
        {
            var created = await host.OkAsync("label_new", new { testLabel = true, printerId = "datei" });
            var label = created["outline"]!["labels"]![0]!;
            Assert.Equal((100.0, 50.0), ((double)label["widthMm"]!, (double)label["heightMm"]!));
            Assert.Equal("datei", (string?)label["printer"]!["printerId"]);

            // Eine genannte Größe geht vor
            var sized = await host.OkAsync("label_new", new { testLabel = true, printerId = "datei", widthMm = 50, heightMm = 25 });
            Assert.Equal(50.0, (double)sized["outline"]!["labels"]![0]!["widthMm"]!);

            // Endlosmaterial (ohne Länge gemerkt): in der Breite der Rolle mit fester Länge, wie auf der Druckerkarte
            host.WriteSettings(new PlaketteSettings { Printers = [printer with { LoadedMedia = new LoadedMedia { WidthMm = 100, Media = MediaType.Continuous } }] });
            var continuous = await host.OkAsync("label_new", new { testLabel = true, printerId = "datei" });
            Assert.Equal((100.0, 50.0), ((double)continuous["outline"]!["labels"]![0]!["widthMm"]!, (double)continuous["outline"]!["labels"]![0]!["heightMm"]!));

            // Werbung abgeschaltet: neutrales Testetikett ohne Logo und QR-Code
            host.WriteSettings(new PlaketteSettings { Printers = [printer], TestLabelBranding = false });
            var neutral = await host.OkAsync("label_new", new { testLabel = true, printerId = "datei" });
            var items = neutral["outline"]!["labels"]![0]!["pages"]![0]!["items"]!.AsArray();
            Assert.DoesNotContain(items, i => (string?)i!["type"] == "image");
            Assert.DoesNotContain(items, i => (string?)i!["name"] == "QR");
        }
    }

    [Fact]
    public async Task Zpl_Netzwerkdrucker_meldet_Material_Laenge_und_Verfahren_aber_nicht_die_Breite()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = new List<string>();
        using var stop = new CancellationTokenSource();
        var serve = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                var stream = client.GetStream();
                var buffer = new byte[256];
                int read = await stream.ReadAsync(buffer, stop.Token);
                var request = Encoding.Latin1.GetString(buffer, 0, read);
                lock (requests) requests.Add(request);
                string answer = request.Contains("~HS", StringComparison.Ordinal)
                    ? Stx + "030,0,0,0406,000,0,0,0,000,0,0,0" + Etx + "\r\n" + Stx + "001,0,0,0,1,2,4,0,00000000,1,000" + Etx + "\r\n" + Stx + "1234,0" + Etx + "\r\n"
                    : Stx + "  +10.0.............. DARKNESS\r\n  GAP/NOTCH.......... MEDIA TYPE\r\n  THERMAL-TRANS...... PRINT METHOD\r\n  832 8/MM FULL...... PRINT WIDTH\r\n  0406............... LABEL LENGTH\r\n" + Etx;
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), stop.Token);
            }
        });
        try
        {
            var zpl = new PrinterDefinition("zpl", "Lager ZPL", PrinterKind.Network, "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture));
            var file = new PrinterDefinition("datei", "Datei", PrinterKind.File, Path.Combine(Path.GetTempPath(), "plakette-test-nie.zpl"));
            var (host, _) = await StartAsync(new PlaketteSettings { Printers = [zpl, file] });
            await using (host)
            {
                var query = await host.OkAsync("printer_media_query", new { printerId = "zpl" });
                Assert.True((bool)query["queried"]!);
                Assert.False((bool)query["widthReported"]!);
                Assert.Equal("gap", (string?)query["reported"]!["media"]);
                Assert.Equal("thermalTransfer", (string?)query["reported"]!["method"]);
                Assert.Equal(50.8, (double)query["reported"]!["lengthMm"]!);
                Assert.Null(query["reported"]!["widthMm"]);
                Assert.Equal(104.1, (double)query["printWidthMm"]!);
                lock (requests)
                {
                    Assert.Contains(requests, r => r.StartsWith("~HS", StringComparison.Ordinal));
                    Assert.Contains(requests, r => r.Contains("^HH", StringComparison.Ordinal));
                }

                // Ein Datei-Drucker meldet nichts: nicht gefragt, Grund genannt
                var none = await host.OkAsync("printer_media_query", new { printerId = "datei" });
                Assert.False((bool)none["queried"]!);
                Assert.False(string.IsNullOrWhiteSpace((string?)none["message"]));
            }
        }
        finally
        {
            await stop.CancelAsync();
            listener.Stop();
            try { await serve; } catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
    }

    [Fact]
    public void Antwort_auf_HH_wird_gelesen()
    {
        var info = Core.Devices.MediaQuery.ParseConfiguration("\u0002  +10.0.... DARKNESS\r\n  CONTINUOUS......... MEDIA TYPE\r\n  DIRECT-THERMAL..... PRINT METHOD\r\n  576 8/MM FULL...... PRINT WIDTH\r\n  39.0IN   988MM..... MAXIMUM LENGTH\r\n\u0003");
        Assert.NotNull(info);
        Assert.Equal(MediaType.Continuous, info.Media);
        Assert.Equal(PrintMethod.DirectThermal, info.Method);
        Assert.Equal(576, info.PrintWidthDots);
        Assert.Null(info.LabelLengthDots);
        Assert.Equal(MediaType.BlackMark, Core.Devices.MediaQuery.ParseConfiguration("MARK..... MEDIA TYPE")!.Media);
        Assert.Null(Core.Devices.MediaQuery.ParseConfiguration("nichts davon"));
        Assert.Null(Core.Devices.MediaQuery.ParseConfiguration(null));
    }

    [Fact]
    public void Geladene_Rolle_wird_bereinigt_und_gespeichert()
    {
        Assert.Null(LoadedMedia.Normalize(new LoadedMedia { WidthMm = double.NaN, Name = " \t " }));
        var media = LoadedMedia.Normalize(new LoadedMedia { WidthMm = 62.04, LengthMm = 100, Media = MediaType.Continuous, Name = "DK\n22205" })!;
        Assert.Equal(62, media.WidthMm);
        Assert.Null(media.LengthMm);
        Assert.Equal("DK 22205", media.Name);
        Assert.Null(LoadedMedia.Normalize(new LoadedMedia { WidthMm = 2.9 }));
        Assert.Equal(LoadedMedia.MaxNameLength, LoadedMedia.CleanName(new string('x', 200))!.Length);

        using var temp = new TempFolder();
        var path = temp.File("einstellungen.json");
        var printer = new PrinterDefinition("a", "A", PrinterKind.File, temp.File("a.zpl")) { LoadedMedia = media };
        SettingsStore.Save(new PlaketteSettings { Printers = [printer] }, path);
        var loaded = SettingsStore.Load(path).Printers.Single();
        Assert.Equal(media, loaded.LoadedMedia);
        Assert.Equal(printer, loaded);
        Assert.NotEqual(printer, printer with { LoadedMedia = null });
    }
}
