// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Model;
using SkiaSharp;

namespace Plakette.Core.Rendering;

/// <summary>
/// Gesetzter Text eines <see cref="TextItem"/> bzw. <see cref="TextBoxItem"/> in Druckerpunkten (ungedreht): Schrift,
/// Zeilen und Größe – dieselben Zeilen für Vorschau, Designer, <c>^GFA</c> und den Feldblock <c>^FB</c> (Spezifikation 0.2,
/// B5).
/// <list type="bullet">
/// <item>Druckerschrift 0 (Vorschau von ZPL <c>^A0</c>): Inter Bold, so groß, dass Ober- und Unterlängen der lateinischen
/// Schrift samt Akzenten (U+0020 … U+017F) genau in die Zeilenhöhe = Höhe passen; horizontal so gestaucht, dass die
/// mittlere Breite der druckbaren ASCII-Zeichen 0,6 × Breite ist.</item>
/// <item>Bitmap-Druckerschriften A … H: jedes Zeichen in seiner Zelle (Matrix plus Zeichenabstand aus der ZPL-Referenz,
/// vergrößert in ganzen Stufen), Zeichen aus Inter Bold mittig in der Matrix – Lage und Umbruch genau wie im Drucker,
/// die Form der Zeichen angenähert.</item>
/// <item>Geladene Schrift (<c>E:NAME.TTF</c>): dieselbe Datei, Ober- und Unterlänge der Schrift = Höhe.</item>
/// <item>Grafikschrift: Schriftgröße = Höhe, Breite/Höhe als horizontale Streckung, Zeilenhöhe aus den Schriftmaßen,
/// erweitert um die Tinte der lateinischen Schrift und des Inhalts. Zeichen, die die Schrift nicht hat, kommen aus einer
/// Systemschrift, die sie hat (<see cref="TextFonts"/>). Rechts nach links und komplexe Schriften formt HarfBuzz
/// (<see cref="TextShaper"/>), die Reihenfolge ordnet <see cref="Bidi"/>.</item>
/// </list>
/// Eine Druckerschrift, die der Drucker nicht so drucken kann (Stile, Spiegeln, gestapelt, rechts nach links, fremde
/// Zeichen …), geht als Grafik; dann zeigt auch die Vorschau Ersatzschriften und Formung (<see cref="TextSpec.Native"/>).
/// Ohne Box eine Zeile (Zeilenumbrüche werden Leerzeichen; gestapelt: ein Zeichen je Zeile), mit Box Umbruch an
/// Leerzeichen, höchstens <see cref="TextItem.MaxLines"/> Zeilen; die Höhe ist dann (MaxLines − 1) × Zeilenabstand +
/// Zeilenhöhe. Ein Textfeld bricht im Rahmen um (mit Umfließ-Konturen) und meldet, was nicht hineinpasst. Gezeichnet
/// wird nur innerhalb von (0, 0, Width, Height).
/// </summary>
internal sealed class TextBlock : IDisposable
{
    /// <summary>Mittlere Zeichenbreite der Druckerschrift im Verhältnis zur Breite (Spezifikation §6.2).</summary>
    internal const float PrinterAverageWidthFactor = 0.6f;

    /// <summary>Kleinste Schrifthöhe bei Auto-Fit ohne eigene Angabe (4 pt).</summary>
    internal const double DefaultAutoFitMinMm = 1.4;

    private readonly TextFonts _fonts;
    private readonly List<Line> _lines;
    private readonly float _baseline;
    private readonly int _lineHeight;
    private readonly int _pitch;
    private readonly (float Position, float Thickness) _underline, _strikeout;

    /// <summary>Ein Stück einer Zeile: Text oder geformte Glyphen einer Schrift, Ursprung relativ zum Zeilenanfang.</summary>
    private sealed record Piece(SKFont Font, string? Text, ShapedRun? Shaped, float X, bool AsPath);

    /// <summary>Eine Zeile: Stücke, Vorschub und Tinte (relativ zum Ursprung auf der Grundlinie), Lage in der Box.</summary>
    private sealed record Line(string Text, List<Piece> Pieces, float Advance, SKRect Ink, bool EndsParagraph, bool Bidi)
    {
        public int Left { get; set; }
        public int Available { get; set; }

        /// <summary>Hat die Zeile Tinte?</summary>
        public bool HasInk => Ink.Width > 0 && Ink.Height > 0;

