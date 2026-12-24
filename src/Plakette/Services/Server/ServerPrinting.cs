// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Setzerei.Client;
using FileLock = Plakette.Core.Settings.FileLock;

namespace Plakette.Services.Server;

/// <summary>
/// Ein Druckauftrag an die Setzerei, wie er auf diesem Computer gemerkt ist. Solange <see cref="JobId"/> fehlt, ist offen, ob der
/// Server ihn angenommen hat; dann darf nur mit demselben <see cref="Key"/> und demselben <see cref="Order"/> nachgefragt werden.
/// </summary>
internal sealed record ServerPrintJob
{
    /// <summary>Schlüssel des Auftrags; der Server druckt denselben Schlüssel einer Person 24 Stunden lang nur einmal.</summary>
    public required string Key { get; init; }

    /// <summary>Adresse des Servers.</summary>
    public required string Server { get; init; }

    /// <summary>Kennung der Person, der der Schlüssel gehört.</summary>
    public required string UserId { get; init; }

    /// <summary>Pfad der Vorlage auf dem Server, zur Anzeige.</summary>
    public required string Template { get; init; }

    /// <summary>Name des Druckers, zur Anzeige.</summary>
    public required string Printer { get; init; }

    /// <summary>Zahl der Etiketten; vom Server, sobald er geantwortet hat.</summary>
    public int Labels { get; init; }

    /// <summary>Wann der Auftrag gemerkt wurde (vor dem Senden).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Der unveränderte Auftrag, solange er offen ist; danach stehen seine Werte nicht mehr auf diesem Computer.</summary>
    public PrintOrder? Order { get; init; }

    /// <summary>Kennung auf dem Server; null = keine Antwort bekommen.</summary>
    public string? JobId { get; init; }

    /// <summary>Letzter bekannter Zustand.</summary>
    public PrintJobState State { get; init; }

    /// <summary>Warum er wartet, scheiterte oder unklar ist, als Satz.</summary>
    public string? Error { get; init; }

    /// <summary>Offen, ob der Server den Auftrag angenommen hat.</summary>
    [JsonIgnore]
    public bool IsOpen => JobId is null;

    /// <summary>Angenommen, aber noch ohne Ergebnis.</summary>
    [JsonIgnore]
    public bool IsRunning => JobId is not null && !IsFinished;

    /// <summary>Es kommt nichts mehr.</summary>
    [JsonIgnore]
    public bool IsFinished => State is PrintJobState.Sent or PrintJobState.Printed or PrintJobState.Unclear or PrintJobState.Failed or PrintJobState.Canceled;
}

/// <summary>Was beim Senden herauskam.</summary>
internal enum ServerPrintOutcome
{
    /// <summary>Der Server hat den Auftrag; <see cref="ServerPrintJob.State"/> sagt, wie weit er ist.</summary>
    Accepted,

    /// <summary>Keine brauchbare Antwort: Offen, ob der Server ihn hat.</summary>
    Open,

    /// <summary>Der Server kennt den Schlüssel, nennt aber den Auftrag nicht. Er hatte ihn also schon angenommen.</summary>
    KnownBefore,
}

/// <summary>Ergebnis eines Sendens oder Nachfragens.</summary>
/// <param name="Outcome">Was herauskam.</param>
/// <param name="Job">Stand des Auftrags.</param>
/// <param name="Repeated">Der Server hatte ihn schon und hat nichts Neues angelegt.</param>
/// <param name="Problem">Bei <see cref="ServerPrintOutcome.Open"/>: was der Antwort im Weg stand.</param>
internal sealed record ServerPrintResult(ServerPrintOutcome Outcome, ServerPrintJob Job, bool Repeated = false, string? Problem = null);

/// <summary>Derselbe Auftrag ist noch offen; ein neuer Schlüssel könnte ihn doppelt drucken. Erst nachfragen (<see cref="ServerPrinting.AskAgainAsync"/>).</summary>
internal sealed class ServerPrintPendingException(ServerPrintJob job) : Exception("Derselbe Druckauftrag ist noch offen.")
{
    /// <summary>Der offene Auftrag.</summary>
    public ServerPrintJob Job { get; } = job;
}

