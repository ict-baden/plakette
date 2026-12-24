// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Plakette.Cli;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.Ai;
using Plakette.UI.Options;

namespace Plakette.Tests.Docs;

/// <summary>
/// Die Doku passt zum Programm: Jede Einstellung, jede Eigenschaft des MSI, jeder Schalter der Befehlszeile und jede Art von
/// Netzverbindung ist beschrieben. Wer etwas davon ergänzt, bekommt hier gesagt, wo der Text fehlt.
/// </summary>
public sealed partial class DocumentationTests
{
    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([McpTestHost.RepositoryRoot(), .. path])).ReplaceLineEndings("\n");

    /// <summary>Der Abschnitt einer Seite von der Überschrift bis zur nächsten derselben oder einer höheren Ebene.</summary>
    private static string Section(string text, string heading)
    {
        int start = text.IndexOf("\n" + heading + "\n", StringComparison.Ordinal);
        Assert.True(start >= 0, heading);
        int level = heading.TakeWhile(c => c == '#').Count();
        var next = Regex.Match(text[(start + heading.Length + 2)..], $"^#{{1,{level}}} ", RegexOptions.Multiline);
        return next.Success ? text.Substring(start, heading.Length + 2 + next.Index) : text[start..];
    }

    // ================= Datenschutz =================

    [Theory]
    [InlineData("Database server")]
    [InlineData("SNMP")]
    [InlineData("mDNS")]
    [InlineData("~HS")]
    [InlineData("~HI")]
    [InlineData("Form action")]
    [InlineData("Capture")]
    [InlineData("local print API")]
    [InlineData("Version check")]
    public void Datenschutzseite_nennt_jede_Art_von_Netzverbindung(string word) =>
        Assert.Contains(word, Section(Read("docs", "data-and-privacy.md"), "## Network connections"), StringComparison.Ordinal);

    // ================= Installation =================

    [Fact]
    public void Jede_Eigenschaft_des_MSI_steht_in_der_Tabelle_der_Installation()
    {
        var package = Read("installer", "Package.wxs");
        var documented = MsiProperty().Matches(package[..package.IndexOf("-->\n<Wix", StringComparison.Ordinal)]).Select(m => m.Groups[1].Value);
        var used = MsiCondition().Matches(package).Select(m => m.Groups[1].Value);
        var properties = documented.Concat(used).Distinct().ToList();
        Assert.Contains("AIENABLED", properties);
        Assert.Contains("INSTALLFOLDER", properties);

        var table = Section(Read("docs", "installation.md"), "## Windows");
        Assert.All(properties, p => Assert.Contains("| `" + p + "=", table, StringComparison.Ordinal));
    }

    [Fact]
    public void Das_MSI_startet_den_Rechner_nie_von_selbst_neu()
    {
        // Sonst startet Windows Installer ihn mit /qn sofort neu, sobald eine Datei in Benutzung ist (Exitcode 1641 statt 3010)
        XNamespace wix = "http://wixtoolset.org/schemas/v4/wxs";
        var reboot = XDocument.Parse(Read("installer", "Package.wxs")).Descendants(wix + "Property").Single(p => (string?)p.Attribute("Id") == "REBOOT");
        Assert.Equal("ReallySuppress", (string?)reboot.Attribute("Value"));

        // Der Installationstest der CI: auch die alten MSI ohne die Eigenschaft, und der Restart Manager beendet nicht den Runner
        var calls = Read(".github", "workflows", "build.yml").Split('\n').Where(l => l.Contains("Start-Bounded msiexec.exe", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, l => Assert.Contains("'/norestart', 'MSIRMSHUTDOWN=2'", l, StringComparison.Ordinal));
    }

    [GeneratedRegex("^    ([A-Z]{4,})=", RegexOptions.Multiline)]
    private static partial Regex MsiProperty();

    [GeneratedRegex("Condition=\"([A-Z]{4,})\\b")]
    private static partial Regex MsiCondition();

    // ================= Einstellungen =================

    [Fact]
    public void Jede_Einstellung_und_jeder_Kurzname_steht_in_der_Doku()
    {
        var text = Read("docs", "settings.md");
        var words = Code().Matches(text).SelectMany(m => Word().Matches(m.Value)).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var missing = typeof(PlaketteSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetIndexParameters().Length == 0).Select(p => p.Name).Concat(SettingsLayers.Aliases.Keys)
            .Where(name => !words.Contains(name));
        Assert.Equal("", string.Join(", ", missing));
    }

    [Fact]
    public void Zahl_der_Einstellungen_fuer_KI_Assistenten()
    {
        // Als Wort in drei Seiten; „eight“ gilt, solange es acht Kurznamen ai.* gibt
        Assert.Equal(8, SettingsLayers.Aliases.Keys.Count(k => k.StartsWith("ai.", StringComparison.Ordinal)));
        Assert.Contains("Eight settings limit", Read("docs", "settings.md"), StringComparison.Ordinal);
        Assert.Contains("Eight settings (`ai.*`)", Read("docs", "ai.md"), StringComparison.Ordinal);
        Assert.Contains("The eight settings `ai.*`", Read("docs", "limitations.md"), StringComparison.Ordinal);
    }

    [GeneratedRegex("`[^`\n]+`")]
    private static partial Regex Code();

    [GeneratedRegex("[A-Za-z]+(\\.[A-Za-z]+)*")]
    private static partial Regex Word();

    // ================= Befehlszeile =================

    /// <summary>Schalter der Doku, die nicht in <c>--help</c> stehen müssen.</summary>
    private static readonly string[] NotInHelp =
    [
        // Unterbefehle von „library“: die Hilfe nennt nur die Unterbefehle
        "--add", "--approved", "--description", "--tag",
        // umwandeln: dasselbe wie die Endung der Zieldatei
        "--pdf", "--png", "--svg",
        // Schalter von Claude Code („claude mcp add“)
        "--scope", "--transport",
    ];

    private static string Help(string language)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            return CommandLine.HelpText();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static HashSet<string> Options(string text) => Option().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex("(?<![\\w-])--[a-z][a-z0-9-]*")]
    private static partial Regex Option();

    [Fact]
    public void Jeder_Schalter_der_Doku_steht_in_der_Hilfe()
    {
        var help = Options(Help("en")).Union(Options(Help("de"))).ToHashSet(StringComparer.Ordinal);
        Assert.Equal("", string.Join(", ", Options(Read("docs", "command-line.md")).Except(help).Except(NotInHelp).Order(StringComparer.Ordinal)));
        // Eine Ausnahme, die es in der Hilfe inzwischen gibt, gehört aus der Liste
        Assert.Equal("", string.Join(", ", NotInHelp.Where(help.Contains)));
    }

    /// <summary>In den Tabellen steht der englische Name vorn und der deutsche in Klammern; jede Hilfe nennt ihren.</summary>
    [Theory]
    [InlineData("## Options")]
    [InlineData("## Start switches")]
    public void Schalter_der_Tabellen_stehen_in_der_Hilfe_ihrer_Sprache(string heading)
    {
        HashSet<string> english = Options(Help("en")), german = Options(Help("de"));
        int rows = 0;
        foreach (var line in Section(Read("docs", "command-line.md"), heading).Split('\n').Where(l => l.StartsWith("| `--", StringComparison.Ordinal)))
        {
            string cell = line.Split(" | ", 2)[0];
            int bracket = cell.IndexOf(" (`", StringComparison.Ordinal);
            var names = Options(bracket < 0 ? cell : cell[..bracket]);
            Assert.All(names, n => Assert.Contains(n, english));
            Assert.All(bracket < 0 ? names : Options(cell[bracket..]), n => Assert.Contains(n, german));
            rows++;
        }
        Assert.True(rows > 10, heading);
    }

    [Theory]
    [InlineData("en", "[--page ")]
    [InlineData("de", "[--seite ")]
    [InlineData("es", "[--page ")]
    [InlineData("fr", "[--page ")]
    [InlineData("zh-Hans", "[--page ")]
    public void Hilfe_nennt_jede_Seite_des_Hauptfensters(string language, string start)
    {
        string help = Help(language);
        int at = help.IndexOf(start, StringComparison.Ordinal) + start.Length;
        var pages = help[at..help.IndexOf(']', at)].Split('|');
        Assert.All(pages, page => Assert.Equal(AppMode.Normal, StartOptions.Parse(["--page", page]).Mode));
        Assert.Equal(10, pages.Select(page => StartOptions.Parse(["--page", page]).Page).Distinct().Count());
    }

    [Fact]
    public void Startschalter_sample_nennt_alle_Beispiele()
    {
        var row = Read("docs", "command-line.md").Split('\n').Single(l => l.StartsWith("| `--sample ", StringComparison.Ordinal));
        Assert.All(Samples.All, s => Assert.Contains("`" + s.Id + "`", row, StringComparison.Ordinal));
    }
}
