// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Ai;
using Plakette.UI.Pages;
using SkiaSharp;

namespace Plakette.Tests.Ui;

/// <summary>
/// <c>--screenshots</c> rendert alle Seiten hell und dunkel per RenderTargetBitmap – ohne sichtbaren Desktop, also auch
/// in einer Dienst-Sitzung oder in CI.
/// </summary>
public sealed class ScreenshotTests
{
    [Fact]
    public void Rendert_alle_Seiten_hell_und_dunkel()
    {
        using var temp = new TempFolder();
        int code = -1;
        UiSession.Run(async () => code = await Screenshots.RunAsync(temp.Path, "beide"));

        Assert.Equal(0, code);
        foreach (var slug in MainWindow.PageSlugs)
            foreach (var theme in new[] { "hell", "dunkel" })
            {
                var file = temp.File($"{slug}-{theme}.png");
                Assert.True(File.Exists(file), $"{slug}-{theme}.png fehlt");
                // 1100 × 740 Punkte bei 144 dpi
                Assert.Equal((1650, 1110), PngSize(file));
            }
        // Spezifikation 0.3 §7 C15: die neuen Oberflächen (Neues Etikett, Medium im Designer, Drucker hinzufügen, Übersicht)
        foreach (var name in Plakette.UI.PrinterUx.PrinterUxScreenshots.Names)
            foreach (var theme in new[] { "hell", "dunkel" })
                Assert.True(File.Exists(temp.File($"{name}-{theme}.png")), $"{name}-{theme}.png fehlt");
        Assert.Equal((1650, 1110), PngSize(temp.File("designer-ptouch-hell.png")));
        Assert.Equal((1350, 1080), PngSize(temp.File("unterstuetzte-drucker-dunkel.png")));
        // Spezifikation 0.3 §7 C16b: Symbole im Designer und die Symbolbibliothek
        foreach (var name in Plakette.UI.Designer.SymbolScreenshots.Names)
            foreach (var theme in new[] { "hell", "dunkel" })
                Assert.True(File.Exists(temp.File($"{name}-{theme}.png")), $"{name}-{theme}.png fehlt");
        Assert.Equal((1350, 960), PngSize(temp.File("symbole-hell.png")));
        // Spezifikation §7 C19: Verknüpfung erstellen, Meldung von „Nur das Formular“
        foreach (var name in Plakette.UI.Forms.FormOnlyScreenshots.Names)
            foreach (var theme in new[] { "hell", "dunkel" })
                Assert.True(File.Exists(temp.File($"{name}-{theme}.png")), $"{name}-{theme}.png fehlt");
        // Einfache Ansicht: Abfrage beim Start, Designer und Drucken
        foreach (var name in Plakette.UI.Options.ViewModeScreenshots.Names)
            foreach (var theme in new[] { "hell", "dunkel" })
                Assert.True(File.Exists(temp.File($"{name}-{theme}.png")), $"{name}-{theme}.png fehlt");
        Assert.Equal((1650, 1110), PngSize(temp.File("einfach-designer-hell.png")));
        // PDF einpassen: der Dialog „Größe des Etiketts“
        foreach (var name in Plakette.UI.Import.PictureSizeScreenshots.Names)
            foreach (var theme in new[] { "hell", "dunkel" })
                Assert.Equal((1350, 960), PngSize(temp.File($"{name}-{theme}.png")));
        // Das Testetikett je Gestaltung, einmal ohne Farbschema
        foreach (var (name, _, _) in Plakette.UI.Printers.TestLabelScreenshots.Shots)
        {
            Assert.True(File.Exists(temp.File($"testetikett-{name}.png")), $"testetikett-{name}.png fehlt");
            // Je Format auch die Vorlage, die sich wieder öffnen lässt
            Assert.NotEmpty(Core.Format.LabelFile.Load(temp.File($"testetikett-{name}.plakette")).Labels);
        }
        Assert.True(File.Exists(temp.File("testetikett-100x50-neutral.png")));
        Assert.True(PngSize(temp.File("testetikett-50x25.png")).Width >= 700);
        Assert.Equal(2 * Count + Plakette.UI.Printers.TestLabelScreenshots.Shots.Count + 1, Directory.GetFiles(temp.Path, "*.png").Length);
    }

