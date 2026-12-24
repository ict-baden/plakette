// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Export;
using Plakette.Core.Format;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;
using Plakette.UI.Export;

namespace Plakette.UI.Pages;

// 1.5: „Speichern unter“ mit mehreren Dateitypen – .plakette (offenes JSON-Format) speichert das Etikett, alle anderen Typen
// (ZPL-Vorlage mit Feldern, Druckdaten, PDF, SVG, PNG) sind ein Export: Pfad, Titel und „geändert“ des Dokuments bleiben,
// danach sagt ein Hinweis, was in der Datei fehlt
public partial class DesignerPage
{
    /// <summary>„Speichern unter …“: Dateidialog mit allen Dateitypen, dann speichern bzw. exportieren.</summary>
    internal async Task SaveAsAsync()
    {
        var types = SaveAsTypes.For(_state.Document, ExportFiles.Exporters);
        var picked = await _state.PickSaveTargetAsync(Strings.App_Command_SaveAs, [.. types.Select(t => t.PickerType)], LabelFile.Extension);
        if (picked is not { } target) return;
        var type = SaveAsTypes.Resolve(types, target.Path, target.SelectedType);
        await SaveAsToAsync(SaveAsTypes.WithExtension(target.Path, type), type);
    }

    /// <summary>
    /// Schreibt das Etikett des Designers im Typ <paramref name="type"/> nach <paramref name="path"/>: <c>.plakette</c> wie
    /// „Speichern“, sonst als Export mit den Werten der Vorschau. <paramref name="confirm"/> fragt bei der ZPL-Vorlage nach,
    /// wenn sich nicht alles als Feld abbilden lässt (null = Dialog). true, wenn geschrieben wurde.
    /// </summary>
    internal async Task<bool> SaveAsToAsync(string path, SaveAsType type, Func<string, Task<bool>>? confirm = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(type);
        if (type.Kind == SaveAsKind.Label) return _state.SaveTo(path);
        // Nie Exportdaten in eine Datei, die Plakette als Etikett öffnet (.plakette, Endungen der Importmodule); ein Bild ist
        // für den Export ein erlaubtes Ziel, obwohl Plakette Bilder importiert
        if (type.Kind == SaveAsKind.Export ? LabelExport.IsLabelTarget(path) : PrintToFile.IsLabelTarget(path))
        {
            _state.Report(NoticeKind.Error, Format(DeviceStrings.Device_File_TargetIsLabelFile, path));
            return false;
        }
        string keepWorking = ExportStrings.Export_SaveAs_KeepWorking;
        return type.Kind switch
        {
            SaveAsKind.ZplTemplate => await SaveTemplateAsync(path, confirm, keepWorking),
            SaveAsKind.PrintData => await SavePrintDataAsync(path, type.Language ?? Core.Model.PrinterLanguage.Zpl, keepWorking),
            _ => await ExportToAsync(path, new ExportRequest(type.Exporter!, null, new Dictionary<string, string>()),
                ExportStrings.Export_SaveAs_NotLabelImage + " " + keepWorking) is not null,
        };
    }

    /// <summary>Die ZPL-Vorlage mit Feldern; vorher die Hinweise, was sich nicht als Feld abbilden lässt.</summary>
    private async Task<bool> SaveTemplateAsync(string path, Func<string, Task<bool>>? confirm, string keepWorking)
    {
        var snapshot = ExportFiles.Snapshot(_state.Document);
        int index = CurrentLabelIndex;
        var clock = _session.Clock;
        ZplTemplateResult result;
        try
        {
            result = await Task.Run(() => ZplTemplate.WritePreview(snapshot, index, clock));
        }
        catch (ZplException ex)
        {
            _state.Report(NoticeKind.Error, Format(ExportStrings.Export_Ui_Failed, ex.Message));
            return false;
        }
        if (result.Notes.Count > 0)
        {
            string text = Format(ExportStrings.Export_Template_ConfirmText, string.Join(Environment.NewLine, result.Notes.Select(n => "• " + n)));
            bool go = confirm is not null ? await confirm(text) : await Dialogs.ConfirmAsync(this, ExportStrings.Export_Template_ConfirmTitle, text, warning: true);
            if (!go) return false;
        }
        if (!await WriteFileAsync(path, result.Bytes)) return false;
        _state.Report(NoticeKind.Info, Format(ExportStrings.Export_Template_Saved, result.Fields.Count, path) + " "
            + ExportStrings.Export_SaveAs_NotLabelTemplate + " " + keepWorking);
        return true;
    }

    /// <summary>Druckdaten in der Sprache des Etiketts mit den Werten der Vorschau – wie „Als ZPL speichern“ und <c>umwandeln</c>.</summary>
    private async Task<bool> SavePrintDataAsync(string path, Core.Model.PrinterLanguage language, string keepWorking)
    {
        var snapshot = ExportFiles.Snapshot(_state.Document);
        int index = CurrentLabelIndex;
        var clock = _session.Clock;
        byte[] bytes;
        try
        {
            bytes = await Task.Run(() =>
            {
                var (job, engine) = ZplTemplate.PreviewJob(snapshot, index, clock);
                return PrinterLanguages.ConvertJobBytes(job, engine, ZplWriter.MaxJobBytes, CancellationToken.None, language);
            });
        }
        catch (ZplException ex)
        {
            _state.Report(NoticeKind.Error, Format(ExportStrings.Export_Ui_Failed, ex.Message));
            return false;
        }
        catch (InsufficientMemoryException ex)
        {
            _state.Report(NoticeKind.Error, Format(ExportStrings.Export_Ui_Failed, ex.Message));
            return false;
        }
        catch (OutOfMemoryException ex)
        {
            Trace.TraceWarning($"Plakette: Druckdaten für „Speichern unter“ ohne Speicher: {ex.Message}");
            _state.Report(NoticeKind.Error, PrintStrings.Print_Service_OutOfMemory);
            return false;
        }
        if (!await WriteFileAsync(path, bytes)) return false;
        _state.Report(NoticeKind.Info, PrinterLanguages.SavedMessage(1, path, language) + " " + ExportStrings.Export_SaveAs_NotLabelPrintData + " " + keepWorking);
        return true;
    }

    /// <summary>Schreibt atomar (wie ein Datei-Drucker); ein Fehler kommt als Meldung.</summary>
    private async Task<bool> WriteFileAsync(string path, byte[] bytes)
    {
        try
        {
            await FileTransport.WriteAsync(path, bytes, CancellationToken.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _state.Report(NoticeKind.Error, Format(ExportStrings.Export_Ui_Failed, ex.Message));
            return false;
        }
    }

    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
