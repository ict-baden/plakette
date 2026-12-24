// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Extensibility;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Secrets;

namespace Plakette.Core.Production;

/// <summary>Woher ein Druckauftrag kommt (für Protokoll, Nachdruck und Sondervariablen; <see cref="PrintJob.Origin"/>).</summary>
public sealed record PrintOrigin
{
    /// <summary>Herkunft.</summary>
    public ProductionSource Source { get; init; } = ProductionSource.App;

    /// <summary>Pfad der Vorlage; null = aus <see cref="DataContext.LabelFilePath"/>.</summary>
    public string? DocumentPath { get; init; }

    /// <summary>Name des Auftrags.</summary>
    public string? JobName { get; init; }

    /// <summary>Auslöser (Hotfolder, API).</summary>
    public string? Trigger { get; init; }

    /// <summary>Eingangsdatei.</summary>
    public string? DataFile { get; init; }

    /// <summary>Nachdruck: Kennung des ursprünglichen Auftrags.</summary>
    public string? ReprintOf { get; init; }

    /// <summary>Begründung des Nachdrucks.</summary>
    public string? Reason { get; init; }

    /// <summary>Spezifikation 0.3 §7 C11: der KI-Assistent, über den der Druck kam (<see cref="ProductionEvent.Agent"/>); null = keiner.</summary>
    public string? Agent { get; init; }
}

/// <summary>
/// Die Vorlage eines Drucks für Protokoll und Archiv, einmal geschrieben (<see cref="SequenceState.Printed"/>).
/// </summary>
/// <param name="Source">Die Datei des Auftrags.</param>
/// <param name="Overrides">Einstellungen nur für den Auftrag.</param>
/// <param name="Document">Die gedruckte Fassung: die Datei mit diesen Einstellungen.</param>
/// <param name="Serialized">Ihr Text (<see cref="LabelFile.Serialize"/>).</param>
/// <param name="Hash">Ihr Fingerabdruck.</param>
internal sealed record PrintedFile(LabelDocument Source, PrinterOverrides? Overrides, LabelDocument Document, string Serialized, string Hash);

/// <summary>
/// Produktionsereignisse (Spezifikation §8.2, B19 an <see cref="PrintService"/>): prüft vor jedem Druck Nur-lesen-Modus,
/// Freigabesperre, Begründung beim Nachdruck und ob das Protokoll beschreibbar ist, und hält nach jedem Druck das Ergebnis im
/// hash-verketteten Protokoll fest (mit Archiv für den Nachdruck). Dazu Speichern, Freigeben und Zurückziehen von Vorlagen.
/// </summary>
/// <remarks>
/// Die App und die Befehlszeile setzen beim Start <see cref="Current"/> aus den Einstellungen; ohne Monitor (Tests, Programme,
/// die Plakette.Core einbinden) druckt der Druckdienst ohne Prüfungen und ohne Protokoll. <see cref="Recorded"/> meldet jedes
/// Ereignis (auch ohne Protokoll), z. B. für die Seite Verlauf, die Druck-API und Formular-Aktionen.
/// </remarks>
public sealed class ProductionMonitor
{
    private static ProductionMonitor? s_current;

    /// <summary>
    /// Mit Einstellungen und Uhr; <paramref name="user"/>/<paramref name="machine"/> null = dieser Prozess,
    /// <paramref name="secrets"/> (Schlüssel von Protokoll und Freigaben) null = <see cref="PlaketteSecrets.Current"/>.
    /// </summary>
    public ProductionMonitor(ProductionSettings settings, IClock clock, string? user = null, string? machine = null, IModuleSecretStore? secrets = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(clock);
        Settings = ProductionSettings.Normalize(settings);
        Clock = clock;
        User = user ?? Signature.CurrentUser();
        Machine = machine ?? Signature.CurrentMachine();
        Secrets = secrets ?? PlaketteSecrets.Current;
        Log = new ProductionLog(Settings.ResolvedLogFolder, Secrets);
        Archive = new ProductionArchive(Settings.ResolvedLogFolder);
        Approvals = new ApprovalList(Settings.ResolvedApprovalListPath, new ApprovalTrust(Settings.ApproverKeys));
    }

