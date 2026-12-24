// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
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
/// Zähler mit „Letzten Wert merken“ über die Aufträge einer Auftragsdatei: Gesendet wird gesammelt, jede Zeile bekommt
/// trotzdem ihre eigene Nummer – auch wenn zwei Läufe zugleich mit derselben Vorlage drucken.
/// </summary>
[Collection(ProductionCollection.Name)]
public sealed class JobRunnerCounterTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 11, 0, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();

    public JobRunnerCounterTests()
    {
        Directory.CreateDirectory(_temp.File("v"));
        Template("s");
    }

    public void Dispose() => _temp.Dispose();

    private void Template(string name, Action<CounterVariable>? change = null)
    {
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 100, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Artikel", Required = true });
        var counter = new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true };
        change?.Invoke(counter);
        document.Variables.Add(counter);
        document.Items.Add(new TextItem { Id = "t1", X = 2, Y = 2, Content = "A{Artikel} SN{Serie}", FontHeightMm = 2 });
        LabelFile.Save(LabelValidator.Normalize(document), _temp.File("v", name + ".plakette"));
    }

    private JobRunner Runner(params PrinterDefinition[] printers) => new(new JobRunnerOptions
    {
        TemplateFolder = _temp.File("v"),
        DefaultTemplate = "s",
        Settings = new PlaketteSettings { Printers = [.. printers], DefaultPrinterId = printers[0].Id, CheckPrinterStatus = false },
        Source = ProductionSource.Hotfolder,
        Clock = new FixedClock(Now),
        Platform = () => new UnsupportedPlatform(),
    });

    private PrinterDefinition Printer(string name) => new(name, name, PrinterKind.File, _temp.File(name + ".zpl"));

    private static List<string> Serials(string zpl) => Regex.Matches(zpl, "A[^ ^]* SN[0-9]+").Select(m => m.Value).ToList();

    private string Next(string template = "s") => DynamicValues.Read(_temp.File("v", template + ".plakette"))["Serie"].Value;

    [Fact]
    public async Task Jede_Zeile_bekommt_ihre_Nummer_eine_fehlerhafte_verbraucht_keine()
    {
        var outcomes = await Runner(Printer("p")).RunAsync(CommandFiles.Parse("Artikel\nX1\nX2\nX3\n", "a.csv", CommandFileFormat.Csv), default);
        Assert.All(outcomes, o => Assert.True(o.Success, o.Message));
        Assert.Equal(["AX1 SN100", "AX2 SN101", "AX3 SN102"], Serials(File.ReadAllText(_temp.File("p.zpl"))));
        Assert.Equal("103", Next());

        // Mittlere Zeile ohne Pflichteingabe, Menge 2 in der letzten; der nächste Lauf schließt an
        outcomes = await Runner(Printer("p")).RunAsync(CommandFiles.Parse("Artikel;_QUANTITY\nY1;1\n;1\nY3;2\n", "b.csv", CommandFileFormat.Csv), default);
        Assert.Equal([true, false, true], outcomes.Select(o => o.Success));
        Assert.Equal(["AY1 SN103", "AY3 SN104", "AY3 SN105"], Serials(File.ReadAllText(_temp.File("p.zpl"))));
        Assert.Equal("106", Next());
    }

    [Fact]
    public async Task Ein_Zaehler_je_Artikel_beginnt_bei_jedem_Wechsel_neu_auch_im_naechsten_Lauf()
    {
        Template("s", c => (c.Start, c.ResetOnChangeOf) = (1, "Artikel"));
        async Task<string> Run(string articles)
        {
            var outcomes = await Runner(Printer("p")).RunAsync(CommandFiles.Parse("Artikel;_QUANTITY\n" + string.Concat(articles.Select(a => a + ";3\n")), "a.csv", CommandFileFormat.Csv), default);
            Assert.All(outcomes, o => Assert.True(o.Success, o.Message));
            return string.Join(' ', Serials(File.ReadAllText(_temp.File("p.zpl"))).Select(s => s[1..].Replace(" SN", "", StringComparison.Ordinal)));
        }
        Assert.Equal("A1 A2 A3 A4 A5 A6 B1 B2 B3 C1 C2 C3", await Run("AABC"));
        // Derselbe Artikel geht in der nächsten Datei weiter, ein anderer beginnt neu; die Druck-API zeigt dieselben Nummern
        Assert.Equal(["AC SN4"], Serials(System.Text.Encoding.UTF8.GetString(Runner(Printer("p")).RenderZpl(new ProductionJob { Variables = [new("Artikel", "C")] }, default))));
        Assert.Equal(["AA SN1"], Serials(System.Text.Encoding.UTF8.GetString(Runner(Printer("p")).RenderZpl(new ProductionJob { Variables = [new("Artikel", "A")] }, default))));
        Assert.Equal("C4 C5 C6", await Run("C"));
        Assert.Equal("A1 A2 A3", await Run("A"));
        Assert.Equal("B1 B2 B3", await Run("B"));
    }

    [Fact]
    public async Task Wechselnde_Drucker_und_Vorlagen_zaehlen_je_Vorlage_weiter()
    {
        Template("z");
        ProductionJob Job(string template, string printer, string article) => new() { Template = template, Printer = printer, Variables = [new("Artikel", article)] };
        var outcomes = await Runner(Printer("p"), Printer("q")).RunAsync(
            [Job("s", "p", "1"), Job("z", "p", "2"), Job("s", "q", "3"), Job("s", "q", "4"), Job("z", "q", "5")], default);
        Assert.All(outcomes, o => Assert.True(o.Success, o.Message));
        Assert.Equal(["A1 SN100", "A2 SN100"], Serials(File.ReadAllText(_temp.File("p.zpl"))));
        Assert.Equal(["A3 SN101", "A4 SN102", "A5 SN101"], Serials(File.ReadAllText(_temp.File("q.zpl"))));
        Assert.Equal("103", Next());
        Assert.Equal("102", Next("z"));
    }

    [Fact]
    public async Task Vorlage_mit_verschieden_eingestellten_Etiketten_zaehlt_nach_ihrem_ersten_weiter()
    {
        // Eine Auftragsdatei druckt immer das erste Etikett der Vorlage; die übrigen zählen anders und stören nicht
        var document = Plakette.Tests.Printing.AllLabelsTests.Three((label, i) =>
        {
            Plakette.Tests.Printing.AllLabelsCommandTests.Asked(label);
            var counter = (CounterVariable)label.Variables[0];
            (counter.Step, counter.Start) = (i, 100 * i);
            if (i == 1) ((TextItem)label.MainPage.Items[0]).Content = "Ax";
        });
        LabelFile.Save(LabelValidator.Normalize(document), _temp.File("v", "m.plakette"));
        ProductionJob Job(params KeyValuePair<string, string>[] values) => new() { Template = "m", Variables = [.. values] };
        // Ein Startwert in einer Zeile gilt ab dieser Zeile
        var outcomes = await Runner(Printer("p")).RunAsync([Job(), Job(), Job(new KeyValuePair<string, string>("Serie", "500")), Job()], default);
        Assert.All(outcomes, o => Assert.True(o.Success, o.Message));
        Assert.Equal(["SN100", "SN101", "SN500", "SN501"], Regex.Matches(File.ReadAllText(_temp.File("p.zpl")), "SN[0-9]+").Select(m => m.Value));
        Assert.Equal("502", Next("m"));
    }

    [Fact]
    public async Task Zweiter_Lauf_wartet_bis_der_erste_mit_der_Vorlage_fertig_ist()
    {
        // Der erste Lauf hängt beim Senden: Der Drucker hat alles gelesen, schließt aber noch nicht
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var got = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var printing = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var buffer = new byte[4096];
            while (await client.GetStream().ReadAsync(buffer) > 0) got.TrySetResult();
            await close.Task;
        });
        var first = Runner(new PrinterDefinition("n", "n", PrinterKind.Network, listener.LocalEndpoint.ToString()!))
            .RunAsync([new ProductionJob { Variables = [new("Artikel", "1")] }], default);
        await got.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = Task.Run(() => Runner(Printer("p")).RunAsync([new ProductionJob { Variables = [new("Artikel", "2")] }], default));
        await Task.Delay(100);
        close.SetResult();
        Assert.All((await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(60))).SelectMany(o => o), o => Assert.True(o.Success, o.Message));
        await printing;
        Assert.Equal(["A2 SN101"], Serials(File.ReadAllText(_temp.File("p.zpl"))));
        Assert.Equal("102", Next());
    }

    [Fact]
    public async Task Laeufe_mit_denselben_Vorlagen_in_verschiedener_Reihenfolge_blockieren_sich_nicht()
    {
        Template("z");
        List<ProductionJob> Jobs(string first, string second) =>
            [.. Enumerable.Range(0, 20).Select(i => new ProductionJob { Template = i % 2 == 0 ? first : second, Variables = [new("Artikel", first + i)] })];
        var runs = new[] { ("s", "z"), ("z", "s"), ("s", "z"), ("z", "s") }
            .Select((t, i) => Task.Run(() => Runner(Printer("p" + i)).RunAsync(Jobs(t.Item1, t.Item2), default))).ToList();
        Assert.All((await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(120))).SelectMany(o => o), o => Assert.True(o.Success, o.Message));
        // 4 Läufe × 10 Aufträge je Vorlage, keine Nummer doppelt und keine Lücke. Eine Datei hat nur die letzte Sendung eines
        // Laufs – gezählt wird deshalb am gemerkten Stand
        Assert.Equal("140", Next());
        Assert.Equal("140", Next("z"));
    }
}
