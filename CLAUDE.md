# CLAUDE.md – Plakette

Plakette: Etiketten gestalten und auf Etikettendruckern drucken – ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL raster, Brother P-touch raster, Emulationsprofile anderer Hersteller und Rasterdruck über den Treiber (Windows, Linux, macOS). Bedienbar durch KI-Assistenten wie Claude Code (MCP-Server `Plakette.exe mcp`, Live-Verbindung zur laufenden App).

Projekt der ICT Baden GmbH, Open Source unter MIT. Plakette baut auf der Vorlage **Lupe** auf (gleicher Projektaufbau, gleiche Oberfläche, gleiche Regeln). Diese Datei ist die Arbeitsanleitung für Claude Code. Regeln für Beiträge stehen in `CONTRIBUTING.md`.

## Bauen und testen

```powershell
dotnet build Plakette.sln -c Release
tools/tests.sh   # alle Tests; unter Windows in Git Bash
dotnet run --project src/Plakette -f net10.0-windows10.0.19041.0 -- --demo
```

`tools/tests.sh` (unter Windows in Git Bash) startet alle Tests je Ziel in sechs Prozessen nebeneinander – `kern` und `ui1` bis `ui5` – und bricht ab, wenn ein Test aus der Testliste nicht gelaufen ist; die CI nimmt dasselbe Skript. Einzelne Bereiche beim Entwickeln: `dotnet test tests/Plakette.Tests -c Release -f net10.0 --filter "FullyQualifiedName~Plakette.Tests.Zpl"`. Unter Linux und macOS gibt es nur das Ziel `net10.0` (dort die Vorgabe des Skripts).

„Fertig“ heißt für jede Änderung: Build ohne Fehler und **ohne neue Warnungen**, Tests grün, keine Texte fest im Code, SPDX-Kopf in jeder neuen Datei, öffentliche Typen und Methoden mit deutscher `<summary>`, kein `TODO` ohne Eintrag in `docs/limitations.md`.

## Aufbau

- `src/Plakette.Core` (net10.0) – ohne Oberfläche und ohne Systemaufrufe:
  - `Model/` – Datei mit Etiketten, Seiten, Ebenen, Objekte (`Items/`), Einheiten (`Units.ToDots` ist die eine Rundung mm → Punkte)
  - `Data/` – Variablen, Funktionen, Datenbanken, Platzhalter-Parser `Template`, `LabelDataEngine`, Formel-Einstieg, Uhr (`IClock`)
  - `Format/` – Dateiformat `.plakette` Version 3 mit Mindestversion: geschrieben wird Version 3 nur, wenn ein Etikett cab JScript, Brother QL raster oder Brother P-touch raster bindet (auch als Ausweichdrucker), sonst Version 2 (`LabelFile.RequiredVersion`, `LabelFile`, `FormatMigration`, `LabelValidator`, `LabelSchema` → `docs/schema/plakette-3.schema.json`; `plakette-2.schema.json` bleibt eingefroren)
  - `Extensibility/` – Import-/Export-Module (`Plakette.Import.*.dll`), `ModuleCatalog`, `LabelImport`
  - `Barcodes/`, `Rendering/`, `Zpl/`, `Printing/` – Kodierung (ZXingCpp), Layout und Bild (SkiaSharp), ZPL, Druckdienst; `Printing/Languages/` – die übrigen Druckersprachen (`PrinterLanguageCatalog`, je Sprache eine Beschreibung in `Info/`, Erzeuger `LanguageWriter`, Punktraster je Sprache über `DotPitch`)
  - `Devices/` – Druckerprofile (`Profiles/`, mit Hinweisen und Einschränkungen der Emulationen), Statusabfrage je Sprache (`Status/`), Druckersuche und Sprachvorschlag (`Discovery/`), Druckerfamilien für die Oberfläche (`PrinterFamilies`: Geräteart, Hersteller, Material, passende Formate – abgeleitet aus Sprachen und Profilen)
  - `Symbols/` – Symbole fürs Etikett aus 0.3 (`SymbolSet`, Strichstärken `SymbolShapes`, Namen und Suche in fünf Sprachen `SymbolNames`, Einfügen schwarz oder weiß auf schwarzer Fläche `SymbolPlacement`); die Bibliothek mit den Symbolen aus 0.2 ist `Rendering/Drawings/Symbols/SymbolLibrary`
  - `Automation/` – Automationskern für KI-Assistenten ohne MCP-Bibliothek: Operationen auf Etiketten, Arbeitsbereich mit Kennungen, Richtlinie `ai.*`, Bereinigung, Größengrenzen, Codes (`AutomationCodes`); `Automation/Live/` – Protokoll der Live-Verbindung
  - `Platform/` – `IPlatform`, `IPrinterProvider`, `PlakettePlatform`, `UnsupportedPlatform`
  - `Settings/`, `Localization/`, `Resources/` – Einstellungen (`einstellungen.json`), Sprachen, Sprachdateien
