// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Zpl;

namespace Plakette.Core.Production;

/// <summary>
/// Sendet fertiges ZPL (Nachdruck aus dem Archiv, Sitzung von Druck-API und Hotfolder) über den gemeinsamen Druckweg
/// <see cref="PrintGate"/>: Funktionsschalter des Druckwegs, Druckersperren, Gruppen, TLS mit gepinntem Zertifikat,
/// Netzwerk, Datei, System-Warteschlange, seriell (SEC-010), Zustand des Netzwerkdruckers vor und nach dem Senden (UX-007).
/// Wirft nur bei Abbruch; Fehler stehen übersetzt im Ergebnis.
/// </summary>
public static class RawPrinting
{
    /// <summary>
    /// Sendet <paramref name="data"/>; <paramref name="labels"/> zählt für die Meldung. <paramref name="checkStatus"/>:
    /// Zustand des Netzwerkdruckers abfragen (null = Einstellung <c>CheckPrinterStatus</c>, false = <c>--ohne-status</c>).
    /// <paramref name="language"/> und <paramref name="labelLanguage"/> (Spezifikation 0.3 §4.2): Sprache der Daten und Bindung
    /// ihres Etiketts (<see cref="PrintRoute.Language"/>, <see cref="PrintRoute.LabelLanguage"/>) – die Daten gehen nur an einen
    /// Drucker bzw. ein Gruppenmitglied dieser Sprache, die Statusabfrage nimmt ihr Protokoll; null = unbekannt.
    /// <paramref name="settings"/>: geltende Einstellungen (Druckersperren, Funktionsschalter, Mitglieder von Gruppen,
    /// Statusabfrage); null = die des Programms (<see cref="PrintGate.CurrentSettings"/>).
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static Task<PrintResult> SendAsync(byte[] data, int labels, PrinterDefinition printer, Func<IPlatform> platform, CancellationToken ct,
        bool? checkStatus = null, PrinterLanguage? language = null, PrinterLanguage? labelLanguage = null, PlaketteSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(platform);
        return PrintGate.SendAsync(printer, data, labels,
            new PrintRoute { Platform = platform, CheckStatus = checkStatus, Language = language, LabelLanguage = labelLanguage, Settings = settings }, ct);
    }

    internal static PrintResult Failed(string printerName, string reason) =>
        new(false, Format(PrintStrings.Print_Service_Failed, printerName, reason), 0, 0);

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}

/// <summary>
/// Nachdruck aus dem Verlauf (Kapitel 14 IC-535, IC-581, IC-614): sendet genau das archivierte ZPL des ursprünglichen
/// Auftrags noch einmal – gleiche Werte, gleiche Zählerstände, gleiches Datum – mit Begründung, und hält den Nachdruck mit
/// Verweis auf den ursprünglichen Auftrag fest.
/// </summary>
public static class Reprint
{
    /// <summary>Lässt sich der Eintrag nachdrucken (gedruckt und mit archiviertem ZPL)?</summary>
    public static bool IsPossible(ProductionEvent entry) =>
        entry is { Kind: ProductionEventKind.Printed or ProductionEventKind.Sent or ProductionEventKind.Reprinted, Success: true, Archive.Length: > 0 };

