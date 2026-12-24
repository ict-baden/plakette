// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Plakette.Core.Devices;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages.Raster;
using Plakette.Core.Resources;
using SkiaSharp;

namespace Plakette.Platform.Windows;

/// <summary>
/// B17: Rasterdruck über GDI (jeder Windows-Drucker, auch Laser und Bogen) und die Treiberfunktionen: Treiberangaben,
/// Einstellungsdialog des Treibers (DEVMODE, wird im Etikett gespeichert) und Druckereigenschaften des Systems.
/// </summary>
public sealed partial class WindowsPrinters : IRasterPrinterProvider, IPrinterDriverSettings
{
    /// <inheritdoc/>
    public string DriverDataFormat => DriverDataFormats.WindowsDevMode;

    /// <inheritdoc/>
    public bool HasDialog => true;

    /// <inheritdoc/>
    public IReadOnlyList<DriverOption> Options(string queueName) => [];

    /// <inheritdoc/>
    public unsafe PrinterDriverInfo? DriverInfo(string queueName)
    {
        if (string.IsNullOrWhiteSpace(queueName) || !Native.OpenPrinter(queueName, out var printer, 0)) return null;
        try
        {
            string? driver = null, port = null, path = null;
            NativeGdi.GetPrinter(printer, 2, null, 0, out uint needed);
            if (needed > 0)
            {
                var buffer = (byte*)NativeMemory.Alloc(needed);
                try
                {
                    if (NativeGdi.GetPrinter(printer, 2, buffer, needed, out _))
                    {
                        var info = (Native.PRINTER_INFO_2W*)buffer;
                        driver = Text(info->pDriverName);
                        port = Text(info->pPortName);
                    }
                }
                finally
                {
                    NativeMemory.Free(buffer);
                }
            }
            NativeGdi.GetPrinterDriver(printer, null, 2, null, 0, out needed);
            if (needed > 0)
            {
                var buffer = (byte*)NativeMemory.Alloc(needed);
                try
                {
                    if (NativeGdi.GetPrinterDriver(printer, null, 2, buffer, needed, out _))
                        path = Text(((NativeGdi.DRIVER_INFO_2W*)buffer)->pDriverPath);
                }
                finally
                {
                    NativeMemory.Free(buffer);
                }
            }
            return new PrinterDriverInfo(queueName, driver, path, port, driver);
        }
        finally
        {
            Native.ClosePrinter(printer);
        }
    }

    /// <inheritdoc/>
    public unsafe byte[]? ShowDialog(string queueName, byte[]? current, nint owner)
    {
        if (string.IsNullOrWhiteSpace(queueName) || !Native.OpenPrinter(queueName, out var printer, 0)) return null;
        try
        {
            var devMode = DevMode(printer, queueName, current);
            if (devMode is null) return null;
            int size = NativeGdi.DocumentProperties(owner, printer, queueName, null, null, 0);
            if (size <= 0) return null;
            var output = new byte[Math.Max(size, devMode.Length)];
            fixed (byte* input = devMode)
            fixed (byte* result = output)
            {
                int answer = NativeGdi.DocumentProperties(owner, printer, queueName, result, input,
                    NativeGdi.DM_IN_BUFFER | NativeGdi.DM_IN_PROMPT | NativeGdi.DM_OUT_BUFFER);
                if (answer != NativeGdi.IDOK) return null;
            }
            return Trim(output);
        }
        finally
        {
            Native.ClosePrinter(printer);
        }
    }

