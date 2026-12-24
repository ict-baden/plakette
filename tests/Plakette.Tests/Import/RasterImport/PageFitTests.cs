// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Raster;
using Plakette.Core.Model;

namespace Plakette.Tests.Import.RasterImport;

/// <summary>Rechnen und Lesen der Einstellungen beim Einpassen einer Seite aufs Etikett (<see cref="PageFit"/>, <see cref="PageFitOptions"/>).</summary>
public sealed class PageFitTests
{
    private static readonly CultureInfo s_german = CultureInfo.GetCultureInfo("de-DE");

    private static ImportOptions Options(params (string Key, string Value)[] settings) =>
        new() { Settings = settings.ToDictionary(s => s.Key, s => s.Value) };

    private static PagePlacement Place(double width, double height, PageFitOptions options, int dpi = 203) =>
        PageFit.Place(options, 210, 297, new PageArea(5, 7, width, height), dpi);

    [Theory]
    // Passt: Originalgröße, auch ohne freien Rand und bis 1 mm darüber
    [InlineData(60, 40, 100, 0)]
    [InlineData(100, 150, 100, 0)]
    [InlineData(100.8, 150.6, 100, 0)]
    // Quer: gedreht statt verkleinert
    [InlineData(150, 100, 100, 1)]
    // Zu groß: auf 96 × 146 mm verkleinert
    [InlineData(102, 150, 94, 0)]
    [InlineData(192, 126, 76, 1)]
    // Quadratisch: gedreht wäre es nicht größer
    [InlineData(192, 192, 50, 0)]
    public void Verkleinert_wird_nur_was_nicht_passt(double width, double height, int percent, int turns)
    {
        var place = Place(width, height, new PageFitOptions { WidthMm = 100, HeightMm = 150 });
        Assert.Equal((percent, turns), (place.Percent, place.QuarterTurns));
        Assert.Equal((100.0, 150.0), (place.LabelWidthMm, place.LabelHeightMm));
        // Mittig und ganz auf dem Etikett, das Seitenverhältnis des Ausschnitts bleibt
        Assert.True(place.X >= 0 && place.Y >= 0 && place.X + place.Width <= 100.01 && place.Y + place.Height <= 150.01, place.ToString());
        Assert.Equal(100 - place.Width, 2 * place.X, 0.02);
        double aspect = turns == 1 ? place.Area.Height / place.Area.Width : place.Area.Width / place.Area.Height;
        Assert.Equal(place.Width / place.Height, aspect, 0.002);
        // Ganze Druckpunkte: Ausschnitt und Bild haben im Druck gleich viele Punkte
        Assert.Equal(Math.Round(place.Width * 8), place.Width * 8, 0.1);
    }

    [Fact]
    public void Ueberstand_wird_mittig_beschnitten_und_genannt()
    {
        var place = Place(100.8, 150.6, new PageFitOptions { WidthMm = 100, HeightMm = 150 });
        Assert.Equal(0.8, place.TrimmedMm, 0.001);
        Assert.Equal((5.4, 100.0), (Math.Round(place.Area.X, 2), Math.Round(place.Area.Width, 2)));
        Assert.Equal(0, Place(100, 150, new PageFitOptions { WidthMm = 100, HeightMm = 150 }).TrimmedMm);
    }

    [Fact]
    public void Rand_gilt_nur_automatisch_beim_Verkleinern_sonst_immer()
    {
        // Vorgegeben: 100 × 150 passt mit 5 mm Rand nicht mehr in Originalgröße
        var place = Place(100, 150, new PageFitOptions { WidthMm = 100, HeightMm = 150, MarginMm = 5 });
        Assert.Equal(90, place.Percent);
        Assert.InRange(place.X, 4.9, 5.1);
        // Kleine Etiketten: 5 % statt 2 mm
        Assert.InRange(Place(80, 40, new PageFitOptions { WidthMm = 20, HeightMm = 10 }).Y, 0.45, 0.6);
    }

