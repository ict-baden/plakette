// SPDX-License-Identifier: MIT
using System.Text;
using Plakette.Core.Production;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Production;

/// <summary>Druckprotokoll mit Hash-Kette (Kapitel 14 IC-566, IC-587, IC-619, IC-620, SE-223).</summary>
public sealed class ProductionLogTests : IDisposable
{
    private static readonly DateTimeOffset Time = new(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(1));
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private ProductionLog Log() => new(_temp.File("protokoll"));

    private static ProductionEvent Entry(string template, int quantity, DateTimeOffset? time = null) => new()
    {
        Time = time ?? Time,
        Kind = ProductionEventKind.Printed,
        User = "ICT\\anna",
        Machine = "PC1",
        Template = template,
        Quantity = quantity,
        Copies = 1,
        Labels = quantity,
        Success = true,
        Values = new Dictionary<string, string> { ["Zeta"] = "z", ["Alpha"] = "ä" },
    };

    [Fact]
    public void Eintraege_werden_lueckenlos_verkettet_und_Pruefung_ist_gueltig()
    {
        var log = Log();
        var a = log.Append(Entry("a.plakette", 1));
        var b = log.Append(Entry("b.plakette", 2));
        var c = log.Append(Entry("c.plakette", 3));

        Assert.Equal([1L, 2L, 3L], new[] { a.Sequence, b.Sequence, c.Sequence });
        Assert.Equal(32, a.Id.Length);
        var lines = File.ReadAllLines(log.Files().Single(), Encoding.UTF8);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("{\"prev\":\"" + ProductionLog.Genesis + "\",\"kid\":\"", lines[0], StringComparison.Ordinal);
        // Umlaute lesbar, Werte sortiert
        Assert.Contains("\"values\":{\"Alpha\":\"ä\",\"Zeta\":\"z\"}", lines[0], StringComparison.Ordinal);
        var verification = log.Verify();
        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal(3, verification.Entries);
        Assert.Equal(3, verification.LastSequence);
        Assert.Equal(64, verification.LastHash.Length);
        Assert.Equal(["a.plakette", "b.plakette", "c.plakette"], log.Read().Select(e => e.Template));
        Assert.Equal(b.Id, log.Find(b.Id)!.Id);
    }

    [Fact]
    public void Veraenderte_Zeile_faellt_bei_der_Pruefung_auf()
    {
        var log = Log();
        log.Append(Entry("a.plakette", 1));
        log.Append(Entry("b.plakette", 2));
        var file = log.Files().Single();
        var text = File.ReadAllText(file).Replace("\"quantity\":2", "\"quantity\":20", StringComparison.Ordinal);
        File.WriteAllText(file, text);

        var verification = log.Verify();

        Assert.False(verification.Valid);
        Assert.Contains("Zeile 2", verification.Problem);
        Assert.Contains("verändert", verification.Problem);
        Assert.Equal(1, verification.Entries);
    }

    [Fact]
    public void Geloeschter_und_vertauschter_Eintrag_fallen_auf()
    {
        var log = Log();
        for (int i = 1; i <= 3; i++) log.Append(Entry(i + ".plakette", i));
        var file = log.Files().Single();
        var lines = File.ReadAllLines(file).ToList();

        File.WriteAllLines(file, [lines[0], lines[2]]);
        var deleted = log.Verify();
        File.WriteAllLines(file, [lines[1], lines[0], lines[2]]);
        var swapped = log.Verify();

        Assert.False(deleted.Valid);
        Assert.Contains("Verkettung", deleted.Problem);
        Assert.False(swapped.Valid);
    }

    [Fact]
    public void Kette_laeuft_ueber_Monatsdateien_hinweg()
    {
        var log = Log();
        log.Append(Entry("nov.plakette", 1, Time));
        log.Append(Entry("dez.plakette", 1, Time.AddDays(10)));
        log.Append(Entry("dez2.plakette", 1, Time.AddDays(11)));

        Assert.Equal(["druckprotokoll-2026-11.jsonl", "druckprotokoll-2026-12.jsonl"], log.Files().Select(Path.GetFileName));
        var verification = log.Verify();
        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal(2, verification.Files);
        Assert.Equal(3, verification.Entries);
        // Eine ganze Monatsdatei fehlt: fällt auf
        File.Delete(log.Files()[0]);
        Assert.False(log.Verify().Valid);
    }

    [Fact]
    public void Leicht_abweichende_Uhren_um_den_Monatswechsel_gelten_nicht_als_Manipulation()
    {
        var log = Log();
        var midnight = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.FromHours(1));
        // Zwei Rechner schreiben abwechselnd, einer geht zehn Sekunden nach
        foreach (int seconds in new[] { -10, 2, -2, 9 }) log.Append(Entry("a.plakette", 1, midnight.AddSeconds(seconds)));
        var verification = log.Verify();
        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal(4, verification.Entries);
        Assert.Equal(["druckprotokoll-2027-01.jsonl", "druckprotokoll-2027-02.jsonl"], log.Files().Select(Path.GetFileName));
        // Die Zeit im Eintrag bleibt
        Assert.Equal(midnight.AddSeconds(-2), log.Read()[2].Time);

        // Die Uhr einen Monat zurückgestellt, dann wieder richtig
        log.Append(Entry("b.plakette", 1, midnight.AddMonths(-1)));
        log.Append(Entry("c.plakette", 1, midnight.AddMonths(1)));
        verification = log.Verify();
        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal(6, verification.Entries);
        Assert.Equal(3, verification.Files);
    }

    [Fact]
    public void Beschaedigtes_Ende_sperrt_das_Anhaengen_mit_Hinweis()
    {
        var log = Log();
        log.Append(Entry("a.plakette", 1));
        File.AppendAllText(log.Files().Single(), "{kaputt\n");

        Assert.False(log.CanAppend(out var problem));
        Assert.Contains("beschädigt", problem);
        Assert.Throws<ProductionException>(() => log.Append(Entry("b.plakette", 1)));
        Assert.Single(log.Read());
        Assert.False(log.Verify().Valid);
    }

    [Fact]
    public void Leeres_Protokoll_ist_gueltig_und_legt_nichts_an()
    {
        var log = Log();

        var verification = log.Verify();

        Assert.True(verification.Valid);
        Assert.Equal(0, verification.Entries);
        Assert.Equal(ProductionLog.Genesis, verification.LastHash);
        Assert.Empty(log.Read());
        Assert.False(Directory.Exists(log.Folder));
    }

    [Fact]
    public void Gleichzeitiges_Anhaengen_aus_mehreren_Threads_bleibt_lueckenlos()
    {
        var log = Log();
        Parallel.For(0, 40, i => log.Append(Entry(i + ".plakette", 1)));

        var verification = log.Verify();

        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal(40, verification.Entries);
    }
}
