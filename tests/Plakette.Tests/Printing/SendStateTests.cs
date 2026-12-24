// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Devices;
using Plakette.Core.Devices.Serial;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.Forms;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing;

/// <summary>
/// Wie weit kam ein gescheiterter Auftrag? Nur was sicher nicht gesendet ist, geht an den nächsten Drucker einer Gruppe und gibt
/// seine Nummern zurück; ist der Ausgang unklar, gibt es weder doppelte Etiketten noch doppelte Seriennummern.
/// </summary>
public sealed class SendStateTests : IDisposable
{
    private static readonly IClock Clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
    private readonly TempFolder _temp = new();
    private readonly GlobalVariableStore _store;

    public SendStateTests()
    {
        _store = new GlobalVariableStore(_temp.File("global.json"));
        _store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        LabelFile.Save(LabelValidator.Normalize(Document()), _temp.File("s.plakette"));
    }

    public void Dispose() => _temp.Dispose();

    private static LabelDocument Document()
    {
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 100, HeightMm = 25 } };
        document.PrimaryLabel.Id = "etikett";
        document.Variables.Add(new PromptVariable { Name = "Artikel" });
        document.Variables.Add(new GlobalVariableReference { Name = "Serie" });
        document.Items.Add(new TextItem { Id = "t1", X = 2, Y = 2, Content = "A{Artikel} SN{Serie}", FontHeightMm = 2 });
        return document;
    }

    private string Global => _store.Load().Single().Value;

    private static LabelDocument Plain()
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Items.Add(new TextItem { X = 2, Y = 2, Content = "Hallo" });
        return document;
    }

    private static PlaketteSettings Settings(params PrinterDefinition[] printers) => new() { Printers = printers, CheckPrinterStatus = false };

    private static PrinterDefinition Group(params PrinterDefinition[] members) =>
        new("g", "Gruppe", PrinterKind.Group, "") { Members = [.. members.Select(m => m.Id)] };

    /// <summary>Beide Wege an eine Gruppe: der Druckdienst (Daten je Mitglied) und fertige Daten.</summary>
    private static Task<PrintResult> PrintAsync(bool service, PrinterDefinition group, params PrinterDefinition[] members)
    {
        var settings = Settings([.. members, group]);
        return service
            ? new PrintService(Clock) { Settings = settings }.PrintAsync(
                new PrintJob(Plain(), 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>()), group, CancellationToken.None)
            : PrintGate.SendAsync(group, "^XA^FDHallo^FS^XZ\n"u8.ToArray(), 1, new PrintRoute { Settings = settings }, CancellationToken.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gruppe_druckt_nach_unklarem_Ausgang_nicht_auf_dem_naechsten_Drucker(bool service)
    {
        using var a = new ResettingPrinter(reset: true, "a");
        using var b = new ResettingPrinter(reset: false, "b");
        var result = await PrintAsync(service, Group(a.Definition, b.Definition), a.Definition, b.Definition);
        Assert.False(result.Success, $"{result.Message} | b: {b.Received}");
        Assert.Equal(SendState.Unclear, result.SendState);
        Assert.Contains("ist unklar", result.Message, StringComparison.Ordinal);
        Assert.Contains("Hallo", a.Received, StringComparison.Ordinal);
        await Task.Delay(200);
        Assert.Equal("", b.Received);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gruppe_druckt_auf_dem_naechsten_Drucker_wenn_der_erste_nicht_erreichbar_ist(bool service)
    {
        using var a = new UnreachablePrinter("a");
        using var b = new ResettingPrinter(reset: false, "b");
        var result = await PrintAsync(service, Group(a.Definition, b.Definition), a.Definition, b.Definition);
        Assert.True(result.Success, result.Message);
        Assert.Equal(SendState.Sent, result.SendState);
        Assert.Contains("Hallo", b.Received, StringComparison.Ordinal);
    }

    // ================= Befehlszeile =================

    private int Run(IPlatform platform, CancellationToken ct, params string[] args)
    {
        SettingsStore.Save(new PlaketteSettings { GlobalVariablesPath = _store.Path, Printers = [new PrinterDefinition("q", "q", PrinterKind.System, "Warteschlange")] },
            _temp.File("einstellungen.json"));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"),
            Clock = Clock,
            Layers = SettingsLayers.Empty,
            Platform = () => platform,
            CancellationToken = ct,
        };
        return CommandLine.Run(["drucken", _temp.File("s.plakette"), .. args, "--ohne-status"], context);
    }

    private int Run(PrinterDefinition printer, params string[] args) => Run(new UnsupportedPlatform(), default, ["--netzwerk", printer.Address, .. args]);

    [Fact]
    public void Befehlszeile_verbraucht_die_Nummern_nur_wenn_etwas_angekommen_sein_kann()
    {
        using var away = new UnreachablePrinter();
        Assert.Equal(CommandLine.ExitError, Run(away.Definition, "--menge", "10"));
        Assert.Equal("500", Global);

        using var printer = new ResettingPrinter(reset: true);
        Assert.Equal(CommandLine.ExitError, Run(printer.Definition, "--menge", "10"));
        Assert.Contains("SN509", printer.Received, StringComparison.Ordinal);
        Assert.Equal("510", Global);

        File.WriteAllText(_temp.File("a.csv"), "Artikel\nX1\nX2\nX3\n");
        using var second = new ResettingPrinter(reset: true);
        Assert.Equal(CommandLine.ExitError, Run(second.Definition, "--csv", _temp.File("a.csv")));
        Assert.Contains("AX3 SN512", second.Received, StringComparison.Ordinal);
        Assert.Equal("513", Global);
        Assert.Equal(CommandLine.ExitError, Run(away.Definition, "--csv", _temp.File("a.csv")));
        Assert.Equal("513", Global);
    }

    /// <summary>Eine Warteschlange, die beim Senden scheitert oder abgebrochen wird – vor oder nach dem ersten Byte.</summary>
    private sealed class FailingPlatform(Func<CancellationToken, Exception> failure) : IPlatform, IPrinterProvider
    {
        public string Name => "Test";
        public IPrinterProvider Printers => this;
        public bool IsSupported => true;
        public string? UnsupportedReason => null;
        public string? DefaultPrinterName => null;
        public IReadOnlyList<SystemPrinter> List() => [];
        public Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct) => throw failure(ct);
    }

    [Fact]
    public void Abbruch_nach_Sendebeginn_verbraucht_die_Nummern_vorher_nicht()
    {
        string[] csv = ["--csv", _temp.File("a.csv")];
        File.WriteAllText(csv[1], "Artikel\nX1\n");
        int expected = 500;
        foreach (var more in new[] { [], csv })
        {
            foreach (bool started in new[] { false, true })
            {
                using var cancel = new CancellationTokenSource();
                var platform = new FailingPlatform(ct =>
                {
                    cancel.Cancel();
                    return started ? new SendCanceledException(null, ct) : new OperationCanceledException(ct);
                });
                Run(platform, cancel.Token, ["--drucker", "q", .. more]);
                Assert.True(cancel.IsCancellationRequested);
                if (started) expected++;
                Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), Global);
            }
        }
    }

    // ================= Formulare =================

    [Fact]
    public async Task Formular_verbraucht_die_Nummern_nur_wenn_etwas_angekommen_sein_kann()
    {
        using var printer = new ResettingPrinter(reset: true);
        using var away = new UnreachablePrinter();
        using var settings = PrintGate.UseSettings(() => Settings(), local: true);
        foreach (var (target, expected) in new[] { (away.Definition, "500"), (printer.Definition, "502") })
        {
            var (session, host, _) = FormTest.Session(Document(), path: _temp.File("s.plakette"), services: s => s with
            {
                GlobalVariablesPath = _store.Path,
                Printing = new FormPrinting([target], target, () => new UnsupportedPlatform()),
            });
            await session.Run(FormTest.Open(FormTest.A(FormActionTypes.PrintLabel, ("quantity", "2"))));
            Assert.Single(host.Messages);
            Assert.Equal(expected, Global);
        }
    }

    /// <summary>Ein PDF-Exporter, der am zweiten Etikett scheitert.</summary>
    private sealed class FailingPdf : ILabelExporter
    {
        private int _calls;
        public string Id => "pdf";
        public string DisplayName => "PDF";
        public IReadOnlyList<string> Extensions => [".pdf"];
        public ExportResult Export(LabelDocument document, Stream output, ExportOptions options, CancellationToken cancellationToken)
        {
            if (++_calls == 2) throw new LabelExportException("Platte voll");
            return new ExportResult(0, []);
        }
    }

    [Fact]
    public async Task Formular_behaelt_die_Nummern_der_schon_geschriebenen_PDF_Dateien()
    {
        var pdf = new FailingPdf();
        var (session, host, _) = FormTest.Session(Document(), path: _temp.File("s.plakette"), services: s => s with { GlobalVariablesPath = _store.Path, FindExporter = _ => pdf });
        await session.Run(FormTest.Open(FormTest.A(FormActionTypes.RedirectToPdf, ("fileName", _temp.File("a.pdf"))), FormTest.A(FormActionTypes.PrintLabel, ("quantity", "3"))));
        Assert.Single(host.Messages);
        Assert.Equal("503", Global);
    }

    // ================= Transporte =================

    [Fact]
    public void Zustand_je_Ausnahme()
    {
        Assert.Equal(SendState.NotSent, SendStates.Of(new IOException("Port belegt")));
        Assert.Equal(SendState.NotSent, SendStates.Of(new OperationCanceledException()));
        Assert.Equal(SendState.Unclear, SendStates.Of(new SendCanceledException(null, default)));
        Assert.Equal(SendState.Unclear, SendStates.Of(TransportException.After(started: true, "abgebrochen")));
        Assert.Equal(SendState.NotSent, SendStates.Of(TransportException.After(started: false, "abgelehnt")));
        Assert.Equal(SendState.Unclear, SendStates.Of(new InvalidOperationException()));
        Assert.Equal(SendState.Unclear, SendStates.Of(new FormActionException("x") { SendState = SendState.Unclear }));
        Assert.Equal(SendState.Sent, new PrintResult(true, "", 1, 1).SendState);
        Assert.Equal(SendState.NotSent, new PrintResult(false, "", 0, 0).SendState);
    }

    /// <summary>Eine serielle Schnittstelle, die beim zweiten Stück scheitert.</summary>
    private sealed class BreakingPorts(Action second) : Core.Devices.Serial.ISerialPorts, ISerialChannel
    {
        private int _writes;
        public IReadOnlyList<string> Names() => ["COM5"];
        public ISerialChannel Open(SerialPortSettings settings) => settings.PortName == "COM5" ? this : throw new IOException("belegt");
        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            if (++_writes == 2) second();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public Task<int> ReadAsync(Memory<byte> buffer, TimeSpan wait, CancellationToken ct) => Task.FromResult(0);
        public void Dispose() { }
    }

    [Fact]
    public async Task Seriell_ab_dem_ersten_Stueck_unklar()
    {
        var data = new byte[10_000];
        var broken = await Assert.ThrowsAsync<TransportException>(() =>
            SerialTransport.SendAsync(new BreakingPorts(() => throw new IOException("weg")), "COM5:9600,8,N,1", data, default));
        Assert.Equal(SendState.Unclear, broken.State);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAsync<SendCanceledException>(() => SerialTransport.SendAsync(new BreakingPorts(cancel.Cancel), "COM5:9600,8,N,1", data, cancel.Token));
        await Assert.ThrowsAsync<IOException>(() => SerialTransport.SendAsync(new BreakingPorts(() => { }), "COM9:9600,8,N,1", data, default));
    }

    [Fact]
    public async Task TLS_mitten_im_Auftrag_unklar_falsches_Zertifikat_nicht_gesendet()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                using var client = await listener.AcceptTcpClientAsync();
                try
                {
                    await using var ssl = new SslStream(client.GetStream());
                    await ssl.AuthenticateAsServerAsync(certificate);
                    // Ein Stück lesen, dann hart schließen
                    _ = await ssl.ReadAsync(new byte[1024]);
                    client.LingerState = new LingerOption(true, 0);
                    client.Client.Close();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Security.Authentication.AuthenticationException)
                {
                    // Der Sender bricht beim falschen Fingerabdruck ab
                }
            }
        });
        string address = listener.LocalEndpoint.ToString()!;
        var ex = await Assert.ThrowsAsync<TransportException>(() => TlsTransport.SendAsync(address, TlsTransport.Fingerprint(certificate), new byte[32 * 1024 * 1024], default));
        Assert.Equal(SendState.Unclear, ex.State);
        await Assert.ThrowsAsync<IOException>(() => TlsTransport.SendAsync(address, new string('A', 64), new byte[10], default));
        await server.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
