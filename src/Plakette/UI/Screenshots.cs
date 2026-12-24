// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Plakette.Core.Resources;
using Plakette.UI.Theme;

namespace Plakette.UI;

/// <summary>
/// <c>Plakette.exe --screenshots &lt;ordner&gt;</c>: Demo laden, jede Seite in einen festen Zustand bringen und als PNG
/// speichern (144 dpi), hell und/oder dunkel. Läuft ohne Bildschirm (Avalonia.Headless mit Skia, siehe
/// <see cref="Program"/>) – auch in einer Dienst-Sitzung oder unter Linux ohne X-Server. Mica gibt es in Bildern nicht,
/// deshalb normaler Hintergrund aus dem Theme; Akzentfarbe fest (Windows-Standardblau).
/// </summary>
internal static class Screenshots
{
    private const double Scale = 1.5; // 144 dpi
    internal const double Width = 1100;
    internal const double Height = 740;

    /// <summary>Schreibt die Bilder; Rückgabe 0 (Fehler kommen als Ausnahme).</summary>
    public static async Task<int> RunAsync(string folder, string theme)
    {
        Directory.CreateDirectory(folder);
        bool[] variants = theme switch
        {
            "hell" => [false],
            "dunkel" => [true],
            _ => [false, true],
        };
        Console.WriteLine(string.Format(Strings.App_Screenshots_Start, AppInfo.Version, folder));

        using var state = AppState.OpenDemo(strict: true);
        int written = 0;
        foreach (var dark in variants)
        {
            string suffix = dark ? "dunkel" : "hell";
            ThemeManager.Force(dark);
            var window = Open(new MainWindow(state, screenshotMode: true), Width, Height);
            try
            {
                foreach (var slug in MainWindow.PageSlugs)
                {
                    await window.PrepareScreenshotAsync(slug);
                    // Fluent-Übergänge (Knöpfe, Listen) zu Ende laufen lassen
                    await Task.Delay(300);
                    await Ui.IdleAsync();
                    written += Save(window, Path.Combine(folder, $"{slug}-{suffix}.png"), Width, Height, Scale);
                }
                // Spezifikation 0.3 §7 C15: Neues Etikett für P-touch/Industrie, Medium im Designer, Drucker hinzufügen, Übersicht
                written += await PrinterUx.PrinterUxScreenshots.RunAsync(window, state,
                    (shot, name) => Save(shot, Path.Combine(folder, $"{name}-{suffix}.png"), shot is MainWindow ? Width : shot.Width,
                        shot is MainWindow ? Height : shot.Height, Scale),
                    (shot, width, height) => Open(shot, width, height));
                // Spezifikation 0.3 §7 C16b: Symbole im Designer und die Symbolbibliothek
                written += await Designer.SymbolScreenshots.RunAsync(window, state,
                    (shot, name) => Save(shot, Path.Combine(folder, $"{name}-{suffix}.png"), shot is MainWindow ? Width : shot.Width,
                        shot is MainWindow ? Height : shot.Height, Scale),
                    (shot, width, height) => Open(shot, width, height));
                // Einfache Ansicht: Abfrage beim Start, Designer und Drucken in der einfachen Ansicht
                written += await Options.ViewModeScreenshots.RunAsync(window, state,
                    (shot, name) => Save(shot, Path.Combine(folder, $"{name}-{suffix}.png"), shot is MainWindow ? Width : shot.Width,
                        shot is MainWindow ? Height : shot.Height, Scale),
                    (shot, width, height) => Open(shot, width, height));
                // PDF einpassen: der Dialog „Größe des Etiketts“
                written += await Import.PictureSizeScreenshots.RunAsync(state,
                    (shot, name) => Save(shot, Path.Combine(folder, $"{name}-{suffix}.png"), shot.Width, shot.Height, Scale),
                    (shot, width, height) => Open(shot, width, height));
                // Einstellungen: die Suche und der Auftrag „An Ihre KI auslagern“
                written += await Options.SettingsScreenshots.RunAsync(window,
                    (shot, name) => Save(shot, Path.Combine(folder, $"{name}-{suffix}.png"), Width, Height, Scale));
                // Spezifikation §7 C19: „Verknüpfung erstellen“ und die Meldung von „Nur das Formular“
                written += await Forms.FormOnlyScreenshots.RunAsync(state,
                    (shot, name) => Save(shot, Path.Combine(folder, $"{name}-{suffix}.png"), shot.Width, shot.Height, Scale),
                    (shot, width, height) => Open(shot, width, height));
            }
            finally
            {
                window.Close();
            }
        }
        // Das Testetikett je Gestaltung (ohne Farbschema: ein Etikett ist schwarz auf weiß)
        written += Printers.TestLabelScreenshots.Write(folder);
        Console.WriteLine(string.Format(Strings.App_Screenshots_Written, written));
        return 0;
    }

    /// <summary>Fenster in fester Größe (ohne Bildschirm).</summary>
    private static T Open<T>(T window, double width, double height) where T : Window
    {
        window.WindowDecorations = WindowDecorations.None;
        window.ShowActivated = false;
        window.Topmost = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.SizeToContent = SizeToContent.Manual;
        window.Width = width;
        window.Height = height;
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static int Save(Window window, string file, double width, double height, double scale)
    {
        window.UpdateLayout();
        if (Math.Abs(window.Bounds.Width - width) > 1 || Math.Abs(window.Bounds.Height - height) > 1)
            throw new InvalidOperationException(string.Format(Strings.App_Screenshots_WrongSize, window.Bounds.Width, window.Bounds.Height, width, height));
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Round(width * scale), (int)Math.Round(height * scale)), new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(file, PngBitmapEncoderOptions.Default);
        Console.WriteLine($"  {Path.GetFileName(file)}");
        return 1;
    }
}
