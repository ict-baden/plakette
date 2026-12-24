// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Core.Zpl;

namespace Plakette.Core.Production;

/// <summary>Womit ein <see cref="JobRunner"/> arbeitet: Vorlagen, Drucker, Ausgabeordner, Auslöser.</summary>
public sealed record JobRunnerOptions
{
    /// <summary>Ordner der Vorlagen; Aufträge erreichen nur Vorlagen darin (auch in Unterordnern).</summary>
    public string TemplateFolder { get; init; } = "";

    /// <summary>Vorlage, wenn der Auftrag keine nennt.</summary>
    public string? DefaultTemplate { get; init; }

    /// <summary>Die Vorlage gilt immer, auch wenn der Auftrag eine andere nennt.</summary>
    public bool ForceTemplate { get; init; }

    /// <summary>Drucker (Kennung oder Name), wenn der Auftrag keinen nennt; null = Standarddrucker der Einstellungen.</summary>
    public string? DefaultPrinter { get; init; }

    /// <summary>Die Einstellungen (Drucker, gesperrte Drucker, Standarddrucker, abgeschaltete Funktionen, globale Variablen).</summary>
    public PlaketteSettings Settings { get; init; } = new();

    /// <summary>Ordner für Druck in Datei (<see cref="ProductionJob.PrintToFile"/>) und die Vorschau; null = Druck in Datei gesperrt.</summary>
    public string? OutputFolder { get; init; }

    /// <summary>Testbetrieb (Automation-Vorschau, DA-580): nichts drucken, das ZPL kommt als Datei in den Ausgabeordner.</summary>
    public bool Preview { get; init; }

    /// <summary>Herkunft für das Protokoll.</summary>
    public ProductionSource Source { get; init; } = ProductionSource.Other;

    /// <summary>Name des Auslösers (Sondervariable, Protokoll).</summary>
    public string Trigger { get; init; } = "";

    /// <summary>Eingangsdatei (Sondervariable, Protokoll).</summary>
    public string? DataFile { get; init; }

    /// <summary>Weitere Sondervariablen des Auslösers (entfernte Adresse, Port, Abfragezeichenfolge).</summary>
    public IReadOnlyDictionary<SpecialValue, string> Values { get; init; } = new Dictionary<SpecialValue, string>();

    /// <summary>Uhr.</summary>
    public IClock Clock { get; init; } = SystemClock.Instance;

    /// <summary>Plattform für System-Warteschlangen.</summary>
    public Func<IPlatform> Platform { get; init; } = () => PlakettePlatform.Current;

    /// <summary>
    /// SEC-011: Ein begonnenes Senden läuft zu Ende, auch wenn das Token abgebrochen wird (Druck-API, Hotfolder) – sonst
    /// stünde der Drucker mitten im Auftrag.
    /// </summary>
    public bool SendToCompletion { get; init; }
}

/// <summary>Ergebnis eines Auftrags.</summary>
/// <param name="Job">Der Auftrag.</param>
/// <param name="Success">Gedruckt.</param>
/// <param name="Message">Meldung (übersetzt), bei Fehlern mit der Stelle in der Datei.</param>
/// <param name="Labels">Gedruckte Etiketten.</param>
public sealed record JobOutcome(ProductionJob Job, bool Success, string Message, int Labels);

/// <summary>
/// Führt Aufträge aus Auftragsdateien, Hotfolder und Druck-API aus (Kapitel 14 IC-637, IC-640, FO-265): Vorlage aus dem
/// Vorlagenordner laden, Werte den Eingaben zuordnen, Datenbanken der Vorlage laden, prüfen und drucken. Aufeinander
/// folgende Aufträge für denselben Drucker gehen als eine Sitzung in einer Sendung (DR-011); jeder steht einzeln im
/// Protokoll. Sondervariablen des Auslösers: Eingangsdatei, Auslöser, Hostname, entfernte Adresse, Port, Abfrage,
/// Tabellenname, Zahl der Datensätze, Fehler des vorigen Auftrags (DA-281 … DA-289).
/// </summary>
public sealed class JobRunner(JobRunnerOptions options)
{
    /// <summary>
    /// Je Vorlage mit gemerkten Werten druckt im Programm nur ein Lauf zur Zeit (Druck-API und Hotfolder können gleichzeitig
    /// laufen): Vom Lesen der Datei <c>.dvv</c> bis zum Schreiben nach dem Senden vergäbe ein zweiter dieselben Nummern.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> s_counting = new(SettingsStore.PathComparer);