/// <summary>
/// Drucken über die Setzerei, ohne je doppelt zu drucken: Jeder Auftrag bekommt einen eigenen Schlüssel und liegt damit auf der
/// Platte, bevor er zum Server geht. Bleibt die Antwort aus (Netz, Absturz, Abbruch), fragt nur noch derselbe Schlüssel nach –
/// auf Wunsch der Person, nie von selbst und nur, solange der Server ihn sicher noch kennt (<see cref="AskWindow"/>).
/// Mehrere Fenster teilen sich die gemerkten Aufträge; je Auftrag sendet immer nur eines.
/// </summary>
internal sealed class ServerPrinting(ServerConnection connection, string dataFolder, TimeProvider? time = null)
{
    /// <summary>Ordner der gemerkten Aufträge im Datenordner.</summary>
    public const string FolderName = "server-print";

    /// <summary>
    /// So lange nach dem Merken wird mit dem Schlüssel nachgefragt. Der Server vergisst ihn nach 24 Stunden und druckte ihn dann
    /// neu; der Abstand fängt ungenaue Uhren und lange Anfragen ab.
    /// </summary>
    public static readonly TimeSpan AskWindow = TimeSpan.FromHours(20);

    /// <summary>So lange bleiben angenommene Aufträge ohne Ergebnis in der Liste.</summary>
    private static readonly TimeSpan KeepRunning = TimeSpan.FromDays(30);

