// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;

namespace Plakette.Core.Printing.Languages;

/// <summary>
/// Die Druckersprachen von Plakette (B17, Spezifikation 0.3 §4.2): Anzeigenamen, Dateiendungen, welche Sprache ein Auftrag
/// spricht, und das Erzeugen der Daten in dieser Sprache. Alles Sprachabhängige kommt aus dem
/// <see cref="PrinterLanguageCatalog"/>. ZPL schreibt <see cref="ZplWriter"/> (im Grafikmodus <see cref="ZplGraphicWriter"/>),
/// die übrigen Rohsprachen ihr Erzeuger (<see cref="LanguageWriter"/>); Raster geht über <see cref="Raster.RasterPrinting"/>
/// an einen Systemdrucker oder in eine PDF-Datei. Jeder Druckweg außer den ausdrücklichen ZPL-Wegen (<c>/zpl</c> der
/// Druck-API, Abruf aus dem Druckerspeicher) erzeugt seine Daten hier (§4.2 „Ein Weg für alle Druckwege“).
/// </summary>
public static class PrinterLanguages
{
    /// <summary>Die gedruckten Sprachen in der Reihenfolge der Auswahllisten (ohne die „noch nicht gedruckten“, §4.1).</summary>
    public static IReadOnlyList<PrinterLanguage> All => [.. PrinterLanguageCatalog.Implemented.Select(i => i.Language)];

    /// <summary>
    /// Anzeigename in der Sprache der Oberfläche; ein Wert, den diese Plakette nicht kennt, heißt „Druckersprache unbekannt
    /// – mit neuerer Plakette eingerichtet“ (§5.3).
    /// </summary>
    public static string DisplayName(PrinterLanguage language) =>
        PrinterLanguageCatalog.Find(language)?.DisplayName() ?? DeviceStrings.Device_Language_FromNewerVersion;

    /// <summary>Übliche Dateiendung für „Druck in Datei“ (mit Punkt); Raster schreibt PDF, Unbekanntes „.zpl“.</summary>
    public static string Extension(PrinterLanguage language) => PrinterLanguageCatalog.Find(language)?.Extension ?? ZplLanguage.Info.Extension;

    /// <summary>Name des Dateityps für den Speichern-Dialog von „Druck in Datei“ (Unbekanntes wie ZPL).</summary>
    public static string FileTypeName(PrinterLanguage language) => (PrinterLanguageCatalog.Find(language) ?? ZplLanguage.Info).FileTypeName();

    /// <summary>Sendet die Sprache Rohdaten (alles außer Raster)?</summary>
    public static bool IsRaw(PrinterLanguage language) => PrinterLanguageCatalog.Find(language)?.Raw ?? true;

    /// <summary>
    /// Wie die Daten von „Druck in Datei“ in dieser Sprache heißen (Meldungen, Knopf, Fortschritt): der Name der Rohsprache
    /// (z. B. „EPL2“), für Raster „PDF“ – Raster schreibt in eine Datei immer PDF.
    /// </summary>
    public static string DataName(PrinterLanguage language) => IsRaw(language) ? DisplayName(language) : DeviceStrings.Device_File_Pdf;

    /// <summary>
    /// Erfolgsmeldung von „Druck in Datei“: wie in 0.2 bei ZPL, sonst mit dem Namen der geschriebenen Daten
    /// (<see cref="DataName"/>), damit nie „als ZPL“ dasteht, wenn EPL2 oder PDF geschrieben wurde.
    /// </summary>
    public static string SavedMessage(long labels, string path, PrinterLanguage language) =>
        language == PrinterLanguage.Zpl
            ? Format(PrintStrings.Print_Service_Saved, labels, path)
            : Format(DeviceStrings.Device_File_Saved, labels, path, DataName(language));

    /// <summary>
    /// SEC-038, Spezifikation 0.3 §4.2, §10.4: Ob ein mitten im Datenstrom abgebrochener Auftrag mit Daten in
    /// <paramref name="language"/> mit dem ZPL-Befehl <c>~JA</c> (Cancel All) verworfen werden darf – nur bei ZPL-Daten; ein
    /// Gerät einer anderen Sprache bekommt nie ZPL.
    /// </summary>
    internal static bool DiscardsWithZpl(PrinterLanguage language) => language == PrinterLanguage.Zpl;

