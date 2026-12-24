// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using Plakette.Core.Extensibility;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Secrets;
using Setzerei.Client;

namespace Plakette.Services.Server;

/// <summary>Zustand der Verbindung zum Server.</summary>
internal enum ServerState
{
    /// <summary>Kein Server eingetragen oder die Verbindung ist abgeschaltet: Es gibt nichts zu zeigen und keine Anfrage ins Netz.</summary>
    None,

    /// <summary>Server eingetragen, niemand angemeldet (oder die Anmeldung ist zu Ende).</summary>
    SignedOut,

    /// <summary>Angemeldet, in diesem Lauf aber noch nicht mit dem Server gesprochen.</summary>
    Unknown,

    /// <summary>Verbunden.</summary>
    Connected,

    /// <summary>Angemeldet, der Server ist gerade nicht zu erreichen.</summary>
    Offline,

    /// <summary>Plakette und der Server passen nicht zusammen.</summary>
    Incompatible,
}

/// <summary>Art eines Problems mit dem Server; danach entscheidet das Programm.</summary>
internal enum ServerProblem
{
    /// <summary>Kein Server eingetragen.</summary>
    NotConfigured,

    /// <summary>Niemand angemeldet oder die Anmeldung ist zu Ende: anmelden anbieten.</summary>
    SignInRequired,

    /// <summary>Nicht zu erreichen: später noch einmal versuchen.</summary>
    Offline,

    /// <summary>Versionen passen nicht zusammen.</summary>
    Incompatible,

    /// <summary>Der Server hat abgelehnt; <see cref="ServerException.Code"/> sagt warum.</summary>
    Refused,

    /// <summary>Ein Problem auf diesem Rechner oder mit dem Inhalt der Datei.</summary>
    Local,
}

/// <summary>Etwas mit dem Server ging nicht. <see cref="Exception.Message"/> ist ein Satz für den Benutzer in der Sprache der Oberfläche.</summary>
internal sealed class ServerException : Exception
{
    /// <summary>Problem mit Satz.</summary>
    public ServerException(ServerProblem problem, string message, Exception? inner = null) : base(message, inner)
    {
        Problem = problem;
        Code = (inner as SetzereiException)?.Code ?? "";
    }

    /// <summary>Art des Problems.</summary>
    public ServerProblem Problem { get; }

    /// <summary>Fehlercode des Servers (<see cref="SetzereiErrors"/>), sonst "".</summary>
    public string Code { get; }
}

/// <summary>
/// Die eine Stelle für die Verbindung zur Setzerei: hält den <see cref="SetzereiClient"/>, die Anmeldung, die Verträglichkeit,
/// was der Server kann und den Zustand. Ohne eingetragenen Server entsteht kein Client und es gibt keine Anfrage. Alle Anfragen
/// laufen im Hintergrund über <see cref="RunAsync{T}"/>, nie im Thread der Oberfläche; <see cref="Changed"/> kommt von
/// irgendeinem Thread (<see cref="AppState.ServerChanged"/> meldet dasselbe im Thread der Oberfläche).
/// </summary>
internal sealed class ServerConnection : IDisposable
{
    private readonly Func<IModuleSecretStore> _secrets;
    private readonly string _folder;
    private readonly Func<Uri, HttpMessageHandler>? _handler;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _connect = new(1, 1);
    private Session? _session;
    private string _url = "";
    private string _proxyKey = "";
    private Func<IWebProxy?> _proxy = static () => null;

    /// <summary>Client, Anmeldung und Ergebnis der letzten Prüfung – zusammen ausgetauscht, wenn Server oder Person wechseln.</summary>
    private sealed class Session(Uri address, SetzereiClient client, ServerTokenStore tokens, HttpMessageHandler handler) : IDisposable
    {
        public Uri Address { get; } = address;
        public SetzereiClient Client { get; } = client;
        public ServerTokenStore Tokens { get; } = tokens;
        public ServerState State { get; set; } = ServerState.Unknown;
        public string? Problem { get; set; }
        public ServerCompatibility? Compatibility { get; set; }
        public ClientSession? Info { get; set; }
        public PrincipalRef? User { get; set; }

