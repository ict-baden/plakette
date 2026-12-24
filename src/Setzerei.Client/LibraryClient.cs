// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Setzerei.Client;

/// <summary>Zugriff auf die Ablage. Was die Person nicht sehen darf, gibt es hier nicht (<see cref="SetzereiErrors.NotFound"/>).</summary>
public sealed class LibraryClient
{
    /// <summary>Kennung der Wurzel, wo ein Ordner anzugeben ist.</summary>
    public const string Root = "root";

    private readonly SetzereiClient _client;

    internal LibraryClient(SetzereiClient client) => _client = client;

    // ---- Ansehen ----

    /// <summary>Alle sichtbaren Ordner als flache Liste, Eltern zuerst.</summary>
    public Task<FolderTree> FoldersAsync(CancellationToken ct = default) => _client.GetAsync<FolderTree>("library/folders", ct);

    /// <summary>Eine Seite der Dateien eines Ordners oder der Suche.</summary>
    public Task<Page<FileItem>> FilesAsync(FileQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _client.GetAsync<Page<FileItem>>(SetzereiClient.Query("library/files",
            [("folder", query.FolderId), ("deep", query.Deep), ("q", query.Text), ("sort", query.Sort), ("limit", query.Limit), ("cursor", query.Cursor), .. query.Filters.Select(f => ($"filter.{Uri.EscapeDataString(f.Key)}", (object?)f.Value))]), ct);
    }

    /// <summary>Alle Dateien zur Abfrage, Seite für Seite geholt.</summary>
    public async IAsyncEnumerable<FileItem> AllFilesAsync(FileQuery query, [EnumeratorCancellation] CancellationToken ct = default)
    {
        while (true)
        {
            var page = await FilesAsync(query, ct).ConfigureAwait(false);
            foreach (var item in page.Items) yield return item;
            if (page.Next is null) yield break;
            query = query with { Cursor = page.Next };
        }
    }

    /// <summary>Eine Datei mit den Rechten der Person und dem, was einzelnen Vorgängen im Weg steht.</summary>
    public Task<FileDetail> FileAsync(string id, CancellationToken ct = default) => _client.GetAsync<FileDetail>(File(id), ct);

    /// <summary>Datei zu einem Pfad wie <c>Versand/Paket.plakette</c>.</summary>
    public Task<FileDetail> FindAsync(string path, CancellationToken ct = default) => _client.GetAsync<FileDetail>(SetzereiClient.Query("library/files/find", ("path", path)), ct);

    /// <summary>Fassungen, neueste zuerst.</summary>
    public async Task<IReadOnlyList<RevisionItem>> RevisionsAsync(string id, CancellationToken ct = default) => (await _client.GetAsync<ItemList<RevisionItem>>($"{File(id)}/revisions", ct).ConfigureAwait(false)).Items;

    /// <summary>Eine Fassung: Nummer, <c>latest</c>, <c>published</c> oder Kennung.</summary>
    public Task<RevisionItem> RevisionAsync(string id, string revision, CancellationToken ct = default) => _client.GetAsync<RevisionItem>($"{File(id)}/revisions/{SetzereiClient.Part(revision)}", ct);

    /// <summary>
    /// Lädt den Inhalt und prüft ihn gegen seine Prüfsumme. <paramref name="known"/> ist die Prüfsumme einer vorhandenen Kopie: Ist sie noch
    /// aktuell, kommt <c>null</c> zurück und nichts wird übertragen.
    /// </summary>
    /// <param name="id">Datei.</param>
    /// <param name="revision">Nummer, <c>published</c>, <c>working</c> (eigener Zwischenstand) oder ohne Angabe die neueste sichtbare.</param>
    /// <param name="known">Prüfsumme (<see cref="FileContent.Sha256"/>) der vorhandenen Kopie.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task<FileContent?> DownloadAsync(string id, string? revision = null, string? known = null, CancellationToken ct = default)
    {
        using var answer = await _client.ExchangeAsync(HttpMethod.Get, SetzereiClient.Query($"{File(id)}/content", ("revision", revision)), null, ct, headers: known is null ? null : [("If-None-Match", $"\"{known}\"")]).ConfigureAwait(false);
        if (answer.StatusCode == HttpStatusCode.NotModified) return null;
        var bytes = await answer.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (answer.Headers.ETag?.Tag.Trim('"') is { } tag && !string.Equals(tag, hash, StringComparison.OrdinalIgnoreCase)) throw new HttpRequestException("The file arrived damaged.");
        return new FileContent(bytes, hash, answer.Headers.TryGetValues("X-Setzerei-Revision", out var number) ? number.First() : null);
    }

    /// <summary>Bild einer Vorlage als PNG.</summary>
    /// <param name="id">Datei.</param>
    /// <param name="revision">Fassung wie bei <see cref="DownloadAsync"/>.</param>
    /// <param name="size">Längste Seite in Pixeln, 16 bis 8192.</param>
    /// <param name="label">Etikett in der Datei, ab 0.</param>
    /// <param name="ct">Abbruch.</param>
    public Task<byte[]> PreviewAsync(string id, string? revision = null, int? size = null, int label = 0, CancellationToken ct = default) =>
        _client.BytesAsync(HttpMethod.Get, SetzereiClient.Query($"{File(id)}/preview", ("revision", revision), ("size", size), ("label", label == 0 ? null : label)), null, ct);

