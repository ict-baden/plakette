// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;

namespace Plakette.Cli.Batch;

/// <summary>
/// <c>drucken … --csv daten.csv</c> bzw. <c>umwandeln … --csv daten.csv</c> (Kapitel 14 IC-496): je Zeile der CSV-Datei
/// ein Etikett (mit <c>--menge</c> je Zeile so viele); Spalten mit dem Namen einer Eingabe setzen deren Wert, andere
/// Spalten werden mit Hinweis übergangen. Trennzeichen, Kodierung und Kopfzeile erkennt Plakette wie im
/// Datenbank-Assistenten. Alle Zeilen werden vorher geprüft; ein Fehler in einer Zeile druckt nichts.
/// Gewöhnliche Zähler beginnen je Zeile neu; globale Zähler und solche mit „Letzten Wert merken“ laufen über alle Zeilen
/// weiter (<see cref="DataJobChain"/>), solange sich ihre Rücksetz-Datenquelle nicht ändert. Beim Drucken sind ihre Nummern vor dem Senden reserviert und danach verbraucht,
/// beim Umwandeln bleiben Speicher und gemerkte Werte unverändert.
/// </summary>
internal static class CsvRun
{
    /// <summary>Höchstens so viele Zeilen.</summary>
    public const int MaxRows = ZplWriter.MaxQuantity;

    /// <summary>So oft wird der Lauf neu vorbereitet, wenn währenddessen ein anderer Auftrag dieselben globalen Zähler weiterzählt.</summary>
    private const int MaxAttempts = 10;

