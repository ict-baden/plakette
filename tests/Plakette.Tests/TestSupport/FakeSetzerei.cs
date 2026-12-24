// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Services.Server;
using Setzerei.Client;

namespace Plakette.Tests.TestSupport;

/// <summary>Eine Fassung einer Datei auf dem nachgebauten Server.</summary>
internal sealed record FakeRevision(string Id, string Number, byte[] Content, string? Comment, string By, DateTimeOffset At)
{
    public string Sha256 { get; } = Convert.ToHexStringLower(SHA256.HashData(Content));
    public string Origin { get; init; } = "checkedIn";
}

/// <summary>Eine Datei auf dem nachgebauten Server; Tests dürfen alles daran ändern.</summary>
internal sealed class FakeFile
{
    public required string Id { get; init; }
    public required string Path { get; set; }
    public List<FakeRevision> Revisions { get; } = [];
    public string? LockedBy { get; set; }
    public DateTimeOffset LockedSince { get; set; }
    public byte[]? Working { get; set; }
    public DateTimeOffset? SavedAt { get; set; }
    public int Version { get; set; } = 1;
    /// <summary>Verweise der Vorlage: Name in der Vorlage und Kennung der Datei (null = fehlt auf dem Server).</summary>
    public List<(string Name, string? TargetId)> References { get; } = [];
    /// <summary>Warum Auschecken nicht geht (Schlüssel des Grundes); null = geht.</summary>
    public string? CheckOutDenied { get; set; }
    public string? PublishedRevision { get; set; }
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public FakeRevision Latest => Revisions[^1];
}

/// <summary>
/// Nachgebaute Setzerei für Tests ohne Netz: Anmeldung mit Code, Schlüssel (jeder zum Erneuern gilt genau einmal), Dateien mit
/// Fassungen, Auschecken, Zwischenstand und Einchecken, Änderungen, dazu Störungen (<see cref="Offline"/>,
/// <see cref="LoseAnswers"/>, <see cref="Fail"/>). Weitere Endpunkte hängen Tests mit <see cref="Map"/> ein.
/// Verwendung: <c>state.UseServer(() => secrets, server.Handler)</c> bzw. <c>new ServerConnection(ordner, () => secrets, server.Handler)</c>.
/// </summary>
internal sealed class FakeSetzerei
{
    /// <summary>Adresse, unter der der nachgebaute Server antwortet.</summary>
    public const string Url = "https://etiketten.example/";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (string User, DateTimeOffset Expires, int Family)> _access = [];
    private readonly Dictionary<string, (string User, int Family, bool Used)> _refresh = [];
    private readonly HashSet<int> _ended = [];
    private readonly List<(string Method, string Pattern, Func<FakeRequest, HttpResponseMessage> Answer)> _routes = [];
    private int _next = 1;
    private int _families;

    public List<FakeFile> Files { get; } = [];
    private readonly List<string> _requests = [];

    /// <summary>
    /// Alle Anfragen bis jetzt als „METHODE pfad?abfrage“ (ohne <c>/api/v1/</c>). Eine Abschrift: Das Nachsehen im Hintergrund fragt weiter,
    /// während ein Test sie durchgeht.
    /// </summary>
    public IReadOnlyList<string> Requests { get { lock (_lock) return [.. _requests]; } }

