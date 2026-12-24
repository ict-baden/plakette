// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json.Nodes;
using Plakette.Core.Resources;

namespace Plakette.Cli.Batch;

/// <summary>
/// Antwort eines Befehls von B14 (Kapitel 14 IC-556, IC-557, IC-345): Text für Menschen (stdout, Fehler auf stderr) oder
/// mit <c>--json</c> genau ein JSON-Objekt auf stdout – mit Befehl, Exitcode, Status, Meldungen mit festem Fehlercode und
/// dem Ergebnis. Der Exitcode ist in beiden Fällen derselbe (<see cref="CommandLine"/>: 0, 1, 2, 3, 4).
/// </summary>
internal sealed class CliResponse
{
    private readonly CliContext _context;
    private readonly JsonArray _messages = [];

    /// <summary>Für <paramref name="command"/> (feste Kennung, z. B. „library.history“).</summary>
    public CliResponse(string command, bool json, CliContext context)
    {
        Command = command;
        Json = json;
        _context = context;
    }

    /// <summary>Kennung des Befehls in der JSON-Ausgabe.</summary>
    public string Command { get; }

    /// <summary>Ausgabe als JSON?</summary>
    public bool Json { get; }

    /// <summary>Das Ergebnis (nur JSON).</summary>
    public JsonObject Result { get; } = [];

    /// <summary>Gab es einen Fehler?</summary>
    public bool HasErrors { get; private set; }

    /// <summary>Eine Zeile für Menschen (stdout); mit JSON nicht ausgegeben.</summary>
    public void Line(string text)
    {
        if (!Json) _context.Output.WriteLine(text);
    }

    /// <summary>Ein Fehler mit festem Code: stderr „Fehler: …“ bzw. als Meldung im JSON.</summary>
    public void Error(string code, string text)
    {
        HasErrors = true;
        Add("error", code, text);
        if (!Json) WriteLines(_context.Error, Format(CliStrings.Cli_Error, text));
    }

    /// <summary>Ein Hinweis mit festem Code: stderr „Hinweis: …“ bzw. als Meldung im JSON.</summary>
    public void Note(string code, string text)
    {
        Add("note", code, text);
        if (!Json) WriteLines(_context.Error, Format(CliStrings.Cli_Note, text));
    }

    /// <summary>Eine Warnung mit festem Code (z. B. Datei übersprungen, Modul fehlt): stderr „Warnung: …“ bzw. als Meldung im JSON.</summary>
    public void Warning(string code, string text)
    {
        Add("warning", code, text);
        if (!Json) WriteLines(_context.Error, Format(CliStrings.Cli_Warning, text));
    }

    /// <summary>Beendet die Antwort; mit JSON wird jetzt das Objekt geschrieben. Ergebnis: <paramref name="exitCode"/>.</summary>
    public int Finish(int exitCode)
    {
        if (!Json) return exitCode;
        var document = new JsonObject
        {
            ["command"] = Command,
            ["exitCode"] = exitCode,
            ["status"] = Status(exitCode),
            ["messages"] = _messages,
            ["result"] = Result,
        };
        _context.Output.WriteLine(CliJson.Write(document));
        return exitCode;
    }

    /// <summary>Name des Exitcodes im JSON.</summary>
    internal static string Status(int exitCode) => exitCode switch
    {
        CommandLine.ExitOk => "ok",
        CommandLine.ExitPartial => "partial",
        CommandLine.ExitFound => "found",
        CommandLine.ExitRefused => "refused",
        _ => "error",
    };

    /// <summary>Zeitpunkt im JSON (ISO 8601 mit Verschiebung, unabhängig von der Sprache).</summary>
    internal static string Time(DateTimeOffset time) => time.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private void Add(string level, string code, string text) => _messages.Add(new JsonObject { ["level"] = level, ["code"] = code, ["text"] = text });

    private static void WriteLines(TextWriter writer, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        writer.WriteLine(lines[0]);
        foreach (var line in lines.Skip(1)) if (line.Length > 0) writer.WriteLine("  " + line);
    }

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}

/// <summary>Feste Fehlercodes der Befehlszeile (IC-345); die der Bibliothek kommen aus <see cref="Core.Library.LibraryException.Code"/>.</summary>
internal static class CliCodes
{
    public const string Usage = "usage";
    public const string FileMissing = "file.notFound";
    public const string FileInvalid = "file.invalid";
    public const string Io = "io";
    public const string DataError = "data.error";
    public const string ItemError = "item.error";
    public const string ImportFailed = "import.failed";
    public const string ImportTargetExists = "import.targetExists";
    public const string ImportNoImporter = "import.noImporter";
    public const string Refused = "policy.refused";
    public const string PrinterUnreachable = "printer.unreachable";
    public const string PrinterProblem = "printer.problem";
    public const string Different = "compare.different";
    public const string Exporter = "export.noExporter";
    public const string Done = "done";
    public const string Skipped = "skipped";
}

