// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Threading;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.UI;
using Plakette.UI.Designer;

namespace Plakette;

/// <summary>Antwort auf die Frage, was mit einem nur lokal gespeicherten Stand geschehen soll, bevor er aus dem Blick gerät.</summary>
internal enum LocalOnlyChoice
{
    /// <summary>Noch einmal übertragen.</summary>
    Retry,

    /// <summary>Auf diesem Computer lassen und weitermachen.</summary>
    Keep,

    /// <summary>Doch nicht schließen.</summary>
    Cancel,
}

/// <summary>Eine Vorlage, die gerade vom Server geladen wird: Der Benutzer kann abbrechen oder die Kopie auf diesem Computer nehmen.</summary>
/// <param name="Cancel">Bricht das Laden ab.</param>
internal sealed record ServerOpening(CancellationTokenSource Cancel)
{
    /// <summary>Kein Laden zum Öffnen, sondern ein Vorgang an einer Datei, die hier nicht offen ist.</summary>
    public bool IsWork { get; init; }

    /// <summary>Die Kopie auf diesem Computer; null, wenn es keine gibt oder noch danach gesucht wird.</summary>
    public ServerDocument? Copy { get; init; }

    /// <summary>Statt auf den Server zu warten, soll die Kopie geöffnet werden.</summary>
    public bool WantsCopy { get; private set; }

    /// <summary>Öffnet die Kopie auf diesem Computer.</summary>
    public void TakeCopy()
    {
        WantsCopy = true;
        Cancel.Cancel();
    }
}

/// <summary>
/// Dokumente vom Server in den Reitern: öffnen, auschecken, speichern (lokal, dann übertragen), einchecken, verwerfen und
/// Konflikte. „Gespeichert“ gilt ein solches Dokument erst, wenn der Server den Stand hat (<see cref="TabUnsaved"/>).
/// Alle Methoden im Thread der Oberfläche; auf das Netz wird nie im Thread der Oberfläche gewartet.
/// </summary>
internal sealed partial class AppState
{
    private readonly HashSet<ServerDocument> _serverBusy = [];
    private readonly Dictionary<ServerDocument, Task<bool>> _serverTransfers = [];
    private readonly Dictionary<ServerDocument, CancellationTokenSource> _serverWork = [];
    private bool _serverNotifyPending, _serverWasOffline;

    /// <summary>Die Verbindung zur Setzerei: Zustand, Anmeldung, Anfragen. Ohne eingetragenen Server leer und ohne Netz.</summary>
    internal ServerConnection Server { get; private set; }

    /// <summary>Die Dokumente vom Server mit ihren Arbeitsdateien.</summary>
    internal ServerDocuments ServerDocuments { get; private set; }

    /// <summary>Verbindung oder ein Dokument vom Server haben sich geändert (im Thread der Oberfläche, mehrere Änderungen zusammengefasst).</summary>
    internal event Action? ServerChanged;

    /// <summary>Fragt vor dem Schließen, was mit einem nur lokal gespeicherten Stand geschehen soll (setzt das Hauptfenster); null = nicht fragen.</summary>
    internal Func<ServerDocument, Task<LocalOnlyChoice>>? AskLocalOnly { get; set; }

    /// <summary>Das offene Dokument vom Server; null bei gewöhnlichen Dateien.</summary>
    internal ServerDocument? CurrentServerDocument => ServerDocuments.Find(DocumentPath);

    /// <summary>Das Dokument vom Server in einem Reiter; null bei gewöhnlichen Dateien.</summary>
    internal ServerDocument? ServerDocumentOf(DocumentTab tab) => ServerDocuments.Find(ReferenceEquals(tab, _activeTab) ? DocumentPath : tab.Path);

    /// <summary>Pfad der offenen Datei für die Anzeige: bei Dokumenten vom Server der Pfad dort; null ohne Datei.</summary>
    internal string? DocumentDisplayPath => DocumentPath is { } path ? DisplayPath(path) : null;

    /// <summary>Pfad einer Datei für die Anzeige; für Arbeitsdateien des Servers nie der interne Pfad.</summary>
    internal string DisplayPath(string path) => ServerDocuments.Find(path)?.DisplayPath ?? path;

