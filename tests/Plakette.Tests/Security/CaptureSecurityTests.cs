// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Plakette.Core.Import.Zpl;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Security;

/// <summary>SEC-016: Mitschnitt in einen Ordner nur für den Benutzer, nie über vorhandene Dateien; Brücke nur für erlaubte Absender.</summary>
public sealed class CaptureSecurityTests
{
    [Fact]
    public void Ordner_liegt_nicht_im_gemeinsamen_Temp_Ordner()
    {
        if (!OperatingSystem.IsWindows())
            Assert.False(ZplCapture.DefaultFolder.StartsWith("/tmp/", StringComparison.Ordinal), ZplCapture.DefaultFolder);
        Assert.DoesNotContain(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), ZplCapture.DefaultFolder, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Gleicher_Zeitpunkt_und_vorhandene_Datei_werden_nie_ueberschrieben()
    {
        using var temp = new TempFolder();
        var time = new DateTimeOffset(2026, 11, 28, 13, 4, 5, TimeSpan.Zero);
        File.WriteAllText(temp.File(ZplCapture.FileName(time)), "fremd");
        var first = ZplCapture.WriteNew(temp.Path, time, [1]);
        var second = ZplCapture.WriteNew(temp.Path, time, [2]);
        Assert.Equal("fremd", File.ReadAllText(temp.File(ZplCapture.FileName(time))));
        Assert.NotEqual(first, second);
        Assert.Equal([1], File.ReadAllBytes(first));
        Assert.Equal([2], File.ReadAllBytes(second));
    }

    [Fact]
    public void Aufraeumen_loescht_nur_alte_eigene_Mitschnitte()
    {
        using var temp = new TempFolder();
        var now = DateTimeOffset.Now;
        string File(string name, int ageHours)
        {
            var path = temp.File(name);
            System.IO.File.WriteAllText(path, "x");
            System.IO.File.SetLastWriteTimeUtc(path, now.AddHours(-ageHours).UtcDateTime);
            return path;
        }
        string old = File("capture-20261202-024321.zpl", 48), second = File("capture-20261202-024321-2.zpl", 48);
        string[] kept = [File("capture-20261224-080000.zpl", 1), File("capture-meine.zpl", 48), File("capture-20261202-024321.zpl.bak", 48), File("etikett.zpl", 48)];
        Directory.CreateDirectory(temp.File("capture-20261202-024322.zpl"));

        ZplCapture.RemoveOld(temp.Path, now.AddDays(-1));

        Assert.False(System.IO.File.Exists(old));
        Assert.False(System.IO.File.Exists(second));
        Assert.All(kept, file => Assert.True(System.IO.File.Exists(file), file));
        Assert.True(Directory.Exists(temp.File("capture-20261202-024322.zpl")));
        // Ein Ordner, den es noch nicht gibt, bleibt es
        ZplCapture.RemoveOld(temp.File("fehlt"), now);
        Assert.False(Directory.Exists(temp.File("fehlt")));
    }

    [NotWindowsFact]
    [UnsupportedOSPlatform("windows")]
    public void Verknuepfung_auf_eine_fremde_Datei_wird_nicht_beschrieben_und_der_Ordner_ist_0700()
    {
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "capture");
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        var victim = temp.File("bashrc");
        File.WriteAllText(victim, "alt");
        var time = new DateTimeOffset(2026, 11, 28, 13, 4, 5, TimeSpan.Zero);
        File.CreateSymbolicLink(Path.Combine(folder, ZplCapture.FileName(time)), victim);
        ZplCapture.WriteNew(folder, time, [1]);
        Assert.Equal("alt", File.ReadAllText(victim));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
    }

    [Fact]
    public void Absenderliste_nimmt_nur_erlaubte_Adressen_und_immer_diesen_Rechner()
    {
        var options = new CaptureOptions { AllowedSenders = CaptureOptions.ParseSenders("192.168.1.20, 10.0.0.5")! };
        Assert.True(options.Accepts(IPAddress.Parse("192.168.1.20")));
        Assert.True(options.Accepts(IPAddress.Parse("192.168.1.20").MapToIPv6()));
        Assert.True(options.Accepts(IPAddress.Loopback));
        Assert.False(options.Accepts(IPAddress.Parse("192.168.1.21")));
        Assert.True(new CaptureOptions().Accepts(IPAddress.Parse("192.168.1.21")));
        Assert.Null(CaptureOptions.ParseSenders("192.168.1.20, drucker"));
    }

    [Fact]
    public async Task Zurueckgesetzter_Verbindungsaufbau_beendet_den_Mitschnitt_nicht()
    {
        using var capture = new ZplCapture(IPAddress.Loopback, 0);
        capture.Start();
        for (int i = 0; i < 3; i++) TcpReset.Send(capture.Port);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, capture.Port);
        await client.GetStream().WriteAsync("^XA^XZ"u8.ToArray());
        client.Client.Shutdown(SocketShutdown.Send);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        // Unter Linux kommen die zurückgesetzten Verbindungen als leere Aufträge an, unter Windows gar nicht
        CapturedJob job;
        do job = await capture.ReceiveAsync(new CaptureOptions(), cts.Token);
        while (job.Data.Length == 0);
        Assert.Equal("^XA^XZ"u8.ToArray(), job.Data);
    }

    [Fact]
    public async Task Mit_Absenderliste_darf_dieser_Rechner_weiter_senden()
    {
        using var capture = new ZplCapture(IPAddress.Loopback, 0);
        capture.Start();
        var options = new CaptureOptions { AllowedSenders = [IPAddress.Parse("192.0.2.1")] };
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, capture.Port);
        await client.GetStream().WriteAsync("^XA^XZ"u8.ToArray());
        client.Client.Shutdown(SocketShutdown.Send);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var job = await capture.ReceiveAsync(options, cts.Token);
        Assert.Equal("^XA^XZ"u8.ToArray(), job.Data);
    }
}
