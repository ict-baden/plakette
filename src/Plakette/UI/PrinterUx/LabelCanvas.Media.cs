// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Plakette.UI.PrinterUx;

namespace Plakette.UI.Designer;

/// <summary>
/// Spezifikation 0.3 §7 C15 Nr. 2: das Medium um das Etikett passend zur Druckersprache bzw. Bindung – P-touch als Bandstreifen
/// (Bandfarbe zur Ansicht), Brother QL als Rollenausschnitt bzw. gestanzte Etiketten, Etiketten auf Trägerband mit
/// gerundeten Ecken und Nachbarn, Endlosmaterial mit Schnittkanten; der nicht druckbare Bereich grau schraffiert. Reine
/// Ansicht: das Etikettenbild und der Druck bleiben unverändert.
/// </summary>
internal sealed partial class LabelCanvas
{
    /// <summary>Trägerband (Liner): helles, leicht warmes Papier in beiden Themes.</summary>
    private static readonly Color s_linerColor = Color.FromRgb(0xE4, 0xDF, 0xD3);

    /// <summary>Endlosrolle neben dem Etikett: ein wenig dunkler als das weiße Etikett, damit dessen Grenzen sichtbar bleiben.</summary>
    private static readonly Color s_rollColor = Color.FromRgb(0xEE, 0xEE, 0xEC);

    /// <summary>Schnittkante (gestrichelt).</summary>
    private static readonly IBrush s_cutBrush = new ImmutableSolidColorBrush(Color.FromArgb(0xC0, 0x9A, 0x9A, 0x9A));

    /// <summary>Nicht druckbarer Bereich: Grau wie in der Vorschau der Seite Drucken, dazu Schraffur.</summary>
    private static readonly IBrush s_marginFill = new ImmutableSolidColorBrush(Color.FromArgb(0x70, 0x80, 0x80, 0x80));
    private static readonly IBrush s_marginHatch = new ImmutableSolidColorBrush(Color.FromArgb(0x90, 0x70, 0x70, 0x70));

    /// <summary>Abstand zwischen Etiketten auf dem Träger in der Ansicht (mm).</summary>
    private const double LinerGapMm = 3;

    /// <summary>Wie weit Material vor und nach dem Etikett voll zu sehen ist (Bildschirmpunkte).</summary>
    private const double SolidPx = 28;

    /// <summary>Über wie viele Bildschirmpunkte das Material danach verblasst.</summary>
    private const double FadePx = 80;

    /// <summary>Deckkraft des Materials im Abstand <paramref name="distance"/> (Bildschirmpunkte) vom Etikett: 1 … 0.</summary>
    private static double MediaAlpha(double distance) => Math.Clamp(1 - (distance - SolidPx) / FadePx, 0, 1);

    // UX-002: während eines Bildes gilt eine Ansicht des Mediums
    private MediaView? _renderMedia;

    /// <summary>Die Ansicht des Mediums für das bearbeitete Etikett (Tests); null ohne Arbeitsstand.</summary>
    internal MediaView? Media => _renderMedia ?? (_session is null ? null : MediaView.For(_session.State, _session.Setup));

    /// <summary>Füllung des Etiketts: Bandfarbe bei P-touch, sonst weiß wie das Material.</summary>
    private IBrush LabelFill(MediaView? media) =>
        media?.Look == MediaLook.Tape && _session is not null && _session.State.TapeColor != TapeColor.White
            ? new ImmutableSolidColorBrush(MediaView.TapeFill(_session.State.TapeColor))
            : Brushes.White;

    /// <summary>
    /// Zeichnet das Etikettenbild; auf farbigem Band multipliziert (Schwarz bleibt schwarz, Weiß nimmt die Bandfarbe an).
    /// </summary>
    private void DrawLabelImage(DrawingContext context, IImage bitmap, Rect source, Rect target, BitmapInterpolationMode mode, MediaView? media)
    {
        bool tinted = media?.Look == MediaLook.Tape && _session?.State.TapeColor is { } color && color != TapeColor.White;
        using (context.PushRenderOptions(new Avalonia.Media.RenderOptions
        {
            BitmapInterpolationMode = mode,
            BitmapBlendingMode = tinted ? BitmapBlendingMode.Multiply : BitmapBlendingMode.SourceOver,
        }))
            context.DrawImage(bitmap, source, target);
    }

