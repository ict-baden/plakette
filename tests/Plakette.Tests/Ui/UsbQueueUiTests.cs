// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Threading;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// Seite Drucker, macOS und Linux: USB-Drucker ohne Warteschlange mit „Einrichten“ – Rückfrage, Abbruch, Sprachwahl bei
/// unbekanntem Hersteller. Das System ist <see cref="FakeUsbQueuePlatform"/>.
/// </summary>
public sealed class UsbQueueUiTests
{
    private static void WithPage(IPlatform platform, Func<AppState, PrintersPage, List<(NoticeKind Kind, string Text)>, Task> test) =>
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.Platform = () => platform;
            state.UpdateSettings(s => s with { Printers = [], DefaultPrinterId = null });
            var notices = new List<(NoticeKind, string)>();
            state.Notice += (kind, text) => notices.Add((kind, text));
            var window = new MainWindow(state);
            window.Show();
            try
            {
                window.ShowPage("drucker");
                var page = (PrintersPage)window.PageFor("drucker");
                await page.LoadQueuesAsync();
                Dispatcher.UIThread.RunJobs();
                await test(state, page, notices);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });

    [Fact]
    public void Bekannter_Etikettendrucker_wird_nach_der_Rueckfrage_mit_TSPL_eingerichtet()
    {
        var platform = new FakeUsbQueuePlatform();
        WithPage(platform, async (state, page, notices) =>
        {
            Assert.True(page.UsbDevicesPanel.IsVisible);
            Assert.True(Assert.Single(page.UsbSetUpButtons).IsEnabled);
            Assert.Empty(page.UsbLanguageBoxes);
            var device = Assert.Single(page.UsbDevicesWithoutQueue);

            // Ablehnen legt nichts an und meldet nichts
            page.ConfirmUsbSetup = (_, _) => Task.FromResult(false);
            Assert.False(await page.SetUpUsbAsync(device));
            Assert.Empty(platform.Created);
            Assert.Empty(notices);

            string? asked = null;
            page.ConfirmUsbSetup = (d, queue) => { asked = d.Description + "|" + queue; return Task.FromResult(true); };
            Assert.True(await page.SetUpUsbAsync(device));
            Assert.Equal("MFLABEL DT426B|DT426B", asked);
            var printer = Assert.Single(state.Settings.Printers);
            Assert.Equal((PrinterKind.System, "DT426B", PrinterLanguage.Tspl, "tspl"), (printer.Kind, printer.Address, printer.Language, printer.ProfileId));
            // Mit Warteschlange steht das Gerät nicht mehr in der Liste
            Assert.False(page.UsbDevicesPanel.IsVisible);
        });
    }

    [Fact]
    public void Unbekanntes_Geraet_braucht_erst_die_Druckersprache()
    {
        var platform = new FakeUsbQueuePlatform("usb://HP/LaserJet%20M404?serial=1");
        WithPage(platform, async (state, page, notices) =>
        {
            var button = Assert.Single(page.UsbSetUpButtons);
            var box = Assert.Single(page.UsbLanguageBoxes);
            Assert.False(button.IsEnabled);
            Assert.Null(box.SelectedItem);
            // Kein ZPL-Vorschlag, dafür der Weg für Bürodrucker
            var texts = page.UsbDevicesPanel.Children.OfType<Grid>().Single().Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().Select(t => t.Text!).ToList();
            Assert.DoesNotContain(texts, t => t.Contains("ZPL", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("Bürodrucker", StringComparison.Ordinal));
            var languages = box.Items.OfType<ComboBoxItem>().Select(i => (PrinterLanguage)i.Tag!).ToList();
            Assert.Contains(PrinterLanguage.Tspl, languages);
            Assert.DoesNotContain(PrinterLanguage.Raster, languages);

            // Auch ohne den Knopf: ohne Sprache keine Rückfrage und keine Warteschlange
            bool asked = false;
            page.ConfirmUsbSetup = (_, _) => { asked = true; return Task.FromResult(true); };
            var device = Assert.Single(page.UsbDevicesWithoutQueue);
            Assert.False(await page.SetUpUsbAsync(device));
            Assert.False(asked);
            Assert.Empty(platform.Created);
            Assert.Empty(state.Settings.Printers);
            Assert.Equal(NoticeKind.Warning, Assert.Single(notices).Kind);

            box.SelectedItem = box.Items.OfType<ComboBoxItem>().Single(i => (PrinterLanguage)i.Tag! == PrinterLanguage.Epl2);
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await page.LoadQueuesAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(asked);
            Assert.Equal(PrinterLanguage.Epl2, Assert.Single(state.Settings.Printers).Language);
        });
    }

    [Fact]
    public void Abgelehnte_Passwortabfrage_legt_nichts_an_und_meldet_es_ruhig()
    {
        var platform = new FakeUsbQueuePlatform { Failure = new OperationCanceledException() };
        WithPage(platform, async (state, page, notices) =>
        {
            page.ConfirmUsbSetup = (_, _) => Task.FromResult(true);
            Assert.False(await page.SetUpUsbAsync(Assert.Single(page.UsbDevicesWithoutQueue)));
            Assert.Empty(state.Settings.Printers);
            Assert.Equal((NoticeKind.Warning, "Das Einrichten des Druckers wurde abgebrochen."), Assert.Single(notices));
        });
    }

    [Fact]
    public void Ohne_CUPS_Einrichtung_bleibt_die_Seite_wie_unter_Windows()
    {
        WithPage(new PrintersUiTests.FakePlatform(), (_, page, _) =>
        {
            Assert.False(page.UsbDevicesPanel.IsVisible);
            Assert.Empty(page.UsbDevicesPanel.Children);
            return Task.CompletedTask;
        });
    }
}
