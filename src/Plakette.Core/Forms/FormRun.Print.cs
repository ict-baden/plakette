// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Settings.Policies;
using Plakette.Core.Rendering;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;
using SkiaSharp;

namespace Plakette.Core.Forms;

// Druckaktionen: Etikett öffnen, drucken, Drucker, Umleitung, Store, Vorschau, Angaben, Variante, Sitzung, Status
internal sealed partial class FormRun
{
    private static readonly UTF8Encoding Utf8 = new(false);

    // ================= Etikett öffnen =================

    private async Task OpenLabelAsync(FormAction action, int depth, CancellationToken ct)
    {
        var opened = OpenLabel(Text(action, "label"));
        var previous = context.Label;
        context.Label = opened;
        try
        {
            await ChildrenAsync(action, depth, ct).ConfigureAwait(false);
        }
        finally
        {
            context.Label = previous;
        }
    }

    /// <summary>Öffnet ein Etikett der Solution (Kennung oder Name) oder eine Etikettdatei (Pfad, relativ zur Datei).</summary>
    internal OpenedLabel OpenLabel(string reference)
    {
        if (reference.Trim().Length == 0) throw new FormActionException(FormStrings.Form_Run_LabelMissing);
        var document = session.Document;
        var label = (document.Labels ?? []).FirstOrDefault(l => l is not null
            && (string.Equals(l.Id, reference, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Name, reference, StringComparison.OrdinalIgnoreCase)));
        if (label is not null) return new OpenedLabel(SolutionOps.SingleLabel(document, label), session.DocumentPath, label.Id);
        string path = PathOf(reference);
        if (!File.Exists(path)) throw new FormActionException(Format(FormStrings.Form_Run_LabelUnknown, reference));
        try
        {
            var loaded = LabelFile.Load(path);
            // SEC-006: wie das Öffnen in der Oberfläche – eine Datei mit abgeschalteten Funktionen wird nicht geöffnet
            if (FeatureSwitches.UsedDisabled(loaded, Services.Settings ?? PrintGate.CurrentSettings) is { Count: > 0 } used)
                throw new FormActionException(Format(OptionsStrings.Options_Feature_Disabled, Path.GetFileName(path), string.Join(", ", used.Select(FeatureSwitches.DisplayName))));
            return new OpenedLabel(SolutionOps.SingleLabel(loaded, loaded.Labels[0]), path, path);
        }
        catch (LabelFileException ex)
        {
            throw new FormActionException(ex.Message);
        }
    }

    private OpenedLabel RequireLabel() => context.Label ?? throw new FormActionException(FormStrings.Form_Run_NoOpenLabel);

    // ================= Drucker =================

    private Task SetPrinter(FormAction action)
    {
        RequireLabel();
        string name = Text(action, "printer").Trim();
        context.PrinterName = name.Length == 0 ? null : name;
        if (context.PrinterName is { } printer) FindPrinter(printer);
        return Task.CompletedTask;
    }

    /// <summary>Ein eingerichteter Drucker nach Name oder Kennung.</summary>
    internal PrinterDefinition FindPrinter(string name)
    {
        var printers = Services.Printing?.Printers ?? [];
        return printers.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault(p => string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new FormActionException(Format(FormStrings.Form_Run_PrinterUnknown, name));
    }

    /// <summary>Der Drucker der Druckaktion: gesetzt, sonst der des Etiketts, sonst der Standarddrucker; null = keiner.</summary>
    internal PrinterDefinition? CurrentPrinter(OpenedLabel? opened)
    {
        if (context.PrinterName is { } name) return FindPrinter(name);
        var binding = opened?.Document.PrimaryLabel.Setup.Printer;
        if (binding is { UseDefaultPrinter: false })
        {
            var printers = Services.Printing?.Printers ?? [];
            var bound = printers.FirstOrDefault(p => binding.PrinterId is { } id && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? printers.FirstOrDefault(p => binding.PrinterName is { } n && string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase));
            if (bound is not null) return bound;
        }
        return Services.Printing?.DefaultPrinter;
    }

    private async Task RedirectToFileAsync(FormAction action, CancellationToken ct)
    {
        RequireLabel();
        if (!Services.PrintToFileAllowed) throw new FormActionException(FormStrings.Form_Run_PrintToFileDisabled);
        string file = Text(action, "fileName");
        if (Flag(action, "askFileName"))
        {
            file = await session.Host.BrowseAsync(false, "", Path.GetDirectoryName(file) ?? "", FormCatalog.ActionName(action.Type), true, ct).ConfigureAwait(false)
                ?? throw new FormAbortException();
        }
        context.OutputFile = PathOf(file);
        // Spezifikation 0.3 §4.2: schon bei der Umleitung melden, nicht erst beim Druck
        RequireNoLabelTarget(context.OutputFile);
        context.Append = Flag(action, "append");
        context.RedirectAll = Flag(action, "allFollowing");
    }

    private Task RedirectToPdf(FormAction action)
    {
        RequireLabel();
        if (Services.FindExporter("pdf") is null) throw new FormActionException(FormStrings.Form_Run_NoPdfExporter);
        context.PdfFile = PathOf(Text(action, "fileName"));
        RequireNoLabelTarget(context.PdfFile, pdf: true);
        context.PdfAppend = Flag(action, "append");
        context.PdfAll = Flag(action, "allFollowing");
        return Task.CompletedTask;
    }

    private async Task DefinePrinterSettingsAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        string name = Text(action, "printer").Trim();
        var printer = name.Length > 0 ? FindPrinter(name) : CurrentPrinter(opened) ?? throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        if (!await session.Host.EditPrinterSettingsAsync(printer.Name, ct).ConfigureAwait(false)) throw new FormAbortException();
    }

    private Task SetPrintJobName(FormAction action)
    {
        RequireLabel();
        context.JobName = Text(action, "jobName");
        return Task.CompletedTask;
    }

    private Task SetPrintParameter(FormAction action)
    {
        var setup = RequireLabel().Document.PrimaryLabel.Setup;
        string speed = Text(action, "speed").Trim(), darkness = Text(action, "darkness").Trim();
        string offsetX = Text(action, "offsetX").Trim(), offsetY = Text(action, "offsetY").Trim();
        if (speed.Length > 0) setup.SpeedIps = Math.Clamp(ParseInt(speed, "speed"), LabelValidator.MinSpeedIps, LabelValidator.MaxSpeedIps);
        if (darkness.Length > 0) setup.Darkness = Math.Clamp(ParseInt(darkness, "darkness"), 0, LabelValidator.MaxDarkness);
        if (offsetX.Length > 0) setup.OffsetXMm = Math.Clamp(ParseDouble(offsetX, "offsetX"), -LabelValidator.MaxOffsetMm, LabelValidator.MaxOffsetMm);
        if (offsetY.Length > 0) setup.OffsetYMm = Math.Clamp(ParseDouble(offsetY, "offsetY"), -LabelValidator.MaxOffsetMm, LabelValidator.MaxOffsetMm);
        string driver = Raw(action, "driverSettings").Trim();
        if (driver.Length > 0)
        {
            setup.Printer ??= new PrinterBinding();
            setup.Printer.DriverData = driver;
        }
        // Papierfächer kennen ZPL-Drucker nicht: nie still weglassen, sondern im Protokoll vermerken
        if (Text(action, "paperBin").Trim() is { Length: > 0 } bin)
            session.Log(FormTraceKind.Warning, Format(FormStrings.Form_Run_PaperBinIgnored, bin), action.Id, 0);
        return Task.CompletedTask;
    }

