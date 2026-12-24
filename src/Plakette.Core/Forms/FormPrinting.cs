// SPDX-License-Identifier: MIT
using System.Net.Sockets;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

/// <summary>
/// Drucken der Formularaktionen über die eingerichteten Drucker auf dem gemeinsamen Druckweg (<see cref="PrintGate"/>).
/// Statusabfragen nur über das Netzwerk.
/// </summary>
public sealed class FormPrinting : IFormPrinting
{
    private readonly Func<IPlatform> _platform;

    /// <summary>Mit den Druckern, dem Standarddrucker und der Plattform der System-Warteschlangen.</summary>
    public FormPrinting(IReadOnlyList<PrinterDefinition> printers, PrinterDefinition? defaultPrinter, Func<IPlatform> platform)
    {
        ArgumentNullException.ThrowIfNull(printers);
        ArgumentNullException.ThrowIfNull(platform);
        Printers = printers;
        DefaultPrinter = defaultPrinter;
        _platform = platform;
    }

    /// <inheritdoc/>
    public IReadOnlyList<PrinterDefinition> Printers { get; }

    /// <inheritdoc/>
    public PrinterDefinition? DefaultPrinter { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// SEC-010: über den gemeinsamen Druckweg (<see cref="PrintGate.DeliverAsync"/>): Funktionsschalter des Druckwegs,
    /// Druckersperren, Gruppen, TLS mit gepinntem Zertifikat, seriell. Nur-lesen, Freigabesperre und Protokoll prüft die
    /// Laufzeit vorher (<c>FormRun.OutputAsync</c>).
    /// </remarks>
    public Task SendAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct) => SendCheckedAsync(printer, data, jobName, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Wie <see cref="SendAsync"/>; der Druckweg fragt Netzwerkdrucker vor und nach dem Senden nach ihrem Zustand (UX-007,
    /// Einstellung <c>CheckPrinterStatus</c>): ein Drucker mit Fehler bekommt nichts, die Aktion scheitert mit der Meldung.
    /// </remarks>
    public Task<PrintResult> SendCheckedAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct) =>
        SendCheckedAsync(printer, data, jobName, null, null, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Spezifikation 0.3 §4.2: Die Statusabfrage nimmt das Protokoll der Sprache der Daten (nicht der des Druckers), und ein
    /// Gruppenmitglied, das die Daten in einer anderen Sprache bekäme, bekommt nichts (das nächste ist dran).
    /// </remarks>
    public async Task<PrintResult> SendCheckedAsync(PrinterDefinition printer, byte[] data, string jobName, PrinterLanguage? language, PrinterLanguage? labelLanguage,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(printer);
        var route = new PrintRoute { Platform = _platform, JobName = jobName, Directory = () => Printers, Language = language, LabelLanguage = labelLanguage };
        var result = await PrintGate.SendAsync(printer, data, 0, route, ct).ConfigureAwait(false);
        if (!result.Success) throw new FormActionException(result.Message) { SendState = result.SendState };
        return result;
    }

    /// <inheritdoc/>
    public async Task<byte[]?> QueryAsync(PrinterDefinition printer, byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (printer.Kind != PrinterKind.Network) return null;
        string address = printer.Address ?? "";
        int colon = address.LastIndexOf(':');
        string host = colon > 0 ? address[..colon] : address;
        int port = colon > 0 && int.TryParse(address[(colon + 1)..], out var p) ? p : 9100;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(request, limit.Token).ConfigureAwait(false);
            // Die Antwort auf ~HS hat drei Zeilen; gelesen wird, bis drei ETX da sind oder die Zeit um ist
            using var buffer = new MemoryStream();
            var chunk = new byte[1024];
            while (buffer.ToArray().Count(b => b == 0x03) < 3)
            {
                int read = await stream.ReadAsync(chunk, limit.Token).ConfigureAwait(false);
                if (read == 0) break;
                buffer.Write(chunk, 0, read);
                if (buffer.Length > 64 * 1024) break;
            }
            return buffer.Length == 0 ? null : buffer.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
