// SPDX-License-Identifier: MIT
namespace Setzerei.Client;

/// <summary>Recht an einem Ordner.</summary>
public enum FolderRight
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>Ordner und Dateien sehen.</summary>
    See,

    /// <summary>Freigegebenes öffnen.</summary>
    Read,

    /// <summary>Auch Entwürfe öffnen.</summary>
    ReadDrafts,

    /// <summary>Anlegen, ändern, auschecken.</summary>
    Write,

    /// <summary>Löschen.</summary>
    Delete,

    /// <summary>Drucken.</summary>
    Print,

    /// <summary>Verwalten.</summary>
    Manage,
}

/// <summary>Art einer Datei.</summary>
public enum LibraryFileKind
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>Etikettenvorlage.</summary>
    Template,

    /// <summary>Bild.</summary>
    Image,

    /// <summary>Schrift.</summary>
    Font,

    /// <summary>Daten, z. B. eine Tabelle.</summary>
    Data,

    /// <summary>Sonstiges.</summary>
    Other,
}

/// <summary>Bedeutung eines Freigabeschritts.</summary>
public enum ApprovalStatus
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>In Arbeit: bearbeitbar.</summary>
    InWork,

    /// <summary>Wird geprüft und ist gesperrt.</summary>
    Locked,

    /// <summary>Freigegeben; Bearbeiten beginnt eine neue Fassung.</summary>
    Published,
}

/// <summary>Freigabestand einer Fassung.</summary>
/// <param name="WorkflowId">Ablauf.</param>
/// <param name="StepId">Schritt.</param>
/// <param name="StepName">Name des Schritts.</param>
/// <param name="Status">Bedeutung.</param>
/// <param name="Since">Seit wann.</param>
public sealed record ApprovalState(string WorkflowId, string StepId, string StepName, ApprovalStatus Status, DateTimeOffset Since);

/// <summary>Sichtbare Ordner und die Rechte an der Wurzel.</summary>
/// <param name="RootRights">Rechte an der Wurzel.</param>
/// <param name="RootFileCount">Zahl der Dateien direkt darin.</param>
/// <param name="Items">Ordner, Eltern zuerst.</param>
public sealed record FolderTree(IReadOnlyList<FolderRight> RootRights, int RootFileCount, IReadOnlyList<FolderItem> Items);

/// <summary>Ordner.</summary>
public sealed record FolderItem
{
    /// <summary>Kennung.</summary>
    public required string Id { get; init; }

    /// <summary>Übergeordneter Ordner; <c>null</c> = Wurzel.</summary>
    public string? ParentId { get; init; }

    /// <summary>Name.</summary>
    public required string Name { get; init; }

    /// <summary>Pfad ohne führenden Schrägstrich.</summary>
    public required string Path { get; init; }

    /// <summary>Bemerkung.</summary>
    public string? Description { get; init; }

    /// <summary>Was die Person hier darf.</summary>
    public IReadOnlyList<FolderRight> Rights { get; init; } = [];

    /// <summary>Nur sichtbar, weil es darunter einen Ordner für die Person gibt.</summary>
    public bool Passage { get; init; }

    /// <summary>Zahl der sichtbaren Dateien direkt darin.</summary>
    public int FileCount { get; init; }

    /// <summary>Fassung der Angaben.</summary>
    public int Version { get; init; }
}

/// <summary>Auschecken einer Datei.</summary>
/// <param name="By">Wer.</param>
/// <param name="Since">Seit wann.</param>
/// <param name="Mine">Die angemeldete Person selbst.</param>
/// <param name="SavedAt">Wann zuletzt ein Zwischenstand gespeichert wurde.</param>
public sealed record FileLock(PrincipalRef? By, DateTimeOffset Since, bool Mine, DateTimeOffset? SavedAt);

/// <summary>Datei der Ablage. Wer keine Entwürfe sehen darf, bekommt die Angaben der freigegebenen Fassung.</summary>
public record FileItem
{
    /// <summary>Kennung; bleibt beim Umbenennen und Verschieben.</summary>
    public required string Id { get; init; }

    /// <summary>Ordner; <c>null</c> = Wurzel.</summary>
    public string? FolderId { get; init; }

    /// <summary>Name mit Endung.</summary>
    public required string Name { get; init; }

    /// <summary>Pfad ohne führenden Schrägstrich.</summary>
    public required string Path { get; init; }

    /// <summary>Art.</summary>
    public LibraryFileKind Kind { get; init; }

