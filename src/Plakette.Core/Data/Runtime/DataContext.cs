// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Plakette.Core.Data;

/// <summary>
/// Laufzeitschalter der Daten-Engine (Kapitel 14 DA-586 … DA-592). Der Standard ist der Druck: alles wird ausgewertet
/// und geprüft.
/// </summary>
public sealed record DataEngineOptions
{
    /// <summary>Der Standard (Druck).</summary>
    public static DataEngineOptions Default { get; } = new();

    /// <summary>Funktionen auswerten (aus: Funktionen haben keinen Wert, z. B. für eine schnelle Formatvorschau).</summary>
    public bool ExecuteFunctions { get; init; } = true;

    /// <summary>Formeln auswerten (die Formel-Engine ersetzt Skripte, DA-587).</summary>
    public bool ExecuteFormulas { get; init; } = true;

    /// <summary>Druckerzähler und Druckeruhr verwenden, wo es geht (aus: immer der Rechner, z. B. für Export und Vorschau-Bilder).</summary>
    public bool PrinterResources { get; init; } = true;

    /// <summary>Pflichteingaben nicht prüfen (DA-590, Vorschau und Testdruck).</summary>
    public bool SkipRequiredCheck { get; init; }

    /// <summary>Leere Elemente drucken: „Leere Werte ignorieren“ der Verkettung wirkt nicht (DA-591).</summary>
    public bool PrintEmptyElements { get; init; }

    /// <summary>Fehlende Variablen ignorieren: ein unbekannter Platzhalter wird leer statt ein Fehler (DA-592, nur für Vorschauen).</summary>
    public bool IgnoreMissingVariables { get; init; }

