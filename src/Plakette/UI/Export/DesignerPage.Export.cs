// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Plakette.Core.Data;
using Plakette.Core.Export;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Designer;
using Plakette.UI.Export;

namespace Plakette.UI.Pages;

// B13 Export und Austausch im Designer: Menü „Exportieren“ (PDF, PNG, SVG, Formate der Module, Dialog mit allen
// Optionen), Etikett als Bild in die Zwischenablage, Datenquellen mit Bericht exportieren und importieren, Variablen
// als CSV-Liste
public partial class DesignerPage
{
    private MenuFlyout ExportMenu => (MenuFlyout)ExportButton.Flyout!;

    /// <summary>Menü „Exportieren“ und die Einträge im Menü der Datenquellen (einmal beim Anlegen der Seite).</summary>
    private void SetUpExport()
    {
        ExportMenu.Opening += (_, _) => FillExportMenu();
        FillExportMenu();
        if (AddVariableButton.Flyout is not MenuFlyout data) return;
        data.Items.Add(new Separator());
        data.Items.Add(ExportEntry(ExportStrings.Export_Ui_DataImportReplace + " …", () => Ui.Run(_state, ImportDataModelAsync, ExportStrings.Export_Ui_DataImportReplace)));
        data.Items.Add(ExportEntry(ExportStrings.Export_Ui_DataExportIndependent + " …", () => Ui.Run(_state, () => ExportDataModelAsync(independentOnly: true), ExportStrings.Export_Ui_DataExportIndependent)));
        data.Items.Add(ExportEntry(ExportStrings.Export_Ui_DataExportCsv + " …", () => Ui.Run(_state, ExportVariablesCsvAsync, ExportStrings.Export_Ui_DataExportCsv)));
    }

    private static MenuItem ExportEntry(string header, Action action, string? gesture = null)
    {
        var item = new MenuItem { Header = header };
        if (gesture is not null) item.InputGesture = Avalonia.Input.KeyGesture.Parse(gesture);
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Formate (eingebaute und die der Module), der Dialog und das Kopieren als Bild.</summary>
    private void FillExportMenu()
    {
        ExportMenu.Items.Clear();
        // 1.5: Speichern unter mit allen Dateitypen (auch Strg+Umschalt+S)
        ExportMenu.Items.Add(ExportEntry(Strings.App_Command_SaveAs + " …", () => Ui.Run(_state, SaveAsAsync, Strings.App_Command_SaveAs), Shortcuts.Gesture("Shift+S")));
        if (SavesToServer) ExportMenu.Items.Add(ExportEntry(ServerStrings.Server_Upload_Menu, () => Ui.Run(_state, SaveToServerAsync, ServerStrings.Server_Upload_Title)));
        ExportMenu.Items.Add(new Separator());
        foreach (var exporter in ExportFiles.Exporters)
        {
            string header = string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_AsFormat, exporter.DisplayName);
            ExportMenu.Items.Add(ExportEntry(header, () => Ui.Run(_state, () => QuickExportAsync(exporter), header)));
        }
        ExportMenu.Items.Add(new Separator());
        ExportMenu.Items.Add(ExportEntry(ExportStrings.Export_Ui_Dialog + " …", () => Ui.Run(_state, () => ExportWithDialogAsync(null), ExportStrings.Export_Ui_Title), Shortcuts.Gesture("E")));
        ExportMenu.Items.Add(ExportEntry(ExportStrings.Export_Ui_CopyImage, () => Ui.Run(_state, CopyLabelImageAsync, ExportStrings.Export_Ui_CopyImage)));
    }

    /// <summary>Gibt es „Auf dem Server speichern“? Nur mit eingerichteter Setzerei und wenn gespeichert werden darf.</summary>
    private bool SavesToServer => _state.Server.IsConfigured && Core.Library.OperatorRules.CanSave(_state.OperatorMode);

    /// <summary>„Auf dem Server speichern …“: das Etikett als neue Datei in einen Ordner der Setzerei.</summary>
    internal async Task SaveToServerAsync() => await Server.ServerLibraryDialogs.SaveAsync(this, _state);

