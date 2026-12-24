// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Platform.Windows;

[assembly: PlakettePlatform(typeof(WindowsPlatform))]

namespace Plakette.Platform.Windows;

/// <summary>Plakette unter Windows.</summary>
public sealed partial class WindowsPlatform : IPlatform, IPathResolver
{
    /// <inheritdoc/>
    public string Name => "Windows";

    /// <inheritdoc/>
    public IPrinterProvider Printers { get; } = new WindowsPrinters();

    /// <inheritdoc/>
    /// <remarks>QueryDosDeviceW auf „X:“; zeigt bei subst bzw. Netzlaufwerken auf „\??\UNC\…“ bzw. „\Device\LanmanRedirector\…“.</remarks>
    public unsafe string? DriveTarget(char letter)
    {
        if (!char.IsAsciiLetter(letter)) return null;
        var buffer = new char[1024];
        fixed (char* p = buffer)
        {
            uint length = QueryDosDevice(char.ToUpperInvariant(letter) + ":", p, (uint)buffer.Length);
            if (length == 0) return null;
            int end = Array.IndexOf(buffer, '\0');
            return new string(buffer, 0, end < 0 ? (int)length : end);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint QueryDosDevice(string deviceName, char* targetPath, uint max);
}

/// <summary>
/// Warteschlangen unter Windows: Druckerliste über EnumPrintersW (Ebene 2, lokal und Verbindungen), Standard über
/// GetDefaultPrinterW, Rohdruck über OpenPrinterW/StartDocPrinterW mit Datentyp RAW (Spezifikation §8).
/// </summary>
public sealed partial class WindowsPrinters : IPrinterProvider
{
    /// <summary>Größe der Stücke für WritePrinter; zwischen zwei Stücken wird der Abbruch geprüft.</summary>
    private const int ChunkSize = 64 * 1024;

    /// <summary>Wie oft EnumPrintersW wiederholt wird, wenn sich die Liste zwischen den Aufrufen vergrößert hat.</summary>
    private const int EnumAttempts = 4;

    private volatile string? _problem;

    // C16a: Zustand des Druckdienstes vor jedem Senden (Tests: eingeschleust, sonst der Dienst-Manager)
    private readonly Func<SpoolerState> _spooler;

    /// <summary>Die Warteschlangen dieses Computers; vor jedem Senden wird der Zustand des Druckdienstes abgefragt.</summary>
    public WindowsPrinters() : this(SpoolerService.Query)
    {
    }

    /// <summary>Mit eigener Abfrage des Druckdienstes (Tests).</summary>
    internal WindowsPrinters(Func<SpoolerState> spooler)
    {
        ArgumentNullException.ThrowIfNull(spooler);
        _spooler = spooler;
    }

    /// <inheritdoc/>
    /// <remarks>Den Spooler gibt es auf jedem Windows; ob er läuft, zeigt <see cref="List"/>.</remarks>
    public bool IsSupported => true;

    /// <inheritdoc/>
    /// <remarks>Das Problem der letzten Abfrage von <see cref="List"/>, sonst null.</remarks>
    public string? UnsupportedReason => _problem;

    /// <inheritdoc/>
    public IReadOnlyList<SystemPrinter> List()
    {
        var (printers, error) = Enumerate();
        if (error != Native.ERROR_SUCCESS)
        {
            // C16a: ein abgestürzter Druckdienst klar benannt statt „RPC-Server nicht verfügbar“
            _problem = SpoolerService.IsServiceDown(error)
                ? SpoolerService.NotRunningMessage()
                : Format(PrinterStrings.Spooler_ListFailed, Marshal.GetPInvokeErrorMessage(error), error);
            Trace.TraceWarning($"Plakette: EnumPrintersW fehlgeschlagen, Fehler {error}");
            return [];
        }
        _problem = null;
        var defaultName = DefaultPrinterName;
        return printers
            .Select(p => p with { IsDefault = string.Equals(p.Name, defaultName, StringComparison.OrdinalIgnoreCase) })
            .ToList();
    }

    /// <inheritdoc/>
    public string? DefaultPrinterName => QueryDefault();

    /// <inheritdoc/>
    /// <remarks>
    /// Spezifikation 0.3 §7 C16a Nr. 2: Läuft der Druckdienst nicht (vermutlich abgestürzt), wird nichts gesendet und die
    /// Meldung sagt, wie man ihn neu startet, ohne dass offene Aufträge erneut gedruckt werden. Stürzt er während des
    /// Sendens ab (RPC-Fehler), kommt dieselbe Meldung statt des rohen Fehlers.
    /// </remarks>
    /// <exception cref="IOException">Druckdienst läuft nicht, Warteschlange fehlt oder ist nicht zugänglich, Auftrag nicht startbar oder Senden gescheitert (mit Fehlercode).</exception>
    public Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
        if (string.IsNullOrWhiteSpace(queueName)) return Task.FromException(new IOException(PrinterStrings.Transport_Queue_Missing));
        // Die Spooler-Aufrufe blockieren (bei Netzwerk-Warteschlangen auch länger) – nicht im Thread des Aufrufers
        return Task.Run(() =>
        {
            SpoolerService.EnsureRunning(_spooler);
            SendRaw(queueName, data, jobName, ct);
        }, ct);
    }

    /// <summary>Sendet die Daten als einen Auftrag mit Datentyp RAW; räumt in jedem Fall auf.</summary>
    private static unsafe void SendRaw(string queueName, byte[] data, string? jobName, CancellationToken ct)
    {
        if (!Native.OpenPrinter(queueName, out var printer, 0))
        {
            int error = Marshal.GetLastPInvokeError();
            throw error switch
            {
                _ when SpoolerService.IsServiceDown(error) => SpoolerService.NotRunning(),
                Native.ERROR_INVALID_PRINTER_NAME => new IOException(Format(PrinterStrings.Spooler_QueueNotFound, queueName, error)),
                Native.ERROR_ACCESS_DENIED => new IOException(Format(PrinterStrings.Spooler_AccessDenied, queueName, error)),
                _ => Win32Error(PrinterStrings.Spooler_OpenFailed, queueName, error),
            };
        }

        // „written“: Der Spooler hat Daten und kann sie schon an den Drucker geben – ein Fehler oder Abbruch danach ist unklar
        bool docStarted = false, written = false, completed = false;
        try
        {
            var title = string.IsNullOrWhiteSpace(jobName) ? null : jobName;
            fixed (char* docName = title)
            fixed (char* datatype = "RAW")
            {
                var info = new Native.DOC_INFO_1W { pDocName = docName, pOutputFile = null, pDatatype = datatype };
                if (Native.StartDocPrinter(printer, 1, &info) == 0)
                    throw Win32Error(PrinterStrings.Spooler_StartFailed, queueName, Marshal.GetLastPInvokeError());
            }
            docStarted = true;
            if (!Native.StartPagePrinter(printer))
                throw Win32Error(PrinterStrings.Spooler_StartFailed, queueName, Marshal.GetLastPInvokeError());

            fixed (byte* bytes = data)
            {
                int offset = 0;
                while (offset < data.Length)
                {
                    SendCanceledException.ThrowIfRequested(written, ct);
                    uint count = (uint)Math.Min(ChunkSize, data.Length - offset);
                    bool ok = Native.WritePrinter(printer, bytes + offset, count, out uint accepted);
                    int error = ok ? Native.ERROR_WRITE_FAULT : Marshal.GetLastPInvokeError();
                    written |= accepted > 0;
                    // Ohne Fortschritt liefe die Schleife ewig
                    if (!ok || accepted == 0) throw Win32Error(PrinterStrings.Spooler_WriteFailed, queueName, error);
                    offset += (int)accepted;
                }
            }
            SendCanceledException.ThrowIfRequested(written, ct);

            if (!Native.EndPagePrinter(printer))
                throw Win32Error(PrinterStrings.Spooler_EndFailed, queueName, Marshal.GetLastPInvokeError());
            if (!Native.EndDocPrinter(printer))
                throw Win32Error(PrinterStrings.Spooler_EndFailed, queueName, Marshal.GetLastPInvokeError());
            completed = true;
        }
        catch (IOException ex) when (written)
        {
            throw new TransportException(ex.Message, SendState.Unclear, ex);
        }
        finally
        {
            // Ein halber Auftrag darf nicht gedruckt werden: begonnenen Auftrag verwerfen
            if (docStarted && !completed && !Native.AbortPrinter(printer))
                Trace.TraceWarning($"Plakette: AbortPrinter fehlgeschlagen, Fehler {Marshal.GetLastPInvokeError()}");
            if (!Native.ClosePrinter(printer))
                Trace.TraceWarning($"Plakette: ClosePrinter fehlgeschlagen, Fehler {Marshal.GetLastPInvokeError()}");
        }
    }

    /// <summary>Alle lokalen Warteschlangen und Verbindungen, sortiert; bei einem Fehler der Win32-Fehlercode.</summary>
    private static unsafe (List<SystemPrinter> Printers, int Error) Enumerate()
    {
        const uint flags = Native.PRINTER_ENUM_LOCAL | Native.PRINTER_ENUM_CONNECTIONS;
        int lastError = Native.ERROR_INSUFFICIENT_BUFFER;
        for (int attempt = 0; attempt < EnumAttempts; attempt++)
        {
            if (Native.EnumPrinters(flags, null, 2, null, 0, out uint needed, out _)) return ([], Native.ERROR_SUCCESS);
            lastError = Marshal.GetLastPInvokeError();
            if (lastError != Native.ERROR_INSUFFICIENT_BUFFER || needed == 0) return ([], lastError);

            var buffer = (byte*)NativeMemory.Alloc(needed);
            try
            {
                if (!Native.EnumPrinters(flags, null, 2, buffer, needed, out _, out uint count))
                {
                    lastError = Marshal.GetLastPInvokeError();
                    // Inzwischen ist ein Drucker dazugekommen: mit der neuen Größe noch einmal
                    if (lastError == Native.ERROR_INSUFFICIENT_BUFFER) continue;
                    return ([], lastError);
                }

                var infos = (Native.PRINTER_INFO_2W*)buffer;
                var printers = new Dictionary<string, SystemPrinter>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < count; i++)
                {
                    var name = Text(infos[i].pPrinterName);
                    if (name is null || printers.ContainsKey(name)) continue;
                    printers[name] = new SystemPrinter(name, false, Text(infos[i].pDriverName) ?? Text(infos[i].pComment));
                }
                return (printers.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), Native.ERROR_SUCCESS);
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }
        return ([], lastError);
    }