    /// <summary>
    /// Überschrift der Fehlerliste, wenn keine Druckdaten in <paramref name="language"/> geschrieben wurden (<c>umwandeln</c>):
    /// für ZPL der Text aus 0.2 („Es wurde kein ZPL geschrieben“), sonst sprachneutral.
    /// </summary>
    public static string NotWrittenHeader(PrinterLanguage language) =>
        language == PrinterLanguage.Zpl ? CliStrings.Cli_NotConverted : DeviceStrings.Device_Cli_NotConverted;

    /// <summary>
    /// Spezifikation 0.3 §5.3, §7 C1 Abnahme 7: Warum an <paramref name="printer"/> nichts gesendet werden darf – auch keine
    /// fertigen Daten (Nachdruck aus dem Verlauf, Rohdaten der Formulare, Hotfolder, Druck-API): Ein Eintrag mit einer
    /// Sprache, die diese Plakette nicht kennt (mit neuerer Plakette eingerichtet), druckt nie; eine bekannte, aber noch
    /// nicht gedruckte Sprache (z. B. cab JScript vor C2) bekommt nichts, schon gar kein ZPL. null = darf senden.
    /// Gruppen haben keine eigene Sprache; ihre Mitglieder werden einzeln geprüft.
    /// </summary>
    public static string? SendRefusal(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (printer.FromNewerVersion) return DeviceStrings.Device_Language_FromNewerVersion;
        if (printer.Kind == PrinterKind.Group) return null;
        return PrinterLanguageCatalog.IsImplemented(printer.Language) ? null : Format(PrintStrings.Print_Zpl_SettingNotYetSupported, "setup.printer.language");
    }

