// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Plakette.Core.Model;

namespace Plakette.Core.Data;

/// <summary>Woher ein Auftrag seine Umgebung bekommt (Etikettdatei, globale Variablen, Drucker).</summary>
public sealed record DataJobOptions
{
    /// <summary>Pfad der Etikettdatei; null = nicht gespeichert (kein dynamischer Wert).</summary>
    public string? LabelFilePath { get; init; }

    /// <summary>Datei der globalen Variablen; null oder leer = <see cref="GlobalVariableStore.DefaultPath"/>.</summary>
    public string? GlobalVariablesPath { get; init; }

    /// <summary>Name des Druckers (Sondervariable).</summary>
    public string PrinterName { get; init; } = "";

    /// <summary>Name des Standarddruckers (Sondervariable).</summary>
    public string DefaultPrinterName { get; init; } = "";

    /// <summary>Laufzeitschalter.</summary>
    public DataEngineOptions Options { get; init; } = DataEngineOptions.Default;

    /// <summary>Der Plan der Datenbanken (B9); null = ohne Datenbanken bzw. nicht geöffnet.</summary>
    public Databases.DatabaseJob? Databases { get; init; }

    /// <summary>
    /// Werte weiterer Sondervariablen: B19 (Auslöser, Eingangsdatei, Hostname, entfernte Adresse …) und B16 (Formularname,
    /// letzter Fehler einer Aktion …); null = keine.
    /// </summary>
    public IReadOnlyDictionary<SpecialValue, string>? SpecialValues { get; init; }

    /// <summary>
    /// Zählerstände der vorigen Aufträge desselben Laufs, die noch nicht gesendet sind; null = ein einzelner Auftrag (die
    /// Stände kommen aus der Datei der gemerkten Werte und dem Speicher der globalen Variablen).
    /// </summary>
    public DataJobChain? Chain { get; init; }

    /// <summary>
    /// Die Stände der gemerkten Zähler einer Datei, die noch nicht gespeichert ist (Name → Stand, solange sie offen ist): gelesen, was die
    /// Datei der gemerkten Werte nicht kennt, und nach dem Auftrag fortgeschrieben. null = keine.
    /// </summary>
    public UnsavedCounters? Unsaved { get; init; }

    /// <summary>Nur eine Vorschau: Ein nicht lesbarer Stand gemerkter Zähler ist kein Fehler (der Druck liest ihn neu).</summary>
    public bool Preview { get; init; }

    /// <summary>Die Etikettdatei, neben der die gemerkten Werte liegen – auch wenn sie erst nach dem Vorbereiten gespeichert wurde; null = keine.</summary>
    internal string? RememberedPath => LabelFilePath ?? Unsaved?.SavedPath;

    /// <summary>
    /// Gemerkte Zähler, deren eingegebener Startwert nur für diesen Druck gilt (Seite Drucken, Formulare): War es ein Nachdruck früherer
    /// Nummern, bleibt der gemerkte Stand, und der nächste Druck geht dort weiter.
    /// </summary>
    public IReadOnlyCollection<string> StartOnce { get; init; } = [];

    /// <summary>
    /// Zähler aus <see cref="StartOnce"/>, die sicher die Nummern des letzten Drucks wiederholen (Nachdruck der Druckstation): Setzen Datum
    /// bzw. Uhrzeit den Zähler seither zurück, bleibt der gemerkte Stand, und die neue Reihe beginnt mit dem nächsten Druck. Eine Eingabe
    /// gilt dann dagegen als Anfang der neuen Reihe.
    /// </summary>
    public IReadOnlyCollection<string> Reprinted { get; init; } = [];

    /// <summary>
    /// Zähler aus <see cref="StartOnce"/>, die mit derselben Nummer beginnen wie der vorige Druck desselben Ablaufs (zwei Druckaktionen in
    /// einem Knopf): Bei „Etiketten je Wert“ zählen die Etiketten beider Drucke zusammen.
    /// </summary>
    public IReadOnlyCollection<string> SameNumber { get; init; } = [];
}

