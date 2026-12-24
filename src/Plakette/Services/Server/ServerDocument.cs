// SPDX-License-Identifier: MIT
using Plakette.Core.Library;

namespace Plakette.Services.Server;

/// <summary>Wo der gespeicherte Stand eines Dokuments vom Server liegt.</summary>
internal enum ServerSync
{
    /// <summary>Der Server hat ihn.</summary>
    Transferred,

    /// <summary>Er liegt nur auf diesem Computer; <see cref="ServerDocument.Problem"/> sagt warum.</summary>
    LocalOnly,

    /// <summary>Er wird gerade übertragen.</summary>
    Transferring,
}

/// <summary>Warum der eigene Stand nicht einfach auf den Server kann.</summary>
internal enum ServerConflict
{
    /// <summary>Kein Konflikt.</summary>
    None,

    /// <summary>Die Sperre ist weg (z. B. von der Verwaltung gelöst), eine neue Fassung gibt es noch nicht.</summary>
    LockLost,

    /// <summary>Inzwischen gibt es eine neue Fassung.</summary>
    NewRevision,

    /// <summary>Dieselbe Person hat auf einem anderen Computer einen anderen Zwischenstand gespeichert.</summary>
    SavedElsewhere,

    /// <summary>Die Datei gibt es auf dem Server nicht mehr, oder die Person darf sie nicht mehr sehen.</summary>
    Gone,

    /// <summary>Der Server ist hinter den Stand zurückgefallen, den er schon hatte (z. B. eine eingespielte Sicherung): Die Kopie hier ist vielleicht die letzte.</summary>
    Behind,

    /// <summary>Die Begleitdatei war beschädigt: Offen ist, ob der Server den Stand hat.</summary>
    Unknown,
}

/// <summary>
/// Ein Dokument vom Server mit seiner Arbeitsdatei auf diesem Computer. Zu jeder Datei des Servers gibt es im Programm höchstens
/// eine Instanz (<see cref="ServerDocuments.Find"/>); Änderungen meldet <see cref="ServerDocuments.Changed"/>.
/// </summary>
internal sealed class ServerDocument
{
    internal ServerDocument(string folder, ServerFileInfo info)
    {
        Folder = folder;
        _info = info;
        WasCheckedOut = IsCheckedOut;
    }

    private ServerFileInfo _info;

    /// <summary>Ordner mit der Begleitdatei.</summary>
    internal string Folder { get; }

    /// <summary>Stand der Begleitdatei.</summary>
    public ServerFileInfo Info
    {
        get => _info;
        internal set
        {
            _info = value;
            WasCheckedOut |= IsCheckedOut;
        }
    }

    /// <summary>Kennung der Datei auf dem Server.</summary>
    public string Id => Info.FileId;

    /// <summary>Pfad auf dem Server, z. B. <c>Versand/Paket.plakette</c>.</summary>
    public string ServerPath => Info.Path;

    /// <summary>Name der Datei auf dem Server.</summary>
    public string Name => Info.Path[(Info.Path.LastIndexOf('/') + 1)..];

    /// <summary>Server und Pfad für die Anzeige.</summary>
    public string DisplayPath => ServerFiles.DisplayPath(Info);

    /// <summary>Voller Pfad der Arbeitsdatei (<see cref="AppState.DocumentPath"/>); nie anzeigen.</summary>
    public string WorkFile => ServerFiles.LocalFile(Folder, Info)!;

    /// <summary>Wo der zuletzt gespeicherte Stand liegt.</summary>
    public ServerSync Sync { get; internal set; }

    /// <summary>Prüfwert der Arbeitsdatei, wie sie dieses Fenster zuletzt gesehen hat; null, wenn es sie nicht gab.</summary>
    internal string? WorkSha256 { get; private set; }

    /// <summary>
    /// Die Arbeitsdatei hat jetzt den Inhalt <paramref name="hash"/> (null = es gibt sie nicht); daraus folgt, ob er auf dem Server liegt.
    /// </summary>
    internal void Seen(string? hash)
    {
        WorkSha256 = hash;
        // Keine Arbeitsdatei: nichts Eigenes zu verlieren
        Sync = hash is null || hash == Info.TransferredSha256 ? ServerSync.Transferred : ServerSync.LocalOnly;
        if (!IsOutdated) ShownIsSafe = !IsLocalOnly;
    }

    /// <summary>Warum der Stand nur lokal liegt, als Satz; null, wenn nichts zu sagen ist.</summary>
    public string? Problem { get; internal set; }

    /// <summary>Der eigene Stand passt nicht mehr zum Server. Steht in der Begleitdatei und gilt so für alle Fenster.</summary>
    public ServerConflict Conflict => Enum.TryParse<ServerConflict>(Info.Conflict, out var conflict) ? conflict : ServerConflict.None;

    /// <summary>Von der angemeldeten Person ausgecheckt.</summary>
    public bool IsCheckedOut => Info.Lock is { Mine: true };

    /// <summary>War in diesem Lauf ausgecheckt: Was danach noch ungespeichert ist, darf auch ohne die Sperre lokal gesichert werden.</summary>
    internal bool WasCheckedOut { get; private set; }

    /// <summary>Der gespeicherte Stand liegt (noch) nicht auf dem Server.</summary>
    public bool IsLocalOnly => Sync != ServerSync.Transferred;

    /// <summary>
    /// Auf dem Server gibt es eine neuere Fassung als die geladene (gesehen beim letzten Abgleich); null = nein. Nie von selbst laden.
    /// </summary>
    public string? NewerRevision => Info.NewerRevision;

    /// <summary>Unveränderte, vollständig übertragene Fassung des Servers: Nur dann entspricht ein Druck über den Server dem, was hier zu sehen ist (dazu darf der Reiter nichts Ungespeichertes haben).</summary>
    public bool IsUnchangedRevision => Sync == ServerSync.Transferred && Conflict == ServerConflict.None && Info.TransferredSha256 == Info.RevisionSha256
        && !IsOutdated && (LoadedSha256 is null || LoadedSha256 == Info.RevisionSha256);

    /// <summary>Prüfwert des Inhalts, den dieses Fenster zuletzt geladen oder gespeichert hat; null, wenn kein Reiter das Dokument zeigt.</summary>
    internal string? LoadedSha256
    {
        get => _loaded;
        set
        {
            _loaded = value;
            if (!IsOutdated) ShownIsSafe = !IsLocalOnly;
        }
    }

    private string? _loaded;

    /// <summary>Der Reiter zeigt etwas anderes als die Arbeitsdatei: Ein anderes Fenster hat sie ersetzt.</summary>
    public bool IsOutdated => LoadedSha256 is { } loaded && WorkSha256 is { } work && loaded != work;

    /// <summary>
    /// Was der Reiter zeigt (ohne Ungespeichertes), hatte der Server. Sonst ist es nach dem Ersetzen der Arbeitsdatei nur noch im
    /// Reiter zu finden und darf nicht mit ihm verschwinden.
    /// </summary>
    internal bool ShownIsSafe { get; private set; } = true;

    /// <summary>Bilder und Tabellen, die beim Laden fehlten oder abgelehnt wurden (Namen aus der Vorlage).</summary>
    public IReadOnlyList<string> MissingReferences { get; internal set; } = [];

    /// <summary>Speichern in diesem Fenster (Arbeitsdatei und <see cref="LoadedSha256"/> zusammen); nur kurz halten.</summary>
    internal Lock Saving { get; } = new();

    /// <summary>Ein Vorgang je Dokument zur Zeit.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);
}
