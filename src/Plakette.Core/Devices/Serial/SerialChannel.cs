// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Core.Devices.Serial;

/// <summary>Eine geöffnete serielle Verbindung (echter Port oder Simulator).</summary>
public interface ISerialChannel : IDisposable
{
    /// <summary>Sendet Bytes.</summary>
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    /// <summary>Liest verfügbare Bytes; 0 = nichts innerhalb von <paramref name="wait"/>. Wirft nicht wegen der Zeit.</summary>
    Task<int> ReadAsync(Memory<byte> buffer, TimeSpan wait, CancellationToken ct);
}

/// <summary>Öffnet serielle Verbindungen; austauschbar für Tests und den Simulator.</summary>
public interface ISerialPorts
{
    /// <summary>Die Ports des Systems.</summary>
    IReadOnlyList<string> Names();

    /// <summary>Öffnet den Port.</summary>
    /// <exception cref="IOException">Port fehlt, ist belegt oder lässt sich nicht einstellen (übersetzte Meldung).</exception>
    ISerialChannel Open(SerialPortSettings settings);
}

/// <summary>Die seriellen Ports des Systems über <see cref="SerialPort"/> (Windows, Linux, macOS).</summary>
public sealed class SystemSerialPorts : ISerialPorts
{
    /// <summary>Die eine Umsetzung für das Programm.</summary>
    public static SystemSerialPorts Instance { get; } = new();

    /// <inheritdoc/>
    public IReadOnlyList<string> Names()
    {
        try
        {
            return SerialPort.GetPortNames().Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException)
        {
            Trace.TraceWarning($"Plakette: serielle Ports nicht lesbar: {ex.GetType().Name} {ex.Message}");
            return [];
        }
    }

    /// <inheritdoc/>
    public ISerialChannel Open(SerialPortSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.PortName)) throw new IOException(DeviceStrings.Device_Serial_NoPort);
        var port = new SerialPort(settings.PortName.Trim());
        try
        {
            if (!settings.IgnorePortSettings)
            {
                port.BaudRate = Math.Clamp(settings.BaudRate, SerialPortSettings.MinBaudRate, SerialPortSettings.MaxBaudRate);
                port.DataBits = Math.Clamp(settings.DataBits, 5, 8);
                port.Parity = settings.Parity switch
                {
                    SerialParity.Odd => Parity.Odd,
                    SerialParity.Even => Parity.Even,
                    SerialParity.Mark => Parity.Mark,
                    SerialParity.Space => Parity.Space,
                    _ => Parity.None,
                };
                port.StopBits = settings.StopBits switch
                {
                    SerialStopBits.OnePointFive => StopBits.OnePointFive,
                    SerialStopBits.Two => StopBits.Two,
                    _ => StopBits.One,
                };
                port.Handshake = settings.Handshake switch
                {
                    SerialHandshake.XOnXOff => Handshake.XOnXOff,
                    SerialHandshake.RequestToSend => Handshake.RequestToSend,
                    SerialHandshake.RequestToSendXOnXOff => Handshake.RequestToSendXOnXOff,
                    _ => Handshake.None,
                };
            }
            port.ReadTimeout = SerialPort.InfiniteTimeout;
            port.WriteTimeout = 10_000;
            port.Open();
            return new PortChannel(port);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PlatformNotSupportedException)
        {
            port.Dispose();
            throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_OpenFailed, settings.PortName, ex.Message), ex);
        }
    }

    private sealed class PortChannel(SerialPort port) : ISerialChannel
    {
        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => port.BaseStream.WriteAsync(data, ct).AsTask();

        public async Task<int> ReadAsync(Memory<byte> buffer, TimeSpan wait, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(wait);
            try
            {
                return await port.BaseStream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return 0;
            }
            catch (TimeoutException)
            {
                return 0;
            }
        }

        public void Dispose() => port.Dispose();
    }
}

/// <summary>
/// Simuliertes serielles Gerät für Tests und Vorführungen: antwortet auf eine Abfrage (oder von selbst beim Öffnen) mit
/// festen Daten, auf Wunsch in Stücken mit Pausen. Was gesendet wird, steht in <see cref="Written"/>.
/// </summary>
public sealed class SerialSimulator : ISerialPorts
{
    private readonly Func<string, string?> _reply;

    /// <summary>
    /// <paramref name="reply"/> bekommt alles, was seit der letzten Antwort gesendet wurde (als Latin-1-Text, beim Öffnen
    /// leer), und liefert die Antwort des Geräts (null = keine).
    /// </summary>
    public SerialSimulator(Func<string, string?> reply, params string[] ports)
    {
        ArgumentNullException.ThrowIfNull(reply);
        _reply = reply;
        Ports = ports.Length == 0 ? ["SIM1"] : ports;
    }

    /// <summary>Die simulierten Ports.</summary>
    public IReadOnlyList<string> Ports { get; }

    /// <summary>Alles, was an das Gerät gesendet wurde.</summary>
    public StringBuilder Written { get; } = new();

