// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Settings;

namespace Plakette.Core.Automation;

/// <summary>
/// Bereinigung aller Ergebnisse für KI-Assistenten (Spezifikation 0.3 §6.8, SEC-041): eingebettete Dateien ohne Base64 (nur
/// Kennung, Typ, Name und Größe), Parameter ohne geheime Schlüssel (<c>pass</c>, <c>pwd</c>, <c>secret</c>, <c>token</c>,
/// <c>key</c>, <c>credential</c>) und ohne Werte, die wie eine Anmeldung aussehen (<c>Password=…</c>), kein Prüfwert des
/// Kennwortschutzes, keine Einstellungen der Druck-API, keine SNMP-Community und keine Namen der geheimen Werte, Datenbankwerte nur mit
/// <c>ai.readData</c>. Was entfernt wurde, steht als <c>"redacted": true</c> bzw. als Zahl der entfernten Schlüssel da.
/// </summary>
public static partial class AutomationRedaction
{
    /// <summary>Platzhalter für einen entfernten Wert.</summary>
    public const string Removed = "[redacted]";

    /// <summary>Das Dokument im Dateiformat, bereinigt (das Dokument selbst bleibt unverändert).</summary>
    public static JsonObject Document(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var node = JsonSerializer.SerializeToNode(document, LabelFile.JsonOptions)!.AsObject();
        Clean(node);
        return node;
    }

    /// <summary>Ein Teil des Dateiformats (Objekt, Einrichtung, Variable …), bereinigt.</summary>
    public static JsonNode? Node(JsonNode? node)
    {
        var copy = node?.DeepClone();
        if (copy is not null) Clean(copy);
        return copy;
    }