    /// <summary>Vergisst die bisherigen Anfragen.</summary>
    public void ForgetRequests() { lock (_lock) _requests.Clear(); }
    /// <summary>Änderungen für <c>library/changes</c>, älteste zuerst.</summary>
    public List<JsonObject> Changes { get; } = [];
    /// <summary>Der Server ist nicht zu erreichen.</summary>
    public bool Offline { get; set; }
    /// <summary>Anfragen, deren Pfad das enthält, werden ausgeführt, aber die Antwort geht verloren.</summary>
    public string? LoseAnswers { get; set; }
    /// <summary>Statt zu antworten: eigene Antwort (null = wie sonst).</summary>
    public Func<FakeRequest, HttpResponseMessage?>? Fail { get; set; }
    /// <summary>Wartet vor jeder Antwort (z. B. um eine laufende Übertragung zu zeigen).</summary>
    public Func<FakeRequest, Task>? Before { get; set; }
    public string[] Features { get; set; } = ["changes", "checkOut", "conditions", "deviceSignIn", "expectedRevision", "print", "preview", "reports", "revisions", "watch"];
    public string Product { get; set; } = "Setzerei";
    public string Fit { get; set; } = "ok";
    public string? MinimumVersion { get; set; }
    public bool CommentRequired { get; set; }
    /// <summary>Aus: Jedes Speichern ersetzt die neueste Fassung unter ihrer Nummer.</summary>
    public bool Versioning { get; set; } = true;
    public string[] Permissions { get; set; } = ["library.view", "print"];
    public TimeSpan AccessLifetime { get; set; } = TimeSpan.FromHours(1);
    /// <summary>Wer den Code im Browser bestätigt; null = noch niemand, "" = abgelehnt.</summary>
    public string? Approves { get; set; } = "Greta";
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Verbindung für <see cref="ServerConnection"/> und <c>AppState.UseServer</c>.</summary>
    public HttpMessageHandler Handler(Uri address) => new Transport(this);

    /// <summary>Hängt einen weiteren Endpunkt ein; <c>*</c> im Muster steht für einen Teil des Pfads (<see cref="FakeRequest.Parts"/>).</summary>
    public void Map(string method, string pattern, Func<FakeRequest, HttpResponseMessage> answer) => _routes.Insert(0, (method, pattern, answer));

    // ----- Vorbereiten -----

    /// <summary>Legt eine Datei mit einer Fassung an.</summary>
    public FakeFile Add(string path, byte[] content, string by = "Greta")
    {
        var file = new FakeFile { Id = "f" + _next++, Path = path };
        AddRevision(file, content, by);
        lock (_lock) Files.Add(file);
        return file;
    }

    /// <summary>Legt eine Vorlage mit einem Text an.</summary>
    public FakeFile AddLabel(string path, string text = "Hallo") => Add(path, Label(text));

    /// <summary>Eine neue Fassung, wie wenn jemand anderes eincheckt.</summary>
    public FakeRevision AddRevision(FakeFile file, byte[] content, string by = "Otto", string? comment = null)
    {
        var revision = new FakeRevision("r" + _next++, "1." + file.Revisions.Count, content, comment, by, Tick());
        file.Revisions.Add(revision);
        file.Version++;
        return revision;
    }

    /// <summary>Ersetzt die neueste Fassung unter ihrer Nummer: ohne Versionierung oder beim schnellen Speichern über das Netzlaufwerk (<c>saved</c>).</summary>
    public void ReplaceRevision(FakeFile file, byte[] content, string origin = "checkedIn")
    {
        var old = file.Latest;
        file.Revisions[^1] = new FakeRevision("r" + _next++, old.Number, content, null, "Otto", Tick()) { Origin = origin };
        file.Version++;
    }

