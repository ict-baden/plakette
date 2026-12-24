// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

/// <summary>Marker an einem Objekt (UI-550 … UI-556, Treue-Abzeichen IC-391).</summary>
internal enum ObjectMarker
{
    /// <summary>Gesperrt.</summary>
    Locked,
    /// <summary>Inhalt aus einer Datenquelle.</summary>
    DataSource,
    /// <summary>Inhalt mit einem Zähler.</summary>
    Counter,
    /// <summary>Geht als Druckerelement an den Drucker.</summary>
    PrinterElement,
    /// <summary>Geht als Grafik an den Drucker.</summary>
    Graphic,
    /// <summary>B16: Inhalt aus einer Variablen mit Aktionen bei Änderung (Ereignis-Marker).</summary>
    Events,
}

/// <summary>Die Überlagerung der Arbeitsfläche: Papier, Raster, Druckbereich, Auswahl, Anfasser, Marker, Hilfslinien.</summary>
internal sealed partial class LabelCanvas
{
    /// <summary>Farbe der Hilfslinien beim Fangen (magenta, UI-444).</summary>
    private static readonly IBrush s_snapBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0x1E, 0xB4));

    /// <summary>Farbe der Hilfslinien aus dem Lineal.</summary>
    private static readonly IBrush s_guideBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x00, 0x9C, 0xD8));

    /// <summary>Druckbereich (rote Linie, UI-446).</summary>
    private static readonly IBrush s_printAreaBrush = new ImmutableSolidColorBrush(Color.FromArgb(0xC0, 0xD1, 0x34, 0x38));

    /// <summary>Papier eines Bogens (gelb, UI-437) und weitere Etiketten nebeneinander (grau, UI-439).</summary>
    private static readonly IBrush s_paperBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xC2));
    private static readonly IBrush s_rollBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
    private static readonly IBrush s_ghostBrush = new ImmutableSolidColorBrush(Color.FromArgb(0xFF, 0xD8, 0xD8, 0xD8));

    /// <summary>Marker unten rechts am Objekt (blau, UI-550).</summary>
    private static readonly IBrush s_markerBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xD1));

    /// <summary>Halbtransparenter Rahmen beim Überfahren (UI-557).</summary>
    private static readonly IBrush s_hoverBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x80, 0x1F, 0x6F, 0xD1));

    private static readonly Typeface s_markerFont = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    private void DrawSheet(DrawingContext context, Rect label)
    {
        var sheet = Sheet;
        if (!sheet.HasPaper) return;
        var paper = ToScreen(new RectMm(sheet.X, sheet.Y, sheet.Width, sheet.Height));
        context.FillRectangle(sheet.IsSheet ? s_paperBrush : s_rollBrush, paper);
        foreach (var cell in sheet.Cells.Skip(1)) context.FillRectangle(s_ghostBrush, ToScreen(cell));
        // Ränder als schwarze Linie (UI-447)
        if (sheet.X < 0 || sheet.Y < 0 || sheet.Width > sheet.Margins.Width + 1e-9 || sheet.Height > sheet.Margins.Height + 1e-9)
            context.DrawRectangle(null, new Pen(Brushes.Black, 1, new DashStyle([4, 3], 0)), ToScreen(sheet.Margins).Inflate(0.5));
        _ = label;
    }

    private void DrawGrid(DrawingContext context, Rect label)
    {
        if (GridBrush is not { } brush || _session is null) return;
        // Raster je Achse (B18: eigene senkrechte Rastergröße) mit Versatz
        double step = _session.GridMm, stepY = _session.GridYMm;
        if (!(step > 0) || !(stepY > 0)) return;
        // Zu dichte Punkte zusammenfassen: mindestens 6 Bildschirmpunkte Abstand
        while (step * PixelsPerMm < 6) step *= 2;
        while (stepY * PixelsPerMm < 6) stepY *= 2;
        var (w, h) = LabelSizeMm;
        double offsetX = Mod(_session.GridOffsetXMm, step), offsetY = Mod(_session.GridOffsetYMm, stepY);
        // Punktraster (UI-470): kräftiger als Linien, damit es auf dem weißen Etikett sichtbar bleibt
        var dot = brush is ISolidColorBrush { Color: var c } ? new ImmutableSolidColorBrush(Color.FromArgb((byte)Math.Min(255, c.A * 5), c.R, c.G, c.B)) : brush;
        var visible = new Rect(Bounds.Size).Intersect(label);
        if (visible.Width <= 0 || visible.Height <= 0) return;
        double firstX = offsetX + Math.Max(0, Math.Floor(((visible.X - label.X) / PixelsPerMm - offsetX) / step)) * step;
        double firstY = offsetY + Math.Max(0, Math.Floor(((visible.Y - label.Y) / PixelsPerMm - offsetY) / stepY)) * stepY;
        using (KeepTransform(context))
        using (context.PushClip(label))
        {
            for (double y = firstY; y <= h + 1e-9; y += stepY)
            {
                double py = Math.Round(label.Y + y * PixelsPerMm);
                if (py > visible.Bottom) break;
                for (double x = firstX; x <= w + 1e-9; x += step)
                {
                    double px = Math.Round(label.X + x * PixelsPerMm);
                    if (px > visible.Right) break;
                    context.FillRectangle(dot, new Rect(px - 0.75, py - 0.75, 1.5, 1.5));
                }
            }
        }
    }

    /// <summary>
    /// Um einen Ausschnitt (<c>PushClip</c>, <c>PushGeometryClip</c>) legen, nach dem noch gezeichnet wird: Avalonia 12.2 liest
    /// nach dem Ende eines Ausschnitts die Transformation aus Skia zurück, und darin steckt der Maßstab des Zielbilds schon. In
    /// ein Bild mit anderem Maßstab als 1 (<c>--screenshots</c>, <c>live_screenshot</c> großer Fenster) rechnet der nächste Text
    /// ihn deshalb doppelt ein, und alles danach liegt daneben. Die eigene Transformation darum stellt den Stand davor wieder her.
    /// </summary>
    private static DrawingContext.PushedState KeepTransform(DrawingContext context) => context.PushTransform(Matrix.Identity);

    private static double Mod(double value, double step) => double.IsFinite(value) ? ((value % step) + step) % step : 0;

    /// <summary>
    /// Druckbereich als rote Linie: was rechts bzw. unten über die Verschiebung des Ursprungs (<c>^LH</c>) hinausragt, fällt
    /// beim Druck vom Etikett.
    /// </summary>
    private void DrawPrintArea(DrawingContext context, Rect label)
    {
        if (_session is null || !_session.State.View.ShowPrintArea) return;
        var setup = _session.Setup;
        var (w, h) = LabelSizeMm;
        double right = Math.Max(0, w - Math.Max(0, setup.OffsetXMm)), bottom = Math.Max(0, h - Math.Max(0, setup.OffsetYMm));
        var area = ToScreen(new RectMm(0, 0, right, bottom));
        context.DrawRectangle(null, new Pen(s_printAreaBrush, 1), area.Deflate(0.5));
        _ = label;
    }

    private void DrawItems(DrawingContext context)
    {
        var session = _session!;
        var analysis = session.Analysis;
        var view = session.State.View;
        var errorPen = new Pen(ErrorBrush, 1.5, new DashStyle([3, 2], 0));
        var errorFill = ErrorBrush is ISolidColorBrush { Color: var c }
            ? new ImmutableSolidColorBrush(Color.FromArgb(0x40, c.R, c.G, c.B))
            : null;
        var selectionPen = new Pen(SelectionBrush, 1.5);
        var lockedPen = new Pen(SelectionBrush, 1.5, new DashStyle([2, 2], 0));
        var groupPen = new Pen(SelectionBrush, 1, new DashStyle([5, 3], 0));
        var selected = new List<Rect>();
        foreach (var info in analysis.Items)
        {
            var rect = ToScreen(info.BoundsMm).Inflate(1.5);
            bool isSelected = session.IsSelected(info.Item);
            if (info.Error is not null && !info.IsGroup)
            {
                // Rot getönt mit Kreuz (wie die Fehlermarke des Renderers), darum gestrichelt; rotes Zeichen oben links (UI-560)
                var area = ToScreen(info.BoundsMm);
                context.DrawRectangle(errorFill, null, area);
                context.DrawLine(errorPen, area.TopLeft, area.BottomRight);
                context.DrawLine(errorPen, area.BottomLeft, area.TopRight);
                context.DrawRectangle(null, errorPen, rect.Inflate(isSelected ? 2 : 0));
                DrawErrorBadge(context, area.TopLeft);
            }
            if (isSelected)
            {
                // Gruppe mit eigenem Rahmen (UI-491)
                context.DrawRectangle(null, info.IsGroup ? groupPen : session.IsLocked(info.Item) ? lockedPen : selectionPen, info.IsGroup ? rect.Inflate(2) : rect);
                selected.Add(rect);
            }
            if (view.ShowLocked && info.Depth == 0 && session.IsLocked(info.Item) && !isSelected) DrawMarkers(context, info, rect, lockedOnly: true);
        }
        // Nach allen Rahmen, damit keiner durch einen Namen läuft
        foreach (var info in NamedItems()) DrawName(context, session.DisplayName(info.Item), ToScreen(info.BoundsMm).Inflate(1.5).TopLeft);
        // Gemeinsamer Rahmen der Mehrfachauswahl (UI-523)
        if (selected.Count > 1)
        {
            var union = selected.Aggregate((a, b) => a.Union(b)).Inflate(3);
            context.DrawRectangle(null, new Pen(SelectionBrush, 1, new DashStyle([1, 3], 0)), union);
        }
        if (_hover is { } hover && analysis.For(hover) is { } hoverInfo && _mode == Mode.None)
        {
            DrawHover(context, hoverInfo);
            DrawMarkers(context, hoverInfo, ToScreen(hoverInfo.BoundsMm).Inflate(1.5), lockedOnly: false);
        }
        foreach (var item in session.SelectedItems.Take(MaxDecorated))
            if (analysis.For(item) is { } info && !ReferenceEquals(item, _hover)) DrawMarkers(context, info, ToScreen(info.BoundsMm).Inflate(1.5), lockedOnly: false);

        if (session.SingleItem is { } single && analysis.For(single) is { } one)
        {
            var handlePen = new Pen(SelectionBrush, 1);
            if (single is LineItem line && !session.IsLocked(line))
            {
                foreach (var point in LineEnds(line)) context.DrawEllipse(HandleFill, handlePen, point, HandleSize / 2 + 0.5, HandleSize / 2 + 0.5);
            }
            else
            {
                foreach (var (_, point) in Handles(single, one.BoundsMm))
                    context.DrawRectangle(HandleFill, handlePen, new Rect(point.X - HandleSize / 2, point.Y - HandleSize / 2, HandleSize, HandleSize));
            }
            if (RotateHandle(single) is { } rotate)
            {
                var top = new Point(rotate.X, ToScreen(one.BoundsMm).Y - 1.5);
                context.DrawLine(handlePen, top, rotate);
                context.DrawEllipse(HandleFill, handlePen, rotate, HandleSize / 2 + 1, HandleSize / 2 + 1);
            }
            // Ankerpunkt (Raute): bleibt stehen, wenn der Inhalt wächst; Strg+Klick auf einen Anfasser setzt ihn
            var anchor = AnchorPoint(single, one.BoundsMm);
            var diamond = new StreamGeometry();
            using (var g = diamond.Open())
            {
                g.BeginFigure(new Point(anchor.X, anchor.Y - 5), true);
                g.LineTo(new Point(anchor.X + 5, anchor.Y));
                g.LineTo(new Point(anchor.X, anchor.Y + 5));
                g.LineTo(new Point(anchor.X - 5, anchor.Y));
                g.EndFigure(true);
            }
            context.DrawGeometry(SelectionBrush, new Pen(HandleFill, 1), diamond);
        }
    }

    /// <summary>
    /// An welchen Objekten der Name steht: am gewählten und an dem unter der Maus immer, an allen anderen nur mit dem
    /// Objektmarker dafür – sonst verdecken die Namen das Etikett. UX-002: bei sehr vielen Objekten auch dann nur an der
    /// Auswahl (2.000 Beschriftungen je Bild kosteten Sekunden) und höchstens an <see cref="MaxDecorated"/> gewählten.
    /// </summary>
    internal IEnumerable<ItemInfo> NamedItems()
    {
        if (_session is not { } session) yield break;
        var items = session.Analysis.Items;
        bool all = session.State.View.ShowNames && items.Count <= ManyItems;
        int selected = 0;
        foreach (var info in items)
            if (all && info.Depth == 0 || session.IsSelected(info.Item) && selected++ < MaxDecorated || _mode == Mode.None && ReferenceEquals(info.Item, _hover))
                yield return info;
    }

    /// <summary>Rotes Fehlerzeichen (Kreis mit „!“) an der Ecke des Objekts.</summary>
    private void DrawErrorBadge(DrawingContext context, Point at)
    {
        if (ErrorBrush is null) return;
        var center = new Point(at.X + 6, at.Y + 6);
        context.DrawEllipse(ErrorBrush, null, center, 6, 6);
        var text = new FormattedText("!", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_markerFont, 10, Brushes.White);
        context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    /// <summary>Halbtransparenter Rahmen in der Form des Objekts (Rechteck, Ellipse, Linie).</summary>
    private void DrawHover(DrawingContext context, ItemInfo info)
    {
        var pen = new Pen(s_hoverBrush, 2);
        var rect = ToScreen(info.BoundsMm);
        switch (info.Item)
        {
            case EllipseItem:
                context.DrawEllipse(null, pen, rect.Center, rect.Width / 2, rect.Height / 2);
                break;
            case LineItem line:
                var ends = LineEnds(line).ToList();
                if (ends.Count == 2) context.DrawLine(new Pen(s_hoverBrush, Math.Max(3, line.ThicknessMm * PixelsPerMm + 2)), ends[0], ends[1]);
                break;
            default:
                context.DrawRectangle(null, pen, rect.Inflate(1));
                break;
        }
    }

    /// <summary>Ab so vielen Objekten zeigt die Fläche Namen auch mit dem Objektmarker nur an der Auswahl (UX-002).</summary>
    internal const int ManyItems = 500;

    /// <summary>Höchstens so viele gewählte Objekte bekommen Namen und Marker (UX-002).</summary>
    internal const int MaxDecorated = 200;

    // UX-002: Beschriftungen der Marker („P“, „G“ …) einmal gesetzt
    private static readonly Dictionary<string, FormattedText> s_markerTexts = new(StringComparer.Ordinal);

    // UX-002: gesetzte Namen je Text und Sprache gemerkt – bei 2.000 Objekten kostete das Setzen jedes Bild Sekunden
    private static readonly Dictionary<(string Name, string Culture), FormattedText> s_names = [];

    private static FormattedText NameText(string name)
    {
        var key = (name, CultureInfo.CurrentCulture.Name);
        if (s_names.TryGetValue(key, out var text)) return text;
        if (s_names.Count > 8192) s_names.Clear();
        return s_names[key] = new FormattedText(name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, s_markerFont, 10, Brushes.White);
    }

    private static void DrawName(DrawingContext context, string name, Point at)
    {
        var text = NameText(name);
        var box = new Rect(at.X, at.Y - text.Height - 2, text.Width + 6, text.Height + 2);
        context.FillRectangle(s_markerBrush, box, 2);
        context.DrawText(text, new Point(box.X + 3, box.Y + 1));
    }

    /// <summary>
    /// Marker unten rechts (UI-550 … UI-556): gesperrt, Datenquelle, Zähler, Druckerelement oder Grafik. Mit
    /// <paramref name="lockedOnly"/> nur das Schloss (gesperrte Objekte zeigen es immer).
    /// </summary>
    private void DrawMarkers(DrawingContext context, ItemInfo info, Rect rect, bool lockedOnly)
    {
        var session = _session!;
        var view = session.State.View;
        var markers = Markers(session, info.Item, view, lockedOnly);
        if (markers.Count == 0) return;
        double x = rect.Right + 2;
        double y = rect.Bottom + 2;
        foreach (var marker in markers.AsEnumerable().Reverse())
        {
            FormattedText? text = marker switch
            {
                ObjectMarker.DataSource => Label(CanvasStrings.Canvas_Marker_DataSource),
                ObjectMarker.Counter => Label(CanvasStrings.Canvas_Marker_Counter),
                ObjectMarker.PrinterElement => Label(CanvasStrings.Canvas_Marker_PrinterElement),
                ObjectMarker.Graphic => Label(CanvasStrings.Canvas_Marker_Graphic),
                ObjectMarker.Events => Label(FormStrings.Form_Ui_EventsMarker),
                _ => null,
            };
            double width = Math.Max(14, (text?.Width ?? 0) + 6);
            x -= width + 2;
            var box = new Rect(x, y, width, 14);
            context.FillRectangle(s_markerBrush, box, 3);
            if (text is not null) context.DrawText(text, new Point(box.X + (box.Width - text.Width) / 2, box.Y + (box.Height - text.Height) / 2));
            else DrawPadlock(context, box.Center);
        }
        static FormattedText Label(string value)
        {
            if (s_markerTexts.TryGetValue(value, out var text)) return text;
            if (s_markerTexts.Count > 256) s_markerTexts.Clear();
            return s_markerTexts[value] = new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_markerFont, 9, Brushes.White);
        }
    }

    /// <summary>Ein kleines Schloss (gesperrt) um den Mittelpunkt.</summary>
    private static void DrawPadlock(DrawingContext context, Point center)
    {
        var white = new Pen(Brushes.White, 1.2);
        context.FillRectangle(Brushes.White, new Rect(center.X - 3.5, center.Y - 1, 7, 5), 1);
        var shackle = new StreamGeometry();
        using (var g = shackle.Open())
        {
            g.BeginFigure(new Point(center.X - 2.2, center.Y - 1), false);
            g.LineTo(new Point(center.X - 2.2, center.Y - 2.8));
            g.ArcTo(new Point(center.X + 2.2, center.Y - 2.8), new Size(2.2, 2.2), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(center.X + 2.2, center.Y - 1));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, white, shackle);
    }

    /// <summary>Die Marker eines Objekts (für die Fläche und die Tests).</summary>
    internal static List<ObjectMarker> Markers(DesignerSession session, LabelItem item, DesignerViewOptions view, bool lockedOnly)
    {
        var result = new List<ObjectMarker>();
        if (view.ShowLocked && session.IsLocked(item)) result.Add(ObjectMarker.Locked);
        if (lockedOnly) return result;
        string content = item switch
        {
            TextItemBase text => text.Content,
            BarcodeItem barcode => barcode.Content,
            _ => "",
        };
        var template = content.Length > 0 ? Template.Parse(content) : null;
        IReadOnlyList<string> names = template is { IsValid: true } ? template.ReferencedNames : [];
        if (view.ShowDataSources && names.Count > 0) result.Add(ObjectMarker.DataSource);
        if (view.ShowCounters && names.Any(n => session.Variables.Any(v => v is CounterVariable && string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))))
            result.Add(ObjectMarker.Counter);
        if (view.ShowPrinterElements) result.Add(PrintsAsElement(item) ? ObjectMarker.PrinterElement : ObjectMarker.Graphic);
        // B16: Ereignis-Marker – eine verwendete Variable hat Aktionen bei Änderung
        if (view.ShowEvents && names.Any(n => session.Variables.Any(v => v.OnChange.Count > 0 && string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))))
            result.Add(ObjectMarker.Events);
        return result;
    }

    /// <summary>
    /// Geht das Objekt voraussichtlich als Druckerelement an den Drucker (Treue-Abzeichen „P“) oder als Grafik („G“)? Die
    /// genaue Entscheidung trifft der ZPL-Erzeuger; hier zählt die Objektart und die Druckoptimierung.
    /// </summary>
    internal static bool PrintsAsElement(LabelItem item)
    {
        if (item.PrintMode == PrintElementMode.AlwaysGraphic || !ItemGeometry.IsQuarterTurn(item.Angle)) return false;
        return item switch
        {
            TextItem text => text.Font == TextFont.Printer,
            BarcodeItem or LineItem or RectangleItem or EllipseItem or InverseItem or RfidTagItem or NfcTagItem => true,
            _ => false,
        };
    }

    private void DrawGuides(DrawingContext context)
    {
        if (_session is null) return;
        var guidePen = new Pen(s_guideBrush, 1, new DashStyle([6, 3], 0));
        foreach (var guide in _session.Guides) DrawGuide(context, guide, guidePen);
        if (_guideDrag is { } dragging) DrawGuide(context, dragging, new Pen(s_guideBrush, 1));
        var snapPen = new Pen(s_snapBrush, 1);
        foreach (var line in _snapLines)
        {
            var a = line.Vertical ? ToScreen(line.Position, line.From) : ToScreen(line.From, line.Position);
            var b = line.Vertical ? ToScreen(line.Position, line.To) : ToScreen(line.To, line.Position);
            context.DrawLine(snapPen, a, b);
        }
    }

    private void DrawGuide(DrawingContext context, GuideLine guide, Pen pen)
    {
        var size = Bounds.Size;
        if (guide.Horizontal)
        {
            double y = Math.Round(ToScreen(0, guide.PositionMm).Y) + 0.5;
            context.DrawLine(pen, new Point(0, y), new Point(size.Width, y));
        }
        else
        {
            double x = Math.Round(ToScreen(guide.PositionMm, 0).X) + 0.5;
            context.DrawLine(pen, new Point(x, 0), new Point(x, size.Height));
        }
    }

    private void DrawGesture(DrawingContext context)
    {
        if (_mode is Mode.Frame or Mode.InsertFrame && _frameStarted)
        {
            var frame = new Rect(_pressPoint, _currentPoint).Normalize();
            context.DrawRectangle(FrameFill, new Pen(SelectionBrush, 1, _mode == Mode.InsertFrame ? new DashStyle([4, 2], 0) : null), frame);
        }
    }

    // ================= Anfasser =================

    /// <summary>Griffe des Objekts mit ihrer Lage auf der Fläche (8 an Ecken und Kantenmitten, soweit die Objektart sie hat).</summary>
    private IEnumerable<(ResizeHandle Handle, Point Point)> Handles(LabelItem item, RectMm bounds)
    {
        if (_session is null || _session.IsLocked(item)) yield break;
        // Freier Winkel: Griffe am gedrehten Rahmen (RotatedResize.cs)
        if (!ItemGeometry.IsQuarterTurn(item.Angle))
        {
            foreach (var rotated in RotatedHandles(item, bounds)) yield return rotated;
            yield break;
        }
        var allowed = DesignerSession.HandlesFor(item);
        if (allowed == ResizeHandle.None) yield break;
        var r = ToScreen(bounds).Inflate(1.5);
        bool horizontal = (allowed & (ResizeHandle.Left | ResizeHandle.Right)) != 0;
        bool vertical = (allowed & (ResizeHandle.Top | ResizeHandle.Bottom)) != 0;
        if (horizontal)
        {
            yield return (ResizeHandle.Left, new Point(r.X, r.Center.Y));
            yield return (ResizeHandle.Right, new Point(r.Right, r.Center.Y));
        }
        if (vertical)
        {
            yield return (ResizeHandle.Top, new Point(r.Center.X, r.Y));
            yield return (ResizeHandle.Bottom, new Point(r.Center.X, r.Bottom));
        }
        if (horizontal && vertical)
        {
            yield return (ResizeHandle.TopLeft, r.TopLeft);
            yield return (ResizeHandle.TopRight, r.TopRight);
            yield return (ResizeHandle.BottomLeft, r.BottomLeft);
            yield return (ResizeHandle.BottomRight, r.BottomRight);
        }
    }

    /// <summary>Die neun Punkte des umschließenden Rechtecks (für Strg+Klick: Ankerpunkt setzen).</summary>
    private IEnumerable<(AnchorPoint Anchor, Point Point)> AnchorPoints(RectMm bounds)
    {
        var r = ToScreen(bounds).Inflate(1.5);
        foreach (var anchor in Enum.GetValues<AnchorPoint>())
        {
            var (fx, fy) = ItemGeometry.AnchorFraction(anchor);
            yield return (anchor, new Point(r.X + fx * r.Width, r.Y + fy * r.Height));
        }
    }

    /// <summary>Der Ankerpunkt des Objekts auf der Fläche.</summary>
    private Point AnchorPoint(LabelItem item, RectMm bounds)
    {
        var (fx, fy) = ItemGeometry.AnchorFraction(item.Anchor);
        var r = ToScreen(bounds);
        return new Point(r.X + fx * r.Width, r.Y + fy * r.Height);
    }

    /// <summary>Der Dreh-Anfasser über der Mitte der oberen Kante; null bei gesperrten Objekten und Gruppen.</summary>
    private Point? RotateHandle(LabelItem item)
    {
        if (_session is null || _session.IsLocked(item) || item is GroupItem || _session.Analysis.For(item) is not { } info) return null;
        var r = ToScreen(info.BoundsMm);
        return new Point(r.Center.X, r.Y - 22);
    }

    /// <summary>Die beiden Endpunkte einer Linie auf der Fläche.</summary>
    private IEnumerable<Point> LineEnds(LineItem line)
    {
        if (_session is null) yield break;
        var (start, end) = LineEndsMm(line);
        yield return ToScreen(start.X, start.Y);
        yield return ToScreen(end.X, end.Y);
    }

    /// <summary>Endpunkte einer Linie in mm auf der Seite (relative Lage und Gruppe eingerechnet).</summary>
    private (PointMm Start, PointMm End) LineEndsMm(LineItem line)
    {
        var session = _session!;
        var (ax, ay) = session.AnchorPositionMm(line);
        var (ox, oy) = session.ContainerOrigin(line);
        var probe = new LineItem { X = ax, Y = ay, Angle = line.Angle, LengthMm = line.LengthMm, ThicknessMm = line.ThicknessMm, Anchor = line.Anchor };
        var (start, end) = ItemGeometry.LineEndpoints(probe);
        return (new PointMm(start.X + ox, start.Y + oy), new PointMm(end.X + ox, end.Y + oy));
    }
}
