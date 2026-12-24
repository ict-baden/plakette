// SPDX-License-Identifier: MIT
using System.Net;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Setzerei.Client;

namespace Plakette.Tests.Server;

/// <summary>Eine neue Vorlage auf den Server legen: Verweise finden, mitnehmen oder nennen, nie überschreiben, nach Fehlern aufräumen.</summary>
public sealed class ServerUploadTests : IDisposable
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly FakeLibrary _library;
    private readonly ServerConnection _connection;

    public ServerUploadTests()
    {
        _library = new FakeLibrary(_server);
        var secrets = new MemorySecretStore();
        _server.SignIn(secrets);
        _connection = new ServerConnection(_temp.File("daten"), () => secrets, _server.Handler);
        _connection.Configure(new PlaketteSettings { ServerUrl = FakeSetzerei.Url });
    }

    public void Dispose()
    {
        _connection.Dispose();
        _temp.Dispose();
    }

    private string Folder => Path.GetDirectoryName(_temp.File("x"))!;

    private string Write(string name, byte[] content)
    {
        var path = Path.Combine(Folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private LabelDocument Label(params string[] images)
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        for (int i = 0; i < images.Length; i++) document.Items.Add(new ImageItem { Id = $"bild{i:0000}", Path = images[i], WidthMm = 5, HeightMm = 5 });
        LabelImages.SetBaseDirectory(document, Folder);
        return document;
    }

    private Task<ServerSaved> Save(LabelDocument document, string name = "Neu", FolderItem? folder = null, Action<ServerLinkedFile>? choose = null)
    {
        var links = ServerUpload.LinksOf(document, Folder, _connection.Address);
        if (choose is not null) foreach (var link in links) choose(link);
        return ServerUpload.SaveNewAsync(_connection, document, links, folder, name);
    }

    private LabelDocument Stored(string path) => LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(_server.Files.Single(f => f.Path == path).Latest.Content));

    private static List<string?> Paths(LabelDocument document) => [.. document.Items.OfType<ImageItem>().Select(i => i.Path)];

    [Fact]
    public void Verweise_nach_Ort_und_jede_Datei_einmal()
    {
        var logo = Write("Logo.png", Png);
        var document = Label("Logo.png", logo, "Fehlt.png", "Bilder/{Nr}.png", @"\\rechner\bilder\Siegel.png", "data:image/png;base64,AAAA");
        document.PrimaryLabel.Databases.Add(new DatabaseSource { Name = "A", Connection = new DatabaseConnection { FilePath = Write("Artikel.csv", "Nr\n1\n"u8.ToArray()) } });

        var links = ServerUpload.LinksOf(document, Folder, _connection.Address);

        Assert.Equal(["Artikel.csv", "Logo.png"], links.Where(l => l.Place == ServerLinkPlace.Local).Select(l => l.Name));
        Assert.All(links, l => Assert.Equal(l.Place == ServerLinkPlace.Local, l.Upload));
        Assert.Equal("Siegel.png", Assert.Single(links, l => l.Place == ServerLinkPlace.Remote).Name);
        Assert.Equal("Fehlt.png", Assert.Single(links, l => l.Place == ServerLinkPlace.Missing).Name);
        Assert.Single(links, l => l.Place == ServerLinkPlace.ByValue);
        Assert.Equal(5, links.Count);
    }

    [Fact]
    public async Task Bilder_und_Tabellen_gehen_mit_und_kein_Pfad_dieses_Computers()
    {
        var document = Label(Write("Logo.png", Png), @"Bilder\Siegel.png", "Fehlt.png");
        Write(@"Bilder\Siegel.png", [.. Png, 1]);
        document.PrimaryLabel.Databases.Add(new DatabaseSource { Name = "A", Connection = new DatabaseConnection { FilePath = Write("Artikel.csv", "Nr\n1\n"u8.ToArray()) } });
        _library.Folders.Add("Lager");
        var folder = new FolderItem { Id = "d-Lager", Name = "Lager", Path = "Lager" };

        var saved = await Save(document, folder: folder);

        Assert.Equal(["Lager/Artikel.csv", "Lager/Bilder/Siegel.png", "Lager/Logo.png", "Lager/Neu.plakette"], _server.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal("Lager/Neu.plakette", saved.File.Path);
        Assert.Equal(["Fehlt.png"], saved.Missing);
        Assert.Empty(saved.Renamed);
        var stored = Stored("Lager/Neu.plakette");
        Assert.Equal(["Logo.png", "Bilder/Siegel.png", "Fehlt.png"], Paths(stored));
        Assert.Equal("Artikel.csv", stored.PrimaryLabel.Databases[0].Connection!.FilePath);
        // Die Vorlage kommt zuletzt: Vorher fehlten dem Server ihre Bilder
        Assert.EndsWith(".plakette", _server.Files[^1].Path);
    }

    private static LabelDocument Tracing(params string[] paths)
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        foreach (var path in paths) document.Items.Add(new TracingImageItem { Id = $"vorlage{document.Items.Count}", Path = path });
        return document;
    }

    [Fact]
    public async Task Nachzeichenbild_steht_zur_Wahl_und_nur_ein_Bild_kommt_in_die_Vorlage()
    {
        using var elsewhere = new TempFolder();
        var secret = elsewhere.File("schluessel.txt");
        File.WriteAllText(secret, "streng geheim, kein Bild");
        var broken = Write("Kaputt.png", Png[..12]);
        var photo = elsewhere.File("Foto.png");
        File.WriteAllBytes(photo, Png);
        var document = Tracing(secret, broken, photo, Write("Skizze.png", [.. Png, 1]), "Fehlt.png");
        LabelImages.SetBaseDirectory(document, Folder);

        var links = ServerUpload.LinksOf(document, Folder, _connection.Address);
        Assert.Equal((ServerLinkPlace.NotImage, false), (links.Single(l => l.Name == "schluessel.txt").Place, links.Single(l => l.Name == "schluessel.txt").Upload));
        Assert.Equal((photo, false), (links.Single(l => l.Name == "Foto.png").File, links.Single(l => l.Name == "Foto.png").Upload));
        Assert.True(links.Single(l => l.Name == "Skizze.png").Upload);

        // Auch wer alles anhakt, verschickt nur Bilder
        var saved = await Save(document, choose: l => l.Upload = l.Name != "Foto.png");
        Assert.Equal(["Fehlt.png", "Foto.png", "Kaputt.png", "schluessel.txt"], saved.Missing.Order(StringComparer.Ordinal));
        var text = System.Text.Encoding.UTF8.GetString(Assert.Single(_server.Files).Latest.Content);
        Assert.DoesNotContain(Convert.ToBase64String(File.ReadAllBytes(secret)), text);
        Assert.DoesNotContain("schluessel", text);
        var stored = Stored("Neu.plakette");
        Assert.All(stored.Items.OfType<TracingImageItem>(), i => Assert.Null(i.Path));
        Assert.Equal(Convert.ToBase64String([.. Png, 1]), Assert.Single(stored.Assets).Data);
        Assert.Single(stored.Items.OfType<TracingImageItem>(), i => i.AssetId is not null);
    }

    [Fact]
    public async Task Vorgeschlagen_wird_nur_was_bei_der_Vorlage_liegt()
    {
        using var elsewhere = new TempFolder();
        var photo = elsewhere.File("Logo.png");
        File.WriteAllBytes(photo, Png);
        var list = elsewhere.File("Kunden.csv");
        File.WriteAllText(list, "Name\nAnna\n");
        var document = Label(photo, Write("Bilder/Siegel.png", Png), list, "../" + Path.GetFileName(Path.GetDirectoryName(photo)!) + "/Logo.png");
        document.PrimaryLabel.Databases.Add(new DatabaseSource { Name = "A", Connection = new DatabaseConnection { FilePath = list } });

        var links = ServerUpload.LinksOf(document, Folder, _connection.Address);
        Assert.Equal("Siegel.png", Assert.Single(links, l => l.Upload).Name);
        // Als Tabelle steht die Liste zur Wahl, als Bild nicht
        Assert.Equal([ServerLinkPlace.Local, ServerLinkPlace.NotImage], links.Where(l => l.Name == "Kunden.csv").Select(l => l.Place));
        Assert.Equal(["Neu.plakette", "Siegel.png"], (await Files()).Order(StringComparer.Ordinal));

        async Task<IEnumerable<string>> Files()
        {
            await Save(document);
            return _server.Files.Select(f => f.Path);
        }
    }

    [Fact]
    public async Task Abgewaehltes_fehlt_und_wird_genannt()
    {
        var saved = await Save(Label(Write("Logo.png", Png)), choose: l => l.Upload = false);
        Assert.Equal(["Logo.png"], saved.Missing);
        Assert.Equal("Neu.plakette", Assert.Single(_server.Files).Path);
        Assert.Equal(["Logo.png"], Paths(Stored("Neu.plakette")));
    }

    [Fact]
    public async Task Vergebener_Name_ist_ein_Fehler_und_nichts_wird_abgelegt()
    {
        var there = _server.AddLabel("Neu.plakette", "Von jemand anderem");
        var ex = await Assert.ThrowsAsync<ServerException>(() => Save(Label(Write("Logo.png", Png))));
        Assert.Contains("Neu.plakette", ex.Message);
        Assert.Equal([there], _server.Files);
        Assert.Single(there.Revisions);
        Assert.DoesNotContain(_server.Requests, r => r.StartsWith("POST library/files", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bild_mit_vergebenem_Namen_gleich_wiederverwenden_anders_umbenennen()
    {
        _server.Add("Logo.png", Png);
        var other = _server.Add("Siegel.png", [1, 2, 3]);
        Write("Siegel.png", [.. Png, 7]);
        var saved = await Save(Label(Write("Logo.png", Png), "Siegel.png"));
        Assert.Equal(["Siegel (2).png"], saved.Renamed);
        Assert.Equal([1, 2, 3], other.Latest.Content);
        Assert.Equal(["Logo.png", "Siegel (2).png"], Paths(Stored("Neu.plakette")));
        Assert.Single(_server.Files, f => f.Name == "Logo.png");
    }

    [Fact]
    public async Task Abgelehntes_Bild_haelt_die_Vorlage_nicht_auf()
    {
        _library.Rejected.Add("Logo.png");
        var saved = await Save(Label(Write("Logo.png", Png)));
        Assert.Equal(["Logo.png"], saved.Missing);
        Assert.Equal("Neu.plakette", Assert.Single(_server.Files).Path);
    }

    [Fact]
    public async Task Lehnt_der_Server_die_Vorlage_ab_verschwinden_die_neuen_Bilder_wieder()
    {
        _library.Rejected.Add("Neu.plakette");
        var kept = _server.Add("Siegel.png", Png);
        Write("Siegel.png", Png);
        await Assert.ThrowsAsync<ServerException>(() => Save(Label(Write("Logo.png", [.. Png, 9]), "Siegel.png")));
        // Nur, was dieser Versuch angelegt hat; das vorhandene Bild bleibt
        Assert.Equal([kept], _server.Files);
        Assert.Equal("Logo.png", Assert.Single(_library.Trash).Path);
    }

    [Fact]
    public async Task Verlorene_Antwort_auf_die_Vorlage_ist_kein_Fehler()
    {
        _server.Fail = r =>
        {
            if (!r.Is("POST", "library/files")) return null;
            _server.Fail = null;
            _server.Add(r.Value("name")!, r.Body);
            throw new HttpRequestException("Antwort verloren (Test).");
        };
        Assert.Equal("Neu.plakette", (await Save(Label())).File.Path);
        Assert.Single(_server.Files);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    public void Unbrauchbarer_Name(string name) => Assert.Equal(ServerProblem.Local, Assert.Throws<ServerException>(() => ServerUpload.TemplateName(name)).Problem);

    [Fact]
    public void Endung_darf_fehlen()
    {
        Assert.Equal("Paket.plakette", ServerUpload.TemplateName(" Paket "));
        Assert.Equal("Paket.plakette", ServerUpload.TemplateName("Paket.PLAKETTE"));
    }
}
