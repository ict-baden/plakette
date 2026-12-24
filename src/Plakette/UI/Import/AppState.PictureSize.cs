// SPDX-License-Identifier: MIT
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Raster;
using Plakette.UI.Import;

namespace Plakette;

/// <summary>PDF und Bilder, die nicht auf die Etiketten des Druckers passen: vor dem Öffnen nach Größe und Ausschnitt fragen.</summary>
internal sealed partial class AppState
{
    /// <summary>Fragt nach Größe und Ausschnitt (setzt das Hauptfenster); die Antwort null = abgebrochen. Ohne Rückfrage bleibt es bei der Größe der Seite.</summary>
    public Func<PictureSizeRequest, Task<PictureSizeChoice?>>? AskPictureSize { get; set; }

    /// <summary>
    /// Eine Datei vom Start (Doppelklick, „Öffnen mit“, Befehlszeile), die erst geöffnet wird, wenn das Fenster fragen kann;
    /// null = keine.
    /// </summary>
    internal string? PendingPicture { get; set; }

    /// <summary>
    /// Öffnet <see cref="PendingPicture"/>, sobald das Fenster fragen kann: im leeren Reiter vom Start, sonst in einem neuen. Vorher
    /// kann die Wiederherstellung nach einem Absturz den ersten Reiter belegt haben – ihre Etiketten bleiben offen.
    /// </summary>
    internal Task<bool> OpenPendingPictureAsync(string path) =>
        IsDirty || DocumentPath is not null || Document.Items.Count > 0 ? OpenInNewTabAskingAsync(path) : OpenPathAsync(path);

    /// <summary>
    /// Wie <see cref="OpenFile"/>; passt ein PDF oder Bild nicht auf die Etiketten des aktiven Druckers, kommt vorher die Frage
    /// nach der Größe. Abbrechen lässt das offene Etikett unberührt (false).
    /// </summary>
    internal async Task<bool> OpenFileAskingAsync(string path) => await AskSizeAsync(path) is { } open && open(path);

    /// <summary>Fragt, wenn nötig, und gibt zurück, wie die Datei zu öffnen ist; null = abgebrochen.</summary>
    private async Task<Func<string, bool>?> AskSizeAsync(string path)
    {
        if (AskPictureSize is null || PictureSizeRequest.For(this, path) is not { } request) return OpenFile;
        if (await AskPictureSize(request) is not { } choice) return null;
        return choice.Fit is null ? OpenFile : file => ImportPicture(file, choice);
    }

    /// <summary>Öffnet ein PDF oder Bild als neues Etikett in der gewählten Größe (ohne Rückfrage).</summary>
    private bool ImportPicture(string path, PictureSizeChoice choice)
    {
        var settings = choice.Fit!.ToSettings();
        settings[ImageFileImporter.DpiSetting] = choice.Dpi.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return OpenImported(Path.GetFullPath(path), new ImportOptions { Settings = settings, Secrets = ImportSecrets },
            adjust: choice.Format is { } format ? document => PictureSizeRequest.ApplyFormat(document, format) : null) ?? false;
    }
}
