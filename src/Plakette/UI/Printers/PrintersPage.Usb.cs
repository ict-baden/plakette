// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Devices.Discovery;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.UI.Pages;

/// <summary>
/// macOS und Linux: USB-Drucker, die das Drucksystem (CUPS) sieht, für die es aber noch keine Warteschlange gibt. Sie
/// stehen unter der Auswahl der Warteschlangen mit „Einrichten“: Plakette legt nach einer Rückfrage die Warteschlange an
/// (<see cref="IUsbQueueSetup"/>) und fügt den Drucker mit der vorgeschlagenen Sprache hinzu – ohne Terminal. Ist die
/// Sprache des Geräts unbekannt (<see cref="LocalPrinter.IsLanguageUnknown"/>, auch jeder Bürodrucker), gibt es keinen
/// Vorschlag: Der Benutzer wählt sie zuerst.
/// </summary>
public partial class PrintersPage
{
    /// <summary>Rückfrage vor dem Anlegen einer Warteschlange (Gerät, vorgeschlagener Name); true = anlegen. Tests ersetzen sie.</summary>
    internal Func<UsbQueueDevice, string, Task<bool>>? ConfirmUsbSetup { get; set; }

    /// <summary>Die zuletzt gefundenen USB-Drucker ohne Warteschlange (Tests).</summary>
    internal IReadOnlyList<UsbQueueDevice> UsbDevicesWithoutQueue { get; private set; } = [];

    /// <summary>Die Knöpfe „Einrichten“ (Tests).</summary>
    internal IReadOnlyList<Button> UsbSetUpButtons => UsbDevicesPanel.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>()).ToList();

    /// <summary>Die Sprachwahl in den Zeilen der Geräte mit unbekannter Sprache (Tests).</summary>
    internal IReadOnlyList<ComboBox> UsbLanguageBoxes =>
        UsbDevicesPanel.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<StackPanel>()).SelectMany(p => p.Children.OfType<ComboBox>()).ToList();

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
        var local = LocalUsb(device);
        text.Children.Add(new TextBlock
        {
            Text = local.IsLanguageUnknown
                ? PrinterStrings.Printers_Usb_LanguageUnknown
                : string.Format(CultureInfo.CurrentCulture, DiscoveryStrings.Discovery_Ui_Suggestion, Core.Devices.Profiles.LanguageSuggestion.DisplayName(local.Suggestion), local.Suggestion.Reason),
            Classes = { "caption" }, TextWrapping = TextWrapping.Wrap,
        });
        var button = new Button { Content = PrinterStrings.Printers_Usb_SetUp, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Avalonia.Automation.AutomationProperties.SetName(button, PrinterStrings.Printers_Usb_SetUp + " " + device.Description);
        ComboBox? languages = null;
        if (local.IsLanguageUnknown)
        {
            languages = new ComboBox { MinWidth = 230, Margin = new Thickness(0, 6, 0, 0), PlaceholderText = PrinterStrings.Printers_Usb_ChooseLanguage };
            Avalonia.Automation.AutomationProperties.SetName(languages, PrinterStrings.Printers_Usb_ChooseLanguage + " " + device.Description);
            // Kein Raster: Der Weg geht roh durch die Warteschlange, ein Bürodrucker braucht seinen eigenen Treiber
            foreach (var (label, value) in Devices.DeviceUi.LanguageChoices().Where(c => PrinterLanguages.IsRaw(c.Value)))
                languages.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            languages.SelectionChanged += (_, _) => button.IsEnabled = languages.SelectedItem is not null;
            button.IsEnabled = false;
            text.Children.Add(languages);
        }
        button.Click += (_, _) => Ui.Run(_state, async () =>
        {
            // Während der Rückfrage und der Passwortabfrage des Systems kein zweites Einrichten desselben Geräts
            button.IsEnabled = false;
            try
            {
                await SetUpUsbAsync(device, (languages?.SelectedItem as ComboBoxItem)?.Tag as PrinterLanguage?);
            }
            finally
            {
                button.IsEnabled = languages is null || languages.SelectedItem is not null;
            }
        }, PrinterStrings.Printers_Usb_SetUp);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        return row;
    }

    private static LocalPrinter LocalUsb(UsbQueueDevice device) => new(null, null, null, null, null, false, device);

    /// <summary>
    /// Legt nach der Rückfrage die Warteschlange für <paramref name="device"/> an, liest die Warteschlangen neu und fügt
    /// den Drucker mit der gewählten Sprache hinzu, sonst mit der nach Hersteller und Modell des Geräts. Ist sie unbekannt
    /// und keine gewählt, geschieht nichts. False, wenn abgelehnt oder gescheitert.
    /// </summary>
    internal async Task<bool> SetUpUsbAsync(UsbQueueDevice device, PrinterLanguage? language = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (_state.Platform().Printers is not IUsbQueueSetup setup) return false;
        // Sprache nach Hersteller und Modell am USB (der Treiber der neuen Warteschlange ist nur geliehen)
        var local = LocalUsb(device);
        if (language is null && local.IsLanguageUnknown)
        {
            _state.Report(NoticeKind.Warning, PrinterStrings.Printers_Usb_LanguageUnknown);
            return false;
        }
        var chosen = language ?? local.Suggestion.Language;
        var profile = language is null ? local.Suggestion.ProfileId : local.ProfileFor(chosen);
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
        return AddPrinter(PrinterKind.System, queue, device.Description, p => p with { Language = chosen, ProfileId = profile });
    }
}