    [Fact]
    public void Nur_das_verlangte_Theme()
    {
        using var temp = new TempFolder();
        UiSession.Run(async () => await Screenshots.RunAsync(temp.Path, "dunkel"));

        Assert.Equal(Count, Directory.GetFiles(temp.Path, "*-dunkel.png").Length);
        Assert.Empty(Directory.GetFiles(temp.Path, "*-hell.png"));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)] // --screenshots
    [InlineData(0.8)] // live_screenshot eines großen Fensters
    public void Auswahl_und_Namen_im_Designer_stehen_in_jedem_Massstab_im_Bild(double scale) => UiSession.Run(() =>
    {
        using var state = AppState.OpenDemo(strict: false);
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        try
        {
            var page = (DesignerPage)window.PageFor("designer");
            // Mit Raster (Ausschnitt), breiter als der Kopf (Ausschnitt um den nicht druckbaren Rand) und mit allen Namen
            state.UpdateSettings(s => s with { ShowGrid = true });
            state.NewDocument(new LabelSetup { WidthMm = 140, HeightMm = 60 });
            state.View.ShowNames = true;
            page.Session.Insert(new TextItem { X = 10, Y = 10, Content = "Eins" });
            page.Session.Insert(new TextItem { X = 10, Y = 25, Content = "Zwei" });
            var barcode = (BarcodeItem)page.Session.Insert(new BarcodeItem { X = 50, Y = 25, Content = "4006381333931", Symbology = Symbology.Ean13 });
            page.Session.Select([barcode.Id]);
            page.SetZoom(1, null);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(Plakette.UI.PrinterUx.MediaView.For(state, page.Session.Setup).Printable);

            using var picture = SKBitmap.Decode(LiveServer.Render(window, new Rect(window.Bounds.Size), scale, out _));
            // Der Auswahlrahmen verläuft zwischen zwei Anfassern: an der linken Kante auf einem Viertel der Höhe
            var accent = Assert.IsAssignableFrom<ISolidColorBrush>(page.Canvas.SelectionBrush).Color;
            var frame = page.Canvas.ToScreen(page.Session.Analysis.For(barcode)!.BoundsMm).Inflate(1.5);
            var at = page.Canvas.TranslatePoint(new Point(frame.X, frame.Y + frame.Height / 4), window)!.Value;
            int near = Enumerable.Range(-2, 5).Min(d =>
            {
                var c = picture.GetPixel((int)Math.Round(at.X * scale) + d, (int)Math.Round(at.Y * scale));
                return Math.Abs(c.Red - accent.R) + Math.Abs(c.Green - accent.G) + Math.Abs(c.Blue - accent.B);
            });
            Assert.True(near < 150, $"Kein Auswahlrahmen bei {at} (Maßstab {scale}), Abstand zur Akzentfarbe {near}");
        }
        finally
        {
            window.CloseDiscarding();
        }
    });

    /// <summary>Zahl der Bilder je Theme: Seiten, Oberflächen von C15, C16b, C19, PDF einpassen, der einfachen Ansicht und der Einstellungen.</summary>
    private static int Count => MainWindow.PageSlugs.Length + Plakette.UI.PrinterUx.PrinterUxScreenshots.Names.Length
        + Plakette.UI.Designer.SymbolScreenshots.Names.Length + Plakette.UI.Forms.FormOnlyScreenshots.Names.Length
        + Plakette.UI.Import.PictureSizeScreenshots.Names.Length + Plakette.UI.Options.ViewModeScreenshots.Names.Length + Plakette.UI.Options.SettingsScreenshots.Names.Length;

    /// <summary>Breite und Höhe aus dem IHDR-Block einer PNG-Datei.</summary>
    private static (int Width, int Height) PngSize(string file)
    {
        var bytes = File.ReadAllBytes(file);
        Assert.True(bytes.Length > 24 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G', "keine PNG-Datei");
        return (BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)));
    }
}
