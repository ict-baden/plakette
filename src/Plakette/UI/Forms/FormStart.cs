// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Plakette.Core.Format;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Forms;

/// <summary>
/// Startangaben der Formulare: <c>--formular[=Kennung]</c> führt ein Formular (sonst das Startformular, FO-094) aus,
/// <c>--druckstation</c> startet die Druckstation mit den freigegebenen Vorlagen (IC-575 … IC-580), <c>--neue-solution</c>
/// beginnt mit einer neuen Solution (UI-1095); <c>--drucker</c> und <c>--wert Name=Wert</c> belegen vor (FO-321).
/// </summary>
internal static class FormStart
{
    /// <summary>Setzt die Startangaben um (nach dem Öffnen der Datei aus der Befehlszeile).</summary>
    public static void Apply(Window window, AppState state, StartOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.NewSolution)
        {
            state.NewDocument();
            SolutionOps.AddForm(state.Document);
            state.MarkEdited();
            state.RequestPage("formulare");
            return;
        }
        var presets = Presets(options);
        if (options.PrintStation) Ui.Run(state, async () => await OpenStationAsync(window, state, presets), FormStrings.Form_BuiltIn_StationName);
        else if (options.RunForm is { } id)
            Ui.Run(state, async () => await FormRunnerWindow.OpenAsync(window, state, state.Document, state.DocumentPath, id.Length == 0 ? null : id, presets, debug: false),
                FormStrings.Form_Ui_Run);
    }

    /// <summary>Die Vorbelegung: Drucker und Werte von außen.</summary>
    internal static Dictionary<string, string> Presets(StartOptions options)
    {
        var presets = new Dictionary<string, string>(options.Values, StringComparer.OrdinalIgnoreCase);
        if (options.Printer is { Length: > 0 } printer) presets[BuiltInForms.PrinterVariable] = printer;
        return presets;
    }

    /// <summary>
    /// Öffnet die Druckstation: eine Kopie der Datei mit der Maske (das offene Etikett bleibt unverändert). Mit Ordner der
    /// freigegebenen Vorlagen (Einstellung bzw. Richtlinie <see cref="Core.Settings.PlaketteSettings.PrintStationFolder"/>)
    /// bietet sie nur dessen Etiketten an.
    /// </summary>
    public static async Task<FormRunnerWindow?> OpenStationAsync(Window? owner, AppState state, IReadOnlyDictionary<string, string>? presets = null)
    {
        string folder = state.Settings.PrintStationFolder;
        if (folder.Length > 0 && (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*" + LabelFile.Extension).Any()))
        {
            state.Report(NoticeKind.Warning, FormStrings.Form_Ui_StationNoTemplates);
            return null;
        }
        var copy = LabelFile.Deserialize(LabelFile.Serialize(state.Document));
        Core.Rendering.Images.LabelImages.SetBaseDirectory(copy, Core.Rendering.Images.LabelImages.BaseDirectory(state.Document));
        var station = BuiltInForms.CreatePrintStation(copy, folder.Length > 0 ? folder : null);
        return await FormRunnerWindow.OpenAsync(owner, state, copy, state.DocumentPath, station.Id, presets, debug: false);
    }
}
