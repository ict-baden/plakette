// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Data;

// Die Datenquellen der Engine als Knoten eines Abhängigkeitsgraphen (Kapitel 14 DA-570 … DA-576, DA-690 … DA-693):
// jeder Knoten berechnet seinen Wert für ein Etikett und fragt die Werte, die er braucht, bei der Auswertung nach
// (Bedarfsauswertung mit Ergebnisspeicher je Etikett, Kreise werden erkannt).
public sealed partial class LabelDataEngine
{
    /// <summary>Wert oder Fehler einer Datenquelle; <see cref="Origin"/> ist die Datenquelle, in der der Fehler entstand.</summary>
    private readonly record struct Outcome(string? Value, Func<string>? Error, string? Origin)
    {
        public static Outcome Of(string value) => new(value, null, null);

        public static Outcome Fail(string origin, Func<string> error) => new(null, error, origin);

        public bool Ok => Error is null;
    }

    /// <summary>Eine Datenquelle.</summary>
    private abstract class Node(string name)
    {
        public string Name { get; } = name;

        /// <summary>Die Variable (Regeln, Ausgabe); null bei Funktionen und Datenbankfeldern.</summary>
        public virtual Variable? Variable => null;

        /// <summary>Hängt der Wert selbst vom Etikett ab (Zähler, Etikett-Nr.)?</summary>
        public virtual bool Intrinsic => false;

        /// <summary>Die Datenquellen, die der Wert liest (für Graph, Abhängigkeit vom Etikett und Kreise).</summary>
        public virtual IEnumerable<string> References => [];

        /// <summary>Wird bei <see cref="Resolve"/> immer berechnet (Variablen), sonst nur bei Bedarf (Funktionen).</summary>
        public virtual bool AlwaysResolve => Variable is not null;

        /// <summary>Berechnet den Wert für das Etikett der Auswertung.</summary>
        public abstract Outcome Compute(Evaluation evaluation);

        /// <summary>Fehler der Einstellungen (unabhängig vom Etikett).</summary>
        public virtual void Configure(List<DataError> errors)
        {
        }

        /// <summary>Prüft den berechneten Wert (Regeln der Variablen) für das Etikett der Auswertung.</summary>
        public virtual void Check(Evaluation evaluation, List<DataError> errors)
        {
        }
    }

    /// <summary>Gemeinsames der Variablen: Konfigurationsfehler und Ausgabekette.</summary>
    private abstract class VariableNode(Variable variable, CultureInfo culture) : Node(variable.Name ?? "")
    {
        public override Variable Variable { get; } = variable;

        /// <summary>Kultur der Variablen (ihre eigene, sonst die des Auftrags).</summary>
        protected CultureInfo Culture { get; } = variable.Culture is { } c && VariableRules.TryCulture(c) is { } own ? own : culture;

        /// <summary>Vergleich zweier Werte im Wertebereich (Grenzen); null = nicht vergleichbar.</summary>
        protected virtual int? CompareValues(string a, string b) => VariableRules.CompareNumberOrText(a, b, Culture);

        public override void Configure(List<DataError> errors)
        {
            if (!Variable.Enabled) return;
            foreach (var message in VariableRules.ConfigurationErrors(Variable, CompareValues)) errors.Add(new DataError(Name, null, message));
        }

        /// <summary>Die Datenquellen, die der eigene Wert liest (ohne <see cref="Variable.ValueFrom"/>).</summary>
        protected virtual IEnumerable<string> OwnReferences => [];

        public sealed override IEnumerable<string> References =>
            Variable.ValueFrom is { } link ? OwnReferences.Append(link) : OwnReferences;

        /// <summary>Aktiv und ohne verknüpfte Datenquelle: der Wert entsteht in der Variablen selbst.</summary>
        protected bool OwnValue => Variable.Enabled && Variable.ValueFrom is null;