    /// <summary>
    /// Aufgelöste Werte (Name → Inhalt) für die KI: ohne <c>ai.readData</c> fehlen die Felder der Datenbanken (<c>Datenbank.Feld</c>)
    /// und die Funktionen „Mit Datei verknüpfen“ mit Inhalt Text des Dokuments; Werte, die wie eine Anmeldung aussehen, werden
    /// ersetzt. Nur eine zweite Sicherung: Werte, die aus einer verknüpften Datei abgeleitet sind (z. B. eine Verkettung), erkennt
    /// sie nicht – aufgelöst wird deshalb immer das Dokument aus <see cref="AutomationLinkedFiles.Guard"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Values(LabelDocument document, IReadOnlyDictionary<string, string> values, bool readData)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(values);
        var labels = (document.Labels ?? []).Where(l => l is not null).ToList();
        var databases = labels.SelectMany(l => l.Databases ?? [])
            .Where(d => d is not null && !string.IsNullOrEmpty(d.Name)).Select(d => d.Name + ".").ToList();
        var linked = labels.SelectMany(l => l.Functions ?? []).OfType<FileLinkFunction>()
            .Where(f => f.Content == FileLinkContent.Text && !string.IsNullOrEmpty(f.Name)).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            if (!readData && (linked.Contains(name) || databases.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))) continue;
            result[name] = LooksLikeCredential(value) ? Removed : value;
        }
        return result;
    }

    /// <summary>
    /// Einstellungen für die KI (z. B. <c>plakette_status</c>): ohne Druck-API, ohne Namen der geheimen Werte, ohne Proxy-Benutzer
    /// und Freigabe-Schlüssel, ohne SNMP-Community (bei SNMPv1/v2c das gemeinsame Geheimnis für den Zugriff auf Drucker), ohne
    /// Hilfslinien, Fensterlage und die Adresse des Servers Setzerei.
    /// </summary>
    public static JsonObject Settings(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var node = JsonSerializer.SerializeToNode(settings, SettingsStore.Json)!.AsObject();
        foreach (var name in new[] { nameof(PlaketteSettings.SecretNames), nameof(PlaketteSettings.ProxyUser), nameof(PlaketteSettings.ApproverKeys),
                     nameof(PlaketteSettings.SnmpCommunity),
                     nameof(PlaketteSettings.Guides), nameof(PlaketteSettings.MainWindow), nameof(PlaketteSettings.Panels), nameof(PlaketteSettings.RecentFiles),
                     nameof(PlaketteSettings.RecentFolders), nameof(PlaketteSettings.ServerUrl) })
            node.Remove(name);
        if (node[nameof(PlaketteSettings.Production)] is JsonObject production)
            foreach (var key in production.Select(p => p.Key).Where(k => k.Equals("Api", StringComparison.OrdinalIgnoreCase)).ToList())
                production.Remove(key);
        Clean(node);
        return node;
    }

    /// <summary>Sieht der Name nach einem geheimen Wert aus (pass, pwd, secret, token, key, credential)?</summary>
    public static bool IsSecretName(string? name) => name is not null && SecretName().IsMatch(name);

    /// <summary>Sieht der Wert wie eine Anmeldung aus (z. B. eine Verbindungszeichenfolge mit <c>Password=</c>)?</summary>
    public static bool LooksLikeCredential(string? value) => value is not null && CredentialValue().IsMatch(value);

    private static void Clean(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    if (key.Equals("assets", StringComparison.OrdinalIgnoreCase) && value is JsonArray assets)
                    {
                        foreach (var asset in assets.OfType<JsonObject>()) StripAsset(asset);
                        continue;
                    }
                    if (key.Equals("protection", StringComparison.OrdinalIgnoreCase) && value is JsonObject protection)
                    {
                        // Nie Salz, Prüfwert oder Verfahren – nur, dass es einen Schutz gibt
                        obj[key] = new JsonObject { ["enabled"] = true, ["redacted"] = true };
                        _ = protection;
                        continue;
                    }
                    if ((key.Equals("parameters", StringComparison.OrdinalIgnoreCase) || key.Equals("Parameters", StringComparison.Ordinal)) && value is JsonObject parameters)
                    {
                        StripParameters(parameters);
                        continue;
                    }
                    if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    {
                        var text = v.GetValue<string>();
                        // Bilddaten direkt am Objekt bzw. Hintergrund (imageBase64): nur die Größe
                        if (key.Equals("imageBase64", StringComparison.OrdinalIgnoreCase))
                        {
                            obj[key] = Removed;
                            obj[key + "Bytes"] = Base64Length(text);
                            continue;
                        }
                        if ((IsSecretName(key) && !IsReferenceName(key) && text.Length > 0) || LooksLikeCredential(text)) obj[key] = Removed;
                        continue;
                    }
                    if (value is not null) Clean(value);
                }
                break;
            case JsonArray array:
                foreach (var item in array)
                    if (item is not null) Clean(item);
                break;
        }
    }

    private static void StripAsset(JsonObject asset)
    {
        var data = asset.FirstOrDefault(p => p.Key.Equals("data", StringComparison.OrdinalIgnoreCase));
        if (data.Key is null) return;
        long bytes = data.Value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? Base64Length(v.GetValue<string>()) : 0;
        asset.Remove(data.Key);
        asset["bytes"] = bytes;
        asset["redacted"] = true;
    }

    private static void StripParameters(JsonObject parameters)
    {
        int removed = 0;
        foreach (var (key, value) in parameters.ToList())
        {
            bool secretValue = value is JsonValue v && v.GetValueKind() == JsonValueKind.String && LooksLikeCredential(v.GetValue<string>());
            if (IsSecretName(key) || secretValue)
            {
                parameters.Remove(key);
                removed++;
            }
        }
        if (removed > 0) parameters["$redacted"] = removed;
    }

    // Namen, die nur auf einen Eintrag der geschützten Ablage verweisen (kein Geheimnis selbst), z. B. credentialKey
    private static bool IsReferenceName(string key) =>
        key.Equals("credentialKey", StringComparison.OrdinalIgnoreCase) || key.Equals("searchKey", StringComparison.OrdinalIgnoreCase);

    private static long Base64Length(string data)
    {
        var text = data.Trim();
        if (text.Length == 0) return 0;
        int padding = text.EndsWith("==", StringComparison.Ordinal) ? 2 : text.EndsWith('=') ? 1 : 0;
        return Math.Max(0, text.Length / 4 * 3 - padding);
    }

    [GeneratedRegex(@"pass|pwd|secret|token|credential|(^|[^a-z])key|key$|apikey|privatekey", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();

    [GeneratedRegex(@"(^|[;\s])(password|pwd|passwd|pass)\s*=|://[^/\s:@]+:[^/\s@]+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialValue();
}
