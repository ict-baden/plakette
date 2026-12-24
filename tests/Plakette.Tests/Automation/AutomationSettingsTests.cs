// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Xml.Linq;
using Plakette.Core.Automation;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Automation;

/// <summary>C8 Abnahme 10: die acht Einstellungen ai.* (Standard, Bereinigung, Richtlinien), ADMX/ADML und MSI-Eigenschaft AIENABLED.</summary>
public sealed class AutomationSettingsTests : IDisposable
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";
    private static readonly string[] Properties =
    [
        nameof(PlaketteSettings.AiEnabled), nameof(PlaketteSettings.AiAllowWrite), nameof(PlaketteSettings.AiFolders), nameof(PlaketteSettings.AiReadData),
        nameof(PlaketteSettings.AiAllowPrint), nameof(PlaketteSettings.AiMaxQuantity), nameof(PlaketteSettings.AiLive),
        nameof(PlaketteSettings.AiLiveTrusted),
    ];

    /// <summary>Die sieben Einstellungen aus 0.3 (zusammen hinten angefügt; die vertrauten Programme kamen später).</summary>
    private static readonly string[] Properties03 = Properties[..7];

    private readonly C8TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Standardwerte_nach_Paragraph_6_6()
    {
        var settings = SettingsStore.Load(_temp.File("fehlt.json"));

        Assert.True(settings.AiEnabled);       // E4
        Assert.True(settings.AiAllowWrite);
        Assert.Empty(settings.AiFolders);      // E7
        Assert.False(settings.AiReadData);
        Assert.False(settings.AiAllowPrint);
        Assert.Equal(10, settings.AiMaxQuantity); // E6
        Assert.False(settings.AiLive);
        Assert.Empty(settings.AiLiveTrusted);
    }

    [Fact]
    public void Die_Einstellungen_stehen_am_Ende_von_PlaketteSettings()
    {
        var names = typeof(PlaketteSettings).GetProperties().Select(p => p.Name).ToList();
        int start = names.IndexOf(Properties03[0]);
        Assert.Equal(Properties03, names.Skip(start).Take(Properties03.Length));
        // Dahinter nur, was später hinten angefügt wurde (einfache Ansicht, Werbung auf dem Testetikett, vertraute Programme, Server)
        Assert.Equal([nameof(PlaketteSettings.ViewMode), nameof(PlaketteSettings.HideViewModePrompt), nameof(PlaketteSettings.TestLabelBranding),
            nameof(PlaketteSettings.AiLiveTrusted), nameof(PlaketteSettings.ServerUrl), nameof(PlaketteSettings.ServerDisabled)], names.Skip(start + Properties03.Length));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1, 1)]
    [InlineData(10, 10)]
    [InlineData(1_000_000, 1_000_000)]
    [InlineData(1_000_001, 1_000_000)]
    public void Hoechstmenge_wird_auf_1_bis_1_000_000_begrenzt(int value, int expected)
    {
        Assert.Equal(expected, SettingsStore.Normalize(new PlaketteSettings { AiMaxQuantity = value }).AiMaxQuantity);
    }

    [Fact]
    public void Schreibordner_werden_bereinigt()
    {
        var a = Path.Combine(_temp.Path, "a");
        var b = Path.Combine(_temp.Path, "b");
        var folders = SettingsStore.Normalize(new PlaketteSettings
        {
            AiFolders = ["", "   ", " " + a + " ", a + Path.DirectorySeparatorChar, "relativ", b, a],
        }).AiFolders;

        Assert.Equal([a, b], folders);
        var many = Enumerable.Range(0, 30).Select(i => Path.Combine(_temp.Path, "o" + i.ToString(CultureInfo.InvariantCulture))).ToList();
        Assert.Equal(SettingsStore.MaxAiFolders, SettingsStore.Normalize(new PlaketteSettings { AiFolders = many }).AiFolders.Count);
    }

    [Fact]
    public void Vertraute_Programme_werden_bereinigt()
    {
        var trusted = SettingsStore.Normalize(new PlaketteSettings
        {
            AiLiveTrusted = ["", "   ", " claude-code ", "Claude-Code", "*", "zeile\nzwei", new string('x', 81), new string('y', 80), "claude-code"],
        }).AiLiveTrusted;

        Assert.Equal(["claude-code", "*", new string('y', 80)], trusted);
        var many = Enumerable.Range(0, 30).Select(i => "p" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(SettingsStore.MaxAiLiveTrusted, SettingsStore.Normalize(new PlaketteSettings { AiLiveTrusted = many }).AiLiveTrusted.Count);
        // In der Datei unter dem Namen der Eigenschaft
        var file = _temp.File("vertraut.json");
        SettingsStore.Save(new PlaketteSettings { AiLiveTrusted = ["claude-code"] }, file);
        Assert.Contains("\"AiLiveTrusted\"", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Equal(["claude-code"], SettingsStore.Load(file).AiLiveTrusted);
    }

    [Fact]
    public void Datei_mit_ungueltigen_Werten_wird_repariert()
    {
        var file = _temp.File("einstellungen.json");
        File.WriteAllText(file, """{ "AiEnabled": "vielleicht", "AiMaxQuantity": 99999999, "AiFolders": ["relativ"], "AiLive": true }""");

        var settings = SettingsStore.Load(file, out var problem);

        Assert.True(settings.AiEnabled); // Standard statt des falschen Werts
        Assert.Equal(SettingsStore.MaxAiMaxQuantity, settings.AiMaxQuantity);
        Assert.Empty(settings.AiFolders);
        Assert.True(settings.AiLive);
        Assert.NotNull(problem);
        Assert.Contains(AutomationStrings.Automation_Settings_AiEnabled, problem, StringComparison.Ordinal); // Bezeichnung aus AutomationStrings
    }

    [Fact]
    public void Bezeichnungen_der_Einstellungen_kommen_aus_AutomationStrings()
    {
        foreach (var property in Properties)
        {
            var name = SettingsStore.FieldDisplayName(property);
            Assert.Equal(AutomationStrings.ResourceManager.GetString("Automation_Settings_" + property, AutomationStrings.Culture), name);
        }
    }

    [Fact]
    public void Richtlinien_mit_Kurznamen_aus_policies_json_wirken()
    {
        var file = _temp.File("policies.json");
        File.WriteAllText(file, """
            { "ai.enabled": false, "ai.allowWrite": false, "ai.folders": ["C:\\Etiketten"], "ai.readData": true,
              "ai.allowPrint": true, "ai.maxQuantity": 3, "ai.live": true, "ai.liveTrusted": ["claude-code", "*"] }
            """);
        var layers = SettingsLayers.Load([], [new JsonFileSettingsSource(file)]);

        var effective = layers.ApplyPolicies(new PlaketteSettings());

        Assert.Empty(layers.Problems);
        Assert.All(Properties, p => Assert.True(layers.IsLocked(p), p));
        Assert.False(effective.AiEnabled);
        Assert.False(effective.AiAllowWrite);
        Assert.True(effective.AiReadData);
        Assert.True(effective.AiAllowPrint);
        Assert.Equal(3, effective.AiMaxQuantity);
        Assert.True(effective.AiLive);
        Assert.Equal(["claude-code", "*"], effective.AiLiveTrusted);
        Assert.Equal(8, SettingsLayers.Aliases.Count(a => a.Key.StartsWith("ai.", StringComparison.Ordinal)));
    }

    [Fact]
    public void Richtlinien_aus_der_Registry_werden_umgerechnet()
    {
        // So liest die Windows-Anbindung Werte unter HKLM\SOFTWARE\Policies\ICT-Baden\Plakette (DWORD bzw. Text)
        var json = RawSettingValues.ToJson(
        [
            new("AiEnabled", 0), new("AiAllowPrint", 1), new("AiMaxQuantity", 25),
            new("AiFolders", @"C:\Etiketten;D:\KI"), new("ai.live", 1), new("AiLiveTrusted", "claude-code, Codex"),
        ]);
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("HKLM", json)]);

        var effective = layers.ApplyPolicies(new PlaketteSettings());

        Assert.Empty(layers.Problems);
        Assert.False(effective.AiEnabled);
        Assert.True(effective.AiAllowPrint);
        Assert.Equal(25, effective.AiMaxQuantity);
        Assert.True(effective.AiLive);
        if (OperatingSystem.IsWindows()) Assert.Equal([@"C:\Etiketten", @"D:\KI"], effective.AiFolders);
        Assert.Equal(["claude-code", "Codex"], effective.AiLiveTrusted);
    }

    [Fact]
    public void ADMX_hat_die_Kategorie_KI_Assistenten_mit_allen_acht_Richtlinien()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Policies", "windows");
        var admx = XDocument.Load(Path.Combine(folder, "Plakette.admx"));
        var category = admx.Descendants(Ns + "category").Single(c => (string?)c.Attribute("name") == "Cat_Ai");
        Assert.Equal("Cat_Plakette", (string?)category.Element(Ns + "parentCategory")!.Attribute("ref"));
        var policies = admx.Descendants(Ns + "policy").Where(p => (string?)p.Element(Ns + "parentCategory")!.Attribute("ref") == "Cat_Ai").ToList();

        Assert.Equal(Properties, policies.Select(p => (string?)p.Attribute("name")));
        foreach (var policy in policies)
        {
            var name = (string)policy.Attribute("name")!;
            var valueNames = policy.DescendantsAndSelf().Select(e => (string?)e.Attribute("valueName")).OfType<string>().ToList();
            Assert.Equal([name], valueNames);
            Assert.Equal("Both", (string?)policy.Attribute("class"));
        }
        var quantity = policies.Single(p => (string?)p.Attribute("name") == nameof(PlaketteSettings.AiMaxQuantity)).Descendants(Ns + "decimal").Single();
        Assert.Equal("1", (string?)quantity.Attribute("minValue"));
        Assert.Equal("1000000", (string?)quantity.Attribute("maxValue"));

        foreach (var language in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "zh-CN" })
        {
            var adml = XDocument.Load(Path.Combine(folder, language, "Plakette.adml"));
            var ids = adml.Descendants(Ns + "string").ToDictionary(e => (string)e.Attribute("id")!, e => e.Value);
            foreach (var id in Properties.SelectMany(p => new[] { p, p + "_Help" }).Append("Cat_Ai").Append("Supported03"))
                Assert.False(string.IsNullOrWhiteSpace(ids.GetValueOrDefault(id)), $"{language}: {id}");
            Assert.Contains(adml.Descendants(Ns + "presentation"), p => (string?)p.Attribute("id") == "AiMaxQuantity");
        }
    }

    [Fact]
    public void MSI_schreibt_mit_AIENABLED_0_die_Richtlinie_wie_UPDATECHECK()
    {
        var wxs = XDocument.Load(Path.Combine(RepoRoot(), "installer", "Package.wxs"));
        XNamespace wix = "http://wixtoolset.org/schemas/v4/wxs";
        var component = wxs.Descendants(wix + "Component").Single(c => ((string?)c.Attribute("Condition"))?.Contains("AIENABLED", StringComparison.Ordinal) == true);
        var value = component.Element(wix + "RegistryValue")!;

        Assert.Equal("AIENABLED = \"0\"", (string?)component.Attribute("Condition"));
        Assert.Equal("HKLM", (string?)value.Attribute("Root"));
        Assert.Equal(@"SOFTWARE\Policies\ICT-Baden\Plakette", (string?)value.Attribute("Key"));
        Assert.Equal(nameof(PlaketteSettings.AiEnabled), (string?)value.Attribute("Name"));
        Assert.Equal("integer", (string?)value.Attribute("Type"));
        Assert.Equal("0", (string?)value.Attribute("Value"));
        // Gleiches Muster wie UPDATECHECK=0 (Richtlinie unter HKLM\…\Policies)
        var update = wxs.Descendants(wix + "Component").Single(c => (string?)c.Attribute("Id") == "UpdateCheckOff").Element(wix + "RegistryValue")!;
        Assert.Equal((string?)update.Attribute("Key"), (string?)value.Attribute("Key"));
        // Gilt als Richtlinie: die Ebenen lesen den Wert wie die Registry-Quelle
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("HKLM", RawSettingValues.ToJson([new(nameof(PlaketteSettings.AiEnabled), 0)]))]);
        Assert.Equal(AutomationCodes.Disabled, new AutomationPolicy(layers.ApplyPolicies(new PlaketteSettings())).Check(AutomationAction.Read)?.Code);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Plakette.sln"))) return dir.FullName;
        throw new InvalidOperationException("Repository nicht gefunden.");
    }

    [Fact]
    public void Kurznamen_der_Richtlinien_passen_zu_den_Kurznamen_der_KI()
    {
        foreach (var (key, property) in AutomationPolicy.SettingNames)
            Assert.Equal(property, SettingsLayers.Aliases[key]);
    }
}