- `src/Plakette.Platform.Windows` (Spooler RAW), `.Linux` und `.MacOS` (CUPS) – Druckerliste und Rohdruck je System; die CUPS-Anbindung steht einmal in `.Linux`, `.MacOS` verweist darauf
- `src/Plakette` – Oberfläche (Avalonia) und Befehlszeile: `Program.cs`, `App.axaml`, `AppState.cs`, `UI/` (Hauptfenster, `Pages/`, `Designer/Symbols/` – Symbolbibliothek mit Suche und Vorschau, `Theme/`, `Ai/` – Live-Server, Zustimmung, Anzeige „KI verbunden“, `PrinterUx/` – Neues Etikett „Drucker zuerst“, Medium im Designer, Druckerarten auf der Seite Drucker, Übersicht „Unterstützte Drucker“, eigene Gerätesymbole als Geometrien), `Cli/`, `Demo/`, `Services/`; `Ai/` – MCP-Server über stdio (`McpEntry`, Werkzeuge `PlaketteTools*.cs`, Live-Client; Paket `ModelContextProtocol.Core`, nur hier)
- `integrations/claude-code/plakette` – Claude-Code-Plugin (`.claude-plugin/plugin.json`, `.mcp.json`) mit den Skills `etiketten` und `einrichten` (Einrichtung durch die KI: Drucker suchen und eintragen, geladene Rolle, Testdruck; Werkzeuge in `src/Plakette/Ai/PlaketteTools.Setup.cs`); die Version im Plugin folgt der Produktversion
- `tests/Plakette.Tests` – xUnit, Oberflächentests ohne Bildschirm (`Ui/`, Avalonia.Headless); `tests/Plakette.Import.Sample` – Beispielmodul für die Tests der Erweiterungspunkte
- `tools/tests.sh` – alle Tests in mehreren Prozessen, mit Abgleich gegen die Testliste
- `tools/make-icon.py` – zeichnet `src/Plakette/Assets/plakette.png` und `plakette.ico` (Pillow)
- `docs/` – Doku; `docs/glossary.csv` mit den Fachbegriffen aller Sprachen, `docs/limitations.md` mit den bekannten Einschränkungen, `docs/hardware-test-plan.md` mit dem, was nur an echten Druckern klärbar ist, `docs/server.md` für die Setzerei, `docs/ai.md` für KI-Assistenten (englisch)
- `packaging/` – Paketierung, Richtlinienvorlagen (ADMX/ADML), Rauchtest `smoke.sh` (auch MCP-Handshake), `check-notices.py`, `sbom.py`; `installer/` – MSI (WiX)

Die Symbolschrift `src/Plakette/Assets/PlaketteIcons.ttf` (Fluent-Symbole, MIT) stammt aus Lupe, die Schriftfamilie heißt „Plakette Icons“ (nur die Namenstabelle umbenannt, Zeichen unverändert); unter Windows gilt Segoe Fluent Icons. Sie enthält nur die Zeichen, die Lupe nutzt – ein neues Symbol braucht ein Zeichen, das es darin gibt, oder wird als eigene Geometrie gezeichnet (wie die Gerätesymbole in `UI/PrinterUx/DeviceIcons.cs`).

## Clean Room

Plakette-Code entsteht nur aus der Spezifikation und aus öffentlicher Herstellerdokumentation (Programmierhandbücher der Druckersprachen, Datenblätter) sowie offenen Spezifikationen (MCP); jede Angabe zu einer Druckersprache nennt ihre Quelle (Titel, Ausgabe, Abschnitt) im Kommentar. Wessen Handbuch die Vervielfältigung untersagt (cab), dessen Texte und Beispiele kommen nicht wörtlich ins Repository. Kein Code, keine Ressourcen, Texte, Symbole oder Bilder aus fremden Etikettenprogrammen und ihren Installationen. Marken anderer Hersteller nicht im Produktnamen verwenden. Interne Analyse-Unterlagen gehören nicht ins Repository.

Interoperabilität mit fremden Dateiformaten ja (z. B. der Import von Druckdaten), aber **keine Herstellergeheimnisse im Repository**: keine Passwörter, Schlüssel oder ähnliche Werte des Herstellers – nicht im Code, nicht in Tests, Doku, Commit-Nachrichten oder Testausgaben. Braucht ein Importmodul einen geheimen Wert, bekommt es ihn nur aus der geschützten Ablage (`ISecretSource`/`PlaketteSecrets`). Tests bauen eigene Dateien mit eigenem Testpasswort; Original-Dateien anderer Programme gehören nicht ins Repository. Fremde Bezeichner aus dekompiliertem Code und Verweise auf interne Unterlagen gehören nicht in Kommentare. Schutzmaßnahmen der Benutzer (Etikettenpasswörter, Nutzungssperren, verschlüsselte Felder) werden nie umgangen.