    /// <summary>
    /// Druckt nach; Fehler (kein Archiv, gesperrt, Senden) stehen übersetzt im Ergebnis. <paramref name="checkStatus"/>
    /// wie bei <see cref="RawPrinting.SendAsync"/>.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public static async Task<PrintResult> RunAsync(ProductionMonitor monitor, ProductionEvent original, PrinterDefinition printer, string? reason,
        Func<IPlatform> platform, CancellationToken ct, bool? checkStatus = null)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(printer);
        string name = string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;
        if (!IsPossible(original)) return RawPrinting.Failed(name, ProductionStrings.Production_Reprint_NotStored);
        if (monitor.CheckReprint(original, printer, reason) is { } refused) return RawPrinting.Failed(name, refused);
        byte[] data;
        try
        {
            data = monitor.Archive.LoadJob(original) ?? throw new ProductionException(ProductionStrings.Production_Reprint_NotStored);
        }
        catch (ProductionException ex)
        {
            return RawPrinting.Failed(name, ex.Message);
        }
        // Spezifikation 0.3 §4.2, §10.4: die archivierten Daten nur an einen Drucker derselben Sprache (sonst druckt er Befehle als
        // Text bzw. leere Etiketten); gesperrt wie jede andere Sperre des Druckers beim Nachdruck (protokolliert als gescheitert)
        var archived = ArchivedLanguage(monitor, original);
        string? refusal = archived switch
        {
            { Refusal: { } always } => always,
            { Language: null } when !SameDevice(original, printer) => archived.SameOnly,
            _ => null,
        };
        PrintResult result = refusal is not null
            ? RawPrinting.Failed(name, refusal)
            : await RawPrinting.SendAsync(data, original.Labels, printer, platform, ct, checkStatus, archived.Language, archived.Label).ConfigureAwait(false);
        if (monitor.RecordReprint(original, printer, reason, result, data) is { } warning)
            result = result with { Message = result.Message + Environment.NewLine + warning };
        return result;
    }

    /// <summary>
    /// Sprache der archivierten Daten (<c>Language</c>; null = unbekannt) und Bindung ihres Etiketts (<c>Label</c>). Ist die
    /// Sprache unbekannt, gehen die Daten nur an dasselbe Gerät, sonst gilt die Meldung <c>SameOnly</c>; <c>Refusal</c> lehnt
    /// den Nachdruck auf jedem Drucker ab (auch auf demselben).
    /// </summary>
    private readonly record struct Archived(PrinterLanguage? Language, PrinterLanguage? Label, string SameOnly, string? Refusal = null);

    /// <summary>
    /// Die Sprache der archivierten Daten und die Bindung ihres Etiketts – aus der abgelegten Fassung der Vorlage und dem
    /// ursprünglichen Drucker (Eintrag der Einstellungen mit Name und Adresse, sonst der einzige mit Art und Adresse; eine
    /// Gruppe hat keine Adresse und zählt nur mit ihrem Namen). Ist ein Drucker nicht mehr eingerichtet, gilt für ein Etikett
    /// seine Bindung (wie bei einem Drucker mit der Standardsprache, z. B. den Zielen der Formulare); für Rohdaten ohne Vorlage
    /// ist die Sprache dann unbekannt (null). Eine Gruppe hat keine eigene Sprache, und das Protokoll nennt die Gruppe, nicht das
    /// Mitglied, das gedruckt hat (die Seite Drucken erzeugt die Daten je Mitglied): Die Sprache gilt nur, wenn jedes Mitglied,
    /// das das Etikett drucken kann, sie bekäme (<see cref="GroupLanguage"/>); ist die Gruppe nicht mehr eingerichtet, ist die
    /// Sprache unbekannt (die Bindung des Etiketts sagt bei einer Gruppe nichts). Kann der ursprüngliche Drucker (bzw. kein
    /// Mitglied der Gruppe) das Etikett so, wie er jetzt eingerichtet ist, nicht drucken, wurde seine Sprache nach dem Druck
    /// geändert: abgelehnt. Eine Änderung, nach der er das Etikett weiter drucken kann (z. B. ZPL → EPL2 bei einem Etikett ohne
    /// Bindung), sieht der Nachdruck so nicht. Ab 0.3 gilt deshalb zuerst die Sprache aus dem Protokoll
    /// (<see cref="ProductionEvent.Language"/>, nur einzelne Drucker); ohne sie (Gruppen, Rohdaten ohne Vorlage, ein Drucker,
    /// der das Etikett nicht drucken konnte, ein Drucker einer neueren Version, ältere Protokolle) bleibt es bei der
    /// Ableitung oben.
    /// </summary>
    private static Archived ArchivedLanguage(ProductionMonitor monitor, ProductionEvent original)
    {
        var document = original.TemplateHash is null ? null : monitor.Archive.LoadTemplate(original.TemplateHash);
        // Die abgelegte Vorlage mit mehreren Etiketten: das gedruckte
        if (original.Label is { } label && document is not null && label >= 1 && label <= document.Labels.Count) document = Printing.Jobs.JobPreparation.ForLabel(document, label - 1);
        var device = OriginalPrinter(original);
        string printerName = original.Printer ?? original.PrinterAddress ?? "";
        // C13: Das Protokoll nennt die Sprache der Daten (ab 0.3, einzelne Drucker): sie gilt, auch wenn der Drucker gelöscht
        // oder seine Sprache danach geändert wurde
        if (PrinterLanguageCatalog.Find(original.Language) is { } recorded)
            return new(recorded.Language, document is null ? null : PrinterLanguages.Bound(document), Format(DeviceStrings.Device_Reprint_LanguageUndetermined, printerName));
        if (device is null)
        {
            string gone = Format(DeviceStrings.Device_Reprint_LanguageUnknown, printerName);
            // Eine gelöschte Gruppe: welches Mitglied in welcher Sprache gedruckt hat, ist nicht mehr bestimmbar
            if (document is null || IsGroup(original)) return new(null, null, gone);
            return new(PrinterLanguages.Resolve(document, null), PrinterLanguages.Bound(document), gone);
        }
        string undetermined = Format(DeviceStrings.Device_Reprint_LanguageUndetermined, printerName);
        if (device.FromNewerVersion || !Enum.IsDefined(device.Language)) return new(null, null, undetermined);
        if (device.Kind == PrinterKind.Group) return GroupLanguage(device, document, original.TemplateHash is not null, printerName, undetermined);
        if (document is not null)
        {
            // Der Drucker kann das Etikett so, wie er jetzt eingerichtet ist, nicht drucken: seine Sprache wurde geändert
            if (PrinterLanguages.Conflict(document, device) is not null) return new(null, null, undetermined, Changed(printerName));
            return new(PrinterLanguages.Resolve(document, device), PrinterLanguages.Bound(document), undetermined);
        }
        // Eine Vorlage, deren Fassung fehlt: nur ein Drucker mit eigener Sprache legt die Sprache der Daten fest
        if (original.TemplateHash is not null) return new(PrinterLanguages.Fixed(device), null, undetermined);
        return new(device.Language, null, undetermined);
    }

    /// <summary>
    /// <see cref="ArchivedLanguage"/> für eine Gruppe: die Sprache, die jedes Mitglied für das Etikett bekäme (Mitglieder, die es
    /// nie drucken – unbekannte oder noch nicht gedruckte Sprache, Konflikt –, zählen nicht). Sprechen die Mitglieder
    /// verschiedene Sprachen, ist die Sprache der Daten nicht bestimmbar und der Nachdruck wird überall abgelehnt; kann kein
    /// Mitglied das Etikett mehr drucken, wurden die Sprachen der Mitglieder nach dem Druck geändert (abgelehnt). Rohdaten ohne
    /// Vorlage haben keine Sprache: Sie gehen wie beim ursprünglichen Senden ungeprüft nur an dieselbe Gruppe (wie in 0.2).
    /// </summary>
    private static Archived GroupLanguage(PrinterDefinition group, LabelDocument? document, bool label, string printerName, string undetermined)
    {
        var members = CurrentMembers(group).Where(m => PrinterLanguages.SendRefusal(m) is null).ToList();
        if (document is not null)
        {
            var languages = members.Where(m => PrinterLanguages.Conflict(document, m) is null)
                .Select(m => PrinterLanguages.Resolve(document, m)).Distinct().ToList();
            if (languages.Count == 1) return new(languages[0], PrinterLanguages.Bound(document), undetermined);
            return languages.Count == 0 ? new(null, null, undetermined, Changed(printerName)) : Ambiguous(languages);
        }
        if (!label) return new(null, null, undetermined);
        // Eine Vorlage, deren Fassung fehlt: nur Mitglieder mit gleicher eigener Sprache legen die Sprache der Daten fest; haben
        // alle die Standardsprache (ZPL), übernimmt jedes die Sprache des Etiketts – dann geht es an dieselbe Gruppe
        var fixedLanguages = members.Select(PrinterLanguages.Fixed).Distinct().ToList();
        if (fixedLanguages.Count == 1) return new(fixedLanguages[0], null, undetermined);
        if (fixedLanguages.Count == 0) return new(null, null, undetermined);
        // Ein Mitglied mit der Standardsprache übernimmt die Sprache des Etiketts, die ohne Vorlage niemand kennt: keine Liste
        if (fixedLanguages.Contains(null))
            return new(null, null, undetermined, Format(DeviceStrings.Device_Reprint_GroupLanguagesLabelDependent, printerName));
        return Ambiguous([.. fixedLanguages.OfType<PrinterLanguage>()]);

        Archived Ambiguous(IReadOnlyList<PrinterLanguage> languages) => new(null, null, undetermined,
            Format(DeviceStrings.Device_Reprint_GroupLanguagesDiffer, printerName, string.Join(", ", languages.Select(PrinterLanguages.DisplayName))));
    }

    /// <summary>Meldung: Der ursprüngliche Drucker bzw. die Gruppe kann das Etikett nach einer Änderung der Sprache nicht mehr drucken.</summary>
    private static string Changed(string printerName) => Format(DeviceStrings.Device_Reprint_LanguageChanged, printerName);

    /// <summary>Wurde der Eintrag auf einer Gruppe gedruckt?</summary>
    private static bool IsGroup(ProductionEvent original) =>
        string.Equals(original.PrinterKind, nameof(PrinterKind.Group), StringComparison.OrdinalIgnoreCase);

    /// <summary>Die Mitglieder einer Gruppe in den aktuellen Einstellungen (ohne die Reihum-Folge weiterzuschalten).</summary>
    private static List<PrinterDefinition> CurrentMembers(PrinterDefinition group)
    {
        var printers = PrintGate.CurrentSettings.Printers;
        return [.. (group.Members ?? [])
            .Select(id => printers.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            .OfType<PrinterDefinition>()
            .Where(p => p.Kind != PrinterKind.Group)];
    }

    /// <summary>
    /// Der ursprüngliche Drucker eines Eintrags in den Einstellungen; null = nicht mehr eingerichtet. Eine Gruppe hat keine
    /// Adresse – sie zählt nur mit demselben Namen, nie als „die einzige Gruppe“.
    /// </summary>
    private static PrinterDefinition? OriginalPrinter(ProductionEvent original)
    {
        var printers = PrintGate.CurrentSettings.Printers;
        bool Same(PrinterDefinition p) => string.Equals(p.Address, original.PrinterAddress, StringComparison.Ordinal)
            && string.Equals(p.Kind.ToString(), original.PrinterKind, StringComparison.OrdinalIgnoreCase);
        var byName = printers.FirstOrDefault(p => Same(p) && string.Equals(NameOf(p), original.Printer, StringComparison.Ordinal));
        if (byName is not null || IsGroup(original)) return byName;
        var byAddress = printers.Where(Same).Take(2).ToList();
        return byAddress.Count == 1 ? byAddress[0] : null;
    }

    /// <summary>
    /// Ist <paramref name="printer"/> das Gerät, auf dem der Eintrag gedruckt wurde (Art und Adresse; bei einer Gruppe, die
    /// keine eigene Adresse hat, dazu der Name)?
    /// </summary>
    private static bool SameDevice(ProductionEvent original, PrinterDefinition printer) =>
        string.Equals(printer.Kind.ToString(), original.PrinterKind, StringComparison.OrdinalIgnoreCase)
        && string.Equals(printer.Address ?? "", original.PrinterAddress ?? "", StringComparison.Ordinal)
        && (printer.Kind != PrinterKind.Group || string.Equals(NameOf(printer), original.Printer, StringComparison.Ordinal));

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);

    private static string NameOf(PrinterDefinition printer) => string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;
}

