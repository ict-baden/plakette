// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using static Plakette.Tests.Data.DataTestSupport;

namespace Plakette.Tests.Data;

/// <summary>Zähler komplett, Sondervariablen, globale Variablen und dynamischer Wert (Kapitel 14 DA-194 … DA-300).</summary>
public sealed class CounterAndSourceTests
{
    [Fact]
    public void Smart_Zaehler_mit_Uebertrag()
    {
        var doc = Doc(new CounterVariable { Name = "N", Mode = CounterMode.Smart, StartText = "AZ8" });
        Assert.Equal(["AZ8", "AZ9", "BA0", "BA1"], Values(Engine(doc), "N", 4));
    }

    [Fact]
    public void Zaehlbasis_aus_den_erlaubten_Zeichen_mit_fester_Laenge()
    {
        var doc = Doc(new CounterVariable { Name = "H", Mode = CounterMode.CharacterSet, Allowed = AllowedCharacters.Hexadecimal, StartText = "E", MaxLength = 3, FixedLength = true });
        Assert.Equal(["00E", "00F", "010"], Values(Engine(doc), "H", 3));
        var custom = Doc(new CounterVariable { Name = "C", Mode = CounterMode.CharacterSet, Allowed = AllowedCharacters.Custom, CustomCharacters = "XYZ", StartText = "YZ" });
        Assert.Equal(["YZ", "ZX", "ZY", "ZZ", "YXX"], Values(Engine(custom), "C", 5));
    }

    [Fact]
    public void Ohne_festen_Zeichenvorrat_ist_der_Zaehler_ein_Fehler()
    {
        var doc = Doc(new CounterVariable { Name = "C", Mode = CounterMode.CharacterSet, StartText = "A" });
        Assert.Contains("Zähler „C“: Der Zeichensatz „Alle Zeichen“ hat keinen festen Zeichenvorrat zum Zählen.", Messages(Engine(doc).Validate()));
    }

    [Fact]
    public void Wertfolge_mit_Schritt_und_Wiederholung()
    {
        var doc = Doc(new CounterVariable { Name = "N", Start = 1, Step = 3, RepeatEach = 3 });
        Assert.Equal(["1", "1", "1", "4", "4", "4", "7"], Values(Engine(doc), "N", 7));
    }

    [Fact]
    public void Neubeginn_an_Maximum_und_Minimum()
    {
        var up = Doc(new CounterVariable { Name = "N", Start = 8, Step = 1, Minimum = "5", Maximum = "10", RolloverAtLimits = true });
        Assert.Equal(["8", "9", "10", "5", "6"], Values(Engine(up), "N", 5));
        var down = Doc(new CounterVariable { Name = "N", Start = 2, Step = -1, Minimum = "1", Maximum = "3", RolloverAtLimits = true });
        Assert.Equal(["2", "1", "3", "2"], Values(Engine(down), "N", 4));
        // Ohne Neubeginn ist das Überschreiten ein Fehler beim Etikett
        var stop = Doc(new CounterVariable { Name = "N", Start = 9, Maximum = "10" });
        var engine = Engine(stop);
        Assert.Empty(engine.Validate(2));
        Assert.Equal(["Zähler „N“ überschreitet bei Etikett 3 das Maximum 10."], Messages(engine.Validate(3)));
    }

    [Fact]
    public void Feste_Laenge_laeuft_ueber_und_beginnt_neu()
    {
        var doc = Doc(new CounterVariable { Name = "N", Start = 98, MaxLength = 2, FixedLength = true, RolloverAtLimits = true });
        Assert.Equal(["98", "99", "98"], Values(Engine(doc), "N", 3));
    }

    [Fact]
    public void Ruecksetzen_bei_Aenderung_einer_anderen_Datenquelle()
    {
        var doc = Doc("{Pos}",
        [
            new CounterVariable { Name = "Karton", Start = 1, RepeatEach = 3 },
            new CounterVariable { Name = "Pos", Start = 1, ResetOnChangeOf = "Karton" },
        ]);
        Assert.Equal(["1", "2", "3", "1", "2", "3", "1"], Values(Engine(doc), "Pos", 7));
        Assert.Equal("3", Value(Engine(doc), "Pos", 2)); // auch ohne die Etiketten davor
    }

