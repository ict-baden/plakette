// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Text;
using Plakette.Core.Printing;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing;

/// <summary>
/// Druck-Transporte (Spezifikation §8): Netzwerk nur gegen einen eigenen <see cref="TcpListener"/> auf 127.0.0.1/::1,
/// Datei in einen eigenen Temp-Ordner. Nie an echte Drucker oder fremde Adressen.
/// </summary>
public sealed class TransportTests
{
    // ---------- Adressen ----------

    public static TheoryData<string, string, int> ValidAddresses() => new()
    {
        { "drucker", "drucker", 9100 },
        { "drucker:9101", "drucker", 9101 },
        { "drucker.lager.local", "drucker.lager.local", 9100 },
        { "drucker_2:6101", "drucker_2", 6101 },
        { "192.168.1.20", "192.168.1.20", 9100 },
        { "192.168.1.20:6101", "192.168.1.20", 6101 },
        { "  drucker:9100  ", "drucker", 9100 },
        { "\tdrucker\t", "drucker", 9100 },
        { "drucker:1", "drucker", 1 },
        { "drucker:65535", "drucker", 65535 },
        { "drucker:09100", "drucker", 9100 },
        { "[::1]:9100", "::1", 9100 },
        { "[::1]", "::1", 9100 },
        { "[2001:db8::5]:1", "2001:db8::5", 1 },
        { " [fe80::1%3]:9100 ", "fe80::1%3", 9100 },
        { "fe80::1", "fe80::1", 9100 },
        { "2001:db8::5", "2001:db8::5", 9100 },
        { "drücker-süd", "drücker-süd", 9100 },
        { "10.0.0.255", "10.0.0.255", 9100 },
        { "[::ffff:192.168.1.20]:9100", "::ffff:192.168.1.20", 9100 },
        { "1.0.0.0", "1.0.0.0", 9100 },
        { "drucker2", "drucker2", 9100 },
        { "3drucker.lager", "3drucker.lager", 9100 },
        { "lager.7b", "lager.7b", 9100 },
        // Punkt am Ende: voll qualifizierter Name
        { "drucker.lager.local.", "drucker.lager.local.", 9100 },
        { "drucker.:9101", "drucker.", 9101 },
    };