    private readonly Dictionary<string, (DateTime Time, string Json)> _templates = new(SettingsStore.PathComparer);

    /// <summary>Die Optionen.</summary>
    public JobRunnerOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>Führt die Aufträge aus; ein gescheiterter Auftrag hält die übrigen nicht auf.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public async Task<IReadOnlyList<JobOutcome>> RunAsync(IReadOnlyList<ProductionJob> jobs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var outcomes = new JobOutcome?[jobs.Count];
        string lastError = "";
        PrintSession? session = null;
        var pending = new List<(int Index, Prepared Job)>();
        // Gesendet wird gesammelt: Die Aufträge reichen den Stand der gemerkten Zähler bis dahin untereinander weiter
        var chain = new DataJobChain { FollowsLastRun = true };
        var counting = new Dictionary<string, SemaphoreSlim>(SettingsStore.PathComparer);

        try
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                Prepared prepared;
                try
                {
                    string path = TemplatePath(jobs[i]);
                    var document = LoadTemplate(path, jobs[i]);
                    if ((document.Variables ?? []).Any(v => v?.RememberLastValue == true) && !counting.ContainsKey(path))
                    {
                        var turn = s_counting.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
                        if (!turn.Wait(0, CancellationToken.None))
                        {
                            // Ein anderer Lauf zählt mit dieser Vorlage: erst alles Eigene abschließen und freigeben, dann warten –
                            // so warten zwei Läufe nie gegenseitig aufeinander
                            if (session is not null) lastError = await FlushAsync(session, pending, outcomes, SendToken(ct)).ConfigureAwait(false) ?? lastError;
                            session = null;
                            Release(counting);
                            chain.Forget();
                            await turn.WaitAsync(ct).ConfigureAwait(false);
                        }
                        counting.Add(path, turn);
                    }
                    prepared = Prepare(jobs[i], path, document, jobs.Count, lastError, ct, chain);
                }
                catch (CommandFileException ex)
                {
                    outcomes[i] = new JobOutcome(jobs[i], false, ex.Message, 0);
                    lastError = ex.Message;
                    Options.Monitor()?.RecordAutomation(Options.Source, Options.Trigger, ex.Message, false, Options.DataFile);
                    continue;
                }
                // Spezifikation 0.3 §4.2: eine Sendung hat genau eine Druckersprache – ein Auftrag einer anderen beginnt eine neue
                if (session is not null && (!SamePrinter(session.Printer, prepared.Printer) || !session.Fits(prepared.Print)))
                {
                    lastError = await FlushAsync(session, pending, outcomes, SendToken(ct)).ConfigureAwait(false) ?? lastError;
                    session = null;
                }
                session ??= new PrintSession(prepared.Printer, Options.Clock, Options.Platform, Options.Settings);
                if (session.Add(prepared.Print, ct) is { } error)
                {
                    prepared.Data.Abort();
                    string message = At(jobs[i], error);
                    outcomes[i] = new JobOutcome(jobs[i], false, message, 0);
                    lastError = message;
                    continue;
                }
                chain.Advance(prepared.Data);
                pending.Add((i, prepared));
            }
            if (session is not null) await FlushAsync(session, pending, outcomes, SendToken(ct)).ConfigureAwait(false);
        }
        finally
        {
            Release(counting);
        }
        return outcomes.Select((o, i) => o ?? new JobOutcome(jobs[i], false, "", 0)).ToList();

        static void Release(Dictionary<string, SemaphoreSlim> held)
        {
            foreach (var turn in held.Values) turn.Release();
            held.Clear();
        }
    }

    /// <summary>Erzeugt das ZPL eines Auftrags, ohne zu drucken (Druck-API <c>/zpl</c>, IC-640).</summary>
    /// <exception cref="CommandFileException">Auftrag ungültig (übersetzt).</exception>
    public byte[] RenderZpl(ProductionJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        string path = TemplatePath(job);
        var prepared = Prepare(job, path, LoadTemplate(path, job), 1, "", ct, new DataJobChain { FollowsLastRun = true }, render: true);
        try
        {
            // Spezifikation 0.3 §4.2: ausdrücklicher ZPL-Weg – ein Etikett mit Bindung an eine andere Sprache bricht ab
            Printing.Languages.PrinterLanguages.RequireZpl(prepared.Print.Document);
            var engine = LabelDataEngine.ForJob(prepared.Print, Options.Clock);
            return ZplWriter.WriteJobBytes(prepared.Print, engine, ZplWriter.MaxJobBytes, ct);
        }
        catch (ZplException ex)
        {
            throw new CommandFileException(At(job, ex.Message), ex);
        }
        finally
        {
            prepared.Data.Abort();
        }
    }

    private CancellationToken SendToken(CancellationToken ct) => Options.SendToCompletion ? CancellationToken.None : ct;

    /// <summary>
    /// Sendet die Sitzung und trägt die Ergebnisse ein; liefert den letzten Fehler (oder null).
    /// </summary>
    /// <remarks>
    /// SEC-011: Globale Zähler sind transaktional reserviert (<see cref="DataJob"/>), gemerkte reicht der Lauf von Auftrag zu
    /// Auftrag weiter (<see cref="DataJobChain"/>) und schreibt sie hier. Nach dem Beginn des Sendens
    /// bleiben sie auch bei Fehler oder Abbruch verbraucht – es kann schon ein Teil gedruckt sein; zurückgegeben würden
    /// sonst Seriennummern doppelt vergeben. Lücken sind möglich, Doppelte nicht.
    /// </remarks>
    private static async Task<string?> FlushAsync(PrintSession session, List<(int Index, Prepared Job)> pending, JobOutcome?[] outcomes, CancellationToken ct)
    {
        if (pending.Count == 0) return null;
        PrintResult result;
        try
        {
            result = await session.EndAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            foreach (var (_, job) in pending) Consume(job);
            pending.Clear();
            throw;
        }
        string? error = null;
        foreach (var (index, job) in pending)
        {
            if (result.Success)
            {
                try { job.Data.Complete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"Plakette: gemerkte Werte nicht geschrieben: {ex.Message}"); }
                int labels = (int)Math.Min(int.MaxValue, (long)job.Print.Quantity * job.Print.Copies);
                outcomes[index] = new JobOutcome(job.Source, true, result.Message, labels);
            }
            else
            {
                Consume(job);
                error = At(job.Source, result.Message);
                outcomes[index] = new JobOutcome(job.Source, false, error, 0);
            }
        }
        pending.Clear();
        return error;
    }

    // Nach einem Sendeversuch: Reservierung behalten (siehe FlushAsync)
    private static void Consume(Prepared job)
    {
        try { job.Data.Complete(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"Plakette: gemerkte Werte nicht geschrieben: {ex.Message}"); }
    }

    private sealed record Prepared(ProductionJob Source, PrintJob Print, PrinterDefinition Printer, DataJob Data);

    private Prepared Prepare(ProductionJob job, string path, LabelDocument document, int rows, string lastError, CancellationToken ct, DataJobChain chain, bool render = false)
    {
        if (FeatureSwitches.UsedDisabled(document, Options.Settings) is { Count: > 0 } disabled)
            throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_FeatureDisabled, string.Join(", ", disabled.Select(FeatureSwitches.DisplayName)))));

        var prompts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var starts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in job.Variables)
        {
            var variable = document.Variables.FirstOrDefault(v => v is not null && string.Equals(v.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            switch (variable)
            {
                case PromptVariable prompt:
                    prompts[prompt.Name] = value;
                    break;
                case CounterVariable { PromptForStart: true } counter when long.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var start):
                    starts[counter.Name] = start;
                    break;
                case CounterVariable { PromptForStart: true } counter when counter.Mode != CounterMode.Numeric:
                    prompts[counter.Name] = value;
                    break;
                default:
                    if (job.Strict) throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_VariableUnknown, name, Path.GetFileName(path))));
                    break;
            }
        }

        var printer = render ? new PrinterDefinition("render", "ZPL", PrinterKind.File, "") { AdHoc = true } : ResolvePrinter(job, rows);
        var databases = LoadDatabases(document, path, prompts, starts, ct, job);
        int quantity = job.Quantity ?? (databases is { DrivesQuantity: true, LabelCount: > 0 } ? databases.LabelCount : 1);
        int copies = job.Copies ?? 1;
        if (copies > ZplWriter.MaxCopies)
            throw new CommandFileException(At(job, Format(PrintStrings.Print_Zpl_CopiesInvalid, copies, ZplWriter.MaxCopies)));

        var special = new Dictionary<SpecialValue, string>(Options.Values)
        {
            [SpecialValue.DataFileName] = Options.DataFile ?? "",
            [SpecialValue.TriggerName] = Options.Trigger,
            [SpecialValue.HostName] = HostName(),
            [SpecialValue.TableName] = Options.DataFile is { } file ? Path.GetFileNameWithoutExtension(file) : "",
            [SpecialValue.RowsReturned] = rows.ToString(CultureInfo.InvariantCulture),
            [SpecialValue.LastActionError] = lastError,
        };
        var settings = Options.Settings;
        DataJob dataJob;
        try
        {
            dataJob = DataJob.Prepare(document, quantity, copies, prompts, starts, Options.Clock, new DataJobOptions
            {
                LabelFilePath = path,
                GlobalVariablesPath = settings.GlobalVariablesPath,
                PrinterName = printer.Name,
                DefaultPrinterName = settings.Printers.FirstOrDefault(p => p.Id == settings.DefaultPrinterId)?.Name ?? settings.Printers.FirstOrDefault()?.Name ?? "",
                Databases = databases,
                SpecialValues = special,
                Chain = chain,
            }, reserve: !render);
        }
        catch (GlobalVariableException ex)
        {
            throw new CommandFileException(At(job, ex.Message), ex);
        }
        var errors = dataJob.Engine.Validate(quantity);
        if (errors.Count > 0)
        {
            dataJob.Abort();
            throw new CommandFileException(At(job, string.Join(" ", errors.Select(e => e.Message))));
        }
        var print = new PrintJob(document, quantity, copies, prompts, starts)
        {
            Data = dataJob.Context,
            Databases = databases,
            Origin = new PrintOrigin
            {
                Source = Options.Source,
                DocumentPath = path,
                JobName = job.JobName,
                Trigger = Options.Trigger.Length == 0 ? null : Options.Trigger,
                DataFile = Options.DataFile,
            },
        };
        return new Prepared(job, print, printer, dataJob);
    }

    /// <summary>Der volle Pfad der Vorlage – nur im Vorlagenordner, nur <c>.plakette</c>.</summary>
    private string TemplatePath(ProductionJob job)
    {
        string? name = Options.ForceTemplate ? Options.DefaultTemplate : job.Template ?? Options.DefaultTemplate;
        if (string.IsNullOrWhiteSpace(name)) throw new CommandFileException(At(job, ProductionStrings.Production_Job_NoTemplate));
        name = name.Trim();
        if (Path.GetExtension(name).Length == 0) name += LabelFile.Extension;
        string folder;
        string full;
        try
        {
            folder = Path.GetFullPath(string.IsNullOrWhiteSpace(Options.TemplateFolder) ? "." : Options.TemplateFolder);
            full = Path.GetFullPath(Path.Combine(folder, name));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_TemplateOutside, name)), ex);
        }
        if (!Inside(full, folder) || !LabelFile.IsLabelPath(full))
            throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_TemplateOutside, name)));
        if (!File.Exists(full)) throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_TemplateMissing, name)));
        return full;
    }

    /// <summary>Lädt die Vorlage (gemerkt bis zur nächsten Änderung der Datei) als eigene Kopie je Auftrag.</summary>
    private LabelDocument LoadTemplate(string path, ProductionJob job)
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(path);
            if (!_templates.TryGetValue(path, out var cached) || cached.Time != time)
            {
                cached = (time, LabelFile.Serialize(LabelFile.Load(path)));
                _templates[path] = cached;
            }
            var document = LabelFile.Deserialize(cached.Json);
            Rendering.Images.LabelImages.SetBaseDirectory(document, Path.GetDirectoryName(path));
            return document;
        }
        catch (LabelFileException ex)
        {
            throw new CommandFileException(At(job, ex.Message), ex);
        }
    }

    private DatabaseJob? LoadDatabases(LabelDocument document, string path, Dictionary<string, string> prompts, Dictionary<string, long> starts, CancellationToken ct, ProductionJob job)
    {
        if ((document.PrimaryLabel.Databases ?? []).All(d => d is null)) return null;
        // Vorlagen nur aus dem Ordner, den der Administrator einstellt: Ziele und eigene Abfragen gelten als vertrauenswürdig (nur lesend)
        var context = new DatabaseContext { LabelFolder = Path.GetDirectoryName(path), AllowRemote = true, AllowCustomQueries = true, Logins = DatabaseLogins.Current };
        var databases = DatabaseJob.Load(document, context, prompts, starts, Options.Clock, null, ct);
        if (databases.Errors.Count > 0) throw new CommandFileException(At(job, string.Join(" ", databases.Errors.Select(e => e.Message))));
        return databases;
    }

    /// <summary>Der Drucker: Druck in Datei (nur im Ausgabeordner), Vorschau, sonst ein eingerichteter Drucker.</summary>
    private PrinterDefinition ResolvePrinter(ProductionJob job, int rows)
    {
        var settings = Options.Settings;
        if (Options.Preview || job.PrintToFile is not null)
        {
            if (Options.OutputFolder is null) throw new CommandFileException(At(job, ProductionStrings.Production_Job_FileNotAllowed));
            if (!FeatureSwitches.IsEnabled(settings, FeatureSwitches.PrintToFile))
                throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_FeatureDisabled, FeatureSwitches.DisplayName(FeatureSwitches.PrintToFile))));
            string name = job.PrintToFile?.Trim() ?? PreviewName(job, rows);
            if (name.Length == 0 || name != Path.GetFileName(name) || name.Contains("..", StringComparison.Ordinal) || LabelFile.IsLabelPath(name))
                throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_FileNameInvalid, name)));
            if (Path.GetExtension(name).Length == 0) name += ".zpl";
            string target = Path.Combine(Path.GetFullPath(Options.OutputFolder), name);
            return new PrinterDefinition("file:" + name, name, PrinterKind.File, target) { AdHoc = true };
        }
        string? wanted = job.Printer ?? Options.DefaultPrinter;
        PrinterDefinition? printer;
        if (string.IsNullOrWhiteSpace(wanted))
            printer = settings.Printers.FirstOrDefault(p => p.Id == settings.DefaultPrinterId) ?? settings.Printers.FirstOrDefault();
        else
        {
            wanted = wanted.Trim();
            printer = settings.Printers.FirstOrDefault(p => p.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? settings.Printers.FirstOrDefault(p => p.Name.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase));
        }
        if (printer is null)
            throw new CommandFileException(At(job, string.IsNullOrWhiteSpace(wanted) ? ProductionStrings.Production_Job_NoPrinter : Format(ProductionStrings.Production_Job_PrinterUnknown, wanted)));
        if (printer.Kind == PrinterKind.Network && !FeatureSwitches.IsEnabled(settings, FeatureSwitches.PrintNetwork))
            throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_FeatureDisabled, FeatureSwitches.DisplayName(FeatureSwitches.PrintNetwork))));
        if (printer.Kind == PrinterKind.File && !FeatureSwitches.IsEnabled(settings, FeatureSwitches.PrintToFile))
            throw new CommandFileException(At(job, Format(ProductionStrings.Production_Job_FeatureDisabled, FeatureSwitches.DisplayName(FeatureSwitches.PrintToFile))));
        return printer;
    }

    private int _previewNumber;

    private string PreviewName(ProductionJob job, int rows)
    {
        _previewNumber++;
        string stem = Options.DataFile is { } file ? Path.GetFileNameWithoutExtension(file) : "vorschau";
        return stem + "-" + _previewNumber.ToString("D" + Math.Max(1, rows.ToString(CultureInfo.InvariantCulture).Length), CultureInfo.InvariantCulture) + ".zpl";
    }

    /// <summary>Derselbe Drucker (auch dieselbe Datei beim Druck in Datei): dann eine gemeinsame Sendung.</summary>
    private static bool SamePrinter(PrinterDefinition a, PrinterDefinition b) =>
        a.Kind == b.Kind && string.Equals(a.Id, b.Id, StringComparison.Ordinal) && string.Equals(a.Address, b.Address, StringComparison.OrdinalIgnoreCase);

    /// <summary>Liegt <paramref name="path"/> im Ordner <paramref name="folder"/> (oder darunter)?</summary>
    internal static bool Inside(string path, string folder)
    {
        string root = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(root, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string HostName()
    {
        try { return Dns.GetHostName(); }
        catch (System.Net.Sockets.SocketException) { return Signature.CurrentMachine(); }
    }

    private static string At(ProductionJob job, string message) =>
        job.Location.Length == 0 ? message : Format(ProductionStrings.Production_Command_At, job.Location, message);

    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}

internal static class JobRunnerOptionsExtensions
{
    /// <summary>Der Monitor des Programms (Protokoll der Automatisierung).</summary>
    public static ProductionMonitor? Monitor(this JobRunnerOptions _) => ProductionMonitor.Current;
}
