// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using SkiaSharp;

namespace Plakette.Core.Rendering.Images;

/// <summary>Bearbeitungsschritte des Bild-Editors (Kapitel 14 UI-998, IC-416), in dieser Reihenfolge angewandt.</summary>
/// <param name="CropLeft">Links abschneiden in % der Breite (0 … 95).</param>
/// <param name="CropTop">Oben abschneiden in % der Höhe.</param>
/// <param name="CropRight">Rechts abschneiden in % der Breite.</param>
/// <param name="CropBottom">Unten abschneiden in % der Höhe.</param>
/// <param name="QuarterTurns">Drehung im Uhrzeigersinn in Vierteldrehungen.</param>
/// <param name="FlipHorizontal">Waagerecht spiegeln.</param>
/// <param name="FlipVertical">Senkrecht spiegeln.</param>
/// <param name="Brightness">Helligkeit −100 … 100.</param>
/// <param name="Contrast">Kontrast −100 … 100.</param>
/// <param name="Grayscale">In Graustufen wandeln.</param>
/// <param name="Invert">Farben umkehren.</param>
public sealed record ImageEdit(double CropLeft = 0, double CropTop = 0, double CropRight = 0, double CropBottom = 0, int QuarterTurns = 0,
    bool FlipHorizontal = false, bool FlipVertical = false, int Brightness = 0, int Contrast = 0, bool Grayscale = false, bool Invert = false)
{
    /// <summary>Ohne Änderung.</summary>
    public bool IsEmpty => this with { QuarterTurns = ((QuarterTurns % 4) + 4) % 4 } == new ImageEdit();
}

/// <summary>
/// Der Bild-Editor im Kern: wendet <see cref="ImageEdit"/> auf Bilddaten jedes lesbaren Formats an und liefert ein PNG
/// (mit der Auflösung der Quelle, damit die Originalgröße erhalten bleibt). Vektoren werden dabei mit 300 dpi gerastert.
/// </summary>
public static class ImageEditing
{
    /// <summary>Auflösung, mit der Vektorbilder für die Bearbeitung gerastert werden.</summary>
    private const double VectorDpi = 300;

    /// <summary>Höchstens so viele Pixel hat das Ergebnis (16 Mio.).</summary>
    private const long MaxResultPixels = 16_000_000;

    /// <summary>Pixel je Streifen beim Zuschneiden (etwa 16 MB).</summary>
    private const int CropStripPixels = 4 * 1024 * 1024;

    /// <summary>
    /// Bearbeitet <paramref name="data"/>; mit <paramref name="maxSide"/> wird für eine schnelle Vorschau verkleinert.
    /// </summary>
    /// <exception cref="ImageDecodeException">Die Daten lassen sich nicht lesen.</exception>
    public static byte[] Apply(byte[] data, string? fileName, int page, ImageEdit edit, int? maxSide = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(edit);
        using var image = ImageDecoder.Decode(data, fileName, page);
        // Quelle in Pixeln (Vektoren mit 300 dpi), höchstens MaxResultPixels
        double sourceWidth = image.IsVector ? image.WidthMm * VectorDpi / 25.4 : image.PixelWidth;
        double sourceHeight = image.IsVector ? image.HeightMm * VectorDpi / 25.4 : image.PixelHeight;
        double scale = Math.Min(1, Math.Sqrt(MaxResultPixels / Math.Max(1, sourceWidth * sourceHeight)));
        if (maxSide is { } side && side > 0) scale = Math.Min(scale, side / Math.Max(sourceWidth, sourceHeight));
        double fullWidth = sourceWidth * scale, fullHeight = sourceHeight * scale;
        double l = Percent(edit.CropLeft), t = Percent(edit.CropTop), r = Percent(edit.CropRight), b = Percent(edit.CropBottom);
        if (l + r > 95) r = 95 - l;
        if (t + b > 95) b = 95 - t;
        var crop = SKRect.Create((float)(fullWidth * l / 100), (float)(fullHeight * t / 100),
            (float)(fullWidth * (100 - l - r) / 100), (float)(fullHeight * (100 - t - b) / 100));
        int turns = ((edit.QuarterTurns % 4) + 4) % 4;
        int cropWidth = Math.Max(1, (int)Math.Round(crop.Width)), cropHeight = Math.Max(1, (int)Math.Round(crop.Height));
        int width = turns % 2 == 1 ? cropHeight : cropWidth, height = turns % 2 == 1 ? cropWidth : cropHeight;

        using var bitmap = LabelRenderer.Allocate(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(width / 2f, height / 2f);
            if (edit.FlipHorizontal) canvas.Scale(-1, 1);
            if (edit.FlipVertical) canvas.Scale(1, -1);
            canvas.RotateDegrees(90 * turns);
            canvas.Translate(-cropWidth / 2f, -cropHeight / 2f);
            canvas.ClipRect(new SKRect(0, 0, cropWidth, cropHeight));
            canvas.Translate(-crop.Left, -crop.Top);
            image.Draw(canvas, new SKRect(0, 0, (float)fullWidth, (float)fullHeight));
            canvas.Flush();
        }
        Adjust(bitmap, edit);
        using var result = SKImage.FromBitmap(bitmap);
        using var encoded = result.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();
        // Auflösung der Quelle (je Pixel des Ergebnisses), damit die natürliche Größe in mm gleich bleibt
        double dpi = fullWidth / (image.WidthMm / 25.4);
        return WithResolution(png, dpi);
    }

