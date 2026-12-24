// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Model;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Zpl;

namespace Plakette.Core.Printing.Jobs;

/// <summary>
/// Woher das Etikett eines Auftrags stammt, wenn die Datei mehrere hat: Die Freigabesperre gibt ganze Dateien frei
/// (<see cref="Production.ProductionMonitor.Check"/>), und das Protokoll legt die ganze Datei einmal ab; gedruckt wird das einzelne
/// Etikett.
/// </summary>
/// <param name="File">Die ganze Datei.</param>
/// <param name="Index">Stelle des Etiketts in der Datei (0-basiert, <see cref="JobPreparation.ForLabel"/>).</param>
public sealed record JobSource(LabelDocument File, int Index);

/// <summary>Ein Etikett einer Folge, fertig vorbereitet.</summary>
/// <param name="Title">Das Etikett in Meldungen (<see cref="LabelSequence.Title"/>).</param>
/// <param name="Job">Der Auftrag dieses Etiketts.</param>
/// <param name="Data">Seine Daten mit den reservierten Zählern.</param>
/// <param name="Printer">Der Drucker dieses Etiketts (Etiketten einer Datei können an verschiedene gebunden sein); null = Druck in Datei.</param>
public sealed record LabelSequenceItem(string Title, PrintJob Job, DataJob Data, PrinterDefinition? Printer)
{
    /// <summary>Gedruckte Etiketten dieses Auftrags (Menge × Kopien).</summary>
    public long LabelCount => (long)Job.Quantity * Job.Copies;
}

/// <summary>
/// Was sich die Aufträge einer Folge beim Senden teilen (<see cref="PrintJob.Sequence"/>). Nicht für mehrere Threads zugleich.
/// </summary>
/// <remarks>
/// Die Dateien, in die sie schon geschrieben hat: Ein weiteres Etikett hängt dort an, sonst ersetzte es das vorige; die erste
/// Ausgabe ersetzt die Datei wie immer. Entschieden wird erst beim Schreiben, denn welches Mitglied einer Druckergruppe schreibt,
/// steht vorher nicht fest.
/// </remarks>
public sealed class SequenceState
{
    private readonly Dictionary<string, PrinterLanguage> _written = new(SettingsStore.PathComparer);

    /// <summary>Die gedruckte Datei für das Druckprotokoll: einmal geschrieben statt je Etikett.</summary>
    internal Production.PrintedFile? Printed { get; set; }

    /// <summary>Steht in der Datei schon ein Etikett dieser Folge?</summary>
    /// <param name="address">Adresse des Datei-Druckers.</param>
    /// <param name="language">Sprache des nächsten Etiketts.</param>
    /// <exception cref="IOException">Es passt nicht dahinter: PDF lässt sich nicht anhängen, und eine Datei hat eine Druckersprache (übersetzt).</exception>
    internal bool Continues(string? address, PrinterLanguage language)
    {
        if (!_written.TryGetValue(Key(address), out var before)) return false;
        if (!PrinterLanguages.IsRaw(language) || !PrinterLanguages.IsRaw(before))
            throw new IOException(string.Format(CultureInfo.CurrentCulture, JobStrings.Job_All_PdfPrinter, address));
        return before == language ? true : throw new IOException(JobStrings.Job_All_MixedLanguages);
    }

    /// <summary>Ein Etikett steht in der Datei.</summary>
    internal void Add(string? address, PrinterLanguage language) => _written[Key(address)] = language;

