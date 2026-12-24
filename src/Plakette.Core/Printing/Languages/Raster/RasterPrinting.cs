// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Rendering;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;
using SkiaSharp;

namespace Plakette.Core.Printing.Languages.Raster;

/// <summary>
/// Ein Rasterauftrag für einen Systemdrucker (Windows GDI, CUPS) oder eine PDF-Datei: Seiten als Bilder in der Auflösung
/// des Etiketts, dazu Papiergröße und Wünsche an den Treiber.
/// </summary>
public sealed class RasterDocument
{
    /// <summary>Name des Auftrags in der Warteschlange.</summary>
    public required string JobName { get; init; }

    /// <summary>Breite einer Seite in mm.</summary>
    public required double PageWidthMm { get; init; }

    /// <summary>Höhe einer Seite in mm.</summary>
    public required double PageHeightMm { get; init; }

    /// <summary>Auflösung der Seitenbilder (Punkte je Zoll).</summary>
    public required int Dpi { get; init; }

    /// <summary>Zahl der Seiten.</summary>
    public required int PageCount { get; init; }

    /// <summary>
    /// Die Seiten der Reihe nach (BGRA, deckend, <see cref="PageWidthMm"/> × <see cref="PageHeightMm"/> in <see cref="Dpi"/>).
    /// Jede Seite gibt der Erzeuger frei, sobald die nächste angefordert wird – nicht aufheben.
    /// </summary>
    public required IEnumerable<SKBitmap> Pages { get; init; }

    /// <summary>Bekanntes Papierformat („A4“ …) für den Treiber; null = eigene Größe.</summary>
    public string? PaperName { get; init; }

    /// <summary>Doppelseitig (lange Kante).</summary>
    public bool Duplex { get; init; }

    /// <summary>Randlos drucken (soweit der Treiber es kann).</summary>
    public bool Borderless { get; init; }

    /// <summary>Medientyp für den Treiber (z. B. aus <see cref="PaperSettings.EpsonMediaType"/>); null = Treibereinstellung.</summary>
    public string? MediaType { get; init; }

    /// <summary>Im Etikett gespeicherte Treibereinstellungen (Base64) – nur, wenn sie zu diesem Treiber passen.</summary>
    public string? DriverData { get; init; }

    /// <summary>Format von <see cref="DriverData"/> (<see cref="DriverDataFormats"/>).</summary>
    public string? DriverDataFormat { get; init; }

    /// <summary>Treiber, mit dem <see cref="DriverData"/> gespeichert wurde.</summary>
    public string? DriverName { get; init; }
}

/// <summary>Formate der im Etikett gespeicherten Treibereinstellungen (<see cref="PrinterBinding.DriverDataFormat"/>).</summary>
public static class DriverDataFormats
{
    /// <summary>Windows-DEVMODE als Base64 (vom Treiberdialog).</summary>
    public const string WindowsDevMode = "windows-devmode";

    /// <summary>CUPS-Optionen „name=wert“ je Zeile als Base64 (UTF-8).</summary>
    public const string CupsOptions = "cups-options";
}

/// <summary>
/// Rasterdruck an Systemdrucker (Windows GDI über den Spooler, CUPS); die Warteschlangen einer Plattform bieten ihn an,
/// wenn sie diese Schnittstelle zusätzlich zu <see cref="IPrinterProvider"/> haben.
/// </summary>
public interface IRasterPrinterProvider
{
    /// <summary>Druckt die Seiten über den Treiber der Warteschlange.</summary>
    /// <exception cref="IOException">Warteschlange fehlt, Treiber lehnt ab oder Senden gescheitert (übersetzte Meldung).</exception>
    Task PrintRasterAsync(string queueName, RasterDocument document, CancellationToken ct);
}

/// <summary>
/// Rasterdruck (B17): das Etikett so gerendert wie die Vorschau (in Farbe, Auflösung des Etiketts), auf Seiten verteilt
/// (<see cref="SheetComposer"/>), dann über die Plattform an einen Systemdrucker oder als PDF in eine Datei.
/// </summary>
public static class RasterPrinting
{
    /// <summary>Größte Zahl der Seiten eines Auftrags.</summary>
    public const int MaxPages = 10_000;

