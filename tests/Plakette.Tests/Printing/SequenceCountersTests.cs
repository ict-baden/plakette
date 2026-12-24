// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Printing.Jobs;

namespace Plakette.Tests.Printing;

/// <summary>Gemerkte Zähler gleichen Namens in mehreren Etiketten einer Datei: welcher weiterzählt und was nicht zusammenpasst.</summary>
public sealed class SequenceCountersTests
{
    private static IReadOnlyList<LabelDocument> Labels(params Variable?[] variables)
    {
        var document = new LabelDocument { Labels = [] };
        foreach (var variable in variables)
        {
            var label = new LabelDefinition { Id = "l" + (document.Labels.Count + 1), Name = "Blatt " + (document.Labels.Count + 1) };
            if (variable is not null) label.Variables.Add(variable);
            document.Labels.Add(label);
        }
        return LabelSequence.Split(document);
    }

    private static CounterVariable Counter(Action<CounterVariable>? change = null)
    {
        var counter = new CounterVariable { Name = "Serie", Start = 100, RememberLastValue = true };
        change?.Invoke(counter);
        return counter;
    }

    [Fact]
    public void Nur_ein_Etikett_nach_dem_ersten_mit_dem_Zaehler_zaehlt_weiter()
    {
        // Etikett 1 hat keinen Zähler, 3 einen gewöhnlichen, 5 schreibt den Namen anders
        var labels = Labels(null, Counter(), Counter(c => c.RememberLastValue = false), Counter(), Counter(c => c.Name = "SERIE"));
        Assert.Equal([1, 3, 4], SequenceCounters.LabelsWith(labels, "serie"));
        Assert.Equal([false, false, false, true, true], Enumerable.Range(0, 5).Select(i => SequenceCounters.Continues(labels, i, "Serie")));
        Assert.False(SequenceCounters.Continues(labels, 4, "Nr"));
        Assert.Null(SequenceCounters.Refusal(labels));
    }

    public static TheoryData<string> Harmless => new()
    {
        "Beschreibung", "Abfrage", "Startwert", "Präfix", "Schreibweise der Grenze", "Zeichen ohne Zeichenvorrat", "Länge ohne feste Länge", "Name", "ohne Merken", "Startwert mit Grenze",
    };

    [Theory]
    [MemberData(nameof(Harmless))]
    public void Was_die_Nummer_nicht_betrifft_darf_verschieden_sein(string what)
    {
        var (first, second) = what switch
        {
            "Beschreibung" => (Counter(), Counter(c => c.Description = "Seriennummer")),
            "Abfrage" => (Counter(), Counter(c => c.PromptForStart = true)),
            "Startwert" => (Counter(), Counter(c => c.Start = 7)),
            "Präfix" => (Counter(), Counter(c => (c.Prefix, c.Suffix) = ("SN", "-A"))),
            "Schreibweise der Grenze" => (Counter(c => c.Maximum = "999"), Counter(c => c.Maximum = " 0999")),
            "Zeichen ohne Zeichenvorrat" => (Counter(), Counter(c => c.Allowed = AllowedCharacters.Digits)),
            "Länge ohne feste Länge" => (Counter(), Counter(c => c.MaxLength = 6)),
            "Name" => (Counter(), Counter(c => (c.Name, c.Step) = ("Karton", 5))),
            "ohne Merken" => (Counter(), Counter(c => (c.RememberLastValue, c.Step) = (false, 5))),
            // Der Neubeginn richtet sich nach dem Minimum, nicht nach dem Startwert
            _ => (Counter(c => (c.Minimum, c.Maximum, c.RolloverAtLimits) = ("1", "999", true)), Counter(c => (c.Start, c.Minimum, c.Maximum, c.RolloverAtLimits) = (7, "1", "999", true))),
        };
        Assert.Null(SequenceCounters.Refusal(Labels(first, second)));
    }

    public static TheoryData<string, string> Conflicts => new()
    {
        { "Step", "Schrittweite" }, { "RepeatEach", "Etiketten je Wert" }, { "Digits", "Stellen (0 = nicht auffüllen)" }, { "Mode", "Zählart" }, { "Alphabet", "Erlaubte Zeichen" },
        { "FixedLength", "Feste Länge" }, { "Range", "Minimum, Maximum" }, { "Rollover", "Bei Minimum/Maximum neu beginnen" }, { "ResetOnChange", "Zurücksetzen bei Änderung von" },
        { "DateReset", "Rücksetzen mit Datum/Uhrzeit" }, { "Restart", "Startwert" }, { "Prompt", "Zähler / Eingabe" },
    };

    [Theory]
    [MemberData(nameof(Conflicts))]
    public void Verschieden_gezaehlt_wird_abgelehnt_und_die_Einstellung_genannt(string what, string setting)
    {
        (Variable First, Variable Second) pair = what switch
        {
            "Step" => (Counter(), Counter(c => c.Step = -1)),
            "RepeatEach" => (Counter(), Counter(c => c.RepeatEach = 2)),
            "Digits" => (Counter(), Counter(c => c.Digits = 6)),
            "Mode" => (Counter(), Counter(c => (c.Mode, c.StartText) = (CounterMode.Smart, "A00"))),
            "Alphabet" => (Counter(c => (c.Mode, c.Allowed) = (CounterMode.CharacterSet, AllowedCharacters.Digits)), Counter(c => (c.Mode, c.Allowed) = (CounterMode.CharacterSet, AllowedCharacters.Hexadecimal))),
            "FixedLength" => (Counter(), Counter(c => (c.FixedLength, c.MaxLength) = (true, 4))),
            "Range" => (Counter(c => (c.Minimum, c.Maximum) = ("1", "500")), Counter(c => (c.Minimum, c.Maximum) = ("501", "999"))),
            "Rollover" => (Counter(c => (c.Minimum, c.Maximum) = ("1", "500")), Counter(c => (c.Minimum, c.Maximum, c.RolloverAtLimits) = ("1", "500", true))),
            "ResetOnChange" => (Counter(c => c.ResetOnChangeOf = "Charge"), Counter(c => c.ResetOnChangeOf = "Auftrag")),
            "DateReset" => (Counter(c => c.DateReset = new CounterDateReset { Kind = CounterResetKind.Month }), Counter(c => c.DateReset = new CounterDateReset())),
            "Restart" => (Counter(c => c.DateReset = new CounterDateReset()), Counter(c => (c.Start, c.DateReset) = (500, new CounterDateReset()))),
            _ => (Counter(), new PromptVariable { Name = "Serie", RememberLastValue = true }),
        };
        // Etikett 2 hat keinen Zähler; genannt werden die beiden, die sich unterscheiden
        var refusal = SequenceCounters.Refusal(Labels(pair.First, null, pair.Second));
        Assert.StartsWith("Der Zähler „Serie“ merkt sich seinen letzten Wert", refusal, StringComparison.Ordinal);
        Assert.Contains("in Etikett 3 „Blatt 3“ zählt er aber anders als in Etikett 1 „Blatt 1“: " + setting + ". ", refusal, StringComparison.Ordinal);
        Assert.NotNull(SequenceCounters.Refusal(Labels(pair.Second, pair.First)));
    }

    [Fact]
    public void Gleiche_gemerkte_Eingaben_sind_kein_Hindernis()
    {
        Assert.Null(SequenceCounters.Refusal(Labels(new PromptVariable { Name = "Charge", RememberLastValue = true }, new PromptVariable { Name = "Charge", RememberLastValue = true, MaxLength = 5 })));
    }
}
