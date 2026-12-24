// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Plakette.Core.Extensibility;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Secrets;
using Setzerei.Client;

namespace Plakette.Services.Server;

/// <summary>
/// Die Anmeldung am Server bei den geheimen Werten: ein Eintrag je Server, den alle Fenster dieses Benutzers teilen. Jedes
/// Lesen fragt die Ablage neu. Meldet sich in einem anderen Fenster jemand anderes an, gilt die Anmeldung hier als beendet
/// (sonst liefen Dokumente der einen Person unter dem Namen der anderen).
/// </summary>
internal sealed class ServerTokenStore : ISetzereiTokenStore
{
    /// <summary>Modul bei den geheimen Werten.</summary>
    public const string Module = "setzerei";

    private readonly Func<IModuleSecretStore> _secrets;
    private readonly string _key;
    private readonly Lock _lock = new();
    private string? _userId;
    private bool _alreadyCleared;

    /// <summary>Anmeldung am Server <paramref name="address"/> in der Ablage <paramref name="secrets"/>.</summary>
    public ServerTokenStore(Func<IModuleSecretStore> secrets, Uri address)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(address);
        _secrets = secrets;
        _key = KeyFor(address);
    }

    /// <summary>Schlüssel des Eintrags: Name des Servers (damit er in der Liste der geheimen Werte erkennbar ist) und ein Kürzel der ganzen Adresse.</summary>
    internal static string KeyFor(Uri address)
    {
        var host = string.Concat(address.Authority.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' ? c : '-')).Trim('-', '.', ':');
        if (host.Length > 80) host = host[..80];
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri.ToLowerInvariant())));
        return (host.Length == 0 ? "server" : host) + "-" + hash[..8];
    }

    /// <inheritdoc/>
    public Task<SetzereiTokens?> LoadAsync(CancellationToken ct)
    {
        var tokens = Read();
        lock (_lock)
        {
            if (tokens is null) return Task.FromResult<SetzereiTokens?>(null);
            _userId ??= tokens.User?.Id;
            return Task.FromResult(tokens.User?.Id == _userId ? tokens : null);
        }
    }

    /// <inheritdoc/>
    public Task SaveAsync(SetzereiTokens tokens, CancellationToken ct)
    {
        lock (_lock)
        {
            _userId = tokens.User?.Id;
            _alreadyCleared = false;
        }
        // Beim Erneuern hat ServerMessageHandler unter der Sperre schon geschrieben
        if (Read() is not { } stored || stored.RefreshToken != tokens.RefreshToken) Write(tokens);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task ClearAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            // Nach einem abgelehnten Erneuern ist unter der Sperre schon aufgeräumt; was jetzt dort liegt, ist eine neue Anmeldung
            if (_alreadyCleared)
            {
                _alreadyCleared = false;
                return Task.CompletedTask;
            }
        }
        Remove();
        return Task.CompletedTask;
    }

    /// <summary>Der Eintrag, wie er jetzt in der Ablage steht; null ohne Anmeldung oder wenn er unlesbar ist.</summary>
    internal SetzereiTokens? Read()
    {
        try
        {
            using var value = _secrets().Get(Module, _key);
            var entry = value?.Use(text => JsonSerializer.Deserialize<Entry>(text));
            return entry is { Access.Length: > 0, Refresh.Length: > 0 }
                ? new SetzereiTokens(entry.Access, entry.Expires, entry.Refresh, new PrincipalRef(entry.UserId, entry.UserName, ActorKind.User)) : null;
        }
        catch (Exception ex) when (ex is JsonException or SecretStoreException)
        {
            Trace.TraceWarning($"Plakette: Anmeldung am Server nicht lesbar ({ex.GetType().Name})");
            return null;
        }
    }

    /// <summary>Schreibt den Eintrag.</summary>
    /// <exception cref="SecretStoreException">Die Ablage nimmt ihn nicht an.</exception>
    internal void Write(SetzereiTokens tokens)
    {
        var json = JsonSerializer.Serialize(new Entry(tokens.AccessToken, tokens.ExpiresAt, tokens.RefreshToken, tokens.User?.Id ?? "", tokens.User?.Name ?? "")).ToCharArray();
        try { _secrets().Set(Module, _key, json); }
        finally { Array.Clear(json); }
    }

    /// <summary>Löscht den Eintrag; ein Fehler der Ablage geht nur ins Protokoll (der Server hat den Zugang dann schon beendet).</summary>
    internal void Remove()
    {
        try { _secrets().Remove(Module, _key); }
        catch (SecretStoreException ex) { Trace.TraceWarning($"Plakette: Anmeldung am Server nicht gelöscht ({ex.GetType().Name})"); }
    }

    /// <summary>Der Server hat das Erneuern mit <paramref name="refreshToken"/> abgelehnt: den Eintrag löschen, wenn es noch derselbe ist.</summary>
    internal void Refused(string refreshToken)
    {
        if (Read()?.RefreshToken == refreshToken) Remove();
        lock (_lock) _alreadyCleared = true;
    }

    /// <summary>Gehört der Eintrag zu der Person, die hier angemeldet ist?</summary>
    internal bool IsSameUser(SetzereiTokens tokens)
    {
        lock (_lock) return _userId is null || tokens.User?.Id == _userId;
    }

    private sealed record Entry(string Access, DateTimeOffset Expires, string Refresh, string UserId, string UserName);
}