    /// <summary>Bemerkung.</summary>
    public string? Description { get; init; }

    /// <summary>Schlagwörter.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Kennung der Fassung, auf die sich die Angaben beziehen.</summary>
    public required string RevisionId { get; init; }

    /// <summary>Ihre Nummer, z. B. <c>1.3</c>.</summary>
    public required string Revision { get; init; }

    /// <summary>Freigegebene Fassung oder <c>null</c>.</summary>
    public string? PublishedRevision { get; init; }

    /// <summary>Größe in Byte.</summary>
    public long Size { get; init; }

    /// <summary>Prüfsumme des Inhalts (SHA-256).</summary>
    public required string ContentSha256 { get; init; }

    /// <summary>Breite des Etiketts in Millimetern.</summary>
    public double? Width { get; init; }

    /// <summary>Höhe des Etiketts in Millimetern.</summary>
    public double? Height { get; init; }

    /// <summary>Stillgelegt.</summary>
    public bool Retired { get; init; }

    /// <summary>Ausgecheckt.</summary>
    public FileLock? CheckedOut { get; init; }

    /// <summary>Freigabestand; <c>null</c> ohne Ablauf.</summary>
    public ApprovalState? State { get; init; }

    /// <summary>Zuletzt geändert.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Zuletzt geändert von.</summary>
    public PrincipalRef? UpdatedBy { get; init; }

    /// <summary>Stand der Datei für <see cref="LibraryClient.SaveAsync"/>.</summary>
    public int Version { get; init; }
}

/// <summary>Datei mit Rechten und möglichen Vorgängen.</summary>
public sealed record FileDetail : FileItem
{
    /// <summary>Kommentar der Fassung.</summary>
    public string? Comment { get; init; }

    /// <summary>Rechte der Person am Ordner.</summary>
    public IReadOnlyList<FolderRight> Rights { get; init; } = [];

    /// <summary>Vorgänge wie <c>checkOut</c>, <c>checkIn</c> oder <c>save</c> und was ihnen im Weg steht; <c>null</c> = möglich.</summary>
    public IReadOnlyDictionary<string, ErrorInfo?> Actions { get; init; } = new Dictionary<string, ErrorInfo?>();

    /// <summary>Zahl der sichtbaren Fassungen.</summary>
    public int RevisionCount { get; init; }

    /// <summary>Der Vorgang ist jetzt möglich. Was dieses Paket oder der Server nicht kennt, ist es nicht.</summary>
    public bool Can(string action) => Actions.TryGetValue(action, out var problem) && problem is null;
}

/// <summary>Woher eine Fassung kommt.</summary>
public enum RevisionOrigin
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>Hochgeladen.</summary>
    Uploaded,

    /// <summary>Eingecheckt.</summary>
    CheckedIn,

    /// <summary>Auf eine ältere Fassung zurückgesetzt.</summary>
    RolledBack,

    /// <summary>Kopiert.</summary>
    Copied,

    /// <summary>Über das Netzlaufwerk gespeichert.</summary>
    Saved,
}

/// <summary>Fassung einer Datei.</summary>
public sealed record RevisionItem
{
    /// <summary>Kennung.</summary>
    public required string Id { get; init; }

    /// <summary>Nummer.</summary>
    public required string Number { get; init; }

    /// <summary>Neueste.</summary>
    public bool Latest { get; init; }

    /// <summary>Derzeit freigegeben.</summary>
    public bool Published { get; init; }

    /// <summary>Wann freigegeben, auch wenn inzwischen abgelöst.</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>Von wem freigegeben.</summary>
    public PrincipalRef? PublishedBy { get; init; }

    /// <summary>Größe in Byte.</summary>
    public long Size { get; init; }

    /// <summary>Prüfsumme des Inhalts (SHA-256).</summary>
    public required string ContentSha256 { get; init; }

    /// <summary>Kommentar.</summary>
    public string? Comment { get; init; }

    /// <summary>Herkunft.</summary>
    public RevisionOrigin Origin { get; init; }

    /// <summary>Nummer, Pfad oder Gerät, von dem sie kam.</summary>
    public string? Source { get; init; }

    /// <summary>Freigabestand.</summary>
    public ApprovalState? State { get; init; }

    /// <summary>Angelegt.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Angelegt von.</summary>
    public PrincipalRef? CreatedBy { get; init; }
}