    /// <summary>
    /// Bilder, Tabellen und andere Ziele, auf die eine Vorlage verweist. Wer sie außerhalb des Servers öffnet, braucht die Dateien dazu im selben
    /// Verhältnis zueinander.
    /// </summary>
    /// <param name="id">Vorlage.</param>
    /// <param name="revision">Fassung wie bei <see cref="DownloadAsync"/>.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task<IReadOnlyList<TemplateReference>> ReferencesAsync(string id, string? revision = null, CancellationToken ct = default) =>
        (await _client.GetAsync<TemplateSheet>(SetzereiClient.Query($"{File(id)}/template", ("revision", revision)), ct).ConfigureAwait(false)).Dependencies;

    // ---- Ändern ----

    /// <summary>Legt einen Ordner an.</summary>
    public Task<FolderItem> CreateFolderAsync(string? parentId, string name, CancellationToken ct = default) => _client.SendAsync<FolderItem>(HttpMethod.Post, "library/folders", new { parentId, name }, ct);

    /// <summary>Legt eine neue Datei ab.</summary>
    /// <param name="folderId">Ordner; <c>null</c> = Wurzel.</param>
    /// <param name="name">Name mit Endung.</param>
    /// <param name="content">Inhalt.</param>
    /// <param name="conflict">Was geschieht, wenn der Name vergeben ist.</param>
    /// <param name="comment">Kommentar zur Fassung.</param>
    /// <param name="ct">Abbruch.</param>
    /// <param name="path">Unterordner wie <c>Bilder/Logos</c>; fehlende legt der Server an.</param>
    public Task<SaveResult> UploadAsync(string? folderId, string name, byte[] content, UploadConflict conflict = UploadConflict.Error, string? comment = null, CancellationToken ct = default, string? path = null) =>
        _client.SendAsync<SaveResult>(HttpMethod.Post, SetzereiClient.Query("library/files", ("folder", folderId), ("path", path), ("name", name), ("conflict", EnumNames.Of(conflict)), ("comment", comment)), content, ct);

    /// <summary>
    /// Speichert eine neue Fassung, ohne auszuchecken. <paramref name="version"/> ist <see cref="FileItem.Version"/> beim Öffnen: Hat inzwischen
    /// jemand gespeichert, kommt <see cref="SetzereiErrors.VersionConflict"/> statt einer stillen Überschreibung.
    /// </summary>
    public Task<SaveResult> SaveAsync(string id, byte[] content, int version, string? comment = null, CancellationToken ct = default) =>
        _client.SendAsync<SaveResult>(HttpMethod.Put, SetzereiClient.Query($"{File(id)}/content", ("comment", comment)), content, ct, headers: [IfMatch(version)]);

    /// <summary>Checkt aus: Bis zum Einchecken oder Verwerfen ändert niemand sonst die Datei. Ist sie es schon von derselben Person, bleibt es dabei.</summary>
    public Task<FileDetail> CheckOutAsync(string id, CancellationToken ct = default) => _client.SendAsync<FileDetail>(HttpMethod.Post, $"{File(id)}/checkout", null, ct);

    /// <summary>Hinterlegt einen Zwischenstand; ihn sieht nur, wer ausgecheckt hat, auch an einem anderen Rechner.</summary>
    public Task<FileDetail> SaveWorkingCopyAsync(string id, byte[] content, CancellationToken ct = default) => _client.SendAsync<FileDetail>(HttpMethod.Put, $"{File(id)}/working-copy", content, ct);

    /// <summary>Checkt ein: den Inhalt oder ohne Angabe den Zwischenstand. Gleicher Inhalt ergibt keine neue Fassung.</summary>
    public Task<SaveResult> CheckInAsync(string id, byte[]? content = null, string? comment = null, CancellationToken ct = default) =>
        _client.SendAsync<SaveResult>(HttpMethod.Post, SetzereiClient.Query($"{File(id)}/checkin", ("comment", comment)), content, ct);

    /// <summary>Gibt das Auschecken auf; ein Zwischenstand geht verloren.</summary>
    public Task<FileDetail> DiscardAsync(string id, CancellationToken ct = default) => _client.SendAsync<FileDetail>(HttpMethod.Post, $"{File(id)}/discard", null, ct);

    // ---- Ordnen ----

    /// <summary>
    /// Benennt eine Datei um. <paramref name="version"/> ist <see cref="FileItem.Version"/> beim Ansehen; hat sich die Datei seitdem geändert,
    /// kommt <see cref="SetzereiErrors.VersionConflict"/>.
    /// </summary>
    public Task<FileDetail> RenameAsync(string id, string name, int version, CancellationToken ct = default) => _client.SendAsync<FileDetail>(HttpMethod.Patch, File(id), new { name, version }, ct);

