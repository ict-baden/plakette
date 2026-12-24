<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Settings</sub>

# Settings

Every setting, its default and where it applies – the settings file `einstellungen.json` behind the pages *Settings* and *Printers*, and how administrators preset or enforce settings for all users of a computer.

**Contents:** [Overview](#overview) · [General](#general) · [Appearance](#appearance) · [Grid](#grid) · [Files and folders](#files-and-folders) · [New objects and labels](#new-objects-and-labels) · [Designer](#designer) · [Printing](#printing) · [Start](#start) · [Confirmations](#confirmations) · [Privacy and updates](#privacy-and-updates) · [Secret values](#secret-values) · [Library and operation](#library-and-operation) · [Printers](#printers) · [AI assistants](#ai-assistants) · [Remembered automatically](#remembered-automatically) · [The settings file](#the-settings-file) · [Defaults and policies](#defaults-and-policies) · [Broken or locked file](#broken-or-locked-file)

## Overview

Changes apply and are saved **immediately**; there is no *Save* or *OK* button. The buttons at the top of the page *Settings* jump to a section, <kbd>Ctrl</kbd>+<kbd>,</kbd> (<kbd>⌘</kbd>+<kbd>,</kbd> on macOS) opens the page from anywhere, and <kbd>F1</kbd> opens the help for it. Settings are per user. The demo (`--demo`) changes them only until it quits and saves nothing. A lock symbol and *Set by your organisation* mean that a [policy](#defaults-and-policies) fixes the value; it cannot be changed on the page.

| Section | Setting | Default | Key in the settings file |
|---|---|---|---|
| *General* | *Language* | *System language* | `Language` |
| | *Unit of measurement* | *Millimetres* | `Unit` |
| *Appearance* | *Theme* | *Like the system* | `Theme` |
| | *Accent colour* | *Accent colour of the system* | `Accent` |
| | *View* | full | `ViewMode` |
| *Grid* | *Grid size* (horizontal) | 1.0 mm | `GridMm` |
| | *Show grid* | on | `ShowGrid` |
| | *Snap to grid* | on | `SnapToGrid` |
| *Grid and snapping* | *Vertical grid size* | same as horizontal | `GridYMm` |
| | *Grid offset* horizontal / vertical | 0 / 0 mm | `GridOffsetXMm`, `GridOffsetYMm` |
| | *Snap to objects* | on | `SnapToObjects` |
| *Files* | *Default folder* | not set | `LastFolder` |
| | *Open last label on start* | off | `OpenLastOnStart` |
| *Folders* | *Labels*, *Pictures*, *Databases*, *Forms* folder | not set (Documents) | `LabelsFolder`, `PicturesFolder`, `DatabaseFolder`, `FormsFolder` |
| | *Recently used folders* | none | `RecentFolders` |
| | *File of the global variables* | [the file in the data folder](data-and-privacy.md#what-is-stored-where) | `GlobalVariablesPath` |
| *New objects and labels* | *Use the last style for new objects* | on | `RememberLastStyle` |
| | *New texts*: font, family, size, bold, italic | printer font, Inter, 11.3 pt (4 mm), off, off | `NewTextFont`, `NewTextFontFamily`, `NewTextHeightMm`, `NewTextBold`, `NewTextItalic` |
| | *New lines*: thickness, style, colour | 0.5 mm, solid, black | `NewLineThicknessMm`, `NewLineStyle`, `NewLineColor` |
| | *New rectangles*: thickness, line style, fill, line and fill colour, rounding | 0.5 mm, solid, none, black, black, 0 | `NewRectangleThicknessMm`, `NewRectangleOutlineStyle`, `NewRectangleFillStyle`, `NewRectangleLineColor`, `NewRectangleFillColor`, `NewRectangleRounding` |
| | *New ellipses*: thickness, line style, fill, line and fill colour | 0.5 mm, solid, none, black, black | `NewEllipseThicknessMm`, `NewEllipseOutlineStyle`, `NewEllipseFillStyle`, `NewEllipseLineColor`, `NewEllipseFillColor` |
| | *New labels*: width, height, resolution | 100 × 50 mm, 203 dpi | `NewLabelWidthMm`, `NewLabelHeightMm`, `NewLabelDpi` |
| | *Name prefix for new variables* | by kind | `VariablePrefix` |
| *Designer* | *Selection frame* | objects completely inside | `RubberBand` |
| | *Markers on objects* (all names, printer element, data source, counter, locked, events) | all on except *All names* | `ShowNameMarker`, `ShowPrinterElementMarker`, `ShowDataSourceMarker`, `ShowCounterMarker`, `ShowLockedMarker`, `ShowEventsMarker` |
| | *Toolbox labels* | on | `ShowToolboxLabels` |
| | *Printer fonts only* | off | `PrinterFontsOnly` |
| *Printing* | *Printer for new labels* | none | `NewLabelPrinterId` |
| | *Printer settings of new labels* | saved in the label | `PrinterSettingsSource` |
| | *Pages in the print preview* | 10 000 | `PreviewMaxPages` |
| | *Storing in the printer* | allowed | `AllowStoreInPrinter` |
| | *Promotion on the test label* | on | `TestLabelBranding` |
| file only | *Check printer status before printing* | on | `CheckPrinterStatus` |
| *Start* | *Begin with the start page* | on | `ShowStartPage` |
| | *Thumbnails of recent labels* | on | `ShowThumbnails` |
| | *Each label in its own window* | off | `OpenInNewWindow` |
| | *Only one Plakette at a time* | off | `SingleInstance` |
| | *Show welcome* (first start) | shown once | `FirstRunDone` |
| | *Ask for the view at start* | on, until *Don’t show again* | `HideViewModePrompt` |
| *Confirmations* | *Confirm removing a printer* | on | `ConfirmRemovePrinter` |
| | *Confirm large print jobs* | above 1000 labels | `ConfirmPrintAbove` |
| *Privacy and updates* | *Check for new versions* | **off** (opt-in) | `CheckForUpdates` |
| *Secret values* | see [Secret values](#secret-values) | – | not in the file |
| page *Printers* | the set-up printers | none | `Printers` |
| | the default printer | the first printer | `DefaultPrinterId` |
| | *Also search via mDNS*, *Ask found printers via SNMP for name and model* (printer search) | off, off | `DiscoveryMdns`, `DiscoverySnmp` |
| file only | *SNMP community* of the printer search | `public` | `SnmpCommunity` |
| *Privacy and updates* | *Proxy* address and user (password with the secret values) | the proxy of the system | `ProxyAddress`, `ProxyUser` |
| administrators only | address of the version check | the releases of the repository | `UpdateFeedUrl` |
| | own help links | the repository and ict-baden.de | `Links` |
| | switched-off functions | none | `DisabledFeatures` |
| | secret values without keyring (Linux) | allowed | `AllowUnprotectedSecrets` |
| *Production and automation* | print log, values for reprints, reason for reprints, approval lock, approval list, four-eyes principle, read-only mode, hotfolders, local print API (only the hash of the token) | log on, values on, reason on, everything else off | `Production` (`logEnabled`, `logFolder`, `storeValues`, `reprintReasonRequired`, `approvalLock`, `approvalListPath`, `fourEyes`, `readOnly`, `hotfolders`, `api`) – see [Production and automation](production.md) |
| [*AI assistants*](#ai-assistants) | *Allow AI assistants* | **on** | `AiEnabled` |
| | *Save and export* | on | `AiAllowWrite` |
| | *Folders for writing* | empty (labels folder, `plakette-ki`, project folder) | `AiFolders` |
| | *Read database contents* | off | `AiReadData` |
| | *Print* | off | `AiAllowPrint` |
| | *Most labels per print* | 10 | `AiMaxQuantity` |
| | *Live connection to this app* | off | `AiLive` |
| | *Trusted programs* | none | `AiLiveTrusted` |
| remembered | recently used labels, window, panel sizes, guides, names of secret values | – | `RecentFiles`, `MainWindow`, `Panels`, `Guides`, `SecretNames` |

## General

***Language*** – *System language* or one of the five languages, each listed in its own name; Spanish, French and Chinese are marked as machine translations. Takes effect the next time Plakette starts. The environment variable `PLAKETTE_LANGUAGE` (`en`, `de`, `es`, `fr`, `zh-Hans`) and the start switch `--language` override the setting for one run – the variable also for the command line. Number and date formats follow the regional settings of the system, not the language.

***Unit of measurement*** – *Millimetres* or *Inches*: rulers, property cards and the size on the page *Start*. Labels are always stored in millimetres; this changes only the display.

## Appearance

***Theme*** – *Like the system* (default; changes of the system apply at once), *Light* or *Dark*. Takes effect immediately, in every window.

***Accent colour*** – the accent colour of the system (default) or the petrol of the Plakette icon, the same on every system. It colours buttons, switches and selections.

***View*** (`ViewMode`, policy `ui.viewMode`) – `Full` (default, all features) or `Simple` (only what you need to design and print a label, see [Simple view](usage.md#simple-view)). The same as the switch *Simple view* at the bottom left; takes effect immediately. Settings files without the entry keep the full view.

## Grid

***Grid size*** – the horizontal distance between grid points, 0.1 to 20 mm, always in millimetres (also with inches as unit). The arrow keys move a selection by one grid step, duplicates are placed one grid step (at least 1 mm) away, and new objects land on the grid.

***Show grid*** – draws the grid on the label in the designer. It is never printed.

***Snap to grid*** – while dragging, the dragged object (or the dragged edge of a handle) snaps to grid points; the others follow by the same distance. Arrow keys, *Align* and *Rotate* do not snap.

Under ***Grid and snapping***:

- ***Vertical grid size*** – *Same as horizontal* (default) or its own distance, 0.1 to 20 mm. Drawing, snapping, inserting and the arrow keys use it for the vertical direction.
- ***Grid offset*** – shifts the grid away from the left and top edge of the label (0 to 100 mm), e.g. for a border that is not printed. Grid lines and snapping follow it.
- ***Snap to objects*** – edges and centres of other objects attract the dragged object. The work surface evaluates it together with the alignment guides; the snapping mode chosen in the view menu of the designer is saved here too.

## Files and folders

***Default folder*** – where *Open* and *Save as* start. It is remembered with every open and save; *Choose …* sets it by hand. Not set: the *Labels* folder, otherwise the dialog's own default.

***Open last label on start*** – when Plakette is started without a file, it opens the most recently used label (if it still exists) and shows the *Designer*.

***Recently used*** – the last ten labels opened or saved, newest first, on the page *Start* with a thumbnail; a missing file is removed from the list when you click it.

Under ***Folders***:

- ***Labels***, ***Pictures***, ***Databases***, ***Forms*** – where the dialogs start while no folder has been used yet, and where Plakette looks for linked files that are missing at their saved path. *Choose …* sets a folder, *Reset* goes back to the Documents folder.
- ***Recently used folders*** – the last ten folders of opened and saved labels, newest first; *Clear list* empties it.
- ***File of the global variables*** (`GlobalVariablesPath`) – the file with the [global variables and counters](usage.md#variables-and-placeholders), for example on a share, so that several computers count together. *Reset* goes back to the default: on Windows one file for all users of the computer, on Linux and macOS one per user. The dialog *Global variables* in the designer sets the same value.

## New objects and labels

New objects get their font, line and fill from here. With the defaults, a new object is exactly the one Plakette 0.1 created.

- ***Use the last style for new objects*** (on) – as soon as you change font, line or fill of an object, new objects of that kind get the same values. Moving or resizing alone changes nothing.
- ***New texts*** – printer font or graphic font, the family of the graphic font (empty: Inter), the size in points, bold, italic.
- ***New lines***, ***New rectangles***, ***New ellipses*** – thickness in mm, line style, fill, line and fill colour as `#RRGGBB` (empty: black), corner rounding of rectangles 0 to 8 (like ZPL `^GB`). New objects of the same kind also take over the style of the last one on the label while *Use the last style for new objects* is on.
- ***New labels*** – width, height and resolution for *New* (<kbd>Ctrl</kbd>+<kbd>N</kbd>) and `--new`. The page *Start* fills its fields with them and remembers the size it last created.
- ***Label catalog*** – `UserStockCatalog`: the file of your own catalog entries (empty: `etikettenkatalog.json` in the data folder); `CompanyStockCatalog`: a company catalog, read-only, usually set by a policy (`catalog.company`) to a file on a share. See [Label catalog](usage.md#label-catalog).
- ***Name prefix for new variables*** – new variables are called prefix plus number (`Var1`, `Var2` …); empty: by kind (`Input1`, `Counter1` …). Only a prefix that makes a valid name is accepted.

## Designer

- ***Selection frame*** – a frame drawn on an empty area selects the objects *completely inside* it (default) or every object it *touches*.
- ***Markers on objects*** – small hints on the work surface (all names, printer element, data source, counter, locked, events); they are never printed. The name is always shown on the selected object and on the one under the mouse; *All names* (off by default) shows it on every object, which covers small labels. The view menu of the designer switches the same settings.
- ***Toolbox labels*** – names of the tools next to their symbols.
- ***Printer fonts only*** – the font choice offers only the fonts built into the printer; the same switch as *Show printer fonts only* in the font list.
- ***Label check*** and ***ZPL view*** (`ShowLabelCheck` on, `ShowZplView` off) – whether the designer shows the [label check](usage.md#label-check) below and the [live ZPL view](usage.md#live-zpl-view) next to the work surface; the buttons *Check* and *ZPL* switch them and the choice is remembered.

Markers, toolbox labels and the font choice are drawn by the work surface and the text features of Plakette 0.2; the settings are stored and read there (see [Limitations](limitations.md#options-and-settings)).

## Printing

- ***Printer for new labels*** – new labels are bound to this printer (`setup.printer` in the file).
- ***Printer settings of new labels*** – *Settings saved in the label* (default, as in 0.1) or *Settings of the printer*: new labels are marked to leave darkness, speed and media to the printer (`setup.printer.ignoreStoredSettings`).
- ***Check before printing*** (`CheckBeforePrint`, on) – the page *Print* runs the label check before printing and asks when it finds something.
- ***Check printer status before printing*** (`CheckPrinterStatus`, on; only in the settings file or by a policy) – before and after sending, Plakette asks a network printer (ZPL or cab JScript, without TLS) for its state on every print path. A printer that reports an error – paper out, head open, paused – gets nothing. Off: jobs are sent without asking and are not confirmed. For one run: `--no-status-check` ([command line](command-line.md#print)).
- ***Pages in the print preview*** – the most labels the preview of a job shows (1 to 10 000).
- ***Storing in the printer*** – whether labels, graphics and fonts may be stored in the printer's memory. The policy `devices.allowStore` sets it for all users.
- ***Promotion on the test label*** (on; `TestLabelBranding`, policy `testLabel.branding`) – the test label of the printer card and of the AI assistant (`label_new` with `testLabel: true`) shows the ICT Baden logo, a short text, a QR code to the Plakette page and the footer *Built with Plakette by ICT Baden*. Off, it is neutral: the frame at the printable area and the check parts (printer, language and dpi, time, umlauts, Code 128) only.

## Forms

| Setting | Default | Key |
|---|---|---|
| Form grid horizontal and vertical (pixels) | 10 | `FormGridX`, `FormGridY` |
| Font of new form objects | Segoe UI | `FormFontName` |
| Form actions that start programs, write files, use the network, change printers, use devices, change databases: *Ask the operator*, *Allow*, *Never* | Ask the operator | `FormActionsStartPrograms`, `FormActionsWriteFiles`, `FormActionsNetwork`, `FormActionsPrinter`, `FormActionsDevices`, `FormActionsDatabases` (`Confirm`, `Allow`, `Deny`) |
| Folder of released templates for the print station | not set (labels of the open file) | `PrintStationFolder` |

All of them can be fixed by a policy (`policies.json` or the Windows policy templates).

## Start

- ***Begin with the start page*** (on) – without a file Plakette begins with the page *Start*; off: directly with a new label in the *Designer*.
- ***Thumbnails of recent labels*** (on) – the page *Start* shows a small preview of each recently used label. The previews are cached in your user folder (see [Data & privacy](data-and-privacy.md#what-is-stored-where)).
- ***Each label in its own window*** (off) – when a label is already open (saved or changed), *New*, *Open*, a sample and a file dragged onto the window start a separate Plakette window; the open label stays as it is.
- ***Only one Plakette at a time*** (off) – a file opened while Plakette runs (double-click, *Open with*) is handed to the running Plakette of the same user, which asks about unsaved changes and opens it. Takes effect at the next start. Users on one terminal server do not affect each other.
- ***Show welcome*** – shows the welcome with the sample labels on the page *Start* again.
- ***Ask for the view at start*** (on; `HideViewModePrompt`, policy `ui.hideViewModePrompt`) – at every normal start Plakette asks whether you want the simple or the full view, until you tick *Don’t show again* there (stored as `"HideViewModePrompt": true`). Switch it on here to get the question back.

## Confirmations

- ***Confirm removing a printer*** (on) – ask before a printer is removed on the page *Printers*.
- ***Confirm large print jobs*** (1000) – ask before printing more labels (quantity × copies) than this; 0 never asks.

## Privacy and updates

Plakette sends nothing to the internet on its own: no telemetry, no usage statistics, no licence check, no account.

***Check for new versions*** is **off** until you switch it on. Then Plakette asks the release page of the repository for the newest version number once at every start (one HTTPS request, TLS certificate checked, no data about you or the computer, not even the installed version) and shows a note when a newer version exists. *Check now* asks once without switching it on. Plakette never downloads or installs anything; *Download* opens the release page in the browser. A policy can switch the check off – then the switch is not shown at all.

***Proxy for the version check*** – empty (default): the proxy of the system. Otherwise an `http`/`https` address such as `http://proxy.example:8080` (`ProxyAddress`), an optional user (`ProxyUser`) and a password, which is stored with the [secret values](#secret-values) (module `proxy`, key `password`) and never shown.

## Secret values

Passwords and keys that import modules or data sources need (for example a database password with `credentialStore`) are stored apart from the settings, protected by the system:

| System | Where | Protection |
|---|---|---|
| Windows | `%LocalAppData%\Plakette\geheimnisse.json` | encrypted with DPAPI for your user account |
| macOS | the login keychain (service `de.ict-baden.plakette`) | macOS keychain; the file `geheimnisse.json` only lists the names |
| Linux | the Secret Service of the session (GNOME Keyring, KWallet …) via `secret-tool` | keyring; the file only lists the names |
| Linux without keyring | `~/.config/plakette/geheimnisse.json`, readable only by you (0600) | file permissions only – the page says so; a policy (`AllowUnprotectedSecrets: false`) keeps them in memory only instead |

On the page, *Set or override a value* takes the area (data sources or an installed module), the key and the value. The field only writes: the value is never shown again, also not after saving; *Remove* deletes it. Secret values never appear in `einstellungen.json`, in labels, logs or messages. A value that cannot be decrypted any more (another user account, a locked keyring) counts as not set.

## Library and operation

- ***Operator mode*** (`OperatorMode`, policy `operator.mode`): `Full` (default, everything allowed), `NoSave` (edit and print, never save), `ReadOnly` (view, preview and save as ZPL or PDF; the Designer and saving are locked and nothing is sent to a printer – the same mode as the start option `--read-only`) or `PrintOnly` (no Designer – for print stations). The modes without saving also refuse the writing commands of the command line (exit code 4).
- ***Template libraries*** (`LibraryFolders`, policy `library.folders`): folders on this computer or on a network drive; the first one is the default library of the page *Library* and of the command `library`. *Add library…* sets up a folder that is not a library yet; *Test connection* checks it; *Remove* only takes it off the list (the folder stays).
- ***Company data sources*** (`DataSourcesFile`, policy `dataSources.file`): a file `datenquellen.json` (local or on a network drive) whose [saved data sources](usage.md#saved-data-sources) the page *Data sources* offers read only, for example the article database of the company; set on that page (*Choose file …*, *Remove*). A file `datenquellen.json` in a template library is offered the same way. Empty (default) = none.
- ***Name in the library*** (`LibraryUserName`): shown in versions, approvals and check-outs; empty (default) = the sign-in name.
- ***Edit templates only after checking them out*** (`LibraryRequireCheckOut`, default on, policy `library.requireCheckOut`): templates of a library open read-only until they are checked out. Off: they can be edited and saved without a check-out (not while someone else has checked them out).
- ***Setzerei*** (`ServerUrl`, policy `server.url`): address of the [label server](usage.md#labels-on-a-setzerei) this Plakette works with, for example `https://labels.example.com`; empty (default) = none, and no request to any server. The server is optional and not available yet; Plakette is complete without it. Only `https://` is accepted (`http://` only for this computer). *Connect to a Setzerei…* checks the address and signs you in through the browser; *Check connection*, *Sign out* and *Remove server* are on the same card, as well as the list of labels that are *Only on this computer*. A value set by policy cannot be changed or removed here. Guide: [Working with a Setzerei](server.md).
- `ServerDisabled` (default `false`, policy `server.disabled`): switches the connection to a Setzerei off, also when an address is set; [links from the browser](server.md#links-from-the-browser) then open nothing.

## Printers

The page *Printers* keeps its printers in the same file. Every printer has an ID, a name, a kind, an address and a resolution:

| Field | Values |
|---|---|
| `Id` | a unique ID (8 characters); `--printer` on the command line accepts it as well as the name |
| `Name` | the name shown in Plakette |
| `Kind` | `System` (queue of the operating system), `Network` (TCP), `File`, `Serial` (serial port, also Bluetooth) or `Group` (printer group) |
| `Address` | `System`: the name of the queue. `Network`: `host` or `host:port`, IPv6 in brackets (`[fe80::1]:9100`); without port 9100. `File`: the full path of the file. `Serial`: port and settings (`COM3:9600,8,N,1`). `Group`: empty. |
| `Dpi` | `203`, `300` or `600` – the printer's resolution, used for the hint when it differs from the label; the label always prints at its own resolution |
| `LoadedMedia` | optional – the labels or tape loaded in the printer (*Loaded labels* on the printer card, or remembered by an AI assistant): `WidthMm`, `LengthMm` (per label; none for continuous media), `Media` (`Gap`, `BlackMark`, `Continuous`), `Method` (`DirectThermal`, `ThermalTransfer`), `Name` (at most 80 characters) and `Source` (`User`, `Printer`); sizes from 3 to 2,000 mm. Plakette does not print differently because of it; it preselects the size of new labels, test labels and imported PDF pages, and the page *Print* warns when a label does not fit it. See [AI assistants › Printer setup](ai.md#printer-setup) |

`DefaultPrinterId` is the `Id` of the default printer; empty or unknown means the first printer.

The table shows the most important fields. A printer entry also keeps the printer language (`Language`), the printer family (`ProfileId`), the certificate for TLS (`CertificateSha256`), print heads (`Heads`, `HeadWidthMm`), the fonts read from the printer (`Fonts`), direct USB printing of a Brother P-touch (`DirectUsb`) and, for a printer group, its members (`Members`, `GroupMode`). `AllowedPrinters` and `BlockedPrinters` are lists of patterns (name, target or driver, `*` and `?`) that allow or block printers, usually set by a policy.

**Printer search** – the two switches above *Find printers in the network* are remembered and are also the default for `discover-printers` and the AI assistant:

- ***Also search via mDNS*** (`DiscoveryMdns`, off) – asks all devices of the local network for printer services.
- ***Ask found printers via SNMP for name and model*** (`DiscoverySnmp`, off) – a read-only SNMP v1 request to every printer found, with the community from `SnmpCommunity` (`public`; only in the settings file or by a policy).

### Unknown printer language

A printer entry (in `einstellungen.json` or in the policy `Printers`) whose `Language` this version does not know – a text such as `"Fantasie"` or a number such as `99`, typically written by a later version of Plakette – is **kept**: it is neither removed nor silently changed to ZPL, it is written back unchanged when the settings are saved, and loading does not count as a repair. Fields this version knows (name, address, resolution, TLS, print heads …) can still be changed on the printer card: only the changed field is replaced in the stored entry, the unknown language and any other unknown fields stay exactly as they were. The printer card shows *Printer language unknown – set up with a newer Plakette*, and printing on it is refused with that message – on every path, also for finished printer data: reprints from the history, the raw actions of forms (own commands, send data to printer), hotfolders, the print API and members of a printer group. Nothing is sent to such a printer. A language that this version knows but does not print yet (for example `"Jscript"` before cab JScript is complete) is kept as it is; printing (also of finished printer data, as above) refuses it with *The setting “setup.printer.language” is not printed in this version yet*.

Plakette 0.3 writes the language as its name, e.g. `"Language": "Jscript"` for cab JScript and `"Language": "BrotherQl"` for Brother QL raster and `"Language": "BrotherPt"` for Brother P-touch raster. **Plakette 0.2 does not read these entries:** it removes such a printer from its list when it loads the settings (and loses it when it saves them). In mixed installations, set up cab JScript, Brother QL and Brother P-touch printers only where every computer runs Plakette 0.3, or distribute them through the policy `Printers` only to those computers. See [Limitations › Older versions](limitations.md#older-versions).

## AI assistants

AI assistants such as Claude Code can operate Plakette through its MCP server (`Plakette.exe mcp`) and, if allowed, through a live connection to the running app. Eight settings limit what they may do. They are **guard rails, not a security boundary**: an assistant that may run programs can also call the command line, where they do not apply. The operator mode, policies, the printer lists, the switched-off functions and the checks of paths stay in force for assistants as everywhere.

| Setting | Key in the settings file | Short name for policies | Default | Effect |
|---|---|---|---|---|
| *Allow AI assistants* | `AiEnabled` | `ai.enabled` | **on** | off: every AI tool answers “switched off by the organisation” (code `ai.disabled`), and the app accepts no live connection |
| *Save and export* | `AiAllowWrite` | `ai.allowWrite` | on | assistants may save labels and export them to files – only into the folders for writing |
| *Folders for writing* | `AiFolders` | `ai.folders` | empty | absolute folders assistants may write into; empty = see below |
| *Read database contents* | `AiReadData` | `ai.readData` | off | records of databases and the text of linked files (*Link to file* with text content) in previews, resolved values and printing; off: assistants only see the structure and placeholders such as `{Customers.Name}` or `{Notes}`. Even when on, a linked text file is only read with a fixed name (no placeholders), a text file type (`.txt`, `.csv`, `.tsv`, `.prn`, `.zpl`) and not in a hidden folder; database files need the file type of their kind |
| *Print* | `AiAllowPrint` | `ai.allowPrint` | off | printing and asking printers for their status |
| *Most labels per print* | `AiMaxQuantity` | `ai.maxQuantity` | 10 | highest number of labels (quantity × copies; with a record, its labels × copies) of one print through an assistant, 1 to 1,000,000; more only in the app |
| *Live connection to this app* | `AiLive` | `ai.live` | off | the running app accepts connections of assistants of the same user, after a consent per connection |
| *Trusted programs* | `AiLiveTrusted` | `ai.liveTrusted` | empty | programs that connect live **without** the consent: names of MCP clients as in the question, without the version (e.g. `claude-code`), case does not matter; `*` = every program; at most 20 names of up to 80 characters |

The settings are read again for every call of an assistant; a change applies without restarting the server.

**Folders for writing.** With `AiFolders` set, only these folders (relative entries, duplicates and empty entries are dropped; at most 20). Without it: the *Labels* folder of the settings if one is set, the folder `plakette-ki` of the user – on Windows `%TEMP%\plakette-ki`, on Linux `$XDG_RUNTIME_DIR/plakette-ki` or else `~/.local/state/plakette/plakette-ki`, on macOS `~/Library/Application Support/Plakette/plakette-ki`, never the shared `/tmp` – and the project folder of Claude Code (`CLAUDE_PROJECT_DIR`), when it is set, absolute and on this computer. Assistants never overwrite a file unless they ask for it, never write into a template library and only write files of the expected type. Paths on other computers are refused without accessing them unless the computer is listed in `TrustedFileHosts`; `RemoteFiles = Allow` does not apply to assistants.

**Operator modes** apply unchanged:

| Operator mode | What assistants may do |
|---|---|
| `Full` | everything the `ai.*` settings allow |
| `ReadOnly` | read, preview, export as ZPL or PDF only; no editing, no saving, no printing |
| `NoSave` | edit in memory and print (if allowed); no saving, no export |
| `PrintOnly` | no editing; printing only if allowed |

The approval lock, `AllowedPrinters`/`BlockedPrinters`, the switched-off functions (`DisabledFeatures`) and `ConfirmPrintAbove` apply as everywhere.

**Trusted programs.** Normally the app asks before every live connection. For an agent that works alone, list its program in `AiLiveTrusted`: in the question tick *Always allow … without asking* (the box is hidden when a policy sets the list), or write the name into `einstellungen.json` – `"AiLiveTrusted": ["claude-code"]` – or set the policy `ai.liveTrusted`. The name is the one in the question and in the footer (*AI connected – claude-code 2.1.0*) without the version. *Trusted programs* in this section lists the entries with *Remove*. A trusted program still needs `AiEnabled` and `AiLive`, and the footer shows the connection with *Disconnect* as always. Programs report their names themselves, so the list is a guard rail, not a security boundary; assistants cannot change it.

**Policies.** All eight settings can be fixed by a policy with the keys above or the short names (`ai.enabled`, `ai.allowWrite`, `ai.folders`, `ai.readData`, `ai.allowPrint`, `ai.maxQuantity`, `ai.live`, `ai.liveTrusted`), for example in `policies.json`:

```json
{
  "ai.enabled": true,
  "ai.allowPrint": false,
  "ai.folders": ["D:\\Labels\\AI"],
  "ai.liveTrusted": ["claude-code"]
}
```

The ADMX templates have them in the category *AI assistants* (policies for computers and users; *Plakette 1.0 or later*, *Trusted programs* *Plakette 1.6 or later*). In the registry they are values under `HKLM`/`HKCU\SOFTWARE\Policies\ICT-Baden\Plakette` named like the keys (`AiEnabled` as DWORD 0/1, `AiFolders` as text with `,` or `;` between folders, `AiLiveTrusted` as text with `,` or `;` between names).

**Windows installer.** `msiexec /i Plakette-<version>-x64.msi AIENABLED=0` switches AI assistants off for the computer: the MSI writes the policy `AiEnabled = 0` under `HKLM\SOFTWARE\Policies\ICT-Baden\Plakette` (like `UPDATECHECK=0`) and removes it again when Plakette is uninstalled. Without the property nothing is written; AI assistants are on by default, because a user who adds Plakette to Claude Code has asked for it.

**Hand it to your AI.** Below the settings, *Hand it to your AI* shows a ready task for your AI (for example Claude Code) with *Copy*: it sets up the MCP server for this installation, checks the connection, helps to set up the printer and first shows the ICT test label in the preview; nothing is printed without your confirmation and Plakette changes no configuration itself.

**More about AI assistants** – setting Plakette up in Claude Code, the tools, the live connection, printing, privacy, security and example permission rules: [AI assistants](ai.md).

## Remembered automatically

Plakette also remembers, in the same file:

- `RecentFiles` and `RecentFolders` – the last ten labels and folders.
- `MainWindow` – position, size and whether the window was maximised, when it is closed. A position that lies on no screen any more is not used; the window then opens in the middle.
- `Guides` – the guides of the last label files, by path; `ShowPrintArea` (on) – whether the designer shows the print area and margins (*View › Show print area*).
- `SecretNames` – readable names of the [secret values](#secret-values) (for example server, database and user of a sign-in), never the values.
- `Panels` – the separators in the *Designer*: the width of the object list (`designer.left`, 120 to 480 px), of the properties (`designer.right`, 200 to 560 px) and the split between objects and variables (`designer.objects`, a fraction). Drag a separator to change them.

## The settings file

| System | File |
|---|---|
| Windows | `%LocalAppData%\Plakette\einstellungen.json` |
| Linux | `~/.config/plakette/einstellungen.json` (or `$XDG_CONFIG_HOME/plakette` when that is an absolute path) |
| macOS | `~/Library/Application Support/Plakette/einstellungen.json` |

The page *Settings* shows the path with *Open folder*. `--settings <file>` uses another file for one run. The file is UTF-8 JSON, indented, keys in `PascalCase`, values of enumerations as text:

```json
{
  "Language": "",
  "Unit": "Millimeter",
  "GridMm": 1,
  "ShowGrid": true,
  "SnapToGrid": true,
  "Printers": [
    {
      "Id": "3f9a1c2e",
      "Name": "Warehouse",
      "Kind": "Network",
      "Address": "192.168.1.50",
      "Dpi": 203
    }
  ],
  "DefaultPrinterId": "3f9a1c2e",
  "RecentFiles": [
    "C:\\Labels\\shipping.plakette"
  ],
  "LastFolder": "C:\\Labels",
  "OpenLastOnStart": false,
  "Theme": "Dark",
  "CheckForUpdates": false
}
```

| Key | Values |
|---|---|
| `Language` | `""` (system language), `en`, `de`, `es`, `fr`, `zh-Hans` |
| `Unit` | `Millimeter` or `Inch` |
| `Theme` / `Accent` | `System`, `Light`, `Dark` / `System`, `Plakette` |
| `GridMm`, `GridYMm` | 0.1 to 20 (`GridYMm` `null` = like `GridMm`) |
| `GridOffsetXMm`, `GridOffsetYMm` | 0 to 100 |
| `NewTextFont` | `Printer` or `Graphic` |
| `NewTextHeightMm` | 1 to 100 (mm; the page shows points) |
| `New…ThicknessMm` | 0.05 to 50 |
| `NewLineStyle`, `New…OutlineStyle` | `Solid`, `None`, `Dotted`, `Dashed`, `DashDot`, `DashDotDot`, `Erase` |
| `New…FillStyle` | `None`, `Solid`, `Erase`, `HatchRightDiagonal`, `HatchLeftDiagonal`, `HatchVertical`, `HatchHorizontal`, `HatchCross`, `HatchDiagonalCross`, `Gray25`, `Gray50`, `Gray75` |
| `New…Color` | `""` (black) or `#RRGGBB`/`#AARRGGBB` |
| `NewRectangleRounding` | 0 to 8 |
| `NewLabelWidthMm`, `NewLabelHeightMm`, `NewLabelDpi` | the limits of a label; 203, 300 or 600 |
| `RubberBand` | `Enclosed` or `Touching` |
| `PrinterSettingsSource` | `Label` or `Printer` |
| `PreviewMaxPages`, `ConfirmPrintAbove` | 1 to 10 000; 0 to 1 000 000 |
| `NewLabelPrinterId`, `DefaultPrinterId` | the `Id` of a printer, or missing |
| `UpdateFeedUrl` | an `https` address, or `""` |
| `Links` | `{ "UserGuide" \| "Training" \| "KnowledgeBase" \| "Support" \| "HomePage" \| "Download": "https://…" }` |
| `DisabledFeatures` | IDs such as `object.rfid`, `variable.counter`, `function.formula`, `database.odbc`, `print.store`, `print.customZpl`, `print.file`, `print.network` |
| all switches | `true` or `false` |
| `RecentFiles`, `RecentFolders` | full paths, at most 10 |
| `LastFolder`, `…Folder` | a folder, or `""` |

Reading is tolerant: missing keys get their default, unknown keys are ignored, a single unusable value falls back to its default without losing the others, and in lists only the unusable elements are dropped. Out-of-range numbers are clamped, an unknown language becomes the system language, a resolution becomes the nearest of 203, 300 and 600, an unknown colour becomes black and a link that is not `https` is dropped. Printers without ID, name or valid kind are dropped, as are further printers with an ID that is already taken (not case-sensitive); duplicate and empty entries in `RecentFiles` are removed.

Plakette reads the file when it starts and writes the whole file on every change – only when something really changed. **Changes made to the file while Plakette runs** (by hand, by software distribution or by a second Plakette) are picked up half a second after the file stops changing and apply at once; a broken file written meanwhile is ignored until it is valid again. Writing is atomic: a temporary file next to it is flushed to disk and then replaces the old file, so a crash or a full disk never leaves half a file. On Linux and macOS the folder is created readable only by your user (`0700`), the file with `0600`.

The command line never writes the settings. It reads them on every call for the language of its messages and – for `print` without a target or with `--printer` – for the printer; only then is a problem with the file reported as a note on stderr.

## Defaults and policies

Administrators can preset (**defaults**) or enforce (**policies**) any setting for all users of a computer. Both use the keys of `einstellungen.json`; `Links` can also be given as `Links.Support` and so on, lists as JSON or comma-separated text.

| Layer | Windows | Linux | macOS | Effect |
|---|---|---|---|---|
| defaults of the program folder | `defaults.json` next to `Plakette.exe` | next to the program | in `Plakette.app/Contents/MacOS` | for distributors |
| defaults of the computer | `%ProgramData%\Plakette\defaults.json`, then the registry `HKLM\SOFTWARE\ICT-Baden\Plakette\Defaults` (the MSI writes `LANGUAGE` and `UPDATECHECK=1` there) | `/etc/plakette/defaults.json` | `/Library/Application Support/Plakette/defaults.json` | apply to every value the user's file does not contain – in practice until the user first changes a setting, and for settings a newer version adds |
| the user's `einstellungen.json` | | | | the user's own values take precedence over every default |
| policies | `HKLM\SOFTWARE\Policies\ICT-Baden\Plakette` before `HKCU\SOFTWARE\Policies\ICT-Baden\Plakette` (group policies, ADMX templates), then `%ProgramData%\Plakette\policies.json` | `/etc/plakette/policies.json` | `/Library/Application Support/Plakette/policies.json` | fix the value; the page shows it locked, and the user's own value stays in the file for the time after the policy |

Short names for policies: `devices.allowStore` (= `AllowStoreInPrinter`), `updates.check` (= `CheckForUpdates`), `updates.feed` (= `UpdateFeedUrl`), `secrets.allowUnprotected` (= `AllowUnprotectedSecrets`), `features.disabled` (= `DisabledFeatures`), `catalog.company` (= `CompanyStockCatalog`), `catalog.user` (= `UserStockCatalog`), `operator.mode` (= `OperatorMode`), `library.folders` (= `LibraryFolders`), `library.requireCheckOut` (= `LibraryRequireCheckOut`). `files.remote` (= `RemoteFiles`), `files.trustedHosts` (= `TrustedFileHosts`), `database.allowUnencrypted` (= `AllowUnencryptedDatabases`), `dataSources.file` (= `DataSourcesFile`), `production.approverKeys` (= `ApproverKeys`, only effective as a policy), `ui.viewMode` (= `ViewMode`), `ui.hideViewModePrompt` (= `HideViewModePrompt`), `testLabel.branding` (= `TestLabelBranding`), `server.url` (= `ServerUrl`), `server.disabled` (= `ServerDisabled`). Keys starting with `$` (such as `$comment`) are ignored.

**Security settings.** `RemoteFiles` (`Ask`, `Allow` or `Deny`; default `Ask`) decides whether files on other computers that a document names (images, *Link to file*, data files, form actions) are opened: after a confirmation per computer and session, always, or never; thumbnails never open them. `TrustedFileHosts` lists computers (`fileserver` or `\\fileserver`) that need no confirmation. `AllowUnencryptedDatabases` (default `false`) allows database servers on other computers without verified TLS; a label file cannot change it. `ApproverKeys` holds the public keys (Base64, ECDSA P-256) of the people who approve templates; only a policy sets it, a value in the user's file is ignored. The print API has the settings `Production.Api.CertificateFile`, `CertificateKeyFile`, `CertificateThumbprint`, `AllowUnencryptedLan` and `AllowedClients` (see [production](production.md)).

**Protected machine files.** `defaults.json` and `policies.json` in `%ProgramData%\Plakette` (Linux `/etc/plakette`, macOS `/Library/Application Support/Plakette`) only apply when nobody but administrators can change them: on Windows owner Administrators, SYSTEM or TrustedInstaller and no write, create or change right for other accounts on the folder or the file; on Linux and macOS no write right for group or others and none for the current non-root user. Otherwise the file is ignored and the problem is reported. The MSI creates `%ProgramData%\Plakette` with such an ACL.

**Templates.** The release file `Plakette-<version>-policies.zip` contains `windows/Plakette.admx` with `Plakette.adml` in English, German, Spanish, French and Chinese (copy them into `C:\Windows\PolicyDefinitions` or the central store; the policies appear under *Administrative Templates › ICT Baden › Plakette*, for computers and users; the category *Security* holds `files.remote`, `files.trustedHosts`, `database.allowUnencrypted` and `production.approverKeys`, the last one for computers only), plus `defaults.example.json` and `policies.example.json`. The `.deb` puts the two examples into `/usr/share/doc/ictbaden-plakette/`, the `.tar.gz` into `plakette/policies/`, the macOS app into `Contents/Resources`.

### Fonts

| Field | Default | Meaning |
|---|---|---|
| `DefaultPrinterFont` | `"0"` | Printer font of new texts (`0`, `A` … `H` or a loaded font such as `E:ARIAL.TTF`); set with *Use for new texts* in the designer. Fonts without a preview fall back to `0`. |
| `PrinterFontsOnly` | `false` | The font list shows only printer fonts (*Show printer fonts only*). |
| `SystemFonts` | `"Optional"` | System fonts in the font list: `Optional` (the filter decides), `AlwaysHide` (only printer fonts), `NeverHide` (no filter). |

The **font map** `schriftzuordnung.json` in the same folder (shipped without one) maps a family and style to an installed font and names replacements for missing fonts:

```json
{
  "mappings": [ { "family": "Arial", "width": "condensed", "target": "Arial Narrow" },
                { "family": "Hausschrift", "bold": true, "target": "Noto Sans", "targetWeight": 600 } ],
  "substitutions": { "Helvetica": "Arial" }
}
```

The first matching mapping wins; a substitution applies only when the family is not installed. The file is read when Plakette starts.

## Rolling out settings

**Switched-off functions** (`DisabledFeatures`) take the place of editions: a switched-off object type or data source can neither be inserted nor opened (*… uses functions your organisation has switched off*), a switched-off way of printing (`print.file`, `print.network`) does not print, and `print.store` together with `AllowStoreInPrinter` forbids storing in the printer.

Defaults and policies are read once at the start. Problems – a file that is not valid JSON, unknown keys, unusable values – are listed on the page *Settings › Administration*, which also shows which sources apply and which settings are locked; they never prevent Plakette from starting.

## Broken or locked file

Plakette never silently overwrites a settings file it could not read properly:

| Situation | What Plakette does |
|---|---|
| **Broken** – not valid JSON, or not an object | Starts with the defaults and says so. Before the next save, the file is copied unchanged to `einstellungen.json.defekt-YYYYMMDD-hhmmss` next to it. If that copy fails, nothing is saved. |
| **Partly unusable** – single values of the wrong type | Uses the defaults for those values and names them (*Default value used for: …*). Before the next save, the original is backed up the same way. |
| **Not readable** – locked by another program, no permission | Starts with the defaults but does **not** write the file. Plakette tries to read it again every 5 seconds for about two minutes. Once it is readable, your changes from this session are applied field by field on top of its content; what you did not change stays as it was. A last attempt is made when Plakette quits. |
| **Cannot be written** – disk full, no permission | The change applies until Plakette quits; the reason is shown. |

Problems appear as *Problem with the settings file* at the top of the page *Settings* and as a message when Plakette starts.

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <b>Settings</b> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
