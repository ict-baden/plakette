// SPDX-License-Identifier: MIT
using Plakette.Core.Localization;

namespace Plakette;

/// <summary>
/// Startangaben der Oberfläche (B18, Kapitel 14 „Kommandozeilen-Startparameter“): <c>plakette [datei] [--neu]
/// [--seite NAME] [--sprache CODE] [--einstellungen DATEI] [--beispiel NAME] [--neues-fenster]</c>, jeweils auch englisch
/// (<c>--new</c>, <c>--page</c>, <c>--language</c>, <c>--settings</c>, <c>--sample</c>, <c>--new-window</c>) und als
/// <c>--option=wert</c>. Eine unbekannte Option oder ein Befehlswort führt zur Befehlszeile (die meldet den Fehler).
/// </summary>
internal sealed partial record StartOptions
{
    /// <summary>Mit einem neuen, leeren Etikett im Designer beginnen.</summary>
    public bool NewLabel { get; init; }

    /// <summary>Mit dieser Seite beginnen (Kürzel aus <see cref="UI.MainWindow.PageSlugs"/>), null = wie eingestellt.</summary>
    public string? Page { get; init; }

    /// <summary>Sprache für diesen Lauf (Code aus <see cref="UiLanguage.Supported"/>), null = wie eingestellt.</summary>
    public string? Language { get; init; }

    /// <summary>Andere Einstellungsdatei für diesen Lauf (voller Pfad), null = die des Benutzers.</summary>
    public string? SettingsPath { get; init; }

    /// <summary>Mit diesem Beispiel-Etikett beginnen (Name aus <see cref="UI.Options.Samples.All"/>), null = keins.</summary>
    public string? Sample { get; init; }

    /// <summary>Immer ein eigenes Fenster, auch wenn die Einzelinstanz eingeschaltet ist (z. B. „eigenes Fenster je Etikett“).</summary>
    public bool NewWindow { get; init; }

    /// <summary>B16: ein Formular ausführen (<c>--formular[=Kennung]</c>); "" = das Startformular, null = keins.</summary>
    public string? RunForm { get; init; }

    /// <summary>
    /// Spezifikation §7 C19: nur das Formular zeigen (<c>--nur-formular[=Kennung]</c>), ohne Hauptfenster, immer als eigener
    /// Prozess; "" = das Startformular, null = nicht gewählt.
    /// </summary>
    public string? FormOnly { get; init; }

    /// <summary>B16: die Druckstation starten (<c>--druckstation</c>, nur freigegebene Vorlagen).</summary>
    public bool PrintStation { get; init; }

    /// <summary>B16: mit einer neuen Solution beginnen (<c>--neue-solution</c>, UI-1095).</summary>
    public bool NewSolution { get; init; }

    /// <summary>B16: Drucker, mit dem das Formular vorbelegt wird (<c>--drucker NAME</c>, FO-321); null = keiner.</summary>
    public string? Printer { get; init; }

    /// <summary>B16: Werte, mit denen das Formular vorbelegt wird (<c>--wert Name=Wert</c>, FO-321).</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = NoValues;

    /// <summary>Das System hat einen Verweis übergeben (<c>--link plakette:open?…</c>); <see cref="Link"/> ist sein geprüfter Inhalt.</summary>
    public bool FromLink { get; init; }

    /// <summary>Der geprüfte Verweis; null, wenn es keinen gab oder er unbrauchbar ist.</summary>
    internal Services.Server.ServerLink? Link { get; init; }

    /// <summary>
    /// Aufruf mit einem Verweis: genau der Verweis und sonst nichts. Weitere Angaben hat das System nie, aber vielleicht eine
    /// Webseite, die aus den Anführungszeichen des Aufrufs ausbricht – dann öffnet sich nichts (<see cref="AppMode.CommandLine"/> meldet es).
    /// </summary>
    private static StartOptions ParseLink(string[] args) =>
        args.Length != (args[0].Trim() == Services.Server.ServerLink.Option ? 2 : 1)
            ? new(AppMode.CommandLine)
            : new(AppMode.Normal) { FromLink = true, Link = Services.Server.ServerLink.Parse(args[^1]) };

    /// <summary>Keine Vorbelegung (eine gemeinsame Instanz, damit gleiche Startangaben gleich sind).</summary>
    private static readonly IReadOnlyDictionary<string, string> NoValues = new Dictionary<string, string>();

