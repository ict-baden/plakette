// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Plakette.Core.Model;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>Arbeitsfläche, Werkzeugkasten, Objektbaum und Reiter ohne Bildschirm: je Mausaktion und Tastenkürzel ein Test (B2/B3).</summary>
public sealed class CanvasUiTests
{
    private static RawInputModifiers Command => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    /// <summary>Fenster mit leerem Etikett 100 × 50 mm auf der Seite Designer, Zoom 100 %, Zwischenablage im Speicher.</summary>
    private static (AppState State, MainWindow Window, DesignerPage Page) Open()
    {
        var state = AppState.OpenDemo(strict: false);
        var window = new MainWindow(state) { Width = 1500, Height = 950 };
        window.Show();
        window.ShowPage("designer");
        var page = (DesignerPage)window.PageFor("designer");
        page.Clipboard = new MemoryClipboard();
        state.NewDocument(new LabelSetup { WidthMm = 100, HeightMm = 50 });
        Dispatcher.UIThread.RunJobs();
        page.SetZoom(1, null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (state, window, page);
    }

    private static Point At(MainWindow window, DesignerPage page, double x, double y) =>
        page.Canvas.TranslatePoint(page.Canvas.ToScreen(x, y), window)!.Value;

    private static RectangleItem Box(DesignerPage page, double x, double y, double w = 20, double h = 10)
    {
        var item = (RectangleItem)page.Session.Insert(new RectangleItem { WidthMm = w, HeightMm = h, Filled = true });
        page.Session.Edit(_ => { item.X = x; item.Y = y; });
        return item;
    }

    private static void Run(Action<AppState, MainWindow, DesignerPage> test) => UiSession.Run(() =>
    {
        var (state, window, page) = Open();
        using var owner = state;
        try { test(state, window, page); }
        finally { window.CloseDiscarding(); }
    });

    private static void Drag(MainWindow window, Point from, Point to, RawInputModifiers modifiers = RawInputModifiers.None, int steps = 6)
    {
        window.MouseDown(from, MouseButton.Left, modifiers);
        for (int i = 1; i <= steps; i++) window.MouseMove(from + (to - from) * i / steps, modifiers);
        window.MouseUp(to, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Dreh_Anfasser_dreht_frei_um_die_Mitte_als_ein_Schritt() => Run((state, window, page) =>
    {
        var rect = Box(page, 40, 20);
        page.Session.Select([rect.Id]);
        Dispatcher.UIThread.RunJobs();
        int steps = page.Session.History.UndoCount;
        var bounds = page.Session.ModelBoundsOf(rect);
        var top = page.Canvas.ToScreen(bounds);
        var handle = page.Canvas.TranslatePoint(new Point(top.Center.X, top.Y - 22), window)!.Value;
        var center = page.Canvas.TranslatePoint(top.Center, window)!.Value;
        // Nach rechts ziehen: 90° (rastet bei der Vierteldrehung ein)
        Drag(window, handle, center + new Vector(80, 2));
        Assert.Equal(90, rect.Angle);
        Assert.Equal(steps + 1, page.Session.History.UndoCount);
        Assert.Equal("Rechteck 1 drehen", page.Session.History.UndoDescriptions[0]);
        var after = page.Session.ModelBoundsOf(rect);
        Assert.Equal(bounds.CenterX, after.CenterX, 1e-3);
        // Frei: schräg nach rechts oben ≈ 45°
        var now = page.Canvas.ToScreen(after);
        handle = page.Canvas.TranslatePoint(new Point(now.Center.X, now.Y - 22), window)!.Value;
        Drag(window, handle, center + new Vector(60, -60));
        Assert.InRange(rect.Angle, 44, 46);
    });

    [Fact]
    public void Strg_Klick_auf_einen_Anfasser_setzt_den_Ankerpunkt() => Run((state, window, page) =>
    {
        var rect = Box(page, 40, 20);
        page.Session.Select([rect.Id]);
        Dispatcher.UIThread.RunJobs();
        var screen = page.Canvas.ToScreen(page.Session.ModelBoundsOf(rect)).Inflate(1.5);
        var corner = page.Canvas.TranslatePoint(screen.BottomRight, window)!.Value;
        window.MouseDown(corner, MouseButton.Left, Command);
        window.MouseUp(corner, MouseButton.Left, Command);
        Assert.Equal(AnchorPoint.BottomRight, rect.Anchor);
        Assert.Equal((60.0, 30.0), (rect.X, rect.Y));
    });

    [Fact]
    public void Anfasser_aendern_die_Groesse_mit_Umschalt_im_Seitenverhaeltnis() => Run((state, window, page) =>
    {
        state.View.Snap = SnapMode.None;
        var rect = Box(page, 10, 10, 20, 10);
        page.Session.Select([rect.Id]);
        Dispatcher.UIThread.RunJobs();
        var screen = page.Canvas.ToScreen(page.Session.ModelBoundsOf(rect)).Inflate(1.5);
        // Rechte Kante (Kantenmitte)
        var right = page.Canvas.TranslatePoint(new Point(screen.Right, screen.Center.Y), window)!.Value;
        Drag(window, right, right + new Vector(10 * page.Canvas.PixelsPerMm, 0));
        Assert.Equal(30, rect.WidthMm, 0.05);
        Assert.Equal(10, rect.HeightMm);
        // Ecke unten rechts mit Umschalt: Verhältnis 3 : 1 bleibt
        screen = page.Canvas.ToScreen(page.Session.ModelBoundsOf(rect)).Inflate(1.5);
        var corner = page.Canvas.TranslatePoint(screen.BottomRight, window)!.Value;
        Drag(window, corner, corner + new Vector(30 * page.Canvas.PixelsPerMm, 2 * page.Canvas.PixelsPerMm), RawInputModifiers.Shift);
        Assert.Equal(60, rect.WidthMm, 0.1);
        Assert.Equal(20, rect.HeightMm, 0.1);
        // „Seitenverhältnis beibehalten“ am Objekt wirkt ohne Umschalt
        page.Session.Edit(_ => rect.KeepAspectRatio = true);
        screen = page.Canvas.ToScreen(page.Session.ModelBoundsOf(rect)).Inflate(1.5);
        right = page.Canvas.TranslatePoint(new Point(screen.Right, screen.Center.Y), window)!.Value;
        Drag(window, right, right - new Vector(30 * page.Canvas.PixelsPerMm, 0));
        Assert.Equal(30, rect.WidthMm, 0.1);
        Assert.Equal(10, rect.HeightMm, 0.1);
    });

    [Fact]
    public void Ziehen_faengt_an_Objekten_und_Umschalt_haelt_die_Richtung() => Run((state, window, page) =>
    {
        var target = Box(page, 50, 30, 20, 10);
        var rect = Box(page, 10, 10, 20, 10);
        page.Session.Select([]);
        Dispatcher.UIThread.RunJobs();
        double s = page.Canvas.PixelsPerMm;
        // Rechte Kante (30) nach 49,4: fängt an der linken Kante des Ziels (50)
        var from = At(window, page, 20, 15);
        Drag(window, from, from + new Vector(19.4 * s, 4.3 * s));
        Assert.Equal(30, rect.X, 1e-6);
        // Umschalt: nur waagerecht
        from = At(window, page, 35, 15);
        Drag(window, from, from + new Vector(-7.6 * s, 3 * s), RawInputModifiers.Shift);
        Assert.Equal(15, rect.Y, 1e-6);
        _ = target;
    });

    [Fact]
    public void Strg_Mausrad_zoomt_stufenlos_um_die_Maus_und_Zoomfeld_nimmt_Werte() => Run((state, window, page) =>
    {
        var at = At(window, page, 50, 25);
        window.MouseWheel(at, new Vector(0, 1), Command);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1.2, page.Canvas.Zoom, 6);
        window.MouseWheel(at, new Vector(0, -1), Command);
        Assert.Equal(1, page.Canvas.Zoom, 2);
        page.ZoomBox.Text = "250 %";
        page.ZoomBox.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(2.5, page.Canvas.Zoom, 6);
        page.ZoomBox.Text = "99999";
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(LabelCanvas.MaxZoom, page.Canvas.Zoom);
        Click(page.ZoomOutButton);
        Assert.Equal(30 / 1.1, page.Canvas.Zoom, 2);
        page.SetZoom(0.01, null);
        Assert.Equal(LabelCanvas.MinZoom, page.Canvas.Zoom);
        Assert.Equal("10 %", page.ZoomBox.Text);
    });

    [Fact]
    public void Leertaste_und_Ziehen_verschiebt_die_Ansicht() => Run((state, window, page) =>
    {
        page.SetZoom(5, null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        page.CanvasScroller.Offset = new Vector(200, 200);
        var before = page.CanvasScroller.Offset;
        page.Canvas.Focus();
        var at = page.CanvasScroller.TranslatePoint(new Point(200, 150), window)!.Value;
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Drag(window, at, at + new Vector(-60, -40));
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Assert.Equal(before.X + 60, page.CanvasScroller.Offset.X, 1);
        Assert.Equal(before.Y + 40, page.CanvasScroller.Offset.Y, 1);
        Assert.Empty(state.Document.Items);
    });

    [Fact]
    public void Werkzeugkasten_Klick_Klick_Rahmen_aufziehen_und_aus_dem_Kasten_ziehen() => Run((state, window, page) =>
    {
        var toolbox = page.ToolboxPanel;
        Click(toolbox.ButtonFor(ItemKind.Rectangle));
        Assert.NotNull(page.Canvas.Tool);
        var at = At(window, page, 10, 10);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        var rect = Assert.IsType<RectangleItem>(Assert.Single(state.Document.Items));
        Assert.Equal((10.0, 10.0), (rect.X, rect.Y));
        Assert.Null(page.Canvas.Tool);

        // Rahmen aufziehen: das Objekt bekommt die Größe
        Click(toolbox.ButtonFor(ItemKind.Ellipse));
        Drag(window, At(window, page, 40, 10), At(window, page, 70, 30));
        var ellipse = Assert.IsType<EllipseItem>(state.Document.Items[^1]);
        Assert.Equal((30.0, 20.0), (ellipse.WidthMm, ellipse.HeightMm));

        // Aus dem Werkzeugkasten auf die Fläche ziehen
        var button = toolbox.ButtonFor(ItemKind.Barcode);
        var start = button.TranslatePoint(new Point(10, 10), window)!.Value;
        Drag(window, start, At(window, page, 20, 30));
        var barcode = Assert.IsType<BarcodeItem>(state.Document.Items[^1]);
        Assert.Equal((20.0, 30.0), (barcode.X, barcode.Y));

        // Esc bricht ein gewähltes Werkzeug ab
        Click(toolbox.ButtonFor(ItemKind.Line));
        page.Canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(page.Canvas.Tool);
        Assert.Equal(3, state.Document.Items.Count);
    });

    [Fact]
    public void Schnell_Datenquelle_waehlt_oder_legt_eine_Variable_an() => Run((state, window, page) =>
    {
        var flyout = new MenuFlyout();
        page.ToolboxPanel.FillQuickMenu(flyout, ItemKind.Text);
        var pick = (MenuItem)flyout.Items[0]!;
        Assert.False(((MenuItem)pick.Items[0]!).IsEnabled); // noch keine Variable
        var create = (MenuItem)flyout.Items[1]!;
        Click((MenuItem)create.Items[1]!); // Zähler
        var text = Assert.IsType<TextItem>(Assert.Single(state.Document.Items));
        var counter = Assert.IsType<Core.Data.CounterVariable>(Assert.Single(state.Document.Variables));
        Assert.Equal("{" + counter.Name + "}", text.Content);
        page.Session.Undo();
        Assert.Empty(state.Document.Items);
        Assert.Empty(state.Document.Variables); // ein Schritt für beides
        page.Session.Redo();
        page.ToolboxPanel.FillQuickMenu(flyout, ItemKind.Barcode);
        Click((MenuItem)((MenuItem)flyout.Items[0]!).Items[0]!);
        Assert.Equal("{" + counter.Name + "}", Assert.IsType<BarcodeItem>(state.Document.Items[^1]).Content);
    });

    [Fact]
    public void Text_direkt_bearbeiten_mit_F2_und_Strg_Doppelklick() => Run((state, window, page) =>
    {
        var text = (TextItem)page.Session.Insert(DesignerSession.Create(ItemKind.Text));
        page.Canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var editor = Assert.IsType<TextBox>(page.InlineEditor);
        Assert.Equal("Text", editor.Text);
        Assert.False(string.IsNullOrEmpty(editor.PlaceholderText));
        editor.Text = "Lot 42";
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(page.InlineEditor);
        Assert.Equal("Lot 42", text.Content);
        Assert.Equal("Textinhalt setzen", page.Session.History.UndoDescriptions[0]);

        // Strg+Doppelklick öffnet den Editor ebenso, Esc beendet
        var center = page.Canvas.TranslatePoint(page.Canvas.ToScreen(page.Session.ModelBoundsOf(text)).Center, window)!.Value;
        window.MouseDown(center, MouseButton.Left, Command);
        window.MouseUp(center, MouseButton.Left, Command);
        window.MouseDown(center, MouseButton.Left, Command);
        window.MouseUp(center, MouseButton.Left, Command);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(page.InlineEditor);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(page.InlineEditor);
    });

    [Fact]
    public void Doppelklick_auf_eine_Gruppe_waehlt_das_Mitglied_und_Esc_verlaesst_sie() => Run((state, window, page) =>
    {
        var a = Box(page, 10, 10);
        var b = Box(page, 40, 10);
        page.Session.Select([a.Id, b.Id]);
        var group = page.Session.GroupSelection()!;
        Dispatcher.UIThread.RunJobs();
        var onA = At(window, page, 15, 15);
        window.MouseDown(onA, MouseButton.Left);
        window.MouseUp(onA, MouseButton.Left);
        Assert.Equal([group.Id], page.Session.Selection);
        window.MouseDown(onA, MouseButton.Left);
        window.MouseUp(onA, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(group, page.Session.EnteredGroup);
        Assert.Equal([a.Id], page.Session.Selection);
        page.Canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(page.Session.EnteredGroup);
        Assert.Equal([group.Id], page.Session.Selection);
        // Alt+Klick wählt ein Mitglied direkt
        window.MouseDown(At(window, page, 45, 15), MouseButton.Left, RawInputModifiers.Alt);
        window.MouseUp(At(window, page, 45, 15), MouseButton.Left, RawInputModifiers.Alt);
        Assert.Equal([b.Id], page.Session.Selection);
    });

    [Fact]
    public void Tastenkuerzel_der_Flaeche() => Run((state, window, page) =>
    {
        var a = Box(page, 10, 10);
        var b = Box(page, 40, 10);
        var c = Box(page, 70, 10);
        page.Canvas.Focus();
        page.Session.Select([a.Id]);
        window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
        Assert.Equal([b, a, c], state.Document.Items);
        window.KeyPressQwerty(PhysicalKey.PageUp, Command);
        Assert.Equal([b, c, a], state.Document.Items);
        window.KeyPressQwerty(PhysicalKey.PageDown, Command);
        Assert.Equal([a, b, c], state.Document.Items);
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        Assert.Equal([a, b, c], state.Document.Items); // schon ganz hinten

        // Tab / Umschalt+Tab
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.Equal([b.Id], page.Session.Selection);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal([a.Id], page.Session.Selection);

        // Umschalt+Pfeil ändert die Größe, Strg+Umschalt fein
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift | Command);
        Assert.Equal((21.0, 10.1), (a.WidthMm, a.HeightMm));

        // Strg+A, Strg+G, Strg+Umschalt+G
        window.KeyPressQwerty(PhysicalKey.A, Command);
        window.KeyPressQwerty(PhysicalKey.G, Command);
        var group = Assert.IsType<GroupItem>(Assert.Single(state.Document.Items));
        window.KeyPressQwerty(PhysicalKey.G, Command | RawInputModifiers.Shift);
        Assert.Equal(3, state.Document.Items.Count);
        Assert.DoesNotContain(group, state.Document.Items);

        // Strg+R dreht, Strg+Umschalt+L sperrt (Strg+L ist immer der Assistent, UX-004)
        page.Session.Select([c.Id]);
        window.KeyPressQwerty(PhysicalKey.R, Command);
        Assert.Equal(90, c.Angle);
        window.KeyPressQwerty(PhysicalKey.L, Command | RawInputModifiers.Shift);
        Assert.True(c.Locked);

        // F4 blendet die Eigenschaften aus und ein
        window.KeyPressQwerty(PhysicalKey.F4, RawInputModifiers.None);
        Assert.False(page.PropertyScroller.IsVisible);
        window.KeyPressQwerty(PhysicalKey.F4, RawInputModifiers.None);
        Assert.True(page.PropertyScroller.IsVisible);

        // Strg+0 passt ein, Strg+Num+ vergrößert
        window.KeyPressQwerty(PhysicalKey.NumPadAdd, Command);
        Assert.True(page.Canvas.Zoom > 1);
        window.KeyPressQwerty(PhysicalKey.Digit0, Command);
        Assert.Equal(Math.Round(page.Canvas.Zoom * 10) / 10, page.Canvas.Zoom, 9);
    });

    [Fact]
    public void Kopieren_Einfuegen_an_der_Maus_und_Format_uebertragen_mit_der_Tastatur() => UiSession.Run(async () =>
    {
        var (state, window, page) = Open();
        using var owner = state;
        try
        {
            var a = Box(page, 10, 10);
            page.Session.Select([a.Id]);
            page.Canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.C, Command);
            await Plakette.UI.Ui.IdleAsync();
            var clipboard = (MemoryClipboard)page.Clipboard;
            Assert.NotNull(clipboard.Content.Items);
            // Maus über der Fläche: dort einfügen
            window.MouseMove(At(window, page, 60, 30));
            window.KeyPressQwerty(PhysicalKey.V, Command);
            await Plakette.UI.Ui.IdleAsync();
            Dispatcher.UIThread.RunJobs();
            var copy = Assert.IsType<RectangleItem>(state.Document.Items[^1]);
            Assert.NotSame(a, copy);
            Assert.Equal((60.0, 30.0), (copy.X, copy.Y));
            // Ausschneiden
            window.KeyPressQwerty(PhysicalKey.X, Command);
            await Plakette.UI.Ui.IdleAsync();
            Assert.Single(state.Document.Items);

            // Fremder Text wird ein Textobjekt
            clipboard.Content = new ClipboardContent(Text: "Hallo");
            await page.PasteAsync(null);
            Assert.Equal("Hallo", Assert.IsType<TextItem>(state.Document.Items[^1]).Content);

            // Format: Strg+Umschalt+C am Rechteck, Strg+Umschalt+V an einem anderen
            page.Session.Edit(_ => a.Inverted = true);
            var b = Box(page, 40, 30);
            page.Session.Select([a.Id]);
            window.KeyPressQwerty(PhysicalKey.C, Command | RawInputModifiers.Shift);
            page.Session.Select([b.Id]);
            window.KeyPressQwerty(PhysicalKey.V, Command | RawInputModifiers.Shift);
            Assert.True(((RectangleItem)page.Session.Find(b.Id)!.Item).Inverted);

            // Pinsel: Knopf, dann Klick auf ein Objekt; Esc beendet
            var c = Box(page, 70, 5);
            page.Session.Select([a.Id]);
            page.FormatPainterButton.IsChecked = true;
            page.FormatPainterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(page.Canvas.FormatPainterArmed);
            window.MouseDown(At(window, page, 75, 10), MouseButton.Left);
            window.MouseUp(At(window, page, 75, 10), MouseButton.Left);
            Assert.True(((RectangleItem)page.Session.Find(c.Id)!.Item).Inverted);
            page.Canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(page.Canvas.FormatPainterArmed);
            Assert.False(page.FormatPainterButton.IsChecked);
        }
        finally
        {
            window.CloseDiscarding();
        }
    });

    [Fact]
    public void Hilfslinie_aus_dem_Lineal_ziehen_und_zurueck_entfernen() => Run((state, window, page) =>
    {
        var ruler = page.TopRuler.TranslatePoint(new Point(200, 10), window)!.Value;
        var into = At(window, page, 30, 20);
        Drag(window, ruler, into);
        var guide = Assert.Single(page.Session.Guides);
        Assert.True(guide.Horizontal);
        Assert.Equal(20, guide.PositionMm, 0.5);
        // Ziehen der Linie zurück aufs Lineal entfernt sie
        var onGuide = At(window, page, 70, guide.PositionMm);
        Drag(window, onGuide, ruler);
        Assert.Empty(page.Session.Guides);
        // Aus dem linken Lineal: senkrecht
        Drag(window, page.LeftRuler.TranslatePoint(new Point(10, 200), window)!.Value, At(window, page, 40, 25));
        Assert.False(Assert.Single(page.Session.Guides).Horizontal);
    });

    [Fact]
    public void Ueberfahren_zeigt_Name_und_Datenquelle() => Run((state, window, page) =>
    {
        page.Session.AddVariable(VariableKind.Prompt);
        var name = state.Document.Variables[0].Name;
        var text = (TextItem)page.Session.Insert(new TextItem { Content = "{" + name + "}" });
        page.Session.Select([]);
        Dispatcher.UIThread.RunJobs();
        var center = page.Canvas.TranslatePoint(page.Canvas.ToScreen(page.Session.ModelBoundsOf(text)).Center, window)!.Value;
        window.MouseMove(center);
        Assert.Same(text, page.Canvas.HoverItem);
        var tip = Assert.IsType<string>(ToolTip.GetTip(page.Canvas));
        Assert.Contains("Objektname: Text 1", tip);
        Assert.Contains("Datenquelle: " + name, tip);
        Assert.Contains(ObjectMarker.DataSource, LabelCanvas.Markers(page.Session, text, state.View, lockedOnly: false));
        state.View.ShowPrinterElements = true;
        Assert.Contains(ObjectMarker.PrinterElement, LabelCanvas.Markers(page.Session, text, state.View, lockedOnly: false));
        Assert.Contains(PositionTextPrefix(), page.PositionText.Text);
    });

    private static string PositionTextPrefix() => "X ";

    [Fact]
    public void Namen_stehen_nur_an_Auswahl_und_Maus_oder_mit_dem_Marker_an_allen() => Run((state, window, page) =>
    {
        string[] Named() => page.Canvas.NamedItems().Select(i => page.Session.DisplayName(i.Item)).Order().ToArray();
        var a = Box(page, 10, 10);
        var b = Box(page, 50, 10);
        var c = Box(page, 10, 30);
        page.Session.Edit(_ => { a.Name = "A"; b.Name = "B"; c.Name = "C"; });
        page.Session.Select([]);
        window.MouseMove(At(window, page, 90, 45));
        Dispatcher.UIThread.RunJobs();
        Assert.False(state.View.ShowNames);
        Assert.Empty(Named());

        page.Session.Select([b.Id]);
        Assert.Equal(["B"], Named());
        window.MouseMove(At(window, page, 15, 35));
        Assert.Equal(["B", "C"], Named());
        window.MouseMove(At(window, page, 55, 15)); // die Maus über dem gewählten: einmal
        Assert.Equal(["B"], Named());

        // In einer Gruppe bekommt das gewählte Objekt seinen Namen, die übrigen nicht
        window.MouseMove(At(window, page, 90, 45));
        page.Session.Select([a.Id, b.Id]);
        page.Session.GroupSelection();
        page.Session.EnterGroup((GroupItem)page.Session.SingleItem!);
        page.Session.Select([a.Id]);
        Assert.Equal(["A"], Named());

        // Mit dem Marker (Ansicht › Objektmarker) an allen der obersten Ebene
        page.Session.Select([]);
        state.View.ShowNames = true;
        state.View.Notify();
        Assert.True(state.Settings.ShowNameMarker);
        Assert.Equal(2, Named().Length); // Gruppe und C
        // Wer den Marker eingeschaltet hat oder ihn vorgegeben bekommt, behält ihn
        state.UpdateSettings(s => s with { ShowNameMarker = false });
        Assert.Empty(Named());
    });

    [Fact]
    public void Beim_Demo_Etikett_verdeckt_kein_Name_das_Etikett() => UiSession.Run(() =>
    {
        using var state = AppState.OpenDemo(strict: false);
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        try
        {
            var page = (DesignerPage)window.PageFor("designer");
            Assert.True(page.Session.Items.Count > 5);
            Assert.Empty(page.Canvas.NamedItems());
        }
        finally { window.CloseDiscarding(); }
    });

    [Fact]
    public void Objektbaum_zeigt_Ebenen_Gruppen_und_Schalter_und_ordnet_per_Ziehen() => Run((state, window, page) =>
    {
        var a = Box(page, 10, 10);
        var b = Box(page, 40, 10);
        var layer = page.Session.AddLayer();
        var c = Box(page, 70, 10);
        Dispatcher.UIThread.RunJobs();
        // Ebenen oben zuerst, darin das oberste Objekt zuerst
        var rows = page.Tree.Rows.ToList();
        Assert.Equal([layer, c.Id, page.Session.Layers[0], b.Id, a.Id], rows.Select(r => r.Tag));
        Assert.Equal([0, 1, 0, 1, 1], rows.Select(r => r.Depth));

        // Auge im Baum: Objekt unsichtbar (ein Schritt)
        var row = page.Tree.RowGrid(b.Id)!;
        var eye = ((StackPanel)row.Children[3]).Children.OfType<Button>().First();
        Click(eye);
        Assert.False(b.Visible);

        // Ziehen: a auf die obere Ebene, dann b in eine Gruppe
        Assert.True(page.Tree.Drop(a.Id, layer));
        Assert.Equal(layer.Id, a.LayerId);
        page.Session.Select([a.Id, c.Id]);
        var group = page.Session.GroupSelection()!;
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.Tree.Drop(b.Id, group.Id));
        Assert.Contains(b, group.Items);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, page.Tree.Rows.First(r => Equals(r.Tag, b.Id)).Depth); // Ebene › Gruppe › Objekt

        // Auswahl in beide Richtungen
        page.Session.Select([c.Id]);
        Assert.Single(page.ObjectList.SelectedItems!);
        page.ObjectList.SelectedItems!.Clear();
        page.ObjectList.SelectedItems.Add(page.Tree.RowOf(layer)!);
        Assert.Same(layer, page.Session.SelectedLayer);
        Assert.NotNull(page.Properties.Field<CheckField>("Nur Entwurf (nie gedruckt oder exportiert)"));

        // Zuklappen der Ebene
        page.Tree.Toggle("layer:" + layer.Id);
        Assert.DoesNotContain(page.Tree.Rows, r => Equals(r.Tag, group.Id));

        // Ebene umbenennen mit F2 (in der Liste)
        window.UpdateLayout();
        page.Tree.ContainerOf(layer)!.Focus();
        window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var box = Assert.IsType<TextBox>(page.RenameBox);
        box.Text = "Logo";
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.Equal("Logo", layer.Name);
    });

