// SPDX-License-Identifier: MIT
using Plakette.Core.Model;

namespace Plakette.Core.Printing;

/// <summary>Wohin ein Drucker druckt.</summary>
public enum PrinterKind
{
    /// <summary>System-Warteschlange (Windows-Spooler RAW, CUPS roh); Adresse = Name der Warteschlange.</summary>
    System,
    /// <summary>Netzwerkdrucker über TCP; Adresse = „host“ oder „host:port“ (Standard 9100).</summary>
    Network,
    /// <summary>Datei; Adresse = Pfad der .zpl-Datei.</summary>
    File,
    /// <summary>B17: Serielle Schnittstelle (auch Bluetooth über eine serielle Verbindung); Adresse = „COM3:9600,8,N,1“.</summary>
    Serial,
    /// <summary>B17: Druckergruppe; Mitglieder in <see cref="PrinterDefinition.Members"/>, Adresse leer.</summary>
    Group,
}

/// <summary>B17: Wie eine Druckergruppe ihre Mitglieder nutzt.</summary>
public enum PrinterGroupMode
{
    /// <summary>Der erste erreichbare Drucker der Liste (Ausfallsicherheit).</summary>
    Failover,
    /// <summary>Reihum: jeder Auftrag an das nächste Mitglied, bei einem Fehler weiter zum folgenden.</summary>
    RoundRobin,
}

/// <summary>Ein eingerichteter Drucker (gespeichert in den Einstellungen).</summary>
/// <param name="Id">Eindeutige Kennung.</param>
/// <param name="Name">Anzeigename.</param>
/// <param name="Kind">Art des Ziels.</param>
/// <param name="Address">System: Name der Warteschlange; Network: „host“ oder „host:port“; File: Pfad der .zpl-Datei.</param>
/// <param name="Dpi">Auflösung des Druckers (203, 300 oder 600); gedruckt wird mit dem dpi des Dokuments.</param>
public sealed record PrinterDefinition(string Id, string Name, PrinterKind Kind, string Address, int Dpi = 203)
{
    /// <summary>B17: Sprache des Druckers (Rohdaten) bzw. Raster für Systemdrucker ohne Etikettensprache (Laser, Bogen).</summary>
    public PrinterLanguage Language { get; init; } = PrinterLanguage.Zpl;

    /// <summary>B17: Kennung der Druckerfamilie im Profilkatalog (Fähigkeiten, Schriftliste); null = nach der Sprache.</summary>
    public string? ProfileId { get; init; }

    /// <summary>
    /// B17: Netzwerkdruck verschlüsselt (TLS, Standard-Port 9143) mit dem SHA-256-Fingerabdruck des Druckerzertifikats
    /// (Hex, ohne Trennzeichen); null = unverschlüsselt.
    /// </summary>
    public string? CertificateSha256 { get; init; }

    /// <summary>B17: Mitglieder einer Druckergruppe (Kennungen eingerichteter Drucker) in ihrer Reihenfolge.</summary>
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>B17: Wie die Gruppe ihre Mitglieder nutzt.</summary>
    public PrinterGroupMode GroupMode { get; init; } = PrinterGroupMode.Failover;

    /// <summary>B17: Zahl der Druckköpfe nebeneinander (Mehrkopf-Drucker, 1 … 8).</summary>
    public int Heads { get; init; } = 1;

    /// <summary>B17: Breite eines Druckkopfs in mm (Mehrkopf-Drucker); null = ein Kopf über die ganze Breite.</summary>
    public double? HeadWidthMm { get; init; }

    /// <summary>B17: Im Drucker geladene Schriften, zuletzt vom Drucker gelesen (z. B. „E:ARIAL.TTF“).</summary>
    public IReadOnlyList<string> Fonts { get; init; } = [];

    /// <summary>
    /// Spezifikation 0.3 §7 C17: Aufträge in Brother P-touch-Raster an eine Warteschlange auf einem USB-Anschluss direkt an das
    /// Gerät senden, am Druckdienst des Systems vorbei (<see cref="Languages.BrotherPtUsb"/>); null = Standard (an), false = über
    /// die Warteschlange. Für andere Sprachen und Arten ohne Bedeutung.
    /// </summary>
    public bool? DirectUsb { get; init; }

    /// <summary>
    /// Einrichtung durch die KI: die Rolle bzw. das Band, das gerade im Drucker liegt (auf der Druckerkarte bzw. über die
    /// MCP-Werkzeuge gemerkt); null = nicht angegeben.
    /// </summary>
    public LoadedMedia? LoadedMedia { get; init; }

    /// <summary>
    /// Kein eingerichteter Drucker, nur ein Ziel (Adresse oder Datei aus Befehlszeile, Formular oder Auftragsdatei): Über das
    /// Gerät ist nichts bekannt, auch nicht die Druckbreite (<see cref="MediaFit"/>). Wird nicht gespeichert.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AdHoc { get; init; }

    /// <summary>
    /// Spezifikation 0.3 §5.3: Der Eintrag, wie er in den Einstellungen stand, wenn seine Sprache dieser Plakette unbekannt ist
    /// (eingerichtet mit einer neueren Version). Er wird beim Speichern unverändert zurückgeschrieben
    /// (<see cref="Settings.PrinterEntryConverter"/>); null = normaler Eintrag.
    /// </summary>
    internal System.Text.Json.Nodes.JsonObject? UnknownEntry { get; init; }

    /// <summary>Spezifikation 0.3 §5.3: Die Sprache stammt aus einer neueren Plakette (unbekannt) – der Drucker druckt nicht.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromNewerVersion => !Enum.IsDefined(Language);

