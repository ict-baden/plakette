// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Model;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;

namespace Plakette.Core.Devices.Profiles;

/// <summary>Woher ein Beleg für die Druckersprache stammt.</summary>
public enum EvidenceSource
{
    /// <summary>Treibername bzw. Modell einer Warteschlange oder aus einem importierten Etikett.</summary>
    Driver,
    /// <summary>TXT-Einträge aus DNS-SD über mDNS (Bonjour Printing Specification).</summary>
    Mdns,
    /// <summary>SNMP (<c>sysDescr</c>, <c>sysObjectID</c>, <c>hrDeviceDescr</c>).</summary>
    Snmp,
    /// <summary>Antwort auf die ZPL-Abfrage <c>~HI</c>.</summary>
    Zpl,
    /// <summary>Hersteller und Modell aus der USB-Geräteadresse des Drucksystems (CUPS, <c>usb://Hersteller/Modell</c>).</summary>
    Usb,
}

/// <summary>Ein Text als Beleg mit seiner Herkunft.</summary>
/// <param name="Text">Der Text, wie ihn das Gerät bzw. der Treiber liefert.</param>
/// <param name="Source">Herkunft.</param>
public sealed record EvidenceText(string Text, EvidenceSource Source);

/// <summary>
/// Was über einen Drucker bekannt ist, um seine Sprache vorzuschlagen (Spezifikation 0.3 §7 C6 Nr. 1). Alle Angaben sind
/// optional; zusammengeführt wird mit <see cref="Merge"/>.
/// </summary>
public sealed record PrinterEvidence
{
    /// <summary>Keine Angaben.</summary>
    public static PrinterEvidence None { get; } = new();

    /// <summary>Treibername (Warteschlange, importiertes Etikett): Sprachname darin (Beleg 1) und Hersteller (Beleg 3).</summary>
    public string? DriverName { get; init; }

    /// <summary>Befehlssätze des Geräts (mDNS <c>usb_CMD</c> und <c>pdl</c>), Beleg 1.</summary>
    public IReadOnlyList<EvidenceText> CommandSets { get; init; } = [];

    /// <summary>Hersteller laut Gerät (mDNS <c>usb_MFG</c>), Beleg 3.</summary>
    public IReadOnlyList<EvidenceText> Manufacturers { get; init; } = [];

    /// <summary>Beschreibungen und Modelle (SNMP <c>sysDescr</c>, <c>hrDeviceDescr</c>; mDNS <c>usb_MDL</c>, <c>ty</c>, <c>product</c>), Beleg 3.</summary>
    public IReadOnlyList<EvidenceText> Descriptions { get; init; } = [];

    /// <summary>IANA Private Enterprise Number aus <c>sysObjectID</c> (SNMP), Beleg 3; null = unbekannt.</summary>
    public long? EnterpriseNumber { get; init; }

    /// <summary>Wurde <c>~HI</c> gesendet?</summary>
    public bool ZplQueried { get; init; }

    /// <summary>Kam eine gültige ZPL-Antwort auf <c>~HI</c> (Beleg 2)?</summary>
    public bool ZplAnswered { get; init; }

    /// <summary>Modell aus der Antwort auf <c>~HI</c>; null = keins.</summary>
    public string? ZplModel { get; init; }

    /// <summary>Beide Angaben zusammen (Listen ohne Doppelte; bei Einzelwerten gilt der vorhandene).</summary>
    public PrinterEvidence Merge(PrinterEvidence? other)
    {
        if (other is null || ReferenceEquals(other, None)) return this;
        if (ReferenceEquals(this, None)) return other;
        return new PrinterEvidence
        {
            DriverName = DriverName ?? other.DriverName,
            CommandSets = [.. CommandSets.Concat(other.CommandSets).Distinct()],
            Manufacturers = [.. Manufacturers.Concat(other.Manufacturers).Distinct()],
            Descriptions = [.. Descriptions.Concat(other.Descriptions).Distinct()],
            EnterpriseNumber = EnterpriseNumber ?? other.EnterpriseNumber,
            ZplQueried = ZplQueried || other.ZplQueried,
            ZplAnswered = ZplAnswered || other.ZplAnswered,
            ZplModel = ZplModel ?? other.ZplModel,
        };
    }
}

