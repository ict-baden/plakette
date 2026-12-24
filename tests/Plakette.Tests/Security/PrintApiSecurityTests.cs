// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Settings;
using Plakette.Tests.Production;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Security;

/// <summary>SEC-011, SEC-012, SEC-036 (Druck-API), SEC-035 (Hotfolder) und die transaktionale Zähler-Reservierung.</summary>
[Collection(ProductionCollection.Name)]
public sealed class PrintApiSecurityTests : IDisposable
{
    private const string Token = "geheimes-token-fuer-tests";
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();
    private readonly ProductionMonitor? _previous = ProductionMonitor.Current;

    public PrintApiSecurityTests()
    {
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Artikel", Prompt = "Artikelnummer" });
        document.Items.Add(new TextItem { Id = "t1", Name = "Text", X = 2, Y = 2, Content = "A{Artikel}", FontHeightMm = 2 });
        Directory.CreateDirectory(_temp.File("vorlagen"));
        LabelFile.Save(LabelValidator.Normalize(document), _temp.File("vorlagen", "artikel.plakette"));
    }

    public void Dispose()
    {
        ProductionMonitor.Use(_previous);
        _temp.Dispose();
    }

    private PrintApiServer Server(PrintApiSettings? api = null, X509Certificate2? certificate = null) => new(new PrintApiOptions
    {
        Api = api ?? new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash(Token), TemplateFolder = _temp.File("vorlagen") },
        Settings = () => new PlaketteSettings
        {
            Printers = [new PrinterDefinition("p1", "Lager", PrinterKind.File, _temp.File("api.zpl"))],
            DefaultPrinterId = "p1",
        },
        Clock = new FixedClock(Now),
        Platform = () => new UnsupportedPlatform(),
        Version = "test",
        PortOverride = 0,
        Certificate = certificate,
        LanOnLoopback = true,
    });

    private static StringContent Job() => new("""{ "label": "artikel", "variables": { "Artikel": "5" } }""", Encoding.UTF8, "application/json");

    // ================= Annehmen von Verbindungen =================

    [Fact]
    public async Task Zurueckgesetzte_Verbindungen_beenden_den_Dienst_nicht()
    {
        await using var server = Server();
        server.Start();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        for (int round = 0; round < 40; round++)
        {
            for (int i = 0; i < 25; i++) TcpReset.Send(server.Port);
            // Nach jeder Runde: der Dienst antwortet noch
            using var answer = await StatusAsync(http, server.Port);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }
        Assert.True(server.Running);
        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(server.Running);
    }

    /// <summary>
    /// Fragt den Zustand ab. macOS nimmt auch schon zurückgesetzte Verbindungen an; bis ihre Bearbeitung endet, belegen sie die
    /// 8 gleichzeitigen Verbindungen, und eine weitere schließt der Dienst sofort. Deshalb höchstens 10 s lang wiederholen.
    /// </summary>
    private static async Task<HttpResponseMessage> StatusAsync(HttpClient http, int port)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return await http.GetAsync(new Uri($"http://127.0.0.1:{port}/api/v1/status")); }
            catch (HttpRequestException) when (waited.Elapsed < TimeSpan.FromSeconds(10)) { await Task.Delay(20); }
        }
    }

    [Fact]
    public async Task Unerwartetes_Ende_des_Annehmens_ist_kein_laufender_Dienst()
    {
        var monitor = new ProductionMonitor(new ProductionSettings { LogFolder = _temp.File("protokoll") }, new FixedClock(Now));
        ProductionMonitor.Use(monitor);
        await using var server = Server();
        server.Start();
        server.Listeners[0].Stop();
        for (int i = 0; i < 300 && server.Running; i++) await Task.Delay(100);
        Assert.False(server.Running);
        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var entries = monitor.Log.Read().Where(e => e.Kind == ProductionEventKind.Automation).ToList();
        Assert.Contains(entries, e => !e.Success && e.Message == Core.Resources.ProductionStrings.Production_Api_Stopped);
        // Nach dem Stopp startet derselbe Dienst wieder
        server.Start();
        Assert.True(server.Running);
    }

    // ================= SEC-036 / SEC-012 =================

    [Fact]
    public async Task Ohne_Vorlagenordner_startet_die_API_nicht()
    {
        await using var server = Server(new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash(Token) });
        var error = Assert.Throws<ProductionException>(server.Start);
        Assert.Contains("Vorlagenordner", error.Message, StringComparison.Ordinal);
        Assert.False(server.Running);
    }

    [Fact]
    public async Task LAN_ohne_Zertifikat_nur_ausdruecklich_und_mit_Warnung()
    {
        var lan = new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash(Token), TemplateFolder = _temp.File("vorlagen"), Binding = ApiBinding.Lan };
        await using (var refused = Server(lan))
        {
            Assert.Throws<ProductionException>(refused.Start);
            Assert.False(refused.Running);
        }
        await using var allowed = Server(lan with { AllowUnencryptedLan = true });
        allowed.Start();
        Assert.True(allowed.Running);
        Assert.NotNull(allowed.Warning);
        Assert.False(allowed.Encrypted);
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    [Fact]
    public async Task Mit_Zertifikat_nur_HTTPS()
    {
        using var certificate = SelfSigned();
        var lan = new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash(Token), TemplateFolder = _temp.File("vorlagen"), Binding = ApiBinding.Lan };
        await using var server = Server(lan, certificate);
        server.Start();
        Assert.True(server.Encrypted);
        Assert.Null(server.Warning);
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.Thumbprint == certificate.Thumbprint };
        using var https = new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:" + server.Port + "/"), Timeout = TimeSpan.FromSeconds(20) };
        https.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var status = await https.GetAsync("api/v1/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);

        using var plain = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.Port + "/"), Timeout = TimeSpan.FromSeconds(20) };
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => plain.GetAsync("api/v1/status"));
    }

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20", true)]
    [InlineData("192.168.1.21", "192.168.1.20", false)]
    [InlineData("10.1.7.9", "10.1.0.0/16", true)]
    [InlineData("10.2.0.1", "10.1.0.0/16", false)]
    [InlineData("127.0.0.1", "10.1.0.0/16", true)]
    [InlineData("fd00::5", "fd00::/8", true)]
    public void Erlaubte_Absender_im_LAN(string address, string clients, bool allowed) =>
        Assert.Equal(allowed, PrintApiServer.IsAllowed(IPAddress.Parse(address), ApiBinding.Lan, [clients]));

    [Fact]
    public async Task Ungueltiger_erlaubter_Absender_verhindert_den_Start()
    {
        await using var server = Server(new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash(Token), TemplateFolder = _temp.File("vorlagen"), AllowedClients = "10.1.0.0/99" });
        Assert.Throws<ProductionException>(server.Start);
    }

    // ================= SEC-011 =================

    [Fact]
    public async Task Langer_Auftrag_ueber_die_Frist_wird_zu_Ende_gedruckt_und_beantwortet()
    {
        await using var server = Server();
        server.ReadTimeout = TimeSpan.FromMilliseconds(200);
        server.BeforePrint = _ => Task.Delay(800);
        server.Start();
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.Port + "/"), Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await client.PostAsync("api/v1/print", Job());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Request-Id"));
        Assert.True(File.Exists(_temp.File("api.zpl")));
    }

    [Fact]
    public async Task Stopp_wartet_auf_den_laufenden_Auftrag()
    {
        await using var server = Server();
        var started = new TaskCompletionSource();
        server.BeforePrint = async _ =>
        {
            started.SetResult();
            await Task.Delay(600);
        };
        server.Start();
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.Port + "/"), Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var request = client.PostAsync("api/v1/print", Job());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await server.StopAsync();
        Assert.True(File.Exists(_temp.File("api.zpl")));
        using var response = await request;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unerwarteter_Fehler_ergibt_eine_Antwort_mit_Kennung()
    {
        await using var server = Server();
        server.BeforePrint = _ => throw new InvalidOperationException("kaputt");
        server.Start();
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.Port + "/"), Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await client.PostAsync("api/v1/print", Job());
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var id = Assert.Single(response.Headers.GetValues("X-Request-Id"));
        Assert.Contains(id, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nach_einem_Sendeversuch_bleiben_Seriennummern_verbraucht()
    {
        var store = new GlobalVariableStore(_temp.File("globals.json"));
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "10" }]);
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new GlobalVariableReference { Name = "Serie" });
        document.Items.Add(new TextItem { Id = "t1", Name = "Text", X = 2, Y = 2, Content = "S{Serie}", FontHeightMm = 2 });
        LabelFile.Save(LabelValidator.Normalize(document), _temp.File("vorlagen", "serie.plakette"));
        // Ein „Drucker“, dessen Senden scheitert: Datei in einem Ordner, den es als Datei nicht gibt
        var runner = new JobRunner(new JobRunnerOptions
        {
            TemplateFolder = _temp.File("vorlagen"),
            Settings = new PlaketteSettings
            {
                Printers = [new PrinterDefinition("p1", "Kaputt", PrinterKind.File, _temp.Path)],
                DefaultPrinterId = "p1",
                GlobalVariablesPath = store.Path,
            },
            Clock = new FixedClock(Now),
            Platform = () => new UnsupportedPlatform(),
        });
        var outcome = Assert.Single(await runner.RunAsync([new ProductionJob { Template = "serie", Quantity = 3 }], CancellationToken.None));
        Assert.False(outcome.Success);
        // Ein Teil könnte gedruckt sein: 10, 11, 12 werden nie ein zweites Mal vergeben
        Assert.Equal("13", store.Load().Single().Value);
    }

    // ================= SEC-035 =================

    [Fact]
    public async Task Liegen_gebliebene_Datei_in_Arbeit_kommt_mit_Meldung_in_Fehler()
    {
        var folder = Directory.CreateDirectory(_temp.File("eingang")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(folder, Hotfolder.WorkFolderName)).FullName;
        File.WriteAllText(Path.Combine(work, "auftrag.csv"), "_FORMAT;Artikel\nartikel;1\n");
        await using var hotfolder = new Hotfolder(new HotfolderDefinition { Folder = folder, TemplateFolder = _temp.File("vorlagen") },
            () => new PlaketteSettings(), new FixedClock(Now), () => new UnsupportedPlatform());

        await hotfolder.ProcessPendingAsync(waitUntilStable: false, CancellationToken.None);

        Assert.Empty(Directory.GetFiles(work));
        var error = Path.Combine(folder, "Fehler", "auftrag.csv");
        Assert.True(File.Exists(error));
        Assert.Contains("auftrag.csv", File.ReadAllText(error + Hotfolder.ErrorSuffix), StringComparison.Ordinal);
        Assert.Equal(1, hotfolder.Status.Failed);
    }

    [Fact]
    public async Task Datei_die_ein_anderer_Prozess_bearbeitet_bleibt_in_Arbeit()
    {
        var folder = Directory.CreateDirectory(_temp.File("eingang")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(folder, Hotfolder.WorkFolderName)).FullName;
        var busy = Path.Combine(work, "auftrag.csv");
        File.WriteAllText(busy, "x");
        await using var hotfolder = new Hotfolder(new HotfolderDefinition { Folder = folder }, () => new PlaketteSettings(), new FixedClock(Now), () => new UnsupportedPlatform());
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(0, hotfolder.RecoverOrphans());
        Assert.True(File.Exists(busy));
    }

    [Fact]
    public async Task Unerwarteter_Fehler_legt_die_Datei_als_gescheitert_ab()
    {
        var folder = Directory.CreateDirectory(_temp.File("eingang")).FullName;
        File.WriteAllText(Path.Combine(folder, "auftrag.csv"), "_FORMAT;Artikel\nartikel;1\n");
        // Einstellungen, deren Abruf scheitert: kein IOException – früher blieb die Datei still in Arbeit liegen
        await using var hotfolder = new Hotfolder(new HotfolderDefinition { Folder = folder, TemplateFolder = _temp.File("vorlagen") },
            () => throw new InvalidOperationException("kaputt"), new FixedClock(Now), () => new UnsupportedPlatform());

        await hotfolder.ProcessPendingAsync(waitUntilStable: false, CancellationToken.None);

        Assert.Empty(Directory.GetFiles(Path.Combine(folder, Hotfolder.WorkFolderName)));
        Assert.True(File.Exists(Path.Combine(folder, "Fehler", "auftrag.csv" + Hotfolder.ErrorSuffix)));
    }
}
