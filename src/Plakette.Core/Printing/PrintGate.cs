// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Production;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;

namespace Plakette.Core.Printing;

/// <summary>Was vor dem Senden bestätigt werden muss (Kapitel 14 IC-596, IC-548, IC-550).</summary>
public enum PrintRisk
{
    /// <summary>Eigene Druckerbefehle aus der Datei (vor/nach dem Etikett, je Variable, je Feld), unverändert gesendet.</summary>
    CustomCode,
    /// <summary>RFID-Tags werden gesperrt oder dauerhaft verändert.</summary>
    PermanentRfidLock,
    /// <summary>Das Etikett wird dauerhaft im Drucker gespeichert (Flash, Karte).</summary>
    PermanentStore,
}

/// <summary>Eine Rückfrage vor dem Senden.</summary>
/// <param name="Risk">Was bestätigt werden muss.</param>
/// <param name="Key">Kennung für das Merken einer Bestätigung (bei eigenen Befehlen ihr Fingerabdruck).</param>
/// <param name="Title">Titel der Rückfrage (übersetzt).</param>
/// <param name="Text">Text der Rückfrage (übersetzt, bei eigenen Befehlen mit den Befehlen).</param>
public sealed record PrintConfirmationRequest(PrintRisk Risk, string Key, string Title, string Text);

/// <summary>
/// Beantwortet die Rückfragen des gemeinsamen Druckwegs (<see cref="PrintGate"/>): die Oberfläche mit einem Dialog, Formulare
/// über ihren Host und ihre Richtlinie, die Befehlszeile über ausdrückliche Optionen. Ohne Bestätiger wird nicht gesendet.
/// </summary>
public interface IPrintConfirmation
{
    /// <summary>Fragt nach; true = senden.</summary>
    Task<bool> ConfirmAsync(PrintConfirmationRequest request, CancellationToken ct);
}

/// <summary>Feste Bestätiger.</summary>
public static class PrintConfirmations
{
    /// <summary>
    /// Bestätigt alles: nur für Vorlagen aus einer vom Administrator eingestellten, vertrauenswürdigen Quelle (Vorlagenordner der
    /// Druck-API und der Hotfolder) und für Tests.
    /// </summary>
    public static IPrintConfirmation TrustedSource { get; } = new Always();

    private sealed class Always : IPrintConfirmation
    {
        public Task<bool> ConfirmAsync(PrintConfirmationRequest request, CancellationToken ct) => Task.FromResult(true);
    }
}

/// <summary>
/// Nachweis, dass die Rückfragen eines Auftrags beantwortet sind (<see cref="PrintGate.ApproveAsync"/>); gilt nur für genau
/// dieses Dokument und genau diese Rückfragen. Nur der Druckweg selbst legt ihn an.
/// </summary>
public sealed class PrintApproval
{
    private readonly LabelDocument _document;
    private readonly HashSet<string> _keys;

    internal PrintApproval(LabelDocument document, IEnumerable<string> keys)
    {
        _document = document;
        _keys = new HashSet<string>(keys, StringComparer.Ordinal);
    }

    /// <summary>Deckt der Nachweis alle Rückfragen des Auftrags?</summary>
    internal bool Covers(LabelDocument document, IReadOnlyList<PrintConfirmationRequest> risks) =>
        ReferenceEquals(document, _document) && risks.All(r => _keys.Contains(r.Key));
}

/// <summary>Wege und Umgebung des Sendens; null-Werte = die des Programms.</summary>
public sealed record PrintRoute
{
    /// <summary>Plattform für System-Warteschlangen; null = <see cref="PlakettePlatform.Current"/>.</summary>
    public Func<IPlatform>? Platform { get; init; }

    /// <summary>Serielle Schnittstellen; null = die des Systems.</summary>
    public Devices.Serial.ISerialPorts? SerialPorts { get; init; }

    /// <summary>Sperr-/Erlaubnisliste; null = aus den Einstellungen (<see cref="PrintGate.CurrentSettings"/>) bzw. <see cref="Devices.PrinterRestrictions.Current"/>.</summary>
    public Func<Devices.PrinterRestrictions>? Restrictions { get; init; }

    /// <summary>Eingerichtete Drucker für Gruppen; null = aus den Einstellungen bzw. die des Programms.</summary>
    public Func<IReadOnlyList<PrinterDefinition>>? Directory { get; init; }

    /// <summary>Einstellungen (Funktionsschalter); null = <see cref="PrintGate.CurrentSettings"/>.</summary>
    public PlaketteSettings? Settings { get; init; }

