// SPDX-License-Identifier: MIT
using Plakette.Core.Model;
using Plakette.Core.Printing;

namespace Plakette.Core.Settings;

/// <summary>Maßeinheit der Anzeige; das Modell bleibt in Millimetern.</summary>
public enum MeasureUnit
{
    /// <summary>Millimeter.</summary>
    Millimeter,
    /// <summary>Zoll.</summary>
    Inch,
    /// <summary>Zentimeter (B11).</summary>
    Centimeter,
    /// <summary>Druckerpunkte des Etiketts (B11; hängt von dessen Auflösung ab).</summary>
    Dots,
    /// <summary>Typografischer Punkt, 1/72 Zoll (B11).</summary>
    Point,
    /// <summary>Bildschirmpixel bei 100 %, 1/96 Zoll (B11).</summary>
    Pixel,
    /// <summary>Tausendstel Zoll (B11).</summary>
    Mil,
}

/// <summary>Systemschriften in der Schriftliste des Designers (Kapitel 14 OB-582, DR-169).</summary>
public enum SystemFontsMode
{
    /// <summary>Wahlweise: der Filter „Nur Druckerschriften“ entscheidet.</summary>
    Optional,
    /// <summary>Immer ausblenden: nur Druckerschriften (z. B. für schnelle Drucke mit Druckerschriften).</summary>
    AlwaysHide,
    /// <summary>Nie ausblenden: der Filter steht nicht zur Wahl.</summary>
    NeverHide,
}

/// <summary>Einstellungen (Spezifikation §9.4) – als JSON in <c>einstellungen.json</c> gespeichert (siehe <see cref="SettingsStore"/>).</summary>
public sealed record PlaketteSettings
{
    /// <summary>
    /// Sprache der Oberfläche: "" = wie das Betriebssystem, sonst ein Code aus <c>UiLanguage.Supported</c> ("en", "de",
    /// "es", "fr", "zh-Hans"). Wirkt beim nächsten Start.
    /// </summary>
    public string Language { get; init; } = "";

    /// <summary>Maßeinheit der Anzeige.</summary>
    public MeasureUnit Unit { get; init; } = MeasureUnit.Millimeter;

    /// <summary>Rasterabstand im Designer in mm (0,1 … 20).</summary>
    public double GridMm { get; init; } = 1.0;

    /// <summary>Raster im Designer anzeigen.</summary>
    public bool ShowGrid { get; init; } = true;

    /// <summary>Beim Verschieben am Raster einrasten.</summary>
    public bool SnapToGrid { get; init; } = true;

    /// <summary>Die eingerichteten Drucker.</summary>
    public IReadOnlyList<PrinterDefinition> Printers { get; init; } = [];

    /// <summary>Kennung des Standarddruckers (<see cref="PrinterDefinition.Id"/>), null = der erste.</summary>
    public string? DefaultPrinterId { get; init; }

    /// <summary>Zuletzt verwendete Dateien, neueste zuerst (höchstens <see cref="SettingsStore.MaxRecentFiles"/>).</summary>
    public IReadOnlyList<string> RecentFiles { get; init; } = [];

    /// <summary>Standardordner für Öffnen und Speichern ("" = keiner); wird mit jedem Öffnen und Speichern gemerkt.</summary>
    public string LastFolder { get; init; } = "";

    /// <summary>Beim Start ohne Datei das zuletzt geöffnete Etikett laden.</summary>
    public bool OpenLastOnStart { get; init; }

    /// <summary>Druckerschrift neuer Texte (<c>0</c>, <c>A</c> … <c>H</c> oder eine geladene Schrift; B5, OB-583).</summary>
    public string DefaultPrinterFont { get; init; } = "0";

    /// <summary>Schriftliste: nur Druckerschriften zeigen (der gemerkte Filter, B5).</summary>
    public bool PrinterFontsOnly { get; init; }