    /// <summary>
    /// Die Sprache, in der ein Etikett an einen Drucker geht: Der Drucker spricht, was in seiner Einrichtung steht; ein
    /// Drucker mit ZPL (Standard) übernimmt die Sprache des Etiketts. Raster gilt, wenn Drucker oder Etikett Raster
    /// verlangen. Verlangen Drucker und Etikett zwei verschiedene Rohsprachen, ist das ein Fehler (<see cref="Conflict"/>).
    /// </summary>
    public static PrinterLanguage Resolve(LabelDocument document, PrinterDefinition? printer)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Resolve(Bound(document), printer?.Language ?? PrinterLanguage.Zpl);
    }

    /// <summary>Die Sprache, die ein Etikett bindet (<c>setup.printer.language</c>; ohne Angabe ZPL).</summary>
    public static PrinterLanguage Bound(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Setup?.Printer?.Language ?? PrinterLanguage.Zpl;
    }

    /// <summary>Wie <see cref="Resolve(LabelDocument, PrinterDefinition?)"/> aus der Bindung des Etiketts und der Sprache des Druckers.</summary>
    private static PrinterLanguage Resolve(PrinterLanguage label, PrinterLanguage device)
    {
        if (device == PrinterLanguage.Raster || label == PrinterLanguage.Raster) return PrinterLanguage.Raster;
        return device == PrinterLanguage.Zpl ? label : device;
    }

    /// <summary>
    /// Die Sprache, die <paramref name="printer"/> unabhängig vom Etikett spricht; null = ZPL (Standard), er übernimmt die
    /// Sprache des Etiketts (<see cref="Resolve(LabelDocument, PrinterDefinition?)"/>).
    /// </summary>
    public static PrinterLanguage? Fixed(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return printer.Language == PrinterLanguage.Zpl ? null : printer.Language;
    }

    /// <summary>
    /// Spezifikation 0.3 §4.2, §10.4: Dürfen fertige Druckdaten in <paramref name="data"/> an <paramref name="printer"/> gehen?
    /// Der Drucker bekäme ein Etikett mit der Bindung <paramref name="label"/> in der aufgelösten Sprache
    /// (<see cref="Resolve(LabelDocument, PrinterDefinition?)"/>; ohne Bindung – Rohdaten ohne Etikett – in seiner eigenen);
    /// nur wenn das die Sprache der Daten ist, gehen sie hin. So bekommt etwa ein EPL2-Mitglied einer Gruppe nie die ZPL-Daten,
    /// die für die Gruppe erzeugt wurden. null = darf; sonst der Grund (übersetzt). Ohne Sprache der Daten wird nicht geprüft;
    /// Gruppen haben keine eigene Sprache, ihre Mitglieder werden einzeln geprüft.
    /// </summary>
    public static string? DataRefusal(PrinterDefinition printer, PrinterLanguage? data, PrinterLanguage? label)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (data is not { } bytes || printer.Kind == PrinterKind.Group) return null;
        var expected = label is { } bound ? Resolve(bound, printer.Language) : printer.Language;
        return expected == bytes ? null
            : Format(DeviceStrings.Device_Language_DataMismatch, DataName(bytes), string.IsNullOrWhiteSpace(printer.Name) ? printer.Address ?? "" : printer.Name, DisplayName(expected));
    }

    /// <summary>
    /// Geht das Etikett an <paramref name="printer"/> (null = Datei bzw. ohne Drucker) als ZPL? Nur dann dürfen ausdrückliche
    /// ZPL-Zusätze eines Druckwegs (z. B. Metadaten als <c>^FX</c>, leere Etiketten vorweg mit <c>^PQ</c>) in den Auftrag –
    /// in jeder anderen Sprache wäre es ein Gemisch zweier Sprachen (§4.2).
    /// </summary>
    public static bool SendsZpl(LabelDocument document, PrinterDefinition? printer) => Resolve(document, printer) == PrinterLanguage.Zpl;

    /// <summary>
    /// Spezifikation 0.3 §4.4: die Profilwarnungen, die ein Druck von <paramref name="document"/> auf <paramref name="printer"/>
    /// erwarten lässt – für die Druckprüfung vor dem Senden (Seite Drucken). Ausgelassene Einstellungen des Profils
    /// (<c>print.profileOmitted</c>) in jeder Rohsprache; beim ZPL-Erzeuger dazu <c>print.profileUnchecked</c>, wenn das Profil
    /// Hinweise, aber keine vollständige Befehlsliste hat. Die Befehlsprüfung der erzeugten Bytes (C5) kommt erst beim Druck.
    /// Davor die Hinweise zu eingelegtem Material und Druckbreite (<see cref="MediaFit"/>).
    /// </summary>
    public static IReadOnlyList<PrintWarning> ExpectedWarnings(LabelDocument document, PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(printer);
        if (Conflict(document, printer) is not null) return [];
        var language = Resolve(document, printer);
        if (!IsRaw(language) || !PrinterLanguageCatalog.IsImplemented(language)) return [];
        var profile = PrinterProfiles.For(printer);
        List<PrintWarning> warnings = [.. MediaFit.Check(document, printer), .. ProfileWarnings.Omitted(document, profile)];
        bool zplWriter = language == PrinterLanguage.Zpl && document.Setup?.Printer?.WholeLabelAsGraphic != true;
        if (zplWriter && profile.Notes is { SupportedZplCommands: null }) warnings.Add(ProfileWarnings.UncheckedWarning());
        return warnings;
    }

    /// <summary>
    /// Warum das Etikett nicht an diesen Drucker gehen kann (übersetzt), sonst null. Ein Drucker mit einer Sprache, die diese
    /// Plakette nicht kennt (eingerichtet mit einer neueren Version, §5.3), druckt nie.
    /// </summary>
    public static string? Conflict(LabelDocument document, PrinterDefinition? printer)
    {
        ArgumentNullException.ThrowIfNull(document);
        var label = Bound(document);
        var device = printer?.Language ?? PrinterLanguage.Zpl;
        if (!Enum.IsDefined(device)) return DeviceStrings.Device_Language_FromNewerVersion;
        if (!Enum.IsDefined(label)) return DeviceStrings.Device_Language_Unknown;
        if (label != PrinterLanguage.Zpl && device != PrinterLanguage.Zpl && label != device
            && label != PrinterLanguage.Raster && device != PrinterLanguage.Raster)
            return Format(DeviceStrings.Device_Language_Conflict, DisplayName(label), printer?.Name ?? "", DisplayName(device));
        if (Resolve(document, printer) == PrinterLanguage.Raster && printer is { Kind: not (PrinterKind.System or PrinterKind.File) })
            return Format(DeviceStrings.Device_Language_RasterNeedsSystem, printer.Name);
        return null;
    }

    /// <summary>
    /// Die ausdrücklichen ZPL-Wege (<c>/zpl</c> der Druck-API, Abruf aus dem Druckerspeicher, §4.2) drucken nur Etiketten
    /// ohne Bindung an eine andere Sprache; sonst bricht der Weg mit <c>setup.printer.language</c> ab.
    /// </summary>
    /// <exception cref="ZplException">Das Etikett bindet eine andere Sprache als ZPL.</exception>
    public static void RequireZpl(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if ((document.Setup?.Printer?.Language ?? PrinterLanguage.Zpl) != PrinterLanguage.Zpl) throw NotPrinted("setup.printer.language");
    }

    /// <summary>
    /// Die Daten eines Auftrags in einer Rohsprache (wie <see cref="ZplWriter.WriteJob(PrintJob, IClock)"/>: Menge, Kopien
    /// und Daten geprüft, ohne Zähler ein Block mit allen Etiketten, sonst ein Block je Etikett).
    /// </summary>
    /// <exception cref="ZplException">Menge, Kopien, Daten, Einrichtung, Größe oder ein Objekt ungültig, Sprache noch nicht gedruckt (übersetzte Meldungen).</exception>
    /// <exception cref="ArgumentException"><paramref name="language"/> ist Raster (dafür gibt es keine Rohdaten).</exception>
    public static byte[] WriteJob(PrintJob job, IClock clock, PrinterLanguage language)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(job.Document);
        return WriteJobBytes(job, LabelDataEngine.ForJob(job, clock), language, ZplWriter.MaxJobBytes, CancellationToken.None);
    }

    /// <summary>Auftragseinstellungen von B10, die nur der ZPL-Erzeuger umsetzt, brechen in den anderen Sprachen ab.</summary>
    internal static void CheckJobSettings(PrintJob job)
    {
        var unsupported = Rendering.PrintSupport.UnsupportedJob(job.Settings);
        if (unsupported.Count > 0)
            throw new ZplException(unsupported.Select(p => new DataError(null, null, Format(PrintStrings.Print_Zpl_SettingNotYetSupported, p))).ToList());
    }

    /// <summary>
    /// Wie <see cref="WriteJob"/>, mit schon angelegter Daten-Engine, Obergrenze und Abbruch zwischen den Blöcken. Mit
    /// <paramref name="profile"/> (Drucker des Auftrags) kommen die Profilwarnungen (§4.4: <c>print.profileOmitted</c>,
    /// <c>print.profileUnchecked</c>) nach <paramref name="warnings"/>; ohne Profil ist die Ausgabe wie in 0.2.
    /// </summary>
    /// <exception cref="ZplException">Wie <see cref="WriteJob"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="language"/> ist Raster.</exception>
    internal static byte[] WriteJobBytes(PrintJob job, LabelDataEngine engine, PrinterLanguage language, long maxBytes, CancellationToken ct,
        Action<int>? beforeBlock = null, PrinterProfile? profile = null, ICollection<PrintWarning>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(engine);
        var info = Info(language);
        if (!info.Raw) throw new ArgumentException(DeviceStrings.Device_Language_NotRaw, nameof(language));
        if (language == PrinterLanguage.Zpl && job.Document.Setup?.Printer?.WholeLabelAsGraphic != true)
            return ZplWriter.WriteJobBytes(job, engine, maxBytes, ct, beforeBlock, profile, warnings);
        if (job.Quantity is < 1 or > ZplWriter.MaxQuantity)
            throw ZplException.General(Format(PrintStrings.Print_Zpl_QuantityInvalid, job.Quantity, ZplWriter.MaxQuantity));
        if (job.Copies is < 1 or > ZplWriter.MaxCopies)
            throw ZplException.General(Format(PrintStrings.Print_Zpl_CopiesInvalid, job.Copies, ZplWriter.MaxCopies));
        CheckJobSettings(job);
        var errors = engine.Validate(job.Quantity);
        if (errors.Count > 0) throw new ZplException(errors);
        ct.ThrowIfCancellationRequested();

        // C5 (§4.4): Einstellungen, die das Profil auslässt, sendet auch dieser Erzeuger nicht (Kopie des Etiketts)
        var original = job.Document;
        if (profile is not null && EmulationCommandCheck.Prepare(original, profile, graphics: false, out _) is var prepared && !ReferenceEquals(prepared, original))
            job = job with { Document = prepared };
        var bytes = WriteWith(CreateWriter(job.Document, info), job, engine, maxBytes, ct, beforeBlock);
        if (profile is not null && warnings is not null)
        {
            foreach (var warning in ProfileWarnings.Omitted(original, profile)) warnings.Add(warning);
            // ZPL als ganze Grafik: dieselbe Prüfung der Bytes wie beim ZPL-Erzeuger (ohne Objekte, ohne „ungeprüft“)
            if (language == PrinterLanguage.Zpl && profile.Notes is not null)
                foreach (var warning in EmulationCommandCheck.Check(original, bytes, profile, null))
                    if (!warnings.Contains(warning)) warnings.Add(warning);
        }
        return bytes;
    }

    /// <summary>
    /// §4.2 Auftragsrahmen: schreibt einen geprüften Auftrag mit <paramref name="writer"/> – die Zahl der Blöcke vorab
    /// (<c>DependsOnIndex</c>: Menge × ⌈Kopien / Blockgröße⌉, sonst ⌈Menge·Kopien / Blockgröße⌉), Anfang und Ende genau
    /// einmal, jeder Block mit seiner Lage im Auftrag.
    /// </summary>
    internal static byte[] WriteWith(LanguageWriter writer, PrintJob job, LabelDataEngine engine, long maxBytes, CancellationToken ct, Action<int>? beforeBlock = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var output = new LanguageOutput(maxBytes);
        int perBlock = writer.CopiesPerBlock;
        int blocks = engine.DependsOnIndex
            ? job.Quantity * Blocks(job.Copies, perBlock)
            : Blocks((long)job.Quantity * job.Copies, perBlock);
        writer.BeginJob(blocks, output);
        if (!engine.DependsOnIndex)
        {
            beforeBlock?.Invoke(0);
            ct.ThrowIfCancellationRequested();
            writer.Write(engine.Resolve(0), job.Quantity * job.Copies, output);
        }
        else
        {
            for (int i = 0; i < job.Quantity; i++)
            {
                beforeBlock?.Invoke(i);
                ct.ThrowIfCancellationRequested();
                writer.Write(engine.Resolve(i), job.Copies, output);
            }
        }
        writer.EndJob(output);
        ct.ThrowIfCancellationRequested();
        return output.ToArray();
    }

    /// <summary>
    /// §4.2 „Ein Weg für alle Druckwege“: die Rohdaten eines Auftrags für <paramref name="printer"/> (null = Datei bzw. ohne
    /// Drucker: die Sprache des Etiketts) in der aufgelösten Sprache, mit dem Profil des Druckers. Für Formulare, Hotfolder,
    /// Druck-API, Befehlsdateien und CSV-Stapel, die fertige Bytes senden; Raster (Treiber) geht nur über den Druckdienst.
    /// </summary>
    /// <exception cref="ZplException">
    /// Sprachen von Drucker und Etikett passen nicht, Raster auf diesem Weg, Sprache noch nicht gedruckt oder die Daten sind
    /// ungültig (übersetzte Meldungen).
    /// </exception>
    internal static byte[] WriteForPrinter(PrintJob job, LabelDataEngine engine, PrinterDefinition? printer, long maxBytes, CancellationToken ct,
        ICollection<PrintWarning>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (Conflict(job.Document, printer) is { } conflict) throw ZplException.General(conflict);
        var language = Resolve(job.Document, printer);
        if (!IsRaw(language)) throw ZplException.General(DeviceStrings.Device_Language_RasterNotOnThisPath);
        if (printer is not null && warnings is not null)
            foreach (var warning in MediaFit.Check(job.Document, printer)) warnings.Add(warning);
        return WriteJobBytes(job, engine, language, maxBytes, ct, null, printer is null ? null : PrinterProfiles.For(printer), warnings);
    }

    /// <summary>Zahl der Blöcke für <paramref name="copies"/> Etiketten bei höchstens <paramref name="perBlock"/> je Block.</summary>
    internal static int Blocks(long copies, int perBlock) => (int)Math.Max(1, (copies + perBlock - 1) / perBlock);

    /// <summary>
    /// Die Daten eines Auftrags für „Umwandeln“ bzw. „Druck in Datei“ (§4.2): in der aufgelösten Sprache – ohne Angabe die
    /// des Etiketts –, Raster als PDF.
    /// </summary>
    /// <exception cref="ZplException">Menge, Kopien, Daten, Einrichtung, Größe oder ein Objekt ungültig, Sprache noch nicht gedruckt (übersetzte Meldungen).</exception>
    internal static byte[] ConvertJobBytes(PrintJob job, LabelDataEngine engine, long maxBytes, CancellationToken ct, PrinterLanguage? language = null,
        PrinterProfile? profile = null, ICollection<PrintWarning>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        var resolved = language ?? Resolve(job.Document, null);
        if (IsRaw(resolved)) return WriteJobBytes(job, engine, resolved, maxBytes, ct, null, profile, warnings);
        var document = Raster.RasterPrinting.Prepare(job, engine, PrintStrings.Print_Service_JobName, ct);
        return Raster.RasterPdf.Write(document);
    }

    /// <summary>
    /// Ein Etikett mit den Werten <paramref name="data"/> in einer Rohsprache, <paramref name="copies"/> Mal (Tests, Ansicht);
    /// Bytes als Latin-1-Text (jedes Byte ein Zeichen). Wie ein Auftrag mit genau diesen Blöcken (Anfang und Ende einmal).
    /// </summary>
    /// <exception cref="ZplException">Einrichtung ungültig, Sprache noch nicht gedruckt oder ein Objekt hat einen Fehler.</exception>
    public static string Write(LabelDocument document, ResolvedLabel data, int copies, PrinterLanguage language)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfLessThan(copies, 1);
        var info = Info(language);
        if (language == PrinterLanguage.Zpl && document.Setup?.Printer?.WholeLabelAsGraphic != true) return ZplWriter.Write(document, data, copies);
        var output = new LanguageOutput(ZplWriter.MaxJobBytes);
        var writer = CreateWriter(document, info);
        writer.BeginJob(Blocks(copies, writer.CopiesPerBlock), output);
        writer.Write(data, copies, output);
        writer.EndJob(output);
        return Encoding.Latin1.GetString(output.ToArray());
    }

    /// <summary>Der Erzeuger einer Rohsprache.</summary>
    /// <exception cref="ZplException">Die Sprache ist unbekannt oder noch nicht gedruckt.</exception>
    /// <exception cref="ArgumentException">Die Sprache hat keinen Erzeuger (Raster).</exception>
    internal static LanguageWriter CreateWriter(LabelDocument document, PrinterLanguage language) => CreateWriter(document, Info(language));

    private static LanguageWriter CreateWriter(LabelDocument document, PrinterLanguageInfo info) =>
        info.CreateWriter is { } create ? create(document) : throw new ArgumentException(DeviceStrings.Device_Language_NotRaw, nameof(info));

    /// <summary>Die Beschreibung einer gedruckten Sprache; sonst „noch nicht gedruckt“ (<c>setup.printer.language</c>, §4.1).</summary>
    /// <exception cref="ZplException">Unbekannt oder noch nicht gedruckt.</exception>
    private static PrinterLanguageInfo Info(PrinterLanguage language) =>
        PrinterLanguageCatalog.Find(language) is { Implemented: true } info ? info : throw NotPrinted("setup.printer.language");

    /// <summary>Fehler „wird in dieser Version noch nicht gedruckt“ für einen Eigenschaftspfad.</summary>
    internal static ZplException NotPrinted(string path) => ZplException.General(Format(PrintStrings.Print_Zpl_SettingNotYetSupported, path));

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