    [Fact]
    public void Kontextmenues_der_Flaeche_des_Objekts_und_der_Ebene() => Run((state, window, page) =>
    {
        static List<string> Headers(ItemCollection items) => items.OfType<MenuItem>().Select(m => (string)m.Header!).ToList();
        var empty = Headers(page.CanvasMenu().Items);
        Assert.Contains("Einfügen", empty);
        Assert.Contains("Alles auswählen", empty);
        Assert.Contains("Ausrichten und Raster", empty);
        Assert.Contains("Objektmarker", empty);
        Assert.Contains("Zoom", empty);

        var a = Box(page, 10, 10);
        var b = Box(page, 40, 10);
        page.Session.Select([a.Id, b.Id]);
        var multiple = Headers(page.CanvasMenu().Items);
        foreach (var expected in new[] { "Eigenschaften", "Ausschneiden", "Kopieren", "Löschen", "Anordnen", "Sperren", "Ausrichten", "Gruppieren" })
            Assert.Contains(expected, multiple);

        var layer = page.Session.AddLayer();
        var menu = new ContextMenu();
        page.FillTreeMenu(menu.Items);
        var layerMenu = Headers(menu.Items);
        foreach (var expected in new[] { "Neue Ebene", "Kopieren", "Einfügen", "Duplizieren", "Umbenennen", "Andere Ebenen ausblenden", "Alle Ebenen einblenden",
            "Andere Ebenen sperren", "Alle Ebenen entsperren", "Nach oben", "Nach unten", "Nach unten zusammenführen", "Sichtbare, ungesperrte Ebenen zusammenführen",
            "Ebene löschen", "Eigenschaften" })
            Assert.Contains(expected, layerMenu);
        Click(menu.Items.OfType<MenuItem>().Single(m => (string)m.Header! == "Nach unten"));
        Assert.Same(layer, page.Session.Layers[0]);
    });

