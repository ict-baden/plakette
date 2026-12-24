// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Plakette.Core.Import.Raster;
using Plakette.Core.Resources;

namespace Plakette.UI.Import;

/// <summary>
/// Eine Seite mit dem Rahmen des Ausschnitts: innen ziehen verschiebt ihn, an den Anfassern ändert sich seine Größe, daneben
/// ansetzen zieht einen neuen auf. Pfeiltasten verschieben um 1 mm, mit Umschalt ändern sie Breite und Höhe.
/// </summary>
internal sealed class PageCropView : Control
{
    private const double HandleSize = 9;
    private const double Pad = 10;
    private const double KeyStepMm = 1;

    private Bitmap? _picture;
    private double _pageWidth = 1, _pageHeight = 1;
    private PageArea? _area;
    private Drag _drag;
    private bool _moved;
    private Point _from;
    private StandardCursorType _cursor = StandardCursorType.Arrow;
    private PageArea _start;

    /// <summary>Was die Maus gerade zieht: die Kanten des Rahmens, die ihr folgen, oder den ganzen Rahmen.</summary>
    [Flags]
    private enum Drag { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    /// <summary>Mit Tastatur bedienbar; der Rahmen hat einen Namen und eine Beschreibung für Vorleseprogramme.</summary>
    public PageCropView()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, PrinterImportStrings.PrinterImport_Size_Frame);
        AutomationProperties.SetHelpText(this, PrinterImportStrings.PrinterImport_Size_FrameHelp);
    }

    /// <summary>Der Rahmen in mm auf der Seite; null = keiner (Originalgröße).</summary>
    public PageArea? Area
    {
        get => _area;
        set
        {
            _area = value;
            InvalidateVisual();
        }
    }

    /// <summary>Der Benutzer hat den Rahmen geändert.</summary>
    public event Action<PageArea>? AreaChanged;

    /// <summary>Zeigt eine andere Seite; <paramref name="picture"/> gehört danach der Ansicht.</summary>
    public void ShowPage(Bitmap? picture, double widthMm, double heightMm)
    {
        _picture?.Dispose();
        _picture = picture;
        _pageWidth = Math.Max(1, widthMm);
        _pageHeight = Math.Max(1, heightMm);
        _drag = Drag.None;
        InvalidateVisual();
    }

    /// <summary>Gibt das Bild frei.</summary>
    public void Release() => ShowPage(null, 1, 1);

    // ================= Lage =================

    /// <summary>Die Seite in Bildschirmpunkten: ganz sichtbar, in der Mitte.</summary>
    private Rect PageRect()
    {
        double scale = Math.Max(0.01, Math.Min((Bounds.Width - 2 * Pad) / _pageWidth, (Bounds.Height - 2 * Pad) / _pageHeight));
        double width = _pageWidth * scale, height = _pageHeight * scale;
        return new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
    }

    /// <summary>Ein Punkt der Seite in mm als Punkt dieser Ansicht (auch für Tests).</summary>
    internal Point ToView(double xMm, double yMm)
    {
        var page = PageRect();
        return new Point(page.X + xMm * page.Width / _pageWidth, page.Y + yMm * page.Height / _pageHeight);
    }

    private Point ToPage(Point point)
    {
        var page = PageRect();
        return new Point((point.X - page.X) * _pageWidth / page.Width, (point.Y - page.Y) * _pageHeight / page.Height);
    }

    private Rect AreaRect(PageArea area) => new(ToView(area.X, area.Y), ToView(area.X + area.Width, area.Y + area.Height));

    private static IEnumerable<(Drag Edges, Point At)> Handles(Rect rect)
    {
        double cx = rect.Center.X, cy = rect.Center.Y;
        yield return (Drag.Left | Drag.Top, rect.TopLeft);
        yield return (Drag.Right | Drag.Top, rect.TopRight);
        yield return (Drag.Left | Drag.Bottom, rect.BottomLeft);
        yield return (Drag.Right | Drag.Bottom, rect.BottomRight);
        yield return (Drag.Top, new Point(cx, rect.Top));
        yield return (Drag.Bottom, new Point(cx, rect.Bottom));
        yield return (Drag.Left, new Point(rect.Left, cy));
        yield return (Drag.Right, new Point(rect.Right, cy));
    }

    /// <summary>Was unter <paramref name="point"/> liegt: ein Anfasser, der Rahmen oder nichts.</summary>
    private Drag HitTest(Point point)
    {
        if (_area is not { } area) return Drag.None;
        var rect = AreaRect(area);
        foreach (var (edges, at) in Handles(rect))
            if (Math.Abs(point.X - at.X) <= HandleSize && Math.Abs(point.Y - at.Y) <= HandleSize) return edges;
        return rect.Contains(point) ? Drag.Move : Drag.None;
    }

    // ================= Maus =================

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_area is not { } area || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        _from = e.GetPosition(this);
        _drag = HitTest(_from);
        _moved = false;
        _start = area;
        if (_drag == Drag.None)
        {
            // Neben dem Rahmen: von hier aus einen neuen aufziehen
            var at = ToPage(_from);
            _start = new PageArea(Math.Clamp(at.X, 0, _pageWidth), Math.Clamp(at.Y, 0, _pageHeight), 0, 0);
            _drag = Drag.Right | Drag.Bottom;
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_drag == Drag.None)
        {
            var cursor = HitTest(point) switch
            {
                Drag.None => _area is null ? StandardCursorType.Arrow : StandardCursorType.Cross,
                Drag.Move => StandardCursorType.SizeAll,
                Drag.Left or Drag.Right => StandardCursorType.SizeWestEast,
                Drag.Top or Drag.Bottom => StandardCursorType.SizeNorthSouth,
                Drag.Left | Drag.Top or Drag.Right | Drag.Bottom => StandardCursorType.TopLeftCorner,
                _ => StandardCursorType.TopRightCorner,
            };
            if (cursor != _cursor) Cursor = new Cursor(_cursor = cursor);
            return;
        }
        // Ein Klick ohne Ziehen ändert nichts
        if (!_moved && Math.Abs(point.X - _from.X) + Math.Abs(point.Y - _from.Y) < 3) return;
        _moved = true;
        var a = ToPage(_from);
        var b = ToPage(point);
        Apply(_start, _drag, b.X - a.X, b.Y - a.Y);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == Drag.None) return;
        _drag = Drag.None;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = Drag.None;
    }

    // ================= Tastatur =================

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _area is not { } area || (e.KeyModifiers & ~KeyModifiers.Shift) != 0) return;
        (double dx, double dy) = e.Key switch
        {
            Key.Left => (-KeyStepMm, 0),
            Key.Right => (KeyStepMm, 0),
            Key.Up => (0, -KeyStepMm),
            Key.Down => (0.0, KeyStepMm),
            _ => (0, 0),
        };
        if (dx == 0 && dy == 0) return;
        Apply(area, e.KeyModifiers == KeyModifiers.Shift ? Drag.Right | Drag.Bottom : Drag.Move, dx, dy);
        e.Handled = true;
    }

    /// <summary>
    /// Verschiebt den Rahmen <paramref name="start"/> bzw. seine Kanten um (<paramref name="dx"/>, <paramref name="dy"/>) mm;
    /// er bleibt auf der Seite, und eine Kante, die über die andere gezogen wird, tauscht mit ihr.
    /// </summary>
    private void Apply(PageArea start, Drag drag, double dx, double dy)
    {
        double left = start.X, top = start.Y, right = start.X + start.Width, bottom = start.Y + start.Height;
        if (drag == Drag.Move)
        {
            left = Math.Clamp(left + dx, 0, Math.Max(0, _pageWidth - start.Width));
            top = Math.Clamp(top + dy, 0, Math.Max(0, _pageHeight - start.Height));
            right = left + start.Width;
            bottom = top + start.Height;
        }
        else
        {
            if (drag.HasFlag(Drag.Left)) left += dx;
            if (drag.HasFlag(Drag.Right)) right += dx;
            if (drag.HasFlag(Drag.Top)) top += dy;
            if (drag.HasFlag(Drag.Bottom)) bottom += dy;
        }
        (left, right) = Edges(left, right, _pageWidth);
        (top, bottom) = Edges(top, bottom, _pageHeight);
        var area = new PageArea(Round(left), Round(top), Round(right - left), Round(bottom - top));
        if (area == _area) return;
        Area = area;
        AreaChanged?.Invoke(area);

        static (double, double) Edges(double a, double b, double page)
        {
            double low = Math.Clamp(Math.Min(a, b), 0, page), high = Math.Clamp(Math.Max(a, b), 0, page);
            if (high - low >= PageFitOptions.MinAreaMm) return (low, high);
            low = Math.Min(low, Math.Max(0, page - PageFitOptions.MinAreaMm));
            return (low, Math.Min(page, low + PageFitOptions.MinAreaMm));
        }

        // Zehntel genügen und stehen so auch in den Feldern
        static double Round(double mm) => Math.Round(mm, 1, MidpointRounding.AwayFromZero);
    }

    // ================= Zeichnen =================

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        // Ganz deckend, sonst kommen Klicks neben der Seite nicht an
        context.FillRectangle(Resource("ViewfinderBackground", Brushes.Transparent), new Rect(Bounds.Size));
        var page = PageRect();
        context.FillRectangle(Brushes.White, page);
        if (_picture is not null)
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(_picture, page);
        context.DrawRectangle(new Pen(Resource("ControlStrokeColorDefaultBrush", Brushes.Gray)), page.Inflate(0.5));
        if (_area is not { } area) return;

        var rect = AreaRect(area);
        var shade = new SolidColorBrush(Colors.Black, 0.35);
        context.FillRectangle(shade, new Rect(page.TopLeft, new Point(page.Right, rect.Top)));
        context.FillRectangle(shade, new Rect(new Point(page.Left, rect.Bottom), page.BottomRight));
        context.FillRectangle(shade, new Rect(new Point(page.Left, rect.Top), new Point(rect.Left, rect.Bottom)));
        context.FillRectangle(shade, new Rect(new Point(rect.Right, rect.Top), new Point(page.Right, rect.Bottom)));
        // Wie die Auswahl im Designer: die Akzentfarbe des Systems, in beiden Themes auf dem weißen Blatt lesbar
        IBrush accent = this.TryFindResource("SystemAccentColor", ActualThemeVariant, out var value) && value is Color color ? new SolidColorBrush(color) : Brushes.DodgerBlue;
        context.DrawRectangle(new Pen(accent, IsFocused ? 3 : 2), rect);
        foreach (var (_, at) in Handles(rect))
            context.DrawRectangle(Brushes.White, new Pen(accent, 1.5), new Rect(at.X - HandleSize / 2, at.Y - HandleSize / 2, HandleSize, HandleSize));
    }

    private IBrush Resource(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsFocusedProperty) InvalidateVisual();
    }
}
