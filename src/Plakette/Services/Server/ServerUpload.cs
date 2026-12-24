// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.Core.Security;
using Plakette.Core.Settings;
using Setzerei.Client;

namespace Plakette.Services.Server;

/// <summary>Wo eine Datei liegt, auf die eine Vorlage verweist.</summary>
internal enum ServerLinkPlace
{
    /// <summary>Auf diesem Computer: kann mit hochgeladen werden.</summary>
    Local,

    /// <summary>Auf einem anderen Rechner: nur, wenn der Benutzer es will.</summary>
    Remote,

    /// <summary>Schon auf demselben Server.</summary>
    OnServer,

    /// <summary>Nicht zu finden.</summary>
    Missing,

    /// <summary>Der Pfad entsteht erst beim Drucken aus Werten.</summary>
    ByValue,

    /// <summary>Soll ein Bild sein, ist aber keines: geht nie mit. Eine fremde Vorlage könnte sonst beliebige Dateien mitnehmen.</summary>
    NotImage,
}

/// <summary>Ein Bild, eine Tabelle oder eine Textdatei neben einer Vorlage, die auf den Server soll.</summary>
internal sealed class ServerLinkedFile
{
    /// <summary>Name für die Anzeige.</summary>
    public required string Name { get; init; }

    /// <summary>Wie der Pfad in der Vorlage steht.</summary>
    public required string Written { get; init; }

    /// <summary>Wo die Datei liegt.</summary>
    public required ServerLinkPlace Place { get; init; }

    /// <summary>Voller Pfad auf diesem Computer; null, wenn es keinen gibt.</summary>
    public string? File { get; init; }

    /// <summary>Pfad auf dem Server bei <see cref="ServerLinkPlace.OnServer"/>.</summary>
    public string? ServerPath { get; init; }

    /// <summary>Liegt im Ordner der Vorlage oder darunter.</summary>
    public bool Beside { get; init; }

    /// <summary>Mit hochladen.</summary>
    public bool Upload { get; set; }

    /// <summary>Bilder zum Nachzeichnen, die diese Datei zeigen: Sie kommt dafür in die Vorlage, nicht als Datei daneben.</summary>
    internal List<TracingImageItem> Tracings { get; } = [];

    /// <summary>Stellen in der Vorlage, die den Pfad nennen.</summary>
    internal List<Action<string>> Uses { get; } = [];

    internal void Rewrite(string path)
    {
        foreach (var use in Uses) use(path);
    }
}

/// <summary>Ergebnis von „Auf dem Server speichern“.</summary>
/// <param name="File">Die neue Datei.</param>
/// <param name="Missing">Bilder und Tabellen, die auf dem Server fehlen.</param>
/// <param name="Renamed">Bilder und Tabellen, die dort einen anderen Namen haben, weil ihrer vergeben war.</param>
internal sealed record ServerSaved(FileItem File, IReadOnlyList<string> Missing, IReadOnlyList<string> Renamed);

/// <summary>
/// Eine neue Vorlage auf den Server legen: erst Bilder und Tabellen, dann die Vorlage. Überschrieben wird nie: Ein vergebener Name
/// der Vorlage ist ein Fehler, ein Bild mit vergebenem Namen und anderem Inhalt bekommt einen neuen Namen. Gearbeitet wird an einer
/// Kopie; das offene Etikett bleibt, wie es ist.
/// </summary>
internal static class ServerUpload
{
    /// <summary>Größtes Vorlagenbild zum Nachzeichnen, das in die Vorlage kommt.</summary>
    private const long MaxTracingBytes = 20L * 1024 * 1024;

