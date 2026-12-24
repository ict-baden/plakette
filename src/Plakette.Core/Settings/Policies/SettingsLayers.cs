// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Resources;

namespace Plakette.Core.Settings.Policies;

/// <summary>Woher der geltende Wert einer Einstellung kommt.</summary>
public enum SettingOrigin
{
    /// <summary>Eingebauter Standardwert.</summary>
    BuiltIn,
    /// <summary>Vorgabe des Rechners oder des Programmordners (<c>defaults.json</c>, Registry „Defaults“).</summary>
    MachineDefault,
    /// <summary>Vom Benutzer (seine <c>einstellungen.json</c>).</summary>
    User,
    /// <summary>Von einer Richtlinie festgelegt – der Benutzer kann ihn nicht ändern.</summary>
    Policy,
}

/// <summary>Eine Quelle von Einstellungswerten (Datei, Registry), gelesen als JSON-Objekt mit den Namen aus <see cref="PlaketteSettings"/>.</summary>
public interface ISettingsSource
{
    /// <summary>Anzeigename (Pfad bzw. Registry-Schlüssel) für die Seite Einstellungen und Hinweise.</summary>
    string Name { get; }

    /// <summary>Die Werte; null, wenn es die Quelle nicht gibt. Wirft nie; ein Problem steht in <paramref name="problem"/> (übersetzt).</summary>
    JsonObject? Read(out string? problem);
}

/// <summary>Eine JSON-Datei mit Einstellungswerten (<c>defaults.json</c>, <c>policies.json</c>).</summary>
public sealed class JsonFileSettingsSource(string path) : ISettingsSource
{
    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <inheritdoc/>
    public string Name { get; } = path;

    /// <inheritdoc/>
    public JsonObject? Read(out string? problem)
    {
        problem = null;
        byte[] bytes;
        try
        {
            if (!File.Exists(Name)) return null;
            bytes = File.ReadAllBytes(Name);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            problem = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Policy_ReadError, Name, FileProblems.Describe(ex));
            return null;
        }
        var json = SettingsStore.SkipUtf8Bom(bytes);
        if (SettingsStore.IsBlank(json)) return null;
        try
        {
            if (JsonNode.Parse(json, NodeOptions, DocumentOptions) is JsonObject values) return values;
        }
        catch (JsonException)
        {
        }
        problem = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Policy_Broken, Name);
        return null;
    }
}

/// <summary>Feste Werte (Tests, Befehlszeile).</summary>
public sealed class FixedSettingsSource(string name, JsonObject values) : ISettingsSource
{
    /// <inheritdoc/>
    public string Name { get; } = name;

    /// <inheritdoc/>
    public JsonObject? Read(out string? problem)
    {
        problem = null;
        return (JsonObject)values.DeepClone();
    }
}