    /// <summary>Antworten in Stücken dieser Größe (Zeichen); 0 = auf einmal.</summary>
    public int ChunkSize { get; init; }

    /// <summary>Pause vor jedem Stück.</summary>
    public TimeSpan ChunkDelay { get; init; }

    /// <summary>Die Einstellungen beim letzten Öffnen.</summary>
    public SerialPortSettings? LastSettings { get; private set; }

    /// <inheritdoc/>
    public IReadOnlyList<string> Names() => Ports;

    /// <inheritdoc/>
    public ISerialChannel Open(SerialPortSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Ports.Contains(settings.PortName, StringComparer.OrdinalIgnoreCase))
            throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_OpenFailed, settings.PortName, "-"));
        LastSettings = settings;
        return new Channel(this);
    }

    private sealed class Channel : ISerialChannel
    {
        private readonly SerialSimulator _owner;
        private readonly Queue<byte> _pending = new();
        private readonly StringBuilder _sinceReply = new();

        public Channel(SerialSimulator owner)
        {
            _owner = owner;
            Enqueue(owner._reply(""));
        }

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string text = Encoding.Latin1.GetString(data.Span);
            _owner.Written.Append(text);
            _sinceReply.Append(text);
            Enqueue(_owner._reply(_sinceReply.ToString()));
            return Task.CompletedTask;
        }

        public async Task<int> ReadAsync(Memory<byte> buffer, TimeSpan wait, CancellationToken ct)
        {
            if (_pending.Count == 0)
            {
                await Task.Delay(wait < TimeSpan.FromMilliseconds(20) ? wait : TimeSpan.FromMilliseconds(20), ct).ConfigureAwait(false);
                return 0;
            }
            if (_owner.ChunkDelay > TimeSpan.Zero) await Task.Delay(_owner.ChunkDelay, ct).ConfigureAwait(false);
            int count = Math.Min(buffer.Length, _owner.ChunkSize > 0 ? _owner.ChunkSize : _pending.Count);
            count = Math.Min(count, _pending.Count);
            var span = buffer.Span;
            for (int i = 0; i < count; i++) span[i] = _pending.Dequeue();
            return count;
        }

        private void Enqueue(string? reply)
        {
            if (reply is null) return;
            _sinceReply.Clear();
            foreach (var b in Encoding.Latin1.GetBytes(reply)) _pending.Enqueue(b);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Ergebnis einer seriellen Eingabe.</summary>
/// <param name="Value">Der Wert (nach Start-/Stopptext, Ausschnitt und Leerraum).</param>
/// <param name="Received">Alles Empfangene (für die Anzeige im Editor).</param>
public sealed record SerialReadResult(string Value, string Received);

/// <summary>
/// Liest einen Wert von einem seriellen Gerät nach <see cref="SerialInputSettings"/> (B17, DR-432 … DR-440): öffnen,
/// Initialisierung senden, abfragen (einmal oder wiederholt), empfangen bis zu einer der Endbedingungen, dann Start-/
/// Stopptext, Ausschnitt und Leerraum anwenden. Daten werden als Latin-1 gelesen (ein Byte je Zeichen).
/// </summary>
public static class SerialReader
{
    /// <summary>Liest einen Wert.</summary>
    /// <exception cref="IOException">Port nicht zu öffnen, keine Daten innerhalb der Zeit oder Stopptext fehlt (übersetzte Meldung).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static async Task<SerialReadResult> ReadAsync(ISerialPorts ports, SerialInputSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(settings);
        var port = settings.Port ?? new SerialPortSettings();
        using var channel = await Task.Run(() => ports.Open(port), ct).ConfigureAwait(false);
        return await ReadAsync(channel, settings, ct).ConfigureAwait(false);
    }

    /// <summary>Liest einen Wert über eine schon geöffnete Verbindung.</summary>
    public static async Task<SerialReadResult> ReadAsync(ISerialChannel channel, SerialInputSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(settings);
        string? init = Decode(settings.InitData), poll = Decode(settings.PollData);
        string? start = Decode(settings.StartText), stop = Decode(settings.StopText), end = Decode(settings.EndText);
        int timeout = Math.Clamp(settings.TimeoutMs, 1, SerialInputSettings.MaxTimeoutMs);
        int? count = settings.CharacterCount is { } c ? Math.Clamp(c, 1, SerialInputSettings.MaxCharacters) : null;
        int? idle = settings.IdleMs is { } i ? Math.Clamp(i, 1, SerialInputSettings.MaxTimeoutMs) : null;
        int? pollInterval = settings.PollIntervalMs is { } p ? Math.Clamp(p, 10, SerialInputSettings.MaxTimeoutMs) : null;

        if (init is { Length: > 0 }) await channel.WriteAsync(Encoding.Latin1.GetBytes(init), ct).ConfigureAwait(false);
        if (poll is { Length: > 0 }) await channel.WriteAsync(Encoding.Latin1.GetBytes(poll), ct).ConfigureAwait(false);

        var received = new StringBuilder();
        var buffer = new byte[1024];
        var clock = Stopwatch.StartNew();
        long lastData = -1, lastPoll = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long now = clock.ElapsedMilliseconds;
            if (now >= timeout) break;
            if (Complete(received, start, stop, end, count)) break;
            if (idle is { } quiet && lastData >= 0 && now - lastData >= quiet) break;
            if (poll is { Length: > 0 } && pollInterval is { } interval && received.Length == 0 && now - lastPoll >= interval)
            {
                await channel.WriteAsync(Encoding.Latin1.GetBytes(poll), ct).ConfigureAwait(false);
                lastPoll = now;
            }
            int wait = (int)Math.Min(timeout - now, Math.Min(idle ?? 100, 100));
            int read = await channel.ReadAsync(buffer, TimeSpan.FromMilliseconds(Math.Max(1, wait)), ct).ConfigureAwait(false);
            if (read > 0)
            {
                received.Append(Encoding.Latin1.GetString(buffer, 0, read));
                lastData = clock.ElapsedMilliseconds;
                if (received.Length > SerialInputSettings.MaxCharacters) break;
            }
        }
        string all = received.ToString();
        if (all.Length == 0)
            throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_NoData, settings.Port?.PortName ?? "", timeout));
        return new SerialReadResult(Extract(all, settings, start, stop, end, count), all);
    }

    /// <summary>Ist der Empfang nach den Endbedingungen fertig?</summary>
    private static bool Complete(StringBuilder received, string? start, string? stop, string? end, int? count)
    {
        if (received.Length == 0) return false;
        string text = received.ToString();
        int from = 0;
        if (start is { Length: > 0 })
        {
            int s = text.IndexOf(start, StringComparison.Ordinal);
            if (s < 0) return false;
            from = s + start.Length;
        }
        if (stop is { Length: > 0 }) return text.IndexOf(stop, from, StringComparison.Ordinal) >= 0;
        if (end is { Length: > 0 } && text.IndexOf(end, from, StringComparison.Ordinal) >= 0) return true;
        if (count is { } n && text.Length - from >= n) return true;
        return false;
    }

    /// <summary>Der Wert aus allem Empfangenen.</summary>
    internal static string Extract(string all, SerialInputSettings settings, string? start, string? stop, string? end, int? count)
    {
        string text = all;
        if (start is { Length: > 0 })
        {
            int s = text.IndexOf(start, StringComparison.Ordinal);
            if (s >= 0) text = text[(s + start.Length)..];
        }
        if (stop is { Length: > 0 })
        {
            int e = text.IndexOf(stop, StringComparison.Ordinal);
            if (e < 0) throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_StopMissing, settings.StopText ?? ""));
            text = text[..e];
        }
        else if (end is { Length: > 0 })
        {
            int e = text.IndexOf(end, StringComparison.Ordinal);
            if (e >= 0) text = settings.IncludeEndText ? text[..(e + end.Length)] : text[..e];
        }
        if (count is { } n && text.Length > n) text = text[..n];
        if (settings.FilterStart is { } first || settings.FilterEnd is not null)
        {
            int from = Math.Clamp((settings.FilterStart ?? 1) - 1, 0, text.Length);
            int to = Math.Clamp(settings.FilterEnd ?? text.Length, from, text.Length);
            text = text[from..to];
        }
        return settings.Trim ? text.Trim() : text;
    }

    /// <summary>Text in der Sonderzeichen-Syntax (<c>&lt;CR&gt;</c>, <c>&lt;#0D&gt;</c>) als Zeichen; null bleibt null.</summary>
    internal static string? Decode(string? text) => text is null ? null : SpecialCharacters.Decode(text);
}

