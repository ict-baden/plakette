// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Plakette.Core.Data;
using Plakette.Core.Devices;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.UI.Pages;

namespace Plakette.UI.PrinterUx;

/// <summary>
/// Die Bilder der Oberflächen von C15 für <c>--screenshots</c> (Spezifikation 0.3 §7 C15 Abnahme 3): „Neues Etikett“ für
/// P-touch und Industriedrucker, der Designer mit P-touch-Band und Brother-QL-Rolle samt Klappfeld des Chips, die Seite
/// Drucker mit P-touch-Karte und „Drucker hinzufügen“ sowie die Übersicht „Unterstützte Drucker“. Gedruckt und gespeichert
/// wird nichts; Etikett und Drucker des Demo-Zustands kommen danach zurück.
/// </summary>
internal static class PrinterUxScreenshots
{
    /// <summary>Die Namen der Bilder (ohne Theme und Endung), in der Reihenfolge der Aufnahme.</summary>
    internal static readonly string[] Names =
    [
        "start-ptouch", "start-industrie", "start-eingelegt", "designer-ptouch", "designer-ptouch-band", "designer-ql",
        "drucker-ptouch", "drucker-hinzufuegen", "drucker-etikett-abfrage", "unterstuetzte-drucker",
    ];

    /// <summary>Kennung des P-touch-Druckers der Bilder.</summary>
    private const string PtouchId = "demo-ptouch";

    /// <summary>Nimmt die Bilder auf; Rückgabe = Zahl der geschriebenen Dateien.</summary>
    /// <param name="window">Das Hauptfenster im Screenshot-Modus.</param>
    /// <param name="state">Der Demo-Zustand.</param>
    /// <param name="save">Speichert ein Fenster unter einem Namen (ohne Theme und Endung) und gibt 1 zurück.</param>
    /// <param name="open">Öffnet ein weiteres Fenster in fester Größe (Breite, Höhe).</param>
    public static async Task<int> RunAsync(MainWindow window, AppState state, Func<Window, string, int> save, Func<Window, double, double, Window> open)
    {
        int written = 0;
        var settings = state.Settings;
        var document = state.Document;
        try
        {
            // Ein P-touch und ein Brother QL unter den Druckern (Symbole, „Meine Drucker“)
            state.UpdateSettings(s => Demo.DemoData.ScreenshotPrinters(s) is var demo
                ? demo with { Printers = [.. demo.Printers, Ptouch(), Ql()] }
                : s);

            // Neues Etikett: P-touch mit Bändern, Industrie mit Herstellern und Katalogformaten
            window.ShowPage("start");
            var start = (StartPage)window.PageFor("start");
            await start.PrepareScreenshotAsync();
            start.Chooser.ChooseType(DeviceType.TapeLabeler);
            written += await SaveAsync(window, "start-ptouch", save, () => start.Chooser.ScrollIntoView());
            start.Chooser.ChooseType(DeviceType.Industrial);
            written += await SaveAsync(window, "start-industrie", save, () => start.Chooser.ScrollIntoView());
            // Ein Drucker mit gemerkter eingelegter Rolle: sie steht oben als „Eingelegt“ und ist vorausgewählt
            if (state.Settings.Printers.FirstOrDefault(p => p.LoadedMedia is not null) is { } loaded)
            {
                start.Chooser.ChoosePrinter(loaded);
                written += await SaveAsync(window, "start-eingelegt", save, () => start.Chooser.ScrollIntoView());
            }
            start.Chooser.Show(ChooserStep.Printer);

            // Designer: P-touch-Band (gelb in der Ansicht) und Brother-QL-Endlosrolle
            state.SetTapeColor(TapeColor.Yellow);
            state.ReplaceDocumentForScreenshot(TapeDocument());
            window.ShowPage("designer");
            var designer = (DesignerPage)window.PageFor("designer");
            await designer.PrepareScreenshotAsync();
            written += await SaveAsync(window, "designer-ptouch", save, null);

            // Das Klappfeld des Chips in einem eigenen kleinen Fenster (Klappfelder erscheinen in Bildern des Hauptfensters nicht)
            designer.MediaChip.BuildPanel();
            var panelWindow = new Window { Content = designer.MediaChip.DetachPanelForScreenshot() };
            panelWindow.SetResource(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, "FlyoutBackground");
            open(panelWindow, 400, 520);
            try { written += await SaveAsync(panelWindow, "designer-ptouch-band", save, null); }
            finally
            {
                panelWindow.Content = null;
                panelWindow.Close();
            }

            state.SetTapeColor(TapeColor.White);
            state.ReplaceDocumentForScreenshot(RollDocument());
            await designer.PrepareScreenshotAsync();
            written += await SaveAsync(window, "designer-ql", save, null);

            // Seite Drucker: die P-touch-Karte oben und „Drucker hinzufügen“ mit gewählter Druckerart und Hinweis. Vorher
            // kommt das Demo-Etikett zurück, damit die Statuskarte nicht die Sprache des QL-Etiketts neben dem
            // P-touch-Hinweis zeigt
            state.ReplaceDocumentForScreenshot(document);
            window.ShowPage("drucker");
            var printers = (PrintersPage)window.PageFor("drucker");
            await printers.PrepareScreenshotAsync();
            state.UpdateSettings(s => s with { Printers = [Ptouch(), .. s.Printers] });
            await Ui.IdleAsync();
            written += await SaveAsync(window, "drucker-ptouch", save, null);
            printers.ChooseGuideType(DeviceType.TapeLabeler);
            printers.ShowAddedForScreenshot(PtouchId);
            written += await SaveAsync(window, "drucker-hinzufuegen", save, () => printers.ScrollToAdd());
            // Nach dem Anlegen: „Welche Etiketten sind eingelegt?“ mit der Meldung des Druckers (nichts wird gefragt oder gemerkt)
            printers.ShowMediaStepForScreenshot(PtouchId, new MediaReport(true,
                new LoadedMedia { WidthMm = 12, Media = MediaType.Continuous, Source = LoadedMediaSource.Printer },
                true, null, [], null));
            written += await SaveAsync(window, "drucker-etikett-abfrage", save, () => printers.ScrollToAdd());
            printers.MediaStep?.Close();

            // Übersicht „Unterstützte Drucker“
            var overview = new SupportedPrintersWindow(state).Window;
            open(overview, 900, 720);
            try { written += await SaveAsync(overview, "unterstuetzte-drucker", save, null); }
            finally { overview.Close(); }
        }
        finally
        {
            state.SetTapeColor(TapeColor.White);
            window.ShowPage("start");
            state.UpdateSettings(_ => settings);
            state.ReplaceDocumentForScreenshot(document);
        }
        return written;
    }

