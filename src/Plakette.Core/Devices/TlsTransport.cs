// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Core.Devices;

/// <summary>
/// Verschlüsselter Netzwerkdruck über TLS (B17, Kapitel 14 IC-344, IC-518): Standard-Port 9143, das Zertifikat des
/// Druckers ist über seinen SHA-256-Fingerabdruck festgelegt („gepinnt“). Drucker haben meist selbst ausgestellte
/// Zertifikate; deshalb zählt nur der Fingerabdruck, nicht die Kette. Ein anderer Fingerabdruck bricht ab, bevor Daten
/// gesendet werden.
/// </summary>
public static class TlsTransport
{
    /// <summary>Standard-Port für verschlüsselte Rohdaten.</summary>
    public const int DefaultPort = 9143;

    /// <summary>Höchstdauer für Verbindung, Aushandlung und jedes Stück beim Schreiben.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(10);

    /// <summary>„host“ bzw. „host:port“ (IPv6 in Klammern) in Host und Port; ohne Port gilt <see cref="DefaultPort"/>.</summary>
    public static (string Host, int Port)? ParseAddress(string address)
    {
        if (NetworkTransport.ParseAddress(address) is not { } target) return null;
        var text = address.Trim();
        bool explicitPort = text.StartsWith('[') ? text.Contains("]:", StringComparison.Ordinal)
            : text.Count(c => c == ':') == 1;
        return explicitPort ? target : (target.Host, DefaultPort);
    }

    /// <summary>Fingerabdruck eines Zertifikats: SHA-256 der DER-Daten als Hex in Großbuchstaben.</summary>
    public static string Fingerprint(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    /// <summary>Fingerabdruck in einheitlicher Schreibweise (ohne „:“, Leerraum, Bindestriche; Großbuchstaben); null bei ungültiger Angabe.</summary>
    public static string? NormalizeFingerprint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = new string(text.Where(c => !char.IsWhiteSpace(c) && c is not ':' and not '-').ToArray()).ToUpperInvariant();
        return clean.Length == 64 && clean.All(Uri.IsHexDigit) ? clean : null;
    }

    /// <summary>Liest den Fingerabdruck des Druckers (zum Bestätigen beim Einrichten), ohne Daten zu senden.</summary>
    /// <exception cref="IOException">Nicht erreichbar oder keine TLS-Gegenstelle (übersetzte Meldung).</exception>
    public static async Task<string> FetchFingerprintAsync(string address, CancellationToken ct)
    {
        string? seen = null;
        await ConnectAsync(address, certificate =>
        {
            seen = Fingerprint(certificate);
            return true;
        }, async (_, _) => await Task.CompletedTask.ConfigureAwait(false), ct).ConfigureAwait(false);
        return seen ?? throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Tls_NoCertificate, address));
    }

    /// <summary>Sendet die Daten verschlüsselt; der Fingerabdruck des Druckers muss <paramref name="fingerprint"/> sein.</summary>
    /// <exception cref="IOException">Adresse ungültig, nicht erreichbar, falsches Zertifikat oder Senden gescheitert (übersetzte Meldung).</exception>
    public static async Task SendAsync(string address, string fingerprint, byte[] data, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        var expected = NormalizeFingerprint(fingerprint)
            ?? throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Tls_FingerprintInvalid, fingerprint ?? ""));
        string? actual = null;
        bool started = false;
        await ConnectAsync(address, certificate =>
        {
            actual = Fingerprint(certificate);
            return string.Equals(actual, expected, StringComparison.Ordinal);
        }, async (stream, token) =>
        {
            const int chunk = 64 * 1024;
            token.ThrowIfCancellationRequested();
            started = true;
            for (int offset = 0; offset < data.Length; offset += chunk)
                await stream.WriteAsync(data.AsMemory(offset, Math.Min(chunk, data.Length - offset)), token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
            await stream.ShutdownAsync().ConfigureAwait(false);
            await DrainAsync(stream).ConfigureAwait(false);
        }, ct, () => actual, () => started).ConfigureAwait(false);
    }

    /// <summary>
    /// Liest nach dem Senden, bis der Drucker schließt (höchstens 2 s): Ungelesene Daten der Gegenstelle (z. B. Sitzungs-
    /// Tickets von TLS 1.3) ließen das Schließen sonst als Reset ankommen, und der Drucker verwürfe den Auftrag.
    /// </summary>
    private static async Task DrainAsync(SslStream stream)
    {
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var buffer = new byte[1024];
        try
        {
            while (await stream.ReadAsync(buffer, grace.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Alles ist geschrieben; ob der Drucker sauber schließt, ändert nichts mehr
        }
    }

    private static async Task ConnectAsync(string address, Func<X509Certificate, bool> accept, Func<SslStream, CancellationToken, Task> work,
        CancellationToken ct, Func<string?>? actual = null, Func<bool>? started = null)
    {
        ct.ThrowIfCancellationRequested();
        if (ParseAddress(address ?? "") is not { } target)
            throw new IOException(string.Format(CultureInfo.CurrentCulture, PrinterStrings.Transport_Network_InvalidAddress, address?.Trim() ?? ""));
        string endpoint = target.Host.Contains(':', StringComparison.Ordinal) ? $"[{target.Host}]:{target.Port}" : $"{target.Host}:{target.Port}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(target.Host, target.Port, timeout.Token).ConfigureAwait(false);
            await using var ssl = new SslStream(client.GetStream(), false, (_, certificate, _, _) => certificate is not null && accept(certificate));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = target.Host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, timeout.Token).ConfigureAwait(false);
            await work(ssl, timeout.Token).ConfigureAwait(false);
        }
        catch (AuthenticationException ex)
        {
            if (actual?.Invoke() is { } seen)
                throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Tls_FingerprintMismatch, endpoint, seen), ex);
            throw new IOException(string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Tls_HandshakeFailed, endpoint, ex.Message), ex);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            if (started?.Invoke() == true) throw new SendCanceledException(ex, ct);
            throw new OperationCanceledException(ex.Message, ex, ct);
        }
        catch (OperationCanceledException ex)
        {
            throw TransportException.After(started?.Invoke() == true, string.Format(CultureInfo.CurrentCulture, PrinterStrings.Transport_Network_Timeout, endpoint, (int)Timeout.TotalSeconds), ex);
        }
        catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
        {
            throw TransportException.After(started?.Invoke() == true, string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Tls_Failed, endpoint, ex.Message), ex);
        }
    }
}
