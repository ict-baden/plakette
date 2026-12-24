// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Printing.Languages.Raster;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;

namespace Plakette.Core.Printing;

/// <summary>
/// Der Druckdienst (Spezifikation §8): prüfen, ZPL über <see cref="ZplWriter.WriteJob(PrintJob, IClock)"/> erzeugen
/// (UTF-8 ohne BOM), dann je Art senden – Netzwerk über <see cref="NetworkTransport"/>, Datei über
/// <see cref="FileTransport"/>, System über <see cref="PlakettePlatform.Current"/>.
/// </summary>
/// <remarks>
/// Fehler in den Daten (ungültige Eingaben, Zählerüberlauf für die Menge, Barcode-Inhalte …) verhindern das Senden:
/// Das Ergebnis meldet sie mit <see cref="PrintResult.Success"/> = false, gesendet wird nichts. Fehler beim Senden
/// stehen ebenso übersetzt im Ergebnis. Nur ein Abbruch über das Token des Aufrufers wirft
/// (<see cref="OperationCanceledException"/>).
/// </remarks>
public sealed class PrintService : IPrintService
{
    private readonly IClock _clock;
    private readonly Func<IPlatform> _platform;

    /// <summary>Mit der Uhr für Datum/Uhrzeit-Variablen.</summary>
    public PrintService(IClock clock) : this(clock, () => PlakettePlatform.Current)
    {
    }

