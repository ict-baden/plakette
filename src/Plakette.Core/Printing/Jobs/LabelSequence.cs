// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Model;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;

namespace Plakette.Core.Printing.Jobs;

/// <summary>
/// Woher das Etikett eines Auftrags stammt, wenn die Datei mehrere hat: Die Freigabesperre gibt ganze Dateien frei
/// (<see cref="Production.ProductionMonitor.Check"/>), gedruckt und protokolliert wird das einzelne Etikett.
/// </summary>
/// <param name="File">Die ganze Datei.</param>
/// <param name="Index">Stelle des Etiketts in der Datei (0-basiert, <see cref="JobPreparation.ForLabel"/>).</param>
public sealed record JobSource(LabelDocument File, int Index);

/// <summary>Ein Etikett einer Folge, fertig vorbereitet.</summary>
/// <param name="Title">Das Etikett in Meldungen (<see cref="LabelSequence.Title"/>).</param>
/// <param name="Job">Der Auftrag dieses Etiketts.</param>
/// <param name="Data">Seine Daten mit den reservierten Zählern.</param>
public sealed record LabelSequenceItem(string Title, PrintJob Job, DataJob Data)
{
    /// <summary>Gedruckte Etiketten dieses Auftrags (Menge × Kopien).</summary>
    public long LabelCount => (long)Job.Quantity * Job.Copies;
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

    /// <summary>
    /// Warum <paramref name="printer"/> nicht alle Etiketten einer Datei auf einmal drucken kann (übersetzt); null = er kann. Ein
    /// Datei-Drucker, der ein PDF schreibt (Raster), ersetzte die Datei bei jedem Etikett.
    /// </summary>
    public static string? Refusal(IEnumerable<LabelDocument> labels, PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(printer);
        return printer.Kind == PrinterKind.File && labels.Any(l => !PrinterLanguages.IsRaw(PrinterLanguages.Resolve(l, printer)))
            ? Format(JobStrings.Job_All_PdfPrinter, string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name)
            : null;
    }

    /// <summary>
    /// Der Drucker, für den <see cref="Check"/> prüft: bei einer Gruppe ihr erstes Mitglied – scheitern dort die Daten, druckt die
    /// Gruppe nicht (<see cref="PrintService"/>) –, sonst der Drucker selbst.
    /// </summary>
    public static PrinterDefinition CheckedPrinter(PrinterDefinition printer, IReadOnlyList<PrinterDefinition> directory)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return printer.Kind == PrinterKind.Group ? Devices.PrinterGroups.Members(printer, directory) is [var first, ..] ? first : printer : printer;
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
    /// Prüft vor dem Senden jedes Etikett so, wie es <paramref name="printer"/> bekäme: Die Daten entstehen einmal zur Probe, gesendet
    /// wird nichts. Leer = alle in Ordnung. Den Inhalt der Objekte prüft Raster nicht (ein falscher Barcode fehlte auf dem Bild) –
    /// das macht der Aufrufer wie bei einem einzelnen Etikett.
    /// </summary>
    /// <param name="printer">Der Drucker (<see cref="CheckedPrinter"/>); null = Druck in Datei.</param>
    /// <param name="checking">Meldet die Stelle des Etiketts, das gerade geprüft wird; null = nichts.</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public IReadOnlyList<LabelSequenceProblem> Check(PrinterDefinition? printer, Action<int>? checking, CancellationToken ct)
    {
        var problems = new List<LabelSequenceProblem>();
        for (int i = 0; i < _items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            checking?.Invoke(i);
            if (Check(_items[i], printer, ct) is { Count: > 0 } errors) problems.Add(new LabelSequenceProblem(i, errors));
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
    /// Sendet die Etiketten der Reihe nach mit <paramref name="print"/> und schließt jedes danach ab. Ab dem zweiten hängt ein
    /// Datei-Drucker an seine Datei an, sonst ersetzte jedes Etikett das vorige. Wirft nicht bei Abbruch (steht im Ergebnis).
    /// </summary>
    /// <param name="print">Der Druckweg eines Auftrags (<see cref="IPrintService.PrintAsync"/>).</param>
    /// <param name="printer">Der Drucker (für die Meldung).</param>
    /// <param name="sending">Meldet die Stelle des Etiketts, das gerade gesendet wird; null = nichts.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task<LabelSequenceResult> SendAsync(Func<PrintJob, CancellationToken, Task<PrintResult>> print, PrinterDefinition printer, Action<int>? sending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(print);
        ArgumentNullException.ThrowIfNull(printer);
        var sent = new List<PrintResult>(_items.Count);
        try
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var job = i == 0 ? item.Job : item.Job with { Settings = (item.Job.Settings ?? JobSettings.Default) with { AppendToFile = true } };
                PrintResult result;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    sending?.Invoke(i);
                    result = await print(job, ct).ConfigureAwait(false);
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
            return new LabelSequenceResult { Sent = sent, Total = _items.Count, Message = Done(sent, printer) };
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
        _settled = index + 1;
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

    /// <summary>Alles gesendet: Anzahl wie bei einem Auftrag, dazu, was der Druckdienst über einzelne Etiketten meldet (jede Zeile einmal).</summary>
    private string Done(List<PrintResult> sent, PrinterDefinition printer)
    {
        long labels = LabelCount;
        string name = string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;
        var lines = new List<string>
        {
            printer.Kind == PrinterKind.File
                ? PrinterLanguages.SavedMessage(labels, printer.Address ?? "", PrinterLanguages.Resolve(_items[0].Job.Document, printer))
                : Format(PrintStrings.Print_Service_Sent, labels, name),
        };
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