/// <summary>
/// Sitzungsdruck (Kapitel 14 DR-011): mehrere Aufträge für denselben Drucker sammeln und in einer Sendung schicken
/// (Hotfolder, Druck-API). Jeder Auftrag wird wie im Druckdienst geprüft und erzeugt und einzeln protokolliert.
/// </summary>
/// <param name="printer">Der Drucker der Sitzung.</param>
/// <param name="clock">Die Uhr der Aufträge.</param>
/// <param name="platform">Plattform für System-Warteschlangen.</param>
/// <param name="settings">
/// Einstellungen, deren Sperren zusätzlich zu denen des Programms (<see cref="PrintGate.CurrentSettings"/>) gelten: gesperrte
/// Drucker, abgeschaltete Funktionen und Druckwege; null = nur die des Programms.
/// </param>
public sealed class PrintSession(PrinterDefinition printer, IClock clock, Func<IPlatform> platform, PlaketteSettings? settings = null)
{
    private readonly List<(PrintJob Job, byte[] Data, IReadOnlyList<Devices.Profiles.PrintWarning> Warnings)> _jobs = [];
    private readonly HashSet<PrinterLanguage> _bound = [];

    /// <summary>Der Drucker der Sitzung.</summary>
    public PrinterDefinition Printer { get; } = printer ?? throw new ArgumentNullException(nameof(printer));