    [Fact]
    public void Reiter_neu_wechseln_schliessen_und_Seiten_umschalten() => Run((state, window, page) =>
    {
        Box(page, 10, 10);
        Assert.Single(page.Tabs.TabControls);
        window.KeyPressQwerty(PhysicalKey.N, Command | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, page.Tabs.TabControls.Count);
        Assert.Empty(state.Document.Items);
        // Klick auf den ersten Reiter wechselt
        window.UpdateLayout();
        var first = page.Tabs.TabControls[0];
        var point = first.TranslatePoint(new Point(first.Bounds.Width / 2, first.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(state.Document.Items);
        Assert.Equal("Unbenannt *", ((TextBlock)((StackPanel)page.Tabs.TabControls[0].Child!).Children[0]).Text);
        // Strg+Tab zum nächsten, Strg+F4 schließt (ohne Änderungen ohne Rückfrage)
        window.KeyPressQwerty(PhysicalKey.Tab, Command);
        Assert.Empty(state.Document.Items);
        window.KeyPressQwerty(PhysicalKey.F4, Command);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(page.Tabs.TabControls);
        Assert.Single(state.Document.Items);

        // Seiten: Rückseite anlegen, umschalten
        page.Session.AddPage(PageRole.Body, PageSide.Back);
        Dispatcher.UIThread.RunJobs();
        var toggles = page.Pages.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>().ToList();
        Assert.Equal(2, toggles.Count);
        Assert.Empty(page.Session.Items);
        toggles[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(page.Session.IsMainPage);
        Assert.Single(page.Session.Items);
    });

    [Fact]
    public void Rueckgaengig_Liste_macht_mehrere_Schritte_und_Ansicht_drehen() => Run((state, window, page) =>
    {
        Box(page, 10, 10);
        Box(page, 40, 10);
        var flyout = (MenuFlyout)page.UndoListButton.Flyout!;
        flyout.ShowAt(page.UndoListButton);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, flyout.Items.Count);
        Click((MenuItem)flyout.Items[2]!);
        Assert.Single(state.Document.Items);
        flyout.Hide();

        page.RotateView();
        Assert.Equal(90, page.ViewAngle);
        Assert.True(page.TopRuler.Reversed);
        Assert.False(page.LeftRuler.Reversed);
        // Klicks treffen das Objekt auch in der gedrehten Ansicht
        var item = state.Document.Items[0];
        var center = page.Canvas.TranslatePoint(page.Canvas.ToScreen(page.Session.ModelBoundsOf(item)).Center, window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Assert.Equal([item.Id], page.Session.Selection);
        Assert.NotNull(page.TopRuler.Mark);
        for (int i = 0; i < 3; i++) page.RotateView();
        Assert.Equal(0, page.ViewAngle);
    });

    [Fact]
    public void Mehrfachauswahl_zeigt_gemeinsame_Eigenschaften_und_aendert_alle() => Run((state, window, page) =>
    {
        var a = Box(page, 10, 10);
        var b = Box(page, 40, 20);
        page.Session.Select([a.Id, b.Id]);
        var x = page.Properties.Field<NumberField>("X (links)")!;
        Assert.Equal("", x.TextBox.Text); // verschieden
        var y = page.Properties.Field<NumberField>("Y (oben)")!;
        y.TextBox.Focus();
        y.TextBox.Text = "5";
        y.Commit();
        Assert.Equal((5.0, 5.0), (a.Y, b.Y));
        page.Properties.Field<CheckField>("Druckbar")!.CheckBox.IsChecked = false;
        Assert.False(a.Printable || b.Printable);
        Assert.NotNull(page.Properties.Field<NumberField>("Breite")); // gleiche Art: ihre Maße
    });

    [Fact]
    public void Befehlspalette_mit_Strg_K_filtert_und_fuehrt_aus() => Run((state, window, page) =>
    {
        var a = Box(page, 10, 10);
        var b = Box(page, 40, 10);
        page.Session.Select([a.Id, b.Id]);
        page.Canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.K, Command);
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.Palette.IsOpen);
        page.Palette.Search.Text = "grupp";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Gruppieren", page.Palette.Shown[0].Name);
        Assert.Contains(page.Palette.Shown, c => c.Name == "Gruppierung aufheben");
        page.Palette.RunSelected();
        Assert.False(page.Palette.IsOpen);
        Assert.IsType<GroupItem>(Assert.Single(state.Document.Items));
        // Mehrere Wörter: alle müssen vorkommen
        Assert.Equal(["Neues Objekt: Barcode"], Plakette.UI.Designer.CommandPalette.Match(page.PaletteCommands(), "neu barc").Select(c => c.Name));
        Assert.Empty(Plakette.UI.Designer.CommandPalette.Match(page.PaletteCommands(), "gibtesnicht"));
    });

    [Fact]
    public void Zoom_Schieberegler_Drucken_Knopf_und_ausgegraute_Eintraege_im_Leeren() => Run((state, window, page) =>
    {
        Assert.Equal(0, DesignerPage.ZoomToSlider(LabelCanvas.MinZoom), 9);
        Assert.Equal(1, DesignerPage.ZoomToSlider(LabelCanvas.MaxZoom), 9);
        Assert.Equal(1, DesignerPage.SliderToZoom(DesignerPage.ZoomToSlider(1)), 9);
        page.ZoomSlider.Value = DesignerPage.ZoomToSlider(5);
        Assert.Equal(5, page.Canvas.Zoom, 2);
        page.SetZoom(0.5, null);
        Assert.Equal(DesignerPage.ZoomToSlider(0.5), page.ZoomSlider.Value, 6);

        var menu = page.CanvasMenu().Items.OfType<MenuItem>().ToList();
        Assert.False(menu.Single(m => (string)m.Header! == "Kopieren").IsEnabled);
        Assert.False(menu.Single(m => (string)m.Header! == "Löschen").IsEnabled);
        Assert.True(menu.Single(m => (string)m.Header! == "Einfügen").IsEnabled);

        Click(page.PrintButton);
        Assert.Equal("drucken", window.CurrentSlug);
    });

    [Fact]
    public void Neu_laden_holt_die_Datei_zurueck() => UiSession.Run(async () =>
    {
        using var temp = new TestSupport.TempFolder();
        var (state, window, page) = Open();
        using var owner = state;
        try
        {
            Box(page, 10, 10);
            var path = Path.Combine(temp.Path, "neu.plakette");
            Assert.True(state.SaveTo(path));
            Box(page, 40, 10);
            Assert.Equal(2, state.Document.Items.Count);
            state.AskUnsaved = () => Task.FromResult(UnsavedChoice.Discard);
            Assert.True(await state.ReloadAsync());
            Assert.Single(state.Document.Items);
            Assert.False(state.IsDirty);
            state.NewTab();
            Assert.False(await state.ReloadAsync()); // ohne Datei nichts
        }
        finally
        {
            window.CloseDiscarding();
        }
    });
}
