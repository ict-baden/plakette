// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

// Allgemeine Aktionen und Variablen: Dokument/Programm, Meldung, Skript (als Formel), Variablen setzen, leeren, bearbeiten, laden, speichern
internal sealed partial class FormRun
{
    private async Task OpenDocumentAsync(FormAction action, CancellationToken ct)
    {
        string target = Text(action, "file").Trim();
        if (target.Length == 0) throw new FormActionException(FormStrings.Form_Run_FileMissing);
        bool isUrl = Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
        if (Uri.TryCreate(target, UriKind.Absolute, out var other) && !other.IsFile && !isUrl)
            throw new FormActionException(Format(FormStrings.Form_Run_SchemeNotAllowed, other.Scheme));
        var info = new ProcessStartInfo
        {
            FileName = isUrl ? target : PathOf(target),
            UseShellExecute = true,
            WindowStyle = Flag(action, "hideWindow") ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
        };
        // SEC-013: je Wort der Vorlage ein Argument – ein eingesetzter Wert (Scanner, Datenbank) bleibt ein Argument und
        // kann keine weiteren anhängen; Interpreter mit eingesetzten Werten nur mit der Richtlinie „Erlauben“
        var arguments = ArgumentsOf(action.Get("arguments"));
        CheckInterpreter(action, info.FileName, isUrl);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        // Die Bestätigung gilt für genau dieses Programm mit genau diesen Argumenten (ändern sie sich, wird erneut gefragt)
        await session.CheckPolicyAsync(action, FormRisk.StartProgram, DescribeProgram(action, info.FileName, arguments, isUrl), ct).ConfigureAwait(false);
        if (!isUrl && !File.Exists(info.FileName) && !Directory.Exists(info.FileName))
            throw new FormActionException(Format(FormStrings.Form_Run_FileNotFound, info.FileName));
        int exit = await Services.StartProcess(info, Flag(action, "waitForExit"), ct).ConfigureAwait(false);
        if (Raw(action, "exitCodeVariable") is { Length: > 0 } variable) await SetAsync(variable, exit.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Die Argumente aus der Vorlage: getrennt an Leerraum außerhalb von Anführungszeichen und Platzhaltern, Anführungszeichen
    /// fassen zusammen und fallen weg; jedes Wort wird für sich eingesetzt und bleibt genau ein Argument.
    /// </summary>
    internal List<string> ArgumentsOf(string template)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        int braces = 0;
        foreach (char c in template ?? "")
        {
            if (c == '{') braces++;
            else if (c == '}' && braces > 0) braces--;
            if (braces == 0 && c == '"') { quoted = !quoted; any = true; continue; }
            if (braces == 0 && !quoted && char.IsWhiteSpace(c))
            {
                if (word.Length > 0 || any) words.Add(word.ToString());
                word.Clear();
                any = false;
                continue;
            }
            word.Append(c);
        }
        if (word.Length > 0 || any) words.Add(word.ToString());
        return words.Select(w => session.Render(w, context)).ToList();
    }

    /// <summary>Programme, die Befehle aus ihren Argumenten bzw. ihrer Datei ausführen (Skripte, Shells, Installationsprogramme).</summary>
    internal static bool IsInterpreter(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".bat" or ".cmd" or ".ps1" or ".psm1" or ".psd1" or ".vbs" or ".vbe" or ".js" or ".jse" or ".wsf" or ".wsh"
            or ".hta" or ".msc" or ".msi" or ".msp" or ".scr" or ".com" or ".pif" or ".lnk" or ".url" or ".reg" or ".sh" or ".bash"
            or ".py" or ".pyw" or ".pl" or ".rb" or ".jar" or ".appref-ms" or ".application" or ".cpl" or ".inf") return true;
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return name is "cmd" or "powershell" or "powershell_ise" or "pwsh" or "wscript" or "cscript" or "mshta" or "rundll32"
            or "regsvr32" or "msiexec" or "msbuild" or "installutil" or "regasm" or "regsvcs" or "certutil" or "bitsadmin" or "wmic"
            or "forfiles" or "schtasks" or "reg" or "bash" or "sh" or "zsh" or "dash" or "python" or "python3" or "py" or "perl"
            or "ruby" or "node" or "java" or "javaw" or "osascript" or "env" or "xdg-open" or "open" or "explorer" or "conhost"
            or "wsl" or "curl" or "wget";
    }

