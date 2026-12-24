// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.RegularExpressions;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Production;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing;

/// <summary>
/// „Alle Etiketten der Datei“ (<see cref="LabelSequence"/>, <c>--etikett alle</c>): Reihenfolge, Prüfung vor dem Senden, Zähler über
/// die Etiketten, Halt beim ersten Fehler, Freigabesperre. Gedruckt wird nur in Dateien und an 127.0.0.1.
/// </summary>
[Collection(Production.ProductionCollection.Name)]
public sealed class AllLabelsTests : IDisposable
{
    private static readonly IClock Clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
    private readonly TempFolder _temp = new();
    private readonly GlobalVariableStore _store;

    public AllLabelsTests()
    {
        _store = new GlobalVariableStore(_temp.File("global.json"));
        _store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }]);
        Settings(new PlaketteSettings());
    }

    public void Dispose() => _temp.Dispose();

    private bool _production;

    private void Settings(PlaketteSettings settings)
    {
        _production = settings.Production.LogFolder.Length > 0;
        SettingsStore.Save(settings with { GlobalVariablesPath = _store.Path }, _temp.File("einstellungen.json"));
    }

    /// <summary>Datei mit drei Etiketten verschiedener Größe: „Blatt 1“ (100 × 50), „Blatt 2“ (80 × 50), „Blatt 3“ (60 × 50 mm).</summary>
    internal static LabelDocument Three(Action<LabelDefinition, int>? change = null)
    {
        var document = new LabelDocument { Labels = [] };
        for (int i = 1; i <= 3; i++)
        {
            var label = new LabelDefinition { Id = "l" + i, Name = "Blatt " + i, Setup = { WidthMm = 120 - 20 * i, HeightMm = 50 } };
            label.MainPage.Items.Add(new TextItem { Id = "t", Name = "Text", X = 2, Y = 2, Content = "Seite " + i, FontHeightMm = 3 });
            change?.Invoke(label, i);
            document.Labels.Add(label);
        }
        return document;
    }

    private static void Serial(LabelDefinition label, int number)
    {
        label.Variables.Add(new GlobalVariableReference { Name = "Serie" });
        label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "SN{Serie}", FontHeightMm = 3 });
    }

    private string Save(LabelDocument document)
    {
        var path = _temp.File("drei.plakette");
        LabelFile.Save(LabelValidator.Normalize(document), path);
        return path;
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"), Clock = Clock, Layers = SettingsLayers.Empty, Platform = () => new UnsupportedPlatform(),
            Production = _production,
        };
        return (CommandLine.Run(args, context), output.ToString(), error.ToString());
    }

    private string Global => _store.Load().Single().Value;

    /// <summary>Die Texte der Formate in ihrer Reihenfolge: „Seite 1 SN500“ …</summary>
    internal static List<string> Pages(string zpl) =>
        [.. zpl.Split("^XA").Skip(1).Select(block => string.Join(' ', Regex.Matches(block, "Seite [0-9]+|SN[0-9]+").Select(m => m.Value)))];

    // ================= Befehlszeile =================

    [Fact]
    public void Datei_Drucker_bekommt_alle_Formate_in_der_richtigen_Reihenfolge()
    {
        var path = Save(Three());
        var target = _temp.File("aus.zpl");
        File.WriteAllText(target, "alter Inhalt");
        var (code, output, error) = Run("drucken", path, "--etikett", "alle", "--datei", target);
        Assert.True(code == CommandLine.ExitOk, error);
        string zpl = File.ReadAllText(target);
        Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], Pages(zpl));
        Assert.Contains("^PW800", zpl, StringComparison.Ordinal);
        Assert.Contains("^PW480", zpl, StringComparison.Ordinal);
        // Der erste Auftrag ersetzt die Datei wie immer
        Assert.DoesNotContain("alter Inhalt", zpl, StringComparison.Ordinal);
        Assert.Equal(3, output.Split(target).Length - 1);
    }

    [Fact]
    public void Netzwerkdrucker_und_Druckprotokoll_bekommen_drei_Auftraege()
    {
        var path = Save(Three());
        Settings(new PlaketteSettings { Production = new ProductionSettings { LogFolder = _temp.File("protokoll") } });
        using var printer = new ResettingPrinter(reset: false);
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--netzwerk", printer.Definition.Address, "--ohne-status");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], Pages(printer.Received));
        var log = new ProductionLog(_temp.File("protokoll")).Read();
        Assert.Equal(3, log.Count(e => e.Kind == ProductionEventKind.Printed));
    }

    [Fact]
    public void Fehler_an_einem_Etikett_druckt_nichts_und_nennt_es()
    {
        // Etikett 2: Buchstaben in einem EAN-13; die globale Nummer ist danach wieder frei
        var path = Save(Three((label, i) =>
        {
            Serial(label, i);
            if (i == 2) label.MainPage.Items.Add(new BarcodeItem { Id = "b", Symbology = Symbology.Ean13, Content = "ABC", X = 2, Y = 20 });
        }));
        var target = _temp.File("aus.zpl");
        var (code, output, error) = Run("drucken", path, "--etikett", "alle", "--datei", target);
        Assert.Equal(CommandLine.ExitError, code);
        Assert.False(File.Exists(target));
        Assert.Equal("", output);
        Assert.Contains("Etikett 2 „Blatt 2“: ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Blatt 1", error, StringComparison.Ordinal);
        Assert.Equal("500", Global);

        var converted = _temp.File("um.zpl");
        Assert.Equal(CommandLine.ExitError, Run("umwandeln", path, converted, "--etikett", "alle").Code);
        Assert.False(File.Exists(converted));
    }

    [Fact]
    public void Verbindungsabbruch_haelt_an_und_nennt_wie_viele_gesendet_sind()
    {
        var path = Save(Three(Serial));
        using var printer = new ResettingPrinter(reset: true, good: 1);
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--netzwerk", printer.Definition.Address, "--ohne-status");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("1 von 3 Etiketten der Datei gesendet. Etikett 2 „Blatt 2“: ", error, StringComparison.Ordinal);
        Assert.Equal(["Seite 1 SN500", "Seite 2 SN501"], Pages(printer.Received));
        // Das unklare Etikett zählt als verbraucht, das dritte gibt seine Nummer zurück
        Assert.Equal("502", Global);
    }

    [Fact]
    public void Nicht_erreichbarer_Drucker_verbraucht_keine_Nummer()
    {
        var path = Save(Three(Serial));
        using var away = new UnreachablePrinter();
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--netzwerk", away.Definition.Address, "--ohne-status", "--menge", "2");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("0 von 3", error, StringComparison.Ordinal);
        Assert.Equal("500", Global);
    }

    [Fact]
    public void Globale_und_gemerkte_Zaehler_laufen_ueber_die_Etiketten_weiter()
    {
        var target = _temp.File("aus.zpl");
        Assert.Equal(CommandLine.ExitOk, Run("drucken", Save(Three(Serial)), "--etikett", "alle", "--menge", "2", "--datei", target).Code);
        Assert.Equal(["Seite 1 SN500", "Seite 1 SN501", "Seite 2 SN502", "Seite 2 SN503", "Seite 3 SN504", "Seite 3 SN505"], Pages(File.ReadAllText(target)));
        Assert.Equal("506", Global);

        // Gemerkter Wert: derselbe Name in allen Etiketten, geschrieben erst nach dem Druck
        var remembering = Save(Three((label, _) =>
        {
            label.Variables.Add(new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true });
            label.MainPage.Items.Add(new TextItem { Id = "s", X = 2, Y = 10, Content = "SN{Serie}", FontHeightMm = 3 });
        }));
        // Umwandeln zählt gleich, verbraucht aber nichts
        Assert.Equal(CommandLine.ExitOk, Run("umwandeln", remembering, target, "--etikett", "alle").Code);
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], Pages(File.ReadAllText(target)));
        Assert.Equal(CommandLine.ExitOk, Run("drucken", remembering, "--etikett", "alle", "--datei", target).Code);
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], Pages(File.ReadAllText(target)));
        Assert.Equal(CommandLine.ExitOk, Run("drucken", remembering, "--etikett", "alle", "--datei", target).Code);
        Assert.Equal(["Seite 1 SN103", "Seite 2 SN104", "Seite 3 SN105"], Pages(File.ReadAllText(target)));
    }

    [Fact]
    public void Werte_gehen_an_die_Etiketten_die_sie_abfragen()
    {
        var path = Save(Three((label, i) =>
        {
            if (i != 2) return;
            label.Variables.Add(new PromptVariable { Name = "Charge", DefaultValue = "SN0" });
            label.MainPage.Items.Add(new TextItem { Id = "c", X = 2, Y = 10, Content = "{Charge}", FontHeightMm = 3 });
        }));
        var target = _temp.File("aus.zpl");
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", target, "--var", "Charge=SN77");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(["Seite 1", "Seite 2 SN77", "Seite 3"], Pages(File.ReadAllText(target)));
        // Ein Name, den kein Etikett kennt, bleibt ein Fehler
        (code, _, error) = Run("drucken", path, "--etikett", "alle", "--datei", target, "--var", "Karge=SN77");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("Karge", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_als_Datei_Drucker_wird_abgelehnt_bevor_etwas_geschrieben_ist()
    {
        var path = Save(Three());
        var target = _temp.File("aus.pdf");
        Settings(new PlaketteSettings { Printers = [new PrinterDefinition("p", "PDF", PrinterKind.File, target) { Language = PrinterLanguage.Raster }] });
        var (code, _, error) = Run("drucken", path, "--etikett", "alle", "--drucker", "PDF");
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("„PDF“ schreibt ein PDF", error, StringComparison.Ordinal);
        Assert.False(File.Exists(target));
    }

    // ================= Druckprotokoll =================

    /// <summary>Drei Etiketten, die auf dasselbe eingebettete Bild verweisen (wie die Seiten eines importierten PDF auf das PDF).</summary>
    private static LabelDocument WithPicture()
    {
        var document = Three();
        string id = LabelAssets.Add(document, Rendering.Images.ImageFixtures.Png(), "image/png", "bild.png");
        foreach (var label in document.Labels) label.MainPage.Items.Add(new ImageItem { Id = "p", X = 20, Y = 20, AssetId = id });
        return document;
    }

    [Fact]
    public void Protokoll_legt_die_Datei_einmal_ab_und_nennt_das_Etikett()
    {
        var path = Save(WithPicture());
        var folder = _temp.File("protokoll");
        Settings(new PlaketteSettings { Production = new ProductionSettings { LogFolder = folder } });
        string[] print = ["drucken", path, "--datei", _temp.File("aus.zpl"), "--etikett"];
        var (code, _, error) = Run([.. print, "alle"]);
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Equal(CommandLine.ExitOk, Run([.. print, "2"]).Code);
        var log = new ProductionLog(folder);
        Assert.Equal([1, 2, 3, 2], log.Read().Select(e => e.Label));
        Assert.All(log.Read(), e => Assert.Equal(TemplateHash.OfFile(path), e.TemplateHash));
        var stored = Assert.Single(Directory.GetFiles(Path.Combine(folder, "vorlagen")));
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(stored));

        // Einstellungen nur für diesen Druck: eine zweite Fassung, nicht je Etikett eine; jedes Etikett darin ist das gedruckte
        Assert.Equal(CommandLine.ExitOk, Run([.. print, "alle", "--schwaerzung", "12"]).Code);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, "vorlagen")).Length);
        var dark = Assert.Single(log.Read().Skip(4).Select(e => e.TemplateHash).Distinct());
        var version = new ProductionArchive(folder).LoadTemplate(dark)!;
        Assert.Equal([12, 12, 12], version.Labels.Select(l => l.Setup.Darkness));
        Assert.Contains("Etikett 3", ProductionReport.Write(log.Read(), log.Verify(), ReportFormat.Csv, Clock.Now), StringComparison.Ordinal);
    }

    [Fact]
    public void Ein_fuer_den_Druck_geaendertes_Etikett_steht_fuer_sich_im_Protokoll()
    {
        // Mit Einstellungen nur für diesen Druck ist das Etikett eine Kopie; --setzen ändert nur sie, nicht die Datei
        var path = Save(WithPicture());
        var folder = _temp.File("protokoll");
        Settings(new PlaketteSettings { Production = new ProductionSettings { LogFolder = folder } });
        var (code, _, error) = Run("drucken", path, "--datei", _temp.File("aus.zpl"), "--etikett", "2", "--schwaerzung", "12", "--setzen", "Text=Seite 9");
        Assert.True(code == CommandLine.ExitOk, error);
        var entry = Assert.Single(new ProductionLog(folder).Read());
        Assert.Null(entry.Label);
        var version = new ProductionArchive(folder).LoadTemplate(entry.TemplateHash)!;
        Assert.Equal("Seite 9", Assert.IsType<TextItem>(Assert.Single(version.Labels).MainPage.Items[0]).Content);
    }

    [Fact]
    public void Einstellungen_fuer_den_Druck_verdoppeln_die_eingebetteten_Dateien_nicht()
    {
        var document = WithPicture();
        var labels = LabelSequence.Split(document).Select(l => JobPreparation.ApplyOverrides(l, new PrinterOverrides { Darkness = 12 })).ToList();
        Assert.All(labels, l => Assert.Same(document.Assets[0].Data, Assert.Single(l.Assets).Data));
        Assert.All(labels, l => Assert.Equal(12, l.Setup.Darkness));
        Assert.All(document.Labels, l => Assert.Null(l.Setup.Darkness));
        // Die Liste ist eine eigene: Eine Datei mehr in der Kopie kommt nicht ins Original
        LabelAssets.Add(labels[0], [1, 2, 3], "image/png");
        Assert.Single(document.Assets);
    }

    [Fact]
    public async Task Nachdruck_an_eine_Gruppe_nimmt_die_Sprache_des_gedruckten_Etiketts()
    {
        var path = Save(Three((label, i) =>
        {
            label.Setup.Printer = new PrinterBinding { Language = i == 2 ? PrinterLanguage.Epl2 : PrinterLanguage.Cpcl };
        }));
        var monitor = new ProductionMonitor(new ProductionSettings { LogFolder = _temp.File("protokoll"), ReprintReasonRequired = false }, Clock, "anna", "PC1");
        var member = new PrinterDefinition("m", "Mitglied", PrinterKind.File, _temp.File("aus.prn"));
        var group = new PrinterDefinition("g", "Gruppe", PrinterKind.Group, "") { Members = ["m"] };
        Settings(new PlaketteSettings { Printers = [member, group], Production = monitor.Settings });
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "2", "--drucker", "Gruppe").Code);
        byte[] printed = File.ReadAllBytes(member.Address);
        File.Delete(member.Address);

        // Das Protokoll nennt bei einer Gruppe keine Sprache; sie kommt aus Etikett 2 der abgelegten Datei, nicht aus dem ersten
        var original = Assert.Single(monitor.Log.Read());
        Assert.Equal((2, null), (original.Label, original.Language));
        using var settings = PrintGate.UseSettings(() => new PlaketteSettings { Printers = [member with { Language = PrinterLanguage.Epl2 }, group] }, local: true);
        var result = await Reprint.RunAsync(monitor, original, group, null, () => new UnsupportedPlatform(), CancellationToken.None, checkStatus: false);
        Assert.True(result.Success, result.Message);
        Assert.Equal(printed, File.ReadAllBytes(member.Address));
        Assert.Equal(2, monitor.Log.Read()[^1].Label);
    }

    // ================= Freigabesperre =================

    [Fact]
    public void Freigegebene_Datei_druckt_mit_Sperre_jedes_ihrer_Etiketten()
    {
        var path = Save(Three());
        var production = new ProductionSettings { LogFolder = _temp.File("protokoll"), ApprovalLock = true };
        Settings(new PlaketteSettings { Production = production });
        var target = _temp.File("aus.zpl");
        Assert.Equal(CommandLine.ExitRefused, Run("drucken", path, "--etikett", "alle", "--datei", target).Code);
        Assert.False(File.Exists(target));

        var document = LabelFile.Load(path);
        var monitor = new ProductionMonitor(production, Clock, "anna", "PC1");
        monitor.Approve(path, document, "anna", "geprüft");
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "alle", "--datei", target).Code);
        Assert.Equal(["Seite 1", "Seite 2", "Seite 3"], Pages(File.ReadAllText(target)));
        Assert.Equal(CommandLine.ExitOk, Run("drucken", path, "--etikett", "2", "--datei", target).Code);
        // Auch der Nachdruck eines Etiketts gehört zur freigegebenen Datei
        Assert.Null(monitor.CheckReprint(monitor.Log.Read()[^1], new PrinterDefinition("d", "Datei", PrinterKind.File, target), "verschmutzt"));

        // Nur unverändert aus der freigegebenen Datei: ein geänderter Inhalt bleibt gesperrt
        Assert.Equal(CommandLine.ExitRefused, Run("drucken", path, "--etikett", "2", "--datei", target, "--schwaerzung", "30").Code);
    }

    // ================= Kern =================

    [Fact]
    public async Task Abbruch_nennt_den_Stand_und_gibt_die_uebrigen_Nummern_zurueck()
    {
        var sequence = Sequence(Three(Serial));
        using var cancel = new CancellationTokenSource();
        int printed = 0;
        var result = await sequence.SendAsync((_, _, ct) =>
        {
            if (++printed < 2) return Task.FromResult(new PrintResult(true, "ok", 1, 1));
            cancel.Cancel();
            throw new SendCanceledException(null, ct);
        }, null, cancel.Token);
        Assert.False(result.Success);
        Assert.NotNull(result.Canceled);
        Assert.Equal("Drucken wurde abgebrochen: 1 von 3 Etiketten der Datei gesendet. Ein Teil von Etikett 2 „Blatt 2“ kann den Drucker schon erreicht haben.", result.Message);
        Assert.Equal("502", Global);

        // Vor dem Senden abgebrochen: nichts verbraucht
        sequence = Sequence(Three(Serial));
        result = await sequence.SendAsync((_, _, _) => throw new InvalidOperationException("darf nicht senden"), null, cancel.Token);
        Assert.Equal("Drucken wurde abgebrochen: 0 von 3 Etiketten der Datei gesendet.", result.Message);
        Assert.Equal("502", Global);
    }

    [Fact]
    public async Task Hinweise_gleicher_Art_stehen_nur_einmal_in_der_Meldung()
    {
        var sequence = Sequence(Three());
        var warning = new Core.Devices.Profiles.PrintWarning("print.test", "Hinweis", "setup");
        var result = await sequence.SendAsync((_, _, _) => Task.FromResult(new PrintResult(true, "eine Zeile" + Environment.NewLine + "Protokoll voll", 2, 10) { Warnings = [warning] }),
            null, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(["3 Etikett(en) an „Lager“ gesendet.", "Protokoll voll"], result.Message.Split(Environment.NewLine));
        Assert.Equal([warning], result.Warnings);
        Assert.Equal(6, result.LabelCount);
    }

    [Fact]
    public async Task Meldung_nennt_jeden_Drucker_mit_seinen_Etiketten()
    {
        var sequence = Sequence(Three(), i => i == 1 ? new PrinterDefinition("d", "Ablage", PrinterKind.File, "b.zpl") : Printer);
        var used = new List<string>();
        var result = await sequence.SendAsync((_, printer, _) =>
        {
            used.Add(printer.Name);
            return Task.FromResult(new PrintResult(true, "ok", 1, 1));
        }, null, CancellationToken.None);
        Assert.Equal(["Lager", "Ablage", "Lager"], used);
        Assert.Equal(["2 Etikett(en) an „Lager“ gesendet.", "1 Etikett(en) als ZPL in „b.zpl“ gespeichert."], result.Message.Split(Environment.NewLine));
    }

    private static readonly PrinterDefinition Printer = new("n", "Lager", PrinterKind.Network, "127.0.0.1:9");

    private LabelSequence Sequence(LabelDocument document, Func<int, PrinterDefinition>? printer = null)
    {
        var sequence = new LabelSequence();
        foreach (var (label, index) in LabelSequence.Split(document).Select((l, i) => (l, i)))
        {
            var none = new Dictionary<string, string>();
            var starts = new Dictionary<string, long>();
            var data = DataJob.Prepare(label, 1, 1, none, starts, Clock, new DataJobOptions { GlobalVariablesPath = _store.Path, Chain = sequence.Chain }, reserve: true);
            sequence.Add(new LabelSequenceItem(LabelSequence.Title(label, index), new PrintJob(label, 1, 1, none, starts) { Data = data.Context }, data, printer?.Invoke(index) ?? Printer));
        }
        return sequence;
    }

    [Theory]
    [InlineData("Adresse", "Etikett 3 „Adresse“")]
    [InlineData("", "Etikett 3")]
    [InlineData("Etikett 3", "Etikett 3")]
    public void Titel_nennt_Nummer_und_Namen(string name, string title) =>
        Assert.Equal(title, LabelSequence.Title(new LabelDocument { Labels = [new LabelDefinition { Name = name }] }, 2));
}