    /// <inheritdoc/>
    public bool ShowPrinterProperties(string queueName, nint owner)
    {
        if (string.IsNullOrWhiteSpace(queueName) || !Native.OpenPrinter(queueName, out var printer, 0)) return false;
        try
        {
            return NativeGdi.PrinterProperties(owner, printer);
        }
        finally
        {
            Native.ClosePrinter(printer);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Wie beim Rohdruck (C16a): läuft der Druckdienst nicht, wird nichts gedruckt und die Meldung sagt, was zu tun ist.</remarks>
    /// <exception cref="IOException">Druckdienst läuft nicht, Warteschlange fehlt, der Treiber nimmt den Auftrag nicht an oder eine Seite scheitert.</exception>
    public Task PrintRasterAsync(string queueName, RasterDocument document, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(queueName)) return Task.FromException(new IOException(PrinterStrings.Transport_Queue_Missing));
        return Task.Run(() =>
        {
            SpoolerService.EnsureRunning(_spooler);
            PrintRaster(queueName, document, ct);
        }, ct);
    }

    private static unsafe void PrintRaster(string queueName, RasterDocument document, CancellationToken ct)
    {
        if (!Native.OpenPrinter(queueName, out var printer, 0))
        {
            int error = Marshal.GetLastPInvokeError();
            throw error == Native.ERROR_INVALID_PRINTER_NAME
                ? new IOException(Format(PrinterStrings.Spooler_QueueNotFound, queueName, error))
                : Win32Error(PrinterStrings.Spooler_OpenFailed, queueName, error);
        }
        byte[]? devMode;
        try
        {
            string? stored = document.DriverDataFormat == DriverDataFormats.WindowsDevMode ? document.DriverData : null;
            byte[]? current = null;
            if (stored is not null)
            {
                try
                {
                    current = Convert.FromBase64String(stored);
                }
                catch (FormatException)
                {
                    Trace.TraceWarning("Plakette: gespeicherte Treibereinstellungen sind kein Base64 – Einstellungen des Druckers.");
                }
            }
            // Gespeicherte Einstellungen nur mit demselben Treiber (sonst kann der Treiber sie missverstehen); SEC-015: ohne
            // Treibernamen in der Datei bzw. ohne bekannten Treiber der Warteschlange gar nicht
            if (current is not null)
            {
                var actual = document.DriverName is { Length: > 0 } ? new WindowsPrinters().DriverInfo(queueName)?.DriverName : null;
                if (actual is null || !string.Equals(actual, document.DriverName, StringComparison.OrdinalIgnoreCase))
                {
                    Trace.TraceWarning("Plakette: gespeicherte Treibereinstellungen passen nicht zum Treiber – Einstellungen des Druckers.");
                    current = null;
                }
            }
            devMode = DevMode(printer, queueName, current);
            if (devMode is not null)
            {
                DevModeFields.ApplyPaper(devMode, document.PageWidthMm, document.PageHeightMm, document.PaperName);
                DevModeFields.ApplyDuplex(devMode, document.Duplex);
                // Vom Treiber prüfen lassen (er passt nicht unterstützte Werte an)
                devMode = DevMode(printer, queueName, devMode) ?? devMode;
            }
        }
        finally
        {
            Native.ClosePrinter(printer);
        }

        nint hdc;
        fixed (byte* mode = devMode)
            hdc = NativeGdi.CreateDC("WINSPOOL", queueName, null, mode);
        if (hdc == 0) throw Win32Error(PrinterStrings.Spooler_OpenFailed, queueName, Marshal.GetLastPInvokeError());
        // „drawn“: Eine Seite ist beim Spooler – ein Fehler oder Abbruch danach ist unklar
        bool started = false, drawn = false, done = false;
        try
        {
            fixed (char* name = document.JobName)
            {
                var info = new NativeGdi.DOCINFOW { cbSize = sizeof(NativeGdi.DOCINFOW), lpszDocName = name };
                if (NativeGdi.StartDoc(hdc, &info) <= 0) throw Win32Error(PrinterStrings.Spooler_StartFailed, queueName, Marshal.GetLastPInvokeError());
            }
            started = true;
            int dpiX = Math.Max(1, NativeGdi.GetDeviceCaps(hdc, NativeGdi.LOGPIXELSX));
            int dpiY = Math.Max(1, NativeGdi.GetDeviceCaps(hdc, NativeGdi.LOGPIXELSY));
            int offsetX = NativeGdi.GetDeviceCaps(hdc, NativeGdi.PHYSICALOFFSETX);
            int offsetY = NativeGdi.GetDeviceCaps(hdc, NativeGdi.PHYSICALOFFSETY);
            // Ziel in Geräte-Punkten: das Papier ab seiner Kante (der nicht bedruckbare Rand wird abgezogen)
            int width = (int)Math.Round(document.PageWidthMm / 25.4 * dpiX), height = (int)Math.Round(document.PageHeightMm / 25.4 * dpiY);
            foreach (var page in document.Pages)
            {
                SendCanceledException.ThrowIfRequested(drawn, ct);
                if (NativeGdi.StartPage(hdc) <= 0) throw PageError(queueName);
                drawn = true;
                using var bgra = page.ColorType == SKColorType.Bgra8888 ? null : page.Copy(SKColorType.Bgra8888);
                var source = bgra ?? page;
                var header = new NativeGdi.BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(NativeGdi.BITMAPINFOHEADER),
                    biWidth = source.Width,
                    // negativ: Zeilen von oben nach unten
                    biHeight = -source.Height,
                    biPlanes = 1,
                    biBitCount = 32,
                };
                var pixels = (void*)source.GetPixels();
                if (NativeGdi.StretchDIBits(hdc, -offsetX, -offsetY, width, height, 0, 0, source.Width, source.Height, pixels, &header,
                        NativeGdi.DIB_RGB_COLORS, NativeGdi.SRCCOPY) == 0)
                    throw PageError(queueName);
                if (NativeGdi.EndPage(hdc) <= 0) throw PageError(queueName);
            }
            if (NativeGdi.EndDoc(hdc) <= 0) throw PageError(queueName);
            done = true;
        }
        catch (IOException ex) when (drawn)
        {
            throw new TransportException(ex.Message, SendState.Unclear, ex);
        }
        finally
        {
            if (started && !done) NativeGdi.AbortDoc(hdc);
            NativeGdi.DeleteDC(hdc);
        }
    }

