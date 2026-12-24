// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>Datenquellen-Ansicht, Eigenschaften der Datenquellen und Druckabfrage ohne Bildschirm (B8).</summary>
public sealed class DataSourceUiTests
{
    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static (AppState State, MainWindow Window, DesignerPage Page) Open(LabelDocument document)
    {
        var state = AppState.OpenDemo(strict: false);
        state.ReplaceDocument(document, edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        return (state, window, (DesignerPage)window.PageFor("designer"));
    }

    private static MenuItem Menu(DesignerPage page, string header)
    {
        var button = page.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "AddVariableButton");
        var menu = (MenuFlyout)button.Flyout!;
        IEnumerable<MenuItem> All(IEnumerable<object> items) => items.OfType<MenuItem>().SelectMany(m => All(m.Items.Cast<object>()).Prepend(m));
        return All(menu.Items.Cast<object>()).First(m => (string?)m.Header == header);
    }

    private static T Field<T>(PropertyPanel panel, string label) where T : class, IPropertyField =>
        panel.Field<T>(label) ?? throw new InvalidOperationException(label);

    [Fact]
    public void Funktion_anlegen_bearbeiten_umbenennen_und_loeschen()
    {
        UiSession.Run(() =>
        {
            var document = new LabelDocument { Variables = [new PromptVariable { Name = "Artikel", DefaultValue = "4711" }] };
            document.Items.Add(new TextItem { Id = "t1", Content = "x" });
            var (state, window, page) = Open(document);
            try
            {
                Click(Menu(page, DataStrings.Data_Ui_Function_Concatenate));
                Dispatcher.UIThread.RunJobs();
                var function = Assert.IsType<ConcatenateFunction>(page.Session.SelectedFunction);
                Assert.Equal("Verketten1", function.Name);
                page.Properties.Rebuild();
                var parts = Field<TextField>(page.Properties, DataStrings.Data_Ui_Parts);
                parts.TextBox.Text = "A-{Artikel}";
                parts.Commit();
                Assert.Equal(["A-{Artikel}"], function.Parts);
                Assert.Equal("A-4711", page.Session.Analysis.SourcePreview("Verketten1", out _));

                // Text verwendet die Funktion; Umbenennen passt den Platzhalter an
                page.Session.Edit(d => ((TextItem)d.Items[0]).Content = "{Verketten1}");
                var name = Field<TextField>(page.Properties, DesignerStrings.Designer_Props_Name);
                name.TextBox.Text = "Kette";
                name.Commit();
                Assert.Equal("Kette", function.Name);
                Assert.Equal("{Kette}", ((TextItem)state.Document.Items[0]).Content);
                Assert.Equal("A-4711", page.Session.Analysis.For("t1")?.Content);

                // Liste zeigt Variable und Funktion; Entf löscht die gewählte Datenquelle
                var list = page.GetLogicalDescendants().OfType<ListBox>().First(l => l.Name == "VariableList");
                Assert.Equal(2, list.Items.Count);
                page.Session.DeleteSelectedSource();
                Assert.Empty(state.Document.PrimaryLabel.Functions);
            }
            finally
            {
                window.CloseDiscarding();
                state.Dispose();
            }
        });
    }