        public void Dispose()
        {
            Client.Dispose();
            handler.Dispose();
        }
    }

    /// <summary>
    /// Verbindung ohne Server; <see cref="Configure"/> trägt ihn ein.
    /// </summary>
    /// <param name="folder">Eigener Ordner für die Arbeitsdateien und die Sperre beim Erneuern der Anmeldung.</param>
    /// <param name="secrets">Ablage der geheimen Werte; ohne Angabe die des Programms.</param>
    /// <param name="handler">Tests: eigene Verbindung statt des Netzes.</param>
    public ServerConnection(string folder, Func<IModuleSecretStore>? secrets = null, Func<Uri, HttpMessageHandler>? handler = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        _folder = folder;
        _secrets = secrets ?? (static () => PlaketteSecrets.Current);
        _handler = handler;
    }

    /// <summary>Zustand, Anmeldung oder Server haben sich geändert (beliebiger Thread).</summary>
    public event Action? Changed;

    /// <summary>Ein Server ist eingetragen und nicht abgeschaltet.</summary>
    public bool IsConfigured => Current is not null;

    /// <summary>Adresse des Servers mit Schrägstrich am Ende; null ohne Server.</summary>
    public Uri? Address => Current?.Address;

    /// <summary>Name des Servers für die Oberfläche (Rechnername, mit Port, wenn er nicht der übliche ist).</summary>
    public string DisplayName => Current?.Address.Authority ?? "";

    /// <summary>Zustand der Verbindung.</summary>
    public ServerState State => Current?.State ?? ServerState.None;

    /// <summary>Was gerade nicht geht, als Satz; null, wenn alles in Ordnung ist.</summary>
    public string? Problem => Current?.Problem;

    /// <summary>Jemand ist angemeldet (auch ohne Verbindung).</summary>
    public bool IsSignedIn => User is not null && (State is ServerState.Unknown or ServerState.Connected or ServerState.Offline);

    /// <summary>Angemeldete Person; null, solange sie nicht bekannt ist.</summary>
    public PrincipalRef? User => Current?.User;

    /// <summary>Antwort des Servers auf die Anmeldung: Rechte, Regeln der Ablage, Versionen; null vor der ersten Verbindung.</summary>
    public ClientSession? Info => Current?.Info;

    /// <summary>Kann der Server das (<c>changes</c>, <c>checkOut</c>, <c>conditions</c>, <c>preview</c>, <c>print</c>, <c>reports</c>, <c>watch</c>)? Vor der ersten Verbindung nein.</summary>
    public bool Has(string feature) => Current?.Compatibility?.Has(feature) == true;

    /// <summary>Muss beim Einchecken ein Kommentar stehen?</summary>
    public bool CommentRequired => Info?.Library.CommentRequired == true;

    private Session? Current
    {
        get { lock (_lock) return _session; }
    }

    // ================= Server eintragen =================

    /// <summary>
    /// Übernimmt Adresse, Abschaltung und Proxy aus den Einstellungen. Eine andere Adresse beendet laufende Anfragen an die alte.
    /// Spricht nicht mit dem Server.
    /// </summary>
    /// <returns>true, wenn sich der Server geändert hat.</returns>
    public bool Configure(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _proxy = () =>
        {
            if (settings.ProxyAddress.Length == 0) return null;
            using var password = _secrets().Get(UI.Options.UpdateNotice.ProxyModule, UI.Options.UpdateNotice.ProxyKey);
            return UI.Options.UpdateNotice.Proxy(settings, password);
        };
        var url = settings.ServerDisabled ? "" : SettingsStore.NormalizeServerUrl(settings.ServerUrl);
        var proxy = url.Length == 0 ? "" : settings.ProxyAddress + "\n" + settings.ProxyUser;
        lock (_lock)
        {
            if (url == _url && (proxy == _proxyKey || _session is null)) return false;
            _proxyKey = proxy;
        }
        Replace(url);
        return true;
    }

