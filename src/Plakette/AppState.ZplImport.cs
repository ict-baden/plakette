// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Zpl;
using Plakette.Core.Resources;

namespace Plakette;

/// <summary>B12 ZPL-Import: Datei mit Einstellungen übernehmen (Startseite, Mitschnitt) und den Bericht melden.</summary>
internal sealed partial class AppState
{
    /// <summary>Eine Datei wurde über ein Import-Modul geöffnet (Bericht für die Oberfläche).</summary>
    public event Action<ImportResult>? Imported;

    /// <summary>
    /// Übernimmt eine Datei eines anderen Formats (z. B. ZPL) mit Einstellungen des Importers (Auflösung, Etikett) als neues,
    /// unbenanntes Etikett – wie <see cref="OpenFile"/> für solche Dateien (ohne Rückfrage). false, wenn nichts geöffnet
    /// wurde (mit Meldung). Eine Datei, die danach gelöscht wird (<paramref name="temporary"/>, Mitschnitt), kommt mit ihrem Ordner
    /// nicht in die zuletzt benutzten Ordner.
    /// </summary>
    public bool ImportFile(string path, IReadOnlyDictionary<string, string> settings, bool temporary = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, Strings.Core_Format_LoadFailed, path, Strings.Core_File_InvalidPath));
            return false;
        }
        var options = new ImportOptions
        {
            Settings = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase),
            Secrets = ImportSecrets,
        };
        if (OpenImported(full, options, temporary) is { } opened) return opened;
        Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_NoImporter, Path.GetFileName(full)));
        return false;
    }

    /// <summary>Dateiarten der installierten Importer für den Öffnen-Dialog (je Importer eine, z. B. „ZPL-Datei“ mit *.zpl, *.prn, *.txt).</summary>
    internal static IEnumerable<Avalonia.Platform.Storage.FilePickerFileType> ImportFileTypes() =>
        PlaketteModules.Current.Importers.Select(i => new Avalonia.Platform.Storage.FilePickerFileType(i.DisplayName)
        {
            Patterns = [.. i.Extensions.Select(e => "*" + e)],
        });


    /// <summary>Die Übersetzung der Berichtscodes des Importers, der <paramref name="report"/> geschrieben hat; null = keine.</summary>
    public static IImportMessages? MessagesFor(ImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ImporterId == ZplImporter.ImporterId) return new ZplImporter();
        return PlaketteModules.Current.Importers.FirstOrDefault(i => string.Equals(i.Id, report.ImporterId, StringComparison.OrdinalIgnoreCase))?.Messages;
    }
}