        /// <summary>Wie weit die Tinte links über den Ursprung hinausragt (≥ 0).</summary>
        public float LeftPad => HasInk ? Math.Max(0, -Ink.Left) : 0;

        /// <summary>Wie weit die Tinte rechts über den Vorschub hinausragt (≥ 0).</summary>
        public float RightPad => HasInk ? Math.Max(0, Ink.Right - Advance) : 0;

        /// <summary>Platz, den die Zeile braucht: linker Überhang, Vorschub, rechter Überhang.</summary>
        public float Extent => LeftPad + Advance + RightPad;
    }

    private TextBlock(TextSpec spec, TextFonts fonts, List<Line> lines, float baseline, int lineHeight, int pitch, int width, int height,
        string? keptContent, (float, float) underline, (float, float) strikeout)
    {
        Spec = spec;
        KeptContent = keptContent;
        _fonts = fonts;
        _lines = lines;
        _baseline = baseline;
        _lineHeight = lineHeight;
        _pitch = pitch;
        Width = width;
        Height = height;
        _underline = underline;
        _strikeout = strikeout;
    }

    /// <summary>Breite in Punkten (ungedreht).</summary>
    public int Width { get; }

    /// <summary>Höhe in Punkten (ungedreht).</summary>
    public int Height { get; }

    /// <summary>Die Einstellungen, mit denen gesetzt wurde (nach Auto-Fit).</summary>
    internal TextSpec Spec { get; }

    /// <summary>Fehler am Objekt (Druckerschrift unbekannt, Überlauf des Textfelds …); null = keiner.</summary>
    internal string? Error { get; private set; }

    /// <summary>Höhe einer Zeile (ohne Zeilenabstand).</summary>
    internal int LineHeight => _lineHeight;

    /// <summary>Abstand der Zeilen (Zeilenhöhe plus Zeilenabstand, mindestens 1).</summary>
    internal int Pitch => _pitch;

    /// <summary>Wie viele Zeilen der Feldblock hat (Box: MaxLines, Textfeld: was in den Rahmen passt, sonst die Zeilen).</summary>
    internal int BlockLines { get; private set; }

    /// <summary>Text oder Textfeld passt nicht (Zeilen entfallen) – für Auto-Fit.</summary>
    internal bool Overflowed { get; private set; }

    /// <summary>Ein Wort musste zwischen Zeichen getrennt werden – für Auto-Fit.</summary>
    internal bool BrokeWord { get; private set; }

    /// <summary>
    /// Der Teil des Inhalts, den die Zeilen zeigen, wenn Zeilen in der Box entfallen (Zeilenumbrüche als <c>\n</c>, ohne
    /// das Leerzeichen am letzten Umbruch); null, wenn nichts entfällt oder ohne Box.
    /// </summary>
    internal string? KeptContent { get; }

    /// <summary>Die gesetzten Zeilen in logischer Reihenfolge (ohne das Leerzeichen am Umbruch).</summary>
    public IReadOnlyList<string> Lines => _lines.Select(l => l.Text).ToList();

    /// <summary>Endet die Zeile mit einem Absatz (Zeilenumbruch im Inhalt bzw. Ende)?</summary>
    internal IReadOnlyList<bool> ParagraphEnds => _lines.Select(l => l.EndsParagraph).ToList();

