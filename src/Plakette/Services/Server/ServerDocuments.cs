// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Setzerei.Client;
using FileLock = Plakette.Core.Settings.FileLock;

namespace Plakette.Services.Server;

/// <summary>
/// Dokumente vom Server: öffnen, auschecken, Zwischenstand übertragen, einchecken, verwerfen, Konflikte. Jedes Dokument hat
/// eine Arbeitsdatei auf diesem Computer (<see cref="ServerFiles"/>); der eigene Stand bleibt dort liegen, bis der Server ihn hat
/// oder der Benutzer ihn bewusst verwirft – auch über einen Neustart. Vor jedem Übertragen wird verglichen, ob der Server noch auf
/// dem Stand ist, den dieses Programm kennt; nichts wird still überschrieben. Mehrere Fenster teilen sich Arbeits- und Begleitdateien:
/// Jeder Vorgang hält eine Sperre zwischen den Prozessen und liest beides darunter neu; ersetzt oder gelöscht wird nur, was der Server
/// hat oder dieses Fenster selbst zeigt. Die Methoden dürfen aus dem Thread der Oberfläche aufgerufen werden und blockieren ihn nicht.
/// </summary>
internal sealed class ServerDocuments : IDisposable
{
    /// <summary>So viele Bilder und Tabellen lädt eine Vorlage höchstens mit.</summary>
    internal const int MaxReferences = 200;

    /// <summary>So viele Byte dürfen sie zusammen haben.</summary>
    internal const long MaxReferenceBytes = 256L * 1024 * 1024;

    private const string WorkingRevision = "working";

    private readonly ServerConnection _connection;
    private readonly string _root;
    private readonly ConcurrentDictionary<string, ServerDocument> _open = new(SettingsStore.PathComparer);
    private readonly string _window = Guid.NewGuid().ToString("N");
    // Ordner der Dokumente, die dieses Fenster benutzt, mit ihrer offen gehaltenen Kennzeichnung
    private readonly Dictionary<string, FileStream> _marks = new(SettingsStore.PathComparer);