    /// <summary>Gleich, wenn alle Felder gleich sind (Listen elementweise).</summary>
    public bool Equals(PrinterDefinition? other) =>
        other is not null && Id == other.Id && Name == other.Name && Kind == other.Kind && Address == other.Address && Dpi == other.Dpi
        && Language == other.Language && ProfileId == other.ProfileId && CertificateSha256 == other.CertificateSha256
        && (Members ?? []).SequenceEqual(other.Members ?? []) && GroupMode == other.GroupMode && Heads == other.Heads
        && Nullable.Equals(HeadWidthMm, other.HeadWidthMm) && (Fonts ?? []).SequenceEqual(other.Fonts ?? [])
        && DirectUsb == other.DirectUsb && Equals(LoadedMedia, other.LoadedMedia);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Id, Name, Kind, Address, Dpi, Language);
}

/// <summary>Ein Druckauftrag.</summary>
/// <param name="Document">Das Etikett.</param>
/// <param name="Quantity">Zahl der verschiedenen Etiketten (Zähler laufen über sie).</param>
/// <param name="Copies">Kopien je Etikett.</param>
/// <param name="PromptValues">Eingaben (Name → Wert).</param>
/// <param name="CounterStarts">Abgefragte Startwerte der Zähler (Name → Start).</param>
public sealed record PrintJob(LabelDocument Document, int Quantity, int Copies,
                              IReadOnlyDictionary<string, string> PromptValues,
                              IReadOnlyDictionary<string, long> CounterStarts)
{
    /// <summary>Umgebung des Auftrags für die Daten-Engine (Sondervariablen, globale Variablen, gemerkte Werte); null = keine.</summary>
    public Data.DataContext? Data { get; init; }
    /// <summary>Der Plan der Datenbanken (B9): Werte je Etikett; null = ohne Datenbanken bzw. nicht geöffnet.</summary>
    public Data.Databases.DatabaseJob? Databases { get; init; }
    /// <summary>B10: Mengenart, Sätze, übersprungene Etiketten, Store/Recall, Einstellungen nur für diesen Auftrag; null = Standard.</summary>
    public Jobs.JobSettings? Settings { get; init; }
    /// <summary>B19: Herkunft des Auftrags (Protokoll, Nachdruck, Auslöser); null = Oberfläche ohne Angaben.</summary>
    public Production.PrintOrigin? Origin { get; init; }
    /// <summary>Die Datei mit mehreren Etiketten, aus der <see cref="Document"/> stammt (Freigabesperre); null = das Dokument ist die ganze Datei.</summary>
    public Jobs.JobSource? Source { get; init; }
    /// <summary>„Alle Etiketten einer Datei“: die Dateien, in die frühere Etiketten der Folge schon geschrieben haben; null = ein einzelner Auftrag.</summary>
    public Jobs.SequenceFiles? Files { get; init; }
    /// <summary>SEC-006: Nachweis der beantworteten Rückfragen (<see cref="PrintGate.ApproveAsync"/>); null = noch keine.</summary>
    public PrintApproval? Approval { get; init; }
}

/// <summary>Ergebnis eines Drucks.</summary>
/// <param name="Success">Gesendet.</param>
/// <param name="Message">Meldung in der Sprache der Oberfläche (Erfolg mit Anzahl oder Fehler).</param>
/// <param name="LabelCount">Gedruckte Etiketten (Menge × Kopien).</param>
/// <param name="ByteCount">Gesendete Bytes.</param>
public sealed record PrintResult(bool Success, string Message, int LabelCount, int ByteCount)
{
    /// <summary>
    /// UX-007: Zustand des Druckers nach dem Senden (Netzwerkdrucker mit Statusabfrage); null = nicht abgefragt (Datei,
    /// Systemdrucker, Abfrage aus). <see cref="Jobs.PrinterState.Unknown"/> bzw. <see cref="Jobs.PrinterState.Error"/>:
    /// gesendet, aber der Druck ist nicht bestätigt – das Druckprotokoll führt ihn als „gesendet“, nicht als „gedruckt“.
    /// </summary>
    public Jobs.PrinterState? PrinterState { get; init; }

    /// <summary>
    /// Wie weit der Auftrag kam. Ohne Angabe: gesendet bei Erfolg, sonst nicht gesendet – ein Fehler nach dem ersten Byte trägt
    /// <see cref="Printing.SendState.Unclear"/> ein.
    /// </summary>
    public SendState SendState
    {
        get => _sendState ?? (Success ? SendState.Sent : SendState.NotSent);
        init => _sendState = value;
    }

    private readonly SendState? _sendState;

    /// <summary>UX-014: abgelehnt vor dem Senden (Bedienermodus, Richtlinie, Freigabesperre, fehlende Begründung) – Exitcode 4.</summary>
    public bool Refused { get; init; }

    /// <summary>
    /// Spezifikation 0.3 §4.4: Warnungen zum Druck (z. B. vom Profil nicht ausgewertete Einstellungen); sie blockieren den Druck
    /// nicht, werden aber gemeldet (Seite Drucken, Befehlszeile, Druckprotokoll). Leer = keine.
    /// </summary>
    public IReadOnlyList<Devices.Profiles.PrintWarning> Warnings { get; init; } = [];
}

/// <summary>Druckt einen Auftrag auf einem Drucker.</summary>
public interface IPrintService
{
    /// <summary>Erzeugt das ZPL und sendet es. Wirft nicht wegen Drucker oder Daten – Fehler stehen im Ergebnis; nur ein Abbruch wirft.</summary>
    Task<PrintResult> PrintAsync(PrintJob job, PrinterDefinition printer, CancellationToken ct);
}
