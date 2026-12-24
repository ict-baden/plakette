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
    private readonly string? _labelPath;
    private readonly int _quantity;
    private bool _finished;

    private DataJob(LabelDataEngine engine, DataContext context, GlobalVariableStore? store, GlobalReservation? reservation, string? labelPath, int quantity)
    {
        Engine = engine;
        Context = context;
        _store = store;
        _reservation = reservation;
        _labelPath = labelPath;
        _quantity = quantity;
    }

    /// <summary>Die Engine des Auftrags (dieselbe Umgebung wie der Druck).</summary>
    public LabelDataEngine Engine { get; }

    /// <summary>Die Umgebung für <see cref="Printing.PrintJob.Data"/>.</summary>
    public DataContext Context { get; }

    /// <summary>Pfad der Etikettdatei; null = nicht gespeichert.</summary>
    internal string? LabelPath => _labelPath;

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
        var context = BaseContext(document, options) with { Quantity = quantity, Copies = copies };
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
        return new DataJob(engine, context, store, reservation, options.LabelFilePath, quantity);
    }

    /// <summary>
    /// Umgebung für Vorschauen (Designer, Seite Drucken): gemerkte Werte und globale Variablen nur gelesen; ein Fehler
    /// beim Lesen lässt die globalen Variablen weg (die Engine meldet sie dann als nicht geladen).
    /// </summary>
    public static DataContext PreviewContext(LabelDocument document, DataJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var context = BaseContext(document, options);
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
        if (_labelPath is null) return null;
        var remembered = Result().Remembered;
        return remembered.Count == 0 ? null : DynamicValues.Write(_labelPath, remembered);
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

    private static DataContext BaseContext(LabelDocument document, DataJobOptions options)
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
        if (remembers && options.Chain is { } chain) context = context with { Remembered = chain.RememberedFor(options.LabelFilePath) };
        else if (remembers && options.LabelFilePath is { } path) context = context with { Remembered = DynamicValues.Read(path) };
        return context;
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