    /// <summary>Systemschriften in der Schriftliste: wahlweise, immer ausblenden oder nie ausblenden (B5).</summary>
    public SystemFontsMode SystemFonts { get; init; } = SystemFontsMode.Optional;
    /// <summary>Datei der globalen Variablen (B8); "" = Standard (<c>Data.GlobalVariableStore.DefaultPath</c>).</summary>
    public string GlobalVariablesPath { get; init; } = "";

    // ===== B18 Optionen: alle weiteren Einstellungen (hinten angefügt; ohne Eintrag gilt das Verhalten von 0.1) =====

    /// <summary>Ordner der Etiketten: Startort von Öffnen/Speichern, wenn <see cref="LastFolder"/> leer ist, und Ausweich-Suchort ("" = Dokumente).</summary>
    public string LabelsFolder { get; init; } = "";

    /// <summary>Ordner der Bilder: Startort beim Laden eines Bildes und Ausweich-Suchort verknüpfter Bilder ("" = Bilder des Benutzers).</summary>
    public string PicturesFolder { get; init; } = "";

    /// <summary>Ordner der Datenbanken (CSV, Excel, SQLite …): Startort und Ausweich-Suchort ("" = Dokumente).</summary>
    public string DatabaseFolder { get; init; } = "";

    /// <summary>Ordner der Formulare und Solutions ("" = Dokumente).</summary>
    public string FormsFolder { get; init; } = "";

    /// <summary>Zuletzt verwendete Ordner, neueste zuerst (höchstens <see cref="SettingsStore.MaxRecentFiles"/>).</summary>
    public IReadOnlyList<string> RecentFolders { get; init; } = [];

    /// <summary>Hell, dunkel oder wie das System.</summary>
    public ThemePreference Theme { get; init; } = ThemePreference.System;

    /// <summary>Akzentfarbe: die des Systems oder das Petrol des Plakette-Symbols.</summary>
    public AccentPreference Accent { get; init; } = AccentPreference.System;

    /// <summary>Schriftart neuer Textobjekte.</summary>
    public TextFont NewTextFont { get; init; } = TextFont.Printer;

    /// <summary>Schriftfamilie neuer Texte mit Grafikschrift ("" = Inter).</summary>
    public string NewTextFontFamily { get; init; } = "";

    /// <summary>Schrifthöhe neuer Texte in mm (wie <see cref="TextItemBase.FontHeightMm"/>, 1 … 100).</summary>
    public double NewTextHeightMm { get; init; } = 4.0;

    /// <summary>Neue Texte fett.</summary>
    public bool NewTextBold { get; init; }

    /// <summary>Neue Texte kursiv.</summary>
    public bool NewTextItalic { get; init; }

    /// <summary>Strichstärke neuer Linien in mm.</summary>
    public double NewLineThicknessMm { get; init; } = 0.5;

    /// <summary>Strichart neuer Linien.</summary>
    public LineStyle NewLineStyle { get; init; } = LineStyle.Solid;

    /// <summary>Farbe neuer Linien ("" = schwarz, sonst #RRGGBB).</summary>
    public string NewLineColor { get; init; } = "";

    /// <summary>Strichstärke neuer Rechtecke in mm.</summary>
    public double NewRectangleThicknessMm { get; init; } = 0.5;

    /// <summary>Strichart des Umrisses neuer Rechtecke.</summary>
    public LineStyle NewRectangleOutlineStyle { get; init; } = LineStyle.Solid;

    /// <summary>Füllung neuer Rechtecke.</summary>
    public FillStyle NewRectangleFillStyle { get; init; } = FillStyle.None;

    /// <summary>Linienfarbe neuer Rechtecke ("" = schwarz).</summary>
    public string NewRectangleLineColor { get; init; } = "";

    /// <summary>Füllfarbe neuer Rechtecke ("" = schwarz).</summary>
    public string NewRectangleFillColor { get; init; } = "";

    /// <summary>Eckenrundung neuer Rechtecke (0 … 8 wie ZPL <c>^GB</c>).</summary>
    public int NewRectangleRounding { get; init; }

