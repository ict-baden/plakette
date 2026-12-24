// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Resources;

namespace Plakette.Cli;

/// <summary>
/// Befehlszeile derselben Exe (Spezifikation §9.1): <c>--hilfe</c>/<c>--help</c>, <c>--version</c>, dazu
/// <c>drucken</c>/<c>print</c> und <c>umwandeln</c>/<c>convert</c> (siehe <see cref="LabelCommand"/>). Für Skripte zählt
/// der Exitcode: 0 = erfolgreich, 3 = Fehler oder Abbruch (auch Strg+C).
/// </summary>
internal static class CommandLine
{
    public const int ExitOk = 0;
    public const int ExitError = 3;
    /// <summary>B14: teilweise erfolgreich (Stapel: mindestens eine Datei gescheitert, andere fertig).</summary>
    public const int ExitPartial = 1;
    /// <summary>B14: gefunden – Prüfung mit Fehlern, Vergleich mit Unterschieden, Drucker meldet ein Problem.</summary>
    public const int ExitFound = 2;
    /// <summary>B14: verweigert – Betriebsart oder Richtlinie verbietet es, Vorlage von anderem ausgecheckt.</summary>
    public const int ExitRefused = 4;

    /// <summary>Die Hilfewörter, ganz vorn und innerhalb eines Befehls (<c>drucken /?</c>) dieselben.</summary>
    internal static readonly string[] HelpWords = ["--hilfe", "-hilfe", "hilfe", "--help", "help", "-h", "-?", "/?", "/h"];