    /// <summary>Umschließendes Rechteck der Tinte aller Zeilen vor dem Beschneiden (für Tests); leer ohne Tinte.</summary>
    internal SKRect InkBounds
    {
        get
        {
            var all = SKRect.Empty;
            bool any = false;
            for (int i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i];
                if (!line.HasInk) continue;
                var ink = line.Ink;
                ink.Offset(LineX(line), i * _pitch + _baseline);
                all = any ? SKRect.Union(all, ink) : ink;
                any = true;
            }
            return all;
        }
    }

    /// <summary>Setzt einen Text (mit Auto-Fit in der Box).</summary>
    public static TextBlock Create(TextItem item, string content, DotPitch dpi)
    {
        ArgumentNullException.ThrowIfNull(item);
        content ??= "";
        var spec = TextSpec.From(item, content, dpi);
        var mode = Enum.IsDefined(item.AutoFit) ? item.AutoFit : TextAutoFit.None;
        if (mode == TextAutoFit.None) return Layout(spec, content);
        if (mode == TextAutoFit.Height)
            return WithError(Layout(spec, content), Resources.TextStrings.Text_Error_AutoFitHeight);
        if (!spec.Wraps)
            return WithError(Layout(spec, content), Resources.TextStrings.Text_Error_AutoFitNeedsBox);
        int max = spec.Height;
        int min = Math.Min(max, Math.Max(1, Units.ToDots(item.AutoFitMinFontMm ?? DefaultAutoFitMinMm, dpi)));
        int maxWidth = spec.Width ?? spec.Height;
        double minScale = double.IsFinite(item.AutoFitMinScalePercent) ? Math.Clamp(item.AutoFitMinScalePercent, 1, 100) : 10;
        int minWidth = Math.Max(1, (int)Math.Ceiling(maxWidth * minScale / 100));
        return TextFit.Fit(spec, content, mode, min, max, minWidth, maxWidth, null, null);
    }

    /// <summary>Setzt ein Textfeld: Umbruch im Rahmen, Auto-Fit, Größengruppe, Konturen.</summary>
    public static TextBlock Create(TextBoxItem item, string content, DotPitch dpi, TextSizeGroups? groups = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        content ??= "";
        var spec = TextSpec.From(item, content, dpi);
        var mode = Enum.IsDefined(item.AutoFit) ? item.AutoFit : TextAutoFit.None;
        if (mode is TextAutoFit.None or TextAutoFit.Height) return Layout(spec, content);
        var (min, max, minWidth, maxWidth) = TextFit.Range(item, spec, dpi);
        int? forcedHeight = null, forcedWidth = null;
        if (groups is not null && item.SizeGroup is { Length: > 0 } group)
        {
            if (mode == TextAutoFit.FontSize && groups.Height(group) is { } h) forcedHeight = h;
            if (mode == TextAutoFit.FontScale && groups.Width(group) is { } w) forcedWidth = w;
        }
        return TextFit.Fit(spec, content, mode, min, max, minWidth, maxWidth, forcedHeight, forcedWidth);
    }

    private static TextBlock WithError(TextBlock block, string error)
    {
        block.Error ??= error;
        return block;
    }

    /// <summary>Setzt den Text mit genau diesen Einstellungen (ohne Auto-Fit).</summary>
    internal static TextBlock Layout(TextSpec spec, string content)
    {
        content ??= "";
        var (font, top, bottom, leading, baselineOverride) = CreateFont(spec);
        var fonts = new TextFonts(font, spec.Bold, spec.Italic, spec.Fallback ? EmbeddedFonts.Fallback : null);
        var setter = new Setter(spec, fonts);
        int width;
        string? keptContent = null;
        List<Line> lines;
        bool cut = false;

        // Zeilenhöhe zuerst (Konturen und Textfeld brauchen sie für den Umbruch); die Grafikschrift erweitert sie danach um die Tinte
        var underline = Decoration(font, true);
        var strikeout = Decoration(font, false);
        int lineHeight = LineHeightOf(spec, top, bottom, leading, underline);
        int pitch = Math.Max(1, lineHeight + spec.LineSpacing);

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (spec.Stacked)
        {
            lines = [];
            var elements = StringInfo.GetTextElementEnumerator(normalized);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                lines.Add(setter.Build(element is " " or "\n" ? "" : element, true));
            }
            if (lines.Count == 0) lines.Add(setter.Build("", true));
            width = spec.BoxWidth ?? Math.Max(1, (int)Math.Ceiling(lines.Max(l => l.Extent)));
            foreach (var line in lines) (line.Left, line.Available) = (0, width);
        }
        else if (spec.Wraps)
        {
            width = spec.BoxWidth!.Value;
            int frame = spec.Frame ? (spec.AutoHeight ? int.MaxValue : spec.FrameHeight) : int.MaxValue;
            lines = setter.Wrap(normalized, i => Available(spec, i, lineHeight, pitch, frame, width), spec.Frame ? int.MaxValue : spec.MaxLines,
                out keptContent, out bool brokeWord, out cut);
            setter.BrokeWord = brokeWord;
        }
        else
        {
            var line = setter.Build(normalized.Replace('\n', ' '), true);
            lines = [line];
            width = Math.Max(1, (int)Math.Ceiling(line.Extent));
            (line.Left, line.Available) = (0, width);
        }

        float baseline;
        if (spec.Face == TextFace.Graphic)
        {
            // Die Grafikschrift wird als Bild gedruckt: Die Zeile umfasst auch die Tinte des Inhalts, damit nichts fehlt
            foreach (var line in lines)
            {
                if (!line.HasInk) continue;
                top = Math.Min(top, line.Ink.Top);
                bottom = Math.Max(bottom, line.Ink.Bottom);
            }
            if (spec.Underline) bottom = Math.Max(bottom, underline.Position + underline.Thickness);
            lineHeight = Math.Max(1, (int)Math.Ceiling(bottom - top + leading));
            pitch = Math.Max(1, lineHeight + spec.LineSpacing);
            baseline = -top + leading / 2;
        }
        else
        {
            // Druckerschrift: Zeilenhöhe = Höhe wie am Drucker; was darüber hinausragt, schneidet der Rahmen ab
            baseline = baselineOverride ?? -top;
        }

        // Zeilen im Block: Box = MaxLines, Textfeld = was in den Rahmen passt, sonst die gesetzten
        int blockLines;
        bool overflow = cut;
        if (spec.Frame)
        {
            int fitting = spec.AutoHeight ? lines.Count : FittingLines(spec.FrameHeight, lineHeight, pitch);
            if (lines.Count > fitting)
            {
                overflow = true;
                lines.RemoveRange(fitting, lines.Count - fitting);
            }
            blockLines = spec.AutoHeight ? Math.Max(1, lines.Count) : Math.Max(1, fitting);
        }
        else if (spec.Wraps)
        {
            if (spec.Stacked && lines.Count > spec.MaxLines)
            {
                overflow = true;
                lines.RemoveRange(spec.MaxLines, lines.Count - spec.MaxLines);
            }
            blockLines = spec.MaxLines;
        }
        else blockLines = lines.Count;

        int height = spec.Frame && !spec.AutoHeight
            ? spec.FrameHeight
            : (Math.Max(1, blockLines) - 1) * pitch + lineHeight;
        height = Math.Max(1, height);
        var block = new TextBlock(spec, fonts, lines, baseline, lineHeight, pitch, width, height, keptContent, underline, strikeout)
        {
            BlockLines = blockLines,
            Overflowed = overflow,
            BrokeWord = setter.BrokeWord,
        };
        block.Error = spec.Error;
        if (block.Error is null && spec.Frame && overflow && !spec.IgnoreOverflow)
            block.Error = string.Format(CultureInfo.CurrentCulture, Resources.TextStrings.Text_Error_Overflow, blockLines);
        return block;
    }

    /// <summary>So viele Zeilen passen ganz in einen Rahmen der Höhe <paramref name="frame"/>.</summary>
    internal static int FittingLines(int frame, int lineHeight, int pitch) => frame < lineHeight ? 0 : (frame - lineHeight) / pitch + 1;

    /// <summary>Linker Rand und Breite der Zeile <paramref name="index"/> (Konturen des Textfelds).</summary>
    private static (int Left, int Width) Available(TextSpec spec, int index, int lineHeight, int pitch, int frame, int width)
    {
        if (!spec.Frame) return (0, width);
        int top = index * pitch, bottom = top + lineHeight;
        int frameHeight = frame == int.MaxValue ? spec.FrameHeight : frame;
        int left = spec.ContourLeft.Indent(top, bottom, frameHeight);
        int right = spec.ContourRight.Indent(top, bottom, frameHeight);
        return (Math.Min(left, width - 1), Math.Max(1, width - left - right));
    }

    /// <summary>Höhe einer Zeile vor dem Erweitern um die Tinte.</summary>
    private static int LineHeightOf(TextSpec spec, float top, float bottom, float leading, (float Position, float Thickness) underline)
    {
        if (spec.Face != TextFace.Graphic) return spec.Height;
        if (spec.Underline) bottom = Math.Max(bottom, underline.Position + underline.Thickness);
        return Math.Max(1, (int)Math.Ceiling(bottom - top + leading));
    }

    /// <summary>Schrift und senkrechte Maße (oben negativ) je nach Art der Schrift.</summary>
    private static (SKFont Font, float Top, float Bottom, float Leading, float? Baseline) CreateFont(TextSpec spec)
    {
        int height = spec.Height;
        int width = spec.Width ?? height;
        switch (spec.Face)
        {
            case TextFace.Graphic:
            {
                var typeface = EmbeddedFonts.Resolve(spec.Family, spec.Bold, spec.Italic, out bool syntheticBold, out bool syntheticItalic);
                var font = NewFont(typeface, height);
                font.ScaleX = spec.Width is { } w ? (float)w / height : 1;
                font.Embolden = syntheticBold;
                font.SkewX = syntheticItalic ? -0.2f : 0;
                font.GetFontMetrics(out var m);
                var perEm = EmbeddedFonts.LatinExtentPerEm(typeface, syntheticBold);
                return (font, Math.Min(m.Ascent, perEm.Top * height), Math.Max(m.Descent, perEm.Bottom * height), Math.Max(0, m.Leading), null);
            }
            case TextFace.Bitmap:
            {
                // Zeichen mittig in der Matrix: Großbuchstaben bis zur Grundlinie, Unterlängen darunter
                var matrix = spec.Matrix!;
                float magnifyH = (float)height / matrix.Height;
                float magnifyW = (float)width / matrix.Width;
                float baseline = matrix.Baseline * magnifyH;
                var probe = NewFont(EmbeddedFonts.InterBold, 1000);
                probe.GetFontMetrics(out var pm);
                float capPerEm = pm.CapHeight > 0 ? pm.CapHeight / 1000 : 0.73f;
                float descentPerEm = pm.Descent > 0 ? pm.Descent / 1000 : 0.24f;
                probe.Dispose();
                float size = baseline / capPerEm;
                if (height - baseline > 0) size = Math.Min(size, Math.Max(baseline / capPerEm * 0.6f, height / (capPerEm + descentPerEm)));
                var font = NewFont(EmbeddedFonts.InterBold, Math.Max(1, size));
                float average = EmbeddedFonts.InterBoldAsciiAdvancePerEm * font.Size;
                font.ScaleX = average > 0 ? matrix.Width * magnifyW / average : 1;
                if (spec.Bold) font.Embolden = true;
                if (spec.Italic) font.SkewX = -0.2f;
                return (font, -baseline, height - baseline, 0, baseline);
            }
            case TextFace.Loaded when spec.LoadedTypeface is { } loaded:
            {
                var probe = NewFont(loaded, 1000);
                probe.GetFontMetrics(out var m);
                probe.Dispose();
                float extent = m.Descent - m.Ascent;
                float size = extent > 0 ? height * 1000 / extent : height;
                var font = NewFont(loaded, size);
                font.ScaleX = (float)width / height;
                if (spec.Bold) font.Embolden = true;
                if (spec.Italic) font.SkewX = -0.2f;
                float top = m.Ascent / 1000 * size;
                return (font, top, top + height, 0, -top);
            }
            default:
            {
                // Schrift 0 (und Ersatz für Schriften ohne Vorschau): Inter Bold wie in Plakette 0.1
                var perEm = EmbeddedFonts.LatinExtentPerEm(EmbeddedFonts.InterBold, false);
                float size = height / (perEm.Bottom - perEm.Top);
                var font = NewFont(EmbeddedFonts.InterBold, size);
                float average = EmbeddedFonts.InterBoldAsciiAdvancePerEm * size;
                font.ScaleX = average > 0 ? PrinterAverageWidthFactor * width / average : 1;
                if (spec.Bold) font.Embolden = true;
                if (spec.Italic) font.SkewX = -0.2f;
                return (font, perEm.Top * size, perEm.Bottom * size, 0, null);
            }
        }
    }

    /// <summary>Lage (unter der Grundlinie positiv) und Stärke von Unter- bzw. Durchstreichung.</summary>
    private static (float Position, float Thickness) Decoration(SKFont font, bool underline)
    {
        font.GetFontMetrics(out var m);
        float size = font.Size;
        float thickness = (underline ? m.UnderlineThickness : m.StrikeoutThickness) is { } t && t > 0 ? t : size * 0.06f;
        float position = (underline ? m.UnderlinePosition : m.StrikeoutPosition) is { } p && p != 0 ? p : (underline ? size * 0.1f : -size * 0.3f);
        return (position, Math.Max(1, thickness));
    }

    /// <summary>Zeichnet den Text in (0, 0, Width, Height); was darüber hinausragt, wird abgeschnitten.</summary>
    public void Draw(SKCanvas canvas, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, Width, Height));
        if (Spec.Mirror)
        {
            canvas.Translate(Width, 0);
            canvas.Scale(-1, 1);
        }
        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            float x = LineX(line);
            float y = i * _pitch + _baseline;
            foreach (var piece in line.Pieces) DrawPiece(canvas, piece, x, y, paint);
            if (line.Pieces.Count == 0 || line.Advance <= 0) continue;
            float start = x + line.Pieces.Min(p => p.X);
            float end = x + line.Advance;
            if (Spec.Underline) canvas.DrawRect(new SKRect(start, y + _underline.Position, end, y + _underline.Position + _underline.Thickness), paint);
            if (Spec.Strikeout) canvas.DrawRect(new SKRect(start, y + _strikeout.Position, end, y + _strikeout.Position + _strikeout.Thickness), paint);
        }
        canvas.Restore();
    }

    /// <summary>Ursprung der Zeile: Ausrichtung in ihrem Bereich, Tinte links eingerechnet.</summary>
    private float LineX(Line line)
    {
        if (!Spec.Wraps && !Spec.Stacked) return line.LeftPad;
        float room = line.Available;
        // Blocksatz verteilt den Platz schon beim Setzen der Wörter; die letzte Zeile eines Absatzes steht links
        float offset = Spec.Align switch
        {
            TextAlign.Center => (room - line.Extent) / 2,
            TextAlign.Right => room - line.Extent,
            _ => 0,
        };
        return line.Left + Math.Max(0, offset) + line.LeftPad;
    }

    private static void DrawPiece(SKCanvas canvas, Piece piece, float x, float y, SKPaint paint)
    {
        if (piece.AsPath)
        {
            using var path = PathOf(piece, x, y);
            if (path is not null) canvas.DrawPath(path, paint);
            return;
        }
        if (piece.Text is { } text)
        {
            canvas.DrawText(text, x + piece.X, y, piece.Font, paint);
            return;
        }
        var shaped = piece.Shaped!;
        if (shaped.Glyphs.Length == 0) return;
        using var builder = new SKTextBlobBuilder();
        var run = builder.AllocatePositionedRun(piece.Font, shaped.Glyphs.Length);
        shaped.Glyphs.CopyTo(run.Glyphs);
        shaped.Positions.CopyTo(run.Positions);
        using var blob = builder.Build();
        if (blob is not null) canvas.DrawText(blob, x + piece.X, y, paint);
    }

    /// <summary>Umrisse eines Stücks mit Ursprung (<paramref name="x"/>, Grundlinie <paramref name="y"/>).</summary>
    private static SKPath? PathOf(Piece piece, float x, float y)
    {
        if (piece.Text is { } text) return piece.Font.GetTextPath(text, new SKPoint(x + piece.X, y));
        var shaped = piece.Shaped!;
        var path = new SKPath();
        for (int i = 0; i < shaped.Glyphs.Length; i++)
        {
            using var glyph = piece.Font.GetGlyphPath(shaped.Glyphs[i]);
            if (glyph is null) continue;
            var p = shaped.Positions[i];
            glyph.Transform(SKMatrix.CreateTranslation(x + piece.X + p.X, y + p.Y));
            path.AddPath(glyph);
        }
        return path;
    }

    /// <summary>Genaues Rechteck der Umrisse von <paramref name="text"/> (Ursprung auf der Grundlinie); leer ohne Tinte.</summary>
    internal static SKRect InkOf(SKFont font, string text)
    {
        if (text.Length == 0) return SKRect.Empty;
        using var path = font.GetTextPath(text, SKPoint.Empty);
        return path is null || path.IsEmpty ? SKRect.Empty : path.ComputeTightBounds();
    }

    private static SKFont NewFont(SKTypeface typeface, float size) => new(typeface, size)
    {
        // Lineare Maße ohne Hinting: auf jedem System dieselben Breiten
        LinearMetrics = true,
        Subpixel = true,
        Hinting = SKFontHinting.None,
        Edging = SKFontEdging.Antialias,
    };

    /// <inheritdoc/>
    public void Dispose() => _fonts.Dispose();

    /// <summary>Setzt Zeilen: Stücke je Schrift und Richtung, Zeichenabstand, Blocksatz, Umbruch.</summary>
    private sealed class Setter(TextSpec spec, TextFonts fonts)
    {
        private readonly Dictionary<string, Line> _cache = new(StringComparer.Ordinal);

        public bool BrokeWord { get; set; }

        /// <summary>Eine Zeile aus <paramref name="text"/> (logische Reihenfolge).</summary>
        public Line Build(string text, bool endsParagraph)
        {
            if (_cache.TryGetValue(text, out var cached))
                return cached with { EndsParagraph = endsParagraph };
            var line = BuildUncached(text, endsParagraph);
            if (_cache.Count < 4096) _cache[text] = line;
            return line;
        }

        private Line BuildUncached(string text, bool endsParagraph)
        {
            var pieces = new List<Piece>();
            float x = 0;
            bool bidi = false;
            int graphemes = 0;
            if (spec.Face == TextFace.Bitmap)
            {
                var matrix = spec.Matrix!;
                int magnifyW = Math.Max(1, (spec.Width ?? matrix.Width) / matrix.Width);
                int cell = matrix.Cell * magnifyW;
                int matrixWidth = matrix.Width * magnifyW;
                var elements = StringInfo.GetTextElementEnumerator(spec.UppercaseOnly ? text.ToUpperInvariant() : text);
                while (elements.MoveNext())
                {
                    string element = elements.GetTextElement();
                    var (part, font) = fonts.Segments(element)[0];
                    float advance = font.MeasureText(part);
                    pieces.Add(new Piece(font, part, null, x + (matrixWidth - advance) / 2, !ReferenceEquals(font, fonts.Primary)));
                    x += cell + spec.CharacterSpacing;
                    graphemes++;
                }
                // Der Zeichenabstand nach dem letzten Zeichen gehört nicht mehr zur Zeile
                if (graphemes > 0) x -= matrix.Gap * magnifyW + spec.CharacterSpacing;
            }
            else
            {
                bool shapingAllowed = spec.Fallback;
                IReadOnlyList<Bidi.Run> runs = shapingAllowed && (spec.RightToLeft || Rendering.Bidi.HasRightToLeft(text))
                    ? Rendering.Bidi.VisualRuns(text, spec.RightToLeft)
                    : [new Bidi.Run(0, text.Length, 0)];
                bidi = runs.Count > 1 || (runs.Count == 1 && runs[0].RightToLeft);
                foreach (var run in runs)
                {
                    var segments = fonts.Segments(text.Substring(run.Start, run.Length));
                    IEnumerable<(string Text, SKFont Font)> ordered = run.RightToLeft ? segments.Reverse() : segments;
                    foreach (var (part, font) in ordered)
                    {
                        bool path = !ReferenceEquals(font, fonts.Primary);
                        if (shapingAllowed && (run.RightToLeft || Rendering.Bidi.NeedsShaping(part)) && TextShaper.Shape(font, part, run.RightToLeft) is { } shaped)
                        {
                            var (spaced, count) = Spaced(shaped, spec.CharacterSpacing);
                            pieces.Add(new Piece(font, null, spaced, x, path));
                            x += spaced.Advance;
                            graphemes += count;
                        }
                        else if (spec.CharacterSpacing == 0)
                        {
                            pieces.Add(new Piece(font, part, null, x, path));
                            x += font.MeasureText(part);
                            graphemes += part.Length;
                        }
                        else
                        {
                            var elements = StringInfo.GetTextElementEnumerator(part);
                            while (elements.MoveNext())
                            {
                                string element = elements.GetTextElement();
                                pieces.Add(new Piece(font, element, null, x, path));
                                x += font.MeasureText(element) + spec.CharacterSpacing;
                                graphemes++;
                            }
                        }
                    }
                }
                if (spec.CharacterSpacing != 0 && graphemes > 0) x -= spec.CharacterSpacing;
            }
            var ink = Ink(pieces);
            // Bitmap-Schrift: Lage und Breite bestimmen die Zellen wie im Drucker, nicht die Tinte der Ersatzzeichen
            if (spec.Face == TextFace.Bitmap && !ink.IsEmpty) ink = new SKRect(Math.Max(0, ink.Left), ink.Top, Math.Min(x, ink.Right), ink.Bottom);
            return new Line(text, pieces, x, ink, endsParagraph, bidi);
        }

        /// <summary>Zeichenabstand nach jedem Schriftzeichen (Cluster) eines geformten Laufs.</summary>
        private static (ShapedRun Run, int Count) Spaced(ShapedRun run, int spacing)
        {
            int count = 0;
            for (int i = 0; i < run.Clusters.Length; i++)
                if (i + 1 == run.Clusters.Length || run.Clusters[i + 1] != run.Clusters[i]) count++;
            if (spacing == 0) return (run, count);
            var positions = (SKPoint[])run.Positions.Clone();
            float shift = 0;
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i].X += shift;
                if (i + 1 == positions.Length || run.Clusters[i + 1] != run.Clusters[i]) shift += spacing;
            }
            return (run with { Positions = positions, Advance = run.Advance + shift }, count);
        }

        private static SKRect Ink(List<Piece> pieces)
        {
            var all = SKRect.Empty;
            bool any = false;
            foreach (var piece in pieces)
            {
                using var path = PathOf(piece, 0, 0);
                if (path is null || path.IsEmpty) continue;
                // Nicht TightBounds: Das vereinfacht vorher die Umrisse, der Aufwand wächst bei langen Texten quadratisch
                var bounds = path.ComputeTightBounds();
                if (bounds.Width <= 0 && bounds.Height <= 0) continue;
                all = any ? SKRect.Union(all, bounds) : bounds;
                any = true;
            }
            return all;
        }

        /// <summary>Eine Zeile im Blocksatz: Wörter auf die Breite verteilt (nur links nach rechts ohne Bidi).</summary>
        private Line Justified(Line line, int width)
        {
            if (line.EndsParagraph || line.Bidi || spec.Align != TextAlign.Justify) return line;
            var words = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) return line;
            var measured = words.Select(w => Build(w, false)).ToArray();
            float start = measured[0].LeftPad;
            float end = width - measured[^1].RightPad;
            float gap = (end - start - measured.Sum(m => m.Advance)) / (words.Length - 1);
            var pieces = new List<Piece>();
            float x = 0;
            for (int w = 0; w < words.Length; w++)
            {
                foreach (var piece in measured[w].Pieces) pieces.Add(piece with { X = piece.X + x });
                x += measured[w].Advance + gap;
            }
            float advance = x - gap;
            return new Line(line.Text, pieces, advance, Ink(pieces), false, false);
        }

        /// <summary>
        /// Umbruch an Leerzeichen; zu lange Wörter werden zwischen Schriftzeichen getrennt. <paramref name="keptContent"/>
        /// ist der Teil des Inhalts bis zum Ende der letzten Zeile, wenn Zeilen über <paramref name="maxLines"/> entfallen.
        /// </summary>
        public List<Line> Wrap(string normalized, Func<int, (int Left, int Width)> room, int maxLines, out string? keptContent, out bool brokeWord, out bool cut)
        {
            var lines = new List<Line>();
            var ends = new List<int>();
            brokeWord = false;
            cut = false;
            int paragraphStart = 0;
            foreach (var paragraph in normalized.Split('\n'))
            {
                if (lines.Count >= maxLines)
                {
                    cut = true;
                    break;
                }
                var words = paragraph.Split(' ');
                string current = "";
                int currentEnd = paragraphStart;
                int wordStart = paragraphStart;
                bool hasCurrent = false;
                foreach (var word in words)
                {
                    int wordEnd = wordStart + word.Length;
                    int width = room(lines.Count).Width;
                    if (hasCurrent)
                    {
                        string candidate = current + " " + word;
                        if (Build(candidate, false).Extent <= width)
                        {
                            current = candidate;
                            currentEnd = wordEnd;
                            wordStart = wordEnd + 1;
                            continue;
                        }
                        Add(lines, ends, current, currentEnd, false, room);
                        width = room(lines.Count).Width;
                    }
                    if (Build(word, false).Extent > width)
                    {
                        brokeWord = true;
                        current = BreakLongWord(word, wordStart, room, lines, ends);
                    }
                    else current = word;
                    currentEnd = wordEnd;
                    hasCurrent = true;
                    wordStart = wordEnd + 1;
                }
                Add(lines, ends, current, currentEnd, true, room);
                paragraphStart += paragraph.Length + 1;
            }
            if (lines.Count > maxLines)
            {
                lines.RemoveRange(maxLines, lines.Count - maxLines);
                cut = true;
            }
            keptContent = cut && lines.Count > 0 ? normalized[..ends[lines.Count - 1]] : null;
            return lines;
        }

        private void Add(List<Line> lines, List<int> ends, string text, int end, bool endsParagraph, Func<int, (int Left, int Width)> room)
        {
            var (left, width) = room(lines.Count);
            var line = Justified(Build(text, endsParagraph), width);
            line.Left = left;
            line.Available = width;
            lines.Add(line);
            ends.Add(end);
        }

        /// <summary>Teilt ein zu langes Wort; volle Stücke kommen in <paramref name="lines"/>, der Rest wird zurückgegeben.</summary>
        private string BreakLongWord(string word, int wordStart, Func<int, (int Left, int Width)> room, List<Line> lines, List<int> ends)
        {
            string current = "";
            int pieceStart = wordStart;
            var elements = StringInfo.GetTextElementEnumerator(word);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                string candidate = current + element;
                if (current.Length > 0 && Build(candidate, false).Extent > room(lines.Count).Width)
                {
                    pieceStart += current.Length;
                    Add(lines, ends, current, pieceStart, false, room);
                    current = element;
                }
                else
                {
                    current = candidate;
                }
            }
            return current;
        }
    }
}