    /// <summary>DEVMODE der Warteschlange (Vorgaben des Druckers), mit <paramref name="input"/> zusammengeführt; null bei einem Fehler.</summary>
    private static unsafe byte[]? DevMode(nint printer, string queueName, byte[]? input)
    {
        int size = NativeGdi.DocumentProperties(0, printer, queueName, null, null, 0);
        if (size <= 0) return null;
        input = Checked(printer, queueName, input, size);
        var output = new byte[Math.Max(size, input?.Length ?? 0)];
        fixed (byte* result = output)
        fixed (byte* source = input)
        {
            int mode = NativeGdi.DM_OUT_BUFFER | (input is null ? 0 : NativeGdi.DM_IN_BUFFER);
            if (NativeGdi.DocumentProperties(0, printer, queueName, result, input is null ? null : source, mode) < 0) return null;
        }
        return Trim(output);
    }

    /// <summary>
    /// SEC-015: Ein DEVMODE aus einer Datei geht nur an den Treiber, wenn er in sich stimmig ist (<see cref="DevModeFields.IsPlausible"/>,
    /// IsValidDevmodeW) und dieselbe Treiberversion trägt wie die Vorgabe der Warteschlange; sonst null (Vorgaben des Druckers).
    /// </summary>
    private static unsafe byte[]? Checked(nint printer, string queueName, byte[]? input, int size)
    {
        if (input is null) return null;
        if (!DevModeFields.IsPlausible(input)) return Refused();
        input = Trim(input);
        fixed (byte* p = input)
        {
            if (!NativeGdi.IsValidDevmode(p, (nuint)input.Length)) return Refused();
        }
        var defaults = new byte[size];
        fixed (byte* result = defaults)
        {
            if (NativeGdi.DocumentProperties(0, printer, queueName, result, null, NativeGdi.DM_OUT_BUFFER) < 0) return Refused();
        }
        return DevModeFields.SameDriverVersion(input, defaults) ? input : Refused();

        static byte[]? Refused()
        {
            Trace.TraceWarning("Plakette: gespeicherte Treibereinstellungen ungültig oder von einer anderen Treiberversion – Einstellungen des Druckers.");
            return null;
        }
    }

    /// <summary>Auf die Länge laut DEVMODE (dmSize + dmDriverExtra) gekürzt.</summary>
    private static byte[] Trim(byte[] devMode)
    {
        int length = DevModeFields.Length(devMode);
        return length > 0 && length < devMode.Length ? devMode[..length] : devMode;
    }

    private static IOException PageError(string queueName) => Win32Error(PrinterStrings.Spooler_WriteFailed, queueName, Marshal.GetLastPInvokeError());

}

/// <summary>B17: Felder eines DEVMODEW lesen und setzen (ohne Systemaufrufe, testbar).</summary>
internal static class DevModeFields
{
    /// <summary>Kleinste und größte öffentliche Größe (dmSize) eines DEVMODEW; größte private Erweiterung.</summary>
    public const int MinSize = 156, MaxSize = 220, MaxDriverExtra = 64 * 1024;

    /// <summary>
    /// SEC-015: Stimmen dmSize (156 … 220) und dmDriverExtra (höchstens 64 KiB) mit dem Puffer überein (nicht länger als er),
    /// und endet der Gerätename innerhalb seiner 32 Zeichen?
    /// </summary>
    public static bool IsPlausible(byte[] devMode)
    {
        if (devMode.Length < MinSize) return false;
        int size = BitConverter.ToUInt16(devMode, NativeGdi.OffsetSize), extra = BitConverter.ToUInt16(devMode, NativeGdi.OffsetDriverExtra);
        if (size < MinSize || size > MaxSize || extra > MaxDriverExtra || size + extra > devMode.Length) return false;
        for (int i = 0; i < 64; i += 2)
            if (devMode[i] == 0 && devMode[i + 1] == 0) return true;
        return false;
    }

