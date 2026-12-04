// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Tests.Import.NiceLabel;
using Plakette.Tests.Import.RasterImport;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Import;
using Plakette.UI.Pages;
using SkiaSharp;

namespace Plakette.Tests.Ui;

/// <summary>
/// „PDF oder Bild importieren“: Knopf auf der Startseite und im Designer in beiden Ansichten; ein gewähltes PDF bzw. Bild
/// wird ein neues, unbenanntes Etikett im Designer (Ablauf wie „Öffnen“, mit Import-Bericht und Rückfrage bei
/// ungespeicherten Änderungen).
/// </summary>
[Collection(GlobalModulesCollection.Name)]
public sealed class PictureImportUiTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Führt <paramref name="test"/> mit dem eingebauten Import aus (Katalog des Prozesses danach zurück).</summary>
    private static void WithModules(Action test)
    {
        var previous = PlaketteModules.Current;
        PlaketteModules.Use(NiceLabelTestFiles.Catalog());
        try { test(); }
        finally { PlaketteModules.Use(previous); }
    }

    /// <summary>Ein Dateidialog, der <paramref name="path"/> wählt (null = Abbruch) und seine Optionen an <paramref name="asked"/> meldet.</summary>
    private static IStorageProvider Picker(string? path, Action<FilePickerOpenOptions> asked)
    {
        var file = path is null ? null : ShortcutUiTests.CallProxy.Create<IStorageFile>((method, _) => method.Name switch
        {
            "get_Name" => Path.GetFileName(path),
            "get_Path" => new Uri(path),
            "get_CanBookmark" => false,
            nameof(IDisposable.Dispose) => null,
            _ => throw new NotSupportedException(method.Name),
        });
        return ShortcutUiTests.CallProxy.Create<IStorageProvider>((method, args) => method.Name switch
        {
            "get_CanOpen" or "get_CanSave" => true,
            "get_CanPickFolder" => false,
            nameof(IStorageProvider.OpenFilePickerAsync) => Picked(args),
            nameof(IStorageProvider.TryGetFolderFromPathAsync) => Task.FromResult<IStorageFolder?>(null),
            _ => throw new NotSupportedException(method.Name),
        });
        Task<IReadOnlyList<IStorageFile>> Picked(object?[]? args)
        {
            asked((FilePickerOpenOptions)args![0]!);
            return Task.FromResult<IReadOnlyList<IStorageFile>>(file is null ? [] : [file]);
        }
    }

    /// <summary>Ein einseitiges PDF mit 4 × 2 Zoll (101,6 × 50,8 mm).</summary>
    private static byte[] Pdf()
    {
        using var stream = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(stream))
        {
            var canvas = pdf.BeginPage(288, 144);
            using var paint = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(10, 10, 100, 40, paint);
            pdf.EndPage();
            pdf.Close();
        }
        return stream.ToArray();
    }

    private static void SetMode(AppState state, ViewMode mode)
    {
        state.UpdateSettings(s => s with { ViewMode = mode });
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Knopf_steht_auf_der_Startseite_und_im_Designer_in_beiden_Ansichten(bool simple)
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.NewDocument();
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                if (simple) SetMode(state, ViewMode.Simple);
                window.ShowPage("start");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var start = (StartPage)window.PageFor("start");
                var button = start.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == PictureImportUi.ButtonName);
                Assert.True(start.PictureImportCard.IsEffectivelyVisible, "Karte PDF/Bild fehlt");
                Assert.True(button.IsEffectivelyVisible, "Knopf PDF/Bild fehlt auf der Startseite");
                Assert.Equal(Core.Resources.PrinterImportStrings.PrinterImport_Picture_Title, Avalonia.Automation.AutomationProperties.GetName(button));

                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var page = (DesignerPage)window.PageFor("designer");
                var tool = page.PictureImportButton;
                Assert.Same(page.CommandPanel, tool.Parent);
                // Gleich hinter „Öffnen“, in der einfachen Ansicht nicht ausgelassen und bei breitem Fenster nicht unter „…“
                Assert.Equal(page.CommandPanel.Children.IndexOf(page.OpenButton) + 1, page.CommandPanel.Children.IndexOf(tool));
                Assert.True(page.CommandPanel.Include?.Invoke(tool) ?? true);
                Assert.Equal(simple, page.SimpleViewActive);
                Assert.True(tool.IsEffectivelyVisible);
                Assert.DoesNotContain(tool, page.CommandPanel.Hidden);
                Assert.True(tool.Bounds.Width > 0);
                // Auch in der Befehlspalette
                Assert.Contains(page.PaletteCommands(), c => c.Name == Core.Resources.PrinterImportStrings.PrinterImport_Picture_Title);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Png_von_der_Startseite_wird_neues_Etikett_im_Designer_mit_einem_Bericht()
    {
        var path = _temp.File("logo.png");
        File.WriteAllBytes(path, ImageFileImportTests.Png(406, 203, null));
        WithModules(() => UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            FilePickerOpenOptions? asked = null;
            var storage = Picker(path, o => asked = o);
            state.Storage = () => storage;
            window.Show();
            try
            {
                SetMode(state, ViewMode.Simple);
                window.ShowPage("start");
                Dispatcher.UIThread.RunJobs();
                var start = window.PageFor("start");
                Click(start.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == PictureImportUi.ButtonName));
                Dispatcher.UIThread.RunJobs();

                // Dialog: zuerst PDF und Bilder zusammen, PDF vorn; danach PDF, Bilder, alle Dateien
                Assert.NotNull(asked);
                var types = asked!.FileTypeFilter!;
                Assert.Equal("*.pdf", types[0].Patterns![0]);
                foreach (var pattern in new[] { "*.png", "*.jpg", "*.bmp", "*.gif", "*.tif", "*.webp" }) Assert.Contains(pattern, types[0].Patterns!);
                Assert.Equal(["*.pdf"], types[1].Patterns);
                Assert.DoesNotContain("*.pdf", types[2].Patterns!);
                Assert.Equal(4, types.Count);

                Assert.Equal("designer", window.CurrentSlug);
                Assert.Null(state.DocumentPath);
                Assert.True(state.IsDirty);
                var image = Assert.IsType<ImageItem>(Assert.Single(state.Document.Items));
                // Ohne Auflösung in der Datei: 203 dpi angenommen (2 × 1 Zoll) – angenähert, also mit Bericht, genau einmal
                Assert.Equal((50.8, 25.4), (Math.Round(state.Document.Setup.WidthMm, 1), Math.Round(state.Document.Setup.HeightMm, 1)));
                Assert.True(image.WidthMm > 0);
                Assert.Single(window.OwnedWindows.OfType<ImportReportWindow>());
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToList()) owned.Close();
                window.CloseDiscarding();
            }
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pdf_aus_dem_Designer_wird_neues_Etikett_in_Seitengroesse(bool simple)
    {
        var path = _temp.File(simple ? "blatt-einfach.pdf" : "blatt.pdf");
        File.WriteAllBytes(path, Pdf());
        WithModules(() => UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            var storage = Picker(path, _ => { });
            state.Storage = () => storage;
            window.Show();
            try
            {
                if (simple) SetMode(state, ViewMode.Simple);
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                var page = (DesignerPage)window.PageFor("designer");
                Click(page.PictureImportButton);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("designer", window.CurrentSlug);
                Assert.Null(state.DocumentPath);
                var label = Assert.Single(state.Document.Labels);
                Assert.Equal((101.6, 50.8), (label.Setup.WidthMm, label.Setup.HeightMm));
                Assert.Equal(1, Assert.IsType<ImageItem>(Assert.Single(label.MainPage.Items)).Page);
                // Ein PDF wird als Vektor ganz übernommen: kein Bericht nötig
                Assert.Empty(window.OwnedWindows.OfType<ImportReportWindow>());
                // Der Designer zeigt das neue Etikett
                Assert.Same(state.Document, page.Session.Document);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToList()) owned.Close();
                window.CloseDiscarding();
            }
        }));
    }

    [Fact]
    public void Ungespeicherte_Aenderungen_fragen_zuerst_und_Abbrechen_laesst_alles_wie_es_ist()
    {
        var path = _temp.File("blatt.pdf");
        File.WriteAllBytes(path, Pdf());
        WithModules(() => UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            bool picked = false;
            var storage = Picker(path, _ => picked = true);
            state.Storage = () => storage;
            window.Show();
            int asked = 0;
            state.AskUnsaved = () =>
            {
                asked++;
                return Task.FromResult(UnsavedChoice.Cancel);
            };
            try
            {
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                var before = state.Document;
                state.MarkEdited();
                var page = (DesignerPage)window.PageFor("designer");
                Click(page.PictureImportButton);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, asked);
                Assert.False(picked);
                Assert.Same(before, state.Document);
                Assert.True(state.IsDirty);

                // Verwerfen: dann wird gewählt und importiert
                state.AskUnsaved = () => Task.FromResult(UnsavedChoice.Discard);
                Click(page.PictureImportButton);
                Dispatcher.UIThread.RunJobs();
                Assert.True(picked);
                Assert.NotSame(before, state.Document);
                Assert.Equal((101.6, 50.8), (state.Document.Setup.WidthMm, state.Document.Setup.HeightMm));
            }
            finally
            {
                window.CloseDiscarding();
            }
        }));
    }

    [Fact]
    public void Abbrechen_im_Dateidialog_aendert_nichts()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            bool picked = false;
            var storage = Picker(null, _ => picked = true);
            state.Storage = () => storage;
            window.Show();
            try
            {
                window.ShowPage("start");
                Dispatcher.UIThread.RunJobs();
                var before = state.Document;
                Click(window.PageFor("start").GetLogicalDescendants().OfType<Button>().Single(b => b.Name == PictureImportUi.ButtonName));
                Dispatcher.UIThread.RunJobs();
                Assert.True(picked);
                Assert.Same(before, state.Document);
                Assert.Equal("start", window.CurrentSlug);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }
}
