// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Platform;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.Core.Production;

/// <summary>Womit die Druck-API arbeitet.</summary>
public sealed record PrintApiOptions
{
    /// <summary>Die Einstellungen der API (Bindung, Port, Hash des Tokens, Vorlagen, Drucker).</summary>
    public PrintApiSettings Api { get; init; } = new();

    /// <summary>Die geltenden Einstellungen (Drucker, Ordner der Etiketten, abgeschaltete Funktionen).</summary>
    public Func<PlaketteSettings> Settings { get; init; } = () => new PlaketteSettings();

    /// <summary>Uhr.</summary>
    public IClock Clock { get; init; } = SystemClock.Instance;

    /// <summary>Plattform für System-Warteschlangen.</summary>
    public Func<IPlatform> Platform { get; init; } = () => PlakettePlatform.Current;

    /// <summary>Version für <c>/status</c>.</summary>
    public string Version { get; init; } = "";

    /// <summary>Nur Tests: Port 0 = freien Port wählen (dann steht er in <see cref="PrintApiServer.Port"/>).</summary>
    public int? PortOverride { get; init; }

    /// <summary>Zertifikat für HTTPS; null = aus <see cref="PrintApiSettings"/> laden (Tests setzen es direkt).</summary>
    public X509Certificate2? Certificate { get; init; }

    /// <summary>
    /// Nur Tests: hört im LAN-Modus auf der Loopback-Adresse statt auf allen Netzwerkkarten. So prüfen Tests den
    /// LAN-Modus, ohne einen Port im Netz zu öffnen (keine Firewall-Abfrage für den Testprozess).
    /// </summary>
    internal bool LanOnLoopback { get; init; }
}

/// <summary>
/// Lokale Druck-API (Kapitel 14 IC-638, IC-640, IC-641, IC-689, IC-715): ein kleiner HTTP-Dienst mit JSON, nur nach
/// Einschalten, nur für diesen Rechner bzw. private Netze, jede Anfrage mit <c>Authorization: Bearer &lt;Token&gt;</c>.
/// </summary>
/// <remarks>
/// <para>Endpunkte (alle unter <c>/api/v1</c>): <c>GET status</c> (Version, Nur-lesen, Freigabesperre, Drucker),
/// <c>GET templates</c> (Vorlagen im Vorlagenordner mit Freigabe), <c>GET templates/&lt;name&gt;</c> (Variablen einer
/// Vorlage), <c>POST print</c> (ein Auftrag bzw. eine Liste wie bei JSON-Auftragsdateien), <c>POST zpl</c> (das ZPL eines
/// Auftrags, ohne zu drucken).</para>
/// <para>Bewusst klein: HTTP/1.1 ohne Keep-Alive und ohne Chunked-Encoding, Kopf höchstens 16 KiB, Inhalt höchstens 4 MiB,
/// 15 Sekunden zum Lesen der Anfrage, höchstens 8 Verbindungen gleichzeitig; Aufträge laufen nacheinander. Keine Antwort für
/// Webseiten anderer Herkunft (kein CORS). Nichts geht nach außen: der Dienst antwortet nur.</para>
/// <para>SEC-011: Die Frist gilt nur für das Lesen der Anfrage. Wartet ein Auftrag länger als <see cref="QueueTimeout"/> auf
/// den vorigen, kommt 503 – vor dem Senden. Hat das Senden begonnen, läuft der Auftrag zu Ende (kein Abbruch durch Frist
/// oder Stopp); <see cref="StopAsync"/> wartet auf laufende Anfragen. Jede Antwort trägt <c>X-Request-Id</c>.</para>
/// <para>SEC-012: Mit Zertifikat spricht der Dienst nur HTTPS (TLS 1.2/1.3). Im LAN ohne Zertifikat startet er nur, wenn
/// <see cref="PrintApiSettings.AllowUnencryptedLan"/> das ausdrücklich erlaubt – dann mit Warnung (<see cref="Warning"/>):
/// Token und Daten gehen im Klartext durchs Netz. <see cref="PrintApiSettings.AllowedClients"/> begrenzt die Absender.</para>
/// <para>SEC-036: Ohne eingestellten Vorlagenordner startet der Dienst nicht.</para>
/// </remarks>
public sealed class PrintApiServer : IAsyncDisposable
{
    /// <summary>Größter Kopf einer Anfrage.</summary>
    public const int MaxHeaderBytes = 16 * 1024;