    /// <summary>Geheimnisspeicher mit den Schlüsseln von Protokoll und Freigaben.</summary>
    public IModuleSecretStore Secrets { get; }

    /// <summary>Der Monitor des Programms; null = keiner (keine Prüfungen, kein Protokoll).</summary>
    public static ProductionMonitor? Current => Volatile.Read(ref s_current);

    /// <summary>Setzt den Monitor (App, Befehlszeile; Tests stellen den alten im <c>finally</c> zurück).</summary>
    /// <returns>Der Monitor davor.</returns>
    public static ProductionMonitor? Use(ProductionMonitor? monitor) => Interlocked.Exchange(ref s_current, monitor);

    /// <summary>Jedes Produktionsereignis (nach dem Eintrag ins Protokoll bzw. ohne Protokoll mit laufender Nummer 0).</summary>
    public static event Action<ProductionEvent>? Recorded;

    /// <summary>Die geltenden Einstellungen.</summary>
    public ProductionSettings Settings { get; }

    /// <summary>Die Uhr für Zeitpunkte der Einträge.</summary>
    public IClock Clock { get; }

    /// <summary>Anmeldename für die Einträge.</summary>
    public string User { get; }

    /// <summary>Rechnername für die Einträge.</summary>
    public string Machine { get; }

    /// <summary>Das Protokoll.</summary>
    public ProductionLog Log { get; }

    /// <summary>Das Archiv (Fassungen, gesendetes ZPL).</summary>
    public ProductionArchive Archive { get; }

    /// <summary>Die Freigabeliste.</summary>
    public ApprovalList Approvals { get; }

    // ================= Druck =================

    /// <summary>
    /// Darf der Auftrag gedruckt werden? null = ja, sonst der Grund (übersetzt). Ein gesperrter Druck steht als
    /// <see cref="ProductionEventKind.Blocked"/> im Protokoll.
    /// </summary>
    public string? Check(PrintJob job, PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(printer);
        var origin = job.Origin ?? new PrintOrigin();
        string? hash = Settings.ApprovalLock && job.Document is not null ? ApprovedHash(job, SafeHash(job.Document)) : null;
        string? reason = Refusal(origin.ReprintOf, origin.Reason, hash, DocumentPath(job));
        if (reason is not null)
        {
            var version = VersionOf(job);
            Write(Base(job, printer, ProductionEventKind.Blocked) with { Message = reason, TemplateHash = version?.File.Hash, Label = version?.Label });
        }
        return reason;
    }

    /// <summary>
    /// Der Fingerabdruck, nach dem die Freigabesperre fragt: Freigegeben werden ganze Dateien. Druckt ein Auftrag ein Etikett einer
    /// Datei mit mehreren (<see cref="PrintJob.Source"/>), zählt die Datei – aber nur, wenn das Etikett unverändert aus ihr stammt.
    /// </summary>
    private static string? ApprovedHash(PrintJob job, string? hash) =>
        job.Source is { } source && hash is not null && hash == SafeHash(JobPreparation.ForLabel(source.File, source.Index)) ? SafeHash(source.File) : hash;

