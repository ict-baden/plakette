// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Plakette.Cli;
using Plakette.Core.Localization;
using Plakette.Core.Platform;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette;

/// <summary>
/// Einstieg (Spezifikation §9.1). Mit Befehl (drucken, umwandeln, --hilfe, --version) läuft Plakette als
/// Befehlszeilenprogramm ganz ohne Oberfläche, sonst startet Avalonia – normal (optional mit einer Datei), mit
/// Demo-Daten oder (ohne Bildschirm) zum Erzeugen der Screenshots. Keine Einzelinstanz-Sperre.
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // C9 (Spezifikation 0.3 §6.1): „mcp“ als Allererstes, vor StartOptions.Parse – ab hier gehört stdout nur dem Protokoll,
        // auch wenn im Arbeitsordner eine Datei „mcp“ liegt. Nichts davor und bis zum Server schreibt auf stdout.
        var options = Ai.McpEntry.IsServer(args) ? Ai.McpEntry.Begin() : StartOptions.Parse(args);
        // Sprache vor dem ersten Text: --sprache, eingestellt (samt Vorgaben und Richtlinien des Rechners) oder wie das System
        UiLanguage.Apply(options.Language ?? UI.Options.AppOptions.StartLanguage(options));
        // Systemfunktionen (Drucker-Warteschlangen) über die Anbindung des laufenden Systems
        PlakettePlatform.Use(CreatePlatform());
        // B12: eingebauter ZPL-Import (Öffnen, „Öffnen mit“, Befehl import)
        Core.Import.Zpl.ZplImporter.Register(Core.Extensibility.PlaketteModules.Current);
        // C18a: eingebauter Import von EPL2, CPCL und TSPL (nach ZPL: ^XA bleibt ZPL)
        Core.Import.Epl2.Epl2Importer.Register(Core.Extensibility.PlaketteModules.Current);
        Core.Import.Cpcl.CpclImporter.Register(Core.Extensibility.PlaketteModules.Current);
        Core.Import.Tspl.TsplImporter.Register(Core.Extensibility.PlaketteModules.Current);
        // C18b: eingebauter Import von DPL, SBPL und cab JScript (nach ZPL angemeldet: ZPL bleibt Standard für ^XA)
        Core.Import.Dpl.DplImporter.Register(Core.Extensibility.PlaketteModules.Current);
        Core.Import.Sbpl.SbplImporter.Register(Core.Extensibility.PlaketteModules.Current);
        Core.Import.Jscript.JscriptImporter.Register(Core.Extensibility.PlaketteModules.Current);
        // C18c: eingebauter Import von Brother-Rasterdaten (QL, P-touch; .bin) und von Bilddateien als neues Etikett
        Core.Import.Raster.BrotherRasterImporter.Register(Core.Extensibility.PlaketteModules.Current);
        Core.Import.Raster.ImageFileImporter.Register(Core.Extensibility.PlaketteModules.Current);
        // B13: eingebaute Exporter (PDF, PNG, SVG)
        Core.Export.LabelExport.Register(Core.Extensibility.PlaketteModules.Current);
        // Geheime Werte (Import-Module, Datenquellen) auch für die Befehlszeile aus der geschützten Ablage – erst beim ersten Zugriff
        if (options.Mode is AppMode.CommandLine or AppMode.Normal or AppMode.Mcp) UI.Options.AppOptions.UseSecretStore(options);
        // Gespeicherte Datenquellen (Seite Datenquellen) auch für Befehlszeile und MCP: Etiketten mit Verweis lösen ihn auf
        if (options.Mode is AppMode.CommandLine or AppMode.Mcp) UI.Options.AppOptions.UseDataSources(options, ai: options.Mode == AppMode.Mcp);
        // C9: MCP-Server über stdio (Pfad-Wächter und Druckweg-Einstellungen setzt er bei jedem Aufruf aus den Einstellungen)
        if (options.Mode == AppMode.Mcp) return Ai.McpEntry.Run();
        // C9: „mcp --anleitung“ gibt nur den Befehl für Claude Code aus (mit der Konsole wie die übrige Befehlszeile)
        if (options.Mode == AppMode.CommandLine && Ai.McpSetupCommand.Handles(args)) return Ai.McpSetupCommand.Run(args);
        if (options.Mode == AppMode.CommandLine) return CommandLine.Run(args);
        if (options.Mode == AppMode.Screenshots) return RunScreenshots(options);
        // Einzelinstanz (Einstellung): Datei an das laufende Plakette geben und enden
        if (options.Mode == AppMode.Normal && UI.Options.AppOptions.HandOverToRunningInstance(options)) return 0;

        try
        {
            return BuildApp(options).UsePlatformDetect().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnMainWindowClose);
        }
        catch (Exception ex) when (OperatingSystem.IsLinux() && ex.Message.Contains("XOpenDisplay", StringComparison.Ordinal))
        {
            // Avalonia zeichnet unter Linux über X11 – unter Wayland also über XWayland. Ohne X-Server kein Fenster:
            // verständlich melden statt mit einem Stacktrace abzustürzen
            ConsoleSession.Attach();
            Console.Error.WriteLine(NoDisplayMessage(Environment.GetEnvironmentVariable("DISPLAY"), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));
            return CommandLine.ExitError;
        }
    }

    /// <summary>Meldung, wenn Linux keinen X-Server erreicht (Wayland ohne XWayland, SSH ohne Weiterleitung).</summary>
    internal static string NoDisplayMessage(string? display, string? waylandDisplay)
    {
        var where = string.IsNullOrEmpty(display) ? Strings.App_NoDisplay_NotSet : string.Format(Strings.App_NoDisplay_Unreachable, display);
        var hint = string.IsNullOrEmpty(waylandDisplay) ? Strings.App_NoDisplay_HintSession : Strings.App_NoDisplay_HintWayland;
        return string.Format(Strings.App_NoDisplay_Message, where, hint);
    }

    /// <summary>Die Anbindung für dieses System; die Windows-Ausgabe bringt Plakette.Platform.Windows mit, die andere Linux und macOS.</summary>
    internal static IPlatform CreatePlatform()
    {
#if PLAKETTE_WINDOWS
        if (OperatingSystem.IsWindows()) return new Plakette.Platform.Windows.WindowsPlatform();
#else
        if (OperatingSystem.IsLinux()) return new Plakette.Platform.Linux.LinuxPlatform();
        if (OperatingSystem.IsMacOS()) return new Plakette.Platform.MacOS.MacOSPlatform();
#endif
        return new UnsupportedPlatform(OperatingSystem.IsWindows() ? Strings.App_Platform_WindowsWithoutSupport : Strings.App_Platform_ThisSystem);
    }

    private static AppBuilder BuildApp(StartOptions options) =>
        AppBuilder.Configure(() => new App(options))
            .WithInterFont()
            .LogToTrace();

    /// <summary>
    /// <c>--screenshots</c>: ohne Bildschirm (Avalonia.Headless mit Skia) – geht auch in einer Dienst-Sitzung und unter
    /// Linux ohne X-Server. Gezeichnet wird genauso wie im Fenster.
    /// </summary>
    private static int RunScreenshots(StartOptions options)
    {
        ConsoleSession.Attach();
        BuildApp(options)
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        int code = CommandLine.ExitError;
        using var done = new CancellationTokenSource();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                code = await UI.Screenshots.RunAsync(options.ScreenshotFolder, options.Theme);
            }
            catch (Exception ex)
            {
                // Bewusst nicht verschluckt: Fehler sichtbar melden und mit 3 enden
                Console.Error.WriteLine(string.Format(Strings.App_Screenshots_Failed, ex));
                code = CommandLine.ExitError;
            }
            finally
            {
                done.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        return code;
    }
}

