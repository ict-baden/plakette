# Changelog

All notable changes to Plakette. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow [Semantic Versioning](https://semver.org/). The release notes of each version are its section below.

## [Unreleased]

## [1.3.0] – 2026-12-04

### Added

- **USB label printers on macOS and Linux without Terminal:** the card *System queue* on the page *Printers* now lists the USB printers that the system sees but that have no printer queue yet (*MFLABEL DT426B – connected over USB, no printer queue yet*), with the suggested printer language and ***Set up***. After a confirmation Plakette creates the queue and adds the printer: on Linux a raw queue, on macOS – which no longer allows raw queues – a queue with the label printer driver that comes with the system, printed past with `lp -o raw`. If the system refuses for lack of rights, macOS asks for an administrator password; if it fails, the message gives the `lpadmin` command for Terminal. The AI assistant does the same: `printer_discover` lists these printers with `canAdd: true`, `printer_add` creates the queue first.
- **Xprinter / MFLabel** (for example the XP-DT426B) is recognised from the manufacturer it reports over USB and gets *TSPL* suggested; it is listed under *TSC TSPL* in the supported printers. New hardware test plan section 21 for the XP-DT426B.

### Changed

- The language suggestion for system queues on macOS and Linux also reads the manufacturer and model in the queue's USB device URI. A borrowed driver of another manufacturer (for example the Zebra driver of CUPS on an Xprinter queue) no longer counts as evidence, so such a queue gets the printer's own language instead of ZPL.

### Fixed

- The CUPS notes said to create a raw queue with `lpadmin -m raw`; macOS refuses that (*Raw queues are no longer supported on macOS*). The documentation now describes the way that works.

## [1.2.0] – 2026-12-03

### Added

- **Search in the settings** with <kbd>Ctrl</kbd>+<kbd>F</kbd> (macOS <kbd>⌘</kbd>+<kbd>F</kbd>): the field at the top of *Settings* filters all sections while you type – by title, description, control texts, setting name (`OpenLastOnStart`), policy name (`ai.allowPrint`), synonyms and, in the other languages, the English texts. Hits get a coloured frame, sections without hits are hidden, *No settings match* says when nothing fits, <kbd>Esc</kbd> clears. <kbd>Ctrl</kbd>/<kbd>⌘</kbd>+<kbd>F</kbd> also goes to the search field of *Library* and of the help.
- **Test label size** on the printer card (page *Printers*): the test label is laid out for the chosen size – every size has its own layout, from P-touch tape and small 25 × 25 mm labels through 50 × 25, 57 × 32 and 100 × 50 mm up to 100 × 150 mm shipping labels and A4/Letter sheets through the driver; any other size gets the nearest layout. Brother QL offers its media (62 mm continuous unless changed), office printers A4 or Letter.
- **`label_new` with `testLabel: true`** (MCP): creates the test label for a printer and size (without a size: the loaded labels remembered for the printer with their media type, continuous media in its width, otherwise its default test format), the first result of an AI after setting Plakette up and the test print of `setup_guide`. The printer card preselects the same size (*Loaded labels (…)* in the size list, the loaded tape on Brother P-touch).
- **Promotion on the test label can be switched off**: *Settings › Printing › Promotion on the test label* (`TestLabelBranding`, policy `testLabel.branding`, also in the ADMX templates; on by default). Off, the test label of the printer card and of the AI assistant is neutral – frame and check parts only, no logo, promotional text or QR code.
- **Hand it to your AI** (*Settings › AI assistants*): *Copy* puts a ready task for your AI (for example Claude Code) on the clipboard – the program of this installation, the setup command and the `.mcp.json` snippet, what to check afterwards, setting up the printer with `setup_guide` and, as the first result and test print of the setup, the ICT test label in the preview; printing only after confirmation.
- **Setup by the AI assistant**: ask your assistant to *set up Plakette* (prompt `plakette_einrichten`, skill `einrichten` in the Claude Code plugin). New MCP tools: `setup_guide` (the steps: find printers and ask whether to add them, find out which labels are loaded, show the ICT test label – `label_new` with `testLabel: true` for the printer and the size of the loaded labels, the same label as *Print test label* – in the preview, or on request a personal label from details the user gives; printed only after a yes), `printer_discover` (printers on USB, the printer queues of the computer and the local network – port 9100, mDNS/SNMP when switched on – with manufacturer, model, suggested printer language and whether they are set up; no Bluetooth; addresses are never given to the assistant), `printer_add` (adds a found printer with the suggested language and profile; operator mode *Full* and `ai.allowWrite`, the user confirms every call), `printer_media_query` (asks Brother P-touch over USB for the tape and ZPL network printers for media type, label length and print method) and `printer_media_set` (remembers the loaded labels). New code `ai.setup.locked` when a policy sets the printers.
- **Loaded labels** per printer: the printer card on the page *Printers* shows which labels or tape are loaded (width, length, media, print method, name) and lets you change or remove it; stored as `LoadedMedia` in the printer entry and listed by `printer_list` as `loadedMedia`.
- **Saved data sources**: the new page *Data sources* (full view) sets up a database or list once – the database wizard with the new last step *Name and save* –, tests it (*Test connection* counts the records), shows its connection, sign-in, tables, fields, filter, sorting and search field, opens its records, copies and deletes it. Labels **refer** to a data source (`databases[].savedSource`) instead of copying it: a new server, path or user applies to every label at once; tables, fields, filter and selection stay those of the label. The label keeps a copy of the definition without a password, updated on every save, so it still works on other computers and when it is passed on. In the designer: *Databases › + › Saved data source*, *Save as data source* and *Remove reference to data source*; an empty database list points to the data sources. Passwords stay in the protected credential store only. Own data sources are kept in `datenquellen.json` next to the settings ([schema](docs/schema/plakette-datasources-1.schema.json)).
- **Print label from data source** on the page *Start* (and on the page *Data sources*): choose a data source and a label – recently used labels that use it first, others are connected to it for the print – and the page *Print* opens with the record browser to search, filter and choose the records. *New label with this data source* creates a label with a text object per field.
- **Shared data sources**: a `datenquellen.json` in a template library and the company file of the new setting `DataSourcesFile` (policy `dataSources.file`, also in the ADMX templates) offer data sources read only; servers and files on other computers of own data sources and company defaults count as confirmed.
- Command line: `data-sources` (`datenquellen`) lists the saved data sources, `--data-source [<database>=]<name>` (`--datenquelle`) connects a database of the label to one for a run; labels with a reference resolve it in `print`, `convert` and `check`. MCP: the read-only tool `datasource_list` with a ready database object for `label_edit`.

### Changed

- **Double-click edits the content, not the name**: on the work surface a double-click on a text, text field or text on arc edits it directly on the label with the cursor where you clicked (no <kbd>Ctrl</kbd> needed any more), formatted text opens its editor, and barcodes and other objects show their properties with the content field focused. In the object list a double-click does the same; renaming is <kbd>F2</kbd> or *Rename* in the context menu. A double-click on a group still enters it, on an empty area it still opens the label properties.
- **Small screens**: *Print* in the Designer's command bar is pinned to the right end and never moves into the menu *More commands* (…); everything else that does not fit goes there, in all five languages and in the simple and full view. In a narrow window (for example 1024 × 768 at 125 % or 150 % scaling) the navigation shows only symbols with the names as tooltips, the Designer narrows its side panels and *Forms* its tree and properties. The window is never larger than the screen, and the smallest window is now 640 × 480 instead of 900 × 600.
- **The test label advertises ICT Baden:** the ICT Baden logo (one colour, clean edges without dithering), a short line about Plakette, a QR code to the Plakette page of ICT Baden and the footer *Built with Plakette by ICT Baden* (on small labels at least *Plakette · ICT Baden*), together with the parts for finding faults – a frame at the printable area, printer name, printer language, resolution, time, umlauts and a Code 128. The QR code is read back with zxing-cpp before printing and left out where it would not scan. On Brother P-touch tape of 18 and 24 mm the test label is 100 mm long.
- **The demo label** (`--demo`) is a 100 × 50 mm sample label in the same style, still with a prompt, a counter, a date and an EAN-13.
- *Set up in Claude Code* in the settings is now *Hand it to your AI* and names AI assistants in general, with Claude Code as an example.
- The README and THIRD-PARTY-NOTICES.txt note that the ICT Baden logo is a trademark of ICT Baden GmbH and not covered by the MIT licence.

### Fixed

- macOS: menu shortcuts of the variable list (copy, cut, paste), *Export …* and *Close tab* show <kbd>⌘</kbd> instead of <kbd>Ctrl</kbd>; <kbd>⌘</kbd>+click adds to the selection on the form work surface; switching tabs works with <kbd>⌃ Control</kbd>+<kbd>Tab</kbd> on every system (<kbd>⌘</kbd>+<kbd>Tab</kbd> belongs to macOS). The list of keyboard shortcuts in the user guide shows Windows/Linux and macOS side by side.
- **macOS: *Printer properties* no longer leads to “Web Interface is Disabled”.** On macOS and Linux the button is now *Printer system settings*: the CUPS web page opens only when the CUPS web interface is running (checked first); otherwise a window shows the queue, model, connection and driver options with *Open Printers & Scanners* on macOS and explains how the web interface could be switched on. Plakette never runs `cupsctl` itself.
- Rows of buttons no longer run off the right edge in a narrow window or a long language: *Load values …*/*Save values …* on the page *Print*, *Add* for serial printers and printer groups, the ZPL import card on the page *Start*, the storage hint on the page *Settings*; long names in the object list, the tree of *Forms* and the buttons of *Forms* and the property cards are shortened with “…” (full text as tooltip).

## [1.1.0] – 2026-12-03

### Added

- **Simple view** for occasional users: at a normal start Plakette asks *How would you like to use Plakette?* – *Simple* (design and print a label, just the essentials) or *Full* (all features) – until *Don't show again* is ticked; on the first start the question is also the welcome. The switch *Simple view* at the bottom left of the navigation and *Settings › Appearance › View* change it at once, without a restart. The simple view hides *Forms*, *Library* and *History*, the expert cards of the page *Start*, most Designer commands and tools, variables, databases, the live ZPL view, the label check list and the expert property cards, and the job options of the page *Print*; labels keep everything. A label that uses features of the full view shows a hint with *Show full view*. New settings `ViewMode` and `HideViewModePrompt` (policies `ui.viewMode`, `ui.hideViewModePrompt`); existing settings files keep the full view.

## [1.0.0] – 2026-12-02

The first public version of Plakette: design labels on screen and print them on label printers in their own language, or on any printer through its system driver – on Windows, Linux and macOS.

### Added

- **Designer** – what you see is what is printed: the label at the printer's resolution in black and white, with rulers, grid, zoom, undo and redo. Text (also on an arc and as rich text), text fields, barcodes, images (PNG, JPEG, BMP, GIF, TIFF, SVG and more, dithered to 1 bit), lines, rectangles, ellipses, polygons, inverse areas, tables, symbols, RFID and NFC tags. Layers, groups, anchor points, relative positions, conditions, several pages and labels per file, a label check with fixes, and a built-in label catalog.
- **Printer languages** – ZPL, EPL2, CPCL, TSPL/TSPL2, DPL, SBPL, cab JScript, Brother QL raster and Brother P-touch raster, each written from the manufacturer's public programming manual and checked by an independent reference reader, plus ten profiles for the ZPL and DPL emulations of other manufacturers (cab, Honeywell, SATO, Toshiba, Printronix, Brother TD/RJ, Bixolon, Godex, Citizen). Any other printer prints the label as raster through its system driver, also label sheets, double-sided and in batches.
- **Printers** – system queues (Windows print spooler, CUPS on Linux and macOS), network printers on port 9100 (optionally TLS), serial ports and files; Brother P-touch directly over USB. Printer search on the network with a language suggestion, status queries, test labels, printer families with the formats that fit, and the overview *Supported printers*.
- **Barcodes** – the common 1D and 2D codes (Code 128, GS1-128, Code 39, Code 93, EAN/UPC with add-ons, ITF, Codabar, MSI, Plessey, postal codes, QR code, Micro QR, Data Matrix, PDF417, MicroPDF417, Aztec, MaxiCode, GS1 DataBar, GS1 Digital Link), encoded with zxing-cpp; invalid content is an error on the object and is never printed.
- **Data** – prompts, counters, dates and times, functions and formulas, and databases (CSV, Excel, dBASE, SQLite, SQL Server, PostgreSQL, MySQL/MariaDB, ODBC, Access on Windows): one label per record, passwords never stored in the label.
- **Forms and print station** – operator screens with fields, lists, database search, label preview and actions; a print station that offers only released templates.
- **Template library** – versions, check-in and check-out, approvals and a recycle bin, in a local folder or on a network drive.
- **Production and automation** – hash-chained print log with reprints and reasons, signed approvals and approval lock, read-only operator mode, hotfolders, job files and a local print API.
- **Import** – ZPL files and captured print jobs become editable labels with a report; labels of ZebraDesigner 3 and NiceLabel (`.nlbl`, `.nsln`, `.slnx`, `.lbl`, `.xff`) are imported without a built-in manufacturer password. Print files in the other printer languages (EPL2, CPCL, TSPL, DPL, SBPL, cab JScript) become editable labels too; Brother QL and P-touch raster data and image files (PNG, BMP, JPEG, GIF, TIFF) become labels with the picture. The language is recognised from the content.
- **Export** – PDF, PNG and SVG, the data model and print values for other programs; printer data as a file.
- **Command line** – `print`, `convert`, `export`, `import`, `check`, `status`, `compare`, library, production and device commands with JSON output and fixed exit codes; start switches for pages, forms and the print station; `--form-only` shows only a form, without the main window, and the page *Forms* creates a desktop shortcut for it.
- **AI assistants** – an MCP server (`Plakette.exe mcp`) with which Claude Code and other MCP clients design, check, preview and save labels, a live connection to the running app after you agree there, and a Claude Code plugin; printing through an assistant is off by default.
- **Symbols** – a library of warning, prohibition, mandatory, electrical, IT, handling and disposal symbols, searchable in five languages, black or white on a black area.
- **User interface in five languages** – English, German, Spanish, French and Chinese (simplified); the last three are machine translations. Help on every page with <kbd>F1</kbd>, offline.
- **Open file format** – `.plakette` is indented UTF-8 JSON in millimetres with a published JSON schema; unknown fields of newer versions are kept.
- **Packages** – MSI (silent installation with `msiexec /qn`, group-policy templates), a single `Plakette.exe`, a framework-dependent ZIP, `.deb` and `tar.gz` for Linux (x64 and arm64), `Plakette.app` for macOS (Apple Silicon and Intel), checksums, a software bill of materials and GitHub build attestations.

### Security

- Files on other computers, database servers and custom printer commands need confirmation; one path guard checks every file a label names, in every notation.
- All print paths share one gate for operator mode, policies, printer lists and feature switches; approvals can be signed (ECDSA P-256) and the print log chain is protected with HMAC-SHA256.
- Passwords and other secrets are never written into labels or settings; they go to the protected store of the system (Windows DPAPI, the macOS keychain, the Secret Service on Linux).
- AI assistants are limited by guard rails (`ai.*` settings, allowed folders, a confirmation of every print in Claude Code); the live connection accepts only the same user on the same computer.
- Machine-wide defaults and policies count only when only administrators can change them.
- No telemetry: Plakette connects only to the printers and data sources you set up, and to GitHub only when you switch the version check on.