    private static int ParseInt(string text, string key) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n
        : throw new FormActionException(Format(FormStrings.Form_Run_NotANumber, FormCatalog.PropertyName(key), text));

    private static double ParseDouble(string text, string key) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n
        : throw new FormActionException(Format(FormStrings.Form_Run_NotANumber, FormCatalog.PropertyName(key), text));

    // ================= Drucken =================

    /// <summary>
    /// Ein vorbereiteter Auftrag: Druckdaten in der Sprache des Druckers und Daten (gemerkte Werte, globale Zähler); dazu die
    /// Profilwarnungen des Druckers (Spezifikation 0.3 §4.4) und die Werte des Formulars, mit denen er vorbereitet ist.
    /// </summary>
    private sealed record PreparedJob(byte[] Data, DataJob Values, int Quantity, IReadOnlyDictionary<string, string> Given, LabelDataEngine Engine, PrintJob? Job = null,
        IReadOnlyList<Devices.Profiles.PrintWarning>? Warnings = null);

    private async Task PrintLabelAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        string mode = Raw(action, "quantityMode");
        int copies = Amount(action, "copies", ZplWriter.MaxCopies);
        int sets = Amount(action, "sets", ZplWriter.MaxCopies);
        int skip = (int)Math.Clamp(Number(action, "skip"), 0, ZplWriter.MaxQuantity);
        string fromVariable = session.Values.Get(Raw(action, "quantityVariable")) ?? "";
        int? quantity = mode switch
        {
            // „UNLIMITED“ in der Mengenvariable bedeutet unbegrenzt (Druckvariable Menge, FO-057)
            "variable" when string.Equals(fromVariable.Trim(), "UNLIMITED", StringComparison.OrdinalIgnoreCase) => null,
            "variable" => ParseQuantity(fromVariable, "quantityVariable"),
            "unlimited" => null,
            "none" => 1,
            _ => Amount(action, "quantity", ZplWriter.MaxQuantity),
        };
        var printer = context.OutputFile is null && context.PdfFile is null ? CurrentPrinter(opened) : null;
        if (printer is null && context.OutputFile is null && context.PdfFile is null && context.SessionBuffer is null && !Distributed())
            throw new FormActionException(FormStrings.Form_Run_NoPrinter);

        if (context.PdfFile is not null)
        {
            await PrintToPdfAsync(opened, quantity ?? 1, ct).ConfigureAwait(false);
            if (!context.PdfAll) context.PdfFile = null;
            return;
        }