/// <summary>Wie Plakette läuft.</summary>
internal enum AppMode { Normal, Demo, Screenshots, CommandLine, /* C9: MCP-Server über stdio (Plakette.exe mcp) */ Mcp }

/// <summary>Die Startangaben aus der Befehlszeile.</summary>
/// <param name="Mode">Betriebsart.</param>
/// <param name="FilePath">Normal: das zu öffnende Etikett (voller Pfad), sonst null.</param>
/// <param name="ScreenshotFolder">Ordner für <c>--screenshots</c>.</param>
/// <param name="Theme">„hell“, „dunkel“ oder „beide“ für <c>--screenshots</c>.</param>
internal sealed partial record StartOptions(AppMode Mode, string? FilePath = null, string ScreenshotFolder = "", string Theme = "beide")
{
    /// <summary>Wörter, mit denen ein Befehl der Befehlszeile beginnt (deutsch und englisch).</summary>
    internal static readonly string[] CommandWords = ["drucken", "print", "umwandeln", "convert", "exportieren", "export", "hilfe", "help", "mitschneiden", "capture",
        // B14: Befehle der Bibliothek und des Betriebs
        "zpl", .. Cli.Batch.B14Commands.Words,
        // C9: MCP-Server und seine Anleitung (Plakette.exe mcp, mcp --anleitung)
        Ai.McpEntry.Word];