    /// <summary>Strichstärke neuer Ellipsen in mm.</summary>
    public double NewEllipseThicknessMm { get; init; } = 0.5;

    /// <summary>Strichart des Umrisses neuer Ellipsen.</summary>
    public LineStyle NewEllipseOutlineStyle { get; init; } = LineStyle.Solid;

    /// <summary>Füllung neuer Ellipsen.</summary>
    public FillStyle NewEllipseFillStyle { get; init; } = FillStyle.None;

    /// <summary>Linienfarbe neuer Ellipsen ("" = schwarz).</summary>
    public string NewEllipseLineColor { get; init; } = "";

    /// <summary>Füllfarbe neuer Ellipsen ("" = schwarz).</summary>
    public string NewEllipseFillColor { get; init; } = "";

    /// <summary>Die zuletzt an einem Objekt eingestellten Stilwerte (Schrift, Linie, Füllung) werden Vorgabe für neue Objekte.</summary>
    public bool RememberLastStyle { get; init; } = true;

    /// <summary>Breite des nächsten neuen Etiketts in mm (Seite Start, zuletzt verwendet).</summary>
    public double NewLabelWidthMm { get; init; } = 100;

    /// <summary>Höhe des nächsten neuen Etiketts in mm.</summary>
    public double NewLabelHeightMm { get; init; } = 50;

    /// <summary>Auflösung des nächsten neuen Etiketts (203, 300, 600).</summary>
    public int NewLabelDpi { get; init; } = 203;

    /// <summary>Präfix für die Namen neuer Variablen ("" = nach Art: Eingabe1, Zähler1 …).</summary>
    public string VariablePrefix { get; init; } = "";

    /// <summary>Senkrechter Rasterabstand in mm; null = wie <see cref="GridMm"/>.</summary>
    public double? GridYMm { get; init; }

    /// <summary>Versatz des Rasters waagerecht in mm (vom linken Rand).</summary>
    public double GridOffsetXMm { get; init; }

    /// <summary>Versatz des Rasters senkrecht in mm (vom oberen Rand).</summary>
    public double GridOffsetYMm { get; init; }

    /// <summary>Beim Verschieben an Kanten und Mitten anderer Objekte einrasten (Arbeitsfläche, B3).</summary>
    public bool SnapToObjects { get; init; } = true;

    /// <summary>Auswahlrahmen: Objekte ganz eingeschlossen oder nur berührt.</summary>
    public RubberBandMode RubberBand { get; init; } = RubberBandMode.Enclosed;

    /// <summary>
    /// Marker am Objekt: Namen aller Objekte (bis 1.6.0 war das die Vorgabe; am gewählten und an dem unter der Maus steht der
    /// Name immer).
    /// </summary>
    public bool ShowNameMarker { get; init; }

    /// <summary>Marker am Objekt: Druckerelement (statt Grafik).</summary>
    public bool ShowPrinterElementMarker { get; init; } = true;

    /// <summary>Marker am Objekt: Datenquelle.</summary>
    public bool ShowDataSourceMarker { get; init; } = true;

    /// <summary>Marker am Objekt: Zähler.</summary>
    public bool ShowCounterMarker { get; init; } = true;

    /// <summary>Marker am Objekt: gesperrt.</summary>
    public bool ShowLockedMarker { get; init; } = true;

    /// <summary>Marker am Objekt: Ereignisse (Formulare, B16).</summary>
    public bool ShowEventsMarker { get; init; } = true;

    /// <summary>Werkzeugkasten mit Beschriftung der Werkzeuge.</summary>
    public bool ShowToolboxLabels { get; init; } = true;

    // PrinterFontsOnly (nur Druckerschriften in der Schriftliste) steht oben bei B5; die Optionen schalten dieselbe Einstellung

    /// <summary>Eingerichteter Drucker, an den neue Etiketten gebunden werden (<see cref="PrinterDefinition.Id"/>); null = keiner.</summary>
    public string? NewLabelPrinterId { get; init; }

