// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Printing.Jobs;

/// <summary>
/// Zähler mit „Letzten Wert merken“ in einer Datei mit mehreren Etiketten: Je Name gibt es genau einen Merkwert
/// (<see cref="DynamicValues"/>), der Zähler ist also in allen Etiketten derselbe und zählt in einer Folge
/// (<see cref="LabelSequence"/>) durch. Den Anfang gibt das erste Etikett mit dem Zähler vor – sein abgefragter Startwert, sonst der
/// Merkwert, sonst sein eingestellter Startwert. Die eine Regel für Seite Drucken, Befehlszeile und KI-Werkzeug.
/// </summary>
public static class SequenceCounters
{
    /// <summary>
    /// Zählt der Zähler <paramref name="name"/> im Etikett <paramref name="index"/> weiter, weil ein früheres Etikett ihn auch hat? Dann
    /// gilt dort kein Startwert: Er vergäbe Nummern, die schon vergeben sind.
    /// </summary>
    /// <param name="labels">Die Etiketten der Folge (<see cref="LabelSequence.Split"/>).</param>
    /// <param name="index">Stelle des Etiketts in der Folge.</param>
    /// <param name="name">Name des Zählers.</param>
    public static bool Continues(IReadOnlyList<LabelDocument> labels, int index, string name) => LabelsWith(labels, name) is [var first, ..] all && index > first && all.Contains(index);

    /// <summary>Die Stellen der Etiketten, in denen <paramref name="name"/> ein gemerkter Zähler ist, der Reihe nach.</summary>
    public static IReadOnlyList<int> LabelsWith(IReadOnlyList<LabelDocument> labels, string name)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return [.. Enumerable.Range(0, labels.Count).Where(i => Remembered(labels[i]).Any(v => v is CounterVariable && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>
    /// Warum sich die Etiketten nicht zusammen ausgeben lassen (übersetzt); null = sie lassen sich. Zählt ein gemerkter Zähler in zwei
    /// Etiketten verschieden (Schrittweite, Stellen, Grenzen …), gibt es keine gemeinsame Folge. Was die Nummer nicht betrifft
    /// (Beschreibung, Abfrage, Startwert, Präfix …), darf verschieden sein.
    /// </summary>
    /// <param name="labels">Die Etiketten der Folge.</param>
    public static string? Refusal(IReadOnlyList<LabelDocument> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        var first = new Dictionary<string, (int Index, Variable Variable)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < labels.Count; i++)
            foreach (var variable in Remembered(labels[i]))
            {
                if (first.TryAdd(variable.Name, (i, variable))) continue;
                var (index, before) = first[variable.Name];
                if (Differences(before, variable) is { Count: > 0 } differences)
                    return string.Format(CultureInfo.CurrentCulture, JobStrings.Job_All_Counter, variable.Name, LabelSequence.Title(labels[i], i),
                        LabelSequence.Title(labels[index], index), string.Join(", ", differences));
            }
        return null;
    }

    /// <summary>Was unter seinem Namen einen Merkwert hat: Zähler und Eingaben (bei doppelten Namen gilt der erste).</summary>
    private static IEnumerable<Variable> Remembered(LabelDocument label) => (label.Variables ?? []).Where(v => v is not null)
        .DistinctBy(v => v.Name ?? "", StringComparer.OrdinalIgnoreCase).Where(v => v is { RememberLastValue: true, Name.Length: > 0 } and (CounterVariable or PromptVariable));

    /// <summary>Die Einstellungen (wie im Designer benannt), in denen zwei Zähler verschieden zählen; leer = sie zählen gleich.</summary>
    private static List<string> Differences(Variable first, Variable second)
    {
        if (first is not CounterVariable a || second is not CounterVariable b)
            // Eine Eingabe gleichen Namens überschriebe den Stand des Zählers; zwei Eingaben zählen nicht
            return first is CounterVariable || second is CounterVariable ? [DesignerStrings.Designer_VariableType_Counter + " / " + DesignerStrings.Designer_VariableType_Prompt] : [];
        if (a.Mode != b.Mode) return [DataStrings.Data_Ui_CounterMode];
        var result = new List<string>();
        void Compare<T>(string setting, Func<CounterVariable, T> value)
        {
            if (!EqualityComparer<T>.Default.Equals(value(a), value(b))) result.Add(setting);
        }
        Compare(DesignerStrings.Designer_Props_Step, c => c.Step);
        Compare(DesignerStrings.Designer_Props_RepeatEach, c => c.RepeatEach);
        if (a.Mode == CounterMode.Numeric) Compare(DesignerStrings.Designer_Props_Digits, c => c.Digits);
        if (a.Mode == CounterMode.CharacterSet) Compare(DesignerStrings.Designer_Props_Allowed, c => CharacterSets.Alphabet(c.Allowed, c.CustomCharacters));
        Compare(DataStrings.Data_Ui_FixedLength, c => c.FixedLength ? c.MaxLength : null);
        Compare(DataStrings.Data_Ui_Minimum, c => Limit(c, c.Minimum));
        Compare(DataStrings.Data_Ui_Maximum, c => Limit(c, c.Maximum));
        Compare(DataStrings.Data_Ui_Rollover, c => c.RolloverAtLimits);
        Compare(DataStrings.Data_Ui_ResetOnChange, c => Limit(c, c.ResetOnChangeOf)?.ToUpperInvariant());
        Compare(DataStrings.Data_Ui_DateReset, c => c.DateReset is { } reset ? (reset.Kind, reset.Day, reset.Time) : default((CounterResetKind, int?, string?)?));
        Compare(DesignerStrings.Designer_Props_Start, Restart);
        return result;
    }

    /// <summary>Eine Grenze zum Vergleichen: leer = keine, Zahlen unabhängig von der Schreibweise.</summary>
    private static string? Limit(CounterVariable counter, string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : counter.Mode == CounterMode.Numeric && long.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out long number)
            ? number.ToString(CultureInfo.InvariantCulture) : text.Trim();

    /// <summary>
    /// Der Wert nach einem Neubeginn. Nur dann zählt der Startwert mit: Den Anfang der Folge gibt allein das erste Etikett vor. null = der
    /// Zähler beginnt nie neu bzw. an einer Grenze.
    /// </summary>
    private static string? Restart(CounterVariable counter) =>
        counter.DateReset is not null || !string.IsNullOrWhiteSpace(counter.ResetOnChangeOf)
            || (counter.RolloverAtLimits && string.IsNullOrWhiteSpace(counter.Step > 0 ? counter.Minimum : counter.Maximum))
            ? counter.Mode == CounterMode.Numeric || string.IsNullOrEmpty(counter.StartText) ? counter.Start.ToString(CultureInfo.InvariantCulture) : counter.StartText
            : null;
}
