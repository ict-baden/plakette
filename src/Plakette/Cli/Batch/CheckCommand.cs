// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json.Nodes;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering;
using Plakette.Core.Resources;
using SkiaSharp;

namespace Plakette.Cli.Batch;

/// <summary>
/// <c>pruefen</c>/<c>check</c>/<c>validate</c> (Kapitel 14 IC-561, B11 E9): Etikett laden und prüfen wie vor dem Druck
/// (Daten, Barcodes, Bilder, Lage – für jedes Etikett der Menge) plus die Befunde der Etikett-Prüfung von B11 (Schrift zu
/// klein, Ruhezone, außerhalb, Kontrast, Vorlage, alle Datensätze …) mit ihrer Behebung; ohne zu drucken.
/// <c>bild</c>/<c>render</c> (IC-560) und <c>umwandeln … datei.png|.pdf|.svg</c> (IC-572) schreiben das Druckbild bzw.
/// geben es an einen Exporter.
/// </summary>
internal static class CheckCommand
{
    private static readonly CliOption[] CheckOptions =
    [
        new("var", true, true, "--var"),
        new("start", true, true, "--start"),
        new("set", true, true, "--setzen", "--set"),
        new("quantity", true, false, "--menge", "--quantity", "--anzahl"),
        new("records", true, true, "--datensaetze", "--datensätze", "--records"),
        new("search", true, true, "--suche", "--search"),
        new("strict", false, false, "--streng", "--strict"),
        // B11: ohne die Prüfung aller Datensätze
        new("noRecords", false, false, "--ohne-datensaetze", "--ohne-datensätze", "--no-records"),
        // SEC-029/SEC-005: Ziele auf anderen Rechnern und eigenes SQL der Datei nur ausdrücklich
        new("allowRemote", false, false, "--netz-erlauben", "--allow-remote"),
        new("allowSql", false, false, "--sql-erlauben", "--allow-sql"),
    ];

    private static readonly CliOption[] RenderOptions =
    [
        new("var", true, true, "--var"),
        new("start", true, true, "--start"),
        new("set", true, true, "--setzen", "--set"),
        new("records", true, true, "--datensaetze", "--datensätze", "--records"),
        new("search", true, true, "--suche", "--search"),
        new("number", true, false, "--nummer", "--number"),
        new("scale", true, false, "--skalierung", "--scale"),
        new("png", false, false, "--png"),
        new("pdf", false, false, "--pdf"),
        new("svg", false, false, "--svg"),
        // SEC-029/SEC-005
        new("allowRemote", false, false, "--netz-erlauben", "--allow-remote"),
        new("allowSql", false, false, "--sql-erlauben", "--allow-sql"),
    ];

    /// <summary>Endungen, die <c>umwandeln</c> als Bild bzw. Export versteht.</summary>
    internal static readonly string[] ImageExtensions = [".png", ".pdf", ".svg"];

    /// <summary>Ist <c>umwandeln</c> mit diesen Argumenten ein Bild/Export (<c>--png</c>, <c>--pdf</c>, <c>--svg</c> oder Ziel mit dieser Endung)?</summary>
    public static bool IsImageConvert(IReadOnlyList<string> args)
    {
        // Spezifikation 0.3 §7 C1 Nr. 8: eine ausdrücklich gewählte Druckersprache schreibt immer Druckdaten, nie das Bild
        if (LabelCommandOptions.NamesLanguage(args)) return false;
        if (args.Any(a => a.Trim().ToLowerInvariant() is "--png" or "--pdf" or "--svg")) return true;
        var positional = args.Where(a => a.Trim().Length > 1 && !a.Trim().StartsWith('-')).ToList();
        if (positional.Count < 2 || !ImageExtensions.Contains(Path.GetExtension(positional[1].Trim()), StringComparer.OrdinalIgnoreCase)) return false;
        // Zusammenführung B14/B17: ein Etikett in der Sprache Raster wandelt umwandeln selbst in sein PDF (Druckausgabe)
        return !(Path.GetExtension(positional[1].Trim()).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && IsRasterLabel(positional[0].Trim()));
    }