    /// <summary>Zahl der gesammelten Aufträge.</summary>
    public int Count => _jobs.Count;

    /// <summary>Etiketten aller gesammelten Aufträge.</summary>
    public int Labels { get; private set; }

    /// <summary>
    /// Spezifikation 0.3 §4.2: die Sprache der gesammelten Daten (aufgelöst für <see cref="Printer"/>); null = noch kein Auftrag.
    /// Eine Sendung hat genau eine Sprache.
    /// </summary>
    public PrinterLanguage? Language { get; private set; }

    /// <summary>Passt der Auftrag in diese Sendung (gleiche aufgelöste Sprache wie die gesammelten)?</summary>
    public bool Fits(PrintJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Language is not { } language || job.Document is not { } document || PrinterLanguages.Resolve(document, Printer) == language;
    }

    /// <summary>
    /// Prüft und erzeugt einen Auftrag und nimmt ihn in die Sitzung; null = aufgenommen, sonst der Fehler (übersetzt,
    /// der Auftrag ist dann nicht in der Sitzung und steht als gescheitert bzw. gesperrt im Protokoll).
    /// </summary>
    public string? Add(PrintJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var monitor = ProductionMonitor.Current;
        string name = string.IsNullOrWhiteSpace(Printer.Name) ? Printer.Address ?? "" : Printer.Name;
        // SEC-006: abgeschaltete Funktionen und Store gelten auch hier; die Rückfragen entfallen, weil Druck-API und Hotfolder
        // Vorlagen nur aus dem vom Administrator eingestellten Vorlagenordner nehmen (PrintConfirmations.TrustedSource)
        if (job.Document is not null && (PrintGate.Forbidden(job.Document, job.Settings, settings) ?? PrintGate.Forbidden(job.Document, job.Settings)) is { } forbidden)
            return Format(PrintStrings.Print_Service_Failed, name, forbidden);
        if (PrintGate.Blocked(Printer, new PrintRoute { Platform = platform, Settings = settings }) is { } blocked) return Format(PrintStrings.Print_Service_Failed, name, blocked);
        if (monitor?.Check(job, Printer) is { } refused) return Format(PrintStrings.Print_Service_Failed, name, refused);
        // Spezifikation 0.3 §4.2: nie zwei Sprachen in einer Sendung (der Aufrufer beginnt dafür eine neue Sitzung, Fits)
        if (Language is { } collected && job.Document is { } document && PrinterLanguages.Resolve(document, Printer) is var other && other != collected)
            return Format(PrintStrings.Print_Service_Failed, name, Format(DeviceStrings.Device_Form_LanguageMismatch,
                string.Join(", ", new[] { collected, other }.Select(PrinterLanguages.DisplayName))));
        try
        {
            var engine = LabelDataEngine.ForJob(job, clock);
            // Spezifikation 0.3 §4.2: in der Sprache des Druckers bzw. des Etiketts (Hotfolder, Druck-API, Befehlsdateien)
            var warnings = new List<Devices.Profiles.PrintWarning>();
            var data = PrinterLanguages.WriteForPrinter(job, engine, Printer, ZplWriter.MaxJobBytes, ct, warnings);
            _jobs.Add((job, data, warnings));
            Labels += LabelsOf(job);
            if (job.Document is { } written)
            {
                Language ??= PrinterLanguages.Resolve(written, Printer);
                _bound.Add(PrinterLanguages.Bound(written));
            }
            return null;
        }
        catch (ZplException ex)
        {
            var failed = new PrintResult(false, Format(PrintStrings.Print_Service_NotPrinted, ex.Message), 0, 0);
            monitor?.Record(job, Printer, failed, null);
            return failed.Message;
        }
        catch (InsufficientMemoryException ex)
        {
            var failed = RawPrinting.Failed(name, ex.Message);
            monitor?.Record(job, Printer, failed, null);
            return failed.Message;
        }
    }

