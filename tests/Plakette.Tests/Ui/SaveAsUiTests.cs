// SPDX-License-Identifier: MIT
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Export;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Export;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// 1.5: „Speichern unter“ mit mehreren Dateitypen – <c>.plakette</c> speichert, alle anderen Typen exportieren (Pfad, Titel
/// und „geändert“ bleiben, ein Hinweis sagt, was fehlt).
/// </summary>
[Collection(GlobalModulesCollection.Name)]
public sealed class SaveAsUiTests
{
    private static readonly ILabelExporter[] Exporters = [new PngExporter(), new PdfExporter(), new SvgExporter()];

    private static LabelDocument Label(PrinterLanguage? language = null)
    {
        var doc = new LabelDocument { Setup = { WidthMm = 40, HeightMm = 20 } };
        if (language is { } bound) doc.Setup.Printer = new PrinterBinding { Language = bound };
        doc.Variables.Add(new PromptVariable { Name = "Kunde", DefaultValue = "Muster" });
        doc.Items.Add(new TextItem { Id = "t", Name = "Zeile", Content = "{Kunde}", X = 2, Y = 2, FontHeightMm = 3 });
        return doc;
    }

    // ================= Dateitypen =================

    [Fact]
    public void Dateitypen_eines_ZPL_Etiketts_mit_dem_offenen_Format_zuerst()
    {
        var types = SaveAsTypes.For(Label(), Exporters);
        Assert.Equal([SaveAsKind.Label, SaveAsKind.ZplTemplate, SaveAsKind.PrintData, SaveAsKind.Export, SaveAsKind.Export, SaveAsKind.Export], types.Select(t => t.Kind));
        Assert.Equal("Plakette – offenes JSON-Format (*.plakette)", types[0].Name);
        Assert.Equal("ZPL-Vorlage mit Feldern (*.zpl)", types[1].Name);
        Assert.Equal("Druckdaten ZPL (*.zpl)", types[2].Name);
        Assert.Equal(["PDF-Dokument (*.pdf)", "SVG-Grafik (*.svg)", "PNG-Bild (*.png)"], types.Skip(3).Select(t => t.Name));
        Assert.Equal(["pdf", "svg", "png"], types.Skip(3).Select(t => t.Exporter!.Id));
        Assert.Equal(["*.plakette"], types[0].PickerType.Patterns!);
        Assert.False(types[0].IsExport);
        Assert.All(types.Skip(1), t => Assert.True(t.IsExport));
    }

    [Fact]
    public void Andere_Druckersprache_ohne_Vorlage_Raster_ohne_Druckdaten()
    {
        var epl = SaveAsTypes.For(Label(PrinterLanguage.Epl2), Exporters);
        Assert.DoesNotContain(epl, t => t.Kind == SaveAsKind.ZplTemplate);
        var data = Assert.Single(epl, t => t.Kind == SaveAsKind.PrintData);
        Assert.Equal([".epl"], data.Extensions);
        Assert.Equal(PrinterLanguage.Epl2, data.Language);

        var raster = SaveAsTypes.For(Label(PrinterLanguage.Raster), Exporters);
        Assert.DoesNotContain(raster, t => t.Kind is SaveAsKind.ZplTemplate or SaveAsKind.PrintData);
    }

    [Theory]
    [InlineData("a.plakette", "Druckdaten ZPL (*.zpl)", "Label", null)]
    [InlineData("a.zpl", "ZPL-Vorlage mit Feldern (*.zpl)", "ZplTemplate", null)]
    [InlineData("a.zpl", "Druckdaten ZPL (*.zpl)", "PrintData", null)]
    [InlineData("a.zpl", null, "PrintData", null)]
    [InlineData("a.pdf", "ZPL-Vorlage mit Feldern (*.zpl)", "Export", "pdf")]
    [InlineData("a.PNG", null, "Export", "png")]
    [InlineData("a", "SVG-Grafik (*.svg)", "Export", "svg")]
    [InlineData("a.txt", "PDF-Dokument (*.pdf)", "Export", "pdf")]
    [InlineData("a", null, "Label", null)]
    public void Dateityp_zum_gewaehlten_Pfad(string path, string? selected, string kind, string? exporter)
    {
        var type = SaveAsTypes.Resolve(SaveAsTypes.For(Label(), Exporters), path, selected);
        Assert.Equal(kind, type.Kind.ToString());
        Assert.Equal(exporter, type.Exporter?.Id);
    }

