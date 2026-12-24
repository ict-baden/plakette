// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.UI.Designer;

namespace Plakette.Tests.Designer;

/// <summary>Arbeitsfläche (B3) im Arbeitsstand: Zwischenablage, Format übertragen, Drehung, Anker, Größe, Seiten, Reiter, Verlauf.</summary>
public sealed class CanvasSessionTests
{
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));

    private static (AppState State, DesignerSession Session) Empty()
    {
        var state = AppState.OpenDemo(strict: true);
        state.NewDocument(new LabelSetup { WidthMm = 100, HeightMm = 50, Dpi = 203 });
        var session = new DesignerSession(state, Clock);
        session.Attach();
        return (state, session);
    }

    private static RectangleItem Box(DesignerSession session, double x, double y, double w = 10, double h = 10)
    {
        var item = (RectangleItem)session.Insert(new RectangleItem { WidthMm = w, HeightMm = h });
        session.Edit(_ => { item.X = x; item.Y = y; });
        return item;
    }

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        bitmap.Erase(SkiaSharp.SKColors.Black);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // ================= Zwischenablage =================

    [Fact]
    public void Kopieren_und_Einfuegen_vergibt_neue_Kennungen_und_Namen_und_versetzt()
    {
        var (state, session) = Empty();
        using var owner = state;
        var a = Box(session, 10, 10);
        session.Edit(_ => a.Name = "Rahmen");
        session.Select([a.Id]);
        var content = session.CopySelection()!;
        Assert.Contains("\"rectangle\"", content);
        var pasted = Assert.Single(session.PasteItems(content));
        Assert.NotEqual(a.Id, pasted.Id);
        Assert.NotEqual("Rahmen", pasted.Name); // Name schon vergeben → neuer Name
        Assert.Equal((11.0, 11.0), (pasted.X, pasted.Y)); // an derselben Stelle läge es auf dem Original
        Assert.Equal([pasted.Id], session.Selection);
        Assert.Equal("Rechteck einfügen (Zwischenablage)", session.History.UndoDescriptions[0]);

        // An der Maus: obere linke Ecke dort
        var atMouse = Assert.Single(session.PasteItems(content, (40, 20)));
        Assert.Equal((40.0, 20.0), (atMouse.X, atMouse.Y));

        // In ein anderes Etikett (anderer Reiter): Format bleibt, Lage bleibt
        state.NewTab(new LabelSetup { WidthMm = 60, HeightMm = 30 });
        var other = Assert.Single(session.PasteItems(content));
        Assert.Equal((10.0, 10.0), (other.X, other.Y));
        Assert.Equal("Rahmen", other.Name);
        Assert.Single(state.Document.Items);
    }

    [Fact]
    public void Ausschneiden_legt_ab_und_loescht_als_ein_Schritt()
    {
        var (state, session) = Empty();
        using var owner = state;
        var a = Box(session, 10, 10);
        var b = Box(session, 30, 10);
        session.Select([a.Id, b.Id]);
        var content = session.CutSelection()!;
        Assert.Empty(state.Document.Items);
        Assert.Equal("2 Elemente ausschneiden", session.History.UndoDescriptions[0]);
        Assert.Equal(2, session.PasteItems(content).Count);
        Assert.Equal("2 Elemente einfügen (Zwischenablage)", session.History.UndoDescriptions[0]);
    }

    [Fact]
    public void Einfuegen_nimmt_Ebenen_Gruppen_und_eingebettete_Dateien_mit()
    {
        var (state, session) = Empty();
        using var owner = state;
        var a = Box(session, 10, 10);
        var b = Box(session, 30, 10);
        var layer = session.AddLayer();
        session.RenameLayer(layer, "Rahmen");
        session.Select([b.Id]);
        session.MoveSelectionToLayer(layer);
        session.Select([a.Id, b.Id]);
        var group = session.GroupSelection()!;
        session.SelectLayer(session.Layers[0]); // das Bild auf die untere Ebene: zwei Ebenen in der Ablage
        var image = new ImageItem { AssetId = LabelAssets.Add(state.Document, Png(4, 4), "image/png"), ImageBase64 = "", WidthMm = 5, HeightMm = 5 };
        session.Insert(image);
        session.Select([group.Id, image.Id]);
        var content = session.CopySelection()!;

        state.NewTab();
        var pasted = session.PasteItems(content);
        Assert.Equal(2, pasted.Count);
        var copy = Assert.IsType<GroupItem>(pasted[0]);
        Assert.Equal(2, copy.Items.Count);
        Assert.Equal(["Ebene 1", "Rahmen"], session.Layers.Select(session.LayerName)); // fehlende Ebenen angelegt
        Assert.Equal(session.Layers[1].Id, copy.LayerId);
        Assert.Single(state.Document.Assets);
        Assert.Equal(image.AssetId, ((ImageItem)pasted[1]).AssetId);
        // Kennungen im ganzen Etikett eindeutig
        var ids = ItemTree.All(state.Document).Select(l => l.Item.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Ebene_kopieren_legt_beim_Einfuegen_eine_neue_Ebene_an()
    {
        var (state, session) = Empty();
        using var owner = state;
        Box(session, 10, 10);
        var layer = session.AddLayer();
        session.RenameLayer(layer, "Logo");
        Box(session, 50, 10);
        var content = session.CopyLayer(layer)!;
        session.PasteItems(content);
        Assert.Equal(["Ebene 1", "Logo", "Logo (Kopie)"], session.Layers.Select(session.LayerName));
        Assert.Single(session.Items, i => i.LayerId == session.Layers[2].Id);
    }

    [Fact]
    public void Text_HTML_und_Bild_aus_der_Zwischenablage_werden_Objekte()
    {
        var (state, session) = Empty();
        using var owner = state;
        var text = Assert.IsType<TextItem>(session.PasteText("Charge {7}\r\n"));
        Assert.Equal("Charge {{7}}", text.Content); // Klammern geschützt, Zeilenende am Schluss weg
        Assert.Equal("Text einfügen (Zwischenablage)", session.History.UndoDescriptions[0]);
        var html = Assert.IsType<TextItem>(session.PasteHtml("Version:0.9\r\n<html><head><title>x</title></head><body><!--StartFragment--><p>Hallo&nbsp;<b>Welt</b></p><p>2</p><!--EndFragment--></body></html>", (5, 5)));
        Assert.Equal("Hallo Welt\n2", html.Content);
        Assert.Equal((5.0, 5.0), (html.X, html.Y));
        var image = Assert.IsType<ImageItem>(session.PasteImage(Png(40, 20)));
        Assert.Equal((30.0, 15.0), (image.WidthMm, image.HeightMm));
        Assert.NotEmpty(image.ImageBase64);
        Assert.Null(session.PasteImage([1, 2, 3])); // kein Bild: Meldung, nichts eingefügt
        Assert.Null(session.PasteText("  \n"));
    }

    // ================= Format übertragen =================

    [Fact]
    public void Format_uebertragen_nimmt_Stil_ohne_Lage_und_Inhalt_auch_zwischen_Reitern()
    {
        var (state, session) = Empty();
        using var owner = state;
        var source = (TextItem)session.Insert(new TextItem { Content = "Quelle", FontHeightMm = 7, Bold = true, Font = TextFont.Graphic, Inverted = true });
        var target = (TextItem)session.Insert(new TextItem { Content = "Ziel" });
        var rect = Box(session, 70, 30);
        session.Edit(_ => { target.X = 2; target.Y = 3; });
        session.Select([source.Id]);
        var paint = session.PickFormat()!;
        Assert.Contains("fontHeightMm", paint.Properties.Keys);
        Assert.DoesNotContain("content", paint.Properties.Keys);
        Assert.DoesNotContain("x", paint.Properties.Keys);

        session.Select([target.Id, rect.Id]);
        Assert.True(session.ApplyFormat());
        var text = (TextItem)session.Find(target.Id)!.Item;
        Assert.Equal((7.0, true, TextFont.Graphic, true), (text.FontHeightMm, text.Bold, text.Font, text.Inverted));
        Assert.Equal(("Ziel", 2.0, 3.0), (text.Content, text.X, text.Y));
        Assert.True(((RectangleItem)session.Find(rect.Id)!.Item).Inverted); // gemeinsame Eigenschaft auch bei anderer Art
        Assert.Equal("Format übertragen", session.History.UndoDescriptions[0]);

        // In einem anderen Reiter gilt die Vorlage weiter
        state.NewTab();
        var other = (TextItem)session.Insert(new TextItem { Content = "B" });
        session.Select([other.Id]);
        session.ApplyFormat();
        Assert.Equal(7, ((TextItem)session.Find(other.Id)!.Item).FontHeightMm);
    }

    // ================= Drehung, Anker, Größe =================

    [Fact]
    public void Freie_Drehung_um_die_Mitte_und_Winkel_um_den_Ankerpunkt()
    {
        var (state, session) = Empty();
        using var owner = state;
        var rect = Box(session, 40, 20, 20, 10);
        var before = session.ModelBoundsOf(rect);
        session.Edit(_ => session.SetAngleAboutCenter(rect, 45, before));
        Assert.Equal(45, rect.Angle);
        var after = session.ModelBoundsOf(rect);
        Assert.Equal(before.CenterX, after.CenterX, 1e-3);
        Assert.Equal(before.CenterY, after.CenterY, 1e-3);
        Assert.Equal(30 * Math.Sqrt(0.5), after.Width, 1e-6); // 20·cos45 + 10·sin45

        // Eigenschaft „Drehwinkel“: der Ankerpunkt (X/Y) bleibt
        double x = rect.X, y = rect.Y;
        session.SetAngle(rect, 370);
        Assert.Equal(10, rect.Angle);
        Assert.Equal((x, y), (rect.X, rect.Y));
        Assert.Equal("Rechteck 1 drehen", session.History.UndoDescriptions[0]);

        // 90°-Knopf bei freiem Winkel: +90
        session.Select([rect.Id]);
        session.RotateSelection();
        Assert.Equal(100, rect.Angle);
        Assert.Equal(DesignerSession.RotatedSize(20, 10, 100), (session.ModelBoundsOf(rect).Width, session.ModelBoundsOf(rect).Height));
    }

    [Fact]
    public void Ankerpunkt_wechseln_laesst_das_Objekt_stehen()
    {
        var (state, session) = Empty();
        using var owner = state;
        var rect = Box(session, 40, 20, 20, 10);
        var bounds = session.ModelBoundsOf(rect);
        session.SetAnchor(rect, AnchorPoint.BottomRight);
        Assert.Equal(AnchorPoint.BottomRight, rect.Anchor);
        Assert.Equal((60.0, 30.0), (rect.X, rect.Y));
        Assert.Equal(bounds, session.ModelBoundsOf(rect));
        session.SetAnchor(rect, AnchorPoint.Center);
        Assert.Equal((50.0, 25.0), (rect.X, rect.Y));
        // Größe ändern: der Ankerpunkt wandert mit (Mitte bleibt Mitte des neuen Rechtecks)
        var start = session.ModelBoundsOf(rect);
        DesignerSession.ApplyBounds(rect, start with { Width = 30 }, start);
        Assert.Equal(30, rect.WidthMm);
        Assert.Equal(55, rect.X);
        Assert.Equal(new RectMm(40, 20, 30, 10), session.ModelBoundsOf(rect));
    }

    [Fact]
    public void Umschalt_Pfeile_aendern_die_Groesse_und_Seitenverhaeltnis_bleibt()
    {
        var (state, session) = Empty();
        using var owner = state;
        var rect = Box(session, 10, 10, 20, 10);
        var barcode = session.Insert(new BarcodeItem());
        session.Select([rect.Id, barcode.Id]);
        session.ResizeBy(1, 0, fine: false);
        session.ResizeBy(0, 1, fine: true);
        Assert.Equal((21.0, 10.1), (rect.WidthMm, rect.HeightMm));
        Assert.Equal(1, session.History.UndoDescriptions.Count(d => d.StartsWith("Größe", StringComparison.Ordinal))); // zusammen ein Schritt

        var start = new RectMm(0, 0, 20, 10);
        Assert.Equal(new RectMm(0, 0, 40, 20), DesignerGeometry.KeepAspect(start, new RectMm(0, 0, 40, 12), ResizeHandle.BottomRight));
        Assert.Equal(new RectMm(-20, -10, 40, 20), DesignerGeometry.KeepAspect(start, new RectMm(-20, -2, 40, 12), ResizeHandle.TopLeft));
        Assert.Equal(new RectMm(0, -5, 40, 20), DesignerGeometry.KeepAspect(start, new RectMm(0, 0, 40, 10), ResizeHandle.Right));
    }

    [Fact]
    public void Acht_Anfasser_fuer_Flaechen_zwei_fuer_Linien_und_keine_bei_freiem_Winkel()
    {
        var all = ResizeHandle.Left | ResizeHandle.Right | ResizeHandle.Top | ResizeHandle.Bottom;
        Assert.Equal(all, DesignerSession.HandlesFor(new RectangleItem()));
        Assert.Equal(all, DesignerSession.HandlesFor(new TextBoxItem()));
        Assert.Equal(all, DesignerSession.HandlesFor(new GroupItem { WidthMm = 5, HeightMm = 5 }));
        Assert.Equal(ResizeHandle.Left | ResizeHandle.Right, DesignerSession.HandlesFor(new LineItem()));
        Assert.Equal(ResizeHandle.Top | ResizeHandle.Bottom, DesignerSession.HandlesFor(new LineItem { Angle = 90 }));
        // Barcodes: Breite in Modulschritten, Höhe der Striche (B6)
        Assert.Equal(all, DesignerSession.HandlesFor(new BarcodeItem()));
        Assert.Equal(ResizeHandle.None, DesignerSession.HandlesFor(new RectangleItem { Angle = 30 }));
    }

    [Fact]
    public void Text_direkt_bearbeiten_ist_ein_Schritt()
    {
        var (state, session) = Empty();
        using var owner = state;
        var text = (TextItem)session.Insert(DesignerSession.Create(ItemKind.Text));
        Assert.True(DesignerSession.CanEditInline(text));
        Assert.False(DesignerSession.CanEditInline(new BarcodeItem()));
        int steps = session.History.UndoCount;
        Assert.True(session.SetTextContent(text, "Neu"));
        Assert.False(session.SetTextContent(text, "Neu"));
        Assert.Equal(steps + 1, session.History.UndoCount);
        Assert.Equal("Textinhalt setzen", session.History.UndoDescriptions[0]);
    }

    [Fact]
    public void Tab_waehlt_das_naechste_Objekt_ringsum()
    {
        var (state, session) = Empty();
        using var owner = state;
        var a = Box(session, 0, 0);
        var b = Box(session, 20, 0);
        session.Select([]);
        Assert.Same(a, session.SelectNext(backwards: false));
        Assert.Same(b, session.SelectNext(backwards: false));
        Assert.Same(a, session.SelectNext(backwards: false));
        Assert.Same(b, session.SelectNext(backwards: true));
    }

    // ================= Verlauf =================

    [Fact]
    public void Zusammengesetzte_Schritte_und_mehrere_Schritte_rueckgaengig()
    {
        var (state, session) = Empty();
        using var owner = state;
        int steps = session.History.UndoCount;
        using (session.BeginTransaction("Vorlage"))
        {
            Box(session, 0, 0);
            using (session.BeginTransaction("innen")) Box(session, 20, 0);
        }
        Assert.Equal(steps + 1, session.History.UndoCount);
        Assert.Equal("Vorlage", session.History.UndoDescriptions[0]);
        Assert.Equal(2, state.Document.Items.Count);
        Box(session, 40, 0);
        Box(session, 60, 0);
        Assert.True(session.Undo(4));
        Assert.Equal(2, state.Document.Items.Count);
        Assert.Equal(4, session.History.RedoCount);
        Assert.True(session.Redo(2));
        Assert.Equal(3, state.Document.Items.Count);
        session.Undo(100);
        Assert.Empty(state.Document.Items);
    }

    // ================= Seiten, Etiketten, Reiter =================

    [Fact]
    public void Rueckseite_Kopf_und_weiteres_Etikett_im_Designer_bearbeiten()
    {
        var (state, session) = Empty();
        using var owner = state;
        Box(session, 0, 0);
        var back = session.AddPage(PageRole.Body, PageSide.Back)!;
        Assert.Same(back, session.CurrentPage);
        Assert.False(session.IsMainPage);
        Assert.Empty(session.Items);
        var onBack = Box(session, 5, 5);
        Assert.Contains(onBack, back.Items);
        Assert.Single(state.Document.Items); // die Hauptseite bleibt
        Assert.NotNull(session.Analysis.For(onBack));

        var header = session.AddPage(PageRole.Header, PageSide.Front)!;
        session.Edit(_ => header.HeightMm = 20);
        Assert.Equal((100.0, 20.0), session.PageSizeMm);
        Assert.Equal(20, session.View.Setup.HeightMm);
        Assert.Equal(50, state.Document.Setup.HeightMm); // die Sicht ändert das Etikett nicht

        var second = session.AddLabel();
        Assert.Equal(1, session.LabelIndex);
        Assert.Same(second, session.CurrentLabel);
        session.AddVariable(VariableKind.Prompt);
        Assert.Single(second.Variables);
        Assert.Empty(state.Document.Variables);

        session.SelectPage(0, back);
        Assert.Same(back, session.CurrentPage);
        session.Undo(100);
        Assert.Single(state.Document.Labels);
        Assert.True(session.IsMainPage);
    }

    [Fact]
    public async Task Reiter_haben_eigenen_Verlauf_und_Schliessen_fragt()
    {
        var (state, session) = Empty();
        using var owner = state;
        Box(session, 0, 0);
        var first = state.ActiveTab;
        Assert.Equal(2, session.History.UndoCount);
        var tab = state.NewTab();
        Assert.Equal(2, state.Tabs.Count);
        Assert.False(session.History.CanUndo);
        Box(session, 10, 10);
        Assert.True(state.AnyDirty);
        state.SwitchTab(first);
        Assert.Equal(2, session.History.UndoCount); // der Verlauf des ersten Reiters ist zurück
        Assert.Single(state.Document.Items);
        session.Undo();
        session.Undo();
        Assert.Empty(state.Document.Items);
        state.SwitchTab(tab);
        Assert.Single(state.Document.Items);
        Assert.True(session.Undo());
        Assert.Single(session.History.RedoDescriptions);

        // Schließen: ohne Rückfrage-Funktion wird nicht gefragt; der letzte Reiter bekommt ein leeres Etikett
        Assert.True(await state.CloseTabAsync(tab));
        Assert.Single(state.Tabs);
        Assert.Same(first, state.ActiveTab);
        Assert.True(await state.CloseTabAsync(first));
        Assert.Single(state.Tabs);
        Assert.Empty(state.Document.Items);
    }

    [Fact]
    public void Fangen_an_Objekten_Kanten_Mitten_und_Hilfslinien()
    {
        var page = new RectMm(0, 0, 100, 50);
        var target = new RectMm(40, 20, 20, 10);
        var moving = new RectMm(0, 0, 10, 10);
        // 29,2 mm nach rechts: die rechte Kante (39,2) fängt an der linken Kante des Ziels (40)
        var result = SnapEngine.Snap(moving, 29.2, 3, [target], page, [], 1);
        Assert.Equal(30, result.Dx, 6);
        Assert.Equal(3, result.Dy, 6);
        Assert.Contains(result.Lines, l => l.Vertical && l.Position == 40);
        // Mitte an der Mitte des Etiketts (50)
        result = SnapEngine.Snap(moving, 44.5, 0, [], page, [], 1);
        Assert.Equal(45, result.Dx, 6);
        // Hilfslinie
        result = SnapEngine.Snap(moving, 0, 31.6, [], page, [new GuideLine(true, 42)], 1);
        Assert.Equal(32, result.Dy, 6);
        // Zu weit weg: nichts
        result = SnapEngine.Snap(moving, 12.5, 4.5, [target], page, [], 1);
        Assert.Equal((12.5, 4.5), (result.Dx, result.Dy));
        Assert.Empty(result.Lines);
        // Winkel rasten bei Vierteldrehungen, mit Schritt auf Vielfache
        Assert.Equal(90, SnapEngine.SnapAngle(88));
        Assert.Equal(84, SnapEngine.SnapAngle(84));
        Assert.Equal(45, SnapEngine.SnapAngle(50, 15));
        Assert.Equal(0, SnapEngine.SnapAngle(-1));
    }

    [Fact]
    public void Papier_mit_mehreren_Etiketten_Raendern_und_Bogen()
    {
        var setup = new LabelSetup { WidthMm = 50, HeightMm = 30 };
        Assert.False(SheetLayout.For(setup, 50, 30).HasPaper);
        setup.Layout.Columns = 3;
        setup.Layout.HorizontalGapMm = 2;
        setup.Layout.MarginLeftMm = 5;
        var sheet = SheetLayout.For(setup, 50, 30);
        Assert.True(sheet.HasPaper);
        Assert.Equal(3, sheet.Cells.Count);
        Assert.Equal(new RectMm(104, 0, 50, 30), sheet.Cells[2]);
        Assert.Equal((-5.0, 159.0), (sheet.X, sheet.Width));
        setup.Paper.Kind = PaperKind.Sheet;
        setup.Paper.WidthMm = 210;
        setup.Paper.HeightMm = 297;
        sheet = SheetLayout.For(setup, 50, 30);
        Assert.True(sheet.IsSheet);
        Assert.Equal((210.0, 297.0), (sheet.Width, sheet.Height));
    }

    [Fact]
    public void Werkzeugkasten_erzeugt_jede_Objektart_mit_brauchbaren_Werten()
    {
        foreach (var kind in Enum.GetValues<ItemKind>())
        {
            var item = DesignerSession.Create(kind);
            Assert.NotNull(item);
            // Jede Art läuft durch das Dateiformat
            var copy = LabelFile.Deserialize(LabelFile.Serialize(new LabelDocument { Items = [item] })).Items.Single();
            Assert.Equal(item.GetType(), copy.GetType());
        }
        // Pfeil und formatierter Text aus der Zwischenablage stehen nur im Menü „Einfügen“ (B4)
        Assert.Equal(Enum.GetValues<ItemKind>().Count(k => k is not (ItemKind.Arrow or ItemKind.RichTextFromClipboard)), UI.Designer.Toolbox.Kinds.Length);
    }

    [Fact]
    public void Befehl_im_Etikett_mit_2000_Elementen_bleibt_schnell()
    {
        var (state, session) = Empty();
        using var owner = state;
        session.Edit(_ =>
        {
            for (int i = 0; i < 2000; i++)
                state.Document.Items.Add(new RectangleItem { X = i % 90, Y = i / 90 % 45, WidthMm = 3, HeightMm = 2 });
        });
        session.Select([state.Document.Items[5].Id]);
        _ = session.Analysis;
        // C13: Robust unter Last – drei Durchgänge zu je 5 Befehlen, es zählt der schnellste. Ein langsamer Befehl ist in jedem
        // Durchgang langsam; eine kurze Last auf dem Testrechner trifft nicht alle drei.
        const int runs = 5;
        double perCommand = double.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < runs; i++)
            {
                session.Nudge(1, 0, fine: false);
                session.EndMerge();
                _ = session.Analysis;
            }
            watch.Stop();
            perCommand = Math.Min(perCommand, watch.Elapsed.TotalMilliseconds / runs);
        }
        // IC-397 nennt rund 19 ms; hier mit Schnappschuss und neuer Anordnung je Befehl, großzügige Grenze gegen Ausreißer
        Assert.True(perCommand < 1000, $"Ein Befehl dauerte {perCommand:0} ms");
    }

    [Fact]
    public void Wiederherstellung_sichert_ungespeicherte_Reiter_und_oeffnet_sie_beim_naechsten_Start()
    {
        using var temp = new TestSupport.TempFolder();
        var folder = Path.Combine(temp.Path, "Wiederherstellung");
        string[] Copies() => Directory.GetFiles(folder, "reiter-*", SearchOption.AllDirectories);
        var (state, session) = Empty();
        using (state)
        {
            state.EnableRecovery(folder, startTimer: false);
            Assert.Equal(0, state.SaveRecovery()); // nichts ungespeichert
            Box(session, 10, 10);
            state.NewTab();
            Box(session, 20, 20);
            Box(session, 30, 30);
            Assert.Equal(2, state.SaveRecovery());
            Assert.Equal(2, Copies().Length);
        }
        // „Absturz“: der nächste Start findet die Sicherungen
        var (next, _) = Empty();
        using (next)
        {
            next.EnableRecovery(folder, startTimer: false);
            Assert.Equal(2, next.Tabs.Count);
            Assert.True(next.AnyDirty);
            Assert.Contains("2", next.StartupProblem);
            Assert.Equal([1, 2], next.Tabs.Select(t => (ReferenceEquals(t, next.ActiveTab) ? next.Document : t.Document).Items.Count).Order());
            Assert.Equal(2, Copies().Length); // liegen weiter da, bis die Reiter gespeichert oder geschlossen sind
            next.SaveRecovery();
            Assert.Equal(2, Copies().Length);
            next.ClearRecovery(); // ordentliches Ende
            Assert.Empty(Copies());
        }
    }
}
