// SPDX-License-Identifier: MIT
using System.Net;
using System.Text.Json.Nodes;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Settings;
using Plakette.Tests.Security;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Ai.Setup;

/// <summary>
/// Einrichtung durch die KI unter macOS/Linux: ein USB-Drucker ohne Warteschlange erscheint in <c>printer_discover</c>
/// als hinzufügbar, <c>printer_add</c> legt erst die Warteschlange an und trägt dann den Drucker mit TSPL ein. Das System
/// ist ein Test-Doppel (<see cref="FakeQueuePlatform"/>) – nie CUPS, nie ein echtes Gerät.
/// </summary>
[Collection(PathGuardCollection.Name)]
public sealed class AiSetupUsbQueueTests
{
    [Fact]
    public async Task Usb_Drucker_ohne_Warteschlange_wird_angelegt_und_eingetragen()
    {
        var host = await McpTestHost.StartAsync(null);
        var platform = new FakeQueuePlatform();
        host.Tools.PrintPlatform = () => platform;
        host.Tools.DiscoveryAddresses = [IPAddress.Loopback];
        host.Tools.DiscoveryMdns = _ => Task.FromResult<IReadOnlyList<Core.Devices.Discovery.DiscoveredPrinter>>([]);
        await using (host)
        {
            var found = await host.OkAsync("printer_discover", new { network = false });
            var usb = found["printers"]!.AsArray().Select(p => p!.AsObject()).Single();
            Assert.Equal("usb", (string?)usb["connection"]);
            Assert.Equal("MFLABEL DT426B", (string?)usb["name"]);
            Assert.Equal("Xprinter", (string?)usb["manufacturer"]);
            Assert.Equal("tspl", (string?)usb["language"]);
            Assert.True((bool)usb["canAdd"]!);
            Assert.Contains("printer_add", (string?)usb["note"], StringComparison.Ordinal);
            // Die Geräteadresse geht nie an die KI
            Assert.DoesNotContain("usb://", found.ToJsonString(), StringComparison.Ordinal);
            Assert.Empty(platform.Created);

            var added = await host.OkAsync("printer_add", new { candidate = (string)usb["candidate"]! });

            Assert.True((bool)added["added"]!);
            Assert.NotNull(added["queueCreated"]);
            Assert.Equal(["usb://MFLABEL/DT426B?serial=1"], platform.Created);
            var printer = Assert.Single(SettingsStore.Load(host.SettingsPath).Printers);
            Assert.Equal(PrinterKind.System, printer.Kind);
            Assert.Equal("DT426B", printer.Address);
            Assert.Equal(PrinterLanguage.Tspl, printer.Language);

            // Derselbe Kandidat ein zweites Mal: keine zweite Warteschlange
            var again = await host.OkAsync("printer_add", new { candidate = (string)usb["candidate"]! });
            Assert.True((bool)again["alreadySetUp"]!);
            Assert.Single(platform.Created);
        }
    }

    [Fact]
    public async Task Gescheitertes_Anlegen_meldet_den_Grund_und_traegt_nichts_ein()
    {
        var host = await McpTestHost.StartAsync(null);
        var platform = new FakeQueuePlatform { Failure = new IOException("lpadmin: Forbidden") };
        host.Tools.PrintPlatform = () => platform;
        await using (host)
        {
            var found = await host.OkAsync("printer_discover", new { network = false });
            var usb = found["printers"]!.AsArray().Single()!;
            var error = await host.FailAsync("printer_add", new { candidate = (string)usb["candidate"]! });
            Assert.Contains("Forbidden", error.ToJsonString(), StringComparison.Ordinal);
            Assert.Empty(SettingsStore.Load(host.SettingsPath).Printers);
        }
    }

    /// <summary>Ein System mit CUPS-artiger Einrichtung: ein USB-Drucker ohne Warteschlange, anlegen merkt sich die Adresse.</summary>
    private sealed class FakeQueuePlatform : IPlatform, IPrinterProvider, IUsbQueueSetup
    {
        private readonly List<SystemPrinter> _queues = [];

        public string Name => "Test";
        public IPrinterProvider Printers => this;
        public bool IsSupported => true;
        public string? UnsupportedReason => null;
        public string? DefaultPrinterName => null;
        public bool CanCreateQueues => true;
        public List<string> Created { get; } = [];
        public IOException? Failure { get; set; }

        public IReadOnlyList<SystemPrinter> List() => [.. _queues];

        public Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct) =>
            throw new InvalidOperationException("Kein Druck im Test.");

        public IReadOnlyList<UsbQueueDevice> ListUsbDevicesWithoutQueue() =>
            Created.Count == 0 ? [UsbQueueDevice.FromUri("usb://MFLABEL/DT426B?serial=1")!] : [];

        public Task<string> CreateQueueAsync(UsbQueueDevice device, string? queueName, CancellationToken ct)
        {
            if (Failure is not null) throw Failure;
            Created.Add(device.Uri);
            var name = queueName ?? device.SuggestQueueName();
            _queues.Add(new SystemPrinter(name, false, null));
            return Task.FromResult(name);
        }
    }
}
