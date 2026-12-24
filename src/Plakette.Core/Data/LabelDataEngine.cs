// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Core.Data;

/// <summary>Die Werte aller Variablen für ein Etikett eines Auftrags (Name → Wert, ohne Groß-/Kleinschreibung).</summary>
public sealed class ResolvedLabel
{
    private static readonly IReadOnlyDictionary<string, PrinterField> s_noFields = new Dictionary<string, PrinterField>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Werte übernehmen (Schlüssel ohne Groß-/Kleinschreibung).</summary>
    public ResolvedLabel(IReadOnlyDictionary<string, string> values) : this(values, null, 1)
    {
    }

    /// <summary>Werte und Druckerwerte übernehmen.</summary>
    /// <param name="values">Name → Wert.</param>
    /// <param name="printerFields">Name → Wert, den der Drucker bildet (Druckerzähler, Druckeruhr); null = keine.</param>
    /// <param name="replicates">Etiketten je Wert der Druckerzähler (Wiederholung, ZPL <c>^PQ</c> r).</param>
    public ResolvedLabel(IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, PrinterField>? printerFields, int replicates)
    {
        ArgumentNullException.ThrowIfNull(values);
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values) copy[name] = value;
        Values = copy;
        PrinterFields = printerFields is null || printerFields.Count == 0 ? s_noFields : new Dictionary<string, PrinterField>(printerFields, StringComparer.OrdinalIgnoreCase);
        Replicates = Math.Max(1, replicates);
    }

    /// <summary>Ohne Variablen.</summary>
    public static ResolvedLabel Empty { get; } = new(new Dictionary<string, string>());

    /// <summary>Name → Wert; damit werden die Inhalte gerendert (<see cref="Template.Render"/>).</summary>
    public IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>Werte, die der Drucker selbst bildet (Druckerzähler, Druckeruhr); der Wert in <see cref="Values"/> ist der des ersten Etiketts.</summary>
    public IReadOnlyDictionary<string, PrinterField> PrinterFields { get; }

    /// <summary>Wie viele Etiketten nacheinander denselben Wert der Druckerzähler haben (Wiederholung).</summary>
    public int Replicates { get; }
}

/// <summary>Ein Fehler in den Daten eines Auftrags, z. B. eine leere Pflichteingabe.</summary>
/// <param name="VariableName">Die betroffene Variable bzw. Datenquelle (für die Karte im Druckdialog); null bei einem Fehler im Inhalt eines Objekts.</param>
/// <param name="ItemId">Das betroffene Objekt (<see cref="LabelItem.Id"/>); null bei einem Fehler einer Eingabe.</param>
/// <param name="Message">Meldung in der Sprache der Oberfläche.</param>
public sealed record DataError(string? VariableName, string? ItemId, string Message);

/// <summary>Was nach einem Auftrag gemerkt wird: dynamische Werte des Etiketts und neue Stände globaler Variablen.</summary>
/// <param name="Remembered">Name → gemerkter Wert (Variablen mit <see cref="Variable.RememberLastValue"/>).</param>
/// <param name="Globals">Name der globalen Variablen → neuer Stand (Zähler).</param>
public sealed record DataJobResult(IReadOnlyDictionary<string, RememberedValue> Remembered, IReadOnlyDictionary<string, GlobalVariable> Globals);

/// <summary>
/// Berechnet die Werte je Etikett eines Auftrags (Spezifikation 0.2 §4.5): Variablen aller Arten, Funktionen und
/// Sondervariablen als Abhängigkeitsgraph mit Bedarfsauswertung je Etikett (Kapitel 14 DA-570 … DA-576, DA-690 …
/// DA-693). Datum/Uhrzeit gelten zum <b>einen</b> Zeitpunkt des Auftragsbeginns (aus der eingespeisten Uhr).
/// </summary>
/// <remarks>
/// Der Konstruktor hält Variablen, Funktionen und Inhalte als Kopie fest; spätere Änderungen am Dokument wirken nicht
/// mehr auf den Auftrag. Kultur der Ausgaben: die der Variablen, sonst die des <see cref="DataContext"/>, sonst
/// <see cref="CultureInfo.CurrentCulture"/> beim Anlegen. Die Meldungen von <see cref="Validate()"/> entstehen erst beim
/// Prüfen, in der dann gültigen Sprache der Oberfläche. <see cref="Resolve"/> wirft nicht wegen fehlerhafter Daten: Ein
/// Wert, der sich nicht berechnen lässt (Zählerüberlauf, ungültiges Datumsformat, Kreis …), fehlt in
/// <see cref="ResolvedLabel.Values"/>, sodass <see cref="Template.Render"/> den Platzhalter als Fehler meldet; den Grund
/// nennt <see cref="Validate()"/>. Ein Objekt der Engine darf von mehreren Threads benutzt werden (eine Sperre).
/// </remarks>
public sealed partial class LabelDataEngine
{
    /// <summary>So viele Etiketten prüft <see cref="Validate()"/> ohne Anzahl bei Zählern, die schrittweise zählen.</summary>
    private const int ValidateWithoutCountLabels = 1000;

    /// <summary>Höchstens so viele Etiketten prüft <see cref="Validate(int)"/> einzeln (Funktionen und schrittweise Zähler).</summary>
    private const int MaxCheckedLabels = 1_000_000;

    private readonly object _sync = new();
    private readonly List<Node> _nodes = [];
    private readonly Dictionary<string, Node> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ContentEntry> _contents = [];
    private readonly Dictionary<string, Template> _itemContents = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<string>> _printerErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PrinterField> _printerFields = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _dependent = new(StringComparer.OrdinalIgnoreCase);
    private readonly DataContext _context;
    private readonly DataEngineOptions _options;
    private readonly CultureInfo _culture;
    private readonly int _cutCount;
    private readonly int _batchCount;
    private readonly string _labelName;
    private readonly int _labelRevision;
    private readonly int _dpi;
    private int _replicates = 1;

