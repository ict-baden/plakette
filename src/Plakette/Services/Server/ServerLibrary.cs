// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using System.Globalization;
using Plakette.Core.Resources;
using Setzerei.Client;

namespace Plakette.Services.Server;

/// <summary>Eine Datei mit allem, was die Seite <i>Bibliothek</i> rechts zeigt.</summary>
/// <param name="File">Datei mit Rechten und Vorgängen.</param>
/// <param name="Revisions">Fassungen, neueste zuerst.</param>
/// <param name="Approval">Freigabestand; null, wenn für die Datei kein Ablauf gilt oder die Person ihn nicht sehen darf.</param>
/// <param name="Reasons">Je Vorgang, der nicht geht, der Grund als Satz.</param>
/// <param name="TransitionReasons">Je Übergang (<see cref="Transition.To"/>), der nicht geht, der Grund als Satz.</param>
internal sealed record ServerFileView(FileDetail File, IReadOnlyList<RevisionItem> Revisions, FileApproval? Approval,
    IReadOnlyDictionary<string, string> Reasons, IReadOnlyDictionary<string, string> TransitionReasons)
{
    /// <summary>Die Fassung, die gerade durch die Freigabe läuft, sonst die freigegebene.</summary>
    public RevisionApproval? ActiveApproval => Approval?.Draft ?? Approval?.Released;
}

/// <summary>
/// Die Ablage der Setzerei für die Oberfläche: Ordner, Vorlagen, Einzelheiten, Vorschaubilder und das Ordnen. Alles läuft über
/// <see cref="ServerConnection.RunAsync{T}"/>, also nie im Thread der Oberfläche, und lässt sich abbrechen.
/// </summary>
internal sealed class ServerLibrary(ServerConnection connection)
{
    /// <summary>So viele Vorlagen zeigt eine Liste höchstens; darüber hilft die Suche.</summary>
    internal const int MaxFiles = 1000;

    private const int MaxPreviews = 400;

    private static readonly string[] ShownActions = ["checkOut", "checkIn", "discard", "rollback", "rename", "move", "delete"];

    private readonly Lock _lock = new();
    private readonly Dictionary<string, byte[]?> _previews = [];
    // Der Server zeichnet jedes Bild; nicht mehr als ein paar auf einmal
    private readonly SemaphoreSlim _drawing = new(4, 4);

    /// <summary>Die Verbindung dahinter.</summary>
    public ServerConnection Connection => connection;

    /// <summary>Alle sichtbaren Ordner, Eltern zuerst.</summary>
    public Task<FolderTree> FoldersAsync(CancellationToken ct = default) => connection.RunAsync((client, token) => client.Library.FoldersAsync(token), ct);

    /// <summary>Die Vorlagen eines Ordners mit Unterordnern; der zweite Wert sagt, ob es mehr gibt, als die Liste zeigt.</summary>
    /// <param name="folderId">Ordner; null = die ganze Ablage.</param>
    /// <param name="text">Suchtext; leer = alle.</param>
    /// <param name="ct">Abbruch.</param>
    public Task<(IReadOnlyList<FileItem> Items, bool More)> TemplatesAsync(string? folderId, string? text, CancellationToken ct = default) =>
        connection.FilesAsync(new FileQuery
        {
            FolderId = folderId ?? LibraryClient.Root, Deep = true, Text = string.IsNullOrWhiteSpace(text) ? null : text.Trim(), Sort = "name",
            Filters = new Dictionary<string, string> { ["kind"] = "template" },
        }, MaxFiles, ct);

    /// <summary>Alles zu einer Datei: Rechte mit Gründen, Fassungen, Freigabestand.</summary>
    public Task<ServerFileView> ViewAsync(string id, CancellationToken ct = default) => connection.RunAsync(async (client, token) =>
    {
        var file = await client.Library.FileAsync(id, token).ConfigureAwait(false);
        var revisions = await client.Library.RevisionsAsync(id, token).ConfigureAwait(false);
        FileApproval? approval = null;
        try
        {
            approval = await client.Approval.GetAsync(id, token).ConfigureAwait(false);
            if (approval is { Required: false, Draft: null, Released: null }) approval = null;
        }
        catch (SetzereiException ex) when (ex.Code is SetzereiErrors.NotFound or SetzereiErrors.Forbidden)
        {
            // Ohne Einblick in die Freigabe bleibt die Datei trotzdem nutzbar
        }
        var actions = file.Actions.Where(a => a.Value is not null && ShownActions.Contains(a.Key)).Select(a => (a.Key, Reason: a.Value!)).ToList();
        var transitions = ((approval?.Draft ?? approval?.Released)?.Transitions ?? []).Where(t => t.Refusal is not null).Select(t => (t.To, Reason: t.Refusal!)).DistinctBy(t => t.To).ToList();
        var sentences = await client.DescribeAsync([.. actions.Select(a => a.Reason), .. transitions.Select(t => t.Reason)], token).ConfigureAwait(false);
        string Sentence(int index) => index < sentences.Count ? ServerConnection.Clean(sentences[index]) : "";
        return new ServerFileView(file, revisions, approval,
            actions.Select((a, i) => (a.Key, Text: Sentence(i))).ToDictionary(a => a.Key, a => a.Text),
            transitions.Select((t, i) => (t.To, Text: Sentence(actions.Count + i))).ToDictionary(t => t.To, t => t.Text));
    }, ct);

