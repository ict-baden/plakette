// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Settings;

namespace Plakette.Core.Forms;

/// <summary>Ob eine Aktion mit Wirkung nach außen (<see cref="FormRisk"/>) laufen darf.</summary>
public enum FormActionPermission
{
    /// <summary>Nach Rückfrage beim Bediener (Standard).</summary>
    Confirm,
    /// <summary>Ohne Rückfrage.</summary>
    Allow,
    /// <summary>Nie (Richtlinie): die Aktion scheitert mit einer Meldung.</summary>
    Deny,
}

/// <summary>
/// Richtlinie für Aktionen mit Wirkung nach außen (Kapitel 13 §4 B16: „Aktionen, die Programme starten oder Dateien
/// schreiben, nur mit Bestätigung bzw. Richtlinie“). Kommt aus den Einstellungen bzw. Richtlinien
/// (<see cref="PlaketteSettings.FormActionsStartPrograms"/> …).
/// </summary>
public sealed record FormActionPolicy
{
    /// <summary>Alles nach Rückfrage.</summary>
    public static FormActionPolicy ConfirmAll { get; } = new();

    /// <summary>Alles ohne Rückfrage (nur Tests und ausdrücklich freigegebene Stationen).</summary>
    public static FormActionPolicy AllowAll { get; } = new()
    {
        StartPrograms = FormActionPermission.Allow, WriteFiles = FormActionPermission.Allow, Network = FormActionPermission.Allow,
        Printer = FormActionPermission.Allow, Devices = FormActionPermission.Allow, Databases = FormActionPermission.Allow,
    };

    /// <summary>Programme starten, Dokumente öffnen.</summary>
    public FormActionPermission StartPrograms { get; init; }
    /// <summary>Dateien schreiben und löschen.</summary>
    public FormActionPermission WriteFiles { get; init; }
    /// <summary>Netz (TCP/IP, HTTP, Webdienst, Druckerstatus).</summary>
    public FormActionPermission Network { get; init; }
    /// <summary>Drucker umstellen, eigene Befehle, im Drucker speichern.</summary>
    public FormActionPermission Printer { get; init; }
    /// <summary>Geräte (serielle Schnittstelle).</summary>
    public FormActionPermission Devices { get; init; }
    /// <summary>Datenbanken verändern (SQL).</summary>
    public FormActionPermission Databases { get; init; }

    /// <summary>Die Erlaubnis für eine Wirkung.</summary>
    public FormActionPermission For(FormRisk risk) => risk switch
    {
        FormRisk.StartProgram => StartPrograms,
        FormRisk.WriteFiles => WriteFiles,
        FormRisk.Network => Network,
        FormRisk.Printer => Printer,
        FormRisk.Device => Devices,
        FormRisk.Database => Databases,
        _ => FormActionPermission.Allow,
    };

    /// <summary>Die Richtlinie aus den Einstellungen.</summary>
    public static FormActionPolicy From(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new()
        {
            StartPrograms = settings.FormActionsStartPrograms,
            WriteFiles = settings.FormActionsWriteFiles,
            Network = settings.FormActionsNetwork,
            Printer = settings.FormActionsPrinter,
            Devices = settings.FormActionsDevices,
            Databases = settings.FormActionsDatabases,
        };
    }
}

/// <summary>
/// Was die Laufzeit von der Oberfläche braucht (Meldungen, Rückfragen, Dateiauswahl, Fokus, anderes Formular). Die
/// Oberfläche (B16 <c>FormView</c>) setzt es um; Tests setzen eine eigene Umsetzung.
/// </summary>
public interface IFormHost
{
    /// <summary>Zeigt eine Meldung; Antwort: <c>ok</c>, <c>cancel</c>, <c>yes</c>, <c>no</c>, <c>abort</c>, <c>retry</c>, <c>ignore</c>.</summary>
    Task<string> ShowMessageAsync(string title, string text, string buttons, string icon, CancellationToken ct);

    /// <summary>Fragt, ob eine Aktion mit Wirkung nach außen laufen darf (Text: was sie tut).</summary>
    Task<bool> ConfirmAsync(FormRisk risk, string text, CancellationToken ct);

    /// <summary>Datei bzw. Ordner wählen lassen; null bei Abbruch.</summary>
    Task<string?> BrowseAsync(bool folder, string filter, string startFolder, string title, bool allowNonExisting, CancellationToken ct);

    /// <summary>Druckereinstellungen des Druckers bearbeiten lassen; false bei Abbruch.</summary>
    Task<bool> EditPrinterSettingsAsync(string printerName, CancellationToken ct);

    /// <summary>Ein Formular wurde geöffnet bzw. gewechselt (<see cref="FormSession.Current"/>): neu aufbauen.</summary>
    void FormChanged();

    /// <summary>Das Formular soll schließen („Beenden“).</summary>
    void CloseForm();

