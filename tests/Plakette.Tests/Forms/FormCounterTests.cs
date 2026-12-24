// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Tests.Printing;
using Plakette.Tests.TestSupport;
using static Plakette.Tests.Forms.FormTest;

namespace Plakette.Tests.Forms;

/// <summary>
/// Gemerkte Zähler in Druckstation und Formularen: Der Wert, den das Formular für einen Zähler mit abgefragtem Startwert führt, ist erst
/// dann ein Startwert, wenn ihn jemand eingibt – sonst bekäme jeder Druck dieselbe Nummer.
/// </summary>
public sealed class FormCounterTests : IDisposable
{
    private readonly TempFolder _temp = new();

    private string Path => _temp.File("station.plakette");

    public void Dispose() => _temp.Dispose();

    /// <summary>Druckstation für eine Datei mit drei Etiketten, die den gemerkten Zähler „Serie“ verschieden einstellen.</summary>
    private async Task<(FormSession Session, TestHost Host, TestPrinting Printing)> Station(Action<CounterVariable, int> change, bool saved = true, Func<FormServices, FormServices>? services = null)
    {
        LabelDocument document;
        if (saved && File.Exists(Path)) document = LabelFile.Load(Path);
        else
        {
            document = LabelValidator.Normalize(AllLabelsTests.Three((label, i) =>
            {
                AllLabelsCommandTests.Asked(label);
                change((CounterVariable)label.Variables[0], i);
            }));
            BuiltInForms.CreatePrintStation(document, null);
            if (saved) LabelFile.Save(document, Path);
        }
        var result = Session(document, services: services, path: saved ? Path : null);
        await result.Session.OpenAsync(null, false, CancellationToken.None);
        return result;
    }

    private static async Task Print(FormSession session, params string[] labels)
    {
        var button = session.Current!.AllObjects().First(o => o.Type == FormObjectTypes.Button);
        foreach (var label in labels)
        {
            await session.SetValueAsync(BuiltInForms.LabelVariable, label, CancellationToken.None);
            await session.RaiseAsync(button, FormEvents.Click, CancellationToken.None);
        }
    }

    private static List<string> Printed(TestPrinting printing) => [.. printing.Sent.SelectMany((_, i) => AllLabelsTests.Pages(printing.Text(i)))];

    [Theory]
    [InlineData("nur spätere Etiketten fragen")]
    [InlineData("alle fragen, andere Beschreibung und anderer Startwert")]
    public async Task Druckstation_vergibt_keine_Nummer_zweimal(string mix)
    {
        void Change(CounterVariable counter, int i)
        {
            if (mix.StartsWith("nur", StringComparison.Ordinal)) counter.PromptForStart = i > 1;
            else (counter.Description, counter.Start) = ("Blatt " + i, 100 * i);
        }
        var (session, host, printing) = await Station(Change);
        await Print(session, "l1", "l2", "l3", "l2", "l1");
        NoMessages(host);
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102", "Seite 2 SN103", "Seite 1 SN104"], Printed(printing));

        // Nach dem nächsten Start zählt sie dort weiter – auch wenn inzwischen ein anderer Weg gedruckt hat
        (session, host, printing) = await Station(Change);
        Assert.Equal("105", session.Values.Get("Serie"));
        DynamicValues.Write(Path, new Dictionary<string, RememberedValue> { ["Serie"] = new("200", 0, null) });
        await Print(session, "l3", "l1");
        NoMessages(host);
        Assert.Equal(["Seite 3 SN200", "Seite 1 SN201"], Printed(printing));
        Assert.Equal("202", DynamicValues.Read(Path)["Serie"].Value);
    }