    /// <summary>Ist die Datei ein Etikett mit der Druckersprache Raster (B17)? Nicht lesbar = nein.</summary>
    private static bool IsRasterLabel(string path)
    {
        try
        {
            return LabelFile.IsLabelPath(path) && File.Exists(path) && LabelFile.Load(path).Setup.Printer?.Language == PrinterLanguage.Raster;
        }
        catch (LabelFileException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>pruefen</c>: Exitcode 0 (keine Fehler; Warnungen werden aufgeführt), 2 (Fehler gefunden), 3 (nicht lesbar, falscher
    /// Aufruf); mit <c>--streng</c> zählen Warnungen als Fehler.
    /// </summary>
    public static int Run(IReadOnlyList<string> args, CliContext context)
    {
        var usage = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UsageCheck, CommandLine.CommandName);
        var parsed = CliArgs.Parse(args, CheckOptions, usage);
        var response = new CliResponse("check", parsed.Json, context);
        if (parsed.Positional.Count == 0) throw new UsageException(CliStrings.Cli_NoLabelFile, usage);
        bool several = parsed.Positional.Count > 1;
        var files = new JsonArray();
        int found = 0, unreadable = 0;
        foreach (var file in parsed.Positional.Select(p => CliArgs.FullPath(p, usage)))
        {
            var entry = new JsonObject { ["file"] = file };
            var problems = new JsonArray();
            LabelDocument document;
            try { document = LabelFile.Load(file); ItemNames.Register(document); }
            catch (LabelFileException ex)
            {
                unreadable++;
                entry["status"] = "unreadable";
                response.Error(CliCodes.FileInvalid, ex.Message);
                problems.Add(Problem("error", CliCodes.FileInvalid, ex.Message, null));
                entry["problems"] = problems;
                files.Add(entry);
                continue;
            }
            // Die Prüfungen des Drucks: dieselben wie „umwandeln“ mit den angegebenen Werten und Datensätzen
            var printErrors = PrintCheck(file, parsed, context);
            var findings = new List<(bool Error, string Code, string Text, string? ItemId, string? Fix)>();
            foreach (var message in printErrors) findings.Add((true, CliCodes.DataError, message, null, null));
            // B11: die Befunde der Etikett-Prüfung; alle Datensätze nur ohne eigene Auswahl (die prüft schon der Druck)
            bool all = parsed.Values("records").Count == 0 && parsed.Values("search").Count == 0;
            foreach (var issue in Plakette.Cli.CatalogCommands.LabelIssues(document, file, !parsed.Has("noRecords"), all, context,
                parsed.Has("allowRemote"), parsed.Has("allowSql")))
            {
                // Was der Druck schon gemeldet hat, nicht ein zweites Mal
                if (printErrors.Count > 0 && issue.Code is "check.item.error" or "check.data.error" or "check.records.invalid" or "check.print.unsupported") continue;
                findings.Add((issue.Severity == IssueSeverity.Error || parsed.Has("strict"), issue.Code, issue.Message, issue.ItemId, issue.FixText));
            }
            int errors = findings.Count(f => f.Error), warnings = findings.Count - errors;
            foreach (var finding in findings)
            {
                var problem = Problem(finding.Error ? "error" : "warning", finding.Code, finding.Text, finding.ItemId);
                if (finding.Fix is { } fix) problem["fix"] = fix;
                problems.Add(problem);
            }
            entry["status"] = errors > 0 ? "problems" : warnings > 0 ? "warnings" : "ok";
            entry["errors"] = errors;
            entry["warnings"] = warnings;
            entry["problems"] = problems;
            files.Add(entry);
            if (errors > 0) found++;
            if (findings.Count == 0)
            {
                response.Line(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Cli_NoFindings, several ? file : Path.GetFileName(file)));
                continue;
            }
            if (several) response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CheckProblems, file, errors, warnings));
            foreach (var finding in findings)
            {
                var kind = finding.Error ? CatalogStrings.Catalog_Cli_Error : CatalogStrings.Catalog_Cli_Warning;
                response.Line(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Cli_Finding, kind, finding.Text, finding.Code));
                if (finding.Fix is { } fix) response.Line("    " + string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Cli_Fix, fix));
            }
            response.Line(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Check_Summary, errors, warnings));
        }
        response.Result["files"] = files;
        return response.Finish(unreadable > 0 ? CommandLine.ExitError : found > 0 ? CommandLine.ExitFound : CommandLine.ExitOk);
    }

    private static JsonObject Problem(string level, string code, string text, string? itemId) =>
        new() { ["level"] = level, ["code"] = code, ["text"] = text, ["itemId"] = itemId };

    /// <summary>Die Fehler, die „umwandeln“ für diese Datei melden würde (leer = druckbar).</summary>
    private static List<string> PrintCheck(string file, CliArgs parsed, CliContext context)
    {
        var args = new List<string> { file, "-" };
        foreach (var (key, option) in new[] { ("var", "--var"), ("start", "--start"), ("set", "--set"), ("records", "--records"), ("search", "--search") })
            foreach (var value in parsed.Values(key)) { args.Add(option); args.Add(value); }
        if (parsed.Value("quantity") is { } quantity) { args.Add("--quantity"); args.Add(quantity); }
        if (parsed.Has("allowRemote")) args.Add("--allow-remote");
        if (parsed.Has("allowSql")) args.Add("--allow-sql");
        using var error = new StringWriter();
        var inner = new CliContext(TextWriter.Null, error)
        {
            SettingsPath = context.SettingsPath,
            Clock = context.Clock,
            Platform = context.Platform,
            OpenStandardOutput = () => Stream.Null,
            StandardOutputIsConsole = false,
            CancellationToken = context.CancellationToken,
        };
        int code;
        try
        {
            var options = LabelCommandOptions.Parse(LabelCommandKind.Convert, "check", args);
            code = LabelCommand.Run(options, inner);
        }
        catch (UsageException ex)
        {
            return [ex.Message];
        }
        if (code == CommandLine.ExitOk) return [];
        // Die Meldungen ohne „Fehler:“ und ohne die Überschrift der Fehlerliste – „Es wurde kein ZPL geschrieben:“ bzw. in
        // einer anderen Druckersprache „Es wurden keine Druckdaten geschrieben:“ (Spezifikation 0.3 §4.2, PrinterLanguages.NotWrittenHeader)
        var prefix = string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, "");
        var headers = new[] { CliStrings.Cli_NotConverted, DeviceStrings.Device_Cli_NotConverted }
            .Select(h => string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, h).TrimEnd())
            .ToHashSet(StringComparer.Ordinal);
        // UX-009: Hinweise („Hinweis: …“, auch mehrzeilig eingerückt) sind keine Fehler
        var note = string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Note, "");
        var result = new List<string>();
        bool inNote = false;
        foreach (var line in error.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            if (line.StartsWith(note, StringComparison.Ordinal)) { inNote = true; continue; }
            if (inNote && line.StartsWith(' ')) continue;
            inNote = false;
            if (headers.Contains(line.TrimEnd())) continue;
            var text = line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : line.Trim();
            if (text.StartsWith(note, StringComparison.Ordinal)) continue;
            result.Add(text);
        }
        return result;
    }

    // ================= bild/render, umwandeln → .png/.pdf/.svg =================

    /// <summary>
    /// <c>bild &lt;etikett&gt; &lt;datei.png&gt;</c>: das Druckbild (1 Bit, ein Pixel je Druckerpunkt, mit <c>--skalierung</c>
    /// vergrößert) als PNG; <c>.pdf</c>/<c>.svg</c> über einen installierten Exporter (B13).
    /// </summary>
    public static int Render(IReadOnlyList<string> args, CliContext context)
    {
        var usage = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UsageRender, CommandLine.CommandName);
        var parsed = CliArgs.Parse(args, RenderOptions, usage);
        var response = new CliResponse("render", parsed.Json, context);
        string? flag = parsed.Has("pdf") ? ".pdf" : parsed.Has("svg") ? ".svg" : parsed.Has("png") ? ".png" : null;
        parsed.Expect(flag is null ? 2 : 1, 2, usage);
        var labelPath = CliArgs.FullPath(parsed.Positional[0], usage);
        var output = CliArgs.FullPath(parsed.Positional.Count > 1 ? parsed.Positional[1] : Path.ChangeExtension(labelPath, flag!), usage);
        var extension = Path.GetExtension(output).ToLowerInvariant();
        if (!ImageExtensions.Contains(extension)) throw new UsageException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_RenderExtension, output), usage);
        if (LabelFile.IsLabelPath(output)) throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_OutputIsLabelFile, output), usage);
        int number = parsed.Number("number", 1, Core.Zpl.ZplWriter.MaxQuantity, 1, usage);
        double scale = 1;
        if (parsed.Value("scale") is { } scaleText && (!double.TryParse(scaleText, NumberStyles.Float, CultureInfo.InvariantCulture, out scale) || scale is <= 0 or > 8))
            throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_NumberOutOfRange, "--scale", scaleText, 0.1, 8), usage);

        LabelDocument document;
        try { document = LabelFile.Load(labelPath); ItemNames.Register(document); }
        catch (LabelFileException ex)
        {
            response.Error(CliCodes.FileInvalid, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
        var problems = new List<string>();
        var options = LabelCommandOptions.Parse(LabelCommandKind.Convert, "render", PassThrough(labelPath, parsed));
        ContentOverrides.Apply(document, options.Sets, problems);
        var prompts = LabelCommand.ResolvePrompts(document, options.Variables, problems);
        var starts = LabelCommand.ResolveStarts(document, options.Starts, problems);
        var databases = problems.Count == 0 ? CliDatabases.Load(document, options, prompts, starts, context, problems) : null;
        foreach (var problem in problems) response.Error(CliCodes.DataError, problem);
        if (problems.Count > 0) return response.Finish(CommandLine.ExitError);

        var job = DataJob.Prepare(document, number, 1, prompts, starts, context.Clock,
            new DataJobOptions { LabelFilePath = labelPath, Databases = databases }, reserve: false);
        var errors = job.Engine.Validate(number);
        foreach (var error in errors) response.Error(CliCodes.DataError, error.Message);
        if (errors.Count > 0) return response.Finish(CommandLine.ExitError);
        var data = job.Engine.Resolve(number - 1);

        try
        {
            Core.Library.ServerFiles.RefuseWrite(output);
            if (extension == ".png")
            {
                // Spezifikation 0.3 §4.6: ein Pixel je Druckerpunkt im Punktraster der gebundenen Sprache
                // (cab JScript und Brother QL: dpi / 25,4), wie Vorschau und Erzeuger.
                using var bitmap = LabelRenderer.Render(document, data, new Core.Rendering.RenderOptions
                {
                    Scale = scale,
                    MonochromeThreshold = 128,
                    DotsPerMm = Core.Printing.Languages.PrinterLanguageCatalog.Find(Core.Printing.Languages.PrinterLanguages.Bound(document))?.DotsPerMm,
                });
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                Core.Settings.AtomicFile.Write(output, encoded.ToArray(), ownerOnly: false);
                response.Result["width"] = bitmap.Width;
                response.Result["height"] = bitmap.Height;
            }
            else
            {
                var exporter = context.Modules().FindExporter(output);
                if (exporter is null)
                {
                    response.Error(CliCodes.Exporter, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_NoExporter, extension));
                    return response.Finish(CommandLine.ExitError);
                }
                using var stream = new MemoryStream();
                var result = exporter.Export(document, stream, new ExportOptions { Data = data }, context.CancellationToken);
                Core.Settings.AtomicFile.Write(output, stream.ToArray(), ownerOnly: false);
                foreach (var warning in result.Warnings) response.Note(CliCodes.Exporter, warning);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                                       or InsufficientMemoryException or LabelExportException)
        {
            response.Error(CliCodes.Io, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
        response.Result["output"] = output;
        response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Rendered, output));
        return response.Finish(CommandLine.ExitOk);
    }

    private static List<string> PassThrough(string labelPath, CliArgs parsed)
    {
        var args = new List<string> { labelPath, "-" };
        foreach (var (key, option) in new[] { ("var", "--var"), ("start", "--start"), ("set", "--set"), ("records", "--records"), ("search", "--search") })
            foreach (var value in parsed.Values(key)) { args.Add(option); args.Add(value); }
        if (parsed.Has("allowRemote")) args.Add("--allow-remote");
        if (parsed.Has("allowSql")) args.Add("--allow-sql");
        return args;
    }
}
