// SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Cli;

/// <summary>
/// Zähler über die Zeilen von <c>--csv</c>: globale und gemerkte laufen weiter und sind nach dem Druck verbraucht,
/// gewöhnliche beginnen je Zeile neu; ein Fehler und das Umwandeln verbrauchen nichts.
/// </summary>
public sealed class CsvRunCounterTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly GlobalVariableStore _store;
    private IClock _clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));

    public CsvRunCounterTests()
    {
        _store = new GlobalVariableStore(_temp.File("global.json"));
        _store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "500" }, new GlobalVariable { Name = "Andere", Value = "x" }]);
        SettingsStore.Save(new PlaketteSettings { GlobalVariablesPath = _store.Path }, _temp.File("einstellungen.json"));
        File.WriteAllText(_temp.File("a.csv"), "Artikel\nX1\nX2\nX3\n");
    }

    public void Dispose() => _temp.Dispose();

    private string Label(Variable counter)
    {
        var document = new LabelDocument { Setup = new LabelSetup { WidthMm = 100, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Artikel", Required = true });
        document.Variables.Add(counter);
        document.Items.Add(new TextItem { Id = "t1", X = 2, Y = 2, Content = "A{Artikel} SN{Serie}", FontHeightMm = 2 });
        LabelFile.Save(LabelValidator.Normalize(document), _temp.File("s.plakette"));
        return _temp.File("s.plakette");
    }

    private (int Code, string Err) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error) { SettingsPath = _temp.File("einstellungen.json"), Clock = _clock, Layers = SettingsLayers.Empty };
        return (CommandLine.Run(args, context), error.ToString());
    }

    private string Global => _store.Load().Single(v => v.Name == "Serie").Value;

    private List<string> Serials(string file) => Regex.Matches(File.ReadAllText(_temp.File(file)), "A[^ ^]* SN[0-9]+").Select(m => m.Value).ToList();

    [Fact]
    public void Globaler_Zaehler_laeuft_ueber_die_Zeilen_und_ist_danach_verbraucht()
    {
        var label = Label(new GlobalVariableReference { Name = "Serie" });
        var (code, error) = Run("drucken", label, "--csv", _temp.File("a.csv"), "--datei", _temp.File("a.zpl"));
        Assert.Equal("", error);
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal(["AX1 SN500", "AX2 SN501", "AX3 SN502"], Serials("a.zpl"));
        Assert.Equal("503", Global);
        Assert.Equal("x", _store.Load().Single(v => v.Name == "Andere").Value);

        Assert.Equal(CommandLine.ExitOk, Run("drucken", label, "--csv", _temp.File("a.csv"), "--menge", "2", "--datei", _temp.File("b.zpl")).Code);
        Assert.Equal("509", Global);
    }

    [Fact]
    public void Ungueltige_Zeile_verbraucht_keine_Nummer()
    {
        var label = Label(new GlobalVariableReference { Name = "Serie" });
        File.WriteAllText(_temp.File("b.csv"), "Artikel;Rest\nX1;a\n;b\nX3;c\n");
        var (code, error) = Run("drucken", label, "--csv", _temp.File("b.csv"), "--datei", _temp.File("a.zpl"));
        Assert.Equal(CommandLine.ExitError, code);
        Assert.Contains("Artikel", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("a.zpl")));
        Assert.Equal("500", Global);
    }

    [Fact]
    public void Gescheitertes_Senden_gibt_die_Nummern_zurueck()
    {
        var label = Label(new GlobalVariableReference { Name = "Serie" });
        Assert.Equal(CommandLine.ExitError, Run("drucken", label, "--csv", _temp.File("a.csv"), "--datei", _temp.File("fehlt", "a.zpl")).Code);
        Assert.Equal("500", Global);
    }

    [Fact]
    public void Umwandeln_zaehlt_weiter_ohne_den_Speicher_zu_aendern()
    {
        var label = Label(new GlobalVariableReference { Name = "Serie" });
        Assert.Equal(CommandLine.ExitOk, Run("umwandeln", label, _temp.File("a.zpl"), "--csv", _temp.File("a.csv")).Code);
        Assert.Equal(["AX1 SN500", "AX2 SN501", "AX3 SN502"], Serials("a.zpl"));
        Assert.Equal("500", Global);
    }

    [Fact]
    public void Gemerkter_Zaehler_laeuft_weiter_und_wird_nach_dem_Druck_gemerkt()
    {
        var label = Label(new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true, PromptForStart = true });
        Assert.Equal(CommandLine.ExitOk, Run("umwandeln", label, _temp.File("u.zpl"), "--csv", _temp.File("a.csv")).Code);
        Assert.Equal(["AX1 SN100", "AX2 SN101", "AX3 SN102"], Serials("u.zpl"));
        Assert.Empty(DynamicValues.Read(label));

        Assert.Equal(CommandLine.ExitOk, Run("drucken", label, "--csv", _temp.File("a.csv"), "--datei", _temp.File("a.zpl")).Code);
        Assert.Equal(["AX1 SN100", "AX2 SN101", "AX3 SN102"], Serials("a.zpl"));
        Assert.Equal("103", DynamicValues.Read(label)["Serie"].Value);

        // --start gilt für den Anfang des Laufs
        Assert.Equal(CommandLine.ExitOk, Run("drucken", label, "--csv", _temp.File("a.csv"), "--start", "Serie=700", "--datei", _temp.File("b.zpl")).Code);
        Assert.Equal(["AX1 SN700", "AX2 SN701", "AX3 SN702"], Serials("b.zpl"));
        Assert.Equal("703", DynamicValues.Read(label)["Serie"].Value);
    }

    [Fact]
    public void Gewoehnlicher_Zaehler_beginnt_je_Zeile_neu()
    {
        var label = Label(new CounterVariable { Name = "Serie", Start = 1, PromptForStart = true });
        Assert.Equal(CommandLine.ExitOk, Run("umwandeln", label, _temp.File("a.zpl"), "--csv", _temp.File("a.csv"), "--start", "Serie=7").Code);
        Assert.Equal(["AX1 SN7", "AX2 SN7", "AX3 SN7"], Serials("a.zpl"));
    }

    // ================= Zurücksetzen bei Änderung =================

    /// <summary>Ein gemerkter Zähler, der je Artikel neu beginnt.</summary>
    private string PerArticle(Action<CounterVariable>? change = null)
    {
        var counter = new CounterVariable { Name = "Serie", Start = 1, RememberLastValue = true, ResetOnChangeOf = "Artikel" };
        change?.Invoke(counter);
        return Label(counter);
    }

    /// <summary>Druckt (oder wandelt um) je Zeile zwei Etiketten; „X1 1,2 | X2 1,2“ sind zwei Zeilen.</summary>
    private string Rows(string label, string articles, bool print = true, params string[] options)
    {
        File.WriteAllText(_temp.File("zeilen.csv"), "Artikel\n" + string.Concat(articles.Select(a => a + "\n")));
        string[] target = print ? ["drucken", label, "--datei", _temp.File("r.zpl")] : ["umwandeln", label, _temp.File("r.zpl")];
        var (code, error) = Run([.. target, "--csv", _temp.File("zeilen.csv"), "--menge", "2", .. options]);
        Assert.True(code == CommandLine.ExitOk, error);
        return string.Join(' ', Serials("r.zpl").Select(s => s[1..].Replace(" SN", "", StringComparison.Ordinal)));
    }

    [Fact]
    public void Ein_Zaehler_je_Artikel_beginnt_bei_jedem_Wechsel_der_Zeile_neu()
    {
        var label = PerArticle();
        Assert.Equal("A1 A2 B1 B2 C1 C2", Rows(label, "ABC", print: false));
        Assert.Equal("A1 A2 B1 B2 C1 C2", Rows(label, "ABC"));
        // Der nächste Lauf mit anderem Anfang beginnt neu, mit demselben Artikel zählt er weiter – auch in den Zeilen
        Assert.Equal("A1 A2 B1 B2 C1 C2", Rows(label, "ABC"));
        Assert.Equal("C3 C4 C5 C6 A1 A2 C1 C2", Rows(label, "CCAC"));
        Assert.Equal("C3 C4", Rows(label, "C", print: false));
        Assert.Equal("C3 C4", Rows(label, "C"));
    }

    [Fact]
    public void Ein_einzelner_Druck_zaehlt_wie_bisher_weiter_und_der_naechste_Lauf_kennt_seinen_Artikel()
    {
        var label = PerArticle();
        Assert.Equal("A1 A2", Rows(label, "A"));
        string Single(string article)
        {
            Assert.Equal(CommandLine.ExitOk, Run("drucken", label, "--var", "Artikel=" + article, "--datei", _temp.File("e.zpl")).Code);
            return Serials("e.zpl").Single();
        }
        Assert.Equal("AB SN3", Single("B"));
        Assert.Equal("AC SN4", Single("C"));
        Assert.Equal("C5 C6 D1 D2", Rows(label, "CD"));
    }

    [Fact]
    public void Ohne_bekannten_Artikel_zaehlt_die_erste_Zeile_weiter()
    {
        // Von einer Version bis 1.6.0 geschrieben
        var label = PerArticle();
        File.WriteAllText(DynamicValues.PathNextTo(label), "Serie\t7\t0\t2026-11-27\t08:00:00\t+00:00\t7\n");
        Assert.Equal("A7 A8 B1 B2", Rows(label, "AB"));
    }

    [Theory]
    // Gleiche Etiketten stehen einmal im ZPL (^PQ2)
    [InlineData("je Wert", "A1 A2 B1", "B2 A1")]
    [InlineData("Startwert", "A700 A701 A702 A703 B1 B2", "B3 B4 A1 A2")]
    [InlineData("Maximum", "A1 A2 A1 A2 B1 B2", "B1 B2 A1 A2")]
    public void Der_Neubeginn_kennt_Etiketten_je_Wert_Startwert_und_Grenze(string what, string first, string second)
    {
        var label = PerArticle(c =>
        {
            if (what == "je Wert") c.RepeatEach = 2;
            if (what == "Startwert") c.PromptForStart = true;
            // Am Ende beginnt ein Zähler je Artikel mit dem nächsten Auftrag neu
            if (what == "Maximum") c.Maximum = "2";
        });
        Assert.Equal(first, Rows(label, "AAB", true, what == "Startwert" ? ["--start", "Serie=700"] : []));
        Assert.Equal(second, Rows(label, "BA"));
    }

    /// <summary>Beim zweiten Blick auf die Uhr (zweite Zeile) zählt ein anderer Auftrag um 10 weiter.</summary>
    private sealed class Competitor(GlobalVariableStore store) : IClock
    {
        private int _calls;

        public DateTimeOffset Now
        {
            get
            {
                if (++_calls == 2) store.Update(list => { list.Single(v => v.Name == "Serie").Value = "510"; return (true, 0); });
                return new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
            }
        }
    }

    [Fact]
    public void Zaehlt_ein_anderer_Auftrag_dazwischen_beginnt_der_Lauf_mit_dem_neuen_Stand()
    {
        var label = Label(new GlobalVariableReference { Name = "Serie" });
        _clock = new Competitor(_store);
        Assert.Equal(CommandLine.ExitOk, Run("drucken", label, "--csv", _temp.File("a.csv"), "--datei", _temp.File("a.zpl")).Code);
        Assert.Equal(["AX1 SN510", "AX2 SN511", "AX3 SN512"], Serials("a.zpl"));
        Assert.Equal("513", Global);
    }
}