    [Fact]
    public async Task Eingegebener_Startwert_gilt_fuer_den_naechsten_Druck_und_zaehlt_dann_weiter()
    {
        var (session, host, printing) = await Station((_, _) => { });
        await session.SetValueAsync("Serie", "500", CancellationToken.None);
        await session.SetValueAsync(BuiltInForms.QuantityVariable, "2", CancellationToken.None);
        await Print(session, "l2", "l3");
        NoMessages(host);
        Assert.Equal(["Seite 2 SN500", "Seite 2 SN501", "Seite 3 SN502", "Seite 3 SN503"], Printed(printing));
        // Das Feld zeigt die nächste Nummer, und Zurücksetzen holt keine alte zurück
        Assert.Equal("504", session.Values.Get("Serie"));
        Assert.False(session.Values.IsEntered("Serie"));
        session.Values.Reset("Serie");
        await Print(session, "l1");
        Assert.Equal("Seite 1 SN504", Printed(printing)[4]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nachdruck_mit_einer_frueheren_Nummer_setzt_den_Zaehler_nicht_zurueck(bool saved)
    {
        var (session, host, printing) = await Station((counter, i) => counter.PromptForStart = i > 1, saved);
        await Print(session, "l2", "l3", "l2");
        await session.SetValueAsync("Serie", "100", CancellationToken.None);
        // Etikett 1 fragt nicht: Die Eingabe wartet auf das nächste, das fragt
        await Print(session, "l1");
        Assert.Equal("100", session.Values.Get("Serie"));
        await Print(session, "l3");
        Assert.Equal("104", session.Values.Get("Serie"));
        await Print(session, "l2");
        NoMessages(host);
        Assert.Equal(["Seite 2 SN100", "Seite 3 SN101", "Seite 2 SN102", "Seite 1 SN103", "Seite 3 SN100", "Seite 2 SN104"], Printed(printing));
    }

    [Fact]
    public async Task Ohne_Senden_bleibt_die_Eingabe()
    {
        var (session, host, _) = await Station((_, _) => { }, services: s => s with { Printing = new Refusing() });
        await session.SetValueAsync("Serie", "500", CancellationToken.None);
        await Print(session, "l1");
        Assert.NotEmpty(host.Messages);
        Assert.Equal("500", session.Values.Get("Serie"));
        Assert.True(session.Values.IsEntered("Serie"));
        Assert.Empty(DynamicValues.Read(Path));
    }

    [Fact]
    public async Task Nicht_gespeicherte_Datei_zaehlt_mit_dem_Feld_weiter()
    {
        var (session, host, printing) = await Station((_, _) => { }, saved: false);
        await Print(session, "l1", "l2", "l3");
        NoMessages(host);
        Assert.Equal(["Seite 1 SN100", "Seite 2 SN101", "Seite 3 SN102"], Printed(printing));
    }

    [Fact]
    public async Task Gewoehnlicher_Zaehler_beginnt_wie_bisher_mit_dem_Wert_des_Formulars()
    {
        var (session, host, printing) = await Station((counter, _) => counter.RememberLastValue = false);
        await session.SetValueAsync("Serie", "7", CancellationToken.None);
        await Print(session, "l1", "l2");
        NoMessages(host);
        Assert.Equal(["Seite 1 SN7", "Seite 2 SN7"], Printed(printing));
        Assert.Equal("7", session.Values.Get("Serie"));
    }

    [Fact]
    public async Task Vorlage_aus_dem_Ordner_zaehlt_mit_ihrem_eigenen_Merkwert()
    {
        var (session, host, printing) = await Station((_, _) => { });
        var other = _temp.File("andere.plakette");
        LabelFile.Save(LabelFile.Load(Path), other);
        DynamicValues.Write(other, new Dictionary<string, RememberedValue> { ["Serie"] = new("900", 0, null) });
        await Print(session, "l1", other, "l1", other);
        NoMessages(host);
        Assert.Equal(["Seite 1 SN100", "Seite 1 SN900", "Seite 1 SN101", "Seite 1 SN901"], Printed(printing));
        Assert.Equal("102", session.Values.Get("Serie"));
    }

    [Theory]
    [InlineData("2026-11-27", "100")]
    [InlineData("2026-11-28", "57")]
    public async Task Feld_zeigt_nach_dem_Ruecksetzen_mit_Datum_den_Startwert(string last, string shown)
    {
        static void Daily(CounterVariable counter, int i) => counter.DateReset = new CounterDateReset { Kind = CounterResetKind.Date };
        await Station(Daily);
        DynamicValues.Write(Path, new Dictionary<string, RememberedValue> { ["Serie"] = new("57", 0, DateTimeOffset.Parse(last + "T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture)) });
        var (session, _, printing) = await Station(Daily);
        Assert.Equal(shown, session.Values.Get("Serie"));
        await Print(session, "l2");
        Assert.Equal(["Seite 2 SN" + shown], Printed(printing));
    }

    // ================= Formulare, die selbst zählen =================

    private static FormAction PrintIt(string quantity = "1") =>
        A(FormActionTypes.OpenLabel, [("label", "l1")], A(FormActionTypes.PrintLabel, ("quantityMode", "fixed"), ("quantity", quantity)));

    private static FormAction Set(params (string, string)[] parameters) => A(FormActionTypes.SetVariable, [("variable", "Serie"), .. parameters]);

    /// <summary>Die Nummern der Drucke („100,101 102“: ein Druck mit zwei Etiketten, dann einer mit einem).</summary>
    private static string Numbers(TestPrinting printing) => string.Join(' ', printing.Sent.Select((_, i) =>
        string.Join(',', AllLabelsTests.Pages(printing.Text(i)).Select(p => p[(p.IndexOf("SN", StringComparison.Ordinal) + 2)..]))));

    [Theory]
    [InlineData("1", "1", "100 101 102 103")]
    [InlineData("3", "3", "100,101,102 103,104,105 106,107,108 109,110,111")]
    // Zählt das Formular zu wenig, führt der Schritt zur nächsten freien Nummer; mehr und rückwärts zählt es wie bisher
    [InlineData("3", "1", "100,101,102 103,104,105 106,107,108 109,110,111")]
    [InlineData("1", "10", "100 110 120 130")]
    [InlineData("1", "-1", "100 99 98 97")]
    public async Task Ein_Formular_das_nach_dem_Druck_selbst_weiterzaehlt_ueberspringt_keine_Nummer(string quantity, string step, string printed)
    {
        // Im selben Ablauf und mit einem eigenen Knopf zum Weiterzählen
        foreach (bool own in new[] { false, true })
        {
            File.Delete(Path);
            File.Delete(DynamicValues.PathNextTo(Path));
            var (session, host, printing) = await Station((_, _) => { });
            for (int i = 0; i < 4; i++)
            {
                if (!own) await session.Run(PrintIt(quantity), Set(("step", step)));
                else
                {
                    await session.Run(PrintIt(quantity));
                    await session.Run(Set(("step", step)));
                }
            }
            NoMessages(host);
            Assert.Equal(printed, Numbers(printing));
        }
    }

    [Fact]
    public async Task Erst_weiterzaehlen_dann_drucken_ueberspringt_keine_Nummer()
    {
        var (session, host, printing) = await Station((_, _) => { });
        for (int i = 0; i < 3; i++) await session.Run(Set(("step", "1")), PrintIt());
        NoMessages(host);
        Assert.Equal("101 102 103", Numbers(printing));
        // Der zweite Schritt zählt wirklich weiter
        await session.Run(Set(("step", "1")), Set(("step", "1")), PrintIt());
        Assert.Equal("101 102 103 105", Numbers(printing));
    }

    [Fact]
    public async Task Nach_dem_Druck_steht_bis_zum_Ende_des_Ablaufs_die_gedruckte_Nummer_im_Wert()
    {
        var (session, host, printing) = await Station((_, _) => { });
        await session.Run(PrintIt(), A(FormActionTypes.SetVariable, ("variable", "StationStatus"), ("value", "gedruckt {Serie}")));
        Assert.Equal("gedruckt 100", session.Values.Get("StationStatus"));
        Assert.Equal("101", session.Values.Get("Serie"));
        // Mehrere Drucke in einem Ablauf zählen weiter
        await session.Run(PrintIt(), PrintIt(), A(FormActionTypes.SetVariable, ("variable", "StationStatus"), ("value", "gedruckt {Serie}")));
        Assert.Equal("gedruckt 102", session.Values.Get("StationStatus"));
        Assert.Equal("100 101 102", Numbers(printing));
        NoMessages(host);
    }

    [Fact]
    public async Task Ein_Formular_das_nach_dem_Druck_den_Startwert_setzt_beginnt_jedes_Mal_dort()
    {
        var (session, host, printing) = await Station((_, _) => { });
        for (int i = 0; i < 3; i++) await session.Run(PrintIt("2"), Set(("value", "100")));
        NoMessages(host);
        Assert.Equal("100,101 100,101 100,101", Numbers(printing));
    }

    // ================= Zwei Etiketten mit derselben Nummer =================

    private static FormAction PrintPart(string label, string quantity = "1") =>
        A(FormActionTypes.OpenLabel, [("label", label)], A(FormActionTypes.PrintLabel, ("quantityMode", "fixed"), ("quantity", quantity)));

    private static FormAction Step(string step = "1", string variable = "Serie") => A(FormActionTypes.SetVariable, ("variable", variable), ("step", step));

    /// <summary>Ein Formular mit einem Knopf je Aktionsliste, geöffnet für die drei Etiketten der Datei; „Nr“ ist eine eigene Variable.</summary>
    private async Task<(FormSession Session, TestHost Host, TestPrinting Printing)> Buttons(params FormAction[][] buttons)
    {
        File.Delete(Path);
        File.Delete(DynamicValues.PathNextTo(Path));
        var document = LabelValidator.Normalize(AllLabelsTests.Three((label, _) => AllLabelsCommandTests.Asked(label)));
        document.SolutionVariables.Add(new PromptVariable { Name = "Nr", DefaultValue = "100", AskAtPrint = false });
        LabelFile.Save(document, Path);
        var result = Session(document, path: Path);
        await OpenForm(result.Session, Form("knoepfe", buttons));
        return result;
    }

    private static FormDefinition Form(string id, params FormAction[][] buttons)
    {
        var form = new FormDefinition { Id = id, Name = id };
        foreach (var actions in buttons)
            form.Objects.Add(new FormObject { Id = "knopf" + form.Objects.Count, Type = FormObjectTypes.Button, Events = [new FormEventBinding { Event = FormEvents.Click, Actions = [.. actions] }] });
        return form;
    }

    public static TheoryData<string, string> OwnCounting => new()
    {
        // Je Runde alle Knöpfe („|“) der Reihe nach, A und B sind zwei Etiketten, +1 der eigene Schritt
        { "A B +1", "100 100 101 101 102 102" },
        { "A A +1", "100 100 101 101 102 102" },
        { "A B A +1", "100 100 100 101 101 101 102 102 102" },
        { "A2 B2 +2", "100,101 100,101 102,103 102,103 104,105 104,105" },
        // Zu kleiner Schritt: weiter mit der nächsten freien Nummer
        { "A2 B2 +1", "100,101 100,101 102,103 102,103 104,105 104,105" },
        { "+1 A B", "101 101 102 102 103 103" },
        { "A | B | +1", "100 100 101 101 102 102" },
        { "+1 | A | B", "101 101 102 102 103 103" },
        // Eigene Variable, aus der die Nummer kommt
        { "Serie={Nr} A B Nr+1", "100 100 101 101 102 102" },
        { "Serie={Nr} | A | B | Nr+1", "100 100 101 101 102 102" },
        { "Serie={Nr} | A | B | Nr={Nr}+1", "100 100 101 101 102 102" },
        // Von einer Aktion gesetzt, auch wenn dieselbe Nummer schon im Feld steht
        { "Serie=100 A B", "100 100 100 100 100 100" },
        { "Serie=500 A B Serie=700 A B", "500 500 700 700 500 500 700 700 500 500 700 700" },
        // Ohne eigenen Schritt zählt der Zähler
        { "A B", "100 101 102 103 104 105" },
        { "A | B", "100 101 102 103 104 105" },
        { "A Serie={Serie} B", "100 101 102 103 104 105" },
        // Ein geleertes Feld ist keine Eingabe
        { "Serie= A B", "100 101 102 103 104 105" },
    };

    [Theory]
    [MemberData(nameof(OwnCounting))]
    public async Task Zusammengehoerende_Etiketten_behalten_die_Nummer_bis_das_Formular_weiterzaehlt(string form, string printed)
    {
        static FormAction Action(string text) => text switch
        {
            "A" => PrintPart("l1"),
            "B" => PrintPart("l2"),
            "A2" => PrintPart("l1", "2"),
            "B2" => PrintPart("l2", "2"),
            "Nr+1" => Step("1", "Nr"),
            "Nr={Nr}+1" => A(FormActionTypes.ExecuteScript, ("script", "Nr + 1"), ("resultVariable", "Nr")),
            _ when text.StartsWith("Serie=", StringComparison.Ordinal) => Set(("value", text["Serie=".Length..])),
            _ => Step(text[1..]),
        };
        var buttons = form.Split(" | ").Select(b => b.Split(' ').Select(Action).ToArray()).ToArray();
        var (session, host, printing) = await Buttons(buttons);
        for (int round = 0; round < 3; round++)
            for (int i = 0; i < buttons.Length; i++) await Press(session, i);
        NoMessages(host);
        Assert.Equal(printed, Numbers(printing));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Eine_eingegebene_Nummer_gilt_fuer_alle_Drucke_des_Ablaufs(bool counts)
    {
        // Mit und ohne einen eigenen Knopf zum Weiterzählen
        var (session, host, printing) = await Buttons([[PrintPart("l1"), PrintPart("l2")], .. counts ? new FormAction[][] { [Step()] } : []]);
        foreach (var number in new[] { "500", "700" })
        {
            await session.SetValueAsync("Serie", number, CancellationToken.None);
            await Press(session, 0);
        }
        Assert.Equal("500 500 700 700", Numbers(printing));
        // Danach zählt der Zähler bzw. das Formular weiter
        Assert.Equal(counts ? "700" : "701", session.Values.Get("Serie"));
        if (counts) await Press(session, 1);
        await Press(session, 0);
        Assert.Equal(counts ? "500 500 700 700 701 701" : "500 500 700 700 701 702", Numbers(printing));
        NoMessages(host);
    }

    [Theory]
    [InlineData(2, "1", "500 500 501 501 502 502")]
    [InlineData(4, "1", "500 500 500 500 501 501")]
    [InlineData(3, "1", "500 500 500 501 501 501")]
    // Gleiche Etiketten stehen einmal im ZPL (^PQ2)
    [InlineData(2, "2", "500 500 501 502 503 504")]
    [InlineData(2, "3", "500,501 500,501 502,503 503,504 505,506 506,507")]
    [InlineData(1, "1", "500 500 501 502 503 504")]
    public async Task Zwei_Druckaktionen_mit_einer_eingegebenen_Nummer_zaehlen_als_Etiketten_je_Wert_zusammen(int each, string quantity, string printed)
    {
        var (session, host, printing) = await Station((counter, _) => counter.RepeatEach = each);
        await session.SetValueAsync("Serie", "500", CancellationToken.None);
        for (int i = 0; i < 3; i++) await session.Run(PrintPart("l1", quantity), PrintPart("l2", quantity));
        NoMessages(host);
        Assert.Equal(printed, Numbers(printing));
    }

    [Fact]
    public async Task Am_Ende_des_Zaehlers_ist_die_letzte_Nummer_nach_zwei_Druckaktionen_verbraucht()
    {
        var (session, host, printing) = await Station((counter, _) => (counter.RepeatEach, counter.Maximum) = (2, "500"));
        await session.SetValueAsync("Serie", "500", CancellationToken.None);
        await session.Run(PrintPart("l1"), PrintPart("l2"));
        NoMessages(host);
        await session.Run(PrintPart("l1"));
        Assert.Contains("500", Assert.Single(host.Messages).Text, StringComparison.Ordinal);
        Assert.Equal("500 500", Numbers(printing));
    }

    [Theory]
    [InlineData(CounterMode.Smart, AllowedCharacters.Any, "0008 0009 0009 0042 0043")]
    [InlineData(CounterMode.CharacterSet, AllowedCharacters.Digits, "0008 0009 0009 0042 0043")]
    [InlineData(CounterMode.CharacterSet, AllowedCharacters.Hexadecimal, "0008 0009 0009 0042 0043")]
    [InlineData(CounterMode.Numeric, AllowedCharacters.Any, "8 9 9 42 43")]
    public async Task Ein_Zaehler_ueber_Text_behaelt_beim_Nachdruck_und_bei_einer_Eingabe_seine_fuehrenden_Nullen(CounterMode mode, AllowedCharacters allowed, string printed)
    {
        var (session, host, printing) = await Station((counter, _) =>
            (counter.Mode, counter.StartText, counter.Start, counter.Allowed) = (mode, mode == CounterMode.Numeric ? null : "0008", 8, allowed));
        // Zweimal drucken, nachdrucken, eine Nummer eingeben
        foreach (int button in new[] { 0, 0, 1 }) await Press(session, button);
        await session.SetValueAsync("Serie", "0042", CancellationToken.None);
        foreach (int button in new[] { 0, 0 }) await Press(session, button);
        NoMessages(host);
        Assert.Equal(printed, string.Join(' ', printing.Sent.Select((_, i) => System.Text.RegularExpressions.Regex.Match(printing.Text(i), "SN([0-9]+)").Groups[1].Value)));
    }

    [Fact]
    public async Task Druckt_daneben_ein_Etikett_ohne_Abfrage_fuehrt_der_Schritt_zur_naechsten_freien_Nummer()
    {
        var (session, host, printing) = await Station((counter, i) => counter.PromptForStart = i != 2);
        for (int round = 0; round < 2; round++) await session.Run(PrintPart("l1"), PrintPart("l2"), PrintPart("l3"), Step());
        NoMessages(host);
        // Etikett 2 fragt nicht und nimmt die nächste
        Assert.Equal("100 101 100 102 103 102", Numbers(printing));
    }

    [Fact]
    public async Task Ein_anderes_Formular_ohne_eigenen_Schritt_beginnt_mit_der_naechsten_Nummer()
    {
        var (session, host, printing) = await Buttons([PrintPart("l1")], [Step()]);
        session.Document.Forms.Add(Form("ohne", [PrintPart("l1")]));
        await Press(session, 0);
        Assert.Equal("100", session.Values.Get("Serie"));
        await session.Run(A(FormActionTypes.OpenForm, ("form", "ohne")));
        Assert.Equal("ohne", session.Current!.Id);
        Assert.Equal("101", session.Values.Get("Serie"));
        await Press(session, 0);
        await Press(session, 0);
        NoMessages(host);
        Assert.Equal("100 101 102", Numbers(printing));
    }

    [Fact]
    public async Task Druckt_das_Ereignis_Variable_geaendert_gilt_die_gesetzte_Nummer_einmal()
    {
        var (session, host, printing) = await Buttons([Set(("value", "500"))], [PrintPart("l1")]);
        session.Values.Definition("Serie")!.OnChange = [PrintPart("l1")];
        await Press(session, 0);
        Assert.Equal("501", session.Values.Get("Serie"));
        Assert.False(session.Values.IsEntered("Serie"));
        await Press(session, 1);
        NoMessages(host);
        Assert.Equal("500 501", Numbers(printing));
    }

    [Theory]
    [InlineData("Schritt", true)]
    [InlineData("Schritt mit Platzhalter", true)]
    [InlineData("Schritt in einer Gruppe", true)]
    [InlineData("Skript", true)]
    [InlineData("über zwei Variablen", true)]
    [InlineData("Variable geändert", true)]
    [InlineData("ausgeschaltet", false)]
    [InlineData("Gruppe ausgeschaltet", false)]
    [InlineData("anderes Skript", false)]
    [InlineData("fester Wert", false)]
    [InlineData("Variable geändert, nicht im Formular", false)]
    public void Ein_Formular_das_selbst_zaehlt_wird_erkannt(string what, bool counts)
    {
        var off = Step();
        off.Enabled = false;
        var closed = A(FormActionTypes.Group, [], Step());
        closed.Enabled = false;
        var document = new LabelDocument();
        document.SolutionVariables.Add(new PromptVariable { Name = "Auftrag", OnChange = [Step()] });
        FormAction[] actions = what switch
        {
            "Schritt" => [Step("-1")],
            "Schritt mit Platzhalter" => [Step("{Menge}")],
            "Schritt in einer Gruppe" => [A(FormActionTypes.Group, [], Step())],
            "Skript" => [A(FormActionTypes.ExecuteScript, ("script", "serie+1"), ("resultVariable", "Serie"))],
            "über zwei Variablen" => [Set(("value", "{X}")), A(FormActionTypes.SetVariable, ("variable", "X"), ("value", "{Nr}")), Step("1", "Nr")],
            "Variable geändert" => [A(FormActionTypes.SetVariable, ("variable", "Auftrag"), ("value", "4711"))],
            "ausgeschaltet" => [off],
            "Gruppe ausgeschaltet" => [closed],
            "anderes Skript" => [A(FormActionTypes.ExecuteScript, ("script", "SerieAlt+1"), ("resultVariable", "Serie"))],
            "fester Wert" => [Set(("value", "100")), Step("1", "Nr")],
            _ => [],
        };
        Assert.Equal(counts, FormCounting.Names(Form("f", actions), [], document).Contains("SERIE"));
    }

    // ================= Nachdruck, Eingabe während des Sendens =================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ein_Nachdruck_am_naechsten_Morgen_verschiebt_die_neue_Tagesreihe_nicht(bool saved)
    {
        var clock = new Movable(new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero));
        var (session, host, printing) = await Station((counter, _) => counter.DateReset = new CounterDateReset(), saved, s => s with { Clock = clock });
        foreach (int button in new[] { 0, 0, 0 }) await Press(session, button);
        clock.Now = clock.Now.AddDays(1);
        // Zweimal nachgedruckt, dann beginnt der Tag; danach ein Nachdruck wie sonst
        foreach (int button in new[] { 1, 1, 0, 0, 1, 0 }) await Press(session, button);
        NoMessages(host);
        Assert.Equal("100 101 102 102 102 100 101 101 102", Numbers(printing));
        Assert.Equal("103", session.Values.Get("Serie"));
    }

    private sealed class Movable(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private static async Task Press(FormSession session, int button) =>
        await session.RaiseAsync(session.Current!.AllObjects().Where(o => o.Type == FormObjectTypes.Button).ElementAt(button), FormEvents.Click, CancellationToken.None);

    [Theory]
    [InlineData(true, "100,101 102,103 102,103 102,103 104,105")]
    [InlineData(false, "100,101 102,103 104,105 106,107 108,109")]
    public async Task Nachdruck_der_Druckstation_wiederholt_nur_die_Nummern_eines_Zaehlers_mit_Abfrage(bool asks, string printed)
    {
        var (session, host, printing) = await Station((counter, _) => counter.PromptForStart = asks);
        await session.SetValueAsync(BuiltInForms.QuantityVariable, "2", CancellationToken.None);
        foreach (int button in new[] { 0, 0, 1, 1, 0 }) await Press(session, button);
        NoMessages(host);
        Assert.Equal(printed, Numbers(printing));
    }

    [Fact]
    public async Task Nachdruck_ohne_Druck_in_dieser_Sitzung_nimmt_die_naechste_Nummer()
    {
        var (session, _, printing) = await Station((_, _) => { });
        await Press(session, 0);
        (session, _, var again) = await Station((_, _) => { });
        await Press(session, 1);
        await Press(session, 1);
        Assert.Equal("100", Numbers(printing));
        Assert.Equal("101 101", Numbers(again));
        Assert.Equal("102", DynamicValues.Read(Path)["Serie"].Value);
    }

    [Theory]
    [InlineData("500")]
    [InlineData(null)]
    public async Task Eine_waehrend_des_Sendens_eingegebene_Nummer_bleibt(string? before)
    {
        FormSession? running = null;
        var typing = new Typing(() => running!.SetValueAsync("Serie", "600", CancellationToken.None));
        var (session, host, _) = await Station((_, _) => { }, services: s => s with { Printing = typing });
        running = session;
        if (before is not null) await session.SetValueAsync("Serie", before, CancellationToken.None);
        await Print(session, "l1");
        Assert.Equal("600", session.Values.Get("Serie"));
        Assert.True(session.Values.IsEntered("Serie"));
        typing.During = null;
        await Print(session, "l1");
        NoMessages(host);
        Assert.Equal([before ?? "100", "600"], typing.Sent.Select(d => AllLabelsTests.Pages(d)[0]["Seite 1 SN".Length..]));
        Assert.Equal("601", session.Values.Get("Serie"));
    }

    /// <summary>Ein Drucker, bei dem jemand während des Sendens weitertippt.</summary>
    private sealed class Typing(Func<Task>? during) : IFormPrinting
    {
        public Func<Task>? During { get; set; } = during;
        public List<string> Sent { get; } = [];
        public IReadOnlyList<PrinterDefinition> Printers => [TestPrinting.Zebra];
        public PrinterDefinition? DefaultPrinter => TestPrinting.Zebra;
        public async Task SendAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct)
        {
            Sent.Add(System.Text.Encoding.UTF8.GetString(data));
            if (During is { } type) await type();
        }
        public Task<byte[]?> QueryAsync(PrinterDefinition printer, byte[] request, TimeSpan timeout, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }

    /// <summary>Entsteht eine Kopie der Datei, während das Formular druckt, sind die Nummern dieses Drucks auch für sie vergeben, spätere nicht.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Eine_Kopie_waehrend_des_Drucks_kennt_seine_Nummern(bool saved)
    {
        var counters = new UnsavedCounters();
        var copy = _temp.File("Kopie.plakette");
        FormSession? open = null;
        var printer = new Typing(null);
        var (session, host, _) = await Station((_, _) => { }, saved, s => s with { Printing = printer, UnsavedCounters = counters });
        open = session;
        await Print(session, "l1");
        printer.During = () =>
        {
            printer.During = null;
            counters.Copied(copy, open.Document, saved ? Path : null);
            Assert.Equal("101", DynamicValues.Read(copy)["Serie"].Value);
            return Task.CompletedTask;
        };
        await session.SetValueAsync(BuiltInForms.QuantityVariable, "3", CancellationToken.None);
        await Print(session, "l2");
        NoMessages(host);
        Assert.Equal("104", DynamicValues.Read(copy)["Serie"].Value);
        await Print(session, "l3");
        Assert.Equal("104", DynamicValues.Read(copy)["Serie"].Value);
        Assert.Equal("107", session.Values.Get("Serie"));
    }

    /// <summary>Ein Drucker, der nicht erreichbar ist.</summary>
    private sealed class Refusing : IFormPrinting
    {
        public IReadOnlyList<PrinterDefinition> Printers => [TestPrinting.Zebra];
        public PrinterDefinition? DefaultPrinter => TestPrinting.Zebra;
        public Task SendAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct) => throw new IOException("nicht erreichbar");
        public Task<byte[]?> QueryAsync(PrinterDefinition printer, byte[] request, TimeSpan timeout, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }
}
