// SPDX-License-Identifier: MIT
using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Plakette.Ai;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Security;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Ai;

/// <summary>
/// Der MCP-Server von C9 im Prozess für Tests (Spezifikation 0.3 §8.4): Server und Client über Streams auf
/// <c>System.IO.Pipelines</c>, Einstellungen in einem eigenen Temp-Ordner, keine Richtlinien des Rechners, eigene Ablage
/// der geheimen Werte, feste Uhr und fester Zufall, Aktivitätsprotokoll im Temp-Ordner. Nie die Dateien des Benutzers.
/// </summary>
internal sealed class McpTestHost : IAsyncDisposable
{
    /// <summary>Feste Uhr der Tests.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(1));

    private readonly Pipe _toServer = new();
    private readonly Pipe _toClient = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _run;
    private McpServer? _server;
    private int _random;

    private McpTestHost(C8TempFolder temp) => Temp = temp;

    /// <summary>Der Temp-Ordner des Tests (lange Namen).</summary>
    public C8TempFolder Temp { get; }

    /// <summary>Pfad der Einstellungen.</summary>
    public string SettingsPath => Temp.File("einstellungen.json");

    /// <summary>Schreibordner der KI in den Einstellungen (<c>ai.folders</c>).</summary>
    public string Output => Temp.File("ausgabe");

    /// <summary>Die Werkzeuge des Servers.</summary>
    public PlaketteTools Tools { get; private set; } = null!;

    /// <summary>Die Umgebung des Servers.</summary>
    public McpEnvironment Environment { get; private set; } = null!;

    /// <summary>Der Client (null bei <see cref="StartRawAsync"/>).</summary>
    public McpClient Client { get; private set; } = null!;