        /// <summary>
        /// Der Wert vor der Ausgabekette (für Regeln, Zähler, gemerkte Werte): leer bei einer ausgeschalteten Variablen,
        /// der Wert der verknüpften Datenquelle (<see cref="Variable.ValueFrom"/>), sonst der eigene.
        /// </summary>
        public Outcome Raw(Evaluation evaluation)
        {
            if (!Variable.Enabled) return Outcome.Of("");
            if (Variable.ValueFrom is { } link) return evaluation.Get(link);
            return OwnRaw(evaluation);
        }

        /// <summary>Der eigene Wert vor der Ausgabekette.</summary>
        protected abstract Outcome OwnRaw(Evaluation evaluation);

        public override Outcome Compute(Evaluation evaluation)
        {
            if (!Variable.Enabled) return Outcome.Of("");
            var raw = Raw(evaluation);
            return raw.Ok ? Outcome.Of(VariableRules.Output(Variable, raw.Value!)) : raw;
        }

        /// <summary>Prüft Länge, Zeichensatz und Grenzen des Rohwerts.</summary>
        public override void Check(Evaluation evaluation, List<DataError> errors)
        {
            if (!Variable.Enabled) return;
            var raw = Raw(evaluation);
            if (!raw.Ok) return;
            var messages = new List<string>();
            VariableRules.CheckText(Variable, raw.Value!, IsNumber, messages);
            VariableRules.CheckRange(Variable, raw.Value!, (a, b) => CompareValues(a, b) ?? 0, messages);
            foreach (var message in messages) errors.Add(new DataError(Name, null, message));
        }

        /// <summary>Zählt bei der Länge nur Ziffern (DA-193)?</summary>
        protected virtual bool IsNumber => false;
    }

    /// <summary>Eingabe beim Druck (DA-024 … DA-028, DA-057 … DA-065, DA-098 … DA-102).</summary>
    private sealed class PromptNode(PromptVariable prompt, string input, CultureInfo culture, DateTimeOffset jobTime, DataEngineOptions options) : VariableNode(prompt, culture)
    {
        private readonly PromptVariable _prompt = prompt;

        /// <summary>Der eingegebene (bzw. Standard- oder gemerkte) Text.</summary>
        public string Input { get; } = input;

        protected override bool IsNumber => _prompt.DataType is InputDataType.Number or InputDataType.Currency or InputDataType.Integer;

        private bool IsCurrency => _prompt.DataType == InputDataType.Currency;

        protected override Outcome OwnRaw(Evaluation evaluation) => Outcome.Of(Typed(out _));

        /// <summary>Der Wert nach dem Datentyp: Datum/Uhrzeit im Ausgabeformat, Zahlen im Ausgabe-Zahlformat; sonst die Eingabe.</summary>
        private string Typed(out string? problem)
        {
            problem = null;
            string text = Input;
            switch (_prompt.DataType)
            {
                case InputDataType.Date or InputDataType.Time:
                {
                    bool date = _prompt.DataType == InputDataType.Date;
                    DateTime value;
                    if (text.Trim() == ".") value = jobTime.DateTime;
                    else if (text.Trim().Length == 0) return text;
                    else if (!DateTimeFormat.TryParse(text, _prompt.InputFormat, Culture, out value))
                    {
                        problem = Format(date ? DataStrings.Data_Rule_NotADate : DataStrings.Data_Rule_NotATime, Name, text, _prompt.InputFormat ?? "");
                        return text;
                    }
                    var format = _prompt.OutputFormat ?? (text.Trim() == "." ? _prompt.InputFormat ?? (date ? "d" : "T") : null);
                    if (format is null) return text;
                    try
                    {
                        return DateTimeFormat.Format(new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.Zero), format, Culture);
                    }
                    catch (FormatException)
                    {
                        problem = Format(Strings.Data_Date_FormatInvalid, Name, format);
                        return text;
                    }
                }
                case InputDataType.Number or InputDataType.Currency:
                {
                    if (text.Trim().Length == 0) return text;
                    if (!NumberFormatting.TryRead(text, _prompt.InputNumberFormat, Culture, IsCurrency, out var number))
                    {
                        problem = Format(DataStrings.Data_Rule_NotANumber, Name, text);
                        return text;
                    }
                    var output = _prompt.OutputNumberFormat ?? _prompt.InputNumberFormat;
                    return output is null && !IsCurrency ? text : NumberFormatting.Format(number, output, Culture, IsCurrency);
                }
                case InputDataType.Integer:
                {
                    if (text.Trim().Length == 0) return text;
                    if (!long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                        problem = Format(DataStrings.Data_Rule_NotAnInteger, Name, text);
                    return text.Trim();
                }
                default:
                    return text;
            }
        }

