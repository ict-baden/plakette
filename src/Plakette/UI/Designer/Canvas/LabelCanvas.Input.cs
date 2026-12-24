// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

/// <summary>Befehle, die die Fläche an die Seite weitergibt (Zwischenablage, Eigenschaften, Zoom …).</summary>
internal enum CanvasCommand
{
    /// <summary>Kopieren (Strg+C).</summary>
    Copy,
    /// <summary>Ausschneiden (Strg+X).</summary>
    Cut,
    /// <summary>Einfügen (Strg+V), an der Maus, wenn sie über der Fläche steht.</summary>
    Paste,
    /// <summary>Format aufnehmen (Strg+Umschalt+C).</summary>
    CopyFormat,
    /// <summary>Format übertragen (Strg+Umschalt+V).</summary>
    ApplyFormat,
    /// <summary>Text direkt bearbeiten (F2).</summary>
    InlineEdit,
    /// <summary>
    /// Inhalt bearbeiten (Doppelklick auf ein Objekt): Text direkt auf der Fläche mit dem Cursor an der Klickstelle
    /// (<see cref="LabelCanvas.EditPoint"/>), sonst die Eigenschaften mit dem Inhaltsfeld.
    /// </summary>
    EditContent,
    /// <summary>Eigenschaften zeigen (Doppelklick, Eingabe).</summary>
    Properties,
    /// <summary>Eigenschaften ein- und ausblenden (F4).</summary>
    ToggleProperties,
    /// <summary>Vergrößern (Strg+Num+).</summary>
    ZoomIn,
    /// <summary>Verkleinern (Strg+Num−).</summary>
    ZoomOut,
    /// <summary>Ganzes Etikett (Strg+0).</summary>
    ZoomFit,
}

/// <summary>Maus und Tastatur der Arbeitsfläche.</summary>
internal sealed partial class LabelCanvas
{
    private enum Mode { None, Pending, Move, Resize, Frame, Rotate, LineEnd, Pan, Guide, InsertFrame }

    /// <summary>Wo der Doppelklick lag (Punkte der Fläche), solange <see cref="CanvasCommand.EditContent"/> läuft; sonst null.</summary>
    internal Point? EditPoint { get; private set; }

    private Mode _mode;

    /// <summary>Zieht oder drückt die Maus gerade etwas auf der Fläche?</summary>
    internal bool IsPointerBusy => _mode != Mode.None;

    private Point _pressPoint, _currentPoint;
    private LabelItem? _anchor;
    private RectMm _anchorStart;
    private List<LabelItem> _moving = [];
    private (double X, double Y) _applied;
    private ResizeHandle _resizeHandle;
    private RectMm _lastResize;
    private bool _frameAdd, _frameStarted;
    private IReadOnlyList<string> _frameBase = [];
    private IPointer? _capturedPointer;
    private LabelItem? _hover;
    private IReadOnlyList<SnapLine> _snapLines = [];
    private GuideLine? _guideDrag;
    private bool _lineStart;
    private bool _spaceDown;
    private Point _panLast;

    /// <summary>Ein Werkzeug des Werkzeugkastens ist gewählt: der nächste Klick (bzw. ein aufgezogener Rahmen) fügt ein.</summary>
    public Func<LabelItem>? Tool { get; set; }

    /// <summary>Das Werkzeug wurde benutzt oder abgebrochen.</summary>
    public event Action? ToolFinished;

    /// <summary>„Format übertragen“ ist aktiv (Pinsel): ein Klick auf ein Objekt überträgt das aufgenommene Format.</summary>
    public bool FormatPainterArmed { get; set; }

    /// <summary>Der Pinsel wurde beendet (Esc).</summary>
    public event Action? FormatPainterFinished;

    /// <summary>Die Ansicht soll um den Vektor (Bildschirmpunkte) rollen (Leertaste+Ziehen, mittlere Maustaste, Umschalt+Mausrad).</summary>
    public event Action<Vector>? PanBy;

    /// <summary>Befehl für die Seite (Zwischenablage, Eigenschaften, Zoom).</summary>
    public event Action<CanvasCommand>? Command;

    /// <summary>Mausposition in mm auf dem Etikett (Statusleiste); null außerhalb der Fläche.</summary>
    public event Action<(double X, double Y)?>? PointerPosition;

    /// <summary>Wo zuletzt die Maus über der Fläche stand (mm), sonst null – Einfügen an der Maus.</summary>
    public (double X, double Y)? LastPointerMm { get; private set; }

    /// <summary>Wo das Kontextmenü geöffnet wurde (mm).</summary>
    public (double X, double Y)? ContextPointMm { get; private set; }

