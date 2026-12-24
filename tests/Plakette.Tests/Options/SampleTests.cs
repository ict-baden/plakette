// SPDX-License-Identifier: MIT
using Plakette.Core.Catalog;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.UI.Options;

namespace Plakette.Tests.Options;

/// <summary>
/// Die mitgelieferten Beispiele bestehen die eigene Etikett-Prüfung – mit ihren Vorgaben und mit Eingaben, die so lang sind
/// wie erlaubt. Wer ein Beispiel als Vorlage nimmt, bekommt keine abgeschnittenen Texte und keine unlesbaren Barcodes.
/// </summary>
public sealed class SampleTests
{
    private static readonly IClock Clock = new FixedClock(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.FromHours(1)));

    public static TheoryData<string> SampleIds()
    {
        var data = new TheoryData<string>();
        foreach (var sample in Samples.All) data.Add(sample.Id);
        return data;
    }

    private static string Findings(LabelDocument document, IReadOnlyDictionary<string, string>? values = null) =>
        string.Join(Environment.NewLine, LabelCheck.Run(document, new LabelCheckOptions { Clock = Clock, PromptValues = values }, CancellationToken.None)
            .Select(i => i.Code + ": " + i.Message));

    [Theory]
    [MemberData(nameof(SampleIds))]
    public void Beispiel_besteht_die_Etikett_Pruefung(string id) => Assert.Equal("", Findings(Samples.Load(Samples.Find(id)!)));

    [Theory]
    [MemberData(nameof(SampleIds))]
    public void Beispiel_besteht_sie_auch_mit_den_laengsten_Eingaben(string id)
    {
        var document = Samples.Load(Samples.Find(id)!);
        var values = new Dictionary<string, string>();
        foreach (var prompt in document.Variables.OfType<PromptVariable>())
        {
            // Auswahllisten und Nummern mit fester Länge (EAN, GTIN) behalten ihre Vorgabe
            if (prompt.MaxLength is not { } length || prompt.DefaultValue.Length is 0 || prompt.DefaultValue.Length >= length || prompt.Choices.Count > 0) continue;
            values[prompt.Name] = Longest(prompt.DefaultValue, length);
        }
        Assert.Equal("", Findings(document, values));
    }

    /// <summary>Die Vorgabe so oft hintereinander, bis <paramref name="length"/> Zeichen erreicht sind („A-12-03A-12“).</summary>
    private static string Longest(string value, int length) =>
        string.Concat(Enumerable.Repeat(value, length / value.Length + 1))[..length].TrimEnd().PadRight(length, 'x');
}
