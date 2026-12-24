// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Plakette.Core.Resources;

namespace Plakette.Core.Printing;

/// <summary>Senden an einen Netzwerkdrucker über TCP (Standard-Port 9100).</summary>
/// <remarks>
/// <para>
/// Die Daten gehen roh über eine eigene Verbindung je Auftrag: verbinden, in Stücken schreiben, Senderichtung schließen
/// (der Drucker sieht das Ende des Auftrags), dann kurz lesen und verwerfen, bis der Drucker die Verbindung schließt,
/// erst danach trennen. Ohne dieses Lesen ginge beim Schließen mit ungelesenen Antwortdaten (z. B. einer Statusmeldung
/// des Druckers) ein Reset an den Drucker, und noch nicht übertragene Daten wären verloren, obwohl das Senden scheinbar
/// geklappt hat.
/// </para>
/// <para>
/// <see cref="Timeout"/> gilt für den Verbindungsaufbau und als Höchstdauer ohne Fortschritt beim Schreiben: Nach jedem
/// geschriebenen Stück beginnt die Frist neu. Ein großer Auftrag an einen Drucker, der langsam, aber stetig annimmt,
/// darf also länger dauern; erst wenn sich <see cref="Timeout"/> lang nichts bewegt, ist das eine Zeitüberschreitung.
/// Auf das Schließen durch den Drucker wird nur <see cref="CloseGrace"/> lang gewartet: Hält er die Verbindung offen,
/// gilt der Auftrag trotzdem als gesendet (alle Daten sind geschrieben, die Senderichtung ist geschlossen).
/// </para>
/// <para>
/// Setzt der Drucker die Verbindung zurück (Reset), ist das immer eine <see cref="IOException"/>. Geschieht es, nachdem
/// alle Daten geschrieben sind, lautet die Meldung eigens, dass unklar ist, ob der Auftrag vollständig ankam: „Geschrieben“
/// heißt nur, dass die Daten im Sendepuffer des Systems liegen – bestätigt die Gegenstelle sie, kann sie sie trotzdem
/// ungelesen verwerfen (z. B. ein Drucker im Fehlerzustand, der den Auftrag abbricht). Ein Reset nach einem vollständig
/// gedruckten Auftrag (hartes Schließen) sieht für den Sender genauso aus; deshalb bittet die Meldung, am Drucker zu
/// prüfen, bevor erneut gedruckt wird, statt den Auftrag als gesendet oder als sicher verloren zu melden.
/// </para>
/// </remarks>
public static class NetworkTransport
{
    /// <summary>Standard-Port der Rohdaten-Schnittstelle.</summary>
    public const int DefaultPort = 9100;

    /// <summary>Höchstdauer für den Verbindungsaufbau und für jedes Stück beim Schreiben (Zeit ohne Fortschritt).</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Wartezeit nach dem Schreiben, bis der Drucker die Verbindung schließt; danach gilt der Auftrag als gesendet.</summary>
    internal static TimeSpan CloseGrace { get; } = TimeSpan.FromSeconds(2);

    /// <summary>Größe der Stücke beim Schreiben; nach jedem Stück beginnt die Frist <see cref="Timeout"/> neu.</summary>
    private const int ChunkSize = 64 * 1024;

    /// <summary>Längster zulässiger Host-Name (DNS).</summary>
    private const int MaxHostLength = 253;