/// <summary>
/// Die Ebenen der Einstellungen (Kapitel 14 DF-600/601, IC-346, IC-588): eingebaute Standardwerte, darüber die Vorgaben
/// des Programmordners und des Rechners (<see cref="Defaults"/>), darüber die Datei des Benutzers, ganz oben die
/// Richtlinien (<see cref="IsLocked"/>). Der Benutzerwert hat Vorrang vor jeder Vorgabe; eine Richtlinie hat Vorrang vor
/// allem und lässt sich in der Oberfläche nicht ändern.
/// </summary>
/// <remarks>
/// Vorgaben gelten für jeden Wert, den die Datei des Benutzers nicht enthält – also bis der Benutzer zum ersten Mal etwas
/// ändert (Plakette schreibt dann alle Werte) und für Einstellungen, die eine neuere Version hinzufügt. Wer einen Wert
/// dauerhaft festlegen will, nimmt eine Richtlinie. Werte mit falschem Typ werden einzeln übergangen und als Problem
/// gemeldet; Schlüssel ohne Groß-/Kleinschreibung, dazu die Kurznamen aus <see cref="Aliases"/>.
/// </remarks>
public sealed class SettingsLayers
{
    private static readonly PropertyInfo[] Properties = typeof(PlaketteSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
        .ToArray();

    /// <summary>Kurznamen für Richtlinien (wie in der Doku der Richtlinien) → Name der Einstellung.</summary>
    public static IReadOnlyDictionary<string, string> Aliases { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["devices.allowStore"] = nameof(PlaketteSettings.AllowStoreInPrinter),
        ["updates.check"] = nameof(PlaketteSettings.CheckForUpdates),
        ["updates.feed"] = nameof(PlaketteSettings.UpdateFeedUrl),
        ["secrets.allowUnprotected"] = nameof(PlaketteSettings.AllowUnprotectedSecrets),
        ["features.disabled"] = nameof(PlaketteSettings.DisabledFeatures),
        // B11: Firmenkatalog der Etikettenvorlagen
        ["catalog.company"] = nameof(PlaketteSettings.CompanyStockCatalog),
        ["catalog.user"] = nameof(PlaketteSettings.UserStockCatalog),
        // B14: Bedienermodus und Bibliothek
        ["operator.mode"] = nameof(PlaketteSettings.OperatorMode),
        ["library.folders"] = nameof(PlaketteSettings.LibraryFolders),
        ["library.requireCheckOut"] = nameof(PlaketteSettings.LibraryRequireCheckOut),
        // Sicherheit: Dateien auf anderen Rechnern (SEC-001)
        ["files.remote"] = nameof(PlaketteSettings.RemoteFiles),
        ["files.trustedHosts"] = nameof(PlaketteSettings.TrustedFileHosts),
        // Sicherheit: TLS zu Datenbankservern (SEC-019)
        ["database.allowUnencrypted"] = nameof(PlaketteSettings.AllowUnencryptedDatabases),
        // Gespeicherte Datenquellen der Firma
        ["dataSources.file"] = nameof(PlaketteSettings.DataSourcesFile),
        // Sicherheit: Vertrauensanker der Freigaben (SEC-008)
        ["production.approverKeys"] = nameof(PlaketteSettings.ApproverKeys),
        // C8: KI-Assistenten (Spezifikation 0.3 §6.6)
        ["ai.enabled"] = nameof(PlaketteSettings.AiEnabled),
        ["ai.allowWrite"] = nameof(PlaketteSettings.AiAllowWrite),
        ["ai.folders"] = nameof(PlaketteSettings.AiFolders),
        ["ai.readData"] = nameof(PlaketteSettings.AiReadData),
        ["ai.allowPrint"] = nameof(PlaketteSettings.AiAllowPrint),
        ["ai.maxQuantity"] = nameof(PlaketteSettings.AiMaxQuantity),
        ["ai.live"] = nameof(PlaketteSettings.AiLive),
        // Einfache Ansicht der Oberfläche
        ["ui.viewMode"] = nameof(PlaketteSettings.ViewMode),
        ["ui.hideViewModePrompt"] = nameof(PlaketteSettings.HideViewModePrompt),
        // Werbung für ICT Baden auf dem Testetikett
        ["testLabel.branding"] = nameof(PlaketteSettings.TestLabelBranding),
        // Vertraute Programme der Live-Verbindung (ohne Rückfrage)
        ["ai.liveTrusted"] = nameof(PlaketteSettings.AiLiveTrusted),
        // Verbindung zum Server Setzerei
        ["server.url"] = nameof(PlaketteSettings.ServerUrl),
        ["server.disabled"] = nameof(PlaketteSettings.ServerDisabled),
    };

    private readonly JsonObject _policies;
    private readonly HashSet<string> _defaultKeys;

    private SettingsLayers(PlaketteSettings defaults, HashSet<string> defaultKeys, JsonObject policies, IReadOnlyList<string> problems,
        IReadOnlyList<string> defaultSources, IReadOnlyList<string> policySources)
    {
        Defaults = defaults;
        _defaultKeys = defaultKeys;
        _policies = policies;
        Problems = problems;
        DefaultSources = defaultSources;
        PolicySources = policySources;
    }

    /// <summary>Keine Vorgaben, keine Richtlinien (Tests, Demo).</summary>
    public static SettingsLayers Empty { get; } = new(new PlaketteSettings(), [], [], [], [], []);

    /// <summary>Die Standardwerte mit allen Vorgaben des Rechners – was gilt, wo die Datei des Benutzers nichts sagt.</summary>
    public PlaketteSettings Defaults { get; }

    /// <summary>Hinweise zu Quellen, die nicht lesbar waren, und zu Werten, die übergangen wurden (übersetzt).</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>Gelesene Quellen der Vorgaben (nur die vorhandenen).</summary>
    public IReadOnlyList<string> DefaultSources { get; }

    /// <summary>Gelesene Quellen der Richtlinien (nur die vorhandenen).</summary>
    public IReadOnlyList<string> PolicySources { get; }

    /// <summary>Namen der Einstellungen, die eine Richtlinie festlegt.</summary>
    public IReadOnlyCollection<string> LockedSettings => _policies.Select(p => p.Key).ToArray();

    /// <summary>Gibt es mindestens eine Richtlinie?</summary>
    public bool HasPolicies => _policies.Count > 0;

    /// <summary>Legt eine Richtlinie die Einstellung <paramref name="property"/> (Name aus <see cref="PlaketteSettings"/>) fest?</summary>
    public bool IsLocked(string property) => _policies.ContainsKey(property);

    /// <summary>Woher der Wert von <paramref name="property"/> kommt, wenn die Datei des Benutzers ihn (nicht) enthält.</summary>
    public SettingOrigin OriginOf(string property, bool inUserFile) =>
        IsLocked(property) ? SettingOrigin.Policy
        : inUserFile ? SettingOrigin.User
        : _defaultKeys.Contains(property) ? SettingOrigin.MachineDefault
        : SettingOrigin.BuiltIn;

    /// <summary>Liest Vorgaben (in der Reihenfolge: spätere überschreiben frühere) und Richtlinien (frühere haben Vorrang).</summary>
    public static SettingsLayers Load(IEnumerable<ISettingsSource> defaultSources, IEnumerable<ISettingsSource> policySources)
    {
        ArgumentNullException.ThrowIfNull(defaultSources);
        ArgumentNullException.ThrowIfNull(policySources);
        var problems = new List<string>();
        var usedDefaults = new List<string>();
        var usedPolicies = new List<string>();

        var defaults = new PlaketteSettings();
        var defaultKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in defaultSources)
        {
            var values = ReadSource(source, problems);
            if (values is null) continue;
            usedDefaults.Add(source.Name);
            var replaced = new List<string>();
            var filtered = new List<string>();
            defaults = SettingsStore.Overlay(defaults, values, replaced, filtered);
            foreach (var (key, _) in values) defaultKeys.Add(key);
            Report(source, replaced, filtered, problems);
        }

        // Richtlinien: je Einstellung gilt die erste Quelle, die sie nennt (Rechner vor Benutzer)
        var policies = new JsonObject();
        foreach (var source in policySources)
        {
            var values = ReadSource(source, problems);
            if (values is null) continue;
            usedPolicies.Add(source.Name);
            var replaced = new List<string>();
            foreach (var (key, value) in values)
            {
                if (policies.ContainsKey(key)) continue;
                var property = Properties.First(p => p.Name == key);
                if (!CanRead(value, property.PropertyType)) { replaced.Add(key); continue; }
                policies[key] = value?.DeepClone();
            }
            Report(source, replaced, [], problems);
        }
        return new SettingsLayers(SettingsStore.Normalize(defaults), defaultKeys, policies, problems, usedDefaults, usedPolicies);
    }

