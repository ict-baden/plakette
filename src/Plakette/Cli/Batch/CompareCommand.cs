// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Cli.Batch;

/// <summary>
/// <c>vergleichen</c>/<c>compare</c> (Werkbank, Kapitel 14 IC-627): vergleicht zwei Etiketten – <c>.plakette</c> oder
/// jede Datei, die ein installiertes Modul lesen kann (z. B. ZPL) – nach Eigenschaften und Druckbild Punkt für Punkt;
/// schreibt auf Wunsch das Unterschiedsbild und einen Abnahmebericht (Markdown). Exitcode 0 = gleich, 2 = verschieden,
/// 3 = Fehler.
/// </summary>
internal static class CompareCommand
{
    private static readonly CliOption[] Options =
    [
        new("image", true, false, "--bild", "--image"),
        new("report", true, false, "--bericht", "--report"),
    ];

    public static int Run(IReadOnlyList<string> args, CliContext context)
    {
        var usage = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UsageCompare, CommandLine.CommandName);
        var parsed = CliArgs.Parse(args, Options, usage);
        var response = new CliResponse("compare", parsed.Json, context);
        parsed.Expect(2, 2, usage);
        var a = CliArgs.FullPath(parsed.Positional[0], usage);
        var b = CliArgs.FullPath(parsed.Positional[1], usage);
        LabelDocument before, after;
        string current = a;
        try
        {
            var secrets = context.Secrets();
            before = Load(a, context, secrets);
            current = b;
            after = Load(b, context, secrets);
        }
        catch (LabelImportException ex)
        {
            response.Error(CliCodes.FileInvalid, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
        catch (LabelFileException ex)
        {
            response.Error(CliCodes.FileInvalid, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
        var comparison = LabelDiff.Compare(before, after, context.Clock);
        response.Result["before"] = a;
        response.Result["after"] = b;
        int code = Report(comparison, parsed.Value("image") is { } image ? CliArgs.FullPath(image, usage) : null, response, finish: false);
        if (parsed.Value("report") is { } report)
        {
            var path = CliArgs.FullPath(report, usage);
            try
            {
                Core.Library.ServerFiles.RefuseWrite(path);
                Core.Settings.AtomicFile.Write(path, Encoding.UTF8.GetBytes(Markdown(a, b, comparison, parsed.Value("image"), context.Clock.Now)), ownerOnly: false);
                response.Result["report"] = path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                response.Error(CliCodes.Io, ex.Message);
                code = CommandLine.ExitError;
            }
        }
        return response.Finish(code);
    }

    /// <summary>Eine Datei als Etikett: <c>.plakette</c> direkt, alles andere über ein Import-Modul.</summary>
    private static LabelDocument Load(string path, CliContext context, ISecretSource secrets)
    {
        if (LabelFile.IsLabelPath(path) || !LabelImport.HasImporterFor(context.Modules(), path)) return LabelFile.Load(path);
        var options = new ImportOptions { Secrets = secrets };
        return LabelImport.ImportFile(context.Modules(), path, options, context.CancellationToken).Document;
    }

    /// <summary>Gibt den Vergleich aus (Text bzw. JSON), schreibt das Unterschiedsbild; Exitcode 0 = gleich, 2 = verschieden.</summary>
    internal static int Report(LabelComparison comparison, string? imagePath, CliResponse response, bool finish = true)
    {
        var changes = new JsonArray();
        foreach (var change in comparison.Changes)
        {
            changes.Add(new JsonObject
            {
                ["kind"] = change.Kind.ToString().ToLowerInvariant(),
                ["path"] = change.Path,
                ["before"] = change.Before,
                ["after"] = change.After,
            });
            response.Line(ChangeLine(change));
        }
        response.Result["same"] = comparison.Same;
        response.Result["changes"] = changes;
        int code = comparison.Same ? CommandLine.ExitOk : CommandLine.ExitFound;
        if (comparison.Image is { } image)
        {
            response.Result["image"] = new JsonObject
            {
                ["width"] = image.Width, ["height"] = image.Height, ["removedDots"] = image.Removed, ["addedDots"] = image.Added, ["same"] = image.Same,
            };
            response.Line(image.Same ? LibraryStrings.Library_Compare_ImageSame
                : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Compare_ImageDifferent, image.Removed, image.Added));
            if (imagePath is not null)
            {
                try
                {
                    Core.Library.ServerFiles.RefuseWrite(imagePath);
                    Core.Settings.AtomicFile.Write(imagePath, image.Difference, ownerOnly: false);
                    response.Result["imageFile"] = imagePath;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    response.Error(CliCodes.Io, ex.Message);
                    code = CommandLine.ExitError;
                }
            }
        }
        else if (comparison.ImageProblem is { } problem) response.Note(CliCodes.Io, problem);
        if (comparison.Changes.Count == 0) response.Line(LibraryStrings.Library_Compare_PropertiesSame);
        if (!comparison.Same) response.Note(CliCodes.Different, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Compare_Summary, comparison.Changes.Count));
        return finish ? response.Finish(code) : code;
    }

    /// <summary>Eine Änderung als Zeile: „~ Objekt „Titel“ › content: alt → neu“.</summary>
    internal static string ChangeLine(LabelChange change) => change.Kind switch
    {
        LabelChangeKind.Added => string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Compare_Added, change.Path, change.After),
        LabelChangeKind.Removed => string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Compare_Removed, change.Path, change.Before),
        _ => string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Compare_Changed, change.Path, change.Before, change.After),
    };

    /// <summary>Abnahmebericht als Markdown: Dateien, Ergebnis, Bildvergleich, Liste der Änderungen.</summary>
    internal static string Markdown(string a, string b, LabelComparison comparison, string? image, DateTimeOffset time)
    {
        var text = new StringBuilder();
        text.Append("# ").AppendLine(LibraryStrings.Library_Report_Title).AppendLine();
        text.AppendLine(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Report_Files, a, b)).AppendLine();
        text.AppendLine(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Report_Time, time.ToString("g", CultureInfo.CurrentCulture))).AppendLine();
        text.Append("**").Append(comparison.Same ? LibraryStrings.Library_Report_Same : LibraryStrings.Library_Report_Different).AppendLine("**").AppendLine();
        if (comparison.Image is { } diff)
        {
            text.Append("## ").AppendLine(LibraryStrings.Library_Report_Image).AppendLine();
            text.AppendLine(diff.Same ? LibraryStrings.Library_Compare_ImageSame
                : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Compare_ImageDifferent, diff.Removed, diff.Added)).AppendLine();
            if (image is not null) text.Append("![](").Append(image.Replace('\\', '/')).AppendLine(")").AppendLine();
        }
        text.Append("## ").AppendLine(LibraryStrings.Library_Report_Properties).AppendLine();
        if (comparison.Changes.Count == 0) text.AppendLine(LibraryStrings.Library_Compare_PropertiesSame);
        foreach (var change in comparison.Changes) text.Append("- ").AppendLine(ChangeLine(change).Replace("|", "\\|", StringComparison.Ordinal));
        return text.ToString();
    }
}
