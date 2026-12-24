// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Tests.TestSupport;
using SkiaSharp;

namespace Plakette.Tests.Printing;

/// <summary>
/// Bilder mit relativem Pfad beim Druck: Die Kopien des Etiketts für den Auftrag (ein Etikett der Datei, Einstellungen nur für
/// diesen Auftrag) kennen den Ordner der Datei weiter.
/// </summary>
public sealed class LabelPictureFolderTests
{
    /// <summary>Datei mit zwei Etiketten, beide mit dem Bild „logo.png“ neben der Datei.</summary>
    internal static LabelDocument WithPictures(TempFolder dir)
    {
        using (var bitmap = new SKBitmap(16, 16))
        {
            bitmap.Erase(SKColors.Black);
            using var stream = File.Create(dir.File("logo.png"));
            bitmap.Encode(stream, SKEncodedImageFormat.Png, 100);
        }
        var document = new LabelDocument { Labels = [] };
        foreach (var name in new[] { "eins", "zwei" })
        {
            var label = new LabelDefinition { Id = name, Name = name, Setup = { WidthMm = 40, HeightMm = 20 } };
            label.MainPage.Items.Add(new ImageItem { Id = "bild", Path = "logo.png", X = 2, Y = 2, WidthMm = 10, HeightMm = 10 });
            document.Labels.Add(label);
        }
        string path = dir.File("bilder.plakette");
        LabelFile.Save(document, path);
        return LabelFile.Load(path);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task Relatives_Bild_wird_mit_jedem_Etikett_der_Datei_gedruckt(int index, bool overrides)
    {
        using var dir = new TempFolder();
        var document = JobPreparation.ApplyOverrides(JobPreparation.ForLabel(WithPictures(dir), index), overrides ? new PrinterOverrides { Darkness = 10 } : null);

        var result = await new PrintService(SystemClock.Instance).PrintAsync(
            new PrintJob(document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>()),
            new PrinterDefinition("d", "Datei", PrinterKind.File, dir.File("aus.zpl")), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Contains("^GF", File.ReadAllText(dir.File("aus.zpl")), StringComparison.Ordinal);
    }
}
