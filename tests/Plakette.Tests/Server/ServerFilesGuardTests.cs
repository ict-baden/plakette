// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Plakette.Ai;
using Plakette.Cli;
using Plakette.Core.Automation;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.Ai;
using Plakette.Tests.Security;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Server;

/// <summary>
/// Arbeitsdateien vom Server: Nur Plakette selbst schreibt dort, egal wie der Weg dorthin geschrieben ist und wer ihn nennt. Und einer
/// nachgebauten Begleitdatei außerhalb des Datenordners wird die Herkunft nicht geglaubt.
/// </summary>
[Collection(PathGuardCollection.Name)]
public sealed class ServerFilesGuardTests : IDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static LabelDocument Label(string text = "Text")
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Items.Add(new TextItem { Id = "zeile001", Name = "Zeile", Content = text, X = 2, Y = 2 });
        return document;
    }

    /// <summary>Ein Arbeitsordner, wie ihn Plakette anlegt, mit der Datei darin.</summary>
    private static string WorkFile(string dataFolder)
    {
        var folder = Path.Combine(dataFolder, "server", Account, "f-1");
        var file = Path.Combine(folder, ServerFiles.ContentName, "Paket.plakette");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LabelFile.Save(Label(), file);
        ServerFiles.Write(folder, new ServerFileInfo
        {
            Server = "https://etiketten.example/", UserId = "u-1", UserName = "Greta", FileId = "f-1", Path = "Versand/Paket.plakette", LocalPath = ServerFiles.ContentName + "/Paket.plakette",
            RevisionId = "r-1", Revision = "1.0", RevisionSha256 = "", TransferredSha256 = "",
        });
        return file;
    }

    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        // Eine Verbindung braucht anders als eine symbolische Verknüpfung keine besonderen Rechte
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        mklink.WaitForExit();
        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
    }

    /// <summary>Der Weg über den kurzen Namen (8.3) des Kontoordners; ohne solche Namen auf dem Laufwerk der Weg selbst.</summary>
    private static string ShortName(string file)
    {
        var account = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(file)))!;
        using var dir = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c for %I in (\"{account}\") do @echo %~snI") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        var name = dir.StandardOutput.ReadToEnd().Trim();
        dir.WaitForExit();
        return file.Replace(Account, name, StringComparison.Ordinal);
    }

    /// <summary>Andere Schreibweisen des Wegs zur Arbeitsdatei.</summary>
    private Dictionary<string, string> Ways(string file)
    {
        var link = _temp.File("umweg");
        Link(link, Path.GetDirectoryName(file)!);
        var ways = new Dictionary<string, string> { ["wie sie ist"] = file, ["Verknüpfung"] = Path.Combine(link, "Paket.plakette") };
        if (OperatingSystem.IsWindows())
        {
            ways["Großschreibung"] = file.Replace(Path.Combine("server", Account), Path.Combine("SERVER", Account.ToUpperInvariant()), StringComparison.Ordinal);
            ways["Kurzname"] = ShortName(file);
        }
        return ways;
    }

    [Fact]
    public void Speichern_erkennt_die_Arbeitsdatei_in_jeder_Schreibweise()
    {
        var file = WorkFile(_temp.File("daten"));
        var before = File.ReadAllBytes(file);
        foreach (var (name, way) in Ways(file))
        {
            Assert.True(File.Exists(way), name);
            Assert.Equal(ServerStrings.Server_Save_Internal, Assert.Throws<LabelFileException>(() => LabelFile.Save(Label("Fremd"), way)).Message);
        }
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task KI_Werkzeuge_schreiben_nie_in_eine_Arbeitsdatei()
    {
        await using var host = await McpTestHost.StartAsync();
        var file = WorkFile(host.Output);
        var before = File.ReadAllBytes(file);
        var document = await host.NewLabelAsync();
        foreach (var (name, way) in Ways(file))
        {
            // Über eine Verknüpfung aus einem anderen Schreibordner
            host.WriteSettings(host.Default() with { AiFolders = [host.Output, _temp.Path] });
            foreach (var (tool, arguments) in new (string, object)[]
            {
                ("label_save", new { document, path = way, overwrite = true }),
                ("label_export", new { document, outputPath = Path.ChangeExtension(way, ".png"), format = "png", overwrite = true }),
            })
            {
                var error = await host.FailAsync(tool, arguments);
                Assert.True((AutomationCodes.PathDenied, ServerStrings.Server_Save_Internal) == ((string?)error["code"], (string?)error["message"]), $"{tool}, {name}: {error}");
            }
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
    }

    [Fact]
    public async Task Befehlszeile_und_Dateidrucker_schreiben_nie_in_eine_Arbeitsdatei()
    {
        var file = WorkFile(_temp.File("daten"));
        var (before, folder) = (File.ReadAllBytes(file), Path.GetDirectoryName(file)!);
        SettingsStore.Save(new PlaketteSettings { Production = new ProductionSettings { LogFolder = _temp.File("protokoll") } }, _temp.File("einstellungen.json"));
        var label = _temp.File("a.plakette");
        LabelFile.Save(Label("A"), label);
        var other = _temp.File("b.plakette");
        LabelFile.Save(Label("B"), other);
        var library = _temp.File("bib");
        Assert.Equal(0, Run("library", "init", library).Code);
        var added = Run("library", "add", label, "Paket", "--library", library);
        Assert.True(added.Code == 0, added.Out + added.Err);

        void Refused(params string[] args)
        {
            var (code, output, error) = Run(args);
            Assert.True(code != 0 && (output + error).Contains(ServerStrings.Server_Save_Internal, StringComparison.Ordinal), $"{string.Join(' ', args)}: {code} {output} {error}");
        }

        foreach (var way in Ways(file).Values)
        {
            string near = Path.GetDirectoryName(way)!;
            Refused("library", "get", "Paket", way, "--overwrite", "--library", library);
            Refused("render", label, Path.Combine(near, "x.png"));
            Refused("compare", label, other, "--image", Path.Combine(near, "x.png"));
            Refused("compare", label, other, "--report", Path.Combine(near, "x.md"));
            Refused("convert", label, Path.Combine(near, "x.zpl"));
            Refused("export", label, Path.Combine(near, "x.pdf"));
            Refused("protokoll", "export", Path.Combine(near, "x.html"));
            Refused("shortcut", label, "--folder", near);
            Assert.Contains(ServerStrings.Server_Save_Internal, Assert.Throws<ProductionException>(() => new ProductionArchive(near).StoreTemplate("0123", "{}")).Message, StringComparison.Ordinal);
            // Eine Verknüpfung auf die Arbeitsdatei ginge nach dem Aufräumen ins Leere
            var link = Run("shortcut", way, "--folder", _temp.Path);
            Assert.True(link.Code != 0 && (link.Out + link.Err).Contains(ServerStrings.Server_NoShortcut, StringComparison.Ordinal), link.Out + link.Err);
            Assert.Equal(ServerStrings.Server_Save_Internal, (await Assert.ThrowsAsync<IOException>(() => FileTransport.WriteAsync(Path.Combine(near, "x.prn"), [1], CancellationToken.None))).Message);
            Assert.Equal(ServerStrings.Server_Save_Internal, (await Assert.ThrowsAsync<IOException>(() => FileTransport.AppendAsync(Path.Combine(near, "x.prn"), [1], CancellationToken.None))).Message);
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal([file], Directory.GetFiles(folder));
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var stdout = new MemoryStream();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"), OpenStandardOutput = () => stdout, Input = new StringReader(""), Layers = SettingsLayers.Empty,
            Modules = AppModules.Catalog, DesktopFolder = _temp.Path,
        };
        return (CommandLine.Run(args, context), output.ToString(), error.ToString());
    }

    /// <summary>Dateiname und Ordner der Vorlage auf dem Etikett: der Pfad auf dem Server wie beim Druck dort, nie der interne Ordner.</summary>
    [Fact]
    public void Sondervariablen_nennen_den_Pfad_auf_dem_Server()
    {
        ServerFiles.Register(_temp.File("daten"));
        var document = Label();
        document.Variables.Add(new SpecialVariable { Name = "Datei", Value = SpecialValue.LabelFileName });
        document.Variables.Add(new SpecialVariable { Name = "Ordner", Value = SpecialValue.SolutionFilePath });
        string[] Values(string path)
        {
            var engine = new LabelDataEngine(document, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(DateTimeOffset.UnixEpoch), new DataContext { LabelFilePath = path });
            var values = engine.Resolve(0).Values;
            return [values["Datei"], values["Ordner"]];
        }
        Assert.Equal(["/Versand/Paket.plakette", "/Versand"], Values(WorkFile(_temp.File("daten"))));
        var own = _temp.File("a.plakette");
        Assert.Equal([own, _temp.Path], Values(own));
    }

    [Fact]
    public void Nachgebaute_Begleitdatei_taeuscht_keine_Herkunft_vor()
    {
        // Ein entpackter Ordner mit demselben Aufbau
        var file = WorkFile(_temp.File("Downloads"));
        Assert.Null(ServerFiles.InfoOf(file));
        Assert.Equal(file, ServerFiles.DisplayPath(file));
        var monitor = new ProductionMonitor(new ProductionSettings { LogFolder = _temp.File("protokoll") }, SystemClock.Instance, "PC1\\anna", "PC1");
        Assert.Null(monitor.RecordSaved(file, Label(), null));
        var approval = monitor.Approve(file, Label(), "PC1\\anna", "");
        Assert.Equal((file, "Paket.plakette"), (approval.Path, approval.Name));
        Assert.All(monitor.Log.Read().ToList(), e => Assert.Equal(file, e.Template));
        Assert.DoesNotContain("etiketten.example", string.Concat(Directory.GetFiles(_temp.File("protokoll"), "*", SearchOption.AllDirectories).Select(File.ReadAllText)));

        // Im Datenordner dieses Programms gilt sie
        var own = WorkFile(_temp.File("eigene"));
        ServerFiles.Register(_temp.File("eigene"));
        Assert.Equal("etiketten.example/Versand/Paket.plakette", ServerFiles.DisplayPath(own));
    }
}