    /// <summary>Baut den Rasterauftrag (Seiten werden erst beim Durchlaufen gerendert).</summary>
    /// <exception cref="ZplException">Menge, Kopien, Daten oder Einrichtung ungültig, Layout passt nicht (übersetzte Meldungen).</exception>
    internal static RasterDocument Prepare(PrintJob job, LabelDataEngine engine, string jobName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(engine);
        var document = job.Document;
        var setup = document.Setup ?? throw ZplException.General(PrintStrings.Print_Zpl_SetupMissing);
        if (job.Quantity is < 1 or > ZplWriter.MaxQuantity)
            throw ZplException.General(Format(PrintStrings.Print_Zpl_QuantityInvalid, job.Quantity, ZplWriter.MaxQuantity));
        if (job.Copies is < 1 or > ZplWriter.MaxCopies)
            throw ZplException.General(Format(PrintStrings.Print_Zpl_CopiesInvalid, job.Copies, ZplWriter.MaxCopies));
        PrinterLanguages.CheckJobSettings(job);
        var unsupported = PrintSupport.Unsupported(document, PrinterLanguage.Raster);
        if (unsupported.Count > 0)
            throw new ZplException(unsupported.Select(p => new DataError(null, null, Format(PrintStrings.Print_Zpl_SettingNotYetSupported, p))).ToList());
        if (!Units.SupportedDpi.Contains(setup.Dpi)) throw ZplException.General(Format(PrintStrings.Print_Zpl_DpiInvalid, setup.Dpi));
        var errors = engine.Validate(job.Quantity);
        if (errors.Count > 0) throw new ZplException(errors);
        // Druckerzähler und -uhr bildet nur ein ZPL-Drucker; im Raster stünde auf jedem Etikett derselbe Wert
        if (engine.Resolve(0).PrinterFields.Count > 0) throw ZplException.General(DeviceStrings.Device_Language_PrinterFields);

        SheetPlan plan;
        try
        {
            plan = SheetComposer.Plan(setup);
        }
        catch (InvalidOperationException ex)
        {
            throw ZplException.General(ex.Message);
        }
        long labels = (long)job.Quantity * job.Copies;
        int perPage = plan.Cells.Count;
        long pages = (labels + perPage - 1) / perPage * (setup.Print?.Duplex == DuplexMode.Duplex ? 2 : 1);
        if (pages > MaxPages) throw ZplException.General(Format(DeviceStrings.Device_Raster_TooManyPages, pages, MaxPages));
        var paper = setup.Paper ?? new PaperSettings();
        var binding = setup.Printer;
        return new RasterDocument
        {
            JobName = jobName,
            PageWidthMm = plan.PageWidthMm,
            PageHeightMm = plan.PageHeightMm,
            Dpi = setup.Dpi,
            PageCount = (int)pages,
            Pages = Render(job, engine, plan, ct),
            PaperName = plan.PaperName,
            Duplex = setup.Print?.Duplex == DuplexMode.Duplex,
            Borderless = paper.Borderless,
            MediaType = paper.EpsonMediaType,
            DriverData = binding is { IgnoreStoredSettings: false } ? binding.DriverData : null,
            DriverDataFormat = binding?.DriverDataFormat,
            DriverName = binding?.DriverName,
        };
    }

