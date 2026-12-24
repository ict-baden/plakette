# Changelog

All notable changes to Plakette. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow [Semantic Versioning](https://semver.org/). The release notes of each version are its section below.

## [Unreleased]

### Changed

- **macOS 13 (Ventura) is now the oldest supported macOS**, before it was macOS 12: current versions of PDFium, the library that reads PDF files, no longer run on macOS 12. On an older Mac stay with [Plakette 1.6.0](https://github.com/ict-baden/plakette/releases/tag/v1.6.0); it does not get the security update below. Windows and Linux requirements stay the same.
- Updated libraries: Avalonia 12.2.2 (user interface), CoreJ2K 2.4.3 (JPEG 2000), ExcelNumberFormat 1.2.0, Microsoft.Data.Sqlite, System.Data.Odbc and System.IO.Ports 10.0.16, ModelContextProtocol.Core 2.4.1 (MCP server).

### Fixed

- **No duplicate labels and serial numbers after an unclear end of sending.** When a network printer reset the connection after receiving the job, or the connection broke in the middle of it:
  - a **printer group** printed the whole job again on the next member and reported only that success. Now the next member prints only when the one before certainly received nothing; otherwise the job ends with the message that it is unclear whether it arrived.
  - **global counters** were given back although labels could already be printed, so the next job used the same numbers again (page *Print*, `print`, forms, the AI tool `print`). Now the numbers count as used as soon as sending has begun, also when you cancel; they are given back only when certainly nothing was sent, for example when the printer cannot be reached. A form that prints into several PDF files keeps the numbers of the files already written.
- **Numbers with a decimal point were read 10 or 100 times too large with German (and similar) regional settings, without any message**: `1.5` counted as 15 in the linear function, in the multiplier of the GS1 function (a weight of 1.5 kg became `(3103)015000`), in number prompts, in filters and in the form action *Set variable* with a step, and `2.00` in *Labels per record* printed 200 labels. With English settings the same happened to `1,5`. Now the thousands separator counts only between groups of three digits in front of the decimals; `1.5` is one and a half in every language, and a spelling that fits neither way (`1,5` with English settings) is an error instead of a wrong number. **Check labels on which you compensated for this**, for example with a factor of 0.1. `1.234` stays 1234 with German settings; see [Variables and placeholders](docs/usage.md#variables-and-placeholders) for values with exactly three decimals.
- **Job files, hotfolders and the print API printed the same serial number on every row** of a file when the counter of the template uses *Remember the last value*: three rows gave `SN100` three times. Now every job counts on from the one before, rows with an error use no number, and two runs with the same template (a hotfolder and the print API at the same time) wait for each other. Labels printed this way with an earlier version can carry duplicate numbers.
- **`print --csv` did not count global variables**: every row got the same number, the store was not advanced, and the next job used the numbers again. The configured file of the global variables was ignored as well. Now the numbers of all rows are reserved before sending and count on from row to row, like counters with *Remember the last value* (before, those also repeated for every row and the new value was not saved). An error in one row uses no number. `convert --csv` counts the same way but changes neither the global variables nor the remembered values. Labels printed this way with an earlier version can carry duplicate numbers.
- A counter with *Remember the last value* no longer stands still when the file `.dvv` next to the label cannot be written (write-protected, a share without write access): the new value went to the local application data, but the old one next to the label was still read, so every job began with the same number. Now the newer entry counts, and it moves back next to the label as soon as that file can be written again.
- The print log no longer looks tampered with after the change of month when the clocks of two computers (or the clock before and after a correction) differ a little: an entry with a time in the old month went into the old monthly file although the chain had already moved on, and *Verify log* reported a broken chain. Now it goes into the newest file and keeps its time. Logs that already contain such an entry are not repaired and stay reported.
- Forms accept a date in the regional format (`28.11.2026`) in a date field without its own input format, like the page *Print* does; before, it was refused.

### Security

- PDFium 162.0.8230 instead of 151.0.7920 on Windows, Linux and macOS. It contains the fixes for the memory errors in PDFium published in November and December 2026, several of which allow running code through a crafted PDF file (among them CVE-2026-121113, CVE-2026-121166, CVE-2026-147964 and CVE-2026-148027). PDFium runs when you import a PDF or put a PDF page on a label; we have not checked for each of these errors whether it can be reached in Plakette. Update if you open PDF files from others.

## [1.6.0] – 2026-12-13

### Added

- **Trusted programs for the live connection** (`AiLiveTrusted` in `einstellungen.json`, policy `ai.liveTrusted`, ADMX *AI assistants: trusted programs for the live connection*): AI assistants listed there connect to the running app without the question *Allow AI assistant?*, so an agent can work alone. Entries are the MCP client names as shown in the question, without the version (for example `"AiLiveTrusted": ["claude-code"]`), compared without regard to case; `*` trusts every program. The question has a new box *Always allow … without asking* (off by default, hidden when a policy sets the list) that adds the program; *Settings › AI assistants › Trusted programs* lists the entries with *Remove*. The footer shows *AI connected – …* with *Disconnect* as before, and the message bar says the program connected without asking. Names are reported by the client itself: a convenience, not a security boundary. MCP tools never change `ai.*` settings, so an assistant cannot add itself. See [Live connection](docs/ai.md#live-connection).

### Changed

- The consent to a live connection is no longer described as *never remembered*: it is remembered only when the new box is ticked.

### Fixed

- The designer keeps the whole label in view while the window grows after opening (for example when a Linux window manager maximises the window only after its first layout): before, the label could stay at 10 % zoom. A zoom you choose yourself stays as it is.
- The language setting and `PLAKETTE_LANGUAGE` also accept locale spellings such as `de-DE`, `de_DE.UTF-8` or `zh_CN`. On Linux and macOS the interface follows `LC_ALL`, `LC_MESSAGES`, `LANG` and `LANGUAGE` when .NET does not know the system language, and a German setting also applies without culture data (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT`): before, the interface stayed English in these cases.

## [1.5.0] – 2026-12-08

### Added

- **Save as with several file types** (designer: *Export › Save as …*, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd>, command palette): *Plakette – open JSON format (\*.plakette)* as before, and as exports *ZPL template with fields (\*.zpl)*, *Print data* in the printer language of the label (*Print data ZPL (\*.zpl)*, EPL2 `.epl` …), *PDF document (\*.pdf)*, *SVG graphic (\*.svg)* and *PNG image (\*.png)* – with the values of the preview and the default options of the exporters. An export leaves the file name, the tab title and the *changed* mark of the open label as they are; the message bar then says what the file does not contain and that the label is saved only as `.plakette`. The type follows a clear extension; nothing but a label is ever written into a `.plakette` file. See [Save as](docs/usage.md#save-as).
- **ZPL template with fields:** the label as a stored ZPL format (`^DF` … `^XZ`) with a field `^FN` for every object that shows data – the same format, memory, name and field numbers as *Store in printer* –, for ERP systems that recall templates with `^XF` and send the values for `^FN`. Comments at the top (`^FX`) name the variable of every field (`FN1 = Code`) and show a recall with the preview values. Before saving, Plakette lists what does not become a plain field (text mixed with values, data in printer form, objects sent as a graphic, counters, dates, functions and database fields the sending system has to supply, further labels and forms of the file). Offered only for labels in ZPL. See [ZPL template with fields](docs/export.md#zpl-template-with-fields).
- `convert --template` (`--vorlage`) writes the ZPL template on the command line, with `--store`/`--storage` for the name and memory of the format; the notes go to stderr. A label in another printer language ends with exit code 3.
- The ZPL import recognises the comments of a Plakette template: the variables get their names back instead of `FN1`, `FN11` …, several fields of the same variable become one variable, and the import report says so. Other stored formats keep the names `FN1` ….
- Page *About*: *File format* – the open JSON format `.plakette` with a link to its description and JSON schema.

### Changed

- File dialogs name the file type *Plakette – open JSON format (\*.plakette)* instead of *Plakette label*; the help topic *Files, formats and samples* points to the description of the format and its JSON schema and mentions the file types of *Save as*.
- *Save label* (<kbd>Ctrl</kbd>+<kbd>S</kbd>) of a new label still asks only for a `.plakette` file, so leaving with *Save* never ends in an export.

## [1.4.0] – 2026-12-08

### Removed

- **Import of ZebraDesigner 3 and NiceLabel files** (`.nlbl`, `.nsln`, `.slnz`, `.slnx`, `.lbl`, `.xff`) together with everything that belonged to it: the password prompt and the group *Password for ZebraDesigner 3 / NiceLabel files* in *Settings › Secret values*, the option `--password-file` (`--passwort-datei`) and the environment variables `PLAKETTE_NLBL_PASSWORD`/`PLAKETTE_NLBL_PASSWORD_FILE` of `import`, `convert --batch`, `export` and `compare`, the format `nicelabel` of the MCP tool `label_import` and the MCP prompt `nicelabel_umstellen`. The third-party library SharpZipLib is no longer shipped.
- The hint that templates of other label programs need an optional import module (file type in the *Open* dialog, message when opening or dropping such a file, note on the page *About*, entries *skipped – the import module is missing* in batch conversions and the field `skippedModuleMissing` of `convert --batch --json`).
- Labels of other label programs now come over through their print data: print them from the old program with a label printer driver into a ZPL file (*print to file*) or to the capture of Plakette, and open the result with *Import printer data* – the import report shows what was taken over, approximated or not taken. As a fallback, *Import PDF or image* turns a PDF or picture of the old label into a label to rebuild it on. See [Moving labels from another program](docs/migration.md).

### Changed

- The page *Start* says *Open a .plakette file or a ZPL file*.
- *Print to file* refuses `.plakette` and the extensions of installed import modules; `.nlbl` and `.lbl` are no longer treated as label files.
- MCP: the server instructions and the descriptions of `label_open` and `label_import` no longer mention files of other label programs; secret values of import modules come only from the secret store of the app.

## [1.3.0] – 2026-12-04

### Added

- **Import PDF or image**: a button on the page *Start* (next to *Open*, in the simple and the full view) and *Import PDF* in the Designer's command bar (also in the simple view and the command palette) turn a PDF or an image (PNG, JPEG, BMP, GIF, TIFF, WebP) into a new label of its size and open it in the Designer – the same way as *Open* (asks about unsaved changes, every PDF page becomes a label, import report when something was approximated); the file dialog offers PDF and images, PDF first.
- **Loaded labels right when adding a printer**: after adding a printer on the page *Printers*, Plakette asks *Which labels are loaded?* – printers that can tell (Brother P-touch over USB, ZPL network printers) are asked automatically with a time limit and their answer is shown for confirmation, otherwise (or additionally) the matching formats of the printer can be chosen; the step can be skipped. A new label for this printer (*New label* on the start page, the wizard, <kbd>Ctrl</kbd>+<kbd>N</kbd>) starts with the format of the loaded labels preselected, shown on top as *Loaded in …*; all other matching formats stay available. `printer_add` (MCP) returns `nextStep` with how to find out and remember the loaded labels.

### Changed

- **Simpler start page in the simple view**: instead of the gallery of printer kinds, *Start* shows a few large steps – *Set up a printer* while no real printer is set up, *New label* for the current printer with one click (a small choice of formats for this printer with its loaded labels first and preselected; *Other printer or format* opens the full choice and keeps the chosen format; while only a file printer such as the demo printer exists, a general label instead), *Open label*, *Import PDF or image* and the last five labels; the welcome note is shorter. The full view is unchanged.
- **One preselected format per printer**: *New label* in the simple view, the full choice *For which printer?*, the wizard and <kbd>Ctrl</kbd>+<kbd>N</kbd> all preselect the format of the printer's loaded labels the same way; one click on *New label* in the simple view creates the same label as *Create label* in the full choice.
- **Loaded labels show up everywhere right away**: the wizard *New label* opens with the loaded labels of the preselected printer (not the last size), an open format step of *For which printer?* picks up loaded labels remembered meanwhile, and when adding a printer a format matching the printer's report is marked and remembered only with a clear *Use “…”* button – also when it is listed under *More formats*.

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