    /// <summary>Gleiche Treiberversion (dmDriverVersion) in beiden DEVMODE?</summary>
    public static bool SameDriverVersion(byte[] a, byte[] b) =>
        a.Length > NativeGdi.OffsetDriverVersion + 1 && b.Length > NativeGdi.OffsetDriverVersion + 1
        && BitConverter.ToUInt16(a, NativeGdi.OffsetDriverVersion) == BitConverter.ToUInt16(b, NativeGdi.OffsetDriverVersion);

    /// <summary>Länge laut dmSize + dmDriverExtra; 0, wenn der Puffer zu kurz ist.</summary>
    public static int Length(byte[] devMode) =>
        devMode.Length < NativeGdi.OffsetFields + 4 ? 0 : BitConverter.ToUInt16(devMode, NativeGdi.OffsetSize) + BitConverter.ToUInt16(devMode, NativeGdi.OffsetDriverExtra);

    /// <summary>Papiercode (DMPAPER_*) eines bekannten Formats; null = eigene Größe.</summary>
    public static short? PaperCode(string? paperName) => paperName?.ToUpperInvariant() switch
    {
        "A3" => NativeGdi.DMPAPER_A3,
        "A4" => NativeGdi.DMPAPER_A4,
        "A5" => NativeGdi.DMPAPER_A5,
        "A6" => NativeGdi.DMPAPER_A6,
        "LETTER" => NativeGdi.DMPAPER_LETTER,
        "LEGAL" => NativeGdi.DMPAPER_LEGAL,
        _ => null,
    };

    /// <summary>Hochformat und Papier: bekanntes Format oder eigene Größe in 1/10 mm.</summary>
    public static void ApplyPaper(byte[] devMode, double widthMm, double heightMm, string? paperName)
    {
        if (Length(devMode) < NativeGdi.OffsetDuplex + 2) return;
        uint fields = BitConverter.ToUInt32(devMode, NativeGdi.OffsetFields);
        Set(devMode, NativeGdi.OffsetOrientation, NativeGdi.DMORIENT_PORTRAIT);
        fields |= NativeGdi.DM_ORIENTATION | NativeGdi.DM_PAPERSIZE;
        if (PaperCode(paperName) is { } code)
        {
            Set(devMode, NativeGdi.OffsetPaperSize, code);
            fields &= ~(NativeGdi.DM_PAPERLENGTH | NativeGdi.DM_PAPERWIDTH);
        }
        else
        {
            Set(devMode, NativeGdi.OffsetPaperSize, NativeGdi.DMPAPER_USER);
            Set(devMode, NativeGdi.OffsetPaperWidth, (short)Math.Clamp(Math.Round(widthMm * 10), 1, short.MaxValue));
            Set(devMode, NativeGdi.OffsetPaperLength, (short)Math.Clamp(Math.Round(heightMm * 10), 1, short.MaxValue));
            fields |= NativeGdi.DM_PAPERLENGTH | NativeGdi.DM_PAPERWIDTH;
        }
        BitConverter.TryWriteBytes(devMode.AsSpan(NativeGdi.OffsetFields, 4), fields);
    }

    /// <summary>Doppelseitig (lange Kante) bzw. einseitig.</summary>
    public static void ApplyDuplex(byte[] devMode, bool duplex)
    {
        if (Length(devMode) < NativeGdi.OffsetDuplex + 2) return;
        uint fields = BitConverter.ToUInt32(devMode, NativeGdi.OffsetFields) | NativeGdi.DM_DUPLEX;
        Set(devMode, NativeGdi.OffsetDuplex, duplex ? NativeGdi.DMDUP_VERTICAL : NativeGdi.DMDUP_SIMPLEX);
        BitConverter.TryWriteBytes(devMode.AsSpan(NativeGdi.OffsetFields, 4), fields);
    }

    /// <summary>Ein 16-Bit-Feld.</summary>
    public static short Get(byte[] devMode, int offset) => BitConverter.ToInt16(devMode, offset);

    private static void Set(byte[] devMode, int offset, short value) => BitConverter.TryWriteBytes(devMode.AsSpan(offset, 2), value);
}