    /// <summary>Quelle der Druckereinstellungen neuer Etiketten: die im Etikett gespeicherten oder die des Druckers.</summary>
    public PrinterSettingsSource PrinterSettingsSource { get; init; } = PrinterSettingsSource.Label;

    /// <summary>Höchstzahl der Seiten in der Druckvorschau (1 … 10 000).</summary>
    public int PreviewMaxPages { get; init; } = 10000;

    /// <summary>Vorschaubilder der zuletzt verwendeten Etiketten auf der Seite Start.</summary>
    public bool ShowThumbnails { get; init; } = true;

    /// <summary>
    /// UX-007: Netzwerkdrucker vor und nach dem Senden nach ihrem Zustand fragen; ein Fehler (Papier aus, Kopf offen, Pause)
    /// verhindert das Senden.
    /// </summary>
    public bool CheckPrinterStatus { get; init; } = true;

    /// <summary>Ohne Datei mit der Seite Start beginnen (sonst gleich im Designer mit einem neuen Etikett).</summary>
    public bool ShowStartPage { get; init; } = true;

    /// <summary>Neu/Öffnen mit einem schon offenen Etikett startet ein eigenes Plakette-Fenster (eigener Prozess).</summary>
    public bool OpenInNewWindow { get; init; }

    /// <summary>Ein zweiter Start übergibt seine Datei an das laufende Plakette und endet (Einzelinstanz).</summary>
    public bool SingleInstance { get; init; }

    /// <summary>Erster Start ist erledigt (die Begrüßung auf der Seite Start wurde geschlossen).</summary>
    public bool FirstRunDone { get; init; }

    /// <summary>Opt-in: beim Start nach einer neuen Version fragen (nur die Versionsnummer, keine Daten über den Rechner).</summary>
    public bool CheckForUpdates { get; init; }

    /// <summary>Adresse der Versionsabfrage ("" = Releases des Repositorys); nur https.</summary>
    public string UpdateFeedUrl { get; init; } = "";

    /// <summary>Vor dem Entfernen eines Druckers nachfragen.</summary>
    public bool ConfirmRemovePrinter { get; init; } = true;

    /// <summary>Vor einem Druck mit mehr Etiketten nachfragen (0 = nie).</summary>
    public int ConfirmPrintAbove { get; init; } = 1000;

    /// <summary>Speichern von Etiketten und Schriften im Drucker erlaubt (Richtlinie <c>devices.allowStore</c>).</summary>
    public bool AllowStoreInPrinter { get; init; } = true;

    /// <summary>Geheime Werte ohne Schlüsselbund des Systems in einer nur für den Benutzer lesbaren Datei ablegen (Linux).</summary>
    public bool AllowUnprotectedSecrets { get; init; } = true;

    /// <summary>Abgeschaltete Funktionen (Kennungen aus <see cref="Policies.FeatureSwitches"/>), z. B. „object.rfid“.</summary>
    public IReadOnlyList<string> DisabledFeatures { get; init; } = [];

    /// <summary>Eigene Adressen der Hilfe-Links („UserGuide“, „Support“, „HomePage“, „Training“, „KnowledgeBase“ → https-Adresse).</summary>
    public IReadOnlyDictionary<string, string> Links { get; init; } = new Dictionary<string, string>();

    /// <summary>Lage und Größe des Hauptfensters; null = Standard (mittig).</summary>
    public WindowPlacement? MainWindow { get; init; }

    /// <summary>Breiten und Höhen der Bereiche (Trenner) je Seite, z. B. „designer.left“ → 160.</summary>
    public IReadOnlyDictionary<string, double> Panels { get; init; } = new Dictionary<string, double>();

    /// <summary>Eigener Proxy für Verbindungen ins Netz (Versionsabfrage), z. B. „http://proxy:8080“; "" = der des Systems.</summary>
    public string ProxyAddress { get; init; } = "";