    [Fact]
    public void Ohne_Groesse_bekommt_das_Etikett_die_Masse_des_Ausschnitts()
    {
        var place = Place(80, 50, new PageFitOptions());
        Assert.Equal((80.0, 50.0, 100, 0), (place.LabelWidthMm, place.LabelHeightMm, place.Percent, place.QuarterTurns));
        var turned = Place(80, 50, new PageFitOptions { QuarterTurns = 1 });
        Assert.Equal((50.0, 80.0, 1), (turned.LabelWidthMm, turned.LabelHeightMm, turned.QuarterTurns));
        // Kleiner als das kleinste Etikett
        Assert.Equal((LabelSetup.MinWidthMm, LabelSetup.MinHeightMm), (Place(2, 2, new PageFitOptions()).LabelWidthMm, Place(2, 2, new PageFitOptions()).LabelHeightMm));
        // Größer als das größte Etikett: verkleinert
        var huge = PageFit.Place(new PageFitOptions { QuarterTurns = 0 }, 900, 900, new PageArea(0, 0, 800, 800), 203);
        Assert.Equal((LabelSetup.MaxWidthMm, 50), (huge.LabelWidthMm, huge.Percent));
    }

    [Fact]
    public void Einstellungen_werden_gelesen_und_wieder_geschrieben()
    {
        Assert.Null(PageFitOptions.From(Options(("dpi", "300")), s_german));
        var size = PageFitOptions.From(Options(("fit", "100x150")), s_german)!;
        Assert.Equal((100.0, 150.0, PageCropMode.Content, null, null), (size.WidthMm, size.HeightMm, size.Crop, size.QuarterTurns, size.MarginMm));
        var all = PageFitOptions.From(Options(("fit", " 100,5 X 150.25 "), ("crop", "10.5, 20, 30, 40"), ("rotate", "270"), ("margin", "1,5")), s_german)!;
        Assert.Equal((100.5, 150.25, PageCropMode.Area, 3, 1.5), (all.WidthMm, all.HeightMm, all.Crop, all.QuarterTurns, all.MarginMm));
        Assert.Equal(new PageArea(10.5, 20, 30, 40), all.Area);
        Assert.Equal(new PageArea(10.5, 20, 30, 40), PageFitOptions.From(Options(("crop", "10,5;20;30;40")), s_german)!.Area);
        Assert.Equal(PageCropMode.Page, PageFitOptions.From(Options(("fit", "62"), ("crop", "Seite")), s_german)!.Crop);
        Assert.Null(PageFitOptions.From(Options(("fit", "62")), s_german)!.HeightMm);
        // Nur drehen: die ganze Seite
        Assert.Equal((PageCropMode.Page, 1), (PageFitOptions.From(Options(("rotate", "90")), s_german)!.Crop, PageFitOptions.From(Options(("rotate", "90")), s_german)!.QuarterTurns));
        foreach (var options in new[] { size, all, new PageFitOptions { WidthMm = 62, Crop = PageCropMode.Page, QuarterTurns = 0 } })
            Assert.Equal(options, PageFitOptions.From(new ImportOptions { Settings = options.ToSettings() }, s_german));
    }

    [Theory]
    [InlineData("fit", "gross")]
    [InlineData("fit", "100x")]
    [InlineData("fit", "x150")]
    [InlineData("fit", "100x150x2")]
    [InlineData("fit", "4x150")]
    [InlineData("fit", "401x150")]
    [InlineData("fit", "100x1001")]
    [InlineData("fit", "-100x150")]
    [InlineData("fit", "1e2x150")]
    [InlineData("crop", "10,20,30")]
    [InlineData("crop", "10,20,0,40")]
    [InlineData("crop", "-1,20,30,40")]
    [InlineData("crop", "links")]
    [InlineData("rotate", "45")]
    [InlineData("rotate", "360")]
    [InlineData("margin", "2")]
    public void Ungueltige_Werte_sind_ein_uebersetzter_Fehler(string key, string value)
    {
        var ex = Assert.Throws<LabelImportException>(() => PageFitOptions.From(Options((key, value)), s_german));
        Assert.DoesNotContain("{", ex.Message, StringComparison.Ordinal);
        if (key != "margin") Assert.Contains("„" + value + "“", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("51")]
    [InlineData("49.8")]
    public void Ungueltiger_Rand(string margin) =>
        Assert.Throws<LabelImportException>(() => PageFitOptions.From(Options(("fit", "100x150"), ("margin", margin)), s_german));
}