    /// <summary>Ziehen beginnt bzw. endet (für die Hinweisleiste: Umschalt hält waagerecht/senkrecht bzw. das Seitenverhältnis).</summary>
    public event Action<string?>? GestureHint;

    /// <summary>Das Objekt unter der Maus (Überfahren), sonst null.</summary>
    public LabelItem? HoverItem => _hover;

    // ================= Treffer =================

    /// <summary>
    /// Oberstes Objekt unter dem Punkt der Fläche (das Blatt, keine Gruppe), sonst null. Objekte gesperrter Ebenen werden
    /// nicht getroffen. Ungefüllte Rechtecke und Ellipsen trifft man nur auf dem Strich (Toleranz) – ein Rahmen um das
    /// Etikett verdeckt so weder die Objekte noch die Rahmenauswahl.
    /// </summary>
    public LabelItem? LeafAt(Point point)
    {
        if (_session is null) return null;
        var (x, y) = ToMm(point);
        var items = _session.Analysis.Items.Where(i => !i.IsGroup && !_session.IsOnLockedLayer(i.Item)).ToList();
        int index = DesignerGeometry.HitTest(items.Select(i => HitShape.For(i.Item, i.BoundsMm)).ToList(), x, y, HitTolerance / PixelsPerMm);
        return index < 0 ? null : items[index].Item;
    }

    /// <summary>Das Objekt, das ein Klick an der Stelle wählt (in einer Gruppe die Gruppe, außer sie ist betreten).</summary>
    public LabelItem? ItemAt(Point point) => ItemAt(point, deep: false);

    private LabelItem? ItemAt(Point point, bool deep) => LeafAt(point) is { } leaf ? _session!.SelectableFor(leaf, deep) : null;

    private ResizeHandle HandleAt(Point point)
    {
        if (_session?.SingleItem is not { } item || _session.Analysis.For(item) is not { } info) return ResizeHandle.None;
        foreach (var (handle, at) in Handles(item, info.BoundsMm))
            if (Near(point, at)) return handle;
        return ResizeHandle.None;
    }

    private static bool Near(Point point, Point at) => Math.Abs(point.X - at.X) <= HandleSize / 2 + 2 && Math.Abs(point.Y - at.Y) <= HandleSize / 2 + 2;

    private int GuideAt(Point point)
    {
        if (_session is null) return -1;
        for (int i = _session.Guides.Count - 1; i >= 0; i--)
        {
            var guide = _session.Guides[i];
            var at = ToScreen(guide.PositionMm, guide.PositionMm);
            if (guide.Horizontal ? Math.Abs(point.Y - at.Y) <= 3 : Math.Abs(point.X - at.X) <= 3) return i;
        }
        return -1;
    }

    // ================= Maus =================

