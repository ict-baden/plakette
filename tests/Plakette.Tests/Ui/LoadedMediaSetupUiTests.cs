// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Plakette.Core.Catalog;
using Plakette.Core.Devices;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.UI;
using Plakette.UI.Pages;
using Plakette.UI.PrinterUx;

namespace Plakette.Tests.Ui;

/// <summary>
/// „Etikett beim Drucker-Anlegen“ ohne Bildschirm (Avalonia.Headless): nach dem Anlegen eines Druckers fragt die Seite Drucker
/// „Welche Etiketten sind eingelegt?“ – mit Abfrage eines Fake-Druckers (Ergebnis zur Bestätigung, Fehler still) oder nur mit
/// der Auswahl der passenden Formate – und merkt die Wahl als eingelegte Rolle. Ein neues Etikett für diesen Drucker hat das
/// Format der Rolle oben als „Eingelegt“ vorausgewählt; alle anderen Formate bleiben wählbar. Nie ein echter Drucker: die
/// Abfrage ist ersetzt, Netzwerkadressen nur 127.0.0.1.
/// </summary>
public sealed class LoadedMediaSetupUiTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Click(ToggleButton button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void WithWindow(Func<AppState, MainWindow, List<(NoticeKind Kind, string Text)>, Task> test)
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var notices = new List<(NoticeKind, string)>();
            state.Notice += (kind, text) => notices.Add((kind, text));
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                await test(state, window, notices);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    private static PrintersPage Printers(MainWindow window)
    {
        window.ShowPage("drucker");
        Dispatcher.UIThread.RunJobs();
        return (PrintersPage)window.PageFor("drucker");
    }

    private static NewLabelChooser Chooser(MainWindow window)
    {
        window.ShowPage("start");
        Dispatcher.UIThread.RunJobs();
        return ((StartPage)window.PageFor("start")).Chooser;
    }

    /// <summary>Fügt einen Netzwerkdrucker auf 127.0.0.1 hinzu und gibt ihn zurück.</summary>
    private static PrinterDefinition AddNetwork(AppState state, PrintersPage page, int port)
    {
        Assert.True(page.AddPrinter(PrinterKind.Network, "127.0.0.1:" + port));
        return state.Settings.Printers.Single(p => p.Address == "127.0.0.1:" + port);
    }

    private static PrinterDefinition Stored(AppState state, string id) => state.Settings.Printers.Single(p => p.Id == id);

    [Fact]
    public void Anlegen_mit_Abfrage_zeigt_das_Ergebnis_und_speichert_die_Rolle()
    {
        WithWindow(async (state, window, notices) =>
        {
            var page = Printers(window);
            var reported = new LoadedMedia { WidthMm = 24, Media = MediaType.Continuous, Name = "TZe 24 mm", Source = LoadedMediaSource.Printer };
            var asked = new List<string>();
            page.CanQueryMedia = _ => true;
            page.QueryMedia = (printer, ct) =>
            {
                asked.Add(printer.Name);
                return Task.FromResult(new MediaReport(true, reported, true, null, [], null));
            };
            var printer = AddNetwork(state, page, 9201);
            var step = Assert.IsType<LoadedMediaStep>(page.MediaStep);
            Assert.Equal(printer.Id, step.PrinterId);
            Assert.True(step.IsVisible);
            await page.MediaStepQuery!;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["127.0.0.1"], asked);
            Assert.Equal(LoadedMediaQueryState.Reported, step.QueryState);
            Assert.StartsWith("Der Drucker meldet: 24 mm endlos", step.StatusText, StringComparison.Ordinal);
            Assert.True(step.UseReportedButton.IsVisible);
            // Die Auswahl steht trotzdem da (ein anderes Format ginge auch)
            Assert.NotEmpty(step.FormatChips);

            Click(step.UseReportedButton);
            Assert.Equal(reported, Stored(state, printer.Id).LoadedMedia);
            Assert.Null(page.MediaStep);
            Assert.False(step.IsVisible);
            Assert.Equal(NoticeKind.Success, notices[^1].Kind);
            Assert.StartsWith("Eingelegte Etiketten für „127.0.0.1“ gemerkt: 24 mm endlos", notices[^1].Text, StringComparison.Ordinal);
            // Die Druckerkarte zeigt die Rolle
            var card = page.Cards.Single(c => c.PrinterId == printer.Id);
            Assert.StartsWith("24 mm endlos", card.LoadedMediaText.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Anlegen_ohne_Abfrage_zeigt_die_Auswahl_und_merkt_das_gewaehlte_Format()
    {
        WithWindow((state, window, notices) =>
        {
            var page = Printers(window);
            bool asked = false;
            page.CanQueryMedia = _ => false;
            page.QueryMedia = (_, _) =>
            {
                asked = true;
                throw new InvalidOperationException();
            };
            var printer = AddNetwork(state, page, 9202);
            var step = Assert.IsType<LoadedMediaStep>(page.MediaStep);
            Assert.Null(page.MediaStepQuery);
            Assert.Equal(LoadedMediaQueryState.None, step.QueryState);
            Assert.Equal("", step.StatusText);
            Assert.False(asked);
            // Die passenden Formate der Familie (ZPL-Industriedrucker: Katalog, gängige Größen zuerst)
            Assert.Contains("plakette.roll.100x50", step.FormatChips.Keys);
            Assert.True(step.FormatChips.Count <= NewLabelChooser.MaxFormatChips);

            Click(step.FormatChips["plakette.roll.100x50"]);
            var media = Stored(state, printer.Id).LoadedMedia!;
            Assert.Equal((100.0, 50.0, MediaType.Gap, LoadedMediaSource.User), (media.WidthMm!.Value, media.LengthMm!.Value, media.Media!.Value, media.Source));
            Assert.NotNull(media.Name);
            Assert.Null(page.MediaStep);

            // Überspringen merkt nichts
            var second = AddNetwork(state, page, 9203);
            Click(page.MediaStep!.SkipButton);
            Assert.Null(Stored(state, second.Id).LoadedMedia);
            Assert.Null(page.MediaStep);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Abfrage_ohne_Antwort_bleibt_still_und_ohne_Breite_ergaenzt_sie_die_Wahl()
    {
        WithWindow(async (state, window, notices) =>
        {
            var page = Printers(window);
            page.CanQueryMedia = _ => true;
            page.QueryMedia = (_, _) => Task.FromException<MediaReport>(new IOException("keine Antwort"));
            var first = AddNetwork(state, page, 9204);
            var step = page.MediaStep!;
            await page.MediaStepQuery!;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(LoadedMediaQueryState.Failed, step.QueryState);
            Assert.Equal("", step.StatusText);
            Assert.True(step.IsVisible);
            Assert.NotEmpty(step.FormatChips);
            Assert.DoesNotContain(notices, n => n.Kind is NoticeKind.Error or NoticeKind.Warning);
            Assert.Null(Stored(state, first.Id).LoadedMedia);

            // ZPL meldet Art, Länge und Verfahren, aber keine Breite: kein „Übernehmen“, die Wahl übernimmt das Verfahren
            var zpl = new LoadedMedia { LengthMm = 50, Media = MediaType.Gap, Method = PrintMethod.ThermalTransfer, Source = LoadedMediaSource.Printer };
            page.QueryMedia = (_, _) => Task.FromResult(new MediaReport(true, zpl, false, 104, [], null));
            var second = AddNetwork(state, page, 9205);
            step = page.MediaStep!;
            await page.MediaStepQuery!;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(LoadedMediaQueryState.Reported, step.QueryState);
            Assert.False(step.UseReportedButton.IsVisible);
            Click(step.FormatChips["plakette.roll.100x50"]);
            var media = Stored(state, second.Id).LoadedMedia!;
            Assert.Equal((100.0, 50.0, PrintMethod.ThermalTransfer), (media.WidthMm!.Value, media.LengthMm!.Value, media.Method!.Value));
        });
    }

    [Fact]
    public void Gemeldetes_Format_ist_markiert_und_wird_erst_mit_der_Bestaetigung_gemerkt()
    {
        WithWindow((state, window, _) =>
        {
            var page = Printers(window);
            page.CanQueryMedia = _ => false;

            // Ein Format jenseits der Knöpfe („Weitere Formate“); der Drucker meldet Bezeichnung, Länge und Verfahren, keine Breite
            var printer = AddNetwork(state, page, 9206);
            var step = page.MediaStep!;
            Assert.True(step.Formats.Count > NewLabelChooser.MaxFormatChips);
            var far = step.Formats.Skip(NewLabelChooser.MaxFormatChips).First(f => step.Formats.Count(g => g.Name == f.Name) == 1);
            step.ShowReport(new MediaReport(true, new LoadedMedia { Name = far.Name, LengthMm = far.HeightMm, Media = far.Media, Method = PrintMethod.DirectThermal, Source = LoadedMediaSource.Printer }, false, null, [], null));
            Assert.Equal(LoadedMediaQueryState.Reported, step.QueryState);
            Assert.Equal(far.Key, step.MatchedFormat?.Key);
            Assert.Same(far, (step.MoreBox.SelectedItem as ComboBoxItem)?.Tag);
            // Nur markiert, noch nicht gemerkt: der Schritt bleibt offen, ein Knopf mit dem Formatnamen bestätigt
            Assert.Null(Stored(state, printer.Id).LoadedMedia);
            Assert.Same(step, page.MediaStep);
            Assert.True(step.UseReportedButton.IsVisible);
            Assert.Contains(far.Name, step.UseReportedButton.Content as string, StringComparison.Ordinal);
            Click(step.UseReportedButton);
            var media = Stored(state, printer.Id).LoadedMedia!;
            Assert.Equal(far.CrossMm, media.WidthMm!.Value, 1);
            Assert.Equal(PrintMethod.DirectThermal, media.Method);
            Assert.Null(page.MediaStep);

            // Als Knopf: ebenso markiert und erst mit der Bestätigung gemerkt
            var second = AddNetwork(state, page, 9207);
            step = page.MediaStep!;
            var near = step.Formats.Take(NewLabelChooser.MaxFormatChips).First(f => step.Formats.Count(g => g.Name == f.Name) == 1);
            step.ShowReport(new MediaReport(true, new LoadedMedia { Name = near.Name, Source = LoadedMediaSource.Printer }, false, null, [], null));
            Assert.True(step.FormatChips[near.Key].IsChecked);
            Assert.Null(step.MoreBox.SelectedItem);
            Assert.Null(Stored(state, second.Id).LoadedMedia);
            Click(step.UseReportedButton);
            Assert.Equal(near.CrossMm, Stored(state, second.Id).LoadedMedia!.WidthMm!.Value, 1);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Gruppe_bekommt_keinen_Schritt()
    {
        WithWindow((state, window, _) =>
        {
            var page = Printers(window);
            page.CanQueryMedia = _ => throw new InvalidOperationException("Gruppen werden nie gefragt");
            Assert.True(page.AddPrinter(PrinterKind.Group, "", "Gruppe"));
            Assert.Null(page.MediaStep);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Neues_Etikett_hat_die_eingelegte_Rolle_vorausgewaehlt_und_laesst_andere_zu()
    {
        WithWindow((state, window, _) =>
        {
            var loaded = new PrinterDefinition("zpl-loaded", "Lager", PrinterKind.Network, "127.0.0.1:9206")
            {
                LoadedMedia = new LoadedMedia { WidthMm = 63, LengthMm = 29, Media = MediaType.Gap },
            };
            var pt = new PrinterDefinition("pt-loaded", "Band", PrinterKind.File, Path.Combine(Path.GetTempPath(), "band.ptr"))
            {
                Language = PrinterLanguage.BrotherPt,
                ProfileId = "brother-pt-p710bt",
                LoadedMedia = new LoadedMedia { WidthMm = 24, Media = MediaType.Continuous, Source = LoadedMediaSource.Printer },
            };
            var plain = new PrinterDefinition("zpl-plain", "Ohne Rolle", PrinterKind.Network, "127.0.0.1:9207");
            state.UpdateSettings(s => s with { Printers = [.. s.Printers, loaded, pt, plain] });
            var chooser = Chooser(window);

            // Katalogfamilie, Maße ohne Katalogformat: eigenes Format oben als „Eingelegt“, vorausgewählt und fokussiert
            chooser.ChoosePrinter(Stored(state, loaded.Id));
            var format = chooser.LoadedFormat!;
            Assert.Equal(LoadedFormats.LoadedKey, format.Key);
            Assert.Same(format, chooser.Format);
            Assert.True(chooser.LoadedChip!.IsChecked);
            Assert.Equal("Eingelegt: 63 × 29 mm", Avalonia.Automation.AutomationProperties.GetName(chooser.LoadedChip));
            Assert.True(chooser.LoadedChip.IsFocused);
            Assert.Equal((63m, 29m), (chooser.SizeBoxes.Width.Value!.Value, chooser.SizeBoxes.Height.Value!.Value));
            // Andere Formate bleiben wählbar
            Click(chooser.FormatChips["plakette.roll.100x50"]);
            Assert.Equal("plakette.roll.100x50", chooser.Format!.Key);
            Assert.False(chooser.LoadedChip.IsChecked);
            Click(chooser.LoadedChip);
            Click(chooser.CreateButton);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((63.0, 29.0, loaded.Id), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm, state.Document.Setup.Printer!.PrinterId));

            // P-touch: das gemeldete 24-mm-Band oben, nicht noch einmal unter den Bändern; die anderen Bänder wählbar
            chooser = Chooser(window);
            chooser.ChoosePrinter(Stored(state, pt.Id));
            Assert.Equal("tape-24", chooser.LoadedFormat!.Key);
            Assert.Equal("tape-24", chooser.Format!.Key);
            Assert.Equal(["tape-24", "tape-6", "tape-9", "tape-12", "tape-18"], chooser.FormatChips.Keys);
            Click(chooser.FormatChips["tape-12"]);
            Assert.Equal("tape-12", chooser.Format!.Key);

            // Ohne gemerkte Rolle wie bisher: kein „Eingelegt“, das erste Format vorgewählt
            chooser.ChoosePrinter(Stored(state, plain.Id));
            Assert.Null(chooser.LoadedFormat);
            Assert.Null(chooser.LoadedChip);
            Assert.Same(chooser.Formats[0], chooser.Format);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Offener_Formatschritt_zeigt_eine_eben_gemerkte_Rolle()
    {
        WithWindow((state, window, _) =>
        {
            var printer = new PrinterDefinition("zpl-later", "Später", PrinterKind.Network, "127.0.0.1:9210");
            state.UpdateSettings(s => s with { Printers = [.. s.Printers, printer] });
            var chooser = Chooser(window);
            chooser.ChoosePrinter(Stored(state, printer.Id));
            Assert.Equal(ChooserStep.Format, chooser.Step);
            Assert.Null(chooser.LoadedFormat);

            // Auf der Seite Drucker die eingelegten Etiketten merken (wie die Druckerkarte), zurück zu Start
            Printers(window);
            state.UpdateSettings(s => s with { Printers = [.. s.Printers.Select(p => p.Id == printer.Id ? p with { LoadedMedia = new LoadedMedia { WidthMm = 57, LengthMm = 32, Media = MediaType.Gap } } : p)] });
            chooser = Chooser(window);
            Assert.Equal(ChooserStep.Format, chooser.Step);
            Assert.Same(Stored(state, printer.Id), chooser.Printer);
            Assert.NotNull(chooser.LoadedChip);
            Assert.Equal((57.0, 32.0), (chooser.LoadedFormat!.WidthMm, chooser.LoadedFormat.HeightMm));
            Assert.Same(chooser.LoadedFormat, chooser.Format);

            // Eine eigene Wahl bleibt bei anderen Änderungen des Druckers (gleiche Rolle) stehen
            Click(chooser.FormatChips["plakette.roll.100x50"]);
            state.UpdateSettings(s => s with { Printers = [.. s.Printers.Select(p => p.Id == printer.Id ? p with { Name = "Umbenannt" } : p)] });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Umbenannt", chooser.Printer!.Name);
            Assert.Equal("plakette.roll.100x50", chooser.Format?.Key);

            // Der Drucker ist weg: zurück zu „Für welchen Drucker?“
            state.UpdateSettings(s => s with { Printers = [.. s.Printers.Where(p => p.Id != printer.Id)] });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ChooserStep.Printer, chooser.Step);
            Assert.DoesNotContain(chooser.PrinterButtons, b => b.Tag is PrinterDefinition p && p.Id == printer.Id);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Neues_Etikett_ohne_Auswahl_nimmt_die_Rolle_des_aktiven_Druckers()
    {
        WithWindow(async (state, window, _) =>
        {
            var loaded = new PrinterDefinition("zpl-loaded", "Lager", PrinterKind.Network, "127.0.0.1:9208")
            {
                LoadedMedia = new LoadedMedia { WidthMm = 57, LengthMm = 32, Media = MediaType.BlackMark },
            };
            state.UpdateSettings(s => s with { Printers = [.. s.Printers, loaded], DefaultPrinterId = loaded.Id });
            Assert.True(await state.NewAsync());
            Assert.Equal((57.0, 32.0, MediaType.BlackMark), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm, state.Document.Setup.Media));

            // Die einfache Ansicht bekommt dasselbe über die kleine Schnittstelle
            Assert.Equal(LoadedFormats.LoadedKey, state.LoadedFormat(loaded)!.Key);
            Assert.True(await state.NewForPrinterAsync(loaded));
            Assert.Equal((57.0, 32.0, loaded.Id), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm, state.Document.Setup.Printer!.PrinterId));

            // Assistent: schon beim Öffnen für den Standarddrucker das Format seiner Rolle (nicht die zuletzt angelegte Größe)
            state.UpdateSettings(s => s with { NewLabelWidthMm = 100, NewLabelHeightMm = 50, NewLabelPrinterId = null });
            var wizard = new Plakette.UI.Catalog.NewLabelWizard(state, state.Stocks);
            Assert.Equal(loaded.Id, wizard.Model.Printer?.Id);
            Assert.Equal((57.0, 32.0, MediaType.BlackMark), (wizard.Model.Setup.WidthMm, wizard.Model.Setup.HeightMm, wizard.Model.Setup.Media));
            wizard.Window.Show();
            // Ein anderer Drucker ohne Rolle lässt die Größe stehen (änderbar), die erneute Wahl bringt die Rolle wieder
            wizard.Page<Plakette.UI.Catalog.PrinterPage>().Choose((string?)null);
            Assert.Null(wizard.Model.Printer);
            wizard.Model.Change(l => (l.Setup.WidthMm, l.Setup.HeightMm) = (100, 50));
            wizard.Page<Plakette.UI.Catalog.PrinterPage>().Choose(loaded.Id);
            Assert.Equal((57.0, 32.0, MediaType.BlackMark), (wizard.Model.Setup.WidthMm, wizard.Model.Setup.HeightMm, wizard.Model.Setup.Media));
            wizard.Cancel();

            // Assistent für den unter „Neue Etiketten“ gemerkten Drucker: ebenfalls dessen Rolle
            var other = new PrinterDefinition("zpl-other", "Versand", PrinterKind.Network, "127.0.0.1:9209")
            {
                LoadedMedia = new LoadedMedia { WidthMm = 100, LengthMm = 150, Media = MediaType.Gap },
            };
            state.UpdateSettings(s => s with { Printers = [.. s.Printers, other], NewLabelPrinterId = other.Id });
            wizard = new Plakette.UI.Catalog.NewLabelWizard(state, state.Stocks);
            wizard.Window.Show();
            Assert.Equal(other.Id, wizard.Model.Printer?.Id);
            Assert.Equal((100.0, 150.0, MediaType.Gap), (wizard.Model.Setup.WidthMm, wizard.Model.Setup.HeightMm, wizard.Model.Setup.Media));
            wizard.Cancel();
            state.UpdateSettings(s => s with { NewLabelPrinterId = null });

            // Ohne Rolle wie bisher: die gemerkte Größe für neue Etiketten
            state.UpdateSettings(s => s with { Printers = [.. s.Printers.Select(p => p.Id == loaded.Id ? p with { LoadedMedia = null } : p)] });
            Assert.True(await state.NewAsync());
            Assert.Equal((state.Settings.NewLabelWidthMm, state.Settings.NewLabelHeightMm), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm));
        });
    }
}
