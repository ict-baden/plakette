// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Catalog;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Raster;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Rendering;
using Plakette.Core.Settings;
using Plakette.Tests.Barcodes;
using Plakette.Tests.Import.RasterImport;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Import;
using TextBlock = Avalonia.Controls.TextBlock;

namespace Plakette.Tests.Ui;

/// <summary>
/// „Größe des Etiketts“: Ein PDF oder Bild, das nicht auf die Etiketten des aktiven Druckers passt, fragt vor dem Öffnen nach
/// Größe und Ausschnitt – beim Öffnen, Importieren, Hineinziehen und beim Start gleich. Was passt, öffnet ohne Zwischenfrage.
/// </summary>
[Collection(GlobalModulesCollection.Name)]
public sealed class PictureSizeUiTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private string Pdf(string name, byte[] data)
    {
        var path = _temp.File(name);
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>Ein Drucker, der nie erreicht wird (Datei): <paramref name="loaded"/> = laut Druckerkarte eingelegt.</summary>
    private static void UsePrinter(AppState state, LoadedMedia? loaded, PrinterLanguage language = PrinterLanguage.Zpl, int dpi = 203) => state.UpdateSettings(s => s with
    {
        Printers = [new PrinterDefinition("p1", "Versand", PrinterKind.File, "aus.zpl", dpi) { Language = language, LoadedMedia = loaded }],
        DefaultPrinterId = "p1",
    });

    private static LoadedMedia Labels(double width, double length) => new() { WidthMm = width, LengthMm = length, Media = MediaType.Gap };

    /// <summary>Fenster mit dem eingebauten Import (Katalog des Prozesses danach zurück).</summary>
    private static void WithWindow(Func<AppState, MainWindow, Task> test, LoadedMedia? loaded = null)
    {
        var previous = PlaketteModules.Current;
        PlaketteModules.Use(AppModules.Catalog());
        try
        {
            UiSession.Run(async () =>
            {
                using var state = AppState.OpenDemo(strict: false);
                UsePrinter(state, loaded);
                var window = new MainWindow(state) { Width = 1200, Height = 800 };
                state.AskUnsaved = () => Task.FromResult(UnsavedChoice.Discard);
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    await test(state, window);
                }
                finally
                {
                    foreach (var owned in window.OwnedWindows.ToList()) owned.Close();
                    window.CloseDiscarding();
                }
            });
        }
        finally { PlaketteModules.Use(previous); }
    }

    /// <summary>Der offene Dialog als Fenster; Fehler, wenn keiner offen ist.</summary>
    private static Window Dialog(Window owner)
    {
        Dispatcher.UIThread.RunJobs();
        return Assert.Single(owner.OwnedWindows, w => w.Title == Core.Resources.PrinterImportStrings.PrinterImport_Size_Title);
    }

    private static T Find<T>(Window dialog, string name) where T : Control => dialog.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    private static PictureSizeRequest Request(AppState state, string path) => PictureSizeRequest.For(state, path) ?? throw new InvalidOperationException("keine Rückfrage");

    private static void AssertCodes(LabelDocument document, int index = 0)
    {
        using var print = LabelRenderer.Render(new LabelDocument { Labels = [document.Labels[index]], Assets = document.Assets }, ResolvedLabel.Empty, new RenderOptions { MonochromeThreshold = 128 });
        Assert.Contains(BarcodeTestReader.Read(print, Symbology.Code128), c => c.Text == ShippingSheet.Parcel);
        Assert.Contains(BarcodeTestReader.Read(print, Symbology.QrCode), c => c.Text == ShippingSheet.Url);
    }

    [Fact]
    public void A4_mit_eingelegten_Etiketten_oeffnen_importieren_fertig()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            window.OpenFromSystem(path);
            var dialog = Dialog(window);
            // Vorgewählt: einpassen auf die eingelegten Etiketten, der bedruckte Teil, Originalgröße im Maßstab
            Assert.True(Find<RadioButton>(dialog, "SizeFit").IsChecked);
            // Die Vorlage „4 × 6 Zoll“ ist 101,6 × 152,4 mm groß; die Maße stehen dabei, denn auch die Seite ist in mm genannt
            Assert.Contains("(101,6 × 152,4 mm)", ((ComboBoxItem)Find<ComboBox>(dialog, "SizeTarget").SelectedItem!).Content!.ToString()!, StringComparison.Ordinal);
            var frame = Find<PageCropView>(dialog, "SizeFrame").Area!.Value;
            Assert.InRange(frame.X, 7.7, 8.1);
            Assert.InRange(frame.Width, 99.9, 100.6);
            Assert.Contains(dialog.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Core.Resources.PrinterImportStrings.PrinterImport_Size_ScaleOriginal);
            Click(Find<Button>(dialog, "SizeImport"));
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("designer", window.CurrentSlug);
            var label = Assert.Single(state.Document.Labels);
            Assert.Equal((101.6, 152.4, 203), (label.Setup.WidthMm, label.Setup.HeightMm, label.Setup.Dpi));
            // Gebunden an die Vorlage der eingelegten Etiketten, wie ein neues Etikett für diesen Drucker
            Assert.NotNull(label.StockId);
            Assert.Null(state.DocumentPath);
            Assert.True(state.IsDirty);
            AssertCodes(state.Document);
            // Der Hinweis „passt nicht zur eingelegten Rolle“ bleibt aus
            Assert.Empty(MediaFit.Check(state.Document, state.ActivePrinter!));
        }, Labels(102, 152));
    }

    [Fact]
    public void Abbrechen_laesst_das_offene_Etikett_unberuehrt()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            var before = state.Document;
            int generation = state.LabelGeneration;
            foreach (bool escape in new[] { false, true })
            {
                var opening = state.OpenPathAsync(path);
                var dialog = Dialog(window);
                if (escape) dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                else Click(Find<Button>(dialog, "SizeCancel"));
                Assert.False(await opening);
            }
            Assert.Same(before, state.Document);
            Assert.Equal(generation, state.LabelGeneration);
        });
    }

    [Fact]
    public void Material_und_Laenge_kommen_vom_gewaehlten_Format()
    {
        var a4 = Pdf("a4.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            foreach (var (media, height) in new (MediaType, double?)[] { (MediaType.BlackMark, 160), (MediaType.Continuous, null) })
            {
                // 104 × 160 mm steht nicht im Katalog: Das Format kommt aus den Maßen der eingelegten Rolle
                UsePrinter(state, new LoadedMedia { WidthMm = 104, LengthMm = height, Media = media });
                var opening = state.OpenPathAsync(a4);
                Click(Find<Button>(Dialog(window), "SizeImport"));
                Assert.True(await opening);
                var setup = state.Document.Setup;
                Assert.Equal((104.0, media), (setup.WidthMm, setup.Media));
                Assert.InRange(setup.HeightMm, height ?? 150, height ?? 151);
            }
        });
    }

    [Fact]
    public void Der_Knopf_PDF_importieren_fragt_und_wechselt_in_den_Designer()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            var storage = PictureImportUiTests.Picker(path, _ => { });
            state.Storage = () => storage;
            window.ShowPage("start");
            Dispatcher.UIThread.RunJobs();
            Click(window.PageFor("start").GetLogicalDescendants().OfType<Button>().Single(b => b.Name == PictureImportUi.ButtonName));
            Click(Find<Button>(Dialog(window), "SizeImport"));
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("designer", window.CurrentSlug);
            Assert.Equal((100.0, 150.0), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm));
        });
    }

    [Fact]
    public void In_neuem_Reiter_fragt_auch_die_Live_Verbindung_der_KI_nicht()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            var storage = PictureImportUiTests.Picker(path, _ => { });
            state.Storage = () => storage;
            // Abbrechen: kein leerer Reiter bleibt zurück
            var opening = state.OpenInNewTabAsync();
            Click(Find<Button>(Dialog(window), "SizeCancel"));
            Assert.False(await opening);
            Assert.Single(state.Tabs);

            opening = state.OpenInNewTabAsync();
            Click(Find<Button>(Dialog(window), "SizeImport"));
            Assert.True(await opening);
            Assert.Equal(2, state.Tabs.Count);
            Assert.Equal((100.0, 150.0), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm));

            // Der Weg der KI (Pfad schon bekannt): ohne Dialog, in der Größe der Seite
            state.AskPictureSize = _ => throw new InvalidOperationException("nicht fragen");
            Assert.True(await state.OpenInNewTabAsync(path));
            Assert.Equal(210.0, Math.Round(state.Document.Setup.WidthMm));
        });
    }

    [Fact]
    public void Originalgroesse_behalten_importiert_wie_bisher()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            var opening = state.OpenPathAsync(path);
            var dialog = Dialog(window);
            Find<RadioButton>(dialog, "SizeOriginal").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(Find<PageCropView>(dialog, "SizeFrame").Area);
            Assert.False(Find<ComboBox>(dialog, "SizeTarget").IsEffectivelyEnabled);
            Click(Find<Button>(dialog, "SizeImport"));
            Assert.True(await opening);
            Assert.Equal((210.0, 297.0), (Math.Round(state.Document.Setup.WidthMm), Math.Round(state.Document.Setup.HeightMm)));
            Assert.Equal(DitherMode.FloydSteinberg, state.Document.Items.OfType<ImageItem>().Single().DitherMode);
        });
    }

    [Fact]
    public void Was_passt_oder_kein_Bild_ist_oeffnet_ohne_Rueckfrage()
    {
        var fits = Pdf("klein.pdf", ShippingSheet.Pdf((100, 150, canvas => ShippingSheet.Label(canvas, 0, 0))));
        var a4 = Pdf("a4.pdf", ShippingSheet.A4());
        var flat = Pdf("flach.pdf", ShippingSheet.Pdf((60, 40, canvas => ShippingSheet.Block(canvas, 5, 5, 20, 5))));
        var zpl = _temp.File("alt.zpl");
        File.WriteAllText(zpl, "^XA^PW1700^FO10,10^A0N,30,30^FDTest^FS^XZ");
        var broken = Pdf("kaputt.pdf", "%PDF-1.7 kaputt"u8.ToArray());
        WithWindow(async (state, window) =>
        {
            state.AskPictureSize = _ => throw new InvalidOperationException("nicht fragen");
            Assert.True(await state.OpenPathAsync(fits));
            Assert.Equal(100.0, Math.Round(state.Document.Setup.WidthMm));
            Assert.True(await state.OpenPathAsync(zpl));
            Assert.False(await state.OpenPathAsync(broken));
            Assert.False(await state.OpenPathAsync(_temp.File("fehlt.pdf")));
            Assert.False(await state.OpenPathAsync("un\0gueltig.pdf"));

            // Eingelegt sind kleine Etiketten: 100 × 150 mm sind schmal genug für den Druckkopf, aber zu groß für die Rolle
            UsePrinter(state, Labels(60, 40));
            Assert.Null(PictureSizeRequest.For(state, flat));
            Assert.NotNull(PictureSizeRequest.For(state, fits));
            // Endlosmaterial: nur die Breite zählt
            UsePrinter(state, new LoadedMedia { WidthMm = 100, Media = MediaType.Continuous });
            Assert.Null(PictureSizeRequest.For(state, fits));
            Assert.NotNull(PictureSizeRequest.For(state, a4));
            // Bürodrucker, Band, Druckergruppe und kein Drucker: nie
            UsePrinter(state, null, PrinterLanguage.Raster);
            Assert.Null(PictureSizeRequest.For(state, a4));
            UsePrinter(state, null, PrinterLanguage.BrotherPt);
            Assert.Null(PictureSizeRequest.For(state, a4));
            state.UpdateSettings(s => s with { Printers = [new PrinterDefinition("p1", "Gruppe", PrinterKind.Group, "", 203)] });
            Assert.Null(PictureSizeRequest.For(state, a4));
            state.UpdateSettings(s => s with { Printers = [] });
            Assert.Null(PictureSizeRequest.For(state, a4));
        });
    }

    [Fact]
    public void Ohne_Angabe_zur_Rolle_sind_100_mal_150_mm_vorgewaehlt_bei_Brother_QL_die_breiteste_Rolle()
    {
        var a4 = Pdf("a4.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            var target = Request(state, a4).Targets[0];
            Assert.Equal((100.0, 150.0), (target.WidthMm, target.HeightMm));

            UsePrinter(state, null, PrinterLanguage.BrotherQl, 300);
            var request = Request(state, a4);
            Assert.Equal((62.0, null, 300), (request.Targets[0].WidthMm, request.Targets[0].HeightMm, request.Dpi));
            var opening = state.OpenPathAsync(a4);
            Click(Find<Button>(Dialog(window), "SizeImport"));
            Assert.True(await opening);
            // Länge nach Inhalt, Endlosmaterial, Rand für die Kanten, die der Drucker nicht erreicht
            var setup = state.Document.Setup;
            Assert.Equal((62.0, MediaType.Continuous, 300), (setup.WidthMm, setup.Media, setup.Dpi));
            Assert.InRange(setup.HeightMm, 85, 95);
            Assert.InRange(state.Document.Items.OfType<ImageItem>().Single().X, 1.9, 2.1);
        });
    }

    [Fact]
    public void Mehrere_Seiten_blaettern_und_alle_werden_Etiketten()
    {
        var path = Pdf("pakete.pdf", ShippingSheet.Pdf((210, 297, canvas => ShippingSheet.Label(canvas, 8, 8)), (210, 297, null), (210, 297, canvas => ShippingSheet.Label(canvas, 100, 140))));
        WithWindow(async (state, window) =>
        {
            var opening = state.OpenPathAsync(path);
            var dialog = Dialog(window);
            var view = Find<PageCropView>(dialog, "SizeFrame");
            var first = view.Area!.Value;
            Assert.False(Find<Button>(dialog, "SizePrevious").IsEnabled);
            Click(Find<Button>(dialog, "SizeNext"));
            Assert.Contains(dialog.GetLogicalDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == Core.Resources.PrinterImportStrings.PrinterImport_Size_Empty);
            Click(Find<Button>(dialog, "SizeNext"));
            Assert.False(Find<Button>(dialog, "SizeNext").IsEnabled);
            // „Inhalt erkennen“ gilt je Seite
            Assert.InRange(view.Area!.Value.X - first.X, 91.5, 92.5);
            Click(Find<Button>(dialog, "SizeImport"));
            Assert.True(await opening);
            Assert.Equal(3, state.Document.Labels.Count);
            AssertCodes(state.Document, 0);
            AssertCodes(state.Document, 2);
            // Auf der Seite Drucken ist „Alle Etiketten“ vorgewählt, wie nach jedem mehrseitigen Import
            Assert.True(state.ActiveTab.PrintChoice?.All);
        });
    }

    [Fact]
    public void Ausschnitt_mit_Maus_Tastatur_und_Feldern()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        WithWindow(async (state, window) =>
        {
            var opening = state.OpenPathAsync(path);
            var dialog = Dialog(window);
            var view = Find<PageCropView>(dialog, "SizeFrame");
            dialog.UpdateLayout();
            Point At(double x, double y) => view.TranslatePoint(view.ToView(x, y), dialog)!.Value;
            void DragTo((double X, double Y) from, (double X, double Y) to)
            {
                dialog.MouseDown(At(from.X, from.Y), MouseButton.Left);
                dialog.MouseMove(At((from.X + to.X) / 2, (from.Y + to.Y) / 2));
                dialog.MouseMove(At(to.X, to.Y));
                dialog.MouseUp(At(to.X, to.Y), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            // Neben dem Rahmen: ein neuer Rahmen
            DragTo((130, 180), (180, 260));
            var area = view.Area!.Value;
            Assert.InRange(area.X, 129, 131);
            Assert.InRange(area.Y, 179, 181);
            Assert.InRange(area.Width, 49, 51);
            Assert.InRange(area.Height, 79, 81);
            // Innen: verschieben, bis an den Rand der Seite
            DragTo((150, 220), (20, 100));
            Assert.Equal((0.0, area.Width), (view.Area!.Value.X, view.Area!.Value.Width));
            // Anfasser rechts unten: Größe
            var moved = view.Area!.Value;
            DragTo((moved.X + moved.Width, moved.Y + moved.Height), (120, 170));
            Assert.InRange(view.Area!.Value.Width, 119, 121);
            Assert.Equal(moved.Y, view.Area!.Value.Y);
            // Die Felder folgen
            Assert.Equal((decimal)view.Area!.Value.Width, Find<NumericUpDown>(dialog, "SizeWidth").Value);

            // Pfeiltasten: verschieben, mit Umschalt die Größe
            var before = view.Area!.Value;
            view.Focus();
            dialog.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            dialog.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
            Assert.Equal((Math.Round(before.X + 1, 1), Math.Round(before.Height + 1, 1)), (Math.Round(view.Area!.Value.X, 1), Math.Round(view.Area!.Value.Height, 1)));

            // Felder: der Rahmen folgt und bleibt auf der Seite
            Find<NumericUpDown>(dialog, "SizeLeft").Value = 7;
            Find<NumericUpDown>(dialog, "SizeTop").Value = 7;
            Find<NumericUpDown>(dialog, "SizeWidth").Value = 102;
            Find<NumericUpDown>(dialog, "SizeHeight").Value = 152;
            Assert.Equal(new PageArea(7, 7, 102, 152), view.Area);
            Find<NumericUpDown>(dialog, "SizeLeft").Value = 150;
            Assert.InRange(view.Area!.Value.Width, 59, 60);
            Find<NumericUpDown>(dialog, "SizeLeft").Value = 7;
            Find<NumericUpDown>(dialog, "SizeWidth").Value = 102;
            // 102 × 152 mm auf 100 × 150 mm: 2 mm zu viel, verkleinert; das Ergebnis kommt auf dem Etikett an
            Click(Find<Button>(dialog, "SizeImport"));
            Assert.True(await opening);
            var item = state.Document.Items.OfType<ImageItem>().Single();
            Assert.InRange(item.WidthMm, 94, 96.1);
            AssertCodes(state.Document);
        });
    }

    [Fact]
    public void Eigene_Groesse_Drehung_ganze_Seite_und_Hinweis_zum_Massstab()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4(20, 30, sideways: true));
        WithWindow(async (state, window) =>
        {
            var dialog = new PictureSizeDialog(Request(state, path));
            dialog.Window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((100, 1), (dialog.Placement!.Percent, dialog.Placement.QuarterTurns));
            var rotation = Find<ComboBox>(dialog.Window, "SizeRotation");
            rotation.SelectedIndex = 1;
            Assert.Equal(0, dialog.Placement!.QuarterTurns);
            Assert.InRange(dialog.Placement.Percent, 60, 70);
            string small = Core.Resources.PrinterImportStrings.PrinterImport_Size_Small;
            bool Warned() => dialog.Window.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == small);
            Assert.True(Warned());
            rotation.SelectedIndex = 0;
            Assert.False(Warned());
            Click(Find<Button>(dialog.Window, "SizeWhole"));
            Assert.Equal(210, dialog.View.Area!.Value.Width, 0.2);
            Assert.True(Warned());
            Click(Find<Button>(dialog.Window, "SizeDetect"));

            var target = Find<ComboBox>(dialog.Window, "SizeTarget");
            target.SelectedIndex = target.Items.Count - 1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(Find<NumericUpDown>(dialog.Window, "SizeLabelWidth").IsEffectivelyVisible);
            Find<NumericUpDown>(dialog.Window, "SizeLabelWidth").Value = 80;
            Find<NumericUpDown>(dialog.Window, "SizeLabelHeight").Value = 120;
            Assert.InRange(dialog.Placement!.Percent, 75, 77);
            Click(Find<Button>(dialog.Window, "SizeImport"));
            Assert.Equal((80.0, 120.0, null), (dialog.Result!.Fit!.WidthMm, dialog.Result.Fit.HeightMm, dialog.Result.Format));
            await Task.CompletedTask;
        });
    }

    [Fact]
    public void Datei_vom_Start_fragt_sobald_das_Fenster_offen_ist()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        var small = Pdf("klein.pdf", ShippingSheet.Pdf((80, 50, canvas => ShippingSheet.Block(canvas, 5, 5, 20, 5))));
        var previous = PlaketteModules.Current;
        PlaketteModules.Use(AppModules.Catalog());
        try
        {
            UiSession.Run(async () =>
            {
                using var state = AppState.OpenDemo(strict: false);
                UsePrinter(state, Labels(102, 152));
                state.OpenOnStart(small);
                Assert.Null(state.PendingPicture);
                Assert.Equal(80.0, Math.Round(state.Document.Setup.WidthMm));

                state.NewDocument();
                state.OpenOnStart(path);
                Assert.Equal(path, state.PendingPicture);
                var window = new MainWindow(state) { Width = 1200, Height = 800 };
                window.Show();
                try
                {
                    Click(Find<Button>(Dialog(window), "SizeImport"));
                    Dispatcher.UIThread.RunJobs();
                    await Task.Yield();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Null(state.PendingPicture);
                    Assert.Equal(101.6, state.Document.Setup.WidthMm);
                    Assert.Equal("designer", window.CurrentSlug);
                }
                finally
                {
                    window.CloseDiscarding();
                }
            });
        }
        finally { PlaketteModules.Use(previous); }
    }

    [Fact]
    public void Datei_vom_Start_nach_einem_Absturz_oeffnet_neben_dem_wiederhergestellten_Etikett()
    {
        var path = Pdf("paket.pdf", ShippingSheet.A4());
        var settings = _temp.File("einstellungen.json");
        var recovery = _temp.File("Wiederherstellung");
        var previous = PlaketteModules.Current;
        PlaketteModules.Use(AppModules.Catalog());
        try
        {
            UiSession.Run(async () =>
            {
                using (var crashed = AppState.OpenWith(settings))
                {
                    UsePrinter(crashed, Labels(102, 152));
                    crashed.Document.Items.Add(new TextItem { Content = "Arbeit vor dem Absturz" });
                    crashed.MarkEdited();
                    crashed.EnableRecovery(recovery, startTimer: false);
                    Assert.Equal(1, crashed.SaveRecovery());
                }
                // Der nächste Start mit einem PDF, in der Reihenfolge von App: Datei, Wiederherstellung, Fenster
                using var state = AppState.OpenWith(settings);
                state.OpenOnStart(path);
                state.EnableRecovery(recovery, startTimer: false);
                Assert.Equal(path, state.PendingPicture);
                var window = new MainWindow(state) { Width = 1200, Height = 800 };
                int asked = 0;
                state.AskUnsaved = () =>
                {
                    asked++;
                    return Task.FromResult(UnsavedChoice.Discard);
                };
                window.Show();
                try
                {
                    Click(Find<Button>(Dialog(window), "SizeImport"));
                    Dispatcher.UIThread.RunJobs();
                    await Task.Yield();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(0, asked);
                    Assert.Equal(2, state.Tabs.Count);
                    Assert.Equal(101.6, state.Document.Setup.WidthMm);
                    Assert.Equal("Arbeit vor dem Absturz", Assert.IsType<TextItem>(Assert.Single(state.Tabs[0].Document.Items)).Content);
                    // Die Sicherung der geretteten Arbeit bleibt, bis sie gespeichert oder geschlossen ist
                    state.SaveRecovery();
                    Assert.Contains(Directory.GetFiles(recovery, "reiter-*.plakette", SearchOption.AllDirectories),
                        f => File.ReadAllText(f).Contains("Arbeit vor dem Absturz", StringComparison.Ordinal));
                }
                finally
                {
                    window.CloseDiscarding();
                }
            });
        }
        finally { PlaketteModules.Use(previous); }
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("zh-Hans")]
    public void Dialog_schneidet_bei_640_mal_480_nichts_ab_und_geht_mit_der_Tastatur(string language)
    {
        var path = Pdf("Paketschein der letzten Lieferung.pdf", ShippingSheet.Pdf((210, 297, canvas => ShippingSheet.Label(canvas, 8, 8)), (210, 297, canvas => ShippingSheet.Block(canvas, 5, 5, 200, 280))));
        WithWindow(async (state, window) =>
        {
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            try
            {
                var dialog = new PictureSizeDialog(Request(state, path));
                dialog.Window.Width = 640;
                dialog.Window.Height = 480;
                dialog.Window.Show();
                // Der ungünstigste Fall: eigene Größe, zweite Seite, Warnung zum Maßstab
                var target = Find<ComboBox>(dialog.Window, "SizeTarget");
                target.SelectedIndex = target.Items.Count - 1;
                Click(Find<Button>(dialog.Window, "SizeNext"));
                Dispatcher.UIThread.RunJobs();
                dialog.Window.UpdateLayout();
                var cut = SmallWindowUiTests.CutOff(dialog.Window, (Control)dialog.Window.Content!);
                Assert.True(cut.Count == 0, string.Join("; ", cut));
                var import = Find<Button>(dialog.Window, "SizeImport");
                var bottom = import.TranslatePoint(new Point(0, import.Bounds.Height), dialog.Window)!.Value.Y;
                Assert.InRange(bottom, 0, 480);
                Assert.True(dialog.View.Bounds is { Width: > 150, Height: > 150 }, dialog.View.Bounds.ToString());

                // Mit Tab kommt man zu jedem Element
                var expected = new HashSet<string> { "SizeImport", "SizeCancel", "SizeFrame", "SizeTarget", "SizeRotation", "SizeDetect", "SizeWhole", "SizePrevious" };
                import.Focus();
                for (int i = 0; i < 60 && expected.Count > 0; i++)
                {
                    if (dialog.Window.FocusManager?.GetFocusedElement() is Control { Name: { } name }) expected.Remove(name);
                    dialog.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Empty(expected);
                dialog.Window.Close();
                await Task.CompletedTask;
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }
        });
    }
}