        protected override int? CompareValues(string a, string b)
        {
            switch (_prompt.DataType)
            {
                case InputDataType.Date or InputDataType.Time:
                    if (!TryMoment(a, out var x) || !TryMoment(b, out var y)) return null;
                    return _prompt.DataType == InputDataType.Time ? x.TimeOfDay.CompareTo(y.TimeOfDay) : x.CompareTo(y);
                case InputDataType.Number or InputDataType.Currency or InputDataType.Integer:
                    bool na = NumberFormatting.TryRead(a, _prompt.InputNumberFormat, Culture, IsCurrency, out var p);
                    bool nb = decimal.TryParse(b.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var q) || NumberFormatting.TryParse(b, _prompt.InputNumberFormat, Culture, IsCurrency, out q);
                    return na && nb ? p.CompareTo(q) : null;
                default:
                    return VariableRules.CompareNumberOrText(a, b, Culture);
            }
        }

        /// <summary>Datum/Uhrzeit nach dem Eingabeformat, ISO 8601 oder „.“ (jetzt).</summary>
        private bool TryMoment(string text, out DateTime value)
        {
            if (text.Trim() == ".")
            {
                value = jobTime.DateTime;
                return true;
            }
            return DateTimeFormat.TryParse(text, _prompt.InputFormat, Culture, out value)
                || DateTimeFormat.TryParse(text, "yyyy-MM-dd", Culture, out value)
                || DateTimeFormat.TryParse(text, "HH:mm:ss", Culture, out value)
                || DateTimeFormat.TryParse(text, "HH:mm", Culture, out value);
        }

        public override void Check(Evaluation evaluation, List<DataError> errors)
        {
            if (!OwnValue)
            {
                base.Check(evaluation, errors);
                return;
            }
            // Pflicht vor Bereich, Länge und Format (DA-602); nur Leerraum zählt als leer
            if (_prompt.Required && !options.SkipRequiredCheck && string.IsNullOrWhiteSpace(Input))
                errors.Add(new DataError(Name, null, Format(Strings.Data_Prompt_Required, Name)));
            var messages = new List<string>();
            Typed(out var problem);
            if (Input.Length > 0 && !(_prompt.DataType is InputDataType.Date or InputDataType.Time && Input.Trim() == "."))
            {
                if (!string.IsNullOrWhiteSpace(Input)) VariableRules.CheckRange(Variable, Input, (a, b) => CompareValues(a, b) ?? 0, messages);
                VariableRules.CheckText(Variable, Input, IsNumber, messages);
            }
            if (problem is not null) messages.Add(problem);
            if (_prompt.ChoicesOnly && _prompt.Choices.Count > 0 && Input.Length > 0 && !_prompt.Choices.Contains(Input, StringComparer.Ordinal))
                messages.Add(Format(DataStrings.Data_Rule_NotInChoices, Name, Input));
            foreach (var message in messages) errors.Add(new DataError(Name, null, message));
        }
    }

    /// <summary>Zähler (DA-194 … DA-237) aus einer Zählervariablen oder einer globalen Variablen.</summary>
    private sealed class CounterNode : VariableNode
    {
        private CounterRun _run;
        private readonly int _digits;
        private readonly bool _configOk;
        private readonly GlobalVariable? _global;