    /// <summary>
    /// Hat der Reiter etwas, das nicht dort liegt, wo es hingehört: ungespeicherte Änderungen oder ein Stand vom Server, der nur
    /// auf diesem Computer gespeichert ist?
    /// </summary>
    public bool TabUnsaved(DocumentTab tab) => TabDirty(tab) || ServerDocumentOf(tab) is { IsLocalOnly: true };

    /// <summary>Wie <see cref="TabUnsaved"/> für das offene Etikett.</summary>
    public bool HasUnsaved => IsDirty || CurrentServerDocument is { IsLocalOnly: true };

    /// <summary>Entspricht das offene Etikett genau einer Fassung auf dem Server (ohne eigene Änderungen, übertragen, unverändert)?</summary>
    internal bool IsUnchangedServerRevision => !IsDirty && CurrentServerDocument is { IsUnchangedRevision: true };

    private (ServerConnection, ServerDocuments) CreateServer(Func<Core.Extensibility.IModuleSecretStore>? secrets, Func<Uri, HttpMessageHandler>? handler)
    {
        var folder = _settingsFile is null ? Path.Combine(Path.GetTempPath(), "plakette-demo")
            : SettingsStore.PathComparer.Equals(_settingsFile.FilePath, SettingsStore.DefaultPath) ? AppPaths.DataDirectory
            : Path.GetDirectoryName(Path.GetFullPath(_settingsFile.FilePath))!;
        var connection = new ServerConnection(folder, secrets, handler);
        var documents = new ServerDocuments(connection, folder);
        connection.Changed += NotifyServer;
        CreateServerPrinting(connection, folder);
        documents.Changed += _ => NotifyServer();
        // In der Demo gibt es keinen Server
        if (_settingsFile is not null) connection.Configure(Settings);
        return (connection, documents);
    }

    /// <summary>Tests: eigene Ablage der geheimen Werte und eigene Verbindung statt des Netzes (vor dem ersten Zugriff auf den Server).</summary>
    internal void UseServer(Func<Core.Extensibility.IModuleSecretStore> secrets, Func<Uri, HttpMessageHandler>? handler)
    {
        Server.Dispose();
        ServerDocuments.Dispose();
        (Server, ServerDocuments) = CreateServer(secrets, handler);
    }

    private void NotifyServer()
    {
        lock (_serverBusy)
        {
            if (_serverNotifyPending) return;
            _serverNotifyPending = true;
        }
        Dispatcher.UIThread.Post(() =>
        {
            lock (_serverBusy) _serverNotifyPending = false;
            FollowOtherWindows();
            ServerChanged?.Invoke();
            LibraryChanged?.Invoke();
            TabsChanged?.Invoke();
            bool back = _serverWasOffline && Server.State == ServerState.Connected;
            _serverWasOffline = Server.State == ServerState.Offline;
            if (back) Ui.Run(this, ServerBackAsync, ServerStrings.Server_Options_Title);
        });
    }

    // ================= Andere Fenster =================

    private List<ServerDocument> OpenServerDocuments() => [.. Tabs.Select(ServerDocumentOf).OfType<ServerDocument>().Distinct()];

    /// <summary>Sagt den anderen Fenstern, welche Dokumente vom Server hier offen sind; nach jeder Änderung an den Reitern.</summary>
    private void KeepServerFiles()
    {
        // Mitten im Wechsel eines Reiters fehlt noch der aktive
        if (_activeTab is null || _tabs.Contains(_activeTab)) ServerDocuments.KeepOpen(OpenServerDocuments());
    }

    /// <summary>
    /// Sieht nach, ob ein anderes Fenster ein hier offenes Dokument vom Server geändert hat, ohne den Server zu fragen – wenn das
    /// Fenster nach vorn kommt und vor dem Drucken.
    /// </summary>
    internal async Task LookAtServerFilesAsync()
    {
        foreach (var document in OpenServerDocuments()) await ServerDocuments.LookAsync(document);
        FollowOtherWindows();
    }

