// SPDX-License-Identifier: MIT
using Plakette.Core.Barcodes;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using SkiaSharp;

namespace Plakette.Tests.Import.RasterImport;

/// <summary>
/// Selbst gezeichnete Versandbögen: ein Versandetikett mit Rahmen, Text, Code 128 und QR-Code auf einer größeren Seite, wie
/// Paketdienste sie als PDF schicken – alles Vektor, in mm.
/// </summary>
internal static class ShippingSheet
{
    /// <summary>Inhalt des Strichcodes.</summary>
    public const string Parcel = "JD014600003210045678";

    /// <summary>Inhalt des QR-Codes.</summary>
    public const string Url = "https://example.com/p/14600003210045678";

    private const float PointsPerMm = 72 / 25.4f;

    /// <summary>Ein PDF mit den Seiten <paramref name="pages"/>: Größe in mm und was darauf gezeichnet wird (Zeichenfläche in mm).</summary>
    public static byte[] Pdf(params (double Width, double Height, Action<SKCanvas>? Draw)[] pages)
    {
        using var stream = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(stream))
        {
            foreach (var (width, height, draw) in pages)
            {
                var canvas = pdf.BeginPage((float)width * PointsPerMm, (float)height * PointsPerMm);
                canvas.Scale(PointsPerMm);
                draw?.Invoke(canvas);
                pdf.EndPage();
            }
            pdf.Close();
        }
        return stream.ToArray();
    }

    /// <summary>Eine A4-Seite mit dem Versandetikett an (<paramref name="x"/>, <paramref name="y"/>), wahlweise um 90° gegen den Uhrzeigersinn gelegt.</summary>
    public static byte[] A4(double x = 8, double y = 8, bool sideways = false) => Pdf((210, 297, canvas => Label(canvas, x, y, sideways)));

    /// <summary>
    /// Das Versandetikett 100 × 150 mm mit Rahmen; der Code 128 hat 0,375 mm Modulbreite (3 Punkte bei 203 dpi). Quer liegt
    /// es 150 mm breit und 100 mm hoch auf dem Blatt: Um 90° im Uhrzeigersinn gedreht steht es richtig.
    /// </summary>
    public static void Label(SKCanvas canvas, double x, double y, bool sideways = false)
    {
        canvas.Save();
        canvas.Translate((float)x, (float)y);
        if (sideways)
        {
            canvas.Translate(0, 100);
            canvas.RotateDegrees(-90);
        }
        using var line = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 0.4f };
        canvas.DrawRect(0.2f, 0.2f, 99.6f, 149.6f, line);
        Block(canvas, 6, 6, 60, 4);
        Block(canvas, 6, 14, 45, 4);
        Code(canvas, Symbology.Code128, Parcel, 8, 90, 0.375f, 30);
        Code(canvas, Symbology.QrCode, Url, 60, 30, 1f, 1f);
        canvas.Restore();
    }

    /// <summary>Ein schwarzer Balken (steht für Text).</summary>
    public static void Block(SKCanvas canvas, double x, double y, double width, double height)
    {
        using var fill = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawRect((float)x, (float)y, (float)width, (float)height, fill);
    }

    /// <summary>Ein Barcode aus Rechtecken: Modulbreite und Zeilenhöhe in mm.</summary>
    public static void Code(SKCanvas canvas, Symbology symbology, string content, double x, double y, float module, float rowHeight)
    {
        var modules = BarcodeEncoder.Encode(symbology, content, new BarcodeOptions()).Modules!;
        using var fill = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        for (int row = 0; row < modules.GetLength(0); row++)
            for (int column = 0; column < modules.GetLength(1); column++)
            {
                if (!modules[row, column]) continue;
                int start = column;
                while (column + 1 < modules.GetLength(1) && modules[row, column + 1]) column++;
                canvas.DrawRect((float)x + start * module, (float)y + row * rowHeight, (column + 1 - start) * module, rowHeight, fill);
            }
    }

    /// <summary>Die erste Seite eines PDF als PNG mit <paramref name="dotsPerMm"/> Pixeln je mm (ein Scan des Blattes).</summary>
    public static byte[] Scan(byte[] pdf, double dotsPerMm, double? dpi)
    {
        using var image = PdfDecoder.Decode(pdf, 1);
        int width = (int)Math.Round(image.WidthMm * dotsPerMm), height = (int)Math.Round(image.HeightMm * dotsPerMm);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            image.Draw(canvas, new SKRect(0, 0, width, height));
        }
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return dpi is { } value ? ImageEditing.WithResolution(encoded.ToArray(), value) : encoded.ToArray();
    }
}