        public CounterNode(Variable variable, CounterSpec spec, int digits, bool configOk, CultureInfo culture, GlobalVariable? global = null) : base(variable, culture)
        {
            _run = new CounterRun(spec);
            _digits = digits;
            _configOk = configOk;
            _global = global;
        }

        public CounterRun Run => _run;

        /// <summary>
        /// Der Zähler steht nicht auf dem Etikett und vergibt keine Nummer: Ist sein Stand zu Ende, außerhalb der Grenzen (ein anderes
        /// Etikett der Datei zählt mit anderen) oder nicht lesbar, sperrt das diesen Druck nicht.
        /// </summary>
        public void Rest()
        {
            var spec = _run.Spec;
            if (new CounterRun(spec).At(0, _ => null).Ok) return;
            _run = new CounterRun(spec with { Initial = spec.Restart, InitialRepeat = 0, Unreadable = null });
        }

        public override bool Intrinsic => true;

        protected override IEnumerable<string> OwnReferences => _run.Spec.ResetOnChangeOf is { } source ? [source] : [];

        /// <summary>Der Zähler zählt im Drucker (wird bei der Einrichtung des Auftrags gesetzt).</summary>
        public bool InPrinter { get; set; }

        protected override bool IsNumber => _run.Spec.Mode == CounterMode.Numeric;

        protected override int? CompareValues(string a, string b) => _run.Compare(a.Trim(), b.Trim());

        public CounterValue ValueAt(Evaluation evaluation, int index) => _run.At(index, i => evaluation.ValueAt(_run.Spec.ResetOnChangeOf!, i));

        /// <summary>Kennzeichen der Rücksetz-Datenquelle beim Etikett <paramref name="index"/>; null = keine oder ohne Wert.</summary>
        public string? SourceAt(Evaluation evaluation, int index) =>
            index >= 0 && _run.Spec.ResetOnChangeOf is { } source && evaluation.ValueAt(source, index) is { } value ? RememberedValue.Mark(value) : null;

        protected override Outcome OwnRaw(Evaluation evaluation)
        {
            if (!_configOk) return Outcome.Fail(Name, () => Format(Strings.Data_Counter_RepeatInvalid, Name));
            var value = ValueAt(evaluation, evaluation.Index);
            if (!value.Ok) return Outcome.Fail(Name, value.Error!);
            return Outcome.Of(_run.Spec.Mode == CounterMode.Numeric ? FormatCounter(value.Number, _digits) : value.Text!);
        }

        public override Outcome Compute(Evaluation evaluation)
        {
            if (!Variable.Enabled) return Outcome.Of("");
            var raw = Raw(evaluation);
            if (!raw.Ok) return raw;
            var value = raw.Value!;
            // Präfix, Suffix und Auffüllen der globalen Variablen, dann die Ausgabe der Variablen
            if (_global is not null) value = GlobalOutput(_global, value);
            return Outcome.Of(VariableRules.Output(Variable, value));
        }

        public override void Check(Evaluation evaluation, List<DataError> errors)
        {
            // Grenzen prüft das Zählen selbst; hier Länge und Zeichensatz des gezählten Werts
            if (!Variable.Enabled) return;
            var raw = Raw(evaluation);
            if (!raw.Ok) return;
            var messages = new List<string>();
            if (_run.Spec.Mode == CounterMode.Numeric || Variable.Allowed != AllowedCharacters.Any)
                VariableRules.CheckText(Variable, raw.Value!, IsNumber, messages);
            foreach (var message in messages) errors.Add(new DataError(Name, null, message));
        }