    /// <summary>Beschreibung von „Dokument/Programm öffnen“ für die Rückfrage (wie in <see cref="OpenDocumentAsync"/>); null bei einem Fehler.</summary>
    private string? DescribeOpenDocument(FormAction action)
    {
        string file;
        bool isUrl;
        try
        {
            string target = Text(action, "file").Trim();
            if (target.Length == 0) return null;
            isUrl = Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
            file = isUrl ? target : PathOf(target);
        }
        catch (FormActionException)
        {
            return null;
        }
        // Ein Interpreter mit eingesetzten Werten wird ohnehin abgelehnt – dann nicht erst fragen
        CheckInterpreter(action, file, isUrl);
        try
        {
            return DescribeProgram(action, file, ArgumentsOf(action.Get("arguments")), isUrl);
        }
        catch (FormActionException)
        {
            return null;
        }
    }

    /// <summary>Interpreter (Skripte, Shells) mit eingesetzten Werten in den Argumenten nur mit der Richtlinie „Erlauben“.</summary>
    private void CheckInterpreter(FormAction action, string file, bool isUrl)
    {
        if (isUrl || !IsInterpreter(file) || !action.Get("arguments").Contains('{', StringComparison.Ordinal)
            || session.Policy.For(FormRisk.StartProgram) == FormActionPermission.Allow) return;
        throw new FormActionException(Format(FormStrings.Form_Run_InterpreterValues, Path.GetFileName(file)));
    }

    /// <summary>Beschreibung für die Rückfrage: Name, Art der Aktion, Programm und jedes Argument (in Anführungszeichen).</summary>
    private string DescribeProgram(FormAction action, string file, IReadOnlyList<string> arguments, bool isUrl)
    {
        string args = string.Join(" ", arguments.Select(a => Format(FormStrings.Form_Policy_Argument, Clean(a, 200))));
        string text = Format(FormStrings.Form_Policy_Program, NameOf(action), FormCatalog.ActionName(action.Type), Clean(file, 400),
            args.Length == 0 ? FormStrings.Form_Policy_NoArguments : args);
        return !isUrl && IsInterpreter(file) ? text + Environment.NewLine + Format(FormStrings.Form_Policy_InterpreterWarning, Path.GetFileName(file)) : text;
    }

