// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Format;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.Core.Printing;

/// <summary>„Drucken“ in eine Datei (atomar geschrieben).</summary>
/// <remarks>
/// Geschrieben wird über <see cref="AtomicFile"/>: erst in eine Temp-Datei im selben Ordner, dann umbenennen. Eine
/// vorhandene Datei wird ersetzt, ihre Rechte bleiben (Linux/macOS). Der Ordner muss schon da sein – ein Tippfehler im
/// Pfad eines Druckers soll keinen neuen Ordner anlegen, sondern auffallen. In eine Etikettdatei (Endung
/// <see cref="LabelFile.Extension"/>) wird nie geschrieben – sonst überschriebe ZPL womöglich das offene Etikett.
/// </remarks>
public static class FileTransport
{
    /// <summary>Schreibt die Daten nach <paramref name="path"/>. Fehler als <see cref="IOException"/> mit übersetzter Meldung.</summary>
    /// <exception cref="IOException">Kein Pfad, Etikettdatei, Ordner fehlt, Pfad ungültig oder Schreiben gescheitert.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde vor dem Schreiben abgebrochen.</exception>
    public static async Task WriteAsync(string path, byte[] data, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path)) throw new IOException(PrinterStrings.Transport_File_NoPath);

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException || FileProblems.IsExpected(ex))
        {
            throw new IOException(Format(PrinterStrings.Transport_File_Failed, path, ex is ArgumentException ? Strings.Core_File_InvalidPath : FileProblems.Describe(ex)), ex);
        }

        var folder = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(folder) || Path.GetFileName(full).Length == 0)
            throw new IOException(Format(PrinterStrings.Transport_File_Failed, full, Strings.Core_File_InvalidPath));
        // Spezifikation 0.3 §4.2: nie in eine Datei, die Plakette als Etikett öffnet (.plakette, Vorlagen anderer Programme)
        if (Languages.PrintToFile.IsLabelTarget(full)) throw new IOException(Format(DeviceStrings.Device_File_TargetIsLabelFile, full));
        Library.ServerFiles.RefuseWrite(full);
        if (!Directory.Exists(folder)) throw new IOException(Format(PrinterStrings.Transport_File_FolderMissing, folder));

        try
        {
            // Schreiben blockiert (Flush auf die Platte, Wiederholungen bei Sperren) – nicht im Thread des Aufrufers
            await Task.Run(() => AtomicFile.Write(full, data, ownerOnly: false), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && FileProblems.IsExpected(ex))
        {
            throw new IOException(Format(PrinterStrings.Transport_File_Failed, full, FileProblems.Describe(ex)), ex);
        }
    }

    /// <summary>Wartezeiten zwischen den Versuchen beim Anhängen an eine gesperrte Datei (B10, DR-114).</summary>
    internal static int[] AppendRetryDelaysMs { get; set; } = [50, 100, 200, 400, 800];

    /// <summary>
    /// Hängt die Daten an <paramref name="path"/> an (B10, Druck in Datei mit „anhängen“, DR-113/114, DF-051): Die Datei
    /// wird angelegt, wenn es sie nicht gibt; ist sie gesperrt, wird mehrmals mit wachsendem Abstand erneut versucht,
    /// danach ist es ein Fehler (DR-292). Dieselben Prüfungen wie <see cref="WriteAsync"/> (keine Etikettdatei, Ordner muss da sein).
    /// </summary>
    /// <exception cref="IOException">Kein Pfad, Etikettdatei, Ordner fehlt oder Anhängen auch nach den Versuchen gescheitert.</exception>
    public static async Task AppendAsync(string path, byte[] data, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path)) throw new IOException(PrinterStrings.Transport_File_NoPath);
        string full;
        try
        {
            full = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException || FileProblems.IsExpected(ex))
        {
            throw new IOException(Format(PrinterStrings.Transport_File_Failed, path, ex is ArgumentException ? Strings.Core_File_InvalidPath : FileProblems.Describe(ex)), ex);
        }
        var folder = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(folder) || Path.GetFileName(full).Length == 0)
            throw new IOException(Format(PrinterStrings.Transport_File_Failed, full, Strings.Core_File_InvalidPath));
        // Spezifikation 0.3 §4.2: nie in eine Datei, die Plakette als Etikett öffnet (.plakette, Vorlagen anderer Programme)
        if (Languages.PrintToFile.IsLabelTarget(full)) throw new IOException(Format(DeviceStrings.Device_File_TargetIsLabelFile, full));
        Library.ServerFiles.RefuseWrite(full);
        if (!Directory.Exists(folder)) throw new IOException(Format(PrinterStrings.Transport_File_FolderMissing, folder));
        bool started = false;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await using var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.Read);
                ct.ThrowIfCancellationRequested();
                started = true;
                await stream.WriteAsync(data, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException ex) when (started && ex is not SendCanceledException)
            {
                throw new SendCanceledException(ex, ct);
            }
            catch (IOException ex) when (!started && attempt < AppendRetryDelaysMs.Length && ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                // Gesperrt (z. B. von einem anderen Programm, das die Datei liest): kurz warten und erneut versuchen
                await Task.Delay(AppendRetryDelaysMs[attempt], ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && FileProblems.IsExpected(ex))
            {
                // Beim Schreiben gescheitert (Datenträger voll): Ein Teil kann schon in der Datei stehen
                throw TransportException.After(started, Format(Resources.JobStrings.Job_File_AppendFailed, full, FileProblems.Describe(ex)), ex);
            }
        }
    }

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