    /// <summary>
    /// Die Seiten der Reihe nach; je Etikett die Werte der Daten-Engine, Kopien hintereinander. Doppelseitig folgt auf jede
    /// Bogenseite ihre Rückseite (Rückseite des Rumpfs, Plätze waagerecht gespiegelt wie beim Wenden über die lange
    /// Kante, mit „Rückseite drehen“ zusätzlich um 180° gedreht); „nur Rückseite“ druckt die Rückseiten einseitig.
    /// </summary>
    private static IEnumerable<SKBitmap> Render(PrintJob job, LabelDataEngine engine, SheetPlan plan, CancellationToken ct)
    {
        var document = job.Document;
        var setup = document.Setup;
        int dpi = setup.Dpi;
        int pageWidth = Units.ToDots(plan.PageWidthMm, dpi), pageHeight = Units.ToDots(plan.PageHeightMm, dpi);
        int labelWidth = Units.ToDots(setup.WidthMm, dpi), labelHeight = Units.ToDots(setup.HeightMm, dpi);
        int offsetX = Units.ToDots(setup.OffsetXMm, dpi), offsetY = Units.ToDots(setup.OffsetYMm, dpi);
        long total = (long)job.Quantity * job.Copies;
        bool varies = engine.DependsOnIndex;
        var duplex = setup.Print?.Duplex ?? DuplexMode.None;
        bool rotateBack = setup.Print?.RotateBack == true;
        var back = duplex == DuplexMode.None ? null : BackDocument(document);
        // Seiten je Bogen: (Dokument der Seite, gespiegelt, gedreht)
        (LabelDocument? Doc, bool Mirror, bool Turn)[] sides = duplex switch
        {
            DuplexMode.Duplex => [(document, false, setup.Rotate180), (back, true, setup.Rotate180 ^ rotateBack)],
            DuplexMode.BackOnly => [(back, false, setup.Rotate180 ^ rotateBack)],
            _ => [(document, false, setup.Rotate180)],
        };
        var cache = new Dictionary<(int Side, int Index), SKBitmap>();
        try
        {
            long next = 0;
            while (next < total)
            {
                long first = next;
                for (int side = 0; side < sides.Length; side++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (doc, mirror, turn) = sides[side];
                    var page = LabelRenderer.Allocate(pageWidth, pageHeight, SKAlphaType.Opaque);
                    try
                    {
                        using var canvas = new SKCanvas(page);
                        canvas.Clear(SKColors.White);
                        long label = first;
                        foreach (var cell in plan.Cells)
                        {
                            if (label >= total) break;
                            int index = varies ? (int)(label / job.Copies) : 0;
                            label++;
                            // Ohne Rückseite bleibt die Rückseite des Bogens weiß
                            if (doc is null) continue;
                            if (!cache.TryGetValue((side, index), out var bitmap))
                            {
                                // Nur das zuletzt gebrauchte Etikett je Seite behalten
                                foreach (var key in cache.Keys.Where(k => k.Side == side).ToList())
                                {
                                    cache[key].Dispose();
                                    cache.Remove(key);
                                }
                                bitmap = LabelRenderer.Render(doc, engine.Resolve(index), new RenderOptions());
                                cache[(side, index)] = bitmap;
                            }
                            int x = Units.ToDots(mirror ? plan.PageWidthMm - cell.X - setup.WidthMm : cell.X, dpi), y = Units.ToDots(cell.Y, dpi);
                            canvas.Save();
                            canvas.ClipRect(new SKRect(x, y, x + labelWidth, y + labelHeight));
                            // Wie ^POI: das ganze Etikett um seine Mitte gedreht, die Verschiebung mit
                            if (turn) canvas.RotateDegrees(180, x + labelWidth / 2f, y + labelHeight / 2f);
                            canvas.DrawBitmap(bitmap, x + offsetX, y + offsetY);
                            canvas.Restore();
                        }
                        canvas.Flush();
                        next = label;
                    }
                    catch
                    {
                        page.Dispose();
                        throw;
                    }
                    try
                    {
                        yield return page;
                    }
                    finally
                    {
                        page.Dispose();
                    }
                }
            }
        }
        finally
        {
            foreach (var bitmap in cache.Values) bitmap.Dispose();
        }
    }

