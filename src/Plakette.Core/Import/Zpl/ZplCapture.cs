// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Plakette.Core.Printing;

namespace Plakette.Core.Import.Zpl;

/// <summary>Ein mitgeschnittener Druckauftrag.</summary>
/// <param name="Data">Die empfangenen Bytes (höchstens <see cref="CaptureOptions.MaxBytes"/>).</param>
/// <param name="Remote">Absender (Adresse und Port).</param>
/// <param name="Truncated">Mehr Daten als erlaubt: der Rest wurde verworfen (und nicht weitergeleitet).</param>
/// <param name="Forwarded">An das Ziel der Brücke weitergeleitet.</param>
public sealed record CapturedJob(byte[] Data, string Remote, bool Truncated, bool Forwarded);

/// <summary>Grenzen und Brücke eines Mitschnitts.</summary>
public sealed class CaptureOptions
{
    /// <summary>Größter Auftrag in Bytes (Standard: so groß wie eine ZPL-Datei für den Import sein darf).</summary>
    public long MaxBytes { get; init; } = ZplImporter.MaxZplBytes;

    /// <summary>So lange ohne neue Daten gilt der Auftrag als vollständig (auch wenn der Absender die Verbindung offen hält).</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Brücke: Ziel <c>Host:Port</c>, an das jeder vollständige Auftrag unverändert weitergeht; null = nur mitschneiden.</summary>
    public string? Forward { get; init; }

    /// <summary>
    /// SEC-016: Absender, deren Aufträge angenommen werden (außer diesem Rechner, der immer darf); leer = alle. Eine
    /// Brücke im Netz braucht eine Liste, sonst leitet sie Aufträge jedes Absenders an den echten Drucker weiter.
    /// </summary>
    public IReadOnlyList<IPAddress> AllowedSenders { get; init; } = [];

    /// <summary>Nimmt <paramref name="sender"/> an (dieser Rechner immer, sonst nur aus <see cref="AllowedSenders"/>, wenn gesetzt)?</summary>
    public bool Accepts(IPAddress? sender)
    {
        if (sender is null) return false;
        if (sender.IsIPv4MappedToIPv6) sender = sender.MapToIPv4();
        if (IPAddress.IsLoopback(sender) || AllowedSenders.Count == 0) return true;
        return AllowedSenders.Any(a => (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Equals(sender));
    }

    /// <summary>Liest eine Liste von Absendern („192.168.1.20, 10.0.0.5“); null bei einer ungültigen Adresse.</summary>
    public static IReadOnlyList<IPAddress>? ParseSenders(string? text)
    {
        var result = new List<IPAddress>();
        foreach (var part in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IPAddress.TryParse(part, out var address)) return null;
            result.Add(address);
        }
        return result;
    }
}

/// <summary>
/// Mitschnitt (IC-567, IC-626): Plakette tut, als wäre es ein Netzwerkdrucker (RAW, Port 9100), und nimmt die Druckdaten
/// eines anderen Programms entgegen – zum Übernehmen als Etikett. Es antwortet nie (auch nicht auf Statusabfragen), führt
/// nichts aus und druckt nichts; nur mit Brücke gehen die Daten unverändert an den echten Drucker weiter. Standard ist
/// nur dieser Rechner (<see cref="IPAddress.Loopback"/>).
/// </summary>
public sealed partial class ZplCapture : IDisposable
{
    private readonly TcpListener _listener;
    private bool _started;