    [Fact]
    public void Alle_Variablenarten_anlegen_mit_Karten()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open(new LabelDocument());
            try
            {
                Click(Menu(page, DataStrings.Data_Ui_Kind_Constant));
                Click(Menu(page, DataLabelsTestAccess.Special(SpecialValue.UserName)));
                Click(Menu(page, DataStrings.Data_Ui_Kind_Global));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal([typeof(ConstantVariable), typeof(SpecialVariable), typeof(GlobalVariableReference)], state.Document.Variables.Select(v => v.GetType()));
                Assert.Equal(SpecialValue.UserName, ((SpecialVariable)state.Document.Variables[1]).Value);

                page.Session.SelectVariable(state.Document.Variables[0]);
                page.Properties.Rebuild();
                var prefix = Field<TextField>(page.Properties, DataStrings.Data_Ui_Prefix);
                prefix.TextBox.Text = "Nr. ";
                prefix.Commit();
                Assert.Equal("Nr. ", state.Document.Variables[0].Prefix);
                Assert.NotNull(page.Properties.Field<CheckField>(DataStrings.Data_Ui_Multiline));

                // Kopieren und Einfügen über das eigene Format: zweiter Name bekommt eine Nummer
                var text = page.Session.CopySource()!;
                Assert.Contains(DataSourceTransfer.Marker, text, StringComparison.Ordinal);
                page.Session.InsertSources(DataSourceTransfer.Import(text)!);
                Assert.Equal(state.Document.Variables[0].Name + "_2", state.Document.Variables[^1].Name);

                // Abfragereihenfolge setzen
                var a = new PromptVariable { Name = "A" };
                var b = new PromptVariable { Name = "B" };
                page.Session.Edit(d => d.Variables.AddRange([a, b]));
                page.Session.SetPromptOrder([b, a]);
                Assert.Equal(["B", "A"], LabelDataEngine.PromptedVariables(state.Document).Select(v => v.Name));
            }
            finally
            {
                window.CloseDiscarding();
                state.Dispose();
            }
        });
    }

    [Fact]
    public void Druckabfrage_nach_Datentyp_Auswahlliste_und_Reihenfolge()
    {
        UiSession.Run(() =>
        {
            var document = new LabelDocument
            {
                Variables =
                [
                    new PromptVariable { Name = "Farbe", Choices = ["rot", "grün"], ChoicesOnly = true, DefaultValue = "rot", PromptOrder = 2 },
                    new PromptVariable { Name = "Datum", DataType = InputDataType.Date, InputFormat = "dd.MM.yyyy", DefaultValue = "01.12.2026", PromptOrder = 1 },
                    new PromptVariable { Name = "Still", AskAtPrint = false },
                    new PromptVariable { Name = "Text", Multiline = new MultilineSettings { Lines = 2 }, Prefix = "<", Suffix = ">" },
                ],
            };
            document.Items.Add(new TextItem { Content = "{Farbe}{Datum}{Still}{Text}" });
            var (state, window, _) = Open(document);
            try
            {
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                var print = (PrintPage)window.PageFor("drucken");
                Assert.Equal(["Datum", "Farbe", "Text"], print.Cards.Select(c => c.Name));
                Assert.Contains(print.Cards[0].Card.GetVisualDescendants(), v => v is CalendarDatePicker);
                var combo = print.Cards[1].Card.GetLogicalDescendants().OfType<ComboBox>().Single();
                combo.SelectedItem = "grün";
                Assert.Equal("grün", print.Cards[1].TextBox!.Text);
                Assert.True(print.Cards[2].TextBox!.AcceptsReturn);
                Assert.Contains("„<…>“", print.Cards[2].Card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).First(t => t?.Contains('…') == true), StringComparison.Ordinal);
            }
            finally
            {
                window.CloseDiscarding();
                state.Dispose();
            }
        });
    }

    [Fact]
    public void Globale_Variablen_bearbeiten()
    {
        UiSession.Run(() =>
        {
            var variables = new List<GlobalVariable> { new() { Name = "Serie", Value = "1" } };
            var editor = new GlobalVariableEditor(variables, Path.Combine(Path.GetTempPath(), "g.json"));
            Assert.Null(editor.Error);
            variables.Add(new GlobalVariable { Name = "serie" });
            Assert.StartsWith("Der Variablenname „serie“ kommt mehrfach vor", editor.Error, StringComparison.Ordinal);
            variables[1].Name = "1x";
            Assert.NotNull(editor.Error);
            Assert.EndsWith("g.json", editor.Path, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Ein_neuer_Wert_eines_globalen_Zaehlers_ist_noch_nicht_verwendet()
    {
        UiSession.Run(() =>
        {
            // Zu Ende: 102 ist verbraucht. Eine höhere Grenze allein lässt das so, ein neuer Wert ist die nächste Nummer
            var ended = new GlobalVariable { Name = "G", Kind = GlobalVariableKind.Counter, Value = "102", Maximum = "102", RepeatState = 1 };
            var editor = new GlobalVariableEditor([ended], Path.Combine(Path.GetTempPath(), "g.json"));
            var boxes = editor.View.GetLogicalDescendants().OfType<Avalonia.Controls.TextBox>().ToList();
            boxes.Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == DataStrings.Data_Ui_Maximum).Text = "200";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(("102", 1), (ended.Value, ended.RepeatState));
            boxes.Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == DataStrings.Data_Ui_Value).Text = "150";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(("150", 0), (ended.Value, ended.RepeatState));
        });
    }
}

/// <summary>Zugriff auf die Anzeigenamen der Oberfläche für Tests.</summary>
internal static class DataLabelsTestAccess
{
    public static string Special(SpecialValue value) => DataLabels.Special(value);
}
