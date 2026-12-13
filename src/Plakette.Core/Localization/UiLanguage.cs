// SPDX-License-Identifier: MIT
using System.Globalization;

namespace Plakette.Core.Localization;

/// <summary>
/// Sprache der Oberfläche: folgt dem Betriebssystem, lässt sich in den Einstellungen festlegen
/// (<see cref="Settings.PlaketteSettings.Language"/>, auch per verteilter einstellungen.json). Fehlt ein Text, zeigt .NET den
/// englischen aus der Sprachdatei ohne Sprachkürzel.
/// </summary>
public static class UiLanguage
{
    /// <summary>Umgebungsvariable, die Einstellung und Systemsprache übersteuert (Skripte, Tests): ein Code aus <see cref="Supported"/>.</summary>
    public const string EnvironmentVariable = "PLAKETTE_LANGUAGE";

    /// <summary>Rückfallsprache, steht in den Sprachdateien ohne Sprachkürzel.</summary>
    public const string Fallback = "en";

    /// <summary>
    /// Sprachen mit eigener Sprachdatei, in der Reihenfolge der Auswahlliste. es, fr und zh-Hans sind
    /// maschinell vorübersetzt und noch nicht gegengelesen (Kopf der jeweiligen *.es|fr|zh-Hans.resx).
    /// </summary>
    public static IReadOnlyList<string> Supported { get; } = ["en", "de", "es", "fr", "zh-Hans"];

    /// <summary>Maschinell übersetzt und noch nicht von Muttersprachlern gegengelesen – so in der Auswahlliste gekennzeichnet.</summary>
    public static IReadOnlyList<string> MachineTranslated { get; } = ["es", "fr", "zh-Hans"];