    /// <summary>Material hinter dem Etikett (vor dem Etikett gezeichnet).</summary>
    private void DrawMediaBack(DrawingContext context, Rect label, MediaView? media)
    {
        if (media is null) return;
        double s = PixelsPerMm;
        switch (media.Look)
        {
            case MediaLook.Tape:
                {
                    // Band quer über die Fläche: so hoch wie das Etikett (Etikettenhöhe = Bandbreite)
                    var tape = _session is null ? Colors.White : MediaView.TapeFill(_session.State.TapeColor);
                    Strip(context, new Rect(0, label.Y, Bounds.Width, label.Height), label, horizontal: true, tape);
                    break;
                }
            case MediaLook.RollContinuous:
            case MediaLook.Continuous:
                Strip(context, new Rect(label.X, 0, label.Width, Bounds.Height), label, horizontal: false, s_rollColor);
                break;
            case MediaLook.RollDieCut:
            case MediaLook.Liner:
            case MediaLook.BlackMark:
                {
                    // Träger etwas breiter als das Etikett, darauf die Nachbarn oben und unten
                    double margin = Math.Max(5, 2 * s);
                    Strip(context, new Rect(label.X - margin, 0, label.Width + 2 * margin, Bounds.Height), label, horizontal: false, s_linerColor);
                    double gap = LinerGapMm * s;
                    var radius = CornerRadiusPx(label);
                    for (int i = 1; i <= 3; i++)
                    {
                        foreach (int direction in new[] { -1, 1 })
                        {
                            var ghost = label.Translate(new Vector(0, direction * i * (label.Height + gap)));
                            if (ghost.Bottom < 0 || ghost.Top > Bounds.Height) continue;
                            // Deckkraft nach dem Abstand der nahen Kante vom Etikett
                            double distance = direction < 0 ? label.Y - ghost.Bottom : ghost.Top - label.Bottom;
                            double fade = MediaAlpha(distance + 0.25 * ghost.Height);
                            if (fade < 0.03) continue;
                            var edge = new ImmutableSolidColorBrush(Color.FromArgb((byte)(0x50 * fade), 0x80, 0x78, 0x68));
                            context.DrawGeometry(new ImmutableSolidColorBrush(Color.FromArgb((byte)(0xC8 * fade), 0xFA, 0xFA, 0xF8)), new Pen(edge, 1), new RectangleGeometry(ghost, radius, radius));
                        }
                    }
                    if (media.Look == MediaLook.BlackMark)
                    {
                        // Schwarzmarke auf der Rückseite des Trägers, in der Lücke vor und nach dem Etikett
                        var mark = new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x10));
                        double markWidth = Math.Min(label.Width / 4, 10 * s);
                        context.FillRectangle(mark, new Rect(label.X, label.Bottom, markWidth, gap));
                        context.FillRectangle(mark, new Rect(label.X, label.Y - gap, markWidth, gap));
                    }
                    break;
                }
        }
    }

    /// <summary>
    /// Vor dem Etikett gezeichnet: gerundete Ecken auf dem Träger (in der Farbe des Trägers statt der Fläche), Schnittkanten
    /// und der nicht druckbare Bereich.
    /// </summary>
    private void DrawMediaFront(DrawingContext context, Rect label, MediaView? media)
    {
        if (media is null) return;
        if (media.Look is MediaLook.Liner or MediaLook.BlackMark or MediaLook.RollDieCut)
        {
            double radius = CornerRadiusPx(label);
            if (radius >= 0.5)
            {
                var mask = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(label.Inflate(1)), new RectangleGeometry(label, radius, radius));
                context.DrawGeometry(new ImmutableSolidColorBrush(s_linerColor), null, mask);
                if (LabelEdge is { } edge) context.DrawGeometry(null, new Pen(edge, 1), new RectangleGeometry(label, radius, radius));
            }
        }
        var cut = new Pen(s_cutBrush, 1, new DashStyle([4, 3], 0));
        switch (media.Look)
        {
            case MediaLook.Tape:
                // Schnitt am Anfang und Ende des Etiketts, etwas über das Band hinaus
                foreach (double x in new[] { label.X, label.Right })
                    context.DrawLine(cut, new Point(Math.Round(x) + 0.5, label.Y - 6), new Point(Math.Round(x) + 0.5, label.Bottom + 6));
                break;
            case MediaLook.RollContinuous:
            case MediaLook.Continuous:
                foreach (double y in new[] { label.Y, label.Bottom })
                    context.DrawLine(cut, new Point(label.X - 6, Math.Round(y) + 0.5), new Point(label.Right + 6, Math.Round(y) + 0.5));
                break;
        }
        if (media.Printable is { } printable) DrawNotPrintable(context, label, ToScreen(printable));
    }

    /// <summary>Grau und schraffiert, was außerhalb des druckbaren Bereichs auf dem Etikett liegt.</summary>
    private static void DrawNotPrintable(DrawingContext context, Rect label, Rect printable)
    {
        var inside = printable.Intersect(label);
        if (inside.Width <= 0 || inside.Height <= 0) inside = default;
        if (inside.Width >= label.Width - 0.5 && inside.Height >= label.Height - 0.5) return;
        Geometry area = inside == default
            ? new RectangleGeometry(label)
            : new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(label), new RectangleGeometry(inside));
        context.DrawGeometry(s_marginFill, null, area);
        using (KeepTransform(context))
        using (context.PushGeometryClip(area))
        {
            var pen = new Pen(s_marginHatch, 1);
            for (double x = label.X - label.Height; x < label.Right; x += 6)
                context.DrawLine(pen, new Point(x, label.Bottom), new Point(x + label.Height, label.Y));
        }
    }

    /// <summary>
    /// Ein Materialstreifen: neben dem Etikett <see cref="SolidPx"/> voll, danach über <see cref="FadePx"/> verblassend; an den
    /// Längskanten eine feine Linie (Rand des Materials).
    /// </summary>
    private void Strip(DrawingContext context, Rect strip, Rect label, bool horizontal, Color color)
    {
        var transparent = Color.FromArgb(0, color.R, color.G, color.B);
        double reach = SolidPx + FadePx;
        double length = (horizontal ? label.Width : label.Height) + 2 * reach;
        var stops = new GradientStops
        {
            new GradientStop(transparent, 0),
            new GradientStop(color, FadePx / length),
            new GradientStop(color, 1 - FadePx / length),
            new GradientStop(transparent, 1),
        };
        var edgeColor = Color.FromArgb(0x40, 0x00, 0x00, 0x00);
        var edgeStops = new GradientStops
        {
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
            new GradientStop(edgeColor, FadePx / length),
            new GradientStop(edgeColor, 1 - FadePx / length),
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 1),
        };
        if (horizontal)
        {
            double start = Math.Max(strip.X, label.X - reach), end = Math.Min(strip.Right, label.Right + reach);
            RelativePoint a = new(label.X - reach, 0, RelativeUnit.Absolute), b = new(label.Right + reach, 0, RelativeUnit.Absolute);
            context.FillRectangle(new LinearGradientBrush { StartPoint = a, EndPoint = b, GradientStops = stops }, new Rect(start, strip.Y, Math.Max(0, end - start), strip.Height));
            var edge = new Pen(new LinearGradientBrush { StartPoint = a, EndPoint = b, GradientStops = edgeStops }, 1);
            context.DrawLine(edge, new Point(start, Math.Round(strip.Y) - 0.5), new Point(end, Math.Round(strip.Y) - 0.5));
            context.DrawLine(edge, new Point(start, Math.Round(strip.Bottom) + 0.5), new Point(end, Math.Round(strip.Bottom) + 0.5));
        }
        else
        {
            double start = Math.Max(strip.Y, label.Y - reach), end = Math.Min(strip.Bottom, label.Bottom + reach);
            RelativePoint a = new(0, label.Y - reach, RelativeUnit.Absolute), b = new(0, label.Bottom + reach, RelativeUnit.Absolute);
            context.FillRectangle(new LinearGradientBrush { StartPoint = a, EndPoint = b, GradientStops = stops }, new Rect(strip.X, start, strip.Width, Math.Max(0, end - start)));
            var edge = new Pen(new LinearGradientBrush { StartPoint = a, EndPoint = b, GradientStops = edgeStops }, 1);
            context.DrawLine(edge, new Point(Math.Round(strip.X) - 0.5, start), new Point(Math.Round(strip.X) - 0.5, end));
            context.DrawLine(edge, new Point(Math.Round(strip.Right) + 0.5, start), new Point(Math.Round(strip.Right) + 0.5, end));
        }
    }
    /// <summary>Eckenradius des Etiketts auf dem Träger: der eingestellte, sonst 1 mm (Ansicht).</summary>
    private double CornerRadiusPx(Rect label)
    {
        double mm = _session?.Setup.Layout is { } layout && Math.Max(layout.CornerRadiusXMm, layout.CornerRadiusYMm) > 0
            ? Math.Max(layout.CornerRadiusXMm, layout.CornerRadiusYMm)
            : 1;
        return Math.Min(mm * PixelsPerMm, Math.Min(label.Width, label.Height) / 2);
    }
}