    /// <summary>Benutzername am eigenen Proxy ("" = ohne Anmeldung); das Passwort liegt bei den geheimen Werten (Modul „proxy“).</summary>
    public string ProxyUser { get; init; } = "";

    // ===== R1-Rest: Ansicht des Designers und Namen der geheimen Werte (hinten angefügt) =====

    /// <summary>Druckbereich (rote Linie) und Ränder auf der Arbeitsfläche zeigen.</summary>
    public bool ShowPrintArea { get; init; } = true;

    /// <summary>Hilfslinien je Etikettdatei, zuletzt geänderte zuerst (höchstens <see cref="ViewMemory.MaxGuideFiles"/>).</summary>
    public IReadOnlyList<FileGuides> Guides { get; init; } = [];

    /// <summary>
    /// Verständliche Namen der geheimen Werte („Modul/Schlüssel“ → z. B. Art, Server, Datenbank und Benutzer einer
    /// Datenbankanmeldung); ohne die Geheimnisse selbst.
    /// </summary>
    public IReadOnlyDictionary<string, string> SecretNames { get; init; } = new Dictionary<string, string>();
    /// <summary>B17: Muster erlaubter Drucker (Name, Ziel, Treiber; <c>*</c>/<c>?</c>); leer = alle.</summary>
    public IReadOnlyList<string> AllowedPrinters { get; init; } = [];

    /// <summary>B17: Muster gesperrter Drucker (Name, Ziel, Treiber; <c>*</c>/<c>?</c>).</summary>
    public IReadOnlyList<string> BlockedPrinters { get; init; } = [];

    /// <summary>B17: Druckersuche auch über mDNS (Anfrage an alle Geräte im Netz; Opt-in).</summary>
    public bool DiscoveryMdns { get; init; }

    /// <summary>B17: Druckersuche fragt gefundene Drucker über SNMP nach Name und Modell (Opt-in).</summary>
    public bool DiscoverySnmp { get; init; }

    /// <summary>B17: SNMP-Community der Druckersuche (nur lesen).</summary>
    public string SnmpCommunity { get; init; } = "public";
    // ===== B11 Etikett, Katalog, Prüfung (hinten angefügt) =====

    /// <summary>
    /// Firmenkatalog der Etikettenvorlagen (E7): Pfad einer Katalogdatei (JSON), meist auf einer Freigabe und per
    /// Richtlinie <c>catalog.company</c> gesetzt; nur gelesen. "" = keiner.
    /// </summary>
    public string CompanyStockCatalog { get; init; } = "";

    /// <summary>Datei der eigenen Etikettenvorlagen ("" = <c>etikettenkatalog.json</c> im Datenordner des Benutzers).</summary>
    public string UserStockCatalog { get; init; } = "";

    /// <summary>Live-ZPL-Ansicht neben der Arbeitsfläche zeigen (E14).</summary>
    public bool ShowZplView { get; init; }

    /// <summary>Liste der Etikett-Prüfung unter der Arbeitsfläche zeigen (E9).</summary>
    public bool ShowLabelCheck { get; init; } = true;

    /// <summary>Vor dem Druck die Etikett-Prüfung zeigen, wenn sie etwas findet (E9).</summary>
    public bool CheckBeforePrint { get; init; } = true;
    /// <summary>B14: Betriebsart für Bediener (Richtlinie <c>operator.mode</c>): alles, ohne Speichern, nur lesen, nur drucken.</summary>
    public Library.OperatorMode OperatorMode { get; init; }

    /// <summary>B14: Ordner der Vorlagenbibliotheken (lokal oder Netzlaufwerk); die erste ist die Standardbibliothek (Richtlinie <c>library.folders</c>).</summary>
    public IReadOnlyList<string> LibraryFolders { get; init; } = [];

    /// <summary>B14: Name in Versionen, Freigaben und Sperren der Bibliothek ("" = Anmeldename).</summary>
    public string LibraryUserName { get; init; } = "";