    /// <summary>Name der Vorlage mit Endung.</summary>
    /// <exception cref="ServerException">Kein brauchbarer Dateiname.</exception>
    public static string TemplateName(string? typed)
    {
        var name = (typed ?? "").Trim();
        if (name.EndsWith(LabelFile.Extension, StringComparison.OrdinalIgnoreCase)) name = name[..^LabelFile.Extension.Length].TrimEnd();
        if (name.Length == 0 || !ServerFiles.IsSafeName(name + LabelFile.Extension))
            throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_BadName, ServerConnection.Clean(typed)));
        return name + LabelFile.Extension;
    }

    // ================= Verweise =================

    /// <summary>
    /// Die Dateien, auf die <paramref name="copy"/> verweist, je Datei einmal. Greift auf die Platte zu, aber nicht auf andere Rechner.
    /// </summary>
    /// <param name="copy">Kopie der Vorlage; <see cref="SaveNewAsync"/> passt ihre Pfade an.</param>
    /// <param name="folder">Ordner der Vorlage für relative Pfade; null = nie gespeichert.</param>
    /// <param name="server">Adresse des Servers.</param>
    public static IReadOnlyList<ServerLinkedFile> LinksOf(LabelDocument copy, string? folder, Uri? server)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var links = new Dictionary<string, ServerLinkedFile>(SettingsStore.PathComparer);

        void Add(string? written, Action<string> use, bool template, bool image, TracingImageItem? tracing = null)
        {
            if (string.IsNullOrWhiteSpace(written)) return;
            var path = written.Trim();
            if (template)
            {
                var parsed = Template.Parse(path);
                if (!parsed.IsValid) return;
                if (parsed.HasPlaceholders)
                {
                    links.TryAdd("\n" + path, new ServerLinkedFile { Name = ServerConnection.Clean(path), Written = path, Place = ServerLinkPlace.ByValue });
                    return;
                }
                path = parsed.Render(ResolvedLabel.Empty.Values).Trim();
                var plain = use;
                use = p => plain(Template.Escape(p));
            }
            // Bilddaten statt eines Pfads
            if (path.Length == 0 || path.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || ImageSources.LooksLikeBase64(path)) return;
            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile) path = uri.LocalPath;
            var link = Locate(path, folder, server, image);
            // Dieselbe Datei kann als Tabelle gehen und als Bild nicht
            var key = (link.Place == ServerLinkPlace.NotImage ? "\n" : "") + (link.File ?? path);
            if (!links.TryGetValue(key, out var known)) links[key] = known = link;
            if (tracing is null) known.Uses.Add(use);
            else known.Tracings.Add(tracing);
        }

        foreach (var label in copy.Labels ?? [])
        {
            if (label?.Setup?.Background is { } background && string.IsNullOrWhiteSpace(background.ImageBase64) && background.AssetId is null)
                Add(background.ImagePath, p => background.ImagePath = p, template: false, image: true);
            foreach (var database in label?.Databases ?? [])
                if (database is { SavedSource: null, Connection: { } connection }) Add(connection.FilePath, p => connection.FilePath = p, template: false, image: false);
            foreach (var function in (label?.Functions ?? []).OfType<FileLinkFunction>()) Add(function.FileName, p => function.FileName = p, template: true, image: false);
        }
        foreach (var item in ItemTree.All(copy).Select(l => l.Item).ToList())
        {
            if (item is ImageItem image && ImageSources.UsesPath(image)) Add(image.Path, p => image.Path = p, template: true, image: true);
            else if (item is TracingImageItem { AssetId: null } tracing && string.IsNullOrWhiteSpace(tracing.ImageBase64)) Add(tracing.Path, _ => { }, template: false, image: true, tracing);
        }
        return [.. links.Values.OrderBy(l => l.Place).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static ServerLinkedFile Locate(string path, string? folder, Uri? server, bool image)
    {
        var name = ServerConnection.Clean(path[(path.LastIndexOfAny(['/', '\\']) + 1)..]);
        // Vorgeschlagen wird nur, was bei der Vorlage liegt: Was sonst auf diesem Computer liegt, soll jemand bewusst mitgeben
        ServerLinkedFile Is(ServerLinkPlace place, string? file = null, string? onServer = null, bool beside = false) =>
            new() { Name = name, Written = path, Place = place, File = file, ServerPath = onServer, Beside = beside, Upload = place == ServerLinkPlace.Local && beside };
        if (PathGuard.IsRemote(path)) return Is(ServerLinkPlace.Remote, path);
        if (folder is null && !Path.IsPathFullyQualified(path)) return Is(ServerLinkPlace.Missing);
        try
        {
            var full = DatabasePaths.Resolve(path, folder);
            if (PathGuard.IsRemote(full)) return Is(ServerLinkPlace.Remote, full);
            if (!File.Exists(full)) return Is(ServerLinkPlace.Missing);
            // Neben einer Arbeitsdatei vom selben Server: liegt dort schon
            if (server is not null && ServerFiles.FolderOf(full) is { } own && ServerFiles.InfoOf(full) is { } info && info.Server == server.AbsoluteUri
                && Relative(Path.Combine(own, ServerFiles.ContentName), full) is { } there) return Is(ServerLinkPlace.OnServer, full, there);
            if (image && !IsPicture(full)) return Is(ServerLinkPlace.NotImage, full);
            return Is(ServerLinkPlace.Local, full, beside: folder is not null && Relative(Real(folder), Real(full)) is not null);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException || FileProblems.IsExpected(ex))
        {
            return Is(ServerLinkPlace.Missing);
        }
    }

    /// <summary>Der Ort hinter Verknüpfungen: Ein Verweis im Ordner der Vorlage kann woandershin zeigen.</summary>
    private static string Real(string path) => PathGuard.Classify(path) is { IsLocal: true, Target: { Length: > 0 } target } ? target : path;

    /// <summary>Beginnt die Datei wie ein Bild?</summary>
    private static bool IsPicture(string full)
    {
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[4096];
        return ImageFormats.Detect(head.AsSpan(0, stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)), full) != ImageFormat.Unknown;
    }

    /// <summary>Pfad mit „/“ unterhalb von <paramref name="folder"/>; null, wenn er nicht darin liegt.</summary>
    private static string? Relative(string folder, string full)
    {
        var relative = Path.GetRelativePath(folder, full).Replace('\\', '/');
        return Path.IsPathFullyQualified(relative) || relative.Split('/')[0] is ".." or "." ? null : relative;
    }

    // ================= Speichern =================

    /// <summary>
    /// Legt <paramref name="copy"/> als neue Datei <paramref name="name"/> in den Ordner. Scheitert die Vorlage, verschwinden die eben
    /// dazugelegten Bilder und Tabellen wieder.
    /// </summary>
    /// <param name="connection">Verbindung.</param>
    /// <param name="copy">Kopie der Vorlage.</param>
    /// <param name="links">Ihre Verweise aus <see cref="LinksOf"/> mit der Entscheidung, was mitgeht.</param>
    /// <param name="folder">Zielordner; null = oberste Ebene.</param>
    /// <param name="name">Dateiname.</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="ServerException">Nicht gespeichert, z. B. weil es den Namen schon gibt.</exception>
    public static async Task<ServerSaved> SaveNewAsync(ServerConnection connection, LabelDocument copy, IReadOnlyList<ServerLinkedFile> links, FolderItem? folder, string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(links);
        var file = TemplateName(name);
        var place = folder?.Path ?? "";
        var target = Join(place, file);
        // Vor dem ersten Bild: Gibt es die Vorlage schon, bleibt alles, wie es ist
        if (await FindAsync(connection, target, ct).ConfigureAwait(false) is not null) throw Taken(target);

        var created = new List<FileItem>();
        var missing = new List<string>();
        var renamed = new List<string>();
        var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var link in links)
            {
                ct.ThrowIfCancellationRequested();
                if (link.Tracings.Count > 0 && !await Task.Run(() => EmbedTracings(copy, link), ct).ConfigureAwait(false) && link.Uses.Count == 0) missing.Add(link.Name);
                if (link.Uses.Count == 0 && link.Place != ServerLinkPlace.ByValue) continue;
                switch (link.Place)
                {
                    case ServerLinkPlace.ByValue:
                        continue;
                    case ServerLinkPlace.OnServer:
                        link.Rewrite(Path.GetRelativePath("/" + place, "/" + link.ServerPath).Replace('\\', '/'));
                        continue;
                }
                var wanted = InsidePath(link.Written) ?? SafeName(link.Name);
                if (link is { Upload: true, File: { } local })
                {
                    try
                    {
                        var stored = await UploadLinkAsync(connection, local, folder, place, wanted, used, created, ct).ConfigureAwait(false);
                        if (!string.Equals(stored, wanted, StringComparison.Ordinal)) renamed.Add(stored);
                        link.Rewrite(stored);
                        continue;
                    }
                    catch (ServerException ex) when (ex.Problem is ServerProblem.Refused or ServerProblem.Local)
                    {
                        // Dieses Bild nimmt der Server nicht; die Vorlage geht trotzdem, und der Benutzer erfährt, was fehlt
                    }
                }
                // Kein Pfad dieses Computers kommt auf den Server; dort steht der Name, unter dem sich die Datei nachreichen lässt
                link.Rewrite(wanted);
                missing.Add(link.Name);
            }
            var bytes = LabelFile.SerializeToUtf8(copy);
            SaveResult result;
            try
            {
                result = await connection.RunAsync((client, token) => client.Library.UploadAsync(folder?.Id, file, bytes, UploadConflict.Error, ct: token), ct).ConfigureAwait(false);
            }
            catch (ServerException ex) when (ex.Code == SetzereiErrors.NameTaken)
            {
                throw Taken(target, ex);
            }
            catch (ServerException ex) when (ex.Problem == ServerProblem.Offline)
            {
                // Die Antwort kann verloren gegangen sein: nachsehen, ob die Vorlage schon liegt
                if (await FindAsync(connection, target, ct).ConfigureAwait(false) is { } there && there.ContentSha256 == ServerDocuments.Hash(bytes)) return new ServerSaved(there, missing, renamed);
                throw;
            }
            return new ServerSaved(result.File, missing, renamed);
        }
        catch
        {
            await RemoveAsync(connection, created).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Lädt eine Datei neben die Vorlage; gleicher Inhalt unter gleichem Namen wird wiederverwendet. Liefert ihren Pfad ab dem Ordner der Vorlage.</summary>
    private static async Task<string> UploadLinkAsync(ServerConnection connection, string local, FolderItem? folder, string place, string wanted,
        Dictionary<string, string> used, List<FileItem> created, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = await Task.Run(() => AtomicFile.ReadAllBytes(local), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new ServerException(ServerProblem.Local, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_LocalFile, FileProblems.Describe(ex)), ex);
        }
        var hash = ServerDocuments.Hash(bytes);
        if (used.TryGetValue(wanted, out var before) && before == hash) return wanted;
        if (await FindAsync(connection, Join(place, wanted), ct).ConfigureAwait(false) is { } there && there.ContentSha256 == hash) return used[wanted] = wanted;
        int cut = wanted.LastIndexOf('/');
        string sub = cut < 0 ? "" : wanted[..cut], name = wanted[(cut + 1)..];
        var result = await connection.RunAsync((client, token) => client.Library.UploadAsync(folder?.Id, name, bytes, UploadConflict.Rename, ct: token, path: sub), ct).ConfigureAwait(false);
        created.Add(result.File);
        var stored = Join(sub, result.File.Name);
        used[stored] = hash;
        return stored;
    }

    private static async Task<FileItem?> FindAsync(ServerConnection connection, string path, CancellationToken ct)
    {
        try
        {
            return await connection.RunAsync((client, token) => client.Library.FindAsync(path, token), ct).ConfigureAwait(false);
        }
        catch (ServerException ex) when (ex.Code == SetzereiErrors.NotFound)
        {
            return null;
        }
    }

    /// <summary>Räumt nach einem Fehler auf, soweit es geht: Was liegen bleibt, stört niemanden.</summary>
    private static async Task RemoveAsync(ServerConnection connection, List<FileItem> created)
    {
        foreach (var file in created)
        {
            try { await connection.RunAsync((client, token) => client.Library.DeleteAsync(file.Id, file.Version, token)).ConfigureAwait(false); }
            catch (ServerException) { return; }
        }
    }

    /// <summary>
    /// Bilder zum Nachzeichnen kommen in die Vorlage: Der Server kennt sie nicht als Verweis, beim nächsten Öffnen fehlten sie sonst.
    /// Was nicht mitgehen soll oder kein lesbares Bild ist, verliert seinen Pfad.
    /// </summary>
    /// <returns>false = das Bild fehlt.</returns>
    private static bool EmbedTracings(LabelDocument copy, ServerLinkedFile link)
    {
        string? id = null;
        if (link.File is { } file && (link.Place == ServerLinkPlace.OnServer || link is { Upload: true, Place: ServerLinkPlace.Local or ServerLinkPlace.Remote }))
        {
            try
            {
                if (new FileInfo(file) is { Exists: true, Length: <= MaxTracingBytes })
                {
                    var data = AtomicFile.ReadAllBytes(file);
                    // Wirft, wenn es kein Bild ist
                    LabelImages.Read(data, file);
                    id = LabelAssets.Add(copy, data, ImageFormats.MediaType(ImageFormats.Detect(data, file)), Path.GetFileName(file));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or ImageDecodeException || FileProblems.IsExpected(ex)) { /* nur eine Zeichenhilfe */ }
        }
        foreach (var item in link.Tracings) (item.AssetId, item.Path) = (id, null);
        return id is not null;
    }

    private static ServerException Taken(string path, Exception? inner = null) =>
        new(ServerProblem.Refused, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_Taken, ServerConnection.Clean(path)), inner);

    private static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    /// <summary>Ein relativer Pfad, der im Ordner der Vorlage bleibt, mit „/“; sonst null.</summary>
    private static string? InsidePath(string written)
    {
        var parts = written.Replace('\\', '/').Split('/').Where(p => p is not ("." or "")).ToList();
        return !Path.IsPathRooted(written) && parts.Count > 0 && parts.TrueForAll(ServerFiles.IsSafeName) ? string.Join('/', parts) : null;
    }

    private static string SafeName(string name)
    {
        var safe = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"|?*/\\".Contains(c) ? '_' : c)).Trim(' ', '.');
        return ServerFiles.IsSafeName(safe) ? safe : ServerFiles.IsSafeName("_" + safe) ? "_" + safe : "_";
    }
}