    /// <summary>Zeitlimit einer Formel.</summary>
    public TimeSpan FormulaTimeout { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Was die Daten-Engine von außen braucht: Umgebung des Auftrags (Datei, Drucker, Benutzer, Rechner, Menge) für die
/// Sondervariablen, die globalen Variablen, die gemerkten Werte (dynamischer Wert) und die Laufzeitschalter.
/// </summary>
/// <remarks>
/// Ohne Angabe gelten die Werte des laufenden Prozesses (<see cref="ForCurrentProcess"/>); Tests setzen feste Werte.
/// Felder, die erst andere Bausteine füllen (Auslöser, Formular, letzte Aktion), sind ohne Wert leer.
/// </remarks>
public sealed record DataContext
{
    /// <summary>Ohne Umgebung: leere Namen, Menge 1, Kopien 1 (Tests und Designer ohne Datei).</summary>
    public static DataContext Empty { get; } = new();

    /// <summary>Die Umgebung des laufenden Prozesses (Benutzer, Rechner, Domäne).</summary>
    public static DataContext ForCurrentProcess() => new()
    {
        UserName = Safe(() => Environment.UserName),
        SystemUserName = Safe(() => string.IsNullOrEmpty(Environment.UserDomainName) ? Environment.UserName : Environment.UserDomainName + "\\" + Environment.UserName),
        ComputerName = Safe(() => Environment.MachineName),
    };

    private static string Safe(Func<string> read)
    {
        try
        {
            return read() ?? "";
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Security.SecurityException)
        {
            return "";
        }
    }

    /// <summary>Pfad der Etikettdatei; null = noch nicht gespeichert (dann kein dynamischer Wert, DA-256).</summary>
    public string? LabelFilePath { get; init; }

    /// <summary>Name des Druckers des Auftrags.</summary>
    public string PrinterName { get; init; } = "";

    /// <summary>Name des Standarddruckers.</summary>
    public string DefaultPrinterName { get; init; } = "";

    /// <summary>Benutzername.</summary>
    public string UserName { get; init; } = "";

    /// <summary>Benutzername des Systems mit Domäne.</summary>
    public string SystemUserName { get; init; } = "";

    /// <summary>Rechnername.</summary>
    public string ComputerName { get; init; } = "";

    /// <summary>Angeforderte Menge (verschiedene Etiketten).</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>Kopien je Etikett.</summary>
    public int Copies { get; init; } = 1;

    /// <summary>
    /// Weitere Werte der Sondervariablen, die andere Bausteine liefern (Formularname, Auslöser, Hostname, Tabelle …);
    /// fehlt ein Wert, ist er leer.
    /// </summary>
    public IReadOnlyDictionary<SpecialValue, string> Values { get; init; } = new Dictionary<SpecialValue, string>();

    /// <summary>Die globalen Variablen für diesen Auftrag (Name → Stand); null = keine geladen.</summary>
    public IReadOnlyDictionary<string, GlobalVariable>? Globals { get; init; }

    /// <summary>Die gemerkten Werte (dynamischer Wert, Datei <c>.dvv</c>); null = keine.</summary>
    public IReadOnlyDictionary<string, RememberedValue>? Remembered { get; init; }

    /// <summary>
    /// Gemerkte Zähler, deren Stand sich nicht lesen ließ (ein anderes Programm hält die Datei <c>.dvv</c> offen, kein Leserecht). Ohne eingegebenen
    /// Startwert ist das ein Fehler: Sonst begänne der Auftrag mit schon vergebenen Nummern.
    /// </summary>
    public IReadOnlyCollection<string> UnreadableCounters { get; init; } = [];

    /// <summary>Zeitpunkt des Auftrags (Rücksetzen mit Datum/Uhrzeit); null = ohne vorbereiteten Auftrag.</summary>
    public DateTimeOffset? JobTime { get; init; }

    /// <summary>Laufzeitschalter.</summary>
    public DataEngineOptions Options { get; init; } = DataEngineOptions.Default;

    /// <summary>Kultur für Ausgaben ohne eigene Kultur der Variablen; null = <see cref="CultureInfo.CurrentCulture"/> beim Anlegen der Engine.</summary>
    public CultureInfo? Culture { get; init; }

    /// <summary>Liest Dateien für „Mit Datei verknüpfen“; null = das Dateisystem.</summary>
    public Func<string, byte[]>? ReadFile { get; init; }

    /// <summary>Der Plan der Datenbanken dieses Auftrags (B9, <see cref="Databases.DatabaseJob"/>); null = nicht geöffnet.</summary>
    public Databases.DatabaseJob? Databases { get; init; }
}

/// <summary>Ein gemerkter Wert einer Variablen (dynamischer Wert, DA-250 … DA-255).</summary>
/// <param name="Value">Der Wert (bei Zählern der nächste Startwert).</param>
/// <param name="Repeat">
/// Stand der Wiederholung des Zählers (wie viele Etiketten den Wert schon hatten); so viele wie „Etiketten je Wert“ = verbraucht, der
/// letzte vor dem Ende des Zählers.
/// </param>
/// <param name="ResetTime">Zeitpunkt, zu dem der Zähler zuletzt lief (für das Rücksetzen mit Datum/Uhrzeit); null = keiner.</param>
/// <param name="ResetSource">
/// Kennzeichen (<see cref="Mark"/>) des Werts, den die Rücksetz-Datenquelle (<see cref="CounterVariable.ResetOnChangeOf"/>) beim letzten
/// Etikett hatte; null = keine oder unbekannt.
/// </param>
public sealed record RememberedValue(string Value, int Repeat = 0, DateTimeOffset? ResetTime = null, string? ResetSource = null)
{
    /// <summary>
    /// Kennzeichen eines Werts zum Vergleichen (Anfang des SHA-256, 16 Hex-Ziffern): Die Rücksetz-Datenquelle selbst soll sich niemand
    /// merken, ihr Inhalt (etwa ein Kundenname) steht deshalb nicht in der Datei.
    /// </summary>
    internal static string Mark(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, MarkLength / 2));

    /// <summary>Länge eines Kennzeichens.</summary>
    internal const int MarkLength = 16;
}

/// <summary>Art eines Werts, den der Drucker selbst bildet.</summary>
public enum PrinterFieldKind
{
    /// <summary>Druckerzähler (<c>^SN</c> bzw. <c>^SF</c>).</summary>
    Counter,
    /// <summary>Druckeruhr (<c>^FC</c>, Versatz mit <c>^SO</c>).</summary>
    Clock,
}

/// <summary>
/// Ein Wert, den der Drucker bildet (Kapitel 14 DR-151/152, DR-207 ff., NL-191/192): Zähler mit Startwert, Schritt und
/// Maske oder Uhr mit Muster und Versatz. Der Wert in <see cref="ResolvedLabel.Values"/> ist der des Rechners für die
/// Vorschau (gleich dem ersten gedruckten Wert, IC-511).
/// </summary>
/// <param name="Kind">Zähler oder Uhr.</param>
/// <param name="Value">Der fertige Wert des ersten Etiketts (mit Präfix und Suffix).</param>
/// <param name="Prefix">Fester Text vor dem gezählten Teil (Zähler).</param>
/// <param name="Counted">Der gezählte Teil des ersten Etiketts (Zähler), z. B. „0042“.</param>
/// <param name="Suffix">Fester Text nach dem gezählten Teil (Zähler).</param>
/// <param name="Step">Schrittweite (Zähler, negativ = abwärts).</param>
/// <param name="Hexadecimal">Hexadezimal zählen (Zähler, Maske <c>H</c>).</param>
/// <param name="ClockPattern">Muster der Uhr mit <c>\u0001</c> als Platzhalter des Kennzeichens (<c>\u0001d.\u0001m.\u0001Y</c>).</param>
/// <param name="Offset">Versatz der Uhr: Monate, Tage, Jahre, Stunden, Minuten, Sekunden.</param>
/// <param name="LeadingZeros">Führende Nullen behalten (Zähler mit Stellenzahl bzw. Auffüllen mit „0“).</param>
public sealed record PrinterField(PrinterFieldKind Kind, string Value, string Prefix = "", string Counted = "", string Suffix = "",
    long Step = 1, bool Hexadecimal = false, string ClockPattern = "", PrinterClockOffset? Offset = null, bool LeadingZeros = false);

/// <summary>Versatz der Druckeruhr (ZPL <c>^SO</c>).</summary>
public sealed record PrinterClockOffset(int Months, int Days, int Years, int Hours, int Minutes, int Seconds)
{
    /// <summary>Kein Versatz.</summary>
    public bool IsZero => Months == 0 && Days == 0 && Years == 0 && Hours == 0 && Minutes == 0 && Seconds == 0;
}