    /// <summary>Inhalt einer Vorlage mit einem Text (Name „Titel“).</summary>
    public static byte[] Label(string text)
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Items.Add(new TextItem { Id = "titel001", Name = "Titel", Content = text, X = 2, Y = 2 });
        return LabelFile.SerializeToUtf8(document);
    }

    /// <summary>Meldet <paramref name="user"/> an, ohne den Umweg über den Code: legt gültige Schlüssel in <paramref name="secrets"/> ab.</summary>
    public void SignIn(IModuleSecretStore secrets, string user = "Greta", string url = Url)
    {
        var (access, refresh) = Issue(user, ++_families);
        new ServerTokenStore(() => secrets, new Uri(url)).Write(new SetzereiTokens(access, DateTimeOffset.UtcNow + AccessLifetime, refresh, new PrincipalRef(IdOf(user), user, ActorKind.User)));
    }

    /// <summary>Seite für die Anmeldung im Browser.</summary>
    public string SignInPage { get; set; } = Url + "geraet";

    /// <summary>Beendet alle Anmeldungen (wie „Zugang entziehen“ auf dem Server).</summary>
    public void EndSessions()
    {
        lock (_lock) for (int i = 1; i <= _families; i++) _ended.Add(i);
    }

    /// <summary>Alle Zugangsschlüssel sind abgelaufen; erneuern geht noch.</summary>
    public void ExpireAccess()
    {
        lock (_lock) _access.Clear();
    }

    public static string IdOf(string user) => "u-" + user.ToLowerInvariant();

    private (string Access, string Refresh) Issue(string user, int family)
    {
        lock (_lock)
        {
            string access = "sza_" + Guid.NewGuid().ToString("N"), refresh = "szr_" + Guid.NewGuid().ToString("N");
            _access[access] = (user, DateTimeOffset.UtcNow + AccessLifetime, family);
            _refresh[refresh] = (user, family, false);
            return (access, refresh);
        }
    }

    private DateTimeOffset Tick() => Now += TimeSpan.FromMilliseconds(17);

    // ----- Antworten -----

    private sealed class Transport(FakeSetzerei server) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            Assert.StartsWith("/api/v1/", path, StringComparison.Ordinal);
            var fake = new FakeRequest(request.Method.Method, path["/api/v1/".Length..], request.RequestUri.Query, body, request.Headers);
            lock (server._lock) server._requests.Add(fake.Method + " " + fake.Path + fake.Query);
            if (server.Before is { } before) await before(fake).WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (server.Offline) throw new HttpRequestException("Kein Netz (Test).");
            if (server.Fail?.Invoke(fake) is { } failure) return failure;
            HttpResponseMessage answer;
            lock (server._lock) answer = server.Answer(fake);
            answer.RequestMessage = request;
            if (server.LoseAnswers is { } lost && fake.Path.Contains(lost, StringComparison.Ordinal)) throw new HttpRequestException("Antwort verloren (Test).");
            return answer;
        }
    }

    private HttpResponseMessage Answer(FakeRequest r)
    {
        foreach (var (method, pattern, answer) in _routes)
            if (method == r.Method && r.Matches(pattern))
            {
                r.User = UserOf(r) ?? "";
                return answer(r);
            }
        switch (r.Method + " " + r.Path)
        {
            case "GET client/compatibility":
                return Ok(new { product = Product, apiVersion = 1, minimumApiVersion = 1, features = Features, fit = Fit, minimumVersion = MinimumVersion });
            case "POST client/sign-in":
                return Ok(new { deviceCode = "geraet", userCode = "WXYZ-1234", verificationUrl = SignInPage, verificationUrlComplete = SignInPage + "?code=WXYZ-1234", expiresIn = 600, interval = 1 });
            case "POST client/token":
                if (Approves is null) return Ok(new { status = "pending" });
                if (Approves.Length == 0) return Error(HttpStatusCode.Forbidden, SetzereiErrors.ProgramDenied);
                return Token(Approves, ++_families);
            case "POST client/refresh":
                var used = r.Json["refreshToken"]!.GetValue<string>();
                if (!_refresh.TryGetValue(used, out var entry) || _ended.Contains(entry.Family)) return Error(HttpStatusCode.Unauthorized, SetzereiErrors.ProgramSignInRequired);
                if (entry.Used)
                {
                    // Ein verbrauchter Schlüssel taucht noch einmal auf: Der Zugang gilt als gestohlen
                    _ended.Add(entry.Family);
                    return Error(HttpStatusCode.Unauthorized, SetzereiErrors.ProgramSignInRequired);
                }
                _refresh[used] = entry with { Used = true };
                return Token(entry.User, entry.Family);
        }
        if (UserOf(r) is not { } user) return Error(HttpStatusCode.Unauthorized, "SET-1010");
        r.User = user;
        if (r.Is("GET", "client/session"))
            return Ok(new
            {
                user = Person(user), permissions = Permissions, serverVersion = "9.9.0", plaketteVersion = "9.9.0", serverName = "Teststand", environment = new { kind = "test" },
                library = new { versioning = Versioning, commentRequired = CommentRequired, maxFileBytes = 50_000_000, extensions = new[] { ".plakette" } },
            });
        if (r.Is("DELETE", "client/session"))
        {
            _ended.Add(_access[r.Token!].Family);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (r.Is("POST", "client/texts"))
            return Ok(new { items = r.Json.AsObject().First(p => p.Value is JsonArray).Value!.AsArray().Select(i => "Text zu " + i!["key"]).ToArray() });
        if (r.Is("GET", "library/folders"))
        {
            var folders = Files.Select(f => FolderOf(f.Path)).SelectMany(Parents).Distinct().Order(StringComparer.Ordinal).ToList();
            return Ok(new
            {
                rootRights = new[] { "see", "read", "write" }, rootFileCount = Files.Count(f => FolderOf(f.Path).Length == 0),
                items = folders.Select(f => new { id = "d-" + f, parentId = FolderOf(f) is { Length: > 0 } p ? "d-" + p : null, name = f[(f.LastIndexOf('/') + 1)..], path = f, rights = new[] { "see", "read", "write", "print" }, passage = false, fileCount = Files.Count(x => FolderOf(x.Path) == f), version = 1 }).ToArray(),
            });
        }
        if (r.Is("GET", "library/files"))
        {
            string folder = r.Value("folder") ?? "", q = r.Value("q") ?? "";
            var items = Files.Where(f => folder.Length == 0 || folder == "root" && (FolderOf(f.Path).Length == 0 || r.Value("deep") == "true")
                    || "d-" + FolderOf(f.Path) == folder || r.Value("deep") == "true" && ("d-" + f.Path).StartsWith(folder + "/", StringComparison.Ordinal))
                .Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
            int skip = int.TryParse(r.Value("cursor"), out var at) ? at : 0, limit = int.TryParse(r.Value("limit"), out var l) ? l : 100;
            return Ok(new { items = items.Skip(skip).Take(limit).Select(f => Detail(f, user)).ToArray(), total = items.Count, next = skip + limit < items.Count ? (skip + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null });
        }
        if (r.Is("GET", "library/files/find")) return Files.FirstOrDefault(f => f.Path == r.Value("path")) is { } found ? Ok(Detail(found, user)) : Error(HttpStatusCode.NotFound, SetzereiErrors.NotFound);
        if (r.Is("GET", "library/changes"))
        {
            int since = int.TryParse(r.Value("since"), out var from) ? from : Changes.Count;
            return Ok(new { items = Changes.Skip(since).ToArray(), next = Changes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), more = false });
        }
        if (r.Is("POST", "library/files"))
        {
            var path = (r.Value("folder") is { } d && d.StartsWith("d-", StringComparison.Ordinal) ? d[2..] + "/" : "") + r.Value("name");
            if (Files.FirstOrDefault(f => f.Path == path) is { } there)
            {
                if (r.Value("conflict") is null or "error") return Error(HttpStatusCode.Conflict, SetzereiErrors.NameTaken);
                AddRevision(there, r.Body, user, r.Value("comment"));
                return Saved("revised", there, user);
            }
            return Saved("created", Add(path, r.Body, user), user);
        }
        if (!r.Matches("library/files/*") && !r.Matches("library/files/*/*")) return Error(HttpStatusCode.NotFound, "SET-1004");
        if (Files.FirstOrDefault(f => f.Id == r.Parts[0]) is not { } file) return Error(HttpStatusCode.NotFound, SetzereiErrors.NotFound);
        return FileAnswer(r, file, user, r.Parts.Count > 1 ? r.Parts[1] : "");
    }

    private HttpResponseMessage FileAnswer(FakeRequest r, FakeFile file, string user, string action)
    {
        bool mine = file.LockedBy == user;
        HttpResponseMessage Locked() => Error(HttpStatusCode.Conflict, file.LockedBy is null ? SetzereiErrors.NotCheckedOut : SetzereiErrors.CheckedOut,
            file.LockedBy is null ? "Die Datei ist nicht ausgecheckt." : "Ausgecheckt von " + file.LockedBy + ".");
        switch (r.Method + " " + action)
        {
            case "GET ":
                return Ok(Detail(file, user));
            case "GET revisions":
                return Ok(new
                {
                    items = Enumerable.Reverse(file.Revisions).Select(v => new
                    {
                        id = v.Id, number = v.Number, latest = v == file.Latest, published = v.Number == file.PublishedRevision, size = v.Content.Length, contentSha256 = v.Sha256, comment = v.Comment,
                        origin = v.Origin, createdAt = v.At, createdBy = Person(v.By),
                    }).ToArray(),
                });
            case "GET template":
                return Ok(new { labels = Array.Empty<object>(), dependencies = file.References.Select(d => new { kind = "file", name = d.Name, targetId = d.TargetId }).ToArray() });
            case "GET content":
                byte[] content;
                string number = file.Latest.Number;
                if (r.Value("revision") == "working")
                {
                    if (!mine || file.Working is null) return Error(HttpStatusCode.NotFound, "SET-2005");
                    content = file.Working;
                }
                else
                {
                    var revision = r.Value("revision") is { } wanted ? file.Revisions.FirstOrDefault(v => v.Number == wanted) : file.Latest;
                    if (revision is null) return Error(HttpStatusCode.NotFound, "SET-2005");
                    (content, number) = (revision.Content, revision.Number);
                }
                var tag = "\"" + Convert.ToHexStringLower(SHA256.HashData(content)) + "\"";
                if (r.Headers.IfNoneMatch.Any(t => t.Tag == tag)) return new HttpResponseMessage(HttpStatusCode.NotModified);
                var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
                answer.Headers.ETag = new EntityTagHeaderValue(tag);
                answer.Headers.Add("X-Setzerei-Revision", number);
                return answer;
            case "POST checkout":
                if (file.CheckOutDenied is { } denied) return Error(HttpStatusCode.Forbidden, SetzereiErrors.Forbidden, "Text zu " + denied);
                if (file.LockedBy is not null && !mine) return Locked();
                if (!mine)
                {
                    (file.LockedBy, file.LockedSince, file.Working, file.SavedAt) = (user, Tick(), null, null);
                    file.Version++;
                }
                return Ok(Detail(file, user));
            case "PUT working-copy":
                if (!mine) return Locked();
                (file.Working, file.SavedAt) = (r.Body, Tick());
                file.Version++;
                return Ok(Detail(file, user));
            case "POST checkin":
                if (!mine) return Locked();
                if (CommentRequired && string.IsNullOrWhiteSpace(r.Value("comment"))) return Error(HttpStatusCode.BadRequest, SetzereiErrors.Invalid, "Ein Kommentar fehlt.");
                var bytes = r.Body.Length > 0 ? r.Body : file.Working ?? file.Latest.Content;
                bool changed = !bytes.AsSpan().SequenceEqual(file.Latest.Content);
                if (changed) AddRevision(file, bytes, user, r.Value("comment"));
                Release(file);
                return Saved(changed ? "revised" : "unchanged", file, user);
            case "POST discard":
                if (!mine) return Locked();
                Release(file);
                return Ok(Detail(file, user));
            case "PUT content":
                if (r.Headers.IfMatch.FirstOrDefault()?.Tag != "\"" + file.Version + "\"") return Error(HttpStatusCode.PreconditionFailed, SetzereiErrors.VersionConflict);
                AddRevision(file, r.Body, user, r.Value("comment"));
                return Saved("revised", file, user);
        }
        return Error(HttpStatusCode.NotFound, "SET-1004");
    }

    /// <summary>Löst die Sperre und verwirft den Zwischenstand (auch wie „Sperre lösen“ der Verwaltung).</summary>
    public static void Release(FakeFile file)
    {
        (file.LockedBy, file.Working, file.SavedAt) = (null, null, null);
        file.Version++;
    }

    private HttpResponseMessage Token(string user, int family)
    {
        var (access, refresh) = Issue(user, family);
        return Ok(new { status = "approved", accessToken = access, expiresIn = (int)AccessLifetime.TotalSeconds, refreshToken = refresh, user = Person(user) });
    }

    private string? UserOf(FakeRequest r) =>
        r.Token is { } token && _access.TryGetValue(token, out var entry) && entry.Expires > DateTimeOffset.UtcNow && !_ended.Contains(entry.Family) ? entry.User : null;

    private static object Person(string name) => new { id = IdOf(name), name, kind = "user" };

    private static HttpResponseMessage Saved(string result, FakeFile file, string user) => Ok(new { result, file = Detail(file, user) });

    /// <summary>Die Datei, wie der Server sie dieser Person beschreibt.</summary>
    public static object Detail(FakeFile file, string user)
    {
        object? Problem(string key) => new { code = SetzereiErrors.Forbidden, key };
        var checkOut = file.CheckOutDenied is { } denied ? Problem(denied) : file.LockedBy is null || file.LockedBy == user ? null : Problem("library.checkedOutBy");
        return new
        {
            id = file.Id, folderId = FolderOf(file.Path) is { Length: > 0 } f ? "d-" + f : null, name = file.Name, path = file.Path,
            kind = file.Name.EndsWith(".plakette", StringComparison.Ordinal) ? "template" : file.Name.EndsWith(".csv", StringComparison.Ordinal) ? "data" : "image",
            tags = Array.Empty<string>(), revisionId = file.Latest.Id, revision = file.Latest.Number, publishedRevision = file.PublishedRevision, size = file.Latest.Content.Length, contentSha256 = file.Latest.Sha256,
            checkedOut = file.LockedBy is { } by ? new { by = Person(by), since = file.LockedSince, mine = by == user, savedAt = file.SavedAt } : null,
            updatedAt = file.Latest.At, updatedBy = Person(file.Latest.By), version = file.Version, revisionCount = file.Revisions.Count, rights = new[] { "see", "read", "write", "print" },
            actions = new Dictionary<string, object?> { ["checkOut"] = checkOut, ["checkIn"] = file.LockedBy == user ? null : Problem("library.notCheckedOut") },
        };
    }

    private static string FolderOf(string path) => path.LastIndexOf('/') is > 0 and var at ? path[..at] : "";

    private static IEnumerable<string> Parents(string folder)
    {
        for (; folder.Length > 0; folder = FolderOf(folder)) yield return folder;
    }

    /// <summary>Antwort 200 mit <paramref name="body"/> als JSON (camelCase).</summary>
    public static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK)
    {
        // Gründe in „actions“ dürfen null sein, das heißt „geht“
        Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"),
    };

    /// <summary>Fehler, wie ihn die Setzerei meldet.</summary>
    public static HttpResponseMessage Error(HttpStatusCode status, string code, string message = "Fehler vom Server.") => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { error = new { code, key = "test." + code, message, requestId = "q1" } }, Json), Encoding.UTF8, "application/json"),
    };
}