/// <summary>Wie sicher ein Vorschlag ist.</summary>
public enum SuggestionConfidence
{
    /// <summary>Sprache ausdrücklich genannt bzw. gültige ZPL-Antwort.</summary>
    High,
    /// <summary>Abgeleitet: Hauptsprache des Herstellers aus der Herstellertabelle oder Treiberwort des Sprachkatalogs.</summary>
    Medium,
    /// <summary>
    /// Standard ZPL ohne Profil: kein Beleg oder ein Hersteller ohne Sprache, die Plakette baut
    /// (<see cref="LanguageSuggestion.ReasonManufacturerNoLanguage"/>).
    /// </summary>
    Low,
}

/// <summary>Ein Vorschlag für Sprache und Profil eines Druckers, mit Begründung (Spezifikation 0.3 §7 C6 Nr. 1).</summary>
/// <param name="Language">Vorgeschlagene Sprache (auch eine noch nicht gedruckte, z. B. cab JScript vor C2).</param>
/// <param name="ProfileId">Vorgeschlagenes Profil; null = Standardprofil der Sprache.</param>
/// <param name="Confidence">Wie sicher der Vorschlag ist.</param>
/// <param name="ReasonCode">Fester Code der Begründung (<see cref="LanguageSuggestion.ReasonDriver"/> …).</param>
/// <param name="ReasonArgs">
/// Angaben zur Begründung: Beleg und Herkunft (<see cref="LanguageSuggestion.SourceCode"/>); stammt das Profil aus der
/// Herstellertabelle, folgen Hersteller und dessen Herkunft.
/// </param>
public sealed record Suggestion(PrinterLanguage Language, string? ProfileId, SuggestionConfidence Confidence, string ReasonCode, IReadOnlyList<string> ReasonArgs)
{
    /// <summary>Die Begründung in der Sprache der Oberfläche (z. B. „Hersteller cab (SNMP)“).</summary>
    public string Reason => LanguageSuggestion.Describe(this);

    /// <summary>Kurzform der Zuversicht für die Befehlszeile (<c>high</c>, <c>medium</c>, <c>low</c>).</summary>
    public string ConfidenceCode => Confidence.ToString().ToLowerInvariant();
}

/// <summary>
/// Sprachvorschlag für gefundene und neu angelegte Drucker (Spezifikation 0.3 §7 C6). Belege in dieser Reihenfolge:
/// (1) ausdrücklicher Sprachname (Treibername, <c>usb_CMD</c>, <c>pdl</c>), (2) gültige ZPL-Antwort auf <c>~HI</c>,
/// (3) Herstellertabelle (<see cref="ManufacturerTable"/>), danach die Treiberwörter des Sprachkatalogs
/// (<see cref="PrinterLanguageInfo.DriverKeywords"/>, §4.2), (4) sonst ZPL mit <see cref="SuggestionConfidence.Low"/>.
/// Es ist immer nur ein Vorschlag: Bestehende Drucker werden nie umgestellt.
/// </summary>
public static class LanguageSuggestion
{
    /// <summary>Begründung: Sprachname (Beleg 1) bzw. Treiberwort des Sprachkatalogs (Beleg 3) im Treibernamen. Angaben: Wort.</summary>
    public const string ReasonDriver = "driver";

    /// <summary>Begründung: Befehlssatz des Geräts. Angaben: Eintrag, Herkunft.</summary>
    public const string ReasonCommandSet = "commandSet";

    /// <summary>Begründung: gültige Antwort auf <c>~HI</c>. Angaben: Modell (kann leer sein).</summary>
    public const string ReasonZplAnswer = "zplAnswer";

    /// <summary>Begründung: Hersteller mit Hauptsprache. Angaben: Hersteller, Herkunft.</summary>
    public const string ReasonManufacturer = "manufacturer";

    /// <summary>
    /// Begründung: Hersteller ohne Hauptsprache, die Plakette baut (Standard ZPL ohne Profil; ein Emulationsprofil nur mit
    /// Beleg der emulierten Sprache: Sprachname, bei ZPL auch Antwort auf <c>~HI</c>, z. B. ZPL/ZSim oder DPL/DSim).
    /// Angaben: Hersteller, Herkunft.
    /// </summary>
    public const string ReasonManufacturerNoLanguage = "manufacturerNoLanguage";

    /// <summary>Begründung: kein Beleg (Standard ZPL). Keine Angaben.</summary>
    public const string ReasonNone = "none";