    /// <summary>
    /// Bereitet einen Auftrag vor. Die Uhr wird hier einmal gelesen; alle Etiketten verwenden diesen Zeitpunkt.
    /// </summary>
    /// <param name="document">Das Etikett mit seinen Variablen.</param>
    /// <param name="promptValues">Eingaben (Name → Wert) aus dem Druckdialog bzw. <c>--var</c>.</param>
    /// <param name="counterStarts">Abgefragte Startwerte der Zähler mit <see cref="CounterVariable.PromptForStart"/>.</param>
    /// <param name="clock">Die Uhr für Datum/Uhrzeit.</param>
    public LabelDataEngine(LabelDocument document, IReadOnlyDictionary<string, string> promptValues,
        IReadOnlyDictionary<string, long> counterStarts, IClock clock)
        : this(document, promptValues, counterStarts, clock, (DataContext?)null)
    {
    }

    /// <summary>Wie der einfache Konstruktor, mit Umgebung des Auftrags (Sondervariablen, globale Variablen, gemerkte Werte, Schalter).</summary>
    /// <param name="document">Das Etikett mit seinen Variablen.</param>
    /// <param name="promptValues">Eingaben (Name → Wert); bei Zählern mit abgefragtem Start, die über Text zählen, auch deren Startwert.</param>
    /// <param name="counterStarts">Abgefragte Startwerte numerischer Zähler.</param>
    /// <param name="clock">Die Uhr für Datum/Uhrzeit.</param>
    /// <param name="context">Umgebung des Auftrags; null = <see cref="DataContext.Empty"/>.</param>
    public LabelDataEngine(LabelDocument document, IReadOnlyDictionary<string, string> promptValues,
        IReadOnlyDictionary<string, long> counterStarts, IClock clock, DataContext? context)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(promptValues);
        ArgumentNullException.ThrowIfNull(counterStarts);
        ArgumentNullException.ThrowIfNull(clock);

        // Die Uhr genau einmal lesen: ein Zeitpunkt für alle Etiketten des Auftrags
        JobTime = clock.Now;
        _context = context ?? DataContext.Empty;
        _options = _context.Options ?? DataEngineOptions.Default;
        _culture = _context.Culture ?? CultureInfo.CurrentCulture;
        var label = document.PrimaryLabel;
        var setup = label.Setup ?? new LabelSetup();
        _dpi = setup.Dpi;
        _cutCount = setup.Cutter is { Mode: CutMode.EveryN } cutter ? Math.Max(1, cutter.Count) : _context.Quantity;
        _batchCount = setup.Print?.Batch is { Mode: BatchMode.FixedCount } batch ? Math.Max(1, batch.Count) : _context.Quantity;
        _labelName = label.Name ?? "";
        _labelRevision = label.Revision;

        foreach (var original in document.Variables ?? [])
        {
            if (original is null) continue;
            var variable = Copy(original);
            _nodes.Add(CreateVariableNode(variable, promptValues, counterStarts));
        }

        // Alle Namen kennen, bevor Formeln geprüft werden
        var known = new List<string>(_nodes.Select(n => n.Name));
        known.AddRange((label.Functions ?? []).Where(f => f is not null).Select(f => f.Name ?? ""));
        known.AddRange(DatabaseFieldNames(label));
        foreach (var original in label.Functions ?? [])
        {
            if (original is null) continue;
            var function = Copy(original);
            _nodes.Add(new FunctionNode(function, FunctionReferences(function, known)));
        }
        AddDatabaseSources(label);
        foreach (var node in _nodes) _byName.TryAdd(node.Name, node);

        CollectContents(label, known);
        foreach (var content in _contents)
            foreach (var name in content.Names) MarkUsed(name);
        foreach (var counter in _nodes.OfType<CounterNode>())
            if (!Counts(counter)) counter.Rest();

