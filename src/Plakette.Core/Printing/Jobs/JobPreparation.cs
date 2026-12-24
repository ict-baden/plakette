// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;

namespace Plakette.Core.Printing.Jobs;

/// <summary>Woher die Menge eines Auftrags kommt.</summary>
public enum QuantitySource
{
    /// <summary>Wie angegeben.</summary>
    Requested,
    /// <summary>Aus der Zahl der Seiten.</summary>
    Pages,
    /// <summary>Alle Datensätze der Datenbanken.</summary>
    Database,
    /// <summary>Bis ein Zähler seine Grenze erreicht.</summary>
    CounterLimit,
    /// <summary>Höchstmenge des Druckers (ein Etikett, vom Drucker wiederholt).</summary>
    PrinterMaximum,
    /// <summary>Höchstmenge eines Auftrags von Plakette.</summary>
    JobMaximum,
}

/// <summary>Die Menge eines Auftrags: Zahl der verschiedenen Etiketten, Herkunft und ob ein Zähler sie gekürzt hat.</summary>
/// <param name="Quantity">Verschiedene Etiketten (1 … <see cref="ZplWriter.MaxQuantity"/>).</param>
/// <param name="Source">Herkunft.</param>
/// <param name="Shortened">Ein Zähler mit Grenze hat die Menge gekürzt.</param>
public sealed record QuantityResult(int Quantity, QuantitySource Source, bool Shortened)
{
    /// <summary>Kurzer Hinweis für die Oberfläche (leer bei <see cref="QuantitySource.Requested"/>).</summary>
    public string Note => Source switch
    {
        QuantitySource.Pages => string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Quantity_FromPages, Quantity),
        QuantitySource.Database => string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Quantity_FromDatabase, Quantity),
        QuantitySource.CounterLimit => string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Quantity_FromCounter, Quantity),
        QuantitySource.PrinterMaximum => string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Quantity_PrinterMaximum, ZplWriter.MaxPrintQuantity),
        QuantitySource.JobMaximum => string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Quantity_JobMaximum, Quantity),
        _ => Shortened ? string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Quantity_FromCounter, Quantity) : "",
    };
}

/// <summary>
/// Bereitet Aufträge vor (Kapitel 14 DR-094 … DR-099, DR-068, OB-090): Menge aus Seiten bzw. „unbegrenzt“, Druckereinstellungen
/// nur für diesen Auftrag, ein bestimmtes Etikett einer Datei, eigene Befehle in der Datei.
/// </summary>
public static class JobPreparation
{
    /// <summary>
    /// Die Menge: Etiketten wie angegeben, aus Seiten (Plätze aller Seiten minus übersprungene, geteilt durch Kopien und
    /// Sätze) oder unbegrenzt (alle Datensätze; sonst bis ein Zähler seine Grenze erreicht; ohne Abhängigkeit vom Index
    /// die Höchstmenge des Druckers; sonst höchstens <see cref="ZplWriter.MaxQuantity"/>). Zähler mit Grenze kürzen auch
    /// Aufträge aus Datenbanken.
    /// </summary>
    /// <param name="document">Das Etikett.</param>
    /// <param name="settings">Mengenart, Seiten, Sätze, übersprungene Etiketten.</param>
    /// <param name="requested">Angegebene Menge (bei <see cref="QuantityMode.Labels"/>).</param>
    /// <param name="copies">Kopien je Etikett.</param>
    /// <param name="databaseCount">Datensätze × Etiketten je Datensatz, wenn Datenbanken die Menge bestimmen; sonst null.</param>
    /// <param name="engine">Die Daten des Auftrags (für Zählergrenzen).</param>
    public static QuantityResult ResolveQuantity(LabelDocument document, JobSettings settings, int requested, int copies, int? databaseCount, LabelDataEngine engine)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(engine);
        copies = Math.Max(1, copies);
        int sets = Math.Clamp(settings.Sets, 1, JobSettings.MaxSets);
        QuantityResult result;
        if (databaseCount is { } records)
            result = new QuantityResult(Math.Clamp(records, 1, ZplWriter.MaxQuantity), QuantitySource.Database, false);
        else if (settings.Mode == QuantityMode.Pages)
        {
            var geometry = JobGeometry.For(document.Setup);
            long slots = (long)Math.Max(1, settings.Pages) * geometry.CellsPerPage - Math.Max(0, settings.SkippedLabels);
            int quantity = (int)Math.Clamp(slots / ((long)copies * sets), 1, ZplWriter.MaxQuantity);
            result = new QuantityResult(quantity, QuantitySource.Pages, false);
        }
        else if (settings.Mode == QuantityMode.Unlimited)
        {
            if (!engine.DependsOnIndex) return new QuantityResult(1, QuantitySource.PrinterMaximum, false);
            int capacity = CounterCapacity(document, engine, ZplWriter.MaxQuantity);
            return capacity < ZplWriter.MaxQuantity
                ? new QuantityResult(capacity, QuantitySource.CounterLimit, false)
                : new QuantityResult(ZplWriter.MaxQuantity, QuantitySource.JobMaximum, false);
        }
        else result = new QuantityResult(Math.Clamp(requested, 1, ZplWriter.MaxQuantity), QuantitySource.Requested, false);