    /// <summary>Für Adresse und Port (0 = vom System gewählt, für Tests).</summary>
    public ZplCapture(IPAddress address, int port)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, IPEndPoint.MaxPort);
        _listener = new TcpListener(address, port);
    }

    /// <summary>Der Port, auf dem Plakette lauscht (nach <see cref="Start"/>).</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Beginnt zu lauschen.</summary>
    /// <exception cref="SocketException">Port belegt oder nicht erlaubt.</exception>
    public void Start()
    {
        if (_started) return;
        _listener.Start(4);
        _started = true;
    }

    /// <summary>Wartet auf den nächsten Auftrag und liest ihn bis zum Ende der Verbindung bzw. bis zur Ruhezeit.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> wurde abgebrochen.</exception>
    public async Task<CapturedJob> ReceiveAsync(CaptureOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        Start();
        TcpClient client;
        while (true)
        {
            try { client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false); }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            {
                // Der Absender hat seinen Verbindungsaufbau zurückgesetzt (Windows meldet das beim Annehmen): auf den nächsten warten
                Trace.TraceWarning($"Plakette: Mitschnitt: Verbindung nicht angenommen: {ex.SocketErrorCode}");
                continue;
            }
            if (options.Accepts((client.Client.RemoteEndPoint as IPEndPoint)?.Address)) break;
            // SEC-016: fremder Absender – Verbindung schließen, nichts lesen, nichts weiterleiten
            Trace.TraceWarning($"Plakette: Mitschnitt: Absender {client.Client.RemoteEndPoint} nicht erlaubt, Verbindung geschlossen");
            client.Dispose();
        }
        using var accepted = client;
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "";
        using var stream = client.GetStream();
        using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        bool truncated = false;
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            idle.CancelAfter(options.IdleTimeout);
            int read;
            try
            {
                read = await stream.ReadAsync(chunk, idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Ruhe: der Absender hält die Verbindung offen, der Auftrag ist trotzdem da
                break;
            }
            catch (IOException)
            {
                // Verbindung vom Absender abgebrochen: was da ist, gilt
                break;
            }
            if (read == 0) break;
            if (buffer.Length + read > options.MaxBytes)
            {
                truncated = true;
                break;
            }
            buffer.Write(chunk, 0, read);
        }
        var data = buffer.ToArray();
        bool forwarded = false;
        if (options.Forward is { Length: > 0 } target && data.Length > 0 && !truncated)
        {
            await NetworkTransport.SendAsync(target, data, cancellationToken).ConfigureAwait(false);
            forwarded = true;
        }
        Trace.TraceInformation($"Plakette: Mitschnitt von {remote}: {data.Length} Bytes{(forwarded ? ", weitergeleitet" : "")}");
        return new CapturedJob(data, remote, truncated, forwarded);
    }

    /// <summary>
    /// Ordner für Mitschnitte der Oberfläche, nur für den Benutzer (SEC-016): unter Windows im lokalen Datenordner des
    /// Benutzers, unter Linux/macOS in <c>$XDG_RUNTIME_DIR</c> bzw. im Datenordner – nie in einem gemeinsamen <c>/tmp</c>.
    /// </summary>
    public static string DefaultFolder
    {
        get
        {
            if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && Path.IsPathRooted(runtime))
                return Path.Combine(runtime, "Plakette", "Capture");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Plakette", "Capture");
        }
    }

    /// <summary>
    /// Legt <paramref name="folder"/> an (unter Linux/macOS mit 0700) und prüft ihn: Unter Linux/macOS setzt Plakette die
    /// Rechte selbst auf 0700 – das gelingt nur dem Besitzer, ein Ordner eines anderen Benutzers scheitert damit.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Der Ordner gehört einem anderen Benutzer.</exception>
    /// <exception cref="IOException">Der Ordner lässt sich nicht anlegen.</exception>
    public static string EnsureFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return folder;
        }
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    /// <summary>
    /// Schreibt einen Mitschnitt in eine neue Datei im Ordner (<see cref="FileName"/>, bei gleichem Zeitpunkt „-2“, „-3“ …);
    /// nie in eine vorhandene Datei oder Verknüpfung (FileMode.CreateNew). Gibt den Pfad zurück.
    /// </summary>
    public static string WriteNew(string folder, DateTimeOffset time, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        EnsureFolder(folder);
        var name = FileName(time);
        for (int n = 1; n <= 1000; n++)
        {
            var file = Path.Combine(folder, n == 1 ? name : Path.GetFileNameWithoutExtension(name) + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".zpl");
            try
            {
                using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(data);
                return file;
            }
            catch (IOException) when (File.Exists(file) || Directory.Exists(file) || IsLink(file))
            {
                // Name vergeben (oder eine fremde Verknüpfung): nächster
            }
        }
        throw new IOException(folder);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^capture-[0-9]{8}-[0-9]{6}(-[0-9]+)?\.zpl$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex OwnFileName();

    /// <summary>
    /// Löscht die Mitschnitte im Ordner, die vor <paramref name="before"/> geschrieben wurden (Reste eines abgestürzten
    /// Plakette oder früherer Versionen, die nichts löschten). Andere Dateien bleiben; gelöscht wird nie über einen Ordner,
    /// der selbst eine Verknüpfung ist.
    /// </summary>
    public static void RemoveOld(string folder, DateTimeOffset before)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var file in directory.EnumerateFiles("capture-*.zpl"))
                if (OwnFileName().IsMatch(file.Name) && file.LastWriteTimeUtc < before.UtcDateTime) Remove(file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Plakette: alte Mitschnitte nicht gelöscht: {ex.GetType().Name}");
        }
    }

    /// <summary>Löscht einen Mitschnitt; false, wenn das gerade nicht geht (die Datei ist noch offen).</summary>
    public static bool Remove(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: Mitschnitt nicht gelöscht: {ex.GetType().Name}");
            return false;
        }
    }

    private static bool IsLink(string path)
    {
        try { return new FileInfo(path).LinkTarget is not null; }
        catch (IOException) { return false; }
    }

    /// <summary>Dateiname eines Mitschnitts zum Zeitpunkt (<c>capture-JJJJMMTT-hhmmss.zpl</c>).</summary>
    public static string FileName(DateTimeOffset time) => "capture-" + time.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".zpl";

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_started) _listener.Stop();
        _listener.Dispose();
        _started = false;
    }
}