    /// <summary>Der Pfad zum Vergleichen, aufgelöst wie in <see cref="FileTransport.WriteAsync"/>; Ungültiges meldet der Transport.</summary>
    internal static string Key(string? address)
    {
        string path = address?.Trim() ?? "";
        try
        {
            return path.Length == 0 ? path : Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}

/// <summary>Fehler eines Etiketts der Folge vor dem Senden.</summary>
/// <param name="Index">Stelle in der Folge.</param>
/// <param name="Errors">Die Fehler (nie leer).</param>
public sealed record LabelSequenceProblem(int Index, IReadOnlyList<DataError> Errors);

/// <summary>Ergebnis von <see cref="LabelSequence.SendAsync"/>.</summary>
public sealed record LabelSequenceResult
{
    /// <summary>Die Ergebnisse der gesendeten Etiketten, in ihrer Reihenfolge.</summary>
    public required IReadOnlyList<PrintResult> Sent { get; init; }

    /// <summary>Etiketten der Folge.</summary>
    public required int Total { get; init; }

    /// <summary>Das Ergebnis, bei dem die Folge anhielt; null = alle gesendet oder abgebrochen.</summary>
    public PrintResult? Failure { get; init; }

    /// <summary>Der Abbruch durch den Benutzer; null = keiner.</summary>
    public OperationCanceledException? Canceled { get; init; }

    /// <summary>Sind alle Etiketten gesendet?</summary>
    public bool Success => Failure is null && Canceled is null;

    /// <summary>
    /// Meldung in der Sprache der Oberfläche: alles gesendet (mit Anzahl) oder wie viele der Etiketten und woran es beim
    /// nächsten lag.
    /// </summary>
    public required string Message { get; init; }

    /// <summary>Gedruckte Etiketten der gesendeten Aufträge.</summary>
    public int LabelCount => (int)Math.Min(int.MaxValue, Sent.Sum(r => (long)r.LabelCount));

    /// <summary>Hinweise aller Etiketten, jeder einmal.</summary>
    public IReadOnlyList<PrintWarning> Warnings => [.. Sent.SelectMany(r => r.Warnings).Distinct()];
}

/// <summary>
/// „Alle Etiketten der Datei“ (Seite Drucken, <c>drucken --etikett alle</c>, KI-Werkzeug <c>print</c>): je Etikett ein eigener
/// Auftrag über den gewohnten Druckweg, der Reihe nach. Erst werden alle geprüft (<see cref="Check"/>) – ein Fehler druckt
/// nichts –, dann gesendet; beim ersten Fehler oder Abbruch ist Schluss.
/// </summary>
/// <remarks>
/// Zähler: Globale reserviert <see cref="DataJob.Prepare"/> je Etikett beim Vorbereiten, gemerkte reicht <see cref="Chain"/>
/// weiter – so zählt jedes Etikett nach dem vorigen weiter. Abgeschlossen wird je Etikett erst nach seinem Senden
/// (<see cref="DataJob.Settle(SendState)"/>); was nicht mehr drankommt, gibt seine Nummern zurück (rückwärts, denn nur der
/// letzte Stand lässt sich zurücknehmen). Nicht für mehrere Threads zugleich.
/// </remarks>
public sealed class LabelSequence
{
    private readonly List<LabelSequenceItem> _items = [];
    private int _settled;

    /// <summary>Die Stände der gemerkten Zähler für das nächste Etikett (<see cref="DataJobOptions.Chain"/>).</summary>
    public DataJobChain Chain { get; } = new();

    /// <summary>Die Etiketten in ihrer Reihenfolge.</summary>
    public IReadOnlyList<LabelSequenceItem> Items => _items;

    /// <summary>Wie viele Etiketten vom ersten an ihre Nummern verbraucht haben (<see cref="DataJob.Settle(SendState)"/>).</summary>
    public int Used { get; private set; }

    /// <summary>Gedruckte Etiketten aller Aufträge.</summary>
    public long LabelCount => _items.Sum(i => i.LabelCount);

    /// <summary>Die Etiketten einer Datei als eigene Dokumente.</summary>
    public static IReadOnlyList<LabelDocument> Split(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int count = Math.Max(1, (document.Labels ?? []).Count(l => l is not null));
        return [.. Enumerable.Range(0, count).Select(i => JobPreparation.ForLabel(document, i))];
    }

    /// <summary>Das Etikett <paramref name="index"/> (0-basiert) für Meldungen: „Etikett 2 „Adresse““, ohne Namen „Etikett 2“.</summary>
    public static string Title(LabelDocument label, int index)
    {
        ArgumentNullException.ThrowIfNull(label);
        string number = Format(JobStrings.Job_Page_LabelNumber, index + 1);
        string name = label.PrimaryLabel.Name?.Trim() ?? "";
        return name.Length == 0 || string.Equals(name, number, StringComparison.CurrentCultureIgnoreCase) ? number : Format(JobStrings.Job_All_Title, number, name);
    }

    /// <summary>Wie <see cref="Refusal(IEnumerable{ValueTuple{LabelDocument, PrinterDefinition}}, IReadOnlyList{PrinterDefinition})"/>, wenn alle Etiketten an <paramref name="printer"/> gehen.</summary>
    public static string? Refusal(IEnumerable<LabelDocument> labels, PrinterDefinition printer, IReadOnlyList<PrinterDefinition>? directory)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return Refusal(labels.Select(l => (l, printer)), directory);
    }

    /// <summary>
    /// Warum sich die Etiketten nicht auf einmal drucken lassen (übersetzt); null = sie lassen sich. Bekommt eine Datei mehrere
    /// Etiketten, muss sie Rohdaten in einer Sprache enthalten: Ein PDF (Raster) ersetzte jedes Mal die Datei, und gemischte
    /// Sprachen druckt kein Drucker. Von einer Druckergruppe zählen die Mitglieder, die drucken, solange keines ausfällt; springt
    /// ein anderes ein, prüft <see cref="SequenceState"/> beim Schreiben.
    /// </summary>
    /// <param name="jobs">Je Etikett sein Drucker.</param>
    /// <param name="directory">Die eingerichteten Drucker (Mitglieder von Gruppen); null = die des Programms.</param>
    public static string? Refusal(IEnumerable<(LabelDocument Label, PrinterDefinition Printer)> jobs, IReadOnlyList<PrinterDefinition>? directory)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var files = new Dictionary<string, List<(PrinterDefinition Printer, PrinterLanguage Language)>>(SettingsStore.PathComparer);
        foreach (var (label, printer) in jobs)
            foreach (var target in Receivers(printer, directory).Where(p => p.Kind == PrinterKind.File).DistinctBy(p => SequenceState.Key(p.Address), SettingsStore.PathComparer))
            {
                string key = SequenceState.Key(target.Address);
                if (!files.TryGetValue(key, out var written)) files[key] = written = [];
                written.Add((target, PrinterLanguages.Resolve(label, target)));
            }
        foreach (var written in files.Values.Where(w => w.Count > 1))
        {
            if (written.Where(w => !PrinterLanguages.IsRaw(w.Language)).Select(w => w.Printer).FirstOrDefault() is { } pdf) return Format(JobStrings.Job_All_PdfPrinter, NameOf(pdf));
            if (written.Select(w => w.Language).Distinct().Count() > 1) return JobStrings.Job_All_MixedLanguages;
        }
        return null;
    }

