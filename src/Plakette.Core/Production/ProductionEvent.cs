// SPDX-License-Identifier: MIT
using System.Text.Json.Serialization;

namespace Plakette.Core.Production;

/// <summary>Art eines Produktionsereignisses (Eintrag im Druckprotokoll).</summary>
public enum ProductionEventKind
{
    /// <summary>Gedruckt (an Drucker oder Datei gesendet).</summary>
    Printed,
    /// <summary>Druck gescheitert (Daten, Objekt, Senden).</summary>
    Failed,
    /// <summary>Druck abgebrochen.</summary>
    Cancelled,
    /// <summary>Druck gesperrt (Nur-lesen, Freigabesperre, Begründung fehlt).</summary>
    Blocked,
    /// <summary>Nachdruck aus dem Verlauf.</summary>
    Reprinted,
    /// <summary>Vorlage gespeichert (Änderungsprotokoll).</summary>
    Saved,
    /// <summary>Vorlage freigegeben.</summary>
    Approved,
    /// <summary>Freigabe zurückgezogen.</summary>
    Revoked,
    /// <summary>Automatisierung: Hotfolder bzw. Druck-API gestartet, beendet oder eine Auftragsdatei verarbeitet.</summary>
    Automation,
    /// <summary>Prüfbericht exportiert.</summary>
    Exported,
    /// <summary>UX-007: an den Drucker gesendet, der Druck ist aber nicht bestätigt (keine Statusantwort bzw. Fehler nach dem Senden).</summary>
    Sent,
}

/// <summary>Woher ein Ereignis kommt.</summary>
public enum ProductionSource
{
    /// <summary>Die Oberfläche.</summary>
    App,
    /// <summary>Die Befehlszeile.</summary>
    CommandLine,
    /// <summary>Ein Hotfolder.</summary>
    Hotfolder,
    /// <summary>Die lokale Druck-API.</summary>
    Api,
    /// <summary>Die Vorlagenbibliothek (B14).</summary>
    Library,
    /// <summary>Sonstiges (Programmierschnittstelle).</summary>
    Other,
}

/// <summary>Eine Änderung zwischen zwei Fassungen einer Vorlage (sprachunabhängig, übersetzt erst bei der Anzeige).</summary>
/// <param name="Code">Art der Änderung (<see cref="TemplateDiff"/>), z. B. <c>itemAdded</c>, <c>itemChanged</c>, <c>setupChanged</c>.</param>
/// <param name="Subject">Was sich geändert hat (Name des Objekts bzw. der Datenquelle, Etikett).</param>
/// <param name="Detail">Geänderte Eigenschaften (JSON-Namen, mit Komma getrennt); null = keine Angabe.</param>
public sealed record TemplateChange(string Code, string Subject, string? Detail = null);

/// <summary>
/// Ein Eintrag im Druckprotokoll (Kapitel 14 DR-024, IC-619): wer, was, wann, welcher Drucker, Ergebnis. Das Protokoll
/// verkettet die Einträge über SHA-256 (<see cref="ProductionLog"/>); <see cref="Sequence"/> zählt lückenlos.
/// </summary>
public sealed record ProductionEvent
{
    /// <summary>Laufende Nummer im Protokoll (ab 1, vergibt <see cref="ProductionLog.Append"/>).</summary>
    public long Sequence { get; init; }

    /// <summary>Kennung (32 Hex-Zeichen), z. B. für den Nachdruck.</summary>
    public string Id { get; init; } = "";

    /// <summary>Zeitpunkt mit Zeitzone.</summary>
    public DateTimeOffset Time { get; init; }

    /// <summary>Art.</summary>
    public ProductionEventKind Kind { get; init; }

    /// <summary>Herkunft.</summary>
    public ProductionSource Source { get; init; }

    /// <summary>Anmeldename (mit Domäne, wenn es eine gibt).</summary>
    public string User { get; init; } = "";

    /// <summary>Rechnername.</summary>
    public string Machine { get; init; } = "";

    /// <summary>Pfad der Vorlage; null = nicht gespeichert.</summary>
    public string? Template { get; init; }

    /// <summary>SHA-256 der Vorlage im gedruckten bzw. gespeicherten Stand (<see cref="TemplateHash"/>).</summary>
    public string? TemplateHash { get; init; }

    /// <summary>
    /// Druck eines Etiketts einer Vorlage mit mehreren: seine Nummer darin (ab 1); <see cref="TemplateHash"/> gilt dann für die ganze
    /// Vorlage. null = das erste bzw. einzige (wird nicht geschrieben – Protokolle bleiben für ältere Plakette lesbar).
    /// </summary>
    public int? Label { get; init; }

