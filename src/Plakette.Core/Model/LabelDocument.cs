// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Serialization;
using Plakette.Core.Data;

namespace Plakette.Core.Model;

/// <summary>
/// Eine Datei <c>.plakette</c> (siehe <see cref="Format.LabelFile"/>): ein Behälter mit einem oder mehreren Etiketten
/// (<see cref="Labels"/>) und später Formularen (<see cref="Forms"/>), wie eine Solution. Einfache, veränderliche Klasse;
/// Rückgängig arbeitet mit JSON-Schnappschüssen.
/// </summary>
/// <remarks>
/// Für Code aus Plakette 0.1 zeigen <see cref="Setup"/>, <see cref="Variables"/>, <see cref="Items"/> und
/// <see cref="Description"/> auf das erste Etikett und dessen Hauptseite (<see cref="LabelDefinition.MainPage"/>). Sie werden
/// nicht gespeichert; gespeichert werden <see cref="Labels"/> und <see cref="Forms"/>.
/// </remarks>
public sealed class LabelDocument
{
    /// <summary>
    /// Höchste Formatversion, die diese Plakette liest (Spezifikation 0.3 §5.1). Geschrieben wird die kleinste nötige Version
    /// (<see cref="Format.LabelFile.RequiredVersion"/>, Entscheidung E1): 3 nur, wenn ein Etikett eine Druckersprache aus 0.3
    /// bindet, sonst <see cref="BaseFormatVersion"/>.
    /// </summary>
    public const int CurrentFormatVersion = 3;

    /// <summary>Die Formatversion jeder Datei ohne Bindung an eine Druckersprache aus 0.3 (lesbar für Plakette 0.2).</summary>
    public const int BaseFormatVersion = 2;

    /// <summary>
    /// Formatversion der Datei (gelesen bzw. nach dem Normalisieren die nötige). Beim Schreiben gilt immer
    /// <see cref="Format.LabelFile.RequiredVersion"/>.
    /// </summary>
    [JsonConverter(typeof(Format.FormatVersionConverter))]
    public int FormatVersion { get; set; } = BaseFormatVersion;

    /// <summary>Die Etiketten der Datei (mindestens eines); das erste ist das, das Plakette öffnet und druckt.</summary>
    public List<LabelDefinition> Labels { get; set; } = [new LabelDefinition()];

    /// <summary>Formulare (B16); bis dahin Hüllen, deren Inhalt erhalten bleibt.</summary>
    public List<FormDefinition> Forms { get; set; } = [];

    /// <summary>Kennung des Formulars, das beim Öffnen ausgeführt wird; null = keins.</summary>
    public string? StartFormId { get; set; }

    /// <summary>Variablen der Formulare (Solution-Variablen), getrennt von denen der Etiketten.</summary>
    public List<Variable> SolutionVariables { get; set; } = [];

    /// <summary>Eingebettete Dateien (Bilder), auf die Objekte über eine Kennung verweisen; gleiche Daten nur einmal (<see cref="LabelAssets"/>).</summary>
    public List<LabelAsset> Assets { get; set; } = [];

    /// <summary>B14: Kennwortschutz gegen Bearbeiten; null = ungeschützt.</summary>
    public DocumentProtection? Protection { get; set; }

    /// <summary>Unbekannte Felder (z. B. aus einer neueren Plakette); bleiben beim Speichern erhalten.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Dasselbe Dokument (geteilte Etiketten und Formulare) mit anderen eingebetteten Dateien.</summary>
    internal LabelDocument WithAssets(List<LabelAsset> assets)
    {
        var copy = (LabelDocument)MemberwiseClone();
        copy.Assets = assets;
        return copy;
    }

    /// <summary>Das erste Etikett; fehlt es, wird eines angelegt.</summary>
    [JsonIgnore]
    public LabelDefinition PrimaryLabel
    {
        get
        {
            Labels ??= [];
            foreach (var label in Labels)
                if (label is not null) return label;
            var created = new LabelDefinition();
            Labels.Add(created);
            return created;
        }
    }

    /// <summary>Einrichtung des ersten Etiketts (Plakette 0.1).</summary>
    [JsonIgnore]
    public LabelSetup Setup
    {
        get => PrimaryLabel.Setup;
        set => PrimaryLabel.Setup = value;
    }

    /// <summary>Variablen des ersten Etiketts (Plakette 0.1).</summary>
    [JsonIgnore]
    public List<Variable> Variables
    {
        get => PrimaryLabel.Variables;
        set => PrimaryLabel.Variables = value;
    }

    /// <summary>Objekte der Hauptseite des ersten Etiketts in Zeichenreihenfolge (Plakette 0.1; die Ebenen stehen in <see cref="LabelItem.LayerId"/>).</summary>
    [JsonIgnore]
    public List<LabelItem> Items
    {
        get => PrimaryLabel.MainPage.Items;
        set => PrimaryLabel.MainPage.Items = value;
    }

    /// <summary>Beschreibung des ersten Etiketts (Plakette 0.1).</summary>
    [JsonIgnore]
    public string Description
    {
        get => PrimaryLabel.Description;
        set => PrimaryLabel.Description = value;
    }
}