    /// <summary>Fokus auf das Objekt (null = das erste fokussierbare).</summary>
    void MoveFocus(string? objectId);

    /// <summary>Eine Einstellung eines Objekts hat sich zur Laufzeit geändert (Objekteigenschaft setzen, übersetzen).</summary>
    void ObjectChanged(string objectId);

    /// <summary>Werte haben sich geändert: Oberfläche neu füllen (FO-290).</summary>
    void ValuesChanged();

    /// <summary>Ein Ablauf beginnt bzw. endet (Fortschrittsanzeige, FO-300).</summary>
    void Busy(bool running);

    /// <summary>Einen Drucker einrichten (Aktion „Netzwerkdrucker einrichten“); false, wenn es nicht geht.</summary>
    bool AddPrinter(PrinterDefinition printer);
}

/// <summary>Drucken für die Aktionen: eingerichtete Drucker und rohes Senden an einen Drucker.</summary>
public interface IFormPrinting
{
    /// <summary>Die eingerichteten Drucker.</summary>
    IReadOnlyList<PrinterDefinition> Printers { get; }

    /// <summary>Der Standarddrucker oder null.</summary>
    PrinterDefinition? DefaultPrinter { get; }

    /// <summary>Sendet fertige Druckdaten (ZPL) an den Drucker.</summary>
    Task SendAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct);

    /// <summary>
    /// UX-007: wie <see cref="SendAsync"/>, mit dem Ergebnis des gemeinsamen Druckwegs – darin der Zustand des Druckers
    /// nach dem Senden (<see cref="PrintResult.PrinterState"/>; nicht bestätigt = „Gesendet (nicht bestätigt)“ im Protokoll).
    /// Ohne eigene Umsetzung: <see cref="SendAsync"/>, Zustand unbekannt.
    /// </summary>
    async Task<PrintResult> SendCheckedAsync(PrinterDefinition printer, byte[] data, string jobName, CancellationToken ct)
    {
        await SendAsync(printer, data, jobName, ct).ConfigureAwait(false);
        return new PrintResult(true, "", 0, data.Length);
    }

    /// <summary>
    /// Spezifikation 0.3 §4.2: wie <see cref="SendCheckedAsync(PrinterDefinition, byte[], string, CancellationToken)"/>, mit der
    /// Sprache der Daten und der Bindung ihres Etiketts (<see cref="PrintRoute.Language"/>, <see cref="PrintRoute.LabelLanguage"/>;
    /// null = Rohdaten bzw. unbekannt): Statusabfrage mit dem Protokoll dieser Sprache, Daten nur an einen Drucker bzw. ein
    /// Gruppenmitglied, das sie in dieser Sprache bekäme. Ohne eigene Umsetzung: ohne Sprache.
    /// </summary>
    Task<PrintResult> SendCheckedAsync(PrinterDefinition printer, byte[] data, string jobName, PrinterLanguage? language, PrinterLanguage? labelLanguage,
        CancellationToken ct) => SendCheckedAsync(printer, data, jobName, ct);

    /// <summary>Sendet Daten und liest die Antwort (Druckerstatus <c>~HS</c>); null, wenn der Drucker nicht antworten kann.</summary>
    Task<byte[]?> QueryAsync(PrinterDefinition printer, byte[] request, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Serielle Schnittstellen (Waage, Scanner) für Aktionen und Formulare.</summary>
public interface ISerialPorts
{
    /// <summary>Öffnet eine Schnittstelle.</summary>
    /// <exception cref="IOException">Die Schnittstelle gibt es nicht oder sie ist belegt (übersetzte Meldung).</exception>
    ISerialConnection Open(FormSerialPort settings);
}

/// <summary>Eine offene serielle Schnittstelle.</summary>
public interface ISerialConnection : IDisposable
{
    /// <summary>Sendet Bytes.</summary>
    void Write(byte[] data);

    /// <summary>Liest, was bis zum Ablauf von <paramref name="wait"/> ankommt.</summary>
    byte[] Read(TimeSpan wait, CancellationToken ct);

    /// <summary>Daten sind angekommen (für das Ereignis „serielle Daten“).</summary>
    event Action<byte[]>? Received;
}

/// <summary>Die Dienste der Laufzeit (Drucken, Programme, Netz, Geräte, Datenbanken); Tests ersetzen jeden einzeln.</summary>
public sealed record FormServices
{
    /// <summary>Uhr (Datum/Uhrzeit-Variablen, Zeitstempel).</summary>
    public IClock Clock { get; init; } = SystemClock.Instance;

    /// <summary>Drucken; null = kein Drucker (Druckaktionen scheitern mit Meldung).</summary>
    public IFormPrinting? Printing { get; init; }

    /// <summary>Startet ein Programm bzw. öffnet ein Dokument; gibt den Exitcode zurück (ohne Warten 0).</summary>
    public Func<ProcessStartInfo, bool, CancellationToken, Task<int>> StartProcess { get; init; } = DefaultStartProcess;

    /// <summary>Erzeugt die Verbindung für HTTP und Webdienste.</summary>
    public Func<HttpMessageHandler> HttpHandler { get; init; } = () => new SocketsHttpHandler { AllowAutoRedirect = false };

    /// <summary>Serielle Schnittstellen; null = keine (Aktionen scheitern mit Meldung).</summary>
    public ISerialPorts? Serial { get; init; }

    /// <summary>Geheime Werte (Anmeldung für HTTP und Webdienste, Modul „forms“); null = keine.</summary>
    public ISecretSource? Secrets { get; init; }

    /// <summary>Umgebung der Datenbanken (Ordner, Anmeldungen, Grenzen).</summary>
    public DatabaseContext Databases { get; init; } = new();

    /// <summary>Datei der globalen Variablen; null = Standard.</summary>
    public string? GlobalVariablesPath { get; init; }

    /// <summary>Die Stände der gemerkten Zähler, solange die Datei nicht gespeichert ist (dieselben wie auf der Seite Drucken); null = eigene je Sitzung.</summary>
    public UnsavedCounters? UnsavedCounters { get; init; }

    /// <summary>Sucht einen Exporter nach Kennung (PDF-Umleitung); Standard: die geladenen Module.</summary>
    public Func<string, ILabelExporter?> FindExporter { get; init; } =
        id => PlaketteModules.Current.Exporters.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ein Druck darf im Drucker speichern (Store, Richtlinie <c>devices.allowStore</c>).</summary>
    public bool StoreAllowed { get; init; } = true;

    /// <summary>Die Einstellungen (Drucker, Schalter) für Befehlsdateien (B19 <c>JobRunner</c>); null = Standard.</summary>
    public Settings.PlaketteSettings? Settings { get; init; }

    /// <summary>Eigene ZPL-Befehle sind erlaubt (Schalter <c>print.customZpl</c>).</summary>
    public bool CustomZplAllowed { get; init; } = true;

    /// <summary>Druck in Dateien ist erlaubt (Schalter <c>print.file</c>).</summary>
    public bool PrintToFileAllowed { get; init; } = true;

    private static async Task<int> DefaultStartProcess(ProcessStartInfo info, bool wait, CancellationToken ct)
    {
        using var process = Process.Start(info);
        if (process is null || !wait) return 0;
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return process.ExitCode;
    }
}

/// <summary>Art eines Eintrags im Ablaufprotokoll (Debugger, FO-301).</summary>
public enum FormTraceKind
{
    /// <summary>Ein Ereignis beginnt.</summary>
    Event,
    /// <summary>Eine Aktion beginnt.</summary>
    Started,
    /// <summary>Eine Aktion ist fertig.</summary>
    Finished,
    /// <summary>Eine Aktion wurde übersprungen (inaktiv oder Bedingung nicht erfüllt).</summary>
    Skipped,
    /// <summary>Warnung (ignorierter Fehler, Hinweis einer Unteraktion).</summary>
    Warning,
    /// <summary>Fehler.</summary>
    Error,
    /// <summary>Beginn einer Runde einer Schleife.</summary>
    LoopStart,
    /// <summary>Ende einer Runde einer Schleife.</summary>
    LoopEnd,
    /// <summary>Eine Variable hat einen neuen Wert.</summary>
    Value,
}

/// <summary>Ein Eintrag im Ablaufprotokoll.</summary>
/// <param name="Kind">Art.</param>
/// <param name="Text">Text in der Sprache der Oberfläche.</param>
/// <param name="ActionId">Kennung der Aktion; null bei Ereignissen und Werten.</param>
/// <param name="Depth">Verschachtelungstiefe.</param>
public sealed record FormTraceEntry(FormTraceKind Kind, string Text, string? ActionId, int Depth);

/// <summary>Fehler einer Aktion (übersetzte Meldung ohne Geheimnisse).</summary>
public class FormActionException(string message) : Exception(message)
{
    /// <summary>Wie weit ein Druck kam, an dem die Aktion scheiterte (Zähler des Auftrags); nicht gesendet ohne Angabe.</summary>
    public SendState SendState { get; init; } = SendState.NotSent;
}

/// <summary>Ein Ablauf ist an einer Aktion gescheitert; die Meldung nennt „Name (Id)“ (FO-294).</summary>
public sealed class FormRunException(string message, string actionId, Exception inner) : Exception(message, inner)
{
    /// <summary>Kennung der gescheiterten Aktion.</summary>
    public string ActionId { get; } = actionId;
}

/// <summary>Der Ablauf endet still ohne Meldung (Beenden, Abbruch einer Rückfrage, FO-297).</summary>
public sealed class FormAbortException() : Exception("abort")
{
    /// <summary>Das Formular soll danach schließen (Aktion „Beenden“).</summary>
    public bool Close { get; init; }
}
