// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Plakette.Core.Settings;

namespace Plakette.UI.Options;

/// <summary>
/// Die Bilder der einfachen Ansicht für <c>--screenshots</c>: die Abfrage beim Start (wie beim ersten Start) sowie Start,
/// Designer und Drucken in der einfachen Ansicht, dazu Start für einen Drucker mit gemerkter eingelegter Rolle (vorgewählt,
/// die anderen Formate daneben). Danach gelten wieder Ansicht und Drucker von vorher.
/// </summary>
internal static class ViewModeScreenshots
{
    /// <summary>Die Namen der Bilder (ohne Theme und Endung), in der Reihenfolge der Aufnahme.</summary>
    internal static readonly string[] Names = ["ansicht-abfrage", "einfach-start", "einfach-designer", "einfach-drucken", "einfach-start-rolle"];

    /// <summary>Nimmt die Bilder auf; Rückgabe = Zahl der geschriebenen Dateien.</summary>
    /// <param name="window">Das Hauptfenster der Aufnahme.</param>
    /// <param name="state">Der Demo-Zustand.</param>
    /// <param name="save">Speichert ein Fenster unter einem Namen (ohne Theme und Endung) und gibt 1 zurück.</param>
    /// <param name="open">Öffnet ein weiteres Fenster in fester Größe (Breite, Höhe).</param>
    public static async Task<int> RunAsync(MainWindow window, AppState state, Func<Window, string, int> save, Func<Window, double, double, Window> open)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(state);
        int written = await DialogAsync(new ViewModeDialog(ViewMode.Simple, firstRun: true), save, open);
        var before = state.Settings.ViewMode;
        state.UpdateSettings(s => s with { ViewMode = ViewMode.Simple });
        try
        {
            foreach (var (slug, name) in new[] { ("start", "einfach-start"), ("designer", "einfach-designer"), ("drucken", "einfach-drucken") })
            {
                await window.PrepareScreenshotAsync(slug);
                // Fluent-Übergänge zu Ende laufen lassen
                await Task.Delay(300);
                await Ui.IdleAsync();
                written += save(window, name);
            }
            // Netzwerkdrucker mit gemerkter Rolle 100 × 50 mm (nur ein Eintrag, es wird nichts gesendet)
            var printers = state.Settings;
            state.UpdateSettings(s => Plakette.Demo.DemoData.ScreenshotPrinters(s) with { NewLabelPrinterId = "demo-net" });
            try
            {
                await window.PrepareScreenshotAsync("start");
                await Task.Delay(300);
                await Ui.IdleAsync();
                written += save(window, "einfach-start-rolle");
            }
            finally
            {
                state.UpdateSettings(s => s with { Printers = printers.Printers, DefaultPrinterId = printers.DefaultPrinterId, NewLabelPrinterId = printers.NewLabelPrinterId });
            }
        }
        finally
        {
            state.UpdateSettings(s => s with { ViewMode = before });
        }
        return written;
    }

    private static async Task<int> DialogAsync(ViewModeDialog dialog, Func<Window, string, int> save, Func<Window, double, double, Window> open)
    {
        const double width = 600, height = 620;
        open(dialog, width, height);
        try
        {
            dialog.UpdateLayout();
            // Höhe nach dem Inhalt (der Dialog passt sich sonst selbst an); height ist die Obergrenze
            if (dialog.Content is Control content)
            {
                content.Measure(new Size(width, double.PositiveInfinity));
                if (content.DesiredSize.Height is > 0 and var fitted && fitted < height)
                {
                    dialog.Height = Math.Ceiling(fitted);
                    dialog.UpdateLayout();
                }
            }
            await Ui.IdleAsync();
            await Task.Delay(300);
            await Ui.IdleAsync();
            return save(dialog, "ansicht-abfrage");
        }
        finally
        {
            dialog.Close();
        }
    }
}