/// <summary>
/// Verbindung unter <see cref="SetzereiClient"/>: begrenzt die Größe jeder Antwort und sorgt dafür, dass von allen Fenstern
/// immer nur eines den Schlüssel erneuert. Der Schlüssel dafür gilt einmal; taucht ein verbrauchter noch einmal auf, beendet
/// der Server den Zugang. Wer die Sperre bekommt, liest zuerst die Ablage: Hat ein anderes Fenster schon erneuert, gilt dessen Ergebnis.
/// </summary>
internal sealed class ServerMessageHandler(ServerTokenStore store, string lockFile, HttpMessageHandler inner, TimeProvider? time = null) : DelegatingHandler(inner)
{
    /// <summary>Größte Antwort des Servers in Byte.</summary>
    public const long MaxResponseBytes = 128L * 1024 * 1024;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath.EndsWith("/client/refresh", StringComparison.Ordinal) == true)
            return await RefreshAsync(request, cancellationToken).ConfigureAwait(false);
        return await LimitedAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> LimitedAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await base.SendAsync(request, ct).ConfigureAwait(false);
        try
        {
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, ct).ConfigureAwait(false);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<HttpResponseMessage> RefreshAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var sent = JsonSerializer.Deserialize<RefreshRequest>(await request.Content!.ReadAsByteArrayAsync(ct).ConfigureAwait(false), JsonSerializerOptions.Web);
        using var others = await AsyncFileLock.AcquireAsync(lockFile, TimeSpan.FromSeconds(100), ct).ConfigureAwait(false);
        var stored = store.Read();
        if (stored is not null && !store.IsSameUser(stored))
        {
            // In einem anderen Fenster hat sich jemand anderes angemeldet
            store.Refused("");
            return Answer(HttpStatusCode.Unauthorized, new { error = new { code = SetzereiErrors.ProgramSignInRequired, key = "security.programSignInRequired" } });
        }
        var token = sent?.RefreshToken ?? "";
        if (stored is not null && stored.RefreshToken != token)
        {
            var left = stored.ExpiresAt - _time.GetUtcNow();
            if (left > TimeSpan.FromSeconds(90))
                return Answer(HttpStatusCode.OK, new
                {
                    status = "approved", accessToken = stored.AccessToken, expiresIn = (int)left.TotalSeconds, refreshToken = stored.RefreshToken,
                    user = new { id = stored.User?.Id, name = stored.User?.Name, kind = "user" },
                });
            token = stored.RefreshToken;
            request.Content = JsonContent.Create(new { refreshToken = token }, options: JsonSerializerOptions.Web);
        }
        // Ab hier nicht mehr abbrechen: Kommt die Antwort an, muss der neue Schlüssel in der Ablage liegen, bevor ein anderes Fenster fragt
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var response = await LimitedAsync(request, limit.Token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            try
            {
                // Als Bytes: Ein gelesener Strom wäre für den Client danach geschlossen
                var body = await response.Content.ReadAsByteArrayAsync(CancellationToken.None).ConfigureAwait(false);
                if (JsonSerializer.Deserialize<RefreshAnswer>(body, JsonSerializerOptions.Web) is { AccessToken: { } access, RefreshToken: { } refresh } answer)
                    store.Write(new SetzereiTokens(access, _time.GetUtcNow() + TimeSpan.FromSeconds(answer.ExpiresIn ?? 0), refresh,
                        answer.User is { } user ? new PrincipalRef(user.Id, user.Name ?? "", ActorKind.User) : stored?.User));
            }
            catch (Exception ex) when (ex is JsonException or SecretStoreException)
            {
                // Die Antwort prüft der Client; ohne Ablage gilt die Anmeldung noch in diesem Fenster
                Trace.TraceWarning($"Plakette: erneuerte Anmeldung nicht abgelegt ({ex.GetType().Name})");
            }
        }
        else if (response.StatusCode == HttpStatusCode.Unauthorized) store.Refused(token);
        return response;
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, object body) => new(status) { Content = JsonContent.Create(body, body.GetType(), options: JsonSerializerOptions.Web) };

    private sealed record RefreshRequest(string? RefreshToken);

    private sealed record RefreshAnswer(string? AccessToken, int? ExpiresIn, string? RefreshToken, RefreshUser? User);

    private sealed record RefreshUser(string? Id, string? Name);
}

/// <summary>Sperrdatei zwischen Prozessen (<see cref="FileLock"/>), auf die gewartet wird, ohne einen Thread zu belegen.</summary>
internal static class AsyncFileLock
{
    /// <summary>Wartet bis <paramref name="timeout"/> auf die Sperre neben <paramref name="file"/>.</summary>
    /// <exception cref="IOException">Sperre nicht bekommen.</exception>
    public static async Task<IDisposable> AcquireAsync(string file, TimeSpan timeout, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try { return Core.Settings.FileLock.Acquire(file, TimeSpan.Zero); }
            catch (Exception ex) when ((ex is IOException || (ex is UnauthorizedAccessException && OperatingSystem.IsWindows() && stopwatch.Elapsed < TimeSpan.FromSeconds(2))) && stopwatch.Elapsed < timeout)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }
}