    public static int Run(LabelCommandOptions options, CliContext context)
    {
        var ct = context.CancellationToken;
        LabelDocument document;
        try { document = LabelFile.Load(options.LabelPath); ItemNames.Register(document); }
        catch (LabelFileException ex)
        {
            LabelCommand.WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        // SEC-026: abgeschaltete Funktionen wie beim Öffnen in der Oberfläche
        if (LabelCommand.RefuseDisabled(document, options.LabelPath, context)) return CommandLine.ExitError;
        var problems = new List<string>();
        ContentOverrides.Apply(document, options.Sets, problems);
        var basePrompts = LabelCommand.ResolvePrompts(document, options.Variables, problems);
        var starts = LabelCommand.ResolveStarts(document, options.Starts, problems);
        if (document.PrimaryLabel.Databases.Count > 0) problems.Add(LibraryStrings.Library_Cli_CsvWithDatabase);
        RecordSet rows = RecordSet.Empty;
        try
        {
            var bytes = File.ReadAllBytes(options.CsvPath!);
            var encoding = TextFileReader.EncodingFor(new TextFileSettings(), bytes, out int preamble);
            var text = encoding.GetString(bytes, preamble, bytes.Length - preamble);
            rows = TextFileReader.Parse(text, TextFileReader.Suggest(text), [], MaxRows, null, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DatabaseException or DecoderFallbackException)
        {
            problems.Add(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CsvUnreadable, Path.GetFileName(options.CsvPath), ex.Message));
        }
        if (problems.Count == 0 && rows.Rows.Count == 0) problems.Add(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CsvEmpty, Path.GetFileName(options.CsvPath)));

        // Spalten den Eingaben zuordnen (Schreibweise wie im Etikett); übrige Spalten nur als Hinweis
        var promptNames = document.Variables.OfType<PromptVariable>().Select(v => v.Name).ToList();
        var columns = new List<(int Index, string Prompt)>();
        for (int i = 0; i < rows.Columns.Count; i++)
        {
            var prompt = promptNames.FirstOrDefault(n => string.Equals(n, rows.Columns[i], StringComparison.OrdinalIgnoreCase));
            if (prompt is null) context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note,
                string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CsvColumnIgnored, rows.Columns[i])));
            else columns.Add((i, prompt));
        }

        // Spezifikation 0.3 §4.2: Raster wird als PDF geschrieben – PDF-Dateien je Zeile lassen sich nicht aneinanderhängen
        if (options.LanguageOverride is { } chosen && !Core.Printing.Languages.PrinterLanguages.IsRaw(chosen))
            problems.Add(DeviceStrings.Device_Cli_RasterWithCsv);
        PrinterDefinition? printer = null;
        if (options.Kind == LabelCommandKind.Print) (printer, _) = LabelCommand.ResolvePrinter(options, document, context, problems);
        if (problems.Count > 0)
        {
            foreach (var problem in problems) LabelCommand.WriteError(context, problem);
            return CommandLine.ExitError;
        }

        // Je Zeile prüfen und das ZPL erzeugen – erst wenn alle stimmen, werden die globalen Nummern reserviert und es wird
        // gesendet. Hat inzwischen ein anderer Auftrag weitergezählt, noch einmal mit dem neuen Stand
        Rows generated;
        DataJobChain chain;
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                chain = new DataJobChain { FollowsLastRun = true };
                generated = Generate(options, document, rows, columns, basePrompts, starts, printer, chain, context, ct);
                if (generated.Errors.Count > 0 || options.Kind != LabelCommandKind.Print || chain.TryReserve()) break;
                if (attempt == MaxAttempts)
                    throw new GlobalVariableException(string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Global_StoreLocked,
                        LabelCommand.GlobalVariablesPath(document, context) is { Length: > 0 } store ? store : GlobalVariableStore.DefaultPath));
            }
        }
        catch (GlobalVariableException ex)
        {
            LabelCommand.WriteError(context, ex.Message);
            return CommandLine.ExitError;
        }
        var (bytesOut, jobs, parts, warnings, errors) = generated;
        string header = options.Kind == LabelCommandKind.Print ? CliStrings.Cli_NotPrinted : LabelCommand.NotConvertedHeader(options, document);
        if (errors.Count > 0)
        {
            LabelCommand.WriteErrorList(context, header, errors, document);
            return CommandLine.ExitError;
        }

        int labels = rows.Rows.Count * options.Quantity * options.Copies;
        if (options.Kind == LabelCommandKind.Convert)
        {
            if (options.OutputPath is null)
            {
                if (context.StandardOutputIsConsole) context.Output.Write(Encoding.UTF8.GetString(bytesOut));
                else
                {
                    var stdout = context.OpenStandardOutput();
                    stdout.Write(bytesOut);
                    stdout.Flush();
                }
                return CommandLine.ExitOk;
            }
            try { Task.Run(() => FileTransport.WriteAsync(options.OutputPath, bytesOut, ct), ct).GetAwaiter().GetResult(); }
            catch (IOException ex)
            {
                LabelCommand.WriteError(context, ex.Message);
                return CommandLine.ExitError;
            }
            context.Output.WriteLine(LabelCommand.ConvertedMessage(labels, options.OutputPath,
                options.LanguageOverride ?? Core.Printing.Languages.PrinterLanguages.Resolve(document, null)));
            return CommandLine.ExitOk;
        }

        // SEC-006/SEC-007/SEC-010: über den gemeinsamen Druckweg – Rückfragen nur über Schalter, Nur-lesen, Freigabesperre,
        // Druckersperren, TLS, Gruppen, seriell, Protokoll mit Archiv für den Nachdruck
        var settings = B14Commands.Settings(context);
        string? refusal;
        try
        {
            (refusal, _) = Task.Run(() => PrintGate.ApproveAsync(jobs[0], new CliPrintConfirmation(options.Job, context), ct, settings), ct).GetAwaiter().GetResult();
        }
        catch
        {
            chain.Abort();
            throw;
        }
        if (refusal is not null)
        {
            chain.Abort();
            LabelCommand.WriteError(context, string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_Failed, printer!.Name, refusal));
            return CommandLine.ExitError;
        }
        var route = new PrintRoute
        {
            Platform = context.Platform,
            Settings = settings,
            Restrictions = () => UI.Devices.DeviceSettings.Restrictions(settings),
            Directory = () => settings.Printers,
            // UX-007: Zustand des Netzwerkdruckers vor und nach dem Senden wie beim Einzeldruck (abschaltbar mit --ohne-status)
            CheckStatus = settings.CheckPrinterStatus && !options.Job.NoStatusCheck,
        };
        PrintResult result;
        try
        {
            result = Task.Run(() => PrintGate.SendWithProductionAsync(printer!, parts, jobs, route, Core.Production.ProductionSource.CommandLine, warnings, ct), ct).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // Abbruch: reservierte globale Zähler zurückgeben, wenn sicher nichts gesendet ist
            chain.Settle(SendStates.Of(ex));
            throw;
        }
        if (!result.Success)
        {
            chain.Settle(result.SendState);
            LabelCommand.WriteError(context, result.Message);
            return CommandLine.ExitError;
        }
        try
        {
            chain.Complete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note, ex.Message));
        }
        context.Output.WriteLine(result.Message);
        // Spezifikation 0.3 §4.4: Profilwarnungen (jede einmal) auf stderr bzw. in --json – nie still weggelassen
        LabelCommand.ReportWarnings(context, warnings.SelectMany(w => w));
        // UX-007: Fehler des Druckers nach dem Senden wie beim Einzeldruck
        return result.PrinterState == Core.Printing.Jobs.PrinterState.Error ? CommandLine.ExitPartial : CommandLine.ExitOk;
    }

    /// <summary>Die erzeugten Zeilen: alle Druckdaten hintereinander, je Zeile Auftrag, Daten und Profilwarnungen, oder die Fehler.</summary>
    private sealed record Rows(byte[] All, List<PrintJob> Jobs, List<byte[]> Parts, List<IReadOnlyList<Core.Devices.Profiles.PrintWarning>> Warnings, List<DataError> Errors);

    /// <summary>Prüft und erzeugt alle Zeilen; <paramref name="chain"/> hat danach die Zählerstände nach der letzten.</summary>
    /// <exception cref="GlobalVariableException">Der Speicher der globalen Variablen ist gesperrt oder kaputt.</exception>
    private static Rows Generate(LabelCommandOptions options, LabelDocument document, RecordSet rows, List<(int Index, string Prompt)> columns,
        Dictionary<string, string> basePrompts, Dictionary<string, long> starts, PrinterDefinition? printer, DataJobChain chain, CliContext context, CancellationToken ct)
    {
        var output = new MemoryStream();
        var errors = new List<DataError>();
        // SEC-007: je Zeile ein Auftrag mit seinen Daten – für Freigabesperre, Nur-lesen und Druckprotokoll wie im Druckdienst
        var jobs = new List<PrintJob>();
        var parts = new List<byte[]>();
        // Spezifikation 0.3 §4.4: je Auftrag seine Profilwarnungen (stderr, --json, Druckprotokoll)
        var warnings = new List<IReadOnlyList<Core.Devices.Profiles.PrintWarning>>();
        var dataOptions = new DataJobOptions
        {
            LabelFilePath = Path.GetFullPath(options.LabelPath),
            GlobalVariablesPath = LabelCommand.GlobalVariablesPath(document, context),
            PrinterName = printer?.Name ?? "",
            Chain = chain,
        };
        // --start gibt einem Zähler, der seinen letzten Wert merkt, den Anfang des Laufs, nicht jeder Zeile
        var running = document.Variables.OfType<CounterVariable>().Where(v => v.RememberLastValue).Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int r = 0; r < rows.Rows.Count; r++)
        {
            ct.ThrowIfCancellationRequested();
            var prompts = new Dictionary<string, string>(basePrompts, StringComparer.OrdinalIgnoreCase);
            foreach (var (index, prompt) in columns) prompts[prompt] = index < rows.Rows[r].Length ? rows.Rows[r][index] ?? "" : "";
            var job = DataJob.Prepare(document, options.Quantity, options.Copies, prompts, starts, context.Clock, dataOptions, reserve: false);
            var engine = job.Engine;
            var rowErrors = engine.Validate(options.Quantity);
            var all = rowErrors.Concat(LabelCommand.CheckItems(document, engine, options.Quantity, rowErrors, ct)).ToList();
            if (all.Count > 0)
            {
                int line = r + 1;
                errors.AddRange(all.Select(e => e with { Message = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CsvRow, line, e.Message) }));
                continue;
            }
            if (errors.Count > 0) continue;
            try
            {
                var printJob = new PrintJob(document, options.Quantity, options.Copies, prompts, starts)
                {
                    Data = job.Context,
                    Origin = new Core.Production.PrintOrigin { Source = Core.Production.ProductionSource.CommandLine, DocumentPath = options.LabelPath, DataFile = options.CsvPath, Agent = Core.Automation.AiPrintAgent.CommandLine(context.Environment) },
                };
                // Spezifikation 0.3 §4.2: in der Sprache des Druckers bzw. des Etiketts (umwandeln: --druckersprache), nicht immer ZPL;
                // §4.4: mit dem Profil des Druckers und seinen Warnungen
                var jobWarnings = new List<Core.Devices.Profiles.PrintWarning>();
                var data = options.LanguageOverride is { } language
                    ? Core.Printing.Languages.PrinterLanguages.WriteJobBytes(printJob, engine, language, ZplWriter.MaxJobBytes - output.Length, ct)
                    : Core.Printing.Languages.PrinterLanguages.WriteForPrinter(printJob, engine, printer, ZplWriter.MaxJobBytes - output.Length, ct, jobWarnings);
                output.Write(data);
                jobs.Add(printJob);
                parts.Add(data);
                warnings.Add(jobWarnings);
                chain.Advance(job);
                if (starts.Keys.Any(running.Contains))
                    starts = starts.Where(s => !running.Contains(s.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
            }
            catch (ZplException ex)
            {
                int line = r + 1;
                errors.AddRange(ex.Errors.Select(e => e with { Message = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CsvRow, line, e.Message) }));
            }
        }
        return new Rows(output.ToArray(), jobs, parts, warnings, errors);
    }
}
