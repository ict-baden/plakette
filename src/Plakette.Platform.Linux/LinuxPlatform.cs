// SPDX-License-Identifier: MIT
using Plakette.Core.Platform;
using Plakette.Platform.Linux;

[assembly: PlakettePlatform(typeof(LinuxPlatform))]

namespace Plakette.Platform.Linux;

/// <summary>Plakette unter Linux.</summary>
public sealed class LinuxPlatform : IPlatform
{
    /// <inheritdoc/>
    public string Name => "Linux";

    /// <inheritdoc/>
    public IPrinterProvider Printers { get; } = new LinuxPrinters();
}

/// <summary>
/// Warteschlangen unter Linux über CUPS: Druckerliste über lpstat -e, Standard über lpstat -d, Rohdruck über
/// lp -d … -o raw (Spezifikation §8). Die Logik steht einmal für Linux und macOS in <see cref="CupsPrinters"/>
/// (dieses Projekt; Plakette.Platform.MacOS verweist darauf).
/// </summary>
public sealed class LinuxPrinters : IPrinterProvider, Plakette.Core.Printing.Languages.Raster.IRasterPrinterProvider, Plakette.Core.Devices.IPrinterDriverSettings,
    Plakette.Core.Devices.Usb.IUsbQueueSetup
{
    private readonly CupsPrinters _cups;

    /// <summary>Mit den Befehlen lp und lpstat des Systems.</summary>
    public LinuxPrinters() : this(new ProcessCommandRunner()) { }

    /// <summary>Mit einem eigenen Befehlsstarter (Tests).</summary>
    internal LinuxPrinters(ICommandRunner runner) => _cups = new CupsPrinters("Linux", runner);

    /// <inheritdoc/>
    public bool IsSupported => _cups.IsSupported;

    /// <inheritdoc/>
    public string? UnsupportedReason => _cups.UnsupportedReason;

    /// <inheritdoc/>
    public IReadOnlyList<SystemPrinter> List() => _cups.List();

    /// <inheritdoc/>
    public string? DefaultPrinterName => _cups.DefaultPrinterName;

    /// <inheritdoc/>
    public Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct) =>
        _cups.SendRawAsync(queueName, data, jobName, ct);

    /// <inheritdoc/>
    public Task PrintRasterAsync(string queueName, Plakette.Core.Printing.Languages.Raster.RasterDocument document, CancellationToken ct) =>
        _cups.PrintRasterAsync(queueName, document, ct);

    /// <inheritdoc/>
    public string DriverDataFormat => _cups.DriverDataFormat;

    /// <inheritdoc/>
    public bool HasDialog => _cups.HasDialog;

    /// <inheritdoc/>
    public Plakette.Core.Devices.PrinterDriverInfo? DriverInfo(string queueName) => _cups.DriverInfo(queueName);

    /// <inheritdoc/>
    public byte[]? ShowDialog(string queueName, byte[]? current, nint owner) => _cups.ShowDialog(queueName, current, owner);

    /// <inheritdoc/>
    public bool ShowPrinterProperties(string queueName, nint owner) => _cups.ShowPrinterProperties(queueName, owner);

    /// <inheritdoc/>
    public IReadOnlyList<Plakette.Core.Devices.DriverOption> Options(string queueName) => _cups.Options(queueName);

    /// <inheritdoc/>
    public bool CanCreateQueues => _cups.CanCreateQueues;

    /// <inheritdoc/>
    public IReadOnlyList<Plakette.Core.Devices.Usb.UsbQueueDevice> ListUsbDevicesWithoutQueue() => _cups.ListUsbDevicesWithoutQueue();

    /// <inheritdoc/>
    public Task<string> CreateQueueAsync(Plakette.Core.Devices.Usb.UsbQueueDevice device, string? queueName, CancellationToken ct) =>
        _cups.CreateQueueAsync(device, queueName, ct);
}