    /// <summary>Dienst über <paramref name="connection"/> mit den Arbeitsdateien unter <paramref name="dataFolder"/>.</summary>
    public ServerDocuments(ServerConnection connection, string dataFolder)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        _connection = connection;
        _root = Path.Combine(Path.GetFullPath(dataFolder), ServerFiles.FolderName);
        ServerFiles.Register(dataFolder);
    }

    /// <summary>Gibt frei, was dieses Fenster offen hatte.</summary>
    public void Dispose() => KeepOpen([]);

    /// <summary>Ein Dokument hat sich geändert: übertragen, ausgecheckt, umbenannt, Konflikt … (beliebiger Thread).</summary>
    public event Action<ServerDocument>? Changed;

    // ================= Finden =================

    /// <summary>
    /// Das Dokument zur Arbeitsdatei <paramref name="path"/> (oder zu einem Bild daneben); null, wenn der Pfad nicht zu einem Server
    /// gehört. Billig genug für jede Anzeige.
    /// </summary>
    public ServerDocument? Find(string? path)
    {
        if (path is null || !IsInternal(path)) return null;
        if (_open.TryGetValue(path, out var known)) return known;
        if (ServerFiles.FolderOf(path) is not { } folder || ServerFiles.Read(folder) is not { } info) return null;
        return Register(folder, info);
    }

    /// <summary>Das Dokument zu einer eben gelesenen Begleitdatei; ein schon bekanntes übernimmt sie, wenn gerade nichts mit ihm geschieht.</summary>
    private ServerDocument Register(string folder, ServerFileInfo info)
    {
        var document = _open.GetOrAdd(ServerFiles.LocalFile(folder, info)!, _ =>
        {
            var fresh = new ServerDocument(folder, info);
            Look(fresh);
            return fresh;
        });
        if (ReferenceEquals(document.Info, info) || !document.Gate.Wait(0)) return document;
        try
        {
            document.Info = info;
            Look(document);
        }
        finally
        {
            document.Gate.Release();
        }
        return document;
    }

    /// <summary>
    /// Dokumente, deren Stand nur auf diesem Computer liegt (auch aus früheren Läufen), für den eingetragenen Server und die
    /// angemeldete Person sowie – mit <paramref name="all"/> – für jeden Server und jede Person.
    /// </summary>
    public Task<IReadOnlyList<ServerDocument>> PendingAsync(bool all = false) => Task.Run<IReadOnlyList<ServerDocument>>(() =>
        [.. Stored(all).Where(d => d.IsLocalOnly).OrderBy(d => d.ServerPath, StringComparer.CurrentCultureIgnoreCase)]);

    private List<ServerDocument> Stored(bool all)
    {
        var result = new List<ServerDocument>();
        try
        {
            if (!Directory.Exists(_root)) return result;
            var mine = _connection is { Address: { } server, User: { } user } ? Path.Combine(_root, AccountOf(server, UserKey(user))) : null;
            foreach (var account in Directory.EnumerateDirectories(_root))
                foreach (var folder in Directory.EnumerateDirectories(account))
                {
                    var info = ServerFiles.Read(folder);
                    if (info is null && SettingsStore.PathComparer.Equals(account, mine) && File.Exists(Path.Combine(folder, ServerFiles.InfoName))) info = Repair(folder);
                    if (info is not null && ServerFiles.FolderOf(ServerFiles.LocalFile(folder, info)) is not null && (all || IsCurrent(info))) result.Add(Register(folder, info));
                }
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: Arbeitsdateien des Servers nicht gelesen ({ex.GetType().Name})");
        }
        return result;
    }

    /// <summary>Die Kopie einer Datei auf diesem Computer (eingetragener Server, angemeldete Person); null, wenn es keine gibt.</summary>
    internal Task<ServerDocument?> CopyAsync(string fileId) => Task.Run(() => Stored(all: false).FirstOrDefault(d => d.Id == fileId && File.Exists(d.WorkFile)));

    /// <summary>Gehört das Dokument zum eingetragenen Server und zur angemeldeten Person?</summary>
    public bool IsCurrent(ServerDocument document) => IsCurrent(document.Info);

    private bool IsCurrent(ServerFileInfo info) =>
        _connection.Address?.AbsoluteUri == info.Server && _connection.User is { } user && UserKey(user) == info.UserId;

    private static string UserKey(PrincipalRef user) => user.Id is { Length: > 0 } id ? id : user.Name;

    /// <summary>Ordner der Datei: Kennung aus Server und Person, darunter die Kennung der Datei.</summary>
    internal string FolderFor(Uri server, string userId, string fileId)
    {
        var id = fileId.Length is > 0 and <= 64 && fileId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && ServerFiles.IsSafeName(fileId)
            ? fileId : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fileId)))[..32];
        return Path.Combine(_root, AccountOf(server, userId), id);
    }

    private static string AccountOf(Uri server, string userId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri + "\n" + userId)))[..32];

    /// <summary>
    /// Die Begleitdatei fehlt oder ist unlesbar, eine Arbeitsdatei liegt aber da: Welcher Stand auf dem Server liegt, ist dann nicht mehr
    /// bekannt. Schreibt eine neue, mit der er als eigener mit <see cref="ServerConflict.Unknown"/> gilt, bis er sich als der des Servers
    /// erweist oder der Benutzer entscheidet. null, wenn nichts zu retten ist.
    /// </summary>
    private ServerFileInfo? Repair(string folder, FileItem? detail = null)
    {
        try
        {
            using var others = FileLock.Acquire(folder, TimeSpan.FromSeconds(detail is null ? 1 : 30));
            if (ServerFiles.Read(folder) is { } intact) return intact;
            var files = Path.Combine(folder, ServerFiles.ContentName);
            if (!Directory.Exists(files)) return null;
            var file = detail is not null && ServerFiles.Inside(folder, LocalPathFor(detail)) is { } expected && File.Exists(expected) ? expected
                : Directory.EnumerateFiles(files, "*" + LabelFile.Extension, SearchOption.AllDirectories).MaxBy(File.GetLastWriteTimeUtc);
            if (file is null) return null;
            var path = Path.GetRelativePath(files, file).Replace('\\', '/');
            var info = new ServerFileInfo
            {
                Server = _connection.Address!.AbsoluteUri, UserId = UserKey(_connection.User!), UserName = ServerConnection.Clean(_connection.User!.Name), FileId = detail?.Id ?? Path.GetFileName(folder),
                Path = detail is null ? path : CleanPath(detail.Path), LocalPath = ServerFiles.ContentName + "/" + path, RevisionId = "", RevisionSha256 = "", TransferredSha256 = "",
                Conflict = nameof(ServerConflict.Unknown), CheckedAt = DateTimeOffset.UtcNow,
            };
            ServerFiles.Write(folder, info);
            Trace.TraceWarning("Plakette: Begleitdatei eines Dokuments vom Server war nicht lesbar und wurde neu angelegt");
            return info;
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: Begleitdatei eines Dokuments vom Server nicht lesbar ({ex.GetType().Name})");
            return null;
        }
    }

    // ================= Mehrere Fenster =================

    /// <summary>
    /// Dieses Fenster zeigt jetzt <paramref name="open"/> (und kein anderes Dokument vom Server mehr). Andere Fenster löschen deren
    /// Arbeitsdateien dann nicht.
    /// </summary>
    internal void KeepOpen(IReadOnlyCollection<ServerDocument> open)
    {
        lock (_marks)
        {
            foreach (var folder in _marks.Keys.Where(f => !open.Any(d => SettingsStore.PathComparer.Equals(d.Folder, f))).ToList()) Unmark(folder);
            foreach (var document in open) Mark(document.Folder);
        }
        foreach (var document in _open.Values)
            if (document.LoadedSha256 is not null && !open.Contains(document)) document.LoadedSha256 = null;
    }

    private void Mark(string folder)
    {
        lock (_marks)
        {
            if (_marks.ContainsKey(folder)) return;
            try { _marks[folder] = new FileStream($"{folder}.{_window}.open", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception ex) when (FileProblems.IsExpected(ex)) { Trace.TraceWarning($"Plakette: Arbeitsdatei nicht als offen gekennzeichnet ({ex.GetType().Name})"); }
        }
    }

    private void Unmark(string folder)
    {
        lock (_marks)
            if (_marks.Remove(folder, out var mark)) mark.Dispose();
    }

    /// <summary>Zeigt ein anderes Fenster ein Dokument in diesem Ordner? Eine Kennzeichnung, die niemand mehr offen hält, stammt aus einem abgebrochenen Lauf.</summary>
    private bool IsUsedElsewhere(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(folder)!, Path.GetFileName(folder) + ".*.open"))
        {
            if (Path.GetFileName(file).Contains(_window, StringComparison.Ordinal)) continue;
            try { new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose).Dispose(); }
            catch (FileNotFoundException) { /* gerade geschlossen */ }
            catch (Exception ex) when (FileProblems.IsExpected(ex)) { return true; }
        }
        return false;
    }

    /// <summary>
    /// Gleicht das Dokument mit Arbeits- und Begleitdatei ab, ohne den Server zu fragen: Hat ein anderes Fenster etwas geändert? Wirft nicht.
    /// Ein laufender Vorgang kann die Begleitdatei vor dieser Änderung gelesen haben, deshalb wartet es auf ihn – aber nur kurz, denn er kann
    /// an einem Server hängen, der nicht antwortet.
    /// </summary>
    internal Task LookAsync(ServerDocument document) => Task.Run(async () =>
    {
        if (!await document.Gate.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false)) return;
        try
        {
            var before = StateOf(document);
            using (WriteLock(document.Folder))
            {
                if (ServerFiles.Read(document.Folder) is { } info && info.LocalPath == document.Info.LocalPath) document.Info = info;
                Look(document);
            }
            if (before != StateOf(document)) Changed?.Invoke(document);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: Dokument vom Server nicht abgeglichen ({ex.GetType().Name})");
        }
        finally
        {
            document.Gate.Release();
        }
    });

    private static (string?, ServerSync, string?, string, ServerFileLock?) StateOf(ServerDocument document) =>
        (document.WorkSha256, document.Sync, document.Info.Conflict, document.Info.RevisionId, document.Info.Lock);

    private static ServerException OtherWindow(ServerDocument document) =>
        new(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Save_OtherWindow, document.ServerPath));

    /// <summary>Der Vorgang meint, was der Reiter zeigt: Liegt in der Arbeitsdatei inzwischen etwas anderes, geschieht nichts.</summary>
    private static void RequireShown(ServerDocument document)
    {
        if (document.IsOutdated) throw OtherWindow(document);
    }

    /// <summary>Sperre für das Ersetzen der Arbeitsdatei, zwischen allen Fenstern; nur für die Dauer von Prüfen und Schreiben.</summary>
    private static FileLock WriteLock(string folder) => FileLock.Acquire(folder + ".write", TimeSpan.FromSeconds(5));

    // ================= Öffnen =================

    /// <summary>
    /// Holt eine Vorlage in ihre Arbeitsdatei, mit Bildern und Tabellen daneben. Liegt dort noch ein eigener Stand, den der Server
    /// nicht hat, bleibt er und wird geöffnet (mit <see cref="ServerDocument.Conflict"/>, wenn der Server inzwischen weiter ist oder die
    /// Datei nicht mehr hat). Ist der Server nicht zu erreichen, kommt die vorhandene Arbeitsdatei.
    /// </summary>
    /// <param name="fileId">Kennung der Datei.</param>
    /// <param name="keepContent">true, wenn das Dokument in einem Reiter offen ist: nur den Zustand abgleichen, die Arbeitsdatei nicht ersetzen.</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="ServerException">Nicht geöffnet.</exception>
    public Task<ServerDocument> OpenAsync(string fileId, bool keepContent = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        return LocalAsync(async () =>
        {
            FileDetail detail;
            try
            {
                detail = await _connection.RunAsync((client, token) => client.Library.FileAsync(fileId, token), ct).ConfigureAwait(false);
            }
            catch (ServerException ex) when (ex.Problem is ServerProblem.Offline && Stored(all: false).FirstOrDefault(d => d.Id == fileId) is { } offline)
            {
                offline.Problem = ex.Message;
                return offline;
            }
            catch (ServerException ex) when (ex.Code == SetzereiErrors.NotFound && Stored(all: false).FirstOrDefault(d => d.Id == fileId && File.Exists(d.WorkFile)) is { } left)
            {
                // Auf dem Server gelöscht: Was er nicht hatte, gibt es nur noch hier und bleibt erreichbar
                await WithAsync(left, async () =>
                {
                    if (left.Conflict != ServerConflict.Gone) await CompareAsync(left, ct).ConfigureAwait(false);
                    if (left.IsLocalOnly) Mark(left.Folder);
                }, ct).ConfigureAwait(false);
                if (!left.IsLocalOnly) throw;
                return left;
            }
            if (!IsTemplate(detail)) throw new ServerException(ServerProblem.Refused, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_NotTemplate, ServerConnection.Clean(detail.Name)));
            var folder = FolderFor(_connection.Address!, UserKey(_connection.User!), detail.Id);
            PrivateFolder.Create(_root);
            if ((ServerFiles.Read(folder) ?? Repair(folder, detail)) is { } info)
            {
                var existing = Register(folder, info);
                bool renamed = false;
                await WithAsync(existing, async () =>
                {
                    // Von Hand gelöscht: nichts Eigenes mehr da
                    if (File.Exists(existing.WorkFile)) await AdoptAsync(existing, detail, ct).ConfigureAwait(false);
                    else if (keepContent) return;
                    if (keepContent || existing.IsLocalOnly) return;
                    // Auf dem Server umbenannt oder verschoben: Bilder daneben liegen relativ dazu, also neu anlegen – außer jemand benutzt den Ordner
                    renamed = existing.Info.LocalPath != LocalPathFor(detail) && !existing.IsCheckedOut && existing.LoadedSha256 is null && !IsUsedElsewhere(folder) && Remove(existing);
                    if (!renamed) await LoadAsync(existing, detail, discard: false, ct).ConfigureAwait(false);
                    Mark(folder);
                }, ct).ConfigureAwait(false);
                return renamed ? await OpenAsync(fileId, keepContent, ct).ConfigureAwait(false) : existing;
            }
            ServerDocument document;
            using (await AsyncFileLock.AcquireAsync(folder, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false))
            {
                if (ServerFiles.Read(folder) is null)
                {
                    var (fresh, missing) = await PlaceAsync(folder, detail, null, null, ct).ConfigureAwait(false);
                    document = Register(folder, fresh);
                    document.MissingReferences = missing;
                    Mark(folder);
                    Changed?.Invoke(document);
                    return document;
                }
            }
            // Ein anderes Fenster war schneller
            return await OpenAsync(fileId, keepContent, ct).ConfigureAwait(false);
        }, ct);
    }

    private static bool IsTemplate(FileItem file) => file.Kind == LibraryFileKind.Template || file.Name.EndsWith(LabelFile.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gleicht den Zustand mit dem Server ab (Sperre, Name, neuere Fassung), ohne den Inhalt zu ändern. Ist der Server nicht zu
    /// erreichen, bleibt alles, wie es ist.
    /// </summary>
    /// <returns>true, wenn der Server geantwortet hat.</returns>
    public async Task<bool> RefreshAsync(ServerDocument document, CancellationToken ct = default)
    {
        try
        {
            await WithAsync(document, async () => _ = await CompareAsync(document, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            return true;
        }
        catch (ServerException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lädt, was der Server jetzt hat (neueste lesbare Fassung, bei eigener Sperre den Zwischenstand), und ersetzt damit die
    /// Arbeitsdatei. Ein eigener, nicht übertragener Stand geht dabei verloren – nur nach Rückfrage oder wenn er anderswo gesichert ist,
    /// und nur der, den dieses Fenster zeigt: Den eines anderen Fensters hat hier niemand gesehen.
    /// </summary>
    /// <exception cref="ServerException">Nicht geladen; die Arbeitsdatei bleibt.</exception>
    public Task LoadServerStateAsync(ServerDocument document, CancellationToken ct = default) => WithAsync(document, async () =>
    {
        var detail = await _connection.RunAsync((client, token) => client.Library.FileAsync(document.Id, token), ct).ConfigureAwait(false);
        await LoadAsync(document, detail, discard: true, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>Der Inhalt, den der Server jetzt hat (neueste lesbare Fassung, bei eigener Sperre der Zwischenstand) – zum Vergleichen.</summary>
    /// <exception cref="ServerException">Nicht geladen.</exception>
    public Task<FileContent> ServerContentAsync(ServerDocument document, CancellationToken ct = default) => _connection.RunAsync(async (client, token) =>
    {
        var detail = await client.Library.FileAsync(document.Id, token).ConfigureAwait(false);
        return (await client.Library.DownloadAsync(detail.Id, Wanted(detail), ct: token).ConfigureAwait(false))!;
    }, ct);

    private static string? Wanted(FileItem detail) => detail.CheckedOut is { Mine: true, SavedAt: not null } ? WorkingRevision : null;

    private async Task LoadAsync(ServerDocument document, FileDetail detail, bool discard, CancellationToken ct)
    {
        if (document.IsLocalOnly && (!discard || document.IsOutdated)) throw OtherWindow(document);
        var (info, missing) = await PlaceAsync(document.Folder, detail, document.Info, document.WorkSha256, ct).ConfigureAwait(false);
        document.Info = info;
        document.MissingReferences = missing;
        document.Problem = null;
        Look(document);
        Changed?.Invoke(document);
    }

    // ================= Auschecken und übertragen =================

    /// <summary>
    /// Checkt die Datei aus und lädt ihren neuesten Stand, wenn er sich seit dem Öffnen geändert hat. Ein eigener, nicht
    /// übertragener Stand bleibt liegen und wird übertragen, wenn das ohne Konflikt geht.
    /// </summary>
    /// <returns>true, wenn die Arbeitsdatei jetzt etwas anderes enthält als vorher bzw. als der Reiter zeigt (neu laden).</returns>
    /// <exception cref="ServerException">Nicht ausgecheckt, z. B. weil es jemand anderes schon getan hat.</exception>
    public Task<bool> CheckOutAsync(ServerDocument document, CancellationToken ct = default) => WithAsync(document, async () =>
    {
        RequireCurrent(document);
        FileDetail detail;
        try
        {
            detail = await _connection.RunAsync((client, token) => client.Library.CheckOutAsync(document.Id, token), ct).ConfigureAwait(false);
        }
        catch (ServerException ex) when (ex.Problem == ServerProblem.Refused)
        {
            await TryCompareAsync(document, ct).ConfigureAwait(false);
            throw;
        }
        var before = document.LoadedSha256 ?? document.WorkSha256;
        await AdoptAsync(document, detail, ct).ConfigureAwait(false);
        if (!document.IsLocalOnly) await LoadAsync(document, detail, discard: false, ct).ConfigureAwait(false);
        return document.WorkSha256 != before;
    }, ct);

    /// <summary>
    /// Speichert mit <paramref name="write"/> in die Arbeitsdatei, wenn sie noch enthält, was der Reiter zuletzt geladen oder gespeichert
    /// hat; sonst false, und nichts ist geschrieben. Synchron und ohne Netz.
    /// </summary>
    /// <exception cref="IOException">Nicht geschrieben.</exception>
    /// <exception cref="UnauthorizedAccessException">Keine Rechte.</exception>
    internal bool Save(ServerDocument document, Func<byte[]> write)
    {
        lock (document.Saving)
        {
            using var others = WriteLock(document.Folder);
            var info = ServerFiles.Read(document.Folder);
            var now = HashOf(document.WorkFile);
            if (info is not null && info.LocalPath != document.Info.LocalPath || document.LoadedSha256 is { } loaded && now is not null && now != loaded)
            {
                document.Seen(now);
                Changed?.Invoke(document);
                return false;
            }
            var bytes = write();
            // Fehlt die Begleitdatei, fände den Stand nach einem Neustart niemand mehr
            if (info is null) ServerFiles.Write(document.Folder, document.Info);
            MarkSaved(document, bytes);
            return true;
        }
    }

    /// <summary>
    /// Die App hat die Arbeitsdatei gespeichert: Ab jetzt liegt der Stand nur lokal, bis <see cref="TransferAsync"/> ihn überträgt.
    /// Synchron und ohne Netz.
    /// </summary>
    internal void MarkSaved(ServerDocument document, byte[] content)
    {
        lock (document.Saving)
        {
            document.LoadedSha256 = Hash(content);
            document.Seen(document.LoadedSha256);
        }
        document.Problem = null;
        Changed?.Invoke(document);
    }

    /// <summary>
    /// Überträgt den gespeicherten Stand als Zwischenstand auf den Server (andere sehen ihn nicht). Wirft nicht: Bei einem Problem
    /// bleibt der Stand lokal, <see cref="ServerDocument.Problem"/> und <see cref="ServerDocument.Conflict"/> sagen warum.
    /// </summary>
    /// <returns>true = der Server hat den Stand.</returns>
    public async Task<bool> TransferAsync(ServerDocument document, CancellationToken ct = default)
    {
        try
        {
            await WithAsync(document, () => TransferCoreAsync(document, ct), ct).ConfigureAwait(false);
        }
        catch (ServerException ex)
        {
            Problem(document, ex.Message);
        }
        catch (OperationCanceledException)
        {
            Problem(document, ServerStrings.Server_Sync_Cancelled);
            throw;
        }
        return document is { IsLocalOnly: false, Conflict: ServerConflict.None, IsOutdated: false };
    }

    private void Problem(ServerDocument document, string message)
    {
        Look(document);
        document.Problem = document.IsLocalOnly || document.IsOutdated || document.Conflict != ServerConflict.None ? message : null;
        Changed?.Invoke(document);
    }

    private async Task TransferCoreAsync(ServerDocument document, CancellationToken ct)
    {
        // Während des Übertragens kann schon wieder gespeichert werden: dann gleich noch einmal
        for (int i = 0; i < 5; i++)
        {
            byte[] bytes;
            string hash;
            lock (document.Saving)
            {
                bytes = ReadWorkFile(document);
                document.Seen(hash = Hash(bytes));
            }
            // Nie den Stand eines anderen Fensters als den eigenen melden
            RequireShown(document);
            if (hash == document.Info.TransferredSha256 && document.Conflict == ServerConflict.None)
            {
                document.Problem = null;
                Changed?.Invoke(document);
                return;
            }
            RequireCurrent(document);
            document.Sync = ServerSync.Transferring;
            Changed?.Invoke(document);
            var detail = await CompareAsync(document, ct).ConfigureAwait(false);
            if (document.Conflict != ServerConflict.None || detail is null) throw new ServerException(ServerProblem.Refused, ConflictText(document));
            if (hash == document.Info.TransferredSha256) continue; // eine verlorene Antwort: Der Server hatte ihn schon
            try
            {
                detail = await _connection.RunAsync((client, token) => client.Library.SaveWorkingCopyAsync(document.Id, bytes, token), ct).ConfigureAwait(false);
            }
            catch (ServerException ex) when (ex.Code is SetzereiErrors.NotCheckedOut or SetzereiErrors.CheckedOut or SetzereiErrors.NotFound)
            {
                await CompareAsync(document, ct).ConfigureAwait(false);
                if (document.Conflict == ServerConflict.None) throw;
                throw new ServerException(ServerProblem.Refused, ConflictText(document), ex);
            }
            await StoreAsync(document, detail, hash, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Überträgt alles, was für diese Person nur lokal liegt (nach einer Unterbrechung); Konflikte bleiben stehen.</summary>
    /// <returns>Zahl der Dokumente, die weiter nur lokal liegen.</returns>
    public async Task<int> TransferPendingAsync(CancellationToken ct = default)
    {
        int left = 0;
        foreach (var document in await PendingAsync().ConfigureAwait(false))
            if (!await TransferAsync(document, ct).ConfigureAwait(false)) left++;
        return left;
    }

    /// <summary>
    /// Nach <see cref="ServerConflict.LockLost"/>: wieder auschecken und den eigenen Stand übertragen. Hat inzwischen jemand eine neue
    /// Fassung gespeichert, wird daraus ein Konflikt mit <see cref="ServerConflict.NewRevision"/> – überschrieben wird nichts.
    /// </summary>
    /// <returns>true = der Server hat den Stand.</returns>
    /// <exception cref="ServerException">Nicht ausgecheckt.</exception>
    public async Task<bool> CheckOutAgainAsync(ServerDocument document, CancellationToken ct = default)
    {
        await CheckOutAsync(document, ct).ConfigureAwait(false);
        return await TransferAsync(document, ct).ConfigureAwait(false);
    }

    // ================= Einchecken und verwerfen =================

    /// <summary>Checkt den gespeicherten Stand als neue Fassung ein und gibt die Sperre frei.</summary>
    /// <param name="document">Dokument; der Reiter muss vorher gespeichert sein.</param>
    /// <param name="comment">Kommentar; Pflicht, wenn <see cref="ServerConnection.CommentRequired"/>.</param>
    /// <param name="ct">Abbruch.</param>
    /// <returns>true = neue Fassung, false = der Inhalt war unverändert.</returns>
    /// <exception cref="ServerException">Nicht eingecheckt; der eigene Stand bleibt auf diesem Computer.</exception>
    public async Task<bool> CheckInAsync(ServerDocument document, string? comment, CancellationToken ct = default)
    {
        try
        {
            return await WithAsync(document, () => CheckInCoreAsync(document, comment, ct), ct).ConfigureAwait(false);
        }
        catch (ServerException ex)
        {
            Problem(document, ex.Message);
            throw;
        }
    }

    private async Task<bool> CheckInCoreAsync(ServerDocument document, string? comment, CancellationToken ct)
    {
        RequireCurrent(document);
        RequireShown(document);
        var bytes = ReadWorkFile(document);
        var hash = Hash(bytes);
        var detail = await CompareAsync(document, ct).ConfigureAwait(false);
        if (document.Conflict != ServerConflict.None || detail is null) throw new ServerException(ServerProblem.Refused, ConflictText(document));
        SaveResult result;
        try
        {
            result = await _connection.RunAsync((client, token) => client.Library.CheckInAsync(document.Id, bytes, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), token), ct).ConfigureAwait(false);
        }
        catch (ServerException ex) when (ex.Problem == ServerProblem.Offline)
        {
            // Die Antwort kann verloren gegangen sein: nachsehen, ob der Stand schon als Fassung liegt
            if (await TryCompareAsync(document, ct).ConfigureAwait(false) && document.Info.Lock is null && document.Info.RevisionSha256 == hash) return true;
            throw;
        }
        await StoreAsync(document, result.File, hash, ct).ConfigureAwait(false);
        return result.Result != "unchanged";
    }

    /// <summary>
    /// Verwirft die eigenen Änderungen: gibt die Sperre frei, löscht den Zwischenstand auf dem Server und lädt die neueste Fassung.
    /// Nur nach Rückfrage.
    /// </summary>
    /// <exception cref="ServerException">Nicht verworfen.</exception>
    public Task DiscardAsync(ServerDocument document, CancellationToken ct = default) => WithAsync(document, async () =>
    {
        RequireCurrent(document);
        RequireShown(document);
        FileDetail detail;
        try
        {
            detail = await _connection.RunAsync((client, token) => client.Library.DiscardAsync(document.Id, token), ct).ConfigureAwait(false);
        }
        catch (ServerException ex) when (ex.Code == SetzereiErrors.NotCheckedOut)
        {
            // Die Sperre war schon weg; verwerfen wollte der Benutzer trotzdem
            detail = await _connection.RunAsync((client, token) => client.Library.FileAsync(document.Id, token), ct).ConfigureAwait(false);
        }
        await LoadAsync(document, detail, discard: true, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>
    /// Löscht Arbeitsdateien, die nichts Eigenes enthalten (übertragen, nicht ausgecheckt), außer denen in <paramref name="keep"/>
    /// (offene Reiter) und denen, die ein anderes Fenster zeigt. Mit <paramref name="unusedFor"/> nur solche, die so lange nicht benutzt wurden.
    /// </summary>
    public Task CleanAsync(IReadOnlyCollection<string> keep, TimeSpan? unusedFor = null) => Task.Run(() =>
    {
        foreach (var document in Stored(all: true))
        {
            if (keep.Contains(document.WorkFile, SettingsStore.PathComparer) || !document.Gate.Wait(0)) continue;
            try
            {
                using var others = FileLock.Acquire(document.Folder, TimeSpan.FromSeconds(1));
                // Was hier im Speicher steht, kann ein anderes Fenster längst geändert haben
                if (ServerFiles.Read(document.Folder) is not { } info || info.LocalPath != document.Info.LocalPath) continue;
                document.Info = info;
                Look(document);
                if (document.IsLocalOnly || document.IsCheckedOut || unusedFor is { } age && DateTimeOffset.UtcNow - info.CheckedAt < age || IsUsedElsewhere(document.Folder)) continue;
                Remove(document);
            }
            catch (Exception ex) when (FileProblems.IsExpected(ex))
            {
                Trace.TraceWarning($"Plakette: Arbeitsdatei nicht aufgeräumt ({ex.GetType().Name})");
            }
            finally
            {
                document.Gate.Release();
            }
        }
    });

    /// <summary>
    /// Gibt den eigenen Stand auf diesem Computer auf und löscht die Arbeitsdatei – nur, wenn er anderswo gesichert ist oder der
    /// Benutzer ihn bewusst verwirft. Liegt dort inzwischen der Stand eines anderen Fensters, oder zeigt ein anderes Fenster das Dokument,
    /// bleibt alles. Auf dem Server ändert sich nichts.
    /// </summary>
    /// <param name="document">Das Dokument.</param>
    /// <param name="abandoned">Prüfwert des Stands, den der Benutzer aufgibt. Nur ihn; der Reiter kann inzwischen etwas anderes zeigen.</param>
    public Task AbandonAsync(ServerDocument document, string? abandoned) => WithAsync(document, () =>
    {
        if ((document.WorkSha256 is null || document.WorkSha256 == abandoned) && !IsUsedElsewhere(document.Folder)) Remove(document);
        Changed?.Invoke(document);
        return Task.CompletedTask;
    }, CancellationToken.None);

    /// <summary>
    /// Löscht eine Arbeitsdatei; der Aufrufer hält die Sperren und hat darunter geprüft, dass sie nichts Eigenes enthält. false, wenn es nicht geht.
    /// </summary>
    private bool Remove(ServerDocument document)
    {
        var info = Path.Combine(document.Folder, ServerFiles.InfoName);
        try
        {
            // Erst die Begleitdatei: Bricht das Löschen ab, gilt der Rest nicht mehr als Arbeitsdatei
            File.Delete(info);
            Directory.Delete(document.Folder, recursive: true);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            Trace.TraceWarning($"Plakette: Arbeitsdatei nicht gelöscht ({ex.GetType().Name})");
            if (File.Exists(info)) return false;
        }
        _open.TryRemove(document.WorkFile, out _);
        Unmark(document.Folder);
        document.Info = document.Info with { Conflict = null, NewerRevision = null };
        document.LoadedSha256 = null;
        document.Problem = null;
        document.Seen(null);
        return true;
    }

    /// <summary>Liegt der Pfad im Ordner der Arbeitsdateien (auch wenn es die Datei nicht mehr gibt)? Solche Pfade nie anzeigen.</summary>
    public bool IsInternal(string path) => path.StartsWith(_root + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // ================= Abgleich =================

    /// <summary>Der eigene Stand gehört zu einem anderen Server oder einer anderen Person: nichts übertragen.</summary>
    private void RequireCurrent(ServerDocument document)
    {
        if (!_connection.IsConfigured) throw new ServerException(ServerProblem.NotConfigured, ServerStrings.Server_Error_NotConfigured);
        if (_connection.Address!.AbsoluteUri != document.Info.Server)
            throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_OtherServer, new Uri(document.Info.Server).Authority));
        if (_connection.User is { } user && UserKey(user) != document.Info.UserId)
            throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_OtherUser, document.Info.UserName));
    }

    private async Task<bool> TryCompareAsync(ServerDocument document, CancellationToken ct)
    {
        try
        {
            await CompareAsync(document, ct).ConfigureAwait(false);
            return true;
        }
        catch (ServerException)
        {
            return false;
        }
    }

    /// <summary>Fragt den Server nach dem Zustand und übernimmt ihn; null, wenn es die Datei nicht mehr gibt (dann mit Konflikt).</summary>
    private async Task<FileDetail?> CompareAsync(ServerDocument document, CancellationToken ct)
    {
        RequireCurrent(document);
        FileDetail detail;
        try
        {
            detail = await _connection.RunAsync((client, token) => client.Library.FileAsync(document.Id, token), ct).ConfigureAwait(false);
        }
        catch (ServerException ex) when (ex.Code == SetzereiErrors.NotFound)
        {
            var info = document.Info;
            // Ein übertragener Zwischenstand ist mit der Datei weg: Was von der Fassung abweicht, gibt es nur noch hier
            var left = Hash(ReadWorkFile(document)) is var local && local == info.TransferredSha256 && local != info.RevisionSha256 ? info.RevisionSha256 : info.TransferredSha256;
            Apply(document, info with
            {
                Lock = null, CanCheckOut = false, CheckOutProblem = ConflictText(ServerConflict.Gone, document), CheckedAt = DateTimeOffset.UtcNow, TransferredSha256 = left,
                Conflict = nameof(ServerConflict.Gone), NewerRevision = null,
            });
            Changed?.Invoke(document);
            return null;
        }
        RequireCurrent(document); // erst nach der ersten Verbindung ist die Person sicher bekannt
        await AdoptAsync(document, detail, ct).ConfigureAwait(false);
        return detail;
    }

    /// <summary>
    /// Übernimmt Sperre, Name und Fassung aus der Antwort und stellt fest, ob der eigene Stand noch dazu passt. Der Inhalt der
    /// Arbeitsdatei bleibt unberührt.
    /// </summary>
    private async Task AdoptAsync(ServerDocument document, FileDetail detail, CancellationToken ct)
    {
        var known = document.Info;
        var local = Hash(ReadWorkFile(document));
        var held = detail.CheckedOut is { Mine: true };
        var savedAt = held ? detail.CheckedOut!.SavedAt : null;
        bool sameRevision = detail.RevisionId == known.RevisionId || detail.ContentSha256 == known.RevisionSha256;
        // Zurückgefallen: ein kleinerer Zähler, ein älterer Zwischenstand zu derselben Sperre oder dieselbe Nummer für eine andere Fassung
        bool behind = document.Conflict == ServerConflict.Behind || detail.Version < known.Version
            || known.Lock is { Mine: true, SavedAt: { } before } && held && detail.CheckedOut!.Since == known.Lock.Since && (savedAt is null || savedAt < before)
            || !sameRevision && detail.Revision == known.Revision
                // Schon beim letzten Abgleich als neuere erkannt, oder der Zähler ist seither gestiegen
                && !((known.NewerRevision == detail.Revision || detail.Version > known.Version) && await ReplacesRevisionsAsync(detail, ct).ConfigureAwait(false));

        // Was hat der Server jetzt? Ohne eigene Sperre gibt es keinen Zwischenstand mehr – ein früher übertragener ist dann weg.
        var now = detail.ContentSha256;
        if (savedAt is not null)
        {
            // Einen Zwischenstand, den dieses Programm nicht kennt: der eigene mit verlorener Antwort oder von einem anderen Computer?
            now = savedAt == known.Lock?.SavedAt && !behind && document.Conflict != ServerConflict.Unknown ? known.TransferredSha256
                : (await _connection.RunAsync((client, token) => client.Library.DownloadAsync(detail.Id, WorkingRevision, ct: token), ct).ConfigureAwait(false))!.Sha256;
        }
        bool elsewhere = false;
        string transferred;
        if (local == now)
        {
            transferred = now; // auch eingecheckt oder übertragen, und die Antwort ging verloren
            behind = false;
        }
        else if (behind) transferred = now;
        else if (savedAt is not null)
        {
            transferred = known.TransferredSha256;
            elsewhere = now != transferred;
        }
        else transferred = known.RevisionSha256;
        bool pending = local != transferred;
        var conflict = behind ? ServerConflict.Behind
            : elsewhere ? ServerConflict.SavedElsewhere // auch ohne eigene Änderung: Übertragen oder Einchecken ersetzte ihn sonst
            : !pending ? ServerConflict.None
            : document.Conflict == ServerConflict.Unknown ? ServerConflict.Unknown
            : !sameRevision ? ServerConflict.NewRevision
            : !held ? ServerConflict.LockLost : ServerConflict.None;

        // Die Arbeitsdatei beruht weiter auf der alten Fassung, solange deren Inhalt nicht derselbe ist
        bool based = !behind && conflict != ServerConflict.Unknown && (sameRevision || detail.ContentSha256 == local);
        var info = await DescribeAsync(known, detail, ct).ConfigureAwait(false) with
        {
            RevisionId = based ? detail.RevisionId : known.RevisionId, Revision = based ? detail.Revision : known.Revision,
            RevisionSha256 = based ? detail.ContentSha256 : known.RevisionSha256, TransferredSha256 = transferred,
            Conflict = conflict == ServerConflict.None ? null : conflict.ToString(),
            NewerRevision = based || behind || elsewhere || conflict == ServerConflict.Unknown ? null : detail.Revision,
        };
        // Der fremde Zwischenstand bleibt unbekannt, damit er vor dem nächsten Übertragen wieder auffällt
        if (elsewhere || behind) info = info with { Lock = info.Lock is null ? null : info.Lock with { SavedAt = known.Lock?.SavedAt } };
        if (behind) info = info with { Version = known.Version };
        bool transferring = document.Sync == ServerSync.Transferring;
        Apply(document, info);
        if (transferring && document.IsLocalOnly) document.Sync = ServerSync.Transferring;
        document.Problem = conflict != ServerConflict.None ? ConflictText(document) : pending ? document.Problem : null;
        Changed?.Invoke(document);
    }

    /// <summary>
    /// Kann die neueste Fassung eine frühere unter deren Nummer ersetzt haben? Das tut der Server ohne Versionierung und beim wiederholten
    /// Speichern über das Netzlaufwerk; sonst ist jede Nummer einmalig.
    /// </summary>
    private async Task<bool> ReplacesRevisionsAsync(FileDetail detail, CancellationToken ct)
    {
        if (_connection.Info is { Library.Versioning: false }) return true;
        var revisions = await _connection.RunAsync((client, token) => client.Library.RevisionsAsync(detail.Id, token), ct).ConfigureAwait(false);
        return revisions.FirstOrDefault(r => r.Id == detail.RevisionId) is { Origin: RevisionOrigin.Saved };
    }

    /// <summary>Nach einem Übertragen oder Einchecken: Der Server hat jetzt <paramref name="hash"/>.</summary>
    private async Task StoreAsync(ServerDocument document, FileDetail detail, string hash, CancellationToken ct)
    {
        var info = await DescribeAsync(document.Info, detail, ct).ConfigureAwait(false) with
        {
            RevisionId = detail.RevisionId, Revision = detail.Revision, RevisionSha256 = detail.ContentSha256, TransferredSha256 = hash, Conflict = null, NewerRevision = null,
        };
        Apply(document, info);
        Changed?.Invoke(document);
    }

    /// <summary>Angaben der Begleitdatei aus der Antwort des Servers; Fassung und Prüfwerte setzt der Aufrufer.</summary>
    private async Task<ServerFileInfo> DescribeAsync(ServerFileInfo known, FileDetail detail, CancellationToken ct)
    {
        string? problem = null;
        bool can = detail.Can("checkOut");
        if (!can && detail.CheckedOut is null && detail.Actions.TryGetValue("checkOut", out var reason) && reason is not null)
        {
            try { problem = ServerConnection.Clean(await _connection.RunAsync((client, token) => client.DescribeAsync(reason, token), ct).ConfigureAwait(false)); }
            catch (ServerException) { /* der Satz ist nur eine Erklärung */ }
        }
        return known with
        {
            UserName = ServerConnection.Clean(_connection.User?.Name), Path = CleanPath(detail.Path), Version = detail.Version, CanCheckOut = can, CheckOutProblem = problem,
            Lock = detail.CheckedOut is { } held ? new ServerFileLock(held.Mine, ServerConnection.Clean(held.By?.Name), held.Since, held.SavedAt) : null,
            PublishedRevision = detail.PublishedRevision, CheckedAt = DateTimeOffset.UtcNow,
        };
    }

    private static string CleanPath(string path)
    {
        var clean = ServerConnection.Clean(path.Replace('\\', '/').Trim('/'));
        return clean.Length == 0 ? "?" : clean;
    }

    /// <summary>Bestimmt aus Arbeitsdatei und Begleitdatei, ob der Stand übertragen ist und ob der Reiter ihn zeigt.</summary>
    private static void Look(ServerDocument document)
    {
        lock (document.Saving)
        {
            try { document.Seen(HashOf(document.WorkFile)); }
            catch (Exception ex) when (FileProblems.IsExpected(ex))
            {
                // Gerade nicht lesbar: Es bleibt beim letzten Wissen; ohne solches gilt der Inhalt als eigener, damit ihn niemand löscht
                if (document.WorkSha256 is null) document.Seen("?");
            }
        }
    }

    private static string? HashOf(string file)
    {
        try { return File.Exists(file) ? Hash(AtomicFile.ReadAllBytes(file)) : null; }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void Apply(ServerDocument document, ServerFileInfo info)
    {
        ServerFiles.Write(document.Folder, info);
        document.Info = info;
        Look(document);
    }

    internal static string ConflictText(ServerDocument document) => ConflictText(document.Conflict, document);

    private static string ConflictText(ServerConflict conflict, ServerDocument document) => string.Format(CultureInfo.CurrentCulture, conflict switch
    {
        ServerConflict.LockLost => ServerStrings.Server_Conflict_LockLost,
        ServerConflict.NewRevision => ServerStrings.Server_Conflict_NewRevision,
        ServerConflict.SavedElsewhere => ServerStrings.Server_Conflict_SavedElsewhere,
        ServerConflict.Gone => ServerStrings.Server_Conflict_Gone,
        ServerConflict.Behind => ServerStrings.Server_Conflict_Behind,
        ServerConflict.Unknown => ServerStrings.Server_Conflict_Unknown,
        _ => "{0}",
    }, document.ServerPath);

    // ================= Laden in den Arbeitsordner =================

    /// <summary>
    /// Lädt Vorlage, Bilder und Tabellen in den Ordner: erst alles vom Server, dann die Dateien, zuletzt die Begleitdatei – ein
    /// Abbruch hinterlässt so höchstens einen Stand, der beim nächsten Abgleich als der des Servers erkannt wird. Ersetzt wird nur die
    /// Arbeitsdatei mit dem Prüfwert <paramref name="replaced"/>: Während des Ladens kann ein anderes Fenster gespeichert haben.
    /// </summary>
    private async Task<(ServerFileInfo Info, IReadOnlyList<string> Missing)> PlaceAsync(string folder, FileDetail detail, ServerFileInfo? known, string? replaced, CancellationToken ct)
    {
        if (detail.Size > ServerMessageHandler.MaxResponseBytes) throw TooLarge(detail.Name);
        var wanted = Wanted(detail);
        var (content, references) = await _connection.RunAsync(async (client, token) =>
        {
            var file = (await client.Library.DownloadAsync(detail.Id, wanted, ct: token).ConfigureAwait(false))!;
            return (file, await client.Library.ReferencesAsync(detail.Id, wanted, token).ConfigureAwait(false));
        }, ct).ConfigureAwait(false);

        var files = Path.Combine(folder, ServerFiles.ContentName);
        var local = known?.LocalPath ?? LocalPathFor(detail);
        var workFile = ServerFiles.Inside(folder, local) ?? throw new ServerException(ServerProblem.Refused, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_BadPath, ServerConnection.Clean(detail.Path)));
        var (loaded, missing) = await LoadReferencesAsync(files, workFile, references, known, ct).ConfigureAwait(false);

        var info = await DescribeAsync(known ?? new ServerFileInfo
        {
            Server = _connection.Address!.AbsoluteUri, UserId = UserKey(_connection.User!), FileId = detail.Id, Path = detail.Path, LocalPath = local,
            RevisionId = detail.RevisionId, RevisionSha256 = detail.ContentSha256, TransferredSha256 = content.Sha256,
        }, detail, ct).ConfigureAwait(false) with
        {
            LocalPath = local, RevisionId = detail.RevisionId, Revision = detail.Revision, RevisionSha256 = detail.ContentSha256,
            TransferredSha256 = content.Sha256, References = loaded, Conflict = null, NewerRevision = null,
        };
        using (WriteLock(folder))
        {
            if (known is not null && HashOf(workFile) is { } now && now != replaced && now != content.Sha256)
                throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Save_OtherWindow, info.Path));
            AtomicFile.Write(workFile, content.Bytes, ownerOnly: true);
            ServerFiles.Write(folder, info);
        }
        return (info, missing);
    }

    /// <summary>
    /// Bilder und Tabellen relativ zur Vorlage. Verweise, die den Ordner verließen, absolute Pfade und zu Großes werden nicht geladen;
    /// ihre Namen kommen zurück.
    /// </summary>
    private async Task<(IReadOnlyList<ServerFileReference> Loaded, IReadOnlyList<string> Missing)> LoadReferencesAsync(
        string files, string workFile, IReadOnlyList<TemplateReference> references, ServerFileInfo? known, CancellationToken ct)
    {
        var loaded = new List<ServerFileReference>();
        var missing = new List<string>();
        long left = MaxReferenceBytes;
        var wanted = references.Where(r => r.Kind == "file" && r.Name.Length > 0).DistinctBy(r => r.Name, StringComparer.Ordinal).ToList();
        foreach (var reference in wanted)
        {
            // Relativ zur Vorlage; die Prüfung gilt für den ganzen Weg ab dem nachgebildeten Wurzelordner
            var name = reference.Name.Replace('\\', '/');
            var folder = Path.GetRelativePath(files, Path.GetDirectoryName(workFile)!).Replace('\\', '/');
            var target = ServerFiles.Inside(files, folder == "." ? name : folder + "/" + name);
            if (target is null || reference.TargetId is not { Length: > 0 } id || loaded.Count >= MaxReferences || SettingsStore.PathComparer.Equals(target, workFile))
            {
                missing.Add(ServerConnection.Clean(reference.Name));
                continue;
            }
            try
            {
                var old = known?.References.FirstOrDefault(r => r.FileId == id && r.Name == reference.Name);
                var have = old is not null && File.Exists(target) && Hash(File.ReadAllBytes(target)) == old.Sha256 ? old.Sha256 : null;
                var content = await _connection.RunAsync(async (client, token) =>
                {
                    var file = await client.Library.FileAsync(id, token).ConfigureAwait(false);
                    if (file.Size > left) throw TooLarge(file.Name);
                    return await client.Library.DownloadAsync(id, known: have, ct: token).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
                if (content is null)
                {
                    loaded.Add(old!);
                    continue;
                }
                left -= content.Bytes.Length;
                AtomicFile.Write(target, content.Bytes, ownerOnly: true);
                loaded.Add(new ServerFileReference(reference.Name, id, content.Sha256));
            }
            catch (ServerException ex) when (ex.Problem == ServerProblem.Refused)
            {
                missing.Add(ServerConnection.Clean(reference.Name));
            }
        }
        return (loaded, missing);
    }

    private static ServerException TooLarge(string name) =>
        new(ServerProblem.Refused, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_TooLarge, ServerConnection.Clean(name)));

    private static string LocalPathFor(FileItem file) => string.Join('/', new[] { ServerFiles.ContentName }.Concat(SafeParts(file.Path)));

    /// <summary>Pfad des Servers als gewöhnliche Namen: Was dieses System nicht als Namen kennt, wird ersetzt; „..“ gibt es nie.</summary>
    private static IEnumerable<string> SafeParts(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            var name = parts[i];
            if (!ServerFiles.IsSafeName(name))
            {
                name = string.Concat(name.Select(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : c)).Trim(' ', '.');
                if (name.Length > 150) name = name[..150].TrimEnd(' ', '.');
                if (!ServerFiles.IsSafeName(name)) name = "_" + name;
                if (!ServerFiles.IsSafeName(name)) name = "_";
            }
            if (i == parts.Length - 1 && !name.EndsWith(LabelFile.Extension, StringComparison.OrdinalIgnoreCase)) name += LabelFile.Extension;
            yield return name;
        }
    }

    // ================= Hilfen =================

    internal static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static byte[] ReadWorkFile(ServerDocument document) => AtomicFile.ReadAllBytes(document.WorkFile);

    /// <summary>
    /// Ein Vorgang an einem Dokument: nacheinander in diesem Programm und zwischen mehreren Fenstern; die Begleitdatei wird dafür
    /// neu gelesen (ein anderes Fenster kann inzwischen übertragen haben).
    /// </summary>
    private Task<T> WithAsync<T>(ServerDocument document, Func<Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        return LocalAsync(async () =>
        {
            await document.Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var others = await AsyncFileLock.AcquireAsync(document.Folder, TimeSpan.FromSeconds(100), ct).ConfigureAwait(false);
                var before = StateOf(document);
                if (ServerFiles.Read(document.Folder) is { } info)
                {
                    // Der Ordner gehört inzwischen einer anderen Arbeitsdatei: Was hier geschähe, träfe die falsche
                    if (info.LocalPath != document.Info.LocalPath) throw OtherWindow(document);
                    document.Info = info;
                }
                else if (File.Exists(document.WorkFile)) ServerFiles.Write(document.Folder, document.Info);
                Look(document);
                if (before != StateOf(document)) Changed?.Invoke(document);
                return await work().ConfigureAwait(false);
            }
            finally
            {
                document.Gate.Release();
            }
        }, ct);
    }

    private Task WithAsync(ServerDocument document, Func<Task> work, CancellationToken ct) =>
        WithAsync(document, async () => { await work().ConfigureAwait(false); return true; }, ct);

    /// <summary>Im Hintergrund; Probleme mit Dateien auf diesem Rechner werden zu <see cref="ServerException"/>.</summary>
    private static Task<T> LocalAsync<T>(Func<Task<T>> work, CancellationToken ct) => Task.Run(async () =>
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_LocalFile, FileProblems.Describe(ex)), ex);
        }
    }, ct);
}