    [Theory]
    [InlineData(CounterResetKind.Date, null, null, "2026-11-27T23:00:00+01:00", true)]
    [InlineData(CounterResetKind.Date, null, null, "2026-11-28T00:10:00+01:00", false)]
    [InlineData(CounterResetKind.Hour, null, null, "2026-11-28T14:01:00+01:00", false)]
    [InlineData(CounterResetKind.Hour, null, null, "2026-11-28T13:59:00+01:00", true)]
    [InlineData(CounterResetKind.Month, null, null, "2026-10-31T10:00:00+01:00", true)]
    [InlineData(CounterResetKind.Year, null, null, "2026-01-01T10:00:00+01:00", false)]
    [InlineData(CounterResetKind.Weekday, null, null, "2026-11-23T08:00:00+01:00", false)]
    [InlineData(CounterResetKind.Weekday, null, null, "2026-11-22T08:00:00+01:00", true)]
    [InlineData(CounterResetKind.Weekday, 6, null, "2026-11-27T08:00:00+01:00", true)]
    [InlineData(CounterResetKind.Weekday, 1, null, "2026-11-27T08:00:00+01:00", false)]
    [InlineData(CounterResetKind.DayOfMonth, 15, null, "2026-11-10T08:00:00+01:00", true)]
    [InlineData(CounterResetKind.DayOfMonth, 15, null, "2026-11-16T08:00:00+01:00", false)]
    [InlineData(CounterResetKind.TimeOfDay, null, "06:00:00", "2026-11-28T05:00:00+01:00", true)]
    [InlineData(CounterResetKind.TimeOfDay, null, "06:00:00", "2026-11-28T07:00:00+01:00", false)]
    [InlineData(CounterResetKind.Minute, null, null, "2026-11-28T14:30:01+01:00", false)]
    [InlineData(CounterResetKind.Second, null, null, "2026-11-28T14:30:14+01:00", true)]
    public void Ruecksetzen_mit_Datum_und_Uhrzeit(CounterResetKind kind, int? day, string? time, string last, bool reset)
    {
        var counter = new CounterVariable { Name = "N", Start = 1, RememberLastValue = true, DateReset = new CounterDateReset { Kind = kind, Day = day, Time = time } };
        var remembered = new Dictionary<string, RememberedValue> { ["N"] = new("50", 0, DateTimeOffset.Parse(last, System.Globalization.CultureInfo.InvariantCulture)) };
        var engine = Engine(Doc(counter), context: new DataContext { Remembered = remembered });
        Assert.Equal(reset ? "1" : "50", Value(engine, "N"));
    }

    [Fact]
    public void Dynamischer_Wert_merkt_naechsten_Zaehlerstand_und_letzte_Eingabe()
    {
        var doc = Doc(new CounterVariable { Name = "N", Start = 1, RepeatEach = 2, RememberLastValue = true }, new PromptVariable { Name = "P", RememberLastValue = true, DefaultValue = "a" });
        var engine = Engine(doc, new Dictionary<string, string> { ["P"] = "zuletzt" });
        var result = engine.Finish(3);
        Assert.Equal(new RememberedValue("2", 1, Now), result.Remembered["N"]);
        Assert.Equal("zuletzt", result.Remembered["P"].Value);

        // Der nächste Auftrag macht da weiter
        var next = Engine(doc, context: new DataContext { Remembered = result.Remembered });
        Assert.Equal(["2", "3", "3"], Values(next, "N", 3));
        Assert.Equal("zuletzt", Value(next, "P"));
        Assert.Equal("zuletzt", LabelDataEngine.InitialValue((PromptVariable)doc.Variables[1], result.Remembered));
    }