/// <summary>Inhalt einer Datei.</summary>
/// <param name="Bytes">Bytes.</param>
/// <param name="Sha256">Prüfsumme, geprüft.</param>
/// <param name="Revision">Nummer der Fassung.</param>
public sealed record FileContent(byte[] Bytes, string Sha256, string? Revision);

/// <summary>Ergebnis des Speicherns.</summary>
/// <param name="Result"><c>created</c>, <c>revised</c> oder <c>unchanged</c>.</param>
/// <param name="File">Datei danach.</param>
public sealed record SaveResult(string Result, FileDetail File);

/// <summary>Verhalten beim Ablegen, wenn der Name vergeben ist.</summary>
public enum UploadConflict
{
    /// <summary>Ablehnen (<see cref="SetzereiErrors.NameTaken"/>).</summary>
    Error,

    /// <summary>Neue Fassung der vorhandenen Datei.</summary>
    Revision,

    /// <summary>Beide behalten; die neue bekommt eine laufende Nummer.</summary>
    Rename,
}

/// <summary>Abfrage der Dateien.</summary>
public sealed record FileQuery
{
    /// <summary>Ordner; <c>null</c> = Wurzel.</summary>
    public string? FolderId { get; init; }

    /// <summary>Auch Unterordner.</summary>
    public bool Deep { get; init; }

    /// <summary>Suchtext, auch <c>feld:wert</c> wie <c>text:Achtung</c> oder <c>width:&gt;100</c>.</summary>
    public string? Text { get; init; }

    /// <summary>Weitere Bedingungen nach Feld, z. B. <c>kind</c> = <c>template</c>.</summary>
    public IReadOnlyDictionary<string, string> Filters { get; init; } = new Dictionary<string, string>();

    /// <summary>Reihenfolge: Feld, mit <c>-</c> davor absteigend.</summary>
    public string? Sort { get; init; }

    /// <summary>Einträge je Seite, höchstens 500.</summary>
    public int Limit { get; init; } = 200;

    /// <summary>Marke der Seite aus <see cref="Page{T}.Next"/>.</summary>
    public string? Cursor { get; init; }
}

/// <summary>Eine Änderung in der Ablage.</summary>
public sealed record LibraryChange
{
    /// <summary>Laufende Nummer.</summary>
    public long Number { get; init; }

    /// <summary>Zeitpunkt.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary><c>file</c> oder <c>folder</c>. Was einem Ordner geschieht, betrifft alles darunter.</summary>
    public required string Kind { get; init; }

    /// <summary>Kennung der Datei oder des Ordners.</summary>
    public required string Id { get; init; }

    /// <summary>Ordner, in dem es geschah; <c>null</c> = Wurzel.</summary>
    public string? FolderId { get; init; }

    /// <summary>Name danach.</summary>
    public required string Name { get; init; }

    /// <summary>Was geschah, z. B. <c>created</c>, <c>revised</c>, <c>published</c>, <c>moved</c>, <c>trashed</c>. Unbekanntes wie „geändert“ behandeln.</summary>
    public required string Change { get; init; }

    /// <summary>Wer.</summary>
    public PrincipalRef? By { get; init; }

    /// <summary>Für die Person gibt es den Gegenstand jetzt; sonst ist er gelöscht oder nicht mehr sichtbar.</summary>
    public bool Available { get; init; }
}

/// <summary>Änderungen seit einem Stand.</summary>
/// <param name="Items">Älteste zuerst.</param>
/// <param name="Next">Stand danach; merken und beim nächsten Mal mitschicken.</param>
/// <param name="More">Es gibt noch mehr.</param>
public sealed record LibraryChanges(IReadOnlyList<LibraryChange> Items, string Next, bool More);

/// <summary>Verweis einer Vorlage auf etwas außerhalb ihrer selbst.</summary>
/// <param name="Kind"><c>file</c> (Datei der Ablage), <c>connection</c> (Datenverbindung) oder <c>global</c> (globale Variable).</param>
/// <param name="Name">Wie es in der Vorlage steht, bei Dateien der Pfad ab der Vorlage.</param>
/// <param name="TargetId">Gefundenes Ziel, bei Dateien die Kennung der Datei; <c>null</c>, wenn es fehlt oder die Person es nicht sehen darf.</param>
public sealed record TemplateReference(string Kind, string Name, string? TargetId);

internal sealed record TemplateSheet
{
    public IReadOnlyList<TemplateReference> Dependencies { get; init; } = [];
}