    /// <summary>B14: Vorlagen der Bibliothek lassen sich erst nach dem Auschecken bearbeiten (Richtlinie <c>library.requireCheckOut</c>).</summary>
    public bool LibraryRequireCheckOut { get; init; } = true;
    /// <summary>B19: Druckprotokoll, Nachdruck, Freigaben, Nur-lesen, Hotfolder und lokale Druck-API.</summary>
    public Production.ProductionSettings Production { get; init; } = new();
    // ================= B16 Formulare und Aktionen =================

    /// <summary>Waagerechter Rasterabstand im Formular-Designer in Pixeln (UI-1136, eigenes Raster der Formulare, UI-477).</summary>
    public int FormGridX { get; init; } = 10;

    /// <summary>Senkrechter Rasterabstand im Formular-Designer in Pixeln (UI-1137).</summary>
    public int FormGridY { get; init; } = 10;

    /// <summary>Schrift neuer Formularobjekte (UI-1112).</summary>
    public string FormFontName { get; init; } = "Segoe UI";

    /// <summary>Formularaktionen, die Programme starten oder Dokumente öffnen: nach Rückfrage, erlaubt oder nie (Richtlinie).</summary>
    public Forms.FormActionPermission FormActionsStartPrograms { get; init; } = Forms.FormActionPermission.Confirm;

    /// <summary>Formularaktionen, die Dateien schreiben oder löschen.</summary>
    public Forms.FormActionPermission FormActionsWriteFiles { get; init; } = Forms.FormActionPermission.Confirm;

    /// <summary>Formularaktionen, die ins Netz gehen (TCP/IP, HTTP, Webdienst, Druckerstatus).</summary>
    public Forms.FormActionPermission FormActionsNetwork { get; init; } = Forms.FormActionPermission.Confirm;

    /// <summary>Formularaktionen, die Drucker umstellen, eigene Befehle senden oder im Drucker speichern.</summary>
    public Forms.FormActionPermission FormActionsPrinter { get; init; } = Forms.FormActionPermission.Confirm;

    /// <summary>Formularaktionen, die Geräte ansprechen (serielle Schnittstelle).</summary>
    public Forms.FormActionPermission FormActionsDevices { get; init; } = Forms.FormActionPermission.Confirm;

    /// <summary>Formularaktionen, die Datenbanken verändern (SQL).</summary>
    public Forms.FormActionPermission FormActionsDatabases { get; init; } = Forms.FormActionPermission.Confirm;

    /// <summary>
    /// Ordner der freigegebenen Vorlagen für die Druckstation (IC-578): Die Druckstation bietet nur Etiketten aus diesem
    /// Ordner an; "" = nur das offene Etikett. Als Richtlinie gesetzt, kann der Bediener ihn nicht ändern.
    /// </summary>
    public string PrintStationFolder { get; init; } = "";

    /// <summary>
    /// Sicherheit (SEC-001): Dateien auf anderen Rechnern, die ein Dokument nennt (Bilder, „Mit Datei verknüpfen“, Daten,
    /// Formularaktionen) – nach Rückfrage, immer oder nie (Richtlinie <c>files.remote</c>). Vorschaubilder greifen nie zu.
    /// </summary>
    public Security.RemoteFileAccess RemoteFiles { get; init; } = Security.RemoteFileAccess.Ask;

    /// <summary>Rechner, deren Dateien ohne Rückfrage gelten (Richtlinie <c>files.trustedHosts</c>, z. B. „fileserver“).</summary>
    public IReadOnlyList<string> TrustedFileHosts { get; init; } = [];

    /// <summary>
    /// Sicherheit (SEC-019): Verbindungen zu Datenbankservern auf anderen Rechnern auch ohne geprüftes TLS (Richtlinie
    /// <c>database.allowUnencrypted</c>); aus = TLS mit Prüfung von Zertifikat und Name. Eine Datei kann das nie ändern.
    /// </summary>
    public bool AllowUnencryptedDatabases { get; init; }

