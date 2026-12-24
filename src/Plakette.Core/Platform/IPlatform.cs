// SPDX-License-Identifier: MIT
namespace Plakette.Core.Platform;

/// <summary>
/// Alles, was Plakette vom Betriebssystem braucht, gebündelt (Spezifikation §8). Eine Umsetzung je System
/// (Plakette.Platform.Windows, .Linux, .MacOS); die App setzt sie beim Start mit <see cref="PlakettePlatform.Use"/>.
/// </summary>
/// <remarks>
/// Kann ein System eine Funktion nicht, wirft die Umsetzung nicht, sondern meldet es: <c>IsSupported = false</c> plus
/// Grund in der Sprache der Oberfläche.
/// </remarks>
public interface IPlatform
{
    /// <summary>Kurzname für Anzeige und Diagnose: „Windows“, „Linux“, „macOS“.</summary>
    string Name { get; }

    /// <summary>Drucker-Warteschlangen des Systems.</summary>
    IPrinterProvider Printers { get; }
}

/// <summary>Die Drucker-Warteschlangen des Systems: auflisten und Rohdaten (ZPL) senden.</summary>
public interface IPrinterProvider
{
    /// <summary>Gibt es auf diesem System Warteschlangen (Windows-Spooler, CUPS)?</summary>
    bool IsSupported { get; }

    /// <summary>Warum nicht (Sprache der Oberfläche), sonst null.</summary>
    string? UnsupportedReason { get; }

    /// <summary>Alle Warteschlangen. Wirft nie: bei einem Problem eine leere Liste (Grund in <see cref="UnsupportedReason"/>).</summary>
    IReadOnlyList<SystemPrinter> List();

    /// <summary>Name der Standard-Warteschlange, null wenn keine.</summary>
    string? DefaultPrinterName { get; }

    /// <summary>Sendet Rohdaten an die Warteschlange (Windows: Datentyp RAW, CUPS: <c>-o raw</c>).</summary>
    /// <remarks>
    /// Solange die Warteschlange nichts bekommen hat, eine einfache <see cref="IOException"/> bzw.
    /// <see cref="OperationCanceledException"/>, danach <see cref="Printing.TransportException"/> bzw.
    /// <see cref="Printing.SendCanceledException"/> – der Aufrufer druckt sonst doppelt.
    /// </remarks>
    Task SendRawAsync(string queueName, byte[] data, string jobName, CancellationToken ct);
}

/// <summary>Eine Warteschlange des Systems.</summary>
/// <param name="Name">Name der Warteschlange.</param>
/// <param name="IsDefault">Standarddrucker des Systems.</param>
/// <param name="Description">Beschreibung (z. B. Treiber oder Ort), sonst null.</param>
public sealed record SystemPrinter(string Name, bool IsDefault, string? Description);

/// <summary>
/// Kennzeichnet die <see cref="IPlatform"/>-Umsetzung einer Plattform-Assembly, damit <see cref="PlakettePlatform.Current"/>
/// sie ohne festen Verweis findet: <c>[assembly: PlakettePlatform(typeof(WindowsPlatform))]</c>. Der Typ braucht einen
/// öffentlichen parameterlosen Konstruktor.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class PlakettePlatformAttribute(Type platformType) : Attribute
{
    /// <summary>Der Typ der Umsetzung.</summary>
    public Type PlatformType { get; } = platformType;
}
