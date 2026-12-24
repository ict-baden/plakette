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
/// </remarks>
public sealed class FormValues
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Variable> _definitions = new(StringComparer.OrdinalIgnoreCase);
    // Gemerkte Zähler mit abgefragtem Startwert und die gezeigte nächste Nummer
    private readonly Dictionary<string, (CounterVariable Counter, string Shown)> _next = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    /// <summary>Werte aus den Variablen der Solution und den Variablen aller Etiketten (Solution zuerst).</summary>
    public FormValues(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var variable in document.SolutionVariables ?? []) Define(variable);
        foreach (var label in document.Labels ?? [])
            foreach (var variable in label?.Variables ?? []) Define(variable);
        foreach (var counter in (document.Labels ?? []).SelectMany(l => l?.Variables ?? []).OfType<CounterVariable>().Where(c => c is { RememberLastValue: true, PromptForStart: true }))
            if (_definitions.GetValueOrDefault(counter.Name ?? "") is CounterVariable) _next.TryAdd(counter.Name!, (counter, _values[counter.Name!]));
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
        lock (_gate) return !_next.TryGetValue(name, out var next) || _values.GetValueOrDefault(name) != next.Shown;
    }

    /// <summary>Gibt es gemerkte Zähler, die nach dem Startwert fragen?</summary>
    internal bool HasNext => _next.Count > 0;

    /// <summary>Zeigt die nächste Nummer der gemerkten Zähler: beim Öffnen und nach jedem Druck.</summary>
    /// <param name="remembered">Die gemerkten Werte der Datei des Formulars.</param>
    /// <param name="now">Zeitpunkt für das Rücksetzen mit Datum bzw. Uhrzeit.</param>
    /// <param name="used">Zähler, deren eingegebene Nummer gedruckt ist; jede andere Eingabe bleibt stehen.</param>
    internal void ShowNext(IReadOnlyDictionary<string, RememberedValue> remembered, DateTimeOffset now, IReadOnlyCollection<string> used)
    {
        KeyValuePair<string, (CounterVariable Counter, string Shown)>[] counters;
        lock (_gate) counters = [.. _next];
        foreach (var (name, (counter, _)) in counters)
        {
            string next = LabelDataEngine.InitialValue(counter, remembered, now);
            bool entered = IsEntered(name) && !used.Contains(name, StringComparer.OrdinalIgnoreCase);
            lock (_gate) _next[name] = (counter, next);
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