    /// <summary>
    /// Gespeicherte Datenquellen der Firma (Richtlinie <c>dataSources.file</c>): eine Datei <c>datenquellen.json</c>, lokal
    /// oder auf einem Netzlaufwerk, deren Datenquellen auf der Seite <i>Datenquellen</i> nur lesend erscheinen; "" = keine.
    /// </summary>
    public string DataSourcesFile { get; init; } = "";

    /// <summary>
    /// Sicherheit (SEC-008): öffentliche Schlüssel der Freigebenden (Base64, ECDSA P-256), Richtlinie
    /// <c>production.approverKeys</c>. Gilt nur als Richtlinie – ein Wert in der Datei des Benutzers wird nie als Anker genommen.
    /// </summary>
    public IReadOnlyList<string> ApproverKeys { get; init; } = [];

    // ===== C8 KI-Assistenten (0.3, hinten angefügt; Spezifikation 0.3 §6.6). Leitplanken, keine Sicherheitsgrenze (§2). =====

    /// <summary>
    /// KI-Assistenten dürfen Plakette über MCP bedienen (Richtlinie <c>ai.enabled</c>, Standard an, E4). Aus: Jedes Werkzeug
    /// antwortet <c>ai.disabled</c>, die Live-Verbindung ist aus.
    /// </summary>
    public bool AiEnabled { get; init; } = true;

    /// <summary>Die KI darf Etiketten speichern und in Dateien exportieren (Richtlinie <c>ai.allowWrite</c>, Standard an).</summary>
    public bool AiAllowWrite { get; init; } = true;

    /// <summary>
    /// Ordner, in die die KI schreiben darf (Richtlinie <c>ai.folders</c>); leer = Etikettenordner, der eigene Ordner
    /// <c>plakette-ki</c> und <c>CLAUDE_PROJECT_DIR</c> (E7).
    /// </summary>
    public IReadOnlyList<string> AiFolders { get; init; } = [];

    /// <summary>Die KI darf Datenbankinhalte und Datensätze lesen – Vorschau, aufgelöste Werte, Druck (Richtlinie <c>ai.readData</c>, Standard aus).</summary>
    public bool AiReadData { get; init; }

    /// <summary>Die KI darf drucken und den Druckerstatus abfragen (Richtlinie <c>ai.allowPrint</c>, Standard aus).</summary>
    public bool AiAllowPrint { get; init; }

    /// <summary>Höchstzahl der Etiketten je Druck über die KI (Menge × Kopien × Datensätze; Richtlinie <c>ai.maxQuantity</c>, 1 … 1 000 000, Standard 10, E6).</summary>
    public int AiMaxQuantity { get; init; } = 10;

    /// <summary>Die laufende App nimmt Verbindungen von KI-Assistenten an (Live-Verbindung, Richtlinie <c>ai.live</c>, Standard aus).</summary>
    public bool AiLive { get; init; }

    // ===== Einfache Ansicht (hinten angefügt; ohne Eintrag gilt die vollständige Ansicht wie bisher) =====

    /// <summary>
    /// Ansicht der Oberfläche: vollständig (alle Funktionen) oder einfach (nur Etikett gestalten und drucken; Richtlinie
    /// <c>ui.viewMode</c>). Bestehende Einstellungsdateien ohne Eintrag behalten die vollständige Ansicht.
    /// </summary>
    public ViewMode ViewMode { get; init; } = ViewMode.Full;

    /// <summary>Beim Start nicht mehr nach der Ansicht fragen (Richtlinie <c>ui.hideViewModePrompt</c>).</summary>
    public bool HideViewModePrompt { get; init; }

    // ===== Testetikett (hinten angefügt; ohne Eintrag gilt die Werbefassung wie bisher) =====

    /// <summary>
    /// Das Testetikett (Druckerkarte, KI-Assistent) wirbt für ICT Baden – Logo, Werbetext, QR-Code, Fußzeile (Richtlinie
    /// <c>testLabel.branding</c>, Standard an); aus = neutrale Fassung nur mit den Prüfteilen.
    /// </summary>
    public bool TestLabelBranding { get; init; } = true;