    /// <summary>Ist <paramref name="arg"/> (ohne Leerraum am Rand, Groß-/Kleinschreibung egal) ein Hilfewort?</summary>
    internal static bool IsHelpWord(string arg) => HelpWords.Contains(arg.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Mit der Konsole des Aufrufers; Strg+C bricht einen laufenden Befehl sauber ab, ein zweites Strg+C beendet sofort
    /// (beides Exitcode 3).
    /// </summary>
    public static int Run(string[] args)
    {
        ConsoleSession.Attach(json: Batch.JsonWrap.Wants(args));
        using var cts = new CancellationTokenSource();
        var handler = new CancelKeyHandler(cts, () => Console.Error, CancelKeyHandler.ExitOnOwnThread);
        return Run(args, new CliContext(Console.Out, Console.Error)
        {
            StandardOutputIsConsole = ConsoleSession.IsInteractive,
            CancellationToken = cts.Token,
            Production = true,
        }, h => Console.CancelKeyPress += h, h => Console.CancelKeyPress -= h, handler);
    }

    /// <summary>
    /// Wie <see cref="Run(string[], CliContext)"/>, dazu der Strg+C-Handler, angemeldet nur für die Dauer des Befehls
    /// (Tests: eigene An- und Abmeldung statt der echten Konsole).
    /// </summary>
    internal static int Run(string[] args, CliContext context, Action<ConsoleCancelEventHandler> subscribe, Action<ConsoleCancelEventHandler> unsubscribe, CancelKeyHandler handler)
    {
        ConsoleCancelEventHandler onCancel = handler.OnCancelKeyPress;
        subscribe(onCancel);
        try
        {
            return Run(args, context);
        }
        finally
        {
            unsubscribe(onCancel);
        }
    }

    /// <summary>Mit austauschbarer Umgebung (Tests: Einstellungen im Temp-Ordner, Test-Plattform, Abbruch).</summary>
    internal static int Run(string[] args, CliContext context)
    {
        var output = context.Output;
        var error = context.Error;
        // B19: --nur-lesen an beliebiger Stelle, Druckprotokoll und Freigabesperre aus den Einstellungen
        using var production = Production.ProductionCli.Install(ref args, context);
        // SEC-006/SEC-010: Funktionsschalter, Druckersperren und Gruppen aus Einstellungen und Richtlinien für alle Sendewege
        var printSettings = new Lazy<Core.Settings.PlaketteSettings>(() => Batch.B14Commands.Settings(context));
        using var printGate = Core.Printing.PrintGate.UseSettings(() => printSettings.Value, local: true);
        try
        {
            // Ein Verweis mit weiteren Angaben: nichts davon ausführen
            if (Services.Server.ServerLink.IsCall(args)) throw new UsageException(ServerStrings.Server_Link_Arguments);
            var command = args.Length == 0 ? "--hilfe" : args[0].Trim();
            if (IsHelpWord(command))
            {
                output.WriteLine(HelpText());
                return ExitOk;
            }
            var lower = command.ToLowerInvariant();
            // B14: Bibliothek, Stapel-Umwandlung, Prüfen, Bild, Status, Vergleich …; JSON-Ausgabe für drucken/umwandeln
            if (Batch.B14Commands.Handles(lower, args[1..])) return Batch.B14Commands.Run(lower, args[1..], context);
            if (lower is "umwandeln" or "convert" or "zpl" && Batch.CheckCommand.IsImageConvert(args[1..])) return Batch.B14Commands.Run("bild", args[1..], context);
            if (lower is "drucken" or "print" or "umwandeln" or "convert" or "zpl" && Batch.JsonWrap.Wants(args[1..])) return Batch.JsonWrap.Run(lower, args, context);
            if (lower == "zpl") lower = "convert";
            switch (lower)
            {
                case "--version":
                    if (args.Length > 1) throw new UsageException(Format(CliStrings.Cli_StandsAlone, command, CommandName));
                    output.WriteLine(VersionLine());
                    return ExitOk;
                case "drucken" or "print" or "umwandeln" or "convert" or "exportieren" or "export":
                {
                    var kind = lower switch
                    {
                        "drucken" or "print" => LabelCommandKind.Print,
                        "exportieren" or "export" => LabelCommandKind.Export,
                        _ => LabelCommandKind.Convert,
                    };
                    var options = LabelCommandOptions.Parse(kind, command, args[1..]);
                    if (options.Help)
                    {
                        output.WriteLine(HelpText());
                        return ExitOk;
                    }
                    return LabelCommand.Run(options, context);
                }
                case "schriften" or "fonts" or "schrift-laden" or "load-font":
                    return FontCommand.Run(lower, args[1..], context);
                // B17: Drucker im Netz suchen bzw. abfragen
                case "drucker-suchen" or "discover-printers" or "drucker-abfragen" or "query-printer":
                    return DeviceCommand.Run(lower, args[1..], context);
                // B11: Etikettenkatalog (die Etikett-Prüfung pruefen/check läuft über die Befehle von B14)
                case "katalog" or "catalog":
                    return CatalogCommands.Run(lower, args[1..], context);
                // B12: Druckdaten mitschneiden (importieren läuft über die Befehle von B14)
                case "mitschneiden" or "capture":
                    return ZplImportCommand.Run(lower, args[1..], context);
                // B19: Protokoll, Freigaben, Änderungen, Hotfolder, Dienst, Befehlsdateien
                case var word when Production.ProductionCommands.Words.Contains(word):
                    return Production.ProductionCommands.Run(lower, args[1..], context);
                case "--screenshots":
                    throw new UsageException(Format(CliStrings.Cli_UsageScreenshots, CommandName));
                case "--demo":
                    throw new UsageException(Format(CliStrings.Cli_StandsAlone, command, CommandName));
                default:
                    throw new UsageException(Format(CliStrings.Cli_UnknownCommand, command));
            }
        }
        catch (UsageException ex)
        {
            error.WriteLine(Format(CliStrings.Cli_Error, ex.Message));
            if (ex.Usage is not null) error.WriteLine(ex.Usage);
            error.WriteLine(Format(CliStrings.Cli_HelpHint, CommandName));
            return ExitError;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine(CliStrings.Cli_Cancelled);
            return ExitError;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Lädt die native Grafikbibliothek nicht, eine übersetzte Meldung statt des Texts von .NET
            error.WriteLine(Format(CliStrings.Cli_Error, Core.Rendering.SkiaNative.Describe(ex) ?? ex.Message));
            return ExitError;
        }
    }

    /// <summary>Die Hilfe in der Sprache der Oberfläche.</summary>
    internal static string HelpText() => Format(CliStrings.Cli_Help, AppInfo.Version, CommandName, Core.Zpl.ZplWriter.MaxQuantity, Core.Zpl.ZplWriter.MaxCopies)
        + Environment.NewLine + Environment.NewLine + FontCommand.Help()
        // B10: Optionen des Auftrags und Befehl status
        + Environment.NewLine + Environment.NewLine + Format(JobStrings.Job_Cli_Help, CommandName)
        // B17: Druckwege und Hardware
        + Environment.NewLine + Environment.NewLine + DeviceCommand.Help()
        // B12: Import und Mitschnitt
        + Environment.NewLine + Environment.NewLine + ZplImportCommand.Help()
        // B9: Optionen für Datenbanken
        + Environment.NewLine + Environment.NewLine + Format(DatabaseStrings.Database_Cli_Help, CommandName)
        + Environment.NewLine + "  " + DatabaseStrings.Database_Cli_HelpTrust
        + Environment.NewLine + Format(DatabaseStrings.Database_Cli_HelpSaved, CommandName)
        // B11: Prüfung und Katalog
        + Environment.NewLine + Environment.NewLine + CatalogCommands.Help()
        // B18: Startangaben der Oberfläche
        + Environment.NewLine + Environment.NewLine + Format(OptionsStrings.Options_Cli_StartHelp, CommandName)
        // B13: exportieren und Druckwerte
        + Environment.NewLine + Environment.NewLine + Format(ExportStrings.Export_Cli_Help, CommandName)
        // B14: Bibliothek und Betrieb, Exitcodes
        + Environment.NewLine + Environment.NewLine + Format(LibraryStrings.Library_Cli_Help, CommandName)
        // B19: Produktion, Protokoll, Freigaben, Automatisierung
        + Environment.NewLine + Environment.NewLine + Production.ProductionCommands.Help()
        // Spezifikation 0.3 §6.1: Betriebsart mcp und mcp --anleitung
        + Environment.NewLine + Environment.NewLine + Format(AiStrings.Ai_Cli_Help, CommandName);

    /// <summary>
    /// So ruft man Plakette auf diesem System auf: Plakette.exe (Windows), plakette (Linux), unter macOS das Programm im
    /// Bündel (es gibt dort keinen Befehl im PATH).
    /// </summary>
    internal static string CommandName => OperatingSystem.IsWindows() ? "Plakette.exe"
        : OperatingSystem.IsMacOS() ? MacCommand(Environment.ProcessPath)
        : "plakette";

    internal static string MacCommand(string? processPath) =>
        processPath is not null && processPath.Contains(".app/Contents/MacOS/", StringComparison.Ordinal) && !processPath.Contains("/AppTranslocation/", StringComparison.Ordinal)
            ? processPath
            : "/Applications/Plakette.app/Contents/MacOS/Plakette";

    /// <summary>„Plakette 0.1.0 · Build abc1234 · .NET 10.0.1“ – für Fehlerberichte (<c>--version</c>).</summary>
    internal static string VersionLine() => AppInfo.Build.Length > 0
        ? Format(CliStrings.Cli_VersionLineBuild, AppInfo.Version, AppInfo.Build, Environment.Version.ToString(3))
        : Format(CliStrings.Cli_VersionLine, AppInfo.Version, Environment.Version.ToString(3));

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
