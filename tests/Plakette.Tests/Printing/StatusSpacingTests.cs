// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Plakette.Core.Devices;
using Plakette.Core.Devices.Status;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;

namespace Plakette.Tests.Printing;

/// <summary>
/// Spezifikation 0.3 §4.5: Der Mindestabstand zweier Statusabfragen an denselben Drucker gilt über Aufträge hinweg und für
/// „Abfragen“ auf der Druckerkarte (eingeschleuste Uhr); die Abfrage anderer Sprachen läuft bei gepinntem Zertifikat über
/// TLS; eine lange unlesbare Antwort steht gekürzt in Meldungen. Nur Simulatoren auf 127.0.0.1.
/// </summary>
public sealed class StatusSpacingTests
{
    /// <summary>Erfundenes Protokoll: Anfrage „?“, Antwort genau 3 Zeichen „OK-“; Mindestabstand 0,5 s wie bei cab JScript.</summary>
    private sealed class FixedProtocol : IPrinterStatusProtocol
    {
        public ReadOnlyMemory<byte> Request => "?"u8.ToArray();
        public TimeSpan MinInterval => TimeSpan.FromMilliseconds(500);
        public int? ExpectedLength(ReadOnlySpan<byte> received) => 3;

        public PrinterStatus Parse(ReadOnlySpan<byte> response) =>
            Encoding.ASCII.GetString(response) == "OK-" ? new PrinterStatus { Raw = "OK-" } : PrinterStatus.Unreadable(Encoding.ASCII.GetString(response));
    }

