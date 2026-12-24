// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Designer;
using Plakette.UI.Pages;

namespace Plakette.Tests.Ui;

/// <summary>Der Designer ohne Bildschirm (Avalonia.Headless): Ablauf aus Spezifikation §11, Maus, Tastatur, Eingaben.</summary>
public sealed class DesignerUiTests
{
    private static RawInputModifiers Command => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    /// <summary>Fenster mit Demo-Zustand auf der Seite Designer.</summary>
    private static (AppState State, MainWindow Window, DesignerPage Page) Open()
    {
        var state = AppState.OpenDemo(strict: false);
        var window = new MainWindow(state) { Width = 1400, Height = 900 };
        window.Show();
        window.ShowPage("designer");
        Dispatcher.UIThread.RunJobs();
        return (state, window, (DesignerPage)window.PageFor("designer"));
    }

    /// <summary>Text in ein Eingabefeld der Eigenschaften tippen und das Feld verlassen.</summary>
    private static void Type(TextBoxField field, string text)
    {
        field.TextBox.Focus();
        field.TextBox.Text = text;
        field.Commit();
    }

    [Fact]
    public void Start_neues_Etikett_Text_einfuegen_Eigenschaft_aendern_Rueckgaengig()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                // Start → neues Etikett
                window.ShowPage("start");
                var start = (StartPage)window.PageFor("start");
                start.WidthBox.Value = 60;
                start.HeightBox.Value = 40;
                Click(start.CreateButton);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("designer", window.CurrentSlug);
                Assert.Empty(state.Document.Items);
                Assert.False(page.UndoButton.IsEnabled);

                // Text einfügen (Befehlsleiste → Einfügen → Text)
                Click(page.InsertText);
                Dispatcher.UIThread.RunJobs();
                var text = Assert.IsType<TextItem>(Assert.Single(state.Document.Items));
                Assert.Equal("Text", text.Content);
                Assert.Equal([text.Id], page.Session.Selection);
                Assert.True(state.IsDirty);
                Assert.True(page.UndoButton.IsEnabled);
                Assert.Single(page.ObjectList.Items);
                Assert.Single(page.ObjectList.SelectedItems!);
                Assert.True(page.Canvas.RenderCount > 0);

                // Eigenschaft ändern: Inhalt tippen (ein Schritt) und Zeichenhöhe eingeben
                var content = page.Properties.Field<TextField>("Inhalt")!;
                content.TextBox.Focus();
                content.TextBox.Text = "H";
                content.TextBox.Text = "Ha";
                content.TextBox.Text = "Hallo";
                Assert.Equal("Hallo", ((TextItem)state.Document.Items[0]).Content);
                Assert.Equal(2, page.Session.History.UndoCount);
                var height = page.Properties.Field<NumberField>("Zeichenhöhe")!;
                Type(height, "6,5");
                Assert.Equal(6.5, ((TextItem)state.Document.Items[0]).FontHeightMm);
                Assert.Equal(3, page.Session.History.UndoCount);

                // Rückgängig mit Strg+Z (außerhalb eines Eingabefelds)
                page.Canvas.Focus();
                window.KeyPressQwerty(PhysicalKey.Z, Command);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(4.0, ((TextItem)state.Document.Items[0]).FontHeightMm);
                Assert.Equal("4", page.Properties.Field<NumberField>("Zeichenhöhe")!.TextBox.Text);
                window.KeyPressQwerty(PhysicalKey.Z, Command);
                Assert.Equal("Text", ((TextItem)state.Document.Items[0]).Content);
                Assert.Equal("Text", page.Properties.Field<TextField>("Inhalt")!.TextBox.Text);

                // Wiederholen mit Strg+Y und über den Knopf
                window.KeyPressQwerty(PhysicalKey.Y, Command);
                Assert.Equal("Hallo", ((TextItem)state.Document.Items[0]).Content);
                Click(page.UndoButton);
                Click(page.UndoButton);
                Assert.Empty(state.Document.Items);
                Assert.False(page.UndoButton.IsEnabled);
                Click(page.RedoButton);
                Assert.Single(state.Document.Items);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Ungueltige_Eingaben_werden_ohne_Absturz_abgelehnt()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                page.Session.Insert(DesignerSession.Create(ItemKind.Rectangle));
                var rect = (RectangleItem)state.Document.Items[^1];
                var steps = page.Session.History.UndoCount;

                var width = page.Properties.Field<NumberField>("Breite")!;
                Type(width, "abc");
                Assert.Equal("Bitte eine Zahl eingeben.", width.ErrorText);
                Type(width, "12.5"); // Punkt ist im Deutschen keine Dezimalstelle
                Assert.Equal("Bitte eine Zahl eingeben.", width.ErrorText);
                Type(width, "5000");
                Assert.Equal("Erlaubt: 0,1 bis 1000 mm.", width.ErrorText);
                Assert.Equal(30, rect.WidthMm);
                Assert.Equal(steps, page.Session.History.UndoCount);