    /// <summary>Name des Standarddruckers, null ohne Standard oder bei einem Fehler.</summary>
    private static unsafe string? QueryDefault()
    {
        uint size = 0;
        for (int attempt = 0; attempt < EnumAttempts; attempt++)
        {
            if (size == 0)
            {
                if (Native.GetDefaultPrinter(null, ref size)) return null;
                // ERROR_FILE_NOT_FOUND: kein Standarddrucker eingestellt
                if (Marshal.GetLastPInvokeError() != Native.ERROR_INSUFFICIENT_BUFFER || size == 0) return null;
            }
            var buffer = new char[size];
            fixed (char* chars = buffer)
            {
                uint capacity = size;
                if (Native.GetDefaultPrinter(chars, ref capacity)) return Text(chars);
                if (Marshal.GetLastPInvokeError() != Native.ERROR_INSUFFICIENT_BUFFER) return null;
                size = capacity;
            }
        }
        return null;
    }

    /// <summary>Nullterminierte Zeichenkette, null wenn leer.</summary>
    private static unsafe string? Text(char* chars)
    {
        if (chars is null) return null;
        // Nicht kürzen: der Name muss genau so an OpenPrinterW zurück
        var text = new string(chars);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// IOException mit übersetzter Meldung, Systemtext und Fehlercode ({0} Warteschlange, {1} Text, {2} Code); bei einem
    /// RPC-Fehler des abgestürzten Druckdienstes die Meldung „Druckdienst läuft nicht“ (C16a).
    /// </summary>
    internal static IOException Win32Error(string format, string queueName, int error) =>
        SpoolerService.IsServiceDown(error) ? SpoolerService.NotRunning() : new(Format(format, queueName, Marshal.GetPInvokeErrorMessage(error), error));

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