    /// <summary>Sendet alle gesammelten Aufträge in einer Sendung und hält jeden fest; ohne Aufträge nichts.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> wurde abgebrochen.</exception>
    public async Task<PrintResult> EndAsync(CancellationToken ct)
    {
        if (_jobs.Count == 0) return new PrintResult(true, "", 0, 0);
        var all = new byte[_jobs.Sum(j => (long)j.Data.Length)];
        int offset = 0;
        foreach (var (_, data, _) in _jobs)
        {
            data.CopyTo(all, offset);
            offset += data.Length;
        }
        var monitor = ProductionMonitor.Current;
        PrintResult result;
        try
        {
            // Spezifikation 0.3 §4.2: Statusabfrage und Gruppenmitglieder nach der Sprache der Daten, nicht der des Druckers
            result = await RawPrinting.SendAsync(all, Labels, Printer, platform, ct, null, Language, _bound.Count == 1 ? _bound.First() : null, settings).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            foreach (var (job, _, _) in _jobs) monitor?.RecordCancelled(job, Printer);
            _jobs.Clear();
            _bound.Clear();
            Language = null;
            throw;
        }
        foreach (var (job, data, warnings) in _jobs)
        {
            var single = result.Success ? result with { LabelCount = LabelsOf(job), ByteCount = data.Length, Warnings = warnings } : result;
            monitor?.Record(job, Printer, single, data);
        }
        _jobs.Clear();
        _bound.Clear();
        Labels = 0;
        Language = null;
        return result;
    }

    /// <summary>Etiketten eines Auftrags: Menge × Kopien (wie der Druckdienst; Kopf- und Fußetiketten zählen nicht mit).</summary>
    private static int LabelsOf(PrintJob job) => (int)Math.Min(int.MaxValue, (long)job.Quantity * job.Copies);

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
