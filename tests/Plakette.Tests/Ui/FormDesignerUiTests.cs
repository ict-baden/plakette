// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Tests.Forms;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Forms;
using Plakette.UI.Pages;
using static Plakette.Tests.Ui.FormUiTests;

namespace Plakette.Tests.Ui;

/// <summary>Der Formular-Designer, das Druckformular auf der Seite Drucken und die Marker im Etiketten-Designer ohne Bildschirm (B16).</summary>
public sealed class FormDesignerUiTests
{
    private static (AppState State, MainWindow Window, FormsPage Page) Open(LabelDocument? document = null)
    {
        var state = AppState.OpenDemo(strict: false);
        state.ReplaceDocument(document ?? FormTest.Document(), edited: false);
        var window = new MainWindow(state) { Width = 1600, Height = 1000 };
        window.Show();
        window.ShowPage("formulare");
        Dispatcher.UIThread.RunJobs();
        var page = (FormsPage)window.PageFor("formulare");
        page.Clipboard = new MemoryClipboardText();
        return (state, window, page);
    }

    private static void Run(Func<AppState, MainWindow, FormsPage, Task> test, LabelDocument? document = null) => UiSession.Run(async () =>
    {
        var (state, window, page) = Open(document);
        using var owner = state;
        try
        {
            await test(state, window, page);
        }
        finally
        {
            window.Close();
        }
    });

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [Fact]
    public void Seite_Formulare_ist_in_der_Navigation_und_zeigt_die_Solution()
    {
        var document = FormTest.Document();
        BuiltInForms.CreatePrintForm(document, document.PrimaryLabel);
        Run((state, window, page) =>
        {
            Assert.Equal("formulare", window.CurrentSlug);
            Assert.NotNull(page.Form);
            Assert.Equal(document.Forms[0].Id, page.Form!.Id);
            var tree = page.GetLogicalDescendants().OfType<TreeView>().First();
            var roots = tree.ItemsSource!.Cast<TreeViewItem>().ToList();
            Assert.Equal(3, roots.Count);
            Assert.Single(roots[1].Items);
            Assert.Equal(document.SolutionVariables.Count, roots[2].Items.Count);
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void Werkzeugkasten_fuegt_jedes_Objekt_ein_und_Rueckgaengig_nimmt_es_zurueck()
    {
        var document = FormTest.Document();
        SolutionOps.AddForm(document, "F");
        Run((state, window, page) =>
        {
            var tools = page.GetLogicalDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("Tool-", StringComparison.Ordinal) == true).ToList();
            Assert.Equal(18, tools.Count);
            foreach (var tool in tools) FormUiTests.Click(tool);
            Assert.Equal(18, page.Form!.Objects.Count);
            Assert.True(state.IsDirty);
            Assert.Equal(FormObjectTypes.All.Where(t => t != FormObjectTypes.Group), page.Form.Objects.Select(o => o.Type));
            Assert.Single(page.Canvas.Selection);
            page.Undo();
            Assert.Equal(17, page.Form!.Objects.Count);
            page.Redo();
            Assert.Equal(18, page.Form!.Objects.Count);
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void Eigenschaften_der_Auswahl_bearbeiten_und_Fehler_der_Pruefung()
    {
        var document = FormTest.Document();
        SolutionOps.AddForm(document, "F");
        Run((state, window, page) =>
        {
            var button = page.AddObject(FormObjectTypes.Button)!;
            var editor = page.PropertyPanel.GetLogicalDescendants().OfType<FormPropertyEditor>().Single(e => e.Name == "ObjectProperties");
            editor.Commit("caption", "Drucken");
            editor.Commit("isDefault", "true");
            editor.Commit("shortcut", "Strg+Ä");
            Assert.Equal("Drucken", button.Get("caption"));
            Assert.Equal("true", button.Get("isDefault"));
            Assert.Contains(page.Issues, i => i.Code == "form.button.shortcut");
            Assert.Contains(page.Issues, i => i.Code == "form.button.noActions");
            // Ohne Auswahl: das Formular
            page.Canvas.Select([]);
            var formEditor = page.PropertyPanel.GetLogicalDescendants().OfType<FormPropertyEditor>().Single(e => e.Name == "FormProperties");
            formEditor.Commit("title", "Station");
            Assert.Equal("Station", page.Form!.Get("title"));
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void Ereignis_mit_Aktionen_bearbeiten_einfuegen_verschieben_verschachteln_kopieren()
    {
        var document = FormTest.Document();
        SolutionOps.AddForm(document, "F");
        Run(async (state, window, page) =>
        {
            var button = page.AddObject(FormObjectTypes.Button)!;
            Assert.NotNull(page.Actions);
            var open = page.Actions!.Add(FormActionTypes.OpenLabel);
            var print = page.Actions.Add(FormActionTypes.PrintLabel);
            var actions = button.Events.Single(e => e.Event == FormEvents.Click).Actions;
            Assert.Single(actions);
            Assert.Equal([print], open.Actions);
            page.Actions.Parameters.Commit("copies", "3");
            Assert.Equal("3", print.Get("copies"));
            page.Actions.Outdent();
            Assert.Equal(2, actions.Count);
            page.Actions.Move(-1);
            Assert.Equal(print, actions[0]);
            page.Actions.Move(1);
            page.Actions.Indent();
            Assert.Equal([print], open.Actions);
            page.Actions.Select(open);
            var attempt = page.Actions.Add(FormActionTypes.Try);
            page.Actions.Select(attempt.Actions[0]);
            page.Actions.Delete();
            Assert.Equal(2, attempt.Actions.Count);
            page.Actions.Select(print);
            page.Actions.GetLogicalDescendants().OfType<TreeView>().Single().Focus();
            var clipboard = (MemoryClipboardText)page.Clipboard!;
            await clipboard.SetAsync(FormClipboard.CopyActions([print]));
            await page.Actions.PasteAsync();
            Assert.Equal(3, open.Actions.Count(a => a.Type is FormActionTypes.PrintLabel or FormActionTypes.Try));
            Assert.Equal(page.Form!.ActionIds().Count(), page.Form!.ActionIds().Distinct().Count());
            Assert.DoesNotContain(page.Issues, i => i.Code == "form.action.openLabel");
            // Ereignis-Marker auf der Fläche
            Assert.True(button.HasEvents());
        }, document);
    }

    [Fact]
    public void Gruppieren_verdoppeln_kopieren_und_einfuegen_auf_der_Flaeche()
    {
        var document = FormTest.Document();
        SolutionOps.AddForm(document, "F");
        Run(async (state, window, page) =>
        {
            var a = page.AddObject(FormObjectTypes.Text)!;
            var b = page.AddObject(FormObjectTypes.EditField)!;
            page.Canvas.Select([a, b]);
            page.GroupObjects();
            var group = Assert.Single(page.Form!.Objects);
            Assert.Equal(FormObjectTypes.Group, group.Type);
            Assert.Equal(2, group.Items.Count);
            page.UngroupObjects();
            Assert.Equal(2, page.Form.Objects.Count);
            page.Canvas.Select([a]);
            page.DuplicateObjects();
            Assert.Equal(3, page.Form.Objects.Count);
            var clipboard = (MemoryClipboardText)page.Clipboard!;
            await clipboard.SetAsync(FormClipboard.CopyObjects([b]));
            await page.PasteObjectsAsync();
            Assert.Equal(4, page.Form.Objects.Count);
            Assert.Equal(4, page.Form.Objects.Select(o => o.Id).Distinct().Count());
            page.Canvas.Select([page.Form.Objects[^1]]);
            page.DeleteObjects();
            Assert.Equal(3, page.Form.Objects.Count);
        }, document);
    }

    [Fact]
    public void Ziehen_auf_der_Flaeche_verschiebt_am_Raster()
    {
        var document = FormTest.Document();
        var form = SolutionOps.AddForm(document, "F");
        var edit = FormAccess.NewObject(form, FormObjectTypes.EditField, 20, 20);
        form.Objects.Add(edit);
        Run((state, window, page) =>
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var canvas = page.Canvas;
            Point At(double x, double y) => canvas.TranslatePoint(new Point(x, y), window)!.Value;
            window.MouseDown(At(30, 30), MouseButton.Left);
            for (int i = 1; i <= 5; i++) window.MouseMove(At(30 + i * 9, 30 + i * 5), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(75, 55), MouseButton.Left);
            var hit = window.InputHitTest(At(30, 30));
            Assert.True(canvas.Selection.SequenceEqual([edit]), $"{canvas.Bounds} {At(30, 30)} {canvas.IsEffectivelyVisible} {hit?.GetType().FullName} {(hit as Control)?.Name}");
            Assert.Equal("70", edit.Get("left"));
            Assert.Equal("50", edit.Get("top"));
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void Gesperrtes_Formular_mit_Kennwort_ist_schreibgeschuetzt()
    {
        var document = FormTest.Document();
        var form = SolutionOps.AddForm(document, "F");
        form.Set("locked", "true");
        Run((state, window, page) =>
        {
            Assert.True(page.Locked);
            Assert.Null(page.AddObject(FormObjectTypes.Text));
            Assert.Empty(page.Form!.Objects);
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void Formular_eingebettet_ausfuehren_und_beenden()
    {
        var document = FormTest.Document();
        var form = SolutionOps.AddForm(document, "F");
        form.Events.Add(new FormEventBinding { Event = FormEvents.Loaded, Actions = [FormTest.A(FormActionTypes.SetVariable, ("variable", "Ergebnis"), ("value", "läuft"))] });
        Run(async (state, window, page) =>
        {
            await page.RunEmbeddedAsync();
            Assert.NotNull(page.Embedded);
            await Until(() => page.Embedded!.Session?.Values.Get("Ergebnis") == "läuft");
            await page.Embedded!.Session!.RunAsync([FormTest.A(FormActionTypes.Quit)], "Test", CancellationToken.None);
            await Until(() => page.Embedded is null);
        }, document);
    }

    [Fact]
    public void Etikett_bekommt_Druck_und_Store_Formular_ueber_die_Solution()
    {
        Run((state, window, page) =>
        {
            var label = state.Document.PrimaryLabel;
            var tree = page.GetLogicalDescendants().OfType<TreeView>().First();
            var labels = tree.ItemsSource!.Cast<TreeViewItem>().First();
            tree.SelectedItem = labels.Items.Cast<TreeViewItem>().First();
            Dispatcher.UIThread.RunJobs();
            FormUiTests.Click(page.PropertyPanel.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "RecreatePrintForm"));
            Assert.NotNull(label.PrintFormId);
            Assert.Equal(label.PrintFormId, page.Form!.Id);
            tree.SelectedItem = null;
            tree.SelectedItem = tree.ItemsSource!.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>().First();
            Dispatcher.UIThread.RunJobs();
            FormUiTests.Click(page.PropertyPanel.GetLogicalDescendants().OfType<Button>().SingleOrDefault(b => b.Name == "CreateStoreForm")
                ?? throw new InvalidOperationException("Store"));
            Assert.NotNull(label.StoreFormId);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Seite_Drucken_bietet_das_eigene_Druckformular_an()
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var document = FormTest.Document();
            var form = BuiltInForms.CreatePrintForm(document, document.PrimaryLabel);
            state.ReplaceDocument(document, edited: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                window.ShowPage("drucken");
                Dispatcher.UIThread.RunJobs();
                var page = (PrintPage)window.PageFor("drucken");
                Assert.True(page.FormBanner!.IsVisible);
                var runner = await page.FormBanner.OpenAsync(store: false);
                Assert.NotNull(runner);
                Assert.Equal(form.Id, runner!.View.Session!.Current!.Id);
                Assert.Equal(document.PrimaryLabel.Id, runner.View.Session.Values.Get(BuiltInForms.LabelVariable));
                runner.Close();
                document.PrimaryLabel.PrintFormId = null;
                page.FormBanner.Update();
                Assert.False(page.FormBanner.IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Etiketten_Designer_zeigt_den_Ereignis_Marker_und_die_Aktionen_der_Variablen()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var document = FormTest.Document();
            var variable = document.PrimaryLabel.Variables[0];
            variable.OnChange = [FormTest.A(FormActionTypes.SetVariable, ("variable", "Ergebnis"), ("value", "x"))];
            state.ReplaceDocument(document, edited: false);
            var window = new MainWindow(state) { Width = 1400, Height = 900 };
            window.Show();
            try
            {
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                var page = (DesignerPage)window.PageFor("designer");
                state.View.ShowEvents = true;
                var item = document.PrimaryLabel.MainPage.Items[0];
                Assert.Contains(ObjectMarker.Events, LabelCanvas.Markers(page.Session, item, state.View, lockedOnly: false));
                state.View.ShowEvents = false;
                Assert.DoesNotContain(ObjectMarker.Events, LabelCanvas.Markers(page.Session, item, state.View, lockedOnly: false));
                page.Session.SelectVariable(variable);
                page.Properties.Rebuild();
                var button = page.Properties.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "VariableActions");
                Assert.Contains("1", (string)button.Content!, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Startangaben_fuer_Formulare_Druckstation_und_neue_Solution()
    {
        var run = StartOptions.ParseStartArguments(["a.plakette", "--formular=station", "--drucker", "Zebra", "--wert", "Charge=A1", "--value=Menge=2"])!;
        Assert.Equal(AppMode.Normal, run.Mode);
        Assert.Equal("station", run.RunForm);
        Assert.Equal("Zebra", run.Printer);
        Assert.Equal(("A1", "2"), (run.Values["Charge"], run.Values["Menge"]));
        Assert.Equal("Zebra", FormStart.Presets(run)[BuiltInForms.PrinterVariable]);
        Assert.Equal("", StartOptions.ParseStartArguments(["--run-form"])!.RunForm);
        Assert.True(StartOptions.ParseStartArguments(["--druckstation"])!.PrintStation);
        Assert.True(StartOptions.ParseStartArguments(["--new-solution"])!.NewSolution);
        Assert.Equal(AppMode.CommandLine, StartOptions.ParseStartArguments(["a.plakette", "--neue-solution"])!.Mode);
        Assert.Equal(AppMode.CommandLine, StartOptions.ParseStartArguments(["--wert", "ohneGleich"])!.Mode);
        Assert.Equal("formulare", StartOptions.ParseStartArguments(["--seite", "formulare"])!.Page);
    }

    [Fact]
    public void Druckstation_bietet_nur_freigegebene_Vorlagen_an()
    {
        UiSession.Run(async () =>
        {
            using var folder = new TestSupport.TempFolder();
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { PrintStationFolder = folder.Path });
            Assert.Null(await FormStart.OpenStationAsync(null, state));
            var released = FormTest.Document();
            Core.Format.LabelFile.Save(released, folder.File("freigegeben.plakette"));
            var window = await FormStart.OpenStationAsync(null, state);
            Assert.NotNull(window);
            try
            {
                var combo = window!.View.Controls.Values.OfType<ComboBox>().First();
                Assert.Equal(["freigegeben.plakette"], combo.ItemsSource!.Cast<string>().Select(Path.GetFileName));
                Assert.Empty(state.Document.Forms);
            }
            finally
            {
                window?.Close();
            }

            // Ohne Vorlagenordner druckt die Station das offene Etikett: Bilder neben der Datei gehören dazu
            state.UpdateSettings(s => s with { PrintStationFolder = "" });
            Assert.True(state.OpenFile(folder.File("freigegeben.plakette")));
            var own = await FormStart.OpenStationAsync(null, state);
            try
            {
                Assert.Equal(folder.Path, Core.Rendering.Images.LabelImages.BaseDirectory(own!.View.Session!.Document));
            }
            finally
            {
                own?.Close();
            }
        });
    }
}
