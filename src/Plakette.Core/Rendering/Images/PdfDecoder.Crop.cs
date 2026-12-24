// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;
using Plakette.Core.Resources;

namespace Plakette.Core.Rendering.Images;

/// <summary>
/// Der Ausschnitt einer PDF-Seite in mm ab der oberen linken Ecke der Seite, so wie sie gezeigt wird, und die Drehung danach
/// im Uhrzeigersinn in Vierteldrehungen.
/// </summary>
/// <param name="Page">Seite ab 1.</param>
/// <param name="LeftMm">Linke Kante.</param>
/// <param name="TopMm">Obere Kante.</param>
/// <param name="WidthMm">Breite.</param>
/// <param name="HeightMm">Höhe.</param>
/// <param name="QuarterTurns">Vierteldrehungen im Uhrzeigersinn.</param>
internal sealed record PdfPageCrop(int Page, double LeftMm, double TopMm, double WidthMm, double HeightMm, int QuarterTurns);

// Seiten zuschneiden: Die Seite bekommt nur einen anderen sichtbaren Bereich (/CropBox) und eine andere Drehung (/Rotate).
// Ihr Inhalt bleibt Vektor – er wird erst beim Drucken gerastert, in der Auflösung des Druckers, und nie zweimal.
internal static partial class PdfDecoder
{
    /// <summary>Gerätepunkte je pt beim Umrechnen des Ausschnitts (PDFium nimmt dort nur ganze Zahlen).</summary>
    private const double DeviceUnitsPerPoint = 1000;

    /// <summary>
    /// Die PDF-Datei <paramref name="data"/> mit neuem sichtbarem Bereich und neuer Drehung der Seiten aus
    /// <paramref name="crops"/>; die übrigen Seiten bleiben, wie sie sind. Eine Verschlüsselung der Datei bleibt erhalten.
    /// </summary>
    /// <exception cref="ImageDecodeException">Die Datei lässt sich nicht lesen oder nicht wieder schreiben.</exception>
    public static byte[] Crop(byte[] data, IReadOnlyList<PdfPageCrop> crops)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(crops);
        lock (s_gate)
        {
            Initialize();
            var memory = Marshal.AllocHGlobal(data.Length);
            IntPtr document = IntPtr.Zero;
            try
            {
                Marshal.Copy(data, 0, memory, data.Length);
                document = Native.FPDF_LoadMemDocument64(memory, (nuint)data.Length, IntPtr.Zero);
                if (document == IntPtr.Zero) throw ImageDecodeException.Damaged();
                foreach (var crop in crops) SetVisibleArea(document, crop);
                return Save(document);
            }
            finally
            {
                if (document != IntPtr.Zero) Native.FPDF_CloseDocument(document);
                Marshal.FreeHGlobal(memory);
            }
        }
    }

    private static void SetVisibleArea(IntPtr document, PdfPageCrop crop)
    {
        var page = Native.FPDF_LoadPage(document, crop.Page - 1);
        if (page == IntPtr.Zero) throw ImageDecodeException.Damaged();
        try
        {
            // Der Ausschnitt zählt ab oben links auf der gezeigten Seite; die Datei zählt ab unten links, ungedreht und
            // vielleicht mit eigenem Nullpunkt – diese Umrechnung kennt PDFium
            const double PointsPerMm = 72 / 25.4;
            int width = Device(Native.FPDF_GetPageWidthF(page)), height = Device(Native.FPDF_GetPageHeightF(page));
            if (width <= 0 || height <= 0) throw ImageDecodeException.Damaged();
            int left = Math.Clamp(Device(crop.LeftMm * PointsPerMm), 0, width), top = Math.Clamp(Device(crop.TopMm * PointsPerMm), 0, height);
            int right = Math.Clamp(Device((crop.LeftMm + crop.WidthMm) * PointsPerMm), 0, width);
            int bottom = Math.Clamp(Device((crop.TopMm + crop.HeightMm) * PointsPerMm), 0, height);
            if (right <= left || bottom <= top
                || Native.FPDF_DeviceToPage(page, 0, 0, width, height, 0, left, top, out double x1, out double y1) == 0
                || Native.FPDF_DeviceToPage(page, 0, 0, width, height, 0, right, bottom, out double x2, out double y2) == 0)
                throw ImageDecodeException.Damaged();
            int rotation = Native.FPDFPage_GetRotation(page);
            Native.FPDFPage_SetCropBox(page, (float)Math.Min(x1, x2), (float)Math.Min(y1, y2), (float)Math.Max(x1, x2), (float)Math.Max(y1, y2));
            if (crop.QuarterTurns % 4 != 0) Native.FPDFPage_SetRotation(page, (((rotation + crop.QuarterTurns) % 4) + 4) % 4);
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }

        static int Device(double points) => (int)Math.Clamp(Math.Round(points * DeviceUnitsPerPoint), int.MinValue / 2, int.MaxValue / 2);
    }

    /// <summary>Schreibt das ganze Dokument neu, höchstens so groß, wie eine Bilddatei sein darf.</summary>
    private static byte[] Save(IntPtr document)
    {
        using var output = new MemoryStream();
        bool tooLarge = false;
        // Eine Ausnahme darf nicht durch PDFium hindurch: Fehler merken und 0 melden, dann bricht das Schreiben ab
        Native.WriteBlock write = (_, block, size) =>
        {
            long length = (long)(ulong)size.Value;
            if (output.Length + length > ImageLimits.MaxFileBytes)
            {
                tooLarge = true;
                return 0;
            }
            try
            {
                var buffer = new byte[length];
                Marshal.Copy(block, buffer, 0, buffer.Length);
                output.Write(buffer);
                return 1;
            }
            catch (OutOfMemoryException)
            {
                tooLarge = true;
                return 0;
            }
        };
        var target = new Native.FileWrite { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(write) };
        bool saved = Native.FPDF_SaveAsCopy(document, ref target, 0) != 0;
        GC.KeepAlive(write);
        if (tooLarge) throw new ImageDecodeException(string.Format(System.Globalization.CultureInfo.CurrentCulture, ImageStrings.Image_Error_FileTooLarge, ImageLimits.MaxFileMegabytes));
        return saved && output.Length > 0 ? output.ToArray() : throw ImageDecodeException.Damaged();
    }

    // fpdfview.h, fpdf_edit.h, fpdf_transformpage.h und fpdf_save.h
    private static partial class Native
    {
        /// <summary>Ein Block der geschriebenen Datei (<c>FPDF_FILEWRITE.WriteBlock</c>); 0 = abbrechen.</summary>
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int WriteBlock(IntPtr self, IntPtr data, CULong size);

        /// <summary><c>FPDF_FILEWRITE</c>, Fassung 1.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct FileWrite
        {
            public int Version;
            public IntPtr WriteBlock;
        }

        [DllImport(Library)]
        public static extern int FPDF_DeviceToPage(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int deviceX, int deviceY,
            out double pageX, out double pageY);

        [DllImport(Library)]
        public static extern int FPDFPage_GetRotation(IntPtr page);

        [DllImport(Library)]
        public static extern void FPDFPage_SetRotation(IntPtr page, int rotate);

        [DllImport(Library)]
        public static extern void FPDFPage_SetCropBox(IntPtr page, float left, float bottom, float right, float top);

        /// <summary>Schreibt das Dokument; <paramref name="flags"/> 0 = vollständig neu, eine Verschlüsselung bleibt.</summary>
        [DllImport(Library)]
        public static extern int FPDF_SaveAsCopy(IntPtr document, ref FileWrite target, uint flags);
    }
}
