// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Settings;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Production;

/// <summary>Lokale Druck-API (Kapitel 14 IC-638, IC-640, IC-641, IC-689, IC-715): opt-in, nur localhost/LAN, Token, JSON.</summary>
[Collection(ProductionCollection.Name)]
public sealed class PrintApiTests : IDisposable
{
    private const string Token = "geheimes-token-fuer-tests";
    private readonly TempFolder _temp = new();

    public PrintApiTests()
    {
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Artikel", Prompt = "Artikelnummer", Required = true });
        document.Variables.Add(new SpecialVariable { Name = "Von", Value = SpecialValue.RemoteIp });
        document.Items.Add(new TextItem { Id = "t1", Name = "Text", X = 2, Y = 2, Content = "A{Artikel} {Von}", FontHeightMm = 2 });
        LabelFile.Save(LabelValidator.Normalize(document), _temp.File("artikel.plakette"));
    }

    public void Dispose() => _temp.Dispose();

    private PrintApiServer Server(PrintApiSettings? api = null) => new(new PrintApiOptions
    {
        Api = api ?? new PrintApiSettings { Enabled = true, TokenHash = ApiToken.Hash(Token), TemplateFolder = _temp.Path },
        Settings = () => new PlaketteSettings
        {
            Printers = [new PrinterDefinition("p1", "Lager", PrinterKind.File, _temp.File("api.zpl"))],
            DefaultPrinterId = "p1",
        },
        Clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(1))),
        Platform = () => new UnsupportedPlatform(),
        Version = "0.2-test",
        PortOverride = 0,
    });

    private static ApiRequest Request(string method, string path, string? body = null, string? token = Token) => new(method, path, "a=1",
        token is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["authorization"] = "Bearer " + token },
        Encoding.UTF8.GetBytes(body ?? ""));

    [Theory]
    [InlineData("127.0.0.1", ApiBinding.Localhost, true)]
    [InlineData("::1", ApiBinding.Localhost, true)]
    [InlineData("192.168.1.5", ApiBinding.Localhost, false)]
    [InlineData("192.168.1.5", ApiBinding.Lan, true)]
    [InlineData("10.1.2.3", ApiBinding.Lan, true)]
    [InlineData("172.20.0.1", ApiBinding.Lan, true)]
    [InlineData("172.32.0.1", ApiBinding.Lan, false)]
    [InlineData("8.8.8.8", ApiBinding.Lan, false)]
    [InlineData("fd00::1", ApiBinding.Lan, true)]
    [InlineData("2001:db8::1", ApiBinding.Lan, false)]
    [InlineData("::ffff:192.168.0.9", ApiBinding.Lan, true)]
    public void Nur_dieser_Rechner_bzw_private_Netze(string address, ApiBinding binding, bool allowed) =>
        Assert.Equal(allowed, PrintApiServer.IsAllowed(IPAddress.Parse(address), binding));

    [Fact]
    public void Token_wird_nur_als_Hash_gespeichert_und_in_fester_Zeit_verglichen()
    {
        var token = ApiToken.Create();
        var hash = ApiToken.Hash(token);

        Assert.True(token.Length >= 40);
        Assert.True(ApiToken.IsHash(hash));
        Assert.True(ApiToken.Matches(token, hash));
        Assert.False(ApiToken.Matches(token + "x", hash));
        Assert.False(ApiToken.Matches(token, ""));
        Assert.Equal("", PrintApiSettings.Normalize(new PrintApiSettings { TokenHash = "kein hash", Port = 80 }).TokenHash);
        Assert.Equal(PrintApiSettings.DefaultPort, PrintApiSettings.Normalize(new PrintApiSettings { Port = 80 }).Port);
        Assert.Throws<ProductionException>(() => Server(new PrintApiSettings { Enabled = true }).Start());
    }

    [Fact]
    public async Task Anfragen_ohne_gueltiges_Token_werden_abgewiesen()
    {
        var server = Server();

        var none = await server.HandleAsync(Request("GET", "/api/v1/status", token: null), IPAddress.Loopback, 9310, CancellationToken.None);
        var wrong = await server.HandleAsync(Request("GET", "/api/v1/status", token: "falsch"), IPAddress.Loopback, 9310, CancellationToken.None);

        Assert.Equal(401, none.Status);
        Assert.Equal(401, wrong.Status);
        Assert.DoesNotContain("Lager", none.Text);
    }

    [Fact]
    public async Task Inhalt_in_der_Codepage_von_Windows_wird_gelesen()
    {
        var server = Server();
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var request = Request("POST", "/api/v1/zpl", "{}") with { Body = System.Text.Encoding.GetEncoding(1252).GetBytes("""{ "label": "artikel", "Artikel": "Größe – 5 €" }""") };
        var zpl = await server.HandleAsync(request, IPAddress.Loopback, 9310, CancellationToken.None);
        Assert.Equal(200, zpl.Status);
        Assert.Contains("AGröße – 5 €", zpl.Text);
    }

    [Fact]
    public async Task Status_Vorlagen_Variablen_Druck_und_ZPL()
    {
        var server = Server();
        var ct = CancellationToken.None;

        var status = await server.HandleAsync(Request("GET", "/api/v1/status"), IPAddress.Loopback, 9310, ct);
        var templates = await server.HandleAsync(Request("GET", "/api/v1/templates"), IPAddress.Loopback, 9310, ct);
        var template = await server.HandleAsync(Request("GET", "/api/v1/templates/artikel"), IPAddress.Loopback, 9310, ct);
        var print = await server.HandleAsync(Request("POST", "/api/v1/print", """{ "label": "artikel", "quantity": 2, "variables": { "Artikel": "4711" } }"""), IPAddress.Parse("192.168.0.7"), 9310, ct);
        var zpl = await server.HandleAsync(Request("POST", "/api/v1/zpl", """{ "label": "artikel", "Artikel": "99" }"""), IPAddress.Loopback, 9310, ct);
        var bad = await server.HandleAsync(Request("POST", "/api/v1/print", """{ "label": "artikel" }"""), IPAddress.Loopback, 9310, ct);
        var outside = await server.HandleAsync(Request("GET", "/api/v1/templates/..%2F..%2Fwindows"), IPAddress.Loopback, 9310, ct);
        var method = await server.HandleAsync(Request("DELETE", "/api/v1/print"), IPAddress.Loopback, 9310, ct);
        var missing = await server.HandleAsync(Request("GET", "/irgendwo"), IPAddress.Loopback, 9310, ct);

        Assert.Equal(200, status.Status);
        using (var json = JsonDocument.Parse(status.Text))
        {
            Assert.Equal("0.2-test", json.RootElement.GetProperty("version").GetString());
            Assert.Equal("Lager", json.RootElement.GetProperty("printers")[0].GetProperty("name").GetString());
        }
        Assert.Contains("artikel.plakette", templates.Text);
        Assert.Contains("\"Artikelnummer\"", template.Text);
        Assert.Equal(200, print.Status);
        Assert.Contains("A4711 192.168.0.7", File.ReadAllText(_temp.File("api.zpl")));
        Assert.Equal(200, zpl.Status);
        Assert.StartsWith("text/plain", zpl.ContentType);
        Assert.Contains("A99 127.0.0.1", zpl.Text);
        Assert.Equal(422, bad.Status);
        Assert.Contains("\"ok\":false", bad.Text);
        Assert.Equal(404, outside.Status);
        Assert.Equal(405, method.Status);
        Assert.Equal(404, missing.Status);
    }

    [Fact]
    public async Task Zu_grosse_und_kaputte_Anfragen_werden_abgewiesen()
    {
        // Zeilen einer Anfrage mit CR LF, am Ende eine Leerzeile
        static Task<ApiRequest?> Read(params string[] lines) => ApiRequest.ReadAsync(
            new MemoryStream(Encoding.ASCII.GetBytes(lines.Length == 0 ? "" : string.Join("\r\n", lines) + "\r\n\r\n")), CancellationToken.None);

        var large = await Assert.ThrowsAsync<ApiRequestException>(() => Read("POST /api/v1/print HTTP/1.1", "Content-Length: " + (PrintApiServer.MaxBodyBytes + 1)));
        var chunked = await Assert.ThrowsAsync<ApiRequestException>(() => Read("POST /api/v1/print HTTP/1.1", "Transfer-Encoding: chunked"));
        var line = await Assert.ThrowsAsync<ApiRequestException>(() => Read("KAPUTT"));
        var header = await Assert.ThrowsAsync<ApiRequestException>(() => Read("GET / HTTP/1.1", "X: " + new string('a', PrintApiServer.MaxHeaderBytes)));
        var ok = await Read("GET /api/v1/status?x=1 HTTP/1.1", "Authorization: Bearer abc");

        Assert.Equal(413, large.Status);
        Assert.Equal(411, chunked.Status);
        Assert.Equal(400, line.Status);
        Assert.Equal(431, header.Status);
        Assert.Equal(("GET", "/api/v1/status", "x=1", "abc"), (ok!.Method, ok.Path, ok.Query, ok.BearerToken));
        Assert.Null(await Read());
    }

    [Fact]
    public async Task Echte_HTTP_Anfrage_ueber_localhost()
    {
        await using var server = Server();
        server.Start();
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.Port + "/"), Timeout = TimeSpan.FromSeconds(20) };

        using var unauthorized = await client.GetAsync("api/v1/status");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var status = await client.GetAsync("api/v1/status");
        using var print = await client.PostAsync("api/v1/print", new StringContent("""{ "label": "artikel", "variables": { "Artikel": "5" } }""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal(HttpStatusCode.OK, print.StatusCode);
        Assert.Contains("\"ok\":true", await print.Content.ReadAsStringAsync());
        Assert.Equal("no-store", status.Headers.CacheControl?.ToString());
        Assert.False(status.Headers.Contains("Access-Control-Allow-Origin"));
        await server.StopAsync();
        Assert.False(server.Running);
    }
}