    public static StartOptions Parse(string[] args)
    {
        if (args.Length == 0) return new(AppMode.Normal);
        // Verweis aus dem Browser (plakette:open?…) vor allem anderen: Er ist fremde Eingabe und nie eine Datei oder Option
        if (Services.Server.ServerLink.IsCall(args)) return ParseLink(args);
        var first = args[0].Trim();
        if (args.Length == 1 && first.Equals("--demo", StringComparison.OrdinalIgnoreCase)) return new(AppMode.Demo);
        // Ältere macOS-Versionen hängen beim Start aus dem Finder eine Prozess-Kennung an
        if (args.Length == 1 && first.StartsWith("-psn_", StringComparison.Ordinal)) return new(AppMode.Normal);

        if (first.Equals("--screenshots", StringComparison.OrdinalIgnoreCase))
        {
            // Falsche Angaben erklärt die Befehlszeile (sie hat eine Konsole für die Meldung)
            if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal)) return new(AppMode.CommandLine);
            var theme = "beide";
            if (args.Length == 4 && args[2].Equals("--theme", StringComparison.OrdinalIgnoreCase)) theme = args[3].Trim().ToLowerInvariant();
            else if (args.Length != 2) return new(AppMode.CommandLine);
            theme = theme switch { "light" => "hell", "dark" => "dunkel", "both" => "beide", _ => theme };
            if (theme is not ("hell" or "dunkel" or "beide")) return new(AppMode.CommandLine);
            try { return new(AppMode.Screenshots, ScreenshotFolder: Path.GetFullPath(args[1]), Theme: theme); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return new(AppMode.CommandLine); }
        }

        // B18: Startangaben der Oberfläche (--neu, --seite, --sprache, --einstellungen, --beispiel, Datei)
        if (ParseStartArguments(args) is { } start) return start;

        // plakette datei.plakette (Doppelklick, „Öffnen mit“): ein Etikett öffnen – auch eins, das es nicht (mehr) gibt,
        // dann meldet die Oberfläche das
        if (args.Length == 1 && first.Length > 0 && !first.StartsWith('-') && !CommandWords.Contains(first, StringComparer.OrdinalIgnoreCase)
            && (first.EndsWith(Core.Format.LabelFile.Extension, StringComparison.OrdinalIgnoreCase) || File.Exists(first)))
        {
            try { return new(AppMode.Normal, FilePath: Path.GetFullPath(first)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return new(AppMode.CommandLine); }
        }
        return new(AppMode.CommandLine);
    }
}