## Regeln

- Commit-Nachrichten auf Deutsch.
- Kommentare, Log- und Trace-Meldungen auf Deutsch.
- Kein Text fest im Code (Ausnahme: Namen, Beschreibungen und Schemata der MCP-Werkzeuge, Server-Anweisungen und Prompt-Texte sind englisch und fest – stabile Schnittstelle für das Modell): jeden neuen Text in alle Sprachdateien eintragen (en, de, es, fr, zh-Hans; es, fr und zh-Hans maschinell übersetzt, Gegenlesen durch Muttersprachler steht aus), Fachbegriffe aus `docs/glossary.csv`. Unsichere Übersetzung: englischen Text eintragen, mit `TODO-übersetzen` markieren.
- Sprachdateien: je Bereich eine Familie in `src/Plakette.Core/Resources/` – `Strings` (Hülle, Allgemeines, Core-Meldungen), `DesignerStrings`, `PrintStrings` (Drucken-Seite und Druckdienst), `PrinterStrings` (Drucker-Seite und Plattform), `PageStrings` (Start, Einstellungen, Info), `CliStrings`. Dazu je Funktionsbereich eine eigene Familie: `ArrangeStrings` (Ebenen und Anordnung), `CanvasStrings` (Arbeitsfläche), `ObjectStrings` (Objekte), `TextStrings` (Text), `BarcodeStrings` (Barcodes), `ImageStrings` (Bilder), `DataStrings` (Variablen und Funktionen), `DatabaseStrings` (Datenbanken), `JobStrings` (Druck), `CatalogStrings` (Etikett, Katalog, Prüfung), `ZplImportStrings` (ZPL-Import), `ExportStrings` (Export und Austausch), `LibraryStrings` (Bibliothek und Betrieb), `ServerStrings` (Verbindung zur Setzerei), `FormStrings` (Formulare und Aktionen), `DeviceStrings` (Druckwege und Hardware), `OptionsStrings` (Optionen, Einstellungen, Setup, Hilfe), `ProductionStrings` (Produktion, IT, regulierte Umgebungen),  `JscriptStrings` (cab JScript), `QlRasterStrings` (Brother QL raster), `EmulationStrings` (Profile für Emulationen), `DiscoveryStrings` (Hersteller-Erkennung und Sprachvorschlag), `AutomationStrings` (Automationskern), `AiStrings` (MCP-Server, Drucken über KI), `LiveStrings` (Live-Verbindung), `PtRasterStrings` (Brother P-touch raster), `PrinterUxStrings` (Drucker-Erlebnis), `SymbolStrings` (Symbole fürs Etikett), `PrinterImportStrings` (Import der übrigen Druckersprachen, Rasterdaten und Bilder); Präfix = Name ohne „Strings“ plus „_“. Jede Familie in allen fünf Sprachen; `LocalizationTests` prüft Schlüssel, Platzhalter und leere Texte.
- Jede `.cs`-Datei beginnt mit `// SPDX-License-Identifier: MIT`, jede `.axaml` mit `<!-- SPDX-License-Identifier: MIT -->`.
- Neue Fremdbibliotheken nur mit freizügiger Lizenz und mit Eintrag in `THIRD-PARTY-NOTICES.txt`.
- `CHANGELOG.md` ist englisch; Änderungen kommen in den Abschnitt „Unreleased“.
- Was Vorschau, Druck oder Daten-Engine noch nicht umsetzen, ist ein Fehler am Objekt, nie still weggelassen: Wer eine Eigenschaft umsetzt, trägt sie in `Rendering/Support/` bzw. `Data/DataSupport.cs` ein. Standardwerte werden nicht gespeichert – wer einen ändert, braucht eine neue Formatversion mit Migration.
- Tests, die etwas brauchen, das fehlen kann (Windows, Linux/macOS, gebautes Programm), überspringen sich selbst (`TestSupport/*FactAttribute`).
- Wer an eine Stelle schreibt, anhängt oder löscht, die Benutzer, Befehlszeile, Formulare oder KI-Werkzeuge nennen, ruft vorher `ServerFiles.RefuseWrite`: In die Arbeitsdateien von der Setzerei schreibt nur Plakette selbst.
- Nie echte Drucker oder Netzwerkgeräte ansprechen: Tests und Ausprobieren nur gegen Simulatoren auf `127.0.0.1`, Dateien oder die Test-Plattform. Die Konfiguration von Claude Code und die echten Einstellungen des Benutzers werden nie verändert (Proben mit eigenen Ordnern in Temp).
- Neue Druckersprachen: eigener Erzeuger und eigene Beschreibung im Sprachkatalog, unabhängiger Prüf-Leser in den Tests (nur aus dem Handbuch, ohne Code von Plakette), Golden Files über `LanguageGolden`; was nur an Hardware klärbar ist, in `docs/limitations.md` und `docs/hardware-test-plan.md`.
