// SPDX-License-Identifier: MIT
using Plakette.Core.Model;
using Plakette.Core.Rendering;
using Plakette.Core.Rendering.Images;
using SkiaSharp;

namespace Plakette.Core.Import.Raster;

/// <summary>
/// Eine gelesene Seite eines PDF oder Bildes, die aufs Etikett eingepasst wird (<see cref="PageFit"/>): Größe, Vorschau und
/// der bedruckte Teil. Für den Import und den Dialog „Größe des Etiketts“ dieselben Zahlen.
/// </summary>
public sealed class PagePicture : IDisposable
{
    /// <summary>Auflösung, in der nach dem bedruckten Teil gesucht wird.</summary>
    private const double ScanDpi = 200;

    /// <summary>Höchstens so viele Pixel hat die längere Kante dabei.</summary>
    private const int ScanSide = 2400;

    /// <summary>Heller als diese Helligkeit gilt als leer (Papierton eines Scans, Reste vom Glätten).</summary>
    private const int EmptyLuminance = 240;

    private readonly DecodedImage _image;
    private readonly double _mmPerPixelX, _mmPerPixelY;
    private PageArea? _content;
    private bool _halftone;

    private PagePicture(DecodedImage image, int page, double? fileDpi, int? dpiSetting)
    {
        _image = image;
        Page = page;
        FileDpi = fileDpi;
        if (image.IsVector || fileDpi is not null)
        {
            WidthMm = image.WidthMm;
            HeightMm = image.HeightMm;
        }
        else
        {
            // Ohne Angabe in der Datei: Einstellung bzw. 203 dpi (wie beim Import ohne Einpassen)
            AssumedDpi = dpiSetting ?? ImageFileImporter.DefaultDpi;
            WidthMm = image.PixelWidth * Units.MmPerInch / AssumedDpi.Value;
            HeightMm = image.PixelHeight * Units.MmPerInch / AssumedDpi.Value;
        }
        _mmPerPixelX = WidthMm / image.PixelWidth;
        _mmPerPixelY = HeightMm / image.PixelHeight;
    }

    /// <summary>Liest Seite <paramref name="page"/> (ab 1); <paramref name="dpi"/> gilt, wenn die Datei keine Auflösung nennt.</summary>
    /// <exception cref="ImageDecodeException">Die Datei lässt sich nicht lesen (übersetzte Meldung).</exception>
    public static PagePicture Open(byte[] data, string fileName, int page, int? dpi = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        var image = ImageDecoder.Decode(data, fileName, page);
        return new PagePicture(image, page, ImageFileImporter.FileDpi(data, image.Format, LabelImages.InfoOf(image)), dpi);
    }

    /// <summary>Die Seite ab 1.</summary>
    public int Page { get; }

    /// <summary>Seiten der Datei.</summary>
    public int PageCount => _image.PageCount;

    /// <summary>Breite der Seite in mm.</summary>
    public double WidthMm { get; }

    /// <summary>Höhe der Seite in mm.</summary>
    public double HeightMm { get; }

    /// <summary>Auflösung, die die Datei nennt; null = keine bzw. ein PDF.</summary>
    public double? FileDpi { get; }

    /// <summary>Angenommene Auflösung eines Bildes ohne Angabe; null = nicht nötig.</summary>
    public int? AssumedDpi { get; }

    /// <summary>Vektorbild (PDF)?</summary>
    public bool IsVector => _image.IsVector;

    /// <summary>Die ganze Seite.</summary>
    public PageArea Whole => new(0, 0, WidthMm, HeightMm);

    /// <summary>
    /// Der bedruckte Teil der Seite: das kleinste Rechteck um alles, was dunkler als fast weiß ist, mit einer Haaresbreite
    /// Rand; null = leere Seite.
    /// </summary>
    public PageArea? Content
    {
        get
        {
            Scan();
            return _content;
        }
    }

    /// <summary>
    /// Hat der bedruckte Teil viele Grautöne (ein Foto)? Dann wird das Bild gerastert; Text und Barcodes bekommen eine feste
    /// Schwelle, denn gerasterte Kanten machen Barcodes unlesbar.
    /// </summary>
    public bool IsHalftone
    {
        get
        {
            Scan();
            return _halftone;
        }
    }

