// SPDX-License-Identifier: MIT
using Plakette.Core.Model;

namespace Plakette.Core.Devices.Profiles;

/// <summary>
/// Ein Eintrag der Herstellertabelle (Spezifikation 0.3 §7 C6 Nr. 2): woran ein Hersteller erkannt wird und welche Sprache
/// bzw. welches Profil er bekommt.
/// </summary>
/// <param name="Name">Herstellername, wie er in Begründungen erscheint (z. B. „cab“); nicht übersetzt.</param>
/// <param name="Prefixes">
/// Wörter am Anfang eines Textes (Hersteller laut Gerät, Beschreibung, Treibername), ohne Groß-/Kleinschreibung; direkt
/// danach folgt kein Buchstabe und keine Ziffer (z. B. „cab“ erkennt „cab SQUIX“, aber weder „Scab“ noch „cabinet“).
/// </param>
/// <param name="EnterpriseNumbers">IANA Private Enterprise Numbers des Herstellers (aus <c>sysObjectID</c> über SNMP).</param>
/// <param name="MainLanguage">Hauptsprache des Herstellers; null = keine Sprache, die Plakette baut.</param>
/// <param name="MainProfileId">Profil zur Hauptsprache; null = Standardprofil der Sprache.</param>
/// <param name="Emulations">Profil je weiterer Sprache, die der Hersteller nachbildet (z. B. ZPL → „cab-zpl“).</param>
public sealed record ManufacturerEntry(
    string Name,
    IReadOnlyList<string> Prefixes,
    IReadOnlyList<long> EnterpriseNumbers,
    PrinterLanguage? MainLanguage,
    string? MainProfileId,
    IReadOnlyDictionary<PrinterLanguage, string> Emulations)
{
    /// <summary>Das Profil des Herstellers für <paramref name="language"/>; null = keins (Standardprofil der Sprache).</summary>
    public string? ProfileFor(PrinterLanguage language) =>
        language == MainLanguage ? MainProfileId : Emulations.TryGetValue(language, out var id) ? id : null;

    /// <summary>Steht ein Präfix dieses Eintrags am Anfang von <paramref name="text"/>?</summary>
    public bool Matches(string? text) => text is not null && Prefixes.Any(prefix => StartsWithWord(text.Trim(), prefix));

    /// <summary>Beginnt <paramref name="text"/> mit <paramref name="word"/> als ganzem Wort (ohne Groß-/Kleinschreibung)?</summary>
    internal static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase)
        && (text.Length == word.Length || !char.IsLetterOrDigit(text[word.Length]));
}

/// <summary>
/// Die Herstellertabelle (Spezifikation 0.3 §7 C6 Nr. 2): Hersteller → Hauptsprache und Profil-Kennung aus §7 C2/C4/C5, nur
/// aus öffentlichen Angaben – dem Herstellernamen als Wort am Anfang und den IANA Private Enterprise Numbers. Es gibt keine
/// Modelllisten fremder Programme. Die Profil-Kennungen sind fest (§4.4) und dürfen hier stehen, bevor ihre Profile im
/// Katalog sind; ein Test prüft nach dem Zusammenführen, dass jede im Katalog existiert.
/// </summary>
/// <remarks>
/// Quellen: IANA „Private Enterprise Numbers“ (<c>https://www.iana.org/assignments/enterprise-numbers.txt</c>, Stand
/// 30.11.2026), Nummer und eingetragener Name je Eintrag im Kommentar. Die Hauptsprachen folgen den öffentlichen
/// Programmieranleitungen der Hersteller: ZPL (Zebra), JScript (cab, „JScript Programming Manual“ 07/2026), Brother
/// QL-Raster („Raster Command Reference QL-800/810W/820NWB“ 1.01), DPL (Datamax), TSPL (TSC, Xprinter), SBPL (SATO); die
/// Emulationsprofile sind die aus §7 C5 (Datenblätter der Hersteller, Quelle im Profil).
/// </remarks>
public static class ManufacturerTable
{
    private static IReadOnlyDictionary<PrinterLanguage, string> Zpl(string profileId) =>
        new Dictionary<PrinterLanguage, string> { [PrinterLanguage.Zpl] = profileId };

    private static readonly IReadOnlyDictionary<PrinterLanguage, string> s_none = new Dictionary<PrinterLanguage, string>();

