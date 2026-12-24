// SPDX-License-Identifier: MIT
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Settings;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Production;

/// <summary>
/// Aufträge, Sitzung und Hotfolder (Kapitel 14 IC-569, IC-637, IC-674, DR-011, DA-281 … DA-289, DA-580, FO-265): Vorlagen
/// nur aus dem Vorlagenordner, Werte den Eingaben zugeordnet, Sondervariablen des Auslösers, Erledigt- und Fehlerordner.
/// </summary>
[Collection(ProductionCollection.Name)]
public sealed class AutomationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 11, 0, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();
    private readonly ProductionMonitor? _previous = ProductionMonitor.Current;

    public AutomationTests()
    {
        Directory.CreateDirectory(Templates);
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 100, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Artikel", Prompt = "Artikel", Required = true });
        document.Variables.Add(new SpecialVariable { Name = "Datei", Value = SpecialValue.TableName });
        document.Variables.Add(new SpecialVariable { Name = "Ausloeser", Value = SpecialValue.TriggerName });
        document.Variables.Add(new SpecialVariable { Name = "Zeilen", Value = SpecialValue.RowsReturned });
        document.Variables.Add(new CounterVariable { Name = "Nr", Start = 1, PromptForStart = true });
        document.Items.Add(new TextItem { Id = "t1", Name = "Text", X = 2, Y = 2, Content = "A{Artikel} N{Nr} R{Zeilen} T{Ausloeser} F{Datei}", FontHeightMm = 2 });
        LabelFile.Save(LabelValidator.Normalize(document), Path.Combine(Templates, "artikel.plakette"));
        File.WriteAllText(_temp.File("aussen.plakette"), File.ReadAllText(Path.Combine(Templates, "artikel.plakette")));
    }

    public void Dispose()
    {
        ProductionMonitor.Use(_previous);
        _temp.Dispose();
    }

    private string Templates => _temp.File("vorlagen");

    private string Output => _temp.File("ausgabe.zpl");

    private PlaketteSettings Settings() => new()
    {
        Printers = [new PrinterDefinition("p1", "Lager", PrinterKind.File, Output)],
        DefaultPrinterId = "p1",
    };

    private JobRunner Runner(string? outputFolder = null, bool preview = false) => new(new JobRunnerOptions
    {
        TemplateFolder = Templates,
        Settings = Settings(),
        OutputFolder = outputFolder,
        Preview = preview,
        Source = ProductionSource.Hotfolder,
        Trigger = "ERP",
        DataFile = _temp.File("auftrag.csv"),
        Clock = new FixedClock(Now),
        Platform = () => new UnsupportedPlatform(),
    });

    [Fact]
    public async Task Auftraege_fuer_denselben_Drucker_gehen_als_eine_Sitzung_mit_Sondervariablen()
    {
        var monitor = new ProductionMonitor(new ProductionSettings { LogFolder = _temp.File("protokoll") }, new FixedClock(Now), "anna", "PC1");
        ProductionMonitor.Use(monitor);
        var jobs = CommandFiles.Parse("_FORMAT;Artikel;Nr;Spalte\nartikel;4711;5;x\nartikel.plakette;4712;9;y\n", "auftrag.csv", CommandFileFormat.Csv);

        var outcomes = await Runner().RunAsync(jobs, CancellationToken.None);

        Assert.All(outcomes, o => Assert.True(o.Success, o.Message));
        var zpl = File.ReadAllText(Output);
        Assert.Equal(2, zpl.Split("^XZ").Length - 1);
        Assert.Contains("A4711 N5 R2 TERP Fauftrag", zpl, StringComparison.Ordinal);
        Assert.Contains("A4712 N9", zpl, StringComparison.Ordinal);
        var entries = monitor.Log.Read();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(ProductionSource.Hotfolder, e.Source));
        Assert.All(entries, e => Assert.Equal("ERP", e.Trigger));
        Assert.Equal("4712", entries[1].Values!["Artikel"]);
        Assert.Equal(9, entries[1].CounterStarts!["Nr"]);
    }

    [Fact]
    public async Task Ein_nur_in_den_Einstellungen_des_Auftrags_gesperrter_Drucker_druckt_nicht()
    {
        // Die Sperre steht nur in JobRunnerOptions.Settings, nicht in den Beschränkungen des Programms
        var blocked = Settings() with { BlockedPrinters = ["Lager*"] };
        var group = blocked with { Printers = [.. blocked.Printers, new PrinterDefinition("g1", "Halle", PrinterKind.Group, "") { Members = ["p1"] }] };
        var allowed = Settings() with { AllowedPrinters = ["Versand"] };
        var jobs = new[] { new ProductionJob { Template = "artikel", Variables = [new("Artikel", "4711")] } };
        foreach (var settings in new[] { blocked, allowed, group with { DefaultPrinterId = "g1" } })
        {
            var runner = new JobRunner(Runner().Options with { Settings = settings });
            var outcome = Assert.Single(await runner.RunAsync(jobs, CancellationToken.None));
            Assert.False(outcome.Success);
            Assert.Contains("Lager", outcome.Message);
            Assert.False(File.Exists(Output));
        }
        // Umgekehrt hebt ein Auftrag die Sperre des Programms nicht auf
        using (PrintGate.UseSettings(() => blocked, local: true))
        {
            var runner = new JobRunner(Runner().Options with { Settings = Settings() with { AllowedPrinters = ["Lager"] } });
            Assert.False(Assert.Single(await runner.RunAsync(jobs, CancellationToken.None)).Success);
            Assert.False(File.Exists(Output));
        }
        Assert.True(Assert.Single(await Runner().RunAsync(jobs, CancellationToken.None)).Success);
        Assert.True(File.Exists(Output));
    }

    [Fact]
    public async Task Vorlagen_nur_aus_dem_Vorlagenordner_unbekannte_Namen_je_nach_Strenge()
    {
        var jobs = new[]
        {
            new ProductionJob { Template = "../aussen", Variables = [new("Artikel", "1")] },
            new ProductionJob { Template = "fehlt", Variables = [new("Artikel", "1")] },
            new ProductionJob { Template = "artikel", Variables = [new("Artikel", "1"), new("Gibtsnicht", "x")] },
            new ProductionJob { Template = "artikel", Variables = [new("Artikel", "2"), new("Gibtsnicht", "x")], Strict = false },
            new ProductionJob { Template = "artikel" },
            new ProductionJob { Template = "artikel", Variables = [new("Artikel", "3")], Printer = "Unbekannt" },
        };

        var outcomes = await Runner().RunAsync(jobs, CancellationToken.None);

        Assert.Contains("keine Vorlage im Vorlagenordner", outcomes[0].Message);
        Assert.Contains("gibt es nicht", outcomes[1].Message);
        Assert.Contains("Gibtsnicht", outcomes[2].Message);
        Assert.True(outcomes[3].Success, outcomes[3].Message);
        Assert.False(outcomes[4].Success); // Pflichteingabe fehlt
        Assert.Contains("Unbekannt", outcomes[5].Message);
        Assert.Equal(1, outcomes.Count(o => o.Success));
    }

    [Fact]
    public async Task Druck_in_Datei_nur_mit_einfachem_Namen_im_Ausgabeordner_und_Vorschau()
    {
        var folder = _temp.File("erledigt");
        Directory.CreateDirectory(folder);
        var ok = new ProductionJob { Template = "artikel", PrintToFile = "a", Variables = [new("Artikel", "1")] };
        var escape = new ProductionJob { Template = "artikel", PrintToFile = "..\\b.zpl", Variables = [new("Artikel", "1")] };
        var label = new ProductionJob { Template = "artikel", PrintToFile = "c.plakette", Variables = [new("Artikel", "1")] };

        var outcomes = await Runner(folder).RunAsync([ok, escape, label], CancellationToken.None);
        var none = await Runner(null).RunAsync([ok], CancellationToken.None);
        var preview = await Runner(folder, preview: true).RunAsync([ok with { PrintToFile = null }, ok with { PrintToFile = null }], CancellationToken.None);

        Assert.True(outcomes[0].Success, outcomes[0].Message);
        Assert.True(File.Exists(Path.Combine(folder, "a.zpl")));
        Assert.False(outcomes[1].Success);
        Assert.False(outcomes[2].Success);
        Assert.False(none[0].Success);
        Assert.All(preview, o => Assert.True(o.Success, o.Message));
        Assert.True(File.Exists(Path.Combine(folder, "auftrag-1.zpl")));
        Assert.True(File.Exists(Path.Combine(folder, "auftrag-2.zpl")));
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public void ZPL_eines_Auftrags_ohne_Druck()
    {
        var zpl = Encoding.UTF8.GetString(Runner().RenderZpl(new ProductionJob { Template = "artikel", Variables = [new("Artikel", "99")] }, CancellationToken.None));

        Assert.StartsWith("^XA", zpl, StringComparison.Ordinal);
        Assert.Contains("A99 N1", zpl, StringComparison.Ordinal);
        Assert.False(File.Exists(Output));
        Assert.Throws<CommandFileException>(() => Runner().RenderZpl(new ProductionJob { Template = "artikel" }, CancellationToken.None));
    }

    private Hotfolder Hotfolder(string folder, HotfolderDefinition? definition = null) => new(
        (definition ?? new HotfolderDefinition()) with { Name = "ERP", Folder = folder, TemplateFolder = Templates },
        Settings, new FixedClock(Now), () => new UnsupportedPlatform());

    [Fact]
    public async Task Hotfolder_druckt_fertige_Dateien_und_legt_sie_ab()
    {
        var folder = _temp.File("eingang");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "ok.csv"), "_FORMAT;Artikel\nartikel;4711\n");
        File.WriteAllText(Path.Combine(folder, "kaputt.json"), "{ \"label\": \"artikel\" }");
        File.WriteAllText(Path.Combine(folder, "vorlage.plakette"), "{}");
        File.WriteAllText(Path.Combine(folder, "~temp.csv"), "x");
        var hotfolder = Hotfolder(folder);

        var first = await hotfolder.ProcessPendingAsync(waitUntilStable: true, CancellationToken.None);
        var second = await hotfolder.ProcessPendingAsync(waitUntilStable: true, CancellationToken.None);

        Assert.Equal(0, first); // erst beim zweiten Blick gleich geblieben
        Assert.Equal(2, second);
        Assert.True(File.Exists(Path.Combine(folder, "Erledigt", "ok.csv")));
        Assert.True(File.Exists(Path.Combine(folder, "Fehler", "kaputt.json")));
        var error = File.ReadAllText(Path.Combine(folder, "Fehler", "kaputt.json" + Core.Production.Hotfolder.ErrorSuffix));
        Assert.Contains("kaputt.json", error);
        Assert.Contains("Artikel", error);
        Assert.True(File.Exists(Path.Combine(folder, "vorlage.plakette")));
        Assert.True(File.Exists(Path.Combine(folder, "~temp.csv")));
        Assert.Contains("A4711", File.ReadAllText(Output));
        var status = hotfolder.Status;
        Assert.Equal((1, 1), (status.Processed, status.Failed));
        Assert.Equal("ERP", status.Name);
    }

    [Fact]
    public async Task Hotfolder_loescht_erledigte_Dateien_auf_Wunsch_und_prueft_Ordner()
    {
        var folder = _temp.File("eingang2");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.json"), "{ \"label\": \"artikel\", \"Artikel\": \"5\" }");
        var hotfolder = Hotfolder(folder, new HotfolderDefinition { DoneAction = HotfolderDoneAction.Delete });

        Assert.Equal(1, await hotfolder.ProcessPendingAsync(waitUntilStable: false, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(folder));

        var same = Hotfolder(folder, new HotfolderDefinition { ErrorFolder = folder });
        same.Start();
        Assert.False(same.Status.Running);
        Assert.Contains("überwachte Ordner", same.Status.LastMessage);
        var missing = Hotfolder(_temp.File("gibtsnicht"));
        missing.Start();
        Assert.False(missing.Status.Running);
    }

    [Fact]
    public async Task Hotfolder_laeuft_im_Hintergrund_bis_er_beendet_wird()
    {
        var folder = _temp.File("eingang3");
        Directory.CreateDirectory(folder);
        var hotfolder = Hotfolder(folder, new HotfolderDefinition { PollSeconds = 1 });
        var done = new TaskCompletionSource();
        hotfolder.StatusChanged += s =>
        {
            if (s.Processed > 0) done.TrySetResult();
        };
        hotfolder.Start();
        Assert.True(hotfolder.Status.Running);
        File.WriteAllText(Path.Combine(folder, "a.json"), "{ \"label\": \"artikel\", \"Artikel\": \"6\" }");

        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await hotfolder.StopAsync();

        Assert.False(hotfolder.Status.Running);
        Assert.True(File.Exists(Path.Combine(folder, "Erledigt", "a.json")));
    }
}
