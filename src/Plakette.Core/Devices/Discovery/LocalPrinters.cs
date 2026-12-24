// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing.Languages;

namespace Plakette.Core.Devices.Discovery;

/// <summary>Ein Drucker an diesem Rechner: eine Warteschlange des Systems und bzw. oder ein Gerät am USB.</summary>
/// <param name="QueueName">Name der Warteschlange; null = ein USB-Drucker ohne Warteschlange.</param>
/// <param name="Port">Anschluss der Warteschlange bzw. des Geräts (z. B. „USB001“, unter CUPS die Geräteadresse); null = unbekannt.</param>
/// <param name="Device">Das Gerät am USB-Anschluss der Warteschlange (nur mit direktem USB-Zugang, Windows); null = keins.</param>
/// <param name="DriverName">Treiber der Warteschlange bzw. ihre Beschreibung; null = unbekannt.</param>
/// <param name="Model">Modell laut Treiber; null = unbekannt.</param>
/// <param name="IsDefault">Standarddrucker des Systems.</param>
/// <param name="QueueDevice">
/// Ein USB-Drucker ohne Warteschlange, für den Plakette eine anlegen kann (macOS, Linux: <see cref="IUsbQueueSetup"/>);
/// null = keiner.
/// </param>
public sealed record LocalPrinter(string? QueueName, string? Port, UsbPrinterDevice? Device, string? DriverName, string? Model, bool IsDefault,
    UsbQueueDevice? QueueDevice = null)
{
    /// <summary>Hängt der Drucker am USB (Gerät gefunden oder Warteschlange an einem USB-Anschluss)?</summary>
    public bool IsUsb => Device is not null || QueueDevice is not null || BrotherPtUsb.UsbPort(Port) is not null || UsbDevice is not null;

    /// <summary>Kann die Plattform für <see cref="QueueDevice"/> eine Warteschlange anlegen (<see cref="IUsbQueueSetup.CanCreateQueues"/>)?</summary>
    public bool CanCreateQueue { get; init; }

    /// <summary>Lässt sich der Drucker in Plakette einrichten (Warteschlange da oder anlegbar)?</summary>
    public bool CanSetUp => QueueName is not null || (QueueDevice is not null && CanCreateQueue);

    /// <summary>Hersteller-Kennung Brother am USB (Brother-Handbuch Anhang A „USB Specifications“).</summary>
    private const int BrotherVendorId = BrotherPtUsb.VendorId;

    /// <summary>Hersteller und Modell laut USB-Geräteadresse (Gerät ohne Warteschlange bzw. Anschluss der Warteschlange unter CUPS).</summary>
    private UsbQueueDevice? UsbDevice => QueueDevice ?? UsbQueueDevice.FromUri(Port);

    /// <summary>
    /// Belege für den Sprachvorschlag: Treibername, Modell, Bezeichnung des Geräts, Hersteller nach der USB-Kennung und
    /// Hersteller/Modell aus der USB-Geräteadresse. Gehört der Treiber erkennbar einem anderen Hersteller als das Gerät
    /// (z. B. der bei CUPS mitgelieferte Zebra-Treiber für einen Xprinter, weil macOS keine Raw-Warteschlangen mehr
    /// anlegt), zählen Treibername und Treibermodell nicht – sie sagen dann nichts über die Sprache des Geräts.
    /// </summary>
    public PrinterEvidence Evidence
    {
        get
        {
            var usb = UsbDevice;
            var usbMakers = new List<EvidenceText>();
            var usbModels = new List<EvidenceText>();
            if (!string.IsNullOrWhiteSpace(usb?.Make)) usbMakers.Add(new EvidenceText(usb.Make.Trim(), EvidenceSource.Usb));
            if (!string.IsNullOrWhiteSpace(usb?.Model)) usbModels.Add(new EvidenceText(usb.Model.Trim(), EvidenceSource.Usb));
            bool borrowed = IsBorrowedDriver(usbMakers, usbModels);

            var descriptions = new List<EvidenceText>();
            if (!borrowed && !string.IsNullOrWhiteSpace(Model)) descriptions.Add(new EvidenceText(Model.Trim(), EvidenceSource.Driver));
            if (!string.IsNullOrWhiteSpace(Device?.Description)) descriptions.Add(new EvidenceText(Device.Description.Trim(), EvidenceSource.Driver));
            descriptions.AddRange(usbModels);
            var manufacturers = Device?.VendorId == BrotherVendorId ? [new EvidenceText("Brother", EvidenceSource.Driver)] : new List<EvidenceText>();
            manufacturers.AddRange(usbMakers);
            return new PrinterEvidence
            {
                DriverName = borrowed || string.IsNullOrWhiteSpace(DriverName) ? null : DriverName.Trim(),
                Descriptions = descriptions,
                Manufacturers = manufacturers,
            };
        }
    }

    /// <summary>Nennt der Treiber einen Hersteller der Tabelle, das USB-Gerät aber einen anderen?</summary>
    private bool IsBorrowedDriver(List<EvidenceText> usbMakers, List<EvidenceText> usbModels)
    {
        if (usbMakers.Count == 0 && usbModels.Count == 0) return false;
        var device = LanguageSuggestion.FindManufacturer(new PrinterEvidence { Manufacturers = usbMakers, Descriptions = usbModels });
        var driver = LanguageSuggestion.FindManufacturer(new PrinterEvidence
        {
            DriverName = string.IsNullOrWhiteSpace(DriverName) ? null : DriverName.Trim(),
            Descriptions = string.IsNullOrWhiteSpace(Model) ? [] : [new EvidenceText(Model.Trim(), EvidenceSource.Driver)],
        });
        return device is not null && driver is not null && device.Entry.Name != driver.Entry.Name;
    }

    /// <summary>Vorgeschlagene Sprache und Profil (<see cref="LanguageSuggestion"/>).</summary>
    public Suggestion Suggestion => LanguageSuggestion.Suggest(Evidence);

    /// <summary>
    /// Ist die Sprache des Geräts unbekannt (kein Beleg oder ein Hersteller ohne eindeutige Sprache)? Dann ist
    /// <see cref="Suggestion"/> nur die Vorgabe ZPL; für ein Gerät ohne Warteschlange (<see cref="QueueDevice"/>) wählt der
    /// Benutzer die Sprache selbst – es kann auch ein Bürodrucker sein, der ZPL als Text drucken würde.
    /// </summary>
    public bool IsLanguageUnknown => Suggestion.Confidence == SuggestionConfidence.Low;

    /// <summary>Das Profil des Herstellers für eine vom Benutzer gewählte Sprache; null = Standardprofil der Sprache.</summary>
    public string? ProfileFor(PrinterLanguage language) => LanguageSuggestion.FindManufacturer(Evidence)?.Entry.ProfileFor(language);

    /// <summary>Hersteller laut Herstellertabelle; null = unbekannt.</summary>
    public string? Manufacturer => LanguageSuggestion.FindManufacturer(Evidence)?.Entry.Name;

    /// <summary>Anzeigename: Warteschlange, sonst Bezeichnung des Geräts, sonst Hersteller und Modell am USB, sonst Anschluss.</summary>
    public string DisplayName => QueueName ?? Device?.Description ?? QueueDevice?.Description ?? Port ?? "USB";
}

