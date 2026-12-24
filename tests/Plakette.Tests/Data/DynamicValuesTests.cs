// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Data;

/// <summary>
/// Gemerkte Werte an zwei Orten: Lässt sich neben dem Etikett nicht schreiben, liegt der neue Stand am Ausweichort – gelesen
/// wird je Variable der jüngere, der Zähler bleibt nicht stehen. (Der Ausweichort der Tests liegt im eigenen Ordner.)
/// </summary>
public sealed class DynamicValuesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 11, 0, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();

    private string Next => _temp.File("Etikett.dvv");

    private string Fallback => _temp.File("lokal", "Etikett.dvv");

    public void Dispose()
    {
        if (File.Exists(Next)) File.SetAttributes(Next, FileAttributes.Normal);
        _temp.Dispose();
    }

    private static Dictionary<string, RememberedValue> N(string value, DateTimeOffset? time, string name = "N") => new() { [name] = new(value, 0, time) };

    private string Read(string name = "N") => DynamicValues.Read(Next, Fallback)[name].Value;

    [WindowsFact]
    public void Schreibgeschuetzte_Datei_neben_dem_Etikett_haelt_den_Zaehler_nicht_an()
    {
        Assert.Equal(Next, DynamicValues.Write(Next, Fallback, N("5", Now)));
        File.SetAttributes(Next, FileAttributes.ReadOnly);

        Assert.Equal(Fallback, DynamicValues.Write(Next, Fallback, N("15", Now.AddHours(1))));
        Assert.Equal("15", Read());
        // Auch in derselben Sekunde (die Datei kennt nur ganze Sekunden) zählt der zuletzt geschriebene Stand
        Assert.Equal(Fallback, DynamicValues.Write(Next, Fallback, N("16", Now.AddHours(1))));
        Assert.Equal("16", Read());

        // Wieder beschreibbar: alles kommt neben das Etikett, der Ausweichort verschwindet
        File.SetAttributes(Next, FileAttributes.Normal);
        Assert.Equal(Next, DynamicValues.Write(Next, Fallback, N("1", Now.AddHours(2), "M")));
        Assert.False(File.Exists(Fallback));
        Assert.Equal("16", Read());
        Assert.Equal("1", Read("M"));
    }

    private void Put(string path, Dictionary<string, RememberedValue> values, DateTime writtenUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, DynamicValues.Serialize(values));
        File.SetLastWriteTimeUtc(path, writtenUtc);
    }

    [Fact]
    public void Je_Variable_gilt_der_juengere_Eintrag_ohne_Zeitpunkt_die_Schreibzeit()
    {
        var early = new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc);
        Put(Next, new() { ["A"] = new("neu", 0, Now.AddDays(1)), ["B"] = new("alt", 0, Now), ["C"] = new("alt"), ["Nur"] = new("neben") }, early);
        Put(Fallback, new() { ["A"] = new("alt", 0, Now), ["B"] = new("neu", 0, Now.AddDays(1)), ["C"] = new("neu"), ["Auch"] = new("lokal") }, early.AddHours(1));
        Assert.Equal(("neu", "neu", "neu", "neben", "lokal"), (Read("A"), Read("B"), Read("C"), Read("Nur"), Read("Auch")));

        // Ist die Datei neben dem Etikett jünger, gewinnt sie
        File.SetLastWriteTimeUtc(Next, early.AddHours(2));
        Assert.Equal("alt", Read("C"));
        Assert.Equal("neu", Read("A"));
        Assert.Equal("neu", Read("B"));
    }

    [Fact]
    public void Die_Ruecksetz_Datenquelle_steht_als_Kennzeichen_am_Ende_der_Zeile()
    {
        var source = RememberedValue.Mark("Müller GmbH");
        string text = DynamicValues.Serialize(new Dictionary<string, RememberedValue> { ["A"] = new("5", 1, Now, source), ["B"] = new("6", 0, Now) });
        Assert.DoesNotContain("GmbH", text, StringComparison.Ordinal);
        // Die ersten sieben Felder wie bisher (1.6.0 liest nur sie), ohne Datenquelle bleibt die Zeile, wie sie war
        var lines = text.Split('\n');
        Assert.Equal((8, 7), (lines[0].Split('\t').Length, lines[1].Split('\t').Length));
        var values = DynamicValues.Parse(text);
        Assert.Equal(new RememberedValue("5", 1, Now, source), values["A"]);
        Assert.Null(values["B"].ResetSource);
        // Ein fremdes achtes Feld ist keins
        Assert.Null(DynamicValues.Parse("A\t5\t0\t\t\t\t5\tirgendwas\n")["A"].ResetSource);
    }

    [Fact]
    public void Ohne_Datei_leer() => Assert.Empty(DynamicValues.Read(Next, Fallback));

    /// <summary>
    /// Was beim Kopieren einer Datei gerade druckt, gilt für jede Kopie, auch wenn der Zähler dabei neu beginnt; was gescheitert ist oder
    /// erst danach kommt, gilt für keine.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Laufende_Auftraege_gelten_fuer_jede_Kopie(bool saved)
    {
        var document = new LabelDocument();
        document.Variables.Add(new CounterVariable { Name = "N", Start = 8, Minimum = "1", Maximum = "9", RolloverAtLimits = true, RememberLastValue = true });
        document.Items.Add(new TextItem { Content = "{N}" });
        var counters = new UnsavedCounters();
        string? source = saved ? _temp.File("Hier.plakette") : null;
        DataJob Prepare(int quantity) => DataJob.Prepare(document, quantity, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(Now),
            new DataJobOptions { LabelFilePath = source, Unsaved = counters }, reserve: true);
        string? Of(string copy) => DynamicValues.Read(_temp.File(copy)).GetValueOrDefault("N")?.Value;

        // 8, 9, 1, 2
        var running = Prepare(4);
        var failing = Prepare(4);
        counters.Copied(_temp.File("A.plakette"), document, source);
        counters.Copied(_temp.File("B.plakette"), document, source);
        failing.Abort();
        Assert.Null(Of("A.plakette"));
        running.Complete();
        Assert.Equal(("3", "3"), (Of("A.plakette"), Of("B.plakette")));

        // 3 … 9, 1: Während dieser läuft, entsteht noch eine Kopie
        running = Prepare(8);
        counters.Copied(_temp.File("C.plakette"), document, source);
        Assert.Equal("3", Of("C.plakette"));
        running.Complete();
        Prepare(1).Complete();
        Assert.Equal(("3", "2"), (Of("A.plakette"), Of("C.plakette")));
        // Die Datei selbst zählt immer weiter
        Assert.Equal("3", Prepare(1).Engine.Resolve(0).Values["N"]);
    }
}
