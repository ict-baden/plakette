// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Setzerei.Client;

namespace Plakette.Tests.Server;

/// <summary>Seite <i>Bibliothek</i> gegen eine laufende Setzerei (nur mit den Umgebungsvariablen aus <see cref="LiveSetzereiFactAttribute"/>).</summary>
[Collection(LiveSetzerei.Collection)]
public sealed class ServerLibraryLiveTests : IDisposable
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private async Task<(ServerConnection Connection, ServerLibrary Library, LiveSetzerei Person)> SignInAsync(string account)
    {
        var secrets = new MemorySecretStore();
        var connection = new ServerConnection(_temp.File(account), () => secrets);
        connection.Configure(new PlaketteSettings { ServerUrl = LiveSetzerei.Url! });
        var person = await LiveSetzerei.SignInAsync(account);
        Assert.NotNull(await connection.SignInAsync(p => person.ApproveAsync(p.Code)));
        return (connection, new ServerLibrary(connection), person);
    }

    private static string NewName() => "bibliothek-" + Guid.NewGuid().ToString("N")[..8];

    [LiveSetzereiFact]
    public async Task Ablegen_ordnen_und_zurueckholen()
    {
        var (connection, library, person) = await SignInAsync("gestalter");
        using (connection)
        using (person)
        {
            var folder = await library.CreateFolderAsync(null, NewName());
            var files = new List<string>();
            var sub = folder;
            try
            {
                sub = await library.CreateFolderAsync(folder.Id, "bibliothek-unten");
                Assert.Contains((await library.FoldersAsync()).Items, f => f.Id == sub.Id && f.ParentId == folder.Id && f.Rights.Contains(FolderRight.Write));

                // Neu mit Bild und Tabelle; was fehlt, wird genannt
                var home = Path.GetDirectoryName(_temp.File("x"))!;
                File.WriteAllBytes(_temp.File("bibliothek-logo.png"), Png);
                File.WriteAllText(_temp.File("bibliothek-artikel.csv"), "Nr;Name\n1;Apfel\n");
                var label = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
                label.Items.Add(new TextItem { Id = "text0001", Content = "Hallo", X = 2, Y = 2 });
                label.Items.Add(new ImageItem { Id = "bild0001", Path = _temp.File("bibliothek-logo.png"), WidthMm = 10, HeightMm = 10, X = 30 });
                label.Items.Add(new ImageItem { Id = "bild0002", Path = @"C:\nirgends\bibliothek-fehlt.png", WidthMm = 10, HeightMm = 10 });
                label.PrimaryLabel.Databases.Add(new DatabaseSource { Name = "Artikel", Connection = new DatabaseConnection { FilePath = "bibliothek-artikel.csv" } });
                LabelImages.SetBaseDirectory(label, home);
                var content = LabelFile.Serialize(label);
                Task<ServerSaved> Save()
                {
                    var copy = LabelFile.DeserializeExact(content);
                    LabelImages.SetBaseDirectory(copy, home);
                    return ServerUpload.SaveNewAsync(connection, copy, ServerUpload.LinksOf(copy, home, connection.Address), folder, "bibliothek-neu");
                }
                var saved = await Save();
                files.Add(saved.File.Id);
                Assert.Equal(folder.Path + "/bibliothek-neu.plakette", saved.File.Path);
                Assert.Equal(["bibliothek-fehlt.png"], saved.Missing);
                Assert.Empty(saved.Renamed);
                files.AddRange((await connection.FilesAsync(new FileQuery { FolderId = folder.Id, Deep = true }, 100)).Items.Select(f => f.Id).Except(files));
                Assert.Equal(3, files.Count);
                // Noch einmal unter demselben Namen: Fehler, nichts dazugekommen
                Assert.Contains("bibliothek-neu.plakette", (await Assert.ThrowsAsync<ServerException>(Save)).Message);
                Assert.Equal(3, (await connection.FilesAsync(new FileQuery { FolderId = folder.Id, Deep = true }, 100)).Items.Count);

                var (items, more) = await library.TemplatesAsync(folder.Id, "neu");
                Assert.False(more);
                var file = Assert.Single(items);
                Assert.NotNull(await library.PreviewAsync(file, 112));

                var view = await library.ViewAsync(file.Id);
                Assert.Single(view.Revisions);
                foreach (var action in new[] { "checkOut", "rename", "move", "delete" }) Assert.True(view.File.Can(action), action);
                Assert.False(view.File.Can("checkIn"));
                Assert.NotEmpty(view.Reasons["checkIn"]);

                // Zweite Fassung und zurück zur ersten
                var documents = new ServerDocuments(connection, _temp.File("gestalter"));
                var document = await documents.OpenAsync(file.Id);
                await documents.CheckOutAsync(document);
                var second = FakeSetzerei.Label("Zwei");
                File.WriteAllBytes(document.WorkFile, second);
                documents.MarkSaved(document, second);
                Assert.True(await documents.CheckInAsync(document, "Zwei"));
                view = await library.ViewAsync(file.Id);
                Assert.Equal(2, view.Revisions.Count);
                var first = view.Revisions.Single(r => !r.Latest);
                var back = await library.RollbackAsync(file.Id, first.Number, "Zurück");
                Assert.Equal(first.ContentSha256, back.ContentSha256);
                Assert.Equal(first.ContentSha256, ServerDocuments.Hash((await library.RevisionAsync(file.Id, first.Number)).Bytes));
                Assert.Equal("Zurück", (await library.ViewAsync(file.Id)).Revisions[0].Comment);

                // Umbenennen mit veraltetem Stand scheitert, mit dem aktuellen nicht
                await Assert.ThrowsAsync<ServerException>(() => library.RenameAsync(file, "bibliothek-anders"));
                var renamed = await library.RenameAsync(back, "bibliothek-anders");
                Assert.Equal("bibliothek-anders.plakette", renamed.Name);
                var moved = await library.MoveAsync(file.Id, sub.Id);
                Assert.Equal(sub.Path + "/bibliothek-anders.plakette", moved.Path);
                Assert.StartsWith(LiveSetzerei.Url!, (await library.PageOfAsync(moved)).AbsoluteUri);
                await library.DeleteAsync(moved);
                Assert.Empty((await library.TemplatesAsync(folder.Id, null)).Items);
                Assert.Equal(ServerProblem.Refused, (await Assert.ThrowsAsync<ServerException>(() => library.ViewAsync(file.Id))).Problem);
            }
            finally
            {
                await person.CleanUpAsync(sub.Id, files);
                await person.CleanUpAsync(folder.Id, []);
            }
            await connection.SignOutAsync();
        }
    }

    /// <summary>Der Ordner <c>Freigabe</c> des Testservers hat einen Ablauf: Vorlegen ohne, Freigeben mit Unterschrift.</summary>
    [LiveSetzereiFact]
    public async Task Vorlegen_ohne_Unterschrift_Freigeben_nur_im_Browser()
    {
        var (connection, library, person) = await SignInAsync("gestalter");
        var (second, approver, other) = await SignInAsync("zweitgestalter");
        using (connection)
        using (person)
        using (second)
        using (other)
        {
            var folder = (await library.FoldersAsync()).Items.FirstOrDefault(f => f.Path == "Freigabe");
            if (folder is null) return; // anderer Server ohne diesen Ordner
            var saved = await ServerUpload.SaveNewAsync(connection, LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(FakeSetzerei.Label("Freigabe"))), [], folder, NewName());
            try
            {
                var view = await library.ViewAsync(saved.File.Id);
                var active = view.ActiveApproval!;
                var submit = active.Transitions.First(t => t is { Signature: false, Refusal: null });
                await library.TransitAsync(saved.File.Id, active, submit, "Bitte prüfen");

                view = await library.ViewAsync(saved.File.Id);
                Assert.NotEqual(active.Step.Id, view.ActiveApproval!.Step.Id);
                Assert.Null(view.File.PublishedRevision);
                var approve = view.ActiveApproval.Transitions.First(t => t.Signature);
                await Assert.ThrowsAsync<ServerException>(async () => await library.TransitAsync(saved.File.Id, view.ActiveApproval, approve, null));
                // Der Stand hat sich geändert: Derselbe Schritt noch einmal scheitert
                await Assert.ThrowsAsync<ServerException>(() => library.TransitAsync(saved.File.Id, active, submit, "Noch einmal"));
            }
            finally
            {
                // In Prüfung lässt sich die Datei nicht löschen; die zweite Person gibt sie zurück
                if ((await approver.ViewAsync(saved.File.Id)).ActiveApproval is { } now && now.Transitions.FirstOrDefault(t => t is { Signature: false, CommentRequired: true, Refusal: null }) is { } back)
                    await approver.TransitAsync(saved.File.Id, now, back, "Test fertig");
                await library.DeleteAsync((await library.ViewAsync(saved.File.Id)).File);
            }
            await second.SignOutAsync();
            await connection.SignOutAsync();
        }
    }

    [LiveSetzereiTheory]
    [InlineData("leser")]
    [InlineData("drucker")]
    public async Task Ohne_Schreibrecht_ist_jede_Aenderung_verweigert_und_begruendet(string account)
    {
        var (connection, library, person) = await SignInAsync(account);
        using (connection)
        using (person)
        {
            var folders = await library.FoldersAsync();
            Assert.DoesNotContain(FolderRight.Write, folders.RootRights);
            var file = (await library.TemplatesAsync(null, null)).Items[0];
            var view = await library.ViewAsync(file.Id);
            foreach (var action in new[] { "checkOut", "rename", "move", "delete", "rollback" })
            {
                Assert.False(view.File.Can(action), action);
                Assert.NotEmpty(view.Reasons[action]);
            }
            // Ansehen geht; anlegen lehnt auch der Server ab
            Assert.NotEmpty((await library.RevisionAsync(file.Id, view.Revisions[0].Number)).Bytes);
            Assert.NotNull(await library.PreviewAsync(file, 112));
            Assert.Equal(ServerProblem.Refused, (await Assert.ThrowsAsync<ServerException>(() => library.CreateFolderAsync(null, NewName()))).Problem);
            await Assert.ThrowsAsync<ServerException>(() => ServerUpload.SaveNewAsync(connection, new LabelDocument(), [], null, NewName()));
            await connection.SignOutAsync();
        }
    }
}