    /// <summary>
    /// Vorschaubild als PNG; null, wenn der Server keins zeichnen kann. Schon geholte Bilder kommen aus dem Speicher, erkannt am
    /// Inhalt der Vorlage.
    /// </summary>
    /// <param name="file">Datei.</param>
    /// <param name="size">Längste Seite in Pixeln.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task<byte[]?> PreviewAsync(FileItem file, int size, CancellationToken ct = default)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"{connection.Address}|{file.Id}|{file.ContentSha256}|{size}");
        lock (_lock) if (_previews.TryGetValue(key, out var known)) return known;
        await _drawing.WaitAsync(ct).ConfigureAwait(false);
        byte[]? png;
        try
        {
            png = await connection.RunAsync((client, token) => client.Library.PreviewAsync(file.Id, size: size, ct: token), ct).ConfigureAwait(false);
            if (!IsPicture(png)) png = null;
        }
        catch (ServerException ex) when (ex.Problem == ServerProblem.Refused)
        {
            png = null;
        }
        catch (ServerException)
        {
            return null; // nicht merken: später geht es vielleicht wieder
        }
        finally
        {
            _drawing.Release();
        }
        lock (_lock)
        {
            if (_previews.Count >= MaxPreviews) _previews.Clear();
            _previews[key] = png;
        }
        return png;
    }

    /// <summary>Ist die Antwort ein PNG in der Größe eines Vorschaubilds? Ein riesiges Bild kostete beim Zeichnen den ganzen Speicher.</summary>
    private static bool IsPicture(byte[] data) =>
        data.Length is > 24 and < 16 * 1024 * 1024 && data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)) is > 0 and <= 4096 && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20)) is > 0 and <= 4096;

    /// <summary>Vergisst die Vorschaubilder: Eine Vorlage sieht auch dann anders aus, wenn sich ein verknüpftes Bild geändert hat.</summary>
    public void ForgetPreviews()
    {
        lock (_lock) _previews.Clear();
    }

    /// <summary>Inhalt einer Fassung.</summary>
    public Task<FileContent> RevisionAsync(string id, string revision, CancellationToken ct = default) =>
        connection.RunAsync(async (client, token) => (await client.Library.DownloadAsync(id, revision, ct: token).ConfigureAwait(false))!, ct);

    /// <summary>Benennt um; die Endung <c>.plakette</c> darf fehlen.</summary>
    public Task<FileDetail> RenameAsync(FileItem file, string name, CancellationToken ct = default)
    {
        var full = ServerUpload.TemplateName(name);
        return connection.RunAsync((client, token) => client.Library.RenameAsync(file.Id, full, file.Version, token), ct);
    }

    /// <summary>Verschiebt in einen anderen Ordner (null = oberste Ebene) und liefert die Datei am neuen Ort.</summary>
    public Task<FileDetail> MoveAsync(string id, string? folderId, CancellationToken ct = default) => connection.RunAsync(async (client, token) =>
    {
        await client.Library.MoveAsync(id, folderId, token).ConfigureAwait(false);
        return await client.Library.FileAsync(id, token).ConfigureAwait(false);
    }, ct);

    /// <summary>Legt die Datei in den Papierkorb des Servers.</summary>
    public Task DeleteAsync(FileItem file, CancellationToken ct = default) => connection.RunAsync((client, token) => client.Library.DeleteAsync(file.Id, file.Version, token), ct);

    /// <summary>Macht den Inhalt einer älteren Fassung zur neuesten.</summary>
    public Task<FileDetail> RollbackAsync(string id, string revision, string? comment, CancellationToken ct = default) =>
        connection.RunAsync((client, token) => client.Library.RollbackAsync(id, revision, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), token), ct);

    /// <summary>Führt einen Übergang der Freigabe ohne Unterschrift aus.</summary>
    public Task TransitAsync(string id, RevisionApproval revision, Transition transition, string? comment, CancellationToken ct = default)
    {
        if (transition.Signature) throw new ServerException(ServerProblem.Refused, ServerStrings.Server_Library_SignatureBrowser);
        return connection.RunAsync((client, token) => client.Approval.MoveAsync(id, revision, transition.To, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), token), ct);
    }

    /// <summary>Legt einen Ordner an.</summary>
    public Task<FolderItem> CreateFolderAsync(string? parentId, string name, CancellationToken ct = default) =>
        connection.RunAsync((client, token) => client.Library.CreateFolderAsync(parentId, name.Trim(), token), ct);

    /// <summary>Seite der Datei im Browser.</summary>
    public Task<Uri> PageOfAsync(FileItem file, CancellationToken ct = default) => connection.RunAsync((client, _) => Task.FromResult(client.PageOf(file)), ct);
}