/// <summary>
/// Die Stände der gemerkten Zähler einer noch nicht gespeicherten Datei. Mit dem Speichern gehen sie in die Datei der gemerkten Werte
/// über; wer sie noch hält (ein laufender Druck, ein offenes Formular), liest und schreibt ab dann dort. Auch nach dem Speichern kennt sie
/// die laufenden Aufträge der Datei: Ihre Nummern gelten für eine Kopie, die währenddessen entsteht (<see cref="Copied"/>).
/// </summary>
public sealed class UnsavedCounters
{
    private readonly Dictionary<string, RememberedValue> _values = new(StringComparer.OrdinalIgnoreCase);
    private string? _savedPath;
    // Vorbereitete Aufträge mit vergebenen, aber noch nicht gemerkten Nummern
    private readonly HashSet<DataJob> _running = [];
    // Kopien, für die ein Teil davon noch mitzählt
    private readonly List<Copy> _copies = [];

    private sealed record Copy(string Path, LabelDocument Document, HashSet<DataJob> Jobs)
    {
        /// <summary>Die Stände, die zuletzt von hier neben die Kopie kamen.</summary>
        public IReadOnlyDictionary<string, RememberedValue> Known { get; set; } = DynamicValues.Read(Path);
    }

    /// <summary>Neue Stände, solange die Datei nicht gespeichert ist (kommt vom Thread des Drucks).</summary>
    public event Action? Changed;

    /// <summary>Unter welchem Pfad die Datei inzwischen gespeichert ist; null = noch nicht.</summary>
    public string? SavedPath
    {
        get { lock (_values) return _savedPath; }
    }