    /// <summary>Verschiebt eine Datei. Ist ihr Name am Ziel vergeben, bekommt sie eine Nummer dazu; <see cref="FileAsync"/> nennt den neuen Pfad.</summary>
    /// <param name="id">Datei.</param>
    /// <param name="folderId">Zielordner; <c>null</c> = Wurzel.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task MoveAsync(string id, string? folderId, CancellationToken ct = default)
    {
        // Der Aufruf nimmt viele Dateien und antwortet je Datei: Eine Ablehnung steht darin, nicht im Status
        var answer = await _client.SendAsync<MoveAnswer>(HttpMethod.Post, "library/move", new { fileIds = new[] { id }, targetFolderId = folderId }, ct).ConfigureAwait(false);
        if (answer.Results.FirstOrDefault(r => !r.Ok) is { Error: { } error })
            throw new SetzereiException(HttpStatusCode.Conflict, error.Code, error.Key, await _client.DescribeAsync(error, ct).ConfigureAwait(false)) { Args = error.Args ?? new Dictionary<string, JsonElement>() };
    }

    /// <summary>Legt eine Datei mit allen Fassungen in den Papierkorb; <paramref name="version"/> wie bei <see cref="RenameAsync"/>.</summary>
    public Task DeleteAsync(string id, int version, CancellationToken ct = default) => _client.SendAsync(HttpMethod.Delete, File(id), null, ct, [IfMatch(version)]);

    /// <summary>Macht den Inhalt einer älteren Fassung zur neuesten; alle Fassungen bleiben.</summary>
    public Task<FileDetail> RollbackAsync(string id, string revision, string? comment = null, CancellationToken ct = default) =>
        _client.SendAsync<FileDetail>(HttpMethod.Post, $"{File(id)}/rollback", new { revision, comment }, ct);

    // ---- Änderungen ----

    /// <summary>
    /// Was sich seit einem Stand geändert hat, älteste zuerst. Ohne <paramref name="since"/> kommt nur der jetzige Stand: ihn holen, dann den
    /// Bestand lesen, danach hier weiterfragen. Ist der Stand zu alt, kommt <see cref="SetzereiErrors.ChangesGone"/>; dann beginnt das von vorn.
    /// </summary>
    public Task<LibraryChanges> ChangesAsync(string? since = null, int limit = 200, CancellationToken ct = default) =>
        _client.GetAsync<LibraryChanges>(SetzereiClient.Query("library/changes", ("since", since), ("limit", limit)), ct);

    /// <summary>
    /// Fragt laufend nach Änderungen und liefert sie in Päckchen; <see cref="LibraryChanges.Next"/> des letzten ist der Stand für den nächsten Start.
    /// Fehlt die Verbindung, fragt es immer seltener weiter. Andere Fehler, etwa eine beendete Anmeldung, beenden die Schleife.
    /// </summary>
    /// <param name="since">Letzter Stand; ohne Angabe ab jetzt.</param>
    /// <param name="interval">Abstand, mindestens fünf Sekunden; ohne Angabe eine halbe Minute.</param>
    /// <param name="ct">Beendet die Schleife.</param>
    public async IAsyncEnumerable<LibraryChanges> WatchAsync(string? since = null, TimeSpan? interval = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var pause = interval ?? TimeSpan.FromSeconds(30);
        if (pause < TimeSpan.FromSeconds(5)) pause = TimeSpan.FromSeconds(5);
        var longest = pause > TimeSpan.FromMinutes(5) ? pause : TimeSpan.FromMinutes(5);
        var wait = TimeSpan.Zero;
        var failures = 0;
        while (true)
        {
            if (wait > TimeSpan.Zero) await Task.Delay(wait, _client.Time, ct).ConfigureAwait(false);
            LibraryChanges changes;
            try
            {
                changes = await ChangesAsync(since, ct: ct).ConfigureAwait(false);
                failures = 0;
            }
            catch (HttpRequestException)
            {
                wait = Later(null);
                continue;
            }
            catch (SetzereiException ex) when (ex.Status is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
            {
                wait = Later(ex.RetryAfter);
                continue;
            }
            var first = since is null;
            since = changes.Next;
            if (first || changes.Items.Count > 0) yield return changes;
            wait = changes.More ? TimeSpan.Zero : pause;
        }

        TimeSpan Later(TimeSpan? asked)
        {
            var next = pause * Math.Pow(2, Math.Min(failures++, 6));
            if (next > longest) next = longest;
            return asked > next ? asked.Value : next;
        }
    }

    private static string File(string id) => $"library/files/{SetzereiClient.Part(id)}";

    private static (string Name, string Value) IfMatch(int version) => ("If-Match", string.Create(CultureInfo.InvariantCulture, $"\"{version}\""));

    private sealed record MoveAnswer(IReadOnlyList<MoveItem> Results);

    private sealed record MoveItem(string Id, bool Ok, ErrorInfo? Error);
}
