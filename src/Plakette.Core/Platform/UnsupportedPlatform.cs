// SPDX-License-Identifier: MIT
using Plakette.Core.Resources;

namespace Plakette.Core.Platform;

/// <summary>
/// Plattform ohne Systemfunktionen: keine Warteschlangen. Gilt, wenn keine Plattform-Assembly gefunden wurde.
/// Gestalten, Speichern und Drucken über Netzwerk oder in eine Datei gehen trotzdem.
/// </summary>
public class UnsupportedPlatform : IPlatform
{
    /// <summary>Für ein unbekanntes System.</summary>
    public UnsupportedPlatform() : this(Strings.Core_Platform_UnknownSystem) { }

    /// <param name="name">Systemname für die Meldungen („Linux“, „macOS“ …).</param>
    public UnsupportedPlatform(string name)
        : this(name, string.Format(System.Globalization.CultureInfo.CurrentCulture, PrinterStrings.Printers_Platform_Unsupported, name)) { }

    /// <param name="name">Systemname für die Meldungen („Linux“, „macOS“ …).</param>
    /// <param name="reason">Warum es keine Warteschlangen gibt (übersetzt).</param>
    public UnsupportedPlatform(string name, string reason)
    {
        Name = name;
        Printers = new UnsupportedPrinters(reason);
    }

    /// <summary>
    /// Für ein bekanntes System, dessen Anbindung <paramref name="library"/> nicht beim Programm liegt oder sich nicht laden lässt:
    /// Die Meldung nennt das System und die fehlende Bibliothek.
    /// </summary>
    public static UnsupportedPlatform WithoutLibrary(string name, string library) =>
        new(name, string.Format(System.Globalization.CultureInfo.CurrentCulture, PrinterStrings.Printers_Platform_LibraryMissing, name, library));

    /// <inheritdoc/>
    public string Name { get; protected init; }

    /// <inheritdoc/>
    public IPrinterProvider Printers { get; protected init; }
}

/// <summary>Keine Warteschlangen: leere Liste, Senden scheitert mit dem Grund.</summary>
public sealed class UnsupportedPrinters(string reason) : IPrinterProvider
{
    /// <inheritdoc/>
    public bool IsSupported => false;

    /// <inheritdoc/>
    public string? UnsupportedReason => reason;

    /// <inheritdoc/>
    public IReadOnlyList<SystemPrinter> List() => [];

    /// <inheritdoc/>
    public string? DefaultPrinterName => null;

    /// <inheritdoc/>
    public Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct) =>
        Task.FromException(new NotSupportedException(reason));
}