    /// <summary>
    /// Ein anderes Fenster hat die Arbeitsdatei eines offenen Reiters ersetzt: Ohne eigene Änderungen lädt er sie neu. Was es nur noch
    /// in diesem Reiter gibt, bleibt und gilt als ungespeichert; die Leiste im Designer bietet die Auswege an.
    /// </summary>
    private void FollowOtherWindows()
    {
        foreach (var tab in Tabs.ToList())
        {
            if (ServerDocumentOf(tab) is not { IsOutdated: true } document || TabDirty(tab) || _serverBusy.Contains(document)) continue;
            if (document.ShownIsSafe)
            {
                if (ReloadServerTab(document)) Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Window_Reloaded, document.ServerPath));
            }
            else if (ReferenceEquals(tab, ActiveTab)) MarkEdited();
            else tab.IsDirty = true;
        }
    }

    /// <summary>Lädt das offene Dokument so, wie ein anderes Fenster es gespeichert hat (Ungespeichertes geht verloren, nur nach Rückfrage).</summary>
    internal bool LoadOtherWindow() => CurrentServerDocument is { } document && ReloadServerTab(document);

    /// <summary>Der Server ist nach einem Ausfall wieder da: überträgt, was solange nur auf diesem Computer lag. Konflikte bleiben stehen.</summary>
    private async Task ServerBackAsync()
    {
        foreach (var document in OpenServerDocuments())
            if (document is { IsLocalOnly: true, Conflict: ServerConflict.None } && ServerDocuments.IsCurrent(document) && !_serverBusy.Contains(document)) await ServerTransferAsync(document);
        await ServerDocuments.TransferPendingAsync();
    }

    private void ServerSettingsChanged(PlaketteSettings settings)
    {
        if (_settingsFile is not null && Server.Configure(settings)) _ = Server.LoadSignInAsync();
    }

    /// <summary>
    /// Nach dem Start: verbindet im Hintergrund, wenn ein Server eingetragen und jemand angemeldet ist, gleicht das offene
    /// Dokument ab, überträgt, was beim letzten Mal liegen blieb, und räumt lange unbenutzte Kopien weg. Ohne Server nichts.
    /// </summary>
    internal async Task StartServerAsync()
    {
        if (!Server.IsConfigured) return;
        await Server.LoadSignInAsync();
        if (!Server.IsSignedIn) return;
        bool connected = await Server.ConnectAsync();
        if (connected)
        {
            await ServerDocuments.TransferPendingAsync();
            foreach (var document in OpenServerDocuments()) await ServerDocuments.RefreshAsync(document);
        }
        var notices = new List<string>();
        if (await ServerDocuments.PendingAsync() is { Count: > 0 } pending)
            notices.Add(string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Pending_Notice, pending.Count));
        if (await OpenServerPrintsAsync() is { } prints) notices.Add(prints);
        if (notices.Count > 0) Report(NoticeKind.Warning, string.Join(Environment.NewLine, notices));
        if (connected) await CleanServerFilesAsync(TimeSpan.FromDays(30));
    }

    /// <summary>Löscht Arbeitsdateien ohne eigenen Stand, die in keinem Reiter offen sind, und vergisst sie bei „Zuletzt verwendet“.</summary>
    internal async Task CleanServerFilesAsync(TimeSpan? unusedFor = null)
    {
        await ServerDocuments.CleanAsync([.. OpenServerDocuments().Select(d => d.WorkFile)], unusedFor);
        if (Settings.RecentFiles.Any(IsForgotten)) UpdateSettings(s => s with { RecentFiles = s.RecentFiles.Where(p => !IsForgotten(p)).ToArray() });
    }

    /// <summary>Pfad im Ordner der Arbeitsdateien, zu dem es kein Dokument mehr gibt.</summary>
    internal bool IsForgotten(string path) => ServerDocuments.IsInternal(path) && ServerDocuments.Find(path) is null;

    // ================= Öffnen =================

    /// <summary>
    /// Öffnet eine Vorlage vom Server: ist sie schon offen, wird ihr Reiter aktiv; sonst im neuen Reiter oder (nach Rückfrage) statt
    /// des offenen Etiketts. false mit Meldung, wenn nichts geöffnet wurde.
    /// </summary>
    /// <param name="fileId">Kennung der Datei auf dem Server.</param>
    /// <param name="newTab">In einem neuen Reiter.</param>
    /// <param name="ct">Abbruch.</param>
    internal async Task<bool> OpenServerFileAsync(string fileId, bool newTab = false, CancellationToken ct = default)
    {
        if (Tabs.FirstOrDefault(t => ServerDocumentOf(t) is { } d && d.Id == fileId && ServerDocuments.IsCurrent(d)) is { } open)
        {
            // Was offen ist, wartet nicht auf den Server
            SwitchTab(open);
            if (ServerDocumentOf(open) is { } shown) Ui.Run(this, () => ServerDocuments.RefreshAsync(shown, CancellationToken.None), ServerStrings.Server_Options_Title);
            return true;
        }
        if (!newTab && !await ConfirmLeaveAsync()) return false;
        var (tab, page) = (ActiveTab, CurrentPage);
        bool dirty = IsDirty;
        // Der letzte Auftrag gilt
        ServerOpening?.Cancel.Cancel();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var opening = new ServerOpening(cancel);
        ShowOpening(opening);
        ServerDocument document;
        bool copy = false;
        try
        {
            document = await FetchAsync();
        }
        catch (ServerException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(ServerOpening, opening)) ShowOpening(null);
        }
        // Beim Laden ging die Arbeit weiter: Was seit der Rückfrage neu ist oder gerade angesehen wird, ersetzt niemand
        newTab |= !ReferenceEquals(tab, ActiveTab) || (IsDirty && !dirty) || page != CurrentPage;
        if (!(newTab ? OpenInNewTab(document.WorkFile, OpenFile) : OpenFile(document.WorkFile))) return false;
        if (copy)
        {
            Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_CopyShown, document.ServerPath));
            Ui.Run(this, () => ServerDocuments.RefreshAsync(document, CancellationToken.None), ServerStrings.Server_Options_Title);
        }
        else if (Server.State == ServerState.Offline)
            Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_Offline, document.ServerPath, Server.DisplayName));
        else if (document.MissingReferences.Count > 0)
            Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_MissingReferences, string.Join(", ", document.MissingReferences.Take(5))));
        return true;

        async Task<ServerDocument> FetchAsync()
        {
            var loading = ServerDocuments.OpenAsync(fileId, ct: cancel.Token);
            var known = await ServerDocuments.CopyAsync(fileId);
            // Ein späterer Auftrag hat die Anzeige vielleicht schon übernommen
            if (known is not null && !loading.IsCompleted && ReferenceEquals(ServerOpening, opening)) ShowOpening(opening = opening with { Copy = known });
            try
            {
                return await loading;
            }
            catch (OperationCanceledException) when (known is not null && opening.WantsCopy)
            {
                copy = true;
                return known;
            }
        }
    }

    private void ShowOpening(ServerOpening? now)
    {
        ServerOpening = now;
        ServerOpeningChanged?.Invoke();
    }

    /// <summary>Die Vorlage, die gerade vom Server geladen wird; null = keine.</summary>
    internal ServerOpening? ServerOpening { get; private set; }

    /// <summary><see cref="ServerOpening"/> hat sich geändert.</summary>
    internal event Action? ServerOpeningChanged;

    /// <summary>Kürzel der Seite, die das Hauptfenster zeigt; null ohne Fenster.</summary>
    internal string? CurrentPage { get; set; }

    /// <summary>
    /// Nach dem Öffnen vom Server zum Etikett wechseln – außer der Benutzer ist seit <paramref name="from"/> auf eine andere Seite
    /// gegangen: Dann sagt eine Meldung, wo es steht.
    /// </summary>
    internal void ShowOpened(string? from)
    {
        if (CurrentPage == from) RequestPage(OperatorRules.ShowsDesigner(OperatorMode) ? "designer" : "drucken");
        else if (CurrentPage != "designer") Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_Aside, DocumentName));
    }

    /// <summary>
    /// Öffnet den Pfad einer Arbeitsdatei (zuletzt verwendet, übergeben) über den Server; null, wenn der Pfad nicht dazugehört und
    /// wie jede Datei geöffnet wird.
    /// </summary>
    private async Task<bool?> OpenServerPathAsync(string path, bool newTab)
    {
        if (ServerDocuments.Find(path) is not { } document)
        {
            if (!ServerDocuments.IsInternal(path)) return null;
            UpdateSettings(s => s with { RecentFiles = s.RecentFiles.Where(p => !SettingsStore.PathComparer.Equals(p, path)).ToArray() });
            Report(NoticeKind.Warning, ServerStrings.Server_Open_Forgotten);
            return false;
        }
        await Server.LoadSignInAsync();
        if (ServerDocuments.IsCurrent(document)) return await OpenServerFileAsync(document.Id, newTab);
        // Abgemeldet, anderer Server oder andere Person: nur die Kopie auf diesem Computer
        if (newTab) return OpenInNewTab(document.WorkFile, OpenFile);
        return await ConfirmLeaveAsync() && OpenFile(document.WorkFile);
    }

    /// <summary>Nach dem Laden einer Arbeitsdatei: ihren Stand merken, damit ein anderes Fenster nicht unbemerkt überschrieben wird.</summary>
    /// <param name="full">Der geladene Pfad.</param>
    /// <param name="content">Die Bytes, aus denen der Reiter geladen ist – nicht die Datei von jetzt.</param>
    private void ServerFileLoaded(string full, byte[] content)
    {
        if (ServerDocuments.Find(full) is { } document) document.LoadedSha256 = ServerDocuments.Hash(content);
    }

    /// <summary>Lädt den Reiter von <paramref name="document"/> aus seiner Arbeitsdatei neu, auch wenn er gerade nicht der aktive ist.</summary>
    private bool ReloadServerTab(ServerDocument document)
    {
        if (Tabs.FirstOrDefault(t => ServerDocumentOf(t) == document) is not { } tab) return false;
        if (ReferenceEquals(tab, ActiveTab)) return OpenFile(document.WorkFile);
        try
        {
            tab.Document = LabelFile.Load(document.WorkFile, out var content);
            tab.IsDirty = false;
            ServerFileLoaded(document.WorkFile, content);
            // Der Designer behält je Reiter einen Rückgängig-Verlauf; der passt nicht mehr
            ClosedTab?.Invoke(tab);
            return true;
        }
        catch (LabelFileException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
    }

    // ================= Speichern =================

    /// <summary>Warum in diese Arbeitsdatei nicht gespeichert wird; null = darf.</summary>
    private string? ServerSaveRefusal(string full)
    {
        if (!ServerFiles.Contains(full) && !ServerDocuments.IsInternal(full)) return null;
        if (ServerDocuments.Find(full) is not { } document || document != CurrentServerDocument || !SettingsStore.PathComparer.Equals(full, document.WorkFile))
            return ServerStrings.Server_Save_Internal;
        if (_serverBusy.Contains(document)) return ServerStrings.Server_Lock_Busy;
        if (document is { IsLocalOnly: false, WasCheckedOut: false }) return string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Save_NotCheckedOut, document.ServerPath);
        return null;
    }

    /// <summary>
    /// Speichert das offene Dokument vom Server in seine Arbeitsdatei und beginnt, es zu übertragen. Als gespeichert gilt es erst
    /// danach (<see cref="ServerTransferAsync"/>). false, wenn schon das lokale Speichern nicht ging (mit Meldung).
    /// </summary>
    private bool SaveServerDocument(ServerDocument document, bool transfer = true)
    {
        var folder = Path.GetDirectoryName(document.WorkFile)!;
        try
        {
            var before = ProductionBefore(document.WorkFile);
            DataSources.RefreshEmbedded(Document);
            DatabasePaths.PrepareSave(Document, folder, folder);
            if (!ServerDocuments.Save(document, () => LabelFile.SaveServerFile(Document, document.WorkFile)))
            {
                Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Save_OtherWindow, document.ServerPath));
                return false;
            }
            IsDirty = false;
            Remember(document.WorkFile);
            ProductionSaved(document.WorkFile, before);
        }
        catch (Exception ex) when (ex is LabelFileException || FileProblems.IsExpected(ex))
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        DocumentChanged?.Invoke();
        if (transfer) _ = ServerTransferAsync(document);
        return true;
    }

    /// <summary>
    /// Überträgt den gespeicherten Stand und meldet das Ergebnis: auf dem Server gespeichert oder nur auf diesem Computer.
    /// Läuft schon eine Übertragung dieses Dokuments, wird auf eine gemeinsame gewartet.
    /// </summary>
    /// <returns>true = der Server hat den Stand.</returns>
    internal Task<bool> ServerTransferAsync(ServerDocument document, CancellationToken ct = default)
    {
        // Die laufende Übertragung prüft am Ende selbst, ob inzwischen wieder gespeichert wurde
        if (_serverTransfers.TryGetValue(document, out var running) && !running.IsCompleted) return running;
        return _serverTransfers[document] = Transfer();

        async Task<bool> Transfer()
        {
            bool done = await ServerDocuments.TransferAsync(document, ct);
            if (done) Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Save_Done, document.ServerPath));
            else Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Save_LocalOnly, document.ServerPath, document.Problem));
            return done;
        }
    }

    /// <summary>
    /// „Speichern unter“ aus einem Dokument vom Server: Bilder kommen in die Datei, Tabellen neben sie – die neue Datei darf nicht auf
    /// den internen Ordner zeigen, der später aufgeräumt wird. Vorhandene Dateien werden dabei nie überschrieben. Der zurückgegebene
    /// Schritt gilt für die gespeicherte Kopie und danach genauso für das offene Etikett; gelesen und kopiert wird dabei nur einmal.
    /// </summary>
    private static Action<LabelDocument> DetachFromServer(ServerDocument document, string newFolder)
    {
        var copies = new Dictionary<string, string>(SettingsStore.PathComparer);
        var read = new Dictionary<string, byte[]>(SettingsStore.PathComparer);
        return target => Detach(target, document, Copy, read);

        string Copy(string full)
        {
            if (copies.TryGetValue(full, out var known)) return known;
            var bytes = AtomicFile.ReadAllBytes(full);
            Directory.CreateDirectory(newFolder);
            for (int i = 1; ; i++)
            {
                var target = Path.Combine(newFolder, i == 1 ? Path.GetFileName(full) : $"{Path.GetFileNameWithoutExtension(full)} ({i}){Path.GetExtension(full)}");
                try
                {
                    using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(bytes);
                    return copies[full] = target;
                }
                catch (IOException) when (File.Exists(target))
                {
                    if (AtomicFile.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return copies[full] = target;
                }
            }
        }
    }

    /// <summary>
    /// Löst <paramref name="target"/> vom Ordner der Arbeitsdatei: Bilder daraus kommen in die Datei, für Tabellen bestimmt
    /// <paramref name="table"/> aus dem vollen Pfad den neuen. <paramref name="read"/> behält die gelesenen Bilder.
    /// </summary>
    private static void Detach(LabelDocument target, ServerDocument document, Func<string, string> table, Dictionary<string, byte[]>? read = null)
    {
        var oldFolder = Path.GetDirectoryName(document.WorkFile)!;

        byte[] Read(string image) => read is null ? AtomicFile.ReadAllBytes(image) : read.TryGetValue(image, out var known) ? known : read[image] = AtomicFile.ReadAllBytes(image);

        string? Inside(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var full = Path.GetFullPath(path, oldFolder);
                return ServerFiles.FolderOf(full) is { } folder && SettingsStore.PathComparer.Equals(folder, document.Folder) && File.Exists(full) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
        }

        foreach (var label in target.Labels ?? [])
        {
            if (label?.Setup?.Background is { } background && Inside(background.ImagePath) is { } image) LabelImages.Embed(target, background, Read(image), Path.GetFileName(image));
            foreach (var database in label?.Databases ?? [])
                if (Inside(database?.Connection?.FilePath) is { } file) database!.Connection!.FilePath = table(file);
        }
        foreach (var location in ItemTree.All(target).ToList())
        {
            if (location.Item is ImageItem item && Inside(ImagePathOf(item)) is { } image) LabelImages.Embed(target, item, Read(image), Path.GetFileName(image));
            else if (location.Item is TracingImageItem tracing && Inside(tracing.Path) is { } traced) tracing.Path = table(traced);
        }
    }

    /// <summary>Fester Pfad eines Bildobjekts; null bei eingebetteten Bildern und Pfaden mit Platzhaltern.</summary>
    private static string? ImagePathOf(ImageItem item)
    {
        if (!ImageSources.UsesPath(item) || string.IsNullOrWhiteSpace(item.Path)) return null;
        var parsed = Core.Data.Template.Parse(item.Path);
        return parsed.IsValid && !parsed.HasPlaceholders ? parsed.Render(Core.Data.ResolvedLabel.Empty.Values) : null;
    }

    /// <summary>Vor dem Schließen eines Reiters: Liegt sein gespeicherter Stand nur lokal, noch einmal übertragen oder bewusst liegen lassen.</summary>
    private async Task<bool> ConfirmLeaveServerAsync()
    {
        while (CurrentServerDocument is { IsLocalOnly: true } document)
        {
            if (_serverTransfers.TryGetValue(document, out var running) && !running.IsCompleted)
            {
                // Kurz auf die laufende Übertragung warten; danach darf der Benutzer entscheiden
                await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(5)));
                if (!document.IsLocalOnly) return true;
            }
            if (AskLocalOnly is null) return true;
            switch (await AskLocalOnly(document))
            {
                case LocalOnlyChoice.Retry:
                    await ServerTransferAsync(document);
                    break;
                case LocalOnlyChoice.Keep:
                    return true;
                default:
                    return false;
            }
        }
        return true;
    }

    // ================= Auschecken, Einchecken, Verwerfen =================

    /// <summary>
    /// Führt einen Vorgang am offenen Dokument vom Server aus; solange ist es im Designer gesperrt, und der Benutzer kann abbrechen
    /// (<see cref="CancelServerWork"/>). Ein Problem kommt als Meldung.
    /// </summary>
    private async Task<bool> ServerWorkAsync(Func<ServerDocument, CancellationToken, Task<bool>> work)
    {
        if (CurrentServerDocument is not { } document || !_serverBusy.Add(document)) return false;
        using var cancel = new CancellationTokenSource();
        _serverWork[document] = cancel;
        LibraryChanged?.Invoke();
        try
        {
            return await work(document, cancel.Token);
        }
        catch (ServerException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _serverWork.Remove(document);
            ServerChanged?.Invoke();
            // Der Server kann den Vorgang schon ausgeführt haben: nachsehen, aber nicht wieder lange warten
            using var brief = new CancellationTokenSource(CancelledRefresh);
            bool known = false;
            try { known = await ServerDocuments.RefreshAsync(document, brief.Token); }
            catch (OperationCanceledException) { /* bleibt offen */ }
            Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, known ? ServerStrings.Server_Work_Cancelled : ServerStrings.Server_Work_CancelledUnknown, document.ServerPath));
            return false;
        }
        finally
        {
            _serverWork.Remove(document);
            _serverBusy.Remove(document);
            NotifyServer();
            DocumentChanged?.Invoke();
        }
    }

    /// <summary>So lange wird nach „Abbrechen“ auf den Zustand vom Server gewartet (Tests: kürzer).</summary>
    internal TimeSpan CancelledRefresh { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Lässt sich der laufende Vorgang am offenen Dokument vom Server abbrechen?</summary>
    internal bool CanCancelServerWork => CurrentServerDocument is { } document && _serverWork.TryGetValue(document, out var work) && !work.IsCancellationRequested;

    /// <summary>Bricht den laufenden Vorgang am offenen Dokument vom Server ab. Was dort danach gilt, kommt als Meldung.</summary>
    internal void CancelServerWork()
    {
        if (CurrentServerDocument is { } document && _serverWork.TryGetValue(document, out var work)) work.Cancel();
    }

    /// <summary>
    /// „Auschecken und bearbeiten“: sperrt die Datei für andere und lädt ihren neuesten Stand. Eigene, noch nicht übertragene
    /// Änderungen (nach einer verlorenen Sperre) bleiben und werden übertragen, wenn niemand inzwischen etwas geändert hat.
    /// </summary>
    internal async Task<bool> CheckOutServerAsync()
    {
        // Ungespeichertes zuerst in die Arbeitsdatei: Dann ersetzt es kein Laden, und ein Konflikt fällt auf
        if (IsDirty && CurrentServerDocument is { } dirty && !SaveServerDocument(dirty, transfer: false)) return false;
        return await ServerWorkAsync(async (document, ct) =>
        {
            if (await ServerDocuments.CheckOutAsync(document, ct)) ReloadServerTab(document);
            if (document.IsLocalOnly && !await ServerTransferAsync(document, ct)) return false;
            Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_CheckedOut, document.ServerPath));
            return true;
        });
    }

    /// <summary>Speichert (falls nötig) und checkt das offene Dokument als neue Fassung ein. Bei einem Problem bleibt der Stand auf diesem Computer.</summary>
    internal async Task<bool> CheckInServerAsync(string? comment)
    {
        if (IsDirty && CurrentServerDocument is { } dirty && !SaveServerDocument(dirty, transfer: false)) return false;
        return await ServerWorkAsync(async (document, ct) =>
        {
            bool changed = await ServerDocuments.CheckInAsync(document, comment, ct);
            Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, changed ? ServerStrings.Server_CheckedIn : ServerStrings.Server_CheckedInUnchanged,
                document.ServerPath, document.Info.Revision));
            return true;
        });
    }

    /// <summary>Verwirft die eigenen Änderungen am offenen Dokument und gibt die Sperre frei (nur nach Rückfrage).</summary>
    internal Task<bool> DiscardServerAsync() => ServerWorkAsync(async (document, ct) =>
    {
        await ServerDocuments.DiscardAsync(document, ct);
        ReloadServerTab(document);
        Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Discarded, document.ServerPath));
        return true;
    });

    /// <summary>Lädt den Stand des Servers in den Reiter; ein eigener Stand geht verloren (nur nach Rückfrage oder ohne eigene Änderungen).</summary>
    internal Task<bool> LoadServerStateAsync() => ServerWorkAsync(async (document, ct) =>
    {
        await ServerDocuments.LoadServerStateAsync(document, ct);
        return ReloadServerTab(document);
    });

    /// <summary>Fragt den Server nach dem Zustand des offenen Dokuments (Sperre, neuere Fassung).</summary>
    internal async Task RefreshServerDocumentAsync()
    {
        if (CurrentServerDocument is not { } document) return;
        if (!await ServerDocuments.RefreshAsync(document) && Server.Problem is { } problem) Report(NoticeKind.Warning, problem);
    }

    /// <summary>
    /// Vergleicht den Stand des Servers mit dem eigenen (Vorher = Server, Nachher = hier); null mit Meldung, wenn es nicht geht.
    /// </summary>
    internal async Task<LabelComparison?> CompareWithServerAsync()
    {
        if (CurrentServerDocument is not { } document) return null;
        try
        {
            var content = await ServerDocuments.ServerContentAsync(document);
            var mine = LabelFile.DeserializeExact(LabelFile.Serialize(Document));
            var folder = Path.GetDirectoryName(document.WorkFile);
            return await Task.Run(() =>
            {
                var theirs = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(content.Bytes));
                LabelImages.SetBaseDirectory(theirs, folder);
                LabelImages.SetBaseDirectory(mine, folder);
                return LabelDiff.Compare(theirs, mine, Core.Data.SystemClock.Instance);
            });
        }
        catch (Exception ex) when (ex is ServerException or LabelFileException)
        {
            Report(NoticeKind.Error, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Bei einem Konflikt: speichert den eigenen Stand mit <paramref name="save"/> als neue Datei. Erst wenn das gelungen ist, geht die
    /// Arbeitsdatei auf den Stand des Servers zurück.
    /// </summary>
    internal async Task<bool> SaveConflictAsNewFileAsync(Func<Task<bool>> save)
    {
        if (CurrentServerDocument is not { } document) return false;
        // Am Reiter prüfen, nicht am aktiven Dokument: Während des Speichern-Dialogs kann ein anderer Reiter nach vorn kommen
        var tab = ActiveTab;
        // Und den Stand vorher merken: Nach dem Speichern zeigt der Reiter die neue Datei, und ein anderes Fenster kann hier weitergearbeitet haben
        var mine = document.LoadedSha256;
        if (!await save() || !Tabs.Contains(tab) || (ReferenceEquals(tab, ActiveTab) ? DocumentPath : tab.Path) is not { } saved || ServerDocuments.IsInternal(saved) || !File.Exists(saved)) return false;
        await ServerDocuments.AbandonAsync(document, mine);
        return true;
    }

    // ================= Sperre =================

    /// <summary>Darf das Dokument vom Server gerade bearbeitet werden? Ausgecheckt geht das auch ohne Verbindung.</summary>
    private EditLockReason ServerEditLock(ServerDocument document)
    {
        if (_serverBusy.Contains(document)) return EditLockReason.ServerBusy;
        bool otherServer = Server.Address?.AbsoluteUri != document.Info.Server;
        if (otherServer || (Server.User is not null && !ServerDocuments.IsCurrent(document))) return EditLockReason.ServerOther;
        if (document.IsCheckedOut) return EditLockReason.None;
        return document.Info.Lock is null ? EditLockReason.NotCheckedOut : EditLockReason.CheckedOutByOther;
    }
}