    private static KeyModifiers Primary => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_session is null) return;
        // Jeder Klick auf die Fläche (auch auf das schon gewählte Objekt) beendet eine Folge von Pfeiltasten
        _session.EndMerge();
        Focus();
        var point = e.GetPosition(this);
        var properties = e.GetCurrentPoint(this).Properties;
        bool ctrl = (e.KeyModifiers & Primary) != 0;
        bool additive = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool deep = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        _pressPoint = _currentPoint = point;

        // Ansicht verschieben: Leertaste + Ziehen oder mittlere Taste
        if (properties.IsMiddleButtonPressed || (properties.IsLeftButtonPressed && _spaceDown))
        {
            _mode = Mode.Pan;
            _panLast = e.GetPosition(TopLevel.GetTopLevel(this));
            Capture(e);
            return;
        }

        var item = ItemAt(point, deep);
        if (properties.IsRightButtonPressed)
        {
            ContextPointMm = ToMm(point);
            // Kontextmenü auf einem nicht gewählten Objekt: erst dieses wählen
            if (item is not null && !_session.IsSelected(item)) _session.Select([item.Id]);
            else if (item is null && !additive) _session.Select([]);
            return;
        }
        if (!properties.IsLeftButtonPressed) return;

        // Werkzeug: Klick fügt ein, Ziehen zieht einen Rahmen auf
        if (Tool is not null)
        {
            _mode = Mode.InsertFrame;
            _frameStarted = false;
            Capture(e);
            return;
        }

        // Format übertragen: Klick auf ein Objekt
        if (FormatPainterArmed && item is not null)
        {
            _session.ApplyFormat([item]);
            e.Handled = true;
            return;
        }

        // B11: Doppelklick auf die leere Fläche = Etiketteigenschaften (UI-721)
        if (e.ClickCount >= 2 && item is null && !additive)
        {
            RaiseEmptyDoubleClick();
            e.Handled = true;
            return;
        }

        // Doppelklick: Gruppe = betreten, sonst den Inhalt bearbeiten (Text direkt an der Klickstelle, Barcode und Co. in
        // den Eigenschaften mit dem Inhaltsfeld) – wie in Text- und Grafikprogrammen; umbenennen mit F2 in der Objektliste
        if (e.ClickCount >= 2 && item is not null)
        {
            if (item is GroupItem group)
            {
                _session.EnterGroup(group);
                if (ItemAt(point, deep: false) is { } child) _session.Select([child.Id]);
            }
            else
            {
                _session.Select([item.Id]);
                EditPoint = point;
                Command?.Invoke(CanvasCommand.EditContent);
                EditPoint = null;
            }
            e.Handled = true;
            return;
        }

        if (_session.SingleItem is { } single && _session.Analysis.For(single) is { } info)
        {
            // Strg+Klick auf einen Anfasser (bzw. eine Ecke/Kantenmitte/Mitte): Ankerpunkt dorthin
            if (ctrl && AnchorPoints(info.BoundsMm).Where(a => Near(point, a.Point)).Select(a => (AnchorPoint?)a.Anchor).FirstOrDefault() is { } anchorPoint)
            {
                _session.SetAnchor(single, anchorPoint);
                e.Handled = true;
                return;
            }
            if (RotateHandle(single) is { } rotate && Near(point, rotate))
            {
                _mode = Mode.Rotate;
                _anchor = single;
                _anchorStart = _session.ModelBoundsOf(single);
                _session.BeginGesture(_session.Describe(CanvasStrings.Canvas_History_Rotate, single));
                Capture(e);
                return;
            }
            if (single is LineItem line && !_session.IsLocked(line))
            {
                var ends = LineEnds(line).ToList();
                for (int i = 0; i < ends.Count; i++)
                {
                    if (!Near(point, ends[i])) continue;
                    _mode = Mode.LineEnd;
                    _anchor = line;
                    _lineStart = i == 0;
                    _session.BeginGesture(_session.Describe(CanvasStrings.Canvas_History_Resize, line));
                    Capture(e);
                    return;
                }
            }
            var handle = HandleAt(point);
            if (handle != ResizeHandle.None)
            {
                _mode = Mode.Resize;
                _anchor = single;
                // Aus den Modellwerten: die nicht gezogenen Kanten bleiben genau, die gezogene fängt genau am Raster
                _anchorStart = _session.ModelBoundsOf(single);
                _resizeHandle = handle;
                _rotatedStart = _session.UnrotatedSizeOf(single);
                GestureHint?.Invoke(CanvasStrings.Canvas_Hint_KeepAspect);
                Capture(e);
                return;
            }
        }

        if (item is null && GuideAt(point) is var guideIndex and >= 0)
        {
            _guideDrag = _session.Guides[guideIndex];
            _session.Guides.RemoveAt(guideIndex);
            _mode = Mode.Guide;
            Capture(e);
            return;
        }

        if (item is not null)
        {
            if (additive)
            {
                _session.Toggle(item.Id);
                if (!_session.IsSelected(item)) return;
            }
            else if (!_session.IsSelected(item)) _session.Select([item.Id]);
            _mode = Mode.Pending;
            _anchor = item;
            _anchorStart = _session.ModelBoundsOf(item);
            _moving = _session.MovableSelection.ToList();
            _applied = (0, 0);
        }
        else
        {
            // Klick ins Leere verlässt eine betretene Gruppe
            if (_session.EnteredGroup is not null && !additive) _session.EnterGroup(null);
            _mode = Mode.Frame;
            _frameStarted = false;
            _frameAdd = additive;
            _frameBase = additive ? _session.Selection.ToList() : [];
            if (!additive) _session.Select([]);
        }
        Capture(e);
    }

    private void Capture(PointerPressedEventArgs e)
    {
        e.Pointer.Capture(this);
        _capturedPointer = e.Pointer;
        e.Handled = true;
    }

    /// <summary>
    /// Beginnt das Ziehen einer neuen Hilfslinie aus dem Lineal (oben: waagerecht, links: senkrecht); die Fläche übernimmt
    /// den Zeiger bis zum Loslassen. Losgelassen außerhalb des Etiketts entfällt die Linie.
    /// </summary>
    public void BeginGuide(bool horizontal, IPointer pointer, Point canvasPoint)
    {
        if (_session is null) return;
        var (x, y) = ToMm(canvasPoint);
        _guideDrag = new GuideLine(horizontal, DesignerGeometry.Clean(horizontal ? y : x));
        _mode = Mode.Guide;
        pointer.Capture(this);
        _capturedPointer = pointer;
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_session is null) return;
        var point = e.GetPosition(this);
        _currentPoint = point;
        var mm = ToMm(point);
        LastPointerMm = mm;
        PointerPosition?.Invoke(mm);
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        switch (_mode)
        {
            case Mode.None:
                UpdateHover(point);
                UpdateCursor(point);
                return;
            case Mode.Pending:
                if (Math.Abs(point.X - _pressPoint.X) < DragThreshold && Math.Abs(point.Y - _pressPoint.Y) < DragThreshold) return;
                if (_moving.Count == 0) return;
                _mode = Mode.Move;
                _session.BeginGesture(_session.DescribeSelection(CanvasStrings.Canvas_History_Move, CanvasStrings.Canvas_History_MoveMany));
                GestureHint?.Invoke(CanvasStrings.Canvas_Hint_Constrain);
                MoveTo(point, shift);
                break;
            case Mode.Move:
                MoveTo(point, shift);
                break;
            case Mode.Resize:
                ResizeTo(point, shift);
                break;
            case Mode.Rotate:
                RotateTo(point, shift);
                break;
            case Mode.LineEnd:
                LineEndTo(point, shift);
                break;
            case Mode.Pan:
                var screen = e.GetPosition(TopLevel.GetTopLevel(this));
                PanBy?.Invoke(_panLast - screen);
                _panLast = screen;
                break;
            case Mode.Guide:
                if (_guideDrag is { } guide) _guideDrag = guide with { PositionMm = DesignerGeometry.Clean(guide.Horizontal ? mm.Y : mm.X) };
                InvalidateVisual();
                break;
            case Mode.Frame:
            case Mode.InsertFrame:
                if (!_frameStarted && (Math.Abs(point.X - _pressPoint.X) >= FrameThreshold || Math.Abs(point.Y - _pressPoint.Y) >= FrameThreshold)) _frameStarted = true;
                InvalidateVisual();
                break;
        }
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_mode != Mode.None) return;
        LastPointerMm = null;
        PointerPosition?.Invoke(null);
        SetHover(null);
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_session is null) return;
        var mode = _mode;
        _mode = Mode.None;
        _capturedPointer = null;
        e.Pointer.Capture(null);
        var point = e.GetPosition(this);
        switch (mode)
        {
            case Mode.Move:
            case Mode.Resize:
            case Mode.Rotate:
            case Mode.LineEnd:
                _session.EndGesture();
                break;
            case Mode.Frame:
                FinishFrame(point);
                break;
            case Mode.InsertFrame:
                FinishInsert(point);
                break;
            case Mode.Guide:
                FinishGuide(point);
                break;
        }
        _anchor = null;
        _moving = [];
        _snapLines = [];
        GestureHint?.Invoke(null);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_mode is Mode.Move or Mode.Resize or Mode.Rotate or Mode.LineEnd) _session?.EndGesture();
        _mode = Mode.None;
        _capturedPointer = null;
        _snapLines = [];
        InvalidateVisual();
    }

    /// <summary>
    /// Bricht einen laufenden Ziehvorgang ab (das Etikett wurde ersetzt, z. B. Rückgängig bei gedrückter Maus): was schon
    /// gezogen ist, bleibt ein Schritt; die Fläche hält keine Objekte des alten Etiketts mehr fest.
    /// </summary>
    private void CancelGesture()
    {
        var mode = _mode;
        _mode = Mode.None;
        _anchor = null;
        _moving = [];
        _hover = null;
        _snapLines = [];
        if (mode is Mode.Move or Mode.Resize or Mode.Rotate or Mode.LineEnd) _session?.EndGesture();
        var pointer = _capturedPointer;
        _capturedPointer = null;
        if (pointer?.Captured == this) pointer.Capture(null);
        if (mode != Mode.None) InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && e.Delta.Y != 0)
        {
            WheelZoom?.Invoke(e.Delta.Y > 0 ? WheelFactor : 1 / WheelFactor, e.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Shift && e.Delta.Y != 0)
        {
            // Umschalt+Mausrad rollt waagerecht
            PanBy?.Invoke(new Vector(-e.Delta.Y * 50, 0));
            e.Handled = true;
            return;
        }
        base.OnPointerWheelChanged(e);
    }

    // ================= Ziehen =================

    /// <summary>
    /// Verschiebt die Auswahl so, dass das gezogene Objekt der Maus folgt: fängt an anderen Objekten, am Etikett und an
    /// Hilfslinien, sonst am Raster; mit Umschalt nur waagerecht oder senkrecht.
    /// </summary>
    private void MoveTo(Point point, bool constrain)
    {
        if (_session is null || _anchor is null) return;
        double dx = (point.X - _pressPoint.X) / PixelsPerMm, dy = (point.Y - _pressPoint.Y) / PixelsPerMm;
        if (constrain)
        {
            if (Math.Abs(dx) >= Math.Abs(dy)) dy = 0;
            else dx = 0;
        }
        (dx, dy) = SnapMove(_anchorStart, dx, dy, SnapEdges.All, SnapEdges.All, constrain);
        double stepX = DesignerGeometry.Clean(dx - _applied.X), stepY = DesignerGeometry.Clean(dy - _applied.Y);
        if (stepX == 0 && stepY == 0) return;
        foreach (var item in _moving) DesignerSession.MoveBy(item, stepX, stepY);
        _applied = (_applied.X + stepX, _applied.Y + stepY);
        _session.GestureChanged();
    }

    /// <summary>Fängt eine Verschiebung je nach Fangmodus: an Objekten (dann ersatzweise am Raster), am Raster oder gar nicht.</summary>
    private (double Dx, double Dy) SnapMove(RectMm start, double dx, double dy, SnapEdges edgesX, SnapEdges edgesY, bool constrain)
    {
        var session = _session!;
        var mode = session.State.View.Snap;
        _snapLines = [];
        if (mode == SnapMode.None) return (DesignerGeometry.Clean(dx), DesignerGeometry.Clean(dy));
        double? snappedX = null, snappedY = null;
        if (mode == SnapMode.Objects)
        {
            var moving = _moving.ToHashSet(ReferenceEqualityComparer.Instance);
            var targets = session.Analysis.Items
                .Where(i => !i.IsGroup && !moving.Contains(i.Item) && !session.AncestorsOf(i.Item).Any(g => moving.Contains(g)))
                .Select(i => i.BoundsMm).ToList();
            var (pw, ph) = session.PageSizeMm;
            var result = SnapEngine.Snap(start, dx, dy, targets, new RectMm(0, 0, pw, ph), session.Guides, SnapEngine.TolerancePixels / PixelsPerMm,
                constrain && dx == 0 ? SnapEdges.None : edgesX, constrain && dy == 0 ? SnapEdges.None : edgesY);
            _snapLines = result.Lines;
            if (result.Lines.Any(l => l.Vertical)) snappedX = result.Dx;
            if (result.Lines.Any(l => !l.Vertical)) snappedY = result.Dy;
        }
        if (session.SnapToGrid)
        {
            // Raster: die obere linke Ecke des gezogenen Objekts fängt (wie in 0.1), die anderen folgen um dieselbe Strecke
            // Raster je Achse mit Versatz (B18, Einstellungen „Raster“)
            snappedX ??= edgesX == SnapEdges.None ? dx : DesignerGeometry.Snap(start.X + dx, session.GridMm, session.GridOffsetXMm) - start.X;
            snappedY ??= edgesY == SnapEdges.None ? dy : DesignerGeometry.Snap(start.Y + dy, session.GridYMm, session.GridOffsetYMm) - start.Y;
        }
        return (DesignerGeometry.Clean(snappedX ?? dx), DesignerGeometry.Clean(snappedY ?? dy));
    }

    private void ResizeTo(Point point, bool keepAspect)
    {
        if (_session is null || _anchor is null) return;
        if (!ItemGeometry.IsQuarterTurn(_anchor.Angle))
        {
            RotatedResizeTo(point, keepAspect);
            return;
        }
        double dx = (point.X - _pressPoint.X) / PixelsPerMm, dy = (point.Y - _pressPoint.Y) / PixelsPerMm;
        bool onGrid = _session.SnapToGrid && _session.State.View.Snap == SnapMode.Grid;
        if (_session.State.View.Snap == SnapMode.Objects)
        {
            // Die gezogenen Kanten fangen an anderen Objekten
            var edgesX = (_resizeHandle & ResizeHandle.Left) != 0 ? SnapEdges.Start : (_resizeHandle & ResizeHandle.Right) != 0 ? SnapEdges.End : SnapEdges.None;
            var edgesY = (_resizeHandle & ResizeHandle.Top) != 0 ? SnapEdges.Start : (_resizeHandle & ResizeHandle.Bottom) != 0 ? SnapEdges.End : SnapEdges.None;
            var targets = _session.Analysis.Items.Where(i => !i.IsGroup && !ReferenceEquals(i.Item, _anchor)).Select(i => i.BoundsMm).ToList();
            var (pw, ph) = _session.PageSizeMm;
            var result = SnapEngine.Snap(_anchorStart, dx, dy, targets, new RectMm(0, 0, pw, ph), _session.Guides, SnapEngine.TolerancePixels / PixelsPerMm, edgesX, edgesY);
            _snapLines = result.Lines;
            dx = result.Dx;
            dy = result.Dy;
            if (!result.Lines.Any() && _session.SnapToGrid) onGrid = true;
        }
        // Raster je Achse mit Versatz (B18)
        var next = DesignerGeometry.Resize(_anchorStart, _resizeHandle, dx, dy, onGrid ? _session.GridMm : 0, onGrid ? _session.GridYMm : 0,
            _session.GridOffsetXMm, _session.GridOffsetYMm);
        if (keepAspect || _anchor.KeepAspectRatio) next = DesignerGeometry.KeepAspect(_anchorStart, next, _resizeHandle);
        if (_session.InGesture && next == _lastResize) return;
        if (!_session.InGesture) _session.BeginGesture(_session.Describe(CanvasStrings.Canvas_History_Resize, _anchor));
        _lastResize = next;
        DesignerSession.ApplyBounds(_anchor, next, _session.ModelBoundsOf(_anchor));
        _session.GestureChanged();
    }

    /// <summary>Dreht um die Mitte (OB-014) zum Winkel der Maus; rastet bei 0/90/180/270° ein, mit Umschalt in 15°-Schritten.</summary>
    private void RotateTo(Point point, bool step)
    {
        if (_session is null || _anchor is null) return;
        var center = ToScreen(_anchorStart).Center;
        double angle = Math.Atan2(point.Y - center.Y, point.X - center.X) * 180 / Math.PI + 90;
        angle = SnapEngine.SnapAngle(angle, step ? 15 : 0);
        if (Math.Abs(ItemGeometry.NormalizeAngle(_anchor.Angle) - angle) < 1e-9) return;
        _session.SetAngleAboutCenter(_anchor, angle, _anchorStart);
        _session.GestureChanged();
    }

    /// <summary>Zieht einen Endpunkt einer Linie (der andere bleibt); Winkel rasten wie beim Drehen, mit Umschalt alle 45°.</summary>
    private void LineEndTo(Point point, bool step)
    {
        if (_session is null || _anchor is not LineItem line) return;
        var (start, end) = LineEndsMm(line);
        var fixedEnd = _lineStart ? end : start;
        var (x, y) = ToMm(point);
        if (_session.SnapToGrid && _session.State.View.Snap == SnapMode.Grid)
        {
            x = DesignerGeometry.Snap(x, _session.GridMm, _session.GridOffsetXMm);
            y = DesignerGeometry.Snap(y, _session.GridYMm, _session.GridOffsetYMm);
        }
        double length = Math.Sqrt((x - fixedEnd.X) * (x - fixedEnd.X) + (y - fixedEnd.Y) * (y - fixedEnd.Y));
        if (length < DesignerGeometry.MinSizeMm) return;
        double angle = Math.Atan2(y - fixedEnd.Y, x - fixedEnd.X) * 180 / Math.PI;
        angle = SnapEngine.SnapAngle(angle, step ? 45 : 0) * Math.PI / 180;
        var moved = new PointMm(fixedEnd.X + length * Math.Cos(angle), fixedEnd.Y + length * Math.Sin(angle));
        var (ox, oy) = _session.ContainerOrigin(line);
        var a = _lineStart ? moved : fixedEnd;
        var b = _lineStart ? fixedEnd : moved;
        // Die Linie geht immer von ihrem linken Ende aus (Start = links bei 0°): Winkel 0 … 360 im Uhrzeigersinn
        ItemGeometry.SetLineEndpoints(line, new PointMm(a.X - ox, a.Y - oy), new PointMm(b.X - ox, b.Y - oy));
        line.LengthMm = DesignerGeometry.Clean(Math.Clamp(line.LengthMm, Core.Format.LabelValidator.MinSizeMm, Core.Format.LabelValidator.MaxSizeMm));
        line.Angle = DesignerGeometry.Clean(line.Angle);
        line.X = DesignerGeometry.Clean(line.X);
        line.Y = DesignerGeometry.Clean(line.Y);
        line.RelativeX = null;
        line.RelativeY = null;
        _session.GestureChanged();
    }

    private void FinishFrame(Point end)
    {
        if (_session is null) return;
        var (x1, y1) = ToMm(_pressPoint);
        var (x2, y2) = ToMm(end);
        if (!_frameStarted)
        {
            if (!_frameAdd) _session.Select([]);
            return;
        }
        var frame = RectMm.FromCorners(x1, y1, x2, y2);
        var container = _session.EnteredGroup?.Items ?? _session.Items;
        var items = _session.Analysis.Items.Where(i => container.Contains(i.Item) && !_session.IsOnLockedLayer(i.Item)).ToList();
        var rects = items.Select(i => i.BoundsMm).ToList();
        var hits = _session.State.View.PartialFrame ? DesignerGeometry.FrameTouch(rects, frame) : DesignerGeometry.FrameSelect(rects, frame);
        _session.Select(_frameBase.Concat(hits.Select(i => items[i].Item.Id)));
    }

    private void FinishInsert(Point end)
    {
        if (_session is null || Tool is not { } tool) return;
        Tool = null;
        var (x1, y1) = ToMm(_pressPoint);
        var (x2, y2) = ToMm(end);
        var item = tool();
        if (_frameStarted) _session.InsertInRect(item, RectMm.FromCorners(x1, y1, x2, y2));
        else _session.InsertAt(item, x1, y1);
        ToolFinished?.Invoke();
    }

    private void FinishGuide(Point end)
    {
        if (_session is null || _guideDrag is not { } guide) return;
        _guideDrag = null;
        var (x, y) = ToMm(end);
        var (w, h) = LabelSizeMm;
        // Außerhalb des Etiketts (zurück aufs Lineal) losgelassen: die Linie entfällt
        bool inside = guide.Horizontal ? y >= 0 && y <= h : x >= 0 && x <= w;
        if (inside) _session.Guides.Add(guide);
        _session.SaveGuides();
        InvalidateVisual();
    }

    /// <summary>Das Werkzeug abbrechen (Esc).</summary>
    public void CancelTool()
    {
        if (Tool is null) return;
        Tool = null;
        ToolFinished?.Invoke();
    }

    private void UpdateHover(Point point)
    {
        var item = ItemAt(point);
        SetHover(item);
    }

    private void SetHover(LabelItem? item)
    {
        if (ReferenceEquals(item, _hover)) return;
        _hover = item;
        ToolTip.SetTip(this, item is null || _session is null ? null : HoverText(_session, item));
        InvalidateVisual();
    }

    /// <summary>Tooltip beim Überfahren: Name, Datenquelle und Fehler des Objekts (UI-558/UI-559/UI-560).</summary>
    internal static string HoverText(DesignerSession session, LabelItem item)
    {
        var lines = new List<string> { string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Hover_Name, session.DisplayName(item)) };
        string content = item switch { TextItemBase t => t.Content, BarcodeItem b => b.Content, _ => "" };
        var template = content.Length > 0 ? Core.Data.Template.Parse(content) : null;
        if (template is { IsValid: true, HasPlaceholders: true })
            lines.Add(string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Hover_DataSource, string.Join(", ", template.ReferencedNames)));
        if (session.Analysis.For(item)?.Error is { } error) lines.Add(error);
        return string.Join(Environment.NewLine, lines);
    }

    private void UpdateCursor(Point point)
    {
        StandardCursorType type;
        if (_spaceDown) type = StandardCursorType.Hand;
        else if (Tool is not null) type = StandardCursorType.Cross;
        else if (_session?.SingleItem is { } single && RotateHandle(single) is { } rotate && Near(point, rotate)) type = StandardCursorType.Hand;
        else
        {
            type = HandleAt(point) switch
            {
                ResizeHandle.Left or ResizeHandle.Right => StandardCursorType.SizeWestEast,
                ResizeHandle.Top or ResizeHandle.Bottom => StandardCursorType.SizeNorthSouth,
                ResizeHandle.TopLeft => StandardCursorType.TopLeftCorner,
                ResizeHandle.TopRight => StandardCursorType.TopRightCorner,
                ResizeHandle.BottomLeft => StandardCursorType.BottomLeftCorner,
                ResizeHandle.BottomRight => StandardCursorType.BottomRightCorner,
                _ => ItemAt(point) is { } item && _session?.IsLocked(item) == false ? StandardCursorType.SizeAll
                    : GuideAt(point) >= 0 ? StandardCursorType.SizeAll : StandardCursorType.Arrow,
            };
        }
        // Nur beim Wechsel zuweisen; die Zeiger entstehen je Art einmal und bleiben (kein neues Objekt je Mausbewegung)
        if (type == _cursorType) return;
        _cursorType = type;
        if (!s_cursors.TryGetValue(type, out var cursor)) s_cursors[type] = cursor = new Cursor(type);
        Cursor = cursor;
    }

    /// <summary>Die Mauszeiger der Fläche, je Art einmal angelegt (nur im Thread der Oberfläche benutzt).</summary>
    private static readonly Dictionary<StandardCursorType, Cursor> s_cursors = [];

    /// <summary>Art des zuletzt gesetzten Mauszeigers.</summary>
    private StandardCursorType? _cursorType;

    // ================= Tastatur =================

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_session is null) return;
        // Jede andere Taste als ein Pfeil beendet eine Folge von Pfeiltasten (Umschalt, Strg, Alt allein zählen nicht:
        // sie gehören zu Umschalt+Pfeil)
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down) && !IsModifier(e.Key)) _session.EndMerge();
        if (e.Handled) return;
        if (HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
    }

    /// <summary>Ein Tastenkürzel der Fläche ausführen; false, wenn es nicht der Fläche gehört.</summary>
    internal bool HandleKey(Key key, KeyModifiers modifiers)
    {
        var session = _session!;
        var primary = Primary;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (modifiers & primary) != 0;
        bool plain = modifiers == KeyModifiers.None;
        // Ohne Auswahl bleiben Pfeile, Entf und Esc unbehandelt: dann rollen die Pfeile die Fläche
        bool any = session.Selection.Count > 0;
        int dx = key == Key.Left ? -1 : key == Key.Right ? 1 : 0, dy = key == Key.Up ? -1 : key == Key.Down ? 1 : 0;
        switch (key)
        {
            case Key.Space when plain:
                _spaceDown = true;
                UpdateCursor(_currentPoint);
                return true;
            case Key.Left or Key.Right or Key.Up or Key.Down when !any:
                return false;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                // Pfeile verschieben (Strg: fein), Umschalt+Pfeile ändern die Größe (Strg+Umschalt: fein)
                if (shift) session.ResizeBy(dx, dy, fine: ctrl);
                else session.Nudge(dx, dy, fine: ctrl);
                return true;
            case Key.Delete or Key.Back when any && plain:
                session.DeleteSelection();
                return true;
            case Key.Escape:
                if (Tool is not null) CancelTool();
                else if (FormatPainterArmed)
                {
                    FormatPainterArmed = false;
                    FormatPainterFinished?.Invoke();
                }
                else if (session.EnteredGroup is { } group)
                {
                    session.EnterGroup(null);
                    session.Select([group.Id]);
                }
                else if (any) session.Select([]);
                else return false;
                return true;
            case Key.A when modifiers == primary:
                session.SelectAll();
                return true;
            case Key.D when modifiers == primary:
                session.DuplicateSelection();
                return true;
            case Key.G when modifiers == primary:
                session.GroupSelection();
                return true;
            case Key.G when modifiers == (primary | KeyModifiers.Shift):
                session.UngroupSelection();
                return true;
            case Key.R when modifiers == primary:
                session.RotateSelection();
                return true;
            // Sperren: Strg+Umschalt+L (Strg+L ist immer der Assistent, UX-004)
            case Key.L when modifiers == (primary | KeyModifiers.Shift):
                session.ToggleLocked();
                return true;
            case Key.PageUp when plain:
                session.MoveInOrder(forward: true);
                return true;
            case Key.PageDown when plain:
                session.MoveInOrder(forward: false);
                return true;
            case Key.PageUp when modifiers == primary:
                session.BringToFront();
                return true;
            case Key.PageDown when modifiers == primary:
                session.SendToBack();
                return true;
            case Key.Tab when plain || modifiers == KeyModifiers.Shift:
                // Das gewählte Objekt in die Sicht rollen (UI-512)
                if (session.SelectNext(backwards: shift) is { } next && session.Analysis.For(next) is { } info)
                    this.BringIntoView(ToScreen(info.BoundsMm).Inflate(24));
                return true;
            case Key.C when modifiers == primary: Command?.Invoke(CanvasCommand.Copy); return true;
            case Key.X when modifiers == primary: Command?.Invoke(CanvasCommand.Cut); return true;
            case Key.V when modifiers == primary: Command?.Invoke(CanvasCommand.Paste); return true;
            case Key.C when modifiers == (primary | KeyModifiers.Shift): Command?.Invoke(CanvasCommand.CopyFormat); return true;
            case Key.V when modifiers == (primary | KeyModifiers.Shift): Command?.Invoke(CanvasCommand.ApplyFormat); return true;
            case Key.F2 when plain: Command?.Invoke(CanvasCommand.InlineEdit); return true;
            case Key.Enter when plain && any: Command?.Invoke(CanvasCommand.Properties); return true;
            case Key.F4 when plain: Command?.Invoke(CanvasCommand.ToggleProperties); return true;
            case Key.Add or Key.OemPlus when ctrl: Command?.Invoke(CanvasCommand.ZoomIn); return true;
            case Key.Subtract or Key.OemMinus when ctrl: Command?.Invoke(CanvasCommand.ZoomOut); return true;
            case Key.D0 or Key.NumPad0 when ctrl: Command?.Invoke(CanvasCommand.ZoomFit); return true;
            default:
                return false;
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key != Key.Space) return;
        _spaceDown = false;
        UpdateCursor(_currentPoint);
        e.Handled = true;
    }

    private static bool IsModifier(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    /// <inheritdoc/>
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _spaceDown = false;
        _session?.EndMerge();
    }
}