        if (result.Source == QuantitySource.Database && !engine.DependsOnIndex) return result;
        if (result.Source == QuantitySource.Database)
        {
            int capacity = CounterCapacity(document, engine, result.Quantity);
            if (capacity < result.Quantity) return result with { Quantity = capacity, Shortened = true };
        }
        return result;
    }

    /// <summary>Wie viele Etiketten (höchstens <paramref name="max"/>) die Zähler mit Grenze ohne Überlauf zulassen.</summary>
    internal static int CounterCapacity(LabelDocument document, LabelDataEngine engine, int max)
    {
        var counters = new HashSet<string>((document.Variables ?? []).OfType<CounterVariable>().Where(c => !c.RolloverAtLimits).Select(c => c.Name ?? ""),
            StringComparer.OrdinalIgnoreCase);
        if (counters.Count == 0) return max;
        int Errors(int n) => engine.Validate(n).Count(e => e.VariableName is { } name && counters.Contains(name));
        int baseline = Errors(1);
        if (Errors(max) == baseline) return max;
        int low = 1, high = max;
        while (low < high)
        {
            int middle = low + (high - low + 1) / 2;
            if (Errors(middle) == baseline) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>
    /// Das Etikett für den Druck: mit „gespeicherte Druckereinstellungen übergehen“ (OB-090) ohne Schwärzung,
    /// Geschwindigkeit, Druckmodus und Korrekturen des Etiketts, dann die Einstellungen nur für diesen Auftrag (DR-068).
    /// Ohne beides das Dokument selbst; sonst eine Kopie (das Etikett bleibt unverändert).
    /// </summary>
    public static LabelDocument ApplyOverrides(LabelDocument document, PrinterOverrides? overrides)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Changes(document.Setup, overrides)) return document;
        var copy = Copy(document);
        ApplyOverrides(copy.Setup, overrides);
        return copy;
    }

    /// <summary>
    /// Wie <see cref="ApplyOverrides(LabelDocument, PrinterOverrides?)"/> für jedes Etikett der Datei: Jedes einzelne daraus
    /// (<see cref="ForLabel"/>) ist das, das mit diesen Einstellungen gedruckt wurde.
    /// </summary>
    internal static LabelDocument ApplyOverridesToAll(LabelDocument document, PrinterOverrides? overrides)
    {
        if (!(document.Labels ?? []).Any(l => l?.Setup is { } setup && Changes(setup, overrides))) return document;
        var copy = Copy(document);
        foreach (var label in copy.Labels.Where(l => l?.Setup is not null)) ApplyOverrides(label.Setup, overrides);
        return copy;
    }

    private static bool Changes(LabelSetup setup, PrinterOverrides? overrides) => setup.Printer?.IgnoreStoredSettings == true || overrides is { IsEmpty: false };

    /// <summary>
    /// Eine Kopie des Dokuments, die sich die eingebetteten Dateien mit ihm teilt: Bei „Alle Etiketten“ trägt jedes die ganze Datei
    /// (z. B. ein PDF mit allen Seiten), und alle Aufträge liegen zugleich im Speicher.
    /// </summary>
    internal static LabelDocument Copy(LabelDocument document)
    {
        var copy = Snapshot(document, LabelFile.Serialize(document.WithAssets([])));
        copy.Assets = [.. document.Assets ?? []];
        return copy;
    }

    private static void ApplyOverrides(LabelSetup setup, PrinterOverrides? overrides)
    {
        if (setup.Printer?.IgnoreStoredSettings == true)
        {
            setup.Darkness = null;
            setup.SpeedIps = null;
            setup.PrintMode = null;
            setup.TopShiftMm = null;
            setup.LeftShiftMm = null;
        }
        overrides?.ApplyTo(setup);
    }

    /// <summary>
    /// Haben zwei Dokumente denselben Inhalt? Eingebettete Dateien vergleicht es direkt, statt sie zu schreiben (sie teilen sich
    /// meist dieselben Daten).
    /// </summary>
    internal static bool SameContent(LabelDocument one, LabelDocument other)
    {
        static bool Same(LabelAsset? a, LabelAsset? b) => ReferenceEquals(a, b)
            || a is { Extra: null } && b is { Extra: null } && a.Id == b.Id && a.MediaType == b.MediaType && a.FileName == b.FileName && a.Data == b.Data;
        List<LabelAsset> first = one.Assets ?? [], second = other.Assets ?? [];
        return ReferenceEquals(one, other) || first.Count == second.Count && first.Zip(second).All(p => Same(p.First, p.Second))
            && string.Equals(LabelFile.Serialize(one.WithAssets([])), LabelFile.Serialize(other.WithAssets([])), StringComparison.Ordinal);
    }

    /// <summary>
    /// Die Kopie des Etiketts für den Auftrag (ohne Normalisieren) aus seinem gespeicherten Stand <paramref name="serialized"/>; sie
    /// kennt den Ordner der Datei weiter, sonst fänden sich Bilder mit relativem Pfad nicht.
    /// </summary>
    /// <exception cref="LabelFileException">Der Stand ist nicht lesbar.</exception>
    public static LabelDocument Snapshot(LabelDocument document, string serialized)
    {
        ArgumentNullException.ThrowIfNull(document);
        var copy = LabelFile.DeserializeExact(serialized);
        LabelImages.SetBaseDirectory(copy, LabelImages.BaseDirectory(document));
        return copy;
    }

    /// <summary>Ein Etikett der Datei als eigenes Dokument (für den Druck eines anderen als des ersten Etiketts).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Kein Etikett mit diesem Index.</exception>
    public static LabelDocument ForLabel(LabelDocument document, int index)
    {
        ArgumentNullException.ThrowIfNull(document);
        var labels = (document.Labels ?? []).Where(l => l is not null).ToList();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Math.Max(1, labels.Count));
        if (index == 0 && labels.Count <= 1) return document;
        var single = new LabelDocument
        {
            Labels = [labels[index]],
            Assets = document.Assets,
            SolutionVariables = document.SolutionVariables,
            Forms = document.Forms,
        };
        LabelImages.SetBaseDirectory(single, LabelImages.BaseDirectory(document));
        return single;
    }

    /// <summary>Verwendet das Dokument eigene Druckerbefehle (vor/nach dem Etikett, je Feld, je Variable)?</summary>
    public static bool UsesCustomCode(LabelDocument document) => CustomCodeFingerprint(document) is not null;

    /// <summary>
    /// Ein Fingerabdruck (SHA-256 als Hex) aller eingeschalteten eigenen Druckerbefehle des Dokuments; null = keine. Eine
    /// Bestätigung gilt für genau diese Befehle (IC-596): ändert sich ein Befehl, wird neu gefragt.
    /// </summary>
    public static string? CustomCodeFingerprint(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var parts = CustomCodes(document).ToList();
        if (parts.Count == 0) return null;
        var text = string.Join("\u001F", parts.Select(p => p.Where + "\u001E" + p.Code));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Alle eingeschalteten eigenen Befehle mit ihrer Stelle (für die Rückfrage).</summary>
    public static IEnumerable<(string Where, string Code)> CustomCodes(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        static bool On(CustomCode? code) => code is { Enabled: true } && !string.IsNullOrWhiteSpace(code.Code);
        foreach (var label in (document.Labels ?? []).Where(l => l is not null))
        {
            string name = string.IsNullOrWhiteSpace(label.Name) ? label.Id ?? "" : label.Name;
            if (On(label.Setup?.ZplBefore)) yield return (string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Custom_Before, name), label.Setup!.ZplBefore!.Code);
            if (On(label.Setup?.ZplAfter)) yield return (string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Custom_After, name), label.Setup!.ZplAfter!.Code);
            foreach (var variable in (label.Variables ?? []).Where(v => v is not null))
            {
                if (On(variable.ZplBefore)) yield return (string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Custom_Variable, variable.Name), variable.ZplBefore!.Code);
                if (On(variable.ZplAfter)) yield return (string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Custom_Variable, variable.Name), variable.ZplAfter!.Code);
            }
            foreach (var item in (label.Pages ?? []).Where(p => p is not null).SelectMany(p => ItemTree.Flatten(p.Items)))
                if (On(item.FieldZpl))
                    yield return (string.Format(CultureInfo.CurrentCulture, JobStrings.Job_Custom_Field, Plakette.Core.Model.ItemKinds.MessageName(item)), item.FieldZpl!.Code);
        }
    }
}
