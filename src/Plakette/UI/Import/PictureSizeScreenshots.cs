// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Plakette.Core.Export;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.UI.Options;

namespace Plakette.UI.Import;

/// <summary>
/// Das Bild des Dialogs „Größe des Etiketts“ für <c>--screenshots</c>: das mitgelieferte Beispiel eines Versandetiketts auf
/// einer A4-Seite und ein Drucker, in dem Etiketten 100 × 150 mm liegen. Importiert, gedruckt und gespeichert wird nichts.
/// </summary>
internal static class PictureSizeScreenshots
{
    /// <summary>Die Namen der Bilder (ohne Theme und Endung).</summary>
    internal static readonly string[] Names = ["pdf-einpassen"];

    /// <summary>Nimmt das Bild auf; Rückgabe = Zahl der geschriebenen Dateien.</summary>
    /// <param name="state">Der Demo-Zustand.</param>
    /// <param name="save">Speichert ein Fenster unter einem Namen (ohne Theme und Endung) und gibt 1 zurück.</param>
    /// <param name="open">Öffnet ein Fenster in fester Größe (Breite, Höhe).</param>
    public static async Task<int> RunAsync(AppState state, Func<Window, string, int> save, Func<Window, double, double, Window> open)
    {
        var settings = state.Settings;
        try
        {
            state.UpdateSettings(s => Demo.DemoData.ScreenshotPrinters(s) is var demo ? demo with
            {
                Printers = [.. demo.Printers.Where(p => p.Kind == PrinterKind.System).Take(1)
                    .Select(p => p with { LoadedMedia = new LoadedMedia { WidthMm = 100, LengthMm = 150, Media = MediaType.Gap } })],
            } : s);
            var request = PictureSizeRequest.For(state, "parcel.pdf", Sheet()) ?? throw new InvalidOperationException("A4 passt auf die Etiketten des Demo-Druckers.");
            var dialog = new PictureSizeDialog(request).Window;
            open(dialog, dialog.Width, dialog.Height);
            try
            {
                await Ui.IdleAsync();
                await Task.Delay(300);
                await Ui.IdleAsync();
                return save(dialog, Names[0]);
            }
            finally
            {
                dialog.Close();
            }
        }
        finally
        {
            state.UpdateSettings(_ => settings);
        }
    }

    /// <summary>Das Beispiel-Versandetikett oben links auf einer A4-Seite, als PDF.</summary>
    private static byte[] Sheet()
    {
        var document = Samples.Load(Samples.All[0]);
        document.Setup.WidthMm = 210;
        document.Setup.HeightMm = 297;
        foreach (var item in document.Items)
        {
            item.X += 12;
            item.Y += 12;
        }
        using var output = new MemoryStream();
        new PdfExporter().Export(document, output, new ExportOptions(), CancellationToken.None);
        return output.ToArray();
    }
}
