// SPDX-License-Identifier: MIT
using System.Net;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Setzerei.Client;

namespace Plakette.Tests.Ui;

/// <summary>Verweis und Änderungen gegen eine laufende Setzerei (nur mit den Umgebungsvariablen aus <see cref="LiveSetzereiFactAttribute"/>).</summary>
[Collection(LiveSetzerei.Collection)]
public sealed class ServerLinkLiveTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [LiveSetzereiFact]
    public void Verweis_oeffnet_die_Vorlage_und_die_Fassung_einer_anderen_Person_wird_gemeldet()
    {
        UiSession.Run(async () =>
        {
            using var person = await LiveSetzerei.SignInAsync("gestalter");
            using var second = await LiveSetzerei.SignInAsync("zweitgestalter");
            var otherSecrets = new MemorySecretStore();
            using var other = new ServerConnection(_temp.File("andere"), () => otherSecrets);
            other.Configure(new PlaketteSettings { ServerUrl = LiveSetzerei.Url! });
            await other.SignInAsync(p => second.ApproveAsync(p.Code));
            var folder = await other.RunAsync((c, ct) => c.Library.CreateFolderAsync(null, LiveSetzerei.NewFolderName("link-"), ct));
            var files = new List<string>();
            var secrets = new MemorySecretStore();
            using var state = AppState.OpenWith(_temp.File("einstellungen.json"));
            state.UpdateSettings(s => s with { ServerUrl = LiveSetzerei.Url! });
            state.UseServer(() => secrets, null);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                files.Add((await other.RunAsync((c, ct) => c.Library.UploadAsync(folder.Id, "link-Paket.plakette", FakeSetzerei.Label("Alt"), UploadConflict.Error, null, ct))).File.Id);
                var changes = new List<IReadOnlyList<LibraryChange>>();
                state.ServerFilesChanged += changes.Add;
                state.WatchServer(TimeSpan.FromMilliseconds(500));

                // Derselbe Verweis, den die Dateiseite der Setzerei baut
                int signIns = 0;
                window.AskLink = (_, _) => Task.FromResult(true);
                window.ConnectForLink = async _ =>
                {
                    signIns++;
                    return (await state.Server.SignInAsync(p => person.ApproveAsync(p.Code))).Length > 0;
                };
                window.OpenLink(ServerLink.Parse($"plakette:open?server={WebUtility.UrlEncode(LiveSetzerei.Url!.TrimEnd('/'))}&file={files[0]}"));
                await window.LinkWork;
                Assert.Equal(1, signIns);
                Assert.Equal(files[0], state.CurrentServerDocument?.Id);
                Assert.Equal("Alt", ((TextItem)state.Document.Items[0]).Content);
                await Until(() => changes.Count > 0);

                await other.RunAsync((c, ct) => c.Library.CheckOutAsync(files[0], ct));
                await Until(() => state.CurrentServerDocument!.Info.Lock is { Mine: false });
                await other.RunAsync(async (c, ct) =>
                {
                    await c.Library.DiscardAsync(files[0], ct);
                    return await c.Library.UploadAsync(folder.Id, "link-Paket.plakette", FakeSetzerei.Label("Neu"), UploadConflict.Revision, null, ct);
                });
                await Until(() => state.CurrentServerDocument!.NewerRevision is not null);
                Assert.Equal("Alt", ((TextItem)state.Document.Items[0]).Content);
                Assert.Contains(changes.SelectMany(c => c), c => c.Id == files[0]);
                Assert.True(await state.LoadServerStateAsync());
                Assert.Equal("Neu", ((TextItem)state.Document.Items[0]).Content);
            }
            finally
            {
                state.StopWatchingServer();
                window.CloseDiscarding();
                await second.CleanUpAsync(folder.Id, files);
                await state.Server.SignOutAsync();
                await other.SignOutAsync();
            }
        });
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 2000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