    /// <summary>Ein Dokument, dessen Hauptseite die Rückseite des Rumpfs ist (gleiche Einrichtung, Daten, Dateien); null ohne Rückseite.</summary>
    private static LabelDocument? BackDocument(LabelDocument document)
    {
        var label = document.PrimaryLabel;
        if (PrintSupport.BackPage(label) is not { } back) return null;
        var copy = new LabelDocument
        {
            Assets = document.Assets,
            SolutionVariables = document.SolutionVariables,
            Labels =
            [
                new LabelDefinition
                {
                    Id = label.Id,
                    Setup = label.Setup,
                    Variables = label.Variables,
                    Functions = label.Functions,
                    Databases = label.Databases,
                    DatabaseLinks = label.DatabaseLinks,
                    Pages = [new LabelPage { Id = back.Id, Layers = back.Layers, Items = back.Items }],
                },
            ],
        };
        Rendering.Images.ImageSources.SetBaseDirectory(copy, Rendering.Images.ImageSources.BaseDirectory(document));
        return copy;
    }

    /// <summary>Druckt den Auftrag als Raster an die Warteschlange <paramref name="queueName"/> bzw. als PDF in eine Datei.</summary>
    /// <exception cref="ZplException">Daten oder Einrichtung ungültig.</exception>
    /// <exception cref="IOException">Senden bzw. Schreiben gescheitert (übersetzte Meldung).</exception>
    /// <exception cref="NotSupportedException">Die Plattform kann keinen Rasterdruck (übersetzte Meldung).</exception>
    internal static async Task SendAsync(PrintJob job, LabelDataEngine engine, PrinterDefinition printer, IPlatform platform, string jobName, CancellationToken ct)
    {
        var document = await Task.Run(() => Prepare(job, engine, jobName, ct), ct).ConfigureAwait(false);
        switch (printer.Kind)
        {
            case PrinterKind.File:
            {
                // „Alle Etiketten“: Ein weiteres PDF ersetzte das des vorigen Etiketts (wirft)
                job.Sequence?.Continues(printer.Address, PrinterLanguage.Raster);
                var bytes = await Task.Run(() => RasterPdf.Write(document), ct).ConfigureAwait(false);
                await FileTransport.WriteAsync(printer.Address ?? "", bytes, ct).ConfigureAwait(false);
                job.Sequence?.Add(printer.Address, PrinterLanguage.Raster);
                break;
            }
            case PrinterKind.System:
                if (string.IsNullOrWhiteSpace(printer.Address)) throw new IOException(PrintStrings.Print_Service_NoQueue);
                if (platform.Printers is not IRasterPrinterProvider raster)
                    throw new NotSupportedException(Format(DeviceStrings.Device_Raster_NotSupported, platform.Name));
                await raster.PrintRasterAsync(printer.Address, document, ct).ConfigureAwait(false);
                break;
            default:
                throw new IOException(Format(DeviceStrings.Device_Language_RasterNeedsSystem, printer.Name));
        }
    }

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}

/// <summary>Rasterseiten als PDF (SkiaSharp): Seitengröße genau wie das Papier, Bilder verlustfrei.</summary>
public static class RasterPdf
{
    /// <summary>Schreibt alle Seiten von <paramref name="document"/> als PDF.</summary>
    public static byte[] Write(RasterDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var stream = new MemoryStream();
        Write(document, stream);
        return stream.ToArray();
    }

    /// <summary>Schreibt alle Seiten von <paramref name="document"/> als PDF nach <paramref name="output"/>.</summary>
    public static void Write(RasterDocument document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        float width = (float)(document.PageWidthMm / 25.4 * 72), height = (float)(document.PageHeightMm / 25.4 * 72);
        var metadata = new SKDocumentPdfMetadata
        {
            Title = document.JobName,
            Creator = "Plakette",
            Producer = "Plakette",
            RasterDpi = document.Dpi,
            EncodingQuality = 101,
            // Fester Zeitpunkt: gleiche Seiten → gleiche Datei
            Creation = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Modified = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        using var pdf = SKDocument.CreatePdf(output, metadata);
        foreach (var page in document.Pages)
        {
            var canvas = pdf.BeginPage(width, height);
            using var image = SKImage.FromBitmap(page);
            canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Nearest));
            pdf.EndPage();
        }
        pdf.Close();
    }
}