/// <summary>Drucken über eine serielle Schnittstelle (B17, IC-539; Bluetooth-Drucker über ihre serielle Verbindung, IC-538).</summary>
public static class SerialTransport
{
    /// <summary>Höchstdauer für das Senden.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(60);

    /// <summary>Sendet die Daten an <paramref name="address"/> („COM3:9600,8,N,1“).</summary>
    /// <exception cref="IOException">Adresse ungültig, Port nicht zu öffnen oder Senden gescheitert (übersetzte Meldung).</exception>
    public static async Task SendAsync(ISerialPorts ports, string address, byte[] data, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(data);
        var settings = SerialPortSettings.ParseAddress(address)
            ?? throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_AddressInvalid, address ?? ""));
        using var channel = await Task.Run(() => ports.Open(settings), ct).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        ct.ThrowIfCancellationRequested();
        // Ab hier kann der Drucker schon Daten haben: Fehler und Abbruch sind „unklar“, nicht „nicht gesendet“
        try
        {
            const int chunk = 4096;
            for (int offset = 0; offset < data.Length; offset += chunk)
                await channel.WriteAsync(data.AsMemory(offset, Math.Min(chunk, data.Length - offset)), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            throw new SendCanceledException(ex, ct);
        }
        catch (OperationCanceledException ex)
        {
            throw new TransportException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_SendTimeout, settings.PortName, (int)Timeout.TotalSeconds), SendState.Unclear, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            throw new TransportException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Serial_SendFailed, settings.PortName, ex.Message), SendState.Unclear, ex);
        }
    }
}
