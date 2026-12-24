// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Core.Settings.Secrets;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Options;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>B18 in der Oberfläche: jede Einstellung wirkt und überlebt einen Neustart; Richtlinien, Hilfe, Beispiele, Ziehen und Ablegen.</summary>
public sealed class OptionsUiTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Das Steuerelement der Seite Einstellungen für eine Einstellung (Tag = Name der Einstellung).</summary>
    private static T Control<T>(SettingsPage page, string property) where T : Control =>
        page.GetLogicalDescendants().OfType<T>().First(c => Equals(c.Tag, property));

    private static Button ButtonWithText(Control root, string text) =>
        root.GetLogicalDescendants().OfType<Button>().First(b =>
            Equals(b.Content, text) || b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == text));

    [Fact]
    public void Einstellungen_der_Optionen_wirken_sofort_und_ueberleben_einen_Neustart()
    {
        var path = _temp.File("einstellungen.json");
        UiSession.Run(() =>
        {
            using (var state = AppState.OpenWith(path))
            {
                var window = new MainWindow(state);
                window.Show();
                try
                {
                    window.ShowPage("einstellungen");
                    Dispatcher.UIThread.RunJobs();
                    var page = (SettingsPage)window.PageFor("einstellungen");

                    Control<CheckBox>(page, nameof(PlaketteSettings.SnapToObjects)).IsChecked = false;
                    Control<CheckBox>(page, nameof(PlaketteSettings.ShowStartPage)).IsChecked = false;
                    Control<CheckBox>(page, nameof(PlaketteSettings.CheckForUpdates)).IsChecked = true;
                    var theme = Control<ComboBox>(page, nameof(PlaketteSettings.RubberBand));
                    theme.SelectedIndex = 1;
                    Control<NumericUpDown>(page, nameof(PlaketteSettings.NewLineThicknessMm)).Value = 1.5m;
                    Control<NumericUpDown>(page, nameof(PlaketteSettings.GridOffsetXMm)).Value = 2m;
                    var prefix = Control<TextBox>(page, nameof(PlaketteSettings.VariablePrefix));
                    prefix.Text = "Feld";
                    prefix.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

                    // sofort wirksam
                    Assert.False(state.Settings.SnapToObjects);
                    Assert.Equal(RubberBandMode.Touching, state.Settings.RubberBand);
                    Assert.Equal("Feld", state.Settings.VariablePrefix);
                }
                finally
                {
                    window.CloseDiscarding();
                }
            }

            // „Neustart“: neuer Zustand aus derselben Datei
            using var again = AppState.OpenWith(path);
            Assert.False(again.Settings.SnapToObjects);
            Assert.False(again.Settings.ShowStartPage);
            Assert.True(again.Settings.CheckForUpdates);
            Assert.Equal(RubberBandMode.Touching, again.Settings.RubberBand);
            Assert.Equal(1.5, again.Settings.NewLineThicknessMm);
            Assert.Equal(2, again.Settings.GridOffsetXMm);
            Assert.Equal("Feld", again.Settings.VariablePrefix);
            // Lage des Fensters beim Schließen gemerkt
            Assert.NotNull(again.Settings.MainWindow);

            var window2 = new MainWindow(again);
            window2.Show();
            try
            {
                window2.ShowPage("einstellungen");
                Dispatcher.UIThread.RunJobs();
                var page = (SettingsPage)window2.PageFor("einstellungen");
                Assert.False(Control<CheckBox>(page, nameof(PlaketteSettings.SnapToObjects)).IsChecked);
                Assert.Equal(1.5m, Control<NumericUpDown>(page, nameof(PlaketteSettings.NewLineThicknessMm)).Value);
                Assert.Equal("Feld", Control<TextBox>(page, nameof(PlaketteSettings.VariablePrefix)).Text);
            }
            finally
            {
                window2.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Richtlinie_sperrt_ihre_Einstellungen_in_der_Oberflaeche()
    {
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("Test", JsonNode.Parse("""
            { "CheckForUpdates": false, "Language": "de", "Theme": "Light", "SnapToObjects": false }
            """)!.AsObject())]);
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false, layers);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                window.ShowPage("einstellungen");
                Dispatcher.UIThread.RunJobs();
                var page = (SettingsPage)window.PageFor("einstellungen");

                Assert.False(page.LanguageBox.IsEnabled);
                Assert.False(Control<ComboBox>(page, nameof(PlaketteSettings.Theme)).IsEnabled);
                Assert.False(Control<CheckBox>(page, nameof(PlaketteSettings.SnapToObjects)).IsEnabled);
                Assert.True(Control<CheckBox>(page, nameof(PlaketteSettings.ShowStartPage)).IsEnabled);
                // Versionsabfrage per Richtlinie aus: kein Schalter, kein „Jetzt prüfen“
                Assert.DoesNotContain(page.GetLogicalDescendants().OfType<CheckBox>(), c => Equals(c.Tag, nameof(PlaketteSettings.CheckForUpdates)));
                Assert.True(UpdateNotice.Forbidden(state));

                // Auch über den Zustand lässt sich ein festgelegter Wert nicht ändern
                state.UpdateSettings(s => s with { Theme = ThemePreference.Dark, SnapToObjects = true, ShowStartPage = false });
                Assert.Equal(ThemePreference.Light, state.Settings.Theme);
                Assert.False(state.Settings.SnapToObjects);
                Assert.False(state.Settings.ShowStartPage);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Darstellung_hell_und_dunkel_wirkt_sofort()
    {
        UiSession.Run(() =>
        {
            var app = Application.Current!;
            var before = app.RequestedThemeVariant;
            using var state = AppState.OpenDemo(strict: false);
            try
            {
                AppOptions.Start(state, new StartOptions(AppMode.Demo));
                state.UpdateSettings(s => s with { Theme = ThemePreference.Dark, Accent = AccentPreference.Plakette });
                Assert.Equal(ThemeVariant.Dark, app.RequestedThemeVariant);
                state.UpdateSettings(s => s with { Theme = ThemePreference.Light });
                Assert.Equal(ThemeVariant.Light, app.RequestedThemeVariant);
                state.UpdateSettings(s => s with { Theme = ThemePreference.System, Accent = AccentPreference.System });
                Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);
            }
            finally
            {
                UI.Theme.ThemeManager.ApplyPreference(ThemePreference.System, AccentPreference.System);
                app.RequestedThemeVariant = before;
            }
        });
    }

    [Fact]
    public void F1_oeffnet_die_Hilfe_zur_aktuellen_Seite()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                window.ShowPage("drucker");
                Dispatcher.UIThread.RunJobs();
                window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                var help = HelpWindow.Current;
                Assert.NotNull(help);
                Assert.Equal("printers", help.CurrentTopic);
                Assert.Equal("Drucker einrichten", help.TopicTitle.Text);
                Assert.NotEmpty(help.TopicBody.Children);

                // Zweites F1 auf einer anderen Seite: dasselbe Fenster springt zum Thema
                window.ShowPage("einstellungen");
                Dispatcher.UIThread.RunJobs();
                window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(help, HelpWindow.Current);
                Assert.Equal("settings", help.CurrentTopic);

                // Suche filtert die Themen
                help.SearchBox.Text = "ADMX";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("admin", help.CurrentTopic);
                help.SearchBox.Text = "gibt es bestimmt nicht xyz";
                Dispatcher.UIThread.RunJobs();
                Assert.True(help.NoMatchText.IsVisible);
                help.Close();
                Assert.Null(HelpWindow.Current);
            }
            finally
            {
                HelpWindow.Current?.Close();
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Hilfetext_wird_in_Absaetze_Aufzaehlungen_und_Zwischentitel_zerlegt()
    {
        UiSession.Run(() =>
        {
            var blocks = HelpWindow.Blocks("Erster Absatz.\n\n## Titel\n\n• eins\n• zwei\n\nLetzter.").ToList();

            Assert.Equal(4, blocks.Count);
            Assert.Equal("Titel", ((TextBlock)blocks[1]).Text);
            Assert.Equal(2, ((StackPanel)blocks[2]).Children.Count);
        });
    }

    [Fact]
    public void Beispiel_von_der_Seite_Start_oeffnet_als_neues_Etikett_und_Begruessung_verschwindet()
    {
        var path = _temp.File("einstellungen.json");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenWith(path);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var start = (StartPage)window.PageFor("start");
                var tile = start.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Tag, "shelf-label-100x50"));
                Click(tile);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("designer", window.CurrentSlug);
                Assert.Null(state.DocumentPath);
                Assert.False(state.IsDirty);
                Assert.Equal(100, state.Document.Setup.WidthMm);
                Assert.Contains(state.Document.Variables, v => v.Name == "Location");

                window.ShowPage("start");
                Dispatcher.UIThread.RunJobs();
                Assert.False(state.Settings.FirstRunDone);
                Click(ButtonWithText(start, "Verstanden"));
                Assert.True(state.Settings.FirstRunDone);
            }
            finally
            {
                window.CloseDiscarding();
            }
            using var again = AppState.OpenWith(path);
            Assert.True(again.Settings.FirstRunDone);
        });
    }

    [Fact]
    public void Aufs_Fenster_gezogenes_Etikett_wird_geoeffnet_andere_Dateien_gemeldet()
    {
        var label = _temp.File("gezogen.plakette");
        LabelFile.Save(new LabelDocument(), label);
        // B12: .txt kann ZPL sein (eingebauter Import) – hier eine Endung, die kein Importer kennt
        var text = _temp.File("notiz.unbekannt");
        File.WriteAllText(text, "x");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            window.Show();
            var notices = new List<string>();
            state.Notice += (_, t) => notices.Add(t);
            try
            {
                WindowOptions.OpenDropped(window, state, text);
                Assert.Contains(notices, n => n.Contains("notiz.unbekannt", StringComparison.Ordinal));
                Assert.False(WindowOptions.CanOpen(text));

                WindowOptions.OpenDropped(window, state, label);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(label, state.DocumentPath);
                Assert.Equal("designer", window.CurrentSlug);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Abgeschaltete_Objektart_laesst_sich_weder_einfuegen_noch_oeffnen()
    {
        var label = _temp.File("rfid.plakette");
        var document = new LabelDocument();
        document.Items.Add(new RfidTagItem());
        LabelFile.Save(document, label);
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { DisabledFeatures = ["object.ellipse", "object.rfid"] });
            var notices = new List<string>();
            state.Notice += (_, t) => notices.Add(t);
            var session = new DesignerSession(state);

            Assert.Null(session.CreateNew(ItemKind.Ellipse));
            Assert.NotNull(session.CreateNew(ItemKind.Rectangle));
            Assert.False(state.OpenFile(label));
            Assert.Equal(2, notices.Count);
            Assert.Contains("rfid", notices[1], StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Zuletzt_geaenderter_Stil_wird_Vorgabe_verschieben_nicht()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.NewDocument();
            var session = new DesignerSession(state);
            session.Attach();
            session.RememberStyles();
            var rectangle = (RectangleItem)session.Insert(session.CreateNew(ItemKind.Rectangle)!);

            session.Edit(_ => rectangle.X += 3);
            Assert.Equal(0.5, state.Settings.NewRectangleThicknessMm);

            session.Edit(_ => rectangle.ThicknessMm = 2.5);
            Assert.Equal(2.5, state.Settings.NewRectangleThicknessMm);
            Assert.Equal(2.5, ((RectangleItem)session.CreateNew(ItemKind.Rectangle)!).ThicknessMm);

            state.UpdateSettings(s => s with { RememberLastStyle = false });
            session.Edit(_ => rectangle.ThicknessMm = 4);
            Assert.Equal(2.5, state.Settings.NewRectangleThicknessMm);
            session.Detach();
        });
    }

    [Fact]
    public void Raster_mit_eigenem_Abstand_und_Versatz_beim_Einfuegen_und_Ziehen()
    {
        Assert.Equal(1.5, DesignerGeometry.Snap(1.2, 1, 0.5));
        Assert.Equal(2.0, DesignerGeometry.Snap(2.1, 1, 0));
        var r = DesignerGeometry.Resize(new RectMm(0, 0, 10, 10), ResizeHandle.BottomRight, 0.6, 0.6, 1, 2, 0, 0);
        Assert.Equal((11.0, 10.0), (r.Width, r.Height));
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.NewDocument(new LabelSetup { WidthMm = 50, HeightMm = 30 });
            state.UpdateSettings(s => s with { SnapToGrid = true, GridMm = 2, GridYMm = 5, GridOffsetXMm = 1, GridOffsetYMm = 0 });
            var session = new DesignerSession(state);
            var line = session.Insert(new LineItem { LengthMm = 10, ThicknessMm = 1 });

            Assert.Equal(1, (line.X - 1) % 2 == 0 ? 1 : 0);
            Assert.Equal(0, line.Y % 5);
            Assert.Equal(5, session.GridYMm);
        });
    }

    [Fact]
    public void Trenner_im_Designer_merken_ihre_Lage()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { Panels = new Dictionary<string, double> { [PanelMemory.LeftKey] = 300, [PanelMemory.RightKey] = 999, [PanelMemory.SplitKey] = 0.25 } });
            var window = new MainWindow(state);
            window.Show();
            try
            {
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                var page = (DesignerPage)window.PageFor("designer");
                Assert.Equal(300, page.BodyGrid.ColumnDefinitions[0].Width.Value);
                Assert.Equal(PanelMemory.MaxRight, page.BodyGrid.ColumnDefinitions[4].Width.Value);
                Assert.Equal(0.25, page.SideGrid.RowDefinitions[0].Height.Value, 3);

                page.BodyGrid.ColumnDefinitions[0].Width = new GridLength(222);
                page.UpdateLayout();
                PanelMemory.Save(state, page.BodyGrid, page.SideGrid);
                Assert.Equal(222, state.Settings.Panels[PanelMemory.LeftKey]);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Geheimer_Wert_wird_nur_geschrieben_und_nie_angezeigt()
    {
        var previous = PlaketteSecrets.Current;
        var store = new ProtectedSecretStore(_temp.File("geheimnisse.json"), null, null);
        PlaketteSecrets.Use(store);
        try
        {
            UiSession.Run(() =>
            {
                using var state = AppState.OpenDemo(strict: false);
                var window = new MainWindow(state);
                window.Show();
                try
                {
                    window.ShowPage("einstellungen");
                    Dispatcher.UIThread.RunJobs();
                    var page = (SettingsPage)window.PageFor("einstellungen");
                    var boxes = page.GetLogicalDescendants().OfType<TextBox>().ToList();
                    // Zwei Felder nur zum Schreiben: Passwort des Proxys, dann der geheime Wert
                    var value = boxes.Last(b => b.PasswordChar == '•');
                    var key = boxes[boxes.IndexOf(value) - 1];
                    key.Text = "erp";
                    value.Text = "s3cr3t";
                    var row = value.GetLogicalAncestors().OfType<WrapPanel>().First();
                    Click(ButtonWithText(row, "Speichern"));

                    Assert.Equal("", value.Text);
                    using (var stored = store.Get("database", "erp")) Assert.Equal("s3cr3t", stored!.Use(s => s.ToString()));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Core.Resources.OptionsStrings.Options_Secrets_Databases + " · erp");
                    Assert.DoesNotContain(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("s3cr3t", StringComparison.Ordinal) == true);

                    Click(ButtonWithText(page, "Entfernen"));
                    Assert.False(store.Contains("database", "erp"));
                }
                finally
                {
                    window.CloseDiscarding();
                }
            });
        }
        finally
        {
            PlaketteSecrets.Use(previous);
        }
    }

    [Fact]
    public void Aussen_geaenderte_Einstellungsdatei_gilt_sofort()
    {
        var path = _temp.File("einstellungen.json");
        File.WriteAllText(path, """{ "GridMm": 1 }""");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenWith(path, watch: true);
            PlaketteSettings? changed = null;
            state.SettingsChanged += (_, now) => changed = now;

            File.WriteAllText(path, """{ "GridMm": 4, "Theme": "Dark" }""");
            Assert.True(state.ReloadSettingsFromDisk() || changed is not null);

            Assert.Equal(4, state.Settings.GridMm);
            Assert.Equal(ThemePreference.Dark, state.Settings.Theme);
            Assert.False(state.ReloadSettingsFromDisk()); // nichts Neues
        });
    }

    [Fact]
    public void Eigenes_Fenster_nur_wenn_schon_ein_Etikett_offen_ist()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            state.UpdateSettings(s => s with { OpenInNewWindow = true });
            // Demo und leeres Etikett: kein neuer Prozess
            Assert.False(AppOptions.StartInNewWindow(state, null));
        });
    }

    [Fact]
    public void Lage_des_Fensters_wird_hergestellt_und_gemerkt()
    {
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            WindowOptions.RestorePlacement(window, new WindowPlacement { X = 30, Y = 40, Width = 1000, Height = 700, Maximized = false });
            window.Show();
            try
            {
                Assert.Equal(1000, window.Width);
                Assert.Equal(700, window.Height);
                var placement = WindowOptions.CurrentPlacement(window, null);
                Assert.NotNull(placement);
                Assert.Equal(1000, placement.Width);
                Assert.False(placement.Maximized);
                // Zu klein: Mindestgröße des Fensters
                WindowOptions.RestorePlacement(window, new WindowPlacement { Width = 10, Height = 10 });
                Assert.Equal(window.MinWidth, window.Width);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Startverhalten_ohne_Seite_Start_beginnt_mit_neuem_Etikett()
    {
        UiSession.Run(() =>
        {
            var path = _temp.File("einstellungen.json");
            File.WriteAllText(path, """{ "ShowStartPage": false }""");
            using var state = AppState.OpenWith(path);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                AppOptions.ShowStart(window, state, new StartOptions(AppMode.Normal));
                Assert.Equal("designer", window.CurrentSlug);

                AppOptions.ShowStart(window, state, new StartOptions(AppMode.Normal) { Page = "info" });
                Assert.Equal("info", window.CurrentSlug);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Auswahlrahmen_ganz_eingeschlossen_oder_beruehrt()
    {
        var rects = new[] { new RectMm(0, 0, 10, 10), new RectMm(8, 8, 10, 10) };
        var frame = new RectMm(-1, -1, 12, 12);

        Assert.Equal([0], DesignerGeometry.FrameSelect(rects, frame));
        Assert.Equal([0, 1], DesignerGeometry.FrameSelect(rects, frame, touching: true));
    }

    [Fact]
    public void Grosser_Druck_fragt_vorher_abgeschalteter_Druckweg_druckt_nicht()
    {
        UiSession.Run(async () =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            var printer = new Core.Printing.PrinterDefinition("f1", "Datei", Core.Printing.PrinterKind.File, _temp.File("x.zpl"));
            var job = new Core.Printing.PrintJob(new LabelDocument(), 600, 2, new Dictionary<string, string>(), new Dictionary<string, long>());
            var asked = new List<string>();
            PrintChecks.Confirm = (_, text) => { asked.Add(text); return Task.FromResult(false); };
            try
            {
                Assert.False(await PrintChecks.AllowAsync(window, state, printer, [job]));
                Assert.Contains("1200", Assert.Single(asked), StringComparison.Ordinal);

                state.UpdateSettings(s => s with { ConfirmPrintAbove = 0 });
                Assert.True(await PrintChecks.AllowAsync(window, state, printer, [job]));
                Assert.Single(asked);

                state.UpdateSettings(s => s with { DisabledFeatures = [Core.Settings.Policies.FeatureSwitches.PrintToFile] });
                Assert.False(await PrintChecks.AllowAsync(window, state, printer, [job]));
                Assert.Single(asked);
            }
            finally
            {
                PrintChecks.Confirm = null;
            }
        });
    }

    [Fact]
    public void Datei_eines_Import_Moduls_oeffnet_als_neues_unbenanntes_Etikett()
    {
        var path = _temp.File("auftrag.sample");
        File.WriteAllLines(path, ["SAMPLE", "text:Hallo"]);
        var catalog = new Core.Extensibility.ModuleCatalog();
        catalog.LoadFrom(AppContext.BaseDirectory);
        var previous = Core.Extensibility.PlaketteModules.Current;
        Core.Extensibility.PlaketteModules.Use(catalog);
        try
        {
            UiSession.Run(() =>
            {
                using var state = AppState.OpenDemo(strict: false);
                var window = new MainWindow(state);
                window.Show();
                var notices = new List<string>();
                state.Notice += (_, t) => notices.Add(t);
                try
                {
                    Assert.True(WindowOptions.CanOpen(path));
                    WindowOptions.OpenDropped(window, state, path);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Null(state.DocumentPath);
                    Assert.True(state.IsDirty);
                    Assert.Single(state.Document.Items);
                    Assert.Contains(notices, n => n.Contains("auftrag.sample", StringComparison.Ordinal));
                }
                finally
                {
                    window.CloseDiscarding();
                }
            });
        }
        finally
        {
            Core.Extensibility.PlaketteModules.Use(previous);
        }
    }

    [Fact]
    public void Zuletzt_verwendete_Etiketten_zeigen_ein_Vorschaubild()
    {
        var label = _temp.File("vorschau.plakette");
        var document = new LabelDocument();
        document.Items.Add(new RectangleItem { WidthMm = 40, HeightMm = 20, ThicknessMm = 2 });
        LabelFile.Save(document, label);
        var path = _temp.File("einstellungen.json");
        SettingsStore.Save(new PlaketteSettings { RecentFiles = [label] }, path);
        StartExtras.TestCache = new Core.Settings.Thumbnails.ThumbnailCache(_temp.File("cache"));
        try
        {
            UiSession.Run(() =>
            {
                using var state = AppState.OpenWith(path);
                var window = new MainWindow(state);
                window.Show();
                try
                {
                    var start = (StartPage)window.PageFor("start");
                    Image? image = null;
                    for (int i = 0; i < 100 && image is null; i++)
                    {
                        Thread.Sleep(50);
                        Dispatcher.UIThread.RunJobs();
                        image = start.RecentPanel.GetLogicalDescendants().OfType<Image>().FirstOrDefault();
                    }
                    Assert.NotNull(image);
                    Assert.Contains(start.RecentPanel.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("100 × 50 mm", StringComparison.Ordinal) == true);

                    // Abgeschaltet: nur das Symbol
                    state.UpdateSettings(s => s with { ShowThumbnails = false });
                    Dispatcher.UIThread.RunJobs();
                    Assert.Empty(start.RecentPanel.GetLogicalDescendants().OfType<Image>());
                }
                finally
                {
                    window.CloseDiscarding();
                }
            });
        }
        finally
        {
            StartExtras.TestCache = null;
        }
    }
}