        // Spezifikation 0.3 §4.2: Metadaten (^FX) und leere Etiketten vorweg (^PQ) sind ZPL – ein Auftrag in einer anderen Sprache
        // bekommt sie nie als ZPL dazu. Übersprungene Etiketten bleiben dort „noch nicht gedruckt“ (§1.3, job.skippedLabels),
        // Metadaten (nur ein Kommentar im Drucker) werden mit Hinweis im Ablauf weggelassen.
        bool zpl = Printing.Languages.PrinterLanguages.SendsZpl(opened.Document, printer);
        if (skip > 0 && !zpl) throw new FormActionException(Format(PrintStrings.Print_Zpl_SettingNotYetSupported, "job.skippedLabels"));
        var job = Prepare(opened, quantity, copies, printer, ct);
        var parts = new List<byte[]>();
        var related = new List<PrintJob>();
        var warnings = new List<Devices.Profiles.PrintWarning>(job.Warnings ?? []);
        try
        {
            if (Text(action, "metadata") is { Length: > 0 } metadata)
            {
                if (zpl) parts.Add(Utf8.GetBytes("^XA^FX" + ZplWriter.Escape(metadata).Replace("^", "", StringComparison.Ordinal) + "^FS^XZ\n"));
                else session.Log(FormTraceKind.Warning, Format(DeviceStrings.Device_Form_MetadataLeftOut,
                    Printing.Languages.PrinterLanguages.DisplayName(Printing.Languages.PrinterLanguages.Resolve(opened.Document, printer))), action.Id, 0);
            }
            // Übersprungene Etiketten: leere Etiketten vorweg (angebrochene Bögen, FO-018)
            if (skip > 0) parts.Add(Utf8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"^XA^PQ{skip},0,1,Y^XZ\n")));
            if (Raw(action, "headerLabel") is { Length: > 0 } header) parts.Add(PrepareSingle(OpenLabel(Text(action, "headerLabel")), printer, related, warnings, ct));
            for (int i = 0; i < sets; i++) parts.Add(job.Data);
            if (Raw(action, "footerLabel") is { Length: > 0 }) parts.Add(PrepareSingle(OpenLabel(Text(action, "footerLabel")), printer, related, warnings, ct));
            await SettleAsync(job, () => OutputAsync(action, Concat(parts), printer, ct, job.Job, related, warnings)).ConfigureAwait(false);
            session.ResetAfterPrint();
        }
        finally
        {
            // Vor dem Senden gescheitert: Reservierung zurück (nach SettleAsync ohne Wirkung)
            job.Values.Abort();
        }
    }

    /// <summary>
    /// Gibt einen Auftrag aus und schließt seine Zähler ab (<see cref="DataJob.Settle"/>): Scheitert die Ausgabe, nachdem das
    /// Senden begonnen hat, sind die Nummern verbraucht.
    /// </summary>
    private async Task SettleAsync(PreparedJob job, Func<Task> output)
    {
        try
        {
            await output().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not FormAbortException)
        {
            Settle(job, SendStates.Of(ex));
            throw;
        }
        Settle(job, SendState.Sent);
    }

    /// <summary>Schließt die Zähler eines Auftrags ab (<see cref="FormSession.NumbersUsed"/>, wenn Nummern verbraucht sind).</summary>
    private void Settle(PreparedJob job, SendState state)
    {
        job.Values.Settle(state);
        if (state != SendState.NotSent) session.NumbersUsed(job.Values, job.Given);
    }

    private int Amount(FormAction action, string key, int max)
    {
        long n = Number(action, key);
        if (n < 1 || n > max) throw new FormActionException(Format(FormStrings.Form_Run_AmountRange, FormCatalog.PropertyName(key), n, max));
        return (int)n;
    }

    private static int ParseQuantity(string text, string key)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 1 || n > ZplWriter.MaxQuantity)
            throw new FormActionException(Format(FormStrings.Form_Run_AmountRange, FormCatalog.PropertyName(key), text, ZplWriter.MaxQuantity));
        return n;
    }

    /// <summary>
    /// Die Eingaben des Etiketts aus den Werten des Formulars (gleiche Namen). Ein gemerkter Zähler, dessen Startwert niemand eingegeben
    /// hat (<see cref="FormValues.IsStart"/>), zählt nach seinem gemerkten Wert weiter; beim Nachdruck beginnt er wie der letzte Druck.
    /// </summary>
    private (Dictionary<string, string> Prompts, Dictionary<string, long> Starts) Inputs(OpenedLabel opened) => Inputs(opened.Document, opened.Path, session.Values.Snapshot());

    private (Dictionary<string, string> Prompts, Dictionary<string, long> Starts) Inputs(LabelDocument document, string? path, Dictionary<string, string> values)
    {
        var prompts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var starts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in document.Variables ?? [])
        {
            if (variable is null || !values.TryGetValue(variable.Name, out var value)) continue;
            switch (variable)
            {
                case PromptVariable:
                    prompts[variable.Name] = value;
                    break;
                case CounterVariable { PromptForStart: true } counter:
                    if (!session.Values.IsStart(variable.Name))
                    {
                        if (!context.Reprint || session.Values.LastPrinted(variable.Name, path) is not { } last) break;
                        value = last;
                    }
                    // Über Text gezählt, gehören führende Nullen zur Nummer („0009“)
                    if (counter.Mode == CounterMode.Numeric && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)) starts[variable.Name] = start;
                    else prompts[variable.Name] = value;
                    break;
            }
        }
        return (prompts, starts);
    }

    /// <summary>Bereitet einen Auftrag vor (Datenbanken, globale Zähler, Prüfung) und erzeugt das ZPL.</summary>
    private PreparedJob Prepare(OpenedLabel opened, int? quantity, int copies, PrinterDefinition? printer, CancellationToken ct,
        Printing.Jobs.JobSettings? settings = null, LabelDocument? documentOverride = null)
    {
        var document = documentOverride ?? opened.Document;
        var given = session.Values.Snapshot();
        var (prompts, starts) = Inputs(document, opened.Path, given);
        var clock = new FixedClock(Services.Clock.Now);
        DatabaseJob? databases = null;
        if (DatabaseJob.HasDatabases(document))
        {
            databases = DatabaseJob.Load(document, Services.Databases, prompts, starts, clock, session.DatabaseSelections.Count > 0 ? session.DatabaseSelections : null, ct);
            if (databases.Errors.Count > 0) throw new FormActionException(databases.Errors[0].Message);
        }
        int count = quantity ?? (databases?.DrivesQuantity == true ? databases.LabelCount : throw new FormActionException(FormStrings.Form_Run_UnlimitedNeedsDatabase));
        if (count < 1) throw new FormActionException(FormStrings.Form_Run_NoRecords);
        string[] entered = [.. (document.Variables ?? []).OfType<CounterVariable>().Select(c => c.Name).Where(n => starts.ContainsKey(n) || prompts.ContainsKey(n))];
        var options = session.DataOptions(opened.Path) with
        {
            // Eine eingegebene Nummer gilt für einen Ablauf
            StartOnce = entered,
            Reprinted = context.Reprint ? [.. entered.Where(n => !session.Values.IsStart(n))] : [],
            SameNumber = [.. entered.Where(n => session.Values.RepeatsNumber(n, opened.Path))],
            GlobalVariablesPath = Services.GlobalVariablesPath,
            PrinterName = printer?.Name ?? "",
            DefaultPrinterName = Services.Printing?.DefaultPrinter?.Name ?? "",
            Databases = databases,
            SpecialValues = SpecialValues(),
        };
        DataJob dataJob;
        try
        {
            dataJob = DataJob.Prepare(document, count, copies, prompts, starts, clock, options, reserve: true);
        }
        catch (GlobalVariableException ex)
        {
            throw new FormActionException(ex.Message);
        }
        try
        {
            var errors = dataJob.Engine.Validate(count);
            if (errors.Count > 0) throw new FormActionException(string.Join(" ", errors.Take(3).Select(e => e.Message)));
            var job = new PrintJob(document, count, copies, prompts, starts) { Data = dataJob.Context, Databases = databases, Settings = settings };
            // Spezifikation 0.3 §4.2: in der Sprache des Druckers bzw. des Etiketts, nicht immer ZPL; §4.4: Profilwarnungen dazu
            var warnings = new List<Devices.Profiles.PrintWarning>();
            var bytes = Printing.Languages.PrinterLanguages.WriteForPrinter(job, dataJob.Engine, printer, ZplWriter.MaxJobBytes, ct, warnings);
            return new PreparedJob(bytes, dataJob, count, given, dataJob.Engine, job, warnings);
        }
        catch
        {
            dataJob.Abort();
            throw;
        }
    }

    /// <summary>
    /// Ein Kopf- bzw. Fußetikett (Menge 1, FO-082); sein Auftrag kommt nach <paramref name="related"/> (Prüfungen vor dem
    /// Senden), seine Profilwarnungen nach <paramref name="warnings"/>.
    /// </summary>
    private byte[] PrepareSingle(OpenedLabel opened, PrinterDefinition? printer, List<PrintJob> related, List<Devices.Profiles.PrintWarning> warnings, CancellationToken ct)
    {
        var job = Prepare(opened, 1, 1, printer, ct);
        job.Values.Complete();
        if (job.Job is not null) related.Add(job.Job);
        warnings.AddRange(job.Warnings ?? []);
        return job.Data;
    }

    private Dictionary<SpecialValue, string> SpecialValues() => new()
    {
        [SpecialValue.FormName] = session.Special(SpecialValue.FormName, context),
        [SpecialValue.LastActionError] = session.LastError,
        [SpecialValue.SolutionFileName] = session.Special(SpecialValue.SolutionFileName, context),
        [SpecialValue.ShortSolutionFileName] = session.Special(SpecialValue.ShortSolutionFileName, context),
        [SpecialValue.SolutionFilePath] = session.Special(SpecialValue.SolutionFilePath, context),
    };

    private static byte[] Concat(List<byte[]> parts)
    {
        if (parts.Count == 1) return parts[0];
        var result = new byte[parts.Sum(p => p.Length)];
        int at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, at);
            at += part.Length;
        }
        return result;
    }

    private bool Distributed() => session.Current?.Get("distributedPrinting") is "jobFile" or "tcp";

    /// <summary>
    /// Gibt Druckdaten aus: in den Sitzungsdruck, in die umgeleitete Datei, verteilt (Job-Datei bzw. TCP/IP, FO-106) oder an
    /// den Drucker – immer über den gemeinsamen Druckweg (SEC-006/SEC-007): vorher die Rückfragen zu
    /// <paramref name="job"/> und <paramref name="related"/> (eigene Befehle, RFID-Sperren, dauerhaftes Speichern; über die
    /// Richtlinie „Drucker“ des Formulars), Nur-lesen und Freigabesperre; nachher das Druckprotokoll. Ohne Auftrag sind es
    /// Rohdaten ohne Vorlage.
    /// </summary>
    internal async Task OutputAsync(FormAction action, byte[] data, PrinterDefinition? printer, CancellationToken ct,
        PrintJob? job = null, IReadOnlyList<PrintJob>? related = null, IReadOnlyList<Devices.Profiles.PrintWarning>? warnings = null)
    {
        var checks = new List<PrintJob>();
        if (job is not null) checks.Add(job = await ApproveAsync(action, job, ct).ConfigureAwait(false));
        foreach (var other in related ?? []) checks.Add(await ApproveAsync(action, other, ct).ConfigureAwait(false));
        var part = new FormPrintPart(data, job, checks, warnings);
        if (context.SessionBuffer is { } buffer)
        {
            buffer.Add(data);
            (context.SessionParts ??= []).Add(part);
            context.SessionPrinter ??= printer;
            return;
        }
        await DeliverAsync(action, [part], printer, redirect: true, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ein Teil der Ausgabe: Daten, der Auftrag dazu (null = Rohdaten), alle Aufträge, die vorher geprüft werden, und die
    /// Profilwarnungen seiner Aufträge (Spezifikation 0.3 §4.4; null = keine).
    /// </summary>
    internal sealed record FormPrintPart(byte[] Data, PrintJob? Job, IReadOnlyList<PrintJob> Checks, IReadOnlyList<Devices.Profiles.PrintWarning>? Warnings = null);

    /// <summary>Rückfragen des gemeinsamen Druckwegs für einen Auftrag (SEC-006); abgelehnt = Fehler der Aktion.</summary>
    private async Task<PrintJob> ApproveAsync(FormAction action, PrintJob job, CancellationToken ct)
    {
        var (refusal, approved) = await PrintGate.ApproveAsync(job, new FormPrintConfirmation(session, action), ct, Services.Settings).ConfigureAwait(false);
        if (refusal is not null) throw new FormActionException(refusal);
        return approved;
    }

    /// <summary>Beantwortet Rückfragen über die Richtlinie „Drucker“ des Formulars (Rückfrage, erlauben, verbieten).</summary>
    private sealed class FormPrintConfirmation(FormSession session, FormAction action) : IPrintConfirmation
    {
        public async Task<bool> ConfirmAsync(PrintConfirmationRequest request, CancellationToken ct)
        {
            // Wirft bei „Nein“ bzw. Verbot; der Text (mit den Befehlen) ist Teil des Schlüssels der Bestätigung
            await session.CheckPolicyAsync(action, FormRisk.Printer, request.Title + ": " + request.Text, ct).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>Sendet geprüfte Teile: umgeleitet (Datei, verteilt) bzw. an den Drucker, mit Produktion (Prüfung und Protokoll).</summary>
    private async Task DeliverAsync(FormAction action, IReadOnlyList<FormPrintPart> parts, PrinterDefinition? printer, bool redirect, CancellationToken ct)
    {
        var data = Concat(parts.Select(p => p.Data).ToList());
        int dpi = printer?.Dpi ?? context.Label?.Document.Setup.Dpi ?? 203;
        // Spezifikation 0.3 §4.2: ein Auftrag in einer Sprache – Kopf-, Fußetiketten und Sitzungsdruck mischen nie zwei Sprachen
        var languages = parts.SelectMany(p => p.Checks).Select(j => Printing.Languages.PrinterLanguages.Resolve(j.Document, printer)).Distinct().ToList();
        if (languages.Count > 1)
            throw new FormActionException(Format(DeviceStrings.Device_Form_LanguageMismatch, string.Join(", ", languages.Select(Printing.Languages.PrinterLanguages.DisplayName))));
        // Sprache der Daten und Bindung ihrer Etiketten für den Druckweg (Statusabfrage, Gruppenmitglieder); Rohdaten: unbekannt
        PrinterLanguage? language = languages.Count == 1 ? languages[0] : null;
        var bound = parts.SelectMany(p => p.Checks).Select(j => Printing.Languages.PrinterLanguages.Bound(j.Document)).Distinct().ToList();
        PrinterLanguage? labelLanguage = language is not null && bound.Count == 1 ? bound[0] : null;
        if (redirect && context.OutputFile is { } file)
        {
            if (!Services.PrintToFileAllowed) throw new FormActionException(FormStrings.Form_Run_PrintToFileDisabled);
            var target = new PrinterDefinition("form-file", Path.GetFileName(file), PrinterKind.File, file, dpi) { AdHoc = true };
            await ProduceAsync(action, target, parts, () =>
            {
                WriteBytes(file, data, context.Append);
                return Task.FromResult<PrintResult?>(null);
            }, ct).ConfigureAwait(false);
            if (!context.RedirectAll) context.OutputFile = null;
            return;
        }
        var form = session.Current;
        switch (redirect ? form?.Get("distributedPrinting") : null)
        {
            case "jobFile":
            {
                // SEC-028: gezeigt und als Schlüssel der Bestätigung gemerkt wird der gerenderte Ordner, in den geschrieben wird
                string folder = PathOf(session.Render(form!.Get("jobFolder"), context));
                await session.CheckPolicyAsync(action, FormRisk.WriteFiles, Format(FormStrings.Form_Policy_Target, NameOf(action), folder), ct).ConfigureAwait(false);
                string name = form!.Get("jobFileNameKind") == "fixed" ? form!.Get("jobFileName")
                    : string.Create(CultureInfo.InvariantCulture, $"job-{Services.Clock.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}")
                        // Spezifikation 0.3 §4.2: Endung der Sprache des Auftrags (Rohdaten ohne Etikett: wie bisher .zpl)
                        + Printing.Languages.PrinterLanguages.Extension(languages.Count == 1 ? languages[0] : PrinterLanguage.Zpl);
                string path = Path.Combine(folder, Path.GetFileName(name));
                var target = new PrinterDefinition("form-job-file", Path.GetFileName(path), PrinterKind.File, path, dpi) { AdHoc = true };
                await ProduceAsync(action, target, parts, () =>
                {
                    Directory.CreateDirectory(folder);
                    WriteBytes(path, data, append: false);
                    return Task.FromResult<PrintResult?>(null);
                }, ct).ConfigureAwait(false);
                return;
            }
            case "tcp":
            {
                string address = form!.Get("jobHost") + ":" + form!.Get("jobPort");
                await session.CheckPolicyAsync(action, FormRisk.Network, Format(FormStrings.Form_Policy_Target, NameOf(action), address), ct).ConfigureAwait(false);
                var target = new PrinterDefinition("form-tcp", address, PrinterKind.Network, address, dpi) { AdHoc = true };
                // Das Ziel ist eine Adresse ohne eigene Sprache: es nimmt die Daten in der Sprache, in der sie erzeugt sind
                await ProduceAsync(action, target, parts, () => DeliverCheckedAsync(target, data, language, language, ct), ct).ConfigureAwait(false);
                return;
            }
        }
        if (printer is null) throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        var printing = Services.Printing ?? throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        if (!Services.PrintToFileAllowed && printer.Kind == PrinterKind.File) throw new FormActionException(FormStrings.Form_Run_PrintToFileDisabled);
        string jobName = context.JobName is { Length: > 0 } j ? j : PrintStrings.Print_Service_JobName;
        await ProduceAsync(action, printer, parts, async () => await printing.SendCheckedAsync(printer, data, jobName, language, labelLanguage, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    /// <summary>An eine Adresse über den gemeinsamen Druckweg, mit dem Zustand des Druckers nach dem Senden (UX-007).</summary>
    /// <remarks>Spezifikation 0.3 §4.2: Statusabfrage mit dem Protokoll der Sprache der Daten (<paramref name="language"/>).</remarks>
    private static async Task<PrintResult?> DeliverCheckedAsync(PrinterDefinition target, byte[] data, PrinterLanguage? language, PrinterLanguage? labelLanguage,
        CancellationToken ct) =>
        PrintGate.WithStatus(new PrintResult(true, "", 0, data.Length),
            await PrintGate.DeliverAsync(target, data, new PrintRoute { Language = language, LabelLanguage = labelLanguage }, ct).ConfigureAwait(false));

    /// <summary>
    /// SEC-007: Nur-lesen und Freigabesperre für jeden geprüften Auftrag (Rohdaten: ohne Vorlage) vor dem Senden, danach je
    /// Auftrag ein Eintrag im Druckprotokoll (mit seinen Daten als Archiv für den Nachdruck) – wie im Druckdienst.
    /// </summary>
    private async Task ProduceAsync(FormAction action, PrinterDefinition target, IReadOnlyList<FormPrintPart> parts, Func<Task<PrintResult?>> send, CancellationToken ct)
    {
        var monitor = ProductionMonitor.Current;
        var records = parts.Where(p => p.Job is not null).ToList();
        foreach (var check in parts.SelectMany(p => p.Checks))
            if (monitor?.Check(check, target) is { } refused) throw new FormActionException(refused);
        bool raw = records.Count == 0;
        if (raw && monitor?.CheckRaw(target, ProductionSource.App, context.JobName) is { } rawRefused) throw new FormActionException(rawRefused);
        var data = Concat(parts.Select(p => p.Data).ToList());
        PrintResult? sent;
        try
        {
            sent = await send().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            foreach (var part in records) monitor?.RecordCancelled(part.Job!, target);
            throw;
        }
        catch (Exception ex) when (ex is FormActionException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            var failed = new PrintResult(false, ex.Message, 0, 0);
            if (raw) monitor?.RecordRaw(target, ProductionSource.App, context.JobName, failed, null);
            foreach (var part in records) monitor?.Record(part.Job!, target, failed, null);
            throw;
        }
        // UX-007: gesendet, aber vom Drucker nicht bestätigt – als Warnung im Ablauf und als „gesendet“ im Protokoll
        var state = sent?.PrinterState;
        var warnings = new List<string?>();
        if (state is Printing.Jobs.PrinterState.Unknown or Printing.Jobs.PrinterState.Error && sent!.Message.Trim() is { Length: > 0 } note) warnings.Add(note);
        if (raw) warnings.Add(monitor?.RecordRaw(target, ProductionSource.App, context.JobName, new PrintResult(true, "", 0, data.Length) { PrinterState = state }, data));
        foreach (var part in records)
        {
            int labels = (int)Math.Min(int.MaxValue, (long)part.Job!.Quantity * part.Job.Copies);
            // Spezifikation 0.3 §4.4: Profilwarnungen des Teils ins Druckprotokoll
            var done = new PrintResult(true, "", labels, part.Data.Length) { PrinterState = state, Warnings = part.Warnings ?? [] };
            warnings.Add(monitor?.Record(part.Job, target, done, part.Data));
        }
        // … und in den Ablauf des Formulars – nie still weggelassen
        foreach (var profileWarning in parts.SelectMany(p => p.Warnings ?? []).Distinct()) warnings.Add(profileWarning.ToString());
        foreach (var warning in warnings.OfType<string>()) session.Log(FormTraceKind.Warning, warning, action.Id, 0);
    }

    /// <summary>
    /// Schreibt Druckdaten in eine Datei (Umleitung in eine Datei, Auftragsdatei des verteilten Drucks, Store in eine Datei).
    /// Spezifikation 0.3 §4.2: nie in eine Datei, die Plakette als Etikett öffnet (.plakette, Endungen der Module).
    /// </summary>
    private static void WriteBytes(string path, byte[] data, bool append)
    {
        RequireNoLabelTarget(path);
        WriteFile(path, data, append);
    }

    /// <summary>
    /// Spezifikation 0.3 §4.2: wirft, wenn <paramref name="path"/> eine Etikettendatei ist; <paramref name="pdf"/> = Ziel der
    /// Umleitung in ein PDF (Meldung des Exports), sonst Druckdaten.
    /// </summary>
    /// <exception cref="FormActionException">Das Ziel ist eine Etikettendatei (übersetzte Meldung).</exception>
    private static void RequireNoLabelTarget(string path, bool pdf = false)
    {
        if (Printing.Languages.PrintToFile.IsLabelTarget(path))
            throw new FormActionException(Format(pdf ? ExportStrings.Export_IsLabelFile : DeviceStrings.Device_File_TargetIsLabelFile, path));
    }

    private static void WriteFile(string path, byte[] data, bool append)
    {
        Library.ServerFiles.RefuseWrite(path);
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        using var stream = new FileStream(path, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
        try
        {
            stream.Write(data);
            stream.Flush();
        }
        catch (IOException ex)
        {
            // Datenträger voll: Ein Teil kann schon in der Datei stehen
            throw new TransportException(ex.Message, SendState.Unclear, ex);
        }
    }

    private async Task PrintToPdfAsync(OpenedLabel opened, int quantity, CancellationToken ct)
    {
        var exporter = Services.FindExporter("pdf") ?? throw new FormActionException(FormStrings.Form_Run_NoPdfExporter);
        var job = Prepare(opened, quantity, 1, null, ct);
        // Mit der ersten Datei sind Nummern des Auftrags vergeben, auch wenn eine spätere scheitert
        var state = SendState.NotSent;
        try
        {
            string file = context.PdfFile!;
            for (int i = 0; i < job.Quantity; i++)
            {
                ct.ThrowIfCancellationRequested();
                string target = job.Quantity == 1 && !(context.PdfAppend && File.Exists(file)) ? file : NumberedFile(file, i + 1);
                RequireNoLabelTarget(target, pdf: true);
                Library.ServerFiles.RefuseWrite(target);
                await using var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                exporter.Export(opened.Document, stream, new Extensibility.ExportOptions { Data = job.Engine.Resolve(i), Dpi = opened.Document.Setup.Dpi }, ct);
                state = SendState.Unclear;
            }
            state = SendState.Sent;
        }
        catch (Extensibility.LabelExportException ex)
        {
            throw new FormActionException(ex.Message);
        }
        finally
        {
            Settle(job, state);
        }
    }

    private static string NumberedFile(string file, int number)
    {
        string folder = Path.GetDirectoryName(file) ?? "";
        string name = Path.GetFileNameWithoutExtension(file);
        string extension = Path.GetExtension(file);
        for (int n = number; ; n++)
        {
            string candidate = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{name}-{n:D4}{extension}"));
            if (!File.Exists(candidate)) return candidate;
        }
    }

    // ================= Sitzungsdruck =================

    private async Task SessionPrintAsync(FormAction action, int depth, CancellationToken ct)
    {
        var opened = RequireLabel();
        if (context.SessionBuffer is not null)
        {
            await ChildrenAsync(action, depth, ct).ConfigureAwait(false);
            return;
        }
        context.SessionBuffer = [];
        context.SessionParts = [];
        context.SessionPrinter = null;
        List<FormPrintPart> collected;
        PrinterDefinition? printer;
        try
        {
            await ChildrenAsync(action, depth, ct).ConfigureAwait(false);
        }
        finally
        {
            collected = context.SessionParts ?? [];
            printer = context.SessionPrinter;
            context.SessionBuffer = null;
            context.SessionParts = null;
            context.SessionPrinter = null;
        }
        // Alle Druckvorgänge in einem Auftrag (FO-251); die Rückfragen sind beim Sammeln beantwortet, Prüfung und Protokoll hier
        if (collected.Count > 0) await DeliverAsync(action, collected, printer ?? CurrentPrinter(opened), redirect: true, ct).ConfigureAwait(false);
    }

    // ================= Store =================

    /// <summary>
    /// „Etikett im Drucker speichern“ (FO-066 ff.) über Store/Recall von B10 (<c>^DF</c> mit nummerierten Feldern
    /// <c>^FN</c>, optional mit geladenen Schriften und Grafiken): Methode Drucker, Datei oder IP; „Speichern und Abrufen“
    /// legt den Abruf (<c>^XF</c> mit den Werten bzw. Etiketten-XML) in die Ergebnisvariable; „Druckdatenstrom“ sendet den
    /// normalen Auftrag.
    /// </summary>
    private async Task StoreLabelAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        if (!Services.StoreAllowed) throw new FormActionException(FormStrings.Form_Run_StoreDisabled);
        // Methode, Aktion und Format dürfen aus Variablen kommen (Store-Formular für Entwickler); die Richtlinie gilt für den Wert
        string method = Choice(action, "method"), mode = Choice(action, "mode"), recallFormat = Choice(action, "recallFormat");
        var risk = method switch { "file" => FormRisk.WriteFiles, "ip" => FormRisk.Network, _ => FormRisk.Printer };
        if (risk != FormCatalog.Action(action.Type)!.RiskFor(action.Parameters ?? [])) await session.CheckPolicyAsync(action, risk, Describe(action), ct).ConfigureAwait(false);
        string name = StoredName(Text(action, "storedName"));
        string variant = Text(action, "storeVariant").Trim();
        char drive = variant.Length == 2 && variant[1] == ':' && "RBEA".Contains(char.ToUpperInvariant(variant[0]), StringComparison.Ordinal) ? char.ToUpperInvariant(variant[0]) : 'E';
        string location = string.Create(CultureInfo.InvariantCulture, $"{drive}:{name}.ZPL");
        // B10 kennt R:, E: und B:; A: (zusätzlicher Speicher) wie E:
        var storage = drive switch { 'R' => PrinterStorage.Ram, 'B' => PrinterStorage.Card, _ => PrinterStorage.Flash };
        var document = opened.Document;
        if (Flag(action, "storeFonts"))
        {
            // Geladene Schriften mitspeichern (B10 RecallSettings.StoreFonts) – auf einer Kopie, das Etikett bleibt unverändert
            document = LabelFile.Deserialize(LabelFile.Serialize(document));
            Rendering.Images.LabelImages.SetBaseDirectory(document, Rendering.Images.LabelImages.BaseDirectory(opened.Document));
            document.Setup.Print ??= new PrintOptions();
            document.Setup.Print.Recall ??= new RecallSettings();
            document.Setup.Print.Recall.StoreFonts = true;
        }
        var printer = CurrentPrinter(opened);
        bool stream = mode == "printStream";
        var settings = stream ? null : new Printing.Jobs.JobSettings { Store = Printing.Jobs.StoreMode.Store, Storage = storage, FormatName = name };
        var job = Prepare(opened, 1, 1, printer, ct, settings, document);
        try
        {
            if (Flag(action, "separateParts"))
            {
                // Kopf-, Haupt- und Fußteil als eigene Aufträge (DR-264, FO-076): gespeichert wird der Rumpf; ein Etikett mit
                // Objekten auf anderen Seiten ist darum ein Fehler statt eines halben Speicherns
                if (document.PrimaryLabel.Pages.Any(p => p.Role != PageRole.Body && p.Items.Count > 0))
                    throw new FormActionException(FormStrings.Form_Run_PartsNotSupported);
                if (Text(action, "jobNameBody") is { Length: > 0 } body) context.JobName = body;
            }
            if (mode == "storeRecall" && Raw(action, "resultVariable") is { Length: > 0 } variable)
            {
                string recall = recallFormat == "xml" ? RecallXml(location, document) : RecallZpl(job, storage, name, ct);
                await SetAsync(variable, recall, ct).ConfigureAwait(false);
            }
            else if (Raw(action, "resultVariable") is { Length: > 0 } result) await SetAsync(result, location, ct).ConfigureAwait(false);
            byte[] data = job.Data;
            switch (method)
            {
                case "file":
                    await SettleAsync(job, () =>
                    {
                        WriteBytes(PathOf(Text(action, "fileName")), data, append: false);
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                    break;
                case "ip":
                {
                    // SEC-006/SEC-007: auch an eine Adresse über den gemeinsamen Druckweg (Rückfragen, Sperren, Protokoll)
                    string address = Text(action, "host").Trim() + ":" + Text(action, "port").Trim();
                    var approved = job.Job is null ? null : await ApproveAsync(action, job.Job, ct).ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(Number(action, "timeoutSeconds"), 1, 600)));
                    var target = new PrinterDefinition("form-store-ip", address, PrinterKind.Network, address, document.Setup.Dpi) { AdHoc = true };
                    // Spezifikation 0.3 §4.2: die Adresse nimmt die Daten in der Sprache, in der sie erzeugt sind (Statusabfrage danach)
                    var written = Printing.Languages.PrinterLanguages.Resolve(document, printer);
                    var part = new FormPrintPart(data, approved, approved is null ? [] : [approved], job.Warnings);
                    await SettleAsync(job, () => ProduceAsync(action, target, [part], () => DeliverCheckedAsync(target, data, written, written, timeout.Token), timeout.Token))
                        .ConfigureAwait(false);
                    break;
                }
                default:
                    await SettleAsync(job, () => OutputAsync(action, data, printer, ct, job.Job, null, job.Warnings)).ConfigureAwait(false);
                    break;
            }
        }
        catch (ZplException ex)
        {
            throw new FormActionException(ex.Message);
        }
        finally
        {
            job.Values.Abort();
        }
    }

    /// <summary>Der Abruf des gespeicherten Formats mit den Werten dieses Auftrags (B10: <c>^XF</c> und <c>^FN</c>).</summary>
    private static string RecallZpl(PreparedJob prepared, PrinterStorage storage, string name, CancellationToken ct)
    {
        var job = prepared.Job! with { Settings = new Printing.Jobs.JobSettings { Store = Printing.Jobs.StoreMode.Recall, Storage = storage, FormatName = name } };
        // Spezifikation 0.3 §4.2: ausdrücklicher ZPL-Weg (^XF) – nur für Etiketten ohne Bindung an eine andere Sprache
        Printing.Languages.PrinterLanguages.RequireZpl(job.Document);
        return Utf8.GetString(ZplWriter.WriteJobBytes(job, prepared.Engine, ZplWriter.MaxJobBytes, ct));
    }

    /// <summary>Ein Auswahlparameter, auch aus einer Variablen (Platzhalter); ein Wert außerhalb der Auswahl ist ein Fehler.</summary>
    private string Choice(FormAction action, string key)
    {
        string value = Text(action, key).Trim();
        if (FormCatalog.Action(action.Type)?.Find(key)?.Choices is { } choices && !choices.Contains(value, StringComparer.Ordinal))
            throw new FormActionException(Format(FormStrings.Form_Run_ChoiceInvalid, value, FormCatalog.PropertyName(key)));
        return value;
    }

    /// <summary>Name einer Vorlage im Drucker: höchstens 8 Zeichen A–Z, 0–9, _ (Vorgabe der Drucker, FO-071).</summary>
    internal static string StoredName(string name)
    {
        var clean = new string(name.Trim().ToUpperInvariant().Where(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_').ToArray());
        if (clean.Length == 0 || clean.Length > 8 || clean.Length != name.Trim().Length)
            throw new FormActionException(Format(FormStrings.Form_Run_StoredNameInvalid, name));
        return clean;
    }

    /// <summary>Auftrag zum Abrufen als XML (Etiketten-XML der Drucker: Vorlage, Menge, Variablen).</summary>
    internal static string RecallXml(string location, LabelDocument document)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<labels _FORMAT=\"").Append(System.Security.SecurityElement.Escape(location)).Append("\" _QUANTITY=\"1\">\n<label>\n");
        foreach (var variable in document.Variables ?? [])
            if (variable is PromptVariable prompt)
                sb.Append("<variable name=\"").Append(System.Security.SecurityElement.Escape(prompt.Name)).Append("\">")
                  .Append(System.Security.SecurityElement.Escape(prompt.DefaultValue)).Append("</variable>\n");
        sb.Append("</label>\n</labels>\n");
        return sb.ToString();
    }

    // ================= Vorschau, Angaben, Variante =================

    private async Task PreviewLabelAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        var document = opened.Document;
        var (prompts, starts) = Inputs(opened);
        var context2 = DataJob.PreviewContext(document, session.DataOptions(opened.Path) with { GlobalVariablesPath = Services.GlobalVariablesPath, SpecialValues = SpecialValues() });
        if (Flag(action, "provisional"))
            context2 = context2 with { Options = context2.Options with { SkipRequiredCheck = true, IgnoreMissingVariables = true } };
        var engine = new LabelDataEngine(document, prompts, starts, new FixedClock(Services.Clock.Now), context2);
        var resolved = engine.Resolve(0);
        int dpi = document.Setup.Dpi;
        long width = Number(action, "width"), height = Number(action, "height");
        double scale = 1;
        if (width > 0 || height > 0)
        {
            double w = LabelLayout.Dots(document.Setup.WidthMm, dpi), h = LabelLayout.Dots(document.Setup.HeightMm, dpi);
            scale = Math.Min(width > 0 ? width / w : double.MaxValue, height > 0 ? height / h : double.MaxValue);
            scale = Math.Clamp(scale, 0.01, 8);
        }
        if (Flag(action, "backSide"))
        {
            var back = document.PrimaryLabel.FindPage(PageRole.Body, PageSide.Back) ?? throw new FormActionException(FormStrings.Form_Run_NoBackSide);
            var label = document.PrimaryLabel;
            label.Pages = [back, .. label.Pages.Where(p => !ReferenceEquals(p, back))];
            back.Side = PageSide.Front;
        }
        byte[] image;
        using (var bitmap = LabelRenderer.Render(document, resolved, new RenderOptions { Scale = scale }))
        using (var data = bitmap.Encode(Raw(action, "format") switch { "jpg" => SKEncodedImageFormat.Jpeg, "webp" => SKEncodedImageFormat.Webp, _ => SKEncodedImageFormat.Png }, 90))
            image = data?.ToArray() ?? throw new FormActionException(FormStrings.Form_Run_PreviewFailed);
        if (Raw(action, "target") == "file") WriteFile(PathOf(Text(action, "fileName")), image, append: false);
        else if (Raw(action, "variable") is { Length: > 0 } variable) await SetAsync(variable, Convert.ToBase64String(image), ct).ConfigureAwait(false);
        else throw new FormActionException(FormStrings.Form_Run_PreviewTargetMissing);
    }

    private async Task GetLabelInfoAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        var document = opened.Document;
        var label = document.PrimaryLabel;
        var (prompts, starts) = Inputs(opened);
        var context2 = DataJob.PreviewContext(document, session.DataOptions(opened.Path) with { GlobalVariablesPath = Services.GlobalVariablesPath });
        if (Flag(action, "provisional")) context2 = context2 with { Options = context2.Options with { SkipRequiredCheck = true, IgnoreMissingVariables = true } };
        var engine = new LabelDataEngine(document, prompts, starts, new FixedClock(Services.Clock.Now), context2);
        var resolved = engine.Resolve(0);
        var variables = new JsonArray();
        foreach (var variable in label.Variables ?? [])
        {
            if (variable is null) continue;
            var entry = new JsonObject
            {
                ["name"] = variable.Name,
                ["type"] = JsonNamingPolicy.CamelCase.ConvertName(variable.GetType().Name.Replace("Variable", "", StringComparison.Ordinal)),
                ["value"] = resolved.Values.TryGetValue(variable.Name, out var v) ? v : "",
            };
            if (variable is PromptVariable prompt)
            {
                entry["prompt"] = prompt.Prompt;
                entry["required"] = prompt.Required;
            }
            variables.Add(entry);
        }
        var info = new JsonObject
        {
            ["id"] = label.Id,
            ["name"] = label.Name,
            ["description"] = label.Description,
            ["widthMm"] = label.Setup.WidthMm,
            ["heightMm"] = label.Setup.HeightMm,
            ["dpi"] = label.Setup.Dpi,
            ["printer"] = CurrentPrinter(opened)?.Name ?? "",
            ["variables"] = variables,
        };
        await SetAsync(Raw(action, "variable"), info.ToJsonString(new JsonSerializerOptions { WriteIndented = false }), ct).ConfigureAwait(false);
    }

    private Task CreateLabelVariant(FormAction action)
    {
        var opened = RequireLabel();
        var copy = LabelFile.Deserialize(LabelFile.Serialize(opened.Document));
        var keep = new HashSet<string>(Names(Text(action, "printTimeVariables")), StringComparer.OrdinalIgnoreCase);
        var values = session.Values.Snapshot();
        var label = copy.PrimaryLabel;
        // Datenquellen, die erst beim Druck kommen, bleiben Eingaben; alle anderen Eingaben werden feste Werte (FO-250)
        for (int i = 0; i < label.Variables.Count; i++)
        {
            if (label.Variables[i] is not PromptVariable prompt || keep.Contains(prompt.Name)) continue;
            string value = values.TryGetValue(prompt.Name, out var v) ? v : prompt.DefaultValue;
            label.Variables[i] = new ConstantVariable { Name = prompt.Name, Description = prompt.Description, Value = value, Prefix = prompt.Prefix, Suffix = prompt.Suffix };
        }
        string file = PathOf(Text(action, "fileName"));
        if (Path.GetExtension(file).Length == 0) file += LabelFile.Extension;
        LabelFile.Save(copy, file);
        return Task.CompletedTask;
    }

    // ================= Drucker direkt =================

    private async Task SendCustomCommandsAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        if (!Services.CustomZplAllowed) throw new FormActionException(FormStrings.Form_Run_CustomZplDisabled);
        string commands = SpecialCharacters.Decode(Raw(action, "commands"));
        await OutputAsync(action, Utf8.GetBytes(commands), CurrentPrinter(opened), ct).ConfigureAwait(false);
    }

    private async Task SendDataToPrinterAsync(FormAction action, CancellationToken ct)
    {
        // SEC-006: Rohdaten an den Drucker sind eigene Druckerbefehle – der Schalter print.customZpl gilt auch hier
        if (!Services.CustomZplAllowed) throw new FormActionException(FormStrings.Form_Run_CustomZplDisabled);
        byte[] data = Raw(action, "source") switch
        {
            "file" => await File.ReadAllBytesAsync(PathOf(Text(action, "file")), ct).ConfigureAwait(false),
            "variable" => Utf8.GetBytes(session.Values.Get(Raw(action, "variable")) ?? ""),
            _ => Utf8.GetBytes(Text(action, "data")),
        };
        string name = Text(action, "printer").Trim();
        var printer = name.Length > 0 ? FindPrinter(name) : CurrentPrinter(context.Label) ?? throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        await DeliverAsync(action, [new FormPrintPart(data, null, [])], printer, redirect: false, ct).ConfigureAwait(false);
    }

    private Task AddNetworkPrinter(FormAction action)
    {
        string name = Text(action, "name").Trim();
        string host = Text(action, "host").Trim();
        long port = Number(action, "port");
        long dpi = Number(action, "dpi");
        if (name.Length == 0 || host.Length == 0) throw new FormActionException(FormStrings.Form_Run_PrinterAddressMissing);
        if (port is < 1 or > 65535) throw new FormActionException(Format(FormStrings.Form_Run_AmountRange, FormCatalog.PropertyName("port"), port, 65535));
        if (dpi is not (203 or 300 or 600)) throw new FormActionException(Format(FormStrings.Form_Run_DpiInvalid, dpi));
        var printer = new PrinterDefinition(Guid.NewGuid().ToString("N"), name, PrinterKind.Network,
            string.Create(CultureInfo.InvariantCulture, $"{host}:{port}"), (int)dpi);
        if (!session.Host.AddPrinter(printer)) throw new FormActionException(FormStrings.Form_Run_PrinterNotAdded);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Aktion „Druckerstatus“. Spezifikation 0.3 §4.4, §4.5, §5.3: Ein Netzwerkdrucker mit unbekannter bzw. noch nicht gedruckter
    /// Sprache, mit einer Sprache ohne Statusprotokoll oder mit einem Profil ohne Abfrage bekommt nichts (die Aktion endet mit
    /// dem Grund) – nie <c>~HS</c> an ein Gerät einer anderen Sprache. Ein ZPL-Drucker ohne gepinntes Zertifikat wird wie in 0.2
    /// über <see cref="IFormPrinting.QueryAsync"/> gefragt; jede andere Sprache mit Statusprotokoll und jeder Drucker mit
    /// gepinntem Zertifikat über <see cref="Devices.PrinterQuery.QueryStatusAsync"/> (Protokoll der Sprache, Mindestabstand,
    /// TLS, nie im Klartext). Andere Arten als Netzwerkdrucker bleiben wie in 0.2 (sie antworten nicht).
    /// </summary>
    private async Task PrinterStatusAsync(FormAction action, CancellationToken ct)
    {
        string name = Text(action, "printer").Trim();
        var printer = name.Length > 0 ? FindPrinter(name) : CurrentPrinter(context.Label) ?? throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        var printing = Services.Printing ?? throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(Number(action, "timeoutSeconds"), 1, 120));
        bool network = printer.Kind == PrinterKind.Network;
        if (network && Devices.PrinterQuery.StatusRefusal(printer) is { } refusal) throw new FormActionException(refusal);
        var protocol = network ? Printing.Languages.PrinterLanguageCatalog.Find(printer.Language)?.Status : null;
        PrinterStatus status;
        string description;
        bool ready;
        if (!network || protocol is Devices.Status.ZplStatusProtocol && printer.CertificateSha256 is null)
        {
            // Wie 0.2: ~HS (die Anfrage des ZPL-Protokolls) über den Weg der Formulare
            var request = Devices.Status.ZplStatusProtocol.Instance.Request.ToArray();
            var answer = await printing.QueryAsync(printer, request, timeout, ct).ConfigureAwait(false)
                ?? throw new FormActionException(Format(FormStrings.Form_Run_StatusUnavailable, printer.Name));
            status = PrinterStatusParser.Parse(Encoding.ASCII.GetString(answer))
                ?? throw new FormActionException(Format(FormStrings.Form_Run_StatusUnreadable, printer.Name));
            description = status.Describe();
            ready = status.Ready;
        }
        else
        {
            Printing.Jobs.PrinterStatus answer;
            try
            {
                answer = await Devices.PrinterQuery.QueryStatusAsync(printer, timeout, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw new FormActionException(ex.Message);
            }
            if (!answer.Answered) throw new FormActionException(Format(FormStrings.Form_Run_StatusUnavailable, printer.Name));
            if (!answer.Understood) throw new FormActionException(Format(FormStrings.Form_Run_StatusUnreadable, printer.Name));
            (status, description, ready) = FormStatus(answer);
        }
        async Task Put(string key, bool value)
        {
            if (Raw(action, key) is { Length: > 0 } variable) await SetAsync(variable, FormAccess.Text(value), ct).ConfigureAwait(false);
        }
        if (Raw(action, "statusVariable") is { Length: > 0 } text) await SetAsync(text, description, ct).ConfigureAwait(false);
        await Put("readyVariable", ready).ConfigureAwait(false);
        await Put("paperOutVariable", status.PaperOut).ConfigureAwait(false);
        await Put("ribbonOutVariable", status.RibbonOut).ConfigureAwait(false);
        await Put("pausedVariable", status.Paused).ConfigureAwait(false);
        await Put("headOpenVariable", status.HeadOpen).ConfigureAwait(false);
    }

    /// <summary>
    /// Spezifikation 0.3 §4.5: der Zustand aus dem Statusprotokoll einer Sprache für die Variablen der Aktion „Druckerstatus“ –
    /// Kennzeichen wie bei <c>~HS</c>, die Befunde der Sprache (<see cref="Printing.Jobs.PrinterStatus.LanguageProblems"/>)
    /// vorn im Text; mit Befunden ist der Drucker nicht bereit.
    /// </summary>
    private static (PrinterStatus Status, string Description, bool Ready) FormStatus(Printing.Jobs.PrinterStatus answer)
    {
        var status = new PrinterStatus(answer.PaperOut, answer.Paused, answer.HeadOpen, answer.RibbonOut, answer.BufferFull, answer.OverTemperature);
        if (answer.LanguageProblems is not { Count: > 0 } problems) return (status, status.Describe(), status.Ready);
        return (status, string.Join(", ", status.Ready ? problems : [.. problems, status.Describe()]), false);
    }

    // ================= PDF drucken =================

    private async Task PrintPdfAsync(FormAction action, CancellationToken ct)
    {
        string file = PathOf(Text(action, "file"));
        if (!File.Exists(file)) throw new FormActionException(Format(FormStrings.Form_Run_FileNotFound, file));
        string name = Text(action, "printer").Trim();
        var printer = name.Length > 0 ? FindPrinter(name) : CurrentPrinter(context.Label) ?? throw new FormActionException(FormStrings.Form_Run_NoPrinter);
        // Jede Seite des PDF als Bild auf ein Etikett in der Größe der Seite (Vorschau = Druck, B7 liest PDF)
        var document = PdfLabels.Create(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), Path.GetFileName(file), printer.Dpi);
        var parts = new List<FormPrintPart>();
        foreach (var label in document.Labels)
        {
            var single = new OpenedLabel(SolutionOps.SingleLabel(document, label), null, file);
            var job = Prepare(single, 1, 1, printer, ct);
            job.Values.Complete();
            var approved = job.Job is null ? null : await ApproveAsync(action, job.Job, ct).ConfigureAwait(false);
            parts.Add(new FormPrintPart(job.Data, approved, approved is null ? [] : [approved], job.Warnings));
        }
        // SEC-007: über den gemeinsamen Druckweg mit Prüfung und Protokoll
        await DeliverAsync(action, parts, printer, redirect: false, ct).ConfigureAwait(false);
    }
}