/// <summary>Eine Anfrage an den nachgebauten Server.</summary>
internal sealed class FakeRequest(string method, string path, string query, byte[] body, HttpRequestHeaders headers)
{
    public string Method { get; } = method;
    /// <summary>Pfad hinter <c>/api/v1/</c>.</summary>
    public string Path { get; } = path;
    public string Query { get; } = query;
    public byte[] Body { get; } = body;
    public HttpRequestHeaders Headers { get; } = headers;
    /// <summary>Teile des Pfads an den Stellen <c>*</c> des Musters.</summary>
    public IReadOnlyList<string> Parts { get; private set; } = [];
    /// <summary>Angemeldete Person; "" ohne Anmeldung.</summary>
    public string User { get; set; } = "";
    public string? Token => Headers.Authorization?.Parameter;
    public JsonNode Json => JsonNode.Parse(Body)!;

    public string? Value(string name) => Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Where(p => p[0] == name).Select(p => Uri.UnescapeDataString(p[1])).FirstOrDefault();

    public bool Is(string method, string path) => Method == method && Path == path;

    public bool Matches(string pattern)
    {
        string[] wanted = pattern.Split('/'), given = Path.Split('/');
        if (wanted.Length != given.Length || wanted.Zip(given).Any(p => p.First != "*" && p.First != p.Second)) return false;
        Parts = [.. wanted.Zip(given).Where(p => p.First == "*").Select(p => Uri.UnescapeDataString(p.Second))];
        return true;
    }
}