/// <summary>
/// Einrichtung durch die KI: die Drucker an diesem Rechner – die Warteschlangen des Systems (Windows-Druckdienst, CUPS) und,
/// wo die Plattform den direkten USB-Weg kennt (Windows, <see cref="IUsbPrinterAccess"/>), die Geräte am USB. Ein Gerät,
/// das zu einer Warteschlange gehört, steht bei ihr; eines ohne Warteschlange kommt einzeln. Unter macOS und Linux
/// (<see cref="IUsbQueueSetup"/>) kommen die USB-Drucker dazu, die CUPS sieht, für die es aber keine Warteschlange gibt –
/// Plakette kann sie anlegen. Es wird nur aufgezählt, kein Gerät geöffnet; wirft nie.
/// </summary>
public static class LocalPrinters
{
    /// <summary>Alle Drucker an diesem Rechner (bei einem Problem die übrigen bzw. eine leere Liste).</summary>
    public static IReadOnlyList<LocalPrinter> List(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var provider = platform.Printers;
        var usb = provider as IUsbPrinterAccess;
        IReadOnlyList<SystemPrinter> queues = [];
        IReadOnlyList<UsbPrinterDevice> devices = [];
        try
        {
            if (provider.IsSupported) queues = provider.List();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace.TraceWarning($"Plakette: Warteschlangen nicht lesbar: {ex.Message}");
        }
        if (usb is not null) devices = usb.ListUsbPrinters();
        var used = new HashSet<UsbPrinterDevice>();
        var result = new List<LocalPrinter>();
        foreach (var queue in queues)
        {
            string? port = null, driver = queue.Description, model = null;
            try
            {
                port = usb?.QueuePort(queue.Name);
                if (provider is IPrinterDriverSettings settings && settings.DriverInfo(queue.Name) is { } info)
                {
                    driver = info.DriverName ?? driver;
                    model = info.Model;
                    port ??= info.Port;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                Trace.TraceWarning($"Plakette: Angaben zur Warteschlange „{queue.Name}“ nicht lesbar: {ex.Message}");
            }
            var usbPort = BrotherPtUsb.UsbPort(port);
            var device = usbPort is null ? null : devices.FirstOrDefault(d => !used.Contains(d) && BrotherPtUsb.UsbPort(d.Port) == usbPort);
            if (device is not null) used.Add(device);
            result.Add(new LocalPrinter(queue.Name, port, device, driver, model, queue.IsDefault));
        }
        foreach (var device in devices.Where(d => !used.Contains(d)))
            result.Add(new LocalPrinter(null, device.Port, device, null, null, false));
        if (provider is IUsbQueueSetup setup && provider.IsSupported)
        {
            try
            {
                foreach (var device in setup.ListUsbDevicesWithoutQueue())
                    result.Add(new LocalPrinter(null, null, null, null, null, false, device) { CanCreateQueue = setup.CanCreateQueues });
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
            {
                Trace.TraceWarning($"Plakette: USB-Geräte ohne Warteschlange nicht lesbar: {ex.Message}");
            }
        }
        return result;
    }
}
