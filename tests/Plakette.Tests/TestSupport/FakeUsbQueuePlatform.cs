// SPDX-License-Identifier: MIT
using Plakette.Core.Devices.Usb;
using Plakette.Core.Platform;

namespace Plakette.Tests.TestSupport;

/// <summary>
/// Ein System mit CUPS-artiger Einrichtung: ein USB-Drucker ohne Warteschlange, anlegen merkt sich die Adresse. Nie CUPS,
/// nie ein echtes Gerät.
/// </summary>
internal sealed class FakeUsbQueuePlatform(string uri = "usb://MFLABEL/DT426B?serial=1") : IPlatform, IPrinterProvider, IUsbQueueSetup
{
    private readonly List<SystemPrinter> _queues = [];

    public string Name => "Test";
    public IPrinterProvider Printers => this;
    public bool IsSupported => true;
    public string? UnsupportedReason => null;
    public string? DefaultPrinterName => null;
    public bool CanCreateQueues { get; set; } = true;
    public List<string> Created { get; } = [];
    public Exception? Failure { get; set; }

    public IReadOnlyList<SystemPrinter> List() => [.. _queues];

    public Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct) =>
        throw new InvalidOperationException("Kein Druck im Test.");

    public IReadOnlyList<UsbQueueDevice> ListUsbDevicesWithoutQueue() =>
        Created.Count == 0 ? [UsbQueueDevice.FromUri(uri)!] : [];

    public Task<string> CreateQueueAsync(UsbQueueDevice device, string? queueName, CancellationToken ct)
    {
        if (Failure is not null) throw Failure;
        Created.Add(device.Uri);
        var name = queueName ?? device.SuggestQueueName();
        _queues.Add(new SystemPrinter(name, false, null));
        return Task.FromResult(name);
    }
}
