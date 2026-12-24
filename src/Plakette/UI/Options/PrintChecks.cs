// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Policies;

namespace Plakette.UI.Options;

/// <summary>
/// Die Optionen beim Drucken (Kapitel 14 IC-379, SE-099): ein abgeschalteter Druckweg (Datei, Netzwerk) oder eigene
/// ZPL-Befehle, die eine Richtlinie verbietet, drucken nicht; ein Auftrag mit mehr Etiketten als eingestellt fragt vorher.
/// </summary>
internal static class PrintChecks
{
    /// <summary>Rückfrage vor großen Aufträgen (Tests: feste Antwort); Standard: Dialog über <paramref name="owner"/>.</summary>
    internal static Func<Visual, string, Task<bool>>? Confirm { get; set; }

    /// <summary>
    /// Dürfen <paramref name="jobs"/> (ein Auftrag bzw. einer je Etikett der Datei) an <paramref name="printer"/> gehen? false mit
    /// Meldung bzw. nach „Nein“. Für die Rückfrage zählen alle zusammen.
    /// </summary>
    public static async Task<bool> AllowAsync(Visual owner, AppState state, PrinterDefinition printer, IReadOnlyList<PrintJob> jobs)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(jobs);
        var settings = state.Settings;
        string? feature = printer.Kind switch
        {
            PrinterKind.File => FeatureSwitches.PrintToFile,
            PrinterKind.Network => FeatureSwitches.PrintNetwork,
            _ => null,
        };
        if (feature is not null && !FeatureSwitches.IsEnabled(settings, feature))
        {
            state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Feature_DisabledInsert, FeatureSwitches.DisplayName(feature)));
            return false;
        }
        if (jobs.SelectMany(j => FeatureSwitches.UsedDisabled(j.Document, settings)).Distinct().ToList() is { Count: > 0 } used)
        {
            state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Feature_DisabledInsert,
                string.Join(", ", used.Select(FeatureSwitches.DisplayName))));
            return false;
        }

        long total = jobs.Sum(j => (long)j.Quantity * j.Copies);
        if (settings.ConfirmPrintAbove <= 0 || total <= settings.ConfirmPrintAbove) return true;
        var question = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Print_ConfirmLarge, total, printer.Name);
        var confirm = Confirm ?? ((visual, text) => Dialogs.ConfirmAsync(visual, OptionsStrings.Options_Print_ConfirmLargeTitle, text));
        return await confirm(owner, question);
    }
}