    /// <summary>
    /// Ausdrückliche Sprachnamen (Beleg 1), als ganze Wörter ohne Groß-/Kleinschreibung: die Namen der Sprachen in ihren
    /// öffentlichen Programmieranleitungen und die Namen der ZPL-/DPL-Nachbildungen in den Datenblättern der Hersteller
    /// (Spezifikation 0.3 §1.1: ZSim/DSim, BPL-Z, GZPL, SZPL, ZGL). Herstellerwörter stehen hier nicht – sie sind Beleg 3.
    /// </summary>
    private static readonly (string Word, PrinterLanguage Language)[] s_languageNames =
    [
        ("ZPL", PrinterLanguage.Zpl), ("ZPL II", PrinterLanguage.Zpl), ("ZPL2", PrinterLanguage.Zpl), ("ZPLII", PrinterLanguage.Zpl),
        ("ZSim", PrinterLanguage.Zpl), ("BPL-Z", PrinterLanguage.Zpl), ("GZPL", PrinterLanguage.Zpl), ("SZPL", PrinterLanguage.Zpl),
        ("ZGL", PrinterLanguage.Zpl),
        ("EPL", PrinterLanguage.Epl2), ("EPL2", PrinterLanguage.Epl2),
        ("CPCL", PrinterLanguage.Cpcl),
        ("TSPL", PrinterLanguage.Tspl), ("TSPL2", PrinterLanguage.Tspl),
        ("DPL", PrinterLanguage.Dpl), ("DSim", PrinterLanguage.Dpl),
        ("SBPL", PrinterLanguage.Sbpl),
        ("JScript", PrinterLanguage.Jscript),
    ];

    /// <summary>Ein Hersteller aus der Tabelle mit dem Beleg, an dem er erkannt wurde.</summary>
    /// <param name="Entry">Eintrag der Herstellertabelle.</param>
    /// <param name="Source">Herkunft des Belegs.</param>
    public sealed record ManufacturerMatch(ManufacturerEntry Entry, EvidenceSource Source);

    /// <summary>Der Vorschlag zu <paramref name="evidence"/>.</summary>
    public static Suggestion Suggest(PrinterEvidence? evidence)
    {
        evidence ??= PrinterEvidence.None;
        var maker = FindManufacturer(evidence);
        string[] makerArgs = maker is null ? [] : [maker.Entry.Name, SourceCode(maker.Source)];

        // (1) Ausdrücklicher Sprachname; nennt das Gerät mehrere, gilt die Hauptsprache des Herstellers, sonst der erste
        var named = NamedLanguages(evidence);
        if (named.Count > 0)
        {
            var pick = named.Find(n => maker?.Entry.MainLanguage == n.Language);
            if (pick == default) pick = named[0];
            var profile = maker?.Entry.ProfileFor(pick.Language);
            string[] args = pick.Source == EvidenceSource.Driver ? [pick.Text] : [pick.Text, SourceCode(pick.Source)];
            return new Suggestion(pick.Language, profile, SuggestionConfidence.High,
                pick.Source == EvidenceSource.Driver ? ReasonDriver : ReasonCommandSet, profile is null ? args : [.. args, .. makerArgs]);
        }
        // (2) Gültige ZPL-Antwort auf ~HI
        if (evidence.ZplAnswered)
        {
            var profile = maker?.Entry.ProfileFor(PrinterLanguage.Zpl);
            string[] args = [evidence.ZplModel ?? ""];
            return new Suggestion(PrinterLanguage.Zpl, profile, SuggestionConfidence.High, ReasonZplAnswer, profile is null ? args : [.. args, .. makerArgs]);
        }
        // (3) Herstellertabelle
        if (maker is { Entry.MainLanguage: { } main })
            return new Suggestion(main, maker.Entry.MainProfileId, SuggestionConfidence.Medium, ReasonManufacturer, makerArgs);
        // (3) Treiberwörter des Sprachkatalogs (§4.2, z. B. Gerätefamilien wie bei cab JScript): dieselbe Regel wie
        // PrinterProfiles.SuggestLanguage, damit Oberfläche und Import gleich vorschlagen; abgeleitet, nicht genannt
        if (CatalogKeyword(evidence.DriverName) is { } keyword)
        {
            var profile = maker?.Entry.ProfileFor(keyword.Language);
            string[] args = [keyword.Word];
            return new Suggestion(keyword.Language, profile, SuggestionConfidence.Medium, ReasonDriver, profile is null ? args : [.. args, .. makerArgs]);
        }
        // Hersteller ohne Sprache, die Plakette baut: ZPL ohne Profil. Ein Emulationsprofil nur mit Beleg der emulierten
        // Sprache (Beleg 1, bei ZPL auch Beleg 2, oben), wie bei cab-zpl (§7 C6 Nr. 2) – sonst bekäme z. B. ein
        // Brother-Bürodrucker brother-td-zpl
        if (maker is not null)
            return new Suggestion(PrinterLanguage.Zpl, null, SuggestionConfidence.Low, ReasonManufacturerNoLanguage, makerArgs);
        // (4) Kein Beleg
        return new Suggestion(PrinterLanguage.Zpl, null, SuggestionConfidence.Low, ReasonNone, []);
    }

