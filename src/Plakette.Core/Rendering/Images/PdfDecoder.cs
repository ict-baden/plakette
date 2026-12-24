// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Runtime.InteropServices;
using Plakette.Core.Resources;
using SkiaSharp;

namespace Plakette.Core.Rendering.Images;

/// <summary>
/// Eine Seite einer PDF-Datei als Bild, gerendert mit PDFium (BSD-3-Clause, vorgebaut für Windows, Linux und macOS) in
/// der Auflösung des Ziels – im Druck also in Druckauflösung. Natürliche Größe = Seitengröße (1/72 Zoll). PDFium ist nicht
/// threadsicher: alle Aufrufe laufen unter einer Sperre. Formulare und JavaScript der PDF werden nie ausgeführt (PDFium
/// ohne Formularumgebung).
/// </summary>
internal static partial class PdfDecoder
{
    private static readonly Lock s_gate = new();
    private static bool s_initialized;

    public static DecodedImage Decode(byte[] data, int page)
    {
        lock (s_gate)
        {
            Initialize();
            var memory = Marshal.AllocHGlobal(data.Length);
            IntPtr document = IntPtr.Zero;
            try
            {
                Marshal.Copy(data, 0, memory, data.Length);
                document = Native.FPDF_LoadMemDocument64(memory, (nuint)data.Length, IntPtr.Zero);
                if (document == IntPtr.Zero)
                {
                    uint error = Native.FPDF_GetLastError();
                    throw error == Native.ErrorPassword ? new ImageDecodeException(ImageStrings.Image_Error_PdfPassword) : ImageDecodeException.Damaged();
                }
                int pages = Native.FPDF_GetPageCount(document);
                if (pages < 1) throw ImageDecodeException.Damaged();
                if (page > pages)
                    throw new ImageDecodeException(string.Format(CultureInfo.CurrentCulture, ImageStrings.Image_Error_PageMissing, pages, page));
                var handle = Native.FPDF_LoadPage(document, page - 1);
                if (handle == IntPtr.Zero) throw ImageDecodeException.Damaged();
                float width, height;
                try
                {
                    width = Native.FPDF_GetPageWidthF(handle);
                    height = Native.FPDF_GetPageHeightF(handle);
                }
                finally
                {
                    Native.FPDF_ClosePage(handle);
                }
                if (!(width > 0 && height > 0) || !float.IsFinite(width) || !float.IsFinite(height)) throw ImageDecodeException.Damaged();
                var image = new PdfImage(memory, document, page - 1, width, height, data.Length) { PageCount = pages };
                memory = IntPtr.Zero;
                document = IntPtr.Zero;
                return image;
            }
            finally
            {
                if (document != IntPtr.Zero) Native.FPDF_CloseDocument(document);
                if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory);
            }
        }
    }

    /// <summary>Lädt PDFium beim ersten Gebrauch; fehlt die Bibliothek, ist das eine übersetzte Meldung am Objekt.</summary>
    private static void Initialize()
    {
        if (s_initialized) return;
        try
        {
            Native.FPDF_InitLibrary();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new ImageDecodeException(string.Format(CultureInfo.CurrentCulture, ImageStrings.Image_Error_PdfUnavailable, ex.Message), ex);
        }
        s_initialized = true;
    }

    /// <summary>Eine offene PDF-Seite; die Daten bleiben bis zum Freigeben im nativen Speicher (PDFium liest sie dort).</summary>
    private sealed class PdfImage : RasterizedVectorImage
    {
        private IntPtr _memory;
        private IntPtr _document;
        private readonly int _page;
        private readonly long _dataBytes;
        private readonly float _width, _height;

        public PdfImage(IntPtr memory, IntPtr document, int page, float width, float height, long dataBytes)
        {
            _memory = memory;
            _document = document;
            _page = page;
            _width = width;
            _height = height;
            _dataBytes = dataBytes;
        }

        public override ImageFormat Format => ImageFormat.Pdf;
        public override int PixelWidth => Math.Max(1, (int)Math.Round(_width * 96 / 72));
        public override int PixelHeight => Math.Max(1, (int)Math.Round(_height * 96 / 72));
        public override double WidthMm => _width * 25.4 / 72;
        public override double HeightMm => _height * 25.4 / 72;
        public override long Bytes => base.Bytes + _dataBytes;

        protected override SKBitmap Rasterize(int width, int height)
        {
            lock (s_gate)
            {
                if (_document == IntPtr.Zero) throw new ObjectDisposedException(nameof(PdfImage));
                var page = Native.FPDF_LoadPage(_document, _page);
                if (page == IntPtr.Zero) throw new InvalidOperationException(ImageStrings.Image_Error_Damaged);
                var bitmap = Native.FPDFBitmap_Create(width, height, 1);
                try
                {
                    if (bitmap == IntPtr.Zero) throw new InsufficientMemoryException(string.Format(CultureInfo.CurrentCulture, DesignerStrings.Render_TooLarge, width, height));
                    Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0x00FFFFFF);
                    Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Native.RenderAnnotations | Native.RenderPrinting);
                    int stride = Native.FPDFBitmap_GetStride(bitmap);
                    var buffer = Native.FPDFBitmap_GetBuffer(bitmap);
                    var result = LabelRenderer.Allocate(width, height, SKAlphaType.Premul);
                    using var source = new SKPixmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul), buffer, stride);
                    if (!source.ReadPixels(result.Info, result.GetPixels(), result.RowBytes))
                    {
                        result.Dispose();
                        throw new InvalidOperationException(ImageStrings.Image_Error_Damaged);
                    }
                    result.NotifyPixelsChanged();
                    return result;
                }
                finally
                {
                    if (bitmap != IntPtr.Zero) Native.FPDFBitmap_Destroy(bitmap);
                    Native.FPDF_ClosePage(page);
                }
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            lock (s_gate)
            {
                if (_document != IntPtr.Zero) Native.FPDF_CloseDocument(_document);
                _document = IntPtr.Zero;
                if (_memory != IntPtr.Zero) Marshal.FreeHGlobal(_memory);
                _memory = IntPtr.Zero;
            }
        }
    }

    /// <summary>Die verwendeten Funktionen von PDFium (fpdfview.h).</summary>
    private static partial class Native
    {
        private const string Library = "pdfium";
        public const uint ErrorPassword = 4;
        public const int RenderAnnotations = 0x01;
        public const int RenderPrinting = 0x800;

        [DllImport(Library)]
        public static extern void FPDF_InitLibrary();

        /// <summary>Ohne Passwort (<paramref name="password"/> = 0): eine geschützte PDF meldet <see cref="ErrorPassword"/>.</summary>
        [DllImport(Library)]
        public static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, IntPtr password);

        [DllImport(Library)]
        public static extern uint FPDF_GetLastError();

        [DllImport(Library)]
        public static extern int FPDF_GetPageCount(IntPtr document);

        [DllImport(Library)]
        public static extern IntPtr FPDF_LoadPage(IntPtr document, int index);

        [DllImport(Library)]
        public static extern float FPDF_GetPageWidthF(IntPtr page);

        [DllImport(Library)]
        public static extern float FPDF_GetPageHeightF(IntPtr page);

        [DllImport(Library)]
        public static extern void FPDF_ClosePage(IntPtr page);

        [DllImport(Library)]
        public static extern void FPDF_CloseDocument(IntPtr document);

        [DllImport(Library)]
        public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);

        [DllImport(Library)]
        public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

        [DllImport(Library)]
        public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

        [DllImport(Library)]
        public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

        [DllImport(Library)]
        public static extern int FPDFBitmap_GetStride(IntPtr bitmap);

        [DllImport(Library)]
        public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    }
}
