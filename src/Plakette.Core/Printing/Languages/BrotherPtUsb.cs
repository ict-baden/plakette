// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Resources;

namespace Plakette.Core.Printing.Languages;

/// <summary>Was der Drucker auf „Drucker abfragen“ über USB gemeldet hat (Spezifikation 0.3 §7 C17 Nr. 3).</summary>
/// <param name="Port">Anschluss der Warteschlange (z. B. „USB001“).</param>
/// <param name="Device">Das Gerät am Anschluss.</param>
/// <param name="Status">Die Antwort auf <c>ESC i S</c>.</param>
public sealed record BrotherPtUsbReport(string Port, UsbPrinterDevice Device, BrotherPtStatus Status)
{
    /// <summary>Gibt es Befunde (Fehler, kein oder unpassendes Band)?</summary>
    public bool HasProblems => Status.Problems.Count > 0;

    /// <summary>Breite des eingelegten Bandes laut Bandtabelle in mm (z. B. 12); null = kein bzw. unbekanntes Band.</summary>
    public double? TapeMm => Status.Tape?.NominalMm;

    /// <summary>Die Antwort als Text für die Druckerkarte: Weg, Band, Farben und Zustand.</summary>
    public string Text
    {
        get
        {
            var lines = new List<string>
            {
                string.Format(CultureInfo.CurrentCulture, PtRasterStrings.PtRaster_Usb_Report_Device, Port, Device.Description ?? BrotherPtUsb.ModelName),
            };
            if (Status.MediaWidthMm > 0)
                lines.Add(string.Format(CultureInfo.CurrentCulture, PtRasterStrings.PtRaster_Usb_Report_Tape, Status.TapeName, Status.MediaTypeName,
                    Status.TapeColorName, Status.TextColorName));
            var problems = Status.Problems;
            lines.Add(problems.Count == 0 ? PtRasterStrings.PtRaster_Usb_Report_Ready : string.Join(", ", problems));
            return string.Join(Environment.NewLine, lines);
        }
    }
}

/// <summary>
/// Spezifikation 0.3 §7 C17: Brother P-touch direkt über USB, am Druckdienst des Systems vorbei. Ein Drucker mit Sprache
/// Brother P-touch-Raster an einer Warteschlange auf einem USB-Anschluss („USB001“ …) bekommt seine Aufträge standardmäßig
/// direkt (<see cref="PrinterDefinition.DirectUsb"/>, Schalter auf der Druckerkarte); ist das Gerät nicht erreichbar,
/// meldet Plakette das – es gibt keinen stillen Rückfall auf die Warteschlange.
/// </summary>
/// <remarks>
/// <para>Ablauf nach Brother, „Software Developer's Manual – Raster Command Reference PT-E550W/P750W/P710BT“, Version 1.02
/// („Handbuch“), §1 „Printing Using Raster Commands“ und §5.1 „Concurrent printing normal flow for USB connection“: Gerät
/// öffnen, Status abfragen (<c>ESC i S</c>, 32 Bytes, <see cref="BrotherPtStatus"/>), nur ohne Fehler und mit passendem Band
/// senden, dann je Seite die Meldung „Printing completed“ abwarten, bevor die nächste Seite geht („No command can be sent to
/// the printer after the print data is transmitted and until the completion of printing is confirmed“), am Ende schließen.
/// Ein Fehler während des Drucks („Error occurred“) beendet den Auftrag; laut §5.2 verwirft der Drucker dann alle
/// empfangenen Daten.</para>
/// <para>Bekannt sind nur Geräte von Brother (Hersteller-Kennung <c>04F9h</c>) mit der Produkt-Kennung des PT-P710BT
/// (<c>20AFh</c>, Handbuch Anhang A „USB Specifications“). PT-E550W und PT-P750W haben laut §3 kein <c>ESC i S</c> und kein
/// Profil in Plakette.</para>
/// </remarks>
public static class BrotherPtUsb
{
    /// <summary>Hersteller-Kennung von Brother am USB (Handbuch Anhang A: „Vendor ID 0x04F9“).</summary>
    public const int VendorId = 0x04F9;

