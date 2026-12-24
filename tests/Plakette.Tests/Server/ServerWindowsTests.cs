// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Library;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Server;

/// <summary>
/// Dokumente vom Server in mehreren Fenstern und auf mehreren Computern: Kein Fenster löscht oder ersetzt, was ein anderes noch
/// nicht übertragen hat, und ein zurückgefallener Server nimmt niemandem die letzte Kopie.
/// </summary>
public sealed class ServerWindowsTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly List<ServerConnection> _connections = [];

    public ServerWindowsTests() => _server.SignIn(_secrets);

    public void Dispose()
    {
        foreach (var connection in _connections) connection.Dispose();
        _temp.Dispose();
    }

    /// <summary>Ein Fenster; mit eigenem <paramref name="folder"/> ein anderer Computer.</summary>
    private ServerDocuments Window(string? folder = null)
    {
        var connection = new ServerConnection(folder ?? _temp.Path, () => _secrets, _server.Handler);
        connection.Configure(new PlaketteSettings { ServerUrl = FakeSetzerei.Url });
        _connections.Add(connection);
        return new ServerDocuments(connection, folder ?? _temp.Path);
    }

    /// <summary>Öffnet und zeigt die Datei in einem Reiter wie die App.</summary>
    private static async Task<ServerDocument> Show(ServerDocuments window, FakeFile file)
    {
        var document = await window.OpenAsync(file.Id);
        document.LoadedSha256 = ServerDocuments.Hash(File.ReadAllBytes(document.WorkFile));
        return document;
    }

    private static byte[] Save(ServerDocuments window, ServerDocument document, string text)
    {
        var bytes = FakeSetzerei.Label(text);
        File.WriteAllBytes(document.WorkFile, bytes);
        window.MarkSaved(document, bytes);
        return bytes;
    }

    private static string Info(ServerDocument document) => Path.Combine(document.Folder, ServerFiles.InfoName);

    [Fact]
    public async Task Einchecken_ersetzt_keinen_Zwischenstand_vom_anderen_Computer_auch_ohne_eigene_Aenderung()
    {
        var file = _server.AddLabel("Paket.plakette");
        var here = Window();
        var document = await Show(here, file);
        await here.CheckOutAsync(document);
        Save(here, document, "Vormittag hier");
        Assert.True(await here.TransferAsync(document));

        var there = Window(_temp.File("anderer-computer"));
        var other = await Show(there, file);
        var newer = Save(there, other, "Nachmittag dort");
        Assert.True(await there.TransferAsync(other));

        // Hier ist nichts geändert, der Stand auf dem Server aber neuer
        Assert.True(await here.RefreshAsync(document));
        Assert.Equal(ServerConflict.SavedElsewhere, document.Conflict);
        Assert.False(document.IsLocalOnly);
        Assert.Null(document.NewerRevision);
        await Assert.ThrowsAsync<ServerException>(() => here.CheckInAsync(document, null));
        Assert.Equal(newer, file.Working);
        Assert.Single(file.Revisions);
        // Auch ohne vorheriges Abgleichen und nach einem Neustart
        var again = Window();
        var reopened = again.Find(document.WorkFile)!;
        await Assert.ThrowsAsync<ServerException>(() => again.CheckInAsync(reopened, null));
        Assert.Equal(newer, file.Working);
        // Der Stand des Servers lässt sich laden; danach geht das Einchecken
        await here.LoadServerStateAsync(document);
        Assert.Equal(newer, File.ReadAllBytes(document.WorkFile));
        document.LoadedSha256 = ServerDocuments.Hash(newer);
        Assert.True(await here.CheckInAsync(document, null));
        Assert.Equal(newer, file.Latest.Content);
    }

    [Fact]
    public async Task Auschecken_und_Laden_im_zweiten_Fenster_ersetzen_nicht_den_nur_lokalen_Stand_des_ersten()
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var b = Window();
        var first = await Show(a, file);
        var second = await Show(b, file);
        await a.CheckOutAsync(first);
        _server.Offline = true;
        var mine = Save(a, first, "Nur hier");
        Assert.False(await a.TransferAsync(first));
        _server.Offline = false;

        Assert.True(await b.CheckOutAsync(second)); // anderer Inhalt als gezeigt: neu laden
        Assert.Equal(mine, File.ReadAllBytes(first.WorkFile));
        Assert.True(second.IsLocalOnly);
        // „Stand vom Server laden“ gilt nur dem, was dieses Fenster zeigt
        await Assert.ThrowsAsync<ServerException>(() => b.LoadServerStateAsync(second));
        await Assert.ThrowsAsync<ServerException>(() => b.DiscardAsync(second));
        Assert.Equal(mine, File.ReadAllBytes(first.WorkFile));
        Assert.Equal("Greta", file.LockedBy);

        Assert.True(await a.TransferAsync(first));
        Assert.Equal(mine, file.Working);
    }

    [Fact]
    public async Task Uebertragen_meldet_keinen_Erfolg_wenn_ein_anderes_Fenster_die_Datei_ersetzt_hat()
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var b = Window();
        var first = await Show(a, file);
        await a.CheckOutAsync(first);
        Save(a, first, "Eins");
        Assert.True(await a.TransferAsync(first));
        var second = await Show(b, file);
        Save(b, second, "Zwei");
        Assert.True(await b.TransferAsync(second));
        Assert.False(await a.TransferAsync(first));
        Assert.NotNull(first.Problem);
        await Assert.ThrowsAsync<ServerException>(() => a.CheckInAsync(first, null));
        Assert.Single(file.Revisions);
    }

    [Fact]
    public async Task Abmelden_loescht_nichts_was_ein_anderes_Fenster_geaendert_oder_offen_hat()
    {
        var file = _server.AddLabel("Paket.plakette");
        var viewed = _server.AddLabel("Regal.plakette");
        var a = Window();
        var b = Window();
        // B kennt die Dateien aus der Zeit, als es noch nichts Eigenes gab
        var stale = await b.OpenAsync(file.Id);
        await b.OpenAsync(viewed.Id);
        var first = await Show(a, file);
        var open = await Show(a, viewed);
        a.KeepOpen([first, open]);
        await a.CheckOutAsync(first);
        _server.Offline = true;
        var mine = Save(a, first, "Nur hier");
        await a.TransferAsync(first);

        await b.CleanAsync([]);
        Assert.Equal(mine, File.ReadAllBytes(first.WorkFile));
        Assert.True(File.Exists(open.WorkFile));
        Assert.True(File.Exists(Info(first)));
        Assert.Contains(await b.PendingAsync(all: true), d => d.WorkFile == stale.WorkFile);

        // Geschlossen und ohne Eigenes darf die Kopie weg
        a.KeepOpen([first]);
        await b.CleanAsync([]);
        Assert.False(File.Exists(open.WorkFile));
    }

    [Fact]
    public async Task Umbenannt_auf_dem_Server_bleibt_der_Ordner_solange_ein_anderes_Fenster_ihn_benutzt()
    {
        var file = _server.AddLabel("Alt.plakette");
        var a = Window();
        var b = Window();
        var first = await Show(a, file);
        a.KeepOpen([first]);
        file.Path = "Neu/Neuer Name.plakette";
        file.Version++;
        var second = await b.OpenAsync(file.Id);
        Assert.True(File.Exists(first.WorkFile));
        Assert.Equal(first.WorkFile, second.WorkFile);
        Assert.Equal("Neu/Neuer Name.plakette", second.ServerPath);
        await a.CheckOutAsync(first);
        var mine = Save(a, first, "Nach dem Umbenennen");
        Assert.True(await a.TransferAsync(first));
        Assert.Equal(mine, file.Working);
    }

    [Fact]
    public async Task Fehlt_die_gezeigte_Datei_gilt_nichts_als_uebertragen()
    {
        var file = _server.AddLabel("Alt.plakette");
        var a = Window();
        var first = await Show(a, file);
        await a.CheckOutAsync(first);
        // Wie wenn ein Fenster einer älteren Version den Ordner neu angelegt hätte
        var info = ServerFiles.Read(first.Folder)!;
        ServerFiles.Write(first.Folder, info with { LocalPath = "files/Neu.plakette" });
        File.WriteAllBytes(Path.Combine(first.Folder, "files", "Neu.plakette"), file.Latest.Content);
        Save(a, first, "Meins");
        Assert.False(await a.TransferAsync(first));
        Assert.True(first.IsLocalOnly);
    }

    [Theory]
    [InlineData("")]
    [InlineData("kein json")]
    public async Task Beschaedigte_Begleitdatei_kostet_keinen_eigenen_Stand(string content)
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        var a = Window();
        var document = await Show(a, file);
        await a.CheckOutAsync(document);
        var mine = Save(a, document, "Nur hier");
        File.WriteAllText(Info(document), content);

        var again = Window();
        await _connections[^1].LoadSignInAsync();
        var pending = Assert.Single(await again.PendingAsync());
        Assert.True(pending.IsLocalOnly);
        var opened = await again.OpenAsync(file.Id);
        Assert.Equal(mine, File.ReadAllBytes(opened.WorkFile));
        Assert.True(opened.IsLocalOnly);
        Assert.NotEqual(ServerConflict.None, opened.Conflict);
        Assert.False(await again.TransferAsync(opened));
        Assert.Null(file.Working);

        // Ohne eigenen Unterschied ist nichts zu fragen
        File.WriteAllBytes(opened.WorkFile, file.Latest.Content);
        File.WriteAllText(Info(document), content);
        var same = await Window().OpenAsync(file.Id);
        Assert.Equal((false, ServerConflict.None), (same.IsLocalOnly, same.Conflict));
    }

    [Fact]
    public async Task Zurueckgespielte_Sicherung_des_Servers_ersetzt_nicht_die_neuere_Fassung_hier()
    {
        var file = _server.AddLabel("Paket.plakette");
        var older = (file.Revisions.ToList(), file.Version);
        _server.AddRevision(file, FakeSetzerei.Label("Fassung 1.1"));
        var document = await Window().OpenAsync(file.Id);
        var newest = File.ReadAllBytes(document.WorkFile);
        file.Revisions.Clear();
        file.Revisions.AddRange(older.Item1);
        file.Version = older.Version;

        var again = Window();
        var opened = await again.OpenAsync(file.Id);
        Assert.Equal(newest, File.ReadAllBytes(opened.WorkFile));
        Assert.True(opened.IsLocalOnly);
        Assert.NotEqual(ServerConflict.None, opened.Conflict);
        // Das bleibt so, auch wenn der Server danach weiterzählt
        for (int i = 0; i < 3; i++) _server.AddRevision(file, FakeSetzerei.Label("Neu " + i));
        var later = Window();
        opened = await later.OpenAsync(file.Id);
        Assert.Equal(newest, File.ReadAllBytes(opened.WorkFile));
        await later.CleanAsync([]);
        Assert.True(File.Exists(opened.WorkFile));
        await later.LoadServerStateAsync(opened);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(opened.WorkFile));
        Assert.Equal(ServerConflict.None, opened.Conflict);
    }

    [Theory]
    [InlineData(false, "checkedIn")]
    [InlineData(true, "saved")]
    public async Task Ersetzt_der_Server_eine_Fassung_unter_ihrer_Nummer_ist_das_eine_neuere_und_keine_Sicherung(bool versioning, string origin)
    {
        _server.Versioning = versioning;
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var document = await Show(a, file);
        _server.ReplaceRevision(file, FakeSetzerei.Label("Von Otto"), origin);
        Assert.True(await a.RefreshAsync(document));
        Assert.Equal((ServerConflict.None, false, "1.0"), (document.Conflict, document.IsLocalOnly, document.NewerRevision));
        await a.RefreshAsync(document);
        Assert.Equal((ServerConflict.None, "1.0"), (document.Conflict, document.NewerRevision));
        // Beim nächsten Öffnen kommt sie wie jede neuere
        var opened = await Window().OpenAsync(file.Id);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(opened.WorkFile));
        Assert.True(opened.IsUnchangedRevision);
    }

    [Fact]
    public async Task Dieselbe_Nummer_fuer_eine_andere_Fassung_nach_einer_Sicherung_ersetzt_nichts()
    {
        var file = _server.AddLabel("Paket.plakette");
        var before = file.Revisions.ToList();
        _server.AddRevision(file, FakeSetzerei.Label("Fassung 1.1 vorher"));
        var newest = File.ReadAllBytes((await Window().OpenAsync(file.Id)).WorkFile);
        // Zurückgespielt, und jemand hat seither weitergearbeitet
        file.Revisions.Clear();
        file.Revisions.AddRange(before);
        _server.AddRevision(file, FakeSetzerei.Label("Fassung 1.1 danach"));
        var opened = await Window().OpenAsync(file.Id);
        Assert.Equal(ServerConflict.Behind, opened.Conflict);
        Assert.Equal(newest, File.ReadAllBytes(opened.WorkFile));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Auf_dem_Server_geloescht_laesst_sich_der_eigene_Stand_nach_dem_Neustart_oeffnen(bool noticed)
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var document = await Show(a, file);
        await a.CheckOutAsync(document);
        var mine = Save(a, document, "Zwischenstand");
        await a.TransferAsync(document);
        _server.Files.Remove(file);
        if (noticed) await a.RefreshAsync(document);

        var opened = await Window().OpenAsync(file.Id);
        Assert.Equal(ServerConflict.Gone, opened.Conflict);
        Assert.True(opened.IsLocalOnly);
        Assert.Equal(mine, File.ReadAllBytes(opened.WorkFile));

        // Ohne Eigenes bleibt es dabei: gibt es nicht mehr
        var other = _server.AddLabel("Regal.plakette");
        await Window().OpenAsync(other.Id);
        _server.Files.Remove(other);
        await Assert.ThrowsAsync<ServerException>(() => Window().OpenAsync(other.Id));
    }

    [Fact]
    public async Task Zurueckgespielte_Sicherung_ersetzt_nicht_den_neueren_Zwischenstand_hier()
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var document = await Show(a, file);
        await a.CheckOutAsync(document);
        Save(a, document, "Eins");
        await a.TransferAsync(document);
        var older = (file.Working, file.SavedAt, file.Version);
        var mine = Save(a, document, "Zwei");
        await a.TransferAsync(document);
        (file.Working, file.SavedAt, file.Version) = older;

        var again = Window();
        var opened = await again.OpenAsync(file.Id);
        Assert.Equal(mine, File.ReadAllBytes(opened.WorkFile));
        Assert.True(opened.IsLocalOnly);
        Assert.NotEqual(ServerConflict.None, opened.Conflict);
    }

    [Fact]
    public async Task Als_neue_Datei_gespeichert_loescht_nicht_den_neueren_Stand_des_anderen_Fensters()
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var b = Window();
        var first = await Show(a, file);
        await a.CheckOutAsync(first);
        Save(a, first, "Eins");
        await a.TransferAsync(first);
        var second = await Show(b, file);
        FakeSetzerei.Release(file);
        await a.RefreshAsync(first);
        Assert.Equal(ServerConflict.LockLost, first.Conflict);
        await b.RefreshAsync(second);
        var newer = Save(b, second, "Zwei");
        await a.AbandonAsync(first, first.LoadedSha256);
        Assert.Equal(newer, File.ReadAllBytes(second.WorkFile));
        Assert.True(File.Exists(Info(second)));
    }

    [Fact]
    public async Task Auf_dem_Server_geloescht_bleibt_der_uebertragene_Zwischenstand_hier_erhalten()
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var document = await Show(a, file);
        await a.CheckOutAsync(document);
        var mine = Save(a, document, "Zwischenstand");
        await a.TransferAsync(document);
        _server.Files.Remove(file);
        await a.RefreshAsync(document);
        Assert.Equal(ServerConflict.Gone, document.Conflict);

        var again = Window();
        await _connections[^1].LoadSignInAsync();
        Assert.Single(await again.PendingAsync());
        await again.CleanAsync([]);
        Assert.Equal(mine, File.ReadAllBytes(document.WorkFile));
    }

    [Fact]
    public async Task Gemerkte_Zaehlerstaende_ueberleben_das_Aufraeumen_und_Umbenennen()
    {
        var file = _server.AddLabel("Paket.plakette");
        var a = Window();
        var document = await a.OpenAsync(file.Id);
        DynamicValues.Write(document.WorkFile, new Dictionary<string, RememberedValue> { ["Nr"] = new("57", 0, null) });
        await a.CleanAsync([]);
        Assert.False(File.Exists(document.WorkFile));
        document = await a.OpenAsync(file.Id);
        Assert.Equal("57", DynamicValues.Read(document.WorkFile)["Nr"].Value);
        file.Path = "Versand/Anders.plakette";
        file.Version++;
        document = await a.OpenAsync(file.Id);
        Assert.Equal("Anders.plakette", Path.GetFileName(document.WorkFile));
        Assert.Equal("57", DynamicValues.Read(document.WorkFile)["Nr"].Value);
    }
}
