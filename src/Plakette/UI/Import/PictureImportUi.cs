// SPDX-License-Identifier: MIT
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Raster;
using Plakette.Core.Resources;

namespace Plakette.UI.Import;

/// <summary>
/// „PDF oder Bild importieren“: ein PDF oder Bild (die Dateien von <see cref="ImageFileImporter"/>) wird ein neues Etikett
/// und öffnet im Designer – derselbe Weg wie „Öffnen“ (Rückfrage bei ungespeicherten Änderungen, „Jedes Etikett im eigenen
/// Fenster“, Import-Bericht), nur dass der Dateidialog PDF und Bilder anbietet. Bausteine für Startseite und Designer:
/// <see cref="Button"/>, <see cref="Card"/>, <see cref="ToolButton"/>; der Ablauf selbst ist <see cref="ImportAsync"/>.
/// </summary>
internal static class PictureImportUi
{
    /// <summary>Name des Knopfs (Tests, Screenshots).</summary>
    public const string ButtonName = "PictureImportButton";

    /// <summary>Name der Karte auf der Startseite.</summary>
    public const string CardName = "PictureImportCard";

    /// <summary>Symbol: Dokument mit Pfeil (Fluent „OpenFile“, in der Symbolschrift enthalten).</summary>
    public const string Glyph = "";

    /// <summary>
    /// Knopf „PDF oder Bild importieren …“ mit Symbol für Seiten und Karten; nach dem Import wechselt die App in den Designer.
    /// </summary>
    public static Button Button(Control owner, AppState state)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(state);
        var button = Options.OptionsBuilder.Button(Glyph, PrinterImportStrings.PrinterImport_Picture_Button, () => Start(owner, state));
        button.Name = ButtonName;
        AutomationProperties.SetName(button, PrinterImportStrings.PrinterImport_Picture_Title);
        ToolTip.SetTip(button, PrinterImportStrings.PrinterImport_Picture_Tip);
        return button;
    }

    /// <summary>Karte „PDF oder Bild als Etikett“ mit Beschreibung und <see cref="Button"/> (Startseite, beide Ansichten).</summary>
    public static SettingCard Card(Control owner, AppState state) => new()
    {
        Name = CardName,
        Glyph = Glyph,
        Header = PrinterImportStrings.PrinterImport_Picture_CardTitle,
        Description = PrinterImportStrings.PrinterImport_Picture_Text,
        Content = Button(owner, state),
    };

    /// <summary>
    /// Kurzer Knopf „PDF importieren“ für eine Befehlsleiste (Klasse <c>tool</c>, Symbol und Text; Tooltip und zugänglicher
    /// Name nennen PDF und Bild). Unter „Weitere Befehle“ erscheint er mit dem zugänglichen Namen.
    /// </summary>
    public static Button ToolButton(Control owner, AppState state)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(state);
        var icon = new TextBlock { Text = Glyph, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        icon.Classes.Add("icon");
        var text = new TextBlock { Text = PrinterImportStrings.PrinterImport_Picture_Short, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Name = ButtonName,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, text } },
        };
        button.Classes.Add("tool");
        ToolTip.SetTip(button, PrinterImportStrings.PrinterImport_Picture_Tip);
        AutomationProperties.SetName(button, PrinterImportStrings.PrinterImport_Picture_Title);
        button.Click += (_, _) => Start(owner, state);
        return button;
    }

    /// <summary>
    /// Startet <see cref="ImportAsync"/> mit Fehlermeldung statt Absturz; nach dem Import in den Designer (Knöpfe,
    /// Befehlspalette).
    /// </summary>
    public static void Start(Control owner, AppState state) => Ui.Run(state, async () =>
    {
        if (await ImportAsync(owner, state)) state.RequestPage("designer");
    }, PrinterImportStrings.PrinterImport_Picture_Title);

    /// <summary>
    /// PDF oder Bild wählen und als neues Etikett öffnen (Ablauf wie „Öffnen“); danach der Import-Bericht, wenn etwas
    /// angenähert oder nicht übernommen wurde. true, wenn ein Etikett geöffnet wurde (der Aufrufer wechselt in den Designer).
    /// </summary>
    public static async Task<bool> ImportAsync(Control owner, AppState state)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(state);
        // Das Fenster jetzt merken: nach dem Wechsel in den Designer hängt die Startseite nicht mehr im Baum
        Control reportOwner = TopLevel.GetTopLevel(owner) ?? owner;
        ImportResult? imported = null;
        void Capture(ImportResult result) => imported = result;
        state.Imported += Capture;
        bool opened;
        try
        {
            opened = await state.OpenPickedAsync(() => state.PickFileAsync(PrinterImportStrings.PrinterImport_Picture_Title, FileTypes()));
        }
        finally
        {
            state.Imported -= Capture;
        }
        // Die Startseite zeigt den Bericht schon selbst (ZplImportUi.AttachStart) – dann nicht ein zweites Mal
        if (opened && imported is not null) ZplImportUi.ShowReportOnce(reportOwner, imported);
        return opened;
    }

    /// <summary>
    /// Dateiarten des Dialogs: zuerst PDF und alle Bilder zusammen (vorgewählt, PDF vorn), dann nur PDF, nur Bilder und alle
    /// Dateien. Die Endungen kommen vom angemeldeten Bild-Importer (<see cref="ImageFileImporter.Extensions"/>).
    /// </summary>
    internal static IReadOnlyList<FilePickerFileType> FileTypes()
    {
        var extensions = (PlaketteModules.Current.Importers.FirstOrDefault(i => string.Equals(i.Id, ImageFileImporter.ImporterId, StringComparison.OrdinalIgnoreCase))
            ?? new ImageFileImporter()).Extensions;
        var pdf = extensions.Where(IsPdf).Select(e => "*" + e).ToList();
        var images = extensions.Where(e => !IsPdf(e)).Select(e => "*" + e).ToList();
        return
        [
            new FilePickerFileType(PrinterImportStrings.PrinterImport_Picture_FileAll) { Patterns = [.. pdf, .. images] },
            new FilePickerFileType(PrinterImportStrings.PrinterImport_Picture_FilePdf) { Patterns = pdf, MimeTypes = ["application/pdf"] },
            new FilePickerFileType(PrinterImportStrings.PrinterImport_Picture_FileImages) { Patterns = images },
            FilePickerFileTypes.All,
        ];
    }

    private static bool IsPdf(string extension) => string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
}
