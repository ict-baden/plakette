// SPDX-License-Identifier: MIT
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Setzerei.Client;

namespace Plakette.Tests.Server;

/// <summary>Der ganze Weg gegen eine laufende Setzerei (nur mit den Umgebungsvariablen aus <see cref="LiveSetzereiFactAttribute"/>).</summary>
[Collection(LiveSetzerei.Collection)]
public sealed class ServerLiveTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private (ServerConnection Connection, ServerDocuments Documents) Start(string folder)
    {
        var secrets = new MemorySecretStore();
        var connection = new ServerConnection(_temp.File(folder), () => secrets);
        connection.Configure(new PlaketteSettings { ServerUrl = LiveSetzerei.Url! });
        return (connection, new ServerDocuments(connection, _temp.File(folder)));
    }

    private static byte[] Save(ServerDocuments documents, ServerDocument document, string text)
    {
        var bytes = FakeSetzerei.Label(text);
        File.WriteAllBytes(document.WorkFile, bytes);
        documents.MarkSaved(document, bytes);
        return bytes;
    }

    [LiveSetzereiFact]
    public async Task Anmelden_oeffnen_auschecken_speichern_einchecken_verwerfen_und_Konflikt()
    {
        using var person = await LiveSetzerei.SignInAsync("gestalter");
        using var second = await LiveSetzerei.SignInAsync("zweitgestalter");
        var (a, mine) = Start("a");
        var (b, theirs) = Start("b");
        using (a)
        using (b)
        {
            Assert.Equal(LiveSetzerei.Url, await a.ProbeAsync(LiveSetzerei.Url!));
            Assert.NotNull(await a.SignInAsync(p => person.ApproveAsync(p.Code)));
            Assert.NotNull(await b.SignInAsync(p => second.ApproveAsync(p.Code)));
            Assert.Equal(ServerState.Connected, a.State);
            Assert.True(a.Has("checkOut"));

            var folder = await a.RunAsync((c, ct) => c.Library.CreateFolderAsync(null, LiveSetzerei.NewFolderName(), ct));
            var created = await a.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, "Paket.plakette", FakeSetzerei.Label("Eins"), UploadConflict.Error, null, ct));
            string id = created.File.Id;
            var files = new List<string> { id };
            try
            {
                var document = await mine.OpenAsync(id);
                Assert.Equal(FakeSetzerei.Label("Eins"), File.ReadAllBytes(document.WorkFile));
                Assert.True(document.IsUnchangedRevision);
                await mine.CheckOutAsync(document);
                Assert.True(document.IsCheckedOut);

                // Die zweite Person sieht die Sperre und kommt nicht daran vorbei
                var other = await theirs.OpenAsync(id);
                Assert.False(other.Info.Lock!.Mine);
                Assert.False(other.Info.CanCheckOut);
                Assert.False(string.IsNullOrWhiteSpace(other.Info.Lock.By));
                Assert.Equal(ServerProblem.Refused, (await Assert.ThrowsAsync<ServerException>(() => theirs.CheckOutAsync(other))).Problem);

                var saved = Save(mine, document, "Zwei");
                Assert.True(await mine.TransferAsync(document));
                var working = await a.RunAsync((c, ct) => c.Library.DownloadAsync(id, "working", null, ct));
                Assert.Equal(saved, working!.Bytes);

                Assert.True(await mine.CheckInAsync(document, "Echter Kreis"));
                Assert.True(document.IsUnchangedRevision);
                Assert.Equal("Echter Kreis", (await a.RunAsync((c, ct) => c.Library.RevisionsAsync(id, ct)))[0].Comment);

                // Verwerfen lässt die Fassung stehen
                await mine.CheckOutAsync(document);
                Save(mine, document, "Verworfen");
                Assert.True(await mine.TransferAsync(document));
                await mine.DiscardAsync(document);
                Assert.Equal(saved, File.ReadAllBytes(document.WorkFile));

                // Sperre weg, neue Fassung von der zweiten Person: Konflikt, nichts wird überschrieben
                await mine.CheckOutAsync(document);
                await a.RunAsync((c, ct) => c.Library.DiscardAsync(id, ct));
                await theirs.CheckOutAsync(other);
                var newer = Save(theirs, other, "Von der zweiten Person");
                Assert.True(await theirs.CheckInAsync(other, null));
                var local = Save(mine, document, "Konflikt");
                Assert.False(await mine.TransferAsync(document));
                Assert.Equal(ServerConflict.NewRevision, document.Conflict);
                Assert.Equal(local, File.ReadAllBytes(document.WorkFile));
                Assert.Equal(newer, (await mine.ServerContentAsync(document)).Bytes);
                await mine.LoadServerStateAsync(document);
                Assert.Equal(newer, File.ReadAllBytes(document.WorkFile));

                // Verknüpfte Bilder und Tabellen kommen mit, was fehlt, wird genannt
                var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
                var label = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
                label.Items.Add(new ImageItem { Id = "bild0001", Name = "Logo", Path = "Logo.png", WidthMm = 10, HeightMm = 10 });
                label.Items.Add(new ImageItem { Id = "bild0002", Name = "Fehlt", Path = "Fehlt.png", WidthMm = 10, HeightMm = 10 });
                label.PrimaryLabel.Databases.Add(new Core.Data.DatabaseSource { Name = "Artikel", Connection = new Core.Data.DatabaseConnection { FilePath = "Artikel.csv" } });
                foreach (var (name, content) in new[] { ("Logo.png", png), ("Artikel.csv", "Nr;Name\n1;Apfel\n"u8.ToArray()), ("Mit Bild.plakette", LabelFile.SerializeToUtf8(label)) })
                    files.Add((await a.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, name, content, UploadConflict.Error, null, ct))).File.Id);
                var linked = await mine.OpenAsync(files[^1]);
                Assert.Equal(png, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(linked.WorkFile)!, "Logo.png")));
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(linked.WorkFile)!, "Artikel.csv")));
                Assert.Equal(["Fehlt.png"], linked.MissingReferences);
            }
            finally
            {
                await person.CleanUpAsync(folder.Id, files);
            }
            await a.SignOutAsync();
            await b.SignOutAsync();
            Assert.Equal(ServerState.SignedOut, a.State);
        }
    }
}
