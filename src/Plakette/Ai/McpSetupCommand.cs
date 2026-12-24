// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Cli;
using Plakette.Core.Resources;

namespace Plakette.Ai;

/// <summary>
/// <c>Plakette.exe mcp --anleitung [--json]</c> bzw. <c>--setup</c> (Spezifikation 0.3 §6.1, §7 C9): gibt nur aus und ändert nie
/// fremde Konfiguration – den passenden <c>claude mcp add</c>-Befehl für diese Installation (Pfad aus
/// <see cref="Environment.ProcessPath"/>, macOS wie <see cref="CommandLine.MacCommand"/>, Linux <c>plakette</c>) und einen
/// Ausschnitt für <c>.mcp.json</c>. Die Erklärung ist übersetzt, Befehl und JSON stehen wörtlich da.
/// </summary>
internal static class McpSetupCommand
{
    /// <summary>Die Wörter für die Anleitung.</summary>
    internal static readonly string[] SetupWords = ["--anleitung", "--setup"];

    /// <summary>Name des Servers in Claude Code.</summary>
    public const string ServerName = "plakette";

    /// <summary>Ist der Aufruf <c>mcp --anleitung</c>/<c>--setup</c> (bzw. eine Hilfe dazu)?</summary>
    public static bool Handles(string[] args) =>
        args.Length >= 2 && args[0].Trim().Equals(McpEntry.Word, StringComparison.OrdinalIgnoreCase)
        && args.Skip(1).Any(a => SetupWords.Contains(a.Trim(), StringComparer.OrdinalIgnoreCase) || CommandLine.IsHelpWord(a));

    /// <summary>Mit der Konsole des Aufrufers (wie die übrige Befehlszeile); Exitcode 0 oder 3.</summary>
    public static int Run(string[] args)
    {
        ConsoleSession.Attach(json: Cli.Batch.JsonWrap.Wants(args));
        return Run(args, Console.Out, Console.Error, Environment.ProcessPath);
    }

    /// <summary>Mit austauschbaren Ausgaben und Programmpfad (Tests).</summary>
    internal static int Run(string[] args, TextWriter output, TextWriter error, string? processPath)
    {
        bool json = false;
        foreach (var arg in args.Skip(1).Select(a => a.Trim()))
        {
            if (SetupWords.Contains(arg, StringComparer.OrdinalIgnoreCase) || CommandLine.IsHelpWord(arg)) continue;
            if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                continue;
            }
            error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.Cli_Error, string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Setup_Unknown, arg)));
            error.WriteLine(string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Setup_Usage, CommandLine.CommandName));
            return CommandLine.ExitError;
        }
        var command = ExecutablePath(processPath);
        var add = AddCommand(command);
        var snippet = McpJson(command);
        if (json)
        {
            var result = new JsonObject
            {
                ["server"] = ServerName,
                ["command"] = command,
                ["args"] = new JsonArray("mcp"),
                ["claudeMcpAdd"] = add,
                ["mcpJson"] = snippet,
            };
            output.WriteLine(CliJson.Write(result));
            return CommandLine.ExitOk;
        }
        output.WriteLine(AiStrings.Ai_Setup_Intro);
        output.WriteLine();
        output.WriteLine(AiStrings.Ai_Setup_Command);
        output.WriteLine("  " + add);
        output.WriteLine();
        output.WriteLine(AiStrings.Ai_Setup_Json);
        output.WriteLine(CliJson.Write(snippet));
        output.WriteLine();
        output.WriteLine(AiStrings.Ai_Setup_Password);
        output.WriteLine(AiStrings.Ai_Setup_NothingChanged);
        return CommandLine.ExitOk;
    }

    /// <summary>
    /// Der Auftrag „An Ihre KI auslagern“ (Einstellungen › KI-Assistenten): ein fertiger Text für eine KI mit Terminal (z. B.
    /// Claude Code) mit dem Pfad dieser Installation, dem Befehl <c>claude mcp add</c>, dem Ausschnitt für <c>.mcp.json</c>, was
    /// sie danach prüfen soll, dem Einrichten des Druckers (über das Werkzeug <c>setup_guide</c>, dessen Testdruck dasselbe Testetikett ist) und dem
    /// ICT-Testetikett in der Vorschau als erstem Ergebnis; gedruckt wird nur nach Bestätigung. In der Sprache der Oberfläche.
    /// </summary>
    internal static string HandOffText(string? processPath)
    {
        var command = ExecutablePath(processPath);
        var snippet = McpJson(command).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_HandOff_Text, command, AddCommand(command), snippet).ReplaceLineEndings("\n");
    }

    /// <summary>
    /// Der Befehl, mit dem Claude Code den Server startet: Windows der Pfad dieses Programms (sonst „Plakette.exe“), macOS
    /// das Programm im Bündel, Linux <c>plakette</c>.
    /// </summary>
    internal static string ExecutablePath(string? processPath)
    {
        if (OperatingSystem.IsWindows())
            return processPath is not null && Path.GetFileName(processPath).Equals("Plakette.exe", StringComparison.OrdinalIgnoreCase) ? processPath : "Plakette.exe";
        if (OperatingSystem.IsMacOS()) return CommandLine.MacCommand(processPath);
        return "plakette";
    }

    /// <summary>Der Befehl <c>claude mcp add</c> (Bereich des Benutzers, stdio).</summary>
    internal static string AddCommand(string executable) =>
        "claude mcp add --scope user --transport stdio " + ServerName + " -- " + Quote(executable) + " mcp";

    /// <summary>Der Ausschnitt für <c>.mcp.json</c> eines Projekts.</summary>
    internal static JsonObject McpJson(string executable) => new()
    {
        ["mcpServers"] = new JsonObject
        {
            [ServerName] = new JsonObject
            {
                ["type"] = "stdio",
                ["command"] = executable,
                ["args"] = new JsonArray("mcp"),
            },
        },
    };

    // Pfade mit Leerzeichen für die Shell in Anführungszeichen (Windows: cmd und PowerShell; sonst POSIX-Shell)
    private static string Quote(string path)
    {
        if (path.Length > 0 && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '\\' or ':' or '.' or '-' or '_')) return path;
        return OperatingSystem.IsWindows() ? "\"" + path + "\"" : "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }
}
