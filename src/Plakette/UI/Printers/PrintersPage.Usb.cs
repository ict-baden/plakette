// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Devices.Discovery;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.UI.Pages;

/// <summary>
/// macOS und Linux: USB-Drucker, die das Drucksystem (CUPS) sieht, für die es aber noch keine Warteschlange gibt. Sie
/// stehen unter der Auswahl der Warteschlangen mit „Einrichten“: Plakette legt nach einer Rückfrage die Warteschlange an
/// (<see cref="IUsbQueueSetup"/>) und fügt den Drucker mit der vorgeschlagenen Sprache hinzu – ohne Terminal.
/// </summary>
public partial class PrintersPage
{
    /// <summary>Rückfrage vor dem Anlegen einer Warteschlange (Gerät, vorgeschlagener Name); true = anlegen. Tests ersetzen sie.</summary>
    internal Func<UsbQueueDevice, string, Task<bool>>? ConfirmUsbSetup { get; set; }

    /// <summary>Die zuletzt gefundenen USB-Drucker ohne Warteschlange (Tests).</summary>
    internal IReadOnlyList<UsbQueueDevice> UsbDevicesWithoutQueue { get; private set; } = [];

    /// <summary>Die Knöpfe „Einrichten“ (Tests).</summary>
    internal IReadOnlyList<Button> UsbSetUpButtons => UsbDevicesPanel.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>()).ToList();

    /// <summary>Liest die USB-Drucker ohne Warteschlange (im Hintergrund) und zeigt sie; ohne <see cref="IUsbQueueSetup"/> nichts.</summary>
    private async Task LoadUsbDevicesAsync(IPrinterProvider provider)
    {
        IReadOnlyList<UsbQueueDevice> devices = [];
        bool canCreate = false;
        if (provider is IUsbQueueSetup setup && provider.IsSupported)
        {
            try
            {
                (devices, canCreate) = await Task.Run(() => (setup.ListUsbDevicesWithoutQueue(), setup.CanCreateQueues));
            }
            catch (Exception ex) when (!_state.Strict && ex is not OutOfMemoryException)
            {
                // Die Liste wirft laut Vertrag nie; falls doch, ohne USB-Zeilen weiter
                System.Diagnostics.Trace.TraceWarning($"Plakette: USB-Drucker nicht lesbar: {ex.Message}");
            }
        }
        UsbDevicesWithoutQueue = devices;
        UsbDevicesPanel.Children.Clear();
        foreach (var device in devices) UsbDevicesPanel.Children.Add(UsbRow(device, canCreate));
        UsbDevicesPanel.IsVisible = devices.Count > 0;
    }

    private Grid UsbRow(UsbQueueDevice device, bool canCreate)
    {
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Usb_Row, device.Description),
                    Classes = { "body" }, TextWrapping = TextWrapping.Wrap,
                },
            },
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 4), Tag = device, Children = { text } };
        if (!canCreate)
        {
            text.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Usb_CannotCreate, device.Description),
                Classes = { "caption" }, TextWrapping = TextWrapping.Wrap,
            });
            return row;
        }
        var suggestion = new LocalPrinter(null, null, null, null, null, false, device).Suggestion;
        text.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, DiscoveryStrings.Discovery_Ui_Suggestion, Core.Devices.Profiles.LanguageSuggestion.DisplayName(suggestion), suggestion.Reason),
            Classes = { "caption" }, TextWrapping = TextWrapping.Wrap,
        });
        var button = new Button { Content = PrinterStrings.Printers_Usb_SetUp, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Avalonia.Automation.AutomationProperties.SetName(button, PrinterStrings.Printers_Usb_SetUp + " " + device.Description);
        button.Click += (_, _) => Ui.Run(_state, () => SetUpUsbAsync(device), PrinterStrings.Printers_Usb_SetUp);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        return row;
    }

    /// <summary>
    /// Legt nach der Rückfrage die Warteschlange für <paramref name="device"/> an, liest die Warteschlangen neu und fügt
    /// den Drucker mit der Sprache nach Hersteller und Modell des Geräts hinzu. False, wenn abgelehnt oder gescheitert.
    /// </summary>
    internal async Task<bool> SetUpUsbAsync(UsbQueueDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (_state.Platform().Printers is not IUsbQueueSetup setup) return false;
        var name = device.SuggestQueueName();
        var confirm = ConfirmUsbSetup ?? ((d, n) => Dialogs.ConfirmAsync(this, PrinterStrings.Printers_Usb_ConfirmTitle,
            string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Usb_Confirm, d.Description, n)));
        if (!await confirm(device, name)) return false;

        string queue;
        try
        {
            queue = await setup.CreateQueueAsync(device, name, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            _state.Report(NoticeKind.Warning, PrinterStrings.Cups_QueueSetupCanceled);
            return false;
        }
        catch (IOException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
            return false;
        }
        _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Usb_Created, queue));
        await LoadQueuesAsync();
        // Sprache nach Hersteller und Modell am USB (der Treiber der neuen Warteschlange ist nur geliehen)
        var suggestion = new LocalPrinter(queue, device.Uri, null, null, null, false).Suggestion;
        return AddPrinter(PrinterKind.System, queue, device.Description,
            p => p with { Language = suggestion.Language, ProfileId = suggestion.ProfileId });
    }
}