    /// <summary>
    /// Alle Einträge. Engere Einträge stehen vor dem allgemeinen desselben Herstellers (z. B. „Brother QL“ vor „Brother“);
    /// gesucht wird in dieser Reihenfolge.
    /// </summary>
    public static IReadOnlyList<ManufacturerEntry> All { get; } =
    [
        // IANA 10642 „Zebra Technologies Corporation“; „ZDesigner“ ist der Name der Windows-Treiber des Herstellers
        new("Zebra", ["Zebra", "ZDesigner"], [10642], PrinterLanguage.Zpl, null, s_none),
        // IANA 15865 „cab Produkttechnik GmbH & Co KG“. Spezifikation 0.3 §7 C6 Nr. 2: cab immer JScript; „cab-zpl“ nur mit
        // ausdrücklichem ZPL-Beleg (Befehlssatz bzw. Antwort auf ~HI)
        new("cab", ["cab"], [15865], PrinterLanguage.Jscript, "jscript-4in", Zpl("cab-zpl")),
        // Brother QL-800/810W/820NWB: Raster Command Reference 1.01 (Baureihe, keine Modellliste)
        new("Brother", ["Brother QL"], [], PrinterLanguage.BrotherQl, "brotherql-62mm", s_none),
        // Brother P-touch PT-P710BT: Raster Command Reference PT-E550W/P750W/P710BT 1.02 (Spezifikation 0.3 §7 C14). Nur das
        // Modell, das Plakette druckt: andere P-touch-Geräte (andere Köpfe, andere Befehle) bleiben beim Eintrag „Brother“
        new("Brother", ["Brother PT-P710BT"], [], PrinterLanguage.BrotherPt, "brother-pt-p710bt", s_none),
        // IANA 2435 „Brother Industries, Ltd.“; TD-2/TD-4/RJ: ZPL nur im Template-Modus (P-touch Template 2.0, Kap. 11)
        new("Brother", ["Brother"], [2435], null, null, Zpl("brother-td-zpl")),
        // IANA 20998 „Honeywell International Inc“; ZSim (ZPL) und DSim (DPL) laut Datenblatt PM43
        new("Honeywell", ["Honeywell"], [20998], null, null,
            new Dictionary<PrinterLanguage, string> { [PrinterLanguage.Zpl] = "honeywell-zsim", [PrinterLanguage.Dpl] = "honeywell-dsim" }),
        // IANA 10917 „Datamax Coporation“ (Schreibweise der IANA-Liste); DPL laut Programmieranleitung der Sprache
        new("Datamax", ["Datamax"], [10917], PrinterLanguage.Dpl, "dpl", s_none),
        // IANA 43564 „TSC AUTO ID Technology Co., Ltd.“; TSPL/TSPL2 laut Programmieranleitung der Sprache
        new("TSC", ["TSC"], [43564], PrinterLanguage.Tspl, "tspl", s_none),
        // Xprinter, auch als MFLabel verkauft (USB-Hersteller „MFLABEL“, Modell „DT426B“): keine Nummer in der IANA-Liste;
        // Hauptsprache TSPL laut Datenblatt des Händlers zum XP-DT426B („TSPL, EPL, ZPL, DPL“), am Gerät noch nicht
        // bestätigt (docs/hardware-test-plan.md). Nur die Herstellernamen, keine Modellliste: am USB meldet das Gerät den
        // Hersteller selbst (CUPS-Adresse usb://MFLABEL/DT426B)
        new("Xprinter", ["Xprinter", "MFLABEL"], [], PrinterLanguage.Tspl, "tspl", s_none),
        // IANA 42406 „SATO Corporation“, 48051 „Sato America“; SBPL laut Programmieranleitung, SZPL laut Datenblatt CL4NX Plus
        new("SATO", ["SATO"], [42406, 48051], PrinterLanguage.Sbpl, "sbpl", Zpl("sato-szpl")),
        // Godex: keine Nummer in der IANA-Liste; EZPL baut 0.3 nicht, GZPL laut Datenblatt
        new("Godex", ["Godex"], [], null, null, Zpl("godex-gzpl")),
        // IANA 33550 „BIXOLON Co., Ltd.“; SLCS baut 0.3 nicht, BPL-Z laut Datenblatt XD5
        new("Bixolon", ["Bixolon"], [33550], null, null, Zpl("bixolon-bplz")),
        // IANA 33241 „CITIZEN SYSTEMS JAPAN CO., LTD.“; ZPL II laut Datenblatt CL-E321
        new("Citizen", ["Citizen"], [33241], null, null, Zpl("citizen-zpl")),
        // Toshiba TEC: keine eindeutige Nummer in der IANA-Liste; TPCL baut 0.3 nicht, ZPL-Emulation laut Datenblatt BA400
        new("Toshiba", ["Toshiba"], [], null, null, Zpl("toshiba-ba400-zpl")),
        // IANA 10504 „Printronix, Inc.“; PGL baut 0.3 nicht, ZGL laut Datenblatt T4000
        new("Printronix", ["Printronix"], [10504], null, null, Zpl("printronix-zgl")),
    ];

    /// <summary>Der erste Eintrag, dessen Präfix am Anfang von <paramref name="text"/> steht; null = keiner.</summary>
    public static ManufacturerEntry? ByText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : All.FirstOrDefault(entry => entry.Matches(text));

    /// <summary>Der Eintrag zu einer IANA Private Enterprise Number; null = keiner.</summary>
    public static ManufacturerEntry? ByEnterpriseNumber(long? number) =>
        number is not { } value ? null : All.FirstOrDefault(entry => entry.EnterpriseNumbers.Contains(value));

    /// <summary>Alle Profil-Kennungen der Tabelle mit ihrer Sprache (Test nach dem Zusammenführen, §10.2).</summary>
    public static IReadOnlyList<(string ProfileId, PrinterLanguage Language)> ProfileIds =>
    [
        .. All.Where(e => e is { MainLanguage: not null, MainProfileId: not null }).Select(e => (e.MainProfileId!, e.MainLanguage!.Value)),
        .. All.SelectMany(e => e.Emulations.Select(p => (p.Value, p.Key))),
    ];
}