    /// <summary>„host“ oder „host:port“ (IPv6 in eckigen Klammern) in Host und Port; null bei einer ungültigen Adresse.</summary>
    /// <remarks>
    /// Leerzeichen am Anfang und Ende zählen nicht, im Innern machen sie die Adresse ungültig. Der Port ist eine Zahl von
    /// 1 bis 65535, ohne Angabe gilt <see cref="DefaultPort"/>. Eine IPv6-Adresse ohne Klammern (z. B. „fe80::1“) gilt
    /// als Host mit Standard-Port. Der Host einer IPv6-Adresse kommt ohne Klammern zurück. Adressen, die kein einzelnes
    /// Gerät meinen, sind ungültig: „0.0.0.0“ und „::“ (würden unter Linux/macOS den eigenen Rechner erreichen),
    /// Broadcast und Multicast. Ebenso ungültig ist ein Host, dessen letzter Teil nur aus Ziffern besteht, ohne eine
    /// IPv4-Adresse zu sein (z. B. „192.168.1.300“, „1.2.3.4.5“): Das ist ein Tippfehler, kein Name.
    /// </remarks>
    public static (string Host, int Port)? ParseAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var text = address.Trim();

        if (text.StartsWith('['))
        {
            // [IPv6] oder [IPv6]:port
            int close = text.IndexOf(']', StringComparison.Ordinal);
            if (close < 0) return null;
            var inner = text[1..close];
            if (!IsIPv6(inner)) return null;
            var rest = text[(close + 1)..];
            if (rest.Length == 0) return (inner, DefaultPort);
            if (rest[0] != ':') return null;
            return ParsePort(rest[1..]) is { } bracketPort ? (inner, bracketPort) : null;
        }

        int firstColon = text.IndexOf(':', StringComparison.Ordinal);
        if (firstColon < 0) return IsHost(text) ? (text, DefaultPort) : null;

        // Mehrere Doppelpunkte: nur als IPv6-Adresse ohne Port gültig
        if (text.IndexOf(':', firstColon + 1) >= 0) return IsIPv6(text) ? (text, DefaultPort) : null;

