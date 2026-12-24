// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Plakette.Ai;
using Plakette.Core.Automation;
using Plakette.Core.Automation.Live;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Security;
using Plakette.Core.Settings;
using Plakette.UI.Pages;

namespace Plakette.UI.Ai;

/// <summary>
/// Die App als Server der Live-Verbindung (Spezifikation 0.3 §7 C10, SEC-040): bietet sie nur an, solange <c>ai.enabled</c> und
/// <c>ai.live</c> gelten, eine Verbindung zur Zeit. Windows: Named Pipe mit eigener ACL (Zugriff nur für die SID des
/// Benutzers, Deny für <c>NETWORK</c>), danach Prüfung „lokal, gleiche Sitzung, dieselbe Plakette-Exe“; Linux/macOS:
/// Unix-Socket in einem Ordner mit <c>0700</c>, gleiche UID der Gegenseite. Die Datei zum Auffinden
/// <c>ki/&lt;pid&gt;.json</c> nennt Pipe und Token und ist nur für den Besitzer lesbar. Nach <c>hello</c> mit passendem
/// Token fragt die App den Benutzer (60 s, sonst Ablehnung; je Sitzung, E5) – außer bei vertrauten Programmen
/// (<c>ai.liveTrusted</c>, gemerkt nur über das Kästchen im Dialog oder eingetragen vom Benutzer bzw. Administrator). Danach laufen die Anfragen im
/// Thread der Oberfläche im Bereich <see cref="PathGuard.TrustedHostsOnly"/>; jede Änderung ist ein Rückgängig-Schritt
/// „KI: …“. Trennen über Knopf, Einstellung, Richtlinie, Schließen oder 30 Minuten Leerlauf; danach gilt das Token nicht
/// mehr und die Datei ist gelöscht (solange <c>ai.live</c> gilt, wird mit neuem Token und neuer Datei wieder angeboten).
/// </summary>
internal sealed class LiveServer : IDisposable
{
    private readonly AppState _state;
    private readonly Func<MainWindow?> _window;
    private readonly object _sync = new();
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private CancellationTokenSource? _session;
    private LiveEndpoint? _endpoint;
    private DateTimeOffset _lastActivity;
    private ITimer? _idleTimer;
    // Revision des aktiven Etiketts, wie die KI sie sieht: +1 je beobachteter Änderung (Inhalt oder Reiter)
    private int _revision;
    private string? _revisionText;
    private object? _revisionTab;
    private bool _disposed;

