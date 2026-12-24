// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Plakette.Core.Localization;
using Plakette.Core.Resources;

namespace Plakette.Tests.Localization;

/// <summary>Sprachdateien aller Familien (Spezifikation §10) und Sprachwahl.</summary>
public sealed partial class LocalizationTests
{
    /// <summary>Die Familien der Sprachdateien – je Bereich eine.</summary>
    public static readonly string[] Families =
    [
        "Strings", "DesignerStrings", "PrintStrings", "PrinterStrings", "PageStrings", "CliStrings",
        // Je Funktionsbereich eine Familie
        "ArrangeStrings",
        "CanvasStrings",
        "ObjectStrings",
        "TextStrings",
        "BarcodeStrings",
        "ImageStrings",
        "DataStrings",
        "DatabaseStrings",
        "JobStrings",
        "CatalogStrings",
        "ZplImportStrings",
        "ExportStrings",
        "LibraryStrings",
        "FormStrings",
        "DeviceStrings",
        "OptionsStrings",
        "ProductionStrings",
        // Druckersprachen, Druckersuche und KI-Assistenten
        "JscriptStrings",
        "QlRasterStrings",
        "EmulationStrings",
        "DiscoveryStrings",
        "AutomationStrings",
        "AiStrings",
        "LiveStrings",
        // Brother P-touch-Raster
        "PtRasterStrings",
        // Drucker-Erlebnis
        "PrinterUxStrings",
        // Symbole fürs Etikett
        "SymbolStrings",
        // Nachtrag 1.0: Import der übrigen Druckersprachen (Spezifikation §7 C18)
        "PrinterImportStrings",
        "ServerStrings",
    ];

    public static TheoryData<string> FamilyData()
    {
        var data = new TheoryData<string>();
        foreach (var family in Families) data.Add(family);
        return data;
    }

    // Die Sprachdateien liegen als Kopie neben der Test-DLL (Plakette.Tests.csproj): In der CI schreibt
    // ContinuousIntegrationBuild die Quellpfade auf /_/ um, ein Weg über [CallerFilePath] fände sie dort nicht.
    private static string ResourceDir() => Path.Combine(AppContext.BaseDirectory, "Resources");

    private static string FileName(string family, string code) => code == UiLanguage.Fallback ? $"{family}.resx" : $"{family}.{code}.resx";