    /// <summary>Eintrag der Auswahlliste: Name der Sprache in ihr selbst, bei <see cref="MachineTranslated"/> mit Vermerk.</summary>
    public static string DisplayName(string code) =>
        MachineTranslated.Contains(code, StringComparer.OrdinalIgnoreCase)
            ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Language_MachineTranslated, NativeName(code))
            : NativeName(code);

    /// <summary>Sprache des Systems beim Start, bevor Plakette sie überschreibt.</summary>
    public static CultureInfo System { get; } = CultureInfo.CurrentUICulture;

    /// <summary>Wert für die Einstellung: "" (Systemsprache) oder ein Code aus <see cref="Supported"/>.</summary>
    public static string Normalize(string? setting)
    {
        var code = setting?.Trim() ?? "";
        var exact = Supported.FirstOrDefault(s => s.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        // Auch Schreibweisen wie „de-DE“, „de_DE.UTF-8“, „de_CH@euro“ oder „zh_CN“: Zeichensatz und Zusatz abschneiden,
        // dann die Sprache selbst (bei Chinesisch die vereinfachte Schrift, die einzige mit eigener Sprachdatei)
        int cut = code.IndexOfAny(['.', '@']);
        if (cut >= 0) code = code[..cut];
        code = code.Replace('_', '-');
        if (code.Length == 0) return "";
        exact = Supported.FirstOrDefault(s => s.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var language = code.Split('-')[0];
        if (language.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return code.Contains("Hant", StringComparison.OrdinalIgnoreCase) || code.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) || code.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) ? "" : "zh-Hans";
        return Supported.FirstOrDefault(s => s.Equals(language, StringComparison.OrdinalIgnoreCase)) ?? "";
    }

    /// <summary>
    /// Sprache aus den Umgebungsvariablen von Linux und macOS (LC_ALL, LC_MESSAGES, LANG, LANGUAGE – in dieser Reihenfolge,
    /// „C“ und „POSIX“ zählen nicht): für den Fall, dass .NET die Systemsprache nicht kennt (neutrale Kultur, etwa ohne
    /// Kulturdaten). Unter Windows leer.
    /// </summary>
    public static string FromEnvironment(Func<string, string?>? read = null)
    {
        if (OperatingSystem.IsWindows() && read is null) return "";
        read ??= Environment.GetEnvironmentVariable;
        foreach (var name in new[] { "LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE" })
        {
            var value = read(name);
            if (string.IsNullOrWhiteSpace(value)) continue;
            foreach (var part in value.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part is "C" or "POSIX" || part.StartsWith("C.", StringComparison.Ordinal)) continue;
                var code = Normalize(part);
                if (code.Length > 0) return code;
            }
        }
        return "";
    }

    /// <summary>Die Sprache, die gilt: die eingestellte, sonst die des Systems, wenn es sie gibt, sonst Englisch.</summary>
    public static string Resolve(string? setting, CultureInfo system)
    {
        var chosen = Normalize(setting);
        if (chosen.Length > 0) return chosen;
        for (var c = system; !c.Equals(CultureInfo.InvariantCulture); c = c.Parent)
        {
            var match = Supported.FirstOrDefault(s => s.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        // Kennt .NET die Systemsprache nicht (neutrale Kultur: Locale „C“, fehlende Kulturdaten), zählen die Variablen von
        // Linux/macOS – sonst bliebe ein deutsches System ohne passende .NET-Kultur englisch
        if (system.Equals(CultureInfo.InvariantCulture) && FromEnvironment() is { Length: > 0 } fromEnvironment) return fromEnvironment;
        return Fallback;
    }

    /// <summary>
    /// Stellt die Sprache für alle Threads ein; danach erzeugte Texte kommen in dieser Sprache. Vorrang hat
    /// <see cref="EnvironmentVariable"/>, dann die Einstellung, dann das System.
    /// </summary>
    public static CultureInfo Apply(string? setting)
    {
        var forced = Normalize(Environment.GetEnvironmentVariable(EnvironmentVariable));
        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(Resolve(forced.Length > 0 ? forced : setting, System));
        }
        catch (CultureNotFoundException)
        {
            // Ohne Kulturdaten (DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1) gibt es keine vordefinierte Kultur „de“: eine
            // Kultur nur mit dem Namen genügt, damit die Texte aus der deutschen Sprachdatei kommen (Zahlen- und
            // Datumsformat bleiben neutral). Englisch ist dann die neutrale Kultur mit den Texten ohne Sprachkürzel.
            culture = CultureInfo.InvariantCulture;
            var code = Resolve(forced.Length > 0 ? forced : setting, System);
            if (code != Fallback)
            {
                try { culture = CultureInfo.GetCultureInfo(code, predefinedOnly: false); }
                catch (CultureNotFoundException) { }
            }
        }
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return culture;
    }

    /// <summary>
    /// Die Kulturen aller Sprachen aus <see cref="Supported"/>, zum Nachschlagen von Texten in jeder Sprache. Ohne
    /// Kulturdaten (DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1) gibt es nur die neutrale Kultur mit den englischen Texten.
    /// </summary>
    public static IReadOnlyList<CultureInfo> SupportedCultures => _supportedCultures.Value;

    private static readonly Lazy<IReadOnlyList<CultureInfo>> _supportedCultures = new(() =>
    {
        var cultures = new List<CultureInfo>();
        foreach (var code in Supported)
        {
            try { cultures.Add(CultureInfo.GetCultureInfo(code)); }
            catch (CultureNotFoundException) { } // Invariant-Modus: diese Sprache gibt es dann nicht
        }
        if (cultures.Count == 0) cultures.Add(CultureInfo.InvariantCulture);
        return cultures;
    });

    /// <summary>Name einer Sprache in ihr selbst („Deutsch“, „English“), für die Auswahlliste.</summary>
    public static string NativeName(string code)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            var name = culture.NativeName;
            return name.Length == 0 ? code : char.ToUpper(name[0], culture) + name[1..];
        }
        catch (CultureNotFoundException)
        {
            return code; // ohne Kulturdaten (Invariant-Modus)
        }
    }
}