    private static async Task<int> SaveAsync(Window window, string name, Func<Window, string, int> save, Action? prepare)
    {
        window.UpdateLayout();
        await Ui.IdleAsync();
        prepare?.Invoke();
        // Fluent-Übergänge zu Ende laufen lassen
        await Task.Delay(300);
        await Ui.IdleAsync();
        return save(window, name);
    }

    /// <summary>Der P-touch-Drucker der Bilder (Systemwarteschlange, wie ihn die Erkennung anlegt).</summary>
    private static PrinterDefinition Ptouch() =>
        new(PtouchId, PrinterUxStrings.PrinterUx_Demo_PtouchName, PrinterKind.System, "Brother PT-P710BT")
        {
            Language = PrinterLanguage.BrotherPt,
            ProfileId = "brother-pt-p710bt",
        };

    /// <summary>Der Brother-QL-Drucker der Bilder.</summary>
    private static PrinterDefinition Ql() =>
        new("demo-ql", PrinterUxStrings.PrinterUx_Demo_QlName, PrinterKind.System, "Brother QL-820NWB", Dpi: 300)
        {
            Language = PrinterLanguage.BrotherQl,
            ProfileId = "brotherql-62mm",
        };

    /// <summary>Bindet das Etikett an einen Drucker der Bilder (wie „Meine Drucker“ auf der Startseite).</summary>
    private static void Bind(LabelDefinition label, PrinterDefinition printer)
    {
        var binding = label.Setup.Printer ??= new PrinterBinding();
        binding.PrinterId = printer.Id;
        binding.PrinterName = printer.Name;
    }

    /// <summary>Ein Kabeletikett auf 12-mm-Band, 60 mm lang, gebunden an Brother P-touch.</summary>
    internal static LabelDocument TapeDocument()
    {
        var label = new LabelDefinition { Setup = new LabelSetup() };
        var family = PrinterFamilies.Find("brother-pt")!;
        PrinterFamilies.Apply(label, family, PrinterFamilies.Formats(family, []).First(f => f.Key == "tape-12"), 75);
        Bind(label, Ptouch());
        var document = new LabelDocument { Labels = [label] };
        document.Items.Add(new TextItem { X = 4, Y = 3, Content = Template.Escape(PrinterUxStrings.PrinterUx_Demo_TapeText), Font = TextFont.Graphic, Bold = true, FontHeightMm = 5.5 });
        return LabelValidator.Normalize(document);
    }

    /// <summary>Ein Adressetikett auf 62-mm-Endlosrolle, 40 mm lang, gebunden an Brother QL.</summary>
    internal static LabelDocument RollDocument()
    {
        var label = new LabelDefinition { Setup = new LabelSetup() };
        var family = PrinterFamilies.Find("brother-ql")!;
        PrinterFamilies.Apply(label, family, PrinterFamilies.Formats(family, []).First(f => f.Key == "ql-62"), 40);
        Bind(label, Ql());
        var document = new LabelDocument { Labels = [label] };
        document.Items.Add(new TextItem { X = 5, Y = 7, Content = Template.Escape(PrinterUxStrings.PrinterUx_Demo_RollTitle), Font = TextFont.Graphic, Bold = true, FontHeightMm = 6 });
        document.Items.Add(new TextItem { X = 5, Y = 17, Content = Template.Escape(PrinterUxStrings.PrinterUx_Demo_RollText), Font = TextFont.Graphic, FontHeightMm = 4 });
        document.Items.Add(new BarcodeItem { X = 46, Y = 7, Symbology = Symbology.QrCode, Content = Template.Escape(AppInfo.RepositoryUrl), ModuleWidthDots = 3 });
        return LabelValidator.Normalize(document);
    }
}
