// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Rendering;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using SkiaSharp;

namespace Plakette.Core.Export;

/// <summary>
/// Ein Exporter, der mehrere Etiketten in eine Datei schreibt (PDF: je Etikett eine Seite bzw. ein Feld des Bogens). Die
/// übrigen schreiben genau ein Etikett; <see cref="LabelExport.WriteFiles"/> legt für sie je Etikett eine Datei an.
/// </summary>
public interface IMultiLabelExporter : ILabelExporter
{
}

/// <summary>Ergebnis von <see cref="LabelExport.WriteFiles"/>.</summary>
/// <param name="Paths">Die geschriebenen Dateien in Reihenfolge.</param>
/// <param name="Warnings">Hinweise der Exporter (ohne Doppelte).</param>
public sealed record ExportFilesResult(IReadOnlyList<string> Paths, IReadOnlyList<string> Warnings);

/// <summary>
/// Gemeinsame Grundlage der eingebauten Exporter (B13, E6): Etikett auswählen, Werte bestimmen, prüfen und zeichnen wie
/// die Vorschau (<see cref="LabelArrangement"/>, <see cref="LabelRenderer"/>, Ziel Druck: ohne Entwurfsebenen,
/// Vorlagenbilder und nicht druckbare Objekte). Ein Objekt mit Fehler bricht den Export ab – nie still weggelassen.
/// </summary>
public static class LabelExport
{
    /// <summary>Schwelle des Druckrasters (wie die Druckvorschau des Designers).</summary>
    public const int PrintThreshold = 128;

    /// <summary>Höchstens so viele Etiketten in einem Export.</summary>
    public const int MaxLabels = 100_000;

    /// <summary>Meldet die eingebauten Exporter an (PDF, PNG, SVG) – einmal beim Start der App.</summary>
    public static void Register(IModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddExporter(new PdfExporter());
        registry.AddExporter(new PngExporter());
        registry.AddExporter(new SvgExporter());
    }

    /// <summary>
    /// Die Exporter von <paramref name="catalog"/> (Module und angemeldete eingebaute) und die eingebauten, die dort noch
    /// fehlen (z. B. wenn der Start sie nicht angemeldet hat) – eine Kennung nur einmal.
    /// </summary>
    public static IReadOnlyList<ILabelExporter> Available(ModuleCatalog? catalog)
    {
        var list = new List<ILabelExporter>(catalog?.Exporters ?? []);
        foreach (var builtIn in new ILabelExporter[] { new PdfExporter(), new PngExporter(), new SvgExporter() })
            if (!list.Any(e => string.Equals(e.Id, builtIn.Id, StringComparison.OrdinalIgnoreCase))) list.Add(builtIn);
        return list;
    }