    /// <summary>Name des Auftrags in der Warteschlange; null = Standard.</summary>
    public string? JobName { get; init; }

    /// <summary>Druck in eine Datei hängt an (B10 DR-113/114).</summary>
    public bool AppendToFile { get; init; }

    /// <summary>„Alle Etiketten einer Datei“: In die Dateien, die die Folge schon geschrieben hat, wird angehängt (<see cref="PrintJob.Sequence"/>).</summary>
    public SequenceState? Sequence { get; init; }

    /// <summary>
    /// UX-007: Netzwerkdrucker vor und nach dem Senden nach ihrem Zustand fragen (<c>~HS</c>); null = Einstellung
    /// <see cref="PlaketteSettings.CheckPrinterStatus"/> aus <see cref="Settings"/> bzw. <see cref="PrintGate.CurrentSettings"/>.
    /// </summary>
    public bool? CheckStatus { get; init; }

    /// <summary>
    /// Sprache der Druckdaten (Spezifikation 0.3 §4.2): Die Statusabfrage nimmt das Protokoll dieser Sprache (§4.5), und die Daten
    /// gehen nur an einen Drucker bzw. ein Gruppenmitglied, das ein Etikett mit <see cref="LabelLanguage"/> in genau dieser
    /// Sprache bekäme (<see cref="Languages.PrinterLanguages.DataRefusal"/>); null = unbekannt (Rohdaten): die des Druckers,
    /// ohne Prüfung.
    /// </summary>
    public PrinterLanguage? Language { get; init; }

    /// <summary>
    /// Die Sprache, die das Etikett der Daten bindet (<c>setup.printer.language</c>): Ein Drucker mit ZPL (Standard) übernimmt
    /// sie (<see cref="Languages.PrinterLanguages.Resolve(LabelDocument, PrinterDefinition?)"/>). null = Rohdaten ohne Etikett:
    /// Die Daten gehen nur an Drucker, deren eigene Sprache <see cref="Language"/> ist.
    /// </summary>
    public PrinterLanguage? LabelLanguage { get; init; }

    /// <summary>
    /// Die Statusabfrage mit dem Statusprotokoll der Sprache (Tests: Simulator); null =
    /// <see cref="PrinterStatusQuery.QueryAsync(string, Devices.Status.IPrinterStatusProtocol, TimeSpan, CancellationToken)"/>.
    /// Den Mindestabstand zweier Abfragen hält der Druckweg in jedem Fall ein.
    /// </summary>
    public Func<string, Devices.Status.IPrinterStatusProtocol, TimeSpan, CancellationToken, Task<PrinterStatus>>? StatusQuery { get; init; }

    /// <summary>Uhr für den Mindestabstand zweier Statusabfragen (Spezifikation 0.3 §4.5, Tests: eingeschleust); null = Systemuhr.</summary>
    public TimeProvider? Time { get; init; }

    /// <summary>
    /// Nur Tests: dieses Statusprotokoll statt des Protokolls der Sprache aus dem Katalog (z. B. eines mit Mindestabstand,
    /// bevor eine Sprache eines hat); null = das der Sprache.
    /// </summary>
    internal Devices.Status.IPrinterStatusProtocol? ProtocolForTests { get; init; }