        DecidePrinterResources();
        DependsOnIndex = _contents.Any(c => c.Names.Any(n => IsDependent(n) && !InPrinter(n)));
        _replicates = Math.Max(1, _replicates);
    }

    /// <summary>
    /// Eine Engine für einen Druckauftrag: Eingaben, Startwerte, Umgebung (<see cref="PrintJob.Data"/>) und Datenbanken
    /// (<see cref="PrintJob.Databases"/>, B9) des Auftrags,
    /// Menge und Kopien aus dem Auftrag.
    /// </summary>
    public static LabelDataEngine ForJob(PrintJob job, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(job);
        var context = (job.Data ?? DataContext.Empty) with { Quantity = job.Quantity, Copies = job.Copies, Databases = job.Databases ?? job.Data?.Databases };
        return new LabelDataEngine(job.Document, job.PromptValues, job.CounterStarts, clock, context);
    }

    /// <summary>Zeitpunkt des Auftrags (einmal aus der Uhr gelesen).</summary>
    public DateTimeOffset JobTime { get; }

    /// <summary>Die Umgebung des Auftrags.</summary>
    public DataContext Context => _context;

    /// <summary>
    /// Hängt ein Wert vom Etikettenindex ab (ein verwendeter Zähler, die Etikett-Nr., eine Funktion davon)? Dann braucht
    /// jedes Etikett einen eigenen ZPL-Block. Druckerzähler zählen im Drucker und zählen hier nicht.
    /// </summary>
    public bool DependsOnIndex { get; }

    /// <summary>
    /// Alle Fehler des Auftrags: Einstellungen und Werte der Variablen (Pflicht, Bereich, Länge, Zeichensatz, Datentyp,
    /// Auswahlliste), ungültige oder doppelte Namen, Zählerüberlauf und Grenzen, Fehler verwendeter Funktionen, Kreise,
    /// Druckerzähler/-uhr, die nicht möglich sind, Platzhalter mit unbekanntem Namen oder Syntaxfehler. Leer = druckbar.
    /// </summary>
    /// <remarks>
    /// Ohne bekannte Anzahl der Etiketten gilt ein Zähler in geschlossener Form als übergelaufen, wenn er bei irgendeinem
    /// Index 0 … <see cref="int.MaxValue"/> den Bereich von <see cref="long"/> verlässt; schrittweise zählende Zähler und
    /// Funktionen werden für die ersten 1000 Etiketten geprüft. Wer die Anzahl kennt (Druckdienst, Befehlszeile), prüft
    /// genauer mit <see cref="Validate(int)"/>. Reihenfolge: Variablen in Dokumentreihenfolge, Funktionen, danach die
    /// Objekte. Die Meldungen kommen in der Sprache der Oberfläche beim Aufruf.
    /// </remarks>
    public IReadOnlyList<DataError> Validate()
    {
        lock (_sync) return ValidateCore((Int128)int.MaxValue + 1, ValidateWithoutCountLabels);
    }

    /// <summary>
    /// Wie <see cref="Validate()"/>, prüft aber genau die Etiketten 0 … <paramref name="labelCount"/> − 1. Leer = alle
    /// Etiketten des Auftrags sind druckbar.
    /// </summary>
    /// <param name="labelCount">Anzahl der Etiketten im Auftrag (≥ 0).</param>
    public IReadOnlyList<DataError> Validate(int labelCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(labelCount);
        lock (_sync) return ValidateCore(labelCount, Math.Min(labelCount, MaxCheckedLabels));
    }

    /// <summary>Die Werte für Etikett <paramref name="index"/> (0-basiert im Auftrag).</summary>
    /// <remarks>
    /// Enthält jede Variable und jede verwendete Funktion; bei doppelten Namen gilt die erste. Eingaben werden nicht
    /// geprüft (dafür <see cref="Validate()"/>), damit eine Vorschau auch mit unvollständigen Eingaben möglich ist. Ein Wert,
    /// der sich nicht berechnen lässt, fehlt.
    /// </remarks>
    public ResolvedLabel Resolve(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        lock (_sync)
        {
            var evaluation = new Evaluation(this, index);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in _nodes)
            {
                if (values.ContainsKey(node.Name) || !ReferenceEquals(_byName.GetValueOrDefault(node.Name), node)) continue;
                if (!node.AlwaysResolve && !_used.Contains(node.Name)) continue;
                var outcome = evaluation.Get(node.Name);
                if (outcome.Ok) values[node.Name] = outcome.Value!;
            }
            return new ResolvedLabel(values, _printerFields, _replicates);
        }
    }

    /// <summary>
    /// Wert einer einzelnen Datenquelle (auch einer unbenutzten Funktion) für Etikett <paramref name="index"/>, z. B. für
    /// die Vorschau in der Datenquellen-Ansicht; null mit Fehler in <paramref name="error"/>, wenn er sich nicht berechnen lässt.
    /// </summary>
    public string? Preview(string name, int index, out string? error)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        lock (_sync)
        {
            var outcome = new Evaluation(this, index).Get(name);
            error = outcome.Error?.Invoke();
            return outcome.Value;
        }
    }

    /// <summary>
    /// Was nach einem gedruckten Auftrag mit <paramref name="labelCount"/> Etiketten gemerkt wird: der letzte Wert der
    /// Eingaben und der nächste Wert der Zähler mit <see cref="Variable.RememberLastValue"/> (dynamischer Wert, DA-254,
    /// mit Stand der Wiederholung und Zeitpunkt für das Rücksetzen mit Datum/Uhrzeit), dazu die neuen Stände der
    /// verwendeten globalen Zähler (IC-507).
    /// </summary>
    public DataJobResult Finish(int labelCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(labelCount);
        lock (_sync)
        {
            var remembered = new Dictionary<string, RememberedValue>(StringComparer.OrdinalIgnoreCase);
            var globals = new Dictionary<string, GlobalVariable>(StringComparer.OrdinalIgnoreCase);
            var evaluation = new Evaluation(this, labelCount);
            foreach (var node in _nodes)
            {
                if (!ReferenceEquals(_byName.GetValueOrDefault(node.Name), node)) continue;
                switch (node)
                {
                    case PromptNode prompt when prompt.Variable.RememberLastValue:
                        remembered[prompt.Name] = new RememberedValue(prompt.Input, 0, JobTime);
                        break;
                    // Ein Zähler, der nicht auf dem Etikett steht, hat keine Nummer vergeben
                    case CounterNode counter when Counts(counter):
                        var next = counter.ValueAt(evaluation, labelCount);
                        // Auch am Ende merken: Sonst vergäbe der nächste Auftrag die Nummern dieses noch einmal
                        if (next.Text is null) break;
                        if (counter.Variable is CounterVariable { RememberLastValue: true })
                            remembered[counter.Name] = new RememberedValue(next.Text, next.Repeat, JobTime, counter.SourceAt(evaluation, labelCount - 1));
                        if (counter.Variable is GlobalVariableReference reference && GlobalOf(reference) is { } global)
                        {
                            var updated = global.Clone();
                            updated.Value = next.Text;
                            updated.RepeatState = CounterValue.Stored(next.Repeat);
                            updated.LastTime = JobTime;
                            globals[updated.Name] = updated;
                        }
                        break;
                }
            }
            return new DataJobResult(remembered, globals);
        }
    }

    /// <summary>
    /// Zählerwert als Text: ohne Gruppierung, mit <paramref name="digits"/> &gt; 0 links mit '0' aufgefüllt, ein
    /// Minuszeichen steht vor den Nullen.
    /// </summary>
    /// <remarks>
    /// <paramref name="digits"/> zählt nur die Ziffern, nicht das Minuszeichen: −5 mit 3 Stellen → „-005“.
    /// <paramref name="digits"/> ≤ 0 heißt ohne Auffüllung.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="digits"/> ist größer als <see cref="CounterVariable.MaxDigits"/>.</exception>
    public static string FormatCounter(long value, int digits)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(digits, CounterVariable.MaxDigits);
        return digits > 0
            ? value.ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
            : value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Die Variablen, die beim Druck abgefragt werden, in Abfragereihenfolge (DA-059, DA-240): Eingaben mit
    /// <see cref="PromptVariable.AskAtPrint"/> und Zähler mit <see cref="CounterVariable.PromptForStart"/>, sortiert nach
    /// <see cref="PromptVariable.PromptOrder"/> (ohne Angabe in der Reihenfolge der Liste dahinter); bei doppelten Namen die erste.
    /// </summary>
    public static IReadOnlyList<Variable> PromptedVariables(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(Variable Variable, int Order, int Index)>();
        int index = 0;
        foreach (var variable in document.Variables ?? [])
        {
            index++;
            if (variable is null || !seen.Add(variable.Name ?? "")) continue;
            // Ausgeschaltete und verknüpfte Variablen werden nicht abgefragt (DA-239)
            if (!variable.Enabled || variable.ValueFrom is not null) continue;
            switch (variable)
            {
                case PromptVariable { AskAtPrint: true } prompt:
                    list.Add((prompt, prompt.PromptOrder ?? int.MaxValue, index));
                    break;
                case CounterVariable { PromptForStart: true } counter:
                    list.Add((counter, int.MaxValue, index));
                    break;
            }
        }
        return list.OrderBy(e => e.Order).ThenBy(e => e.Index).Select(e => e.Variable).ToList();
    }

    /// <summary>Anfangswert einer Abfrage: der gemerkte Wert (dynamischer Wert), sonst der Standardwert.</summary>
    public static string InitialValue(PromptVariable prompt, IReadOnlyDictionary<string, RememberedValue>? remembered)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (prompt.RememberLastValue && remembered is not null && remembered.TryGetValue(prompt.Name ?? "", out var value)) return value.Value;
        return prompt.DefaultValue ?? "";
    }

    /// <summary>
    /// Die nächste Nummer eines Zählers ohne Eingabe: der gemerkte Stand, solange ihn Datum bzw. Uhrzeit nicht zurücksetzen, sonst der
    /// eingestellte Startwert.
    /// </summary>
    public static string InitialValue(CounterVariable counter, IReadOnlyDictionary<string, RememberedValue>? remembered, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(counter);
        if (Last(counter, remembered, now) is not { } last) return Configured(counter);
        var spec = Spec(counter, last.Value, last.Repeat);
        if (last.Repeat < spec.Each) return last.Value;
        // Verbraucht: der nächste, nach dem Neubeginn der erste. Am Ende des Zählers der Wert hinter der Grenze (unter null gibt es keinen)
        var next = new CounterRun(spec).At(0, _ => null);
        return next.Ok ? next.Text! : next.Beyond ?? (counter.Mode == CounterMode.Numeric ? last.Value : "");
    }

    /// <summary>Ist <paramref name="name"/> ein Zähler des Etiketts (kein globaler)?</summary>
    internal bool IsCounter(string name) => _byName.GetValueOrDefault(name) is CounterNode { Variable: CounterVariable };

    /// <summary>Steht der Zähler <paramref name="name"/> (kein globaler) auf dem Etikett, vergibt ein Druck also Nummern?</summary>
    internal bool Counts(string name) => _byName.GetValueOrDefault(name) is CounterNode { Variable: CounterVariable } node && Counts(node);

    /// <summary>Die gemerkten Zähler, die auf dem Etikett stehen.</summary>
    internal IReadOnlyList<CounterVariable> RememberedCounters() =>
        [.. _byName.Values.OfType<CounterNode>().Where(Counts).Select(n => n.Variable).OfType<CounterVariable>().Where(c => c.RememberLastValue)];

    private bool Counts(CounterNode node) => node.Variable is { Enabled: true, ValueFrom: null } && _used.Contains(node.Name);

    /// <summary>Die erste Nummer des Zählers in diesem Auftrag; null = keine.</summary>
    internal string? FirstNumber(string name)
    {
        lock (_sync) return _byName.GetValueOrDefault(name) is CounterNode node && node.ValueAt(new Evaluation(this, 0), 0) is { Ok: true } first ? first.Text : null;
    }

    /// <summary>
    /// Der Stand <paramref name="after"/> dieses Auftrags, der die Nummern des vorigen noch einmal gedruckt hat (Etikettenpaar mit einer
    /// eingegebenen Nummer): Reicht eine Nummer für mehrere Etiketten und ist sie in beiden Ständen angebrochen, zählen die Etiketten beider.
    /// </summary>
    internal RememberedValue Together(string name, RememberedValue before, RememberedValue after)
    {
        if (_byName.GetValueOrDefault(name) is not CounterNode { Variable: CounterVariable } node || before.Value != after.Value) return after;
        var spec = node.Run.Spec;
        if (before.Repeat >= spec.Each || after.Repeat >= spec.Each) return after;
        var run = new CounterRun(spec with { Initial = after.Value, InitialRepeat = before.Repeat + after.Repeat });
        return run.At(0, _ => null) is { Text: { } text } next ? after with { Value = text, Repeat = next.Repeat } : after;
    }

    /// <summary>Liegt der Stand <paramref name="value"/> des Zählers in Zählrichtung vor dem Stand <paramref name="other"/>?</summary>
    internal static bool IsBehind(CounterVariable counter, RememberedValue value, RememberedValue other)
    {
        ArgumentNullException.ThrowIfNull(counter);
        return IsBehind(new CounterRun(Spec(counter, value.Value, value.Repeat)), value.Value, value.Repeat, other.Value, other.Repeat);
    }

    private static bool IsBehind(CounterRun run, string value, int repeat, string other, int otherRepeat) =>
        run.Compare(value, other) is { } order && (order == 0 ? repeat < otherRepeat : order < 0 == run.Spec.Step > 0);

    /// <summary>
    /// Liegt der gemerkte Stand <paramref name="before"/> schon hinter dem Stand <paramref name="after"/> dieses Auftrags, waren seine
    /// Nummern also ein Nachdruck? Nein, wenn der Zähler im Auftrag neu begonnen hat. Setzen Datum bzw. Uhrzeit ihn seither zurück, sagt
    /// der Stand es nicht: Dann gilt <paramref name="repeats"/> (der Auftrag wiederholt sicher den letzten Druck).
    /// </summary>
    internal bool IsReprint(string name, RememberedValue before, RememberedValue after, bool repeats)
    {
        if (_byName.GetValueOrDefault(name) is not CounterNode { Variable: CounterVariable counter } node) return false;
        if (IsReset(counter, before, JobTime)) return repeats;
        var spec = node.Run.Spec;
        // War der gemerkte Wert der letzte vor dem Neubeginn, ginge es ohne Eingabe mit dem ersten weiter
        if (before.Repeat >= spec.Each && new CounterRun(spec with { Initial = before.Value, InitialRepeat = before.Repeat }).At(0, _ => null) is { Ok: true } next)
            before = before with { Value = next.Text!, Repeat = next.Repeat };
        return IsBehind(node.Run, after.Value, after.Repeat, before.Value, before.Repeat) && !IsBehind(node.Run, after.Value, after.Repeat, spec.Initial, spec.InitialRepeat);
    }

    /// <summary>Der gemerkte Stand eines Zählers, solange er gilt; null = keiner.</summary>
    private static RememberedValue? Last(CounterVariable counter, IReadOnlyDictionary<string, RememberedValue>? remembered, DateTimeOffset now) =>
        counter.RememberLastValue && remembered is not null && TryGet(remembered, counter.Name ?? "", out var last) && !IsReset(counter, last, now) ? last : null;

    private static bool IsReset(CounterVariable counter, RememberedValue last, DateTimeOffset now) =>
        counter.DateReset is { } reset && last.ResetTime is { } time && DateResets.Crossed(reset, time, now);

    /// <summary>Der eingestellte Startwert.</summary>
    private static string Configured(CounterVariable counter) =>
        counter.Mode == CounterMode.Numeric || string.IsNullOrEmpty(counter.StartText) ? counter.Start.ToString(CultureInfo.InvariantCulture) : counter.StartText;

    // ================= Aufbau =================

    /// <summary>Tiefe Kopie über das Dateiformat; gelingt sie nicht (Werte aus Code außerhalb des Formats), das Original.</summary>
    private static T Copy<T>(T value) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, LabelFile.JsonOptions), LabelFile.JsonOptions) ?? value;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return value;
        }
    }

    private Node CreateVariableNode(Variable variable, IReadOnlyDictionary<string, string> promptValues, IReadOnlyDictionary<string, long> counterStarts)
    {
        string name = variable.Name ?? "";
        switch (variable)
        {
            case PromptVariable prompt:
            {
                string input = TryGet(promptValues, name, out var given) && given is not null ? given : InitialValue(prompt, _context.Remembered);
                return new PromptNode(prompt, input, _culture, JobTime, _options);
            }
            case CounterVariable counter:
                return CreateCounter(counter, promptValues, counterStarts);
            case DateTimeVariable date:
                return new DateNode(date, JobTime, _culture);
            case ConstantVariable constant:
                return new ConstantNode(constant, _culture);
            case SpecialVariable special:
                return new SpecialNode(special, this, _culture);
            case GlobalVariableReference reference:
            {
                var global = GlobalOf(reference);
                if (global is { Kind: GlobalVariableKind.Counter }) return CreateGlobalCounter(reference, global);
                return new GlobalValueNode(reference, global, _context.Globals is not null, _culture);
            }
            default:
                return new UnsupportedNode(name, Strings.Data_Kind_Global);
        }
    }

    private GlobalVariable? GlobalOf(GlobalVariableReference reference)
    {
        string key = string.IsNullOrWhiteSpace(reference.GlobalName) ? reference.Name ?? "" : reference.GlobalName.Trim();
        return _context.Globals is { } globals && TryGet(globals, key, out var global) ? global : null;
    }

    private CounterNode CreateCounter(CounterVariable counter, IReadOnlyDictionary<string, string> promptValues, IReadOnlyDictionary<string, long> counterStarts)
    {
        string name = counter.Name ?? "";
        string initial = Configured(counter);
        int initialRepeat = 0;
        string? lastSource = null;
        string? unreadable = null;
        if (counter.PromptForStart && TryGet(counterStarts, name, out var asked)) initial = asked.ToString(CultureInfo.InvariantCulture);
        else if (counter.PromptForStart && TryGet(promptValues, name, out var typed) && !string.IsNullOrWhiteSpace(typed)) initial = typed.Trim();
        else if (Last(counter, _context.Remembered, JobTime) is { } last)
        {
            initial = last.Value;
            initialRepeat = last.Repeat;
            lastSource = last.ResetSource;
        }
        if (_context.UnreadableCounters.Contains(name, StringComparer.OrdinalIgnoreCase) && !Given(counter, promptValues, counterStarts))
            unreadable = _context.LabelFilePath is { } path ? DynamicValues.FileOf(path) : "";
        // Stellenzahl außerhalb 0 … MaxDigits wie beim Laden begrenzen (LabelValidator.Normalize); den Fehler meldet Validate
        return new CounterNode(counter, Spec(counter, initial, initialRepeat) with { Unreadable = unreadable, LastSource = lastSource }, Math.Clamp(counter.Digits, 0, CounterVariable.MaxDigits), counter.RepeatEach >= 1, _culture);
    }

    /// <summary>Hat der Auftrag einen eingegebenen Startwert für den Zähler?</summary>
    private static bool Given(CounterVariable counter, IReadOnlyDictionary<string, string> promptValues, IReadOnlyDictionary<string, long> counterStarts) =>
        counter.PromptForStart && (TryGet(counterStarts, counter.Name ?? "", out _) || (TryGet(promptValues, counter.Name ?? "", out var typed) && !string.IsNullOrWhiteSpace(typed)));

    /// <summary>Wie der Zähler zählt, ab <paramref name="initial"/>.</summary>
    private static CounterSpec Spec(CounterVariable counter, string initial, int repeat) => new()
    {
        Name = counter.Name ?? "",
        Mode = counter.Mode,
        Initial = initial,
        Restart = Configured(counter),
        Step = counter.Step,
        RepeatEach = counter.RepeatEach,
        InitialRepeat = repeat,
        Minimum = NullIfBlank(counter.Minimum),
        Maximum = NullIfBlank(counter.Maximum),
        Rollover = counter.RolloverAtLimits,
        ResetOnChangeOf = NullIfBlank(counter.ResetOnChangeOf),
        Alphabet = counter.Mode == CounterMode.CharacterSet ? CharacterSets.Alphabet(counter.Allowed, counter.CustomCharacters) : null,
        FixedWidth = counter.FixedLength && counter.MaxLength is { } width and >= 1 ? width : null,
    };

    private CounterNode CreateGlobalCounter(GlobalVariableReference reference, GlobalVariable global)
    {
        string restart = global.ResetValue ?? global.Minimum ?? (global.Mode == CounterMode.CharacterSet && CharacterSets.Alphabet(global.Allowed, global.CustomCharacters) is { } a ? a[0].ToString() : "1");
        bool reset = global.DateReset is { } dateReset && global.LastTime is { } last && DateResets.Crossed(dateReset, last, JobTime);
        var spec = new CounterSpec
        {
            Name = reference.Name ?? "",
            Mode = global.Mode,
            Initial = reset || string.IsNullOrWhiteSpace(global.Value) ? restart : global.Value.Trim(),
            Restart = restart,
            Step = global.Step == 0 ? 1 : global.Step,
            RepeatEach = Math.Max(1, global.RepeatEach),
            InitialRepeat = reset ? 0 : CounterValue.Read(global.RepeatState),
            Minimum = NullIfBlank(global.Minimum),
            Maximum = NullIfBlank(global.Maximum),
            Rollover = global.RolloverAtLimits,
            Alphabet = global.Mode == CounterMode.CharacterSet ? CharacterSets.Alphabet(global.Allowed, global.CustomCharacters) : null,
            FixedWidth = global.FixedLength && global.Length is { } width and >= 1 ? width : null,
        };
        return new CounterNode(reference, spec, 0, true, _culture, global);
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Die Datenquellen, die eine Funktion liest: Platzhalter der Eingänge, Namen der Formel, Inhalt des verknüpften Objekts.</summary>
    private static List<string> FunctionReferences(DataFunction function, IReadOnlyCollection<string> known)
    {
        var names = new List<string>();
        foreach (var input in LabelValidator.FunctionInputs(function))
            foreach (var name in Template.Parse(input).ReferencedNames)
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        if (function is FormulaFunction formula && FormulaEngines.Current?.Check(formula.Expression ?? "", known) is { } check)
            foreach (var name in check.ReferencedNames)
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        if (function is ObjectLinkFunction link && !string.IsNullOrEmpty(link.ObjectId)) names.Add("#" + link.ObjectId);
        if (function is HibcFunction { PrimaryFunction: { } primary }) names.Add(primary);
        return names;
    }

    /// <summary>Die Namen der Datenbankfelder (<c>Datenbank.Feld</c>).</summary>
    private static IEnumerable<string> DatabaseFieldNames(LabelDefinition label)
    {
        foreach (var database in label.Databases ?? [])
        {
            if (database is null) continue;
            foreach (var field in (database.Tables ?? []).Where(t => t is not null).SelectMany(t => t.Fields ?? []))
                if (field is not null) yield return (database.Name ?? "") + "." + (field.Name ?? "");
        }
    }

    // Datenbankfelder (B9): AddDatabaseSources in Data/Databases/LabelDataEngine.Databases.cs

    /// <summary>Inhalte aller Objekte der Hauptseite (auch in Gruppen), Bedingungen von Objekten und Ebenen, Formeln der Bedingungen.</summary>
    private void CollectContents(LabelDefinition label, IReadOnlyCollection<string> known)
    {
        // B10: alle Seiten (Rückseite, Kopf, Fuß) werden gedruckt; Schneid- und Stapelvariablen gelten als verwendet
        foreach (var page in (label.Pages ?? []).Where(p => p is not null))
            CollectPage(page, known);
        var setup = label.Setup;
        if (setup?.Cutter is { } cutter) CollectJobSetting(cutter.VariableName, cutter.Condition, known);
        if (setup?.Print?.Batch is { } batch) CollectJobSetting(batch.VariableName, batch.Condition, known);
    }

    /// <summary>B10: Variable bzw. Bedingung des Schneidwerks oder Stapels als verwendeter Inhalt.</summary>
    private void CollectJobSetting(string? variableName, LabelCondition? condition, IReadOnlyCollection<string> known)
    {
        if (!string.IsNullOrWhiteSpace(variableName)) _contents.Add(new ContentEntry(null, variableName, Template.Parse(Template.Placeholder(variableName)), false));
        if (condition is null) return;
        if (condition.Formula is { } formula) AddFormula(null, "", formula, known);
        else
        {
            _contents.Add(new ContentEntry(null, "", Template.Parse(condition.Left), false));
            _contents.Add(new ContentEntry(null, "", Template.Parse(condition.Right), false));
        }
    }

    private void CollectPage(LabelPage page, IReadOnlyCollection<string> known)
    {
        foreach (var item in ItemTree.Flatten(page.Items))
        {
            string display = (Plakette.Core.Model.ItemKinds.MessageName(item)) ?? "";
            string? main = MainContent(item);
            if (main is not null) _itemContents.TryAdd(item.Id ?? "", Template.Parse(main));
            bool first = true;
            foreach (var content in LabelValidator.ItemContents(item))
            {
                _contents.Add(new ContentEntry(item, display, Template.Parse(content), first && main is not null && item is TextItem));
                first = false;
            }
            if (item.Condition is { Formula: { } formula }) AddFormula(item, display, formula, known);
        }
        foreach (var layer in page.Layers ?? [])
        {
            if (layer?.PrintCondition is not { } condition) continue;
            if (condition.Formula is { } formula) AddFormula(null, layer.Name ?? "", formula, known);
            else
            {
                _contents.Add(new ContentEntry(null, layer.Name ?? "", Template.Parse(condition.Left), false));
                _contents.Add(new ContentEntry(null, layer.Name ?? "", Template.Parse(condition.Right), false));
            }
        }
    }

    private void AddFormula(LabelItem? item, string display, string formula, IReadOnlyCollection<string> known)
    {
        var check = FormulaEngines.Current?.Check(formula, known);
        _contents.Add(new ContentEntry(item, display, Template.Parse(""), false, check?.ReferencedNames, check?.Error));
    }

    /// <summary>Der Inhalt, den „Mit Objekt verknüpfen“ liefert.</summary>
    private static string? MainContent(LabelItem item) => item switch
    {
        TextItemBase text => text.Content,
        BarcodeItem barcode => barcode.Content,
        ImageItem { Path: { } path } => path,
        NfcTagItem nfc => nfc.Data,
        RichTextItem rich => string.Join("\n", (rich.Paragraphs ?? []).Where(p => p is not null).Select(p => string.Concat((p.Runs ?? []).Where(r => r is not null).Select(r => r.Text)))),
        _ => null,
    };

    // Ohne Rekursion (SEC-031): eine lange Kette von Datenquellen brächte sonst den Stapel zum Überlaufen
    private void MarkUsed(string name)
    {
        var pending = new Stack<string>();
        pending.Push(name);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (!_used.Add(next)) continue;
            foreach (var reference in References(next)) pending.Push(reference);
        }
    }

    private IEnumerable<string> References(string name)
    {
        if (name.StartsWith('#')) return _itemContents.TryGetValue(name[1..], out var template) ? template.ReferencedNames : [];
        return _byName.TryGetValue(name, out var node) ? node.References : [];
    }

    /// <summary>Hängt der Wert (über seine Eingänge) vom Etikett ab? Druckerzähler zählen im Drucker.</summary>
    private bool IsDependent(string name) => IsDependent(name, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private bool IsDependent(string name, HashSet<string> visiting)
    {
        if (_dependent.TryGetValue(name, out var known)) return known;
        if (!visiting.Add(name)) return false;
        // Zu tief (SEC-031): vorsichtshalber abhängig – die Auswertung meldet die Tiefe dann als Fehler
        if (visiting.Count > Evaluation.MaxDepth) return true;
        bool result = (_byName.TryGetValue(name, out var node) && node.Intrinsic) || References(name).Any(r => IsDependent(r, visiting));
        visiting.Remove(name);
        _dependent[name] = result;
        return result;
    }

    private bool InPrinter(string name) => _byName.TryGetValue(name, out var node) && node is CounterNode { InPrinter: true };

    // Pfad und Ordner der Etikettdatei für die Sondervariablen, einmal bestimmt
    private (string Path, string Folder)? _file;

    /// <summary>Sondervariable für Etikett <paramref name="index"/>.</summary>
    private string Special(SpecialValue value, int index, CultureInfo culture)
    {
        var inv = CultureInfo.InvariantCulture;
        var (path, folder) = _file ??= Library.ServerFiles.PrintedPath(_context.LabelFilePath);
        return value switch
        {
            SpecialValue.Quantity => _context.Quantity.ToString(inv),
            SpecialValue.Copies => _context.Copies.ToString(inv),
            SpecialValue.CutQuantity => _cutCount.ToString(inv),
            SpecialValue.LabelNumber => (index + 1L).ToString(inv),
            SpecialValue.TotalPrinted => ((index + 1L) * Math.Max(1, _context.Copies)).ToString(inv),
            SpecialValue.BatchQuantity => _batchCount.ToString(inv),
            SpecialValue.PrinterName => _context.PrinterName,
            SpecialValue.DefaultPrinterName => _context.DefaultPrinterName,
            SpecialValue.UserName => _context.UserName,
            SpecialValue.SystemUserName => _context.SystemUserName,
            SpecialValue.ComputerName => _context.ComputerName,
            SpecialValue.LabelFileName or SpecialValue.SolutionFileName => path,
            SpecialValue.ShortLabelName => _labelName.Length > 0 ? _labelName : Path.GetFileNameWithoutExtension(path),
            SpecialValue.ShortSolutionFileName => Path.GetFileNameWithoutExtension(path),
            SpecialValue.SolutionFilePath => folder,
            SpecialValue.LabelRevision => _labelRevision.ToString(inv),
            SpecialValue.Date => JobTime.ToString("d", culture),
            SpecialValue.DateDay => JobTime.Day.ToString("D2", inv),
            SpecialValue.DateMonth => JobTime.Month.ToString("D2", inv),
            SpecialValue.DateYear => JobTime.Year.ToString("D4", inv),
            SpecialValue.Time => JobTime.ToString("T", culture),
            SpecialValue.TimeHour => JobTime.Hour.ToString("D2", inv),
            SpecialValue.TimeMinute => JobTime.Minute.ToString("D2", inv),
            SpecialValue.TimeSecond => JobTime.Second.ToString("D2", inv),
            _ => _context.Values.GetValueOrDefault(value, ""),
        };
    }

    // ================= Prüfen =================

    /// <summary>Prüft alles; Zähler in geschlossener Form bis <paramref name="labelCount"/>, alles andere bis <paramref name="checkedLabels"/>.</summary>
    private List<DataError> ValidateCore(Int128 labelCount, int checkedLabels)
    {
        var errors = new List<DataError>();
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Report(string? source, string message)
        {
            if (reported.Add((source ?? "") + "\u0001" + message)) errors.Add(new DataError(source, null, message));
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = new Evaluation(this, 0);
        foreach (var node in _nodes)
        {
            var name = node.Name;
            // Felder von Datenbanken heißen „Datenbank.Feld“; ihre Namen prüft LabelValidator
            if (node is UnsupportedNode { IsDatabaseField: true } or DatabaseFieldNode) continue;
            if (name.Length == 0)
                errors.Add(new DataError(name, null, Strings.Data_Variable_NameEmpty));
            else if (!Variable.IsValidName(name))
                errors.Add(new DataError(name, null, Format(Strings.Data_Variable_NameInvalid, name, Variable.MaxNameLength)));
            else if (!names.Add(name))
                errors.Add(new DataError(name, null, Format(Strings.Data_Variable_NameDuplicate, name)));
            if (node is not VariableNode variable) continue;

            var configuration = new List<DataError>();
            variable.Configure(configuration);
            foreach (var error in configuration) Report(error.VariableName, error.Message);
            if (_printerErrors.TryGetValue(name, out var printer) && ReferenceEquals(_byName.GetValueOrDefault(name), node)) Report(name, printer());
            // Eigenschaften, die die Engine (noch) nicht kennt, zählen nur, wenn ein Inhalt die Variable verwendet
            if (_used.Contains(name) && DataSupport.FirstUnsupported(variable.Variable) is { } property)
                Report(name, Format(Strings.Data_PropertyNotYetSupported, name, property));

            // Ein gemerkter oder globaler Zähler, der nicht auf dem Etikett steht, vergibt hier keine Nummer: Sein Stand geht diesen Druck nichts an
            if (node is CounterNode { Variable: GlobalVariableReference or CounterVariable { RememberLastValue: true } } idle && !Counts(idle)) continue;

            // Werte: harte Fehler (nicht berechenbar), dann die Regeln
            var raw = ReferenceEquals(_byName.GetValueOrDefault(name), node) ? variable.Raw(first) : variable.Raw(new Evaluation(this, 0));
            if (!raw.Ok)
            {
                if (string.Equals(raw.Origin, name, StringComparison.OrdinalIgnoreCase)) Report(name, raw.Error!());
            }
            else
            {
                var checks = new List<DataError>();
                variable.Check(first, checks);
                foreach (var error in checks) Report(error.VariableName, error.Message);
            }
            if (node is CounterNode counter) ValidateCounter(counter, labelCount, checkedLabels, first, Report);
        }

        // Verwendete Funktionen und Kreise
        foreach (var name in _used)
        {
            if (!_byName.TryGetValue(name, out var node) || node is VariableNode or UnsupportedNode) continue;
            int limit = IsDependent(name) ? Math.Max(1, checkedLabels) : 1;
            for (int index = 0; index < limit; index++)
            {
                var outcome = index == 0 ? first.Get(name) : new Evaluation(this, index).Get(name);
                if (outcome.Ok) continue;
                if (string.Equals(outcome.Origin, name, StringComparison.OrdinalIgnoreCase) || (outcome.Origin?.StartsWith('#') ?? false))
                    Report(name, outcome.Error!());
                break;
            }
        }

        var known = new HashSet<string>(_nodes.Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var content in _contents)
        {
            if (content.FormulaError is { } formulaError)
            {
                errors.Add(ItemError(content, formulaError));
                continue;
            }
            if (content.Template.Error is { } syntax)
            {
                // Neu zerlegen, damit die Meldung in der jetzt gültigen Sprache der Oberfläche kommt
                errors.Add(ItemError(content, Template.Parse(content.Template.Source).Error ?? syntax));
                continue;
            }
            foreach (var name in content.Names)
            {
                if (!known.Contains(name))
                {
                    if (!_options.IgnoreMissingVariables) errors.Add(ItemError(content, Format(Strings.Core_Template_UnknownName, name)));
                }
                else if (_byName.TryGetValue(name, out var node) && (node is UnsupportedNode || (node is FunctionNode f && !FunctionEvaluators.IsSupported(f.Function))))
                {
                    var message = node is UnsupportedNode u ? u.Compute(first).Error!() : Format(Strings.Data_SourceNotYetSupported, name, Strings.Data_Kind_Function);
                    Report(name, message);
                }
            }
        }
        // Datenbanken (B9): Fehler des Plans und eine Menge über die Etiketten aus den Datenbanken hinaus
        ValidateDatabases(labelCount, errors);
        return errors;
    }

    private void ValidateCounter(CounterNode counter, Int128 labelCount, int checkedLabels, Evaluation first, Action<string?, string> report)
    {
        var spec = counter.Run.Spec;
        if (spec.IsClosedForm)
        {
            if (counter.Variable is CounterVariable { RepeatEach: < 1 } || spec.Step == 0) return;
            if (counter.Run.FirstOverflowIndex() is { } overflow && overflow < labelCount)
                report(counter.Name, Format(Strings.Data_Counter_Overflow, counter.Name, (long)overflow + 1));
            return;
        }
        for (int index = 1; index < checkedLabels; index++)
        {
            var value = counter.ValueAt(first, index);
            if (value.Ok) continue;
            report(counter.Name, value.Error!());
            break;
        }
    }

    private static DataError ItemError(ContentEntry content, string message) =>
        new(null, content.Item?.Id, Format(Strings.Data_Item_ContentError, content.DisplayName, message));

    /// <summary>Wert zum Namen: zuerst genau, sonst ohne Groß-/Kleinschreibung.</summary>
    private static bool TryGet<T>(IReadOnlyDictionary<string, T> values, string name, out T value)
    {
        if (values.TryGetValue(name, out var exact))
        {
            value = exact;
            return true;
        }
        foreach (var (key, candidate) in values)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate;
                return true;
            }
        }
        value = default!;
        return false;
    }

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);

    /// <summary>Ein Inhalt eines Objekts oder einer Ebene mit den verwendeten Namen.</summary>
    private sealed record ContentEntry(LabelItem? Item, string DisplayName, Template Template, bool IsMainText,
        IReadOnlyList<string>? FormulaNames = null, string? FormulaError = null)
    {
        public IReadOnlyList<string> Names => FormulaNames ?? Template.ReferencedNames;
    }
}
