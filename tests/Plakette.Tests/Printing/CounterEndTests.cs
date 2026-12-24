// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.RegularExpressions;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing;

/// <summary>
/// Gemerkte und globale Zähler an ihrem Ende (Maximum, Minimum, feste Länge, null): Keine Nummer kommt zweimal, und angehalten wird nur ein
/// Zähler, der wirklich Nummern druckt und weder neu beginnt noch je Auftrag zurückgesetzt wird.
/// </summary>
[Collection(Production.ProductionCollection.Name)]
public sealed class CounterEndTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _temp = new();

    public CounterEndTests() =>
        SettingsStore.Save(new PlaketteSettings { CheckPrinterStatus = false, GlobalVariablesPath = _temp.File("global.json") }, _temp.File("einstellungen.json"));

    public void Dispose() => _temp.Dispose();

    private static CounterVariable Counter(Action<CounterVariable>? change = null)
    {
        var counter = new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true };
        change?.Invoke(counter);
        return counter;
    }

    /// <summary>Speichert eine Datei mit einem Etikett je Zähler; ohne <paramref name="used"/> steht er nicht darauf.</summary>
    private string Save(Func<int, bool> used, params Variable[] counters)
    {
        var document = new LabelDocument { Labels = [] };
        foreach (var counter in counters)
        {
            int number = document.Labels.Count + 1;
            var label = new LabelDefinition { Id = "l" + number, Name = "Blatt " + number };
            label.Variables.Add(counter);
            label.Variables.Add(new PromptVariable { Name = "Auftrag" });
            label.MainPage.Items.Add(new TextItem { Id = "t", X = 2, Y = 2, Content = used(number) ? "SN{Serie}" : "SN-", FontHeightMm = 3 });
            document.Labels.Add(label);
        }
        var path = _temp.File("x.plakette");
        LabelFile.Save(LabelValidator.Normalize(document), path);
        return path;
    }

    private string Save(params Variable[] counters) => Save(_ => true, counters);

    private const string Refused = "abgelehnt";

    /// <summary>Druckt in eine Datei und nennt die Nummern („-“ = ohne Zähler), gleiche eines Etiketts einmal (^PQ); <see cref="Refused"/> = nichts gedruckt.</summary>
    private string Print(string path, params string[] more)
    {
        var target = _temp.File("aus.zpl");
        File.Delete(target);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = _temp.File("einstellungen.json"), Clock = new FixedClock(Now), Layers = SettingsLayers.Empty,
            Platform = () => new UnsupportedPlatform(), Production = false, Modules = AppModules.Catalog,
        };
        int code = CommandLine.Run(["drucken", path, "--datei", target, .. more], context);
        Assert.Equal(code == CommandLine.ExitOk, File.Exists(target));
        return File.Exists(target) ? string.Join(',', Regex.Matches(File.ReadAllText(target), @"SN([-0-9A-Za-z]*)").Select(m => m.Groups[1].Value)) : Refused;
    }

    // ================= Keine Nummer doppelt =================

    [Theory]
    [InlineData(CounterMode.Smart)]
    [InlineData(CounterMode.CharacterSet)]
    public void Ein_Textzaehler_rueckwaerts_ist_nach_null_zu_Ende(CounterMode mode)
    {
        void Down(CounterVariable c) => (c.Mode, c.Allowed, c.StartText, c.Step, c.PromptForStart) = (mode, AllowedCharacters.Digits, "002", -1, true);
        var path = Save(Counter(Down));
        Assert.Equal(["002,001,000", Refused, Refused], Enumerable.Range(0, 3).Select(_ => Print(path, "--menge", "3")));

        // Ein Startwert beginnt eine neue Folge; auch einzeln gedruckt endet sie bei null
        Assert.Equal(["1", "0", Refused], new[] { Print(path, "--start", "Serie=1"), Print(path), Print(path) });
    }

    [Fact]
    public void Alle_Etiketten_und_CSV_wiederholen_nach_null_keine_Nummer()
    {
        void Down(CounterVariable c) => (c.Mode, c.StartText, c.Step) = (CounterMode.Smart, "002", -1);
        Assert.Equal(Refused, Print(Save(Counter(Down), Counter(Down)), "--etikett", "alle", "--menge", "3"));
        Assert.Equal("002,001", Print(Save(Counter(Down), Counter(Down)), "--etikett", "alle"));

        File.Delete(_temp.File("x.dvv"));
        File.WriteAllText(_temp.File("d.csv"), "Auftrag\nA\nB\nC\nD\n");
        Assert.Equal(Refused, Print(Save(Counter(Down)), "--csv", _temp.File("d.csv")));
        File.WriteAllText(_temp.File("d.csv"), "Auftrag\nA\nB\nC\n");
        Assert.Equal("002,001,000", Print(_temp.File("x.plakette"), "--csv", _temp.File("d.csv")));
    }

    [Fact]
    public void Ein_globaler_Zaehler_ist_nach_null_und_am_Ende_des_Zahlenbereichs_zu_Ende()
    {
        var store = new GlobalVariableStore(_temp.File("global.json"));
        var path = Save(new GlobalVariableReference { Name = "Serie", GlobalName = "G" });
        store.Save([new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Mode = CounterMode.Smart, Value = "001", Step = -1 }]);
        Assert.Equal(["001,000", Refused], new[] { Print(path, "--menge", "2"), Print(path) });
        store.Save([new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Value = "9223372036854775806" }]);
        Assert.Equal(["9223372036854775806,9223372036854775807", Refused], new[] { Print(path, "--menge", "2"), Print(path) });

        path = Save(Counter(c => c.Start = long.MaxValue));
        Assert.Equal(["9223372036854775807", Refused], new[] { Print(path), Print(path) });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Mit_einer_hoeheren_Grenze_geht_es_nach_dem_Ende_ohne_Luecke_weiter(int each)
    {
        var path = Save(Counter(c => (c.Maximum, c.RepeatEach) = ("102", each)));
        Assert.Equal("100,101,102", Print(path, "--menge", (3 * each).ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(Refused, Print(path));
        Save(Counter(c => (c.Maximum, c.RepeatEach) = ("200", each)));
        Assert.Equal("103,104", Print(path, "--menge", (2 * each).ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Nach_dem_Ende_haelt_kein_Etikett_die_letzte_Nummer_fuer_angebrochen()
    {
        // Etikett 1 endet genau am Maximum, Etikett 2 zählt mit mehr „Etiketten je Wert“ weiter
        var path = Save(Counter(c => c.Maximum = "102"), Counter(c => c.RepeatEach = 2));
        Assert.Equal("100,101,102,103,104", Print(path, "--etikett", "alle", "--menge", "3"));

        // Dasselbe bei einem Etikett, das nach dem Ende andere Einstellungen bekommt
        File.Delete(DynamicValues.PathNextTo(path));
        Save(Counter(c => c.Maximum = "102"));
        Assert.Equal(["100,101,102", Refused], new[] { Print(path, "--menge", "3"), Print(path) });
        // −1 = verbraucht: 1.6.0 liest das als 0 (eine große Zahl zählte es ohne Grenzen als Schritte dazu)
        Assert.StartsWith("Serie\t102\t-1\t", File.ReadAllText(DynamicValues.PathNextTo(path)), StringComparison.Ordinal);
        Save(Counter(c => c.RepeatEach = 2));
        Assert.Equal("103,104", Print(path, "--menge", "3"));
    }

    [Fact]
    public void Nach_dem_Ende_gilt_auch_die_letzte_Nummer_eines_globalen_Zaehlers_als_verbraucht()
    {
        var store = new GlobalVariableStore(_temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Value = "101", Maximum = "102" }]);
        var path = Save(new GlobalVariableReference { Name = "Serie", GlobalName = "G" });
        Assert.Equal(["101,102", Refused], new[] { Print(path, "--menge", "2"), Print(path) });
        // Wie im Dialog: laden, ändern, speichern
        var ended = store.Load()[0];
        Assert.Equal(("102", -1), (ended.Value, ended.RepeatState));
        (ended.Maximum, ended.RepeatEach) = (null, 3);
        store.Save([ended]);
        Assert.Equal("103,104", Print(path, "--menge", "4"));
    }

    [Fact]
    public void Ein_Zaehler_im_Drucker_beginnt_nach_dem_Ende_mit_der_naechsten_Nummer()
    {
        static void InPrinter(CounterVariable c) => (c.PrinterCounter, c.Digits) = (PrinterResourceUse.Always, 6);
        var path = Save(Counter(c => { InPrinter(c); c.Maximum = "102"; }));
        string Next()
        {
            var document = LabelFile.Load(path);
            ((TextItem)document.PrimaryLabel.MainPage.Items[0]).Content = "{Serie}";
            var job = DataJob.Prepare(document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(Now), new DataJobOptions { LabelFilePath = path }, reserve: true);
            var errors = job.Engine.Validate(1);
            job.Complete();
            return errors.Count > 0 ? errors[0].Message : job.Engine.Resolve(0).PrinterFields["Serie"].Counted;
        }
        Assert.Equal(["000100", "000101", "000102"], Enumerable.Range(0, 3).Select(_ => Next()));
        Assert.Equal("Zähler „Serie“ überschreitet bei Etikett 1 das Maximum 102.", Next());
        Save(Counter(InPrinter));
        Assert.Equal("000103", Next());
    }

    // ================= Nur anhalten, wo Nummern doppelt vorkämen =================

    [Theory]
    [InlineData(null)]
    [InlineData("100")]
    public void Neubeginn_nach_dem_Ende_eingeschaltet_zaehlt_von_vorn(string? minimum)
    {
        var path = Save(Counter(c => (c.Minimum, c.Maximum) = (minimum, "102")));
        Assert.Equal("100,101,102", Print(path, "--menge", "3"));
        Assert.Equal(Refused, Print(path));
        Save(Counter(c => (c.Minimum, c.Maximum, c.RolloverAtLimits) = (minimum, "102", true)));
        Assert.Equal(["100,101", "102,100", "101,102"], Enumerable.Range(0, 3).Select(_ => Print(path, "--menge", "2")));
    }

    [Fact]
    public void Neubeginn_eines_globalen_Zaehlers_nach_dem_Ende_eingeschaltet()
    {
        var store = new GlobalVariableStore(_temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Value = "100", Minimum = "100", Maximum = "102" }]);
        var path = Save(new GlobalVariableReference { Name = "Serie", GlobalName = "G" });
        Assert.Equal(["100,101,102", Refused], new[] { Print(path, "--menge", "3"), Print(path) });
        var ended = store.Load()[0];
        ended.RolloverAtLimits = true;
        store.Save([ended]);
        Assert.Equal(["100,101", "102,100"], Enumerable.Range(0, 2).Select(_ => Print(path, "--menge", "2")));
    }

    [Fact]
    public void Ein_Zaehler_je_Auftrag_beginnt_mit_jedem_Auftrag_neu()
    {
        // Karton 1 bis 3
        var path = Save(Counter(c => (c.Start, c.Maximum, c.ResetOnChangeOf) = (1, "3", "Auftrag")));
        Assert.Equal(["1,2,3", "1,2,3", "1,2,3"], "ABC".Select(order => Print(path, "--menge", "3", "--var", "Auftrag=" + order)));
    }

    [Fact]
    public async Task Ein_Zaehler_je_Auftrag_beginnt_auch_in_Auftragsdateien_neu()
    {
        Save(Counter(c => (c.Start, c.Maximum, c.ResetOnChangeOf) = (1, "3", "Auftrag")));
        var printer = new PrinterDefinition("p", "p", PrinterKind.File, _temp.File("p.zpl"));
        var runner = new JobRunner(new JobRunnerOptions
        {
            TemplateFolder = System.IO.Path.GetDirectoryName(printer.Address)!, DefaultTemplate = "x", Source = ProductionSource.Hotfolder, Clock = new FixedClock(Now),
            Settings = new PlaketteSettings { Printers = [printer], DefaultPrinterId = "p", CheckPrinterStatus = false }, Platform = () => new UnsupportedPlatform(),
        });
        var outcomes = await runner.RunAsync([.. "ABC".Select(order => new ProductionJob { Template = "x", Quantity = 3, Variables = [new("Auftrag", order.ToString())] })], default);
        Assert.All(outcomes, o => Assert.True(o.Success, o.Message));
        Assert.Equal(["1", "2", "3", "1", "2", "3", "1", "2", "3"], Regex.Matches(File.ReadAllText(printer.Address), "SN([0-9]+)").Select(m => m.Groups[1].Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ein_Zaehler_der_nicht_auf_dem_Etikett_steht_haelt_keinen_Druck_an(bool switchedOff)
    {
        var path = Save(_ => switchedOff, Counter(c => (c.Start, c.Maximum, c.Enabled) = (1, "2", !switchedOff)));
        Assert.All(Enumerable.Range(0, 5), _ => Assert.Equal(switchedOff ? "" : "-", Print(path)));
        Assert.NotEqual(Refused, Print(path, "--menge", "5"));
        // Er hat keine Nummer vergeben: Eingesetzt beginnt er mit der ersten
        Save(Counter(c => (c.Start, c.Maximum) = (1, "2")));
        Assert.Equal(["1", "2", Refused], new[] { Print(path), Print(path), Print(path) });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ein_Etikett_ohne_den_Zaehler_verbraucht_in_der_Folge_keine_Nummer(bool switchedOff)
    {
        // Etikett 1 stellt den Zähler genau gleich ein, vergibt aber keine Nummer
        var path = Save(number => switchedOff || number == 2, Counter(c => (c.Maximum, c.Enabled) = ("104", !switchedOff)), Counter(c => c.Maximum = "104"));
        string blank = switchedOff ? "" : "-";
        Assert.Equal([blank + ",100", blank + ",101"], Enumerable.Range(0, 2).Select(_ => Print(path, "--etikett", "alle")));
        // Bis zum Maximum: drei Nummern sind noch frei
        Assert.Equal(blank + ",102,103,104", Print(path, "--etikett", "alle", "--menge", "3"));
        Assert.Equal(Refused, Print(path, "--etikett", "alle"));
    }

    [Fact]
    public void Die_Grenzen_eines_Zaehlers_der_nicht_auf_dem_Etikett_steht_gelten_dort_nicht()
    {
        var path = Save(number => number == 1, Counter(), Counter(c => c.Maximum = "105"));
        Assert.Equal("100,101,102,103,104,105,106", Print(path, "--etikett", "1", "--menge", "7"));
        // Der Stand (107) liegt hinter dem Maximum, das Etikett 2 eingestellt hat
        Assert.Equal("-", Print(path, "--etikett", "2", "--menge", "2"));
        Assert.Equal(["107,-", "108,-"], Enumerable.Range(0, 2).Select(_ => Print(path, "--etikett", "alle")));

        // Auch nicht, wenn schon der Startwert außerhalb liegt oder die Nummer dort zu lang ist
        Save(number => number == 1, Counter(), Counter(c => (c.Minimum, c.Maximum) = ("200", "300")), Counter(c => c.MaxLength = 2));
        Assert.Equal("109,-,-", Print(path, "--etikett", "alle"));
    }

    [Fact]
    public void Ein_globaler_Zaehler_der_nicht_auf_dem_Etikett_steht_bleibt_stehen()
    {
        var store = new GlobalVariableStore(_temp.File("global.json"));
        store.Save([new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Value = "100", Maximum = "101" }]);
        var path = Save(number => number == 2, new GlobalVariableReference { Name = "Serie", GlobalName = "G" }, new GlobalVariableReference { Name = "Serie", GlobalName = "G" });
        Assert.Equal("-", Print(path, "--etikett", "1", "--menge", "5"));
        Assert.Equal(["-,100", "-,101", Refused], Enumerable.Range(0, 3).Select(_ => Print(path, "--etikett", "alle")));
    }

    [Fact]
    public void Ist_der_Zaehler_zu_Ende_drucken_die_Etiketten_ohne_ihn_weiter()
    {
        var path = Save(number => number == 1, Counter(c => c.Maximum = "102"), Counter(c => c.Maximum = "102"));
        Assert.Equal("100,101,102", Print(path, "--etikett", "1", "--menge", "3"));
        Assert.Equal("-", Print(path, "--etikett", "2", "--menge", "3"));
        Assert.Equal("-", Print(path, "--etikett", "2"));
        // Und sein Stand bleibt am Ende
        Assert.Equal(Refused, Print(path, "--etikett", "1"));
        Save(number => number == 1, Counter(c => c.Maximum = "200"), Counter(c => c.Maximum = "200"));
        Assert.Equal("103", Print(path, "--etikett", "1"));
    }

    [Theory]
    [InlineData(false, "AB100", 3)]
    [InlineData(false, "2026-0001", 4)]
    [InlineData(true, "AB100", 3)]
    public void Ein_Startwert_laenger_als_die_feste_Laenge_druckt_wie_bisher(bool remember, string start, int length)
    {
        var path = Save(Counter(c => (c.Mode, c.StartText, c.FixedLength, c.MaxLength, c.RememberLastValue) = (CounterMode.Smart, start, true, length, remember)));
        Assert.Equal(start, Print(path));
        // Gemerkt wäre dieselbe Nummer beim zweiten Mal doppelt
        Assert.Equal(remember ? Refused : start, Print(path));
    }

    // ================= Alle Etiketten =================

    [Theory]
    [InlineData("ausgeschaltet")]
    [InlineData("nicht verwendet")]
    [InlineData("andere Schrittweite")]
    [InlineData("andere Stellen")]
    [InlineData("anderes Maximum")]
    public void Alle_Etiketten_lehnt_nur_ab_was_Nummern_doppelt_vergaebe(string what)
    {
        var (used, second, printed) = what switch
        {
            // Rückwärts, aber ohne eine Nummer: Etikett 3 zählt nach Etikett 1 weiter
            "ausgeschaltet" => (3, Counter(c => (c.Step, c.Enabled) = (-1, false)), "100,,101"),
            "nicht verwendet" => (2, Counter(c => c.Step = -1), "100,-,101"),
            "andere Schrittweite" => (3, Counter(c => c.Step = 5), "100,101,106"),
            "andere Stellen" => (3, Counter(c => c.Digits = 6), "100,000101,102"),
            _ => (3, Counter(c => c.Maximum = "999"), "100,101,102"),
        };
        var path = Save(number => number != 2 || used == 3, Counter(), second, Counter());
        Assert.Equal(printed, Print(path, "--etikett", "alle"));
    }

    [Fact]
    public void Der_Startwert_gehoert_zum_ersten_Etikett_auf_dem_der_Zaehler_steht()
    {
        var path = Save(number => number > 1, Counter(c => c.PromptForStart = true), Counter(c => c.PromptForStart = true), Counter(c => c.PromptForStart = true));
        Assert.Equal("-,700,701", Print(path, "--etikett", "alle", "--start", "Serie=700"));
    }

    // ================= Nicht lesbarer Stand =================

    [WindowsFact]
    public void Eine_gesperrte_Datei_der_gemerkten_Werte_beginnt_nicht_von_vorn()
    {
        var path = Save(Counter(c => c.PromptForStart = true));
        Assert.Equal(["100", "101"], new[] { Print(path), Print(path) });
        using (new FileStream(DynamicValues.PathNextTo(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(Refused, Print(path));
        Assert.Equal("102", Print(path));

        // Eine kurze Sperre wartet der Druck ab
        var hold = new FileStream(DynamicValues.PathNextTo(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(async () =>
        {
            await Task.Delay(60);
            await hold.DisposeAsync();
        });
        var document = LabelFile.Load(path);
        var job = DataJob.Prepare(document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(Now), new DataJobOptions { LabelFilePath = path }, reserve: true);
        release.GetAwaiter().GetResult();
        Assert.Empty(job.Engine.Validate(1));
        Assert.Equal("103", job.Engine.Resolve(0).Values["Serie"]);
    }

    [WindowsFact]
    public void Ein_Etikett_ohne_den_Zaehler_druckt_auch_bei_gesperrter_Datei()
    {
        var path = Save(_ => false, Counter());
        DynamicValues.Write(path, new Dictionary<string, RememberedValue> { ["Serie"] = new("107") });
        using (new FileStream(DynamicValues.PathNextTo(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var job = DataJob.Prepare(LabelFile.Load(path), 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(Now), new DataJobOptions { LabelFilePath = path }, reserve: true);
            Assert.Empty(job.Engine.Validate(1));
            Assert.Empty(job.Engine.Finish(1).Remembered);
        }
    }

    // ================= Druckprotokoll =================

    [Fact]
    public void Das_Druckprotokoll_nennt_nach_Mitternacht_die_gedruckte_Nummer()
    {
        // Tägliches Zurücksetzen: Vorbereitet um 23:59:50 druckt der Auftrag 102, festgehalten wird er nach Mitternacht
        var path = Save(Counter(c => (c.PromptForStart, c.DateReset) = (true, new CounterDateReset())));
        var evening = new DateTimeOffset(2026, 11, 27, 23, 59, 50, TimeSpan.Zero);
        DynamicValues.Write(path, new Dictionary<string, RememberedValue> { ["Serie"] = new("102", 0, evening.AddMinutes(-5)) });
        var document = LabelFile.Load(path);
        var data = DataJob.Prepare(document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(evening), new DataJobOptions { LabelFilePath = path }, reserve: true);
        Assert.Equal("102", data.Engine.Resolve(0).Values["Serie"]);
        var monitor = new ProductionMonitor(new ProductionSettings { LogFolder = _temp.File("protokoll") }, new FixedClock(evening.AddSeconds(20)), "anna", "PC1");
        monitor.Record(new PrintJob(document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>()) { Data = data.Context },
            new PrinterDefinition("p", "p", PrinterKind.File, _temp.File("p.zpl")), new PrintResult(true, "", 1, 10), null);
        Assert.Equal(102, Assert.Single(monitor.Log.Read()).CounterStarts!["Serie"]);
    }
}