    [Theory]
    [MemberData(nameof(ValidAddresses))]
    public void Gueltige_Adressen_werden_zerlegt(string address, string host, int port)
    {
        Assert.Equal((host, port), NetworkTransport.ParseAddress(address));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("drucker:")]
    [InlineData(":9100")]
    [InlineData("drucker:0")]
    [InlineData("drucker:65536")]
    [InlineData("drucker:99999999")]
    [InlineData("drucker:-1")]
    [InlineData("drucker:+9100")]
    [InlineData("drucker:9100x")]
    [InlineData("drucker:91 00")]
    [InlineData("drucker: 9100")]
    [InlineData("drucker :9100")]
    [InlineData("dru cker")]
    [InlineData("drucker:9100:1")]
    [InlineData("a:b:c")]
    [InlineData("[::1")]
    [InlineData("[::1]9100")]
    [InlineData("[::1]:")]
    [InlineData("[::1]:0")]
    [InlineData("[::1]:70000")]
    [InlineData("[drucker]:9100")]
    [InlineData("[192.168.1.20]:9100")]
    [InlineData(".drucker")]
    [InlineData("drucker-")]
    [InlineData("drucker..lager")]
    [InlineData("drucker/9100")]
    [InlineData("http://drucker")]
    // Kein einzelnes Gerät: unbestimmt (erreicht unter Linux/macOS den eigenen Rechner), Broadcast, Multicast
    [InlineData("0.0.0.0")]
    [InlineData("0.0.0.0:9100")]
    [InlineData("0")]
    [InlineData("::")]
    [InlineData("[::]")]
    [InlineData("[::]:9100")]
    [InlineData("[::%3]:9100")]
    [InlineData("::ffff:0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1:9100")]
    [InlineData("239.255.255.250")]
    [InlineData("[ff02::1]:9100")]
    // Letzter Teil nur Ziffern, aber keine IPv4-Adresse: Tippfehler, kein Name
    [InlineData("256.256.256.256")]
    [InlineData("192.168.1.300")]
    [InlineData("192.168.1.300:9100")]
    [InlineData("999.1.1.1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("4294967296")]
    [InlineData("drucker.123")]
    // IPv4 bzw. rein numerischer letzter Teil mit Punkt am Ende: Tippfehler, kein Name
    [InlineData("192.168.1.5.")]
    [InlineData("127.0.0.1.:9100")]
    [InlineData("1.2.3.")]
    [InlineData("123.")]
    [InlineData("drucker.123.")]
    // Kurz-, Oktal- und Hex-Formen von IPv4: würden ein anderes Gerät ansprechen als angezeigt
    [InlineData("127.1")]
    [InlineData("192.168.1")]
    [InlineData("192.168.1:9100")]
    [InlineData("10.0.5")]
    [InlineData("192.168.001.010")]
    [InlineData("0177.0.0.01")]
    [InlineData("0x0A.0.0.1")]
    [InlineData("0x7f000001")]
    [InlineData("1")]
    [InlineData("12345")]
    // Netz 0.0.0.0/8 (kein einzelnes Gerät)
    [InlineData("0.1.2.3")]
    // Nur ASCII-Ziffern (keine Ziffern anderer Schriften, z. B. Vollbreite)
    [InlineData("１２７.0.0.1")]
    [InlineData("drucker１")]
    public void Ungueltige_Adressen_ergeben_null(string address)
    {
        Assert.Null(NetworkTransport.ParseAddress(address));
    }

    [Fact]
    public void Standardwerte()
    {
        Assert.Equal(9100, NetworkTransport.DefaultPort);
        Assert.Equal(TimeSpan.FromSeconds(10), NetworkTransport.Timeout);
    }

    // ---------- Netzwerk ----------

    [Fact]
    public async Task Senden_an_eigenen_Listener_kommt_unveraendert_an()
    {
        var data = SampleData(300_000);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var received = ReceiveAllAsync(listener);
            await NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", data, CancellationToken.None);
            Assert.Equal(data, await received.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Senden_ueber_IPv6_kommt_unveraendert_an()
    {
        if (!Socket.OSSupportsIPv6) return;
        var data = Encoding.ASCII.GetBytes("^XA^FO50,50^A0N,40,40^FDPlakette^FS^XZ");
        var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            return; // IPv6 ist im System abgeschaltet
        }
        try
        {
            var received = ReceiveAllAsync(listener);
            await NetworkTransport.SendAsync($"[::1]:{Port(listener)}", data, CancellationToken.None);
            Assert.Equal(data, await received.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Antwortet_die_Gegenstelle_kommen_trotzdem_alle_Daten_an()
    {
        // Ein Drucker, der beim Verbinden etwas sendet (Statusmeldung) und erst verzögert liest: Schließt der Sender mit
        // ungelesenen Daten, setzt das System die Verbindung zurück und gepufferte Auftragsdaten gehen verloren
        var data = SampleData(8_000_000);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var received = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes("PQ OK"));
                await Task.Delay(400);
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                return buffer.ToArray();
            });
            await NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", data, CancellationToken.None);
            var bytes = await received.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(data.Length, bytes.Length);
            Assert.Equal(data, bytes);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Leere_Daten_oeffnen_und_schliessen_die_Verbindung()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var received = ReceiveAllAsync(listener);
            await NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", [], CancellationToken.None);
            Assert.Empty(await received.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Geschlossener_Port_meldet_abgelehnte_Verbindung()
    {
        int port = ClosedPort();

        var ex = await Assert.ThrowsAsync<IOException>(() => NetworkTransport.SendAsync($"127.0.0.1:{port}", [1, 2, 3], CancellationToken.None));
        Assert.Equal($"Der Drucker 127.0.0.1:{port} hat die Verbindung abgelehnt – Adresse und Port prüfen und ob der Drucker eingeschaltet ist.", ex.Message);
    }

    [Theory]
    [InlineData("drucker:0")]
    [InlineData("")]
    [InlineData("dru cker")]
    public async Task Ungueltige_Adresse_meldet_uebersetzten_Fehler(string address)
    {
        var ex = await Assert.ThrowsAsync<IOException>(() => NetworkTransport.SendAsync(address, [1], CancellationToken.None));
        Assert.Contains("ist keine gültige Netzwerkadresse", ex.Message);
        Assert.Contains($"„{address.Trim()}“", ex.Message);
    }

    [Fact]
    public async Task Abbruch_vor_dem_Senden()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NetworkTransport.SendAsync("127.0.0.1:9", [1], cts.Token));
    }

    // Windows wiederholt den Verbindungsaufbau zu einem geschlossenen Port auf 127.0.0.1 etwa 2 s lang, bevor es
    // „abgelehnt“ meldet – so lässt sich ein Abbruch bzw. eine Zeitüberschreitung beim Verbinden zuverlässig auslösen,
    // ohne fremde Adressen. Abbruch und Zeitüberschreitung beim Schreiben prüfen die Tests mit SilentPeer auf jedem System.

    /// <summary>
    /// Sendet an einen geschlossenen Port, bis Abbruch bzw. Zeitüberschreitung schneller war als das „abgelehnt“ von Windows: Steht der
    /// Testprozess auf einem ausgelasteten Rechner 2 s lang still, kommt sonst dieses zuerst.
    /// </summary>
    private static async Task<Exception> BeforeRefusal(Func<string, Task> send)
    {
        for (int attempt = 1; ; attempt++)
        {
            string address = $"127.0.0.1:{ClosedPort()}";
            var ex = await Record.ExceptionAsync(() => send(address));
            Assert.NotNull(ex);
            if (attempt == 5 || !(ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })) return ex;
        }
    }

    [WindowsFact]
    public async Task Abbruch_waehrend_des_Verbindens_ist_kein_Fehler_sondern_Abbruch()
    {
        var token = CancellationToken.None;
        var ex = await BeforeRefusal(async address =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            token = cts.Token;
            await NetworkTransport.SendAsync(address, [1], token);
        });
        Assert.Equal(token, Assert.IsAssignableFrom<OperationCanceledException>(ex).CancellationToken);
    }

    [WindowsFact]
    public async Task Zeitueberschreitung_beim_Verbinden_meldet_uebersetzten_Fehler()
    {
        string target = "";
        var ex = await BeforeRefusal(address => NetworkTransport.SendAsync(target = address, [1], TimeSpan.FromMilliseconds(300), CancellationToken.None));
        Assert.Equal($"Der Drucker {target} hat nicht innerhalb von 1 Sekunden geantwortet.", Assert.IsType<IOException>(ex, exactMatch: false).Message);
    }

    /// <summary>
    /// Höchstdauer ohne Fortschritt für die Fälle mit einer Gegenstelle, die nicht liest: 1 s statt knapper 200 ms, damit unter
    /// Last schon der Verbindungsaufbau zu 127.0.0.1 sie nicht aufbraucht (C13); die Aussage – Schreiben hängt, Abbruch mit
    /// „teilweise gesendet“ – bleibt gleich.
    /// </summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(1);

    // Überall zuverlässig: Die Gegenstelle nimmt die Verbindung an, liest aber nicht. Mit 64 MB ist jeder Socket-Puffer
    // voll, das Schreiben hängt sicher, bis Höchstdauer oder Abbruch greifen.

    [Fact]
    public async Task Zeitueberschreitung_beim_Schreiben_meldet_teilweise_gesendet()
    {
        // SEC-038: mitten im Datenstrom – nicht nur „keine Antwort“, sondern ausdrücklich „teilweise gesendet“
        await using var peer = await SilentPeer.StartAsync();
        var ex = await Assert.ThrowsAsync<TransportException>(() =>
            NetworkTransport.SendAsync(peer.Address, new byte[64 * 1024 * 1024], StallTimeout, CancellationToken.None));
        Assert.StartsWith($"Die Verbindung zum Drucker {peer.Address} brach nach ", ex.Message, StringComparison.Ordinal);
        Assert.Contains("von 67108864 Bytes ab", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Abbruch_beim_Schreiben_sendet_den_Auftrag_zu_Ende_statt_halb()
    {
        // SEC-038: Ein Abbruch nach dem ersten Byte darf keinen halben ZPL-Datenstrom hinterlassen (der Drucker stünde mitten
        // in einem Format, der nächste Auftrag verschmölze damit): Die Gegenstelle liest erst nach dem Abbruch – alles kommt an
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var data = new byte[64 * 1024 * 1024];
            data[^1] = 0x5A;
            using var cts = new CancellationTokenSource();
            var receive = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                await Task.Delay(300);
                await cts.CancelAsync();
                await Task.Delay(200);
                using var buffer = new MemoryStream();
                await client.GetStream().CopyToAsync(buffer);
                return buffer.ToArray();
            });
            await NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", data, cts.Token);
            var received = await receive.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(cts.IsCancellationRequested);
            Assert.Equal(data.Length, received.Length);
            Assert.Equal(0x5A, received[^1]);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Nach_einem_abgebrochenen_Datenstrom_verwirft_der_Drucker_den_halben_Auftrag()
    {
        // SEC-038: eigene Verbindung mit ~JA, damit das halbe Format nicht mit dem nächsten Auftrag verschmilzt
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var first = listener.AcceptTcpClientAsync();
            var cleanup = Task.Run(async () =>
            {
                using var stalled = await first;
                using var client = await listener.AcceptTcpClientAsync();
                using var buffer = new MemoryStream();
                await client.GetStream().CopyToAsync(buffer);
                return Encoding.ASCII.GetString(buffer.ToArray());
            });
            await Assert.ThrowsAsync<TransportException>(() =>
                NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", new byte[64 * 1024 * 1024], StallTimeout, CancellationToken.None));
            Assert.Equal("~JA", await cleanup.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Schliesst_die_Gegenstelle_nicht_gilt_der_Auftrag_nach_der_Wartezeit_als_gesendet()
    {
        // Alles gelesen, aber die Verbindung bleibt offen (z. B. ein Druckserver mit eigener Leerlaufzeit): Das ist kein
        // Fehler – sonst würde der Benutzer nachdrucken und erhielte doppelte Etiketten
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var release = new CancellationTokenSource();
        try
        {
            var peer = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var buffer = new MemoryStream();
                await client.GetStream().CopyToAsync(buffer);
                await Task.Delay(Timeout.InfiniteTimeSpan, release.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                return buffer.ToArray();
            });
            var address = $"127.0.0.1:{Port(listener)}";
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await NetworkTransport.SendAsync(address, [1, 2, 3], TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(300), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(30));
            watch.Stop();
            Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(250), $"Wartezeit nicht abgewartet: {watch.Elapsed}");
            Assert.False(peer.IsCompleted);
            release.Cancel();
            Assert.Equal([1, 2, 3], await peer.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Abbruch_nach_dem_vollstaendigen_Senden_gilt_als_gesendet()
    {
        // Alles ist angekommen, die Gegenstelle hält die Verbindung offen, und der Benutzer bricht während der Wartezeit
        // ab: „Abgebrochen“ wäre falsch und verleitete zum Nachdrucken (doppelte Etiketten)
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var release = new CancellationTokenSource();
        using var cancel = new CancellationTokenSource();
        try
        {
            var peer = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var buffer = new MemoryStream();
                await client.GetStream().CopyToAsync(buffer);
                // Alle Daten gelesen (Senderichtung geschlossen): jetzt bricht der Aufrufer ab
                await cancel.CancelAsync();
                await Task.Delay(Timeout.InfiniteTimeSpan, release.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                return buffer.ToArray();
            });
            var data = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
            await NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", data, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), cancel.Token)
                .WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(cancel.IsCancellationRequested);
            release.Cancel();
            Assert.Equal(data, await peer.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            listener.Stop();
        }
    }

    // Ein Reset nach dem Schreiben aller Daten: Ob der Drucker sie gelesen hat, ist für den Sender nicht zu erkennen –
    // „geschrieben“ heißt nur „im Sendepuffer“. Weder Erfolg (Auftrag ganz oder teilweise verloren) noch „unterbrochen“
    // (verleitet zum Nachdrucken), sondern eine eigene Meldung. Die Gegenstelle wartet, bis alle Daten bei ihrem System
    // angekommen sind, liest davon nur einen Teil (oder nichts) und schließt hart (LingerState 0 = Reset).

    [Theory]
    [InlineData(1000, 1000)]
    [InlineData(1000, 0)]
    [InlineData(50_000, 0)]
    [InlineData(50_000, 8192)]
    public async Task Reset_nach_dem_Schreiben_meldet_unklaren_Ausgang(int size, int peerReads)
    {
        var data = SampleData(size);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var peer = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var received = new byte[peerReads];
                int total = 0;
                while (total < peerReads)
                {
                    int read = await stream.ReadAsync(received.AsMemory(total));
                    if (read == 0) break;
                    total += read;
                }
                // Der Rest liegt ungelesen im Empfangspuffer, bevor zurückgesetzt wird
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (total + client.Available < size && DateTime.UtcNow < deadline)
                    await Task.Delay(10);
                client.LingerState = new LingerOption(true, 0);
                client.Client.Close();
                return total;
            });
            var address = $"127.0.0.1:{Port(listener)}";
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<TransportException>(() =>
                NetworkTransport.SendAsync(address, data, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(30)));
            watch.Stop();
            Assert.Equal($"Der Drucker {address} hat die Verbindung nach dem Senden zurückgesetzt – ob der Auftrag vollständig " +
                "angekommen ist, ist unklar. Bitte am Drucker prüfen, bevor erneut gedruckt wird.", ex.Message);
            Assert.Equal(SendState.Unclear, ex.State);
            // Erkannt am Reset, nicht erst nach der Wartezeit auf das Schließen
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Reset nicht erkannt: {watch.Elapsed}");
            Assert.Equal(peerReads, await peer.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Langsame_aber_stetige_Gegenstelle_ist_keine_Zeitueberschreitung()
    {
        // Die Gegenstelle liest gedrosselt (64 KB etwa alle 15 ms auf einem eigenen Thread): Der ganze Auftrag dauert länger
        // als die Höchstdauer, kein einzelner Schritt aber. Die Höchstdauer gilt nur ohne Fortschritt.
        // Robust unter Last: Höchstdauer 2 s statt einer knappen Wandzeit; bricht der Versand trotzdem ab, muss der Datenstrom
        // wirklich gestockt haben – dann war es richtig so. Gemessen wird die längste Zeit, in der bei der Gegenstelle kein
        // ganzes Stück des Senders (64 KB) ankam, auch die Stockung, die beim Abbruch noch andauert (sie endet erst mit dem
        // Ende der Verbindung). Nur Pausen zwischen zwei Lesevorgängen reichen nicht: Unter macOS kamen beim Stocken noch
        // einzelne Bytes an (Fensterproben von TCP), der Sender kam aber über Sekunden nicht weiter (CI: Abbruch nach 9 s).
        // Zwischen Sender und Gegenstelle liegen die Puffer des Systems; deshalb gilt als Stockung schon die halbe Höchstdauer –
        // eine stetige Gegenstelle liest alle 15 ms.
        var data = SampleData(16_000_000);
        var timeout = TimeSpan.FromSeconds(2);
        const int Piece = 64 * 1024;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            long largestStall = 0;
            long lastProgress = System.Diagnostics.Stopwatch.GetTimestamp();
            var received = Task.Factory.StartNew(() =>
            {
                using var client = listener.AcceptTcpClient();
                client.ReceiveBufferSize = 64 * 1024;
                var stream = client.GetStream();
                using var buffer = new MemoryStream();
                var chunk = new byte[64 * 1024];
                long sincePiece = 0;
                Interlocked.Exchange(ref lastProgress, System.Diagnostics.Stopwatch.GetTimestamp());
                int read;
                while ((read = stream.Read(chunk)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    sincePiece += read;
                    if (sincePiece >= Piece)
                    {
                        sincePiece = 0;
                        var stall = System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref lastProgress)).Ticks;
                        if (stall > Interlocked.Read(ref largestStall)) Interlocked.Exchange(ref largestStall, stall);
                        Interlocked.Exchange(ref lastProgress, System.Diagnostics.Stopwatch.GetTimestamp());
                    }
                    Thread.Sleep(15);
                }
                return buffer.ToArray();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            TimeSpan LongestStall() => TimeSpan.FromTicks(Math.Max(Interlocked.Read(ref largestStall),
                System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref lastProgress)).Ticks));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await NetworkTransport.SendAsync($"127.0.0.1:{Port(listener)}", data, timeout, TimeSpan.FromSeconds(30), CancellationToken.None);
            }
            catch (IOException) when (LongestStall() >= timeout / 2)
            {
                // Der Rechner war so ausgelastet, dass der Datenstrom etwa die Höchstdauer lang stand: richtig abgebrochen
                return;
            }
            watch.Stop();
            var bytes = await received.WaitAsync(TimeSpan.FromSeconds(120));
            Assert.Equal(data.Length, bytes.Length);
            Assert.Equal(data, bytes);
            Assert.True(watch.Elapsed > timeout, $"Gegenstelle war zu schnell, der Test prüft nichts: {watch.Elapsed}");
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Anzeige_der_Gegenstelle_klammert_IPv6()
    {
        Assert.Equal("drucker:9100", NetworkTransport.DisplayEndpoint("drucker", 9100));
        Assert.Equal("[::1]:9100", NetworkTransport.DisplayEndpoint("::1", 9100));
    }

    // ---------- Datei ----------

    [Fact]
    public async Task Datei_enthaelt_genau_die_Daten()
    {
        using var temp = new TempFolder();
        var data = SampleData(10_000);
        var path = temp.File("etikett.zpl");

        await FileTransport.WriteAsync(path, data, CancellationToken.None);

        Assert.Equal(data, await File.ReadAllBytesAsync(path));
        Assert.Equal(["etikett.zpl"], temp.FileNames());
    }

    [Fact]
    public async Task Datei_wird_ueberschrieben()
    {
        using var temp = new TempFolder();
        var path = temp.File("etikett.zpl");
        await FileTransport.WriteAsync(path, SampleData(5_000), CancellationToken.None);

        var second = Encoding.ASCII.GetBytes("^XA^XZ");
        await FileTransport.WriteAsync(path, second, CancellationToken.None);

        Assert.Equal(second, await File.ReadAllBytesAsync(path));
        Assert.Equal(["etikett.zpl"], temp.FileNames());
    }

    [Fact]
    public async Task Fehlender_Ordner_meldet_uebersetzten_Fehler_und_legt_nichts_an()
    {
        using var temp = new TempFolder();
        var folder = temp.File("gibt-es-nicht");
        var path = Path.Combine(folder, "etikett.zpl");

        var ex = await Assert.ThrowsAsync<IOException>(() => FileTransport.WriteAsync(path, [1, 2, 3], CancellationToken.None));

        Assert.Equal($"Der Ordner „{folder}“ existiert nicht.", ex.Message);
        Assert.False(Directory.Exists(folder));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Ohne_Pfad_meldet_uebersetzten_Fehler(string path)
    {
        var ex = await Assert.ThrowsAsync<IOException>(() => FileTransport.WriteAsync(path, [1], CancellationToken.None));
        Assert.Equal("Für diesen Drucker ist kein Dateipfad eingetragen.", ex.Message);
    }

    [Fact]
    public async Task Ordner_als_Ziel_meldet_uebersetzten_Fehler()
    {
        using var temp = new TempFolder();
        var target = temp.File("ordner");
        Directory.CreateDirectory(target);

        var ex = await Assert.ThrowsAsync<IOException>(() => FileTransport.WriteAsync(target, [1], CancellationToken.None));

        Assert.StartsWith($"Die Datei „{target}“ konnte nicht geschrieben werden: ", ex.Message);
        Assert.True(Directory.Exists(target));
        Assert.Empty(temp.FileNames());
    }

    [Theory]
    [InlineData("etikett.plakette")]
    [InlineData("ETIKETT.Plakette")]
    public async Task In_eine_Etikettdatei_wird_nie_geschrieben(string name)
    {
        using var temp = new TempFolder();
        var path = temp.File(name);
        var original = Encoding.UTF8.GetBytes("{\"formatVersion\": 1}");
        await File.WriteAllBytesAsync(path, original);

        var ex = await Assert.ThrowsAsync<IOException>(() => FileTransport.WriteAsync(path, [1, 2, 3], CancellationToken.None));

        Assert.Equal($"Druckdaten werden nie in eine Etikettendatei geschrieben („{path}“) – .plakette und jede Datei, die Plakette als Etikett öffnet, sind geschützt. Wählen Sie eine Datei mit der Endung der Druckersprache, z. B. .zpl oder .epl.", ex.Message);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Equal([name], temp.FileNames());

        // Auch keine neue Etikettdatei
        var fresh = temp.File("neu.plakette");
        await Assert.ThrowsAsync<IOException>(() => FileTransport.WriteAsync(fresh, [1], CancellationToken.None));
        Assert.False(File.Exists(fresh));
    }

    [Fact]
    public async Task Abbruch_schreibt_keine_Datei()
    {
        using var temp = new TempFolder();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileTransport.WriteAsync(temp.File("etikett.zpl"), [1], cts.Token));

        Assert.Empty(temp.FileNames());
    }

    // ---------- Hilfen ----------

    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Ein freier Port auf 127.0.0.1, an dem niemand hört (kurz belegt und wieder freigegeben).</summary>
    private static int ClosedPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = Port(probe);
        probe.Stop();
        return port;
    }

    /// <summary>Gegenstelle auf 127.0.0.1, die eine Verbindung annimmt, offen hält und nichts liest.</summary>
    private sealed class SilentPeer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task<TcpClient> _accepted;

        private SilentPeer(TcpListener listener)
        {
            _listener = listener;
            _accepted = listener.AcceptTcpClientAsync();
        }

        public string Address => $"127.0.0.1:{Port(_listener)}";

        public static Task<SilentPeer> StartAsync()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return Task.FromResult(new SilentPeer(listener));
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try
            {
                (await _accepted.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or TimeoutException)
            {
                // Keine Verbindung angekommen – nichts aufzuräumen
            }
        }
    }

    /// <summary>Nimmt eine Verbindung an und liest bis zum Ende der Daten.</summary>
    private static async Task<byte[]> ReceiveAllAsync(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var buffer = new MemoryStream();
        await client.GetStream().CopyToAsync(buffer);
        return buffer.ToArray();
    }

    /// <summary>ZPL-ähnliche Bytes mit allen Bytewerten (auch 0 und Zeichen über 127).</summary>
    private static byte[] SampleData(int length)
    {
        var data = new byte[length];
        new Random(4711).NextBytes(data);
        Encoding.ASCII.GetBytes("^XA").CopyTo(data, 0);
        return data;
    }
}