                Type(width, "12,5");
                Assert.Null(width.ErrorText);
                Assert.Equal(12.5, rect.WidthMm);

                // Eckenradius in mm (gespeichert als Stufe 0–8 von ^GB)
                var radius = page.Properties.Field<NumberField>("Eckenradius")!;
                Type(radius, "x");
                Assert.Equal("Bitte eine Zahl eingeben.", radius.ErrorText);
                Assert.Equal(0, rect.Rounding);
                Type(radius, "2,5");
                Assert.Null(radius.ErrorText);
                Assert.Equal(3, rect.Rounding);

                // In Zoll: Anzeige und Eingabe
                state.UpdateSettings(s => s with { Unit = MeasureUnit.Inch });
                Dispatcher.UIThread.RunJobs();
                width = page.Properties.Field<NumberField>("Breite")!;
                Assert.Equal("0,492", width.TextBox.Text);
                Type(width, "1");
                Assert.Equal(25.4, rect.WidthMm);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Leere_Auswahl_zeigt_die_Etiketteneigenschaften()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                page.Session.Select([]);
                Dispatcher.UIThread.RunJobs();
                var width = page.Properties.Field<NumberField>("Breite")!;
                Assert.Equal("100", width.TextBox.Text);
                Type(width, "80");
                Assert.Equal(80, state.Document.Setup.WidthMm);
                Type(width, "2");
                Assert.Equal("Erlaubt: 5 bis 400 mm.", width.ErrorText);

                var dpi = page.Properties.Field<ChoiceField<int>>("Auflösung")!;
                dpi.ComboBox.SelectedIndex = 1;
                Assert.Equal(300, state.Document.Setup.Dpi);

                var darkness = page.Properties.Field<IntegerField>("Schwärzung (0–30)")!;
                Assert.Equal("", darkness.TextBox.Text);
                Type(darkness, "15");
                Assert.Equal(15, state.Document.Setup.Darkness);
                Type(darkness, "");
                Assert.Null(state.Document.Setup.Darkness);

                var rotate = page.Properties.Field<CheckField>("Um 180° gedreht drucken")!;
                rotate.CheckBox.IsChecked = true;
                Assert.True(state.Document.Setup.Rotate180);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Variable_anlegen_bearbeiten_und_Platzhalter_einfuegen()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                int before = state.Document.Variables.Count;
                page.Session.AddVariable(VariableKind.Counter);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(before + 1, state.Document.Variables.Count);
                Assert.Equal(before + 1, page.VariableList.Items.Count);
                Assert.NotNull(page.VariableList.SelectedItem);

                var name = page.Properties.Field<TextField>("Name")!;
                Type(name, "Serial");
                Assert.Contains("„Serial“", name.ErrorText);
                Type(name, "Los");
                Assert.Null(name.ErrorText);
                Assert.Equal("Los", state.Document.Variables[^1].Name);

                var step = page.Properties.Field<IntegerField>("Schrittweite")!;
                Type(step, "0");
                Assert.Equal("Die Schrittweite darf nicht 0 sein.", step.ErrorText);
                Type(step, "-5");
                Assert.Equal(-5, ((Core.Data.CounterVariable)state.Document.Variables[^1]).Step);

                // Platzhalter einfügen: Text wählen, Inhalt, Platzhalter an der Schreibmarke
                var text = page.Session.Insert(DesignerSession.Create(ItemKind.Text));
                Dispatcher.UIThread.RunJobs();
                var content = page.Properties.Field<TextField>("Inhalt")!;
                content.TextBox.CaretIndex = 4;
                content.InsertAtCaret("{Los}");
                Assert.Equal("Text{Los}", ((TextItem)state.Document.Items.Single(i => i.Id == text.Id)).Content);
                Assert.Null(page.Session.Analysis.For(text.Id)!.Error);
                Assert.Equal("Text1", page.Session.Analysis.For(text.Id)!.Content);

                // Unbekannter Platzhalter: rot in der Karte
                content.TextBox.Text = "{Fehlt}";
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(page.Session.Analysis.For(text.Id)!.Error);
                var error = page.Properties.Fields.OfType<InfoField>().First();
                Assert.Contains("Fehlt", error.Text);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Maus_waehlt_verschiebt_am_Raster_als_ein_Schritt_und_Rahmen_waehlt_mehrere()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                state.NewDocument(new LabelSetup { WidthMm = 100, HeightMm = 50 });
                Dispatcher.UIThread.RunJobs();
                var a = page.Session.Insert(new RectangleItem { WidthMm = 20, HeightMm = 10 });
                page.Session.Edit(_ => { a.X = 10; a.Y = 10; });
                var b = page.Session.Insert(new EllipseItem { WidthMm = 10, HeightMm = 10 });
                page.Session.Edit(_ => { b.X = 50; b.Y = 20; });
                page.Session.Select([]);
                page.SetZoom(1, null);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                int steps = page.Session.History.UndoCount;
                var canvas = page.Canvas;
                Point At(double x, double y) => canvas.TranslatePoint(canvas.ToScreen(new RectMm(x, y, 0, 0)).TopLeft, window)!.Value;