    [Fact]
    public void Sondervariablen()
    {
        var specials = Enum.GetValues<SpecialValue>().Select(v => (Variable)new SpecialVariable { Name = "S" + v, Value = v }).ToArray();
        var doc = Doc(specials);
        doc.PrimaryLabel.Revision = 7;
        doc.Setup.Cutter = new CutterSettings { Mode = CutMode.EveryN, Count = 5 };
        var context = new DataContext
        {
            Quantity = 10, Copies = 2, PrinterName = "Lager", DefaultPrinterName = "Büro", UserName = "till", SystemUserName = "ICT\\till", ComputerName = "PC1",
            LabelFilePath = Path.Combine(Path.GetTempPath(), "Versand.plakette"),
            Values = new Dictionary<SpecialValue, string> { [SpecialValue.FormName] = "Station" },
        };
        var engine = Engine(doc, context: context);
        var v = engine.Resolve(2).Values;
        Assert.Equal("10", v["SQuantity"]);
        Assert.Equal("2", v["SCopies"]);
        Assert.Equal("5", v["SCutQuantity"]);
        Assert.Equal("3", v["SLabelNumber"]);
        Assert.Equal("6", v["STotalPrinted"]);
        Assert.Equal("Lager", v["SPrinterName"]);
        Assert.Equal("Büro", v["SDefaultPrinterName"]);
        Assert.Equal("till", v["SUserName"]);
        Assert.Equal("ICT\\till", v["SSystemUserName"]);
        Assert.Equal("PC1", v["SComputerName"]);
        Assert.Equal(context.LabelFilePath, v["SLabelFileName"]);
        Assert.Equal("Versand", v["SShortLabelName"]);
        Assert.Equal("7", v["SLabelRevision"]);
        Assert.Equal("Station", v["SFormName"]);
        Assert.Equal("28.11.2026", v["SDate"]);
        Assert.Equal(["28", "11", "2026", "14", "30", "15"], new[] { "SDateDay", "SDateMonth", "SDateYear", "STimeHour", "STimeMinute", "STimeSecond" }.Select(n => v[n]));
        Assert.Equal("", v["STriggerName"]);
        Assert.True(engine.DependsOnIndex);
        Assert.Empty(engine.Validate(10));
    }

    [Fact]
    public void Umgebung_des_Prozesses()
    {
        var context = DataContext.ForCurrentProcess();
        Assert.Equal(Environment.UserName, context.UserName);
        Assert.Equal(Environment.MachineName, context.ComputerName);
        Assert.EndsWith(Environment.UserName, context.SystemUserName, StringComparison.Ordinal);
    }

    private static GlobalVariable Serial(string value = "100") => new()
    {
        Name = "Serie", Kind = GlobalVariableKind.Counter, Value = value, Step = 1, RepeatEach = 1, Prefix = "S-", Length = 5, Padding = PaddingMode.Left, PadCharacter = "0",
    };

    [Fact]
    public void Globaler_Zaehler_zaehlt_und_liefert_den_neuen_Stand()
    {
        var doc = Doc(new GlobalVariableReference { Name = "Nr", GlobalName = "Serie" }, new GlobalVariableReference { Name = "Firma" });
        var globals = new Dictionary<string, GlobalVariable>
        {
            ["Serie"] = Serial(),
            ["Firma"] = new GlobalVariable { Name = "Firma", Value = "ICT", Suffix = " GmbH" },
        };
        var engine = Engine(doc, context: new DataContext { Globals = globals });
        Assert.Equal(["S-00100", "S-00101", "S-00102"], Values(engine, "Nr", 3));
        Assert.Equal("ICT GmbH", Value(engine, "Firma"));
        Assert.True(engine.DependsOnIndex);
        var result = engine.Finish(3);
        Assert.Equal("103", result.Globals["Serie"].Value);
        Assert.Equal(Now, result.Globals["Serie"].LastTime);
        Assert.False(result.Globals.ContainsKey("Firma"));

        var missing = Engine(Doc(new GlobalVariableReference { Name = "X" }), context: new DataContext { Globals = globals });
        Assert.Equal(["Variable „X“: Eine globale Variable „X“ gibt es nicht."], Messages(missing.Validate()));
    }

    [Fact]
    public void Standardort_der_globalen_Variablen_je_System()
    {
        string shared = Path.Combine("/usr/share", "Plakette", "global-variables.json"), own = Path.Combine("/home/anna/.local/share/plakette", "global-variables.json");
        string Default(bool windows, params string[] existing) =>
            GlobalVariableStore.ResolveDefaultPath(windows, "/usr/share", "/home/anna/.local/share/plakette", existing.Contains);
        Assert.Equal(own, Default(windows: false));
        // Vom Administrator für eine frühere Version angelegt: gilt weiter
        Assert.Equal(shared, Default(windows: false, shared));
        Assert.Equal(shared, Default(windows: true));
        Assert.Equal(shared, Default(windows: true, own));
    }