        public override void Configure(List<DataError> errors)
        {
            if (!Variable.Enabled) return;
            if (Variable is CounterVariable counter)
            {
                if (counter.Step == 0) errors.Add(new DataError(Name, null, Format(Strings.Data_Counter_StepZero, Name)));
                if (counter.RepeatEach < 1) errors.Add(new DataError(Name, null, Format(Strings.Data_Counter_RepeatInvalid, Name)));
                if (counter.Digits < 0 || counter.Digits > CounterVariable.MaxDigits)
                    errors.Add(new DataError(Name, null, Format(Strings.Data_Counter_DigitsInvalid, Name, CounterVariable.MaxDigits)));
                if (counter.Mode == CounterMode.CharacterSet && _run.Spec.Alphabet is null)
                    errors.Add(new DataError(Name, null, Format(DataStrings.Data_Counter_NoAlphabet, Name, VariableRules.AllowedName(counter.Allowed))));
            }
            // Grenzen und Längen wie jede Variable; die Grenzen eines Zählers vergleicht das Zählsystem
            foreach (var message in VariableRules.ConfigurationErrors(Variable, (a, b) => _run.Compare(a.Trim(), b.Trim())))
                errors.Add(new DataError(Name, null, message));
        }
    }

    /// <summary>Datum und Uhrzeit des Auftrags mit Versätzen (DA-029/030, DA-109 … DA-183).</summary>
    private sealed class DateNode(DateTimeVariable date, DateTimeOffset jobTime, CultureInfo culture) : VariableNode(date, culture)
    {
        private readonly DateTimeVariable _date = date;

        public string Pattern => string.IsNullOrEmpty(_date.Format) ? DateTimeVariable.DefaultFormat : _date.Format;

        /// <summary>Die Druckeruhr zeigt den Wert (bei der Einrichtung gesetzt).</summary>
        public bool InPrinter { get; set; }

        public new CultureInfo Culture => base.Culture;