    /// <summary>Gespeichert: SHA-256 der Fassung davor; null = neu.</summary>
    public string? PreviousHash { get; init; }

    /// <summary>Name des Druckers.</summary>
    public string? Printer { get; init; }

    /// <summary>Art des Druckers (<c>system</c>, <c>network</c>, <c>file</c>).</summary>
    public string? PrinterKind { get; init; }

    /// <summary>Adresse des Druckers (Warteschlange, Host:Port, Datei).</summary>
    public string? PrinterAddress { get; init; }

    /// <summary>Menge (verschiedene Etiketten).</summary>
    public int Quantity { get; init; }

    /// <summary>Kopien je Etikett.</summary>
    public int Copies { get; init; }

    /// <summary>Gedruckte Etiketten (Menge × Kopien, mit Kopf- und Fußetiketten).</summary>
    public int Labels { get; init; }

    /// <summary>Gesendete Bytes.</summary>
    public long Bytes { get; init; }

    /// <summary>Erfolgreich.</summary>
    public bool Success { get; init; }

    /// <summary>Meldung (Ergebnis bzw. Grund) in der Sprache beim Druck.</summary>
    public string? Message { get; init; }

    /// <summary>Eingaben (nur mit <see cref="ProductionSettings.StoreValues"/>).</summary>
    public IReadOnlyDictionary<string, string>? Values { get; init; }

    /// <summary>Abgefragte Startwerte der Zähler (nur mit <see cref="ProductionSettings.StoreValues"/>).</summary>
    public IReadOnlyDictionary<string, long>? CounterStarts { get; init; }

    /// <summary>Nachdruck: Kennung des ursprünglichen Auftrags.</summary>
    public string? ReprintOf { get; init; }

    /// <summary>Begründung (Nachdruck, Rückzug einer Freigabe).</summary>
    public string? Reason { get; init; }

    /// <summary>Bedeutung der Unterschrift bzw. Kommentar (Freigabe).</summary>
    public string? Comment { get; init; }

    /// <summary>Name des Auftrags.</summary>
    public string? JobName { get; init; }

    /// <summary>Auslöser (Hotfolder bzw. API).</summary>
    public string? Trigger { get; init; }

    /// <summary>Eingangsdatei (Hotfolder).</summary>
    public string? DataFile { get; init; }

    /// <summary>Archiv des gesendeten ZPL (relativ zum Ordner des Protokolls); null = nicht gespeichert.</summary>
    public string? Archive { get; init; }

    /// <summary>SHA-256 des gesendeten ZPL.</summary>
    public string? ArchiveHash { get; init; }

    /// <summary>Gespeichert: die Änderungen gegenüber der Fassung davor.</summary>
    public IReadOnlyList<TemplateChange>? Changes { get; init; }

    /// <summary>
    /// Spezifikation 0.3 §4.4: Warnungen zum Druck (Code und Meldung, z. B. „print.profileOmitted: …“); null = keine (wird
    /// nicht geschrieben – Protokolle bleiben für Plakette 0.2 lesbar).
    /// </summary>
    public IReadOnlyList<string>? Warnings { get; init; }

    /// <summary>
    /// Spezifikation 0.3 §7 C11: Der Druck kam über einen KI-Assistenten, z. B. „claude-code 2.1 über MCP“, „MCP-Client über
    /// MCP“ oder „Claude Code über Befehlszeile“ (Text in der Sprache beim Druck); null = nicht über KI (wird nicht
    /// geschrieben – Protokolle bleiben für Plakette 0.2 lesbar). Nur eine Kennzeichnung, keine Sperre; die Herkunft bleibt
    /// in <see cref="Source"/> (<see cref="ProductionSource.CommandLine"/> bzw. <see cref="ProductionSource.App"/>).
    /// </summary>
    public string? Agent { get; init; }

    /// <summary>
    /// Druckersprache der gesendeten Daten als Schlüssel des Sprachkatalogs (z. B. „zpl“, „epl2“, „jscript“); null = nicht
    /// festgehalten (Gruppe – das Protokoll nennt nicht das Mitglied –, Rohdaten, Protokolle vor 0.3; wird nicht geschrieben,
    /// Protokolle bleiben für Plakette 0.2 lesbar). Der Nachdruck schickt die Daten nur an einen Drucker dieser Sprache, auch
    /// wenn der ursprüngliche Drucker gelöscht oder umgestellt wurde (C13).
    /// </summary>
    public string? Language { get; init; }

    /// <summary>Kurzer Name der Vorlage (Dateiname ohne Ordner).</summary>
    [JsonIgnore]
    public string TemplateName => Template is { Length: > 0 } path ? Path.GetFileName(path) : "";
}
