// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json.Nodes;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Import.Raster;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Cli.Batch;

/// <summary>
/// Stapel-Umwandlung (E13, Kapitel 14 IC-562, IC-568, IC-679): <c>umwandeln --stapel</c>/<c>convert --batch</c> und
/// <c>importieren</c>/<c>import</c> wandeln fremde Dateien (ZPL und die übrigen Druckdaten, Bilder – je nach installierten
/// Modulen) in <c>.plakette</c> um, mit Bericht je Datei; <c>migrieren</c>/<c>migrate</c> bringt alte Plakette-Dateien
/// (Formatversion 1) auf die aktuelle Formatversion. Ziel kann ein Ordner oder eine Bibliothek sein.
/// </summary>
/// <remarks>
/// Zusammenführung B12/B14: <c>importieren</c> gibt es nur hier, mit den Optionen beider Bausteine – Ziel als Argument oder
/// <c>--ausgabe</c>, <c>--dpi</c> und <c>--etikett</c> für den ZPL-Import (Einstellungen des Importers), <c>--bericht</c>
/// gleich <c>--details</c>, Ordner, Bibliothek und <c>--json</c>; <c>--einpassen</c>, <c>--ausschnitt</c>, <c>--drehen</c> und
/// <c>--rand</c> bringen ein PDF oder Bild auf eine Etikettengröße. Der Mitschnitt (<c>mitschneiden --importieren</c>) ruft es auf.
/// </remarks>
internal static class BatchCommand
{
    private static readonly CliOption[] ConvertOptions =
    [
        new("batch", false, false, "--stapel", "--batch"),
        new("recursive", false, false, "--rekursiv", "--recursive"),
        new("overwrite", false, false, "--ueberschreiben", "--überschreiben", "--overwrite"),
        new("library", true, false, "--bibliothek", "--library"),
        new("details", false, false, "--details", "--bericht", "--report"),
        // B12: Ziel als Option, Einstellungen des Importers (Auflösung der Datei, ein Etikett der Datei)
        new("output", true, false, "--ausgabe", "--output", "-o"),
        new("dpi", true, false, "--dpi"),
        new("label", true, false, "--etikett", "--label"),
        // PDF und Bilder: auf die Etikettengröße bringen (PageFitOptions)
        new(PageFitOptions.FitSetting, true, false, "--einpassen", "--fit"),
        new(PageFitOptions.CropSetting, true, false, "--ausschnitt", "--crop"),
        new(PageFitOptions.RotateSetting, true, false, "--drehen", "--rotate"),
        new(PageFitOptions.MarginSetting, true, false, "--rand", "--margin"),
    ];

    private static readonly CliOption[] MigrateOptions =
    [
        new("recursive", false, false, "--rekursiv", "--recursive"),
        new("output", true, false, "--ziel", "--output"),
        new("dryRun", false, false, "--probe", "--dry-run"),
        new("noBackup", false, false, "--ohne-sicherung", "--no-backup"),
    ];