    /// <summary>Höchstdauer einer Statusabfrage.</summary>
    public TimeSpan StatusTimeout { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// Der gemeinsame Druckweg (SEC-006, SEC-007, SEC-010): alle Sendewege – Druckseite, Befehlszeile, CSV-Lauf, Formulare,
/// Druck-API, Hotfolder, Nachdruck, Sitzungsdruck – prüfen und senden hierüber. Vor dem Erzeugen: abgeschaltete Funktionen,
/// Store, Rückfragen zu eigenen Befehlen aus der Datei, dauerhaften RFID-Sperren und dauerhaftem Speichern
/// (<see cref="ApproveAsync"/>). Beim Senden: Funktionsschalter des Druckwegs (Datei, Netzwerk), Druckersperren, Gruppen,
/// TLS mit gepinntem Zertifikat, seriell, Zustand des Netzwerkdruckers vor und nach dem Senden (UX-007,
/// <see cref="DeliverAsync"/>, <see cref="SendAsync"/>); mit <see cref="SendWithProductionAsync"/> dazu Nur-lesen,
/// Freigabesperre und Druckprotokoll samt Archiv für den Nachdruck.
/// </summary>
public static class PrintGate
{
    private static Func<PlaketteSettings>? s_settings;
    private static readonly AsyncLocal<Func<PlaketteSettings>?> s_local = new();
    private static readonly PlaketteSettings Defaults = new();

    /// <summary>Die Einstellungen des laufenden Programms (Funktionsschalter, Druckersperren, Drucker); ohne Angabe die Standardwerte.</summary>
    public static PlaketteSettings CurrentSettings => Provider()?.Invoke() ?? Defaults;

    /// <summary>
    /// Setzt die Quelle der Einstellungen; Dispose stellt die vorige wieder her. <paramref name="local"/>: nur für diesen
    /// Ablauf und was er startet (Befehlszeile, Tests – parallele Läufe sehen einander nicht), sonst für das ganze Programm (App).
    /// </summary>
    public static IDisposable UseSettings(Func<PlaketteSettings>? settings, bool local = false)
    {
        if (local)
        {
            var before = s_local.Value;
            s_local.Value = settings;
            return new Restore(() => s_local.Value = before);
        }
        var previous = Interlocked.Exchange(ref s_settings, settings);
        return new Restore(() => Volatile.Write(ref s_settings, previous));
    }

    private static Func<PlaketteSettings>? Provider() => s_local.Value ?? Volatile.Read(ref s_settings);

    // ================= Vor dem Erzeugen =================

    /// <summary>Die Rückfragen, die ein Auftrag braucht (leer = keine).</summary>
    public static IReadOnlyList<PrintConfirmationRequest> Risks(LabelDocument document, JobSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(document);
        var risks = new List<PrintConfirmationRequest>();
        if (JobPreparation.CustomCodeFingerprint(document) is { } fingerprint)
        {
            var codes = string.Join("\n", JobPreparation.CustomCodes(document).Select(c => c.Where + ": " + c.Code.Replace("\n", " ", StringComparison.Ordinal)).Take(10));
            risks.Add(new PrintConfirmationRequest(PrintRisk.CustomCode, "code:" + fingerprint, JobStrings.Job_Confirm_CustomTitle,
                string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Confirm_Custom, codes)));
        }
        bool permanent = ItemTree.All(document).Select(l => l.Item).OfType<RfidTagItem>()
            .Any(r => r.WriteEnabled && (r.Fields ?? []).Any(f => f?.Lock is RfidLockAction.PermanentLock or RfidLockAction.PermanentUnlock or RfidLockAction.PermanentRelock or RfidLockAction.Lock));
        if (permanent) risks.Add(new PrintConfirmationRequest(PrintRisk.PermanentRfidLock, "rfid", JobStrings.Job_Confirm_LockTitle, JobStrings.Job_Confirm_Lock));
        if (settings?.Store == StoreMode.Store && settings.Storage is PrinterStorage.Flash or PrinterStorage.Card)
            risks.Add(new PrintConfirmationRequest(PrintRisk.PermanentStore, "store:" + settings.Storage, JobStrings.Job_Confirm_PermanentTitle, JobStrings.Job_Confirm_Permanent));
        return risks;
    }

    /// <summary>
    /// Verbietet eine Einstellung bzw. Richtlinie den Auftrag (abgeschaltete Objektarten, Datenquellen, eigene Befehle, Store)?
    /// null = nein, sonst der Grund (übersetzt).
    /// </summary>
    public static string? Forbidden(LabelDocument document, JobSettings? jobSettings, PlaketteSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var options = settings ?? CurrentSettings;
        if (FeatureSwitches.UsedDisabled(document, options) is { Count: > 0 } used)
            return string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Feature_DisabledInsert, string.Join(", ", used.Select(FeatureSwitches.DisplayName)));
        if (jobSettings is { Store: not StoreMode.None } && !FeatureSwitches.StoreAllowed(options)) return JobStrings.Job_Page_StoreNotAllowed;
        return null;
    }