    [WindowsFact]
    public void Unter_Windows_liegen_globale_Variablen_im_gemeinsamen_Programmdatenordner() =>
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Plakette", "global-variables.json"), GlobalVariableStore.DefaultPath);

    [NotWindowsFact]
    public void Unter_Linux_und_macOS_liegen_globale_Variablen_im_Datenordner_des_Benutzers()
    {
        if (File.Exists("/usr/share/Plakette/global-variables.json")) return;
        Assert.Equal(Path.Combine(Core.Settings.AppPaths.DataDirectory, "global-variables.json"), GlobalVariableStore.DefaultPath);
        // Lesen und Speichern in einem Datenordner, den es noch nicht gibt (nie in den echten Variablen des Benutzers)
        using var temp = new TempFolder();
        var store = new GlobalVariableStore(GlobalVariableStore.ResolveDefaultPath(windows: false, "/usr/share", temp.File("daten", "plakette"), File.Exists));
        Assert.Empty(store.Load());
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "7" }]);
        Assert.Equal("7", store.Load().Single().Value);
    }

    [Fact]
    public void Speicher_der_globalen_Variablen_reserviert_und_gibt_zurueck()
    {
        using var folder = new TestSupport.TempFolder();
        var store = new GlobalVariableStore(folder.File("sub", "globals.json"));
        Assert.Empty(store.Load());
        store.Save([Serial()]);
        var loaded = Assert.Single(store.Load());
        Assert.Equal("100", loaded.Value);
        Assert.NotEmpty(loaded.Id);

        var reservation = store.Reserve(["serie"], before =>
        {
            var next = before["Serie"].Clone();
            next.Value = "110";
            return new Dictionary<string, GlobalVariable> { ["Serie"] = next };
        });
        Assert.Equal("100", reservation.Before["Serie"].Value);
        Assert.Equal("110", store.Load()[0].Value);

        store.Release(reservation);
        Assert.Equal("100", store.Load()[0].Value);

        // Hat ein anderer Auftrag weitergezählt, bleibt dessen Stand
        var first = store.Reserve(["Serie"], b => new Dictionary<string, GlobalVariable> { ["Serie"] = WithValue(b["Serie"], "105") });
        store.Reserve(["Serie"], b => new Dictionary<string, GlobalVariable> { ["Serie"] = WithValue(b["Serie"], "120") });
        store.Release(first);
        Assert.Equal("120", store.Load()[0].Value);

        File.WriteAllText(store.Path, "{ kaputt");
        Assert.Throws<GlobalVariableException>(() => store.Load());
    }

    private static GlobalVariable WithValue(GlobalVariable variable, string value)
    {
        var copy = variable.Clone();
        copy.Value = value;
        return copy;
    }

    [Fact]
    public async Task Gesperrter_Speicher_wartet_bis_er_frei_ist()
    {
        using var folder = new TestSupport.TempFolder();
        var store = new GlobalVariableStore(folder.File("g.json"));
        store.Save([Serial()]);
        var lockTask = Task.Run(() => store.Update(list =>
        {
            Thread.Sleep(300);
            list[0].Value = "200";
            return (true, 0);
        }));
        await Task.Delay(50);
        Assert.Equal("200", new GlobalVariableStore(store.Path).Load()[0].Value);
        await lockTask;
    }

    [Fact]
    public void Datei_der_dynamischen_Werte()
    {
        using var folder = new TestSupport.TempFolder();
        var label = folder.File("Versand.plakette");
        var values = new Dictionary<string, RememberedValue>
        {
            ["Zähler"] = new("0042", 1, Now),
            ["Text"] = new("Grüße\tTab<", 0),
        };
        var path = DynamicValues.Write(label, values);
        Assert.Equal(folder.File("Versand.dvv"), path);
        var text = File.ReadAllText(path!);
        Assert.Contains("Text\tGr??e<HT>Tab<\t0\t\t\t\tGrüße<HT>Tab<\n", text, StringComparison.Ordinal);
        var read = DynamicValues.Read(label);
        Assert.Equal(values["Zähler"], read["zähler"]);
        Assert.Equal("Grüße\tTab<", read["Text"].Value);
        // Andere Zeilen bleiben beim Schreiben erhalten
        DynamicValues.Write(label, new Dictionary<string, RememberedValue> { ["Neu"] = new("1") });
        Assert.Equal(3, DynamicValues.Read(label).Count);
        Assert.Empty(DynamicValues.Parse("kaputt\n1x\twert\n"));
    }

    [Fact]
    public void Datenquellen_verwenden_Datenquellen_und_Kreise_werden_erkannt()
    {
        var doc = Doc("{Kette}",
            [new CounterVariable { Name = "Nr", Digits = 2 }],
            new ConcatenateFunction { Name = "Kette", Parts = ["{Nr}", "{Teil}"], Separator = "-" },
            new SubstringFunction { Name = "Teil", Input = "{Formel}", Length = 3 },
            new FormulaFunction { Name = "Formel", Expression = "\"X\" & [Nr] * 10" });
        var engine = Engine(doc);
        Assert.Equal(["01-X10", "02-X20"], Values(engine, "Kette", 2));
        Assert.True(engine.DependsOnIndex);
        Assert.Empty(engine.Validate(5));

        var cycle = Doc("{A}", [], new ConcatenateFunction { Name = "A", Parts = ["{B}"] }, new ConcatenateFunction { Name = "B", Parts = ["{A}"] });
        var error = Assert.Single(Engine(cycle).Validate());
        Assert.Contains("Die Datenquellen hängen im Kreis voneinander ab:", error.Message, StringComparison.Ordinal);
        Assert.False(Engine(cycle).Resolve(0).Values.ContainsKey("A"));
    }
}

