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

    /// <summary>Ein Drucker, der nicht erreichbar ist.</summary>
    private sealed class Refusing : IFormPrinting
    {
        public IReadOnlyList<PrinterDefinition> Printers => [TestPrinting.Zebra];
        public PrinterDefinition? DefaultPrinter => TestPrinting.Zebra;
        public Task SendAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct) => throw new IOException("nicht erreichbar");
        public Task<byte[]?> QueryAsync(PrinterDefinition printer, byte[] request, TimeSpan timeout, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }
}
