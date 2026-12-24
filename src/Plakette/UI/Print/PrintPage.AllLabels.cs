// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;
using Plakette.UI.Catalog;
using Plakette.UI.Export;
using Plakette.UI.Print;

namespace Plakette.UI.Pages;

// Dateien mit mehreren Etiketten (z. B. ein PDF mit einem Etikett je Seite): das Feld „Etikett der Datei“ oben auf der Seite, in
// beiden Ansichten, und der Druck aller Etiketten als Folge einzelner Aufträge (LabelSequence)
public partial class PrintPage
{
    /// <summary>Höchstens so viele Hinweise stehen bei „Alle Etiketten“ unter dem Drucker, dann folgt ihre Zahl.</summary>
    private const int MaxNotices = 6;

    private bool _allLabels;
    private int _labelIndex;
    // Das Etikett in der Vorschau bei „Alle Etiketten“ und die Stelle darin
    private int _shownLabel;
    private int _shownIndex;
    private long _previewTotal;
    private DataContext? _shownContext;
    private bool _syncingLabels;

    /// <summary>Druckt die Seite alle Etiketten der Datei?</summary>
    internal bool AllLabels => _allLabels && LabelCount > 1;

    private int LabelCount => Math.Max(1, (State.Document.Labels ?? []).Count(l => l is not null));

    /// <summary>
    /// Das Etikett der Datei, das gedruckt wird (B10: auswählbar, wenn die Datei mehrere hat); bei „Alle Etiketten“ das in der
    /// Vorschau gezeigte.
    /// </summary>
    internal LabelDocument SourceDocument => LabelAt(AllLabels ? Math.Min(_shownLabel, LabelCount - 1) : _labelIndex);

    /// <summary>Die Etiketten des Auftrags: eines oder alle der Datei.</summary>
    internal IReadOnlyList<LabelDocument> JobLabels => AllLabels ? LabelSequence.Split(State.Document) : [SourceDocument];

    /// <summary>Die Stelle der Vorschau im gezeigten Etikett.</summary>
    private int LabelPreviewIndex => AllLabels ? _shownIndex : _previewIndex;

    /// <summary>Das erste Etikett ist die Datei selbst (wie bei einer Datei mit einem Etikett), jedes andere ein eigenes Dokument.</summary>
    private LabelDocument LabelAt(int index) => index > 0 && index < LabelCount ? JobPreparation.ForLabel(State.Document, index) : State.Document;

    /// <summary>
    /// Welche Etiketten gelten: die Wahl des Benutzers; ohne Wahl nach dem Import mehrerer Seiten alle, sonst das im Designer gezeigte
    /// (<see cref="DocumentTab.PrintChoice"/>).
    /// </summary>
    private void ChooseLabels()
    {
        int count = LabelCount, shown = DesignerLabel;
        var choice = count > 1 ? State.ActiveTab.PrintChoice : null;
        bool all = choice is { All: true };
        int index = choice is { All: false } own && own.ShownThen == shown && own.Index < count ? own.Index : shown;
        if (all == _allLabels && index == _labelIndex) return;
        _allLabels = all;
        _labelIndex = index;
        _previewIndex = 0;
    }

    private int DesignerLabel => Math.Clamp(State.DesignerLabel?.Invoke() ?? 0, 0, LabelCount - 1);

    /// <summary>Füllt das Feld „Etikett der Datei“; bei einer Datei mit einem Etikett ist es verborgen.</summary>
    private void SyncLabelBox()
    {
        int count = LabelCount;
        LabelField.IsVisible = count > 1;
        PerLabelText.IsVisible = AllLabels;
        List<string> items = count > 1 ? [Format(JobStrings.Job_All_Option, count), .. Enumerable.Range(0, count).Select(LabelName)] : [];
        _syncingLabels = true;
        try
        {
            if (LabelBox.ItemsSource is not List<string> current || !current.SequenceEqual(items)) LabelBox.ItemsSource = items;
            LabelBox.SelectedIndex = count > 1 ? AllLabels ? 0 : _labelIndex + 1 : -1;
        }
        finally
        {
            _syncingLabels = false;
        }
    }