        /// <summary>Der verschobene Zeitpunkt (Zeitzone der Variablen); null = außerhalb des Bereichs.</summary>
        public DateTimeOffset? Shifted(out bool zoneUnknown)
        {
            zoneUnknown = false;
            var time = jobTime;
            if (!string.IsNullOrWhiteSpace(_date.TimeZone))
            {
                try
                {
                    time = TimeZoneInfo.ConvertTime(time, TimeZoneInfo.FindSystemTimeZoneById(_date.TimeZone.Trim()));
                }
                catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
                {
                    zoneUnknown = true;
                    return null;
                }
            }
            try
            {
                return time.AddYears(_date.OffsetYears).AddMonths(_date.OffsetMonths).AddDays(_date.OffsetDays)
                    .AddHours(_date.OffsetHours).AddMinutes(_date.OffsetMinutes).AddSeconds(_date.OffsetSeconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        protected override Outcome OwnRaw(Evaluation evaluation)
        {
            var shifted = Shifted(out bool zoneUnknown);
            if (zoneUnknown) return Outcome.Fail(Name, () => Format(DataStrings.Data_Date_TimeZoneUnknown, Name, _date.TimeZone ?? ""));
            if (shifted is null) return Outcome.Fail(Name, () => Format(Strings.Data_Date_OutOfRange, Name));
            try
            {
                return Outcome.Of(DateTimeFormat.Format(shifted.Value, Pattern, Culture));
            }
            catch (FormatException)
            {
                return Outcome.Fail(Name, () => Format(Strings.Data_Date_FormatInvalid, Name, Pattern));
            }
            catch (ArgumentOutOfRangeException)
            {
                // Manche Kalender der Kultur können das Datum nicht darstellen
                return Outcome.Fail(Name, () => Format(Strings.Data_Date_OutOfRange, Name));
            }
        }

        public override void Configure(List<DataError> errors)
        {
            if (_date.OffsetDays < -DateTimeVariable.MaxOffsetDays || _date.OffsetDays > DateTimeVariable.MaxOffsetDays)
                errors.Add(new DataError(Name, null, Format(Strings.Data_Date_OffsetInvalid, Name, DateTimeVariable.MaxOffsetDays)));
            base.Configure(errors);
        }
    }

    /// <summary>Fester Wert bzw. verknüpfte Datenquelle (Wert mit Platzhaltern, DA-010, DA-571).</summary>
    private sealed class ConstantNode(ConstantVariable constant, CultureInfo culture) : VariableNode(constant, culture)
    {
        private readonly Template _template = Template.Parse(constant.Value);

        protected override IEnumerable<string> OwnReferences => _template.ReferencedNames;

        protected override Outcome OwnRaw(Evaluation evaluation) => evaluation.Render(_template, Name);

        public override void Configure(List<DataError> errors)
        {
            if (_template.Error is not null)
                errors.Add(new DataError(Name, null, Format(Strings.Data_Item_ContentError, Name, Template.Parse(_template.Source).Error ?? _template.Error)));
            base.Configure(errors);
        }
    }

    /// <summary>Sondervariable (DA-067 … DA-069, DA-258 … DA-279).</summary>
    private sealed class SpecialNode(SpecialVariable special, LabelDataEngine engine, CultureInfo culture) : VariableNode(special, culture)
    {
        private readonly SpecialValue _value = special.Value;

        public override bool Intrinsic => _value is SpecialValue.LabelNumber or SpecialValue.TotalPrinted;

        protected override Outcome OwnRaw(Evaluation evaluation) => Outcome.Of(engine.Special(_value, evaluation.Index, Culture));
    }

    /// <summary>Verweis auf eine globale Variable mit festem Wert (Zähler sind <see cref="CounterNode"/>).</summary>
    private sealed class GlobalValueNode(GlobalVariableReference reference, GlobalVariable? global, bool storeLoaded, CultureInfo culture) : VariableNode(reference, culture)
    {
        private readonly string _globalName = string.IsNullOrWhiteSpace(reference.GlobalName) ? reference.Name ?? "" : reference.GlobalName.Trim();

        protected override Outcome OwnRaw(Evaluation evaluation)
        {
            if (global is null)
                return Outcome.Fail(Name, storeLoaded
                    ? () => Format(DataStrings.Data_Global_Unknown, Name, _globalName)
                    : () => Format(DataStrings.Data_Global_NotLoaded, Name, _globalName));
            return Outcome.Of(GlobalOutput(global, global.Value ?? ""));
        }
    }

    /// <summary>Eine Funktion (DA-321 ff.).</summary>
    private sealed class FunctionNode(DataFunction function, IReadOnlyList<string> references) : Node(function.Name ?? "")
    {
        public DataFunction Function { get; } = function;

        public override IEnumerable<string> References => references;

        public override Outcome Compute(Evaluation evaluation)
        {
            if (!evaluation.Engine._options.ExecuteFunctions) return Outcome.Of("");
            var evaluator = FunctionEvaluators.For(Function.GetType());
            if (evaluator is null) return Outcome.Fail(Name, () => Format(Strings.Data_SourceNotYetSupported, Name, Strings.Data_Kind_Function));
            var context = new FunctionContext(evaluation, Name);
            FunctionResult result;
            try
            {
                result = evaluator.Evaluate(Function, context);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException)
            {
                // Eine Funktion darf den Druck nie mit einer Ausnahme abbrechen; die Meldung ist übersetzt
                result = FunctionResult.Fail(ex.Message);
            }
            if (context.Propagated is { } propagated) return propagated;
            if (result.Error is { } error) return Outcome.Fail(Name, () => Format(DataStrings.Data_Function_Error, Name, error));
            return Outcome.Of(result.Value ?? "");
        }
    }

    /// <summary>Eine Datenquelle, die die Engine noch nicht auswertet (Datenbankfelder bis B9).</summary>
    private sealed class UnsupportedNode(string name, string kind) : Node(name)
    {
        public bool IsDatabaseField { get; } = kind == Strings.Data_Kind_DatabaseField;

        private readonly string _kind = kind;

        public override Outcome Compute(Evaluation evaluation) => Outcome.Fail(Name, () => Format(Strings.Data_SourceNotYetSupported, Name, _kind));
    }

    /// <summary>Präfix, Suffix und Auffüllen einer globalen Variablen (DA-297/298).</summary>
    private static string GlobalOutput(GlobalVariable global, string value)
    {
        if (global.Padding != PaddingMode.None && global.Length is { } length and >= 1 && (global.PadCharacter ?? " ").Length == 1)
            value = VariableRules.Pad(value, length, global.Padding, global.PadCharacter![0]);
        return (global.Prefix ?? "") + value + (global.Suffix ?? "");
    }

    /// <summary>
    /// Eine Auswertung für ein Etikett: Werte werden bei Bedarf berechnet und gemerkt; eine Datenquelle, die sich über
    /// andere selbst braucht, ist ein Kreis (Fehler statt Endlosschleife, DA-572).
    /// </summary>
    private sealed class Evaluation(LabelDataEngine engine, int index, CancellationToken cancellationToken = default, int baseDepth = 0)
    {
        /// <summary>
        /// Größte Tiefe verschachtelter Datenquellen (SEC-031): eine lange Kette f1 → f2 → … brächte sonst den Stapel zum
        /// Überlaufen, was sich nicht abfangen lässt. Zählt auch über Werte anderer Etiketten hinweg.
        /// </summary>
        public const int MaxDepth = 256;

        private readonly Dictionary<string, Outcome> _memo = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _stack = [];

        private int Depth => baseDepth + _stack.Count;

        public LabelDataEngine Engine { get; } = engine;

        public int Index { get; } = index;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        /// <summary>Die Werte als Wörterbuch (berechnet beim Zugriff) für Platzhalter und Formeln.</summary>
        public IReadOnlyDictionary<string, string> Values => _values ??= new LazyValues(this, null);

        private LazyValues? _values;

        public Outcome Get(string name)
        {
            if (_memo.TryGetValue(name, out var known)) return known;
            if (_stack.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                var path = string.Join(" → ", _stack.SkipWhile(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)).Append(name));
                return Outcome.Fail(name, () => Format(DataStrings.Data_Cycle, path));
            }
            // Als Fehler der Datenquelle, mit der die Auswertung begann (dort meldet ihn die Prüfung)
            if (Depth >= MaxDepth) return Outcome.Fail(_stack.Count > 0 ? _stack[0] : name, () => Format(DataStrings.Data_TooDeep, MaxDepth));
            if (!Engine._byName.TryGetValue(name, out var node))
            {
                if (name.StartsWith('#')) return ObjectContent(name[1..]);
                return Outcome.Fail(name, () => Format(Strings.Core_Template_UnknownName, name));
            }
            _stack.Add(name);
            Outcome outcome;
            try
            {
                outcome = node.Compute(this);
            }
            finally
            {
                _stack.RemoveAt(_stack.Count - 1);
            }
            _memo[name] = outcome;
            return outcome;
        }

        /// <summary>Wert einer Datenquelle bei einem anderen Etikett (Rücksetzen bei Änderung).</summary>
        public string? ValueAt(string name, int index) => index == Index ? Get(name).Value : new Evaluation(Engine, index, CancellationToken, Depth + 1).Get(name).Value;

        /// <summary>Setzt einen Inhalt ein (feste Texte mit Sonderzeichen-Syntax).</summary>
        public Outcome Render(Template template, string owner)
        {
            if (template.Error is { } error) return Outcome.Fail(owner, () => Template.Parse(template.Source).Error ?? error);
            var sb = new StringBuilder();
            foreach (var part in template.Parts)
            {
                if (!part.IsPlaceholder)
                {
                    sb.Append(SpecialCharacters.Decode(part.Text));
                    continue;
                }
                var value = Get(part.Text);
                if (!value.Ok)
                {
                    if (Engine._options.IgnoreMissingVariables && !Engine._byName.ContainsKey(part.Text)) continue;
                    return value;
                }
                sb.Append(value.Value);
            }
            return Outcome.Of(sb.ToString());
        }

        /// <summary>Der aufgelöste Inhalt eines Objekts („Mit Objekt verknüpfen“).</summary>
        public Outcome ObjectContent(string id)
        {
            string key = "#" + id;
            if (_memo.TryGetValue(key, out var known)) return known;
            if (!Engine._itemContents.TryGetValue(id, out var template))
                return Outcome.Fail(key, () => Format(DataStrings.Data_Function_ObjectUnknown, id));
            if (_stack.Contains(key, StringComparer.Ordinal))
            {
                var path = string.Join(" → ", _stack.SkipWhile(n => n != key).Append(key));
                return Outcome.Fail(key, () => Format(DataStrings.Data_Cycle, path));
            }
            _stack.Add(key);
            Outcome outcome;
            try
            {
                outcome = Render(template, key);
            }
            finally
            {
                _stack.RemoveAt(_stack.Count - 1);
            }
            _memo[key] = outcome;
            return outcome;
        }
    }

    /// <summary>Wörterbuch der Werte, das beim Zugriff berechnet (für Formeln und <see cref="Template.Render"/>).</summary>
    private sealed class LazyValues(Evaluation evaluation, Action<Outcome>? failed) : IReadOnlyDictionary<string, string>
    {
        public string this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

        public IEnumerable<string> Keys => this.Select(p => p.Key);

        public IEnumerable<string> Values => this.Select(p => p.Value);

        public int Count => evaluation.Engine._byName.Count;

        public bool ContainsKey(string key) => TryGetValue(key, out _);

        public bool TryGetValue(string key, out string value)
        {
            if (key == FormulaEngine.JobTimeKey)
            {
                value = evaluation.Engine.JobTime.ToString("o", CultureInfo.InvariantCulture);
                return true;
            }
            var outcome = evaluation.Get(key);
            value = outcome.Value ?? "";
            if (!outcome.Ok) failed?.Invoke(outcome);
            return outcome.Ok;
        }

        // Nur die schon berechneten Werte: ein Durchlauf darf nicht alles auswerten
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => Enumerable.Empty<KeyValuePair<string, string>>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Was eine Funktion bei der Auswertung bekommt.</summary>
    private sealed class FunctionContext(Evaluation evaluation, string owner) : IFunctionContext
    {
        /// <summary>Ein Fehler einer verwendeten Datenquelle (wird unverändert weitergegeben).</summary>
        public Outcome? Propagated { get; private set; }

        public FunctionResult Render(string? input)
        {
            var outcome = evaluation.Render(Template.Parse(input ?? ""), owner);
            if (outcome.Ok) return FunctionResult.Ok(outcome.Value!);
            // Fehler einer anderen Datenquelle bleiben deren Fehler
            if (!string.Equals(outcome.Origin, owner, StringComparison.OrdinalIgnoreCase)) Propagated ??= outcome;
            return FunctionResult.Fail(outcome.Error!());
        }

        // Fehler einer Datenquelle, die eine Formel liest, bleiben deren Fehler
        public IReadOnlyDictionary<string, string> Values => new LazyValues(evaluation, outcome =>
        {
            if (!string.Equals(outcome.Origin, owner, StringComparison.OrdinalIgnoreCase)) Propagated ??= outcome;
        });

        public CultureInfo Culture => evaluation.Engine._culture;

        public DateTimeOffset JobTime => evaluation.Engine.JobTime;

        public DataEngineOptions Options => evaluation.Engine._options;

        public string? LabelDirectory => evaluation.Engine._context.LabelFilePath is { } path ? Path.GetDirectoryName(Path.GetFullPath(path)) : null;

        public byte[] ReadFile(string path) => evaluation.Engine._context.ReadFile?.Invoke(path) ?? BasicFunctions.ReadLimited(path);

        public FunctionResult ObjectContent(string objectId)
        {
            var outcome = evaluation.ObjectContent(objectId);
            if (outcome.Ok) return FunctionResult.Ok(outcome.Value!);
            if (outcome.Origin is { } origin && !origin.StartsWith('#')) Propagated ??= outcome;
            return FunctionResult.Fail(outcome.Error!());
        }

        public CancellationToken CancellationToken => evaluation.CancellationToken;
    }
}
