// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using Plakette.Cli;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Printing;

/// <summary>Hinweis, wenn das Etikett nicht zum eingelegten Material passt oder breiter als der Druckkopf ist.</summary>
public sealed class MediaFitTests
{
    private static PrinterDefinition Printer(LoadedMedia? media = null, PrinterLanguage language = PrinterLanguage.Zpl, string? profile = null) =>
        new("p", "Versand", PrinterKind.File, "aus.zpl") { Language = language, ProfileId = profile, LoadedMedia = media };

    private static LoadedMedia Roll(double? width, double? length, MediaType? kind = MediaType.Gap) =>
        new() { WidthMm = width, LengthMm = length, Media = kind, Name = "Rolle X", Method = PrintMethod.DirectThermal };

    private static LabelDocument Label(double width, double height, Action<LabelSetup>? change = null)
    {
        var document = new LabelDocument { Setup = { WidthMm = width, HeightMm = height } };
        change?.Invoke(document.Setup);
        return document;
    }

    private static string[] Codes(LabelDocument document, PrinterDefinition printer) => MediaFit.Check(document, printer).Select(w => w.Code + " " + w.Path).ToArray();

    [Theory]
    [InlineData(100, 50, null)]
    [InlineData(101, 49, null)]                  // bis 1 mm ist Rundung
    [InlineData(101.6, 50.8, "setup.widthMm")]
    [InlineData(50, 50, "setup.widthMm")]        // auch zu schmal
    [InlineData(100, 30, "setup.heightMm")]
    [InlineData(50, 100, "setup.widthMm")]       // quer angelegt: Plakette dreht beim Druck nicht
    public void Einzeletiketten_nach_Breite_und_Laenge(double width, double height, string? path) =>
        Assert.Equal(path is null ? [] : [MediaFit.MediaCode + " " + path], Codes(Label(width, height), Printer(Roll(100, 50))));

    [Fact]
    public void Endlosmaterial_nur_nach_der_Breite()
    {
        var printer = Printer(Roll(80, null, MediaType.Continuous));
        Assert.Empty(Codes(Label(80, 200, s => s.Media = MediaType.Continuous), printer));
        Assert.Equal([MediaFit.MediaCode + " setup.widthMm"], Codes(Label(58, 200, s => s.Media = MediaType.Continuous), printer));
        Assert.Equal("Das Etikett misst 58 × 200 mm, laut Druckerkarte liegt in „Versand“ aber 80 mm endlos. Bitte das Etikett oder die eingelegten Etiketten auf der Seite Drucker prüfen.",
            Assert.Single(MediaFit.Check(Label(58, 200), printer)).Message);
    }

    [Fact]
    public void Unbekanntes_wird_nicht_geprueft()
    {
        Assert.Empty(Codes(Label(60, 30), Printer()));
        Assert.Empty(Codes(Label(60, 30), Printer(new LoadedMedia { Name = "irgendeine Rolle" })));
        // Nur ein Maß bekannt: nur dieses zählt; die variable Länge richtet sich nach dem Inhalt
        Assert.Empty(Codes(Label(60, 30), Printer(Roll(60, null))));
        Assert.Equal([MediaFit.MediaCode + " setup.heightMm"], Codes(Label(60, 30), Printer(Roll(null, 40))));
        Assert.Empty(Codes(Label(60, 30, s => s.VariableLength = new VariableLengthSettings()), Printer(Roll(60, 40))));
    }