                // Klick auf den Rand des Rechtecks wählt es
                window.MouseDown(At(10.2, 15), MouseButton.Left);
                window.MouseUp(At(10.2, 15), MouseButton.Left);
                Assert.Equal([a.Id], page.Session.Selection);
                Assert.Equal(steps, page.Session.History.UndoCount);

                // Ziehen am Strich: am Raster (1 mm), ein Schritt
                int allocations = canvas.BitmapAllocations;
                window.MouseDown(At(10.2, 12), MouseButton.Left);
                for (int i = 1; i <= 10; i++) window.MouseMove(At(10.2 + i * 0.73, 12 + i * 0.31));
                Dispatcher.UIThread.RunJobs();
                window.MouseUp(At(17.5, 15.1), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal((17.0, 13.0), (a.X, a.Y));
                Assert.Equal(steps + 1, page.Session.History.UndoCount);
                Assert.Equal(allocations, canvas.BitmapAllocations); // dasselbe Bild, kein neues je Bewegung

                // Umschalt-Klick (auf den Strich der Ellipse) nimmt dazu, Esc hebt auf
                window.MouseDown(At(50.2, 25), MouseButton.Left, RawInputModifiers.Shift);
                window.MouseUp(At(50.2, 25), MouseButton.Left, RawInputModifiers.Shift);
                Assert.Equal(2, page.Session.Selection.Count);
                canvas.Focus();
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.Empty(page.Session.Selection);

                // Rahmen über beide
                window.MouseDown(At(5, 5), MouseButton.Left);
                window.MouseMove(At(40, 30));
                window.MouseMove(At(70, 40));
                window.MouseUp(At(70, 40), MouseButton.Left);
                Assert.Equal(2, page.Session.Selection.Count);

                // Pfeiltasten: ein Rasterschritt, mit Strg 0,1 mm
                canvas.Focus();
                window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
                window.KeyPressQwerty(PhysicalKey.ArrowDown, Command);
                Assert.Equal((18.0, 13.1), (a.X, a.Y));
                Assert.Equal((51.0, 20.1), (b.X, b.Y));

                // Entf löscht beide, Strg+Z holt sie zurück
                window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                Assert.Empty(state.Document.Items);
                window.KeyPressQwerty(PhysicalKey.Z, Command);
                Assert.Equal(2, state.Document.Items.Count);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Rahmen_um_das_Etikett_verdeckt_weder_Klick_noch_Rahmenauswahl()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                // Das Demo-Etikett: Rahmen 1/1 98 × 48 mm (ungefüllt), darin Logo, Überschrift, Werbetext, Text, EAN-13, QR-Code,
                // Linie und Fußzeile; zwischen EAN-13 und QR-Code ist Platz
                var border = Assert.IsType<RectangleItem>(state.Document.Items[0]);
                var ean = state.Document.Items.OfType<BarcodeItem>().First(b => b.Symbology == Symbology.Ean13);
                page.Session.Select([]);
                page.SetZoom(1, null);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                int steps = page.Session.History.UndoCount;
                var canvas = page.Canvas;
                Point At(double x, double y) => canvas.TranslatePoint(canvas.ToScreen(new RectMm(x, y, 0, 0)).TopLeft, window)!.Value;

                // Klick ins Leere innerhalb des Rahmens wählt nichts
                window.MouseDown(At(55, 36), MouseButton.Left);
                window.MouseUp(At(55, 36), MouseButton.Left);
                Assert.Empty(page.Session.Selection);

                // Klick auf ein Objekt im Rahmen wählt das Objekt, Klick auf den Strich den Rahmen
                var eanBounds = page.Session.BoundsOf(ean);
                window.MouseDown(At(eanBounds.CenterX, eanBounds.CenterY), MouseButton.Left);
                window.MouseUp(At(eanBounds.CenterX, eanBounds.CenterY), MouseButton.Left);
                Assert.Equal([ean.Id], page.Session.Selection);
                window.MouseDown(At(50, 1.2), MouseButton.Left);
                window.MouseUp(At(50, 1.2), MouseButton.Left);
                Assert.Equal([border.Id], page.Session.Selection);

                // Rahmenauswahl, die im Etikett beginnt: wählt die umschlossenen Objekte, der Rahmen bleibt stehen
                window.MouseDown(At(3.2, 25.2), MouseButton.Left);
                window.MouseMove(At(30, 32));
                window.MouseMove(At(70, 39));
                window.MouseUp(At(70, 39), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal([ean.Id], page.Session.Selection);
                Assert.Equal((1.0, 1.0), (border.X, border.Y));
                Assert.Equal(steps, page.Session.History.UndoCount);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Pfeiltasten_ohne_Auswahl_bleiben_unbehandelt()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                page.Session.Select([]);
                var canvas = page.Canvas;
                // Was die Fläche selbst damit macht (ihre Klassenbehandlung läuft vor diesem Handler, die Bildlaufleiste danach)
                bool? handledByCanvas = null;
                canvas.AddHandler(InputElement.KeyDownEvent, (_, e) => handledByCanvas = e.Handled, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
                canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = canvas });
                Assert.False(handledByCanvas); // die Fläche lässt sich dann mit der Tastatur rollen

                page.Session.Select([state.Document.Items[1].Id]);
                double x = state.Document.Items[1].X;
                canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = canvas });
                Assert.True(handledByCanvas);
                Assert.NotEqual(x, state.Document.Items[1].X);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    /// <summary>Eine Zeit, die nie weiterläuft.</summary>
    private sealed class StoppedTime : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }

    [Fact]
    public void Pfeiltasten_Schritt_endet_bei_Mausklick_und_anderer_Taste()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                // Eine stehende Zeit: auch ein langsamer Testrechner macht keine Pause von 1 s zwischen den Tasten
                page.Session.Time = new StoppedTime();
                // Ein Text ohne Box: Umschalt+Pfeil ändert bei ihm keine Größe, beide Pfeile verschieben
                var item = state.Document.Items.OfType<TextItem>().First(t => t.BoxWidthMm is null);
                page.Session.Select([item.Id]);
                page.SetZoom(1, null);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var canvas = page.Canvas;
                Point At(double x, double y) => canvas.TranslatePoint(canvas.ToScreen(new RectMm(x, y, 0, 0)).TopLeft, window)!.Value;
                void Press(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
                    canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = canvas });
                canvas.Focus();
                int steps = page.Session.History.UndoCount;
                double x = item.X;

                // Zwei Pfeile, auch mit Umschalt dazwischen (die Umschalttaste allein beendet nichts): ein Schritt
                Press(Key.Right);
                Press(Key.LeftShift, KeyModifiers.Shift);
                Press(Key.Right, KeyModifiers.Shift);
                Assert.Equal(steps + 1, page.Session.History.UndoCount);

                // Klick auf das schon gewählte Objekt ohne Ziehen: der nächste Pfeil ist ein neuer Schritt
                var bounds = page.Session.BoundsOf(item);
                window.MouseDown(At(bounds.CenterX, bounds.CenterY), MouseButton.Left);
                window.MouseUp(At(bounds.CenterX, bounds.CenterY), MouseButton.Left);
                Assert.Equal([item.Id], page.Session.Selection);
                Assert.Equal(steps + 1, page.Session.History.UndoCount);
                Press(Key.Right);
                Assert.Equal(steps + 2, page.Session.History.UndoCount);

                // Eine andere Taste (hier eine ohne Wirkung): ebenfalls
                Press(Key.F5);
                Press(Key.Right);
                Assert.Equal(steps + 3, page.Session.History.UndoCount);

                // Rückgängig nimmt genau den letzten Pfeil zurück
                double moved = item.X;
                Assert.True(page.Session.Undo());
                Assert.NotEqual(x, moved);
                Assert.Equal(DesignerGeometry.Clean(moved - DesignerGeometry.NudgeStep(page.Session.GridMm, false)),
                    state.Document.Items.Single(i => i.Id == item.Id).X);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Vorschau_bei_100_Prozent_ist_einbittig_wie_der_Druck()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                var canvas = page.Canvas;
                canvas.RenderLabel();
                var bitmap = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(canvas.PreviewImage);
                using (var locked = bitmap.Lock())
                {
                    var bytes = new byte[locked.RowBytes * locked.Size.Height];
                    System.Runtime.InteropServices.Marshal.Copy(locked.Address, bytes, 0, bytes.Length);
                    bool black = false;
                    for (int i = 0; i < bytes.Length; i += 4)
                    {
                        // Nur reines Schwarz oder Weiß – keine Graustufen der Kantenglättung
                        Assert.True(bytes[i] is 0 or 255 && bytes[i] == bytes[i + 1] && bytes[i] == bytes[i + 2], $"Pixel {i / 4}: {bytes[i]}");
                        black |= bytes[i] == 0;
                    }
                    Assert.True(black);
                }
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Griff_aendert_die_Groesse()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                state.NewDocument(new LabelSetup { WidthMm = 100, HeightMm = 50 });
                Dispatcher.UIThread.RunJobs();
                var rect = (RectangleItem)page.Session.Insert(new RectangleItem { WidthMm = 20, HeightMm = 10 });
                page.Session.Edit(_ => { rect.X = 10; rect.Y = 10; });
                page.SetZoom(2, null);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var canvas = page.Canvas;
                var bounds = canvas.ToScreen(page.Session.BoundsOf(rect)).Inflate(1.5);
                var handle = canvas.TranslatePoint(new Point(bounds.Right, bounds.Center.Y), window)!.Value;
                double perMm = canvas.PixelsPerMm;

                window.MouseDown(handle, MouseButton.Left);
                window.MouseMove(handle + new Point(5.2 * perMm, 3 * perMm));
                window.MouseUp(handle + new Point(5.2 * perMm, 3 * perMm), MouseButton.Left);
                // Genau am Raster: 10 + 20 + 5,2 → 35, also 25 breit (nicht 24,99 aus den gerundeten Punkten)
                Assert.Equal(25, rect.WidthMm);
                Assert.Equal(10, rect.HeightMm);
                Assert.Equal(10, rect.X);

                // Linke Kante: von 10 um 3,2 nach links → 7 (am Raster), die rechte Kante bleibt bei 35
                Dispatcher.UIThread.RunJobs();
                var moved = canvas.ToScreen(page.Session.BoundsOf(rect)).Inflate(1.5);
                var left = canvas.TranslatePoint(new Point(moved.Left, moved.Center.Y), window)!.Value;
                window.MouseDown(left, MouseButton.Left);
                window.MouseMove(left + new Point(-3.2 * perMm, 0));
                window.MouseUp(left + new Point(-3.2 * perMm, 0), MouseButton.Left);
                Assert.Equal((7.0, 28.0), (rect.X, rect.WidthMm));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Rueckgaengig_waehrend_des_Ziehens_beendet_den_Ziehvorgang()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                state.NewDocument(new LabelSetup { WidthMm = 100, HeightMm = 50 });
                Dispatcher.UIThread.RunJobs();
                var rect = (RectangleItem)page.Session.Insert(new RectangleItem { WidthMm = 20, HeightMm = 10, Filled = true });
                page.Session.Edit(_ => { rect.X = 10; rect.Y = 10; });
                // Nur am Raster fangen (an Objekten fängt die untere Kante an der Mitte des Etiketts)
                state.View.Snap = SnapMode.Grid;
                page.SetZoom(1, null);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                int steps = page.Session.History.UndoCount;
                var canvas = page.Canvas;
                Point At(double x, double y) => canvas.TranslatePoint(canvas.ToScreen(new RectMm(x, y, 0, 0)).TopLeft, window)!.Value;

                canvas.Focus();
                window.MouseDown(At(12, 12), MouseButton.Left);
                window.MouseMove(At(15, 14));
                window.MouseMove(At(18, 16));
                Assert.Equal((16.0, 14.0), (rect.X, rect.Y));

                // Strg+Z bei gedrückter Maus: der bisherige Zug wird ein Schritt und ist zurückgenommen
                window.KeyPressQwerty(PhysicalKey.Z, Command);
                Dispatcher.UIThread.RunJobs();
                var restored = Assert.IsType<RectangleItem>(Assert.Single(state.Document.Items, i => i.Id == rect.Id));
                Assert.Equal((10.0, 10.0), (restored.X, restored.Y));
                Assert.Equal(steps, page.Session.History.UndoCount);
                Assert.Equal(1, page.Session.History.RedoCount);

                // Weitere Bewegungen ändern nichts mehr (auch nicht das alte, nicht mehr enthaltene Objekt)
                window.MouseMove(At(25, 20));
                window.MouseUp(At(25, 20), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal((10.0, 10.0), (restored.X, restored.Y));
                Assert.Equal((16.0, 14.0), (rect.X, rect.Y));
                Assert.Equal(steps, page.Session.History.UndoCount);
                Assert.Equal(1, page.Session.History.RedoCount);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Objektliste_waehlt_und_benennt_um()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                Assert.Equal(state.Document.Items.Count, page.ObjectList.Items.Count);
                // Oben in der Liste liegt das oberste Objekt
                var top = Assert.IsType<Plakette.UI.Designer.TreeRow>(page.ObjectList.Items[0]);
                Assert.Equal(state.Document.Items[^1].Id, top.Tag);
                page.ObjectList.SelectedItems!.Add(top);
                Assert.Equal([state.Document.Items[^1].Id], page.Session.Selection);

                page.StartRename();
                Dispatcher.UIThread.RunJobs();
                var box = page.RenameBox!;
                box.Text = "Link";
                box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert.Equal("Link", state.Document.Items[^1].Name);
                Assert.Null(page.RenameBox);
                Assert.Contains(page.ObjectList.Items.OfType<Plakette.UI.Designer.TreeRow>(), r => r.Name == "Link");
                Assert.Equal("Link", Avalonia.Automation.AutomationProperties.GetName(page.Tree.ContainerOf(top.Tag)!));
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Neu_zeichnen_nur_bei_Aenderungen_und_Zoom_in_Stufen()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                var canvas = page.Canvas;
                int rendered = 0;
                canvas.Rendered += () => rendered++;
                canvas.RenderLabel();
                Assert.Equal(1, rendered); // die Seite erfährt jedes Zeichnen (Statuszeile mit Zeichenfehler)
                Assert.Null(canvas.RenderError);
                int renders = canvas.RenderCount;
                page.Session.Select([state.Document.Items[0].Id]);
                page.SetZoom(2, null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(renders, canvas.RenderCount); // Auswahl und Zoom zeichnen das Etikett nicht neu

                page.Session.Nudge(1, 0, fine: false);
                page.Session.Nudge(1, 0, fine: false);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(renders + 1, canvas.RenderCount); // zwei Änderungen, ein Neuzeichnen

                // Stufen der Liste 10 … 3000 % (dazwischen stufenlos)
                Assert.Equal(5, LabelCanvas.StepZoom(2, 1));
                Assert.Equal(1, LabelCanvas.StepZoom(2, -1));
                Assert.Equal(30, LabelCanvas.StepZoom(30, 1));
                Assert.Equal(0.1, LabelCanvas.StepZoom(0.1, -3));
                Assert.Equal(0.5, LabelCanvas.StepZoom(0.7, -1));
                Assert.Equal(10, page.ZoomBox.Items.Count);
                Assert.Equal("200 %", ((ComboBoxItem)page.ZoomBox.SelectedItem!).Content);
                // „Ganzes Etikett“ rundet auf eine 10-%-Stufe ab (UI-469)
                page.Fit();
                Assert.Equal(Math.Round(page.Canvas.Zoom * 10) / 10, page.Canvas.Zoom, 9);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Jedes_Symbol_steht_in_der_Befehlsleiste_nur_einmal_und_der_Assistent_im_Menue_von_Neu()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                window.Width = 2400; // alle Befehle in der Leiste
                Dispatcher.UIThread.RunJobs();
                var bar = page.CommandPanel;
                Assert.Empty(bar.Hidden);
                // Zeichen der Symbolschrift; die gezeichneten Symbole (Ausschneiden, Gruppieren …) sind je eine eigene Geometrie
                static string? Icon(Control command) =>
                    command.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("icon") || t.Classes.Contains("glyph"))?.Text;
                var icons = bar.Children.Where(c => !ReferenceEquals(c, bar.MoreButton))
                    .Select(c => (Name: Avalonia.Automation.AutomationProperties.GetName(c), Icon: Icon(c))).Where(c => c.Icon is not null).ToList();
                Assert.True(icons.Count > 5, $"nur {icons.Count} Symbole gefunden");
                Assert.All(icons.GroupBy(c => c.Icon), g => Assert.True(g.Count() == 1, "Dasselbe Symbol: " + string.Join(", ", g.Select(c => c.Name))));

                // Gleich hinter „Neues Etikett“: das Menü mit dem Assistenten, auch dort mit Tastenkürzel
                Assert.Equal(bar.Children.IndexOf(page.NewButton) + 1, bar.Children.IndexOf(page.NewMenuButton));
                Assert.Equal(CatalogStrings.Catalog_Command_NewMenu, Avalonia.Automation.AutomationProperties.GetName(page.NewMenuButton));
                var flyout = (MenuFlyout)page.NewMenuButton.Flyout!;
                Assert.Equal([DesignerStrings.Designer_Command_New, CatalogStrings.Catalog_Command_NewWizard], flyout.Items.Cast<MenuItem>().Select(i => i.Header));
                Assert.Equal(new KeyGesture(Key.L, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control), ((MenuItem)flyout.Items[1]!).InputGesture);

                // Der Eintrag öffnet den Assistenten, Abbrechen lässt das Etikett, wie es war
                var before = state.Document;
                flyout.ShowAt(page.NewMenuButton);
                Dispatcher.UIThread.RunJobs();
                Click((MenuItem)flyout.Items[1]!);
                flyout.Hide();
                Dispatcher.UIThread.RunJobs();
                var wizard = Assert.Single(window.OwnedWindows);
                wizard.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(before, state.Document);

                // Die einfache Ansicht bleibt ohne Assistent
                Assert.DoesNotContain(page.NewMenuButton, page.SimpleCommands);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Eingepasst_bleibt_eingepasst_wenn_das_Fenster_nach_dem_Oeffnen_waechst()
    {
        UiSession.Run(() =>
        {
            // Unter Linux kommt das Fenster oft erst klein und wird danach vom Fenstermanager vergrößert: das erste
            // Einpassen traf dann eine winzige Fläche, und das Etikett blieb bei 10 %
            var state = AppState.OpenDemo(strict: false);
            using var owner = state;
            var window = new MainWindow(state) { Width = 700, Height = 360 };
            window.Show();
            window.ShowPage("designer");
            Dispatcher.UIThread.RunJobs();
            var page = (DesignerPage)window.PageFor("designer");
            try
            {
                page.Fit();
                Dispatcher.UIThread.RunJobs();
                double small = page.Canvas.Zoom;
                window.Width = 1600;
                window.Height = 1000;
                Dispatcher.UIThread.RunJobs();
                Assert.True(page.Canvas.Zoom > small, $"Zoom {page.Canvas.Zoom} nach dem Vergrößern, vorher {small}");

                // Ein selbst gewählter Zoom bleibt beim Ändern der Fenstergröße
                page.SetZoom(1, null);
                window.Width = 900;
                window.Height = 600;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, page.Canvas.Zoom, 9);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Textbearbeitung_auf_der_Flaeche_bleibt_offen_wenn_sich_die_Flaeche_aendert()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                state.NewDocument(new LabelSetup { WidthMm = 100, HeightMm = 50 });
                Dispatcher.UIThread.RunJobs();
                page.Fit();
                var text = (TextItem)page.Session.Insert(new TextItem { Content = "alt" });
                page.Session.Select([text.Id]);
                Dispatcher.UIThread.RunJobs();
                page.StartInlineEdit();
                Dispatcher.UIThread.RunJobs();
                var editor = page.InlineEditor!;
                editor.Text = "neuer Tex";
                double fitted = page.Canvas.Zoom;

                void StillEditing()
                {
                    Dispatcher.UIThread.RunJobs();
                    Assert.Same(editor, page.InlineEditor);
                    Assert.Same(editor, window.FocusManager!.GetFocusedElement());
                    Assert.Equal("neuer Tex", editor.Text);
                    Assert.Equal("alt", text.Content);
                    // Das Feld bleibt über seinem Objekt, auch wenn das Etikett in der Fläche wandert
                    var bounds = page.Canvas.ToScreen(page.Session.Analysis.For(text)!.BoundsMm);
                    Assert.Equal(bounds.X - 4, Canvas.GetLeft(editor), 3);
                    Assert.Equal(bounds.Y - 3, Canvas.GetTop(editor), 3);
                }

                // Eine Meldung erscheint und verschwindet wieder (etwa: der Druckauftrag ist fertig)
                double before = page.CanvasScroller.Bounds.Height;
                state.Report(NoticeKind.Info, "Druckauftrag fertig");
                StillEditing();
                Assert.True(page.CanvasScroller.Bounds.Height < before);
                window.InfoBar.IsVisible = false;
                StillEditing();
                Assert.Equal(before, page.CanvasScroller.Bounds.Height, 3);

                // Das Fenster wird kleiner: die Bearbeitung geht weiter, eingepasst wird erst danach
                window.Width = 1000;
                window.Height = 560;
                StillEditing();
                Assert.Equal(fitted, page.Canvas.Zoom, 9);

                window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(text, page.Session.Items);
                editor.Text = "neuer Text";
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Null(page.InlineEditor);
                Assert.Equal("neuer Text", text.Content);
                Assert.Equal(page.Canvas.FitZoom(page.CanvasScroller.Viewport), page.Canvas.Zoom, 9);
                Assert.True(page.Canvas.Zoom < fitted);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Eine_Meldung_aendert_den_Zoom_nicht()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                // Ein Etikett, dessen Zoom an der Höhe hängt: bei diesem Fenster kostet jede Zeile unten eine Stufe
                state.NewDocument(new LabelSetup { WidthMm = 20, HeightMm = 60 });
                Dispatcher.UIThread.RunJobs();
                page.Fit();
                double fitted = page.Canvas.Zoom;
                double height = page.CanvasScroller.Viewport.Height;
                string longText = string.Join(" ", Enumerable.Repeat("Ein langer Hinweis über mehrere Zeilen.", 30));
                Assert.True(page.Canvas.FitZoom(new Size(page.CanvasScroller.Viewport.Width, height - 90)) < fitted);

                state.Report(NoticeKind.Warning, longText);
                Dispatcher.UIThread.RunJobs();
                Assert.True(page.CanvasScroller.Viewport.Height <= height - 90, $"Fläche {page.CanvasScroller.Viewport.Height}, vorher {height}");
                Assert.Equal(fitted, page.Canvas.Zoom, 9);
                window.InfoBar.IsVisible = false;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(fitted, page.Canvas.Zoom, 9);

                // Eingepasst, solange die Meldung steht: schließt sie, gehört der Platz wieder dem Etikett
                state.Report(NoticeKind.Warning, longText);
                Dispatcher.UIThread.RunJobs();
                page.Fit();
                Assert.True(page.Canvas.Zoom < fitted);
                window.InfoBar.IsVisible = false;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(fitted, page.Canvas.Zoom, 9);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Tastenkuerzel_und_Seitenwechsel_uebernehmen_die_laufende_Eingabe()
    {
        using var temp = new TempFolder();
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                var rect = (RectangleItem)page.Session.Insert(DesignerSession.Create(ItemKind.Rectangle));
                var path = temp.File("eingabe.plakette");
                Assert.True(state.SaveTo(path));
                Dispatcher.UIThread.RunJobs();

                // Getippt, aber weder Eingabe noch Verlassen: Strg+S speichert trotzdem den neuen Wert
                var x = page.Properties.Field<NumberField>("X (links)")!;
                x.TextBox.Focus();
                x.TextBox.Text = "12";
                Assert.NotEqual(12, rect.X);
                window.KeyPressQwerty(PhysicalKey.S, Command);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(12, rect.X);
                Assert.False(state.IsDirty);
                Assert.Equal(12, Core.Format.LabelFile.Load(path).Items.Single(i => i.Id == rect.Id).X);

                // Ungültige Eingabe: Fehler am Feld, gespeichert bleibt der gültige Wert
                x = page.Properties.Field<NumberField>("X (links)")!;
                x.TextBox.Focus();
                x.TextBox.Text = "abc";
                window.KeyPressQwerty(PhysicalKey.S, Command);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Bitte eine Zahl eingeben.", x.ErrorText);
                Assert.Equal(12, rect.X);

                // Strg+P wechselt die Seite und übernimmt vorher
                var y = page.Properties.Field<NumberField>("Y (oben)")!;
                y.TextBox.Focus();
                y.TextBox.Text = "7";
                window.KeyPressQwerty(PhysicalKey.P, Command);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("drucken", window.CurrentSlug);
                Assert.Equal(7, rect.Y);
                Assert.True(state.IsDirty);

                // Umbenennen in der Liste: Strg+S übernimmt den Namen
                window.ShowPage("designer");
                Dispatcher.UIThread.RunJobs();
                page.Session.Select([rect.Id]);
                page.StartRename();
                Dispatcher.UIThread.RunJobs();
                var box = page.RenameBox!;
                box.Focus();
                box.Text = "Rahmen";
                window.KeyPressQwerty(PhysicalKey.S, Command);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Rahmen", rect.Name);
                Assert.Equal("Rahmen", Core.Format.LabelFile.Load(path).Items.Single(i => i.Id == rect.Id).Name);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Angezeigte_Grenzen_in_Zoll_werden_angenommen()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                state.UpdateSettings(s => s with { Unit = MeasureUnit.Inch });
                var text = (TextItem)page.Session.Insert(DesignerSession.Create(ItemKind.Text));
                Dispatcher.UIThread.RunJobs();
                var height = page.Properties.Field<NumberField>("Zeichenhöhe")!;
                Type(height, "0,039"); // 1 mm, gerundet angezeigt
                Assert.Null(height.ErrorText);
                Assert.Equal(TextItem.MinFontMm, text.FontHeightMm);
                Type(height, "0,038");
                Assert.Equal("Erlaubt: 0,039 bis 3,937 Zoll.", height.ErrorText);

                page.Session.Select([]);
                Dispatcher.UIThread.RunJobs();
                var offset = page.Properties.Field<NumberField>("Versatz rechts")!;
                Type(offset, "1,969"); // 50 mm, gerundet angezeigt
                Assert.Null(offset.ErrorText);
                Assert.Equal(Core.Format.LabelValidator.MaxOffsetMm, state.Document.Setup.OffsetXMm);

                // Farben der Arbeitsfläche kommen aus den Theme-Ressourcen
                Assert.NotNull(page.Canvas.SelectionBrush);
                Assert.NotNull(page.Canvas.GridBrush);
                Assert.NotNull(page.Canvas.FrameFill);
                Assert.NotNull(page.Canvas.ErrorBrush);
                Assert.NotNull(page.Canvas.HandleFill);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Zeilenumbruch_im_Inhalt_ist_LF_und_Esc_nimmt_die_laufende_Eingabe_zurueck()
    {
        UiSession.Run(() =>
        {
            var (state, window, page) = Open();
            using var owner = state;
            try
            {
                var text = (TextItem)page.Session.Insert(DesignerSession.Create(ItemKind.Text));
                Dispatcher.UIThread.RunJobs();
                int steps = page.Session.History.UndoCount;

                // Eingabe mit der Tastatur: Umbruch ist auf jedem System „\n“ (Spezifikation §4.3)
                var content = page.Properties.Field<TextField>("Inhalt")!;
                content.TextBox.Focus();
                content.TextBox.CaretIndex = content.TextBox.Text!.Length;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                window.KeyTextInput("B");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Text\nB", text.Content);
                Assert.Equal(steps + 1, page.Session.History.UndoCount);

                // Eingefügter Text mit anderen Zeilenenden
                content.TextBox.Text = "A\r\nB\rC";
                Assert.Equal("A\nB\nC", text.Content);

                // Esc: zurück zum Wert beim Betreten, der Schritt fällt weg, das Feld behält den Fokus
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Text", text.Content);
                Assert.Equal("Text", content.TextBox.Text);
                Assert.Equal(steps, page.Session.History.UndoCount);
                Assert.True(content.TextBox.IsFocused);

                // Danach wieder tippen: ein neuer Schritt
                content.TextBox.Text = "Neu";
                Assert.Equal("Neu", text.Content);
                Assert.Equal(steps + 1, page.Session.History.UndoCount);

                // Name: Esc stellt den Namen beim Betreten wieder her
                var name = page.Properties.Field<TextField>("Name")!;
                string before = text.Name;
                name.TextBox.Focus();
                name.TextBox.Text = "Anders";
                Assert.Equal("Anders", text.Name);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(before, text.Name);
                Assert.Equal(steps + 1, page.Session.History.UndoCount);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }
}
