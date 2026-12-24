// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Policies;

namespace Plakette;

// Spezifikation §7 C19: nur das Formular – die Datei öffnen, ohne Hauptfenster und ohne Fußleiste
internal sealed partial class AppState
{
    /// <summary>
    /// Öffnet die Etikettendatei für <c>--nur-formular</c>: nur <c>.plakette</c>-Dateien, ohne Import, ohne Eintrag in den
    /// zuletzt verwendeten Dateien. Liefert null, wenn das Etikett offen ist, sonst die Meldung für den Benutzer (Datei fehlt,
    /// unlesbar, abgeschaltete Funktion).
    /// </summary>
    internal string? OpenForFormOnly(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_LoadFailed, path, Strings.Core_File_InvalidPath);
        }
        if (!File.Exists(full)) return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_FormOnly_FileMissing, full);
        LabelDocument document;
        try
        {
            document = LabelFile.Load(full);
        }
        catch (LabelFileException ex)
        {
            return ex.Message;
        }
        // Richtlinien gelten wie beim Öffnen im Hauptfenster (SEC-006)
        var used = FeatureSwitches.UsedDisabled(document, Settings);
        if (used.Count > 0)
            return string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Feature_Disabled, Path.GetFileName(full),
                string.Join(", ", used.Select(FeatureSwitches.DisplayName)));
        Document = document;
        DocumentPath = full;
        IsDirty = false;
        CountNewLabel();
        DocumentChanged?.Invoke();
        return null;
    }
}