    [Fact]
    public void Mehrere_Etiketten_nebeneinander_zaehlen_als_ganze_Bahn()
    {
        static LabelDocument Two(double width) => Label(width, 30, s => { s.Layout.Columns = 2; s.Layout.HorizontalGapMm = 3; });
        // Die Druckerkarte nennt die Bahn oder ein Etikett
        Assert.Empty(Codes(Two(50), Printer(Roll(103, 30))));
        Assert.Empty(Codes(Two(50), Printer(Roll(50, 30))));
        Assert.Equal([MediaFit.MediaCode + " setup.widthMm"], Codes(Two(50), Printer(Roll(76, 30))));
        // Zwei Etiketten zu 60 mm passen einzeln unter den Kopf (104 mm), zusammen nicht
        Assert.Equal([MediaFit.HeadCode + " setup.widthMm"], Codes(Two(60), Printer()));
        Assert.Contains("123 mm", MediaFit.Check(Two(60), Printer())[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Breiter_als_der_Druckkopf()
    {
        var a4 = Label(210, 297);
        Assert.Equal("Der Druck ist 210 mm breit, laut Druckerkarte druckt „Versand“ aber höchstens 104 mm. Was übersteht, fehlt auf dem Druck.",
            Assert.Single(MediaFit.Check(a4, Printer())).Message);
        Assert.Empty(Codes(a4, Printer(profile: "zpl-8in")));
        Assert.Empty(Codes(Label(105, 148), Printer())); // DIN A6 auf einem 4-Zoll-Drucker
        // Mehrkopf-Drucker: Köpfe zusammen
        Assert.Empty(Codes(a4, Printer() with { HeadWidthMm = 106, Heads = 2 }));
        Assert.Equal([MediaFit.HeadCode + " setup.widthMm"], Codes(a4, Printer() with { HeadWidthMm = 80, Heads = 2 }));
        // Das Etikett legt die Sprache fest: dann gilt deren Druckbreite (TSPL 108 mm)
        Assert.Empty(Codes(Label(108, 50, s => s.Printer = new PrinterBinding { Language = PrinterLanguage.Tspl }), Printer()));
        // Beides zusammen: beide Hinweise
        Assert.Equal([MediaFit.MediaCode + " setup.widthMm", MediaFit.HeadCode + " setup.widthMm"], Codes(a4, Printer(Roll(100, 150))));
    }

    [Fact]
    public void Band_und_Rolle_von_Brother_ohne_Druckkopf_Hinweis()
    {
        static LoadedMedia Tape(double width) => new() { WidthMm = width, Media = MediaType.Continuous };
        var pt = Printer(Tape(24), PrinterLanguage.BrotherPt);
        Assert.Empty(Codes(Label(200, 24, s => s.Media = MediaType.Continuous), pt)); // Breite = Länge entlang des Bandes
        Assert.Equal([MediaFit.MediaCode + " setup.heightMm"], Codes(Label(200, 12, s => s.Media = MediaType.Continuous), pt));
        var ql = Printer(Tape(62), PrinterLanguage.BrotherQl);
        Assert.Empty(Codes(Label(62, 100, s => s.Media = MediaType.Continuous), ql));
        Assert.Equal([MediaFit.MediaCode + " setup.widthMm"], Codes(Label(29, 90), ql));
    }

    [Fact]
    public void Keine_Pruefung_bei_Bogen_Treiber_Gruppe_und_Ziel_ohne_Drucker()
    {
        var media = Roll(100, 50);
        Assert.Empty(Codes(Label(210, 297, s => s.Paper.Kind = PaperKind.Sheet), Printer(media)));
        Assert.Empty(Codes(Label(210, 297), Printer(media, PrinterLanguage.Raster)));
        Assert.Empty(Codes(Label(210, 297), Printer() with { Kind = PrinterKind.Group, Members = ["a"] }));
        Assert.Empty(Codes(Label(210, 297), Printer() with { AdHoc = true }));
        Assert.DoesNotContain("AdHoc", System.Text.Json.JsonSerializer.Serialize(new PlaketteSettings { Printers = [Printer() with { AdHoc = true }] }, SettingsStore.Json), StringComparison.OrdinalIgnoreCase);
    }

    // ================= Befehlszeile =================

    private static (int Code, string Out, string Err) Cli(TempFolder temp, params string[] args)
    {
        LabelFile.Save(Label(210, 297), temp.File("a4.plakette"));
        SettingsStore.Save(new PlaketteSettings
        {
            Printers = [Printer(Roll(100, 150)) with { Address = temp.File("aus.zpl") }],
            DefaultPrinterId = "p",
        }, temp.File("einstellungen.json"));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error)
        {
            SettingsPath = temp.File("einstellungen.json"),
            Clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)),
            Input = new StringReader(""),
            Layers = SettingsLayers.Empty,
            Platform = () => new UnsupportedPlatform(),
            Production = false,
        };
        int code = CommandLine.Run([args[0], temp.File("a4.plakette"), .. args[1..], "--ohne-status"], context);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void Drucken_meldet_den_Hinweis_auf_stderr_und_druckt()
    {
        using var temp = new TempFolder();
        var (code, _, error) = Cli(temp, "drucken", "--drucker", "Versand");
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Contains("^PW1680", File.ReadAllText(temp.File("aus.zpl")), StringComparison.Ordinal);
        Assert.Contains(MediaFit.MediaCode + ": Das Etikett misst 210 × 297 mm, laut Druckerkarte liegt in „Versand“ aber 100 × 150 mm.", error, StringComparison.Ordinal);
        Assert.Contains(MediaFit.HeadCode + ": Der Druck ist 210 mm breit", error, StringComparison.Ordinal);

        File.WriteAllText(temp.File("daten.csv"), "x\n1\n2\n");
        (code, _, error) = Cli(temp, "drucken", "--drucker", "Versand", "--csv", temp.File("daten.csv"));
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.Single(error.Split('\n'), l => l.Contains(MediaFit.MediaCode, StringComparison.Ordinal)); // einmal, nicht je Zeile

        (code, var json, _) = Cli(temp, "drucken", "--drucker", "Versand", "--json");
        Assert.Equal(CommandLine.ExitOk, code);
        Assert.Equal([MediaFit.MediaCode, MediaFit.HeadCode], JsonNode.Parse(json)!["result"]!["warnings"]!.AsArray().Select(w => (string)w!["code"]!));

        // In eine Datei: kein Drucker, über den etwas bekannt wäre
        (code, _, error) = Cli(temp, "drucken", "--datei", temp.File("nur.zpl"));
        Assert.True(code == CommandLine.ExitOk, error);
        Assert.DoesNotContain("print.", error, StringComparison.Ordinal);
    }
}
