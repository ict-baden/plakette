// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

/// <summary>
/// Die Werte eines laufenden Formulars: Variablen der Solution und die Eingaben der Etiketten der Datei (Name → Wert, ohne
/// Groß-/Kleinschreibung). Mehrere Objekte auf derselben Variable sehen denselben Wert (FO-324); Sondervariablen lassen sich
/// nicht überschreiben (FO-325); die Regeln der Variablen prüft <see cref="Validate"/> (FO-326).
/// </summary>
/// <remarks>
/// Ein Zähler, der nach dem Startwert fragt und seinen letzten Wert merkt, zeigt die nächste Nummer. Solange niemand eine andere
/// eingibt (<see cref="IsEntered"/>), ist sie kein Startwert: Sonst begänne jeder Druck wieder damit, und die Nummer käme doppelt vor.
/// Während eines Ablaufs steht nach einem Druck die gedruckte Nummer da: Die Aktionen danach protokollieren sie oder zählen von ihr
/// weiter (<see cref="StepFrom"/>), wie sie es ohne gemerkte Nummern tun. Eine eingegebene Nummer gilt für alle Drucke des Ablaufs, und
/// zählt das Formular selbst (<see cref="FormCounting"/>), gilt jede, bis es weiterzählt (<see cref="IsStart"/>): So bekommen zwei
/// zusammengehörende Etiketten dieselbe.
/// </remarks>
public sealed class FormValues
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Variable> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NextNumber> _next = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    /// <summary>Ein gemerkter Zähler mit abgefragtem Startwert.</summary>
    private sealed class NextNumber(CounterVariable counter, string shown)
    {
        public CounterVariable Counter { get; } = counter;
        /// <summary>Was ohne Eingabe im Feld steht: die nächste Nummer, nach einem Druck bis zum Ende des Ablaufs die gedruckte.</summary>
        public string Shown { get; set; } = shown;
        /// <summary>Eine Aktion hat die Nummer gesetzt, die ohnehin im Feld steht.</summary>
        public bool Entered { get; set; }
        /// <summary>Die gedruckte Nummer gilt auch für den nächsten Druck.</summary>
        public bool Held { get; set; }
        /// <summary>Zählt das Formular den Wert selbst weiter?</summary>
        public bool CountedByForm { get; set; }
        /// <summary>Die erste Nummer des letzten Drucks, die damals nächste freie und die Etikettdatei; null = noch kein Druck.</summary>
        public (string First, string Next, string? Path)? Printed { get; set; }
        /// <summary>Hat seit dem letzten Druck noch keine Aktion weitergezählt?</summary>
        public bool StepsFromPrinted { get; set; }
    }

    /// <summary>Werte aus den Variablen der Solution und den Variablen aller Etiketten (Solution zuerst).</summary>
    public FormValues(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var variable in document.SolutionVariables ?? []) Define(variable);
        foreach (var label in document.Labels ?? [])
            foreach (var variable in label?.Variables ?? []) Define(variable);
        foreach (var counter in (document.Labels ?? []).SelectMany(l => l?.Variables ?? []).OfType<CounterVariable>().Where(c => c is { RememberLastValue: true, PromptForStart: true }))
            if (_definitions.GetValueOrDefault(counter.Name ?? "") is CounterVariable) _next.TryAdd(counter.Name!, new NextNumber(counter, _values[counter.Name!]));
    }

    private void Define(Variable? variable)
    {
        if (variable is null || string.IsNullOrEmpty(variable.Name) || _definitions.ContainsKey(variable.Name)) return;
        _definitions[variable.Name] = variable;
        _values[variable.Name] = InitialValue(variable);
    }

    /// <summary>Der Anfangswert einer Variablen (Standardwert der Eingabe, fester Wert, Startwert des Zählers).</summary>
    public static string InitialValue(Variable variable) => variable switch
    {
        PromptVariable prompt => prompt.DefaultValue ?? "",
        ConstantVariable constant => constant.Value ?? "",
        CounterVariable counter => counter.StartText ?? counter.Start.ToString(CultureInfo.InvariantCulture),
        _ => "",
    };

    /// <summary>Wird gerufen, wenn sich ein Wert geändert hat (Name, neuer Wert).</summary>
    public event Action<string, string>? Changed;

    /// <summary>Alle bekannten Namen.</summary>
    public IReadOnlyList<string> Names
    {
        get { lock (_gate) return _values.Keys.ToArray(); }
    }

    /// <summary>Die Variable hinter dem Namen (Solution oder Etikett) oder null.</summary>
    public Variable? Definition(string name)
    {
        lock (_gate) return _definitions.GetValueOrDefault(name);
    }

    /// <summary>Gibt es den Namen?</summary>
    public bool Contains(string name)
    {
        lock (_gate) return _values.ContainsKey(name);
    }

    /// <summary>Der Wert oder null, wenn es den Namen nicht gibt.</summary>
    public string? Get(string name)
    {
        lock (_gate) return _values.TryGetValue(name, out var v) ? v : null;
    }

    /// <summary>Ist der Name eine Sondervariable (nicht überschreibbar, FO-325)?</summary>
    public bool IsSystem(string name) => Definition(name) is SpecialVariable;

    /// <summary>
    /// Setzt einen Wert (legt den Namen an, wenn es ihn nicht gibt). Sondervariablen bleiben unverändert (false). Meldet
    /// <see cref="Changed"/> nur, wenn sich der Wert ändert.
    /// </summary>
    public bool Set(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        value ??= "";
        if (IsSystem(name)) return false;
        bool changed;
        lock (_gate)
        {
            changed = !_values.TryGetValue(name, out var old) || old != value;
            _values[name] = value;
        }
        if (changed) Changed?.Invoke(name, value);
        return true;
    }

    /// <summary>
    /// Setzt eine Variable auf ihren Anfangswert zurück (bzw. leert einen Namen ohne Variable), einen gemerkten Zähler auf seine
    /// nächste Nummer.
    /// </summary>
    public void Reset(string name)
    {
        var definition = Definition(name);
        string? next;
        lock (_gate) next = _next.TryGetValue(name, out var counter) ? counter.Shown : null;
        Set(name, next ?? (definition is null ? "" : InitialValue(definition)));
    }

    /// <summary>Hat jemand (Bediener, Aktion, Befehlsdatei) den Wert gesetzt? Nein nur bei einem gemerkten Zähler, der noch seine nächste Nummer zeigt.</summary>
    public bool IsEntered(string name)
    {
        lock (_gate) return !_next.TryGetValue(name, out var next) || IsEntered(name, next);
    }

    private bool IsEntered(string name, NextNumber next) => next.Entered || _values.GetValueOrDefault(name) != next.Shown;

    /// <summary>
    /// Beginnt der nächste Druck mit dem Wert im Feld? Ja nach einer Eingabe, bis zum Ende des Ablaufs auch nach dem ersten Druck, und in
    /// einem Formular, das selbst zählt, bis es weiterzählt.
    /// </summary>
    internal bool IsStart(string name)
    {
        lock (_gate) return !_next.TryGetValue(name, out var next) || next.Held || IsEntered(name, next);
    }

    /// <summary>
    /// Eine Aktion setzt den Wert: Er gilt als Eingabe, auch wenn dieselbe Nummer schon im Feld steht („nach dem Druck wieder auf 100“).
    /// </summary>
    internal void Enter(string name)
    {
        lock (_gate)
            if (_next.TryGetValue(name, out var next)) next.Entered = true;
    }

    /// <summary>Welche Werte das laufende Formular selbst weiterzählt (<see cref="FormCounting.Names"/>).</summary>
    internal void SetCountedByForm(IReadOnlySet<string> names)
    {
        lock (_gate)
            foreach (var (name, next) in _next) next.CountedByForm = names.Contains(name);
    }

    /// <summary>
    /// Der Zähler hat gedruckt: Im Feld steht jetzt die gedruckte Nummer – außer jemand hat seit dem Vorbereiten eine andere eingegeben
    /// (<paramref name="given"/> ist der Wert von da), dann bleibt sie.
    /// </summary>
    /// <param name="name">Name des Zählers.</param>
    /// <param name="first">Die erste Nummer des Drucks.</param>
    /// <param name="following">Die nächste freie Nummer.</param>
    /// <param name="path">Die Etikettdatei; null = nicht gespeichert.</param>
    /// <param name="given">Der Wert im Feld, als der Druck vorbereitet wurde.</param>
    internal void Printed(string name, string first, string following, string? path, string? given)
    {
        bool typed;
        lock (_gate)
        {
            if (!_next.TryGetValue(name, out var next)) return;
            typed = _values.GetValueOrDefault(name) != given;
            // Ein leeres Feld ist kein Startwert: Gedruckt ist der gemerkte Stand
            next.Held = !string.IsNullOrWhiteSpace(given) && (next.Held || next.Entered || next.CountedByForm || given != next.Shown);
            (next.Shown, next.Entered, next.Printed, next.StepsFromPrinted) = (first, false, (first, following, path), true);
        }
        if (!typed) Set(name, first);
    }

    /// <summary>
    /// Ein Etikett, das nicht nach dem Startwert fragt, hat gedruckt, während im Feld die Nummer der übrigen gilt: Der erste Schritt danach
    /// führt mindestens zu <paramref name="following"/>.
    /// </summary>
    internal void PrintedBeside(string name, string following)
    {
        lock (_gate)
            if (_next.TryGetValue(name, out var next) && next.Held && next.Printed is { } printed) next.Printed = printed with { Next = following };
    }

    /// <summary>
    /// Die Nummer, mit der der letzte Druck des Etiketts <paramref name="path"/> begann (Nachdruck); null, wenn es keinen gab oder jemand
    /// eine andere eingegeben hat.
    /// </summary>
    internal string? LastPrinted(string name, string? path)
    {
        lock (_gate)
            return _next.TryGetValue(name, out var next) && !IsEntered(name, next) && next.Printed is { } printed && string.Equals(printed.Path, path, StringComparison.OrdinalIgnoreCase) ? printed.First : null;
    }

    /// <summary>
    /// Druckt das Etikett <paramref name="path"/> in diesem Ablauf noch einmal dieselbe eingegebene Nummer? Nicht in einem Formular, das selbst
    /// weiterzählt: Dort bestimmt sein Schritt die nächste.
    /// </summary>
    internal bool RepeatsNumber(string name, string? path)
    {
        lock (_gate)
            return _next.TryGetValue(name, out var next) && next is { Held: true, CountedByForm: false, Printed: { } printed } && !IsEntered(name, next)
                && string.Equals(printed.Path, path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Eine Aktion zählt den Wert selbst weiter: Der erste Schritt nach einem Druck beginnt bei der gedruckten Nummer – sonst zählten
    /// Merkwert und Aktion, und jede zweite Nummer fiele aus. In Zählrichtung führt er mindestens zur nächsten freien
    /// (<paramref name="atLeast"/>). null = der Wert im Feld gilt.
    /// </summary>
    internal string? StepFrom(string name, long step, out string? atLeast)
    {
        atLeast = null;
        lock (_gate)
        {
            if (!_next.TryGetValue(name, out var next) || !next.StepsFromPrinted || IsEntered(name, next) || next.Printed is not { } printed) return null;
            next.StepsFromPrinted = false;
            if (Math.Sign(step) == Math.Sign(next.Counter.Step)) atLeast = printed.Next;
            return printed.First;
        }
    }

    /// <summary>Gibt es gemerkte Zähler, die nach dem Startwert fragen?</summary>
    internal bool HasNext => _next.Count > 0;

    /// <summary>Gilt noch eine gedruckte Nummer, die nach dem Ablauf nicht mehr gilt?</summary>
    internal bool HoldsPrinted
    {
        get { lock (_gate) return _next.Values.Any(n => n is { Held: true, CountedByForm: false }); }
    }

    /// <summary>
    /// Zeigt die nächste Nummer der gemerkten Zähler: beim Öffnen und nach jedem Ablauf, der gedruckt hat. Eine Eingabe bleibt stehen, die
    /// gedruckte Nummer nur in einem Formular, das selbst weiterzählt.
    /// </summary>
    /// <param name="remembered">Die gemerkten Werte der Datei des Formulars.</param>
    /// <param name="now">Zeitpunkt für das Rücksetzen mit Datum bzw. Uhrzeit.</param>
    internal void ShowNext(IReadOnlyDictionary<string, RememberedValue> remembered, DateTimeOffset now)
    {
        KeyValuePair<string, NextNumber>[] counters;
        lock (_gate) counters = [.. _next];
        foreach (var (name, counter) in counters)
        {
            string next = LabelDataEngine.InitialValue(counter.Counter, remembered, now);
            bool entered;
            lock (_gate)
            {
                entered = IsEntered(name, counter);
                if (!entered && counter is { Held: true, CountedByForm: true }) continue;
                (counter.Shown, counter.Entered, counter.Held) = (next, false, false);
            }
            if (!entered) Set(name, next);
        }
    }

    /// <summary>Alle Werte (Kopie).</summary>
    public Dictionary<string, string> Snapshot()
    {
        lock (_gate) return new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Prüft einen Wert gegen die Regeln der Variablen (Datentyp, Grenzen, erlaubte Zeichen, Länge, Pflicht, FO-326); null =
    /// gültig, sonst die erste Meldung in der Sprache der Oberfläche. Namen ohne Variable sind immer gültig.
    /// </summary>
    public string? Validate(string name, string value)
    {
        if (Definition(name) is not { } variable) return null;
        if (variable is SpecialVariable) return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_SystemVariable, name);
        if (!variable.Enabled) return null;
        // Wie die Daten-Engine: ohne eigene Kultur die aktuelle (ein leerer Name wäre die invariante, „1,5“ dort keine Zahl)
        var culture = variable.Culture is { } own ? VariableRules.TryCulture(own) ?? CultureInfo.CurrentCulture : CultureInfo.CurrentCulture;
        var errors = new List<string>();
        bool number = false;
        if (variable is PromptVariable prompt)
        {
            if (prompt.Required && value.Length == 0)
                return string.Format(CultureInfo.CurrentCulture, Strings.Data_Prompt_Required, name);
            if (value.Length == 0) return null;
            switch (prompt.DataType)
            {
                case InputDataType.Integer:
                    number = true;
                    if (!long.TryParse(value.Trim(), NumberStyles.Integer, culture, out _))
                        return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_NotInteger, name, value);
                    break;
                case InputDataType.Number:
                case InputDataType.Currency:
                    number = true;
                    if (!NumberFormatting.TryRead(value, prompt.InputNumberFormat, culture, prompt.DataType == InputDataType.Currency, out _))
                        return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_NotNumber, name, value);
                    break;
                case InputDataType.Date:
                case InputDataType.Time:
                    if (!DateTimeFormat.TryParse(value, prompt.InputFormat, culture, out _))
                        return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_NotDate, name, value);
                    break;
            }
            if (prompt.ChoicesOnly && prompt.Choices.Count > 0 && !prompt.Choices.Contains(value, StringComparer.Ordinal))
                return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_NotAChoice, name, value);
        }
        VariableRules.CheckText(variable, value, number, errors);
        if (errors.Count == 0) VariableRules.CheckRange(variable, value, (a, b) => VariableRules.CompareNumberOrText(a, b, culture), errors);
        return errors.Count > 0 ? errors[0] : null;
    }
}