    private void Label_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingLabels || State is null || LabelBox.SelectedIndex < 0) return;
        ChooseLabel(LabelBox.SelectedIndex == 0 ? null : LabelBox.SelectedIndex - 1);
    }

    /// <summary>Wahl des Benutzers: ein Etikett (0-basiert) oder null = alle; sie bleibt beim Reiter.</summary>
    internal void ChooseLabel(int? index)
    {
        State.ActiveTab.PrintChoice = new PrintLabelChoice(index is null, index ?? 0, DesignerLabel);
        SyncDocument();
        RequestRefresh();
    }

    /// <summary>Name des Etiketts der Datei, ohne Namen „Etikett 2“.</summary>
    private string LabelName(int index)
    {
        string? name = (State.Document.Labels ?? []).Where(l => l is not null).ElementAtOrDefault(index)?.Name;
        return string.IsNullOrWhiteSpace(name) ? Format(JobStrings.Job_Page_LabelNumber, index + 1) : name.Trim();
    }

    private string AtLabel(int index, string message) => Format(JobStrings.Job_All_At, LabelSequence.Title(LabelAt(index), index), message);

    /// <summary>Die Eingabekarten eines Etiketts; null = alle (die Seite druckt eines).</summary>
    private IEnumerable<InputCard> CardsOf(int? label) => label is { } index ? _cards.Where(c => c.Labels.Contains(index)) : _cards.DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gibt die Karte dem Etikett <paramref name="label"/> einen Wert? Ein Zähler, der seinen letzten Wert merkt, beginnt nur mit einer
    /// eingegebenen Nummer und nur im ersten Etikett damit; in den übrigen zählt er weiter (<see cref="SequenceCounters"/>). null = ein
    /// einzelnes Etikett.
    /// </summary>
    /// <param name="shown">
    /// Für die Vorschau: Zählt die Setzerei, gilt auch ihre gezeigte nächste Nummer. Was dieser Computer druckt oder in eine Datei schreibt,
    /// zählt ohne Eingabe immer mit seinem eigenen Stand.
    /// </param>
    private bool Starts(InputCard card, int? label, bool shown) =>
        !card.ShowsNext || ((card.IsEntered || shown && ServerCounts) && (label is not { } index || index == card.Labels.Min()));

    /// <summary>
    /// Schlüssel, unter denen eingegebene Werte den Neubau der Karten überstehen: der Name, bei mehreren gleichen mit ihrer Nummer
    /// (verschiedene Variablen gleichen Namens in mehreren Etiketten).
    /// </summary>
    private static Func<string, string> CardKeys()
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return name =>
        {
            int number = seen[name] = seen.GetValueOrDefault(name) + 1;
            return number == 1 ? name : name + "\u001F" + number;
        };
    }

    /// <summary>„Etikett 2 „Adresse““ bzw. mehrere, für eine Karte, nach deren Wert nicht alle Etiketten fragen.</summary>
    private static string Scope(IReadOnlyList<LabelDocument> labels, InputCard card)
    {
        var titles = card.Labels.Order().Select(i => LabelSequence.Title(labels[i], i)).ToList();
        return string.Join(", ", titles.Take(3)) + (titles.Count > 3 ? " …" : "");
    }

    // ================= Prüfen und Vorschau =================

    /// <summary>
    /// <see cref="RefreshNow"/> für alle Etiketten: Daten jedes Etiketts, Objekte nur des gezeigten (die übrigen prüft der Druck vor
    /// dem Senden); die Vorschau blättert über alle. Zähler, die nach dem Druck gemerkt werden, zählen wie im Druck weiter.
    /// </summary>
    private void RefreshAllLabels()
    {
        var labels = JobLabels;
        ShowServerParts();
        SyncServerDefaults();
        _previewTime = Clock.Now;
        ShowNextNumbers();
        _databaseJob = null;
        _quantityResult = null;
        _quantityNote.IsVisible = false;
        QuantityBox.IsEnabled = true;
        bool amountErrors = ShowAmountErrors();
        int count = Quantity ?? 1, copies = Copies ?? 1;
        var clock = new FixedClock(_previewTime);
        var errors = new List<(int? Label, DataError Error)>();
        // Ein gemerkter Zähler, der in den Etiketten verschieden zählt: nur einzeln, sonst käme eine Nummer doppelt vor
        var counters = new SequenceCounters(labels);
        if (counters.Refusal() is { } refusal) errors.Add((null, new DataError(null, null, refusal)));
        var data = new List<(LabelDataEngine Engine, DataContext Context, int? Pages)>(labels.Count);
        var chain = new DataJobChain();
        _previewTotal = 0;
        for (int i = 0; i < labels.Count; i++)
        {
            var (engine, context) = PreviewData(labels[i], i, count, copies, clock, chain);
            if (DatabaseJob.HasDatabases(labels[i])) errors.Add((i, new DataError(null, null, JobStrings.Job_All_Database)));
            else errors.AddRange(engine.Validate(count).Select(e => ((int?)i, e)));
            int? pages = PreviewPages(labels[i]);
            data.Add((engine, context, pages));
            _previewTotal += pages ?? count;
        }
        PreviewCount = (int)Math.Min(_previewTotal, MaxPreviewLabels);
        _previewIndex = Math.Clamp(_previewIndex, 0, PreviewCount - 1);
        (_shownLabel, _shownIndex) = (0, _previewIndex);
        while (_shownLabel < data.Count - 1 && _shownIndex >= (data[_shownLabel].Pages ?? count)) _shownIndex -= data[_shownLabel++].Pages ?? count;

        var document = labels[_shownLabel];
        var shown = data[_shownLabel];
        _previewEngine = shown.Engine;
        _shownContext = shown.Context;
        PreviewValues = shown.Engine.Resolve(shown.Pages is null ? _shownIndex : 0);
        errors.AddRange(ShownErrors(document, PreviewValues, [.. errors.Where(e => e.Label == _shownLabel).Select(e => e.Error)]).Select(e => ((int?)_shownLabel, e)));
        ShowErrors(errors);
        HasErrors |= amountErrors;
        RenderPreview(document);
        UpdateDpiNotice(labels);
        UpdateState();
    }

    private (LabelDataEngine Engine, DataContext Context) PreviewData(LabelDocument document, int index, int count, int copies, IClock clock, DataJobChain chain)
    {
        Dictionary<string, string> prompts = PromptValues(index, shown: true);
        Dictionary<string, long> starts = CounterStarts(index, shown: true);
        if ((document.Variables ?? []).Any(v => v is GlobalVariableReference || v?.RememberLastValue == true))
        {
            try
            {
                var job = DataJob.Prepare(document, count, copies, prompts, starts, clock, DataOptions() with { Chain = chain, Preview = true }, reserve: false);
                chain.Advance(job);
                return (job.Engine, job.Context);
            }
            catch (GlobalVariableException ex)
            {
                // Wie bei einem Etikett: ohne die globalen Variablen, die Daten-Engine nennt sie dann als nicht geladen
                Trace.TraceWarning($"Plakette: globale Variablen für die Vorschau nicht lesbar: {ex.Message}");
            }
        }
        var context = DataJob.PreviewContext(document, DataOptions()) with { Quantity = count, Copies = copies };
        return (new LabelDataEngine(document, prompts, starts, clock, context), context);
    }

    /// <summary>
    /// Warum die Etiketten nicht zusammen in eine Datei mit Druckdaten passen: PDF lässt sich nicht aneinanderhängen, und eine Datei
    /// hat eine Druckersprache. null = sie passen.
    /// </summary>
    private string? AllFileRefusal(IReadOnlyList<LabelDocument> labels)
    {
        var languages = labels.Select(l => PrinterLanguages.Resolve(l, FilePrinterFor(l))).Distinct().ToList();
        return languages.Any(l => !PrinterLanguages.IsRaw(l)) ? JobStrings.Job_All_UseSavePdf : languages.Count > 1 ? JobStrings.Job_All_MixedLanguages : null;
    }

    // ================= Drucken =================

    /// <summary>Ein Etikett für die Etikett-Prüfung vor dem Druck.</summary>
    private PrintCheckTarget CheckTarget(LabelDocument document, int index, IReadOnlyDictionary<string, string> prompts) =>
        new(() => LabelAt(index), index, AllLabels ? LabelSequence.Title(document, index) : null, DataJob.PreviewContext(document, DataOptions()) with { Databases = _databaseJob }, prompts);

    /// <summary>
    /// Die Datei zu einem einzelnen Etikett für Freigabesperre (sie gibt Dateien frei) und Druckprotokoll (es legt Dateien ab); sonst
    /// null. Eine Kopie, denn der Designer darf während des Drucks weiterarbeiten.
    /// </summary>
    private JobSource? FileOfLabel() =>
        _labelIndex > 0 && Core.Production.ProductionMonitor.Current?.Settings is { ApprovalLock: true } or { LogEnabled: true }
            ? new JobSource(JobPreparation.Copy(State.Document), _labelIndex) : null;

    /// <summary>Alle Etiketten, vorbereitet; <paramref name="Content"/> nennt den Stand der Datei, aus dem sie stammen.</summary>
    private sealed record PreparedLabels(LabelSequence Sequence, LabelDocument File, IClock Clock, byte[] Content, EnteredStarts Entered);

    /// <summary>
    /// Wie <see cref="Prepare"/> für alle Etiketten der Datei: eine Kopie, ein Zeitpunkt, je Etikett ein Auftrag mit reservierten
    /// Zählern. Null bei Fehlern (sie stehen auf der Seite, dazu eine Meldung).
    /// </summary>
    /// <param name="printer">Der Drucker; null = Druck in Datei.</param>
    private PreparedLabels? PrepareAll(PrinterDefinition? printer)
    {
        RefreshNow();
        if (HasErrors || Quantity is not { } quantity || Copies is not { } copies)
        {
            State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
            return null;
        }
        LabelDocument file;
        byte[] content;
        try
        {
            string json = LabelFile.Serialize(State.Document);
            content = ContentHash(json);
            file = JobPreparation.Snapshot(State.Document, json);
        }
        catch (Exception ex) when (ex is LabelFileException or JsonException or NotSupportedException or ArgumentException)
        {
            Trace.TraceError($"Plakette: Etiketten für den Druck nicht kopierbar: {ex}");
            State.Report(NoticeKind.Error, Format(PrintStrings.Print_Service_Unexpected, ex.GetType().Name));
            return null;
        }
        // Derselbe Zeitpunkt wie in der eben geprüften Vorschau
        var clock = new FixedClock(_previewTime);
        var settings = CurrentJobSettings();
        var sequence = new LabelSequence();
        var entered = EnteredNumbers();
        var options = DataOptions() with { Chain = sequence.Chain, StartOnce = entered.Names };
        var errors = new List<(int? Label, DataError Error)>();
        var labels = LabelSequence.Split(file);
        try
        {
            for (int i = 0; i < labels.Count; i++)
            {
                var document = JobPreparation.ApplyOverrides(labels[i], settings.Overrides);
                Dictionary<string, string> prompts = PromptValues(i);
                Dictionary<string, long> starts = CounterStarts(i);
                var data = DataJob.Prepare(document, quantity, copies, prompts, starts, clock, options, reserve: true);
                sequence.Add(new LabelSequenceItem(LabelSequence.Title(labels[i], i), new PrintJob(document, quantity, copies, prompts, starts)
                {
                    Data = data.Context,
                    Settings = settings with { SectionComments = PrintsToFile && document.Setup.Print?.Batch is not null },
                    Source = new JobSource(file, i),
                }, data, printer));
                errors.AddRange(data.Engine.Validate(quantity).Select(e => ((int?)i, e)));
            }
        }
        catch (GlobalVariableException ex)
        {
            sequence.Abort();
            State.Report(NoticeKind.Error, ex.Message);
            return null;
        }
        if (errors.Count > 0)
        {
            sequence.Abort();
            ShowErrors(errors);
            UpdateState();
            State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
            return null;
        }
        return new PreparedLabels(sequence, file, clock, content, entered);
    }

    /// <summary>Druckt alle Etiketten der Datei: dieselben Rückfragen wie bei einem, dann alle prüfen, dann der Reihe nach senden.</summary>
    private async Task PrintAllCoreAsync()
    {
        if (SelectedPrinter is not { } printer)
        {
            State.Report(NoticeKind.Warning, PrintStrings.Print_Page_NoPrinterTitle);
            return;
        }
        if (!await Devices.SerialInputUi.ReadAtPrintAsync(_cards, State)) return;
        RefreshNow();
        if (!HasErrors && !await PrintCheck.AllowAsync(this, State, [.. JobLabels.Select((l, i) => CheckTarget(l, i, PromptValues(i)))], new FixedClock(_previewTime))) return;
        if (LabelSequence.Refusal(JobLabels, printer, State.Settings.Printers) is { } refusal)
        {
            State.Report(NoticeKind.Error, refusal);
            return;
        }
        if (PrepareAll(printer) is not { } prepared) return;
        var sequence = prepared.Sequence;
        try
        {
            if (!await Options.PrintChecks.AllowAsync(this, State, printer, [.. sequence.Items.Select(i => i.Job)])) return;
            for (int i = 0; i < sequence.Items.Count; i++)
            {
                if (await ConfirmJobAsync(sequence.Items[i].Job) is not { } approved) return;
                sequence.Approve(i, approved);
            }
            using var busy = StartBusy(PrintStrings.Print_Page_Printing);
            try
            {
                var directory = State.Settings.Printers;
                var problems = await Task.Run(() => CheckAll(sequence, directory, Progress(JobStrings.Job_All_Checking, sequence), busy.Token), busy.Token);
                if (problems.Count > 0)
                {
                    ShowAllErrors(prepared, problems);
                    State.Report(NoticeKind.Error, Format(PrintStrings.Print_Service_NotPrinted,
                        string.Join(Environment.NewLine, problems.Take(MaxNotices).Select(p => Format(JobStrings.Job_All_At, sequence.Items[p.Label].Title, p.Error.Message)))));
                    return;
                }
                var service = CreatePrintService(prepared.Clock);
                var result = await sequence.SendAsync(service.PrintAsync, Progress(JobStrings.Job_All_Sending, sequence), busy.Token);
                State.Report(result.Failure is not null ? NoticeKind.Error : result.Canceled is not null || result.Warnings.Count > 0 ? NoticeKind.Warning : NoticeKind.Success,
                    string.Join(Environment.NewLine, [result.Message, .. result.Warnings.Select(w => w.Message)]));
            }
            catch (OperationCanceledException) when (busy.Token.IsCancellationRequested)
            {
                // Beim Prüfen abgebrochen: nichts gesendet
                State.Report(NoticeKind.Warning, Format(JobStrings.Job_All_Cancelled, 0, sequence.Items.Count));
            }
            finally
            {
                EndBusy();
            }
        }
        finally
        {
            sequence.Abort();
            NumbersUsed(prepared.Entered, sequence.Used);
        }
    }

    /// <summary>Zeigt in der Zusammenfassung, das wievielte Etikett gerade dran ist (Aufruf aus dem Hintergrund).</summary>
    private Action<int> Progress(string pattern, LabelSequence sequence) => index => Dispatcher.UIThread.Post(() =>
    {
        if (IsBusy) SummaryText.Text = Format(pattern, index + 1, sequence.Items.Count);
    });

    /// <summary>
    /// Die Fehler aller Etiketten vor dem Senden: Scheitert die Probe, jedes Objekt für sich (der Erzeuger bricht beim ersten ab). Raster
    /// prüft Inhalte beim Zeichnen nicht – dort immer.
    /// </summary>
    private static List<(int Label, DataError Error)> CheckAll(LabelSequence sequence, IReadOnlyList<PrinterDefinition> directory, Action<int> checking, CancellationToken ct)
    {
        var failed = sequence.Check(directory, checking, ct).ToDictionary(p => p.Index, p => p.Errors);
        var errors = new List<(int Label, DataError Error)>();
        for (int i = 0; i < sequence.Items.Count; i++)
        {
            var (job, data) = (sequence.Items[i].Job, sequence.Items[i].Data);
            var known = failed.GetValueOrDefault(i) ?? [];
            if (known.Count == 0 && PrinterLanguages.IsRaw(PrinterLanguages.Resolve(job.Document, LabelSequence.CheckedPrinter(sequence.Items[i].Printer!, directory)))) continue;
            var objects = LabelCommand.CheckItems(job.Document, data.Engine, job.Quantity, [], ct);
            errors.AddRange((objects.Count > 0 ? objects : known).Select(e => (i, e)));
        }
        return errors;
    }

    /// <summary>Zeigt die Fehler in der Liste, solange noch dieselbe Datei im selben Stand offen ist (<see cref="ShowJobErrors"/>).</summary>
    private void ShowAllErrors(PreparedLabels prepared, IReadOnlyList<(int Label, DataError Error)> errors)
    {
        if (AllLabels && SameContent(State.Document, prepared.Content)) ShowErrors([.. errors.Select(e => ((int?)e.Label, e.Error))]);
        else RefreshNow();
        UpdateState();
    }

    // ================= In eine Datei =================

    /// <summary>Druckdaten aller Etiketten hintereinander in <paramref name="path"/>; bei einem Fehler wird nichts geschrieben.</summary>
    private async Task SaveAllCoreAsync(string path)
    {
        if (AllFileRefusal(JobLabels) is { } refusal)
        {
            State.Report(NoticeKind.Error, refusal);
            return;
        }
        if (PrepareAll(printer: null) is not { } prepared) return;
        var sequence = prepared.Sequence;
        var language = FileLanguage;
        var targets = sequence.Items.Select(i => FilePrinterFor(i.Job.Document)).ToList();
        using var busy = StartBusy(LanguageText(language, PrintStrings.Print_Page_Saving, DeviceStrings.Device_File_Saving));
        var token = busy.Token;
        try
        {
            var warnings = new List<PrintWarning>();
            var errors = new List<(int Label, DataError Error)>();
            using var data = new MemoryStream();
            await Task.Run(() =>
            {
                for (int i = 0; i < sequence.Items.Count; i++)
                {
                    var item = sequence.Items[i];
                    try
                    {
                        data.Write(PrinterLanguages.ConvertJobBytes(item.Job, item.Data.Engine, ZplWriter.MaxJobBytes - data.Length, token, language,
                            targets[i] is { } printer ? PrinterProfiles.For(printer) : null, warnings));
                    }
                    catch (ZplException ex)
                    {
                        errors.AddRange((ex.Errors.Count > 0 ? ex.Errors : [new DataError(null, null, ex.Message)]).Select(e => (i, e)));
                    }
                }
            }, token);
            if (errors.Count > 0)
            {
                ShowAllErrors(prepared, errors);
                State.Report(NoticeKind.Error, Format(PrintStrings.Print_Page_NotSaved,
                    string.Join(Environment.NewLine, errors.Take(MaxNotices).Select(e => Format(JobStrings.Job_All_At, sequence.Items[e.Label].Title, e.Error.Message)))));
                return;
            }
            if (AppendsToFile(sequence.Items[0].Job.Settings, language)) await FileTransport.AppendAsync(path, data.ToArray(), token);
            else await FileTransport.WriteAsync(path, data.ToArray(), token);
            sequence.Settle(SendState.Sent);
            State.Report(warnings.Count > 0 ? NoticeKind.Warning : NoticeKind.Success, string.Join(Environment.NewLine,
                [PrinterLanguages.SavedMessage(sequence.LabelCount, path, language), .. warnings.Distinct().Select(w => w.Message)]));
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested)
        {
            sequence.Settle(SendStates.Of(ex));
            State.Report(NoticeKind.Warning, LanguageText(language, PrintStrings.Print_Page_SaveCancelled, DeviceStrings.Device_File_SaveCancelled));
        }
        catch (Exception ex) when (ex is IOException or InsufficientMemoryException)
        {
            sequence.Settle(SendStates.Of(ex));
            State.Report(NoticeKind.Error, ex.Message);
        }
        catch (OutOfMemoryException)
        {
            State.Report(NoticeKind.Error, PrintStrings.Print_Service_OutOfMemory);
        }
        finally
        {
            sequence.Abort();
            NumbersUsed(prepared.Entered, sequence.Used);
            EndBusy();
        }
    }

    /// <summary>Alle Etiketten als ein PDF, je Etikett (und Kopie) eine Seite in seiner Größe.</summary>
    private async Task SavePdfAllCoreAsync(string path, ExportRequest request)
    {
        if (PrepareAll(printer: null) is not { } prepared) return;
        var sequence = prepared.Sequence;
        using var busy = StartBusy(ExportStrings.Export_Print_Saving);
        var token = busy.Token;
        try
        {
            var labels = await Task.Run(() =>
            {
                var list = new List<ExportLabel>();
                for (int i = 0; i < sequence.Items.Count; i++)
                    for (int n = 0; n < sequence.Items[i].Job.Quantity; n++)
                    {
                        token.ThrowIfCancellationRequested();
                        var data = sequence.Items[i].Data.Engine.Resolve(n);
                        for (int c = 0; c < sequence.Items[i].Job.Copies; c++) list.Add(new ExportLabel(i, data));
                    }
                return (IReadOnlyList<ExportLabel>)list;
            }, token);
            if (await ExportFiles.WriteAsync(State, request.Exporter, prepared.File, path, ExportFiles.Options(request, labels), token) is not null) sequence.Settle(SendState.Sent);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            State.Report(NoticeKind.Warning, PrintStrings.Print_Page_SaveCancelled);
        }
        finally
        {
            sequence.Abort();
            NumbersUsed(prepared.Entered, sequence.Used);
            EndBusy();
        }
    }
}