    /// <summary>Größter Inhalt einer Anfrage.</summary>
    public const int MaxBodyBytes = 4 * 1024 * 1024;

    /// <summary>Zeit zum Lesen einer Anfrage (und zum Schreiben der Antwort).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Wie lange ein Auftrag höchstens auf den vorigen wartet, bevor er mit 503 abgelehnt wird (vor dem Senden).</summary>
    public static readonly TimeSpan QueueTimeout = TimeSpan.FromSeconds(120);

    private const int MaxConnections = 8;
    private readonly ConcurrentDictionary<Task, byte> _active = new();
    private X509Certificate2? _certificate;
    private readonly PrintApiOptions _options;
    private readonly SemaphoreSlim _connections = new(MaxConnections, MaxConnections);
    private readonly SemaphoreSlim _printing = new(1, 1);
    private readonly List<TcpListener> _listeners = [];
    private readonly List<Task> _loops = [];
    private CancellationTokenSource? _stop;
    private volatile bool _broken;

    /// <summary>Mit den Optionen (der Dienst startet erst mit <see cref="Start"/>).</summary>
    public PrintApiServer(PrintApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options with { Api = PrintApiSettings.Normalize(options.Api) };
    }

    /// <summary>Läuft der Dienst? Nimmt er unerwartet keine Verbindungen mehr an, ist das false (ohne <see cref="StopAsync"/>).</summary>
    public bool Running => _stop is not null && !_broken;

    /// <summary>Der Port, an dem der Dienst hört (nach <see cref="Start"/>).</summary>
    public int Port { get; private set; }

    /// <summary>Wer zugreifen darf.</summary>
    public ApiBinding Binding => _options.Api.Binding;

    /// <summary>Spricht der Dienst HTTPS?</summary>
    public bool Encrypted => _certificate is not null;

    /// <summary>Warnung zum Betrieb (LAN ohne Verschlüsselung); null = keine.</summary>
    public string? Warning { get; private set; }

    /// <summary>Nur Tests: läuft nach dem Festlegen auf den Druck, vor dem Senden (simuliert einen langsamen Auftrag).</summary>
    internal Func<CancellationToken, Task>? BeforePrint { get; set; }

    /// <summary>Nur Tests: Frist zum Lesen der Anfrage (sonst <see cref="RequestTimeout"/>).</summary>
    internal TimeSpan ReadTimeout { get; set; } = RequestTimeout;

    /// <summary>Nur Tests: die offenen Ports.</summary>
    internal IReadOnlyList<TcpListener> Listeners => _listeners;