    /// <summary>Produkt-Kennung des PT-P710BT am USB (Handbuch Anhang A: „PT-P710BT : 0x20af“).</summary>
    public const int ProductIdP710bt = 0x20AF;

    /// <summary>Modellname für Meldungen, wenn das Gerät selbst keinen nennt.</summary>
    internal const string ModelName = "PT-P710BT";

    /// <summary>Wie lange der direkte Weg auf Antworten und Daten wartet.</summary>
    /// <param name="Status">Antwort auf die Statusabfrage.</param>
    /// <param name="Write">Annahme eines Blocks der Druckdaten.</param>
    /// <param name="Page">Meldung „Printing completed“ nach einer Seite.</param>
    internal sealed record Timeouts(TimeSpan Status, TimeSpan Write, TimeSpan Page)
    {
        /// <summary>Statusantwort 3 s, Block 10 s, Seite 60 s (ein 400 mm langes Etikett braucht laut Datenblatt rund 20 s).</summary>
        public static Timeouts Default { get; } = new(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60));
    }

    /// <summary>Ziel des direkten Wegs: der Zugang der Plattform und der USB-Anschluss der Warteschlange.</summary>
    /// <param name="Access">Direkter USB-Zugang der Plattform.</param>
    /// <param name="Port">Anschluss, z. B. „USB001“.</param>
    internal sealed record Target(IUsbPrinterAccess Access, string Port);

    /// <summary>Größe der Blöcke beim Schreiben; zwischen zwei Blöcken wird Abbruch und Zeitlimit geprüft.</summary>
    private const int BlockSize = 16 * 1024;

    /// <summary>Pause, wenn der Drucker gerade nichts zu lesen hat.</summary>
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Ist der direkte Weg für <paramref name="printer"/> eingeschaltet (Warteschlange, Sprache Brother P-touch-Raster,
    /// Schalter nicht aus)? Ob die Warteschlange an einem USB-Anschluss hängt, weiß erst die Plattform (<see cref="Find"/>).
    /// </summary>
    public static bool Enabled(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return printer.Kind == PrinterKind.System && printer.Language == PrinterLanguage.BrotherPt && printer.DirectUsb != false;
    }

    /// <summary>
    /// Spezifikation 0.3 §7 C17 Nr. 2: Geht ein Auftrag in <paramref name="language"/> (null = Sprache des Druckers) an
    /// <paramref name="printer"/> direkt über USB? Ja bei einer Warteschlange, deren Drucker Brother P-touch-Raster spricht
    /// (Daten in dieser Sprache), eingeschaltetem
    /// Schalter, einer Plattform mit direktem USB-Zugang und einem USB-Anschluss der Warteschlange; sonst null (Warteschlange
    /// wie bisher – z. B. Bluetooth über einen COM-Anschluss).
    /// </summary>
    internal static Target? Find(PrinterDefinition printer, PrinterLanguage? language, IPlatform platform)
    {
        // Nur ein Drucker, der selbst Brother P-touch-Raster spricht (wie auf der Karte), und nur Daten in dieser Sprache
        if (!Enabled(printer) || string.IsNullOrWhiteSpace(printer.Address)) return null;
        if (language is { } data && data != PrinterLanguage.BrotherPt) return null;
        if (platform.Printers is not IUsbPrinterAccess access) return null;
        return UsbPort(QueuePort(access, printer.Address)) is { } port ? new Target(access, port) : null;
    }

    /// <summary>
    /// Der erste USB-Anschluss in der Anschlussangabe einer Warteschlange („USB001“, auch aus „USB001,USB002“); null = keiner.
    /// </summary>
    public static string? UsbPort(string? ports)
    {
        foreach (var part in (ports ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var port = part.TrimEnd(':');
            if (port.Length > 3 && port.StartsWith("USB", StringComparison.OrdinalIgnoreCase) && port[3..].All(char.IsAsciiDigit))
                return port.ToUpperInvariant();
        }
        return null;
    }

    /// <summary>Ist <paramref name="device"/> ein P-touch, den Plakette kennt (Brother, PT-P710BT)?</summary>
    public static bool IsKnown(UsbPrinterDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.VendorId == VendorId && device.ProductId == ProductIdP710bt;
    }

    /// <summary>
    /// Spezifikation 0.3 §7 C17 Nr. 1–3: sendet einen fertigen Auftrag direkt an das Gerät. Vorher Status: Fehler, kein Band oder
    /// ein Band anderer Breite als im Auftrag (<c>ESC i z</c> n3) – dann geht nichts an den Drucker und die Meldung nennt
    /// den Grund (beide Breiten). Danach je Seite die Meldung „Printing completed“.
    /// </summary>
    /// <returns>
    /// Der Zustand nach dem Druck: bereit; Fehler während des Drucks (gesendet, aber nicht gedruckt – <see cref="PrintGate.WithStatus"/>);
    /// <see cref="PrinterStatus.NoAnswer"/>, wenn die Meldung nicht rechtzeitig kam (gesendet, nicht bestätigt).
    /// </returns>
    /// <exception cref="IOException">Gerät nicht gefunden, unbekannt, belegt, keine Antwort, Fehler, falsches Band, Schreiben gescheitert (übersetzt).</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="ct"/> wurde abgebrochen: keine weitere Seite; eine mitten im Schreiben abgebrochene Seite verwirft der
    /// Drucker (Invalidate und Initialize), ganz gesendete Seiten druckt er.
    /// </exception>
    internal static Task<PrinterStatus> SendAsync(Target target, PrinterDefinition printer, byte[] data, CancellationToken ct) =>
        SendAsync(target, printer, data, Timeouts.Default, ct);

    /// <summary>Wie <see cref="SendAsync(Target, PrinterDefinition, byte[], CancellationToken)"/> mit eigenen Zeitlimits (Tests).</summary>
    internal static async Task<PrinterStatus> SendAsync(Target target, PrinterDefinition printer, byte[] data, Timeouts timeouts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(data);
        string name = NameOf(printer);
        var (device, connection) = Open(target, name);
        using (connection)
        {
            var reader = new StatusReader(connection);
            var before = await QueryAsync(connection, reader, name, timeouts, ct).ConfigureAwait(false);
            if (before.Problems is { Count: > 0 } problems)
                throw new IOException(Format(PtRasterStrings.PtRaster_Usb_PrinterError, name, string.Join(", ", problems)));
            var job = JobScan.Scan(data);
            if (job.WidthCode is { } needed && needed != before.MediaWidthMm)
                throw new IOException(Format(PtRasterStrings.PtRaster_Usb_WrongTape, name, before.TapeName, TapeName(needed)));
            Trace.TraceInformation($"Plakette: P-touch „{name}“ direkt über {target.Port} ({device.Description}), {job.Pages.Count} Seite(n), {data.Length} Bytes.");

            BrotherPtStatus? last = before;
            bool sending = false;
            try
            {
                foreach (var page in job.Pages)
                {
                    sending = true;
                    await WriteAsync(connection, data.AsMemory(page.Start, page.Length), name, timeouts, ct).ConfigureAwait(false);
                    sending = false;
                    var (done, status) = await WaitForPageAsync(reader, timeouts, ct).ConfigureAwait(false);
                    if (status is not null) last = status;
                    // Fehler während des Drucks: der Drucker verwirft alle Daten (§5.2) – keine weitere Seite
                    if (!done && status is not null) return status.ToPrinterStatus();
                    // Keine Meldung in der Zeit: weiter wie eine Warteschlange, das Ergebnis bleibt „nicht bestätigt“
                    if (!done) last = null;
                }
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                if (sending) await ResetAsync(connection, timeouts).ConfigureAwait(false);
                // Fertige Seiten sind gedruckt, die laufende vielleicht auch
                throw new SendCanceledException(ex, ct);
            }
            catch (IOException ex) when (ex is not TransportException)
            {
                throw new TransportException(ex.Message, SendState.Unclear, ex);
            }
            return last is null ? PrinterStatus.NoAnswer : last.ToPrinterStatus();
        }
    }

    /// <summary>
    /// Spezifikation 0.3 §7 C17 Nr. 3: „Drucker abfragen“ auf der Druckerkarte – fragt den Status über USB ab (nichts wird
    /// gedruckt). Der direkte Weg muss eingeschaltet sein und die Warteschlange an einem USB-Anschluss hängen.
    /// </summary>
    /// <exception cref="IOException">Direkter Weg aus bzw. nicht möglich, Gerät nicht gefunden, belegt oder keine Antwort (übersetzt).</exception>
    public static Task<BrotherPtUsbReport> QueryAsync(PrinterDefinition printer, IPlatform platform, CancellationToken ct) =>
        QueryAsync(printer, platform, Timeouts.Default, ct);

    /// <summary>Wie <see cref="QueryAsync(PrinterDefinition, IPlatform, CancellationToken)"/> mit eigenen Zeitlimits (Tests).</summary>
    internal static async Task<BrotherPtUsbReport> QueryAsync(PrinterDefinition printer, IPlatform platform, Timeouts timeouts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(platform);
        string name = NameOf(printer);
        if (!Enabled(printer)) throw new IOException(Format(PtRasterStrings.PtRaster_Usb_DirectOff, name));
        if (platform.Printers is not IUsbPrinterAccess access) throw new IOException(Format(PtRasterStrings.PtRaster_Usb_NotAvailable, name));
        string? ports = QueuePort(access, printer.Address);
        if (UsbPort(ports) is not { } port) throw new IOException(Format(PtRasterStrings.PtRaster_Usb_NotUsbPort, name, ports ?? "–"));
        var target = new Target(access, port);
        var (device, connection) = Open(target, name);
        using (connection)
        {
            var status = await QueryAsync(connection, new StatusReader(connection), name, timeouts, ct).ConfigureAwait(false);
            return new BrotherPtUsbReport(port, device, status);
        }
    }

    // ================= Innen =================

    private static string? QueuePort(IUsbPrinterAccess access, string queue)
    {
        try
        {
            return access.QueuePort(queue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Plakette: Anschluss der Warteschlange „{queue}“ nicht lesbar: {ex.Message}");
            return null;
        }
    }

    /// <summary>Sucht das Gerät am Anschluss und öffnet es; nur ein bekannter P-touch wird geöffnet.</summary>
    private static (UsbPrinterDevice Device, IUsbPrinterConnection Connection) Open(Target target, string name)
    {
        var device = target.Access.ListUsbPrinters().FirstOrDefault(d => string.Equals(UsbPort(d.Port), target.Port, StringComparison.Ordinal))
            ?? throw new IOException(Format(PtRasterStrings.PtRaster_Usb_NotFound, name, target.Port));
        if (!IsKnown(device))
            throw new IOException(Format(PtRasterStrings.PtRaster_Usb_UnknownDevice, name, target.Port,
                device.VendorId.ToString("X4", CultureInfo.InvariantCulture), device.ProductId.ToString("X4", CultureInfo.InvariantCulture)));
        try
        {
            return (device, target.Access.OpenUsbPrinter(device));
        }
        catch (IOException ex)
        {
            throw new IOException(Format(PtRasterStrings.PtRaster_Usb_Busy, name, target.Port, ex.Message), ex);
        }
    }

    /// <summary>Statusabfrage (Handbuch §4 „ESC i S“): die erste Antwort mit Statusart „Reply“; andere Meldungen werden übersprungen.</summary>
    private static async Task<BrotherPtStatus> QueryAsync(IUsbPrinterConnection connection, StatusReader reader, string name, Timeouts timeouts, CancellationToken ct)
    {
        await WriteAsync(connection, BrotherPtStatus.Request(), name, timeouts, ct).ConfigureAwait(false);
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeouts.Status)
        {
            var status = await reader.NextAsync(timeouts.Status - deadline.Elapsed, ct).ConfigureAwait(false);
            if (status is null) break;
            if (status.StatusType == BrotherPtStatusType.Reply) return status;
        }
        if (reader.Garbage.Count > 0)
            throw new IOException(Format(PtRasterStrings.PtRaster_Usb_Unreadable, name, Convert.ToHexString([.. reader.Garbage.Take(BrotherPtStatus.Length)])));
        throw new IOException(Format(PtRasterStrings.PtRaster_Usb_NoAnswer, name));
    }

    /// <summary>
    /// Wartet nach einer Seite auf „Printing completed“ (§5.1); Phasenwechsel und Benachrichtigungen werden übersprungen.
    /// Ergebnis: (true, Meldung) fertig; (false, Meldung) Fehler bzw. ausgeschaltet; (false, null) keine Meldung in der Zeit.
    /// </summary>
    private static async Task<(bool Done, BrotherPtStatus? Status)> WaitForPageAsync(StatusReader reader, Timeouts timeouts, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeouts.Page)
        {
            var status = await reader.NextAsync(timeouts.Page - deadline.Elapsed, ct).ConfigureAwait(false);
            if (status is null) break;
            switch (status.StatusType)
            {
                case BrotherPtStatusType.PrintingCompleted:
                    return (true, status);
                case BrotherPtStatusType.ErrorOccurred:
                case BrotherPtStatusType.TurnedOff:
                    return (false, status);
            }
        }
        Trace.TraceWarning("Plakette: P-touch meldet „Printing completed“ nicht in der Zeit – gesendet, nicht bestätigt.");
        return (false, null);
    }

    /// <summary>Schreibt in Blöcken, jeder mit Zeitlimit.</summary>
    private static async Task WriteAsync(IUsbPrinterConnection connection, ReadOnlyMemory<byte> data, string name, Timeouts timeouts, CancellationToken ct)
    {
        for (int offset = 0; offset < data.Length; offset += BlockSize)
        {
            ct.ThrowIfCancellationRequested();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeouts.Write);
            try
            {
                await connection.WriteAsync(data.Slice(offset, Math.Min(BlockSize, data.Length - offset)), limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException(Format(PtRasterStrings.PtRaster_Usb_WriteTimeout, name, (int)timeouts.Write.TotalSeconds));
            }
            catch (IOException ex)
            {
                throw new IOException(Format(PtRasterStrings.PtRaster_Usb_WriteFailed, name, ex.Message), ex);
            }
        }
    }

    /// <summary>Nach einem Abbruch mitten im Senden: Invalidate und Initialize, damit der Drucker den halben Auftrag verwirft.</summary>
    private static async Task ResetAsync(IUsbPrinterConnection connection, Timeouts timeouts)
    {
        try
        {
            using var limit = new CancellationTokenSource(timeouts.Write);
            await connection.WriteAsync(BrotherPtStatus.Reset(), limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Trace.TraceWarning($"Plakette: P-touch nach dem Abbruch nicht zurückgesetzt: {ex.Message}");
        }
    }

    private static string TapeName(int widthCode) =>
        BrotherPtMedia.All.FirstOrDefault(t => t.WidthCode == widthCode)?.DisplayName
        ?? string.Format(CultureInfo.CurrentCulture, PtRasterStrings.PtRaster_Tape, widthCode.ToString(CultureInfo.CurrentCulture));

    private static string NameOf(PrinterDefinition printer) => string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>Liest Statusmeldungen aus dem Datenstrom des Druckers (je 32 Bytes, ab dem Kopf 80h 20h „B“ „0“).</summary>
    private sealed class StatusReader(IUsbPrinterConnection connection)
    {
        private readonly List<byte> _buffer = [];
        private readonly byte[] _chunk = new byte[512];

        /// <summary>Bytes, die zu keiner Statusmeldung gehörten (für die Meldung „unlesbar“).</summary>
        public List<byte> Garbage { get; } = [];

        /// <summary>Die nächste Statusmeldung; null, wenn in <paramref name="timeout"/> keine vollständige kam.</summary>
        public async Task<BrotherPtStatus?> NextAsync(TimeSpan timeout, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (Take() is { } status) return status;
                var left = timeout - clock.Elapsed;
                if (left <= TimeSpan.Zero) return null;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(left);
                int read;
                try
                {
                    read = await connection.ReadAsync(_chunk, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return null;
                }
                if (read > 0) _buffer.AddRange(_chunk.AsSpan(0, read));
                else await Task.Delay(left < PollDelay ? left : PollDelay, ct).ConfigureAwait(false);
            }
        }

        private BrotherPtStatus? Take()
        {
            // Bis zum nächsten Kopf alles verwerfen (z. B. Reste einer früheren Meldung)
            while (_buffer.Count >= 4 && !BrotherPtStatus.IsHeader(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer)))
            {
                Garbage.Add(_buffer[0]);
                _buffer.RemoveAt(0);
            }
            if (_buffer.Count < BrotherPtStatus.Length) return null;
            var status = BrotherPtStatus.TryParse(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer)[..BrotherPtStatus.Length]);
            _buffer.RemoveRange(0, BrotherPtStatus.Length);
            return status;
        }
    }

    /// <summary>
    /// Zerlegt einen Auftrag in Seiten (bis einschließlich <c>0Ch</c> bzw. <c>1Ah</c>, Handbuch §2.1 (4)) und liest die
    /// Bandbreite aus dem ersten <c>ESC i z</c> (n3, §4). Befehlslängen nach §3/§4: <c>ESC @</c> 2, <c>ESC i S</c> 3,
    /// <c>ESC i a/!/M/K/A</c> 4, <c>ESC i d</c> 5, <c>ESC i z</c> 13, <c>M</c> 2, <c>G n1 n2</c> 3 + n1 + 256·n2, <c>Z</c>,
    /// <c>00h</c>, <c>0Ch</c>, <c>1Ah</c> je 1. Ein unbekannter Befehl beendet das Zerlegen: dann geht alles Übrige als eine Seite.
    /// </summary>
    internal static class JobScan
    {
        /// <summary>Ein Abschnitt der Daten, der mit einem Druckbefehl endet.</summary>
        public readonly record struct Page(int Start, int Length);

        /// <summary>Die Seiten und die Bandbreite (n3 des ersten <c>ESC i z</c>; null = keins).</summary>
        public sealed record Result(IReadOnlyList<Page> Pages, int? WidthCode);

        /// <summary>Zerlegt <paramref name="data"/>.</summary>
        public static Result Scan(byte[] data)
        {
            var pages = new List<Page>();
            int? width = null;
            int start = 0, i = 0;
            while (i < data.Length)
            {
                int length = CommandLength(data, i);
                if (length <= 0 || i + length > data.Length) break;
                if (data[i] == 0x1B && length == 13 && width is null) width = data[i + 5];
                i += length;
                if (data[i - 1] is 0x0C or 0x1A && length == 1)
                {
                    pages.Add(new Page(start, i - start));
                    start = i;
                }
            }
            if (start < data.Length) pages.Add(new Page(start, data.Length - start));
            return new Result(pages, width);
        }

        /// <summary>Länge des Befehls an <paramref name="at"/>; 0 = unbekannt.</summary>
        private static int CommandLength(byte[] data, int at)
        {
            byte b = data[at];
            switch (b)
            {
                case 0x00 or 0x0C or 0x1A or (byte)'Z':
                    return 1;
                case (byte)'M':
                    return 2;
                case (byte)'G':
                    return at + 2 < data.Length ? 3 + data[at + 1] + 256 * data[at + 2] : 0;
                case 0x1B when at + 1 < data.Length && data[at + 1] == (byte)'@':
                    return 2;
                case 0x1B when at + 2 < data.Length && data[at + 1] == (byte)'i':
                    return data[at + 2] switch
                    {
                        (byte)'S' => 3,
                        (byte)'a' or (byte)'!' or (byte)'M' or (byte)'K' or (byte)'A' => 4,
                        (byte)'d' => 5,
                        (byte)'z' => 13,
                        _ => 0,
                    };
                default:
                    return 0;
            }
        }
    }
}