    /// <summary><c>umwandeln --stapel</c> (<paramref name="batchForm"/>) bzw. <c>importieren</c>.</summary>
    public static int Run(bool batchForm, IReadOnlyList<string> args, CliContext context)
    {
        var usage = Usage(batchForm ? LibraryStrings.Library_Cli_UsageBatch : LibraryStrings.Library_Cli_UsageImport);
        var parsed = CliArgs.Parse(args, ConvertOptions, usage);
        var response = new CliResponse(batchForm ? "convert.batch" : "import", parsed.Json, context);
        parsed.Expect(1, 2, usage);
        var source = CliArgs.FullPath(parsed.Positional[0], usage);
        if (parsed.Positional.Count > 1 && parsed.Has("output")) throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_UnexpectedArgument, parsed.Positional[1]), usage);
        string? target = parsed.Positional.Count > 1 ? parsed.Positional[1] : parsed.Value("output");
        bool recursive = parsed.Has("recursive"), overwrite = parsed.Has("overwrite");
        if (batchForm && !Directory.Exists(source))
        {
            response.Error(CliCodes.FileMissing, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_FolderMissing, source));
            return response.Finish(CommandLine.ExitError);
        }
        if (batchForm && target is null && !parsed.Has("library")) throw new UsageException(LibraryStrings.Library_Cli_MissingArgument, usage);
        if (B14Commands.RefuseSave(context, response)) return response.Finish(CommandLine.ExitRefused);

        var catalog = context.Modules();
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parsed.Value("dpi") is { } dpi) settings[Core.Import.Zpl.ZplImporter.DpiSetting] = dpi.Trim();
        if (parsed.Value("label") is { } label) settings[Core.Import.Zpl.ZplImporter.LabelSetting] = label.Trim();
        foreach (var key in PageFitOptions.Settings)
            if (parsed.Value(key) is { } value) settings[key] = value.Trim();
        var options = new ImportOptions { Secrets = context.Secrets(), Settings = settings };
        TemplateLibrary? library = null;
        if (parsed.Value("library") is { } libraryPath)
        {
            try
            {
                library = TemplateLibrary.Open(CliArgs.FullPath(libraryPath, usage), LibraryCommand.User(context));
            }
            catch (LibraryException ex)
            {
                response.Error(ex.Code, ex.Message);
                return response.Finish(CommandLine.ExitError);
            }
        }

        // Eine einzelne Datei (importieren)
        if (!batchForm && File.Exists(source)) return ImportOne(source, target, overwrite, catalog, options, library, response, context, parsed.Has("details"));
        if (!Directory.Exists(source))
        {
            response.Error(CliCodes.FileMissing, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_SourceMissing, source));
            return response.Finish(CommandLine.ExitError);
        }

        // Ein Ordner lässt Bilder und PDF aus: Größe und Ausschnitt hätten keine Wirkung
        if (PageFitOptions.IsRequested(options))
        {
            response.Error(CliCodes.ImportFailed, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FitNeedsFile, source));
            return response.Finish(CommandLine.ExitError);
        }

        // Ein Ordner: Ziel ist ein Ordner (Standard: derselbe) oder die Bibliothek (Unterordner wie in der Quelle)
        string output = library is null ? CliArgs.FullPath(target ?? source, usage)
            : Path.Combine(Path.GetTempPath(), "plakette-stapel-" + Guid.NewGuid().ToString("N")[..8]);
        IReadOnlyList<BatchConversion> results;
        try
        {
            results = LabelImport.ConvertFolder(catalog, source, output, options, recursive, overwrite || library is not null, context.CancellationToken);
            if (library is not null) results = IntoLibrary(results, output, target, overwrite, library);
        }
        finally
        {
            if (library is not null) TryDelete(output);
        }
        return Report(results, catalog, response, parsed.Has("details"), library is null ? null : library.Root);
    }

    private static int ImportOne(string source, string? target, bool overwrite, ModuleCatalog catalog, ImportOptions options, TemplateLibrary? library,
        CliResponse response, CliContext context, bool details)
    {
        string usage = Usage(LibraryStrings.Library_Cli_UsageImport);
        if (!LabelImport.HasImporterFor(catalog, source))
        {
            response.Error(CliCodes.ImportNoImporter, string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_NoImporter, Path.GetFileName(source)));
            Installed(catalog, response);
            return response.Finish(CommandLine.ExitError);
        }
        string? output = null, relative = null;
        if (library is not null) relative = LibraryPaths.TryNormalize(target ?? Path.GetFileNameWithoutExtension(source), template: true)
            ?? throw new UsageException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_InvalidPath, target), usage);
        else
        {
            output = CliArgs.FullPath(target ?? Path.ChangeExtension(source, LabelFile.Extension), usage);
            if (Directory.Exists(output)) output = Path.Combine(output, Path.ChangeExtension(Path.GetFileName(source), LabelFile.Extension));
            if (!LabelFile.IsLabelPath(output)) output += LabelFile.Extension;
            if (!overwrite && File.Exists(output))
            {
                response.Error(CliCodes.ImportTargetExists, string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_TargetExists, Path.GetFileName(output)));
                return response.Finish(CommandLine.ExitError);
            }
        }
        BatchConversion result;
        int? labels = null;
        try
        {
            var imported = LabelImport.ImportFile(catalog, source, options, context.CancellationToken);
            if (library is not null)
            {
                var bytes = LabelFile.SerializeToUtf8(imported.Document);
                var comment = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Version_Imported, Path.GetFileName(source));
                if (File.Exists(library.FullPath(relative!)))
                {
                    if (!overwrite) throw new LibraryException(LibraryErrorKind.Exists, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_Exists, relative));
                    library.Commit(relative!, bytes, comment, LibraryVersionKind.Import);
                }
                else library.Add(relative!, bytes, comment, LibraryVersionKind.Import);
                output = library.FullPath(relative!);
            }
            else LabelFile.Save(imported.Document, output!);
            result = new BatchConversion(source, output, imported.Report, null);
            labels = imported.Document.Labels.Count;
        }
        catch (LabelImportException ex)
        {
            result = new BatchConversion(source, null, null, ex.Message, BatchSkip.None, ex.Problem, ex.SecretKey);
        }
        catch (Exception ex) when (ex is LabelFileException or LibraryException)
        {
            result = new BatchConversion(source, null, null, ex.Message);
        }
        return Report([result], catalog, response, details, library?.Root, labels);
    }

    /// <summary>Legt die umgewandelten Dateien in die Bibliothek (neu als Version 1, vorhandene als neue Version).</summary>
    internal static IReadOnlyList<BatchConversion> IntoLibrary(IReadOnlyList<BatchConversion> results, string temp, string? folder, bool overwrite, TemplateLibrary library)
    {
        var list = new List<BatchConversion>();
        foreach (var result in results)
        {
            if (result.Target is null) { list.Add(result); continue; }
            var relativeInTemp = Path.GetRelativePath(temp, result.Target).Replace('\\', '/');
            var relative = string.IsNullOrWhiteSpace(folder) ? relativeInTemp : folder.Trim().Trim('/', '\\') + "/" + relativeInTemp;
            try
            {
                var path = LibraryPaths.Normalize(relative, template: true);
                var bytes = File.ReadAllBytes(result.Target);
                var comment = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Version_Imported, Path.GetFileName(result.Source));
                if (File.Exists(library.FullPath(path)))
                {
                    if (!overwrite) throw new LibraryException(LibraryErrorKind.Exists, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_Exists, path));
                    library.Commit(path, bytes, comment, LibraryVersionKind.Import);
                }
                else library.Add(path, bytes, comment, LibraryVersionKind.Import);
                list.Add(result with { Target = library.FullPath(path) });
            }
            catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
            {
                list.Add(result with { Target = null, Error = ex.Message });
            }
        }
        return list;
    }

    /// <summary>
    /// Bericht je Datei und Summe; Exitcode 0 (alle umgewandelt oder schon vorhanden), 1 (teilweise, auch wenn für einige
    /// Dateien das Importmodul fehlt), 3 (keine). Vorhandene Ziele zählen nicht als Fehler (UX-011), fehlende Module stehen
    /// als Warnung mit Hinweis im Bericht (UX-006).
    /// </summary>
    private static int Report(IReadOnlyList<BatchConversion> results, ModuleCatalog catalog, CliResponse response, bool details, string? libraryRoot, int? labels = null)
    {
        var files = new JsonArray();
        int done = 0, failed = 0, exists = 0;
        foreach (var result in results)
        {
            var importer = result.Report is { } r ? catalog.Importers.FirstOrDefault(i => i.Id == r.ImporterId) : null;
            var entry = new JsonObject { ["source"] = result.Source, ["target"] = result.Target };
            if (result.Skipped != BatchSkip.None)
            {
                exists++;
                entry["status"] = "exists";
                entry["error"] = result.Error;
                response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileSkipped, ShortPath(result.Source), result.Error));
            }
            else if (result.Error is not null)
            {
                var error = result.Error;
                failed++;
                entry["status"] = "failed";
                entry["error"] = error;
                if (result.Problem != ImportProblem.None) entry["problem"] = result.Problem.ToString();
                response.Error(CliCodes.ImportFailed, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileFailed, result.Source, error));
            }
            else
            {
                done++;
                var report = result.Report!;
                int taken = report.Count(ImportOutcome.Taken), approximated = report.Count(ImportOutcome.Approximated), missing = report.Count(ImportOutcome.Missing);
                entry["status"] = "done";
                entry["importer"] = report.ImporterId;
                entry["taken"] = taken;
                entry["approximated"] = approximated;
                entry["missing"] = missing;
                var lines = new JsonArray();
                foreach (var item in report.Entries)
                {
                    lines.Add(new JsonObject
                    {
                        ["outcome"] = item.Outcome.ToString().ToLowerInvariant(),
                        ["code"] = item.Code,
                        ["location"] = item.Location,
                        ["text"] = ImportReport.Describe(item, importer?.Messages),
                    });
                }
                entry["entries"] = lines;
                // Eine Datei (B12): mit der Zahl der Etiketten; ein Ordner (B14): je Datei eine Zeile
                if (labels is { } count)
                {
                    entry["labels"] = count;
                    response.Line(string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Cli_Imported, Path.GetFileName(result.Source), result.Target, count, taken, approximated, missing));
                }
                else response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileDone, result.Source, result.Target, taken, approximated, missing));
                // Was nicht 1:1 ankam, gehört in den Bericht je Datei (E12); mit --details auch das Übernommene
                foreach (var item in report.Entries.Where(e => details || e.Outcome != ImportOutcome.Taken))
                    response.Line("    " + ImportReport.Describe(item, importer?.Messages));
            }
            files.Add(entry);
        }
        response.Result["files"] = files;
        response.Result["converted"] = done;
        response.Result["failed"] = failed;
        response.Result["skippedExisting"] = exists;
        if (libraryRoot is not null) response.Result["library"] = libraryRoot;
        if (results.Count == 0)
        {
            response.Note(CliCodes.Skipped, LibraryStrings.Library_Cli_NothingToConvert);
            // Ein Ordner: nur die Endungen, die die Umwandlung ganzer Ordner nimmt (ohne Bilddateien, C18c)
            Installed(LabelImport.FolderImporters(catalog), response);
        }
        if (labels is null)
            response.Line(exists == 0
                ? string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_BatchSummary, done, failed)
                : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_BatchSummarySkipped, done, exists, failed));
        int problems = failed, fine = done + exists;
        int code = problems == 0 ? CommandLine.ExitOk : fine == 0 ? CommandLine.ExitError : CommandLine.ExitPartial;
        return response.Finish(code);
    }

    /// <summary>Kurzer Pfad für die Ausgabe: relativ zum aktuellen Ordner, wenn er darin liegt (UX-011: keine langen Pfade je Zeile).</summary>
    private static string ShortPath(string path)
    {
        try
        {
            var relative = Path.GetRelativePath(Environment.CurrentDirectory, path);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative;
        }
        catch (ArgumentException) { return path; }
    }

    /// <summary>Welche Endungen die installierten Module lesen (Hinweis).</summary>
    private static void Installed(ModuleCatalog catalog, CliResponse response) => Installed(catalog.Importers, response);

    /// <summary>Welche Endungen <paramref name="importers"/> lesen (Hinweis).</summary>
    private static void Installed(IEnumerable<ILabelImporter> importers, CliResponse response)
    {
        var extensions = importers.SelectMany(i => i.Extensions).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        response.Note(CliCodes.ImportNoImporter, extensions.Count == 0 ? LibraryStrings.Library_Cli_NoImporters
            : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Importers, string.Join(", ", extensions)));
    }

    // ================= migrieren =================

    /// <summary>
    /// <c>migrieren</c>/<c>migrate</c> (IC-568): liest Plakette-Dateien älterer Formatversionen und schreibt sie in der
    /// aktuellen (an Ort und Stelle mit Sicherung <c>.v1.bak</c>, oder nach <c>--ziel</c>). Aktuelle Dateien bleiben.
    /// </summary>
    public static int Migrate(IReadOnlyList<string> args, CliContext context)
    {
        var usage = Usage(LibraryStrings.Library_Cli_UsageMigrate);
        var parsed = CliArgs.Parse(args, MigrateOptions, usage);
        var response = new CliResponse("migrate", parsed.Json, context);
        parsed.Expect(1, 1, usage);
        var source = CliArgs.FullPath(parsed.Positional[0], usage);
        string? output = parsed.Value("output") is { } o ? CliArgs.FullPath(o, usage) : null;
        bool dryRun = parsed.Has("dryRun");
        if (!dryRun && B14Commands.RefuseSave(context, response)) return response.Finish(CommandLine.ExitRefused);
        List<string> files;
        string baseFolder;
        if (File.Exists(source)) { files = [source]; baseFolder = Path.GetDirectoryName(source)!; }
        else if (Directory.Exists(source))
        {
            baseFolder = source;
            files = Directory.EnumerateFiles(source, "*" + LabelFile.Extension, parsed.Has("recursive") ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Where(f => !LibraryPaths.IsHidden(Path.GetRelativePath(source, f).Replace('\\', '/'))).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        else
        {
            response.Error(CliCodes.FileMissing, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_SourceMissing, source));
            return response.Finish(CommandLine.ExitError);
        }

        var list = new JsonArray();
        int migrated = 0, current = 0, failed = 0;
        foreach (var file in files)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var entry = new JsonObject { ["source"] = file };
            try
            {
                var text = File.ReadAllText(file);
                int version = FormatVersionOf(text);
                entry["formatVersion"] = version;
                var target = output is null ? file : Path.Combine(output, Path.GetRelativePath(baseFolder, file));
                // Spezifikation 0.3 E1: Ziel ist die nötige Version (RequiredVersion) – eine v2-Datei ohne Sprache aus 0.3 bleibt
                // unverändert (keine Sicherung, keine Meldung „2 → 3“)
                LabelDocument? document = null;
                int required = LabelDocument.CurrentFormatVersion;
                if (version < LabelDocument.CurrentFormatVersion || output is not null)
                {
                    document = LabelFile.Deserialize(text);
                    required = LabelFile.RequiredVersion(document);
                }
                if (version >= required && output is null)
                {
                    current++;
                    entry["status"] = "current";
                    response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_MigrateCurrent, file));
                }
                else
                {
                    document ??= LabelFile.Deserialize(text);
                    entry["targetVersion"] = required;
                    if (!dryRun)
                    {
                        Core.Library.ServerFiles.RefuseWrite(target);
                        if (output is null && !parsed.Has("noBackup")) File.Copy(file, file + ".v" + version.ToString(CultureInfo.InvariantCulture) + ".bak", overwrite: true);
                        LabelFile.Save(document, target);
                    }
                    migrated++;
                    entry["status"] = dryRun ? "wouldMigrate" : "migrated";
                    entry["target"] = target;
                    response.Line(string.Format(CultureInfo.CurrentCulture, dryRun ? LibraryStrings.Library_Cli_MigrateWould : LibraryStrings.Library_Cli_Migrated,
                        file, version, required));
                }
            }
            catch (Exception ex) when (ex is LabelFileException or IOException or UnauthorizedAccessException)
            {
                failed++;
                entry["status"] = "failed";
                entry["error"] = ex.Message;
                response.Error(CliCodes.FileInvalid, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileFailed, Path.GetFileName(file), ex.Message));
            }
            list.Add(entry);
        }
        response.Result["files"] = list;
        response.Result["migrated"] = migrated;
        response.Result["current"] = current;
        response.Result["failed"] = failed;
        response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_MigrateSummary, migrated, current, failed));
        return response.Finish(failed == 0 ? CommandLine.ExitOk : migrated + current == 0 ? CommandLine.ExitError : CommandLine.ExitPartial);
    }

    /// <summary>Formatversion einer Datei (fehlt sie: mit „labels“ 2, sonst 1 – wie das Lesen).</summary>
    private static int FormatVersionOf(string text)
    {
        try
        {
            var node = JsonNode.Parse(text, documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (node is not JsonObject obj) return 0;
            foreach (var (key, value) in obj)
                if (key.Equals("formatVersion", StringComparison.OrdinalIgnoreCase) && value is JsonValue v && v.TryGetValue<double>(out var d)) return (int)d;
            return obj.Any(p => p.Key.Equals("labels", StringComparison.OrdinalIgnoreCase)) ? 2 : 1;
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
    }

    private static string Usage(string format) => string.Format(CultureInfo.CurrentCulture, format, CommandLine.CommandName);

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Temp-Ordner bleibt liegen – stört nicht */ }
    }
}