    /// <summary>Befehle der Befehlspalette (B3) für den Export.</summary>
    internal IEnumerable<PaletteCommand> ExportPaletteCommands()
    {
        yield return new PaletteCommand(Strings.App_Command_SaveAs + " …", (OperatingSystem.IsMacOS() ? "⌘" : CanvasStrings.Canvas_Key_Ctrl + "+") + "Shift+S",
            () => Ui.Run(_state, SaveAsAsync, Strings.App_Command_SaveAs));
        if (SavesToServer) yield return new PaletteCommand(ServerStrings.Server_Upload_Menu, "", () => Ui.Run(_state, SaveToServerAsync, ServerStrings.Server_Upload_Title));
        yield return new PaletteCommand(ExportStrings.Export_Ui_Dialog, (OperatingSystem.IsMacOS() ? "⌘" : CanvasStrings.Canvas_Key_Ctrl + "+") + "E",
            () => Ui.Run(_state, () => ExportWithDialogAsync(null), ExportStrings.Export_Ui_Title));
        foreach (var exporter in ExportFiles.Exporters)
        {
            string header = string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_AsFormat, exporter.DisplayName);
            yield return new PaletteCommand(header, "", () => Ui.Run(_state, () => QuickExportAsync(exporter), header));
        }
        yield return new PaletteCommand(ExportStrings.Export_Ui_CopyImage, "", () => Ui.Run(_state, CopyLabelImageAsync, ExportStrings.Export_Ui_CopyImage));
    }

    /// <summary>Index des Etiketts, das der Designer zeigt.</summary>
    private int CurrentLabelIndex => Math.Max(0, _state.Document.Labels.IndexOf(_session.CurrentLabel));

    /// <summary>Exportieren mit den Standardwerten des Formats: nur der Dateidialog.</summary>
    internal async Task QuickExportAsync(ILabelExporter exporter)
    {
        string title = string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_AsFormat, exporter.DisplayName);
        if (await ExportFiles.PickTargetAsync(_state, exporter, title) is not { } path) return;
        await ExportToAsync(path, new ExportRequest(exporter, null, new Dictionary<string, string>()));
    }

    /// <summary>„Exportieren …“: Dialog mit allen Optionen, dann der Dateidialog.</summary>
    internal async Task ExportWithDialogAsync(string? preferred)
    {
        var request = await ExportDialog.ShowAsync(this, ExportFiles.Exporters, preferred, _state.Document.Labels.Count > 1);
        if (request is null) return;
        if (await ExportFiles.PickTargetAsync(_state, request.Exporter, ExportStrings.Export_Ui_Title) is not { } path) return;
        await ExportToAsync(path, request);
    }

    /// <summary>
    /// Schreibt das Etikett des Designers (bzw. alle Etiketten der Datei) mit den Werten der Vorschau nach
    /// <paramref name="path"/>. Exportiert wird eine Kopie; der Designer darf weiterarbeiten.
    /// </summary>
    internal Task<ExportFilesResult?> ExportToAsync(string path, ExportRequest request, string? note = null)
    {
        var snapshot = ExportFiles.Snapshot(_state.Document);
        IReadOnlyList<int> indices = request.AllLabels ? [.. Enumerable.Range(0, snapshot.Labels.Count)] : [CurrentLabelIndex];
        var labels = indices.Select(i => new ExportLabel(i, LabelExport.PreviewData(snapshot, i, _session.Clock))).ToList();
        return ExportFiles.WriteAsync(_state, request.Exporter, snapshot, path, ExportFiles.Options(request, labels), note: note);
    }

    /// <summary>Das Etikett als Bild in die Zwischenablage: das 1-Bit-Druckraster als PNG mit seiner Auflösung.</summary>
    internal async Task CopyLabelImageAsync()
    {
        var snapshot = ExportFiles.Snapshot(_state.Document);
        int index = CurrentLabelIndex;
        byte[] png;
        try
        {
            png = await Task.Run(() =>
            {
                using var stream = new MemoryStream();
                new PngExporter().Export(snapshot, stream, new ExportOptions { LabelIndex = index, Data = LabelExport.PreviewData(snapshot, index, _session.Clock) }, CancellationToken.None);
                return stream.ToArray();
            });
        }
        catch (LabelExportException ex)
        {
            _state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_Failed, ex.Message));
            return;
        }
        await Clipboard.SetAsync(new ClipboardContent(Image: png));
        _state.Report(NoticeKind.Success, ExportStrings.Export_Ui_Copied);
    }

    // ================= Datenmodell =================

    private static readonly FilePickerFileType s_dataModelType = new(ExportStrings.Export_Ui_DataFileType)
    {
        Patterns = ["*" + DataSourceTransfer.Extension, "*.plakette", "*.json"],
    };

    /// <summary>Datenquellen ohne Verweise auf andere exportieren, mit Bericht über die übergangenen.</summary>
    internal async Task ExportDataModelAsync(bool independentOnly)
    {
        if (_state.Storage?.Invoke() is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ExportStrings.Export_Ui_DataExportIndependent,
            SuggestedFileName = Path.GetFileNameWithoutExtension(_state.DocumentPath ?? ExportStrings.Export_Ui_DataDefaultName),
            DefaultExtension = DataSourceTransfer.Extension.TrimStart('.'),
            FileTypeChoices = [s_dataModelType],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        await ExportDataModelToAsync(path, independentOnly);
    }

    /// <summary>Schreibt die Datenquellen nach <paramref name="path"/> und meldet den Bericht.</summary>
    internal async Task<DataModelExport> ExportDataModelToAsync(string path, bool independentOnly)
    {
        var export = DataModelExchange.Export(_session.CurrentLabel, independentOnly);
        Core.Library.ServerFiles.RefuseWrite(path);
        await File.WriteAllTextAsync(path, export.Json, new UTF8Encoding(false));
        var skipped = export.Report.Where(r => !r.Exported).ToList();
        string text = string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_DataExported, export.ExportedCount, path);
        if (skipped.Count > 0)
            text += " " + string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_DataSkipped,
                string.Join(", ", skipped.Select(s => string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_DataSkippedEntry, s.Name, string.Join(", ", s.References)))));
        _state.Report(skipped.Count > 0 ? NoticeKind.Warning : NoticeKind.Success, text);
        return export;
    }

    /// <summary>Variablen als CSV-Liste.</summary>
    internal async Task ExportVariablesCsvAsync()
    {
        if (_state.Storage?.Invoke() is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ExportStrings.Export_Ui_DataExportCsv,
            SuggestedFileName = Path.GetFileNameWithoutExtension(_state.DocumentPath ?? ExportStrings.Export_Ui_DataDefaultName),
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType(ExportStrings.Export_Ui_CsvFileType) { Patterns = ["*.csv"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        await ExportVariablesCsvToAsync(path);
    }

    /// <summary>Schreibt die CSV-Liste nach <paramref name="path"/>.</summary>
    internal async Task ExportVariablesCsvToAsync(string path)
    {
        Core.Library.ServerFiles.RefuseWrite(path);
        await File.WriteAllBytesAsync(path, DataModelExchange.ExportCsv(_session.CurrentLabel));
        _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_CsvExported, _session.CurrentLabel.Variables.Count, path));
    }

    /// <summary>
    /// Datenquellen importieren und gleichnamige derselben Art ersetzen: aus <c>.plakette-data</c>, <c>.plakette</c> oder
    /// einer Datei, die ein Importmodul liest; die Struktur wird vorher geprüft.
    /// </summary>
    internal async Task ImportDataModelAsync()
    {
        if (_state.Storage?.Invoke() is not { CanOpen: true } storage) return;
        var patterns = new List<string>(s_dataModelType.Patterns!);
        // Bilder und Rasterdaten (C18c) haben keine Datenquellen: nicht anbieten
        foreach (var importer in PlaketteModules.Current.Importers.Where(i => !Core.Import.Raster.PictureImports.IsPictureImporter(i.Id)))
            patterns.AddRange(importer.Extensions.Select(e => "*" + e));
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = ExportStrings.Export_Ui_DataImportReplace,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(ExportStrings.Export_Ui_DataFileType) { Patterns = patterns.Distinct(StringComparer.OrdinalIgnoreCase).ToList() }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        await ImportDataModelFromAsync(path, DataMergeMode.Replace);
    }

    /// <summary>Importiert die Datenquellen aus <paramref name="path"/> (rückgängig machbar) und meldet, was geschah.</summary>
    internal async Task<DataMergeResult?> ImportDataModelFromAsync(string path, DataMergeMode mode)
    {
        DataSourceSet set;
        try
        {
            // Geheime Werte eines Moduls wie beim Öffnen: die gemerkten
            set = await Task.Run(() => DataModelExchange.Load(path, PlaketteModules.Current, _state.ImportSecrets));
        }
        catch (DataModelException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
            return null;
        }
        DataMergeResult? result = null;
        _session.Edit(_ => result = DataModelExchange.Merge(_session.CurrentLabel, set, mode));
        var merged = result!;
        string text = string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_DataImported, merged.Added.Count, merged.Replaced.Count, path);
        if (merged.Renamed.Count > 0)
            text += " " + string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Ui_DataRenamed, string.Join(", ", merged.Renamed.Select(r => r.Key + " → " + r.Value)));
        _state.Report(NoticeKind.Success, text);
        return merged;
    }
}
