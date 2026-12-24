// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ModelContextProtocol.Protocol;
using Plakette.Ai;
using Plakette.Core.Automation;
using Plakette.Core.Automation.Live;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.Ai;
using Plakette.Tests.Security;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Ai;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// C10 Abnahme 1 – 5 und 7 (Avalonia.Headless, echte Pipe bzw. Socket im Temp-Ordner, eingeschleuste Zustimmung): der
/// MCP-Server im Prozess verbindet sich über <see cref="LiveDocuments"/> mit der App (<see cref="LiveServer"/> am
/// Hauptfenster). Nie die Einstellungen oder Ordner des Benutzers; kein Netz.
/// </summary>
[Collection(PathGuardCollection.Name)]
public sealed class LiveConnectionUiTests
{
    /// <summary>Die App mit Live-Verbindung und ein MCP-Server, beide in diesem Prozess.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        public C8TempFolder Temp { get; } = new();
        public AppState State { get; }
        public MainWindow Window { get; }
        public LiveServer Server { get; }
        public AiIndicator Indicator { get; }
        public McpTestHost Host { get; private set; } = null!;
        public bool Consent { get; set; } = true;
        public int Asked { get; private set; }

        private Fixture(SettingsLayers? layers, bool live)
        {
            var settings = Temp.File("app", "einstellungen.json");
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            SettingsStore.Save(new PlaketteSettings { AiLive = live }, settings);
            State = AppState.OpenWith(settings, layers);
            Window = new MainWindow(State) { Width = 1000, Height = 700 };
            Indicator = AiIndicator.For(Window)!;
            Server = Indicator.Server!;
            Server.AskConsent = (_, _) =>
            {
                Asked++;
                return Task.FromResult(Consent);
            };
            Server.HelloWait = TimeSpan.FromSeconds(5);
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public static async Task<Fixture> StartAsync(SettingsLayers? layers = null, bool live = true, bool mcpLive = true, string client = "plakette-tests")
        {
            var fixture = new Fixture(layers, live);
            fixture.Host = await McpTestHost.StartAsync(client: client, live: new LiveDocuments(() => fixture.Server.Location, helloTimeout: TimeSpan.FromSeconds(10)));
            fixture.Host.WriteSettings(fixture.Host.Default() with { AiLive = mcpLive });
            if (fixture.State.Settings.AiLive) await fixture.WaitOfferAsync(null);
            return fixture;
        }

        /// <summary>Wartet auf ein (neues) Angebot mit anderem Token als <paramref name="previous"/>.</summary>
        public async Task<LiveEndpoint> WaitOfferAsync(string? previous)
        {
            for (int i = 0; i < 500; i++)
            {
                // Erst, wenn der Server auf einen Client wartet und die Datei mit diesem Token steht
                if (Server.IsWaiting && Server.Endpoint is { } endpoint && endpoint.Token != previous && ReadFile(Server.EndpointFile) is { } text
                    && text.Contains(endpoint.Token, StringComparison.Ordinal)) return endpoint;
                await Task.Delay(20);
            }
            throw new TimeoutException("kein Angebot der Live-Verbindung");
        }

        /// <summary>Liest eine Datei, die der Server gerade ersetzen kann; null, wenn sie fehlt oder gesperrt ist.</summary>
        public static string? ReadFile(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>Wartet, bis die Verbindung (nicht) besteht.</summary>
        public async Task WaitConnectedAsync(bool connected)
        {
            for (int i = 0; i < 500 && Server.IsConnected != connected; i++) await Task.Delay(20);
            Assert.Equal(connected, Server.IsConnected);
        }

        public async Task ConnectAsync()
        {
            var result = await Host.OkAsync("live_connect");
            Assert.True((bool)result["connected"]!);
            await WaitConnectedAsync(true);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Server.StopAsync();
            Window.CloseDiscarding();
            State.Dispose();
            Temp.Dispose();
        }
    }

    private static JsonObject AddText(string description, string content = "Hallo") => new()
    {
        ["document"] = "live",
        ["description"] = description,
        ["operations"] = new JsonArray(new JsonObject
        {
            ["op"] = "add",
            ["item"] = new JsonObject { ["type"] = "text", ["x"] = 3, ["y"] = 3, ["content"] = content, ["fontHeightMm"] = 4 },
        }),
    };

    private static string Code(JsonObject error) => (string?)error["code"] ?? "";

    // ================= Abnahme 1: ein Rückgängig-Schritt „KI: …“ =================

    [Fact]
    public void Bearbeiten_ueber_live_ist_genau_ein_Rueckgaengig_Schritt_und_Rueckgaengig_stellt_byte_gleich_her() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        f.Window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        var session = ((DesignerPage)f.Window.PageFor("designer")).Session;
        await f.ConnectAsync();
        Assert.Equal(1, f.Asked);
        // Anzeige in der Fußleiste mit dem Namen des MCP-Clients
        Assert.True(f.Indicator.IsVisible);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Indicator_Connected, "plakette-tests 0.3"), f.Indicator.Text);

        var before = LabelFile.Serialize(f.State.Document);
        int steps = session.History.UndoCount;
        var status = await f.Host.OkAsync("live_status");
        int revision = (int)status["app"]!["revision"]!;
        // Das Token steht in keinem Ergebnis und nicht im Aktivitätsprotokoll
        var token = f.Server.Endpoint!.Token;
        Assert.DoesNotContain(token, status.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(token, (await f.Host.OkAsync("plakette_status")).ToJsonString(), StringComparison.Ordinal);
        Assert.All(f.Host.LogLines(), line => Assert.DoesNotContain(token, line.ToJsonString(), StringComparison.Ordinal));
        Assert.Contains(f.Host.LogLines(), line => (string?)line["tool"] == "live_connect" && (string?)line["code"] == "ok");

        var edit = await f.Host.OkAsync("label_edit", AddText("Titel\r\neinfügen"));
        Assert.Equal(revision + 1, (int)edit["revision"]!);
        Assert.Single(edit["created"]!.AsArray());
        Assert.Equal(steps + 1, session.History.UndoCount);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_EditPrefix, "Titel einfügen"), session.History.UndoDescriptions[0]);
        Assert.True(f.State.IsDirty);
        // Ohne Beschreibung der feste Text
        await f.Host.OkAsync("label_edit", new JsonObject { ["document"] = "live", ["operations"] = AddText("")["operations"]!.DeepClone() });
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_EditPrefix, LiveStrings.Live_EditDefault), session.History.UndoDescriptions[0]);

        // Lesen über document "live" zeigt die Änderung
        var full = await f.Host.OkAsync("label_get", new { document = "live", view = "full" });
        Assert.Contains("Hallo", full.ToJsonString(), StringComparison.Ordinal);
        // C13 (Live-Test des Benutzers): Lesen über „live“ nennt die Revision wie über eine Kennung doc_…
        Assert.Equal("live", (string?)full["document"]);
        Assert.Equal(revision + 2, (int)full["revision"]!);
        var preview = await f.Host.CallAsync("label_preview", new { document = "live" });
        Assert.True(preview.IsError != true, McpTestHost.AllText(preview));
        var previewInfo = JsonNode.Parse(preview.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Last().Text)!;
        Assert.Equal(revision + 2, (int)previewInfo["revision"]!);

        // Probelauf ändert nichts, falsche Revision ist „beschäftigt“
        int count = session.History.UndoCount;
        var dry = AddText("Probe");
        dry["dryRun"] = true;
        Assert.True((bool)(await f.Host.OkAsync("label_edit", dry))["dryRun"]!);
        Assert.Equal(count, session.History.UndoCount);
        var stale = AddText("alt");
        stale["expectedRevision"] = revision;
        Assert.Equal(AutomationCodes.LiveBusy, Code(await f.Host.FailAsync("label_edit", stale)));
        Assert.Equal(count, session.History.UndoCount);

        // Rückgängig (wie Strg+Z) zweimal: das Etikett ist byte-gleich wie vorher
        Assert.True(session.Undo());
        Assert.True(session.Undo());
        Assert.Equal(before, LabelFile.Serialize(f.State.Document));
    });

    // ================= Abnahme 2: Ablehnungen, ohne ai.live keine Pipe =================

    [Fact]
    public void Falsches_Token_fremder_Prozess_Ablehnung_und_Zeitablauf_geben_ai_live_denied() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();

        // Falsches Token (direkt über den Client)
        var offer = await f.WaitOfferAsync(null);
        var wrong = await Assert.ThrowsAsync<AutomationException>(() =>
            LiveClient.ConnectAsync(offer with { Token = LiveProtocol.NewToken() }, f.Server.Location, "Test", CancellationToken.None, TimeSpan.FromSeconds(10)));
        Assert.Equal(AutomationCodes.LiveDenied, wrong.Code);
        Assert.Equal(LiveStrings.Live_Denied_Token, wrong.Message);
        Assert.Equal(0, f.Asked);

        // Fremder Prozess (Prüf-Haken)
        offer = await f.WaitOfferAsync(offer.Token);
        f.Server.ClientCheck = _ => false;
        var foreign = await f.Host.FailAsync("live_connect");
        Assert.Equal(AutomationCodes.LiveDenied, Code(foreign));
        Assert.Equal(LiveStrings.Live_Denied_Process, (string?)foreign["message"]);
        Assert.Equal(0, f.Asked);
        f.Server.ClientCheck = null;

        // Ablehnung durch den Benutzer
        offer = await f.WaitOfferAsync(offer.Token);
        f.Consent = false;
        var denied = await f.Host.FailAsync("live_connect");
        Assert.Equal(AutomationCodes.LiveDenied, Code(denied));
        Assert.Equal(LiveStrings.Live_Denied_User, (string?)denied["message"]);
        Assert.Equal(1, f.Asked);

        // Zeitablauf: niemand antwortet
        offer = await f.WaitOfferAsync(offer.Token);
        f.Server.ConsentTimeout = TimeSpan.FromMilliseconds(300);
        f.Server.AskConsent = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return true;
        };
        var timeout = await f.Host.FailAsync("live_connect");
        Assert.Equal(AutomationCodes.LiveDenied, Code(timeout));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Denied_Timeout, 0), (string?)timeout["message"]);
        Assert.False(f.Server.IsConnected);

        // Danach ohne Verbindung
        Assert.Equal(AutomationCodes.LiveNotConnected, Code(await f.Host.FailAsync("label_get", new { document = "live" })));
    });

    [Fact]
    public void Zustimmungsdialog_laesst_zu_und_lehnt_ab() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        // Der echte Dialog statt der eingeschleusten Antwort
        f.Server.AskConsent = null;
        // C13: Die App liegt minimiert im Hintergrund – die Anfrage holt sie nach vorn, der Dialog liegt über allem
        f.Window.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        var connect = f.Host.CallAsync("live_connect");
        var dialog = await WaitDialogAsync();
        Assert.Equal(WindowState.Normal, f.Window.WindowState);
        Assert.True(dialog.Topmost);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Consent_Text, "plakette-tests 0.3"), dialog.QuestionText.Text);
        Assert.True(dialog.IsDialog);
        dialog.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True((await connect).IsError != true);
        await f.WaitConnectedAsync(true);

        // Trennen und erneut: diesmal ablehnen – gefragt wird jedes Mal (nie gemerkt)
        var offer = f.Server.Endpoint;
        await f.Host.OkAsync("live_disconnect");
        await f.WaitConnectedAsync(false);
        await f.WaitOfferAsync(offer?.Token);
        connect = f.Host.CallAsync("live_connect");
        dialog = await WaitDialogAsync();
        dialog.Deny.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var denied = await connect;
        Assert.True(denied.IsError);
        Assert.Contains(AutomationCodes.LiveDenied, McpTestHost.Text(denied), StringComparison.Ordinal);
    });

    private static async Task<LiveConsentDialog> WaitDialogAsync()
    {
        for (int i = 0; i < 500; i++)
        {
            if (LiveConsentDialog.LastOpened is { IsVisible: true } dialog) return dialog;
            await Task.Delay(20);
        }
        throw new TimeoutException("kein Zustimmungsdialog");
    }

    // ================= Vertraute Programme (ai.liveTrusted) =================

    [Fact]
    public void Vertrautes_Programm_verbindet_ohne_Rueckfrage_mit_Anzeige_und_Meldung() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        var notices = new List<string>();
        f.State.Notice += (_, text) => notices.Add(text);
        // Name ohne Version, andere Schreibweise
        f.State.UpdateSettings(s => s with { AiLiveTrusted = ["Plakette-Tests"] });
        await f.ConnectAsync();
        Assert.Equal(0, f.Asked);
        Assert.Null(LiveConsentDialog.LastOpened);
        // Anzeige und Trennen wie immer
        Assert.True(f.Indicator.IsVisible);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Indicator_Connected, "plakette-tests 0.3"), f.Indicator.Text);
        Assert.Contains(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Notice_Trusted, "plakette-tests 0.3"), notices);
        await f.Host.OkAsync("live_disconnect");
        await f.WaitConnectedAsync(false);
    });

    [Fact]
    public void Nicht_vertrautes_Programm_wird_gefragt_und_Stern_vertraut_jedem() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        // Andere Programme in der Liste: gefragt wird trotzdem, abgelehnt bleibt abgelehnt
        f.State.UpdateSettings(s => s with { AiLiveTrusted = ["claude-code", "plakette"] });
        var offer = f.Server.Endpoint;
        f.Consent = false;
        Assert.Equal(AutomationCodes.LiveDenied, Code(await f.Host.FailAsync("live_connect")));
        Assert.Equal(1, f.Asked);

        // „*“ vertraut jedem Programm
        await f.WaitOfferAsync(offer?.Token);
        f.State.UpdateSettings(s => s with { AiLiveTrusted = ["*"] });
        await f.ConnectAsync();
        Assert.Equal(1, f.Asked);

        // Ohne ai.live gilt auch ein vertrautes Programm nicht
        f.State.UpdateSettings(s => s with { AiLive = false });
        await f.WaitConnectedAsync(false);
    });

    [Fact]
    public void Kaestchen_im_Dialog_merkt_das_Programm_ohne_Version() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        f.Server.AskConsent = null;
        var connect = f.Host.CallAsync("live_connect");
        var dialog = await WaitDialogAsync();
        // Sichtbar, aus, mit dem Namen ohne Version; die Eingabetaste lehnt weiter ab
        Assert.True(dialog.Remember.IsVisible);
        Assert.False(dialog.Remember.IsChecked);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Consent_Remember, "plakette-tests"),
            Avalonia.Automation.AutomationProperties.GetName(dialog.Remember));
        Assert.True(dialog.Deny.IsDefault);
        Assert.False(dialog.Allow.IsDefault);
        Assert.Empty(f.State.Settings.AiLiveTrusted);
        dialog.Remember.IsChecked = true;
        dialog.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True((await connect).IsError != true);
        await f.WaitConnectedAsync(true);
        Assert.Equal(["plakette-tests"], f.State.Settings.AiLiveTrusted);
        // In der Datei des Benutzers gespeichert
        Assert.Equal(["plakette-tests"], SettingsStore.Load(f.Temp.File("app", "einstellungen.json")).AiLiveTrusted);

        // Beim nächsten Mal ohne Rückfrage
        var offer = f.Server.Endpoint;
        await f.Host.OkAsync("live_disconnect");
        await f.WaitConnectedAsync(false);
        await f.WaitOfferAsync(offer?.Token);
        f.Server.AskConsent = (_, _) => throw new InvalidOperationException("gefragt");
        await f.ConnectAsync();

        // Die Seite Einstellungen listet das Programm mit „Entfernen“; die Suche findet die Gruppe über ai.liveTrusted
        f.Window.ShowPage("einstellungen");
        Dispatcher.UIThread.RunJobs();
        var page = (SettingsPage)f.Window.PageFor("einstellungen");
        Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == LiveStrings.Live_Settings_Trusted);
        Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "plakette-tests");
        var list = page.GetLogicalDescendants().OfType<StackPanel>().Single(p => Equals(p.Tag, nameof(PlaketteSettings.AiLiveTrusted)));
        page.SetSearchText("ai.liveTrusted");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(page.Search.Hits, hit => hit.GetLogicalDescendants().Contains(list));
        page.SetSearchText("");
        Dispatcher.UIThread.RunJobs();
        var remove = list.GetLogicalDescendants().OfType<Button>().Single();
        Assert.True(remove.IsEnabled);
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(f.State.Settings.AiLiveTrusted);
        Assert.Contains(list.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == LiveStrings.Live_Settings_TrustedNone);
    });

    /// <summary>Ein Programm, das sich „*“ nennt, darf nicht als Platzhalter für jedes Programm in die Liste kommen.</summary>
    [Fact]
    public void Programm_namens_Stern_laesst_sich_nicht_merken() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync(client: "*");
        f.Server.AskConsent = null;
        var connect = f.Host.CallAsync("live_connect");
        var dialog = await WaitDialogAsync();
        Assert.False(dialog.Remember.IsVisible);
        dialog.Remember.IsChecked = true; // auch angekreuzt (unsichtbar) wird nichts gemerkt
        dialog.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True((await connect).IsError != true);
        await f.WaitConnectedAsync(true);
        Assert.Empty(f.State.Settings.AiLiveTrusted);
        Assert.Empty(SettingsStore.Load(f.Temp.File("app", "einstellungen.json")).AiLiveTrusted);
    });

    [Fact]
    public void Ohne_Kaestchen_wird_nichts_gemerkt() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        f.Server.AskConsent = null;
        var connect = f.Host.CallAsync("live_connect");
        var dialog = await WaitDialogAsync();
        dialog.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True((await connect).IsError != true);
        await f.WaitConnectedAsync(true);
        Assert.Empty(f.State.Settings.AiLiveTrusted);
    });

    [Fact]
    public void Richtlinie_legt_vertraute_Programme_fest_und_blendet_das_Kaestchen_aus() => UiSession.Run(async () =>
    {
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("Test", JsonNode.Parse("""{ "ai.liveTrusted": ["anderes-programm"] }""")!.AsObject())]);
        await using var f = await Fixture.StartAsync(layers);
        Assert.Equal(["anderes-programm"], f.State.Settings.AiLiveTrusted);
        f.Server.AskConsent = null;
        var connect = f.Host.CallAsync("live_connect");
        var dialog = await WaitDialogAsync();
        Assert.False(dialog.Remember.IsVisible);
        dialog.Remember.IsChecked = true; // auch angekreuzt (unsichtbar) wird nichts gemerkt
        dialog.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True((await connect).IsError != true);
        await f.WaitConnectedAsync(true);
        Assert.Equal(["anderes-programm"], f.State.Settings.AiLiveTrusted);
        Assert.Empty(SettingsStore.Load(f.Temp.File("app", "einstellungen.json")).AiLiveTrusted);

        // Auf der Seite gesperrt
        f.Window.ShowPage("einstellungen");
        Dispatcher.UIThread.RunJobs();
        var page = (SettingsPage)f.Window.PageFor("einstellungen");
        var list = page.GetLogicalDescendants().OfType<StackPanel>().Single(p => Equals(p.Tag, nameof(PlaketteSettings.AiLiveTrusted)));
        Assert.False(list.IsEnabled);
        Assert.False(list.GetLogicalDescendants().OfType<Button>().Single().IsEnabled);
    });

    [Theory]
    [InlineData("claude-code 2.1.0", "claude-code")]
    [InlineData("claude-code", "claude-code")]
    [InlineData("Claude Desktop v1.2", "Claude Desktop")]
    [InlineData("My Tool beta", "My Tool beta")]
    [InlineData("  zeile\n2.0 ", "zeile")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Programmname_ohne_Version(string? name, string? expected) => Assert.Equal(expected, LiveServer.ProgramName(name));

    [Fact]
    public void Vergleich_der_vertrauten_Programme()
    {
        Assert.True(LiveServer.IsTrusted(["CLAUDE-CODE"], "claude-code 2.1.0", "claude-code"));
        Assert.True(LiveServer.IsTrusted(["claude-code 2.1.0"], "claude-code 2.1.0", "claude-code"));
        Assert.False(LiveServer.IsTrusted(["claude-code 2.0.0"], "claude-code 2.1.0", "claude-code"));
        Assert.False(LiveServer.IsTrusted(["claude"], "claude-code 2.1.0", "claude-code"));
        Assert.False(LiveServer.IsTrusted([], "claude-code 2.1.0", "claude-code"));
        // Ohne Namen nur mit „*“ (auch nicht über den übersetzten Text „unbekannter MCP-Client“)
        Assert.False(LiveServer.IsTrusted([AiStrings.Ai_Client_Unknown], AiStrings.Ai_Client_Unknown, null));
        Assert.True(LiveServer.IsTrusted(["*"], AiStrings.Ai_Client_Unknown, null));
    }

    [Fact]
    public void Werkzeuge_aendern_nie_die_Einstellungen_der_KI()
    {
        // printer_add und printer_media_set speichern über ChangeSettings: ai.* bleibt, wie es in der Datei steht
        var current = new PlaketteSettings { AiLive = true, AiLiveTrusted = ["claude-code"], AiAllowPrint = false };
        var next = PlaketteTools.KeepAiSettings(current with { AiLiveTrusted = ["*", "böse"], AiAllowPrint = true, AiEnabled = false, DefaultPrinterId = "p1" }, current);
        Assert.Equal(["claude-code"], next.AiLiveTrusted);
        Assert.False(next.AiAllowPrint);
        Assert.True(next.AiEnabled);
        Assert.Equal("p1", next.DefaultPrinterId);
        // Jede Einstellung ai.* wird übernommen (auch künftige)
        var changed = new PlaketteSettings
        {
            AiEnabled = false, AiAllowWrite = false, AiFolders = ["/x"], AiReadData = true, AiAllowPrint = true, AiMaxQuantity = 3, AiLive = true, AiLiveTrusted = ["*"],
        };
        var kept = PlaketteTools.KeepAiSettings(changed, new PlaketteSettings());
        foreach (var (_, property) in AutomationPolicy.SettingNames)
        {
            var info = typeof(PlaketteSettings).GetProperty(property)!;
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(info.GetValue(new PlaketteSettings())), System.Text.Json.JsonSerializer.Serialize(info.GetValue(kept)));
        }
    }

    [Fact]
    public void Ohne_ai_live_keine_Pipe_und_Werkzeuge_abgeschaltet_nach_Einschalten_ohne_Neustart() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync(live: false, mcpLive: false);
        Assert.False(f.Server.IsListening);
        Assert.False(File.Exists(f.Server.EndpointFile));
        AssertUnreachable(f.Server.Location);

        // Jedes live_*-Werkzeug: ai.live.disabled mit Hinweis auf die Einstellung
        foreach (var tool in new[] { "live_status", "live_connect", "live_disconnect", "live_screenshot", "live_open", "live_show", "live_select" })
        {
            var error = await f.Host.FailAsync(tool);
            Assert.Equal(AutomationCodes.LiveDisabled, Code(error));
            Assert.Equal(AutomationStrings.Automation_Live_Disabled, (string?)error["message"]);
        }

        // Zur Laufzeit einschalten (App und Server lesen die Einstellungen neu): ohne Neustart
        f.State.UpdateSettings(s => s with { AiLive = true });
        f.Host.WriteSettings(f.Host.Default() with { AiLive = true });
        await f.WaitOfferAsync(null);
        var status = await f.Host.OkAsync("live_status");
        Assert.Equal(Environment.ProcessId.ToString(CultureInfo.InvariantCulture), (string?)status["instances"]![0]!["instance"]);
        await f.ConnectAsync();
        Assert.Equal(Environment.ProcessId, (int)(await f.Host.OkAsync("live_status"))["app"]!["pid"]!);
    });

    [Fact]
    public void Richtlinie_ai_live_aus_bietet_nichts_an_und_sperrt_den_Schalter() => UiSession.Run(async () =>
    {
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("Test", JsonNode.Parse("""{ "AiLive": false, "AiMaxQuantity": 3 }""")!.AsObject())]);
        await using var f = await Fixture.StartAsync(layers, live: true);
        Assert.False(f.State.Settings.AiLive);
        Assert.False(f.Server.IsListening);
        AssertUnreachable(f.Server.Location);

        f.Window.ShowPage("einstellungen");
        Dispatcher.UIThread.RunJobs();
        var page = (SettingsPage)f.Window.PageFor("einstellungen");
        var toggles = page.GetLogicalDescendants().OfType<Control>().Where(c => c.Tag is string).ToList();
        Assert.False(toggles.First(c => Equals(c.Tag, nameof(PlaketteSettings.AiLive))).IsEnabled);
        Assert.False(toggles.First(c => Equals(c.Tag, nameof(PlaketteSettings.AiMaxQuantity))).IsEnabled);
        Assert.True(toggles.First(c => Equals(c.Tag, nameof(PlaketteSettings.AiReadData))).IsEnabled);
        // Gesperrt mit Hinweis
        Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == OptionsStrings.Options_Policy_Locked);
        // Die Anleitung steht da
        Assert.Contains("claude mcp add", page.AiSetupText, StringComparison.Ordinal);
        Assert.Contains("\"mcpServers\"", page.AiSetupText, StringComparison.Ordinal);
        // Alle acht Einstellungen haben ein Steuerelement
        foreach (var (_, property) in AutomationPolicy.SettingNames)
            Assert.True(property == nameof(PlaketteSettings.AiFolders) || toggles.Any(c => Equals(c.Tag, property)), property);
    });

    private static void AssertUnreachable(LiveLocation location)
    {
        if (OperatingSystem.IsWindows())
        {
            using var client = new NamedPipeClientStream(".", location.PipeName(Environment.ProcessId), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            Assert.Throws<TimeoutException>(() => client.Connect(200));
        }
        else Assert.False(File.Exists(location.SocketPath(Environment.ProcessId)));
    }

    // ================= Abnahme 8: Bilder hell/dunkel =================

    /// <summary>
    /// Bilder des Zustimmungsdialogs, der Fußleiste mit der Anzeige und des Abschnitts „KI-Assistenten“, hell und dunkel
    /// (ohne Bildschirm). Mit <c>PLAKETTE_C10_SCREENSHOTS</c> bleiben sie in diesem Ordner zum Ansehen liegen.
    /// </summary>
    [Fact]
    public void Bilder_von_Zustimmungsdialog_Fussleiste_und_Einstellungen_hell_und_dunkel() => UiSession.Run(async () =>
    {
        using var temp = new C8TempFolder();
        var folder = Environment.GetEnvironmentVariable("PLAKETTE_C10_SCREENSHOTS") is { Length: > 0 } wanted ? wanted : temp.Path;
        Directory.CreateDirectory(folder);
        foreach (var dark in new[] { false, true })
        {
            var suffix = dark ? "dunkel" : "hell";
            Plakette.UI.Theme.ThemeManager.Force(dark);
            using var state = AppState.OpenDemo(strict: true);
            var window = new MainWindow(state, screenshotMode: true) { Width = 1100, Height = 740 };
            window.Show();
            LiveConsentDialog? dialog = null;
            try
            {
                window.ShowPage("designer");
                AiIndicator.For(window)!.Show("claude-code 2.1.0");
                await Task.Delay(300);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(AiIndicator.For(window)!.IsVisible);
                Save(window, Path.Combine(folder, $"c10-fusszeile-{suffix}.png"));

                window.ShowPage("einstellungen");
                Dispatcher.UIThread.RunJobs();
                var page = (SettingsPage)window.PageFor("einstellungen");
                var header = page.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text == LiveStrings.Live_Settings_Section && t.Classes.Contains("section"));
                window.UpdateLayout();
                var scroller = page.FindControl<ScrollViewer>("Scroller")!;
                if (Avalonia.VisualExtensions.TranslatePoint(header, default, (Avalonia.Visual)scroller.Content!) is { } top) scroller.Offset = new Avalonia.Vector(0, top.Y - 8);
                await Task.Delay(300);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Save(window, Path.Combine(folder, $"c10-einstellungen-{suffix}.png"));

                dialog = new LiveConsentDialog("claude-code 2.1.0", TimeSpan.FromSeconds(60), "claude-code");
                dialog.Show(window);
                await Task.Delay(300);
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Save(dialog, Path.Combine(folder, $"c10-zustimmung-{suffix}.png"));
            }
            finally
            {
                dialog?.Close();
                window.CloseDiscarding();
                Plakette.UI.Theme.ThemeManager.Force(false);
            }
        }
        foreach (var name in new[] { "fusszeile", "einstellungen", "zustimmung" })
            foreach (var suffix in new[] { "hell", "dunkel" })
                Assert.True(new FileInfo(Path.Combine(folder, $"c10-{name}-{suffix}.png")).Length > 1000, name + suffix);
    });

    private static void Save(Window window, string file)
    {
        const double scale = 1.5;
        var size = new Avalonia.PixelSize((int)Math.Round(window.Bounds.Width * scale), (int)Math.Round(window.Bounds.Height * scale));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Avalonia.Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    // ================= Abnahme 6: Datei zum Auffinden nur für den Besitzer =================

    [Fact]
    public void Datei_zum_Auffinden_ist_nur_fuer_den_Besitzer_lesbar_und_nennt_Pipe_und_Token() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        var offer = await f.WaitOfferAsync(null);
        var file = f.Server.EndpointFile;
        Assert.Equal(Path.Combine(f.Temp.File("app"), "ki", Environment.ProcessId + ".json"), file);
        Assert.Equal(offer, LiveEndpoint.Parse(File.ReadAllText(file)));
        Assert.Equal(Environment.ProcessId, offer.Pid);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", offer.Token);
        if (OperatingSystem.IsWindows())
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var acl = new FileInfo(file).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var rules = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>().ToList();
            Assert.NotEmpty(rules);
            foreach (var rule in rules) Assert.Equal(user, rule.IdentityReference);
            Assert.Equal(offer.Pipe, f.Server.Location.PipeName(Environment.ProcessId));
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(f.Server.Location.Folder));
            Assert.Equal(f.Server.Location.SocketPath(Environment.ProcessId), offer.Pipe);
            Assert.False(offer.Pipe.StartsWith("/tmp/", StringComparison.Ordinal) && !f.Temp.Path.StartsWith("/tmp/", StringComparison.Ordinal));
        }
        // Eine verwaiste Datei eines beendeten Prozesses räumt die App beim Start weg
        await f.Server.StopAsync();
        var orphan = Path.Combine(f.Server.Location.Folder, "999999.json");
        File.WriteAllText(orphan, "{}");
        f.Server.Update();
        await f.WaitOfferAsync(offer.Token);
        Assert.False(File.Exists(orphan));
    });

    // ================= Abnahme 3: beschäftigt, Betriebsart, Passwortdialog =================

    [Fact]
    public void Offener_Dialog_Mausgeste_Betriebsart_Schutz_und_Passwortdialog() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        f.Window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        var session = ((DesignerPage)f.Window.PageFor("designer")).Session;
        await f.ConnectAsync();
        var before = LabelFile.Serialize(f.State.Document);

        // Offener modaler Dialog
        var dialog = new Window { Width = 200, Height = 100 };
        var shown = dialog.ShowDialog(f.Window);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AutomationCodes.LiveBusy, Code(await f.Host.FailAsync("label_edit", AddText("x"))));
        dialog.Close();
        await shown;

        // Laufende Mausgeste
        session.BeginGesture();
        Assert.Equal(AutomationCodes.LiveBusy, Code(await f.Host.FailAsync("label_edit", AddText("x"))));
        session.EndGesture();

        // Nur lesen (Betriebsart der App)
        f.State.UpdateSettings(s => s with { OperatorMode = OperatorMode.ReadOnly });
        Assert.Equal(AutomationCodes.Mode, Code(await f.Host.FailAsync("label_edit", AddText("x"))));
        // Lesen und Fensterbild gehen weiter
        await f.Host.OkAsync("label_get", new { document = "live" });
        Assert.Contains((await f.Host.CallAsync("live_screenshot")).Content, c => c is ImageContentBlock);
        f.State.UpdateSettings(s => s with { OperatorMode = OperatorMode.Full });

        // Kennwortschutz: nur lesbar
        f.State.ApplyEdit(d => DocumentProtector.Protect(d, "c10-eigenes-testkennwort"), "Schutz");
        Assert.Equal(AutomationCodes.OperationProtected, Code(await f.Host.FailAsync("label_edit", AddText("x"))));
        session.Undo();
        Assert.Equal(before, LabelFile.Serialize(f.State.Document));

        // Offenes Fenster mit Passwortfeld: kein Fensterbild
        var passwordWindow = new Window { Content = new TextBox { PasswordChar = '•' } };
        passwordWindow.Show(f.Window);
        Dispatcher.UIThread.RunJobs();
        var refused = await f.Host.FailAsync("live_screenshot");
        Assert.Equal(AutomationCodes.LiveBusy, Code(refused));
        Assert.Equal(LiveStrings.Live_Busy_Password, (string?)refused["message"]);
        passwordWindow.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains((await f.Host.CallAsync("live_screenshot")).Content, c => c is ImageContentBlock);
    });

    // ================= Abnahme 4: Fensterbild =================

    [Fact]
    public void Fensterbild_hat_Fenstergroesse_bzw_maxPx_und_zeigt_nur_das_Fenster() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        await f.ConnectAsync();
        var (png, info) = await ShotAsync(f, new { });
        Assert.Equal(((int)Math.Round(f.Window.Bounds.Width), (int)Math.Round(f.Window.Bounds.Height)), PngSize(png));
        Assert.Equal("window", (string?)info["target"]);
        Assert.Equal(PngSize(png).Width, (int)info["width"]!);

        (png, _) = await ShotAsync(f, new { maxPx = 500 });
        var size = PngSize(png);
        Assert.Equal(500, Math.Max(size.Width, size.Height));
        Assert.Equal(f.Window.Bounds.Width / f.Window.Bounds.Height, (double)size.Width / size.Height, 1);

        // Arbeitsfläche: nur mit sichtbarem Designer, in ihrer Größe
        Assert.Equal(AutomationCodes.Argument, Code(await f.Host.FailAsync("live_screenshot", new { target = "canvas" })));
        Assert.Equal("designer", (string?)(await f.Host.OkAsync("live_show", new { page = "designer" }))["page"]);
        Dispatcher.UIThread.RunJobs();
        var canvas = ((DesignerPage)f.Window.PageFor("designer")).Canvas;
        (png, _) = await ShotAsync(f, new { target = "canvas" });
        Assert.Equal(((int)Math.Round(canvas.Bounds.Width), (int)Math.Round(canvas.Bounds.Height)), PngSize(png));
    });

    private static async Task<(byte[] Png, JsonObject Info)> ShotAsync(Fixture f, object arguments)
    {
        var result = await f.Host.CallAsync("live_screenshot", arguments);
        Assert.True(result.IsError != true, McpTestHost.Text(result));
        var image = result.Content.OfType<ImageContentBlock>().Single();
        Assert.Equal("image/png", image.MimeType);
        var png = image.DecodedData.ToArray();
        Assert.True(png.Length <= AutomationLimits.MaxPngBytes);
        return (png, JsonNode.Parse(result.Content.OfType<TextContentBlock>().Single().Text)!.AsObject());
    }

    // Breite und Höhe aus dem IHDR-Block einer PNG-Datei
    private static (int Width, int Height) PngSize(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        return (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
    }

    // ================= Abnahme 5: Trennen =================

    [Fact]
    public void Trennen_ueber_Knopf_Einstellung_und_Leerlauf_beendet_die_Verbindung_und_die_Datei_ist_weg() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        var time = new ManualTime(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        f.Server.Time = time;

        // Knopf „Trennen“: Verbindung weg, das alte Token gilt nicht mehr (Datei mit ihm gelöscht)
        var offer = await f.WaitOfferAsync(null);
        var first = offer;
        await f.ConnectAsync();
        f.Indicator.Disconnect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await f.WaitConnectedAsync(false);
        Assert.False(f.Indicator.IsVisible);
        Assert.Equal(AutomationCodes.LiveNotConnected, Code(await f.Host.FailAsync("label_get", new { document = "live" })));
        Assert.DoesNotContain(offer.Token, Fixture.ReadFile(f.Server.EndpointFile) ?? "", StringComparison.Ordinal);
        var stale = await Assert.ThrowsAsync<AutomationException>(() =>
            LiveClient.ConnectAsync(offer, f.Server.Location, "Test", CancellationToken.None, TimeSpan.FromSeconds(10)));
        Assert.True(stale.Code is AutomationCodes.LiveDenied or AutomationCodes.LiveNotConnected, stale.Code);

        // Leerlauf (eingeschleuste Uhr): 29 Minuten bleibt sie, nach 30 Minuten endet sie
        offer = await f.WaitOfferAsync(offer.Token);
        await f.ConnectAsync();
        time.Advance(TimeSpan.FromMinutes(29));
        f.Server.CheckIdle();
        Assert.True(f.Server.IsConnected);
        await f.Host.OkAsync("live_status");
        time.Advance(TimeSpan.FromMinutes(30));
        f.Server.CheckIdle();
        await f.WaitConnectedAsync(false);
        Assert.Equal(AutomationCodes.LiveNotConnected, Code(await f.Host.FailAsync("label_get", new { document = "live" })));

        // Einstellung aus: Verbindung und Angebot weg, keine Datei
        var third = await f.WaitOfferAsync(offer.Token);
        // C13 (Live-Test des Benutzers): „started“ ist der Start des Prozesses, gleich für jedes neue Angebot, auch nach
        // 59 Minuten auf der eingeschleusten Uhr
        Assert.Equal(first.Started, third.Started);
        Assert.Equal(first.Started.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            (string?)(await f.Host.OkAsync("live_status"))["instances"]![0]!["started"]);
        await f.ConnectAsync();
        f.State.UpdateSettings(s => s with { AiLive = false });
        await f.WaitConnectedAsync(false);
        await f.Server.StopAsync();
        Assert.False(File.Exists(f.Server.EndpointFile));
        AssertUnreachable(f.Server.Location);
        Assert.Empty(Directory.GetFiles(f.Server.Location.Folder));
    });

    /// <summary>Eingeschleuste Uhr für den Leerlauf.</summary>
    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    // ================= Werkzeuge: Seiten, Auswahl, Öffnen, Speichern =================

    [Fact]
    public void Seiten_Auswahl_Oeffnen_und_Speichern_ueber_die_Live_Verbindung() => UiSession.Run(async () =>
    {
        await using var f = await Fixture.StartAsync();
        await f.ConnectAsync();
        Assert.Equal("drucken", (string?)(await f.Host.OkAsync("live_show", new { page = "drucken" }))["page"]);
        Assert.Equal("drucken", f.Window.CurrentSlug);
        Assert.Equal(AutomationCodes.Argument, Code(await f.Host.FailAsync("live_show", new { page = "gibt-es-nicht" })));
        Assert.Equal(AutomationCodes.OperationNotFound, Code(await f.Host.FailAsync("live_show", new { page = "designer", label = 7 })));

        // Auswahl: das neue Objekt wird gewählt, Unbekanntes genannt
        var created = (string)(await f.Host.OkAsync("label_edit", AddText("neu")))["created"]![0]!;
        // Eine Änderung zeigt den Designer, der Schritt steht in seinem Rückgängig
        Assert.Equal("designer", f.Window.CurrentSlug);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_EditPrefix, "neu"),
            ((DesignerPage)f.Window.PageFor("designer")).Session.History.UndoDescriptions[0]);
        // Neue Pfade auf nicht vertrauenswürdigen Rechnern: abgelehnt, nichts geändert
        var unchanged = LabelFile.Serialize(f.State.Document);
        var remoteImage = new JsonObject
        {
            ["document"] = "live",
            ["operations"] = new JsonArray(new JsonObject
            {
                ["op"] = "add",
                ["item"] = new JsonObject { ["type"] = "image", ["x"] = 1, ["y"] = 1, ["widthMm"] = 5, ["heightMm"] = 5, ["path"] = @"\\c10-fremd\freigabe\bild.png" },
            }),
        };
        Assert.Equal(AutomationCodes.PathRemote, Code(await f.Host.FailAsync("label_edit", remoteImage)));
        Assert.Equal(unchanged, LabelFile.Serialize(f.State.Document));
        var selected = await f.Host.OkAsync("live_select", new { itemIds = new[] { created, "gibt-es-nicht" } });
        Assert.Equal(created, (string?)selected["selected"]![0]);
        Assert.Equal("gibt-es-nicht", (string?)selected["notFound"]![0]);
        Assert.Equal([created], ((DesignerPage)f.Window.PageFor("designer")).Session.Selection);

        // Speichern: nur in die Schreibordner des MCP-Servers, nie ohne overwrite über eine vorhandene Datei
        var target = Path.Combine(f.Host.Output, "live.plakette");
        var saved = await f.Host.OkAsync("label_save", new { document = "live", path = target });
        Assert.Equal(target, (string?)saved["path"]);
        Assert.True(File.Exists(target));
        Assert.Equal(target, f.State.DocumentPath);
        Assert.Equal(AutomationCodes.PathExists, Code(await f.Host.FailAsync("label_save", new { document = "live" })));
        await f.Host.OkAsync("label_save", new { document = "live", overwrite = true });
        Assert.Equal(AutomationCodes.PathDenied, Code(await f.Host.FailAsync("label_save", new { document = "live", path = f.Temp.File("ausserhalb.plakette") })));

        // Öffnen in einem neuen Reiter; ein Etikett mit Bild auf einem fremden Rechner wird ohne Zugriff abgelehnt
        int tabs = f.State.Tabs.Count;
        var other = f.Temp.File("anderes.plakette");
        var document = Plakette.Tests.TestSupport.C8Documents.Simple();
        LabelFile.Save(document, other);
        var opened = await f.Host.OkAsync("live_open", new { path = other });
        Assert.Equal(tabs + 1, f.State.Tabs.Count);
        Assert.Equal(other, f.State.DocumentPath);
        Assert.Equal(other, (string?)opened["path"]);
        var remote = f.Temp.File("fremd.plakette");
        document.Items.Add(new Plakette.Core.Model.ImageItem { Id = "c10bild1", X = 1, Y = 1, WidthMm = 5, HeightMm = 5, Path = @"\\c10-fremd\freigabe\x.png" });
        LabelFile.Save(document, remote);
        Assert.Equal(AutomationCodes.PathRemote, Code(await f.Host.FailAsync("live_open", new { path = remote })));
        Assert.Equal(tabs + 1, f.State.Tabs.Count);
        Assert.Equal(AutomationCodes.PathDenied, Code(await f.Host.FailAsync("live_open", new { path = f.Temp.File("x.env") })));
    });
}
