// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Plakette.Core.Extensibility;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Setzerei.Client;

namespace Plakette.Tests.Server;

/// <summary>Änderungen auf dem Server verfolgen: ohne Anmeldung still, nach Fehlern weiter, nie doppelt oder mit fremdem Stand.</summary>
public sealed class ServerWatcherTests : IDisposable
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(20);
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly ConcurrentQueue<IReadOnlyList<LibraryChange>> _seen = new();

    public void Dispose() => _temp.Dispose();

    private ServerConnection Connection(string url = FakeSetzerei.Url)
    {
        var connection = new ServerConnection(_temp.File("daten"), () => _secrets, _server.Handler);
        connection.Configure(new PlaketteSettings { ServerUrl = url });
        return connection;
    }

    /// <summary>Eigene Liste mit eigener Sperre: Der Beobachter liest sie, während der Test sie ergänzt.</summary>
    private readonly List<JsonObject> _changes = [];

    public ServerWatcherTests() => _server.Map("GET", "library/changes", r =>
    {
        if (r.User.Length == 0) return FakeSetzerei.Error(HttpStatusCode.Unauthorized, "SET-1010");
        lock (_changes)
        {
            int since = int.TryParse(r.Value("since"), out var from) ? from : _changes.Count;
            return FakeSetzerei.Ok(new { items = _changes.Skip(since).ToArray(), next = _changes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), more = false });
        }
    });

    private void Change(string id, string kind = "file", string change = "revised")
    {
        lock (_changes)
            _changes.Add(new JsonObject { ["number"] = _changes.Count + 1, ["at"] = "2026-12-24T10:00:00Z", ["kind"] = kind, ["id"] = id, ["name"] = id, ["change"] = change, ["available"] = true });
    }

    private int Asked() => _server.Requests.Count(r => r.StartsWith("GET library/changes", StringComparison.Ordinal));

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task Ohne_Server_und_ohne_Anmeldung_keine_Anfrage()
    {
        using var none = Connection("");
        using var signedOut = Connection();
        await signedOut.LoadSignInAsync();
        var a = new ServerWatcher(none, _seen.Enqueue, Fast);
        var b = new ServerWatcher(signedOut, _seen.Enqueue, Fast);
        await Task.Delay(300);
        Assert.Empty(_server.Requests);
        Assert.Empty(_seen);
        a.Dispose();
        b.Dispose();
        await Task.WhenAll(a.Running, b.Running).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Beginnt_mit_der_Anmeldung_und_liefert_jede_Aenderung_einmal()
    {
        Change("alt");
        using var connection = Connection();
        using var watcher = new ServerWatcher(connection, _seen.Enqueue, Fast);
        await Task.Delay(100);
        Assert.Empty(_seen);

        _server.SignIn(_secrets);
        await connection.LoadSignInAsync();
        // Zuerst: Alles kann sich geändert haben
        await Until(() => _seen.Count == 1);
        Assert.Empty(_seen.First());

        Change("f1");
        Change("d1", "folder", "moved");
        await Until(() => _seen.Sum(c => c.Count) == 2);
        await Task.Delay(100);
        Assert.Equal(["f1", "d1"], _seen.SelectMany(c => c).Select(c => c.Id));

        await connection.SignOutAsync();
        await Task.Delay(100);
        int asked = Asked();
        await Task.Delay(200);
        Assert.Equal(asked, Asked());
    }

    [Fact]
    public async Task Nach_einem_Ausfall_geht_es_beim_gemerkten_Stand_weiter()
    {
        _server.SignIn(_secrets);
        using var connection = Connection();
        await connection.LoadSignInAsync();
        using var watcher = new ServerWatcher(connection, _seen.Enqueue, Fast);
        await Until(() => _seen.Count == 1);
        _server.Offline = true;
        await Until(() => connection.State == ServerState.Offline);
        Change("f1");
        _server.Offline = false;
        await Until(() => _seen.Count == 2);
        Assert.Equal("f1", Assert.Single(_seen.Last()).Id);
        Assert.Equal(ServerState.Connected, connection.State);
    }

    [Fact]
    public async Task Fragt_nach_Fehlern_immer_seltener()
    {
        _server.SignIn(_secrets);
        using var connection = Connection();
        await connection.LoadSignInAsync();
        _server.Fail = r => r.Path == "library/changes" ? FakeSetzerei.Error(HttpStatusCode.InternalServerError, "SET-1000") : null;
        using var watcher = new ServerWatcher(connection, _seen.Enqueue, Fast);
        await Task.Delay(1000);
        // 20, 40, 80, 160, 320, 640 ms: ohne Bremse wären es etwa 50
        Assert.InRange(Asked(), 2, 8);
        Assert.Empty(_seen);
    }

    [Fact]
    public async Task Ein_zu_alter_Stand_beginnt_von_vorn()
    {
        _server.SignIn(_secrets);
        using var connection = Connection();
        await connection.LoadSignInAsync();
        using var watcher = new ServerWatcher(connection, _seen.Enqueue, Fast);
        await Until(() => _seen.Count == 1);
        int refused = 0;
        _server.Fail = r => r.Path == "library/changes" && r.Value("since") is not null && Interlocked.Exchange(ref refused, 1) == 0 ? FakeSetzerei.Error(HttpStatusCode.Gone, SetzereiErrors.ChangesGone) : null;
        await Until(() => _seen.Count == 2);
        Assert.Empty(_seen.Last());
        Change("f1");
        await Until(() => _seen.Count == 3);
        Assert.Equal("f1", Assert.Single(_seen.Last()).Id);
    }

    [Fact]
    public async Task Ein_Server_ohne_Aenderungsliste_wird_nicht_danach_gefragt()
    {
        _server.Features = ["checkOut"];
        _server.SignIn(_secrets);
        using var connection = Connection();
        await connection.LoadSignInAsync();
        using var watcher = new ServerWatcher(connection, _seen.Enqueue, Fast);
        await Until(() => connection.State == ServerState.Connected);
        await Task.Delay(200);
        Assert.Equal(0, Asked());
        Assert.Empty(_seen);
    }

    [Fact]
    public async Task Beendete_Anmeldung_beendet_das_Fragen()
    {
        _server.SignIn(_secrets);
        using var connection = Connection();
        await connection.LoadSignInAsync();
        using var watcher = new ServerWatcher(connection, _seen.Enqueue, Fast);
        await Until(() => _seen.Count == 1);
        _server.EndSessions();
        await Until(() => connection.State == ServerState.SignedOut);
        await Task.Delay(100);
        int asked = _server.Requests.Count;
        await Task.Delay(300);
        Assert.Equal(asked, _server.Requests.Count);
    }
}