    /// <summary>
    /// Die gedruckte Vorlage für das Protokoll. Stammt das Etikett aus einer Datei mit mehreren (<see cref="PrintJob.Source"/>), ist es
    /// die ganze Datei mit der Nummer des Etiketts: Je Etikett eine eigene Fassung legte die eingebetteten Dateien (z. B. ein PDF mit
    /// allen Seiten) jedes Mal neu ab. Einstellungen nur für diesen Auftrag stehen darin an jedem Etikett. Ein sonst geändertes
    /// Etikett steht für sich. null = keine Vorlage bzw. nicht lesbar.
    /// </summary>
    private static (PrintedFile File, int? Label)? VersionOf(PrintJob job)
    {
        if (job.Document is not { } document) return null;
        try
        {
            if (job.Source is { } source)
            {
                var overrides = job.Settings?.Overrides;
                var file = job.Sequence?.Printed is { } known && ReferenceEquals(known.Source, source.File) && Equals(known.Overrides, overrides)
                    ? known : Written(source.File, overrides, JobPreparation.ApplyOverridesToAll(source.File, overrides));
                if (job.Sequence is { } sequence) sequence.Printed = file;
                if (JobPreparation.SameContent(document, JobPreparation.ForLabel(file.Document, source.Index))) return (file, source.Index + 1);
            }
            return (Written(document, null, document), null);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException or LabelFileException)
        {
            Trace.TraceWarning($"Plakette: Fassung für das Protokoll nicht lesbar: {ex.Message}");
            return null;
        }

        static PrintedFile Written(LabelDocument source, PrinterOverrides? overrides, LabelDocument document)
        {
            string serialized = LabelFile.Serialize(document);
            return new PrintedFile(source, overrides, document, serialized, TemplateHash.Of(serialized));
        }
    }

