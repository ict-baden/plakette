// SPDX-License-Identifier: MIT
using System.Net;
using System.Text.Json.Nodes;
using Setzerei.Client;

namespace Plakette.Tests.TestSupport;

/// <summary>Ein Auftrag des nachgebauten Druckdienstes.</summary>
internal sealed class FakeJob
{
    public required string Id { get; init; }
    public required string Key { get; init; }
    public required string User { get; init; }
    public required JsonNode Order { get; init; }
    public required int Labels { get; init; }
    public string State { get; set; } = "sent";
    public object? Error { get; set; }
}

/// <summary>
/// Druckdienst der nachgebauten Setzerei: Drucker, Formular, Prüfung und Aufträge. Wie der echte erkennt er einen Schlüssel derselben
/// Person wieder und legt dann nichts Neues an; <see cref="Jobs"/> ist deshalb genau das, was gedruckt würde.
/// </summary>
internal sealed class FakePrinting
{
    public List<FakeJob> Jobs { get; } = [];
    public List<object> Printers { get; } =
    [
        new { id = "p1", name = "Halle", connection = "network", language = "zpl", dpi = 203, held = false, waiting = 0, fits = true },
        new { id = "p2", name = "Labor", connection = "network", language = "zpl", dpi = 300, held = true, waiting = 0, fits = false },
    ];
    /// <summary>Zustand neuer Aufträge.</summary>
    public string NewState { get; set; } = "sent";
    /// <summary>Zustand, den ein Auftrag bei der nächsten Frage hat; null = bleibt.</summary>
    public string? LaterState { get; set; }
    /// <summary>Datensätze je Etikett der Menge (Vorlagen mit Datenquelle bestimmen die Zahl auf dem Server).</summary>
    public int Records { get; set; } = 1;
    public bool Fits { get; set; } = true;
    public string[] Warnings { get; set; } = [];
    /// <summary>Statt zu drucken oder zu prüfen: eigene Antwort.</summary>
    public Func<FakeRequest, HttpResponseMessage?>? Refuse { get; set; }
    /// <summary>Zähler mit gemerktem Stand: Name → Nummer, mit der es weitergeht.</summary>
    public Dictionary<string, long> Next { get; } = [];
    /// <summary>Zähler, die über Text zählen: Name → gemerkter Stand (der Server gibt ihn nur weiter).</summary>
    public Dictionary<string, string> TextNext { get; } = [];
    /// <summary>Gedruckte Nummern dieser Zähler.</summary>
    public List<long> Numbers { get; } = [];
    /// <summary>Antwort auf das Formular statt „druckbar“.</summary>
    public Func<HttpResponseMessage>? FormRefused { get; set; }

    public FakePrinting(FakeSetzerei server)
    {
        server.Map("GET", "print/printers", r => Known(r) ?? FakeSetzerei.Ok(new { items = Printers }));
        server.Map("GET", "print/form", r => Known(r) ?? FormRefused?.Invoke() ?? FakeSetzerei.Ok(new { template = new { id = r.Value("template"), name = "x" }, path = "x", revision = r.Value("revision"), widthMm = 50, heightMm = 25, fields = Fields() }));
        server.Map("POST", "print/check", r => Known(r) ?? OtherRevision(server, r) ?? FakeSetzerei.Ok(new { quantity = Count(r, "quantity"), labels = Labels(r), values = new { }, warnings = Warnings, fits = Fits }));
        server.Map("POST", "print/jobs", r => Submit(server, r));
        server.Map("GET", "print/jobs/*", r => Known(r) ?? One(r, job => LaterState is { } state ? state : job.State, item: true));
        server.Map("POST", "print/jobs/*/control", r => Known(r) ?? One(r, _ => "canceled", item: false));
    }

    /// <summary>Etiketten, die gedruckt würden.</summary>
    public int Printed => Jobs.Sum(j => j.Labels);

    private object[] Fields() =>
    [
        .. Next.Select(n => new { name = n.Key, label = n.Key, type = "counter", @default = n.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
        .. TextNext.Select(n => new { name = n.Key, label = n.Key, type = "text", @default = n.Value }),
    ];

    private static HttpResponseMessage? Known(FakeRequest r) => r.User.Length == 0 ? FakeSetzerei.Error(HttpStatusCode.Unauthorized, "SET-1010") : null;

    private static int Count(FakeRequest r, string name) => r.Json[name]?.GetValue<int>() ?? 1;

    private int Labels(FakeRequest r) => Count(r, "quantity") * Count(r, "copies") * Records;

    /// <summary>Wie der echte: Ist eine Fassung verlangt, wird keine andere geprüft oder gedruckt; ein älterer Server kennt die Angabe nicht.</summary>
    private static HttpResponseMessage? OtherRevision(FakeSetzerei server, FakeRequest r)
    {
        if (r.Json["expectedRevisionId"]?.GetValue<string>() is not { } expected) return null;
        if (!server.Features.Contains("expectedRevision")) return FakeSetzerei.Error(HttpStatusCode.BadRequest, "SET-1001");
        return server.Files.Single(f => f.Id == r.Json["template"]!.GetValue<string>()).Latest.Id == expected ? null : FakeSetzerei.Error(HttpStatusCode.Conflict, SetzereiErrors.RevisionChanged);
    }

    private HttpResponseMessage Submit(FakeSetzerei server, FakeRequest r)
    {
        if (Known(r) is { } unknown) return unknown;
        if (Refuse?.Invoke(r) is { } refused) return refused;
        string key = Assert.Single(r.Headers.GetValues("Idempotency-Key"));
        if (Jobs.FirstOrDefault(j => j.Key == key && j.User == r.User) is { } known)
            return JsonNode.DeepEquals(known.Order, r.Json) ? FakeSetzerei.Ok(View(known, repeated: true)) : FakeSetzerei.Error(HttpStatusCode.Conflict, "SET-3503");
        if (OtherRevision(server, r) is { } other) return other;
        var job = new FakeJob { Id = "j" + (Jobs.Count + 1), Key = key, User = r.User, Order = r.Json, Labels = Labels(r), State = NewState };
        Jobs.Add(job);
        foreach (var name in Next.Keys.ToList())
        {
            // Ein mitgeschickter Startwert geht vor dem gemerkten Stand
            long start = r.Json["counterStarts"]?[name]?.GetValue<long>() ?? Next[name];
            for (int i = 0; i < job.Labels; i++) Numbers.Add(start + i);
            Next[name] = start + job.Labels;
        }
        return FakeSetzerei.Ok(View(job));
    }

    private HttpResponseMessage One(FakeRequest r, Func<FakeJob, string> state, bool item)
    {
        if (Jobs.FirstOrDefault(j => j.Id == r.Parts[0]) is not { } job) return FakeSetzerei.Error(HttpStatusCode.NotFound, SetzereiErrors.NotFound);
        job.State = state(job);
        return FakeSetzerei.Ok(item ? new { item = new { job = View(job) } } : View(job));
    }

    private static object View(FakeJob job, bool repeated = false) => new
    {
        id = job.Id, state = job.State, name = "Auftrag", printer = new { id = "p1", name = "Halle" }, labels = job.Labels,
        createdAt = DateTimeOffset.UtcNow, changedAt = DateTimeOffset.UtcNow, error = job.Error, repeated,
    };
}