    /// <summary>Kürzel der Seiten, deutsch und englisch.</summary>
    internal static readonly IReadOnlyDictionary<string, string> PageNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["start"] = "start", ["designer"] = "designer", ["drucken"] = "drucken", ["print"] = "drucken",
        ["drucker"] = "drucker", ["printers"] = "drucker", ["einstellungen"] = "einstellungen", ["settings"] = "einstellungen",
        ["optionen"] = "einstellungen", ["options"] = "einstellungen", ["info"] = "info", ["about"] = "info",
        // B14
        ["bibliothek"] = "bibliothek", ["library"] = "bibliothek",
        // Gespeicherte Datenquellen
        ["datenquellen"] = "datenquellen", ["datasources"] = "datenquellen", ["data-sources"] = "datenquellen",
        // B19: Seite Verlauf
        ["verlauf"] = "verlauf", ["history"] = "verlauf",
        ["formulare"] = "formulare", ["forms"] = "formulare",
    };

    /// <summary>
    /// Liest die Startangaben; null, wenn keine Option der Oberfläche vorkommt (dann gelten die Regeln von 0.1), eine
    /// Befehlszeile (<see cref="AppMode.CommandLine"/>) bei einem Fehler.
    /// </summary>
    internal static StartOptions? ParseStartArguments(string[] args)
    {
        if (!args.Any(a => OptionName(a) is not null)) return null;
        var commandLine = new StartOptions(AppMode.CommandLine);
        string? file = null, page = null, language = null, settings = null, sample = null;
        bool newLabel = false, newWindow = false, readOnly = false, station = false, newSolution = false;
        string? runForm = null, printer = null, formOnly = null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (OptionName(arg) is not { } option)
            {
                // Ein Argument ohne „-“ ist die Datei – höchstens eine, kein Befehlswort
                if (arg.StartsWith('-') || file is not null || arg.Length == 0 || CommandWords.Contains(arg, StringComparer.OrdinalIgnoreCase)) return commandLine;
                file = arg;
                continue;
            }
            int eq = arg.IndexOf('=');
            string? inline = eq > 0 ? arg[(eq + 1)..] : null;
            string? Value()
            {
                if (inline is not null) return inline;
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return null;
                return args[++i];
            }
            switch (option)
            {
                case "new": if (inline is not null) return commandLine; newLabel = true; break;
                case "new-window": if (inline is not null) return commandLine; newWindow = true; break;
                // B19: Nur-lesen-Modus – nichts geht an einen Drucker
                case "read-only": if (inline is not null) return commandLine; readOnly = true; break;
                case "page":
                    if (Value() is not { } p || !PageNames.TryGetValue(p.Trim(), out page)) return commandLine;
                    break;
                case "language":
                    if (Value() is not { } l || UiLanguage.Normalize(l) is not { Length: > 0 } code) return commandLine;
                    language = code;
                    break;
                case "settings":
                    if (Value() is not { Length: > 0 } s) return commandLine;
                    settings = s;
                    break;
                case "run-form":
                    runForm = inline ?? "";
                    break;
                // C19: wie --formular, aber ohne Hauptfenster
                case "form-only":
                    formOnly = inline ?? "";
                    break;
                case "print-station": if (inline is not null) return commandLine; station = true; break;
                case "new-solution": if (inline is not null) return commandLine; newSolution = true; break;
                case "printer":
                    if (Value() is not { Length: > 0 } pr) return commandLine;
                    printer = pr;
                    break;
                case "value":
                    if (Value() is not { } pair || pair.IndexOf('=') is not (> 0 and var at)) return commandLine;
                    values[pair[..at].Trim()] = pair[(at + 1)..];
                    break;
                case "sample":
                    if (Value() is not { Length: > 0 } n || UI.Options.Samples.Find(n) is null) return commandLine;
                    sample = n;
                    break;
            }
        }
        if (file is not null && (newLabel || sample is not null || newSolution)) return commandLine;
        // C19: Nur das Formular verträgt sich nicht mit Angaben, die das Hauptfenster brauchen
        if (formOnly is not null && (runForm is not null || station || newSolution || newLabel || sample is not null || page is not null)) return commandLine;
        try
        {
            return new StartOptions(AppMode.Normal, FilePath: file is null ? null : Path.GetFullPath(file))
            {
                NewLabel = newLabel,
                Page = page,
                Language = language,
                SettingsPath = settings is null ? null : Path.GetFullPath(settings),
                Sample = sample,
                NewWindow = newWindow,
                ReadOnly = readOnly,
                RunForm = runForm,
                FormOnly = formOnly,
                PrintStation = station,
                NewSolution = newSolution,
                Printer = printer,
                Values = values.Count == 0 ? NoValues : values,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return commandLine;
        }
    }

    /// <summary>Name einer Option der Oberfläche (englisch) oder null.</summary>
    private static string? OptionName(string arg)
    {
        var name = arg.Trim();
        int eq = name.IndexOf('=');
        if (eq > 0) name = name[..eq];
        return name.ToLowerInvariant() switch
        {
            "--neu" or "--new" => "new",
            "--neues-fenster" or "--new-window" => "new-window",
            "--seite" or "--page" => "page",
            "--sprache" or "--language" => "language",
            "--einstellungen" or "--settings" => "settings",
            "--beispiel" or "--sample" => "sample",
            "--nur-lesen" or "--read-only" => "read-only",
            "--formular" or "--run-form" => "run-form",
            "--nur-formular" or "--form-only" => "form-only",
            "--druckstation" or "--print-station" => "print-station",
            "--neue-solution" or "--new-solution" => "new-solution",
            "--drucker" or "--printer" => "printer",
            "--wert" or "--value" => "value",
            _ => null,
        };
    }
}
