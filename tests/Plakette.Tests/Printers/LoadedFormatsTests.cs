// SPDX-License-Identifier: MIT
using Plakette.Core.Catalog;
using Plakette.Core.Devices;
using Plakette.Core.Model;
using Plakette.Core.Printing;

namespace Plakette.Tests.Printers;

/// <summary>
/// Eingelegte Rolle und Formate (<see cref="LoadedFormats"/>): aus einem gewählten Format wird die eingelegte Rolle des
/// Druckers, und zur gemerkten Rolle findet sich das vorausgewählte Format eines neuen Etiketts wieder – Band, Brother-QL-Rolle,
/// Katalogformat und ein Format nur aus den Maßen. Ohne Rolle keine Vorauswahl.
/// </summary>
public sealed class LoadedFormatsTests
{
    private static PrinterDefinition Printer(PrinterLanguage language, string? profile, LoadedMedia? media) =>
        new("p1", "Test", PrinterKind.File, @"C:\x.prn") { Language = language, ProfileId = profile, LoadedMedia = media };

    [Theory]
    [InlineData("brother-pt", "tape-24")]
    [InlineData("brother-ql", "ql-62")]
    [InlineData("brother-ql", "ql-62x29")]
    [InlineData("zpl", "plakette.roll.100x50")]
    [InlineData("zpl", "plakette.continuous.100")]
    [InlineData("office", "plakette.a4.3x8")]
    public void Gewaehltes_Format_kommt_als_eingelegte_Rolle_zurueck(string familyId, string key)
    {
        var family = PrinterFamilies.Find(familyId)!;
        var formats = PrinterFamilies.Formats(family, StockCatalog.BuiltIn);
        var format = formats.Single(f => f.Key == key);
        var media = LoadedFormats.ToMedia(format, PrintMethod.ThermalTransfer);
        Assert.Equal(LoadedMediaSource.User, media.Source);
        Assert.Equal(PrintMethod.ThermalTransfer, media.Method);
        Assert.NotNull(media.WidthMm);
        Assert.Same(format, LoadedFormats.Match(family, formats, media));
        // Auch über den Drucker (wie Startseite und einfache Ansicht)
        var printer = Printer(family.LabelLanguage, family.DefaultProfile.Id, media);
        Assert.Equal(key, LoadedFormats.For(printer, StockCatalog.BuiltIn)?.Key);
    }

    [Fact]
    public void Band_vom_Drucker_gemeldet_passt_zum_Band_der_Tabelle()
    {
        // Brother P-touch meldet über ESC i S die Bandbreite, ohne Namen eines Formats
        var media = new LoadedMedia { WidthMm = 12, Media = MediaType.Continuous, Name = "TZe, laminiert", Source = LoadedMediaSource.Printer };
        var printer = Printer(PrinterLanguage.BrotherPt, "brother-pt-p710bt", media);
        Assert.Equal("tape-12", LoadedFormats.For(printer, [])?.Key);
    }

    [Fact]
    public void Masse_ohne_Katalogformat_ergeben_ein_eigenes_Format()
    {
        var media = new LoadedMedia { WidthMm = 63, LengthMm = 29, Media = MediaType.Gap };
        var format = LoadedFormats.For(Printer(PrinterLanguage.Zpl, null, media), StockCatalog.BuiltIn)!;
        Assert.Equal(LoadedFormats.LoadedKey, format.Key);
        Assert.Equal((63.0, 29.0, MediaType.Gap, LengthAxis.None), (format.WidthMm, format.HeightMm, format.Media, format.Length));
        Assert.Equal("63 × 29 mm", format.Name);
        // Rückweg: wieder die Maße, ohne Namen
        var back = LoadedFormats.ToMedia(format);
        Assert.Equal((63.0, 29.0, MediaType.Gap, (string?)null), (back.WidthMm, back.LengthMm, back.Media, back.Name));

        // 57 × 32 mm steht im Katalog mit Lücke; eine Rolle mit Schwarzmarke bekommt ihr eigenes Format, ohne Art das des Katalogs
        var mark = LoadedFormats.For(Printer(PrinterLanguage.Zpl, null, new LoadedMedia { WidthMm = 57, LengthMm = 32, Media = MediaType.BlackMark }), StockCatalog.BuiltIn)!;
        Assert.Equal((LoadedFormats.LoadedKey, MediaType.BlackMark), (mark.Key, mark.Media));
        Assert.Equal("plakette.roll.57x32", LoadedFormats.For(Printer(PrinterLanguage.Zpl, null, new LoadedMedia { WidthMm = 57, LengthMm = 32 }), StockCatalog.BuiltIn)?.Key);
    }

    [Fact]
    public void Ohne_Rolle_oder_ohne_Masse_keine_Vorauswahl()
    {
        Assert.Null(LoadedFormats.For(Printer(PrinterLanguage.Zpl, null, null), StockCatalog.BuiltIn));
        // ZPL meldet nur Art, Länge und Verfahren – ohne Breite kein Format
        var reported = new LoadedMedia { LengthMm = 50, Media = MediaType.Gap, Method = PrintMethod.DirectThermal, Source = LoadedMediaSource.Printer };
        Assert.Null(LoadedFormats.For(Printer(PrinterLanguage.Zpl, null, reported), StockCatalog.BuiltIn));
        // Band und Brother QL: nur Formate der Tabelle
        Assert.Null(LoadedFormats.For(Printer(PrinterLanguage.BrotherQl, "brotherql-62mm", new LoadedMedia { WidthMm = 80, Media = MediaType.Continuous }), []));
        // Druckergruppen haben keine Rolle
        var group = new PrinterDefinition("g", "Gruppe", PrinterKind.Group, "") { LoadedMedia = new LoadedMedia { WidthMm = 100, LengthMm = 50 } };
        Assert.Null(LoadedFormats.For(group, StockCatalog.BuiltIn));
    }
}