/// <summary>Eine Option eines Befehls von B14 mit deutschen und englischen Namen.</summary>
/// <param name="Key">Interne Kennung.</param>
/// <param name="TakesValue">Folgt ein Wert (<c>--x wert</c> oder <c>--x=wert</c>)?</param>
/// <param name="Repeatable">Darf mehrfach vorkommen?</param>
/// <param name="Names">Namen mit „--“.</param>
internal sealed record CliOption(string Key, bool TakesValue, bool Repeatable, params string[] Names);

/// <summary>
/// Streng geprüfte Argumente eines Befehls von B14: unbekannte und doppelte Optionen, fehlende Werte sind Fehler
/// (<see cref="UsageException"/>); <c>--json</c> und die Hilfewörter gelten überall.
/// </summary>
internal sealed class CliArgs
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);

    /// <summary>Argumente ohne „-“ in ihrer Reihenfolge.</summary>
    public List<string> Positional { get; } = [];

    /// <summary><c>--json</c> angegeben.</summary>
    public bool Json { get; private set; }

    /// <summary>Ein Hilfewort kam vor.</summary>
    public bool Help { get; private set; }

    /// <summary>Gilt die Option?</summary>
    public bool Has(string key) => _values.ContainsKey(key);

    /// <summary>Der Wert (letzter) oder null.</summary>
    public string? Value(string key) => _values.TryGetValue(key, out var list) && list.Count > 0 ? list[^1] : null;

    /// <summary>Alle Werte einer wiederholbaren Option.</summary>
    public IReadOnlyList<string> Values(string key) => _values.TryGetValue(key, out var list) ? list : [];

    /// <summary>Liest <paramref name="args"/>; <paramref name="usage"/> steht bei Fehlern dabei.</summary>
    public static CliArgs Parse(IReadOnlyList<string> args, IReadOnlyList<CliOption> options, string usage)
    {
        var result = new CliArgs();
        // --json und Hilfe zuerst: auch ein falscher Aufruf antwortet dann als JSON bzw. zeigt die Hilfe
        foreach (var raw in args)
        {
            var arg = raw.Trim();
            if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase)) result.Json = true;
            else if (CommandLine.IsHelpWord(arg)) result.Help = true;
        }
        if (result.Help) return result;
        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            if (arg.Length == 0 || arg.Equals("--json", StringComparison.OrdinalIgnoreCase)) continue;
            if (arg.Length == 1 || arg[0] != '-')
            {
                result.Positional.Add(arg);
                continue;
            }
            string name = arg;
            string? value = null;
            int eq = arg.IndexOf('=', StringComparison.Ordinal);
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = arg[..eq];
                value = args[i][(args[i].IndexOf('=', StringComparison.Ordinal) + 1)..];
            }
            var option = options.FirstOrDefault(o => o.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
                ?? throw new UsageException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UnknownOption, name), usage);
            if (!option.TakesValue)
            {
                if (value is not null) throw new UsageException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_NoValue, name), usage);
                value = "";
            }
            else if (value is null)
            {
                if (i + 1 >= args.Count || args[i + 1].TrimStart().StartsWith("--", StringComparison.Ordinal))
                    throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_MissingValue, name), usage);
                value = args[++i];
            }
            if (option.TakesValue && value.Trim().Length == 0)
                throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_MissingValue, name), usage);
            if (!result._values.TryGetValue(option.Key, out var list)) result._values[option.Key] = list = [];
            else if (!option.Repeatable) throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_DuplicateOption, name), usage);
            list.Add(value);
        }
        return result;
    }

    /// <summary>Zahl ≥ <paramref name="min"/> oder Fehler.</summary>
    public int Number(string key, int min, int max, int fallback, string usage)
    {
        if (Value(key) is not { } text) return fallback;
        if (int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max) return n;
        throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_NumberOutOfRange, key, text, min, max), usage);
    }

    /// <summary>Genau <paramref name="count"/> Argumente ohne „-“, sonst Fehler.</summary>
    public void Expect(int min, int max, string usage)
    {
        if (Positional.Count < min) throw new UsageException(LibraryStrings.Library_Cli_MissingArgument, usage);
        if (Positional.Count > max) throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_UnexpectedArgument, Positional[max]), usage);
    }

    /// <summary>Voller Pfad oder Fehler.</summary>
    public static string FullPath(string path, string usage)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new UsageException(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_InvalidPath, path), usage);
        }
    }
}