    /// <summary>Mit eigener Plattform für System-Warteschlangen (Tests).</summary>
    internal PrintService(IClock clock, Func<IPlatform> platform)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(platform);
        _clock = clock;
        _platform = platform;
    }

    /// <summary>Die Uhr dieses Dienstes.</summary>
    public IClock Clock => _clock;

    /// <summary>Größte Länge eines Auftrags in Bytes (Standard <see cref="ZplWriter.MaxJobBytes"/>; kleiner für Tests).</summary>
    internal long MaxJobBytes { get; init; } = ZplWriter.MaxJobBytes;

    /// <summary>
    /// UX-007: Netzwerkdrucker (ZPL, ohne TLS) vor dem Senden nach ihrem Zustand fragen (<c>~HS</c>): meldet der Drucker einen
    /// Fehler (Papier aus, Kopf offen, Pause …), wird nichts gesendet und der Druck scheitert mit dieser Meldung; nach dem
    /// Senden wird noch einmal gefragt. Antwortet er nicht, wird gesendet, der Druck gilt aber als nicht bestätigt.
    /// Die Abfrage macht der gemeinsame Druckweg (<see cref="PrintGate.DeliverAsync"/>) wie für alle Sendewege; null = die
    /// Einstellung <see cref="Plakette.Core.Settings.PlaketteSettings.CheckPrinterStatus"/> (<see cref="Settings"/> bzw.
    /// <see cref="PrintGate.CurrentSettings"/>), <c>--ohne-status</c> der Befehlszeile setzt false.
    /// </summary>
    public bool? CheckStatus { get; init; }

    /// <summary>Höchstdauer einer Statusabfrage.</summary>
    internal TimeSpan StatusTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Die Statusabfrage (Tests: Simulator); null = die des Druckwegs.</summary>
    internal Func<string, Devices.Status.IPrinterStatusProtocol, TimeSpan, CancellationToken, Task<Jobs.PrinterStatus>>? StatusQuery { get; init; }

    /// <summary>Uhr für den Mindestabstand zweier Statusabfragen (Tests: eingeschleust); null = Systemuhr.</summary>
    internal TimeProvider? StatusTime { get; init; }

    /// <summary>Wird beim Erzeugen vor jedem Block mit seinem Index aufgerufen (nur Tests: Abbruch an fester Stelle).</summary>
    internal Action<int>? BeforeBlock { get; init; }

    /// <inheritdoc/>
    /// <remarks>
    /// Die Uhr wird einmal gelesen (Auftragsbeginn). Das ZPL entsteht auf dem Threadpool (der Aufrufer, etwa die
    /// Oberfläche, bleibt frei), der Abbruch wird zwischen den Etiketten geprüft; das Dokument darf sich währenddessen
    /// nicht ändern. Erfolg: <see cref="PrintResult.LabelCount"/> = Menge × Kopien, <see cref="PrintResult.ByteCount"/> =
    /// gesendete Bytes; bei einem Fehler sind beide 0.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public async Task<PrintResult> PrintAsync(PrintJob job, PrinterDefinition printer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(printer);
        ct.ThrowIfCancellationRequested();
        // SEC-006: gemeinsamer Druckweg – abgeschaltete Funktionen, Store und Rückfragen (eigene Befehle, RFID, Flash)
        var (rejected, approved) = await PrintGate.ApproveAsync(job, Confirmation, ct, Settings).ConfigureAwait(false);
        if (rejected is not null)
            return new PrintResult(false, Format(PrintStrings.Print_Service_Failed, string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name, rejected), 0, 0);
        job = approved;
        // B19: Produktionsereignisse – Nur-lesen, Freigabesperre, Begründung beim Nachdruck vorher; Druckprotokoll nachher
        var production = Production.ProductionMonitor.Current;
        if (production?.Check(job, printer) is { } refused)
            return new PrintResult(false, Format(PrintStrings.Print_Service_Failed, string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name, refused), 0, 0) { Refused = true };
        byte[]? sent = null;
        PrintResult result;
        try
        {
            // B17: Druckergruppe – die Mitglieder der Reihe nach, bis eines den Auftrag annimmt
            result = printer.Kind == PrinterKind.Group
                ? await PrintGroupAsync(job, printer, bytes => sent = bytes, ct).ConfigureAwait(false)
                : (await PrintCoreAsync(job, printer, bytes => sent = bytes, ct).ConfigureAwait(false)).Result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            production?.RecordCancelled(job, printer);
            throw;
        }
        if (production?.Record(job, printer, result, sent) is { } warning)
            result = result with { Message = result.Message + Environment.NewLine + warning };
        return result;
    }

    /// <summary>
    /// B17: Ein Auftrag an eine Druckergruppe. Hat ein Mitglied nichts bekommen, kommt das nächste dran; scheitern die Daten,
    /// hilft kein anderer Drucker, und ist unklar, ob ein Mitglied schon druckt, darf es kein anderer – dann gilt diese
    /// Meldung sofort.
    /// </summary>
    private async Task<PrintResult> PrintGroupAsync(PrintJob job, PrinterDefinition group, Action<byte[]> sending, CancellationToken ct)
    {
        string groupName = string.IsNullOrWhiteSpace(group.Name) ? group.Id : group.Name;
        var route = Route(job);
        if (PrintGate.Blocked(group, route) is { } blocked) return Failed(groupName, blocked);
        var members = PrintGate.Members(group, route);
        if (members.Count == 0) return Failed(groupName, DeviceStrings.Device_Group_Empty);
        var problems = new List<string>();
        foreach (var member in members)
        {
            var (result, sendFailed) = await PrintCoreAsync(job, member, sending, ct).ConfigureAwait(false);
            // Nur was sicher nicht gesendet ist, darf der nächste drucken – sonst gäbe es die Etiketten doppelt
            if (result.Success || !sendFailed || result.SendState != SendState.NotSent) return result;
            problems.Add(result.Message);
        }
        return new PrintResult(false, Format(DeviceStrings.Device_Group_AllFailed, groupName, string.Join(" ", problems)), 0, 0);
    }

    /// <summary>
    /// Druckt auf einen einzelnen Drucker; <c>SendFailed</c> = die Daten waren gut, nur das Senden scheiterte.
    /// <paramref name="sending"/> bekommt die Bytes unmittelbar vor dem Senden (B19: Archiv des Protokolls).
    /// </summary>
    private async Task<(PrintResult Result, bool SendFailed)> PrintCoreAsync(PrintJob job, PrinterDefinition printer, Action<byte[]> sending, CancellationToken ct)
    {
        string printerName = string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;

        // B17: Sprache des Auftrags (Drucker bzw. Etikett), gesperrte Drucker
        if (job.Document is not null && PrinterLanguages.Conflict(job.Document, printer) is { } conflict)
            return (Failed(printerName, conflict), false);
        if (PrintGate.Blocked(printer, Route(job)) is { } restricted) return (Failed(printerName, restricted), false);
        var language = job.Document is null ? PrinterLanguage.Zpl : PrinterLanguages.Resolve(job.Document, printer);

        byte[] data;
        // Spezifikation 0.3 §4.4: Profil des Druckers und seine Warnungen (nicht ausgewertete Einstellungen, ungeprüfte Befehle)
        var profile = Devices.Profiles.PrinterProfiles.For(printer);
        var warnings = new List<Devices.Profiles.PrintWarning>();
        try
        {
            if (job.Document is null || job.PromptValues is null || job.CounterStarts is null)
                return (Failed(printerName, PrintStrings.Print_Service_JobIncomplete), false);
            // Die Engine hält Kultur und Zeitpunkt des Aufrufers fest
            var engine = LabelDataEngine.ForJob(job, _clock);
            long maxBytes = MaxJobBytes;
            var beforeBlock = BeforeBlock;
            // B17: Raster an einen Systemdrucker (Treiber) bzw. als PDF in eine Datei
            if (!PrinterLanguages.IsRaw(language)) return await PrintRasterAsync(job, engine, printer, printerName, ct).ConfigureAwait(false);
            warnings.AddRange(MediaFit.Check(job.Document, printer));
            data = await Task.Run(() => PrinterLanguages.WriteJobBytes(job, engine, language, maxBytes, ct, beforeBlock, profile, warnings), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ZplException ex)
        {
            return (new PrintResult(false, Format(PrintStrings.Print_Service_NotPrinted, ex.Message), 0, 0), false);
        }
        catch (InsufficientMemoryException ex)
        {
            // Übersetzte Meldung des Renderers (Bild zu groß für den Speicher)
            return (Failed(printerName, ex.Message), false);
        }
        catch (OutOfMemoryException ex)
        {
            Trace.TraceWarning($"Plakette: ZPL für „{printerName}“ ohne Speicher: {ex.Message}");
            return (Failed(printerName, PrintStrings.Print_Service_OutOfMemory), false);
        }
        catch (Exception ex)
        {
            // Nur bei Abbruch werfen (§8): Unerwartetes übersetzt melden, Einzelheiten in den Trace
            Trace.TraceError($"Plakette: ZPL für „{printerName}“ nicht erzeugt: {ex}");
            return (Failed(printerName, Rendering.SkiaNative.Describe(ex) ?? Format(PrintStrings.Print_Service_Unexpected, ex.GetType().Name)), false);
        }

        ct.ThrowIfCancellationRequested();
        sending(data);
        Jobs.PrinterStatus? status;
        try
        {
            // SEC-010: derselbe Transport wie alle anderen Sendewege (TLS mit gepinntem Zertifikat, Datei, System, seriell);
            // UX-007: dort auch der Zustand des Druckers vor dem Senden (Fehler = nichts gesendet) und danach
            status = await PrintGate.DeliverAsync(printer, data, Route(job) with { Language = language, LabelLanguage = PrinterLanguages.Bound(job.Document) }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            // Transporte und Plattformen melden diese Ausnahmen mit übersetzter Meldung
            Trace.TraceWarning($"Plakette: Druck auf „{printerName}“ gescheitert: {ex.GetType().Name} {ex.Message}");
            return (Failed(printerName, ex.Message) with { SendState = SendStates.Of(ex) }, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unerwartet (z. B. fremder Abbruch): Text von .NET ist nicht übersetzt – nur in den Trace
            Trace.TraceError($"Plakette: Druck auf „{printerName}“ unerwartet gescheitert: {ex}");
            return (Failed(printerName, Format(PrintStrings.Print_Service_Unexpected, ex.GetType().Name)) with { SendState = SendStates.Of(ex) }, true);
        }

        return (PrintGate.WithStatus(Succeeded(job, printer, printerName, data.Length), status) with { Warnings = warnings.Count > 0 ? warnings : [] }, false);
    }

    /// <summary>B17: Rasterdruck; Fehler wie beim Rohdruck übersetzt im Ergebnis.</summary>
    private async Task<(PrintResult Result, bool SendFailed)> PrintRasterAsync(PrintJob job, LabelDataEngine engine, PrinterDefinition printer, string printerName, CancellationToken ct)
    {
        try
        {
            await RasterPrinting.SendAsync(job, engine, printer, _platform(), JobName(job), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ZplException ex)
        {
            return (new PrintResult(false, Format(PrintStrings.Print_Service_NotPrinted, ex.Message), 0, 0), false);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            Trace.TraceWarning($"Plakette: Rasterdruck auf „{printerName}“ gescheitert: {ex.GetType().Name} {ex.Message}");
            return (Failed(printerName, ex.Message) with { SendState = SendStates.Of(ex) }, true);
        }
        catch (InsufficientMemoryException ex)
        {
            return (Failed(printerName, ex.Message), false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError($"Plakette: Rasterdruck auf „{printerName}“ unerwartet gescheitert: {ex}");
            return (Failed(printerName, Rendering.SkiaNative.Describe(ex) ?? Format(PrintStrings.Print_Service_Unexpected, ex.GetType().Name)) with { SendState = SendStates.Of(ex) }, true);
        }
        return (Succeeded(job, printer, printerName, 0), false);
    }

    /// <summary>B10: Name des Auftrags in der Warteschlange (OB-106, DR-012), sonst der Standard.</summary>
    private static string JobName(PrintJob job) =>
        string.IsNullOrWhiteSpace(job.Document?.Setup.Print?.JobName) ? PrintStrings.Print_Service_JobName : job.Document.Setup.Print!.JobName!.Trim();

    /// <summary>Erfolgsmeldung mit Anzahl (Datei: mit Pfad).</summary>
    private PrintResult Succeeded(PrintJob job, PrinterDefinition printer, string printerName, int bytes)
    {
        int labels = job.Quantity * job.Copies;
        // B10: Store legt nur das Format ab; unbegrenzt druckt der Drucker selbst bis zu seiner Höchstmenge
        if (job.Settings?.Store == Jobs.StoreMode.Store)
            return new PrintResult(true, Format(JobStrings.Job_Service_Stored, printerName), 0, bytes);
        if (job.Settings?.Mode == Jobs.QuantityMode.Unlimited && !LabelDataEngine.ForJob(job, _clock).DependsOnIndex)
            return new PrintResult(true, Format(JobStrings.Job_Service_Unlimited, printerName), 0, bytes);
        string message = printer.Kind == PrinterKind.File
            // Spezifikation 0.3 §4.2: die Meldung nennt die geschriebene Sprache (EPL2, PDF …), nicht immer ZPL
            ? Languages.PrinterLanguages.SavedMessage(labels, printer.Address ?? "", job.Document is { } document ? Languages.PrinterLanguages.Resolve(document, printer) : printer.Language)
            : Format(PrintStrings.Print_Service_Sent, labels, printerName);
        return new PrintResult(true, message, labels, bytes);
    }

    /// <summary>Weg und Umgebung des Sendens für den Auftrag (Plattform, Sperren, Gruppen, seriell, Datei anhängen).</summary>
    private PrintRoute Route(PrintJob job) => new()
    {
        Platform = _platform,
        SerialPorts = SerialPorts,
        Restrictions = Restrictions,
        Directory = Directory,
        Settings = Settings,
        JobName = JobName(job),
        AppendToFile = job.Settings?.AppendToFile == true,
        Sequence = job.Sequence,
        CheckStatus = CheckStatus,
        StatusQuery = StatusQuery,
        StatusTimeout = StatusTimeout,
        Time = StatusTime,
    };

    /// <summary>
    /// SEC-006: beantwortet die Rückfragen vor dem Senden (eigene Befehle aus der Datei, RFID-Sperren, dauerhaftes Speichern);
    /// null = kein Bestätiger: ein Auftrag, der eine Rückfrage braucht, wird abgelehnt (außer er trägt schon einen Nachweis).
    /// </summary>
    public IPrintConfirmation? Confirmation { get; init; }

    /// <summary>Einstellungen für Funktionsschalter und Sperren; null = <see cref="PrintGate.CurrentSettings"/>.</summary>
    public Plakette.Core.Settings.PlaketteSettings? Settings { get; init; }

    /// <summary>B17: Serielle Schnittstellen für Drucker der Art <see cref="PrinterKind.Serial"/> (Tests: Simulator).</summary>
    internal Devices.Serial.ISerialPorts SerialPorts { get; init; } = Devices.Serial.SystemSerialPorts.Instance;

    /// <summary>B17: Sperr-/Erlaubnisliste aus den Einstellungen des Aufrufers; null = die des Programms (<see cref="Devices.PrinterRestrictions.Current"/>).</summary>
    internal Func<Devices.PrinterRestrictions>? Restrictions { get; init; }

    /// <summary>B17: Die eingerichteten Drucker für Gruppen; null = die des Programms (<see cref="Devices.PrinterGroups"/>).</summary>
    internal Func<IReadOnlyList<PrinterDefinition>>? Directory { get; init; }

    private static PrintResult Failed(string printerName, string reason) =>
        new(false, Format(PrintStrings.Print_Service_Failed, printerName, reason), 0, 0);

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
