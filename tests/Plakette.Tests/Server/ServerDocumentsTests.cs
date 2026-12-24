// SPDX-License-Identifier: MIT
using System.Net;
using System.Text;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Server;

/// <summary>Dokumente vom Server ohne Oberfläche: Arbeitsdatei, Übertragen, Einchecken, Konflikte, verlorene Antworten, fremde Pfade.</summary>
public sealed class ServerDocumentsTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly List<ServerConnection> _connections = [];

    public ServerDocumentsTests() => _server.SignIn(_secrets);

    public void Dispose()
    {
        foreach (var connection in _connections) connection.Dispose();
        _temp.Dispose();
    }

    /// <summary>Dienst wie nach einem Neustart: neue Verbindung, gleicher Datenordner.</summary>
    private ServerDocuments Start(string? folder = null, IModuleSecretStore? secrets = null)
    {
        var connection = new ServerConnection(folder ?? _temp.Path, () => secrets ?? _secrets, _server.Handler);
        connection.Configure(new PlaketteSettings { ServerUrl = FakeSetzerei.Url });
        _connections.Add(connection);
        return new ServerDocuments(connection, folder ?? _temp.Path);
    }

    /// <summary>Speichert wie die App.</summary>
    private static byte[] Save(ServerDocuments documents, ServerDocument document, string text)
    {
        var bytes = FakeSetzerei.Label(text);
        File.WriteAllBytes(document.WorkFile, bytes);
        documents.MarkSaved(document, bytes);
        return bytes;
    }

    [Fact]
    public async Task Voller_Kreis_oeffnen_auschecken_speichern_einchecken()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        Assert.Equal(("Versand/Paket.plakette", "Paket.plakette", "etiketten.example/Versand/Paket.plakette"), (document.ServerPath, document.Name, document.DisplayPath));
        Assert.Equal("Paket.plakette", Path.GetFileName(document.WorkFile));
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        Assert.True(document.IsUnchangedRevision);
        Assert.False(document.IsCheckedOut);
        Assert.Same(document, documents.Find(document.WorkFile));

        Assert.False(await documents.CheckOutAsync(document));
        Assert.True(document.IsCheckedOut);
        Assert.Equal("Greta", file.LockedBy);

        var mine = Save(documents, document, "Neu");
        Assert.Equal(ServerSync.LocalOnly, document.Sync);
        Assert.True(await documents.TransferAsync(document));
        Assert.Equal(mine, file.Working);
        Assert.False(document.IsUnchangedRevision);

        Assert.True(await documents.CheckInAsync(document, "Text geändert"));
        Assert.Equal((2, "Text geändert"), (file.Revisions.Count, file.Latest.Comment));
        Assert.Equal(mine, file.Latest.Content);
        Assert.Null(file.LockedBy);
        Assert.True(document.IsUnchangedRevision);
        Assert.Equal("1.1", document.Info.Revision);
        Assert.Empty(await documents.PendingAsync());
    }

    [Fact]
    public async Task Ohne_Netz_bleibt_der_Stand_lokal_und_wird_nach_dem_Neustart_uebertragen()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        _server.Offline = true;
        var mine = Save(documents, document, "Unterwegs");
        Assert.False(await documents.TransferAsync(document));
        Assert.Equal(ServerSync.LocalOnly, document.Sync);
        Assert.Contains("etiketten.example", document.Problem);

        var again = Start();
        await _connections[^1].LoadSignInAsync();
        var pending = Assert.Single(await again.PendingAsync());
        Assert.Equal(ServerSync.LocalOnly, pending.Sync);
        Assert.True(pending.IsCheckedOut);
        Assert.Equal(1, await again.TransferPendingAsync());
        _server.Offline = false;
        Assert.Equal(0, await again.TransferPendingAsync());
        Assert.Equal(mine, file.Working);
        Assert.Empty(await again.PendingAsync());
    }

    [Fact]
    public async Task Ohne_Netz_oeffnet_sich_die_vorhandene_Kopie()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        await documents.OpenAsync(file.Id);
        _server.Offline = true;
        var document = await documents.OpenAsync(file.Id);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        var other = _server.AddLabel("Anderes.plakette");
        Assert.Equal(ServerProblem.Offline, (await Assert.ThrowsAsync<ServerException>(() => documents.OpenAsync(other.Id))).Problem);
    }

    [Fact]
    public async Task Erneutes_Oeffnen_ueberschreibt_nie_einen_nicht_uebertragenen_Stand()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        var mine = Save(documents, document, "Meins");
        var again = Start();
        var opened = await again.OpenAsync(file.Id);
        Assert.Equal(mine, File.ReadAllBytes(opened.WorkFile));
        Assert.Equal((ServerSync.LocalOnly, ServerConflict.None), (opened.Sync, opened.Conflict));
    }

    [Fact]
    public async Task Geloeste_Sperre_ist_ein_Konflikt_und_laesst_sich_wieder_auschecken()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        // Auch ein schon übertragener Zwischenstand ist mit der Sperre weg
        var mine = Save(documents, document, "Meins");
        Assert.True(await documents.TransferAsync(document));
        FakeSetzerei.Release(file);
        Assert.True(await documents.RefreshAsync(document));
        Assert.Equal((ServerConflict.LockLost, ServerSync.LocalOnly), (document.Conflict, document.Sync));
        Assert.False(await documents.TransferAsync(document));
        Assert.Null(file.Working);
        Assert.Equal(mine, File.ReadAllBytes(document.WorkFile));

        Assert.True(await documents.CheckOutAgainAsync(document));
        Assert.Equal(mine, file.Working);
        Assert.Equal(ServerConflict.None, document.Conflict);
    }

    [Fact]
    public async Task Neue_Fassung_von_anderen_wird_nie_ueberschrieben()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        var mine = Save(documents, document, "Meins");
        FakeSetzerei.Release(file);
        _server.AddRevision(file, FakeSetzerei.Label("Von Otto"));

        Assert.False(await documents.TransferAsync(document));
        Assert.Equal(ServerConflict.NewRevision, document.Conflict);
        // Auch nach erneutem Auschecken bleibt es ein Konflikt
        Assert.False(await documents.CheckOutAgainAsync(document));
        Assert.Equal(ServerConflict.NewRevision, document.Conflict);
        await Assert.ThrowsAsync<ServerException>(() => documents.CheckInAsync(document, "x"));
        Assert.Equal(2, file.Revisions.Count);
        Assert.Null(file.Working);
        Assert.Equal(mine, File.ReadAllBytes(document.WorkFile));
        Assert.Equal(file.Latest.Content, (await documents.ServerContentAsync(document)).Bytes);

        await documents.LoadServerStateAsync(document);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        Assert.Equal((ServerConflict.None, ServerSync.Transferred), (document.Conflict, document.Sync));
    }

    [Fact]
    public async Task Zwischenstand_vom_anderen_Computer_faellt_auf()
    {
        var file = _server.AddLabel("Paket.plakette");
        var here = Start();
        var mine = await here.OpenAsync(file.Id);
        await here.CheckOutAsync(mine);
        var there = Start(_temp.File("anderer-computer"));
        var other = await there.OpenAsync(file.Id);
        var theirs = Save(there, other, "Vom Laptop");
        Assert.True(await there.TransferAsync(other));

        var local = Save(here, mine, "Vom Büro");
        Assert.False(await here.TransferAsync(mine));
        Assert.Equal(ServerConflict.SavedElsewhere, mine.Conflict);
        Assert.False(await here.TransferAsync(mine));
        Assert.Equal(theirs, file.Working);
        Assert.Equal(local, File.ReadAllBytes(mine.WorkFile));
        await here.LoadServerStateAsync(mine);
        Assert.Equal(theirs, File.ReadAllBytes(mine.WorkFile));
        Save(here, mine, "Danach");
        Assert.True(await here.TransferAsync(mine));
    }

    [Fact]
    public async Task Verlorene_Antworten_fuehren_nicht_zu_falschen_Konflikten()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        Save(documents, document, "Eins");
        _server.LoseAnswers = "/working-copy";
        Assert.False(await documents.TransferAsync(document));
        _server.LoseAnswers = null;
        Assert.True(await documents.TransferAsync(document));
        Assert.Equal(1, _server.Requests.Count(r => r.StartsWith("PUT ", StringComparison.Ordinal)));

        Save(documents, document, "Zwei");
        _server.LoseAnswers = "/checkin";
        Assert.True(await documents.CheckInAsync(document, null));
        Assert.Equal(2, file.Revisions.Count);
        Assert.True(document.IsUnchangedRevision);
    }

    [Fact]
    public async Task Verwerfen_und_abgelehntes_Einchecken()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        var mine = Save(documents, document, "Meins");
        _server.CommentRequired = true;
        var ex = await Assert.ThrowsAsync<ServerException>(() => documents.CheckInAsync(document, " "));
        Assert.Equal("Ein Kommentar fehlt.", ex.Message);
        Assert.Equal((ServerSync.LocalOnly, "Ein Kommentar fehlt."), (document.Sync, document.Problem));
        Assert.Equal(mine, File.ReadAllBytes(document.WorkFile));

        await documents.DiscardAsync(document);
        Assert.Null(file.LockedBy);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        Assert.Equal(ServerSync.Transferred, document.Sync);
    }

    [Fact]
    public async Task Ausgecheckt_von_jemand_anderem_und_fehlendes_Recht()
    {
        var file = _server.AddLabel("Paket.plakette");
        (file.LockedBy, file.LockedSince) = ("Otto", _server.Now);
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        Assert.Equal((false, "Otto"), (document.IsCheckedOut, document.Info.Lock?.By));
        var ex = await Assert.ThrowsAsync<ServerException>(() => documents.CheckOutAsync(document));
        Assert.Contains("Otto", ex.Message);

        var denied = _server.AddLabel("Fertig.plakette");
        denied.CheckOutDenied = "library.locked";
        var second = await documents.OpenAsync(denied.Id);
        Assert.Equal((false, "Text zu library.locked"), (second.Info.CanCheckOut, second.Info.CheckOutProblem));
    }

    [Fact]
    public async Task Auschecken_laedt_eine_neuere_Fassung_und_Abgleichen_aendert_den_Inhalt_nie()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        var before = File.ReadAllBytes(document.WorkFile);
        _server.AddRevision(file, FakeSetzerei.Label("Neuer"));
        await documents.RefreshAsync(document);
        Assert.Equal("1.1", document.NewerRevision);
        Assert.Equal(before, File.ReadAllBytes(document.WorkFile));
        Assert.True(await documents.CheckOutAsync(document));
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        Assert.Null(document.NewerRevision);
    }

    [Fact]
    public async Task Geloeschte_Datei_laesst_den_eigenen_Stand_liegen()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        var mine = Save(documents, document, "Meins");
        _server.Files.Remove(file);
        Assert.False(await documents.TransferAsync(document));
        Assert.Equal(ServerConflict.Gone, document.Conflict);
        Assert.Equal(mine, File.ReadAllBytes(document.WorkFile));
        await documents.CleanAsync([]);
        Assert.True(File.Exists(document.WorkFile));
        await documents.AbandonAsync(document, document.WorkSha256);
        Assert.False(File.Exists(document.WorkFile));
        Assert.Empty(await documents.PendingAsync(all: true));
    }

    [Fact]
    public async Task Bilder_und_Tabellen_kommen_mit_und_verlassen_den_Ordner_nie()
    {
        var logo = _server.Add("Bilder/Logo.png", [1, 2, 3]);
        var table = _server.Add("Versand/Artikel.csv", "a;b"u8.ToArray());
        var file = _server.AddLabel("Versand/Paket.plakette");
        var evil = _server.Add("boese.txt", "böse"u8.ToArray());
        file.References.AddRange([("../Bilder/Logo.png", logo.Id), ("Artikel.csv", table.Id), ("fehlt.png", null),
            ("../../../../ausbruch.txt", evil.Id), ("..\\..\\..\\ausbruch.txt", evil.Id), ("C:/Windows/ausbruch.txt", evil.Id), ("//rechner/teil/x", evil.Id), ("/etc/x", evil.Id),
            ("NUL", evil.Id), ("a.txt:strom", evil.Id), ("Paket.plakette", evil.Id)]);
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        var folder = Path.GetDirectoryName(document.WorkFile)!;
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(folder, "..", "Bilder", "Logo.png")));
        Assert.Equal("a;b", File.ReadAllText(Path.Combine(folder, "Artikel.csv")));
        Assert.Equal(9, document.MissingReferences.Count);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        Assert.DoesNotContain(Directory.EnumerateFiles(_temp.Path, "*", SearchOption.AllDirectories), f => f.Contains("ausbruch", StringComparison.Ordinal));
        // Auch ein Bild daneben gehört zum Dokument
        Assert.Same(document, documents.Find(Path.GetFullPath(Path.Combine(folder, "..", "Bilder", "Logo.png"))));

        // Beim zweiten Mal nur, was sich geändert hat
        _server.ForgetRequests();
        _server.AddRevision(logo, [4]);
        await documents.OpenAsync(file.Id);
        Assert.Equal([4], File.ReadAllBytes(Path.Combine(folder, "..", "Bilder", "Logo.png")));
    }

    [Theory]
    [InlineData("../../ausbruch.plakette")]
    [InlineData("Ordner/../../../ausbruch.plakette")]
    [InlineData("CON/NUL.plakette")]
    [InlineData("a:b/c?.plakette")]
    [InlineData("Ordner /Name..plakette")]
    [InlineData("C:\\Windows\\ausbruch.plakette")]
    public async Task Boese_Pfade_vom_Server_bleiben_im_Ordner(string path)
    {
        var file = _server.AddLabel(path);
        var document = await Start().OpenAsync(file.Id);
        Assert.StartsWith(Path.Combine(_temp.Path, "server") + Path.DirectorySeparatorChar, document.WorkFile, StringComparison.Ordinal);
        Assert.Equal(file.Latest.Content, File.ReadAllBytes(document.WorkFile));
        Assert.True(ServerFiles.Contains(document.WorkFile));
    }

    [Fact]
    public async Task Umbenannt_auf_dem_Server_aendert_die_Anzeige_und_verschiebt_die_Kopie_erst_beim_Oeffnen()
    {
        var file = _server.AddLabel("Versand/Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        var old = document.WorkFile;
        file.Path = "Archiv/2026/Karton.plakette";
        await documents.RefreshAsync(document);
        Assert.Equal(("Karton.plakette", old), (document.Name, document.WorkFile));
        var reopened = await documents.OpenAsync(file.Id);
        Assert.Equal("Karton.plakette", Path.GetFileName(reopened.WorkFile));
        Assert.False(File.Exists(old));
        // Der alte Pfad („zuletzt verwendet“) führt weiter zum Dokument
        Assert.Same(reopened, documents.Find(old));
    }

    [Fact]
    public async Task Stand_einer_anderen_Person_wird_nie_unter_fremdem_Namen_uebertragen()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        Save(documents, document, "Von Greta");
        _server.SignIn(_secrets, "Otto");
        var otto = Start();
        await _connections[^1].LoadSignInAsync();
        Assert.Empty(await otto.PendingAsync());
        var foreign = Assert.Single(await otto.PendingAsync(all: true));
        Assert.False(otto.IsCurrent(foreign));
        Assert.False(await otto.TransferAsync(foreign));
        Assert.Contains("Greta", foreign.Problem);
        Assert.Null(file.Working);
    }

    [Fact]
    public async Task Aufraeumen_laesst_Eigenes_und_Offenes_liegen()
    {
        var documents = Start();
        var clean = await documents.OpenAsync(_server.AddLabel("Sauber.plakette").Id);
        var open = await documents.OpenAsync(_server.AddLabel("Offen.plakette").Id);
        var held = await documents.OpenAsync(_server.AddLabel("Ausgecheckt.plakette").Id);
        await documents.CheckOutAsync(held);
        await documents.CleanAsync([open.WorkFile], TimeSpan.FromDays(30));
        Assert.True(File.Exists(clean.WorkFile));
        await documents.CleanAsync([open.WorkFile]);
        Assert.False(File.Exists(clean.WorkFile));
        Assert.True(File.Exists(open.WorkFile));
        Assert.True(File.Exists(held.WorkFile));
        Assert.True(documents.IsInternal(clean.WorkFile));
        Assert.Null(documents.Find(clean.WorkFile));
    }

    [Fact]
    public async Task Speichern_waehrend_der_Uebertragung_kommt_auch_noch_an()
    {
        var file = _server.AddLabel("Paket.plakette");
        var documents = Start();
        var document = await documents.OpenAsync(file.Id);
        await documents.CheckOutAsync(document);
        Save(documents, document, "Eins");
        byte[] second = [];
        bool once = false;
        _server.Before = r =>
        {
            if (r.Path.EndsWith("/working-copy", StringComparison.Ordinal) && !once)
            {
                once = true;
                second = Save(documents, document, "Zwei");
            }
            return Task.CompletedTask;
        };
        Assert.True(await documents.TransferAsync(document));
        Assert.Equal(second, file.Working);
        Assert.Equal(ServerSync.Transferred, document.Sync);
    }

    [Fact]
    public async Task Befehlszeile_KI_und_Importe_schreiben_nie_in_eine_Arbeitsdatei()
    {
        var file = _server.AddLabel("Paket.plakette");
        var document = await Start().OpenAsync(file.Id);
        var before = File.ReadAllBytes(document.WorkFile);
        var label = LabelFile.Load(document.WorkFile);
        Assert.Throws<LabelFileException>(() => LabelFile.Save(label, document.WorkFile));
        Assert.Throws<LabelFileException>(() => LabelFile.Save(label, Path.Combine(Path.GetDirectoryName(document.WorkFile)!, "neu.plakette")));
        Assert.Equal(before, File.ReadAllBytes(document.WorkFile));
        Assert.Null(ServerFiles.FolderOf(_temp.File("server", "x", "y.plakette")));
        Assert.Equal(_temp.File("a.plakette"), ServerFiles.DisplayPath(_temp.File("a.plakette")));
    }

    [WindowsFact]
    public async Task Ordner_ist_unter_Windows_nur_fuer_den_Benutzer_lesbar()
    {
        if (!OperatingSystem.IsWindows()) return;
        await Start().OpenAsync(_server.AddLabel("Paket.plakette").Id);
        var rules = new DirectoryInfo(_temp.File("server")).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
        Assert.Equal(3, rules.Count);
        foreach (System.Security.AccessControl.FileSystemAccessRule rule in rules) Assert.False(rule.IdentityReference.Value is "S-1-1-0" or "S-1-5-32-545" or "S-1-5-11");
    }

    [NotWindowsFact]
    public async Task Ordner_ist_unter_Unix_nur_fuer_den_Benutzer_lesbar()
    {
        if (OperatingSystem.IsWindows()) return;
        var document = await Start().OpenAsync(_server.AddLabel("Paket.plakette").Id);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_temp.File("server")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(document.WorkFile));
    }
}