    /// <summary>Legt die Richtlinien über <paramref name="settings"/> (ein Wert mit falschem Typ ist schon beim Laden weggefallen).</summary>
    public PlaketteSettings ApplyPolicies(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_policies.Count == 0) return settings;
        return SettingsStore.Overlay(settings, (JsonObject)_policies.DeepClone(), [], []);
    }

    /// <summary>
    /// Was in die Datei des Benutzers gehört, wenn die Oberfläche <paramref name="effective"/> anzeigt: alle Werte daraus,
    /// außer denen, die eine Richtlinie festlegt – dort bleibt der eigene Wert des Benutzers aus <paramref name="user"/>.
    /// So bleibt ein Wert, den eine Richtlinie überdeckt, für die Zeit danach erhalten.
    /// </summary>
    public PlaketteSettings UserPart(PlaketteSettings effective, PlaketteSettings user)
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(user);
        if (_policies.Count == 0) return effective;
        var own = JsonSerializer.SerializeToNode(user, SettingsStore.Json)!.AsObject();
        var keep = new JsonObject();
        foreach (var (key, _) in _policies) keep[key] = own[key]?.DeepClone();
        return SettingsStore.Overlay(effective, keep, [], []);
    }

    private static JsonObject? ReadSource(ISettingsSource source, List<string> problems)
    {
        JsonObject? raw;
        string? problem;
        try { raw = source.Read(out problem); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Eine Quelle darf den Start nie verhindern – nur der Typ, nie Inhalte (die Quelle könnte Geheimes enthalten)
            problems.Add(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Policy_ReadError, source.Name, ex.GetType().Name));
            return null;
        }
        if (problem is not null) problems.Add(problem);
        if (raw is null) return null;

        // Auf die Namen der Einstellungen bringen: ohne Groß-/Kleinschreibung, Kurznamen, unbekannte melden
        var values = new JsonObject();
        var unknown = new List<string>();
        foreach (var (key, value) in raw)
        {
            if (key.StartsWith('$')) continue; // „$comment“ u. ä.
            var name = Aliases.TryGetValue(key, out var alias) ? alias
                : Properties.FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))?.Name;
            if (name is null) { unknown.Add(key); continue; }
            values[name] = value?.DeepClone();
        }
        if (unknown.Count > 0)
            problems.Add(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Policy_Unknown, source.Name, string.Join(", ", unknown)));
        return values;
    }

    private static void Report(ISettingsSource source, List<string> replaced, List<string> filtered, List<string> problems)
    {
        var names = replaced.Concat(filtered).Distinct().Select(SettingsStore.FieldDisplayName).ToArray();
        if (names.Length > 0)
            problems.Add(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Policy_Invalid, source.Name, string.Join(", ", names)));
    }

    private static bool CanRead(JsonNode? value, Type type)
    {
        try
        {
            value.Deserialize(type, SettingsStore.Json);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException
                                       or ArgumentException or OverflowException)
        {
            return false;
        }
    }
}