    private async Task MessageAsync(FormAction action, CancellationToken ct)
    {
        string answer = await session.Host.ShowMessageAsync(Text(action, "title"), Text(action, "text"), Raw(action, "buttons"), Raw(action, "icon"), ct).ConfigureAwait(false);
        if (Raw(action, "resultVariable") is { Length: > 0 } variable) await SetAsync(variable, answer, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Skript ausführen (FO-239, DF-367, W2³): Der Text ist eine Formel; Python- bzw. VBScript-Ausdrücke werden in eine Formel
    /// übersetzt. Nie wird Code ausgeführt. Ergebnis in die Variable.
    /// </summary>
    private async Task ExecuteScriptAsync(FormAction action, CancellationToken ct)
    {
        var language = ScriptLanguageOf(Raw(action, "scriptLanguage"));
        if (language == ScriptLanguage.Other) throw new FormActionException(Format(FormStrings.Form_Run_ScriptLanguageUnknown, Raw(action, "scriptLanguage")));
        string result = EvaluateFormula(Raw(action, "script"), language, ct);
        if (Raw(action, "resultVariable") is { Length: > 0 } variable) await SetAsync(variable, result, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Variable setzen (FO-240): fester Wert bzw. Inhalt mit Platzhaltern; mit Schrittweite wird der Wert um sie erhöht,
    /// mit Wiederholung erst jedes n-te Mal.
    /// </summary>
    private async Task SetVariableAsync(FormAction action, CancellationToken ct)
    {
        string name = Raw(action, "variable");
        if (name.Length == 0) throw new FormActionException(FormStrings.Form_Run_VariableMissing);
        long step = Number(action, "step");
        long repeat = Math.Max(1, Number(action, "repeat"));
        if (step == 0)
        {
            string raw = Raw(action, "value");
            // Der letzte Scan kommt nur beim Nachdruck der Druckstation zurück (auch in Dateien aus früheren Versionen)
            if (raw == Template.Placeholder(BuiltInForms.LastScanVariable)) context.Reprint = true;
            await SetAsync(name, Text(action, "value"), ct, derived: Template.Parse(raw).ReferencedNames.Contains(name, StringComparer.OrdinalIgnoreCase)).ConfigureAwait(false);
            return;
        }
        int calls = context.RepeatCounters.GetValueOrDefault(action.Id) + 1;
        context.RepeatCounters[action.Id] = calls;
        string current = session.Values.Get(name) ?? "";
        if (current.Length == 0) current = Text(action, "value");
        if (calls % repeat != 0)
        {
            if (!session.Values.Contains(name)) await SetAsync(name, current, ct).ConfigureAwait(false);
            return;
        }
        string? printed = session.Values.StepFrom(name, step, out var atLeast);
        if (printed is not null) current = printed;
        // Erst invariant: so schreibt die Aktion ihr eigenes Ergebnis
        if (!decimal.TryParse(current.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && !NumberFormatting.TryParse(current, null, Culture, currency: false, out number))
            throw new FormActionException(Format(FormStrings.Form_Run_NotANumber, name, current));
        string result = (number + step).ToString(CultureInfo.InvariantCulture);
        if (atLeast is not null && decimal.TryParse(atLeast, NumberStyles.Float, CultureInfo.InvariantCulture, out var free)
            && (step > 0 ? number + step < free : number + step > free)) result = atLeast;
        await SetAsync(name, result, ct, derived: true).ConfigureAwait(false);
    }

    private async Task ClearVariablesAsync(FormAction action, CancellationToken ct)
    {
        var opened = RequireLabel();
        var names = Names(Raw(action, "variables"));
        if (names.Count == 0) names = (opened.Document.Variables ?? []).Where(v => v is PromptVariable).Select(v => v.Name).ToList();
        foreach (var name in names)
        {
            if (session.Values.IsSystem(name)) continue;
            await SetAsync(name, "", ct).ConfigureAwait(false);
        }
    }

    /// <summary>Zeichenkettenbearbeitung (FO-242) auf jeder genannten Variablen.</summary>
    private async Task StringManipulationAsync(FormAction action, CancellationToken ct)
    {
        var names = Names(Raw(action, "variables"));
        if (names.Count == 0) throw new FormActionException(FormStrings.Form_Run_VariableMissing);
        string text = Text(action, "text");
        string with = Text(action, "replaceWith");
        int position = (int)Math.Max(0, Number(action, "position"));
        int length = (int)Math.Max(0, Number(action, "length"));
        char pad = Raw(action, "padCharacter") is { Length: > 0 } p ? p[0] : ' ';
        foreach (var name in names)
        {
            string value = session.Values.Get(name) ?? "";
            string result = Raw(action, "operation") switch
            {
                "trimStart" => text.Length > 0 ? value.TrimStart(text.ToCharArray()) : value.TrimStart(),
                "trimEnd" => text.Length > 0 ? value.TrimEnd(text.ToCharArray()) : value.TrimEnd(),
                "upper" => value.ToUpper(Culture),
                "lower" => value.ToLower(Culture),
                "padLeft" => value.PadLeft(length, pad),
                "padRight" => value.PadRight(length, pad),
                "replace" => text.Length > 0 ? value.Replace(text, with, StringComparison.Ordinal) : value,
                "remove" => position >= value.Length ? value : value.Remove(position, Math.Min(length == 0 ? value.Length : length, value.Length - position)),
                "insert" => value.Insert(Math.Min(position, value.Length), text),
                "substring" => position >= value.Length ? "" : value.Substring(position, length == 0 ? value.Length - position : Math.Min(length, value.Length - position)),
                _ => text.Length > 0 ? value.Trim(text.ToCharArray()) : value.Trim(),
            };
            await SetAsync(name, result, ct).ConfigureAwait(false);
        }
    }

    private static char SeparatorOf(string value) => value switch { "tab" => '\t', { Length: > 0 } s => s[0], _ => ',' };

    /// <summary>
    /// Variablenwerte laden (FO-243): Datei mit Kopfzeile (Namen) und Wertezeile, getrennt durch das Trennzeichen, oder
    /// Zeilen „Name=Wert“. Nur die genannten Variablen (leer = alle aus der Datei).
    /// </summary>
    private async Task LoadVariableDataAsync(FormAction action, CancellationToken ct)
    {
        string path = PathOf(Text(action, "file"));
        if (!File.Exists(path)) throw new FormActionException(Format(FormStrings.Form_Run_FileNotFound, path));
        string content = await File.ReadAllTextAsync(path, EncodingOf(Raw(action, "encoding")), ct).ConfigureAwait(false);
        var only = new HashSet<string>(Names(Raw(action, "variables")), StringComparer.OrdinalIgnoreCase);
        var values = VariableData.Parse(content, SeparatorOf(Raw(action, "separator")));
        foreach (var (name, value) in values)
        {
            if (only.Count > 0 && !only.Contains(name)) continue;
            if (session.Values.IsSystem(name)) continue;
            await SetAsync(name, value, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Variablenwerte speichern (FO-244): neue Datei oder anhängen, mit Kopfzeile.</summary>
    private Task SaveVariableData(FormAction action)
    {
        string path = PathOf(Text(action, "file"));
        Library.ServerFiles.RefuseWrite(path);
        var names = Names(Raw(action, "variables"));
        if (names.Count == 0) names = session.Values.Names.Where(n => !session.Values.IsSystem(n)).ToList();
        char separator = SeparatorOf(Raw(action, "separator"));
        bool createNew = Flag(action, "createNew") || !File.Exists(path);
        var sb = new StringBuilder();
        if (Flag(action, "header") && createNew) sb.Append(VariableData.Line(names, separator)).Append('\n');
        sb.Append(VariableData.Line(names.Select(n => session.Values.Get(n) ?? ""), separator)).Append('\n');
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        var encoding = EncodingOf(Raw(action, "encoding"));
        if (createNew) File.WriteAllText(path, sb.ToString(), encoding);
        else File.AppendAllText(path, sb.ToString(), encoding);
        return Task.CompletedTask;
    }
}

/// <summary>Das Dateiformat der Variablenwerte (Laden und Speichern): Kopfzeile mit Namen, Wertezeile; Felder wie CSV.</summary>
public static class VariableData
{
    /// <summary>Eine Zeile aus Feldern (Anführungszeichen bei Trennzeichen, Anführungszeichen oder Zeilenumbruch).</summary>
    public static string Line(IEnumerable<string> fields, char separator) =>
        string.Join(separator, fields.Select(f => f.Contains(separator, StringComparison.Ordinal) || f.Contains('"', StringComparison.Ordinal)
            || f.Contains('\n', StringComparison.Ordinal) || f.Contains('\r', StringComparison.Ordinal) ? "\"" + f.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : f));

    /// <summary>
    /// Liest Werte: „Name=Wert“-Zeilen oder Kopfzeile + Wertezeile (die letzte Wertezeile gilt). Unbekanntes Format: leer.
    /// </summary>
    public static List<(string Name, string Value)> Parse(string content, char separator)
    {
        var rows = Rows(content ?? "", separator);
        var result = new List<(string, string)>();
        if (rows.Count == 0) return result;
        bool pairs = rows.All(r => r.Count == 1 && r[0].Contains('=', StringComparison.Ordinal));
        if (pairs)
        {
            foreach (var row in rows)
            {
                int eq = row[0].IndexOf('=');
                result.Add((row[0][..eq].Trim(), row[0][(eq + 1)..]));
            }
            return result;
        }
        if (rows.Count < 2) return result;
        var header = rows[0];
        var values = rows[^1];
        for (int i = 0; i < header.Count; i++)
            if (header[i].Trim().Length > 0) result.Add((header[i].Trim(), i < values.Count ? values[i] : ""));
        return result;
    }

    /// <summary>Zerlegt Text in Zeilen und Felder (CSV mit Anführungszeichen).</summary>
    public static List<List<string>> Rows(string content, char separator)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < content.Length && content[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
                continue;
            }
            if (c == '"' && field.Length == 0) { quoted = true; any = true; }
            else if (c == separator) { row.Add(field.ToString()); field.Clear(); any = true; }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i++;
                if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
                row = [];
                field.Clear();
                any = false;
            }
            else { field.Append(c); any = true; }
        }
        if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
