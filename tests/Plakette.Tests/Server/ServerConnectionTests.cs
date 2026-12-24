// SPDX-License-Identifier: MIT
using System.Net;
using Plakette.Core.Extensibility;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Secrets;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Server;

/// <summary>Verbindungsdienst: Adresse, Verträglichkeit, Anmeldung, Schlüssel über mehrere Fenster, Zustand und Fehlertexte.</summary>
public sealed class ServerConnectionTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();

    public void Dispose() => _temp.Dispose();

    private ServerConnection Connect(string url = FakeSetzerei.Url, IModuleSecretStore? secrets = null)
    {
        var connection = new ServerConnection(_temp.Path, () => secrets ?? _secrets, _server.Handler);
        connection.Configure(new PlaketteSettings { ServerUrl = url });
        return connection;
    }

    [Theory]
    [InlineData("https://etiketten.example", "https://etiketten.example/")]
    [InlineData("etiketten.example", "https://etiketten.example/")]
    [InlineData(" https://Etiketten.example/setzerei ", "https://etiketten.example/setzerei/")]
    [InlineData("localhost:9320", "http://localhost:9320/")]
    [InlineData("127.0.0.1:9320", "http://127.0.0.1:9320/")]
    public void Adresse_wird_verstanden(string typed, string url) => Assert.Equal(url, ServerConnection.Parse(typed));

    [Theory]
    [InlineData("http://etiketten.example")]
    [InlineData("ftp://etiketten.example")]
    [InlineData("https://wer:geheim@etiketten.example")]
    [InlineData("")]
    [InlineData("file:///c:/x")]
    public void Unbrauchbare_und_unverschluesselte_Adressen_werden_abgelehnt(string typed)
    {
        Assert.Equal(ServerProblem.Local, Assert.Throws<ServerException>(() => ServerConnection.Parse(typed)).Problem);
        Assert.Equal("", SettingsStore.NormalizeServerUrl(typed));
    }

    [Fact]
    public async Task Ohne_Server_gibt_es_keinen_Client_und_keine_Anfrage()
    {
        using var connection = Connect("");
        Assert.Equal(ServerState.None, connection.State);
        Assert.False(await connection.ConnectAsync());
        var ex = await Assert.ThrowsAsync<ServerException>(() => connection.RunAsync((c, ct) => c.Library.FoldersAsync(ct)));
        Assert.Equal(ServerProblem.NotConfigured, ex.Problem);
        connection.Configure(new PlaketteSettings { ServerUrl = FakeSetzerei.Url, ServerDisabled = true });
        Assert.False(connection.IsConfigured);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Anmeldung_zeigt_den_Code_und_liegt_danach_nur_in_der_geschuetzten_Ablage()
    {
        using var connection = Connect();
        await connection.LoadSignInAsync();
        Assert.Equal(ServerState.SignedOut, connection.State);
        string? code = null;
        var name = await connection.SignInAsync(p => { code = p.Code; return Task.CompletedTask; });
        Assert.Equal(("Greta", "WXYZ-1234"), (name, code));
        Assert.Equal(ServerState.Connected, connection.State);
        Assert.True(connection.Has("changes"));
        Assert.Equal("9.9.0", connection.Info?.ServerVersion);
        // Verträglichkeit vor dem Code
        Assert.Equal("GET client/compatibility", _server.Requests[0][.."GET client/compatibility".Length]);

        // Ein neuer Lauf findet die Anmeldung wieder
        using var second = Connect();
        await second.LoadSignInAsync();
        Assert.Equal(("Greta", ServerState.Unknown), (second.User?.Name, second.State));

        await connection.SignOutAsync();
        Assert.Equal(ServerState.SignedOut, connection.State);
        Assert.False(_secrets.Contains(ServerTokenStore.Module, ServerTokenStore.KeyFor(new Uri(FakeSetzerei.Url))));
        // Im Datenordner steht nirgends ein Schlüssel
        foreach (var file in Directory.EnumerateFiles(_temp.Path, "*", SearchOption.AllDirectories)) Assert.DoesNotContain("sza_", File.ReadAllText(file));
    }

    [Fact]
    public async Task Abgelehnte_Anmeldung_und_unvertraegliche_Server_sagen_warum()
    {
        using var connection = Connect();
        _server.Approves = "";
        var denied = await Assert.ThrowsAsync<ServerException>(() => connection.SignInAsync(_ => Task.CompletedTask));
        Assert.Equal(Core.Resources.ServerStrings.Server_SignIn_Denied, denied.Message);

        _server.Fit = "clientTooOld";
        _server.MinimumVersion = "12.0";
        var old = await Assert.ThrowsAsync<ServerException>(() => connection.SignInAsync(_ => throw new InvalidOperationException("darf keinen Code zeigen")));
        Assert.Equal(ServerProblem.Incompatible, old.Problem);
        Assert.Contains("12.0", old.Message);
        Assert.Equal(ServerProblem.Incompatible, (await Assert.ThrowsAsync<ServerException>(() => connection.ProbeAsync(FakeSetzerei.Url))).Problem);
    }

    [Fact]
    public async Task Pruefen_erkennt_wer_keine_Setzerei_ist()
    {
        using var connection = Connect("");
        Assert.Equal(FakeSetzerei.Url, await connection.ProbeAsync("etiketten.example"));
        _server.Fail = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Willkommen</html>") };
        var page = await Assert.ThrowsAsync<ServerException>(() => connection.ProbeAsync("etiketten.example"));
        Assert.Contains("etiketten.example", page.Message);
        _server.Fail = _ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://anderswo.example/") } };
        Assert.Equal(ServerProblem.Refused, (await Assert.ThrowsAsync<ServerException>(() => connection.ProbeAsync("etiketten.example"))).Problem);
        _server.Fail = null;
        _server.Offline = true;
        Assert.Equal(ServerProblem.Offline, (await Assert.ThrowsAsync<ServerException>(() => connection.ProbeAsync("etiketten.example"))).Problem);
        Assert.False(connection.IsConfigured);
    }

    [Fact]
    public async Task Zwei_Fenster_erneuern_nie_mit_demselben_Schluessel()
    {
        // Eigene Ablagen über derselben Datei, wie zwei Prozesse
        var file = _temp.File("geheim.json");
        ProtectedSecretStore Store() => new(file, null, null);
        _server.SignIn(Store());
        using var a = Connect(secrets: Store());
        using var b = Connect(secrets: Store());
        Assert.True(await a.ConnectAsync());
        Assert.True(await b.ConnectAsync());
        for (int i = 0; i < 5; i++)
        {
            _server.ExpireAccess();
            await Task.WhenAll(Enumerable.Range(0, 8).Select(n => (n % 2 == 0 ? a : b).RunAsync((c, ct) => c.Library.FoldersAsync(ct))));
        }
        Assert.Equal(ServerState.Connected, a.State);
        Assert.Equal(ServerState.Connected, b.State);
        Assert.Equal(5, _server.Requests.Count(r => r == "POST client/refresh"));
    }

    [Fact]
    public async Task Beendeter_Zugang_fuehrt_zur_Anmeldung_und_loescht_die_Schluessel()
    {
        _server.SignIn(_secrets);
        using var connection = Connect();
        Assert.True(await connection.ConnectAsync());
        _server.EndSessions();
        var ex = await Assert.ThrowsAsync<ServerException>(() => connection.RunAsync((c, ct) => c.Library.FoldersAsync(ct)));
        Assert.Equal(ServerProblem.SignInRequired, ex.Problem);
        Assert.Equal(ServerState.SignedOut, connection.State);
        Assert.False(_secrets.Contains(ServerTokenStore.Module, ServerTokenStore.KeyFor(new Uri(FakeSetzerei.Url))));
    }

    [Fact]
    public async Task Meldet_sich_im_anderen_Fenster_jemand_anderes_an_arbeitet_dieses_nicht_unter_dessen_Namen_weiter()
    {
        _server.SignIn(_secrets);
        using var connection = Connect();
        Assert.True(await connection.ConnectAsync());
        _server.SignIn(_secrets, "Otto");
        _server.ExpireAccess();
        var ex = await Assert.ThrowsAsync<ServerException>(() => connection.RunAsync((c, ct) => c.Library.FoldersAsync(ct)));
        Assert.Equal(ServerProblem.SignInRequired, ex.Problem);
        // Ottos Anmeldung bleibt und wird jetzt auch hier angezeigt
        Assert.Equal("Otto", connection.User?.Name);
        Assert.True(await connection.ConnectAsync());
    }

    [Fact]
    public async Task Ausfall_ist_ein_Zustand_und_geht_von_selbst_vorbei()
    {
        _server.SignIn(_secrets);
        using var connection = Connect();
        int changes = 0;
        connection.Changed += () => changes++;
        _server.Offline = true;
        Assert.False(await connection.ConnectAsync());
        Assert.Equal(ServerState.Offline, connection.State);
        Assert.True(connection.IsSignedIn);
        Assert.Contains("etiketten.example", connection.Problem);
        _server.Offline = false;
        await connection.RunAsync((c, ct) => c.Library.FoldersAsync(ct));
        Assert.Equal(ServerState.Connected, connection.State);
        Assert.Null(connection.Problem);
        Assert.True(changes >= 2);
    }

    [Fact]
    public async Task Fehler_des_Servers_kommen_mit_seinem_Satz_ohne_Steuerzeichen()
    {
        _server.SignIn(_secrets);
        using var connection = Connect();
        _server.Map("GET", "library/folders", _ => FakeSetzerei.Error(HttpStatusCode.Forbidden, "SET-1011", "Das\r\ndürfen \u001b[31mSie nicht. " + new string('x', 900)));
        var ex = await Assert.ThrowsAsync<ServerException>(() => connection.RunAsync((c, ct) => c.Library.FoldersAsync(ct)));
        Assert.Equal((ServerProblem.Refused, "SET-1011"), (ex.Problem, ex.Code));
        Assert.StartsWith("Das  dürfen ", ex.Message);
        Assert.DoesNotContain(ex.Message, char.IsControl);
        Assert.True(ex.Message.Length <= 501);
    }

    [Fact]
    public async Task Abbruch_bleibt_ein_Abbruch()
    {
        _server.SignIn(_secrets);
        using var connection = Connect();
        using var cancel = new CancellationTokenSource();
        _server.Before = r => { if (r.Path == "library/folders") cancel.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.RunAsync((c, ct) => c.Library.FoldersAsync(ct), cancel.Token));
        Assert.Equal(ServerState.Connected, connection.State);
    }

    [Fact]
    public void Geheimwerte_zweier_Prozesse_ueberschreiben_sich_nicht()
    {
        var file = _temp.File("geheim.json");
        var stores = Enumerable.Range(0, 4).Select(_ => new ProtectedSecretStore(file, null, null)).ToList();
        Parallel.For(0, 40, i => stores[i % 4].Set("test", "k" + i, "wert"));
        for (int i = 0; i < 40; i++) Assert.True(stores[0].Contains("test", "k" + i), "k" + i);
    }
}
