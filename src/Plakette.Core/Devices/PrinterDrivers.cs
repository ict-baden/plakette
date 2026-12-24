// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using Plakette.Core.Printing;

namespace Plakette.Core.Devices;

/// <summary>Angaben zum Treiber einer Warteschlange (B17, Kapitel 14 DR-046).</summary>
/// <param name="QueueName">Name der Warteschlange.</param>
/// <param name="DriverName">Name des Treibers; null = unbekannt.</param>
/// <param name="DriverPath">Datei bzw. Ordner des Treibers; null = unbekannt.</param>
/// <param name="Port">Anschluss (Port, URI); null = unbekannt.</param>
/// <param name="Model">Modell laut Treiber bzw. CUPS („make and model“); null = unbekannt.</param>
public sealed record PrinterDriverInfo(string QueueName, string? DriverName, string? DriverPath, string? Port, string? Model);

/// <summary>Eine Einstellung eines Druckertreibers ohne eigenen Dialog (CUPS-Optionen), mit ihren Werten.</summary>
/// <param name="Key">Schlüssel (z. B. „PageSize“).</param>
/// <param name="Label">Anzeigename laut Treiber.</param>
/// <param name="Choices">Mögliche Werte (Wert, Anzeigename).</param>
/// <param name="Current">Gerade eingestellter Wert.</param>
public sealed record DriverOption(string Key, string Label, IReadOnlyList<DriverChoice> Choices, string Current);

/// <summary>Ein Wert einer <see cref="DriverOption"/>.</summary>
/// <param name="Value">Wert.</param>
/// <param name="Label">Anzeigename laut Treiber.</param>
public sealed record DriverChoice(string Value, string Label);

/// <summary>
/// Treiberfunktionen der Warteschlangen, die der Anwender sieht (B17, Kapitel 14 DR-046, DR-050, UI-428, OB-088, OB-089):
/// Treiberangaben, Eigenschaften-Dialog des Treibers (Windows) bzw. Treiberoptionen (CUPS) und die im Etikett
/// gespeicherten Treibereinstellungen. Die Warteschlangen einer Plattform bieten das an, wenn sie diese Schnittstelle
/// zusätzlich zu <see cref="Platform.IPrinterProvider"/> haben.
/// </summary>
public interface IPrinterDriverSettings
{
    /// <summary>Format der Treibereinstellungen dieses Systems (<see cref="Printing.Languages.Raster.DriverDataFormats"/>).</summary>
    string DriverDataFormat { get; }

    /// <summary>Gibt es einen Dialog des Treibers (Windows)? Sonst <see cref="Options"/>.</summary>
    bool HasDialog { get; }

    /// <summary>Angaben zum Treiber; null, wenn die Warteschlange fehlt.</summary>
    PrinterDriverInfo? DriverInfo(string queueName);

    /// <summary>
    /// Zeigt den Einstellungsdialog des Treibers für einen Druckauftrag (vorbelegt mit <paramref name="current"/>) und
    /// liefert die neuen Einstellungen; null = abgebrochen oder ohne Dialog.
    /// </summary>
    byte[]? ShowDialog(string queueName, byte[]? current, nint owner);

    /// <summary>Öffnet die Eigenschaften des Druckers im System; false = gibt es nicht.</summary>
    bool ShowPrinterProperties(string queueName, nint owner);

    /// <summary>Die Treiberoptionen (CUPS); leer, wenn es keine gibt oder <see cref="HasDialog"/> gilt.</summary>
    IReadOnlyList<DriverOption> Options(string queueName);
}

/// <summary>Die eingerichteten Drucker für Druckergruppen (die App setzt sie aus den Einstellungen).</summary>
public static class PrinterGroups
{
    private static Func<IReadOnlyList<PrinterDefinition>> s_directory = () => [];
    private static readonly ConcurrentDictionary<string, int> s_next = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Liefert die eingerichteten Drucker (Start, Tests); null = keine.</summary>
    public static void Use(Func<IReadOnlyList<PrinterDefinition>>? directory) => Volatile.Write(ref s_directory, directory ?? (() => []));

    /// <summary>Die Mitglieder einer Gruppe in der Reihenfolge, in der sie versucht werden (reihum: ab dem nächsten).</summary>
    public static IReadOnlyList<PrinterDefinition> Members(PrinterDefinition group) => Members(group, null);

    /// <summary>Wie <see cref="Members(PrinterDefinition)"/>, mit eigener Liste der Drucker; null = die des Programms.</summary>
    public static IReadOnlyList<PrinterDefinition> Members(PrinterDefinition group, IReadOnlyList<PrinterDefinition>? directory)
    {
        var members = Listed(group, directory);
        if (group.GroupMode != PrinterGroupMode.RoundRobin || members.Count < 2) return members;
        int start = s_next.AddOrUpdate(group.Id, 1, (_, n) => n + 1) - 1;
        start %= members.Count;
        return [.. members.Skip(start), .. members.Take(start)];
    }

    /// <summary>
    /// Die Mitglieder in der eingestellten Reihenfolge, ohne reihum weiterzuschalten (Prüfungen vor dem Druck);
    /// <paramref name="directory"/> null = die Drucker des Programms.
    /// </summary>
    public static IReadOnlyList<PrinterDefinition> Listed(PrinterDefinition group, IReadOnlyList<PrinterDefinition>? directory)
    {
        ArgumentNullException.ThrowIfNull(group);
        var all = directory ?? Volatile.Read(ref s_directory)();
        return [.. (group.Members ?? [])
            .Select(id => all.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            .OfType<PrinterDefinition>()
            .Where(p => p.Kind != PrinterKind.Group)];
    }
}
