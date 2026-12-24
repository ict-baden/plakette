// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Automation;
using Plakette.Core.Import.Raster;
using Plakette.Core.Resources;
using Plakette.Tests.Ai;
using Plakette.Tests.Security;

namespace Plakette.Tests.Import.RasterImport;

/// <summary>
/// Spezifikation §7 C18c: MCP <c>label_import</c> liest Brother-Rasterdaten und Bilder über den Test-Katalog wie die App
/// (<see cref="AppModules.Catalog"/>), mit Bericht; eine falsche Erwartung an das Format wird abgelehnt.
/// </summary>
[Collection(PathGuardCollection.Name)]
public sealed class RasterImportMcpTests
{
    [Fact]
    public async Task Label_import_liest_Rasterdaten_und_Bilder_mit_Bericht()
    {
        await using var host = await McpTestHost.StartAsync();
        var bin = Path.Combine(host.Output, "band.bin");
        var png = Path.Combine(host.Output, "logo.png");
        File.WriteAllBytes(bin, BrotherRasterImportTests.PtJob(0x40));
        File.WriteAllBytes(png, ImageFileImportTests.Png(60, 30, 300));

        var raster = await host.OkAsync("label_import", new { path = bin });
        Assert.Equal(BrotherRasterImporter.ImporterId, (string?)raster["importer"]);
        var report = raster["report"]!.AsArray();
        Assert.Contains(report, e => (string?)e!["code"] == "image");
        Assert.All(report, e => Assert.False(string.IsNullOrWhiteSpace((string?)e!["content"])));

        var image = await host.OkAsync("label_import", new { path = png, format = "auto" });
        Assert.Equal(ImageFileImporter.ImporterId, (string?)image["importer"]);
        Assert.Contains(image["report"]!.AsArray(), e => (string?)e!["code"] == "dpi.file");

        // Erwartet ZPL, gelesen als Rasterdaten: abgelehnt
        var wrong = await host.FailAsync("label_import", new { path = bin, format = "zpl" });
        Assert.Equal(AutomationCodes.Argument, (string?)wrong["code"]);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, AiStrings.Ai_Import_WrongFormat, "band.bin", "zpl"), (string?)wrong["message"]);
    }

    [Fact]
    public async Task Label_import_bringt_ein_PDF_auf_die_Etikettengroesse()
    {
        await using var host = await McpTestHost.StartAsync();
        var pdf = Path.Combine(host.Output, "paket.pdf");
        File.WriteAllBytes(pdf, ShippingSheet.A4(20, 30, sideways: true));

        var fitted = await host.OkAsync("label_import", new { path = pdf, fit = "104x160" });
        var codes = fitted["report"]!.AsArray().Select(e => (string?)e!["code"]).ToList();
        Assert.Contains("fit", codes);
        Assert.Contains("fit.turned", codes);
        var setup = (await host.OkAsync("label_get", new { document = (string?)fitted["document"], view = "setup" })).ToJsonString();
        Assert.Contains("\"widthMm\":104", setup, StringComparison.Ordinal);
        Assert.Contains("\"heightMm\":160", setup, StringComparison.Ordinal);

        var part = await host.OkAsync("label_import", new { path = pdf, fit = "80x60", crop = "20,30,50,40", rotate = "0", margin = 5 });
        Assert.DoesNotContain(part["report"]!.AsArray(), e => (string?)e!["code"] is "fit.turned" or "fit.small");

        // Falsche Werte und andere Formate: ein Fehler, nie ein Import ohne Wirkung der Angabe
        Assert.Equal(AutomationCodes.ImportFailed, (string?)(await host.FailAsync("label_import", new { path = pdf, fit = "riesig" }))["code"]);
        Assert.Equal(AutomationCodes.Argument, (string?)(await host.FailAsync("label_import", new { path = pdf, fit = "100x150", rotate = "45" }))["code"]);
        var zpl = Path.Combine(host.Output, "alt.zpl");
        File.WriteAllText(zpl, "^XA^FO10,10^A0N,30,30^FDTest^FS^XZ");
        Assert.Equal(AutomationCodes.ImportFailed, (string?)(await host.FailAsync("label_import", new { path = zpl, crop = "auto" }))["code"]);
    }
}