    /// <summary>Eine Uhr, die bei jedem Warten um die Wartezeit vorspringt (keine echte Wartezeit im Test).</summary>
    private sealed class JumpingClock : TimeProvider
    {
        private long _ticks = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                Interlocked.Add(ref _ticks, dueTime.Ticks);
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
        }
    }

    [Fact]
    public async Task Abstand_ueber_zwei_Auftraege_und_die_Abfrage_der_Druckerkarte()
    {
        var protocol = new FixedProtocol();
        var clock = new JumpingClock();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = new List<byte[]>();
        var server = Task.Run(async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buffer = new byte[64];
                int n = await stream.ReadAsync(buffer);
                if (n > 0 && buffer[0] == (byte)'?')
                {
                    await stream.WriteAsync("OK-"u8.ToArray());
                    continue;
                }
                using var memory = new MemoryStream();
                memory.Write(buffer, 0, n);
                await stream.CopyToAsync(memory);
                lock (received) received.Add(memory.ToArray());
            }
        });
        var address = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        var printer = new PrinterDefinition("n", "Lager", PrinterKind.Network, address);
        var asked = new List<DateTimeOffset>();
        var route = new PrintRoute
        {
            CheckStatus = true,
            ProtocolForTests = protocol,
            Time = clock,
            StatusQuery = (_, _, _, _) =>
            {
                lock (asked) asked.Add(clock.GetUtcNow());
                return Task.FromResult(new PrinterStatus());
            },
        };

        // Zwei Aufträge hintereinander (Hotfolder, Druck-API, wiederholtes Drucken): je vor und nach dem Senden
        Assert.True((await PrintGate.SendAsync(printer, [1], 1, route, CancellationToken.None)).Success);
        Assert.True((await PrintGate.SendAsync(printer, [2], 1, route, CancellationToken.None)).Success);
        Assert.Equal(4, asked.Count);
        for (int i = 1; i < asked.Count; i++) Assert.True(asked[i] - asked[i - 1] >= protocol.MinInterval, $"Abfrage {i}: {asked[i] - asked[i - 1]}");

        // „Abfragen“ auf der Druckerkarte gleich danach wartet auch
        var status = await PrinterQuery.QueryLanguageStatusAsync(printer, protocol, clock, CancellationToken.None);
        Assert.Equal(PrinterState.Ready, status.State);
        Assert.True(clock.GetUtcNow() - asked[^1] >= protocol.MinInterval);

        await server.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal([[1], [2]], received);
    }

    [Fact]
    public async Task Ohne_Mindestabstand_wird_nicht_gewartet()
    {
        var clock = new JumpingClock();
        var start = clock.GetUtcNow();
        await PrinterStatusQuery.WaitForTurnAsync("127.0.0.1:1", TimeSpan.Zero, clock, CancellationToken.None);
        await PrinterStatusQuery.WaitForTurnAsync("127.0.0.1:1", TimeSpan.Zero, clock, CancellationToken.None);
        Assert.Equal(start, clock.GetUtcNow());
        // Mit Abstand: die erste Abfrage sofort, die zweite an derselben Adresse nach 0,5 s, eine andere Adresse sofort
        await PrinterStatusQuery.WaitForTurnAsync("127.0.0.1:2", TimeSpan.FromMilliseconds(500), clock, CancellationToken.None);
        Assert.Equal(start, clock.GetUtcNow());
        await PrinterStatusQuery.WaitForTurnAsync("127.0.0.1:2", TimeSpan.FromMilliseconds(500), clock, CancellationToken.None);
        Assert.Equal(start + TimeSpan.FromMilliseconds(500), clock.GetUtcNow());
        await PrinterStatusQuery.WaitForTurnAsync("127.0.0.1:3", TimeSpan.FromMilliseconds(500), clock, CancellationToken.None);
        Assert.Equal(start + TimeSpan.FromMilliseconds(500), clock.GetUtcNow());
    }

    [Fact]
    public async Task Abfrage_anderer_Sprachen_ueber_TLS_mit_gepinntem_Zertifikat()
    {
        using var certificate = SelfSigned();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var requests = new List<string>();
        var errors = new List<string>();
        var server = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                using var client = await listener.AcceptTcpClientAsync();
                try
                {
                    await using var ssl = new SslStream(client.GetStream());
                    await ssl.AuthenticateAsServerAsync(certificate);
                    var buffer = new byte[16];
                    int n = await ssl.ReadAsync(buffer);
                    if (n == 0)
                    {
                        // Unter Linux und macOS (OpenSSL, TLS 1.3) ist der Handschlag auf der Seite des Druckers schon fertig,
                        // wenn Plakette das Zertifikat prüft und ablehnt: dann kommt nur das Ende der Verbindung, keine Anfrage
                        lock (errors) errors.Add("Ende ohne Anfrage");
                        continue;
                    }
                    lock (requests) requests.Add(Encoding.ASCII.GetString(buffer, 0, n));
                    await ssl.WriteAsync("OK-"u8.ToArray());
                    await ssl.FlushAsync();
                }
                catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
                {
                    // Klartext bzw. abgelehntes Zertifikat: keine Anfrage über TLS
                    lock (errors) errors.Add(ex.GetType().Name);
                }
            }
        });
        var address = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        var printer = new PrinterDefinition("t", "Verschlüsselt", PrinterKind.Network, address) { CertificateSha256 = TlsTransport.Fingerprint(certificate) };

        // Eigene Höchstdauer: Der Handschlag beider Seiten läuft hier im selben Prozess
        var status = await PrinterQuery.QueryLanguageStatusAsync(printer, new FixedProtocol(), null, CancellationToken.None, TimeSpan.FromSeconds(30));
        Assert.Equal(PrinterState.Ready, status.State);
        Assert.Equal(["?"], requests);

        // Falsches Zertifikat: Fehler, nie im Klartext
        await Assert.ThrowsAsync<IOException>(() => PrinterQuery.QueryLanguageStatusAsync(printer with { CertificateSha256 = new string('A', 64) }, new FixedProtocol(), null, CancellationToken.None));
        await server.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(["?"], requests);
        Assert.Single(errors);
    }

    [Fact]
    public void Lange_unlesbare_Antwort_steht_gekuerzt_in_der_Meldung()
    {
        var raw = new string('x', 70_000);
        var status = PrinterStatus.Unreadable(raw);
        Assert.Equal(raw, status.Raw);
        Assert.DoesNotContain(raw[..(PrinterStatus.MaxRawInMessage + 1)], status.Summary, StringComparison.Ordinal);
        Assert.Contains(raw[..PrinterStatus.MaxRawInMessage] + "…", status.Summary, StringComparison.Ordinal);
        Assert.True(status.Summary.Length < PrinterStatus.MaxRawInMessage + 200);
        // Kurze Antworten bleiben ganz
        Assert.Contains("N\\x1B", PrinterStatus.Unreadable("N\u001B").Summary, StringComparison.Ordinal);
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=plakette-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }
}