        var host = text[..firstColon];
        if (!IsHost(host)) return null;
        return ParsePort(text[(firstColon + 1)..]) is { } port ? (host, port) : null;
    }

    /// <summary>Sendet die Daten. Fehler als <see cref="IOException"/> mit übersetzter Meldung.</summary>
    /// <exception cref="IOException">
    /// Adresse ungültig, Drucker nicht erreichbar, Zeitüberschreitung oder Verbindungsabbruch – auch ein Reset durch den
    /// Drucker nach dem Schreiben aller Daten (eigene Meldung: unklar, ob der Auftrag vollständig ankam). Ab dem ersten
    /// gesendeten Byte ist es eine <see cref="TransportException"/> mit <see cref="SendState.Unclear"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="ct"/> wurde abgebrochen, bevor das erste Byte gesendet war. Danach bricht ein Abbruch das Senden
    /// nicht mehr ab (SEC-038): ein halber ZPL-Datenstrom ließe den Drucker mitten in einem Format stehen, und der nächste
    /// Auftrag verschmölze damit. Der Auftrag geht zu Ende; nur eine Zeitüberschreitung ohne Fortschritt beendet ihn, dann
    /// mit <see cref="IOException"/> „teilweise gesendet“, nachdem Plakette den Drucker über eine eigene Verbindung gebeten
    /// hat, den unvollständigen Auftrag zu verwerfen (<c>~JA</c>).
    /// </exception>
    public static Task SendAsync(string address, byte[] data, CancellationToken ct) => SendAsync(address, data, true, ct);

    /// <summary>
    /// Wie <see cref="SendAsync(string, byte[], CancellationToken)"/>; <paramref name="discardIncomplete"/> = false schickt
    /// nach einem mitten im Datenstrom abgebrochenen Auftrag kein <c>~JA</c> (Spezifikation 0.3 §4.2, §10.4: Daten in einer
    /// anderen Sprache als ZPL – nie ZPL an ein Gerät einer anderen Sprache). Die Meldung „teilweise gesendet“ sagt dann,
    /// dass nichts verworfen wurde und der unvollständige Auftrag am Drucker zu löschen ist.
    /// </summary>
    /// <exception cref="IOException">
    /// Wie <see cref="SendAsync(string, byte[], CancellationToken)"/>; nach einem mitten im Datenstrom abgebrochenen Auftrag
    /// ohne <c>~JA</c> mit eigener Meldung (<see cref="DeviceStrings.Device_Transport_PartialNotDiscarded"/>).
    /// </exception>
    /// <exception cref="OperationCanceledException">Wie <see cref="SendAsync(string, byte[], CancellationToken)"/>.</exception>
    public static Task SendAsync(string address, byte[] data, bool discardIncomplete, CancellationToken ct) =>
        SendAsync(address, data, Timeout, CloseGrace, discardIncomplete, ct);

    /// <summary>Wie <see cref="SendAsync(string, byte[], CancellationToken)"/>, mit eigener Höchstdauer (Tests).</summary>
    internal static Task SendAsync(string address, byte[] data, TimeSpan timeout, CancellationToken ct) =>
        SendAsync(address, data, timeout, CloseGrace, true, ct);

    /// <summary>
    /// Wie <see cref="SendAsync(string, byte[], CancellationToken)"/>, mit eigener Höchstdauer und eigener Wartezeit auf
    /// das Schließen durch den Drucker (Tests).
    /// </summary>
    internal static Task SendAsync(string address, byte[] data, TimeSpan timeout, TimeSpan closeGrace, CancellationToken ct) =>
        SendAsync(address, data, timeout, closeGrace, true, ct);

    /// <summary>
    /// Wie <see cref="SendAsync(string, byte[], bool, CancellationToken)"/>, mit eigener Höchstdauer und eigener Wartezeit
    /// auf das Schließen durch den Drucker (Tests).
    /// </summary>
    internal static async Task SendAsync(string address, byte[] data, TimeSpan timeout, TimeSpan closeGrace, bool discardIncomplete, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        if (ParseAddress(address ?? "") is not { } target)
            throw new IOException(Format(PrinterStrings.Transport_Network_InvalidAddress, address?.Trim() ?? ""));

        var endpoint = DisplayEndpoint(target.Host, target.Port);
        // Verbinden: Abbruch des Aufrufers und Frist; Schreiben: nur noch die Frist ohne Fortschritt (CancelAfter setzt den
        // Zeitgeber je Stück neu) – ist das erste Byte unterwegs, geht der Auftrag zu Ende (SEC-038)
        using var connectSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectSource.CancelAfter(timeout);
        using var writeSource = new CancellationTokenSource();
        bool started = false, written = false;
        long sent = 0;
        try
        {
            // Ohne Adressfamilie: IPv6 mit doppeltem Stapel, wo vorhanden, sonst IPv4; ein Name wird aufgelöst und
            // jede seiner Adressen der Reihe nach versucht
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(target.Host, target.Port, connectSource.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            // Letzte Gelegenheit für einen sauberen Abbruch: noch ist nichts gesendet
            ct.ThrowIfCancellationRequested();
            started = true;
            for (int offset = 0; offset < data.Length; offset += ChunkSize)
            {
                writeSource.CancelAfter(timeout);
                int length = Math.Min(ChunkSize, data.Length - offset);
                await stream.WriteAsync(data.AsMemory(offset, length), writeSource.Token).ConfigureAwait(false);
                sent = offset + length;
            }
            written = true;
            if (ct.IsCancellationRequested)
                Trace.TraceInformation(string.Create(CultureInfo.InvariantCulture,
                    $"Plakette: Abbruch während des Sendens an {endpoint} – Auftrag zu Ende gesendet statt halb."));
            // Senderichtung schließen: der Drucker erhält das Ende der Daten, bevor die Verbindung abgebaut wird
            client.Client.Shutdown(SocketShutdown.Send);
            await DrainAsync(stream, endpoint, closeGrace, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (written && FindSocketError(ex) is { } reset && IsResetAfterSend(reset))
        {
            // Alle Daten sind geschrieben, aber ob der Drucker sie gelesen hat, ist nicht feststellbar: Auch eine leere
            // Sendewarteschlange hieße nur, dass sein System sie bestätigt hat. Weder „gesendet“ (Auftrag kann verloren
            // sein) noch „unterbrochen“ (verleitet zum Nachdrucken eines vielleicht schon gedruckten Auftrags)
            throw new TransportException(Format(PrinterStrings.Transport_Network_ResetAfterSend, endpoint), SendState.Unclear, ex);
        }
        catch (OperationCanceledException ex) when (!started && ct.IsCancellationRequested)
        {
            // Mit dem Token des Aufrufers (nicht dem verknüpften), damit er den eigenen Abbruch erkennt
            throw new OperationCanceledException(ex.Message, ex, ct);
        }
        catch (Exception ex) when (started && !written && ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // Mitten im Datenstrom abgebrochen (Zeitüberschreitung, Verbindung verloren): den Drucker aufräumen lassen –
            // ~JA nur bei ZPL-Daten (Spezifikation 0.3 §4.2); sonst sagt die Meldung, dass nichts verworfen wurde und der
            // unvollständige Auftrag am Drucker gelöscht werden muss
            if (!discardIncomplete)
                throw new TransportException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Transport_PartialNotDiscarded, endpoint, sent, data.Length), SendState.Unclear, ex);
            await DiscardIncompleteAsync(target.Host, target.Port, endpoint).ConfigureAwait(false);
            throw new TransportException(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Transport_Partial, endpoint, sent, data.Length), SendState.Unclear, ex);
        }
        catch (OperationCanceledException ex)
        {
            throw TransportException.After(started, Format(PrinterStrings.Transport_Network_Timeout, endpoint, (int)Math.Ceiling(timeout.TotalSeconds)), ex);
        }
        catch (Exception ex) when (FindSocketError(ex) is { } socketError)
        {
            throw TransportException.After(started, Describe(socketError, target.Host, endpoint, (int)Math.Ceiling(timeout.TotalSeconds)), ex);
        }
        catch (IOException ex)
        {
            throw TransportException.After(started, Format(PrinterStrings.Transport_Network_ConnectionLost, endpoint), ex);
        }
        catch (ObjectDisposedException ex)
        {
            throw TransportException.After(started, Format(PrinterStrings.Transport_Network_ConnectionLost, endpoint), ex);
        }
    }

    /// <summary>Befehl, mit dem der Drucker alle Formate im Puffer verwirft, auch ein halb empfangenes (Cancel All).</summary>
    internal static readonly byte[] DiscardCommand = "~JA"u8.ToArray();

    /// <summary>Höchstdauer der Aufräum-Verbindung nach einem abgebrochenen Datenstrom.</summary>
    internal static TimeSpan DiscardTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// SEC-038: Nach einem mitten im Datenstrom abgebrochenen Auftrag über eine eigene Verbindung <c>~JA</c> senden, damit der
    /// Drucker das halbe Format verwirft und der nächste Auftrag nicht damit verschmilzt. Nach bestem Bemühen: scheitert es
    /// (Drucker weg), bleibt es bei der Meldung „teilweise gesendet“.
    /// </summary>
    private static async Task DiscardIncompleteAsync(string host, int port, string endpoint)
    {
        using var limit = new CancellationTokenSource(DiscardTimeout);
        try
        {
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(DiscardCommand, limit.Token).ConfigureAwait(false);
            client.Client.Shutdown(SocketShutdown.Send);
            Trace.TraceWarning(string.Create(CultureInfo.InvariantCulture, $"Plakette: unvollständiger Auftrag an {endpoint} – ~JA zum Verwerfen gesendet."));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            Trace.TraceWarning($"Plakette: ~JA an {endpoint} nicht gesendet: {ex.GetType().Name} {ex.Message}");
        }
    }

    /// <summary>
    /// Liest Antworten und verwirft sie, bis der Drucker die Verbindung schließt (0 Bytes), höchstens
    /// <paramref name="closeGrace"/> lang – sonst setzte das Schließen mit ungelesenen Daten die Verbindung zurück, und
    /// noch gepufferte Auftragsdaten gingen verloren. Schließt der Drucker nicht rechtzeitig, gilt der Auftrag als gesendet.
    /// Ein Abbruch durch den Aufrufer in dieser Zeit beendet nur das Warten: Die Daten sind dann vollständig geschrieben,
    /// ein „Abgebrochen“ verleitete zum Nachdrucken (doppelte Etiketten).
    /// </summary>
    private static async Task DrainAsync(NetworkStream stream, string endpoint, TimeSpan closeGrace, CancellationToken ct)
    {
        using var graceSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        graceSource.CancelAfter(closeGrace);
        var discard = new byte[4096];
        try
        {
            while (await stream.ReadAsync(discard, graceSource.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Trace.TraceInformation(string.Create(CultureInfo.InvariantCulture,
                $"Plakette: Abbruch nach dem vollständigen Senden an {endpoint} – Auftrag gilt als gesendet."));
        }
        catch (OperationCanceledException)
        {
            Trace.TraceInformation(string.Create(CultureInfo.InvariantCulture,
                $"Plakette: Drucker {endpoint} hat die Verbindung nicht innerhalb von {closeGrace.TotalSeconds:0.#} s nach dem Auftrag geschlossen – Auftrag gilt als gesendet."));
        }
    }

    /// <summary>Übersetzte Meldung zu einem Socket-Fehler.</summary>
    private static string Describe(SocketException ex, string host, string endpoint, int timeoutSeconds) => ex.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => Format(PrinterStrings.Transport_Network_Refused, endpoint),
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => Format(PrinterStrings.Transport_Network_HostNotFound, host),
        SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown or SocketError.NetworkDown
            or SocketError.AddressNotAvailable => Format(PrinterStrings.Transport_Network_Unreachable, endpoint),
        SocketError.TimedOut => Format(PrinterStrings.Transport_Network_Timeout, endpoint, timeoutSeconds),
        SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown or SocketError.NotConnected
            or SocketError.NetworkReset => Format(PrinterStrings.Transport_Network_ConnectionLost, endpoint),
        // Seltene Fälle: die Meldung des Systems (kann englisch sein) mit Fehlercode
        _ => Format(PrinterStrings.Transport_Network_Failed, endpoint, ex.Message, (int)ex.SocketErrorCode),
    };

    /// <summary>
    /// Zurückgesetzte oder abgebrochene Verbindung (auch „nicht verbunden“ beim Schließen der Senderichtung nach einem
    /// Reset) – nach dem Schreiben aller Daten ist dann unklar, ob der Auftrag vollständig ankam.
    /// </summary>
    private static bool IsResetAfterSend(SocketException ex) =>
        ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.NotConnected;

    /// <summary>Der Socket-Fehler in der Ausnahme oder ihren inneren Ausnahmen (Streams verpacken ihn in eine IOException).</summary>
    private static SocketException? FindSocketError(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
            if (current is SocketException socket) return socket;
        return null;
    }

    /// <summary>„host:port“, IPv6 als „[addr]:port“.</summary>
    internal static string DisplayEndpoint(string host, int port) =>
        host.Contains(':', StringComparison.Ordinal)
            ? string.Create(CultureInfo.InvariantCulture, $"[{host}]:{port}")
            : string.Create(CultureInfo.InvariantCulture, $"{host}:{port}");

    /// <summary>Port 1 … 65535, nur Ziffern (keine Vorzeichen, keine Leerzeichen).</summary>
    private static int? ParsePort(string text)
    {
        if (text.Length is 0 or > 5) return null;
        foreach (var c in text)
            if (c is < '0' or > '9') return null;
        int port = int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        return port is >= 1 and <= 65535 ? port : null;
    }

    /// <summary>Eine IPv6-Adresse (auch mit Zonenkennung, z. B. „fe80::1%3“), die ein einzelnes Gerät meint.</summary>
    private static bool IsIPv6(string text) =>
        text.Contains(':', StringComparison.Ordinal) && IPAddress.TryParse(text, out var ip)
        && ip.AddressFamily == AddressFamily.InterNetworkV6 && IsSingleDevice(ip);

    /// <summary>
    /// Host-Name oder IPv4-Adresse. Eine IPv4-Adresse gilt nur in der vollen Punktschreibweise „a.b.c.d“ mit vier dezimalen
    /// Teilen 0–255 ohne führende Nullen. Kurz-, Oktal- und Hex-Formen, die das System sonst annimmt („192.168.1“ →
    /// 192.168.0.1, „192.168.001.010“ → 192.168.1.8, „0x0A.0.0.1“), würden ein anderes Gerät ansprechen, als angezeigt wird.
    /// Besteht der letzte Teil nur aus Ziffern, muss es eine solche Adresse sein: Eine Top-Level-Domain aus Ziffern gibt es
    /// nicht (RFC 3696), „192.168.1.300“ oder „1.2.3.4.5“ sind Tippfehler und kein Name.
    /// </summary>
    private static bool IsHost(string text)
    {
        if (!IsHostName(text)) return false;
        // Ein Punkt am Ende macht einen Namen voll qualifiziert („drucker.firma.de.“); eine IPv4-Adresse oder ein rein
        // numerischer letzter Teil mit Punkt am Ende („192.168.1.5.“, „1.2.3.“) ist ein Tippfehler, kein Name
        var core = text.EndsWith('.') ? text[..^1] : text;
        if (IPAddress.TryParse(core, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            return core.Length == text.Length && IsDottedQuad(core) && IsSingleDevice(ip);
        return !IsAsciiDigits(core[(core.LastIndexOf('.') + 1)..]);
    }

    /// <summary>Genau vier dezimale Teile 0–255, jeder ohne führende Null (außer „0“ selbst).</summary>
    private static bool IsDottedQuad(string text)
    {
        var parts = text.Split('.');
        if (parts.Length != 4) return false;
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || !IsAsciiDigits(part)) return false;
            if (part.Length > 1 && part[0] == '0') return false;
            if (int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture) > 255) return false;
        }
        return true;
    }

    /// <summary>Nicht leer und nur ASCII-Ziffern 0–9.</summary>
    private static bool IsAsciiDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    /// <summary>Weder unbestimmt („::“, das ganze Netz 0.0.0.0/8) noch Broadcast noch Multicast (auch als IPv4 in IPv6).</summary>
    private static bool IsSingleDevice(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        // Vergleich der Bytes: eine Zonenkennung („::%3“) macht „::“ nicht zu einem Gerät
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return bytes.Any(b => b != 0) && !ip.IsIPv6Multicast;
        return bytes[0] != 0 && !ip.Equals(IPAddress.Broadcast) && bytes[0] is < 224 or > 239;
    }

    /// <summary>
    /// Host-Name oder IPv4-Adresse: Buchstaben (auch internationalisierte), ASCII-Ziffern, „-“, „_“ und „.“; nicht mit
    /// Punkt oder Bindestrich am Anfang, nicht mit Bindestrich am Ende (ein Punkt am Ende ist erlaubt: voll qualifizierter
    /// Name), keine leeren Teile.
    /// </summary>
    private static bool IsHostName(string text)
    {
        if (text.Length is 0 or > MaxHostLength) return false;
        if (text[0] is '.' or '-' || text[^1] is '-') return false;
        if (text.Contains("..", StringComparison.Ordinal)) return false;
        foreach (var c in text)
            if (!char.IsLetter(c) && !char.IsAsciiDigit(c) && c is not ('-' or '_' or '.')) return false;
        return true;
    }

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
