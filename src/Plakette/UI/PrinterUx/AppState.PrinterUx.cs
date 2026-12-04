// SPDX-License-Identifier: MIT
namespace Plakette;

// Spezifikation 0.3 §7 C15: neues Etikett „Drucker zuerst“ und Ansichtsfarbe des P-touch-Bandes
internal sealed partial class AppState
{
    /// <summary>
    /// Neues Etikett aus der Auswahl „Für welchen Drucker?“ der Startseite: nach Rückfrage bei ungespeicherten Änderungen
    /// (wie der Assistent) mit Einrichtung und Bindung aus <paramref name="properties"/>; merkt Drucker und Maße. false, wenn
    /// nichts angelegt wurde.
    /// </summary>
    public async Task<bool> NewForPrinterAsync(UI.Catalog.LabelProperties properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        if (UI.Options.AppOptions.StartInNewWindow(this, null)) return false;
        if (!await ConfirmLeaveAsync()) return false;
        NewFromProperties(properties);
        return true;
    }

    /// <summary>
    /// Das vorausgewählte Format eines neuen Etiketts für <paramref name="printer"/>: das Format der eingelegten Rolle
    /// (<see cref="Core.Printing.PrinterDefinition.LoadedMedia"/>) aus den passenden Formaten seiner Familie und dem
    /// Etikettenkatalog (<see cref="Core.Devices.LoadedFormats.For"/>); null = keine Rolle gemerkt oder kein passendes Format.
    /// Für jede Oberfläche, die „Neues Etikett“ für einen Drucker anbietet (Startseite, einfache Ansicht).
    /// </summary>
    public Core.Devices.FamilyFormat? LoadedFormat(Core.Printing.PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return Core.Devices.LoadedFormats.For(printer, Stocks.Entries);
    }

    /// <summary>
    /// Neues Etikett für <paramref name="printer"/> ohne weitere Auswahl (z. B. aus der einfachen Ansicht): gebunden an den
    /// Drucker, mit seiner Auflösung und im Format <paramref name="format"/> (null = das der eingelegten Rolle,
    /// <see cref="LoadedFormat"/>; ohne Rolle die gemerkte Größe für neue Etiketten). Nach Rückfrage bei ungespeicherten
    /// Änderungen; false, wenn nichts angelegt wurde.
    /// </summary>
    public Task<bool> NewForPrinterAsync(Core.Printing.PrinterDefinition printer, Core.Devices.FamilyFormat? format = null)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return NewForPrinterAsync(UI.PrinterUx.NewLabelChooser.PropertiesFor(this, printer, format ?? LoadedFormat(printer)));
    }

    /// <summary>
    /// Gibt einem neuen Etikett ohne Vorgabe das Format der eingelegten Rolle seines Druckers (gebundener Drucker, sonst der
    /// aktive): Größe, Material und – bei einem Katalogformat – den Eintrag. Ohne gemerkte Rolle bleibt alles, wie es ist.
    /// </summary>
    private void ApplyLoadedFormat(Core.Model.LabelDefinition label)
    {
        var id = label.Setup.Printer?.PrinterId;
        var printer = (id is null ? null : Settings.Printers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))) ?? ActivePrinter;
        if (printer is null || LoadedFormat(printer) is not { } format) return;
        Core.Devices.PrinterFamilies.Apply(label, null, format);
    }

    /// <summary>
    /// Nur <c>--screenshots</c> (Spezifikation 0.3 §7 C15 Abnahme 3): zeigt <paramref name="document"/> als neues, unverändertes
    /// Etikett (wie der Assistent) und danach wieder das Demo-Etikett; es wird nichts gespeichert.
    /// </summary>
    internal void ReplaceDocumentForScreenshot(Core.Model.LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        DocumentPath = null;
        IsDirty = false;
        LabelGeneration++;
        DocumentChanged?.Invoke();
    }

    /// <summary>
    /// Die Farbe des P-touch-Bandes in der Ansicht des Designers (nur Darstellung, Spezifikation 0.3 §7 C15 Nr. 2); gilt für
    /// diese Sitzung und wird nicht gespeichert.
    /// </summary>
    internal UI.PrinterUx.TapeColor TapeColor { get; set; } = UI.PrinterUx.TapeColor.White;

    /// <summary>Die Ansichtsfarbe des Bandes hat sich geändert.</summary>
    internal event Action? TapeColorChanged;

    /// <summary>Setzt die Ansichtsfarbe des Bandes und meldet es.</summary>
    internal void SetTapeColor(UI.PrinterUx.TapeColor color)
    {
        if (TapeColor == color) return;
        TapeColor = color;
        TapeColorChanged?.Invoke();
    }
}
