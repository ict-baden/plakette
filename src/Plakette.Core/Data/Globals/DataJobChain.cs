// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using Plakette.Core.Settings;

namespace Plakette.Core.Data;

/// <summary>
/// Fortlaufende Stände der Zähler über mehrere Aufträge, die einzeln vorbereitet, aber zusammen gesendet werden
/// (Auftragsdateien, Druck-API, <c>--csv</c>). Die Datei der gemerkten Werte (<c>.dvv</c>) und – ohne Reservierung je
/// Auftrag – der Speicher der globalen Variablen zeigen bis nach dem Senden den Stand vor dem Lauf; ohne die Kette bekäme
/// jeder Auftrag dieselbe Nummer. Ein Auftrag liest die Stände über <see cref="DataJobOptions.Chain"/>, nach jedem
/// übernommenen Auftrag zählt <see cref="Advance"/> weiter (ein abgelehnter verbraucht so keine Nummer). Ein gemerkter Zähler
/// mit <see cref="CounterVariable.ResetOnChangeOf"/> beginnt neu, wenn ein Auftrag einen anderen Wert dieser Datenquelle hat als der vorige.
/// </summary>
/// <remarks>
/// Zwei Verwendungen: Mit Reservierung je Auftrag (<see cref="DataJob.Prepare"/>, Auftragsdateien) reicht die Kette nur die
/// gemerkten Werte weiter, geschrieben werden sie mit <see cref="DataJob.Complete"/>. Ohne sie zählt der ganze Lauf im
/// Speicher; <see cref="TryReserve"/> reserviert alle Nummern vor dem Senden in einem Schritt, danach
/// <see cref="Settle"/>. Nicht für mehrere Threads zugleich.
/// </remarks>
public sealed class DataJobChain
{
    private sealed class Remembered(IReadOnlyDictionary<string, RememberedValue> read, Exception? problem)
    {
        /// <summary>Warum die Datei nicht lesbar war; null = gelesen.</summary>
        public Exception? Problem { get; } = problem;
        public Dictionary<string, RememberedValue> Current { get; } = new(read, StringComparer.OrdinalIgnoreCase);
        /// <summary>Was die Aufträge der Kette fortgeschrieben haben.</summary>
        public Dictionary<string, RememberedValue> Advanced { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, Remembered> _remembered = new(SettingsStore.PathComparer);
    private readonly HashSet<string> _globalNames = new(StringComparer.OrdinalIgnoreCase);
    private GlobalVariableStore? _store;
    private IReadOnlyDictionary<string, GlobalVariable>? _loaded;
    private Dictionary<string, GlobalVariable>? _globals;
    private GlobalReservation? _reservation;

    /// <summary>
    /// Gilt auch der Wechsel der Rücksetz-Datenquelle vom vorigen Lauf zum ersten Auftrag? Ja bei Läufen über Datenzeilen
    /// (Auftragsdateien, Druck-API, <c>--csv</c>); „Alle Etiketten“ beginnt wie ein einzelner Druck mit dem gemerkten Stand.
    /// </summary>
    public bool FollowsLastRun { get; init; }

    /// <summary>
    /// Die gemerkten Werte des Etiketts für den nächsten Auftrag (die Datei wird einmal gelesen); nicht gespeichert gibt es sie nur in
    /// der Kette und in <see cref="DataJobOptions.Unsaved"/>.
    /// </summary>
    /// <param name="options">Die Umgebung des Auftrags.</param>
    /// <param name="problem">Warum die Datei nicht lesbar war; null = gelesen.</param>
    internal IReadOnlyDictionary<string, RememberedValue> RememberedFor(DataJobOptions options, out Exception? problem)
    {
        var entry = Of(options);
        problem = entry.Problem;
        return new Dictionary<string, RememberedValue>(entry.Current, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Die globalen Variablen für den nächsten Auftrag ohne eigene Reservierung (der Speicher wird einmal gelesen).</summary>
    /// <exception cref="GlobalVariableException">Der Speicher ist gesperrt oder kaputt.</exception>
    internal IReadOnlyDictionary<string, GlobalVariable> GlobalsFor(GlobalVariableStore store, IEnumerable<string> names)
    {
        _store ??= store;
        _loaded ??= DataJob.Snapshot(store.Load());
        _globals ??= new Dictionary<string, GlobalVariable>(_loaded, StringComparer.OrdinalIgnoreCase);
        _globalNames.UnionWith(names);
        return new Dictionary<string, GlobalVariable>(_globals, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Der Auftrag gehört zum Lauf: Der nächste beginnt mit den Ständen nach ihm.</summary>
    public void Advance(DataJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var result = job.Result();
        if (result.Remembered.Count > 0)
        {
            var remembered = Of(new DataJobOptions { LabelFilePath = job.LabelPath });
            foreach (var (name, value) in result.Remembered) remembered.Current[name] = remembered.Advanced[name] = value;
        }
        if (_globals is null) return;
        foreach (var (name, value) in result.Globals) _globals[name] = value;
    }

    /// <summary>Vergisst die gemerkten Werte: Der nächste Auftrag liest die Dateien neu (ein anderer Lauf kann weitergezählt haben).</summary>
    public void Forget() => _remembered.Clear();

    /// <summary>
    /// Reserviert die globalen Zähler aller Aufträge in einem Schritt. false = seit dem Lesen hat ein anderer Auftrag
    /// weitergezählt oder jemand die Variablen geändert; dann ist nichts reserviert, und der Lauf muss mit einer neuen Kette
    /// noch einmal vorbereitet werden.
    /// </summary>
    /// <exception cref="GlobalVariableException">Der Speicher ist gesperrt, kaputt oder nicht schreibbar.</exception>
    public bool TryReserve()
    {
        if (_store is null || _loaded is null || _globals is null) return true;
        bool same = true;
        var reservation = _store.Reserve(_globalNames, now =>
        {
            same = _globalNames.All(name => State(now.GetValueOrDefault(name)) == State(_loaded.GetValueOrDefault(name)));
            return same
                ? _globals.Where(g => _globalNames.Contains(g.Key) && !ReferenceEquals(g.Value, _loaded.GetValueOrDefault(g.Key))).ToDictionary(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, GlobalVariable>();
        });
        if (same) _reservation = reservation;
        return same;
    }

    /// <summary>Der ganze Stand zum Vergleichen, ohne die Kennung (fehlt sie in der Datei, bekommt sie bei jedem Lesen eine neue).</summary>
    private static string State(GlobalVariable? variable)
    {
        if (variable is null) return "";
        var state = variable.Clone();
        state.Id = "";
        return JsonSerializer.Serialize(state, GlobalVariableStore.JsonOptions);
    }

    /// <summary>Der Lauf ist gesendet: gemerkte Werte schreiben (die Reservierung bleibt).</summary>
    public void Complete()
    {
        _reservation = null;
        foreach (var (path, remembered) in _remembered)
        {
            if (remembered.Advanced.Count == 0 || path.Length == 0) continue;
            DynamicValues.Write(path, remembered.Advanced);
            remembered.Advanced.Clear();
        }
    }

    /// <summary>Der Lauf ist nicht gesendet: die Reservierung zurückgeben (soweit niemand weitergezählt hat).</summary>
    public void Abort()
    {
        if (_store is not { } store || _reservation is not { } reservation) return;
        _reservation = null;
        DataJob.Release(store, reservation);
    }

    /// <summary>Schließt den Lauf nach dem Senden ab wie <see cref="DataJob.Settle"/> einen Auftrag.</summary>
    public void Settle(Printing.SendState state)
    {
        if (state == Printing.SendState.NotSent) Abort();
        else Complete();
    }

    private Remembered Of(DataJobOptions options)
    {
        string path = options.LabelFilePath ?? "";
        if (!_remembered.TryGetValue(path, out var entry)) _remembered[path] = entry = Read();
        return entry;

        Remembered Read()
        {
            var values = DataJob.Remembered(options, out var problem);
            return new Remembered(FollowsLastRun ? values : WithoutSources(values), problem);
        }
    }

    /// <summary>Die Werte ohne den der Rücksetz-Datenquelle: Der nächste Auftrag zählt in jedem Fall weiter.</summary>
    internal static IReadOnlyDictionary<string, RememberedValue> WithoutSources(IReadOnlyDictionary<string, RememberedValue> values) =>
        values.ToDictionary(v => v.Key, v => v.Value with { ResetSource = null }, StringComparer.OrdinalIgnoreCase);
}
