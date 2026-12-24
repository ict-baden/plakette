// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Core.Devices.Profiles;

/// <summary>
/// Hinweise und Einschränkungen eines Druckerprofils (Spezifikation 0.3 §4.4), z. B. einer ZPL-Emulation anderer Hersteller.
/// Ein Profil darf die Fähigkeiten seiner Sprache nur einschränken: die Wahrheitswerte gelten nur als <c>false</c>.
/// </summary>
/// <param name="Hint">Hinweis auf der Druckerkarte in der Sprache der Oberfläche; null = keiner.</param>
/// <param name="OmittedSettings">
/// Einstellungspfade relativ zum Etikett (z. B. <c>setup.speedIps</c>), die der Erzeuger für dieses Profil nicht sendet;
/// weicht ein solcher Wert vom Standard ab, meldet der Druck die Warnung <c>print.profileOmitted</c>.
/// </param>
/// <param name="CompressedGraphics">Nur <c>false</c> wirkt: keine komprimierte Grafik.</param>
/// <param name="Query">Nur <c>false</c> wirkt: keine Statusabfrage (auch nicht vor und nach dem Druck).</param>
/// <param name="Rfid">Nur <c>false</c> wirkt: kein RFID/NFC.</param>
/// <param name="PrinterCounters">Nur <c>false</c> wirkt: keine Druckerzähler und -uhr.</param>
/// <param name="NotCheckedOnHardware">Noch nicht an echten Druckern geprüft (Stand für Doku und Tests; die Oberfläche zeigt es seit Spezifikation 0.3 §7 C16c nicht mehr).</param>
/// <param name="Source">Öffentliche Quelle (Titel, Ausgabe) des Profils; nicht übersetzt.</param>
/// <param name="SupportedZplCommands">
/// Nur ZPL-Emulationen: die öffentliche Befehlsliste des Herstellers (z. B. „^XA“, „~HS“); null = keine vollständige
/// Liste (dann warnt jeder Auftrag mit <c>print.profileUnchecked</c>).
/// </param>
public sealed record ProfileNotes(
    Func<string>? Hint,
    IReadOnlyList<string> OmittedSettings,
    bool? CompressedGraphics = null,
    bool? Query = null,
    bool? Rfid = null,
    bool? PrinterCounters = null,
    bool NotCheckedOnHardware = false,
    string Source = "",
    IReadOnlyList<string>? SupportedZplCommands = null);

/// <summary>
/// Eine Warnung zum Druck (Spezifikation 0.3 §4.4): Sie blockiert den Druck nicht, wird aber auf der Seite Drucken, in der
/// Befehlszeile (stderr bzw. <c>warnings</c> bei <c>--json</c>) und im Druckprotokoll gemeldet – nie still weggelassen.
/// </summary>
/// <param name="Code">
/// Fester Code (<see cref="ProfileWarnings.OmittedCode"/>, <see cref="ProfileWarnings.UncheckedCode"/>,
/// <see cref="MediaFit.MediaCode"/>, <see cref="MediaFit.HeadCode"/>).
/// </param>
/// <param name="Message">Meldung in der Sprache der Oberfläche.</param>
/// <param name="Path">Betroffene Einstellung (Pfad relativ zum Etikett) bzw. Objekt; null = der ganze Auftrag.</param>
public sealed record PrintWarning(string Code, string Message, string? Path = null)
{
    /// <summary>Code und Meldung in einer Zeile (Druckprotokoll, Befehlszeile).</summary>
    public override string ToString() => Code + ": " + Message;
}

/// <summary>Die Profilwarnungen eines Auftrags (Spezifikation 0.3 §4.4).</summary>
public static class ProfileWarnings
{
    /// <summary>Code: eine Einstellung bzw. ein Befehl wird von diesem Drucker nicht ausgewertet.</summary>
    public const string OmittedCode = "print.profileOmitted";

    /// <summary>Code: Die Befehle sind für dieses Profil ungeprüft (keine vollständige Befehlsliste des Herstellers).</summary>
    public const string UncheckedCode = "print.profileUnchecked";

    /// <summary>
    /// Die Einstellungen aus <see cref="ProfileNotes.OmittedSettings"/>, die im ersten Etikett von
    /// <paramref name="document"/> vom Standard abweichen – je eine Warnung <see cref="OmittedCode"/>.
    /// </summary>
    public static IReadOnlyList<PrintWarning> Omitted(LabelDocument document, PrinterProfile profile)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Notes is not { OmittedSettings: { Count: > 0 } omitted }) return [];
        // Das Dateiformat lässt Standardwerte weg: Was im JSON des Etiketts steht, weicht vom Standard ab
        var node = JsonSerializer.SerializeToNode(document.PrimaryLabel, LabelFile.JsonOptions);
        var result = new List<PrintWarning>();
        foreach (var path in omitted)
        {
            if (string.IsNullOrWhiteSpace(path) || Find(node, path) is null) continue;
            result.Add(OmittedWarning(path, path));
        }
        return result;
    }

    /// <summary>Warnung <see cref="OmittedCode"/>: <paramref name="what"/> (Einstellung, Befehl, Objekt) wird nicht ausgewertet.</summary>
    public static PrintWarning OmittedWarning(string what, string? path) =>
        new(OmittedCode, string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Profile_Omitted, what), path);

    /// <summary>Warnung <see cref="UncheckedCode"/> für einen Auftrag an ein Profil ohne vollständige Befehlsliste.</summary>
    public static PrintWarning UncheckedWarning() => new(UncheckedCode, DeviceStrings.Device_Profile_Unchecked);

    /// <summary>Der Wert unter einem Pfad wie <c>setup.print.graphicCompression</c> (Namen ohne Groß-/Kleinschreibung); null = fehlt.</summary>
    private static JsonNode? Find(JsonNode? node, string path)
    {
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (node is not JsonObject obj) return null;
            node = obj.FirstOrDefault(p => p.Key.Equals(part, StringComparison.OrdinalIgnoreCase)).Value;
            if (node is null) return null;
        }
        return node;
    }
}
