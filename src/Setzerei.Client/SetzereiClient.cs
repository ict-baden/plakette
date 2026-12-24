// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Setzerei.Client;

/// <summary>
/// Verbindung eines Programms mit einem Server der Setzerei. Eine Instanz je Server genügt; sie darf von mehreren Threads zugleich benutzt
/// werden. Fehler des Servers kommen als <see cref="SetzereiException"/>, eine fehlende Verbindung als <see cref="HttpRequestException"/>.
/// </summary>
public sealed class SetzereiClient : IDisposable
{
    /// <summary>Stand der Schnittstelle, für den dieses Paket gebaut ist.</summary>
    public const int ApiVersion = 1;

    /// <summary>So lange vor seinem Ende wird ein Schlüssel erneuert, damit er nicht unterwegs abläuft.</summary>
    private static readonly TimeSpan Early = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly SetzereiClientOptions _options;
    private readonly ISetzereiTokenStore _store;
    private readonly SemaphoreSlim _signIn = new(1, 1);
    private SetzereiTokens? _tokens;

    /// <summary>Öffnet noch keine Verbindung.</summary>
    /// <param name="address">Adresse, wie sie im Browser steht, z. B. <c>https://etiketten.example</c>. Unverschlüsselt nur auf demselben Rechner.</param>
    /// <param name="options">Angaben zum Programm.</param>
    public SetzereiClient(Uri address, SetzereiClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Program);
        if (!address.IsAbsoluteUri || address.Scheme is not ("https" or "http")) throw new ArgumentException("The address of a server starts with https://.", nameof(address));
        if (address.Scheme == "http" && !address.IsLoopback && !options.AllowInsecure) throw new ArgumentException("The connection to another computer has to be encrypted (https).", nameof(address));
        _options = options;
        _store = options.Tokens ?? new MemoryTokenStore();
        // Aus der Adresszeile kopiert hängt oft noch eine Seite daran.
        Address = new Uri(address.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        _http = new HttpClient(options.Handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }, disposeHandler: options.Handler is null)
        {
            BaseAddress = new Uri(Address, "api/v1/"), Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.Add("X-Setzerei", "1");
        if (options.Language.Length > 0) _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", options.Language);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"{Token(options.Program)}/{Token(options.Version ?? "0")} Setzerei.Client/{ApiVersion}");
        Library = new LibraryClient(this);
        Approval = new ApprovalClient(this);
        Printing = new PrintingClient(this);
        Watches = new WatchesClient(this);
    }

    /// <summary>Adresse des Servers, mit Schrägstrich am Ende.</summary>
    public Uri Address { get; }

    /// <summary>Ordner, Dateien, Fassungen, Auschecken, Änderungen.</summary>
    public LibraryClient Library { get; }

    /// <summary>Freigabestand und Schrittwechsel.</summary>
    public ApprovalClient Approval { get; }

    /// <summary>Drucker, Druck und Vorschau mit Werten.</summary>
    public PrintingClient Printing { get; }

    /// <summary>Beobachtete Dateien und Ordner der Person.</summary>
    public WatchesClient Watches { get; }

    // ---- Verträglichkeit und Anmeldung ----

    /// <summary>Fragt ohne Anmeldung, ob Programm und Server zusammenpassen und was der Server kann.</summary>
    public Task<ServerCompatibility> CompatibilityAsync(CancellationToken ct = default) =>
        GetAsync<ServerCompatibility>(Query("client/compatibility", ("program", _options.Program), ("version", _options.Version), ("api", ApiVersion)), ct, anonymous: true);

    /// <summary>Wie <see cref="CompatibilityAsync"/>, wirft aber <see cref="IncompatibleServerException"/>, wenn es nicht passt.</summary>
    public async Task<ServerCompatibility> RequireCompatibleAsync(CancellationToken ct = default)
    {
        var answer = await CompatibilityAsync(ct).ConfigureAwait(false);
        return answer.Fit == ClientFit.Ok ? answer : throw new IncompatibleServerException(answer);
    }

