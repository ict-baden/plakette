// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Plakette.Core.Forms;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.UI.Options;

// B16: Abschnitt „Formulare“ der Optionen – Raster und Schrift des Formular-Designers, Richtlinie der Formularaktionen, Druckstation
internal sealed partial class OptionsSections
{
    private void BuildForms()
    {
        _b.Section("forms", FormStrings.Form_Options_Section, "designer");
        _b.Card("\ue8fd", FormStrings.Form_Options_GridX, FormStrings.Form_Options_GridDesc,
            _b.Number(nameof(PlaketteSettings.FormGridX), 1, 200, 1, "0", "px", s => s.FormGridX, (s, v) => s with { FormGridX = (int)Math.Round(v) }),
            nameof(PlaketteSettings.FormGridX));
        _b.Card("\ue8fd", FormStrings.Form_Options_GridY, null,
            _b.Number(nameof(PlaketteSettings.FormGridY), 1, 200, 1, "0", "px", s => s.FormGridY, (s, v) => s with { FormGridY = (int)Math.Round(v) }),
            nameof(PlaketteSettings.FormGridY));
        _b.Card("\ue8a5", FormStrings.Form_Options_Font, FormStrings.Form_Options_FontDesc,
            _b.Text(nameof(PlaketteSettings.FormFontName), s => s.FormFontName, (s, v) => s with { FormFontName = v }), nameof(PlaketteSettings.FormFontName));
        _b.Note(FormStrings.Form_Options_PolicyNote);
        Permission(nameof(PlaketteSettings.FormActionsStartPrograms), FormRisk.StartProgram, s => s.FormActionsStartPrograms, (s, v) => s with { FormActionsStartPrograms = v });
        Permission(nameof(PlaketteSettings.FormActionsWriteFiles), FormRisk.WriteFiles, s => s.FormActionsWriteFiles, (s, v) => s with { FormActionsWriteFiles = v });
        Permission(nameof(PlaketteSettings.FormActionsNetwork), FormRisk.Network, s => s.FormActionsNetwork, (s, v) => s with { FormActionsNetwork = v });
        Permission(nameof(PlaketteSettings.FormActionsPrinter), FormRisk.Printer, s => s.FormActionsPrinter, (s, v) => s with { FormActionsPrinter = v });
        Permission(nameof(PlaketteSettings.FormActionsDevices), FormRisk.Device, s => s.FormActionsDevices, (s, v) => s with { FormActionsDevices = v });
        Permission(nameof(PlaketteSettings.FormActionsDatabases), FormRisk.Database, s => s.FormActionsDatabases, (s, v) => s with { FormActionsDatabases = v });
        Folder(nameof(PlaketteSettings.PrintStationFolder), FormStrings.Form_Options_StationFolder, s => s.PrintStationFolder, (s, v) => s with { PrintStationFolder = v });
    }

    private void Permission(string property, FormRisk risk, Func<PlaketteSettings, FormActionPermission> get, Func<PlaketteSettings, FormActionPermission, PlaketteSettings> set)
    {
        _b.Card("\ue7ba", FormSession.RiskName(risk), null,
            _b.Choice(property, [(FormActionPermission.Confirm, FormStrings.Form_Options_Confirm), (FormActionPermission.Allow, FormStrings.Form_Options_Allow),
                (FormActionPermission.Deny, FormStrings.Form_Options_Deny)], get, set, 220), property);
    }
}
