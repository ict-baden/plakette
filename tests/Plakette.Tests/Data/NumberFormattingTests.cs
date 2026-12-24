// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using Plakette.UI.Designer;
using static Plakette.Tests.Data.DataTestSupport;

namespace Plakette.Tests.Data;

/// <summary>
/// Zahlen aus Eingaben, Dateien und anderen Programmen: Tausendertrenner gelten nur an den richtigen Stellen, sonst wird
/// der Dezimalpunkt gelesen – nie still um den Faktor 10 oder 100 falsch.
/// </summary>
public sealed class NumberFormattingTests
{
    [Theory]
    // Deutsch: Komma als Dezimaltrenner, Punkt als Tausendertrenner
    [InlineData("de-DE", "1.5", "1.5")]
    [InlineData("de-DE", "1,5", "1.5")]
    [InlineData("de-DE", "2.00", "2")]
    [InlineData("de-DE", "1.234,5", "1234.5")]
    [InlineData("de-DE", "1.234", "1234")]
    [InlineData("de-DE", "1.234.567", "1234567")]
    [InlineData("de-DE", "1234.567", "1234.567")]
    [InlineData("de-DE", "0.500", "0.5")]
    [InlineData("de-DE", "-12.5", "-12.5")]
    [InlineData("de-DE", " 7 ", "7")]
    [InlineData("de-DE", ",5", "0.5")]
    [InlineData("de-DE", "1.23.4", null)]
    [InlineData("de-DE", "1.23,4", null)]
    [InlineData("de-DE", "1,234.5", null)]
    [InlineData("de-DE", "1,2,3", null)]
    [InlineData("de-DE", ",", null)]
    [InlineData("de-DE", "", null)]
    // Englisch spiegelbildlich
    [InlineData("en-US", "1.5", "1.5")]
    [InlineData("en-US", "1,5", null)]
    [InlineData("en-US", "2,00", null)]
    [InlineData("en-US", "0,500", null)]
    [InlineData("en-US", "1,234.5", "1234.5")]
    [InlineData("en-US", "1,234", "1234")]
    [InlineData("en-US", "1.234", "1.234")]
    // Leerzeichen als Trenner, auch die geschützten; Gruppen anderer Kulturen
    [InlineData("fr-FR", "1 234,5", "1234.5")]
    [InlineData("fr-FR", "1\u202F234\u00A0567", "1234567")]
    [InlineData("fr-FR", "12 34", null)]
    [InlineData("fr-FR", "1.5", "1.5")]
    [InlineData("en-IN", "12,34,567", "1234567")]
    [InlineData("en-US", "12,34,567", null)]
    public void Zahl_in_der_Kultur_sonst_mit_Dezimalpunkt(string culture, string text, string? expected)
    {
        bool ok = BasicFunctions.TryNumber(text, CultureInfo.GetCultureInfo(culture), out var value);
        Assert.Equal(expected, ok ? value.ToString("0.####", CultureInfo.InvariantCulture) : null);
        // Filter und Sortierung der Datenbanken lesen genauso
        Assert.Equal(ok, RecordFilter.TryNumber(text, CultureInfo.GetCultureInfo(culture), out var filter));
        Assert.Equal(value, filter);
    }

    private static string Eval(DataFunction function, string culture, string weight)
    {
        var doc = Doc("{" + function.Name + "}", [new PromptVariable { Name = "G" }], function);
        var engine = Engine(doc, new Dictionary<string, string> { ["G"] = weight }, context: DataContext.Empty with { Culture = CultureInfo.GetCultureInfo(culture) });
        return engine.Preview(function.Name, 0, out var error) ?? error!;
    }

    [Theory]
    [InlineData("de-DE", "1.5", "(3103)001500", "3")]
    [InlineData("de-DE", "1,5", "(3103)001500", "3")]
    [InlineData("de-DE", "0.250", "(3103)000250", "0,5")]
    [InlineData("en-US", "1.5", "(3103)001500", "3")]
    public void Gewicht_in_GS1_Linear_und_Formel(string culture, string weight, string gs1, string doubled)
    {
        Assert.Equal(gs1, Eval(new Gs1Function { Name = "Code", Elements = [new Gs1Element { Ai = "3103", Value = "{G}", Multiplier = 1000 }] }, culture, weight));
        Assert.Equal(doubled, Eval(new LinearFunction { Name = "L", Input = "{G}", Factor = 2 }, culture, weight));
        Assert.Equal(doubled, Eval(new FormulaFunction { Name = "F", Expression = "[G]*2" }, culture, weight));
    }

    [Fact]
    public void Falsche_Schreibweise_ist_ein_Fehler_statt_einer_falschen_Zahl() =>
        Assert.Contains("„1,5“ ist keine Zahl.", Eval(new LinearFunction { Name = "L", Input = "{G}", Factor = 2 }, "en-US", "1,5"), StringComparison.Ordinal);