    /// <summary>Der Exporter mit dieser Kennung (z. B. „pdf“) oder für diese Endung bzw. Datei; null = keiner.</summary>
    public static ILabelExporter? Find(ModuleCatalog? catalog, string idOrPath)
    {
        ArgumentNullException.ThrowIfNull(idOrPath);
        var available = Available(catalog);
        string text = idOrPath.Trim();
        var byId = available.FirstOrDefault(e => string.Equals(e.Id, text.TrimStart('.'), StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;
        string extension = text.StartsWith('.') && !text.Contains(Path.DirectorySeparatorChar) ? text : Path.GetExtension(text);
        return extension.Length == 0 ? null : available.FirstOrDefault(e => e.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Ist <paramref name="path"/> eine Etikettendatei, in die nie ein Export geschrieben werden darf? Wie
    /// <see cref="PrintToFile.IsLabelTarget"/>, aber eine Endung, die ein Exporter selbst schreibt, ist erlaubt: Der Import
    /// von Bildern liest <c>.png</c>, trotzdem ist ein Bild ein normales Ziel für den Export. <c>.plakette</c> nie.
    /// </summary>
    /// <param name="path">Ziel (auch relativ).</param>
    /// <param name="catalog">Die geladenen Module; null = <see cref="PlaketteModules.Current"/>.</param>
    public static bool IsLabelTarget(string path, ModuleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (LabelFile.IsLabelPath(path)) return true;
        catalog ??= PlaketteModules.Current;
        return PrintToFile.IsLabelTarget(path, catalog) && Find(catalog, path) is null;
    }

    /// <summary>
    /// Die Werte des Etiketts <paramref name="labelIndex"/> ohne Eingaben: Standardwerte der Eingaben, Startwerte der
    /// Zähler, die aktuelle Zeit – wie die Vorschau, ohne Datenbanken.
    /// </summary>
    public static ResolvedLabel PreviewData(LabelDocument document, int labelIndex, IClock? clock = null)
    {
        var view = View(document, labelIndex, null);
        var context = DataJob.PreviewContext(view, new DataJobOptions());
        return new LabelDataEngine(view, new Dictionary<string, string>(), new Dictionary<string, long>(), clock ?? SystemClock.Instance, context).Resolve(0);
    }

    /// <summary>Die Etiketten eines Exports: <see cref="ExportOptions.Labels"/> oder das eine aus Index und Werten.</summary>
    /// <exception cref="LabelExportException">Keine oder zu viele Etiketten, Index außerhalb.</exception>
    public static IReadOnlyList<ExportLabel> Targets(LabelDocument document, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var list = options.Labels ?? [new ExportLabel(options.LabelIndex, options.Data ?? PreviewData(document, options.LabelIndex))];
        if (list.Count == 0) throw new LabelExportException(ExportStrings.Export_NoLabels);
        if (list.Count > MaxLabels) throw new LabelExportException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_TooManyLabels, list.Count, MaxLabels));
        foreach (var target in list) CheckIndex(document, target.LabelIndex);
        return list;
    }

    /// <summary>
    /// Das Etikett <paramref name="labelIndex"/> als eigenes Dokument (geteilte eingebettete Dateien, gleicher Ordner für
    /// relative Bildpfade); mit <paramref name="dpi"/> eine Kopie in dieser Auflösung.
    /// </summary>
    /// <exception cref="LabelExportException">Index außerhalb oder nicht unterstützte Auflösung.</exception>
    public static LabelDocument View(LabelDocument document, int labelIndex, int? dpi)
    {
        ArgumentNullException.ThrowIfNull(document);
        CheckIndex(document, labelIndex);
        var label = document.Labels[labelIndex];
        if (dpi is { } wanted && wanted != label.Setup.Dpi)
        {
            if (!Units.SupportedDpi.Contains(wanted))
                throw new LabelExportException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_DpiInvalid, wanted, string.Join(", ", Units.SupportedDpi)));
            // Tiefe Kopie über das Dateiformat; das Modell ist in mm, die Kopie rundet in der neuen Auflösung
            label = JsonSerializer.Deserialize<LabelDefinition>(JsonSerializer.SerializeToUtf8Bytes(label, LabelFile.JsonOptions), LabelFile.JsonOptions)!;
            label.Setup.Dpi = wanted;
        }
        if (labelIndex == 0 && ReferenceEquals(label, document.Labels[0])) return document;
        var view = new LabelDocument { Labels = [label], Assets = document.Assets, Forms = document.Forms, SolutionVariables = document.SolutionVariables };
        LabelImages.SetBaseDirectory(view, LabelImages.BaseDirectory(document));
        return view;
    }