    /// <summary>Umgebungsvariablen des Servers (veränderbar).</summary>
    public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);

    /// <summary>Richtlinien und Vorgaben (veränderbar zwischen Aufrufen).</summary>
    public SettingsLayers Layers { get; set; } = SettingsLayers.Empty;

    /// <summary>Startet Server und Client.</summary>
    /// <param name="settings">Einstellungen; null = Standard mit Schreibordner <see cref="Output"/>.</param>
    /// <param name="protocolVersion">Feste Protokollversion des Clients; null = automatisch (2026-07-28).</param>
    /// <param name="secrets">Geheime Werte; null = leer.</param>
    /// <param name="modules">Module; null = die eingebauten Importer und Exporter wie die App.</param>
    /// <param name="rotateBytes">Größe, ab der das Aktivitätsprotokoll rotiert.</param>
    /// <param name="live">Das Etikett der App (Attrappe); null = ohne Live-Verbindung.</param>
    public static async Task<McpTestHost> StartAsync(PlaketteSettings? settings = null, string? protocolVersion = null, ISecretSource? secrets = null,
        ModuleCatalog? modules = null, long rotateBytes = AiActivityLog.RotateBytes, ILiveDocuments? live = null, string client = "plakette-tests")
    {
        var host = new McpTestHost(new C8TempFolder());
        host.Start(settings, secrets, modules, rotateBytes, live);
        host.Client = await McpClient.CreateAsync(new StreamClientTransport(host._toServer.Writer.AsStream(), host._toClient.Reader.AsStream()),
            new McpClientOptions { ProtocolVersion = protocolVersion, ClientInfo = new Implementation { Name = client, Version = "0.3" } });
        return host;
    }

    /// <summary>Startet nur den Server; der Test schreibt und liest rohe JSON-Zeilen (<see cref="SendAsync"/>, <see cref="ReceiveAsync"/>).</summary>
    public static McpTestHost StartRaw(PlaketteSettings? settings = null)
    {
        var host = new McpTestHost(new C8TempFolder());
        host.Start(settings, null, null, AiActivityLog.RotateBytes, null);
        return host;
    }

    private void Start(PlaketteSettings? settings, ISecretSource? secrets, ModuleCatalog? modules, long rotateBytes, ILiveDocuments? live)
    {
        Directory.CreateDirectory(Output);
        WriteSettings(settings ?? Default());
        var catalog = modules ?? AppModules.Catalog();
        var store = secrets ?? new MemorySecretStore();
        Environment = new McpEnvironment
        {
            SettingsPath = SettingsPath,
            Layers = () => Layers,
            Clock = new FixedClock(Now),
            Environment = name => Variables.TryGetValue(name, out var value) ? value : null,
            Secrets = () => store,
            Modules = () => catalog,
            LogFolder = Temp.File("daten"),
            LogRotateBytes = rotateBytes,
            Random = n => Enumerable.Range(0, n).Select(i => (byte)(Interlocked.Increment(ref _random) * 31 + i)).ToArray(),
            GlobalVariablesPath = Temp.File("globale-variablen.json"),
            Live = live ?? NoLiveDocuments.Instance,
        };
        var options = McpEntry.CreateOptions(Environment, out var tools);
        Tools = tools;
        _server = McpServer.Create(new StreamServerTransport(_toServer.Reader.AsStream(), _toClient.Writer.AsStream(), "plakette"), options);
        _run = _server.RunAsync(_stop.Token);
    }

    /// <summary>Die Standardeinstellungen der Tests: KI an, Schreibordner im Temp-Ordner.</summary>
    public PlaketteSettings Default() => new() { AiFolders = [Output] };

    /// <summary>Schreibt die Einstellungen (wirken beim nächsten Aufruf).</summary>
    public void WriteSettings(PlaketteSettings settings) => SettingsStore.Save(settings, SettingsPath);

    /// <summary>Ruft ein Werkzeug über den Client auf.</summary>
    public async Task<CallToolResult> CallAsync(string tool, object? arguments = null, CancellationToken ct = default)
    {
        var args = arguments switch
        {
            null => new Dictionary<string, object?>(),
            JsonObject json => json.ToDictionary(p => p.Key, p => (object?)p.Value),
            _ => JsonSerializer.SerializeToNode(arguments)!.AsObject().ToDictionary(p => p.Key, p => (object?)p.Value),
        };
        return await Client.CallToolAsync(tool, args, cancellationToken: ct);
    }

    /// <summary>Ruft ein Werkzeug auf und erwartet Erfolg; das erste Textergebnis als JSON.</summary>
    public async Task<JsonObject> OkAsync(string tool, object? arguments = null)
    {
        var result = await CallAsync(tool, arguments);
        Assert.True(result.IsError != true, tool + ": " + Text(result));
        return JsonNode.Parse(Text(result))!.AsObject();
    }

    /// <summary>Ruft ein Werkzeug auf und erwartet einen fachlichen Fehler; <c>{code, message, …}</c>.</summary>
    public async Task<JsonObject> FailAsync(string tool, object? arguments = null)
    {
        var result = await CallAsync(tool, arguments);
        Assert.True(result.IsError == true, tool + " sollte scheitern: " + Text(result));
        return JsonNode.Parse(Text(result))!.AsObject();
    }

    /// <summary>Der erste Text eines Ergebnisses.</summary>
    public static string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    /// <summary>Alle Texte eines Ergebnisses, durch Zeilenumbrüche getrennt (Suche nach Geheimnissen).</summary>
    public static string AllText(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text)) + (result.StructuredContent is { } s ? s.GetRawText() : "");

    /// <summary>Legt ein Etikett an und gibt seine Kennung zurück.</summary>
    public async Task<string> NewLabelAsync(double width = 60, double height = 40) =>
        (string)(await OkAsync("label_new", new { widthMm = width, heightMm = height }))["document"]!;

    /// <summary>Schreibt eine JSON-Zeile roh an den Server.</summary>
    public async Task SendAsync(string json)
    {
        await _toServer.Writer.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"));
        await _toServer.Writer.FlushAsync();
    }

    /// <summary>Liest die nächste JSON-Zeile des Servers (roh).</summary>
    public async Task<JsonObject> ReceiveAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        var reader = _toClient.Reader;
        while (true)
        {
            var read = await reader.ReadAsync(cts.Token);
            var buffer = read.Buffer;
            var position = buffer.PositionOf((byte)'\n');
            if (position is { } end)
            {
                var line = Encoding.UTF8.GetString(buffer.Slice(0, end).ToArray());
                reader.AdvanceTo(buffer.GetPosition(1, end));
                return JsonNode.Parse(line)!.AsObject();
            }
            reader.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    /// <summary>Der Ordner des Repositorys (mit <c>Plakette.sln</c>) über dem Testprogramm.</summary>
    public static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Plakette.sln"))) return folder.FullName;
        throw new InvalidOperationException("Plakette.sln nicht gefunden");
    }

    /// <summary>Die Zeilen des Aktivitätsprotokolls.</summary>
    public IReadOnlyList<JsonObject> LogLines()
    {
        var path = Tools.ActivityLog.FilePath;
        if (!File.Exists(path)) return [];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new List<JsonObject>();
        while (reader.ReadLine() is { } line)
            if (line.Length > 0) lines.Add(JsonNode.Parse(line)!.AsObject());
        return lines;
    }

    /// <summary>Beendet Client und Server, setzt den Pfad-Wächter zurück und löscht den Temp-Ordner.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Client is not null) await Client.DisposeAsync();
            _toServer.Writer.Complete();
            await _stop.CancelAsync();
            if (_run is not null)
            {
                try
                {
                    await _run.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (OperationCanceledException)
                {
                    // Abbruch beim Beenden
                }
            }
            if (_server is not null) await _server.DisposeAsync();
        }
        finally
        {
            PathGuard.ResetForTests();
            _stop.Dispose();
            Temp.Dispose();
        }
    }
}