    /// <summary>Für das Hauptfenster <paramref name="window"/> und den Zustand <paramref name="state"/> in der Lage <paramref name="location"/>.</summary>
    public LiveServer(AppState state, Func<MainWindow?> window, LiveLocation location)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(location);
        _state = state;
        _window = window;
        Location = location;
    }

    /// <summary>Lage der Live-Verbindung (Ordner, Name der Pipe).</summary>
    public LiveLocation Location { get; }

    /// <summary>Zeit für den Leerlauf (Tests: eingeschleust).</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>
    /// Startzeit des App-Prozesses für <c>started</c> in der Datei zum Auffinden (Tests: eingeschleust). Sie bleibt über alle
    /// Angebote gleich – auch wenn nach einer Verbindung ein neues Angebot mit neuem Token kommt (C13, Live-Test des Benutzers).
    /// </summary>
    internal Func<DateTimeOffset> ProcessStarted { get; set; } = ProcessStartTime;

    /// <summary>Startzeit des eigenen Prozesses in UTC; ist sie nicht lesbar, die Zeit des ersten Aufrufs.</summary>
    private static DateTimeOffset ProcessStartTime()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return s_firstCall;
        }
    }

    private static readonly DateTimeOffset s_firstCall = DateTimeOffset.UtcNow;

    /// <summary>Zufall für das Token (Tests fest); null = kryptographischer Zufall.</summary>
    internal Func<int, byte[]>? Random { get; set; }

    /// <summary>Wartezeit auf die Zustimmung (E5: 60 s).</summary>
    internal TimeSpan ConsentTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Leerlauf, nach dem die Verbindung endet (30 Minuten).</summary>
    internal TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Wie lange auf <c>hello</c> gewartet wird, bevor eine stumme Verbindung endet.</summary>
    internal TimeSpan HelloWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Die Zustimmung (Client, Abbruch nach der Wartezeit) → zugelassen? null = Dialog über dem Hauptfenster.</summary>
    internal Func<string, CancellationToken, Task<bool>>? AskConsent { get; set; }

    /// <summary>
    /// Prüf-Haken (Tests): ist der Prozess des Clients dieselbe Plakette-Exe? null = unter Windows über
    /// <see cref="LiveNative.IsSameProgram"/>, sonst ja (dort gilt die UID).
    /// </summary>
    internal Func<int, bool>? ClientCheck { get; set; }

    /// <summary>Die Pipe, solange sie angeboten wird (Tests der ACL unter Windows).</summary>
    internal NamedPipeServerStream? Pipe { get; private set; }

    /// <summary>Wartet der Server gerade auf einen Client (Angebot steht, keine Sitzung)? Für Tests.</summary>
    internal bool IsWaiting => _waiting;

    private volatile bool _waiting;

    /// <summary>Wird die Verbindung angeboten (Pipe bzw. Socket offen)?</summary>
    public bool IsListening => _loop is { IsCompleted: false };

    /// <summary>Ist ein Client verbunden und zugelassen?</summary>
    public bool IsConnected { get; private set; }

    /// <summary>Name des verbundenen Clients (z. B. „claude-code 2.1“); null ohne Verbindung.</summary>
    public string? ClientName { get; private set; }

    /// <summary>Das aktuelle Angebot (Datei zum Auffinden); null, solange nichts angeboten wird.</summary>
    internal LiveEndpoint? Endpoint
    {
        get { lock (_sync) return _endpoint; }
    }

    /// <summary>Pfad der Datei zum Auffinden dieser App.</summary>
    public string EndpointFile => Location.EndpointFile(Environment.ProcessId);

    /// <summary>Verbunden bzw. getrennt (im Thread der Oberfläche).</summary>
    public event Action? ConnectionChanged;

    /// <summary>Gelten <c>ai.enabled</c> und <c>ai.live</c>?</summary>
    private bool Wanted => !_disposed && _state.Settings.AiEnabled && _state.Settings.AiLive;

    // ================= Anbieten und Beenden =================

    /// <summary>
    /// Bietet die Verbindung an bzw. beendet sie nach den geltenden Einstellungen (beim Start und nach jeder Änderung von
    /// Einstellungen oder Richtlinien). Nur im Thread der Oberfläche.
    /// </summary>
    public void Update()
    {
        if (Wanted && !IsListening) Start();
        else if (!Wanted && (IsListening || IsConnected)) Stop();
    }

    private void Start()
    {
        try
        {
            PrepareFolder(Location.Folder);
            RemoveOrphans();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Unsicherer oder nicht anlegbarer Ordner: nichts anbieten (keine Pipe, keine Datei)
            Trace.TraceWarning($"Plakette: Live-Verbindung nicht angeboten: {ex.GetType().Name}");
            _state.Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Notice_NotOffered, Location.Folder));
            return;
        }
        var stop = new CancellationTokenSource();
        _stop = stop;
        _idleTimer ??= Time.CreateTimer(_ => Dispatcher.UIThread.Post(CheckIdle), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        _loop = Task.Run(() => RunAsync(stop.Token));
    }

    /// <summary>Beendet Angebot und Verbindung; die Datei zum Auffinden ist danach gelöscht.</summary>
    public void Stop()
    {
        var stop = Interlocked.Exchange(ref _stop, null);
        stop?.Cancel();
        _session?.Cancel();
        DisposePipe();
        RemoveEndpoint();
        SetConnected(false, null);
    }

    /// <summary>Wartet, bis das Angebot beendet ist (Tests).</summary>
    internal async Task StopAsync()
    {
        var loop = _loop;
        Stop();
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(true); }
            catch (OperationCanceledException) { /* beendet */ }
        }
    }

    /// <summary>Trennt die verbundene KI (Knopf „Trennen“); das Angebot bleibt mit neuem Token bestehen.</summary>
    public void Disconnect()
    {
        _session?.Cancel();
        SetConnected(false, null);
    }

    /// <summary>Prüft den Leerlauf: 30 Minuten ohne Anfrage beenden die Verbindung (mit Meldung).</summary>
    internal void CheckIdle()
    {
        if (!IsConnected || Time.GetUtcNow() - _lastActivity < IdleTimeout) return;
        Disconnect();
        _state.Report(NoticeKind.Info, LiveStrings.Live_Notice_Idle);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _idleTimer?.Dispose();
    }

    private void SetConnected(bool connected, string? client)
    {
        if (IsConnected == connected && ClientName == client) return;
        IsConnected = connected;
        ClientName = client;
        ConnectionChanged?.Invoke();
    }

    // ================= Ordner und Datei zum Auffinden =================

    /// <summary>
    /// Legt den Ordner an und prüft ihn: unter Linux/macOS mit <c>0700</c>, kein symbolischer Link, eigener Besitzer (nur der
    /// Besitzer kann die Rechte setzen, wie <c>ZplCapture</c>); unter Windows erbt er die Rechte des Datenordners des Benutzers.
    /// </summary>
    /// <exception cref="InvalidOperationException">Der Ordner ist nicht sicher.</exception>
    internal static void PrepareFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var parent = Path.GetDirectoryName(folder);
        if (parent is not null && !Directory.Exists(parent)) Directory.CreateDirectory(parent, owner);
        Directory.CreateDirectory(folder, owner);
        var info = new DirectoryInfo(folder);
        if (info.LinkTarget is not null) throw new InvalidOperationException(folder);
        File.SetUnixFileMode(folder, owner);
        if (File.GetUnixFileMode(folder) != owner) throw new InvalidOperationException(folder);
    }

    /// <summary>Räumt Dateien und Sockets von Apps weg, deren Prozess nicht mehr läuft (beim Start).</summary>
    private void RemoveOrphans()
    {
        foreach (var file in Directory.GetFiles(Location.Folder, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) continue;
            if (pid == Environment.ProcessId || LiveNative.IsRunning(pid)) continue;
            TryDelete(file);
            if (!OperatingSystem.IsWindows()) TryDelete(Location.SocketPath(pid));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: Datei der Live-Verbindung nicht gelöscht: {ex.GetType().Name}");
        }
    }

    /// <summary>
    /// Schreibt die Datei zum Auffinden, nur für den Besitzer lesbar (Windows: ACL nur für die SID des Benutzers; Unix:
    /// <c>0600</c>): erst eine Zwischendatei, dann umbenannt (ein Leser sieht nie eine halbe Datei).
    /// </summary>
    private void WriteEndpoint(LiveEndpoint endpoint)
    {
        var path = EndpointFile;
        var temp = path + ".tmp";
        TryDelete(temp);
        var bytes = System.Text.Encoding.UTF8.GetBytes(endpoint.ToJson().ToJsonString(LiveProtocol.JsonText));
        if (OperatingSystem.IsWindows()) WriteOwnerOnly(temp, bytes);
        else
        {
            using var stream = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            stream.Write(bytes);
        }
        File.Move(temp, path, overwrite: true);
        lock (_sync) _endpoint = endpoint;
    }

    [SupportedOSPlatform("windows")]
    private static void WriteOwnerOnly(string path, byte[] bytes)
    {
        var user = LiveNative.CurrentSid();
        var security = new FileSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        using var stream = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, security);
        stream.Write(bytes);
    }

    private void RemoveEndpoint()
    {
        lock (_sync) _endpoint = null;
        TryDelete(EndpointFile);
    }

    // ================= Pipe bzw. Socket =================

    /// <summary>
    /// Die Pipe (Windows) mit eigener <see cref="PipeSecurity"/>: Besitzer und einziger Zugriff ist die SID des Benutzers
    /// (nicht der Besitzer des Tokens, der bei erhöhten Rechten „Administratoren“ wäre), ausdrücklich Deny für
    /// <c>NETWORK</c> (S-1-5-2), weil .NET <c>PIPE_REJECT_REMOTE_CLIENTS</c> nicht setzt. Eine Instanz, erste Instanz des
    /// Namens (ist der Name schon belegt, scheitert das Anlegen).
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static NamedPipeServerStream CreatePipe(string name)
    {
        var user = LiveNative.CurrentSid();
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    private void DisposePipe()
    {
        var pipe = Pipe;
        Pipe = null;
        pipe?.Dispose();
    }

    /// <summary>Was über die Gegenseite feststeht: Prozess und ob sie die Prüfungen bestanden hat (sonst der Grund).</summary>
    private sealed record Peer(int? Pid, string? Refusal);

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Stream? stream = null;
            Peer peer;
            LiveEndpoint endpoint;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var name = Location.PipeName(Environment.ProcessId);
                    var pipe = CreatePipe(name);
                    Pipe = pipe;
                    endpoint = new LiveEndpoint(Environment.ProcessId, name, AppInfo.Version, ProcessStarted(), LiveProtocol.NewToken(Random));
                    WriteEndpoint(endpoint);
                    _waiting = true;
                    try { await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false); }
                    finally { _waiting = false; }
                    stream = pipe;
                    peer = WindowsPeer(pipe);
                }
                else
                {
                    var path = Location.SocketPath(Environment.ProcessId);
                    TryDelete(path);
                    using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    listener.Bind(new UnixDomainSocketEndPoint(path));
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    listener.Listen(1);
                    endpoint = new LiveEndpoint(Environment.ProcessId, path, AppInfo.Version, ProcessStarted(), LiveProtocol.NewToken(Random));
                    WriteEndpoint(endpoint);
                    Socket socket;
                    try
                    {
                        _waiting = true;
                        socket = await listener.AcceptAsync(stop).ConfigureAwait(false);
                    }
                    finally
                    {
                        _waiting = false;
                        // Eine Verbindung zur Zeit: solange sie besteht, gibt es keinen Socket zum Verbinden
                        TryDelete(path);
                    }
                    stream = new NetworkStream(socket, ownsSocket: true);
                    peer = UnixPeer(socket);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException or ObjectDisposedException)
            {
                if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
                DisposePipe();
                if (stop.IsCancellationRequested) break;
                Trace.TraceWarning($"Plakette: Live-Verbindung: {ex.GetType().Name}");
                // Name belegt o. Ä.: nicht in schneller Schleife wiederholen
                try { await Task.Delay(TimeSpan.FromSeconds(2), stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
            }
            try
            {
                await SessionAsync(stream, peer, endpoint, stop).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException or LiveProtocolException or AutomationException)
            {
                // Verbindung beendet
            }
            finally
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                DisposePipe();
                // Das Token dieses Angebots gilt nicht mehr: Datei weg (das nächste Angebot bekommt ein neues Token)
                RemoveEndpoint();
                await Dispatcher.UIThread.InvokeAsync(() => SetConnected(false, null));
            }
        }
        DisposePipe();
        RemoveEndpoint();
    }

    /// <summary>Windows: Client auf diesem Rechner, in derselben Sitzung, dieselbe Plakette-Exe.</summary>
    [SupportedOSPlatform("windows")]
    private Peer WindowsPeer(NamedPipeServerStream pipe)
    {
        var handle = pipe.SafePipeHandle;
        var pid = LiveNative.ClientProcessId(handle);
        if (!LiveNative.IsClientLocal(handle) || pid is not { } client) return new Peer(pid, LiveStrings.Live_Denied_Process);
        if (LiveNative.SessionOf(client) is not { } session || session != LiveNative.SessionOf(Environment.ProcessId)) return new Peer(pid, LiveStrings.Live_Denied_Process);
        bool same = ClientCheck?.Invoke(client) ?? LiveNative.IsSameProgram(client);
        return new Peer(pid, same ? null : LiveStrings.Live_Denied_Process);
    }

    /// <summary>Linux/macOS: gleiche UID der Gegenseite.</summary>
    [UnsupportedOSPlatform("windows")]
    private Peer UnixPeer(Socket socket)
    {
        var (pid, uid) = LiveNative.PeerCredentials(socket);
        if (uid is not { } peer || peer != LiveNative.EffectiveUserId()) return new Peer(pid, LiveStrings.Live_Denied_Process);
        bool same = pid is not { } p || (ClientCheck?.Invoke(p) ?? true);
        return new Peer(pid, same ? null : LiveStrings.Live_Denied_Process);
    }

    // ================= Sitzung =================

    private async Task SessionAsync(Stream stream, Peer peer, LiveEndpoint endpoint, CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var channel = new LiveChannel(stream);
        // Erste Nachricht: hello (eine stumme Verbindung endet nach kurzer Zeit)
        JsonObject? hello;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(session.Token))
        {
            wait.CancelAfter(HelloWait);
            hello = await channel.ReadAsync(wait.Token).ConfigureAwait(false);
        }
        if (hello is null) return;
        var id = hello["id"];
        if (LiveProtocol.Text(hello, "method") != LiveProtocol.Hello)
        {
            await channel.WriteAsync(LiveProtocol.Error(id, Denied(LiveStrings.Live_Denied_Hello)), session.Token).ConfigureAwait(false);
            return;
        }
        var parameters = hello["params"] as JsonObject;
        // Reihenfolge: Prozess, Token, Version, Prozess des MCP-Servers – jede Ablehnung ohne Zustimmungsdialog
        string? refusal = peer.Refusal;
        if (refusal is null && !LiveProtocol.TokenEquals(endpoint.Token, LiveProtocol.Text(parameters, "token"))) refusal = LiveStrings.Live_Denied_Token;
        if (refusal is null && LiveProtocol.Int(parameters, "protocol") != LiveProtocol.Version) refusal = LiveStrings.Live_Denied_Version;
        if (refusal is null && peer.Pid is { } pid && LiveProtocol.Int(parameters, "proxyPid") is { } proxy && proxy != pid) refusal = LiveStrings.Live_Denied_Process;
        if (refusal is not null)
        {
            await channel.WriteAsync(LiveProtocol.Error(id, Denied(refusal)), session.Token).ConfigureAwait(false);
            return;
        }
        var clientName = LiveProtocol.Text(parameters?["client"] as JsonObject, "name");
        var client = ClientLabel(clientName);
        var program = ProgramName(clientName);
        bool allowed;
        bool trusted = false;
        bool timedOut = false;
        using (var consent = new CancellationTokenSource(ConsentTimeout))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(consent.Token, session.Token))
        {
            try
            {
                // Vertraute Programme (ai.liveTrusted) verbinden sich ohne Rückfrage, alle anderen werden gefragt
                trusted = await Dispatcher.UIThread.InvokeAsync(() => Wanted && IsTrusted(_state.Settings.AiLiveTrusted, client, program)).GetTask().ConfigureAwait(false);
                allowed = trusted || await Dispatcher.UIThread.InvokeAsync(() => AskAsync(client, program, linked.Token)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (consent.IsCancellationRequested && !session.IsCancellationRequested)
            {
                allowed = false;
            }
            timedOut = consent.IsCancellationRequested && !session.IsCancellationRequested;
        }
        if (!allowed || !Wanted)
        {
            var message = !Wanted ? AutomationStrings.Automation_Live_Disabled
                : timedOut ? string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Denied_Timeout, (int)ConsentTimeout.TotalSeconds)
                : LiveStrings.Live_Denied_User;
            var error = !Wanted ? new AutomationException(AutomationCodes.LiveDisabled, message) : Denied(message);
            await channel.WriteAsync(LiveProtocol.Error(id, error), session.Token).ConfigureAwait(false);
            return;
        }
        // Zugelassen: verbunden, Revision beginnt bei der Zahl des Etiketts, wie es jetzt ist
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _session = session;
            _lastActivity = Time.GetUtcNow();
            _revisionText = null;
            SetConnected(true, client);
            if (trusted)
            {
                Trace.TraceInformation("Plakette: Live-Verbindung ohne Rückfrage zugelassen (vertrautes Programm, ai.liveTrusted).");
                _state.Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Notice_Trusted, client));
            }
        });
        try
        {
            await channel.WriteAsync(LiveProtocol.Result(id, new JsonObject
            {
                ["protocol"] = LiveProtocol.Version,
                ["instance"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                ["pid"] = Environment.ProcessId,
                ["version"] = AppInfo.Version,
            }), session.Token).ConfigureAwait(false);
            while (!session.IsCancellationRequested)
            {
                var request = await channel.ReadAsync(session.Token).ConfigureAwait(false);
                if (request is null) return;
                var requestId = request["id"];
                var method = LiveProtocol.Text(request, "method");
                if (method == LiveProtocol.Bye)
                {
                    await channel.WriteAsync(LiveProtocol.Result(requestId, null), session.Token).ConfigureAwait(false);
                    return;
                }
                JsonObject answer;
                try
                {
                    var result = await Dispatcher.UIThread.InvokeAsync(() => HandleAsync(method, request["params"] as JsonObject)).ConfigureAwait(false);
                    answer = LiveProtocol.Result(requestId, result);
                    try
                    {
                        await channel.WriteAsync(answer, session.Token).ConfigureAwait(false);
                        continue;
                    }
                    catch (AutomationException size)
                    {
                        // Antwort über 8 MiB: statt ihrer der Fehler
                        answer = LiveProtocol.Error(requestId, size);
                    }
                }
                catch (UnknownMethodException)
                {
                    answer = LiveProtocol.ProtocolError(requestId, LiveProtocol.MethodNotFound, LiveStrings.Live_Protocol_Invalid);
                }
                catch (Exception ex) when (PlaketteTools.Fault(ex) is { } fault)
                {
                    answer = LiveProtocol.Error(requestId, fault);
                }
                await channel.WriteAsync(answer, session.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ReferenceEquals(_session, session)) _session = null;
                bool notify = IsConnected && !_disposed;
                SetConnected(false, null);
                if (notify) _state.Report(NoticeKind.Info, LiveStrings.Live_Notice_Disconnected);
            });
        }
    }

    private static AutomationException Denied(string message) => new(AutomationCodes.LiveDenied, message);

    /// <summary>Name des Clients für Rückfrage und Anzeige: einzeilig, höchstens 80 Zeichen; ohne Namen „unbekannter MCP-Client“.</summary>
    internal static string ClientLabel(string? name)
    {
        var clean = LiveProtocol.CleanDescription(name);
        if (clean is null) return AiStrings.Ai_Client_Unknown;
        return clean.Length <= 80 ? clean : clean[..(char.IsHighSurrogate(clean[79]) ? 79 : 80)];
    }

    /// <summary>
    /// Name des Programms für die vertrauten Programme (<c>ai.liveTrusted</c>): der Name des Clients wie in der Rückfrage, aber
    /// ohne die Version am Ende („claude-code 2.1.0“ → „claude-code“), damit ein Update nicht wieder fragt; null ohne Namen.
    /// </summary>
    internal static string? ProgramName(string? name)
    {
        var clean = LiveProtocol.CleanDescription(name);
        if (clean is null) return null;
        int space = clean.LastIndexOf(' ');
        // Der MCP-Server meldet „Name Version“ (PlaketteTools.ClientName); eine Version beginnt mit einer Ziffer oder „v“ und Ziffer
        if (space > 0 && clean[(space + 1)..] is var last && (char.IsAsciiDigit(last[0]) || (last.Length > 1 && last[0] is 'v' or 'V' && char.IsAsciiDigit(last[1]))))
            clean = clean[..space].TrimEnd();
        return clean.Length <= SettingsStore.MaxAiLiveTrustedLength ? clean : null;
    }

    /// <summary>Eintrag der vertrauten Programme, der jedem Programm vertraut (nur von Hand oder per Richtlinie).</summary>
    private const string AnyProgram = "*";

    /// <summary>
    /// Steht der Client in den vertrauten Programmen? „*“ vertraut jedem; sonst gleicht ein Eintrag dem Namen mit oder ohne
    /// Version (<paramref name="label"/> bzw. <paramref name="program"/>), Groß-/Kleinschreibung egal. Ein Client ohne Namen
    /// ist nur mit „*“ vertraut.
    /// </summary>
    internal static bool IsTrusted(IReadOnlyList<string> trusted, string label, string? program)
    {
        ArgumentNullException.ThrowIfNull(trusted);
        foreach (var entry in trusted)
        {
            var name = entry?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            if (name == AnyProgram) return true;
            if (program is not null && (name.Equals(program, StringComparison.OrdinalIgnoreCase) || name.Equals(label, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    private async Task<bool> AskAsync(string client, string? program, CancellationToken cancellationToken)
    {
        if (AskConsent is { } ask) return await ask(client, cancellationToken);
        if (_window() is not { IsVisible: true } window) return false;
        // Das Kästchen „immer ohne Rückfrage zulassen“ nur mit Namen und nur, wenn keine Richtlinie die Liste festlegt. Nie für
        // ein Programm, das sich „*“ nennt: gemerkt wäre das der Platzhalter für jedes Programm
        bool canRemember = program is not null && program != AnyProgram && !_state.IsLocked(nameof(PlaketteSettings.AiLiveTrusted));
        var (allowed, remember) = await LiveConsentDialog.AskAsync(window, client, canRemember ? program : null, ConsentTimeout, cancellationToken);
        if (allowed && remember && canRemember) Remember(program!);
        return allowed;
    }

    /// <summary>Merkt ein Programm in den vertrauten Programmen der Einstellungen des Benutzers (nur nach dem Kästchen im Dialog).</summary>
    private void Remember(string program)
    {
        if (program == AnyProgram) return;
        _state.UpdateSettings(s => s with { AiLiveTrusted = [.. s.AiLiveTrusted, program] });
        if (IsTrusted(_state.Settings.AiLiveTrusted, program, program))
            _state.Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Notice_Remembered, program));
    }

    /// <summary>Unbekannte Methode (Fehler des Protokolls, kein fachlicher Fehler).</summary>
    private sealed class UnknownMethodException : Exception;

    // ================= Anfragen (Thread der Oberfläche) =================

    /// <summary>Führt eine Anfrage aus; im Bereich der KI (nur vertrauenswürdige Rechner, keine Rückfrage).</summary>
    internal async Task<JsonNode?> HandleAsync(string? method, JsonObject? parameters)
    {
        _lastActivity = Time.GetUtcNow();
        if (!_state.Settings.AiEnabled) throw new AutomationException(AutomationCodes.Disabled, AutomationStrings.Automation_Disabled);
        if (!_state.Settings.AiLive) throw new AutomationException(AutomationCodes.LiveDisabled, AutomationStrings.Automation_Live_Disabled);
        using var scope = PathGuard.TrustedHostsOnly();
        return method switch
        {
            LiveProtocol.Status => Status(),
            LiveProtocol.DocumentGet => DocumentGet(),
            LiveProtocol.DocumentApply => Apply(parameters),
            LiveProtocol.Select => Select(parameters),
            LiveProtocol.Show => Show(parameters),
            LiveProtocol.Capture => Capture(parameters),
            LiveProtocol.Open => await OpenAsync(parameters),
            LiveProtocol.Save => Save(parameters),
            _ => throw new UnknownMethodException(),
        };
    }

    private MainWindow Window => _window() ?? throw new AutomationException(AutomationCodes.LiveNotConnected, AiStrings.Ai_Live_NotConnected);

    private DesignerPage? Designer => _window()?.PageFor("designer") as DesignerPage;

    /// <summary>
    /// Die Revision des aktiven Etiketts: +1, sobald sich Inhalt oder Reiter seit dem letzten Blick geändert haben (auch durch
    /// den Benutzer). So passt <c>expectedRevision</c> nur, wenn die KI den Stand kennt.
    /// </summary>
    internal int Revision()
    {
        var text = LabelFile.Serialize(_state.Document);
        var tab = _state.ActiveTab;
        if (_revisionText is null)
        {
            _revisionText = text;
            _revisionTab = tab;
            return _revision;
        }
        if (!ReferenceEquals(tab, _revisionTab) || !string.Equals(text, _revisionText, StringComparison.Ordinal))
        {
            _revision++;
            _revisionText = text;
            _revisionTab = tab;
        }
        return _revision;
    }

    /// <summary>Pfad des offenen Etiketts für die KI; null bei Dokumenten vom Server – deren Arbeitsdatei ist nur für diese App.</summary>
    private string? LivePath => _state.CurrentServerDocument is null ? _state.DocumentPath : null;

    private JsonObject Status() => new()
    {
        ["instance"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
        ["pid"] = Environment.ProcessId,
        ["version"] = AppInfo.Version,
        ["tab"] = _state.DocumentName,
        ["path"] = LivePath,
        ["tabs"] = _state.Tabs.Count,
        ["page"] = _window()?.CurrentSlug,
        ["mode"] = JsonNamingPolicy.CamelCase.ConvertName(_state.OperatorMode.ToString()),
        ["revision"] = Revision(),
        ["unsavedChanges"] = _state.HasUnsaved,
        ["client"] = ClientName,
    };

    private JsonObject DocumentGet() => new()
    {
        ["document"] = LabelFile.Serialize(_state.Document),
        ["revision"] = Revision(),
        ["path"] = LivePath,
    };

    // ----- Ändern -----

    /// <summary>
    /// Wendet Operationen (§6.3) auf das aktive Etikett an: abgelehnt mit <see cref="AutomationCodes.LiveBusy"/> bei offenem
    /// modalem Dialog, laufender Mausgeste und unpassender Revision, mit <see cref="AutomationCodes.Mode"/> in einer
    /// Betriebsart ohne Bearbeiten, mit <see cref="AutomationCodes.OperationProtected"/> bei geschütztem bzw. gesperrtem
    /// Etikett, mit <see cref="AutomationCodes.PathRemote"/>, wenn die Änderung Dateien auf nicht vertrauenswürdigen Rechnern
    /// neu nennt. Übernommen wird als <b>ein</b> Rückgängig-Schritt „KI: …“.
    /// </summary>
    private JsonObject Apply(JsonObject? parameters)
    {
        var operations = parameters?["operations"];
        bool dryRun = LiveProtocol.Bool(parameters, "dryRun");
        RefuseWhenBusy();
        int current = Revision();
        if (LiveProtocol.Int(parameters, "expectedRevision") is { } expected && expected != current)
            throw new AutomationException(AutomationCodes.LiveBusy, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Busy_Revision, current, expected))
            { Details = new JsonObject { ["revision"] = current } };
        var policy = Policy();
        switch (_state.EditLock)
        {
            case EditLockReason.Operator:
                throw new AutomationException(AutomationCodes.Mode, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Mode, AutomationPolicy.ModeName(_state.OperatorMode)));
            case EditLockReason.None:
                break;
            default:
                throw new AutomationException(AutomationCodes.OperationProtected, LiveStrings.Live_Protected);
        }
        policy.Demand(AutomationAction.Edit);
        var before = _state.Document;
        var (changed, result) = LabelOperations.Run(before, operations, policy.Settings, SystemClockFor());
        // Neue Pfade auf anderen Rechnern nur zu vertrauenswürdigen (§6.8: das Zeichnen danach greift sonst zu)
        var known = RemoteReferences.Find(before).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var untrusted = RemoteReferences.Find(changed).Where(h => !known.Contains(h) && !IsTrusted(h)).ToList();
        if (untrusted.Count > 0)
            throw new AutomationException(AutomationCodes.PathRemote, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Edit_Remote, string.Join(", ", untrusted)));
        if (dryRun) return (result with { Revision = current, DryRun = true }).ToJson();
        // Der Designer zeigt die Änderung und führt den Rückgängig-Schritt im richtigen Reiter (er hört nur, solange er zu sehen ist)
        Window.ShowPage("designer");
        var description = string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_EditPrefix,
            LiveProtocol.CleanDescription(LiveProtocol.Text(parameters, "description")) ?? LiveStrings.Live_EditDefault);
        if (_state.ApplyEdit(target => CopyInto(changed, target), description))
            _state.Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, OperatingSystem.IsMacOS() ? LiveStrings.Live_Notice_EditedMac : LiveStrings.Live_Notice_Edited, description));
        return (result with { Revision = Revision() }).ToJson();
    }

    private static Core.Data.IClock SystemClockFor() => Core.Data.SystemClock.Instance;

    /// <summary>Die Leitplanken mit der Betriebsart der App (mit „Nur lesen“ der Produktion).</summary>
    private AutomationPolicy Policy() => new(_state.Settings with { OperatorMode = _state.OperatorMode });

    // Gespeicherte Eigenschaften des Etiketts (ohne die Abkürzungen auf das erste Etikett)
    private static readonly PropertyInfo[] DocumentProperties = [.. typeof(LabelDocument)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)];

    /// <summary>Übernimmt den Inhalt von <paramref name="source"/> in das Etikett der App (dasselbe Objekt bleibt, Rückgängig sieht einen Schritt).</summary>
    internal static void CopyInto(LabelDocument source, LabelDocument target)
    {
        foreach (var property in DocumentProperties) property.SetValue(target, property.GetValue(source));
    }

    /// <summary>Steht <paramref name="host"/> in <c>files.trustedHosts</c>? Nur über die Entscheidung des Pfad-Wächters im Bereich der KI, ohne Zugriff.</summary>
    private static bool IsTrusted(string host)
    {
        using var scope = PathGuard.TrustedHostsOnly();
        return PathGuard.Denial(host.TrimEnd('\\') + "\\x") is null;
    }

    /// <summary>Offener modaler Dialog bzw. laufende Mausgeste: <see cref="AutomationCodes.LiveBusy"/>.</summary>
    private void RefuseWhenBusy()
    {
        if (_window() is { } window && OpenDialog(window) is not null)
            throw new AutomationException(AutomationCodes.LiveBusy, LiveStrings.Live_Busy_Dialog);
        if (Designer?.Session.InGesture == true) throw new AutomationException(AutomationCodes.LiveBusy, LiveStrings.Live_Busy_Gesture);
    }

    /// <summary>Ein sichtbarer modaler Dialog (auch geschachtelt) über <paramref name="window"/>; null = keiner.</summary>
    internal static Window? OpenDialog(Window window)
    {
        foreach (var child in window.OwnedWindows)
        {
            if (!child.IsVisible) continue;
            if (OpenDialog(child) is { } deeper) return deeper;
            if (child.IsDialog) return child;
        }
        return null;
    }

    /// <summary>Ist über <paramref name="window"/> ein Fenster mit einem Passwortfeld offen (Kennwortschutz, Anmeldung …)?</summary>
    internal static bool PasswordDialogOpen(Window window) => window.OwnedWindows.Any(w => w.IsVisible
        && (Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<TextBox>().Any(t => t.PasswordChar != default)
            || PasswordDialogOpen(w)));

    // ----- Auswahl und Seiten -----

    private JsonObject Select(JsonObject? parameters)
    {
        RefuseWhenBusy();
        var ids = (parameters?["itemIds"] as JsonArray)?.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList()
            ?? throw new AutomationException(AutomationCodes.Argument, string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Argument_Missing, "itemIds"));
        var window = Window;
        window.ShowPage("designer");
        var designer = Designer ?? throw new AutomationException(AutomationCodes.LiveBusy, LiveStrings.Live_Busy_Dialog);
        designer.Session.Select(ids);
        return new JsonObject
        {
            ["selected"] = new JsonArray([.. designer.Session.Selection.Select(i => (JsonNode)i)]),
            ["notFound"] = new JsonArray([.. ids.Except(designer.Session.Selection, StringComparer.Ordinal).Select(i => (JsonNode)i)]),
        };
    }

    private JsonObject Show(JsonObject? parameters)
    {
        RefuseWhenBusy();
        var page = LiveProtocol.Text(parameters, "page") ?? "";
        if (!MainWindow.PageSlugs.Contains(page, StringComparer.Ordinal))
            throw new AutomationException(AutomationCodes.Argument, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Page_Unknown, page, string.Join(", ", MainWindow.PageSlugs)));
        var window = Window;
        var label = LiveProtocol.Int(parameters, "label");
        var labelPage = LiveProtocol.Text(parameters, "labelPage");
        if (page == "designer" && (label is not null || labelPage is not null))
        {
            var labels = _state.Document.Labels ?? [];
            int index = label ?? 0;
            if (index < 0 || index >= labels.Count || labels[index] is null)
                throw new AutomationException(AutomationCodes.OperationNotFound, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Label_Unknown, index, labels.Count));
            var target = LabelOutline.FindPage(labels[index], labelPage);
            window.ShowPage(page);
            Designer?.Session.SelectPage(index, target);
        }
        else window.ShowPage(page);
        return new JsonObject { ["page"] = window.CurrentSlug };
    }

    // ----- Fensterbild -----

    /// <summary>
    /// Bild des eigenen Fensters bzw. der Arbeitsfläche (<see cref="RenderTargetBitmap"/>, nie eine Bildschirmaufnahme): in
    /// Fenstergröße, höchstens <c>maxPx</c> an der längsten Kante (§6.5: 1 568) und höchstens 1 MB PNG. Verweigert, solange
    /// ein Passwortdialog offen ist.
    /// </summary>
    private JsonObject Capture(JsonObject? parameters)
    {
        var window = Window;
        if (PasswordDialogOpen(window)) throw new AutomationException(AutomationCodes.LiveBusy, LiveStrings.Live_Busy_Password);
        var target = LiveProtocol.Text(parameters, "target") ?? "window";
        int maxPx = Math.Clamp(LiveProtocol.Int(parameters, "maxPx") ?? AutomationLimits.MaxImagePixels, 16, AutomationLimits.MaxImagePixels);
        Rect area;
        if (target == "canvas")
        {
            var canvas = Designer?.Canvas;
            if (canvas is null || !canvas.IsEffectivelyVisible || window.CurrentSlug != "designer" || canvas.TranslatePoint(default, window) is not { } origin)
                throw new AutomationException(AutomationCodes.Argument, LiveStrings.Live_Capture_CanvasHidden);
            area = new Rect(origin, canvas.Bounds.Size).Intersect(new Rect(window.Bounds.Size));
        }
        else if (target == "window") area = new Rect(window.Bounds.Size);
        else throw new AutomationException(AutomationCodes.Argument, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Capture_Target, target));
        if (area.Width < 1 || area.Height < 1) throw new AutomationException(AutomationCodes.Argument, LiveStrings.Live_Capture_CanvasHidden);
        double scale = Math.Min(1.0, maxPx / Math.Max(area.Width, area.Height));
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var png = Render(window, area, scale, out var size);
            if (AutomationLimits.FitsPng(png.Length))
                return new JsonObject { ["png"] = Convert.ToBase64String(png), ["width"] = size.Width, ["height"] = size.Height, ["target"] = target };
            scale *= 0.75;
        }
        throw new AutomationException(AutomationCodes.Size, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Capture_TooLarge, AutomationLimits.MaxPngBytes + 1, AutomationLimits.MaxPngBytes));
    }

    /// <summary>Zeichnet <paramref name="area"/> des Fensters (Koordinaten des Fensters) in <paramref name="scale"/> als PNG.</summary>
    internal static byte[] Render(Window window, Rect area, double scale, out PixelSize size)
    {
        var full = new PixelSize(Math.Max(1, (int)Math.Round(window.Bounds.Width * scale)), Math.Max(1, (int)Math.Round(window.Bounds.Height * scale)));
        using var whole = new RenderTargetBitmap(full, new Vector(96 * scale, 96 * scale));
        whole.Render(window);
        size = new PixelSize(Math.Max(1, (int)Math.Round(area.Width * scale)), Math.Max(1, (int)Math.Round(area.Height * scale)));
        using var stream = new MemoryStream();
        if (area.Position == default && size == full) whole.Save(stream, PngBitmapEncoderOptions.Default);
        else
        {
            using var part = new RenderTargetBitmap(size, new Vector(96, 96));
            using (var context = part.CreateDrawingContext())
            {
                // Die Größe des ganzen Bildes zählt in Einheiten des Fensters (DIP): der Ausschnitt ist der Bereich selbst
                context.DrawImage(whole, area, new Rect(0, 0, size.Width, size.Height));
            }
            part.Save(stream, PngBitmapEncoderOptions.Default);
        }
        return stream.ToArray();
    }

    // ----- Öffnen und Speichern -----

    /// <summary>
    /// Öffnet eine Datei in einem neuen Reiter: vorher ohne Rückfrage gelesen (Passwort nur aus Ablage und Sitzung) und
    /// abgelehnt, wenn das Etikett Dateien auf nicht vertrauenswürdigen Rechnern nennt (§6.8: keine Rückfrage, kein Zugriff).
    /// </summary>
    private async Task<JsonObject> OpenAsync(JsonObject? parameters)
    {
        RefuseWhenBusy();
        var path = LiveProtocol.Text(parameters, "path") ?? throw new AutomationException(AutomationCodes.Argument, string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Argument_Missing, "path"));
        string full;
        try
        {
            full = PathGuard.FullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AutomationException(AutomationCodes.PathDenied, ex.Message, ex);
        }
        if (PathGuard.Denial(full) is { } denial)
            throw new AutomationException(PathGuard.IsRemote(full) ? AutomationCodes.PathRemote : AutomationCodes.PathDenied, denial);
        var catalog = PlaketteModules.Current;
        LabelDocument document;
        if (LabelFile.IsLabelPath(full)) document = LabelFile.Load(full);
        else
        {
            if (!LabelImport.HasImporterFor(catalog, full))
                throw new AutomationException(AutomationCodes.ImportNoImporter, string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_NoImporter, Path.GetFileName(full)));
            document = LabelImport.ImportFile(catalog, full, new ImportOptions { SourcePath = full, Secrets = _state.ImportSecrets }, CancellationToken.None).Document;
        }
        var untrusted = RemoteReferences.Find(document).Where(h => !IsTrusted(h)).ToList();
        if (untrusted.Count > 0)
            throw new AutomationException(AutomationCodes.PathRemote, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Open_Remote, string.Join(", ", untrusted)));
        if (!await _state.OpenInNewTabAsync(full))
            throw new AutomationException(AutomationCodes.Io, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Open_Failed, Path.GetFileName(full)));
        Window.ShowPage("designer");
        return new JsonObject { ["opened"] = true, ["tab"] = _state.DocumentName, ["path"] = LivePath, ["revision"] = Revision() };
    }

    /// <summary>
    /// Speichert das aktive Etikett unter dem Pfad, den der MCP-Server geprüft hat (Schreibordner, Endung, Überschreiben). Die
    /// App prüft zusätzlich Betriebsart, <c>ai.allowWrite</c>, Endung, andere Rechner und offene Dialoge; Schutz und
    /// Bibliothek prüft das Speichern selbst.
    /// </summary>
    private JsonObject Save(JsonObject? parameters)
    {
        RefuseWhenBusy();
        Policy().Demand(AutomationAction.Save);
        var path = LiveProtocol.Text(parameters, "path") ?? throw new AutomationException(AutomationCodes.Argument, string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Argument_Missing, "path"));
        string full;
        try
        {
            full = PathGuard.FullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AutomationException(AutomationCodes.PathDenied, ex.Message, ex);
        }
        if (!string.Equals(Path.GetExtension(full), LabelFile.Extension, StringComparison.OrdinalIgnoreCase))
            throw new AutomationException(AutomationCodes.PathDenied, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Extension, LabelFile.Extension, full));
        if (PathGuard.Denial(full) is { } denial)
            throw new AutomationException(PathGuard.IsRemote(full) ? AutomationCodes.PathRemote : AutomationCodes.PathDenied, denial);
        // Speichern auf den Server ist Sache des Benutzers; die KI hat dort keinen Zugriff
        if (_state.ServerDocuments.IsInternal(full) || Core.Library.ServerFiles.Contains(full))
            throw new AutomationException(AutomationCodes.PathDenied, ServerStrings.Server_Save_Internal);
        if (!_state.SaveTo(full))
            throw new AutomationException(AutomationCodes.Io, string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Save_Failed, Path.GetFileName(full)));
        long bytes = new FileInfo(full).Length;
        return new JsonObject { ["path"] = full, ["bytes"] = bytes, ["revision"] = Revision() };
    }
}
