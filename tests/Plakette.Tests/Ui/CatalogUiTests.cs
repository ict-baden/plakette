// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Catalog;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Settings;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Catalog;
using Plakette.UI.Designer;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>
/// B11 ohne Bildschirm: Assistent „Neues Etikett“ Schritt für Schritt, Etiketteigenschaften (Doppelklick, Kontextmenü,
/// ein Rückgängig-Schritt, Rückfrage), Katalog und Verwaltung, Anzeigeeinheiten, Prüfung mit „Beheben“, Live-ZPL-Ansicht,
/// Prüfung vor dem Druck.
/// </summary>
public sealed class CatalogUiTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static (AppState State, MainWindow Window, DesignerPage Page) Open(TempFolder temp, LabelDocument? document = null)
    {
        var state = AppState.OpenDemo(strict: false);
        state.UpdateSettings(s => s with
        {
            UserStockCatalog = temp.File("eigen.json"),
            Printers = [new PrinterDefinition("lager", "Lager", PrinterKind.Network, "10.0.0.1", 203), new PrinterDefinition("labor", "Labor", PrinterKind.Network, "10.0.0.2", 300)],
            DefaultPrinterId = "lager",
        });
        if (document is not null) state.ReplaceDocument(document, edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        return (state, window, (DesignerPage)window.PageFor("designer"));
    }

    private static void With(Func<AppState, MainWindow, DesignerPage, Task> test, LabelDocument? document = null)
    {
        using var temp = new TempFolder();
        UiSession.Run(async () =>
        {
            var (state, window, page) = Open(temp, document);
            using var owner = state;
            try
            {
                await test(state, window, page);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Assistent_Schritt_fuer_Schritt_mit_Drucker_Katalog_Layout_und_Stil()
    {
        With(async (state, window, page) =>
        {
            state.UpdateSettings(s => s with { NewLabelPrinterId = "labor" });
            NewLabelWizard? seen = null;
            state.ShowWizard = (wizard, _) =>
            {
                seen = wizard;
                wizard.Window.Show();
                // Schritt 1: zuletzt gewählter Drucker mit seiner Auflösung (UI-737)
                Assert.Equal(0, wizard.Step);
                Assert.Equal("labor", wizard.Model.Printer!.Id);
                Assert.Equal(300, wizard.Model.Setup.Dpi);
                Assert.True(wizard.Move(+1));

                // Schritt 2: Vorlage aus dem Katalog (Laborröhrchen, dreibahnig)
                var size = wizard.Page<PageSizePage>();
                size.SetMode(PageSizeMode.Stock);
                Assert.True(size.Picker!.Select("plakette.lab.tube.25x10.3up"));
                Assert.Equal("plakette.lab.tube.25x10.3up", wizard.Model.Label.StockId);
                Assert.Equal((25.0, 10.0, 3), (wizard.Model.Setup.WidthMm, wizard.Model.Setup.HeightMm, wizard.Model.Setup.Layout.Columns));
                Assert.Contains("Familie: Labor", size.Picker.InfoText, StringComparison.Ordinal);
                Assert.True(wizard.Move(+1));

                // Schritt 3: Ausrichtung, gedreht, Vorschau wie aus dem Drucker
                var orientation = wizard.Page<OrientationPage>();
                Assert.Equal(0, orientation.PrinterPreview.PrinterAngle);
                wizard.Model.Change(l => l.Setup.Rotate180 = true);
                Assert.Equal(180, orientation.PrinterPreview.PrinterAngle);
                Assert.True(wizard.Move(+1));

                // Schritt 4: Maße – Breite ändern weicht von der Vorlage ab (UI-744)
                var dimensions = wizard.Page<DimensionsPage>();
                Assert.False(dimensions.Length("Etikettbreite").Enter("abc"));
                Assert.False(wizard.Move(+1));
                Assert.Equal("Bitte eine Zahl eingeben.", wizard.ErrorText);
                Assert.True(dimensions.Length("Etikettbreite").Enter("26"));
                Assert.True(wizard.Model.StockMismatch);
                Assert.Contains("Waagerecht: Rand 1,5 + 3 × 26 + 2 × Abstand 2 + Rand 1,5", dimensions.LayoutText, StringComparison.Ordinal);
                Assert.True(wizard.Move(+1));

                // Schritt 5: Stil, Schritt 6: Zusammenfassung
                wizard.Page<StylePage>().SetColor("#FFFF99");
                Assert.True(wizard.Move(+1));
                var summary = wizard.Page<SummaryPage>().Text;
                Assert.Contains("Drucker: Labor, 300 dpi", summary, StringComparison.Ordinal);
                Assert.Contains("3 × 1 Etiketten", summary, StringComparison.Ordinal);
                Assert.Contains("Etikettenvorlage: 25 × 10 mm · 3 × 1", summary, StringComparison.Ordinal);
                Assert.True(wizard.Finish());
                return Task.CompletedTask;
            };
            Assert.True(await state.NewWithWizardAsync(window));
            Assert.True(seen!.Finished);
            var label = state.Document.PrimaryLabel;
            Assert.Equal("plakette.lab.tube.25x10.3up", label.StockId);
            Assert.Equal("25 × 10 mm · 3 × 1", label.StockName);
            Assert.Equal((26.0, 300, true, "#FFFF99"), (label.Setup.WidthMm, label.Setup.Dpi, label.Setup.Rotate180, label.Setup.Background!.Color!));
            Assert.Equal("labor", label.Setup.Printer!.PrinterId);
            Assert.False(state.IsDirty);
            Assert.Equal(("labor", 26.0, 300), (state.Settings.NewLabelPrinterId, state.Settings.NewLabelWidthMm, state.Settings.NewLabelDpi));
        });
    }

    [Fact]
    public void Assistent_Esc_bricht_ab_und_laesst_das_offene_Etikett_wie_es_war()
    {
        With(async (state, window, page) =>
        {
            // UX-004 (Abweichung von UI-763): Abbrechen ersetzt nichts
            var before = state.Document;
            state.ShowWizard = (wizard, _) =>
            {
                wizard.Window.Show();
                wizard.Window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert.Equal(1, wizard.Step);
                wizard.Model.Change(l => l.Setup.WidthMm = 33);
                wizard.Window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Assert.False(wizard.Finished);
                return Task.CompletedTask;
            };
            Assert.False(await state.NewWithWizardAsync(window));
            Assert.Same(before, state.Document);
        });
    }

    [Fact]
    public void Assistent_Druckerwechsel_faellt_auf_die_Rolle_zurueck_und_Bogen_hat_A4()
    {
        With((state, window, page) =>
        {
            var wizard = new NewLabelWizard(state, state.Stocks);
            wizard.Window.Show();
            wizard.Move(+1);
            var size = wizard.Page<PageSizePage>();
            size.SetMode(PageSizeMode.Sheet);
            Assert.Equal((PaperKind.Sheet, "A4"), (wizard.Model.Setup.Paper.Kind, wizard.Model.Setup.Paper.FormatName));
            wizard.Move(-1);
            wizard.Page<PrinterPage>().Choose("labor");
            Assert.Equal(PaperKind.Roll, wizard.Model.Setup.Paper.Kind);
            Assert.Equal(300, wizard.Model.Setup.Dpi);
            wizard.Page<PrinterPage>().Choose(null);
            Assert.Null(wizard.Model.Printer);
            // Beleg: Endlosmaterial mit variabler Länge
            wizard.Move(+1);
            size.SetMode(PageSizeMode.Receipt);
            Assert.True(wizard.Model.IsReceipt);
            Assert.Equal(MediaType.Continuous, wizard.Model.Setup.Media);
            wizard.Cancel();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Eigenschaften_per_Doppelklick_sind_ein_Rueckgaengig_Schritt()
    {
        With((state, window, page) =>
        {
            page.ShowPropertiesDialog = dialog =>
            {
                dialog.Window.Show();
                Assert.Equal(["printer", "dimensions", "paper", "stock", "style", "info", "cutter", "customCode", "batch"], dialog.Pages.Select(p => p.Key));
                dialog.GoTo("dimensions");
                Assert.True(dialog.Page<DimensionsPage>().Length("Etikettbreite").Enter("80"));
                dialog.Page<DimensionsPage>().Length("Eckenradius waagerecht").Enter("3");
                dialog.GoTo("info");
                dialog.Page<Plakette.UI.Catalog.InfoPage>().Field("Beschreibung").Text = "Lagerfach";
                Assert.True(dialog.Ok());
                return Task.CompletedTask;
            };
            int steps = page.Session.History.UndoCount;
            page.Canvas.RaiseEmptyDoubleClick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.PropertiesDialog!.Applied);
            Assert.Equal((80.0, 3.0, "Lagerfach"), (state.Document.Setup.WidthMm, state.Document.Setup.Layout.CornerRadiusXMm, state.Document.PrimaryLabel.Description));
            Assert.Equal(steps + 1, page.Session.History.UndoCount);
            Assert.Equal("Etiketteigenschaften ändern", page.Session.History.UndoDescriptions[0]);
            window.UpdateLayout();
            page.Canvas.RenderLabel();
            Assert.True(page.Session.Undo());
            Assert.Equal(100, state.Document.Setup.WidthMm);

            // Kontextmenü der leeren Fläche und Karte im Eigenschaftenbereich
            page.Session.Select([]);
            Assert.Contains(page.CanvasMenu().Items.OfType<MenuItem>(), m => (string?)m.Header == "Etiketteigenschaften …");
            page.Properties.Rebuild();
            Assert.Contains(page.Properties.GetLogicalDescendants().OfType<Button>(), b => (string?)b.Content == "Etiketteigenschaften …");
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Reiter_Schneidwerk_eigene_Befehle_und_Stapeldruck_der_anderen_Bausteine()
    {
        // Zusammenführung B11 mit B10/B19: die Reiter bearbeiten die Einrichtung, OK übernimmt sie
        With((state, window, page) =>
        {
            page.ShowPropertiesDialog = dialog =>
            {
                dialog.Window.Show();
                dialog.GoTo("cutter");
                var cutter = (CutterPropertyPage)dialog.Pages.First(p => p.Key == "cutter");
                cutter.View.GetLogicalDescendants().OfType<CheckBox>().First().IsChecked = true;
                dialog.GoTo("customCode");
                var code = (CustomCodePropertyPage)dialog.Pages.First(p => p.Key == "customCode");
                code.View.GetLogicalDescendants().OfType<TextBox>().First().Text = "^MD5";
                Dispatcher.UIThread.RunJobs();
                dialog.GoTo("batch");
                var batch = (BatchPropertyPage)dialog.Pages.First(p => p.Key == "batch");
                batch.View.GetLogicalDescendants().OfType<CheckBox>().First().IsChecked = true;
                Assert.True(dialog.Ok());
                return Task.CompletedTask;
            };
            page.Canvas.RaiseEmptyDoubleClick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.PropertiesDialog!.Applied);
            Assert.NotNull(state.Document.Setup.Cutter);
            Assert.Equal("^MD5", state.Document.Setup.ZplBefore?.Code);
            Assert.NotNull(state.Document.Setup.Print?.Batch);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Eigenschaften_abbrechen_mit_Aenderungen_fragt_nach()
    {
        With(async (state, window, page) =>
        {
            var before = LabelPropertiesDialog.AskChanges;
            try
            {
                var dialog = new LabelPropertiesDialog(page.Session, state.Stocks);
                dialog.Window.Show();
                dialog.Model.Change(l => l.Setup.HeightMm = 70);
                LabelPropertiesDialog.AskChanges = _ => Task.FromResult(UnsavedChoice.Discard);
                await dialog.CancelAsync();
                Assert.Equal(50, state.Document.Setup.HeightMm);

                var again = new LabelPropertiesDialog(page.Session, state.Stocks);
                again.Window.Show();
                again.Model.Change(l => l.Setup.HeightMm = 70);
                LabelPropertiesDialog.AskChanges = _ => Task.FromResult(UnsavedChoice.Save);
                await again.CancelAsync();
                Assert.Equal(70, state.Document.Setup.HeightMm);
                // Ohne Änderung keine Frage
                LabelPropertiesDialog.AskChanges = _ => throw new InvalidOperationException();
                var plain = new LabelPropertiesDialog(page.Session, state.Stocks);
                plain.Window.Show();
                await plain.CancelAsync();
            }
            finally
            {
                LabelPropertiesDialog.AskChanges = before;
            }
        });
    }

    [Fact]
    public void Katalog_Reiter_uebernehmen_Warnung_zuruecksetzen_und_eigene_Vorlage()
    {
        With((state, window, page) =>
        {
            var dialog = new LabelPropertiesDialog(page.Session, state.Stocks, startPage: "stock");
            dialog.Window.Show();
            var stockPage = dialog.Page<StockPage>();
            Assert.True(stockPage.Picker.Select("plakette.shipping.a6"));
            dialog.Model.ApplyStock(stockPage.Picker.Selected!);
            Assert.False(dialog.Model.StockMismatch);
            dialog.Model.Change(l => l.Setup.HeightMm = 140);
            Assert.True(dialog.Model.StockMismatch);
            dialog.Model.ApplyStock(dialog.Model.Stock!);
            Assert.Equal(148, dialog.Model.Setup.HeightMm);
            dialog.Model.Change(l => l.Setup.HeightMm = 150);
            var own = stockPage.SaveAs("Versand eigen");
            Assert.NotNull(own);
            Assert.Equal(StockSource.User, state.Stocks.Find(own!.Id)!.Source);
            Assert.Equal(own.Id, dialog.Model.Label.StockId);
            Assert.True(dialog.Ok());
            Assert.Equal("Versand eigen", state.Document.PrimaryLabel.StockName);
            Assert.True(File.Exists(state.Settings.UserStockCatalog));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Katalog_verwalten_neu_speichern_loeschen_import_und_export()
    {
        With(async (state, window, page) =>
        {
            using var temp = new TempFolder();
            var manager = new StockManagerDialog(state.Stocks, state.Document.PrimaryLabel);
            manager.Window.Show();
            manager.New(new LabelStock());
            manager.Editor!.Field("Name").Text = "Kiste";
            manager.Editor.FamilyBox.Text = "Lager";
            Assert.True(manager.Editor.Length("Etikettbreite").Enter("120"));
            Assert.True(manager.Save(), manager.Message);
            Assert.True(manager.Changed);
            var saved = Assert.Single(state.Stocks.UserEntries);
            Assert.Equal(("Kiste", 120.0), (saved.Name, saved.WidthMm));
            // Eingebaute nur lesen, kopieren geht
            manager.Picker.Select("plakette.roll.100x50");
            Assert.False(manager.Editor!.Editable);
            manager.Duplicate();
            Assert.True(manager.Save(), manager.Message);
            Assert.Equal(2, state.Stocks.UserEntries.Count);

            var exported = temp.File("export.json");
            var (exportBefore, importBefore) = (StockManagerDialog.PickExport, StockManagerDialog.PickImport);
            try
            {
                StockManagerDialog.PickExport = _ => Task.FromResult<string?>(exported);
                await manager.ExportAsync();
                Assert.Equal(2, StockCatalogFile.Read(exported).Stocks.Count);
                manager.Picker.Select(saved.Id);
                Assert.True(manager.Delete());
                Assert.Single(state.Stocks.UserEntries);
                StockManagerDialog.PickImport = _ => Task.FromResult<string?>(exported);
                await manager.ImportAsync();
                Assert.Equal(2, state.Stocks.UserEntries.Count);
                Assert.Contains("Importiert: 1 neu, 1 ersetzt", manager.Message, StringComparison.Ordinal);
            }
            finally
            {
                (StockManagerDialog.PickExport, StockManagerDialog.PickImport) = (exportBefore, importBefore);
            }
        });
    }

    [Fact]
    public void Anzeigeeinheit_des_Etiketts_in_Punkten_mil_und_Pixeln()
    {
        With((state, window, page) =>
        {
            page.Session.Edit(d => d.Setup.DisplayUnit = DisplayUnit.Dots);
            page.Session.Select([]);
            page.Properties.Rebuild();
            Assert.Equal(MeasureUnit.Dots, page.Session.Unit);
            Assert.Equal("800", page.Properties.Field<NumberField>("Breite")!.TextBox.Text);
            Assert.StartsWith("800 × 400 Punkte", page.Summary, StringComparison.Ordinal);
            page.Session.Edit(d => d.Setup.DisplayUnit = DisplayUnit.Mil);
            page.Properties.Rebuild();
            Assert.Equal("3937", page.Properties.Field<NumberField>("Breite")!.TextBox.Text);
            page.Session.Edit(d => d.Setup.DisplayUnit = DisplayUnit.Pixel);
            page.Properties.Rebuild();
            Assert.Equal("378", page.Properties.Field<NumberField>("Breite")!.TextBox.Text);
            Assert.Equal(25.4 / 96, DesignerUnits.ToMm(1, MeasureUnit.Pixel), 9);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Pruefung_im_Designer_mit_Beheben_als_Rueckgaengig_Schritt()
    {
        var document = new LabelDocument();
        document.Items.Add(new TextItem { Id = "t", Name = "Klein", X = 5, Y = 5, Content = "x", FontHeightMm = 1 });
        With((state, window, page) =>
        {
            page.SetCheckVisible(true);
            var issue = Assert.Single(page.Check.List.Issues, i => i.Code == "check.font.tooSmall");
            Assert.Equal("Etikett-Prüfung: 0 Fehler, 1 Warnungen", page.Check.SummaryText);
            Assert.True(page.Check.List.Fix(issue));
            Assert.Equal(1.5, ((TextItem)state.Document.Items[0]).FontHeightMm);
            Assert.Equal("Schrift auf 1,5 mm vergrößern", page.Session.History.UndoDescriptions[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(page.Check.List.Issues);
            page.Session.Undo();
            page.Check.RunNow(allRecords: true);
            Assert.Equal(1, page.Check.FixAll());
            Assert.True(state.Settings.ShowLabelCheck);
            page.SetCheckVisible(false);
            Assert.False(state.Settings.ShowLabelCheck);
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void ZPL_Ansicht_markiert_die_Zeilen_und_eine_Zeile_waehlt_ihr_Objekt()
    {
        var document = new LabelDocument();
        document.Items.Add(new TextItem { Id = "t", X = 5, Y = 5, Content = "Hallo" });
        document.Items.Add(new BarcodeItem { Id = "b", X = 10, Y = 20, Content = "123" });
        With((state, window, page) =>
        {
            page.SetZplVisible(true);
            Assert.True(state.Settings.ShowZplView);
            var preview = page.Zpl.Preview!;
            Assert.Equal(preview.Lines.Length, page.Zpl.Lines.Items.Count);
            page.Session.Select(["t"]);
            Assert.Equal(preview.LinesOf(["t"]), page.Zpl.MarkedLines);
            page.Zpl.ClickLine(preview.LinesOf(["b"])[0]);
            Assert.Equal(["b"], page.Session.Selection);
            Assert.Equal(preview.LinesOf(["b"]), page.Zpl.MarkedLines);
            // Fehler am Etikett statt ZPL
            page.Session.Edit(d => ((BarcodeItem)d.Items[1]).Symbology = Symbology.Ean13);
            page.Zpl.Refresh();
            Assert.Null(page.Zpl.Preview);
            Assert.NotEqual("", page.Zpl.ErrorText);
            page.SetZplVisible(false);
            return Task.CompletedTask;
        }, document);
    }

    [Fact]
    public void Pruefung_vor_dem_Druck_mit_Beheben_und_Abbruch()
    {
        var document = new LabelDocument();
        document.Items.Add(new TextItem { Id = "t", X = 5, Y = 5, Content = "x", FontHeightMm = 1 });
        With(async (state, window, page) =>
        {
            var before = PrintCheck.Confirm;
            try
            {
                CheckList? shown = null;
                PrintCheck.Confirm = (_, list) =>
                {
                    shown = list;
                    Assert.Contains(list.Issues, i => i.Code == "check.font.tooSmall");
                    Assert.True(list.Fix(list.Issues.First(i => i.CanFix)));
                    return Task.FromResult(false);
                };
                Assert.False(await PrintCheck.AllowAsync(window, state, [new PrintCheckTarget(() => state.Document, 0, null, null, new Dictionary<string, string>())], new Core.Data.FixedClock(DateTimeOffset.Now)));
                Assert.NotNull(shown);
                // Behoben im Designer: ein Schritt für Rückgängig
                Assert.Equal(1.5, ((TextItem)state.Document.Items[0]).FontHeightMm);
                Assert.True(page.Session.History.CanUndo);
                Assert.Empty(shown!.Issues);
                // Nichts mehr zu melden: ohne Frage
                PrintCheck.Confirm = (_, _) => throw new InvalidOperationException();
                Assert.True(await PrintCheck.AllowAsync(window, state, [new PrintCheckTarget(() => state.Document, 0, null, null, new Dictionary<string, string>())], new Core.Data.FixedClock(DateTimeOffset.Now)));
                page.Session.Undo();
                state.UpdateSettings(s => s with { CheckBeforePrint = false });
                Assert.True(await PrintCheck.AllowAsync(window, state, [new PrintCheckTarget(() => state.Document, 0, null, null, new Dictionary<string, string>())], new Core.Data.FixedClock(DateTimeOffset.Now)));
            }
            finally
            {
                PrintCheck.Confirm = before;
            }
        }, document);
    }

    [Fact]
    public void Start_und_Strg_L_oeffnen_den_Assistenten()
    {
        With((state, window, page) =>
        {
            int shown = 0;
            state.ShowWizard = (wizard, _) =>
            {
                shown++;
                wizard.Cancel();
                return Task.CompletedTask;
            };
            window.ShowPage("start");
            var start = (StartPage)window.PageFor("start");
            var before = state.Document;
            Click(start.WizardButton);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, shown);
            // UX-004: Abbrechen bleibt auf der Seite und lässt das Etikett, wie es war
            Assert.Equal("start", window.CurrentSlug);
            Assert.Same(before, state.Document);
            window.NewWithWizard();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, shown);
            return Task.CompletedTask;
        });
    }
}