    /// <summary>
    /// Prüft einen Auftrag vor dem Erzeugen und stellt die nötigen Rückfragen (je höchstens einmal: ein Auftrag mit
    /// <see cref="PrintJob.Approval"/>, der sie schon deckt, fragt nicht erneut). Ohne Bestätiger wird ein Auftrag, der eine
    /// Rückfrage braucht, abgelehnt – nie still gesendet.
    /// </summary>
    /// <returns>Der Grund der Ablehnung (übersetzt) oder null, und der Auftrag mit dem Nachweis der Bestätigung.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static async Task<(string? Refusal, PrintJob Job)> ApproveAsync(PrintJob job, IPrintConfirmation? confirmation, CancellationToken ct,
        PlaketteSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Document is null) return (null, job);
        if (Forbidden(job.Document, job.Settings, settings) is { } forbidden) return (forbidden, job);
        var risks = Risks(job.Document, job.Settings);
        if (risks.Count == 0 || job.Approval?.Covers(job.Document, risks) == true) return (null, job);
        foreach (var risk in risks)
        {
            ct.ThrowIfCancellationRequested();
            if (confirmation is null)
                return (string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Gate_NoConfirmation, risk.Title), job);
            if (!await confirmation.ConfirmAsync(risk, ct).ConfigureAwait(false))
                return (string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Gate_NotConfirmed, risk.Title), job);
        }
        return (null, job with { Approval = new PrintApproval(job.Document, risks.Select(r => r.Key)) });
    }

    // ================= Senden =================

    /// <summary>
    /// Darf an <paramref name="printer"/> gesendet werden? Funktionsschalter des Druckwegs (<c>print.file</c>,
    /// <c>print.network</c>) und Druckersperren (bei Systemdruckern auch nach dem Treiber). Bringt der Weg eigene
    /// Einstellungen mit (<see cref="PrintRoute.Settings"/>), gelten sie zusätzlich zu denen des Programms: Ein Auftrag kann
    /// eine Sperre verschärfen, nie aufheben. null = ja.
    /// </summary>
    public static string? Blocked(PrinterDefinition printer, PrintRoute? route = null)
    {
        ArgumentNullException.ThrowIfNull(printer);
        route ??= new PrintRoute();
        // Spezifikation 0.3 §5.3: unbekannte bzw. noch nicht gedruckte Sprache – auch fertige Daten gehen dort nie hin
        if (Languages.PrinterLanguages.SendRefusal(printer) is { } language) return language;
        if (route.Settings is not { } own) return Blocked(printer, route, CurrentSettings, RestrictionsOf(route, CurrentSettings));
        return Blocked(printer, route, own, RestrictionsOf(route, own))
            ?? (route.Restrictions is null ? Blocked(printer, route, CurrentSettings, RestrictionsOf(new PrintRoute(), CurrentSettings)) : null);
    }

    private static string? Blocked(PrinterDefinition printer, PrintRoute route, PlaketteSettings settings, Devices.PrinterRestrictions restrictions)
    {
        string? feature = printer.Kind switch
        {
            PrinterKind.File => FeatureSwitches.PrintToFile,
            PrinterKind.Network => FeatureSwitches.PrintNetwork,
            _ => null,
        };
        if (feature is not null && !FeatureSwitches.IsEnabled(settings, feature))
            return string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Feature_DisabledInsert, FeatureSwitches.DisplayName(feature));
        if (restrictions.IsEmpty) return null;
        string? driver = null;
        if (printer.Kind == PrinterKind.System && !string.IsNullOrWhiteSpace(printer.Address))
        {
            try
            {
                driver = (PlatformOf(route).Printers as Devices.IPrinterDriverSettings)?.DriverInfo(printer.Address)?.DriverName;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
            {
                Trace.TraceWarning($"Plakette: Treiber von „{printer.Address}“ nicht lesbar: {ex.Message}");
            }
        }
        return restrictions.Check(printer, driver);
    }

    /// <summary>Die Mitglieder einer Druckergruppe in der Reihenfolge, in der sie versucht werden.</summary>
    public static IReadOnlyList<PrinterDefinition> Members(PrinterDefinition group, PrintRoute? route = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        route ??= new PrintRoute();
        var directory = route.Directory?.Invoke() ?? (route.Settings ?? Provider()?.Invoke())?.Printers;
        return Devices.PrinterGroups.Members(group, directory);
    }

    /// <summary>
    /// Sendet fertige Druckdaten an einen einzelnen Drucker (keine Gruppe) über seinen Weg: TLS mit gepinntem Zertifikat,
    /// Netzwerk, Datei, System-Warteschlange, seriell. Prüft vorher <see cref="Blocked"/> und – bei Netzwerkdruckern mit ZPL
    /// ohne TLS, wenn <see cref="PrintRoute.CheckStatus"/> bzw. die Einstellung es verlangt – den Zustand des Druckers
    /// (UX-007): meldet er einen Fehler (Papier aus, Kopf offen, Pause …), wird nichts gesendet.
    /// </summary>
    /// <returns>
    /// Der Zustand des Druckers nach dem Senden; null = nicht abgefragt. Antwortete er vorher nicht, ist es diese Antwort
    /// (<see cref="PrinterState.Unknown"/>) – gesendet, aber nicht bestätigt (siehe <see cref="WithStatus"/>).
    /// </returns>
    /// <exception cref="IOException">
    /// Gesperrt, Drucker meldet einen Fehler oder Senden gescheitert (übersetzte Meldung); nach dem ersten gesendeten Byte eine
    /// <see cref="TransportException"/> (<see cref="SendStates.Of"/>).
    /// </exception>
    /// <exception cref="NotSupportedException">Art unbekannt bzw. nicht möglich (übersetzt).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde vor dem Senden abgebrochen.</exception>
    public static async Task<PrinterStatus?> DeliverAsync(PrinterDefinition printer, byte[] data, PrintRoute? route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(data);
        route ??= new PrintRoute();
        if (Blocked(printer, route) is { } blocked) throw new IOException(blocked);
        // Spezifikation 0.3 §4.2, §10.4: Daten einer Sprache nie an einen Drucker, der eine andere bekäme (auch kein Gruppenmitglied)
        if (Languages.PrinterLanguages.DataRefusal(printer, route.Language, route.LabelLanguage) is { } mismatch) throw new IOException(mismatch);
        // UX-007: Zustand vor dem Senden – ein Drucker mit Fehler bekommt nichts (sonst gälte der Druck still als erledigt)
        var protocol = StatusProtocol(printer, route);
        PrinterStatus? before = null;
        if (protocol is not null)
        {
            before = await QueryStatusAsync(printer, protocol, route, ct).ConfigureAwait(false);
            if (before.State == PrinterState.Error)
                throw new IOException(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_PrinterError, before.Summary));
        }
        // Spezifikation 0.3 §7 C17: der direkte USB-Weg liest den Zustand nach dem Druck selbst
        if (await TransportAsync(printer, data, route, ct).ConfigureAwait(false) is { } direct) return direct;
        if (protocol is null || before is null || before.State == PrinterState.Unknown) return before;
        // Nach dem Senden noch einmal (z. B. Papier während des Auftrags zu Ende); gesendet ist gesendet – kein Abbruch mehr
        return await QueryStatusAsync(printer, protocol, route, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Spezifikation 0.3 §4.5: Wird der Zustand von <paramref name="printer"/> vor und nach dem Senden abgefragt (Netzwerk
    /// ohne TLS, Sprache mit Statusprotokoll, Profil mit Abfrage, Einstellung an) – und mit welchem Protokoll?
    /// </summary>
    internal static Devices.Status.IPrinterStatusProtocol? StatusProtocol(PrinterDefinition printer, PrintRoute route)
    {
        if (printer is not { Kind: PrinterKind.Network, CertificateSha256: null }) return null;
        if (!(route.CheckStatus ?? (route.Settings ?? CurrentSettings).CheckPrinterStatus)) return null;
        var info = Languages.PrinterLanguageCatalog.Find(route.Language ?? printer.Language);
        return (route.ProtocolForTests ?? info?.Status) is { } protocol && Devices.Profiles.PrinterProfiles.For(printer).Query ? protocol : null;
    }

    /// <summary>
    /// UX-007: Das Ergebnis eines gesendeten Auftrags mit dem Zustand des Druckers nach dem Senden (<see cref="DeliverAsync"/>):
    /// keine Antwort bzw. Fehler nach dem Senden = gesendet, aber nicht bestätigt (Meldung ergänzt,
    /// <see cref="PrintResult.PrinterState"/> gesetzt; das Druckprotokoll führt ihn als „Gesendet (nicht bestätigt)“).
    /// </summary>
    public static PrintResult WithStatus(PrintResult done, PrinterStatus? status)
    {
        ArgumentNullException.ThrowIfNull(done);
        if (status is null || !done.Success) return done;
        return status.State switch
        {
            PrinterState.Error => done with
            {
                Message = string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_SentButError, done.Message, status.Summary).Trim(),
                PrinterState = PrinterState.Error,
            },
            PrinterState.Unknown => done with
            {
                Message = (done.Message + Environment.NewLine + PrintStrings.Print_Service_StatusUnknown).Trim(),
                PrinterState = PrinterState.Unknown,
            },
            _ => done with { PrinterState = status.State },
        };
    }

    /// <summary>
    /// Wird der Zustand von <paramref name="printer"/> vor und nach dem Senden abgefragt? Spezifikation 0.3 §4.5: wenn die
    /// Sprache ein Statusprotokoll hat und das Profil die Abfrage nicht abschaltet (<see cref="StatusProtocol"/>).
    /// </summary>
    internal static bool ChecksStatus(PrinterDefinition printer, PrintRoute route) => StatusProtocol(printer, route) is not null;

    /// <summary>
    /// Fragt den Zustand ab; eine unlesbare Adresse gilt als „keine Antwort“ (das Senden meldet sie dann übersetzt). Vorher
    /// gilt der Mindestabstand zur letzten Abfrage an denselben Drucker (Spezifikation 0.3 §4.5, JScript 0,5 s) – auch über
    /// Aufträge und die Abfrage der Druckerkarte hinweg (<see cref="PrinterStatusQuery.WaitForTurnAsync"/>).
    /// </summary>
    private static async Task<PrinterStatus> QueryStatusAsync(PrinterDefinition printer, Devices.Status.IPrinterStatusProtocol protocol, PrintRoute route, CancellationToken ct)
    {
        await PrinterStatusQuery.WaitForTurnAsync(printer.Address, protocol.MinInterval, route.Time, ct).ConfigureAwait(false);
        try
        {
            return await (route.StatusQuery ?? PrinterStatusQuery.QueryOnceAsync)(printer.Address ?? "", protocol, route.StatusTimeout, ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            Trace.TraceWarning($"Plakette: Status von „{printer.Address}“ nicht abgefragt: {ex.Message}");
            return PrinterStatus.NoAnswer;
        }
    }

    /// <summary>Sendet über den Weg des Druckers; der direkte USB-Weg (C17) liefert den Zustand nach dem Druck, alle anderen null.</summary>
    private static async Task<PrinterStatus?> TransportAsync(PrinterDefinition printer, byte[] data, PrintRoute route, CancellationToken ct)
    {
        switch (printer.Kind)
        {
            case PrinterKind.Network when printer.CertificateSha256 is not null:
                // B17: verschlüsselt über TLS mit gepinntem Zertifikat – auf jedem Sendeweg, nie still im Klartext
                await Devices.TlsTransport.SendAsync(printer.Address ?? "", printer.CertificateSha256, data, ct).ConfigureAwait(false);
                break;
            case PrinterKind.Network:
                // SEC-038: ~JA (ZPL) nach einem abgebrochenen Datenstrom nur bei Daten in ZPL (Spezifikation 0.3 §4.2, §10.4)
                await NetworkTransport.SendAsync(printer.Address ?? "", data, Languages.PrinterLanguages.DiscardsWithZpl(route.Language ?? printer.Language), ct)
                    .ConfigureAwait(false);
                break;
            case PrinterKind.File:
                bool continues = route.Sequence?.Continues(printer.Address, route.Language ?? printer.Language) == true;
                if (continues || route.AppendToFile) await FileTransport.AppendAsync(printer.Address ?? "", data, ct).ConfigureAwait(false);
                else await FileTransport.WriteAsync(printer.Address ?? "", data, ct).ConfigureAwait(false);
                route.Sequence?.Add(printer.Address, route.Language ?? printer.Language);
                break;
            case PrinterKind.System:
                // Ein leerer Name darf nie still beim Standarddrucker des Systems landen
                if (string.IsNullOrWhiteSpace(printer.Address)) throw new IOException(PrintStrings.Print_Service_NoQueue);
                // Spezifikation 0.3 §7 C17: Brother P-touch an einem USB-Anschluss direkt, am Druckdienst vorbei – nie still zurück zur Warteschlange
                if (Languages.BrotherPtUsb.Find(printer, route.Language, PlatformOf(route)) is { } usb)
                    return await Languages.BrotherPtUsb.SendAsync(usb, printer, data, ct).ConfigureAwait(false);
                await PlatformOf(route).Printers.SendRawAsync(printer.Address, data, route.JobName ?? PrintStrings.Print_Service_JobName, ct).ConfigureAwait(false);
                break;
            case PrinterKind.Serial:
                await Devices.Serial.SerialTransport.SendAsync(route.SerialPorts ?? Devices.Serial.SystemSerialPorts.Instance, printer.Address ?? "", data, ct).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException(PrintStrings.Print_Service_KindUnknown);
        }
        return null;
    }

    /// <summary>
    /// Sendet fertige Druckdaten an einen Drucker oder eine Druckergruppe (die Mitglieder der Reihe nach, bis eines annimmt oder
    /// unklar ist, ob eines schon druckt).
    /// Ein Mitglied, das die Sprache der Daten (<see cref="PrintRoute.Language"/>) nicht bekäme, bekommt nichts; dann ist das
    /// nächste dran. Wirft nur bei Abbruch; Sperren und Fehler stehen übersetzt im Ergebnis.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static async Task<PrintResult> SendAsync(PrinterDefinition printer, byte[] data, int labels, PrintRoute? route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(data);
        route ??= new PrintRoute();
        ct.ThrowIfCancellationRequested();
        if (printer.Kind != PrinterKind.Group) return (await SendOneAsync(printer, data, labels, route, ct).ConfigureAwait(false)).Result;
        string groupName = NameOf(printer);
        if (Blocked(printer, route) is { } blocked) return Failed(groupName, blocked);
        var members = Members(printer, route);
        if (members.Count == 0) return Failed(groupName, DeviceStrings.Device_Group_Empty);
        var problems = new List<string>();
        foreach (var member in members)
        {
            var (result, sendFailed) = await SendOneAsync(member, data, labels, route, ct).ConfigureAwait(false);
            // Nur was sicher nicht gesendet ist, darf der nächste drucken – sonst gäbe es die Etiketten doppelt
            if (result.Success || !sendFailed || result.SendState != SendState.NotSent) return result;
            problems.Add(result.Message);
        }
        return new PrintResult(false, string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Group_AllFailed, groupName, string.Join(" ", problems)), 0, 0);
    }

    private static async Task<(PrintResult Result, bool SendFailed)> SendOneAsync(PrinterDefinition printer, byte[] data, int labels, PrintRoute route, CancellationToken ct)
    {
        string name = NameOf(printer);
        if (Blocked(printer, route) is { } blocked) return (Failed(name, blocked), false);
        PrinterStatus? status;
        try
        {
            status = await DeliverAsync(printer, data, route, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            Trace.TraceWarning($"Plakette: Senden an „{name}“ gescheitert: {ex.GetType().Name} {ex.Message}");
            return (Failed(name, ex.Message) with { SendState = SendStates.Of(ex) }, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError($"Plakette: Senden an „{name}“ unerwartet gescheitert: {ex}");
            return (Failed(name, string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_Unexpected, ex.GetType().Name)) with { SendState = SendStates.Of(ex) }, true);
        }
        string message = printer.Kind == PrinterKind.File
            ? Languages.PrinterLanguages.SavedMessage(labels, printer.Address ?? "", route.Language ?? printer.Language)
            : string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_Sent, labels, name);
        return (WithStatus(new PrintResult(true, message, labels, data.Length), status), false);
    }

    /// <summary>
    /// Sendet fertige Druckdaten mit den Prüfungen der Produktion (<see cref="ProductionMonitor.Current"/>): vorher Nur-lesen
    /// und Freigabesperre je Auftrag in <paramref name="jobs"/> (ohne Aufträge: als Rohdaten ohne Vorlage), nachher je Auftrag
    /// ein Eintrag im Druckprotokoll mit seinem Anteil der Daten (Archiv für den Nachdruck). Wirft nur bei Abbruch.
    /// </summary>
    /// <param name="printer">Drucker oder Gruppe.</param>
    /// <param name="parts">Die Druckdaten je Auftrag (gleiche Reihenfolge wie <paramref name="jobs"/>); bei Rohdaten genau ein Teil.</param>
    /// <param name="jobs">Die Aufträge der Teile; leer = Rohdaten ohne Vorlage.</param>
    /// <param name="route">Weg und Umgebung.</param>
    /// <param name="source">Herkunft für das Protokoll bei Rohdaten.</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static Task<PrintResult> SendWithProductionAsync(PrinterDefinition printer, IReadOnlyList<byte[]> parts, IReadOnlyList<PrintJob> jobs,
        PrintRoute? route, ProductionSource source, CancellationToken ct) =>
        SendWithProductionAsync(printer, parts, jobs, route, source, null, ct);

    /// <summary>
    /// Wie <see cref="SendWithProductionAsync(PrinterDefinition, IReadOnlyList{byte[]}, IReadOnlyList{PrintJob}, PrintRoute?, ProductionSource, CancellationToken)"/>,
    /// dazu je Auftrag seine Warnungen zum Druck (Spezifikation 0.3 §4.4: <c>print.profileOmitted</c>,
    /// <c>print.profileUnchecked</c>) – sie kommen in seinen Eintrag im Druckprotokoll (<c>warnings</c>).
    /// </summary>
    /// <param name="printer">Drucker oder Gruppe.</param>
    /// <param name="parts">Die Druckdaten je Auftrag (gleiche Reihenfolge wie <paramref name="jobs"/>); bei Rohdaten genau ein Teil.</param>
    /// <param name="jobs">Die Aufträge der Teile; leer = Rohdaten ohne Vorlage.</param>
    /// <param name="route">Weg und Umgebung.</param>
    /// <param name="source">Herkunft für das Protokoll bei Rohdaten.</param>
    /// <param name="warnings">Je Auftrag (gleiche Reihenfolge wie <paramref name="jobs"/>) seine Warnungen; null = keine.</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static async Task<PrintResult> SendWithProductionAsync(PrinterDefinition printer, IReadOnlyList<byte[]> parts, IReadOnlyList<PrintJob> jobs,
        PrintRoute? route, ProductionSource source, IReadOnlyList<IReadOnlyList<Devices.Profiles.PrintWarning>>? warnings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(jobs);
        string name = NameOf(printer);
        // Spezifikation 0.3 §4.2: Die Daten der Aufträge sind in der aufgelösten Sprache erzeugt – Statusabfrage und Gruppenmitglieder
        // richten sich nach ihr, nicht nach der Sprache des Druckers
        var documents = jobs.Select(j => j.Document).OfType<LabelDocument>().ToList();
        if (documents.Count > 0 && route?.Language is null)
        {
            var languages = documents.Select(d => Languages.PrinterLanguages.Resolve(d, printer)).Distinct().ToList();
            if (languages.Count > 1)
                return Failed(name, string.Format(CultureInfo.CurrentCulture, DeviceStrings.Device_Form_LanguageMismatch,
                    string.Join(", ", languages.Select(Languages.PrinterLanguages.DisplayName))));
            var bound = documents.Select(Languages.PrinterLanguages.Bound).Distinct().ToList();
            route = (route ?? new PrintRoute()) with { Language = languages[0], LabelLanguage = bound.Count == 1 ? bound[0] : null };
        }
        var monitor = ProductionMonitor.Current;
        foreach (var job in jobs)
            if (monitor?.Check(job, printer) is { } refused) return Failed(name, refused);
        if (jobs.Count == 0 && monitor?.CheckRaw(printer, source, route?.JobName) is { } rawRefused) return Failed(name, rawRefused);
        var data = Concat(parts);
        int labels = jobs.Sum(j => (int)Math.Min(int.MaxValue, (long)j.Quantity * j.Copies));
        PrintResult result;
        try
        {
            result = await SendAsync(printer, data, labels, route, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            foreach (var job in jobs) monitor?.RecordCancelled(job, printer);
            throw;
        }
        string? warning = null;
        if (jobs.Count == 0) warning = monitor?.RecordRaw(printer, source, route?.JobName, result, data);
        for (int i = 0; i < jobs.Count; i++)
        {
            var part = i < parts.Count && jobs.Count == parts.Count ? parts[i] : data;
            var single = result.Success
                ? result with { LabelCount = (int)Math.Min(int.MaxValue, (long)jobs[i].Quantity * jobs[i].Copies), ByteCount = part.Length }
                : result;
            if (warnings is not null && i < warnings.Count && warnings[i] is { Count: > 0 } jobWarnings) single = single with { Warnings = jobWarnings };
            warning = monitor?.Record(jobs[i], printer, single, part) ?? warning;
        }
        return warning is null ? result : result with { Message = result.Message + Environment.NewLine + warning };
    }

    private static byte[] Concat(IReadOnlyList<byte[]> parts)
    {
        if (parts.Count == 1) return parts[0];
        var all = new byte[parts.Sum(p => (long)p.Length)];
        int offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(all, offset);
            offset += part.Length;
        }
        return all;
    }

    private static Devices.PrinterRestrictions RestrictionsOf(PrintRoute route, PlaketteSettings settings)
    {
        if (route.Restrictions is { } restrictions) return restrictions();
        if (settings.AllowedPrinters.Count > 0 || settings.BlockedPrinters.Count > 0)
            return new Devices.PrinterRestrictions(settings.AllowedPrinters, settings.BlockedPrinters);
        return Devices.PrinterRestrictions.Current;
    }

    private static IPlatform PlatformOf(PrintRoute route) => route.Platform?.Invoke() ?? PlakettePlatform.Current;

    private static string NameOf(PrinterDefinition printer) => string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;

    private static PrintResult Failed(string printerName, string reason) =>
        new(false, string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Service_Failed, printerName, reason), 0, 0);

    private sealed class Restore(Action restore) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) restore();
        }
    }
}