    /// <summary>Es liegt eine Anmeldung vor. Ob der Server sie noch annimmt, zeigt erst <see cref="SessionAsync"/>.</summary>
    public async Task<bool> HasSignInAsync(CancellationToken ct = default) => _options.ApiKey is not null || (_tokens ??= await _store.LoadAsync(ct).ConfigureAwait(false)) is not null;

    /// <summary>
    /// Meldet das Gerät mit dem Konto einer Person an. Das Programm sieht ihr Kennwort nie: Es zeigt den Code und öffnet die Seite im Browser,
    /// dort bestätigt sie. Kommt zurück, sobald sie bestätigt hat.
    /// </summary>
    /// <param name="show">
    /// Zeigt den Code und öffnet <see cref="SignInPrompt.Link"/> im Browser; bei <see cref="SignInPrompt.OtherHost"/> erst, wenn die Person
    /// die Adresse gesehen und zugestimmt hat. Wer zurückkommt, bevor bestätigt ist, wartet weiter.
    /// </param>
    /// <param name="ct">Bricht das Warten ab.</param>
    /// <returns>Angemeldete Person.</returns>
    /// <exception cref="SetzereiException">
    /// <see cref="SetzereiErrors.ProgramDenied"/>, <see cref="SetzereiErrors.ProgramExpired"/> oder <see cref="SetzereiErrors.SignInAddress"/>.
    /// </exception>
    public async Task<PrincipalRef?> SignInAsync(Func<SignInPrompt, Task> show, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (_options.ApiKey is not null) throw new InvalidOperationException("This client uses an API key.");
        var started = await SendAsync<SignInStarted>(HttpMethod.Post, "client/sign-in", new { program = _options.Program, version = _options.Version, device = _options.Device }, ct, anonymous: true).ConfigureAwait(false);
        // Dort gibt die Person ihr Kennwort ein: verschlüsselt, außer auf demselben Rechner, und beide Angaben müssen dieselbe Seite meinen.
        if (!Uri.TryCreate(started.VerificationUrl, UriKind.Absolute, out var page) || !Uri.TryCreate(started.VerificationUrlComplete, UriKind.Absolute, out var link)
            || !Safe(page) || !Safe(link) || Uri.Compare(page, link, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new SetzereiException(HttpStatusCode.BadGateway, SetzereiErrors.SignInAddress, "client.signInAddress", "The server sent no valid address for the browser. Its address in the settings must begin with https://.");
        }
        var other = !(link.IsLoopback && Address.IsLoopback) && !string.Equals(link.IdnHost, Address.IdnHost, StringComparison.OrdinalIgnoreCase);
        await show(new SignInPrompt(started.UserCode, page, link, _options.Time.GetUtcNow() + TimeSpan.FromSeconds(started.ExpiresIn), other)).ConfigureAwait(false);
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(started.Interval, 1, 60)), _options.Time, ct).ConfigureAwait(false);
            TokenAnswer answer;
            try
            {
                answer = await SendAsync<TokenAnswer>(HttpMethod.Post, "client/token", new { deviceCode = started.DeviceCode }, ct, anonymous: true).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                continue; // Der Code gilt weiter; ist er abgelaufen, sagt es der Server.
            }
            catch (SetzereiException ex) when (ex.Status is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
            {
                await Task.Delay(ex.RetryAfter ?? TimeSpan.FromSeconds(5), _options.Time, ct).ConfigureAwait(false);
                continue;
            }
            if (answer.AccessToken is null) continue;
            await _signIn.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return (await KeepAsync(answer, ct).ConfigureAwait(false)).User;
            }
            finally
            {
                _signIn.Release();
            }
        }
    }

    private bool Safe(Uri address) =>
        (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && (address.IsLoopback || _options.AllowInsecure)) && address.UserInfo.Length == 0;

    /// <summary>
    /// Vergisst die Anmeldung und sagt es dann dem Server. Hier gilt sie sofort nicht mehr, auch wenn der Server nicht antwortet oder
    /// <paramref name="ct"/> das Warten auf ihn beendet.
    /// </summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        SetzereiTokens? known = null;
        try
        {
            if (_options.ApiKey is not null || !await HasSignInAsync(ct).ConfigureAwait(false)) return;
            known = _tokens;
            await _store.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            await SendAsync(HttpMethod.Delete, "client/session", null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SetzereiException or HttpRequestException)
        {
            // Die Person kann den Zugang in der Setzerei weiterhin entziehen.
        }
        finally
        {
            // Für die Nachricht wurde vielleicht der Schlüssel erneuert und wieder abgelegt.
            if (known is null || !ReferenceEquals(_tokens, known)) await _store.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            _tokens = null;
        }
    }

    /// <summary>Wer angemeldet ist, seine Rechte, Versionen und die Regeln der Ablage.</summary>
    public Task<ClientSession> SessionAsync(CancellationToken ct = default) => GetAsync<ClientSession>("client/session", ct);

    /// <summary>
    /// Sätze zu Gründen, die in Antworten nur als Schlüssel stehen, etwa was dem Auschecken im Weg steht (<see cref="FileDetail.Actions"/>)
    /// oder warum ein Auftrag wartet (<see cref="PrintJob.Error"/>).
    /// </summary>
    public async Task<IReadOnlyList<string>> DescribeAsync(IEnumerable<ErrorInfo> reasons, CancellationToken ct = default)
    {
        var items = reasons.Select(r => new { r.Key, r.Args }).ToList();
        return items.Count == 0 ? [] : (await SendAsync<ItemList<string>>(HttpMethod.Post, "client/texts", new { items }, ct).ConfigureAwait(false)).Items;
    }

    /// <summary>Satz zu einem Grund; siehe <see cref="DescribeAsync(IEnumerable{ErrorInfo}, CancellationToken)"/>.</summary>
    public async Task<string> DescribeAsync(ErrorInfo reason, CancellationToken ct = default) => (await DescribeAsync([reason], ct).ConfigureAwait(false))[0];

    /// <summary>Seite einer Datei im Browser, für alles, was nur dort geht.</summary>
    public Uri PageOf(FileItem file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new Uri(Address, $"#/vorlagen/datei/{Part(file.Id)}");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _http.Dispose();
        _signIn.Dispose();
    }

    // ---- Anfragen ----

    internal Task<T> GetAsync<T>(string path, CancellationToken ct, bool anonymous = false) => SendAsync<T>(HttpMethod.Get, path, null, ct, anonymous);

    internal async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct, bool anonymous = false, IReadOnlyList<(string Name, string Value)>? headers = null, TimeSpan? longer = null)
    {
        using var answer = await ExchangeAsync(method, path, body, ct, anonymous, headers, longer).ConfigureAwait(false);
        try
        {
            return await answer.Content.ReadFromJsonAsync<T>(Json.Options, ct).ConfigureAwait(false) ?? throw new JsonException("Empty answer.");
        }
        catch (JsonException ex)
        {
            throw new SetzereiException(answer.StatusCode, "", "", "The answer of the server cannot be read.", ex);
        }
    }

    internal async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, IReadOnlyList<(string Name, string Value)>? headers = null) =>
        (await ExchangeAsync(method, path, body, ct, headers: headers).ConfigureAwait(false)).Dispose();

    internal async Task<byte[]> BytesAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var answer = await ExchangeAsync(method, path, body, ct).ConfigureAwait(false);
        return await answer.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Schickt eine Anfrage und liefert die ganze Antwort. Ein abgelaufener Schlüssel wird vorher erneuert; lehnt der Server ihn ab, einmal
    /// danach. Sonst wird nichts von selbst wiederholt.
    /// </summary>
    /// <param name="method">Verfahren.</param>
    /// <param name="path">Pfad hinter <c>/api/v1/</c> mit Angaben.</param>
    /// <param name="body">Bytes, sonst wird es JSON; <c>null</c> = kein Rumpf.</param>
    /// <param name="ct">Abbruch.</param>
    /// <param name="anonymous">Ohne Anmeldung.</param>
    /// <param name="headers">Weitere Kopfzeilen.</param>
    /// <param name="longer">So lange darf der Server zusätzlich warten.</param>
    internal async Task<HttpResponseMessage> ExchangeAsync(
        HttpMethod method, string path, object? body, CancellationToken ct, bool anonymous = false, IReadOnlyList<(string Name, string Value)>? headers = null, TimeSpan? longer = null)
    {
        var key = anonymous ? null : await KeyAsync(null, ct).ConfigureAwait(false);
        for (var again = false; ; again = true)
        {
            using var request = new HttpRequestMessage(method, path);
            if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            foreach (var (name, value) in headers ?? []) request.Headers.TryAddWithoutValidation(name, value);
            if (body is byte[] bytes)
            {
                request.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
            }
            else if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType(), options: Json.Options);
            }
            var response = await TransferAsync(request, (longer ?? TimeSpan.Zero) + _options.Timeout, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotModified) return response;
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && key is not null && _options.ApiKey is null && !again)
                {
                    key = await KeyAsync(key, ct).ConfigureAwait(false);
                    continue;
                }
                throw await ErrorAsync(response, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<HttpResponseMessage> TransferAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("The server did not answer in time.", new TimeoutException(null, ex));
        }
        catch (IOException ex)
        {
            throw new HttpRequestException("The connection to the server broke.", ex);
        }
    }

    /// <summary>Gültiger Schlüssel. <paramref name="refused"/> ist einer, den der Server eben abgelehnt hat.</summary>
    private async Task<string> KeyAsync(string? refused, CancellationToken ct)
    {
        if (_options.ApiKey is { } apiKey) return apiKey;
        if (_tokens is { } known && Usable(known, refused)) return known.AccessToken;
        await _signIn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tokens is { } renewed && Usable(renewed, refused)) return renewed.AccessToken; // ein anderer Thread war schneller
            var stored = await _store.LoadAsync(ct).ConfigureAwait(false);
            if (stored is not null && Usable(stored, refused)) return (_tokens = stored).AccessToken; // oder ein anderer Prozess
            if ((stored ?? _tokens) is not { } old) throw new SignInRequiredException("Nobody is signed in.");
            try
            {
                var answer = await SendAsync<TokenAnswer>(HttpMethod.Post, "client/refresh", new { refreshToken = old.RefreshToken }, ct, anonymous: true).ConfigureAwait(false);
                // Der alte Schlüssel ist verbraucht: Der neue muss liegen, auch wenn der Aufrufer jetzt abbricht.
                return (await KeepAsync(answer, CancellationToken.None).ConfigureAwait(false)).AccessToken;
            }
            catch (SetzereiException ex) when (ex.Status == HttpStatusCode.Unauthorized)
            {
                _tokens = null;
                await _store.ClearAsync(CancellationToken.None).ConfigureAwait(false);
                throw new SignInRequiredException(ex.Message, ex.Code, ex);
            }
        }
        finally
        {
            _signIn.Release();
        }
    }

    private bool Usable(SetzereiTokens tokens, string? refused) => tokens.AccessToken != refused && tokens.ExpiresAt - _options.Time.GetUtcNow() > Early;

    private async Task<SetzereiTokens> KeepAsync(TokenAnswer answer, CancellationToken ct)
    {
        var tokens = new SetzereiTokens(answer.AccessToken!, _options.Time.GetUtcNow() + TimeSpan.FromSeconds(answer.ExpiresIn ?? 0), answer.RefreshToken!, answer.User);
        _tokens = tokens;
        await _store.SaveAsync(tokens, ct).ConfigureAwait(false);
        return tokens;
    }

    private static async Task<SetzereiException> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ErrorDetail? error = null;
        try
        {
            error = JsonSerializer.Deserialize<ErrorBody>(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), Json.Options)?.Error;
        }
        catch (JsonException)
        {
            // Ein Proxy davor antwortet mit einer Seite.
        }
        var wait = response.Headers.RetryAfter?.Delta;
        if (error is not { Code: { } code, Key: { } key })
        {
            var moved = (int)response.StatusCode is >= 300 and < 400 ? $" The server points to {response.Headers.Location}; use that address." : "";
            return new SetzereiException(response.StatusCode, "", "", $"Unexpected answer of the server: HTTP {(int)response.StatusCode}.{moved}") { RetryAfter = wait };
        }
        var message = error.Message ?? key;
        var reasons = error.Fields?.SelectMany(f => f.Value.Select(e => $"{f.Key}: {e.Message ?? e.Key}")).ToList() ?? [];
        if (reasons.Count > 0) message += " " + string.Join(" ", reasons);
        return new SetzereiException(response.StatusCode, code, key, message)
        {
            Args = error.Args ?? new Dictionary<string, JsonElement>(), Fields = error.Fields ?? new Dictionary<string, IReadOnlyList<SetzereiFieldError>>(), RequestId = error.RequestId, RetryAfter = wait,
        };
    }

    /// <summary>Pfad mit Angaben; leere bleiben weg.</summary>
    internal static string Query(string path, params IEnumerable<(string Name, object? Value)> values)
    {
        var parts = values.Where(v => v.Value is not null and not "" and not false)
            .Select(v => $"{v.Name}={Uri.EscapeDataString(v.Value is true ? "true" : Convert.ToString(v.Value, CultureInfo.InvariantCulture)!)}").ToList();
        return parts.Count == 0 ? path : $"{path}?{string.Join('&', parts)}";
    }

    internal static string Part(string id, [CallerArgumentExpression(nameof(id))] string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id, name);
        return Uri.EscapeDataString(id);
    }

    internal TimeProvider Time => _options.Time;

    /// <summary>Name für <c>User-Agent</c>; dort sind nur wenige Zeichen erlaubt.</summary>
    private static string Token(string text) => string.Concat(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-'));

    private sealed record SignInStarted(string DeviceCode, string UserCode, string VerificationUrl, string VerificationUrlComplete, int ExpiresIn, int Interval);

    private sealed record TokenAnswer(string Status, string? AccessToken, int? ExpiresIn, string? RefreshToken, PrincipalRef? User);

    private sealed record ErrorBody(ErrorDetail? Error);

    private sealed record ErrorDetail(string? Code, string? Key, string? Message, string? RequestId, IReadOnlyDictionary<string, JsonElement>? Args, IReadOnlyDictionary<string, IReadOnlyList<SetzereiFieldError>>? Fields);
}

/// <summary>Was die Person beim Anmelden sieht.</summary>
/// <param name="Code">Code zum Vergleichen, z. B. <c>BCDF-GHJK</c>.</param>
/// <param name="Page">Seite, auf der sie ihn von Hand eingeben kann, auch an einem anderen Gerät.</param>
/// <param name="Link">Dieselbe Seite mit dem Code; diese im Browser öffnen.</param>
/// <param name="ExpiresAt">So lange gilt der Code.</param>
/// <param name="OtherHost">
/// Die Seite liegt auf einem anderen Rechner als der Server, mit dem das Programm verbunden ist: nicht von selbst öffnen, sondern die Adresse
/// zeigen und fragen. Das ist in Ordnung, wenn der Server unter mehreren Namen zu erreichen ist.
/// </param>
public sealed record SignInPrompt(string Code, Uri Page, Uri Link, DateTimeOffset ExpiresAt, bool OtherHost);