    // Der dokumentierte Rat für genau drei Nachkommastellen: eine Formel liest zuerst den Dezimalpunkt
    [Fact]
    public void Drei_Nachkommastellen_ueber_eine_Formel()
    {
        var doc = Doc("{Code}", [new PromptVariable { Name = "G" }], new FormulaFunction { Name = "Gewicht", Expression = "[G]*1" },
            new Gs1Function { Name = "Code", Elements = [new Gs1Element { Ai = "3103", Value = "{Gewicht}", Multiplier = 1000 }] });
        Assert.Equal("(3103)001234", Value(Engine(doc, new Dictionary<string, string> { ["G"] = "1.234" }), "Code"));
        doc.PrimaryLabel.Functions.OfType<Gs1Function>().Single().Elements[0].Value = "{G}";
        Assert.Equal("(3103)1234000", Value(Engine(doc, new Dictionary<string, string> { ["G"] = "1.234" }), "Code"));
    }

    [Fact]
    public void Kopien_und_Filter_aus_einer_CSV_mit_Dezimalpunkt()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("a.csv"), "Artikel,Menge,Gewicht\nA1,2.0,1.50\nA2,3.00,200\n");
        var source = new DatabaseSource
        {
            Name = "D",
            Kind = DatabaseKind.Csv,
            Connection = new DatabaseConnection { FilePath = folder.File("a.csv") },
            Tables = [new DatabaseTable { Fields = [new DatabaseField { Name = "Artikel" }, new DatabaseField { Name = "Menge", Type = DatabaseFieldType.Number }, new DatabaseField { Name = "Gewicht", Type = DatabaseFieldType.Number }] }],
            Records = new RecordSelection { CopiesPerRecord = "{D.Menge}" },
        };
        var doc = new LabelDocument();
        doc.PrimaryLabel.Databases = [source];
        doc.Items.Add(new TextItem { Content = "{D.Artikel}" });
        DatabaseJob Load() => DatabaseJob.Load(doc, new DatabaseContext { LabelFolder = folder.Path }, NoInput, NoStarts, new FixedClock(Now), null, default);

        var job = Load();
        Assert.Empty(job.Errors);
        Assert.Equal(5, job.LabelCount);

        // Auch über eine Formel (der Rat für genau drei Nachkommastellen)
        doc.PrimaryLabel.Functions = [new FormulaFunction { Name = "Gewicht", Expression = "[D.Gewicht]*1" }];
        doc.Items.Add(new TextItem { Content = "{Gewicht}" });
        Assert.Equal("1,5", Value(Engine(doc, context: DataContext.Empty with { Databases = job }), "Gewicht"));
        doc.PrimaryLabel.Functions = [];
        doc.Items.RemoveAt(1);

        source.Records = new RecordSelection();
        source.Filter = new FilterGroup { Conditions = [new FilterCondition { Field = "Gewicht", Operator = FilterOperator.Less, Value = "100" }] };
        job = Load();
        Assert.Empty(job.Errors);
        Assert.Equal("A1", Assert.Single(Enumerable.Range(0, job.LabelCount).Select(i => job.Label(i)!.Values["D.Artikel"])));
    }

    [Fact]
    public void Eingabe_und_Formular_nehmen_denselben_Wert_an()
    {
        var doc = Doc(new PromptVariable { Name = "G", DataType = InputDataType.Number, Maximum = "10", OutputNumberFormat = new NumberFormatSettings { Decimals = 1 } });
        Assert.Equal("1,5", Value(Engine(doc, new Dictionary<string, string> { ["G"] = "1.5" }), "G"));
        var form = new FormValues(doc);
        Assert.Null(form.Validate("G", "1.5"));
        Assert.Null(form.Validate("G", "1,5"));
        Assert.NotNull(form.Validate("G", "1.2.3"));
        Assert.NotNull(form.Validate("G", "10.5"));
        // Ohne Eingabeformat gilt das Datum der Kultur, nicht das der invarianten
        Assert.Null(new FormValues(Doc(new PromptVariable { Name = "D", DataType = InputDataType.Date })).Validate("D", "28.11.2026"));
    }

    [Theory]
    [InlineData("3103x1000={G}", "3103", 1000)]
    [InlineData("3103x1.5={G}", "3103", 1.5)]
    [InlineData("3103x1,5={G}", "3103", 1.5)]
    public void Multiplikator_eines_GS1_Elements(string line, string ai, double multiplier)
    {
        var element = PropertyPanel.ParseGs1(line);
        Assert.Equal(ai, element.Ai);
        Assert.Equal((decimal)multiplier, element.Multiplier);
        Assert.Equal("{G}", element.Value);
    }
}