    private static void CheckIndex(LabelDocument document, int labelIndex)
    {
        if (labelIndex < 0 || labelIndex >= document.Labels.Count)
            throw new LabelExportException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_LabelIndexInvalid, labelIndex + 1, document.Labels.Count));
    }

    /// <summary>Breite und Höhe des Etiketts in Druckerpunkten.</summary>
    internal static (int Width, int Height) DotSize(LabelDocument view) =>
        (Math.Max(1, LabelLayout.Dots(view.Setup.WidthMm, view.Setup.Dpi)), Math.Max(1, LabelLayout.Dots(view.Setup.HeightMm, view.Setup.Dpi)));

    /// <summary>
    /// Ordnet das Etikett für den Druck an und prüft jedes Objekt; Fehler (Inhalt, „noch nicht dargestellt“ …) brechen
    /// mit allen Meldungen ab. Der Aufrufer gibt das Ergebnis frei.
    /// </summary>
    /// <exception cref="LabelExportException">Mindestens ein Objekt hat einen Fehler.</exception>
    internal static LabelArrangement Arrange(LabelDocument view, ResolvedLabel data)
    {
        var arrangement = LabelArrangement.Arrange(view, data, RenderTarget.Print);
        var errors = arrangement.Items.Where(p => p.Error is not null)
            .Select(p => string.Format(CultureInfo.CurrentCulture, Strings.Data_Item_ContentError, Plakette.Core.Model.ItemKinds.MessageName(p.Item), p.Error))
            .Distinct(StringComparer.Ordinal).ToList();
        // Ein mitgedrucktes Hintergrundbild mit Fehler fehlte sonst still
        if (BackgroundDrawing.Check(view, printedOnly: true) is { } background) errors.Insert(0, background);
        if (errors.Count == 0) return arrangement;
        arrangement.Dispose();
        throw new LabelExportException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_ItemErrors, string.Join(Environment.NewLine, errors)));
    }

    /// <summary>
    /// Zeichnet das Etikett in (0, 0, Breite, Höhe) in Druckerpunkten auf <paramref name="canvas"/>: weiß, Hintergrund
    /// des Etiketts, Objekte in Zeichenreihenfolge (schwarz, Invertieren wie <c>^FR</c>).
    /// <paramref name="special"/> darf ein Objekt selbst zeichnen (true = erledigt).
    /// </summary>
    internal static void Draw(SKCanvas canvas, LabelDocument view, LabelArrangement arrangement, Func<PlacedItem, int, bool>? special = null)
    {
        var (width, height) = DotSize(view);
        using (var white = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill })
            canvas.DrawRect(0, 0, width, height, white);
        BackgroundDrawing.Draw(canvas, view, RenderTarget.Print, false);
        for (int i = 0; i < arrangement.Items.Count; i++)
        {
            var placed = arrangement.Items[i];
            if (special is not null && special(placed, i)) continue;
            LabelRenderer.DrawItem(canvas, placed, false);
        }
    }

    /// <summary>Das 1-Bit-Druckraster des Etiketts (1 Pixel = 1 Druckerpunkt, schwarz/weiß wie gedruckt). Der Aufrufer gibt das Bild frei.</summary>
    /// <exception cref="LabelExportException">Ein Objekt hat einen Fehler, oder das Bild wäre zu groß.</exception>
    public static SKBitmap PrintRaster(LabelDocument view, ResolvedLabel data)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(data);
        // Erst prüfen: der Renderer übergeht Objekte mit Fehler
        using (Arrange(view, data)) { }
        try
        {
            return LabelRenderer.Render(view, data, new RenderOptions { Scale = 1, MonochromeThreshold = PrintThreshold, Target = RenderTarget.Print });
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InsufficientMemoryException or InvalidOperationException)
        {
            throw new LabelExportException(ex.Message, ex);
        }
    }

    /// <summary>Titel für Dokumentinfo und Proof: Einstellung, sonst Name bzw. Beschreibung des Etiketts.</summary>
    internal static string TitleOf(LabelDocument view, ExportSettings settings) =>
        settings.Title ?? (view.PrimaryLabel.Name is { Length: > 0 } name ? name : view.PrimaryLabel.Description);

    /// <summary>
    /// Schreibt den Export nach <paramref name="path"/>: Exporter mit Seiten in eine Datei, die übrigen bei mehreren
    /// Etiketten je Etikett eine Datei <c>Name-0001.png</c>, <c>Name-0002.png</c> … Jede Datei entsteht atomar (erst
    /// vollständig, dann umbenannt); ein Fehler hinterlässt keine halbe Datei.
    /// </summary>
    /// <exception cref="LabelExportException">Der Export scheitert (übersetzte Meldung).</exception>
    /// <exception cref="IOException">Die Datei lässt sich nicht schreiben.</exception>
    public static ExportFilesResult WriteFiles(ILabelExporter exporter, LabelDocument document, string path, ExportOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exporter);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        var targets = Targets(document, options);
        var warnings = new List<string>();
        var paths = new List<string>();
        if (exporter is IMultiLabelExporter || targets.Count == 1)
        {
            var result = WriteOne(exporter, document, path, CopyWith(options, targets), cancellationToken);
            warnings.AddRange(result.Warnings);
            paths.Add(path);
            return new ExportFilesResult(paths, warnings.Distinct(StringComparer.Ordinal).ToList());
        }
        string digits = new('0', Math.Max(4, targets.Count.ToString(CultureInfo.InvariantCulture).Length));
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(path), extension = Path.GetExtension(path);
        for (int i = 0; i < targets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = Path.Combine(folder, stem + "-" + (i + 1).ToString(digits, CultureInfo.InvariantCulture) + extension);
            var result = WriteOne(exporter, document, file, CopyWith(options, [targets[i]]), cancellationToken);
            warnings.AddRange(result.Warnings);
            paths.Add(file);
        }
        return new ExportFilesResult(paths, warnings.Distinct(StringComparer.Ordinal).ToList());
    }

    private static ExportOptions CopyWith(ExportOptions options, IReadOnlyList<ExportLabel> labels) => new()
    {
        LabelIndex = options.LabelIndex,
        Data = options.Data,
        Dpi = options.Dpi,
        Settings = options.Settings,
        Labels = labels,
    };

    private static ExportResult WriteOne(ILabelExporter exporter, LabelDocument document, string path, ExportOptions options, CancellationToken ct)
    {
        string full = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(full) ?? ".";
        if (!Directory.Exists(folder)) throw new IOException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_FolderMissing, folder));
        // Nie in ein Etikett schreiben (wie ein Datei-Drucker)
        if (LabelFile.IsLabelPath(full)) throw new IOException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_IsLabelFile, full));
        Library.ServerFiles.RefuseWrite(full);
        string temp = Path.Combine(folder, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            ExportResult result;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                result = exporter.Export(document, stream, options, ct);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite: true);
            return result;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_WriteFailed, full, ex.Message), ex);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"Plakette: Zwischendatei des Exports bleibt liegen: {ex.GetType().Name}");
            }
        }
    }

    /// <summary>Ein Strom, der mitzählt, wie viele Bytes geschrieben wurden, und den Zielstrom nicht schließt.</summary>
    internal sealed class CountingStream(Stream inner) : Stream
    {
        /// <summary>Geschriebene Bytes.</summary>
        public long Count { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Count;
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            Count += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            Count += buffer.Length;
        }
    }
}