    /// <summary>Die Drucker, die ein Auftrag erreicht, solange keiner ausfällt: der Drucker selbst, von einer Gruppe das erste Mitglied, reihum alle.</summary>
    private static IEnumerable<PrinterDefinition> Receivers(PrinterDefinition printer, IReadOnlyList<PrinterDefinition>? directory)
    {
        if (printer.Kind != PrinterKind.Group) return [printer];
        var members = Devices.PrinterGroups.Listed(printer, directory);
        return printer.GroupMode == PrinterGroupMode.RoundRobin ? members : members.Take(1);
    }

    private static string NameOf(PrinterDefinition printer) => string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;

    /// <summary>
    /// Der Drucker, für den <see cref="Check"/> prüft: bei einer Gruppe ihr erstes Mitglied – scheitern dort die Daten, druckt die
    /// Gruppe nicht (<see cref="PrintService"/>) –, sonst der Drucker selbst.
    /// </summary>
    public static PrinterDefinition CheckedPrinter(PrinterDefinition printer, IReadOnlyList<PrinterDefinition>? directory)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return printer.Kind == PrinterKind.Group && Devices.PrinterGroups.Listed(printer, directory) is [var first, ..] ? first : printer;
    }

    /// <summary>Nimmt das nächste Etikett auf; das folgende zählt nach ihm weiter.</summary>
    public void Add(LabelSequenceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _items.Add(item);
        Chain.Advance(item.Data);
    }

    /// <summary>Übernimmt den Auftrag des Etiketts <paramref name="index"/> mit dem Nachweis der beantworteten Rückfragen.</summary>
    public void Approve(int index, PrintJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _items[index] = _items[index] with { Job = job };
    }

    /// <summary>
    /// Prüft vor dem Senden jedes Etikett so, wie es sein Drucker bekäme (<see cref="CheckedPrinter"/>): Die Daten entstehen einmal zur
    /// Probe, gesendet wird nichts. Leer = alle in Ordnung. Den Inhalt der Objekte prüft Raster nicht (ein falscher Barcode fehlte
    /// auf dem Bild) – das macht der Aufrufer wie bei einem einzelnen Etikett.
    /// </summary>
    /// <param name="directory">Die eingerichteten Drucker (Mitglieder von Gruppen); null = die des Programms.</param>
    /// <param name="checking">Meldet die Stelle des Etiketts, das gerade geprüft wird; null = nichts.</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public IReadOnlyList<LabelSequenceProblem> Check(IReadOnlyList<PrinterDefinition>? directory, Action<int>? checking, CancellationToken ct)
    {
        var problems = new List<LabelSequenceProblem>();
        for (int i = 0; i < _items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            checking?.Invoke(i);
            if (Check(_items[i], _items[i].Printer is { } printer ? CheckedPrinter(printer, directory) : null, ct) is { Count: > 0 } errors) problems.Add(new LabelSequenceProblem(i, errors));
        }
        return problems;
    }

    private static IReadOnlyList<DataError> Check(LabelSequenceItem item, PrinterDefinition? printer, CancellationToken ct)
    {
        try
        {
            if (PrinterLanguages.Conflict(item.Job.Document, printer) is { } conflict) return [new DataError(null, null, conflict)];
            var language = PrinterLanguages.Resolve(item.Job.Document, printer);
            // Raster: Menge, Einrichtung und Daten; die Seiten entstehen erst beim Druck
            if (!PrinterLanguages.IsRaw(language)) Languages.Raster.RasterPrinting.Prepare(item.Job, item.Data.Engine, PrintStrings.Print_Service_JobName, ct);
            else PrinterLanguages.WriteJobBytes(item.Job, item.Data.Engine, language, ZplWriter.MaxJobBytes, ct, null, printer is null ? null : PrinterProfiles.For(printer));
            return [];
        }
        catch (ZplException ex)
        {
            return ex.Errors.Count > 0 ? ex.Errors : [new DataError(null, null, ex.Message)];
        }
        catch (InsufficientMemoryException ex)
        {
            return [new DataError(null, null, ex.Message)];
        }
        catch (OutOfMemoryException)
        {
            return [new DataError(null, null, PrintStrings.Print_Service_OutOfMemory)];
        }
    }

    /// <summary>
    /// Sendet die Etiketten der Reihe nach mit <paramref name="print"/>, jedes an seinen Drucker, und schließt es danach ab. Eine
    /// Datei, die schon ein Etikett der Folge enthält, bekommt die weiteren dahinter (<see cref="SequenceState"/>). Wirft nicht bei
    /// Abbruch (steht im Ergebnis).
    /// </summary>
    /// <param name="print">Der Druckweg eines Auftrags (<see cref="IPrintService.PrintAsync"/>).</param>
    /// <param name="sending">Meldet die Stelle des Etiketts, das gerade gesendet wird; null = nichts.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task<LabelSequenceResult> SendAsync(Func<PrintJob, PrinterDefinition, CancellationToken, Task<PrintResult>> print, Action<int>? sending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(print);
        var sent = new List<PrintResult>(_items.Count);
        var shared = new SequenceState();
        try
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var printer = item.Printer ?? throw new InvalidOperationException("Etikett ohne Drucker in der Folge.");
                PrintResult result;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    sending?.Invoke(i);
                    result = await print(item.Job with { Sequence = shared }, printer, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
                {
                    var state = SendStates.Of(ex);
                    Settle(i, state);
                    string message = Format(JobStrings.Job_All_Cancelled, sent.Count, _items.Count);
                    if (state != SendState.NotSent) message += " " + Format(JobStrings.Job_All_CancelledUnclear, item.Title);
                    return new LabelSequenceResult { Sent = sent, Total = _items.Count, Canceled = ex, Message = message };
                }
                catch (Exception ex)
                {
                    Settle(i, SendStates.Of(ex));
                    throw;
                }
                Settle(i, result.SendState);
                if (!result.Success)
                    return new LabelSequenceResult
                    {
                        Sent = sent, Total = _items.Count, Failure = result,
                        Message = Format(JobStrings.Job_All_Stopped, sent.Count, _items.Count, item.Title, result.Message),
                    };
                sent.Add(result);
            }
            return new LabelSequenceResult { Sent = sent, Total = _items.Count, Message = Done(sent) };
        }
        finally
        {
            Abort();
        }
    }

    /// <summary>Die Etiketten sind ohne Druckdienst geschrieben (Druck in Datei, PDF): alle auf einmal abschließen.</summary>
    public void Settle(SendState state)
    {
        if (state == SendState.NotSent) Abort();
        else
            while (_settled < _items.Count) Settle(_settled, state);
    }

    /// <summary>Gibt die reservierten Zähler aller Etiketten zurück, die nicht gesendet sind (nach dem Senden ohne Wirkung).</summary>
    public void Abort()
    {
        for (int i = _items.Count - 1; i >= _settled; i--) _items[i].Data.Abort();
        _settled = _items.Count;
    }

    private void Settle(int index, SendState state)
    {
        // Ist sicher nichts gesendet, geben die folgenden zuerst zurück (Abort), sonst bliebe die Nummer verbraucht
        if (state == SendState.NotSent) return;
        Used = _settled = index + 1;
        try
        {
            _items[index].Data.Settle(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: gemerkte Werte nicht geschrieben: {ex.Message}");
            Notes.Add(ex.Message);
        }
    }

    /// <summary>Probleme nach dem Senden, die nichts am Druck ändern (gemerkte Werte nicht geschrieben).</summary>
    public IList<string> Notes { get; } = [];

    /// <summary>Alles gesendet: je Drucker die Anzahl wie bei einem Auftrag, dazu, was der Druckdienst über einzelne Etiketten meldet (jede Zeile einmal).</summary>
    private string Done(List<PrintResult> sent)
    {
        var lines = _items.GroupBy(i => i.Printer!).Select(g => g.Key.Kind == PrinterKind.File
            ? PrinterLanguages.SavedMessage(g.Sum(i => i.LabelCount), g.Key.Address ?? "", PrinterLanguages.Resolve(g.First().Job.Document, g.Key))
            : Format(PrintStrings.Print_Service_Sent, g.Sum(i => i.LabelCount), NameOf(g.Key))).ToList();
        for (int i = 0; i < sent.Count; i++)
        {
            // Meldet der Drucker nach dem Senden einen Fehler, steht das in der ersten Zeile; Hinweise stehen darunter
            if (sent[i].PrinterState == PrinterState.Error) lines.Add(Format(JobStrings.Job_All_At, _items[i].Title, sent[i].Message));
            else lines.AddRange(sent[i].Message.ReplaceLineEndings("\n").Split('\n').Skip(1));
        }
        return string.Join(Environment.NewLine, lines.Distinct(StringComparer.Ordinal));
    }

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