    /// <summary>
    /// Liegt ein Beleg auf ZPL vor (SEC-043)? Nur dann geht <c>~HI</c> an ein gefundenes Gerät: ZPL ausdrücklich genannt
    /// (<c>usb_CMD</c>/<c>pdl</c>) oder ein Hersteller mit ZPL als Hauptsprache – und kein anderer Sprachname.
    /// </summary>
    public static bool HasZplEvidence(PrinterEvidence? evidence) =>
        Suggest(evidence) is { Language: PrinterLanguage.Zpl, Confidence: SuggestionConfidence.High or SuggestionConfidence.Medium };

    /// <summary>
    /// Der Hersteller aus der Tabelle (Beleg 3), gesucht in dieser Reihenfolge: Hersteller laut Gerät, Enterprise Number,
    /// Beschreibungen, Treibername. Ein engerer Eintrag desselben Herstellers aus einem späteren Beleg gewinnt (z. B.
    /// „Brother“ laut <c>usb_MFG</c> und „Brother QL-…“ als Beschreibung → Brother QL).
    /// </summary>
    public static ManufacturerMatch? FindManufacturer(PrinterEvidence? evidence)
    {
        if (evidence is null) return null;
        var matches = new List<ManufacturerMatch>();
        foreach (var text in evidence.Manufacturers)
            if (ManufacturerTable.ByText(text.Text) is { } entry) matches.Add(new(entry, text.Source));
        if (ManufacturerTable.ByEnterpriseNumber(evidence.EnterpriseNumber) is { } byNumber) matches.Add(new(byNumber, EvidenceSource.Snmp));
        // Hersteller und Modell zusammen („Brother“ + „QL-820NWB“): erkennt engere Einträge
        foreach (var maker in evidence.Manufacturers)
            foreach (var text in evidence.Descriptions.Where(d => d.Source == maker.Source))
                if (ManufacturerTable.ByText(maker.Text.Trim() + " " + text.Text.Trim()) is { } entry) matches.Add(new(entry, text.Source));
        foreach (var text in evidence.Descriptions)
            if (ManufacturerTable.ByText(text.Text) is { } entry) matches.Add(new(entry, text.Source));
        if (ManufacturerTable.ByText(evidence.DriverName) is { } byDriver) matches.Add(new(byDriver, EvidenceSource.Driver));
        if (matches.Count == 0) return null;
        var first = matches[0];
        var order = ManufacturerTable.All;
        return matches.Where(m => m.Entry.Name == first.Entry.Name).MinBy(m => IndexOf(order, m.Entry));
    }