/// <summary>Auftrag mit Umgebung: Reservierung globaler Zähler, gemerkte Werte nach dem Druck (DataJob).</summary>
public sealed class DataJobTests
{
    [Fact]
    public void Druck_reserviert_globale_Zaehler_und_schreibt_gemerkte_Werte()
    {
        using var folder = new TestSupport.TempFolder();
        var store = new GlobalVariableStore(folder.File("globals.json"));
        store.Save([new GlobalVariable { Name = "Serie", Kind = GlobalVariableKind.Counter, Value = "10" }]);
        var label = folder.File("Etikett.plakette");
        var doc = Doc(new GlobalVariableReference { Name = "Serie" }, new CounterVariable { Name = "Lokal", RememberLastValue = true });
        var options = new DataJobOptions { LabelFilePath = label, GlobalVariablesPath = store.Path, PrinterName = "P1" };
        var clock = new FixedClock(Now);

        var job = DataJob.Prepare(doc, 3, 1, NoInput, NoStarts, clock, options, reserve: true);
        Assert.Equal(["10", "11", "12"], Values(job.Engine, "Serie", 3));
        Assert.Equal("13", store.Load()[0].Value); // schon reserviert
        // Ein zweiter Auftrag gleichzeitig bekommt die nächsten Nummern
        var second = DataJob.Prepare(doc, 2, 1, NoInput, NoStarts, clock, options, reserve: true);
        Assert.Equal("13", Value(second.Engine, "Serie"));
        second.Abort(); // gescheitert: zurückgegeben, weil niemand weitergezählt hat
        Assert.Equal("13", store.Load()[0].Value);

        Assert.Equal(DynamicValues.PathNextTo(label), job.Complete());
        Assert.Equal("4", DynamicValues.Read(label)["Lokal"].Value);
        job.Abort(); // nach Complete ohne Wirkung
        Assert.Equal("13", store.Load()[0].Value);

        var preview = DataJob.PreviewContext(doc, options);
        Assert.Equal("4", preview.Remembered!["Lokal"].Value);
        Assert.Equal("13", preview.Globals!["Serie"].Value);
        Assert.Equal("P1", preview.PrinterName);
    }

