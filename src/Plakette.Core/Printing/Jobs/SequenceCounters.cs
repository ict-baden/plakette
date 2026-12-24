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
/// Merkwert, sonst sein eingestellter Startwert. Es zählt nur mit, wer Nummern vergibt: ein Etikett, auf dem der Zähler steht und
/// eingeschaltet ist. Die eine Regel für Seite Drucken, Befehlszeile und KI-Werkzeug.
/// </summary>
public sealed class SequenceCounters
{
    private readonly IReadOnlyList<LabelDocument> _labels;
    // Je Etikett die gemerkten Variablen; Counts = ein Zähler, der dort Nummern vergibt
    private readonly List<List<(Variable Variable, bool Counts)>> _remembered = [];

    /// <summary>Die gemerkten Zähler der Etiketten einer Folge (<see cref="LabelSequence.Split"/>).</summary>
    public SequenceCounters(IReadOnlyList<LabelDocument> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        _labels = labels;
        foreach (var label in labels)
        {
            var remembered = Remembered(label).ToList();
            var engine = remembered.Any(v => v is CounterVariable)
                ? new LabelDataEngine(label, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(DateTimeOffset.UnixEpoch)) : null;
            _remembered.Add([.. remembered.Select(v => (v, v is CounterVariable && engine!.Counts(v.Name)))]);
        }
    }

    /// <summary>
    /// Zählt der Zähler <paramref name="name"/> im Etikett <paramref name="index"/> weiter, weil ein früheres Etikett schon Nummern von ihm
    /// vergibt? Dann gilt dort kein Startwert: Er vergäbe Nummern, die schon vergeben sind.
    /// </summary>
    /// <param name="index">Stelle des Etiketts in der Folge.</param>
    /// <param name="name">Name des Zählers.</param>
    public bool Continues(int index, string name) => Has(index, name) && LabelsWith(name) is [var first, ..] && index > first;

    /// <summary>
    /// Beginnt die Folge des Zählers <paramref name="name"/> im Etikett <paramref name="index"/>, gilt also dessen Startwert? Vergibt ihn
    /// kein Etikett, das erste, das ihn hat. Ein Zähler, der dort nichts merkt, beginnt immer selbst.
    /// </summary>
    /// <param name="index">Stelle des Etiketts in der Folge.</param>
    /// <param name="name">Name des Zählers.</param>
    public bool Begins(int index, string name) =>
        !Has(index, name) || index == (LabelsWith(name) is [var first, ..] ? first : Enumerable.Range(0, _labels.Count).First(i => Has(i, name)));

    /// <summary>Die Stellen der Etiketten, die Nummern des gemerkten Zählers <paramref name="name"/> vergeben, der Reihe nach.</summary>
    public IReadOnlyList<int> LabelsWith(string name) => [.. Enumerable.Range(0, _labels.Count).Where(i => Counts(i, name))];

    /// <summary>Vergibt das Etikett <paramref name="index"/> Nummern des gemerkten Zählers <paramref name="name"/>?</summary>
    public bool Counts(int index, string name) => _remembered[index].Any(v => v.Counts && Same(v.Variable, name));

    private bool Has(int index, string name) => _remembered[index].Any(v => v.Variable is CounterVariable && Same(v.Variable, name));

    private static bool Same(Variable variable, string name) => string.Equals(variable.Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Zähler, die im Etikett <paramref name="index"/> keine Nummern vergeben und anders zählen als in den Etiketten, die es tun: Der
    /// Auftrag dieses Etiketts lässt ihren Stand, wie er ist (<see cref="DataJobOptions.Idle"/>).
    /// </summary>
    public IReadOnlyCollection<string> Idle(int index) =>
        [.. _remembered[index].Where(v => v is { Variable: CounterVariable, Counts: false }
            && _remembered.SelectMany(l => l).Any(o => o.Counts && Same(o.Variable, v.Variable.Name) && Differences(o.Variable, v.Variable).Count > 0)).Select(v => v.Variable.Name)];

    /// <summary>
    /// Warum sich die Etiketten nicht zusammen ausgeben lassen (übersetzt); null = sie lassen sich. Abgelehnt wird nur, was eine Nummer
    /// zweimal vergeben könnte: Ein gemerkter Zähler zählt in zwei Etiketten in verschiedene Richtungen, mit anderen Zeichen oder
    /// beginnt verschieden neu. Solange er nur vorwärts (bzw. nur rückwärts) weiterzählt, dürfen Schrittweite, Stellen, Grenzen und
    /// alles Übrige verschieden sein.
    /// </summary>
    public string? Refusal()
    {
        var first = new Dictionary<string, (int Index, Variable Variable)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _labels.Count; i++)
            foreach (var (variable, counts) in _remembered[i])
            {
                if ((variable is CounterVariable && !counts) || first.TryAdd(variable.Name, (i, variable))) continue;
                var (index, before) = first[variable.Name];
                if (Differences(before, variable) is { Count: > 0 } differences)
                    return string.Format(CultureInfo.CurrentCulture, JobStrings.Job_All_Counter, variable.Name, LabelSequence.Title(_labels[i], i),
                        LabelSequence.Title(_labels[index], index), string.Join(", ", differences));
            }
        return null;
    }

    /// <summary>Was unter seinem Namen einen Merkwert hat: Zähler und Eingaben (bei doppelten Namen gilt der erste).</summary>
    private static IEnumerable<Variable> Remembered(LabelDocument label) => (label.Variables ?? []).Where(v => v is not null)
        .DistinctBy(v => v.Name ?? "", StringComparer.OrdinalIgnoreCase).Where(v => v is { RememberLastValue: true, Name.Length: > 0 } and (CounterVariable or PromptVariable));

    /// <summary>
    /// Die Einstellungen (wie im Designer benannt), mit denen zwei Zähler dieselbe Nummer zweimal vergeben könnten; leer = sie lassen sich
    /// fortsetzen.
    /// </summary>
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
        Compare(DesignerStrings.Designer_Props_Step, c => Math.Sign(c.Step));
        if (a.Mode == CounterMode.CharacterSet) Compare(DesignerStrings.Designer_Props_Allowed, c => CharacterSets.Alphabet(c.Allowed, c.CustomCharacters));
        Compare(DataStrings.Data_Ui_Rollover, c => c.RolloverAtLimits);
        if (a.RolloverAtLimits && b.RolloverAtLimits)
        {
            // Die Grenzen bestimmen, wo er neu beginnt
            Compare(DataStrings.Data_Ui_FixedLength, c => c.FixedLength ? c.MaxLength : null);
            Compare(DataStrings.Data_Ui_Minimum, c => Limit(c, c.Minimum));
            Compare(DataStrings.Data_Ui_Maximum, c => Limit(c, c.Maximum));
        }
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