    /// <summary>Fehler des Servers: Der Schlüssel gehört schon zu einem Auftrag mit anderem Inhalt.</summary>
    private const string KeyReused = "SET-3503";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() }, WriteIndented = true,
    };

    private readonly string _root = Path.Combine(Path.GetFullPath(dataFolder), FolderName);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Die gemerkten Aufträge haben sich geändert (aus einem beliebigen Thread).</summary>
    public event Action? Changed;

    // ================= Fragen =================

    /// <summary>Drucker, auf denen die angemeldete Person drucken darf; mit Angabe, ob das Etikett auf das eingelegte Material passt.</summary>
    public Task<IReadOnlyList<PrinterItem>> PrintersAsync(double widthMm, double heightMm, CancellationToken ct = default) =>
        connection.RunAsync((client, token) => client.Printing.PrintersAsync(widthMm, heightMm, token), ct);

    /// <summary>Eingabefelder genau dieser Fassung; scheitert mit dem Grund, wenn der Server sie nicht druckt (z. B. nicht freigegeben).</summary>
    public Task<PrintForm> FormAsync(string fileId, string revision, CancellationToken ct = default) =>
        connection.RunAsync((client, token) => client.Printing.FormAsync(fileId, revision, token), ct);

    /// <summary>Prüft den Auftrag auf dem Server, ohne zu drucken und ohne Nummern zu verbrauchen.</summary>
    public Task<PrintCheck> CheckAsync(PrintOrder order, CancellationToken ct = default) =>
        connection.RunAsync((client, token) => client.Printing.CheckAsync(order, token), ct);

    // ================= Gemerkte Aufträge =================

    /// <summary>
    /// Die gemerkten Aufträge der angemeldeten Person auf dem eingetragenen Server, der jüngste zuerst: offene, laufende und unklare.
    /// Aufträge anderer Personen fehlen – ihr Schlüssel gälte unter einem anderen Namen nicht. Offene Aufträge derselben Person unter
    /// einer anderen Adresse sind dabei: Es kann derselbe Server sein, und dann ist er vielleicht schon gedruckt.
    /// </summary>
    public IReadOnlyList<ServerPrintJob> Jobs()
    {
        if (Account() is not { } account) return [];
        var jobs = new List<ServerPrintJob>();
        try
        {
            if (!Directory.Exists(_root)) return [];
            foreach (var file in Directory.EnumerateDirectories(_root).SelectMany(folder => Directory.EnumerateFiles(folder, "*.json")))
            {
                if (Read(file) is not { } job || job.UserId != account.User || job.Server != account.Server && !job.IsOpen || PathOf(job) != file) continue;
                if (job.IsRunning && _time.GetUtcNow() - job.CreatedAt > KeepRunning) Delete(job);
                else jobs.Add(job);
            }
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: gemerkte Druckaufträge nicht lesbar: {ex.Message}");
        }
        return [.. jobs.OrderByDescending(j => j.CreatedAt)];
    }

    /// <summary>Ging der Auftrag an die eingetragene Adresse? Nur dort gilt sein Schlüssel sicher.</summary>
    public bool IsHere(ServerPrintJob job) => connection.Address?.AbsoluteUri == job.Server;

    /// <summary>
    /// Der offene Auftrag mit genau diesem Inhalt; null = keiner. Eine andere Fassung unter derselben Nummer ist ein anderer Auftrag; nur
    /// wenn einer von beiden seine Fassung nicht nennt (der Server war oder ist älter), kann es derselbe sein.
    /// </summary>
    public ServerPrintJob? FindOpen(PrintOrder order)
    {
        string wanted = Canonical(order);
        var same = Jobs().Where(j => j is { IsOpen: true, Order: { } known } && Canonical(known) == wanted).ToList();
        return same.FirstOrDefault(j => j.Order!.ExpectedRevisionId == order.ExpectedRevisionId)
            ?? same.FirstOrDefault(j => j.Order!.ExpectedRevisionId is null || order.ExpectedRevisionId is null);
    }

    /// <summary>
    /// Kennt der Server den Schlüssel sicher noch? Danach bliebe nur ein neuer Auftrag, und den gibt es nur auf ausdrücklichen Wunsch.
    /// Liegt der Zeitpunkt in der Zukunft, wurde die Uhr verstellt; dann ist das Alter unbekannt.
    /// </summary>
    public bool MayAsk(ServerPrintJob job) => _time.GetUtcNow() - job.CreatedAt is var age && age >= TimeSpan.Zero && age < AskWindow;

    /// <summary>Vergisst einen Auftrag, nach dem niemand mehr fragt oder dessen Ergebnis gesehen ist. Auf dem Server ändert sich nichts.</summary>
    /// <exception cref="ServerException">Ein anderes Fenster sendet ihn gerade; bliebe dort die Antwort aus, wäre er sonst nicht mehr gemerkt.</exception>
    public void Forget(ServerPrintJob job)
    {
        using (Lock(job)) Delete(job);
        Changed?.Invoke();
    }

    private void Settle(ServerPrintJob job)
    {
        Delete(job);
        Changed?.Invoke();
    }

    // ================= Drucken =================

    /// <summary>
    /// Merkt den Auftrag mit einem neuen Schlüssel und sendet ihn. Lehnt der Server ab, ist nichts gedruckt und nichts gemerkt;
    /// bleibt die Antwort aus, kommt <see cref="ServerPrintOutcome.Open"/>, und der Auftrag bleibt gemerkt.
    /// </summary>
    /// <param name="order">Was gedruckt wird.</param>
    /// <param name="template">Pfad der Vorlage, zur Anzeige.</param>
    /// <param name="printer">Name des Druckers, zur Anzeige.</param>
    /// <param name="ct">Bricht das Warten ab. Ist der Auftrag schon unterwegs, bleibt er offen und gemerkt.</param>
    /// <exception cref="ServerPrintPendingException">Derselbe Auftrag ist noch offen; nichts gesendet.</exception>
    /// <exception cref="ServerException">Abgelehnt, nicht gemerkt oder kein Server; nichts gedruckt.</exception>
    public Task<ServerPrintResult> PrintAsync(PrintOrder order, string template, string printer, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        var (server, user) = Account() ?? throw SignInRequired();
        var job = new ServerPrintJob
        {
            Key = Guid.NewGuid().ToString("N"), Server = server, UserId = user, Template = template, Printer = printer, Labels = order.Quantity * order.Copies, CreatedAt = _time.GetUtcNow(), Order = order,
        };
        return Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();
            using var sending = Remember(job);
            Changed?.Invoke();
            return await SendAsync(job, first: true, ct).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    /// <summary>
    /// Fragt nach einem offenen Auftrag: derselbe Schlüssel, derselbe Inhalt, dieselbe Person. Hat der Server ihn, kommt sein Stand;
    /// hat er ihn nicht, nimmt er ihn jetzt an.
    /// </summary>
    /// <exception cref="ServerException">Nicht gefragt (anderes Fenster, andere Person, zu alt, kein Netz) oder abgelehnt und damit nicht gedruckt.</exception>
    public Task<ServerPrintResult> AskAgainAsync(ServerPrintJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.Run(async () =>
        {
            if (Account() is not { } account) throw SignInRequired();
            if (account.Server != job.Server || account.User != job.UserId) throw new ServerException(ServerProblem.Local, ServerStrings.Server_Print_OtherUser);
            using var sending = Lock(job);
            // Ein anderes Fenster kann inzwischen eine Antwort bekommen haben
            if (Read(PathOf(job)) is not { } current)
            {
                Changed?.Invoke();
                throw new ServerException(ServerProblem.Local, ServerStrings.Server_Print_Settled);
            }
            if (!current.IsOpen) return new ServerPrintResult(ServerPrintOutcome.Accepted, current, Repeated: true);
            if (current.Order is null || !MayAsk(current)) throw new ServerException(ServerProblem.Local, Text(ServerStrings.Server_Print_OpenOld, current));
            return await SendAsync(current, first: false, ct).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    /// <summary>Fragt nach dem Stand eines angenommenen Auftrags und wartet bis <paramref name="wait"/> auf sein Ergebnis. Druckt nie etwas.</summary>
    public async Task<ServerPrintJob> FollowAsync(ServerPrintJob job, TimeSpan wait, CancellationToken ct = default)
    {
        if (job.JobId is not { } id || job.IsFinished) return job;
        try
        {
            return Keep(await connection.RunAsync(async (client, token) =>
                await AnsweredAsync(client, job, await client.Printing.JobAsync(id, wait > TimeSpan.Zero ? wait : null, token).ConfigureAwait(false), token).ConfigureAwait(false), ct).ConfigureAwait(false));
        }
        catch (ServerException ex) when (ex.InnerException is SetzereiException { Code: SetzereiErrors.NotFound })
        {
            // Aufgeräumt oder nicht mehr sichtbar: Mehr ist nicht zu erfahren
            Settle(job);
            throw;
        }
    }

    /// <summary>Bricht einen angenommenen Auftrag auf dem Server ab, solange er nicht gesendet wird.</summary>
    /// <exception cref="ServerException">Geht nicht (mehr).</exception>
    public async Task<ServerPrintJob> CancelAsync(ServerPrintJob job, CancellationToken ct = default) => job.JobId is not { } id ? job
        : Keep(await connection.RunAsync(async (client, token) => await AnsweredAsync(client, job, await client.Printing.CancelAsync(id, token).ConfigureAwait(false), token).ConfigureAwait(false), ct).ConfigureAwait(false));

    /// <summary>Sendet einen gemerkten Auftrag unter seiner Sperre und hält die Antwort fest.</summary>
    /// <param name="job">Der gemerkte Auftrag.</param>
    /// <param name="first">Der Schlüssel war noch nie unterwegs: Was vor dem Senden scheitert, ist sicher nicht angenommen.</param>
    /// <param name="ct">Abbruch.</param>
    private async Task<ServerPrintResult> SendAsync(ServerPrintJob job, bool first, CancellationToken ct)
    {
        bool sent = false, open = false, known = false;
        PrintJob? answer = null;
        try
        {
            var result = await connection.RunAsync(async (client, token) =>
            {
                // Schlüssel gelten je Person: Unter einem anderen Namen (Anmeldung in einem zweiten Fenster) wäre er neu und druckte noch einmal
                var session = await client.SessionAsync(token).ConfigureAwait(false);
                if (UserKey(session.User) != job.UserId || client.Address.AbsoluteUri != job.Server) throw new ServerException(ServerProblem.Local, ServerStrings.Server_Print_OtherUser);
                sent = true;
                try
                {
                    var got = await client.Printing.PrintAsync(job.Order!, job.Key, null, token).ConfigureAwait(false);
                    // Eine Antwort ohne Kennung sagt nicht, was mit dem Auftrag ist
                    answer = got.Id is { Length: > 0 } ? got : throw new HttpRequestException("Antwort ohne Kennung des Auftrags.");
                }
                catch (SetzereiException ex) when (ex.Code == KeyReused)
                {
                    known = true;
                    return job;
                }
                catch (Exception ex) when (LeavesOpen(ex, first))
                {
                    open = true;
                    throw;
                }
                return await AnsweredAsync(client, job, answer, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            if (!known) return new ServerPrintResult(ServerPrintOutcome.Accepted, Keep(result), answer!.Repeated);
            Settle(job);
            return new ServerPrintResult(ServerPrintOutcome.KnownBefore, job, Repeated: true);
        }
        catch (Exception) when (answer is not null)
        {
            // Angenommen ist angenommen, auch wenn danach etwas dazwischenkam
            return new ServerPrintResult(ServerPrintOutcome.Accepted, Keep(Taken(job, answer, null)), answer.Repeated);
        }
        catch (Exception ex) when (open)
        {
            Trace.TraceWarning($"Plakette: Druckauftrag {job.Key} an die Setzerei ohne Antwort: {(ex.InnerException ?? ex).Message}");
            return new ServerPrintResult(ServerPrintOutcome.Open, job, Problem: (ex as ServerException)?.Message);
        }
        catch (Exception ex) when (sent ? ex is ServerException : first)
        {
            // Nie gesendet oder ausdrücklich abgelehnt: nichts gedruckt, nichts nachzufragen
            Settle(job);
            throw;
        }
    }

    /// <summary>
    /// Bleibt nach diesem Fehler offen, ob der Server den Auftrag hat? Sicher abgelehnt ist er nur, wenn die Setzerei selbst (mit
    /// Fehlercode) nein sagt. Beim Nachfragen zählt das nur, wenn sie dabei bis zum Schlüssel kam: Fehlende Anmeldung, fehlendes
    /// Recht oder Überlast sagen nichts über den früheren Versuch.
    /// </summary>
    internal static bool LeavesOpen(Exception ex, bool first) => ex switch
    {
        OperationCanceledException => true,
        SetzereiException { Code: "" } => true,
        SetzereiException { Status: HttpStatusCode.ServiceUnavailable } => !first,
        SetzereiException { Status: >= HttpStatusCode.InternalServerError } => true,
        SetzereiException s => !first && s.Status is not (HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge),
        _ => true,
    };

    private static async Task<ServerPrintJob> AnsweredAsync(SetzereiClient client, ServerPrintJob job, PrintJob answer, CancellationToken ct)
    {
        string? error = null;
        if (answer.Error is { } reason)
        {
            try
            {
                error = ServerConnection.Clean(await client.DescribeAsync(reason, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is SetzereiException or HttpRequestException)
            {
                error = ServerConnection.Clean(reason.Code);
            }
        }
        return Taken(job, answer, error);
    }

    private static ServerPrintJob Taken(ServerPrintJob job, PrintJob answer, string? error) => job with
    {
        JobId = answer.Id, State = answer.State, Labels = answer.Labels, Error = error, Order = null,
        Printer = ServerConnection.Clean(answer.Printer.Name) is { Length: > 0 } name ? name : job.Printer,
    };

    // ================= Ablage =================

    /// <summary>Hält einen beantworteten Auftrag fest: Laufende und unklare bleiben, alles andere ist erledigt.</summary>
    private ServerPrintJob Keep(ServerPrintJob job)
    {
        try
        {
            if (job.IsFinished && job.State != PrintJobState.Unclear) Delete(job);
            // Hat ihn ein anderes Fenster schon vergessen, taucht er nicht wieder auf
            else if (File.Exists(PathOf(job))) Write(job);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            // Der alte Eintrag bleibt offen; nachfragen liefert dann denselben Auftrag
            Trace.TraceWarning($"Plakette: Stand des Druckauftrags {job.Key} nicht gemerkt: {ex.Message}");
        }
        Changed?.Invoke();
        return job;
    }

    /// <summary>Schreibt den neuen Auftrag auf die Platte und sperrt ihn für dieses Fenster; ohne das wird nicht gesendet.</summary>
    private Sending Remember(ServerPrintJob job)
    {
        try
        {
            PrivateFolder.Create(_root);
            var folder = FolderFor(job.Server, job.UserId);
            Directory.CreateDirectory(folder);
            // Prüfen und Merken gehören zusammen: Zwei Fenster legen denselben offenen Auftrag nicht zweimal an
            using var all = FileLock.Acquire(Path.Combine(folder, "jobs"), TimeSpan.FromSeconds(10));
            if (FindOpen(job.Order!) is { } pending) throw new ServerPrintPendingException(pending);
            var sending = new Sending(this, job);
            try
            {
                Write(job);
                return sending;
            }
            catch
            {
                sending.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Print_NotRemembered, ex.Message), ex);
        }
    }

    private Sending Lock(ServerPrintJob job)
    {
        try
        {
            return new Sending(this, job);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new ServerException(ServerProblem.Local, ServerStrings.Server_Print_OtherWindow, ex);
        }
    }

    /// <summary>Die Sperre eines Auftrags, solange er unterwegs ist; ein Absturz gibt sie von selbst frei.</summary>
    private sealed class Sending : IDisposable
    {
        private readonly ServerPrinting _owner;
        private readonly ServerPrintJob _job;
        private readonly FileLock _lock;

        public Sending(ServerPrinting owner, ServerPrintJob job)
        {
            (_owner, _job) = (owner, job);
            _lock = FileLock.Acquire(owner.PathOf(job), TimeSpan.FromMilliseconds(200));
        }

        public void Dispose()
        {
            _lock.Dispose();
            // Unter Linux und macOS bleibt die Sperrdatei sonst liegen
            var path = _owner.PathOf(_job);
            try
            {
                if (!File.Exists(path)) File.Delete(FileLock.PathFor(path));
            }
            catch (Exception ex) when (FileProblems.IsExpected(ex))
            {
                Trace.TraceInformation($"Plakette: Sperrdatei eines Druckauftrags bleibt liegen: {ex.Message}");
            }
        }
    }

    private void Write(ServerPrintJob job) => AtomicFile.Write(PathOf(job), JsonSerializer.SerializeToUtf8Bytes(job, Json));

    private void Delete(ServerPrintJob job)
    {
        try
        {
            File.Delete(PathOf(job));
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: gemerkter Druckauftrag {job.Key} nicht gelöscht: {ex.Message}");
        }
    }

    private static ServerPrintJob? Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<ServerPrintJob>(AtomicFile.ReadAllBytes(path), Json) is { } job && job.Key == Path.GetFileNameWithoutExtension(path) ? job : null;
        }
        catch (Exception ex) when (ex is JsonException || FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: gemerkter Druckauftrag „{Path.GetFileName(path)}“ nicht lesbar: {ex.Message}");
            return null;
        }
    }

    private string PathOf(ServerPrintJob job) => Path.Combine(FolderFor(job.Server, job.UserId), job.Key + ".json");

    private string FolderFor(string server, string userId) => Path.Combine(_root, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(server + "\n" + userId)))[..32]);

    private (string Server, string User)? Account() => connection.Address is { } address && connection.User is { } user ? (address.AbsoluteUri, UserKey(user)) : null;

    private static string UserKey(PrincipalRef user) => user.Id is { Length: > 0 } id ? id : user.Name;

    private ServerException SignInRequired() => connection.IsConfigured
        ? new(ServerProblem.SignInRequired, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_SignIn, connection.DisplayName))
        : new(ServerProblem.NotConfigured, ServerStrings.Server_Error_NotConfigured);

    /// <summary>Satz zu einem Auftrag: Vorlage, Drucker, Zeitpunkt, Zahl der Etiketten, Rechnername des Servers.</summary>
    internal static string Text(string format, ServerPrintJob job) =>
        string.Format(CultureInfo.CurrentCulture, format, job.Template, job.Printer, job.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), job.Labels, Uri.TryCreate(job.Server, UriKind.Absolute, out var uri) ? uri.Authority : job.Server);

    /// <summary>Der Inhalt eines Auftrags, unabhängig von der Reihenfolge der Werte und ohne die verlangte Fassung (<see cref="FindOpen"/>).</summary>
    private static string Canonical(PrintOrder order) => JsonSerializer.Serialize(order with
    {
        Values = order.Values is null ? null : new SortedDictionary<string, string>(order.Values.ToDictionary(), StringComparer.Ordinal),
        CounterStarts = order.CounterStarts is null ? null : new SortedDictionary<string, long>(order.CounterStarts.ToDictionary(), StringComparer.Ordinal),
        ExpectedRevisionId = null,
    }, Json);
}
