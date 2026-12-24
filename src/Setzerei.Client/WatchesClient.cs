// SPDX-License-Identifier: MIT
namespace Setzerei.Client;

/// <summary>Was die Person beobachtet. Neuigkeiten sieht sie auch im Browser und, wenn gewünscht, als Mail.</summary>
public sealed class WatchesClient
{
    private readonly SetzereiClient _client;

    internal WatchesClient(SetzereiClient client) => _client = client;

    /// <summary>Beobachtete Dateien und Ordner.</summary>
    public async Task<IReadOnlyList<WatchItem>> ListAsync(CancellationToken ct = default) => (await _client.GetAsync<ItemList<WatchItem>>("me/watches", ct).ConfigureAwait(false)).Items;

    /// <summary>Beobachtet eine Datei; <paramref name="mail"/> schickt Neuigkeiten auch als Mail.</summary>
    public Task WatchFileAsync(string fileId, bool mail = false, CancellationToken ct = default) => _client.SendAsync(HttpMethod.Put, $"me/watches/file/{SetzereiClient.Part(fileId)}", new { mail }, ct);

    /// <summary>Beobachtet einen Ordner mit allem darunter.</summary>
    public Task WatchFolderAsync(string folderId, bool mail = false, CancellationToken ct = default) => _client.SendAsync(HttpMethod.Put, $"me/watches/folder/{SetzereiClient.Part(folderId)}", new { mail }, ct);

    /// <summary>Beobachtet nicht länger.</summary>
    public Task RemoveAsync(WatchItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _client.SendAsync(HttpMethod.Delete, $"me/watches/{SetzereiClient.Part(item.Kind)}/{SetzereiClient.Part(item.Id)}", null, ct);
    }

    /// <summary>Änderungen anderer an Beobachtetem, neueste zuerst.</summary>
    public Task<WatchNews> NewsAsync(CancellationToken ct = default) => _client.GetAsync<WatchNews>("me/watches/news", ct);

    /// <summary>Merkt alles bis <see cref="WatchNews.Position"/> als gesehen.</summary>
    public Task SeenAsync(long position, CancellationToken ct = default) => _client.SendAsync(HttpMethod.Post, "me/watches/seen", new { position }, ct);
}

/// <summary>Beobachtete Datei oder beobachteter Ordner.</summary>
/// <param name="Kind"><c>file</c> oder <c>folder</c>.</param>
/// <param name="Id">Kennung.</param>
/// <param name="Name">Name; <c>null</c>, wenn es sie für die Person nicht mehr gibt.</param>
/// <param name="Path">Pfad.</param>
/// <param name="Mail">Auch als Mail.</param>
/// <param name="CreatedAt">Beobachtet seit.</param>
public sealed record WatchItem(string Kind, string Id, string? Name, string? Path, bool Mail, DateTimeOffset CreatedAt);

/// <summary>Neuigkeiten.</summary>
/// <param name="Items">Neueste zuerst.</param>
/// <param name="Unseen">Wie viele neu sind.</param>
/// <param name="Position">Stand für <see cref="WatchesClient.SeenAsync"/>.</param>
public sealed record WatchNews(IReadOnlyList<WatchChange> Items, int Unseen, long Position);

/// <summary>Eine Neuigkeit.</summary>
/// <param name="Change">Änderung.</param>
/// <param name="Path">Ordner, in dem sie geschah.</param>
/// <param name="Unseen">Noch nicht gesehen.</param>
public sealed record WatchChange(LibraryChange Change, string Path, bool Unseen);