    /// <summary>
    /// Schneidet <paramref name="pixels"/> aus einem Rasterbild und dreht den Ausschnitt um Vierteldrehungen im Uhrzeigersinn –
    /// Pixel für Pixel, ohne Umrechnen. Ergebnis: ein PNG in Graustufen auf Weiß (gedruckt wird ohnehin schwarz-weiß) mit der
    /// Auflösung <paramref name="mmPerPixelX"/> × <paramref name="mmPerPixelY"/> der Quelle.
    /// </summary>
    internal static byte[] Crop(RasterImage image, SKRectI pixels, int quarterTurns, double mmPerPixelX, double mmPerPixelY)
    {
        ArgumentNullException.ThrowIfNull(image);
        pixels.Intersect(new SKRectI(0, 0, image.PixelWidth, image.PixelHeight));
        if (pixels.Width <= 0 || pixels.Height <= 0) throw new ArgumentOutOfRangeException(nameof(pixels));
        int turns = ((quarterTurns % 4) + 4) % 4;
        var matrix = ImageDecoder.Orientation(turns switch
        {
            1 => SKEncodedOrigin.RightTop,
            2 => SKEncodedOrigin.BottomRight,
            3 => SKEncodedOrigin.LeftBottom,
            _ => SKEncodedOrigin.TopLeft,
        }, pixels.Width, pixels.Height);
        int width = turns % 2 == 1 ? pixels.Height : pixels.Width, height = turns % 2 == 1 ? pixels.Width : pixels.Height;
        using var gray = new SKBitmap(new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque));
        if (gray.GetPixels() == IntPtr.Zero) throw new InsufficientMemoryException(ImageLimits.TooManyPixels(width, height));
        // In Streifen: Das ganze Bild in Farbe bräuchte noch einmal den vierfachen Speicher
        int strip = Math.Clamp(CropStripPixels / width, 1, height);
        using (var buffer = LabelRenderer.Allocate(width, strip, SKAlphaType.Opaque))
        using (var canvas = new SKCanvas(buffer))
        {
            var target = gray.GetPixelSpan();
            for (int top = 0; top < height; top += strip)
            {
                canvas.Clear(SKColors.White);
                canvas.SetMatrix(matrix.PostConcat(SKMatrix.CreateTranslation(0, -top)));
                canvas.DrawImage(image.Image, new SKRect(pixels.Left, pixels.Top, pixels.Right, pixels.Bottom), new SKRect(0, 0, pixels.Width, pixels.Height),
                    new SKSamplingOptions(SKFilterMode.Nearest));
                canvas.Flush();
                var source = buffer.GetPixelSpan();
                for (int y = 0; y < Math.Min(strip, height - top); y++)
                {
                    var from = source.Slice(y * buffer.RowBytes, width * 4);
                    var to = target.Slice((top + y) * gray.RowBytes, width);
                    for (int x = 0; x < width; x++) to[x] = (byte)MonochromeImage.Luminance(from[x * 4 + 2], from[x * 4 + 1], from[x * 4]);
                }
            }
        }
        gray.NotifyPixelsChanged();
        using var result = SKImage.FromBitmap(gray);
        using var encoded = result.Encode(SKEncodedImageFormat.Png, 100);
        double dpiX = 25.4 / mmPerPixelX, dpiY = 25.4 / mmPerPixelY;
        return turns % 2 == 1 ? WithResolution(encoded.ToArray(), dpiY, dpiX) : WithResolution(encoded.ToArray(), dpiX, dpiY);
    }

    private static double Percent(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 95) : 0;

    /// <summary>Helligkeit, Kontrast, Graustufen, Umkehren je Pixel (auf nicht vormultiplizierten Farben).</summary>
    private static void Adjust(SKBitmap bitmap, ImageEdit edit)
    {
        int brightness = Math.Clamp(edit.Brightness, -100, 100), contrast = Math.Clamp(edit.Contrast, -100, 100);
        if (brightness == 0 && contrast == 0 && !edit.Grayscale && !edit.Invert) return;
        double factor = contrast >= 0 ? 1 + contrast / 25.0 : 1 + contrast / 100.0;
        double offset = brightness * 2.55;
        var lut = new byte[256];
        for (int v = 0; v < 256; v++) lut[v] = (byte)Math.Clamp(Math.Round((v - 127.5) * factor + 127.5 + offset), 0, 255);
        var pixels = bitmap.GetPixelSpan();
        int rowBytes = bitmap.RowBytes;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                int i = y * rowBytes + x * 4;
                int a = pixels[i + 3];
                if (a == 0) continue;
                // vormultipliziert → Farbe
                int bl = pixels[i] * 255 / a, g = pixels[i + 1] * 255 / a, rd = pixels[i + 2] * 255 / a;
                if (edit.Grayscale) bl = g = rd = MonochromeImage.Luminance((byte)Math.Min(255, rd), (byte)Math.Min(255, g), (byte)Math.Min(255, bl));
                bl = lut[Math.Min(255, bl)];
                g = lut[Math.Min(255, g)];
                rd = lut[Math.Min(255, rd)];
                if (edit.Invert)
                {
                    bl = 255 - bl;
                    g = 255 - g;
                    rd = 255 - rd;
                }
                pixels[i] = (byte)(bl * a / 255);
                pixels[i + 1] = (byte)(g * a / 255);
                pixels[i + 2] = (byte)(rd * a / 255);
            }
        }
        bitmap.NotifyPixelsChanged();
    }

    /// <summary>
    /// Fügt dem PNG einen pHYs-Abschnitt (Pixel je Meter) nach dem Kopf hinzu; <paramref name="dpiY"/> nur, wenn die Auflösung
    /// senkrecht eine andere ist.
    /// </summary>
    internal static byte[] WithResolution(byte[] png, double dpi, double? dpiY = null)
    {
        double vertical = dpiY ?? dpi;
        if (!double.IsFinite(dpi) || dpi < 1 || !double.IsFinite(vertical) || vertical < 1 || png.Length < 33) return png;
        var chunk = new byte[21];
        BinaryPrimitives.WriteInt32BigEndian(chunk, 9);
        "pHYs"u8.CopyTo(chunk.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8), (uint)Math.Round(dpi / 0.0254));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(12), (uint)Math.Round(vertical / 0.0254));
        chunk[16] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(17), Crc(chunk.AsSpan(4, 13)));
        // Signatur (8) + IHDR (4 Länge, 4 Typ, 13 Daten, 4 CRC) = 33
        return [.. png.AsSpan(0, 33), .. chunk, .. png.AsSpan(33)];
    }

    /// <summary>CRC-32 nach PNG (Polynom 0xEDB88320).</summary>
    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