    private static Dictionary<string, string> Load(string file) =>
        XDocument.Load(Path.Combine(ResourceDir(), file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();

    private static SortedSet<int> Placeholders(string text) =>
        new(Placeholder().Matches(text.Replace("{{", "").Replace("}}", "")).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));

    [Fact]
    public void Es_gibt_genau_die_Familien_in_allen_Sprachen()
    {
        var expected = Families.SelectMany(f => UiLanguage.Supported.Select(c => FileName(f, c))).Order(StringComparer.Ordinal);
        var actual = Directory.GetFiles(ResourceDir(), "*.resx").Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(FamilyData))]
    public void Jede_Sprache_hat_dieselben_Schluessel_wie_Englisch(string family)
    {
        var en = Load(FileName(family, "en"));
        // Die ersten sechs Familien (Grundbestand) dürfen nie leer sein
        if (Array.IndexOf(Families, family) < 6) Assert.NotEmpty(en);
        foreach (var code in UiLanguage.Supported.Where(c => c != UiLanguage.Fallback))
        {
            var other = Load(FileName(family, code));
            Assert.Equal(en.Keys.Order(StringComparer.Ordinal), other.Keys.Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(FamilyData))]
    public void Platzhalter_stimmen_in_allen_Sprachen_ueberein(string family)
    {
        var en = Load(FileName(family, "en"));
        foreach (var code in UiLanguage.Supported.Where(c => c != UiLanguage.Fallback))
        {
            foreach (var (key, text) in Load(FileName(family, code)))
            {
                if (!en.TryGetValue(key, out var english)) continue;
                Assert.True(Placeholders(english).SetEquals(Placeholders(text)), $"{family}.{code}: {key} – „{english}“ vs. „{text}“");
            }
        }
    }

    [Theory]
    [MemberData(nameof(FamilyData))]
    public void Keine_leeren_Texte(string family)
    {
        foreach (var code in UiLanguage.Supported)
            foreach (var (key, text) in Load(FileName(family, code)))
                Assert.False(string.IsNullOrWhiteSpace(text), $"{FileName(family, code)}: {key} ist leer");
    }

    [Theory]
    [MemberData(nameof(FamilyData))]
    public void Platzhalter_sind_gueltige_Formatangaben(string family)
    {
        // string.Format darf mit genug Werten nie werfen (z. B. wegen einer einzelnen Klammer)
        foreach (var code in UiLanguage.Supported)
            foreach (var (key, text) in Load(FileName(family, code)))
            {
                var count = Placeholders(text).DefaultIfEmpty(-1).Max() + 1;
                var values = Enumerable.Range(0, count).Select(i => (object)i).ToArray();
                var ex = Record.Exception(() => string.Format(CultureInfo.InvariantCulture, text, values));
                Assert.True(ex is null, $"{FileName(family, code)}: {key} – {ex?.Message}");
            }
    }

    [Fact]
    public void Texte_aller_Familien_kommen_in_der_eingestellten_Sprache()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            Assert.Equal("System language", Strings.Language_System);
            Assert.Equal("New label", PageStrings.Page_Start_NewTitle);
            Assert.Equal("Plakette label", PrintStrings.Print_Service_JobName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
            Assert.Equal("Systemsprache", Strings.Language_System);
            Assert.Equal("Neues Etikett", PageStrings.Page_Start_NewTitle);
            Assert.Equal("Rückgängig", DesignerStrings.Designer_Command_Undo);
            Assert.Equal("Kein Drucker", PrinterStrings.Printers_None);
            Assert.StartsWith("Plakette {0} – Etiketten", CliStrings.Cli_Help, StringComparison.Ordinal);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr");
            Assert.Equal("Langue du système", Strings.Language_System);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            Assert.Equal("系统语言", Strings.Language_System);
            Assert.Equal("新建标签", PageStrings.Page_Start_NewTitle);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("it");
            Assert.Equal("System language", Strings.Language_System); // fehlende Sprache → Englisch
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Maschinell_uebersetzte_Sprachen_sind_in_der_Auswahl_gekennzeichnet()
    {
        Assert.Equal("Deutsch", UiLanguage.DisplayName("de"));
        Assert.Equal("English", UiLanguage.DisplayName("en"));
        Assert.Equal("Español (maschinell übersetzt)", UiLanguage.DisplayName("es"));
        Assert.All(UiLanguage.MachineTranslated, code => Assert.Contains(code, UiLanguage.Supported));
    }

    [Fact]
    public void Maschinell_uebersetzte_Dateien_tragen_den_Vermerk()
    {
        foreach (var family in Families)
            foreach (var code in UiLanguage.MachineTranslated)
                Assert.Contains("NOCH NICHT GEGENGELESEN", File.ReadAllText(Path.Combine(ResourceDir(), FileName(family, code))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "de-DE", "de")]
    [InlineData("", "de-CH", "de")]
    [InlineData("", "en-US", "en")]
    [InlineData("", "fr-FR", "fr")]
    [InlineData("", "fr-CA", "fr")]
    [InlineData("", "es-MX", "es")]
    [InlineData("", "zh-CN", "zh-Hans")]
    [InlineData("", "it-IT", "en")]
    [InlineData("", "", "en")]
    [InlineData("en", "de-DE", "en")]
    [InlineData(" DE ", "en-US", "de")]
    [InlineData("xx", "de-AT", "de")]
    public void Sprache_folgt_Einstellung_sonst_System_sonst_Englisch(string setting, string system, string expected) =>
        Assert.Equal(expected, UiLanguage.Resolve(setting, CultureInfo.GetCultureInfo(system)));

    [Fact]
    public void Einstellung_wird_bereinigt()
    {
        Assert.Equal("", UiLanguage.Normalize(null));
        Assert.Equal("", UiLanguage.Normalize("klingonisch"));
        Assert.Equal("de", UiLanguage.Normalize("DE"));
    }

    [Theory]
    [InlineData("de-DE", "de")]
    [InlineData("de_DE.UTF-8", "de")]
    [InlineData("de_CH@euro", "de")]
    [InlineData("fr_CA", "fr")]
    [InlineData("zh_CN.UTF-8", "zh-Hans")]
    [InlineData("zh-Hans-CN", "zh-Hans")]
    [InlineData("zh_TW", "")]
    [InlineData("it_IT", "")]
    [InlineData(".UTF-8", "")]
    public void Einstellung_versteht_Gebietsschema_Schreibweisen(string value, string expected) =>
        Assert.Equal(expected, UiLanguage.Normalize(value));

    [Theory]
    [InlineData(null, null, "de_DE.UTF-8", null, "de")]
    [InlineData("C.UTF-8", null, "de_DE.UTF-8", null, "de")]
    [InlineData(null, "fr_FR.UTF-8", "de_DE.UTF-8", null, "fr")]
    [InlineData(null, null, "C", "it:de", "de")]
    [InlineData("POSIX", null, null, null, "")]
    [InlineData(null, null, null, null, "")]
    public void Sprache_aus_Umgebung_von_Linux(string? lcAll, string? lcMessages, string? lang, string? language, string expected)
    {
        var env = new Dictionary<string, string?> { ["LC_ALL"] = lcAll, ["LC_MESSAGES"] = lcMessages, ["LANG"] = lang, ["LANGUAGE"] = language };
        Assert.Equal(expected, UiLanguage.FromEnvironment(name => env.GetValueOrDefault(name)));
    }

    [Fact]
    public void Umgebungsvariable_heisst_PLAKETTE_LANGUAGE()
    {
        Assert.Equal("PLAKETTE_LANGUAGE", UiLanguage.EnvironmentVariable);
        Assert.Equal("de", Environment.GetEnvironmentVariable(UiLanguage.EnvironmentVariable));
    }

    [Fact]
    public void Sprachnamen_in_der_eigenen_Sprache()
    {
        Assert.Equal("Deutsch", UiLanguage.NativeName("de"));
        Assert.Equal("English", UiLanguage.NativeName("en"));
        Assert.Equal("Español", UiLanguage.NativeName("es"));
        Assert.Equal("Français", UiLanguage.NativeName("fr"));
        Assert.Contains("中文", UiLanguage.NativeName("zh-Hans")); // je nach ICU „简体中文“ oder „中文（简体）“
    }

    [Fact]
    public void Alle_fuenf_Sprachen()
    {
        Assert.Equal(["en", "de", "es", "fr", "zh-Hans"], UiLanguage.Supported);
    }

    [Fact]
    public void Satellitenassemblys_fuer_jede_Sprache()
    {
        // SatelliteResourceLanguages (Directory.Build.props) muss jede Sprache enthalten, sonst fehlt sie im Paket
        foreach (var code in UiLanguage.Supported.Where(c => c != UiLanguage.Fallback))
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, code, "Plakette.Core.resources.dll")), $"{code}/Plakette.Core.resources.dll fehlt");
    }
}