    [Fact]
    public void Ohne_Endung_kommt_die_des_Typs_dazu()
    {
        var types = SaveAsTypes.For(Label(), Exporters);
        Assert.Equal("a.svg", SaveAsTypes.WithExtension("a", types.Single(t => t.Exporter?.Id == "svg")));
        Assert.Equal("a.zpl", SaveAsTypes.WithExtension("a", types.Single(t => t.Kind == SaveAsKind.ZplTemplate)));
        Assert.Equal("b.txt", SaveAsTypes.WithExtension("b.txt", types[0]));
    }

    // ================= Speichern und Exportieren =================

    private static void WithDesigner(LabelDocument document, string? path, Func<AppState, MainWindow, DesignerPage, Task> test)
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            if (path is not null)
            {
                LabelFile.Save(document, path);
                Assert.True(state.OpenFile(path));
            }
            else state.ReplaceDocument(document, edited: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                await test(state, window, (DesignerPage)window.PageFor("designer"));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Export_als_PDF_SVG_PNG_Druckdaten_und_Vorlage_aendert_Pfad_Titel_und_Zustand_nicht()
    {
        using var temp = new TempFolder();
        var labelPath = temp.File("kunde.plakette");
        WithDesigner(Label(), labelPath, async (state, window, page) =>
        {
            state.MarkEdited();
            string title = window.Title!;
            var types = SaveAsTypes.For(state.Document, Exporters);
            foreach (var (type, file) in new[]
            {
                (types.Single(t => t.Kind == SaveAsKind.ZplTemplate), "vorlage.zpl"),
                (types.Single(t => t.Kind == SaveAsKind.PrintData), "druck.zpl"),
                (types.Single(t => t.Exporter?.Id == "pdf"), "bild.pdf"),
                (types.Single(t => t.Exporter?.Id == "svg"), "bild.svg"),
                (types.Single(t => t.Exporter?.Id == "png"), "bild.png"),
            })
            {
                var target = temp.File(file);
                Assert.True(await page.SaveAsToAsync(target, type, _ => Task.FromResult(true)), file);
                Assert.True(File.Exists(target), file);
                Assert.Equal(Path.GetFullPath(labelPath), state.DocumentPath);
                Assert.True(state.IsDirty);
                Assert.Equal(title, window.Title);
                Assert.EndsWith(ExportStrings.Export_SaveAs_KeepWorking, window.InfoText.Text, StringComparison.Ordinal);
            }

            string template = Encoding.UTF8.GetString(File.ReadAllBytes(temp.File("vorlage.zpl")));
            Assert.Contains("^FX plakette-template 1^FS", template, StringComparison.Ordinal);
            Assert.Contains("^FX FN1 = Kunde^FS", template, StringComparison.Ordinal);
            Assert.Contains("^DFR:", template, StringComparison.Ordinal);
            string data = Encoding.UTF8.GetString(File.ReadAllBytes(temp.File("druck.zpl")));
            Assert.Contains("^FDMuster^FS", data, StringComparison.Ordinal);
            Assert.DoesNotContain("^DF", data, StringComparison.Ordinal);
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(temp.File("bild.pdf")), 0, 4), StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// 1.7: Mit den Modulen des Programms liest der Bildimport .png – „Speichern unter“ lehnte das Bild deshalb als
    /// Etikettdatei ab. Druckdaten kommen weiterhin nie in eine Bilddatei.
    /// </summary>
    [Fact]
    public void PNG_auch_mit_den_eingebauten_Importern()
    {
        using var temp = new TempFolder();
        var previous = PlaketteModules.Current;
        PlaketteModules.Use(AppModules.Catalog());
        try
        {
            WithDesigner(Label(), null, async (state, window, page) =>
            {
                var types = SaveAsTypes.For(state.Document, Exporters);
                foreach (var id in new[] { "png", "pdf", "svg" })
                {
                    var target = temp.File("bild." + id);
                    Assert.True(await page.SaveAsToAsync(target, types.Single(t => t.Exporter?.Id == id)), id);
                    Assert.True(File.Exists(target), id);
                }
                var data = types.Single(t => t.Kind == SaveAsKind.PrintData);
                Assert.False(await page.SaveAsToAsync(temp.File("druck.png"), data));
                Assert.False(File.Exists(temp.File("druck.png")));
                Assert.False(await page.SaveAsToAsync(temp.File("x.plakette"), types.Single(t => t.Exporter?.Id == "png")));
            });
        }
        finally
        {
            PlaketteModules.Use(previous);
        }
    }

    [Fact]
    public void Plakette_speichert_das_Etikett_unter_dem_neuen_Pfad()
    {
        using var temp = new TempFolder();
        WithDesigner(Label(), null, async (state, window, page) =>
        {
            state.MarkEdited();
            var target = temp.File("neu.plakette");
            Assert.True(await page.SaveAsToAsync(target, SaveAsTypes.For(state.Document, Exporters)[0]));
            Assert.Equal(Path.GetFullPath(target), state.DocumentPath);
            Assert.False(state.IsDirty);
            Assert.Equal("Kunde", Assert.Single(LabelFile.Load(target).Variables).Name);
        });
    }

    [Fact]
    public void Vorlage_mit_Hinweisen_fragt_vorher_und_schreibt_ohne_Zustimmung_nichts()
    {
        using var temp = new TempFolder();
        var doc = Label();
        doc.Variables.Add(new CounterVariable { Name = "Lfd", Start = 1, Digits = 3 });
        doc.Items.Add(new TextItem { Id = "z", Name = "Nummer", Content = "Nr. {Lfd}", X = 2, Y = 10, FontHeightMm = 3 });
        WithDesigner(doc, null, async (state, window, page) =>
        {
            var type = SaveAsTypes.For(state.Document, Exporters).Single(t => t.Kind == SaveAsKind.ZplTemplate);
            string? asked = null;
            var target = temp.File("vorlage.zpl");
            Assert.False(await page.SaveAsToAsync(target, type, text => { asked = text; return Task.FromResult(false); }));
            Assert.False(File.Exists(target));
            Assert.NotNull(asked);
            Assert.Contains(string.Format(ExportStrings.Export_Template_NoteCalculated, "Lfd"), asked, StringComparison.Ordinal);
            Assert.Contains("FN11 Nummer", asked, StringComparison.Ordinal);

            Assert.True(await page.SaveAsToAsync(target, type, _ => Task.FromResult(true)));
            Assert.True(File.Exists(target));
            Assert.StartsWith(string.Format(ExportStrings.Export_Template_Saved, 2, target), window.InfoText.Text, StringComparison.Ordinal);
            Assert.Null(state.DocumentPath);
        });
    }

    [Fact]
    public void Nie_ein_Export_in_eine_Etikettdatei()
    {
        using var temp = new TempFolder();
        WithDesigner(Label(), null, async (state, window, page) =>
        {
            var target = temp.File("x.plakette");
            var pdf = SaveAsTypes.For(state.Document, Exporters).Single(t => t.Exporter?.Id == "pdf");
            Assert.False(await page.SaveAsToAsync(target, pdf));
            Assert.False(File.Exists(target));
        });
    }

    [Fact]
    public void Exportmenue_und_Befehlspalette_bieten_Speichern_unter()
    {
        WithDesigner(Label(), null, (state, window, page) =>
        {
            var button = page.FindControl<DropDownButton>("ExportButton")!;
            var first = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().First();
            Assert.Equal(Strings.App_Command_SaveAs + " …", first.Header);
            Assert.NotNull(first.InputGesture);
            Assert.Contains(page.PaletteCommands(), c => c.Name == Strings.App_Command_SaveAs + " …" && c.Gesture.EndsWith("Shift+S", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }
}