    /// <summary>Neuer Client für <paramref name="url"/> ("" = keiner); der alte beendet seine Anfragen.</summary>
    private void Replace(string url)
    {
        var next = url.Length == 0 ? null : Open(new Uri(url));
        Session? old;
        lock (_lock)
        {
            old = _session;
            _session = next;
            _url = url;
        }
        old?.Dispose();
        Changed?.Invoke();
    }

    private Session Open(Uri address)
    {
        var tokens = new ServerTokenStore(_secrets, address);
        var handler = new ServerMessageHandler(tokens, Path.Combine(_folder, "setzerei-" + ServerTokenStore.KeyFor(address).Replace(':', '_')), _handler?.Invoke(address) ?? CreateHandler(address));
        return new Session(address, new SetzereiClient(address, new SetzereiClientOptions
        {
            Program = "Plakette", Version = AppInfo.Version, Language = CultureInfo.CurrentUICulture.Name, Tokens = tokens, Handler = handler,
        }), tokens, handler);
    }

    /// <summary>Eigene Verbindung: folgt keiner Weiterleitung (der Schlüssel käme sonst zu einem fremden Server), nutzt den Proxy der Einstellungen.</summary>
    private SocketsHttpHandler CreateHandler(Uri address)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AutomaticDecompression = DecompressionMethods.None,
        };
        if (address.IsLoopback) handler.UseProxy = false;
        else if (_proxy() is { } proxy) handler.Proxy = proxy;
        return handler;
    }

    /// <summary>
    /// Fragt einen Server, der noch nicht eingetragen ist, ob er eine passende Setzerei ist. <paramref name="text"/> wie
    /// eingegeben: ohne Schema gilt https.
    /// </summary>
    /// <returns>Adresse zum Eintragen (<see cref="PlaketteSettings.ServerUrl"/>).</returns>
    /// <exception cref="ServerException">Adresse unbrauchbar, Server nicht zu erreichen, keine Setzerei oder unverträglich.</exception>
    public async Task<string> ProbeAsync(string text, CancellationToken ct = default)
    {
        var url = Parse(text);
        using var session = await Task.Run(() => Open(new Uri(url)), ct).ConfigureAwait(false);
        try
        {
            var answer = await Task.Run(() => session.Client.RequireCompatibleAsync(ct), ct).ConfigureAwait(false);
            if (answer.Product is not "Setzerei") throw new ServerException(ServerProblem.Refused, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_NotSetzerei, session.Address.Authority));
            return url;
        }
        catch (Exception ex) when (Translate(ex, session.Address, ct) is { } problem)
        {
            throw problem;
        }
    }

    /// <summary>Macht aus der Eingabe des Benutzers die Adresse des Servers.</summary>
    /// <exception cref="ServerException">Unbrauchbar oder unverschlüsselt zu einem anderen Rechner.</exception>
    internal static string Parse(string text)
    {
        var typed = text?.Trim() ?? "";
        if (!typed.Contains("://", StringComparison.Ordinal))
        {
            // Ohne Schema: https; „localhost:9320“ und „127.0.0.1“ meinen den Dienst auf diesem Rechner, der ohne Zertifikat läuft
            typed = (Uri.TryCreate("http://" + typed, UriKind.Absolute, out var local) && local.IsLoopback ? "http://" : "https://") + typed;
        }
        if (SettingsStore.NormalizeServerUrl(typed) is { Length: > 0 } url) return url;
        throw new ServerException(ServerProblem.Local, Uri.TryCreate(typed, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp
            ? ServerStrings.Server_Error_Unencrypted : ServerStrings.Server_Error_Address);
    }

    // ================= Verbinden und Anmelden =================

    /// <summary>
    /// Prüft Anmeldung und Verträglichkeit und liest Rechte und Regeln. Schon verbunden kehrt es sofort zurück, außer mit
    /// <paramref name="again"/>. Wirft nicht (außer beim Abbruch); <see cref="State"/> und <see cref="Problem"/> sagen, was herauskam.
    /// </summary>
    /// <returns>true = verbunden.</returns>
    public async Task<bool> ConnectAsync(bool again = false, CancellationToken ct = default)
    {
        if (Current is not { } session) return false;
        if (session.State == ServerState.Connected && !again) return true;
        try
        {
            await Task.Run(() => EnsureAsync(session, again, ct), ct).ConfigureAwait(false);
            return true;
        }
        catch (ServerException)
        {
            return false;
        }
    }

    /// <summary>Liest im Hintergrund, ob und wer angemeldet ist, ohne den Server zu fragen (die Ablage der geheimen Werte kann langsam sein).</summary>
    public Task LoadSignInAsync()
    {
        if (Current is not { State: ServerState.Unknown, User: null } session) return Task.CompletedTask;
        return Task.Run(() => LoadSignIn(session));
    }

    private void LoadSignIn(Session session)
    {
        session.User ??= session.Tokens.Read()?.User;
        if (session.State == ServerState.Unknown) Set(session, session.User is null ? ServerState.SignedOut : ServerState.Unknown, null);
    }

    private async Task EnsureAsync(Session session, bool again, CancellationToken ct)
    {
        if (session.State == ServerState.Connected && !again) return;
        await _connect.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (session.State == ServerState.Connected && !again) return;
            session.User ??= session.Tokens.Read()?.User;
            if (!await session.Client.HasSignInAsync(ct).ConfigureAwait(false)) throw new SignInRequiredException("Nobody is signed in.");
            session.Compatibility = await session.Client.RequireCompatibleAsync(ct).ConfigureAwait(false);
            session.Info = await session.Client.SessionAsync(ct).ConfigureAwait(false);
            session.User = session.Info.User;
            Set(session, ServerState.Connected, null);
        }
        catch (Exception ex) when (Translate(ex, session.Address, ct) is { } problem)
        {
            Note(session, problem);
            throw problem;
        }
        finally
        {
            _connect.Release();
        }
    }

    /// <summary>
    /// Meldet dieses Gerät mit dem Konto der Person an: prüft zuerst die Verträglichkeit, dann bekommt <paramref name="show"/> Code
    /// und Seite und zeigt beides (im Thread, von dem aus aufgerufen wurde); kommt zurück, sobald die Person bestätigt hat.
    /// </summary>
    /// <returns>Name der Person.</returns>
    /// <exception cref="ServerException">Abgelehnt, abgelaufen, unverträglich oder nicht zu erreichen.</exception>
    public async Task<string> SignInAsync(Func<SignInPrompt, Task> show, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(show);
        var session = Current ?? throw NotConfigured();
        var context = SynchronizationContext.Current;
        try
        {
            session.Compatibility = await Task.Run(() => session.Client.RequireCompatibleAsync(ct), ct).ConfigureAwait(false);
            var user = await Task.Run(() => session.Client.SignInAsync(prompt => ShowAsync(context, show, prompt), ct), ct).ConfigureAwait(false);
            session.User = user;
            session.Info = null;
        }
        catch (Exception ex) when (Translate(ex, session.Address, ct) is { } problem)
        {
            throw problem;
        }
        Set(session, ServerState.Unknown, null);
        await ConnectAsync(again: true, ct).ConfigureAwait(false);
        return session.User?.Name ?? "";
    }

    private static Task ShowAsync(SynchronizationContext? context, Func<SignInPrompt, Task> show, SignInPrompt prompt)
    {
        if (context is null) return show(prompt);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(async _ =>
        {
            try
            {
                await show(prompt);
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, null);
        return done.Task;
    }

    /// <summary>So lange wartet das Abmelden auf den Server.</summary>
    internal TimeSpan SignOutLimit { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Meldet ab: löscht den Zugang aus der Ablage und sagt es dann dem Server. Antwortet er nicht bald, gilt hier trotzdem „abgemeldet“;
    /// die Person kann den Zugang in der Setzerei entziehen.
    /// </summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        if (Current is not { } session) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SignOutLimit);
        try
        {
            await Task.Run(() => session.Client.SignOutAsync(limit.Token), CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Trace.TraceInformation("Plakette: abgemeldet, ohne dass der Server geantwortet hat");
        }
        finally
        {
            Reset(session);
        }
    }

    /// <summary>Verwirft Client und bekannte Person; der nächste Zugriff liest die Ablage neu.</summary>
    private void Reset(Session session)
    {
        string url;
        lock (_lock)
        {
            if (!ReferenceEquals(session, _session)) return;
            url = _url;
        }
        Replace(url);
        // In der Ablage kann schon die Anmeldung aus einem anderen Fenster stehen
        if (Current is { } fresh) LoadSignIn(fresh);
    }

    // ================= Anfragen =================

    /// <summary>
    /// Führt eine Anfrage im Hintergrund aus: verbindet zuerst, wenn es in diesem Lauf noch nicht geschehen ist, hält den Zustand
    /// nach und macht aus jedem Fehler eine <see cref="ServerException"/> mit einem Satz für den Benutzer. Für alle Zugriffe auf den Server.
    /// </summary>
    /// <exception cref="ServerException">Nicht eingerichtet, nicht angemeldet, nicht zu erreichen, unverträglich oder abgelehnt.</exception>
    /// <exception cref="OperationCanceledException">Abgebrochen.</exception>
    public async Task<T> RunAsync<T>(Func<SetzereiClient, CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var session = Current ?? throw NotConfigured();
        return await Task.Run(async () =>
        {
            await EnsureAsync(session, again: false, ct).ConfigureAwait(false);
            try
            {
                var result = await work(session.Client, ct).ConfigureAwait(false);
                if (session.State != ServerState.Connected) Set(session, ServerState.Connected, null);
                return result;
            }
            catch (Exception ex) when (Translate(ex, session.Address, ct) is { } problem)
            {
                Note(session, problem);
                throw problem;
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Wie <see cref="RunAsync{T}"/> ohne Ergebnis.</summary>
    public Task RunAsync(Func<SetzereiClient, CancellationToken, Task> work, CancellationToken ct = default) =>
        RunAsync(async (client, token) => { await work(client, token).ConfigureAwait(false); return true; }, ct);

    /// <summary>
    /// Alle Seiten der Dateiliste, höchstens <paramref name="max"/> Einträge (die Ablage kann sehr groß sein); der zweite Wert sagt, ob es mehr gibt.
    /// </summary>
    public Task<(IReadOnlyList<FileItem> Items, bool More)> FilesAsync(FileQuery query, int max = 1000, CancellationToken ct = default) =>
        RunAsync(async (client, token) =>
        {
            var items = new List<FileItem>();
            await foreach (var item in client.Library.AllFilesAsync(query, token).ConfigureAwait(false))
            {
                if (items.Count >= max) return ((IReadOnlyList<FileItem>)items, true);
                items.Add(item);
            }
            return (items, false);
        }, ct);

    private void Note(Session session, ServerException problem)
    {
        switch (problem.Problem)
        {
            case ServerProblem.SignInRequired when session.User is null:
                Set(session, ServerState.SignedOut, null);
                break;
            case ServerProblem.SignInRequired:
                Reset(session);
                break;
            case ServerProblem.Offline:
                Set(session, ServerState.Offline, problem.Message);
                break;
            case ServerProblem.Incompatible:
                Set(session, ServerState.Incompatible, problem.Message);
                break;
        }
    }

    private void Set(Session session, ServerState state, string? problem)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(session, _session)) return;
            // Nur echte Wechsel melden: Wer auf Changed hin wieder fragt, dreht sich sonst im Kreis
            if (session.State == state && session.Problem == problem && state != ServerState.Unknown) return;
            session.State = state;
            session.Problem = problem;
        }
        Changed?.Invoke();
    }

    private static ServerException NotConfigured() => new(ServerProblem.NotConfigured, ServerStrings.Server_Error_NotConfigured);

    /// <summary>Macht aus einem Fehler des Clients einen Satz; null bei einem Abbruch durch den Aufrufer oder einem Programmfehler (die Ausnahme bleibt dann, wie sie ist).</summary>
    internal static ServerException? Translate(Exception ex, Uri address, CancellationToken ct)
    {
        string Text(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, [address.Authority, .. args]);
        return ex switch
        {
            ServerException known => known,
            _ when ct.IsCancellationRequested => null,
            SignInRequiredException => new(ServerProblem.SignInRequired, Text(ServerStrings.Server_Error_SignIn), ex),
            IncompatibleServerException { Compatibility: { } c } => new(ServerProblem.Incompatible, Incompatible(c, Text), ex),
            SetzereiException { Code: SetzereiErrors.ProgramDenied } => new(ServerProblem.Refused, ServerStrings.Server_SignIn_Denied, ex),
            SetzereiException { Code: SetzereiErrors.ProgramExpired } => new(ServerProblem.Refused, ServerStrings.Server_SignIn_Expired, ex),
            SetzereiException { Code: SetzereiErrors.SignInAddress } => new(ServerProblem.Refused, Text(ServerStrings.Server_Error_SignInAddress), ex),
            // Ein Proxy oder ein anderer Dienst antwortet, nicht die Setzerei
            SetzereiException { Code: "", Status: >= HttpStatusCode.InternalServerError } s => new(ServerProblem.Offline, Text(ServerStrings.Server_Error_Unavailable, (int)s.Status), ex),
            SetzereiException { Code: "" } => new(ServerProblem.Refused, Text(ServerStrings.Server_Error_NotSetzerei), ex),
            SetzereiException { Status: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable } s => new(ServerProblem.Offline, Clean(s.Message), ex),
            SetzereiException s => new(ServerProblem.Refused, Clean(s.Message), ex),
            HttpRequestException { InnerException: AuthenticationException } => new(ServerProblem.Offline, Text(ServerStrings.Server_Error_Certificate), ex),
            HttpRequestException or OperationCanceledException or ObjectDisposedException => new(ServerProblem.Offline, Text(ServerStrings.Server_Error_Offline), ex),
            SecretStoreException => new(ServerProblem.Local, ex.Message, ex),
            _ => null,
        };
    }

    private static string Incompatible(ServerCompatibility c, Func<string, object?[], string> text)
    {
        var sentence = c.Fit == ClientFit.ServerTooOld ? text(ServerStrings.Server_Error_ServerTooOld, [])
            : c.MinimumVersion is { Length: > 0 } version ? text(ServerStrings.Server_Error_ClientTooOldVersion, [Clean(version)])
            : text(ServerStrings.Server_Error_ClientTooOld, []);
        return c.Message is { Length: > 0 } note ? sentence + " " + Clean(note) : sentence;
    }

    /// <summary>Text vom Server für die Oberfläche: ohne Steuerzeichen, höchstens 500 Zeichen.</summary>
    internal static string Clean(string? text)
    {
        var clean = string.Concat((text ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return clean.Length <= 500 ? clean : clean[..500] + "…";
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Session? old;
        lock (_lock)
        {
            old = _session;
            _session = null;
            _url = "";
        }
        old?.Dispose();
    }
}