    /// <summary>
    /// Hält einen Druck fest: Ergebnis, Menge, Drucker, Vorlage (Fassung im Archiv) und – mit
    /// <see cref="ProductionSettings.StoreValues"/> – Eingaben und gesendetes ZPL.
    /// </summary>
    /// <returns>Ein Hinweis, wenn der Eintrag nicht geschrieben werden konnte (übersetzt), sonst null.</returns>
    public string? Record(PrintJob job, PrinterDefinition printer, PrintResult result, byte[]? sent)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(result);
        var origin = job.Origin ?? new PrintOrigin();
        var kind = KindOf(result, origin.ReprintOf is null ? ProductionEventKind.Printed : ProductionEventKind.Reprinted);
        var version = VersionOf(job);
        var (values, starts) = InputsOf(job);
        var entry = Base(job, printer, kind) with
        {
            Id = ProductionLog.NewId(),
            TemplateHash = version?.File.Hash,
            Label = version?.Label,
            Success = result.Success,
            Labels = result.LabelCount,
            Bytes = result.ByteCount,
            Message = result.Message,
            Values = Settings.StoreValues ? values : null,
            CounterStarts = Settings.StoreValues && starts.Count > 0 ? starts : null,
            // Spezifikation 0.3 §4.4: Profilwarnungen des Drucks
            Warnings = result.Warnings is { Count: > 0 } warnings ? [.. warnings.Select(w => w.ToString())] : null,
            // C13: Sprache der Daten für den Nachdruck
            Language = LanguageKey(job, printer),
        };
        return Store(entry, version?.File.Serialized, result.Success ? sent : null);
    }

    /// <summary>
    /// Eingaben und Startwerte eines Auftrags. Ein gemerkter Zähler, der nach dem Startwert fragt, zählt ohne Eingabe weiter: Dann steht
    /// die Nummer dabei, mit der er begann (zum Zeitpunkt des Auftrags: Das Rücksetzen um Mitternacht kann seither fällig sein).
    /// </summary>
    private (IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, long> Starts) InputsOf(PrintJob job)
    {
        var values = new Dictionary<string, string>(job.PromptValues ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        var starts = new Dictionary<string, long>(job.CounterStarts ?? new Dictionary<string, long>(), StringComparer.OrdinalIgnoreCase);
        foreach (var counter in (job.Document?.Variables ?? []).OfType<CounterVariable>().Where(c => c is { RememberLastValue: true, PromptForStart: true, Name.Length: > 0 }))
        {
            if (values.ContainsKey(counter.Name) || starts.ContainsKey(counter.Name)) continue;
            string first = LabelDataEngine.InitialValue(counter, job.Data?.Remembered, job.Data?.JobTime ?? Clock.Now);
            if (counter.Mode != CounterMode.Numeric) values[counter.Name] = first;
            else if (long.TryParse(first, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)) starts[counter.Name] = number;
        }
        return (values, starts);
    }

    /// <summary>Hält einen abgebrochenen Druck fest.</summary>
    public string? RecordCancelled(PrintJob job, PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(printer);
        var version = VersionOf(job);
        return Store(Base(job, printer, ProductionEventKind.Cancelled) with
        {
            Id = ProductionLog.NewId(),
            TemplateHash = version?.File.Hash,
            Label = version?.Label,
            Message = PrintStrings.Print_Page_PrintCancelled,
        }, version?.File.Serialized, null);
    }

    /// <summary>
    /// Darf ein Nachdruck des Eintrags gesendet werden (Nur-lesen, Begründung, Freigabe der damaligen Fassung)? null = ja.
    /// Ein gesperrter Nachdruck steht als <see cref="ProductionEventKind.Blocked"/> im Protokoll.
    /// </summary>
    public string? CheckReprint(ProductionEvent original, PrinterDefinition printer, string? reason)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(printer);
        string? refusal = Refusal(original.Id, reason, original.TemplateHash, original.Template);
        if (refusal is not null) Write(ReprintBase(original, printer, reason, ProductionEventKind.Blocked) with { Message = refusal });
        return refusal;
    }

    /// <summary>Hält einen Nachdruck aus dem Archiv fest.</summary>
    public string? RecordReprint(ProductionEvent original, PrinterDefinition printer, string? reason, PrintResult result, byte[]? sent)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(result);
        var entry = ReprintBase(original, printer, reason, KindOf(result, ProductionEventKind.Reprinted)) with
        {
            Id = ProductionLog.NewId(),
            Success = result.Success,
            Labels = result.LabelCount,
            Bytes = result.ByteCount,
            Message = result.Message,
        };
        return Store(entry, null, result.Success ? sent : null);
    }

    /// <summary>
    /// SEC-007: Dürfen Rohdaten ohne Vorlage gesendet werden (Formularaktionen „eigene Befehle“, „Daten an Drucker senden“)?
    /// Nur-lesen sperrt sie, die Freigabesperre auch – Rohdaten haben keine freigegebene Fassung. null = ja; ein gesperrter
    /// Druck steht als <see cref="ProductionEventKind.Blocked"/> im Protokoll.
    /// </summary>
    public string? CheckRaw(PrinterDefinition printer, ProductionSource source, string? jobName)
    {
        ArgumentNullException.ThrowIfNull(printer);
        string? reason = Refusal(null, null, null, null);
        if (reason is not null) Write(RawBase(printer, source, jobName, ProductionEventKind.Blocked) with { Message = reason });
        return reason;
    }

    /// <summary>SEC-007: Hält das Senden von Rohdaten ohne Vorlage fest (mit Archiv der Daten wie bei einem Druck).</summary>
    public string? RecordRaw(PrinterDefinition printer, ProductionSource source, string? jobName, PrintResult result, byte[]? sent)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(result);
        var entry = RawBase(printer, source, jobName, KindOf(result, ProductionEventKind.Printed)) with
        {
            Id = ProductionLog.NewId(),
            Success = result.Success,
            Labels = result.LabelCount,
            Bytes = result.ByteCount,
            Message = result.Message,
        };
        return Store(entry, null, result.Success ? sent : null);
    }

    private ProductionEvent RawBase(PrinterDefinition printer, ProductionSource source, string? jobName, ProductionEventKind kind) => new()
    {
        Time = Clock.Now,
        Kind = kind,
        Source = source,
        User = User,
        Machine = Machine,
        Printer = PrinterName(printer),
        PrinterKind = printer.Kind.ToString().ToLowerInvariant(),
        PrinterAddress = printer.Address,
        JobName = jobName,
    };

    // ================= Vorlagen =================

    /// <summary>
    /// Hält das Speichern einer Vorlage fest (Änderungsprotokoll, IC-613): Fassung davor und danach, Änderungen dazwischen.
    /// </summary>
    /// <param name="path">Wohin gespeichert wurde.</param>
    /// <param name="after">Die gespeicherte Fassung.</param>
    /// <param name="before">Die Fassung davor (Text von <see cref="LabelFile.Serialize"/>); null = neue Vorlage.</param>
    /// <param name="source">Herkunft (App, Bibliothek …).</param>
    /// <returns>Ein Hinweis, wenn der Eintrag nicht geschrieben werden konnte, sonst null.</returns>
    public string? RecordSaved(string path, LabelDocument after, string? before, ProductionSource source = ProductionSource.App)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(after);
        string serialized = LabelFile.Serialize(after);
        string hash = TemplateHash.Of(serialized);
        string? previous = before is null ? null : TemplateHash.Of(before);
        if (previous == hash) return null;
        LabelDocument? old = null;
        if (before is not null)
        {
            try { old = LabelFile.Deserialize(before); }
            catch (LabelFileException) { old = null; }
        }
        var entry = new ProductionEvent
        {
            Id = ProductionLog.NewId(),
            Time = Clock.Now,
            Kind = ProductionEventKind.Saved,
            Source = source,
            User = User,
            Machine = Machine,
            Template = Library.ServerFiles.DisplayPath(Path.GetFullPath(path)),
            TemplateHash = hash,
            PreviousHash = previous,
            Success = true,
            Changes = TemplateDiff.Compare(old, after),
        };
        if (Settings.LogEnabled)
        {
            try
            {
                if (before is not null && previous is not null) Archive.StoreTemplate(previous, before);
            }
            catch (ProductionException ex)
            {
                Trace.TraceWarning($"Plakette: Fassung vor dem Speichern nicht archiviert: {ex.Message}");
            }
        }
        return Store(entry, serialized, null);
    }

    /// <summary>
    /// Gibt eine Fassung frei (E-Signatur light): <paramref name="confirmation"/> muss der Anmeldename sein; mit
    /// <see cref="ProductionSettings.FourEyes"/> darf nicht freigeben, wer die Fassung zuletzt gespeichert hat.
    /// </summary>
    /// <exception cref="ProductionException">Bestätigung falsch, Vier-Augen verletzt, Liste oder Protokoll nicht beschreibbar.</exception>
    public Approval Approve(string path, LabelDocument document, string confirmation, string comment, ProductionSource source = ProductionSource.App)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(document);
        if (!Signature.Confirms(confirmation, User)) throw new ProductionException(Format(ProductionStrings.Production_Approval_SignatureWrong, User));
        string serialized = LabelFile.Serialize(document);
        string hash = TemplateHash.Of(serialized);
        if (Settings.FourEyes && LastEditor(hash) is { } editor && string.Equals(editor, User, StringComparison.OrdinalIgnoreCase))
            throw new ProductionException(Format(ProductionStrings.Production_Approval_FourEyes, User));
        if (Settings.LogEnabled && !Log.CanAppend(out var problem)) throw new ProductionException(problem!);
        var now = Clock.Now;
        var request = new Approval
        {
            Hash = hash,
            Name = Path.GetFileName(Library.ServerFiles.DisplayPath(path)),
            Path = Library.ServerFiles.DisplayPath(Path.GetFullPath(path)),
            ApprovedBy = User,
            ApprovedAt = now,
            Machine = Machine,
            Comment = comment?.Trim() ?? "",
        };
        // SEC-008: signieren; mit Ankern in der Richtlinie muss der eigene Schlüssel einer davon sein
        request = ApprovalSigning.Sign(request, Secrets);
        if (Approvals.Trust.HasAnchors && Approvals.Trust.Check(request) != ApprovalState.Trusted)
            throw new ProductionException(request.Signature is null ? ProductionStrings.Production_Approval_KeyMissing
                : Format(ProductionStrings.Production_Approval_KeyNotTrusted, request.KeyId));
        var approval = Approvals.Add(request);
        // Nur eine neue Freigabe kommt ins Protokoll (eine schon gültige bleibt, wie sie ist)
        if (ReferenceEquals(approval, request))
            Store(new ProductionEvent
            {
                Id = ProductionLog.NewId(),
                Time = now,
                Kind = ProductionEventKind.Approved,
                Source = source,
                User = User,
                Machine = Machine,
                Template = Library.ServerFiles.DisplayPath(Path.GetFullPath(path)),
                TemplateHash = hash,
                Comment = approval.Comment,
                Success = true,
            }, serialized, null);
        return approval;
    }

    /// <summary>Zieht die Freigabe einer Fassung zurück (mit Grund und Bestätigung wie beim Freigeben).</summary>
    /// <returns>Die zurückgezogene Freigabe; null = die Fassung war nicht freigegeben.</returns>
    /// <exception cref="ProductionException">Bestätigung falsch, Grund fehlt, Liste oder Protokoll nicht beschreibbar.</exception>
    public Approval? Revoke(string hash, string confirmation, string reason, ProductionSource source = ProductionSource.App)
    {
        ArgumentNullException.ThrowIfNull(hash);
        if (!Signature.Confirms(confirmation, User)) throw new ProductionException(Format(ProductionStrings.Production_Approval_SignatureWrong, User));
        if (string.IsNullOrWhiteSpace(reason)) throw new ProductionException(ProductionStrings.Production_Approval_ReasonMissing);
        var revoked = Approvals.Revoke(hash, User, Clock.Now, reason.Trim());
        if (revoked is not null)
            Store(new ProductionEvent
            {
                Id = ProductionLog.NewId(),
                Time = revoked.RevokedAt ?? Clock.Now,
                Kind = ProductionEventKind.Revoked,
                Source = source,
                User = User,
                Machine = Machine,
                Template = revoked.Path,
                TemplateHash = revoked.Hash,
                Reason = revoked.RevokeReason,
                Success = true,
            }, null, null);
        return revoked;
    }

    /// <summary>Hält ein Ereignis der Automatisierung fest (Hotfolder/API gestartet, beendet, Datei verarbeitet bzw. gescheitert).</summary>
    public string? RecordAutomation(ProductionSource source, string trigger, string message, bool success, string? dataFile = null) =>
        Store(new ProductionEvent
        {
            Id = ProductionLog.NewId(),
            Time = Clock.Now,
            Kind = ProductionEventKind.Automation,
            Source = source,
            User = User,
            Machine = Machine,
            Trigger = trigger,
            DataFile = dataFile,
            Message = message,
            Success = success,
        }, null, null);

    /// <summary>Hält den Export eines Prüfberichts fest.</summary>
    public string? RecordExport(string target, string message, ProductionSource source) =>
        Store(new ProductionEvent
        {
            Id = ProductionLog.NewId(),
            Time = Clock.Now,
            Kind = ProductionEventKind.Exported,
            Source = source,
            User = User,
            Machine = Machine,
            DataFile = target,
            Message = message,
            Success = true,
        }, null, null);

    /// <summary>Wer die Fassung zuletzt gespeichert hat (aus dem Protokoll); null = unbekannt.</summary>
    public string? LastEditor(string hash)
    {
        try
        {
            return Log.Read().LastOrDefault(e => e.Kind == ProductionEventKind.Saved && string.Equals(e.TemplateHash, hash, StringComparison.OrdinalIgnoreCase))?.User;
        }
        catch (ProductionException)
        {
            return null;
        }
    }

    // ================= intern =================

    private string? Refusal(string? reprintOf, string? reason, string? hash, string? path)
    {
        if (Settings.ReadOnly) return ProductionStrings.Production_Check_ReadOnly;
        if (reprintOf is not null && Settings.ReprintReasonRequired && string.IsNullOrWhiteSpace(reason))
            return ProductionStrings.Production_Check_ReasonMissing;
        if (Settings.ApprovalLock)
        {
            string name = path is { Length: > 0 } ? Path.GetFileName(path) : Strings.App_Document_Untitled;
            if (hash is null) return Format(ProductionStrings.Production_Check_NotApproved, name, "");
            try
            {
                if (!Approvals.IsApproved(hash))
                    return Approvals.Trust.HasAnchors && Approvals.FindAny(hash) is not null
                        ? Format(ProductionStrings.Production_Check_NotSigned, name, TemplateHash.Short(hash))
                        : NotApproved(name, hash, path);
            }
            catch (ProductionException ex)
            {
                return ex.Message;
            }
        }
        if (Settings.LogEnabled && !Log.CanAppend(out var problem)) return Format(ProductionStrings.Production_Check_LogUnavailable, problem);
        return null;
    }

    /// <summary>
    /// UX-014: Meldung der Freigabesperre – liegt die Vorlage in einer Vorlagenbibliothek, mit der Versionsnummer statt des
    /// Fingerabdrucks und dem Ausweg (freigegebene Version drucken bzw. diese freigeben); sonst mit dem Fingerabdruck.
    /// </summary>
    public static string NotApproved(string name, string hash, string? path)
    {
        try
        {
            if (path is { Length: > 0 } && LibraryVersionOf(path, hash) is { } found)
                return found.Approved is { } approved
                    ? Format(ProductionStrings.Production_Check_NotApprovedVersion, name, found.Version, approved, found.Relative)
                    : Format(ProductionStrings.Production_Check_NotApprovedNoVersion, name, found.Version);
        }
        catch (Exception ex) when (ex is Library.LibraryException or IOException or UnauthorizedAccessException or LabelFileException)
        {
            Trace.TraceInformation($"Plakette: Version für die Freigabesperre nicht ermittelt: {ex.Message}");
        }
        return Format(ProductionStrings.Production_Check_NotApproved, name, TemplateHash.Short(hash));
    }

    /// <summary>Version der Fassung <paramref name="hash"/> in der Bibliothek um <paramref name="path"/> und die freigegebene Version; null = keine Bibliothek.</summary>
    private static (int? Version, int? Approved, string Relative)? LibraryVersionOf(string path, string hash)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        while (folder is not null && !Library.TemplateLibrary.IsLibrary(folder)) folder = Path.GetDirectoryName(folder);
        if (folder is null) return null;
        var library = Library.TemplateLibrary.Open(folder, Library.LibraryUser.Current());
        if (library.RelativeOf(Path.GetFullPath(path)) is not { } relative) return null;
        var entry = library.Get(relative);
        int? version = null;
        foreach (var v in entry.Versions.OrderByDescending(v => v.Number))
            if (string.Equals(TemplateHash.Of(library.LoadVersion(relative, v.Number)), hash, StringComparison.Ordinal)) { version = v.Number; break; }
        return (version ?? entry.Latest?.Number, library.ApprovedVersion(relative)?.Number, relative);
    }

    /// <summary>
    /// UX-007: Art des Eintrags für alle Sendewege gleich – gescheitert, gesendet aber vom Drucker nicht bestätigt (keine
    /// Antwort bzw. Fehler nach dem Senden: „Gesendet (nicht bestätigt)“, nie „gedruckt“) oder <paramref name="confirmed"/>.
    /// </summary>
    private static ProductionEventKind KindOf(PrintResult result, ProductionEventKind confirmed) =>
        !result.Success ? ProductionEventKind.Failed
        : result.PrinterState is Printing.Jobs.PrinterState.Unknown or Printing.Jobs.PrinterState.Error ? ProductionEventKind.Sent
        : confirmed;

    private ProductionEvent Base(PrintJob job, PrinterDefinition printer, ProductionEventKind kind)
    {
        var origin = job.Origin ?? new PrintOrigin();
        string? path = DocumentPath(job);
        return new ProductionEvent
        {
            Time = Clock.Now,
            Kind = kind,
            Source = origin.Source,
            User = User,
            Machine = Machine,
            Template = path is null ? null : Library.ServerFiles.DisplayPath(path),
            Printer = PrinterName(printer),
            PrinterKind = printer.Kind.ToString().ToLowerInvariant(),
            PrinterAddress = printer.Address,
            Quantity = job.Quantity,
            Copies = job.Copies,
            JobName = origin.JobName ?? job.Document?.Setup?.Print?.JobName,
            Trigger = origin.Trigger,
            DataFile = origin.DataFile,
            ReprintOf = origin.ReprintOf,
            Reason = origin.Reason,
            // Spezifikation 0.3 §7 C11: Kennzeichnung „über KI“
            Agent = origin.Agent,
        };
    }

    /// <summary>
    /// Die Sprache, in der ein Etikett an einen einzelnen Drucker ging (Schlüssel des Katalogs); null bei einer Gruppe (welches
    /// Mitglied gedruckt hat, steht nicht im Protokoll) und bei einem Drucker, der das Etikett nicht drucken kann.
    /// </summary>
    private static string? LanguageKey(PrintJob job, PrinterDefinition printer)
    {
        if (job.Document is not { } document || printer.Kind == PrinterKind.Group || printer.FromNewerVersion || !Enum.IsDefined(printer.Language)) return null;
        if (PrinterLanguages.Conflict(document, printer) is not null) return null;
        return PrinterLanguageCatalog.Find(PrinterLanguages.Resolve(document, printer))?.Key;
    }

    private ProductionEvent ReprintBase(ProductionEvent original, PrinterDefinition printer, string? reason, ProductionEventKind kind) => new()
    {
        Time = Clock.Now,
        Kind = kind,
        Source = original.Source == ProductionSource.CommandLine ? ProductionSource.CommandLine : ProductionSource.App,
        User = User,
        Machine = Machine,
        Template = original.Template,
        TemplateHash = original.TemplateHash,
        Label = original.Label,
        Printer = PrinterName(printer),
        PrinterKind = printer.Kind.ToString().ToLowerInvariant(),
        PrinterAddress = printer.Address,
        Quantity = original.Quantity,
        Copies = original.Copies,
        JobName = original.JobName,
        ReprintOf = original.Id,
        Reason = reason?.Trim(),
        Values = original.Values,
        CounterStarts = original.CounterStarts,
        // Ein Nachdruck sendet dieselben Daten: dieselbe Sprache
        Language = original.Language,
    };

    /// <summary>Archiviert Fassung und ZPL, schreibt den Eintrag und meldet ihn.</summary>
    /// <param name="entry">Der Eintrag.</param>
    /// <param name="serialized">Der Text der Fassung mit <see cref="ProductionEvent.TemplateHash"/>; null = keine.</param>
    /// <param name="sent">Die gesendeten Daten; null = keine.</param>
    private string? Store(ProductionEvent entry, string? serialized, byte[]? sent)
    {
        string? warning = null;
        if (Settings.LogEnabled)
        {
            try
            {
                if (serialized is not null && entry.TemplateHash is { } hash) Archive.StoreTemplate(hash, serialized);
                if (sent is not null && Settings.StoreValues)
                    entry = entry with
                    {
                        Archive = Archive.StoreJob(entry.Id, entry.Time, sent),
                        ArchiveHash = Convert.ToHexStringLower(SHA256.HashData(sent)),
                    };
            }
            catch (ProductionException ex)
            {
                warning = ex.Message;
            }
        }
        return Write(entry) ?? warning;
    }

    private string? Write(ProductionEvent entry)
    {
        string? warning = null;
        if (Settings.LogEnabled)
        {
            try
            {
                entry = Log.Append(entry);
            }
            catch (ProductionException ex)
            {
                Trace.TraceWarning($"Plakette: Eintrag nicht ins Druckprotokoll geschrieben: {ex.Message}");
                warning = Format(ProductionStrings.Production_Log_NotRecorded, ex.Message);
            }
        }
        try
        {
            Recorded?.Invoke(entry);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Ein Beobachter darf den Druck nie scheitern lassen
            Trace.TraceWarning($"Plakette: Beobachter eines Produktionsereignisses gescheitert: {ex.Message}");
        }
        return warning;
    }

    private static string? DocumentPath(PrintJob job)
    {
        string? path = job.Origin?.DocumentPath ?? job.Data?.LabelFilePath;
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    private static string? SafeHash(LabelDocument document)
    {
        try { return TemplateHash.Of(document); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException) { return null; }
    }

    private static string PrinterName(PrinterDefinition printer) =>
        string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name;

    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
