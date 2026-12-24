// SPDX-License-Identifier: MIT
using System.Text;

namespace Plakette.Core.Devices.Usb;

/// <summary>
/// Ein Drucker am USB, wie das Drucksystem (CUPS unter macOS und Linux) ihn als Geräteadresse meldet, z. B.
/// <c>usb://MFLABEL/DT426B?serial=264A…</c> (Ausgabe von <c>lpinfo -v</c>, CUPS-Handbuch „lpinfo(8)“; Aufbau der
/// Adresse: CUPS-Backend <c>usb</c>, „usb://Hersteller/Modell?serial=…“ aus der IEEE-1284-Geräte-ID).
/// </summary>
/// <param name="Uri">Die Geräteadresse für <c>lpadmin -v</c>; nur für die Plattform, nie an eine KI.</param>
/// <param name="Make">Hersteller laut Geräte-ID (z. B. „MFLABEL“); null = unbekannt.</param>
/// <param name="Model">Modell laut Geräte-ID (z. B. „DT426B“); null = unbekannt.</param>
public sealed record UsbQueueDevice(string Uri, string? Make, string? Model)
{
    /// <summary>Hersteller und Modell zum Anzeigen („MFLABEL DT426B“), sonst „USB“.</summary>
    public string Description => string.Join(" ", new[] { Make, Model }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } text ? text : "USB";

    /// <summary>
    /// Liest Hersteller und Modell aus einer USB-Geräteadresse des Drucksystems (<c>usb://Hersteller/Modell?…</c>,
    /// Prozentkodierung aufgelöst). Null, wenn es keine solche Adresse ist.
    /// </summary>
    public static UsbQueueDevice? FromUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return null;
        var text = uri.Trim();
        const string scheme = "usb://";
        if (!text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || !IsSafeUri(text)) return null;
        var rest = text[scheme.Length..];
        int query = rest.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0) rest = rest[..query];
        var parts = rest.Split('/', 2);
        string? make = Decode(parts[0]), model = parts.Length > 1 ? Decode(parts[1].TrimEnd('/')) : null;
        return new UsbQueueDevice(text, make, model);
    }

    /// <summary>
    /// Gleiche Geräteadresse ohne Groß-/Kleinschreibung und ohne Abfrageteil außer der Seriennummer (CUPS hängt je nach
    /// Version <c>&amp;interface=…</c> an).
    /// </summary>
    public static bool SameDevice(string? a, string? b)
    {
        if (a is null || b is null) return false;
        return string.Equals(Key(a), Key(b), StringComparison.OrdinalIgnoreCase);

        static string Key(string uri)
        {
            var text = uri.Trim();
            int query = text.IndexOf('?', StringComparison.Ordinal);
            if (query < 0) return text;
            var serial = text[(query + 1)..].Split('&').FirstOrDefault(p => p.StartsWith("serial=", StringComparison.OrdinalIgnoreCase));
            return serial is null ? text[..query] : text[..query] + "?" + serial;
        }
    }

    /// <summary>
    /// Eine Geräteadresse, die gefahrlos als einzelnes Argument und in einer Befehlszeile stehen kann: nur druckbare
    /// ASCII-Zeichen ohne Leerraum, Anführungszeichen, Backslash, <c>$</c>, <c>`</c> und <c>;</c>, höchstens 1024 Zeichen.
    /// </summary>
    public static bool IsSafeUri(string uri) =>
        uri.Length is > 0 and <= 1024 && uri.All(c => c is > ' ' and < (char)127 && c is not ('\'' or '"' or '\\' or '$' or '`' or ';'));

    /// <summary>
    /// Vorschlag für den Namen einer neuen Warteschlange aus Hersteller und Modell: nur Buchstaben, Ziffern, „_“ und
    /// „-“ (Regeln von <c>lpadmin -p</c>), höchstens 64 Zeichen; ohne verwertbaren Namen „USB_Label_Printer“.
    /// </summary>
    public string SuggestQueueName()
    {
        var source = !string.IsNullOrWhiteSpace(Model) ? Model! : Description;
        var name = new StringBuilder();
        foreach (var c in source.Trim())
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_') name.Append(c);
            else if (name.Length > 0 && name[^1] != '_') name.Append('_');
            if (name.Length >= 64) break;
        }
        var result = name.ToString().Trim('_', '-');
        return result.Length == 0 ? "USB_Label_Printer" : result;
    }

    private static string? Decode(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var decoded = System.Uri.UnescapeDataString(text.Replace('+', ' ')).Trim();
            decoded = new string([.. decoded.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
            return decoded.Length == 0 ? null : decoded;
        }
        catch (UriFormatException)
        {
            return text;
        }
    }
}

/// <summary>
/// Einrichten von USB-Druckern ohne Warteschlange: Das Drucksystem sieht das Gerät, aber es gibt noch keine
/// Warteschlange dafür (macOS, Linux mit CUPS). Eine Plattform bietet das an, indem ihr
/// <see cref="Platform.IPrinterProvider"/> diese Schnittstelle zusätzlich umsetzt.
/// </summary>
public interface IUsbQueueSetup
{
    /// <summary>Kann diese Plattform gerade Warteschlangen anlegen (die nötigen Befehle sind da)?</summary>
    bool CanCreateQueues { get; }

    /// <summary>
    /// Die USB-Drucker, die das Drucksystem sieht, für die es aber noch keine Warteschlange gibt. Nur aufzählen, kein
    /// Gerät wird angesprochen. Wirft nie; bei einem Problem leer.
    /// </summary>
    IReadOnlyList<UsbQueueDevice> ListUsbDevicesWithoutQueue();

    /// <summary>
    /// Legt eine Warteschlange für <paramref name="device"/> an, über die Plakette roh druckt, und gibt ihren Namen
    /// zurück. Ändert die Druckereinstellungen des Systems – nur nach Zustimmung des Benutzers aufrufen; das System kann
    /// nach dem Passwort eines Administrators fragen.
    /// </summary>
    /// <param name="device">Das Gerät aus <see cref="ListUsbDevicesWithoutQueue"/>.</param>
    /// <param name="queueName">Gewünschter Name; null = <see cref="UsbQueueDevice.SuggestQueueName"/> (bei einem vergebenen Namen mit Zähler).</param>
    /// <param name="ct">Abbruch.</param>
    /// <exception cref="IOException">Anlegen gescheitert (Meldung mit dem Grund und dem Weg von Hand).</exception>
    /// <exception cref="OperationCanceledException">Abgebrochen bzw. der Benutzer hat die Passwortabfrage abgebrochen.</exception>
    Task<string> CreateQueueAsync(UsbQueueDevice device, string? queueName, CancellationToken ct);
}