    /// <summary>Die Stände (Kopie); leer nach dem Speichern.</summary>
    public IReadOnlyDictionary<string, RememberedValue> Snapshot()
    {
        lock (_values) return new Dictionary<string, RememberedValue>(_values, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Die Stände vor einem Absturz: Das wiederhergestellte Etikett zählt dort weiter.</summary>
    public void Restore(IReadOnlyDictionary<string, RememberedValue> values) => Advance(values);

    /// <summary>Schreibt Stände fort; false = die Datei ist inzwischen gespeichert, sie gehören neben sie.</summary>
    internal bool Advance(IEnumerable<KeyValuePair<string, RememberedValue>> values)
    {
        lock (_values)
        {
            if (_savedPath is not null) return false;
            foreach (var (name, value) in values) _values[name] = value;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Der Auftrag ist vorbereitet und hat Nummern vergeben; <see cref="End"/> schließt ihn ab.</summary>
    internal void Begin(DataJob job)
    {
        lock (_values) _running.Add(job);
    }

    /// <summary>Der Auftrag ist abgeschlossen: <paramref name="values"/> sind seine neuen Stände, leer = nichts gedruckt.</summary>
    internal void End(DataJob job, IReadOnlyDictionary<string, RememberedValue> values)
    {
        lock (_values)
        {
            if (!_running.Remove(job)) return;
            foreach (var copy in _copies.Where(c => c.Jobs.Remove(job)))
            {
                Carry(copy.Path, copy.Document, values, copy.Known);
                copy.Known = DynamicValues.Read(copy.Path);
            }
            _copies.RemoveAll(c => c.Jobs.Count == 0);
        }
    }

    /// <summary>
    /// Die Datei ist jetzt unter <paramref name="labelPath"/> gespeichert: Die Stände kommen daneben. Hat eine überschriebene Datei dort
    /// schon weiter gezählt, bleibt ihr Stand.
    /// </summary>
    public void Saved(string labelPath, LabelDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(labelPath);
        ArgumentNullException.ThrowIfNull(document);
        lock (_values)
        {
            if (_savedPath is not null) return;
            Carry(labelPath, document, _values);
            _values.Clear();
            _savedPath = labelPath;
        }
    }

    /// <summary>
    /// Eine Kopie ist unter <paramref name="labelPath"/> gespeichert, die Datei selbst bleibt, wie sie ist: Die Stände kommen wie bei
    /// <see cref="Saved"/> neben die Kopie, auch die der gerade laufenden Aufträge, sobald sie fertig sind. Danach zählen beide getrennt weiter.
    /// </summary>
    /// <param name="labelPath">Die Kopie.</param>
    /// <param name="document">Ihr Inhalt.</param>
    /// <param name="source">Die Datei, aus der die Kopie stammt; null = noch nicht gespeichert.</param>
    internal void Copied(string labelPath, LabelDocument document, string? source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(labelPath);
        ArgumentNullException.ThrowIfNull(document);
        lock (_values)
        {
            Carry(labelPath, document, (_savedPath ?? source) is { } saved ? DynamicValues.Read(saved) : _values);
            if (_running.Count > 0) _copies.Add(new Copy(labelPath, document, [.. _running]));
        }
    }

    /// <summary>
    /// Schreibt die Stände <paramref name="values"/> der gemerkten Zähler von <paramref name="document"/> neben <paramref name="labelPath"/>,
    /// soweit sie dort nicht schon weiter sind. Steht dort noch der Stand aus <paramref name="known"/>, gilt der neue immer: Der Zähler kann
    /// inzwischen neu begonnen haben.
    /// </summary>
    private static void Carry(string labelPath, LabelDocument document, IReadOnlyDictionary<string, RememberedValue> values, IReadOnlyDictionary<string, RememberedValue>? known = null)
    {
        if (values.Count == 0) return;
        var there = DynamicValues.Read(labelPath);
        var counters = (document.Labels ?? []).SelectMany(l => l?.Variables ?? []).OfType<CounterVariable>().Where(c => c.RememberLastValue)
            .GroupBy(c => c.Name ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var moved = values.Where(v => counters.TryGetValue(v.Key, out var counter)
            && (!there.TryGetValue(v.Key, out var before) || before == known?.GetValueOrDefault(v.Key) || !LabelDataEngine.IsBehind(counter, v.Value, before))).ToDictionary(StringComparer.OrdinalIgnoreCase);
        DynamicValues.Write(labelPath, moved);
    }
}

/// <summary>
/// Ein Auftrag mit allem, was über das Etikett hinausgeht (Druckseite und Befehlszeile): gemerkte Werte lesen
/// (dynamischer Wert), globale Zähler vor dem Druck unter Sperre reservieren (keine doppelte Nummer, IC-507/508), nach
/// dem Druck die gemerkten Werte schreiben bzw. bei einem Fehlschlag die Reservierung zurückgeben.
/// </summary>
public sealed class DataJob
{
    private readonly GlobalVariableStore? _store;
    private readonly GlobalReservation? _reservation;
    private readonly DataJobOptions _options;
    private readonly int _quantity;
    private bool _finished;

    private DataJob(LabelDataEngine engine, DataContext context, GlobalVariableStore? store, GlobalReservation? reservation, DataJobOptions options, int quantity)
    {
        Engine = engine;
        Context = context;
        _store = store;
        _reservation = reservation;
        _options = options;
        _quantity = quantity;
    }

    /// <summary>Die Engine des Auftrags (dieselbe Umgebung wie der Druck).</summary>
    public LabelDataEngine Engine { get; }

    /// <summary>Die Umgebung für <see cref="Printing.PrintJob.Data"/>.</summary>
    public DataContext Context { get; }

    /// <summary>Pfad der Etikettdatei; null = nicht gespeichert.</summary>
    internal string? LabelPath => _options.LabelFilePath;

    /// <summary>Je gemerktem Zähler auf dem Etikett: die erste Nummer dieses Auftrags und (nach dem Abschluss) die nächste freie.</summary>
    internal IReadOnlyList<(CounterVariable Counter, string First, string Next)> Numbers()
    {
        var remembered = Remembered(_options);
        return [.. Engine.RememberedCounters().Select(c => (c, Engine.FirstNumber(c.Name) ?? "", LabelDataEngine.InitialValue(c, remembered, Engine.JobTime)))];
    }

    /// <summary>Die Stände nach dem Auftrag (gemerkte Werte, globale Zähler).</summary>
    internal DataJobResult Result() => Engine.Finish(_quantity);

    /// <summary>
    /// Bereitet einen Auftrag vor. Mit <paramref name="reserve"/> werden die verwendeten globalen Zähler für
    /// <paramref name="quantity"/> Etiketten reserviert (der Speicher zeigt dann schon den Stand nach dem Auftrag).
    /// </summary>
    /// <exception cref="GlobalVariableException">Der Speicher der globalen Variablen ist gesperrt oder kaputt.</exception>
    public static DataJob Prepare(LabelDocument document, int quantity, int copies, IReadOnlyDictionary<string, string> promptValues,
        IReadOnlyDictionary<string, long> counterStarts, IClock clock, DataJobOptions options, bool reserve)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        var time = new FixedClock(clock.Now);
        var context = BaseContext(document, options, options.Preview) with { Quantity = quantity, Copies = copies, JobTime = time.Now };
        GlobalVariableStore? store = null;
        GlobalReservation? reservation = null;
        var names = GlobalNames(document);
        if (names.Count > 0)
        {
            store = new GlobalVariableStore(string.IsNullOrWhiteSpace(options.GlobalVariablesPath) ? GlobalVariableStore.DefaultPath : options.GlobalVariablesPath);
            if (reserve)
            {
                reservation = store.Reserve(names, before =>
                    new LabelDataEngine(document, promptValues, counterStarts, time, context with { Globals = before }).Finish(quantity).Globals);
                context = context with { Globals = reservation.Before };
            }
            else context = context with { Globals = options.Chain?.GlobalsFor(store, names) ?? Snapshot(store.Load()) };
        }
        var engine = new LabelDataEngine(document, promptValues, counterStarts, time, context);
        var job = new DataJob(engine, context, store, reservation, options, quantity);
        if (reserve) options.Unsaved?.Begin(job);
        return job;
    }

    /// <summary>
    /// Umgebung für Vorschauen (Designer, Seite Drucken): gemerkte Werte und globale Variablen nur gelesen; ein Fehler
    /// beim Lesen lässt die globalen Variablen weg (die Engine meldet sie dann als nicht geladen).
    /// </summary>
    public static DataContext PreviewContext(LabelDocument document, DataJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var context = BaseContext(document, options, preview: true);
        if (GlobalNames(document).Count == 0) return context;
        try
        {
            var store = new GlobalVariableStore(string.IsNullOrWhiteSpace(options.GlobalVariablesPath) ? GlobalVariableStore.DefaultPath : options.GlobalVariablesPath);
            return context with { Globals = Snapshot(store.Load()) };
        }
        catch (GlobalVariableException ex)
        {
            Trace.TraceWarning($"Plakette: globale Variablen für die Vorschau nicht lesbar: {ex.Message}");
            return context;
        }
    }

    /// <summary>Der Auftrag ist gedruckt: gemerkte Werte schreiben (die Reservierung bleibt).</summary>
    /// <returns>Pfad der Datei der gemerkten Werte; null = keine.</returns>
    public string? Complete()
    {
        if (_finished) return null;
        _finished = true;
        var remembered = Result().Remembered;
        if (_options.StartOnce.Count > 0 && remembered.Count > 0)
        {
            var before = Remembered(_options, out var problem);
            if (_options.SameNumber.Count > 0)
                remembered = remembered.ToDictionary(v => v.Key, v => _options.SameNumber.Contains(v.Key, StringComparer.OrdinalIgnoreCase) && before.TryGetValue(v.Key, out var last)
                    ? Engine.Together(v.Key, last, v.Value) : v.Value, StringComparer.OrdinalIgnoreCase);
            // Nicht lesbar: Ob die Nummern ein Nachdruck waren, ist offen – die Eingabe setzt den Stand dann nicht zurück
            remembered = remembered.Where(v => !_options.StartOnce.Contains(v.Key, StringComparer.OrdinalIgnoreCase)
                || (before.TryGetValue(v.Key, out var last) ? !Engine.IsReprint(v.Key, last, v.Value, _options.Reprinted.Contains(v.Key, StringComparer.OrdinalIgnoreCase)) : problem is null)).ToDictionary(StringComparer.OrdinalIgnoreCase);
        }
        string? path = null;
        if (_options.RememberedPath is not null || _options.Unsaved?.Advance(remembered.Where(v => Engine.IsCounter(v.Key))) == false)
            path = remembered.Count == 0 || _options.RememberedPath is not { } labelPath ? null : DynamicValues.Write(labelPath, remembered);
        _options.Unsaved?.End(this, remembered);
        return path;
    }

    /// <summary>Die gemerkten Werte des Etiketts: die der Datei daneben, dazu <see cref="DataJobOptions.Unsaved"/>.</summary>
    internal static IReadOnlyDictionary<string, RememberedValue> Remembered(DataJobOptions options) => Remembered(options, out _);

    /// <summary>Wie <see cref="Remembered(DataJobOptions)"/>; <paramref name="problem"/>: warum die Datei nicht lesbar war, null = gelesen.</summary>
    internal static IReadOnlyDictionary<string, RememberedValue> Remembered(DataJobOptions options, out Exception? problem)
    {
        problem = null;
        // Erst der Pfad: Speichert gerade jemand, sind die Stände schon neben der Datei, wenn sie hier fehlen
        var unsaved = options.Unsaved?.Snapshot();
        return options.RememberedPath is { } path ? DynamicValues.Read(path, out problem) : unsaved ?? new Dictionary<string, RememberedValue>();
    }

    /// <summary>
    /// Schließt den Auftrag nach einem Sendeversuch ab – die eine Regel für alle Druckwege: Ist sicher nichts gesendet, sind seine
    /// Nummern wieder frei (<see cref="Abort"/>); sonst gelten sie als verbraucht (<see cref="Complete"/>), auch wenn das Senden
    /// mit einem Fehler oder Abbruch endete. Lücken sind möglich, Doppelte nicht.
    /// </summary>
    public void Settle(Printing.SendState state)
    {
        if (state == Printing.SendState.NotSent) Abort();
        else Complete();
    }

    /// <summary>Der Auftrag ist gescheitert oder abgebrochen: die Reservierung zurückgeben (soweit niemand weitergezählt hat).</summary>
    public void Abort()
    {
        if (_finished) return;
        _finished = true;
        _options.Unsaved?.End(this, new Dictionary<string, RememberedValue>());
        if (_store is null || _reservation is null) return;
        Release(_store, _reservation);
    }

    /// <summary>Gibt eine Reservierung zurück; gelingt es nicht, sind die Nummern verbraucht, aber nie doppelt vergeben.</summary>
    internal static void Release(GlobalVariableStore store, GlobalReservation reservation)
    {
        try
        {
            store.Release(reservation);
        }
        catch (GlobalVariableException ex)
        {
            Trace.TraceWarning($"Plakette: Reservierung globaler Variablen nicht zurückgegeben: {ex.Message}");
        }
    }

    private static DataContext BaseContext(LabelDocument document, DataJobOptions options, bool preview)
    {
        var context = DataContext.ForCurrentProcess() with
        {
            LabelFilePath = options.LabelFilePath,
            PrinterName = options.PrinterName ?? "",
            DefaultPrinterName = options.DefaultPrinterName ?? "",
            Options = options.Options ?? DataEngineOptions.Default,
            Databases = options.Databases,
        };
        if (options.SpecialValues is { Count: > 0 } special) context = context with { Values = special };
        bool remembers = (document.Variables ?? []).Any(v => v?.RememberLastValue == true);
        if (!remembers) return context;
        Exception? problem;
        var values = options.Chain is { } chain ? chain.RememberedFor(options, out problem) : Remembered(options, out problem);
        // Ein einzelner Druck zählt nach dem vorigen weiter, auch wenn sich die Rücksetz-Datenquelle seither geändert hat
        if (options.Chain is null) values = DataJobChain.WithoutSources(values);
        context = context with { Remembered = values };
        if (problem is null || preview) return context;
        // Ohne Leserecht (nicht nur gerade gesperrt) gilt der Stand am Ausweichort, dort schreibt auch der Druck
        return context with
        {
            UnreadableCounters = [.. document.Variables!.OfType<CounterVariable>().Where(c => c.RememberLastValue && !(problem is UnauthorizedAccessException && values.ContainsKey(c.Name ?? "")))
                .Select(c => c.Name ?? "")],
        };
    }

    private static List<string> GlobalNames(LabelDocument document) =>
        (document.Variables ?? []).OfType<GlobalVariableReference>()
            .Select(g => string.IsNullOrWhiteSpace(g.GlobalName) ? g.Name ?? "" : g.GlobalName.Trim())
            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    internal static Dictionary<string, GlobalVariable> Snapshot(IEnumerable<GlobalVariable> variables)
    {
        var map = new Dictionary<string, GlobalVariable>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in variables) map.TryAdd(variable.Name, variable);
        return map;
    }
}