    /// <summary>
    /// Der Maßstab, der auf einem Etikett mit <paramref name="labelDpi"/> als Originalgröße gilt: 1, bei einem Bild in der
    /// Auflösung des Druckers der, bei dem ein Pixel genau ein Druckpunkt ist (300 dpi heißt beim Drucker 304,8) – sonst
    /// würden die Striche eines Barcodes ungleich breit.
    /// </summary>
    public double OriginalScale(int labelDpi)
    {
        if (IsVector) return 1;
        double perDot = 1 / (Units.DotsPerMm(labelDpi) * _mmPerPixelX);
        return Math.Abs(perDot - 1) < 0.02 && Math.Abs(_mmPerPixelX - _mmPerPixelY) < 1e-6 ? perDot : 1;
    }

    /// <summary>Die Seite auf Weiß, die längere Kante mit <paramref name="maxSide"/> Pixeln. Der Aufrufer gibt das Bild frei.</summary>
    public SKBitmap Render(int maxSide)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        double scale = maxSide / Math.Max(WidthMm, HeightMm);
        return Draw(Math.Max(1, (int)Math.Round(WidthMm * scale)), Math.Max(1, (int)Math.Round(HeightMm * scale)));
    }

    /// <summary>
    /// Der Ausschnitt eines Rasterbilds als eigenes PNG, Pixel für Pixel; null, wenn es das ganze Bild ungedreht ist (dann
    /// genügt die Datei selbst). Nicht für PDF: dort bleibt die Seite Vektor (<see cref="PdfDecoder.Crop"/>).
    /// </summary>
    internal byte[]? CropPixels(PagePlacement placement)
    {
        var raster = _image as RasterImage ?? throw new InvalidOperationException("Ausschnitt in Pixeln nur bei Rasterbildern.");
        var area = placement.Area;
        int left = (int)Math.Round(area.X / _mmPerPixelX), top = (int)Math.Round(area.Y / _mmPerPixelY);
        int width = Math.Max(1, (int)Math.Round(area.Width / _mmPerPixelX)), height = Math.Max(1, (int)Math.Round(area.Height / _mmPerPixelY));
        left = Math.Clamp(left, 0, Math.Max(0, raster.PixelWidth - width));
        top = Math.Clamp(top, 0, Math.Max(0, raster.PixelHeight - height));
        if (placement.QuarterTurns == 0 && left == 0 && top == 0 && width >= raster.PixelWidth && height >= raster.PixelHeight) return null;
        return ImageEditing.Crop(raster, SKRectI.Create(left, top, width, height), placement.QuarterTurns, _mmPerPixelX, _mmPerPixelY);
    }

    private SKBitmap Draw(int width, int height)
    {
        var bitmap = LabelRenderer.Allocate(width, height, SKAlphaType.Opaque);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            _image.Draw(canvas, new SKRect(0, 0, width, height));
            canvas.Flush();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private bool _scanned;

    private void Scan()
    {
        if (_scanned) return;
        int side = (int)Math.Clamp(Math.Max(WidthMm, HeightMm) / Units.MmPerInch * ScanDpi, 1, ScanSide);
        using var bitmap = Render(side);
        int left = bitmap.Width, top = bitmap.Height, right = -1, bottom = -1;
        long gray = 0;
        var pixels = bitmap.GetPixelSpan();
        for (int y = 0; y < bitmap.Height; y++)
        {
            var row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (int x = 0; x < bitmap.Width; x++)
            {
                int luminance = MonochromeImage.Luminance(row[x * 4 + 2], row[x * 4 + 1], row[x * 4]);
                if (luminance >= EmptyLuminance) continue;
                if (luminance is >= 64 and < 192) gray++;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                bottom = y;
            }
        }
        if (right >= 0)
        {
            const double Hair = 0.1;
            double mmX = WidthMm / bitmap.Width, mmY = HeightMm / bitmap.Height;
            double x1 = Math.Max(0, left * mmX - Hair), y1 = Math.Max(0, top * mmY - Hair);
            double x2 = Math.Min(WidthMm, (right + 1) * mmX + Hair), y2 = Math.Min(HeightMm, (bottom + 1) * mmY + Hair);
            // Ein einzelner Punkt: der Ausschnitt hat trotzdem eine brauchbare Größe
            double width = Math.Min(WidthMm, Math.Max(x2 - x1, PageFitOptions.MinAreaMm)), height = Math.Min(HeightMm, Math.Max(y2 - y1, PageFitOptions.MinAreaMm));
            _content = new PageArea(Math.Min(x1, WidthMm - width), Math.Min(y1, HeightMm - height), width, height);
            _halftone = gray > 0.25 * (right - left + 1) * (bottom - top + 1);
        }
        _scanned = true;
    }

    /// <inheritdoc/>
    public void Dispose() => _image.Dispose();
}