    // ===== Vertraute Programme der Live-Verbindung (hinten angefügt; ohne Eintrag wird wie bisher jedes Mal gefragt) =====

    /// <summary>
    /// Programme (Namen der MCP-Clients wie in der Rückfrage, ohne Version, z. B. „claude-code“), die sich ohne Rückfrage mit
    /// der laufenden App verbinden (Richtlinie <c>ai.liveTrusted</c>); „*“ vertraut jedem Programm. Die Namen meldet der
    /// Client selbst – eine Leitplanke, keine Sicherheitsgrenze. Ein KI-Assistent kann die Liste nie selbst ändern.
    /// </summary>
    public IReadOnlyList<string> AiLiveTrusted { get; init; } = [];

    // ===== Server Setzerei (hinten angefügt; ohne Eintrag gibt es keine Verbindung und keine Anfrage ins Netz) =====

    /// <summary>
    /// Adresse des Servers Setzerei (Richtlinie <c>server.url</c>), z. B. <c>https://etiketten.example/</c>; "" = keiner. Nur
    /// https, unverschlüsselt nur zu diesem Rechner. Die Anmeldung steht nie hier, sondern bei den geheimen Werten.
    /// </summary>
    public string ServerUrl { get; init; } = "";

    /// <summary>Keine Verbindung zu einer Setzerei (Richtlinie <c>server.disabled</c>): Plakette bietet sie nicht an und fragt keinen Server.</summary>
    public bool ServerDisabled { get; init; }
}

/// <summary>Ansicht der Oberfläche: alle Funktionen oder nur das Wichtigste.</summary>
public enum ViewMode
{
    /// <summary>Vollständig: alle Seiten, Werkzeuge und Eigenschaften.</summary>
    Full,
    /// <summary>Einfach: Etikett gestalten und drucken – Formulare, Bibliothek, Verlauf und Expertenfunktionen ausgeblendet.</summary>
    Simple,
}

/// <summary>Theme der Oberfläche.</summary>
public enum ThemePreference
{
    /// <summary>Wie das Betriebssystem (Wechsel folgen sofort).</summary>
    System,
    /// <summary>Immer hell.</summary>
    Light,
    /// <summary>Immer dunkel.</summary>
    Dark,
}

/// <summary>Akzentfarbe der Oberfläche.</summary>
public enum AccentPreference
{
    /// <summary>Akzentfarbe des Systems.</summary>
    System,
    /// <summary>Das Petrol des Plakette-Symbols, auf jedem System gleich.</summary>
    Plakette,
}

/// <summary>Was der Auswahlrahmen auf der Arbeitsfläche wählt.</summary>
public enum RubberBandMode
{
    /// <summary>Nur Objekte, die ganz im Rahmen liegen.</summary>
    Enclosed,
    /// <summary>Alle Objekte, die der Rahmen berührt.</summary>
    Touching,
}

/// <summary>Woher neue Etiketten ihre Druckereinstellungen (Schwärzung, Geschwindigkeit …) nehmen.</summary>
public enum PrinterSettingsSource
{
    /// <summary>Die im Etikett gespeicherten Werte werden gesendet.</summary>
    Label,
    /// <summary>Die Einstellungen des Druckers gelten (<see cref="PrinterBinding.IgnoreStoredSettings"/>).</summary>
    Printer,
}

/// <summary>Lage und Größe eines Fensters in Bildschirmpunkten.</summary>
public sealed record WindowPlacement
{
    /// <summary>Linke Kante.</summary>
    public int X { get; init; }

    /// <summary>Obere Kante.</summary>
    public int Y { get; init; }

    /// <summary>Breite (ohne Rahmen).</summary>
    public double Width { get; init; }

    /// <summary>Höhe (ohne Rahmen).</summary>
    public double Height { get; init; }

    /// <summary>Maximiert.</summary>
    public bool Maximized { get; init; }
}