    private static int IndexOf(IReadOnlyList<ManufacturerEntry> list, ManufacturerEntry entry)
    {
        for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], entry)) return i;
        return int.MaxValue;
    }

    /// <summary>Ausdrücklich genannte Sprachen (Beleg 1) in der Reihenfolge der Belege: Treibername, dann Befehlssätze.</summary>
    private static List<(PrinterLanguage Language, string Text, EvidenceSource Source)> NamedLanguages(PrinterEvidence evidence)
    {
        var result = new List<(PrinterLanguage, string, EvidenceSource)>();
        if (!string.IsNullOrWhiteSpace(evidence.DriverName))
        {
            var upper = evidence.DriverName.ToUpperInvariant();
            foreach (var (word, language) in s_languageNames)
                if (PrinterProfiles.HasWord(upper, word)) result.Add((language, word, EvidenceSource.Driver));
        }
        foreach (var entry in evidence.CommandSets)
        {
            var upper = entry.Text.ToUpperInvariant();
            foreach (var (word, language) in s_languageNames)
                if (PrinterProfiles.HasWord(upper, word))
                {
                    result.Add((language, entry.Text.Trim(), entry.Source));
                    break;
                }
        }
        return result;
    }

    /// <summary>
    /// Das erste Treiberwort des Sprachkatalogs (<see cref="PrinterLanguageInfo.DriverKeywords"/>, Spezifikation 0.3 §4.2) im
    /// Treibernamen, in der Reihenfolge des Katalogs, als ganzes Wort ohne Groß-/Kleinschreibung; auch für noch nicht
    /// gedruckte Sprachen (ein Vorschlag darf sie nennen). Null = keins.
    /// </summary>
    private static (PrinterLanguage Language, string Word)? CatalogKeyword(string? driverName)
    {
        if (string.IsNullOrWhiteSpace(driverName)) return null;
        var upper = driverName.ToUpperInvariant();
        foreach (var info in PrinterLanguageCatalog.All)
            foreach (var keyword in info.DriverKeywords)
                if (PrinterProfiles.HasWord(upper, keyword)) return (info.Language, keyword);
        return null;
    }

    /// <summary>Kurzform einer Herkunft in <see cref="Suggestion.ReasonArgs"/> (<c>driver</c>, <c>mdns</c>, <c>snmp</c>, <c>zpl</c>, <c>usb</c>).</summary>
    public static string SourceCode(EvidenceSource source) => source switch
    {
        EvidenceSource.Driver => "driver",
        EvidenceSource.Mdns => "mdns",
        EvidenceSource.Snmp => "snmp",
        EvidenceSource.Usb => "usb",
        _ => "zpl",
    };

    /// <summary>Anzeigename einer Herkunft aus ihrer Kurzform.</summary>
    private static string SourceName(string code) => code switch
    {
        "driver" => DiscoveryStrings.Discovery_Source_Driver,
        "mdns" => DiscoveryStrings.Discovery_Source_Mdns,
        "snmp" => DiscoveryStrings.Discovery_Source_Snmp,
        "zpl" => DiscoveryStrings.Discovery_Source_Zpl,
        "usb" => DiscoveryStrings.Discovery_Source_Usb,
        _ => code,
    };

    /// <summary>Die Begründung eines Vorschlags in der Sprache der Oberfläche.</summary>
    public static string Describe(Suggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        var args = suggestion.ReasonArgs;
        string Arg(int i) => i < args.Count ? args[i] : "";
        string Maker(int at) => Format(DiscoveryStrings.Discovery_Reason_Manufacturer, Arg(at), SourceName(Arg(at + 1)));
        string WithMaker(string text, int at) => args.Count > at ? Format(DiscoveryStrings.Discovery_Reason_List, text, Maker(at)) : text;
        return suggestion.ReasonCode switch
        {
            ReasonDriver => WithMaker(Format(DiscoveryStrings.Discovery_Reason_Driver, Arg(0)), 1),
            ReasonCommandSet => WithMaker(Format(DiscoveryStrings.Discovery_Reason_CommandSet, Arg(0), SourceName(Arg(1))), 2),
            ReasonZplAnswer => WithMaker(Arg(0).Length > 0 ? Format(DiscoveryStrings.Discovery_Reason_ZplAnswer, Arg(0)) : DiscoveryStrings.Discovery_Reason_ZplAnswerNoModel, 1),
            ReasonManufacturer => Maker(0),
            ReasonManufacturerNoLanguage => Format(DiscoveryStrings.Discovery_Reason_ManufacturerNoLanguage, Arg(0), SourceName(Arg(1))),
            _ => DiscoveryStrings.Discovery_Reason_None,
        };
    }

    /// <summary>Sprache und – falls gesetzt – Profil eines Vorschlags für die Anzeige (z. B. „ZPL (cab-zpl)“).</summary>
    public static string DisplayName(Suggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        var language = PrinterLanguageCatalog.Find(suggestion.Language)?.DisplayName() ?? suggestion.Language.ToString();
        return suggestion.ProfileId is null ? language : Format(DiscoveryStrings.Discovery_LanguageWithProfile, language, PrinterProfiles.DisplayName(suggestion.ProfileId));
    }

    /// <summary>Kürzel der vorgeschlagenen Sprache (JSON-Name wie „jscript“).</summary>
    public static string LanguageKey(Suggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        return PrinterLanguageCatalog.Find(suggestion.Language)?.Key ?? suggestion.Language.ToString();
    }

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
