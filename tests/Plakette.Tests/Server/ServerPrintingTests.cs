// SPDX-License-Identifier: MIT
using System.Net;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Extensibility;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Setzerei.Client;

namespace Plakette.Tests.Server;

/// <summary>
/// Drucken über die Setzerei druckt nie doppelt: Schlüssel auf der Platte vor dem Senden, Verbindungsabbruch vor und nach der
/// Annahme, Absturz, Neustart, zwei Fenster, andere Person, abgelaufene und unklare Aufträge. Gezählt wird, was der Server angenommen hat.
/// </summary>
public sealed class ServerPrintingTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly FakePrinting _prints;
    private readonly List<ServerConnection> _connections = [];
    private readonly TestTime _time = new();

    public ServerPrintingTests()
    {
        _prints = new FakePrinting(_server);
        _server.SignIn(_secrets);
    }

    public void Dispose()
    {
        foreach (var connection in _connections) connection.Dispose();
        _temp.Dispose();
    }

    private sealed class TestTime : TimeProvider
    {
        public TimeSpan Shift { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Shift;
    }

    /// <summary>Ein Fenster (Prozess) mit eigener Verbindung; <paramref name="folder"/> ist sein Datenordner.</summary>
    private async Task<ServerPrinting> WindowAsync(string? folder = null)
    {
        var connection = new ServerConnection(folder ?? _temp.Path, () => _secrets, _server.Handler);
        _connections.Add(connection);
        connection.Configure(new PlaketteSettings { ServerUrl = FakeSetzerei.Url });
        await connection.LoadSignInAsync();
        return new ServerPrinting(connection, folder ?? _temp.Path, _time);
    }

    private static PrintOrder Order(int quantity = 1, string value = "Müller") => new()
    {
        Template = "f1", Revision = "1.0", Printer = "p1", Quantity = quantity,
        Values = new Dictionary<string, string> { ["Kunde"] = value, ["Ort"] = "Baden" }, CounterStarts = new Dictionary<string, long> { ["Nr"] = 7 },
    };

    private static Task<ServerPrintResult> Print(ServerPrinting window, PrintOrder? order = null, CancellationToken ct = default) =>
        window.PrintAsync(order ?? Order(), "Versand/Paket.plakette", "Halle", ct);

    private string[] Remembered(string? folder = null)
    {
        var root = Path.Combine(folder ?? _temp.Path, ServerPrinting.FolderName);
        return Directory.Exists(root) ? Directory.GetFiles(root, "*.json", SearchOption.AllDirectories) : [];
    }

    private int Sends => _server.Requests.Count(r => r.StartsWith("POST print/jobs", StringComparison.Ordinal));

    /// <summary>Was ein Absturz in diesem Augenblick auf der Platte ließe.</summary>
    private string Snapshot(string name)
    {
        var copy = _temp.File(name);
        foreach (var file in Remembered())
        {
            var target = Path.Combine(copy, Path.GetRelativePath(_temp.Path, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return copy;
    }

    [Fact]
    public async Task Der_Schluessel_liegt_auf_der_Platte_bevor_der_Auftrag_den_Server_erreicht()
    {
        string? onDisk = null;
        _prints.Refuse = r =>
        {
            onDisk = File.ReadAllText(Assert.Single(Remembered()));
            Assert.Contains(Assert.Single(r.Headers.GetValues("Idempotency-Key")), onDisk);
            return null;
        };
        var result = await Print(await WindowAsync(), Order(3));
        Assert.Contains("\"quantity\": 3", onDisk);
        Assert.DoesNotContain("sza_", onDisk);
        Assert.Equal((ServerPrintOutcome.Accepted, PrintJobState.Sent, false, 3), (result.Outcome, result.Job.State, result.Repeated, result.Job.Labels));
        // Erledigt: nichts mehr gemerkt, auch keine Sperrdatei
        Assert.Empty(Directory.GetFiles(Path.Combine(_temp.Path, ServerPrinting.FolderName), "*.json*", SearchOption.AllDirectories));
        Assert.Equal(3, _prints.Printed);
    }

    [Fact]
    public async Task Antwort_verloren_nach_der_Annahme_druckt_auch_nach_dem_Nachfragen_nur_einmal()
    {
        var window = await WindowAsync();
        _server.LoseAnswers = "print/jobs";
        var result = await Print(window);
        Assert.Equal(ServerPrintOutcome.Open, result.Outcome);
        Assert.Equal(1, _prints.Printed);
        var open = Assert.Single(window.Jobs());
        Assert.True(open.IsOpen);

        _server.LoseAnswers = null;
        // Derselbe Auftrag bekommt keinen zweiten Schlüssel
        Assert.Equal(open.Key, (await Assert.ThrowsAsync<ServerPrintPendingException>(() => Print(window))).Job.Key);
        var asked = await window.AskAgainAsync(open);
        Assert.Equal((ServerPrintOutcome.Accepted, true, PrintJobState.Sent), (asked.Outcome, asked.Repeated, asked.Job.State));
        Assert.Equal(1, _prints.Printed);
        Assert.Empty(window.Jobs());
    }

    [Fact]
    public async Task Verbindung_weg_vor_der_Annahme_druckt_erst_beim_Nachfragen_und_nur_einmal()
    {
        var window = await WindowAsync();
        _server.Fail = r => r.Path == "print/jobs" ? throw new HttpRequestException("Kabel gezogen (Test).") : null;
        Assert.Equal(ServerPrintOutcome.Open, (await Print(window)).Outcome);
        Assert.Equal(0, _prints.Printed);
        _server.Fail = null;
        var asked = await window.AskAgainAsync(Assert.Single(window.Jobs()));
        Assert.Equal((ServerPrintOutcome.Accepted, false), (asked.Outcome, asked.Repeated));
        Assert.Equal(1, _prints.Printed);
    }

    [Fact]
    public async Task Ohne_Netz_vor_dem_ersten_Senden_ist_sicher_nichts_gedruckt()
    {
        var window = await WindowAsync();
        _server.Offline = true;
        Assert.Equal(ServerProblem.Offline, (await Assert.ThrowsAsync<ServerException>(() => Print(window))).Problem);
        Assert.Empty(window.Jobs());
        Assert.Equal(0, Sends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Absturz_nach_dem_Merken_und_Neustart_druckt_genau_einmal(bool arrived)
    {
        // Der Prozess stirbt, während die Anfrage unterwegs ist: vor bzw. nach der Annahme durch den Server
        string? crashed = null;
        _server.Fail = r =>
        {
            if (r.Path != "print/jobs") return null;
            crashed ??= Snapshot("absturz");
            return arrived ? null : throw new HttpRequestException("weg");
        };
        if (arrived) _server.LoseAnswers = "print/jobs";
        await Print(await WindowAsync());
        _server.Fail = null;
        _server.LoseAnswers = null;
        int before = _server.Requests.Count;

        var restarted = await WindowAsync(crashed!);
        var open = Assert.Single(restarted.Jobs());
        // Nach dem Neustart fragt oder sendet nichts von selbst
        Assert.Equal(before, _server.Requests.Count);
        var asked = await restarted.AskAgainAsync(open);
        Assert.Equal((ServerPrintOutcome.Accepted, arrived), (asked.Outcome, asked.Repeated));
        Assert.Equal(1, _prints.Printed);
        Assert.Single(_prints.Jobs.Select(j => j.Key).Distinct());
        Assert.Empty(restarted.Jobs());
    }

    [Fact]
    public async Task Zwei_Fenster_senden_denselben_Auftrag_nur_einmal()
    {
        var first = await WindowAsync();
        var second = await WindowAsync();
        var arrived = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        _server.Before = async r =>
        {
            if (r.Path != "print/jobs") return;
            arrived.TrySetResult();
            await go.Task;
        };
        var sending = Print(first);
        await arrived.Task;
        // Ginge ein zweiter Schlüssel hinaus, hinge er hier; das soll scheitern, nicht warten
        var pending = await Assert.ThrowsAsync<ServerPrintPendingException>(() => Print(second).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(ServerStrings.Server_Print_OtherWindow, (await Assert.ThrowsAsync<ServerException>(() => second.AskAgainAsync(pending.Job))).Message);
        Assert.Equal(ServerStrings.Server_Print_OtherWindow, Assert.Throws<ServerException>(() => second.Forget(pending.Job)).Message);
        go.SetResult();
        Assert.Equal(ServerPrintOutcome.Accepted, (await sending).Outcome);
        // Das zweite Fenster zeigt noch den alten Stand
        Assert.Equal(ServerStrings.Server_Print_Settled, (await Assert.ThrowsAsync<ServerException>(() => second.AskAgainAsync(pending.Job))).Message);
        Assert.Equal((1, 1), (_prints.Printed, Sends));
    }

    [Fact]
    public async Task Zwei_Fenster_im_selben_Augenblick_legen_nur_einen_Auftrag_an()
    {
        ServerPrinting[] windows = [await WindowAsync(), await WindowAsync(), await WindowAsync()];
        var go = new TaskCompletionSource();
        _server.Before = r => r.Path == "print/jobs" ? go.Task : Task.CompletedTask;
        var tasks = windows.Select(w => Print(w)).ToList();
        for (int i = 0; i < 500 && tasks.Count(t => t.IsCompleted) < 2; i++) await Task.Delay(10);
        go.SetResult();
        foreach (var task in tasks) await Task.WhenAny(task);
        Assert.Equal(2, tasks.Count(t => t.Exception?.InnerException is ServerPrintPendingException));
        Assert.Equal((1, 1), (_prints.Printed, Sends));
    }

    [Fact]
    public async Task Ein_anderer_Auftrag_geht_trotz_eines_offenen()
    {
        var window = await WindowAsync();
        _server.Fail = r => r.Path == "print/jobs" ? throw new HttpRequestException("weg") : null;
        await Print(window);
        _server.Fail = null;
        Assert.Equal(ServerPrintOutcome.Accepted, (await Print(window, Order(value: "Meier"))).Outcome);
        Assert.Equal("Müller", Assert.Single(window.Jobs()).Order!.Values!["Kunde"]);
        // Die Reihenfolge der Werte macht keinen anderen Auftrag daraus
        var turned = Order() with { Values = new Dictionary<string, string> { ["Ort"] = "Baden", ["Kunde"] = "Müller" } };
        Assert.NotNull(window.FindOpen(turned));
        await Assert.ThrowsAsync<ServerPrintPendingException>(() => Print(window, turned));
    }

    /// <summary>Dieselbe Nummer, eine andere Fassung: ein anderer Auftrag. Fehlt die Kennung auf einer Seite (älterer Server), ist es derselbe.</summary>
    [Theory]
    [InlineData("r2", "r3", false)]
    [InlineData("r2", "r2", true)]
    [InlineData(null, "r3", true)]
    [InlineData("r2", null, true)]
    public async Task Ein_offener_Auftrag_gilt_nur_fuer_seine_Fassung(string? open, string? now, bool same)
    {
        var window = await WindowAsync();
        _server.Fail = r => r.Path == "print/jobs" ? throw new HttpRequestException("weg") : null;
        await Print(window, Order() with { ExpectedRevisionId = open });
        Assert.Equal(same, window.FindOpen(Order() with { ExpectedRevisionId = now }) is not null);
        if (same) return;
        // Sind mehrere offen, zählt der mit genau dieser Fassung
        await Print(window, Order() with { ExpectedRevisionId = now });
        Assert.Equal(2, window.Jobs().Count);
        Assert.Equal(open, window.FindOpen(Order() with { ExpectedRevisionId = open })!.Order!.ExpectedRevisionId);
        Assert.Equal(now, window.FindOpen(Order() with { ExpectedRevisionId = now })!.Order!.ExpectedRevisionId);
    }

    [Fact]
    public async Task Abbrechen_waehrend_des_Sendens_laesst_den_Auftrag_offen()
    {
        var window = await WindowAsync();
        using var cancel = new CancellationTokenSource();
        _prints.Refuse = _ => { cancel.Cancel(); return null; };
        _server.LoseAnswers = "print/jobs";
        var result = await Print(window, ct: cancel.Token);
        Assert.Equal((ServerPrintOutcome.Open, 1), (result.Outcome, _prints.Printed));
        _server.LoseAnswers = null;
        _prints.Refuse = null;
        Assert.True((await window.AskAgainAsync(Assert.Single(window.Jobs()))).Repeated);
        Assert.Equal(1, _prints.Printed);
        // Vorher abgebrochen: nichts gemerkt, nichts gesendet
        int sends = Sends;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Print(window, ct: cancel.Token));
        Assert.Empty(window.Jobs());
        Assert.Equal(sends, Sends);
    }

    [Theory]
    [InlineData(21)]
    [InlineData(-2)]
    public async Task Nach_dem_Fenster_des_Servers_wird_nie_mehr_mit_dem_Schluessel_gesendet(int hours)
    {
        var window = await WindowAsync();
        _server.LoseAnswers = "print/jobs";
        await Print(window);
        _server.LoseAnswers = null;
        int sends = Sends;
        // Zu alt, oder die Uhr wurde zurückgestellt
        _time.Shift = TimeSpan.FromHours(hours);
        var open = Assert.Single(window.Jobs());
        Assert.False(window.MayAsk(open));
        await Assert.ThrowsAsync<ServerException>(() => window.AskAgainAsync(open));
        await Assert.ThrowsAsync<ServerPrintPendingException>(() => Print(window));
        Assert.Equal((sends, 1), (Sends, _prints.Printed));
        // Erst wenn die Person ihn vergisst, ist ein neuer Auftrag möglich
        window.Forget(open);
        Assert.Equal(ServerPrintOutcome.Accepted, (await Print(window)).Outcome);
        Assert.Equal(2, _prints.Printed);
    }

    [Fact]
    public async Task Unklar_wird_nie_wiederholt_und_bleibt_sichtbar()
    {
        _prints.NewState = "unclear";
        var window = await WindowAsync();
        Assert.Equal(PrintJobState.Unclear, (await Print(window)).Job.State);
        int requests = _server.Requests.Count;
        var job = Assert.Single((await WindowAsync()).Jobs());
        Assert.False(job.IsOpen || job.IsRunning);
        // Die Werte des Auftrags bleiben nach der Antwort nicht liegen
        Assert.Null(job.Order);
        Assert.DoesNotContain("Müller", File.ReadAllText(Assert.Single(Remembered())));
        Assert.Equal(ServerPrintOutcome.Accepted, (await window.AskAgainAsync(job)).Outcome);
        Assert.Equal(job, await window.FollowAsync(job, TimeSpan.Zero));
        Assert.DoesNotContain(_server.Requests.Skip(requests), r => r.Contains("print/", StringComparison.Ordinal));
        window.Forget(job);
        Assert.Empty(window.Jobs());
    }

    [Fact]
    public async Task Ein_wartender_Auftrag_laesst_sich_verfolgen_und_abbrechen()
    {
        _prints.NewState = "waiting";
        var window = await WindowAsync();
        var job = (await Print(window)).Job;
        Assert.True(Assert.Single(window.Jobs()).IsRunning);
        _prints.LaterState = "printed";
        Assert.Equal(PrintJobState.Printed, (await window.FollowAsync(job, TimeSpan.FromSeconds(1))).State);
        Assert.Empty(window.Jobs());

        job = (await Print(window)).Job;
        Assert.Equal(PrintJobState.Canceled, (await window.CancelAsync(job)).State);
        Assert.Empty(window.Jobs());

        // Auf dem Server aufgeräumt: nicht ewig nachfragen
        job = (await Print(window)).Job;
        _prints.Jobs.Clear();
        await Assert.ThrowsAsync<ServerException>(() => window.FollowAsync(job, TimeSpan.Zero));
        Assert.Empty(window.Jobs());
    }

    [Fact]
    public async Task Vom_Server_abgelehnt_ist_nichts_offen()
    {
        var window = await WindowAsync();
        _prints.Refuse = _ => FakeSetzerei.Error(HttpStatusCode.UnprocessableEntity, "SET-1003", "Kunde fehlt.");
        Assert.Equal("Kunde fehlt.", (await Assert.ThrowsAsync<ServerException>(() => Print(window))).Message);
        Assert.Empty(window.Jobs());
        Assert.Equal(1, Sends);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.UnprocessableEntity, false)]
    public async Task Beim_Nachfragen_erledigt_nur_ein_Nein_zum_Schluessel_den_Auftrag(HttpStatusCode status, bool open)
    {
        Assert.Equal(open, ServerPrinting.LeavesOpen(new SetzereiException(status, "SET-1", "x", "x"), first: false));
        Assert.True(ServerPrinting.LeavesOpen(new SetzereiException(status, "", "x", "x"), first: true));
        if (status != HttpStatusCode.Forbidden && status != HttpStatusCode.NotFound) return;

        // Einmal ganz: Der erste Versuch war angenommen, das Nachfragen scheitert, bevor der Server den Schlüssel ansieht
        var window = await WindowAsync();
        _server.LoseAnswers = "print/jobs";
        await Print(window);
        _server.LoseAnswers = null;
        _prints.Refuse = _ => FakeSetzerei.Error(status, "SET-1");
        var job = Assert.Single(window.Jobs());
        if (open) Assert.Equal(ServerPrintOutcome.Open, (await window.AskAgainAsync(job)).Outcome);
        else await Assert.ThrowsAsync<ServerException>(() => window.AskAgainAsync(job));
        Assert.Equal(open ? 1 : 0, window.Jobs().Count);
    }

    [Fact]
    public async Task Ein_schon_verbrauchter_Schluessel_heisst_angenommen_und_wird_nicht_neu_gesendet()
    {
        var window = await WindowAsync();
        _prints.Refuse = _ => FakeSetzerei.Error(HttpStatusCode.Conflict, "SET-3503");
        Assert.Equal(ServerPrintOutcome.KnownBefore, (await Print(window)).Outcome);
        Assert.Equal(1, Sends);
        Assert.Empty(window.Jobs());
    }

    [Fact]
    public async Task Unter_anderem_Namen_wird_nie_nachgefragt()
    {
        var window = await WindowAsync();
        _server.LoseAnswers = "print/jobs";
        await Print(window);
        _server.LoseAnswers = null;
        var open = Assert.Single(window.Jobs());
        int sends = Sends;

        // Ein zweites Fenster meldet jemand anderen an; dieses hier weiß es noch nicht, benutzt aber dieselbe Ablage
        _server.ExpireAccess();
        _server.SignIn(_secrets, "Otto");
        Assert.Equal(ServerProblem.SignInRequired, (await Assert.ThrowsAsync<ServerException>(() => window.AskAgainAsync(open))).Problem);
        Assert.Single(Remembered());
        var other = await WindowAsync();
        Assert.Empty(other.Jobs());
        Assert.Equal(ServerStrings.Server_Print_OtherUser, (await Assert.ThrowsAsync<ServerException>(() => other.AskAgainAsync(open))).Message);
        Assert.Equal((sends, 1), (Sends, _prints.Printed));

        _server.SignIn(_secrets);
        window = await WindowAsync();
        Assert.True((await window.AskAgainAsync(Assert.Single(window.Jobs()))).Repeated);
        Assert.Equal(1, _prints.Printed);
    }

    [Fact]
    public async Task Laesst_sich_der_Schluessel_nicht_merken_wird_nichts_gesendet()
    {
        File.WriteAllText(_temp.File(ServerPrinting.FolderName), "im Weg");
        var ex = await Assert.ThrowsAsync<ServerException>(async () => await Print(await WindowAsync()));
        Assert.Equal(ServerProblem.Local, ex.Problem);
        Assert.Equal(0, Sends);
    }

    [Fact]
    public async Task Eine_beschaedigte_Datei_stoert_die_anderen_nicht()
    {
        var window = await WindowAsync();
        _server.LoseAnswers = "print/jobs";
        await Print(window);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Remembered()[0])!, "kaputt.json"), "{");
        Assert.Single(window.Jobs());
    }

    [Fact]
    public async Task Ohne_Server_oder_Anmeldung_keine_Anfrage()
    {
        using var connection = new ServerConnection(_temp.Path, () => new MemorySecretStore(), _server.Handler);
        var printing = new ServerPrinting(connection, _temp.Path);
        Assert.Empty(printing.Jobs());
        Assert.Equal(ServerProblem.NotConfigured, (await Assert.ThrowsAsync<ServerException>(() => Print(printing))).Problem);
        connection.Configure(new PlaketteSettings { ServerUrl = FakeSetzerei.Url });
        await connection.LoadSignInAsync();
        Assert.Equal(ServerProblem.SignInRequired, (await Assert.ThrowsAsync<ServerException>(() => Print(printing))).Problem);
        Assert.Empty(_server.Requests);
        Assert.Empty(Remembered());
    }
}