    /// <summary>
    /// Beginnt zu hören: localhost auf 127.0.0.1 und ::1, LAN auf allen Adressen (fremde Netze werden abgewiesen).
    /// </summary>
    /// <exception cref="ProductionException">Port belegt oder kein Token eingerichtet (übersetzt).</exception>
    public void Start()
    {
        if (_stop is not null) return;
        if (!ApiToken.IsHash(_options.Api.TokenHash)) throw new ProductionException(ProductionStrings.Production_Api_NoToken);
        // SEC-036: nie den ganzen Ordner „Dokumente“ anbieten
        if (_options.Api.TemplateFolder.Length == 0) throw new ProductionException(ProductionStrings.Production_Api_NoTemplateFolder);
        foreach (var client in _options.Api.AllowedClientList)
            if (!TryParseNetwork(client, out _, out _)) throw new ProductionException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_ClientInvalid, client));
        // SEC-012: HTTPS mit Zertifikat; LAN ohne Zertifikat nur ausdrücklich erlaubt
        _certificate = _options.Certificate ?? LoadCertificate(_options.Api);
        Warning = null;
        if (_certificate is null && _options.Api.Binding == ApiBinding.Lan)
        {
            if (!_options.Api.AllowUnencryptedLan) throw new ProductionException(ProductionStrings.Production_Api_LanNeedsTls);
            Warning = ProductionStrings.Production_Api_LanUnencrypted;
            Trace.TraceWarning("Plakette: Druck-API im LAN ohne Verschlüsselung (Token im Klartext)");
        }
        int port = _options.PortOverride ?? _options.Api.Port;
        var addresses = _options.Api.Binding == ApiBinding.Lan
            ? new[] { _options.LanOnLoopback ? IPAddress.Loopback : IPAddress.IPv6Any }
            : Socket.OSSupportsIPv6 ? new[] { IPAddress.Loopback, IPAddress.IPv6Loopback } : new[] { IPAddress.Loopback };
        try
        {
            foreach (var address in addresses)
            {
                var listener = new TcpListener(address, port);
                if (address.Equals(IPAddress.IPv6Any)) listener.Server.DualMode = true;
                listener.Start(32);
                _listeners.Add(listener);
                // Mit Port 0 hören alle Adressen auf demselben, zuerst vergebenen Port
                port = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
        }
        catch (SocketException ex)
        {
            foreach (var listener in _listeners) listener.Stop();
            _listeners.Clear();
            throw new ProductionException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_PortBusy, port, ex.Message), ex);
        }
        Port = port;
        _stop = new CancellationTokenSource();
        _broken = false;
        var token = _stop.Token;
        foreach (var listener in _listeners) _loops.Add(Task.Run(() => ListenAsync(listener, token), CancellationToken.None));
        string started = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_Started, Port, Binding == ApiBinding.Lan ? ProductionStrings.Production_Api_BindingLan : ProductionStrings.Production_Api_BindingLocal);
        ProductionMonitor.Current?.RecordAutomation(ProductionSource.Api, "api", Warning is null ? started : started + " " + Warning, Warning is null);
    }

    /// <summary>Lädt das Zertifikat aus den Einstellungen (Fingerabdruck im Zertifikatsspeicher bzw. PFX-/PEM-Datei); null = keins eingestellt.</summary>
    /// <exception cref="ProductionException">Eingestellt, aber nicht ladbar oder ohne privaten Schlüssel.</exception>
    internal static X509Certificate2? LoadCertificate(PrintApiSettings api)
    {
        ArgumentNullException.ThrowIfNull(api);
        string source = api.CertificateThumbprint.Length > 0 ? api.CertificateThumbprint : api.CertificateFile;
        if (source.Length == 0) return null;
        try
        {
            X509Certificate2? certificate = null;
            if (api.CertificateThumbprint.Length > 0)
            {
                foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
                {
                    using var store = new X509Store(StoreName.My, location);
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    var found = store.Certificates.Find(X509FindType.FindByThumbprint, api.CertificateThumbprint.Replace(" ", "", StringComparison.Ordinal), validOnly: false);
                    if (found.Count > 0) { certificate = found[0]; break; }
                }
            }
            else if (Path.GetExtension(api.CertificateFile).ToLowerInvariant() is ".pfx" or ".p12")
            {
                certificate = X509CertificateLoader.LoadPkcs12FromFile(api.CertificateFile, null);
            }
            else
            {
                using var pem = X509Certificate2.CreateFromPemFile(api.CertificateFile, api.CertificateKeyFile.Length > 0 ? api.CertificateKeyFile : null);
                // Unter Windows braucht SslStream einen Schlüssel, der nicht nur im Speicher liegt
                certificate = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
            }
            if (certificate is null || !certificate.HasPrivateKey)
                throw new ProductionException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_CertificateInvalid, source));
            return certificate;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ProductionException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_CertificateInvalid, source), ex);
        }
    }

    /// <summary>Hört auf und wartet auf laufende Anfragen (ein Auftrag, der schon sendet, läuft zu Ende).</summary>
    public async Task StopAsync()
    {
        if (_stop is null) return;
        _stop.Cancel();
        foreach (var listener in _listeners) listener.Stop();
        try { await Task.WhenAll(_loops).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        // SEC-011: laufende Anfragen abwarten
        try { await Task.WhenAll(_active.Keys.ToArray()).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Trace.TraceWarning($"Plakette: Anfrage beim Stopp der Druck-API gescheitert: {ex.GetType().Name}"); }
        _listeners.Clear();
        _loops.Clear();
        _stop.Dispose();
        _stop = null;
        ProductionMonitor.Current?.RecordAutomation(ProductionSource.Api, "api", ProductionStrings.Production_Api_Stopped, true);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>
    /// Darf <paramref name="remote"/> zugreifen? localhost nur Schleife, LAN dazu private Netze (RFC 1918, ULA, link-local);
    /// mit <paramref name="allowedClients"/> (Adressen bzw. Netze „10.1.0.0/16“) im LAN nur diese.
    /// </summary>
    public static bool IsAllowed(IPAddress remote, ApiBinding binding, IReadOnlyList<string> allowedClients)
    {
        ArgumentNullException.ThrowIfNull(remote);
        ArgumentNullException.ThrowIfNull(allowedClients);
        if (!IsAllowed(remote, binding)) return false;
        var address = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        if (IPAddress.IsLoopback(address) || allowedClients.Count == 0) return true;
        foreach (var client in allowedClients)
            if (TryParseNetwork(client, out var network, out int bits) && InNetwork(address, network, bits)) return true;
        return false;
    }

    /// <summary>„192.168.1.5“, „10.0.0.0/8“, „fd00::/8“ → Netz und Präfixlänge.</summary>
    internal static bool TryParseNetwork(string text, out IPAddress network, out int bits)
    {
        network = IPAddress.None;
        bits = 0;
        var t = text.Trim();
        int slash = t.IndexOf('/', StringComparison.Ordinal);
        if (!IPAddress.TryParse(slash < 0 ? t : t[..slash], out var address)) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        int max = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        bits = max;
        if (slash >= 0 && (!int.TryParse(t[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out bits) || bits < 0 || bits > max)) return false;
        network = address;
        return true;
    }

    private static bool InNetwork(IPAddress address, IPAddress network, int bits)
    {
        if (address.AddressFamily != network.AddressFamily) return false;
        var a = address.GetAddressBytes();
        var n = network.GetAddressBytes();
        for (int i = 0; i < a.Length && bits > 0; i++, bits -= 8)
        {
            int mask = bits >= 8 ? 0xFF : (0xFF << (8 - bits)) & 0xFF;
            if ((a[i] & mask) != (n[i] & mask)) return false;
        }
        return true;
    }

    /// <summary>Darf <paramref name="remote"/> zugreifen? localhost nur Schleife, LAN dazu private Netze (RFC 1918, ULA, link-local).</summary>
    public static bool IsAllowed(IPAddress remote, ApiBinding binding)
    {
        ArgumentNullException.ThrowIfNull(remote);
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (IPAddress.IsLoopback(remote)) return true;
        if (binding != ApiBinding.Lan) return false;
        if (remote.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = remote.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }
        if (remote.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = remote.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC || remote.IsIPv6LinkLocal;
        }
        return false;
    }

    /// <summary>Nimmt Verbindungen an, bis der Dienst stoppt. Endet das aus einem anderen Grund, gilt er nicht mehr als laufend.</summary>
    private async Task ListenAsync(TcpListener listener, CancellationToken ct)
    {
        try { await AcceptAsync(listener, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested) Trace.TraceError($"Plakette: Druck-API nimmt keine Verbindungen mehr an: {ex.GetType().Name} {ex.Message}");
        }
        if (ct.IsCancellationRequested) return;
        _broken = true;
        // Port schließen: Anfragen scheitern dann sofort, statt in der Warteschlange zu verhungern
        listener.Stop();
        ProductionMonitor.Current?.RecordAutomation(ProductionSource.Api, "api", ProductionStrings.Production_Api_Stopped, false);
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        bool failing = false;
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                failing = false;
            }
            catch (SocketException ex) when (!ct.IsCancellationRequested)
            {
                // Ein Absender, der seinen Verbindungsaufbau zurücksetzt, beendet unter Windows das Annehmen mit einem Fehler –
                // das betrifft nur ihn. Nur der erste Fehler einer Folge steht im Trace.
                if (!failing) Trace.TraceWarning($"Plakette: Druck-API, Verbindung nicht angenommen: {ex.SocketErrorCode}");
                failing = true;
                // Andere Fehler (etwa keine freien Sockets) nicht in schneller Schleife wiederholen
                if (ex.SocketErrorCode is not (SocketError.ConnectionReset or SocketError.ConnectionAborted)) await Task.Delay(50, ct).ConfigureAwait(false);
                continue;
            }
            if (!await _connections.WaitAsync(0, ct).ConfigureAwait(false))
            {
                client.Dispose();
                continue;
            }
            var task = Task.Run(async () =>
            {
                try { await ServeAsync(client, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Plakette: Anfrage an die Druck-API gescheitert: {ex.GetType().Name} {ex.Message}");
                }
                finally
                {
                    client.Dispose();
                    _connections.Release();
                }
            }, CancellationToken.None);
            _active.TryAdd(task, 0);
            _ = task.ContinueWith(t => _active.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        string id = ProductionLog.NewId()[..12];
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        var local = (IPEndPoint)client.Client.LocalEndPoint!;
        Stream stream = client.GetStream();
        if (!IsAllowed(remote.Address, Binding, _options.Api.AllowedClientList))
        {
            await TryWriteAsync(stream, ApiResponse.Error(403, ProductionStrings.Production_Api_Forbidden), id).ConfigureAwait(false);
            return;
        }
        // Lesen der Anfrage (samt TLS-Handschlag) mit Frist; die Frist gilt nicht für das Drucken
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(stop);
        reading.CancelAfter(ReadTimeout);
        SslStream? tls = null;
        try
        {
            if (_certificate is { } certificate)
            {
                tls = new SslStream(stream, leaveInnerStreamOpen: false);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificateRequired = false,
                }, reading.Token).ConfigureAwait(false);
                stream = tls;
            }
            ApiResponse response;
            ApiRequest? request;
            try
            {
                request = await ApiRequest.ReadAsync(stream, reading.Token).ConfigureAwait(false);
            }
            catch (ApiRequestException ex)
            {
                await TryWriteAsync(stream, ApiResponse.Error(ex.Status, ex.Message), id).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (request is null) return;
            try
            {
                response = await HandleAsync(request, remote.Address, local.Port, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // Stopp vor dem Senden: nichts gedruckt
                response = ApiResponse.Error(503, ProductionStrings.Production_Api_Stopping);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // SEC-011: nie die Verbindung ohne Antwort abbauen
                Trace.TraceError($"Plakette: Druck-API, Anfrage {id}: {ex}");
                response = ApiResponse.Error(500, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_Internal, id));
            }
            await TryWriteAsync(stream, response, id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException)
        {
            Trace.TraceWarning($"Plakette: Druck-API, Verbindung {id}: {ex.GetType().Name}");
        }
        finally
        {
            if (tls is not null) await tls.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task TryWriteAsync(Stream stream, ApiResponse response, string id)
    {
        using var writing = new CancellationTokenSource(RequestTimeout);
        try { await (response with { RequestId = id }).WriteAsync(stream, writing.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>Beantwortet eine Anfrage (ohne Netz; Tests rufen es direkt).</summary>
    internal async Task<ApiResponse> HandleAsync(ApiRequest request, IPAddress remote, int localPort, CancellationToken ct)
    {
        if (!ApiToken.Matches(request.BearerToken, _options.Api.TokenHash)) return ApiResponse.Error(401, ProductionStrings.Production_Api_Unauthorized);
        string path = request.Path.TrimEnd('/');
        const string prefix = "/api/v1";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return ApiResponse.Error(404, ProductionStrings.Production_Api_NotFound);
        path = path[prefix.Length..];
        try
        {
            return (request.Method, path) switch
            {
                ("GET", "/status") => Status(),
                ("GET", "/templates") => Templates(),
                ("GET", _) when path.StartsWith("/templates/", StringComparison.Ordinal) => Template(Uri.UnescapeDataString(path["/templates/".Length..])),
                ("POST", "/print") => await PrintAsync(request, remote, localPort, ct).ConfigureAwait(false),
                ("POST", "/zpl") => Zpl(request, remote, localPort, ct),
                (_, "/status" or "/templates" or "/print" or "/zpl") => ApiResponse.Error(405, ProductionStrings.Production_Api_Method),
                _ => ApiResponse.Error(404, ProductionStrings.Production_Api_NotFound),
            };
        }
        catch (CommandFileException ex)
        {
            return ApiResponse.Error(400, ex.Message);
        }
    }

    // SEC-036: nur der ausdrücklich eingestellte Ordner (Start lehnt einen leeren ab); ohne ihn ein Ordner, den es nicht gibt
    private string TemplateFolder() => _options.Api.TemplateFolder.Length > 0
        ? Path.GetFullPath(_options.Api.TemplateFolder)
        : Path.Combine(Path.GetTempPath(), "plakette-api-ohne-vorlagenordner-" + Guid.NewGuid().ToString("N"));

    private ApiResponse Status()
    {
        var settings = _options.Settings();
        var production = ProductionMonitor.Current?.Settings ?? new ProductionSettings();
        var printers = new JsonArray();
        foreach (var p in settings.Printers)
            printers.Add(new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["kind"] = p.Kind.ToString().ToLowerInvariant(), ["default"] = p.Id == settings.DefaultPrinterId });
        return ApiResponse.Json(200, new JsonObject
        {
            ["ok"] = true,
            ["version"] = _options.Version,
            ["readOnly"] = production.ReadOnly,
            ["approvalLock"] = production.ApprovalLock,
            ["printers"] = printers,
        });
    }

    private ApiResponse Templates()
    {
        string folder = TemplateFolder();
        var list = new JsonArray();
        if (Directory.Exists(folder))
        {
            var approvals = ProductionMonitor.Current?.Approvals;
            foreach (var file in Directory.EnumerateFiles(folder, "*" + LabelFile.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal).Take(1000))
            {
                var entry = new JsonObject { ["name"] = Path.GetRelativePath(folder, file).Replace('\\', '/') };
                if (approvals is not null)
                {
                    try
                    {
                        string hash = TemplateHash.OfFile(file);
                        entry["hash"] = hash;
                        entry["approved"] = approvals.IsApproved(hash);
                    }
                    catch (Exception ex) when (ex is LabelFileException or ProductionException)
                    {
                        entry["error"] = ex.Message;
                    }
                }
                list.Add(entry);
            }
        }
        return ApiResponse.Json(200, new JsonObject { ["ok"] = true, ["templates"] = list });
    }

    private ApiResponse Template(string name)
    {
        string folder = TemplateFolder();
        string full;
        try { full = Path.GetFullPath(Path.Combine(folder, name.EndsWith(LabelFile.Extension, StringComparison.OrdinalIgnoreCase) ? name : name + LabelFile.Extension)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return ApiResponse.Error(404, ProductionStrings.Production_Api_NotFound); }
        if (!JobRunner.Inside(full, folder) || !File.Exists(full)) return ApiResponse.Error(404, ProductionStrings.Production_Api_NotFound);
        Model.LabelDocument document;
        try { document = LabelFile.Load(full); }
        catch (LabelFileException ex) { return ApiResponse.Error(400, ex.Message); }
        var variables = new JsonArray();
        foreach (var variable in document.Variables)
        {
            if (variable is null) continue;
            var entry = new JsonObject { ["name"] = variable.Name, ["type"] = JsonNamingPolicy.CamelCase.ConvertName(variable.GetType().Name.Replace("Variable", "", StringComparison.Ordinal)) };
            if (variable is PromptVariable prompt)
            {
                entry["prompt"] = prompt.Prompt;
                entry["required"] = prompt.Required;
                entry["default"] = prompt.DefaultValue;
            }
            if (variable is CounterVariable { PromptForStart: true }) entry["start"] = true;
            variables.Add(entry);
        }
        return ApiResponse.Json(200, new JsonObject { ["ok"] = true, ["name"] = Path.GetRelativePath(folder, full).Replace('\\', '/'), ["variables"] = variables });
    }

    private JobRunner Runner(IPAddress remote, int localPort, string query) => new(new JobRunnerOptions
    {
        TemplateFolder = TemplateFolder(),
        DefaultPrinter = _options.Api.Printer.Length == 0 ? null : _options.Api.Printer,
        Settings = _options.Settings(),
        OutputFolder = null,
        Source = ProductionSource.Api,
        Trigger = "api",
        Values = new Dictionary<SpecialValue, string>
        {
            [SpecialValue.RemoteIp] = (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString(),
            [SpecialValue.Port] = localPort.ToString(CultureInfo.InvariantCulture),
            [SpecialValue.HttpQuery] = query,
        },
        Clock = _options.Clock,
        Platform = _options.Platform,
        // SEC-011: ein begonnenes Senden läuft zu Ende
        SendToCompletion = true,
    });

    private async Task<ApiResponse> PrintAsync(ApiRequest request, IPAddress remote, int localPort, CancellationToken ct)
    {
        var jobs = CommandFiles.ParseJson(request.BodyText());
        if (jobs.Count == 0) return ApiResponse.Error(400, ProductionStrings.Production_Hotfolder_NoJobs);
        // SEC-011: Warten auf den vorigen Auftrag mit eigener Frist – abgelehnt wird vor dem Senden
        if (!await _printing.WaitAsync(QueueTimeout, ct).ConfigureAwait(false))
            return ApiResponse.Error(503, ProductionStrings.Production_Api_Busy);
        IReadOnlyList<JobOutcome> outcomes;
        try
        {
            ct.ThrowIfCancellationRequested();
            // Ab hier kein Abbruch mehr: Stopp und Frist warten, bis die Aufträge gesendet sind
            if (BeforePrint is { } wait) await wait(CancellationToken.None).ConfigureAwait(false);
            outcomes = await Runner(remote, localPort, request.Query).RunAsync(jobs, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _printing.Release();
        }
        var results = new JsonArray();
        foreach (var outcome in outcomes)
            results.Add(new JsonObject { ["ok"] = outcome.Success, ["message"] = outcome.Message, ["labels"] = outcome.Labels });
        bool ok = outcomes.All(o => o.Success);
        return ApiResponse.Json(ok ? 200 : 422, new JsonObject { ["ok"] = ok, ["results"] = results });
    }

    private ApiResponse Zpl(ApiRequest request, IPAddress remote, int localPort, CancellationToken ct)
    {
        var jobs = CommandFiles.ParseJson(request.BodyText());
        if (jobs.Count != 1) return ApiResponse.Error(400, ProductionStrings.Production_Api_OneJob);
        var data = Runner(remote, localPort, request.Query).RenderZpl(jobs[0], ct);
        return new ApiResponse(200, "text/plain; charset=utf-8", data);
    }
}

/// <summary>Anfrage ungültig (HTTP-Status und übersetzte Meldung).</summary>
internal sealed class ApiRequestException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Eine HTTP-Anfrage (nur, was die Druck-API braucht).</summary>
internal sealed record ApiRequest(string Method, string Path, string Query, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    /// <summary>Das Token aus <c>Authorization: Bearer …</c>; null = keins.</summary>
    public string? BearerToken =>
        Headers.TryGetValue("authorization", out var value) && value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..].Trim() : null;

    /// <summary>
    /// Der Inhalt als Text, erkannt wie eine Auftragsdatei: JSON ist UTF-8, manche Sender schicken es aber als Latin-1 bzw.
    /// Windows-1252 (etwa Invoke-RestMethod in Windows PowerShell 5.1 ohne charset).
    /// </summary>
    public string BodyText() => CommandFiles.Decode(Body);

    /// <summary>Liest eine Anfrage; null = Verbindung ohne Anfrage geschlossen.</summary>
    /// <exception cref="ApiRequestException">Kopf zu groß, Zeile ungültig, Inhalt zu groß oder ohne Länge.</exception>
    public static async Task<ApiRequest?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new MemoryStream();
        var one = new byte[1];
        int matched = 0;
        while (matched < 4)
        {
            int read = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (read == 0) return header.Length == 0 ? null : throw new ApiRequestException(400, ProductionStrings.Production_Api_BadRequest);
            header.WriteByte(one[0]);
            if (header.Length > PrintApiServer.MaxHeaderBytes) throw new ApiRequestException(431, ProductionStrings.Production_Api_HeaderTooLarge);
            matched = (matched, one[0]) switch
            {
                (0 or 2, (byte)'\r') => matched + 1,
                (1 or 3, (byte)'\n') => matched + 1,
                (_, (byte)'\r') => 1,
                _ => 0,
            };
        }
        var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            throw new ApiRequestException(400, ProductionStrings.Production_Api_BadRequest);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) continue;
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) throw new ApiRequestException(400, ProductionStrings.Production_Api_BadRequest);
            headers[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
        }
        if (headers.ContainsKey("transfer-encoding")) throw new ApiRequestException(411, ProductionStrings.Production_Api_LengthRequired);
        int length = 0;
        if (headers.TryGetValue("content-length", out var text)
            && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0))
            throw new ApiRequestException(400, ProductionStrings.Production_Api_BadRequest);
        if (length > PrintApiServer.MaxBodyBytes) throw new ApiRequestException(413, ProductionStrings.Production_Api_BodyTooLarge);
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        string target = parts[1];
        int question = target.IndexOf('?', StringComparison.Ordinal);
        return new ApiRequest(parts[0].ToUpperInvariant(), question < 0 ? target : target[..question], question < 0 ? "" : target[(question + 1)..], headers, body);
    }
}

/// <summary>Eine HTTP-Antwort der Druck-API.</summary>
internal sealed record ApiResponse(int Status, string ContentType, byte[] Body)
{
    /// <summary>Kennung der Anfrage (Kopf <c>X-Request-Id</c>); null = keine.</summary>
    public string? RequestId { get; init; }

    public static ApiResponse Json(int status, JsonNode node) =>
        new(status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));

    public static ApiResponse Error(int status, string message) => Json(status, new JsonObject { ["ok"] = false, ["error"] = message });

    public string Text => Encoding.UTF8.GetString(Body);

    public async Task WriteAsync(Stream stream, CancellationToken ct)
    {
        string reason = Status switch
        {
            200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
            411 => "Length Required", 413 => "Payload Too Large", 422 => "Unprocessable Content", 431 => "Request Header Fields Too Large",
            500 => "Internal Server Error", 503 => "Service Unavailable",
            _ => "Error",
        };
        var head = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {Status} {reason}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Type: {ContentType}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Length: {Body.Length}\r\n")
            .Append("Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n");
        if (Status == 401) head.Append("WWW-Authenticate: Bearer\r\n");
        if (Status == 503) head.Append("Retry-After: 30\r\n");
        if (RequestId is { } id) head.Append(CultureInfo.InvariantCulture, $"X-Request-Id: {id}\r\n");
        head.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), ct).ConfigureAwait(false);
        await stream.WriteAsync(Body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