    [Theory]
    [InlineData("950", "940", 5, "950")]
    [InlineData("950", "940", 20, "960")]
    [InlineData("950", "940", 80, "21")]
    [InlineData("950", "980", 1, "981")]
    [InlineData(null, "7", 1, "8")]
    [InlineData("SN9", "7", 1, "8")]
    public void Ein_Startwert_fuer_einen_Druck_setzt_den_gemerkten_Stand_nur_vor(string? before, string start, int quantity, string after)
    {
        // Zählt 1 bis 999 und beginnt dann neu: Läuft der Auftrag über die Grenze, zählt sein Ende
        using var folder = new TestSupport.TempFolder();
        var label = folder.File("x.plakette");
        if (before is not null) DynamicValues.Write(label, new Dictionary<string, RememberedValue> { ["N"] = new(before, 0, Now) });
        var doc = Doc(new CounterVariable { Name = "N", Minimum = "1", Maximum = "999", RolloverAtLimits = true, RememberLastValue = true, PromptForStart = true });
        void Print(bool once) => DataJob.Prepare(doc, quantity, 1, NoInput, new Dictionary<string, long> { ["N"] = long.Parse(start, System.Globalization.CultureInfo.InvariantCulture) },
            new FixedClock(Now), new DataJobOptions { LabelFilePath = label, StartOnce = once ? ["n"] : [] }, reserve: true).Complete();
        Print(once: true);
        Assert.Equal(after, DynamicValues.Read(label)["N"].Value);
        // Ohne StartOnce (--start) bestimmt der Startwert den Stand
        Print(once: false);
        Assert.Equal(quantity == 80 ? "21" : (long.Parse(start, System.Globalization.CultureInfo.InvariantCulture) + quantity).ToString(System.Globalization.CultureInfo.InvariantCulture),
            DynamicValues.Read(label)["N"].Value);
    }

    [Theory]
    [InlineData(CounterMode.Numeric, 1, "100", "102", null)]
    [InlineData(CounterMode.Numeric, -1, "100", "98", null)]
    [InlineData(CounterMode.Numeric, 1, "997", null, 3)]
    [InlineData(CounterMode.Smart, 1, "Z97", null, 3)]
    public void Endet_ein_Auftrag_genau_an_der_Grenze_wiederholt_der_naechste_keine_Nummer(CounterMode mode, int step, string start, string? limit, int? length)
    {
        using var folder = new TestSupport.TempFolder();
        var store = new GlobalVariableStore(folder.File("globals.json"));
        var (minimum, maximum) = step > 0 ? ((string?)null, limit) : (limit, null);
        store.Save([new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Mode = mode, Step = step, Value = start, Minimum = minimum, Maximum = maximum, Length = length, FixedLength = length is not null }]);
        var doc = Doc(new GlobalVariableReference { Name = "G" }, new CounterVariable
        {
            Name = "N", Mode = mode, Step = step, Start = mode == CounterMode.Numeric ? long.Parse(start, System.Globalization.CultureInfo.InvariantCulture) : 1, StartText = start,
            Minimum = minimum, Maximum = maximum, MaxLength = length, FixedLength = length is not null, RememberLastValue = true,
        });
        var options = new DataJobOptions { LabelFilePath = folder.File("x.plakette"), GlobalVariablesPath = store.Path };
        var job = DataJob.Prepare(doc, 3, 1, NoInput, NoStarts, new FixedClock(Now), options, reserve: true);
        Assert.Empty(job.Engine.Validate(3));
        Assert.Equal(Values(job.Engine, "N", 3), Values(job.Engine, "G", 3));
        job.Complete();

        // Beide sind am Ende: Der nächste Auftrag nennt die Grenze und gibt nichts aus
        var next = DataJob.Prepare(doc, 1, 1, NoInput, NoStarts, new FixedClock(Now), options, reserve: true);
        Assert.Equal(["G", "N"], next.Engine.Validate(1).Select(e => e.VariableName));
        Assert.DoesNotContain("N", next.Engine.Resolve(0).Values.Keys);
        next.Abort();

        // Mit einer höheren Grenze geht es ohne Lücke weiter
        var counter = (CounterVariable)doc.Variables[1];
        (counter.Minimum, counter.Maximum, counter.FixedLength) = (null, null, false);
        Assert.Equal(mode == CounterMode.Smart ? "BA00" : step < 0 ? "97" : limit is null ? "1000" : "103",
            Value(DataJob.Prepare(doc, 1, 1, NoInput, NoStarts, new FixedClock(Now), options, reserve: false).Engine, "N"));
    }

    [Fact]
    public void Ohne_globale_Variablen_kein_Zugriff_auf_den_Speicher()
    {
        var options = new DataJobOptions { GlobalVariablesPath = Path.Combine(Path.GetTempPath(), "gibt-es-nicht", "x", "g.json") };
        var job = DataJob.Prepare(Doc(new PromptVariable { Name = "A" }), 1, 1, NoInput, NoStarts, new FixedClock(Now), options, reserve: true);
        Assert.Null(job.Context.Globals);
        Assert.Null(job.Complete());
    }
}
