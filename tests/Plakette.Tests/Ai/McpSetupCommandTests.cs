// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using Plakette.Ai;
using Plakette.Cli;
using Plakette.Core.Resources;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Ai;

/// <summary>
/// C9: Betriebsart <c>mcp</c> und <c>mcp --anleitung [--json]</c> (Spezifikation 0.3 §6.1): Erkennung vor StartOptions.Parse,
/// Befehl für Claude Code und <c>.mcp.json</c>-Ausschnitt wörtlich, Erklärung übersetzt, nie eine Änderung fremder
/// Konfiguration.
/// </summary>
public sealed class McpSetupCommandTests
{
    [Theory]
    [InlineData(new[] { "mcp" }, true)]
    [InlineData(new[] { "MCP" }, true)]
    [InlineData(new[] { " mcp " }, true)]
    [InlineData(new[] { "mcp", "--anleitung" }, false)]
    [InlineData(new[] { "mcp", "--setup", "--json" }, false)]
    [InlineData(new[] { "mcp", "--hilfe" }, false)]
    [InlineData(new[] { "drucken", "mcp" }, false)]
    [InlineData(new string[0], false)]
    public void Server_wird_am_ersten_Wort_erkannt(string[] args, bool server)
    {
        Assert.Equal(server, McpEntry.IsServer(args));
        Assert.Equal(!server && args.Length > 1 && args[0] == "mcp", McpSetupCommand.Handles(args));
    }

    [Fact]
    public void Mcp_ist_ein_Befehlswort_auch_wenn_eine_Datei_mcp_existiert()
    {
        Assert.Contains("mcp", StartOptions.CommandWords);
        // Ein Befehlswort wird nie als Datei zum Öffnen genommen (auch wenn im Arbeitsordner eine Datei „mcp“ liegt; der
        // Rauchtest prüft das mit dem gebauten Programm); Main entscheidet ohnehin vorher über McpEntry
        Assert.Equal(AppMode.CommandLine, StartOptions.Parse(["mcp"]).Mode);
        Assert.True(McpEntry.IsServer(["mcp"]));
        Assert.Equal(AppMode.CommandLine, StartOptions.Parse(["mcp", "--anleitung"]).Mode);
    }

    [Fact]
    public void Program_prueft_mcp_als_Allererstes_und_biegt_stdout_um()
    {
        var program = File.ReadAllText(Path.Combine(McpTestHost.RepositoryRoot(), "src", "Plakette", "Program.cs"));
        var main = program[program.IndexOf("public static int Main", StringComparison.Ordinal)..];
        Assert.True(main.IndexOf("McpEntry.IsServer(args)", StringComparison.Ordinal) < main.IndexOf("StartOptions.Parse(args)", StringComparison.Ordinal));
        Assert.True(main.IndexOf("McpEntry.IsServer(args)", StringComparison.Ordinal) < main.IndexOf("UiLanguage.Apply", StringComparison.Ordinal));
        var entry = File.ReadAllText(Path.Combine(McpTestHost.RepositoryRoot(), "src", "Plakette", "Ai", "McpEntry.cs"));
        Assert.Contains("Console.SetOut(Console.Error)", entry, StringComparison.Ordinal);
        Assert.Contains("Console.OpenStandardInput()", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("ConsoleSession", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("CancelKeyPress", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void Anleitung_nennt_Befehl_und_Ausschnitt_woertlich()
    {
        var exe = OperatingSystem.IsWindows() ? @"C:\Program Files\Plakette\Plakette.exe" : "/usr/bin/plakette";
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(CommandLine.ExitOk, McpSetupCommand.Run(["mcp", "--anleitung"], output, error, exe));
        var text = output.ToString();
        var command = McpSetupCommand.ExecutablePath(exe);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(exe, command);
            Assert.Contains("claude mcp add --scope user --transport stdio plakette -- \"C:\\Program Files\\Plakette\\Plakette.exe\" mcp", text, StringComparison.Ordinal);
        }
        else if (!OperatingSystem.IsMacOS()) Assert.Equal("plakette", command);
        Assert.Contains(AiStrings.Ai_Setup_Intro, text, StringComparison.Ordinal);
        Assert.Contains("\"mcpServers\"", text, StringComparison.Ordinal);
        Assert.Contains(AiStrings.Ai_Setup_Password, text, StringComparison.Ordinal);
        Assert.Empty(error.ToString());

        var json = new StringWriter();
        Assert.Equal(CommandLine.ExitOk, McpSetupCommand.Run(["mcp", "--setup", "--json"], json, error, exe));
        var node = JsonNode.Parse(json.ToString())!;
        Assert.Equal(command, (string?)node["command"]);
        Assert.Equal("mcp", (string?)node["args"]![0]);
        Assert.Equal(command, (string?)node["mcpJson"]!["mcpServers"]!["plakette"]!["command"]);
        Assert.Equal("stdio", (string?)node["mcpJson"]!["mcpServers"]!["plakette"]!["type"]);
        Assert.StartsWith("claude mcp add ", (string?)node["claudeMcpAdd"], StringComparison.Ordinal);

        // Ein Ordner mit Zeichen, die der Codepage der Konsole fehlen: das JSON bleibt reines ASCII
        if (OperatingSystem.IsWindows())
        {
            const string path = @"C:\Użytkownicy\Plakette.exe";
            var ascii = new StringWriter();
            Assert.Equal(CommandLine.ExitOk, McpSetupCommand.Run(["mcp", "--setup", "--json"], ascii, error, path));
            Assert.DoesNotContain(ascii.ToString(), c => c >= '\u0080');
            Assert.Equal(path, (string?)JsonNode.Parse(ascii.ToString())!["command"]);
        }

        var bad = new StringWriter();
        Assert.Equal(CommandLine.ExitError, McpSetupCommand.Run(["mcp", "--anleitung", "--unsinn"], new StringWriter(), bad, exe));
        Assert.Contains("--unsinn", bad.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Ohne_Plakette_exe_als_Prozess_steht_der_Name_des_Programms_da()
    {
        if (OperatingSystem.IsWindows()) Assert.Equal("Plakette.exe", McpSetupCommand.ExecutablePath(@"C:\Program Files\dotnet\dotnet.exe"));
        else if (!OperatingSystem.IsMacOS()) Assert.Equal("plakette", McpSetupCommand.ExecutablePath("/usr/share/dotnet/dotnet"));
        Assert.Equal("stdio", (string?)McpSetupCommand.McpJson("x")["mcpServers"]!["plakette"]!["type"]);
    }

    [Fact]
    public void Auftrag_fuer_die_KI_nennt_Installation_Einrichtung_Pruefung_und_Testetikett()
    {
        var exe = OperatingSystem.IsWindows() ? @"C:\Program Files\Plakette\Plakette.exe" : "/usr/bin/plakette";
        var text = McpSetupCommand.HandOffText(exe);
        var command = McpSetupCommand.ExecutablePath(exe);
        Assert.Contains(command, text, StringComparison.Ordinal);
        Assert.Contains(McpSetupCommand.AddCommand(command), text, StringComparison.Ordinal);
        Assert.Contains("\"mcpServers\"", text, StringComparison.Ordinal);
        // Prüfen, Drucker einrichten (setup_guide), ICT-Testetikett in der Vorschau, Druck nur nach Bestätigung
        foreach (var tool in new[] { "plakette_status", "setup_guide", "printer_list", "label_new", "testLabel", "label_preview", "label_save" })
            Assert.Contains(tool, text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
    }
}
