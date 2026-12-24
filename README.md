<p align="center">
  <img src="docs/assets/banner.png" alt="Plakette – Design labels. Print them anywhere. On screen as printed, sent in the printer's own language – ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL and P-touch – or through any system driver." width="100%">
</p>

<p align="center">
  <a href="https://github.com/ict-baden/plakette/releases/latest"><img alt="Download: current version" src="https://img.shields.io/github/v/release/ict-baden/plakette?label=Download&logo=github&logoColor=white&color=2ea44f"></a>
  <img alt="Windows 10 and 11, x64" src="https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D4">
  <img alt="Linux x64 and arm64" src="https://img.shields.io/badge/Linux-x64%20%7C%20arm64-E95420?logo=linux&logoColor=white">
  <img alt="macOS 13 or later, Apple Silicon and Intel" src="https://img.shields.io/badge/macOS-13%2B-111111?logo=apple&logoColor=white">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="No telemetry – data goes only to the printers, data sources, form targets and label server you set up" src="https://img.shields.io/badge/Data-stays%20local-2E7D32">
  <img alt="User interface in English, German, Spanish, French and Chinese" src="https://img.shields.io/badge/UI-en%20%7C%20de%20%7C%20es%20%7C%20fr%20%7C%20zh--Hans-6B7280">
  <a href="LICENSE"><img alt="Licence: MIT" src="https://img.shields.io/badge/Licence-MIT-blue"></a>
  <a href="https://github.com/ict-baden/plakette/actions/workflows/build.yml"><img alt="Build" src="https://github.com/ict-baden/plakette/actions/workflows/build.yml/badge.svg"></a>
</p>

<p align="center">
  <b><a href="https://github.com/ict-baden/plakette/releases/latest">Download</a></b>
  &nbsp;·&nbsp; <a href="#what-plakette-does">Features</a>
  &nbsp;·&nbsp; <a href="#quick-start">Quick start</a>
  &nbsp;·&nbsp; <a href="#from-the-command-line">Command line</a>
  &nbsp;·&nbsp; <a href="#documentation">Documentation</a>
  &nbsp;·&nbsp; <a href="#limits-honestly">Limits</a>
</p>

<br>

<p align="center">
  <b>Design labels on screen and print them on any label printer – on Windows, Linux and macOS.</b><br>
  Plakette writes the printer data itself, in the printer's own language, and sends it unchanged to a system queue, a network printer or a file.<br>
  No label printer driver, no editions, no licence key; printers without a label language print through their system driver.
</p>

<p align="center">
  <sub>WYSIWYG designer at the printer's resolution &nbsp;·&nbsp; 9 printer languages and 10 emulations &nbsp;·&nbsp; variables, counters and databases &nbsp;·&nbsp; forms and print station &nbsp;·&nbsp; command line, hotfolders and print API &nbsp;·&nbsp; AI assistants over MCP</sub>
</p>

> [!NOTE]
> **Deutsch:** Plakette gestaltet Etiketten und druckt sie auf Etikettendruckern – in der Sprache des Druckers (ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL raster, Brother P-touch raster) oder als Raster über den Systemtreiber, unter Windows, Linux und macOS. Daten aus Variablen, Zählern und Datenbanken, Formulare und Druckstation, Vorlagenbibliothek, Produktion mit Druckprotokoll, Hotfolder und Druck-API, Import von ZPL, Druckdateien der anderen Druckersprachen, Bildern und PDF-Seiten (Paketscheine auf A4 kommen auf die Größe des Etiketts), Formulare auch eigenständig ohne Hauptfenster, Bedienung durch KI-Assistenten wie Claude Code. Download: die aktuelle Version unter [Releases](https://github.com/ict-baden/plakette/releases/latest), der neueste Build von `main` unter [„latest“](https://github.com/ict-baden/plakette/releases/tag/latest). Die Oberfläche gibt es auf Deutsch, Englisch, Spanisch, Französisch und Chinesisch (die letzten drei maschinell übersetzt); sie folgt der Sprache des Systems. Diese Doku ist Englisch.

> [!NOTE]
> **The application speaks English, German, Spanish, French and Chinese (simplified)** – the last three are machine translations that native speakers have not reviewed yet. It follows the language of the operating system (English for any other language) and can be switched under *Settings › Language*. This documentation quotes the English labels, for example *Designer*, *Print* or *Printers*; the German interface shows *Designer*, *Drucken* and *Drucker* in their place.

## What Plakette does

<table>
  <tr>
    <td width="33%" align="center" valign="middle">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/start-dark.png">
        <img alt="Start page: the welcome card and “New label – For which printer?” with the demo printer under My printers and the kinds of printers as tiles – industrial label printer, desktop label printer, label roll printer, tape labeller, mobile and receipt printer, office and system printer – each with manufacturers and media." src="docs/assets/screenshots/start-light.png" width="290">
      </picture>
    </td>
    <td width="33%" align="center" valign="middle">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/designer-dark.png">
        <img alt="Designer: command bar with file, export, undo, clipboard and zoom; on the left the object list, the variables Code, Serial and Date and the databases; in the middle the toolbox and the 100 × 50 mm demo label with the ICT Baden logo, headline, short text, counter, date, an EAN-13, a QR code and the footer “Built with Plakette by ICT Baden” on a roll of labels; on the right the property cards of the selected barcode." src="docs/assets/screenshots/designer-light.png" width="290">
      </picture>
    </td>
    <td width="33%" align="center" valign="middle">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/print-dark.png">
        <img alt="Print page: printer “Demo printer (file)”, quantity 3, copies per label 1, the sections for more quantity settings, printer settings of the job and storing in the printer, the buttons “Save as PDF …”, “Save as ZPL …” and “Print”; below the preview of label 2 of 3 with counter 0002 and the input “Item number”." src="docs/assets/screenshots/print-light.png" width="290">
      </picture>
    </td>
  </tr>
  <tr>
    <td valign="top"><b>Printer first</b><br>
      Choose your printer or its kind – Plakette offers the formats that fit it (labels on a liner, continuous rolls, TZe tape, sheets) and sets the printer language. Or begin with a sample label.</td>
    <td valign="top"><b>Designer</b><br>
      Text, barcodes, images, shapes, symbols, tables and RFID on the label – shown the way it is printed, at the printer's resolution in black and white, with layers, groups, rulers, undo and a label check.</td>
    <td valign="top"><b>Print</b><br>
      Quantity, copies and inputs, a preview of every label, and errors before anything is sent. One label or all labels of a file at once. Or save the job as printer data or PDF.</td>
  </tr>
  <tr>
    <td align="center" valign="middle">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/printers-dark.png">
        <img alt="Printers page: the demo file printer marked Default and a network printer 192.168.1.50:9100 at 300 dpi with the hint “Label is set up for 203 dpi, printer has 300 dpi”; each card with resolution, printer language ZPL, printer family “ZPL label printer, 4 inch (104 mm)”, print heads, “Test label size” 50 × 25 mm, “Print test label”, “Query printer” and “Encrypt (TLS)”, and the capabilities of the family." src="docs/assets/screenshots/printers-light.png" width="290">
      </picture>
    </td>
    <td align="center" valign="middle">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/designer-symbols-dark.png">
        <img alt="Designer with an 80 × 40 mm label “Server room 2 · patch panel A”: a warning symbol white on a black area, a server, a network port and a plug symbol, and smaller symbols below; the selected symbol has its property cards on the right." src="docs/assets/screenshots/designer-symbols-light.png" width="290">
      </picture>
    </td>
    <td align="center" valign="middle">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/supported-printers-dark.png">
        <img alt="Window “Supported printers”, sorted by kind of printer: industrial label printers Zebra ZPL, cab, Honeywell/Datamax and SATO, each with language and resolutions, media and connections (USB/system queue, network, file, serial) and a link to the documentation." src="docs/assets/screenshots/supported-printers-light.png" width="290">
      </picture>
    </td>
  </tr>
  <tr>
    <td valign="top"><b>Printers</b><br>
      A system queue (Windows spooler or CUPS), a network printer on port 9100 (optionally with TLS), a serial port or a file. Query the printer's status, print a test label, search the network for printers.</td>
    <td valign="top"><b>Symbols</b><br>
      A built-in library of warning, electrical, IT, handling and disposal symbols, searchable in five languages, black or white on a black area – drawn as vector shapes, sharp at every size.</td>
    <td valign="top"><b>Every printer language</b><br>
      ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL raster and Brother P-touch raster, plus profiles for the ZPL and DPL emulations of other manufacturers – written from their public programming manuals.</td>
  </tr>
</table>

**Simple or full** – at the start Plakette asks how you want to use it: the *simple view* shows only what you need to design and print a label, the *full view* everything. Switch at any time with *Simple view* at the bottom left. [Simple view →](docs/usage.md#simple-view)

### And also

<table>
  <tr>
    <td width="50%" valign="top"><b>Data on the label</b><br><code>{Name}</code> in a text or barcode inserts a value: prompts asked when printing, counters, dates, functions and formulas, and records from CSV, Excel, dBASE, SQLite, SQL Server, PostgreSQL, MySQL/MariaDB or ODBC – one label per record</td>
    <td width="50%" valign="top"><b>Raster printing through the driver</b><br>Office and other printers without a label language print the label as an image through their system driver – also label sheets in A4 or Letter, double-sided and in batches</td>
  </tr>
  <tr>
    <td valign="top"><b>Forms and print station</b><br>Operator screens with fields, lists, database search and a label preview; a print station that shows only the released templates. <code>--form-only</code> starts just the form, without the main window – with a desktop shortcut from the page <i>Forms</i></td>
    <td valign="top"><b>Template library</b><br>Labels with versions, check-in and check-out, approval and a recycle bin – in a folder on this computer or on a network drive, no server needed. Plakette can also connect to a label server, <i>Setzerei</i>; that server is not available yet. <a href="docs/usage.md#library">Library →</a> · <a href="docs/server.md">Label server →</a></td>
  </tr>
  <tr>
    <td valign="top"><b>Production and automation</b><br>A hash-chained print log with reprints and reasons, approvals, read-only operator mode, hotfolders, job files and a local print API for other programs</td>
    <td valign="top"><b>Import</b><br>ZPL files, captured print jobs and print files in EPL2, CPCL, TSPL, DPL, SBPL and cab JScript become editable labels; Brother QL/P-touch raster data and images become labels with the picture; a parcel label on an A4 page comes onto your 100 × 150 mm label with its barcodes in original size (<a href="docs/usage.md#pdf-pages-onto-your-labels">PDF pages →</a>); labels of other label programs come over through print to file or capture, with a report of what was taken over. <a href="docs/migration.md">Moving labels →</a></td>
  </tr>
  <tr>
    <td valign="top"><b>AI assistants</b><br>Claude Code and other MCP clients design, check, preview and save labels through <code>Plakette.exe mcp</code> – also live in the running app after you agree there. <a href="docs/ai.md">AI assistants →</a></td>
    <td valign="top"><b>Open file format</b><br><code>.plakette</code> is an open JSON format – indented UTF-8 in millimetres with a published schema, readable, diffable. <i>Save as</i> also writes PDF, PNG and SVG, print data, and a ZPL template with fields (<code>^DF</code>/<code>^FN</code>) that ERP systems recall with <code>^XF</code> – as exports; the label itself stays a <code>.plakette</code>. <a href="docs/file-format.md">File format →</a> · <a href="docs/export.md#zpl-template-with-fields">ZPL template →</a></td>
  </tr>
</table>

## Quick start

<table>
  <tr>
    <td width="33%" valign="top"><b>① Download</b><br>The MSI for all users, or the single <code>Plakette.exe</code> that runs without installation and without a .NET runtime. Linux and macOS: see the table below.</td>
    <td width="33%" valign="top"><b>② Design</b><br>Page <i>Start</i>: choose your printer or its kind, then a format – or a sample label. In the <i>Designer</i>, the toolbox and <i>Insert</i> add objects.</td>
    <td width="33%" valign="top"><b>③ Print</b><br>Add the printer on the page <i>Printers</i>. <kbd>Ctrl</kbd>+<kbd>P</kbd> opens <i>Print</i>: check the preview, set the quantity and click <i>Print</i>.</td>
  </tr>
</table>

**① Download** – the current version is **Plakette 1.8.0**, the release marked [**Latest**](https://github.com/ict-baden/plakette/releases/latest) under *Releases* on the right of the repository page. Its file names carry the version; only `Plakette.exe` keeps its name, so [`releases/latest/download/Plakette.exe`](https://github.com/ict-baden/plakette/releases/latest/download/Plakette.exe) always delivers the current version:

| File | What it is |
|---|---|
| [`Plakette-1.8.0-x64.msi`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-x64.msi) | Installer for all users, Start menu entry, file type `.plakette`; .NET included. Silent: `msiexec /i Plakette-1.8.0-x64.msi /qn`. |
| [`Plakette.exe`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette.exe) | A single file that runs without installation; .NET included. |
| [`Plakette-1.8.0-win-x64-framework.zip`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-win-x64-framework.zip) | Small variant; needs the .NET 10 Runtime. |
| [`plakette_1.8.0_amd64.deb`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/plakette_1.8.0_amd64.deb) | Linux package for Debian and Ubuntu (x64): `sudo apt install ./plakette_1.8.0_amd64.deb`. |
| [`Plakette-1.8.0-linux-x64.tar.gz`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-linux-x64.tar.gz), [`Plakette-1.8.0-linux-arm64.tar.gz`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-linux-arm64.tar.gz) | Linux, any distribution with glibc 2.34 or later (Ubuntu 22.04, Debian 12 and newer): unpack and run `plakette/install.sh` (per user, no root). |
| [`Plakette-1.8.0-macos-arm64.zip`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-macos-arm64.zip), [`Plakette-1.8.0-macos-x64.zip`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-macos-x64.zip) | `Plakette.app` for Apple Silicon or Intel Macs. If it is not notarised, allow it once under *System Settings › Privacy & Security › Open Anyway* ([how](docs/installation.md#macos)). |
| [`Plakette-1.8.0-policies.zip`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-policies.zip) | Policy templates for administrators (ADMX/ADML, `defaults.json`, `policies.json`). |

Checksums of all files: [`SHA256SUMS.txt`](https://github.com/ict-baden/plakette/releases/download/v1.8.0/SHA256SUMS.txt); the files also carry a GitHub build attestation (`gh attestation verify <file> -R ict-baden/plakette`). The release notes say whether the Windows files are code-signed – without a signature, SmartScreen shows *Windows protected your PC* on the first start; *More info* › *Run anyway* starts it after you have checked the checksum ([how](docs/installation.md#checking-a-download)). What changed: [CHANGELOG](CHANGELOG.md).

<details>
<summary><b>Newest build from <code>main</code></b> (pre-release <i>latest</i>, for trying out changes, not for distribution)</summary>

The pre-release [**latest**](https://github.com/ict-baden/plakette/releases/tag/latest) is rebuilt from `main` every night when `main` has changed. It is tested like a version but may contain changes that are not released yet. Its file names stay the same, so these links always deliver the newest build:

| File | What it is |
|---|---|
| [`Plakette-x64.msi`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette-x64.msi) | Installer for all users; .NET included. |
| [`Plakette.exe`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette.exe) | A single file that runs without installation; .NET included. |
| [`Plakette-win-x64-framework.zip`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette-win-x64-framework.zip) | Small variant; needs the .NET 10 Runtime. |
| [`plakette_amd64.deb`](https://github.com/ict-baden/plakette/releases/download/latest/plakette_amd64.deb) | Linux package for Debian and Ubuntu (x64): `sudo apt install ./plakette_amd64.deb`. |
| [`Plakette-linux-x64.tar.gz`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette-linux-x64.tar.gz), [`Plakette-linux-arm64.tar.gz`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette-linux-arm64.tar.gz) | Linux, glibc 2.34 or later: unpack and run `plakette/install.sh`. |
| [`Plakette-macos-arm64.zip`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette-macos-arm64.zip), [`Plakette-macos-x64.zip`](https://github.com/ict-baden/plakette/releases/download/latest/Plakette-macos-x64.zip) | `Plakette.app` for Apple Silicon or Intel Macs. |

</details>

Requirements, downloading from the command line, silent installation and software distribution, checking a download, Linux and macOS: **[Installation →](docs/installation.md)**

**② Design** – `Plakette.exe --demo` opens a sample label with a prompt, a counter and a date, and a demo printer that writes into a temporary folder; nothing is saved and nothing is sent to a printer. Every page, every shortcut: **[Using the app →](docs/usage.md)**

**③ Print** – which printers Plakette drives and how to connect them: **[Supported printers →](docs/printers.md)**

### From the command line

The same `Plakette.exe` prints, converts and imports labels without opening a window:

```bat
Plakette.exe print shipping.plakette --printer Warehouse --quantity 10 --var Customer="Sample Ltd"
Plakette.exe convert shipping.plakette shipping.zpl --start Serial=100
Plakette.exe import C:\Old\Labels C:\Labels --recursive --report
Plakette.exe import parcel.pdf --fit 100x150
Plakette.exe library checkin Shipping/Parcel --comment "new logo" --json
Plakette.exe mcp --setup
```

| Exit code | Meaning |
|---|---|
| `0` | printed, or the printer data written |
| `1` | partly done – some files of a batch failed, or a job was sent but the printer reports an error |
| `2` | found – `check` found errors, `compare` differences, `status` a printer problem |
| `3` | error – wrong call, missing file, invalid data or object, printer not reachable, cancelled with <kbd>Ctrl</kbd>+<kbd>C</kbd> ([details](docs/command-line.md#exit-codes)) |
| `4` | refused – operator mode or policy, template checked out by someone else |

All commands, options, targets and examples: **[Command line →](docs/command-line.md)**

## Use with Claude Code

[Claude Code](https://code.claude.com/docs/en/) and other AI assistants can design, check, preview and save labels through Plakette's MCP server – without the window, and, if you allow it, in the running app after you agree there. `Plakette.exe mcp --setup` prints the command to add it; nothing else is changed:

```bat
claude mcp add --scope user --transport stdio plakette -- "C:\Program Files\Plakette\Plakette.exe" mcp
```

The folder [`integrations/claude-code/plakette`](integrations/claude-code/plakette) is a Claude Code plugin with the server and a skill that explains labels to the assistant. Printing through an assistant is off by default and, when switched on, limited to a few labels (`ai.maxQuantity`); Claude Code asks before every print (other clients may not); database contents stay hidden unless you allow them. Plakette itself sends nothing – what the assistant reads goes to its provider. Setup, tools, settings, privacy, security and permission rules: **[AI assistants →](docs/ai.md)**

## Barcodes

Plakette encodes barcodes with [zxing-cpp](https://github.com/zxing-cpp/zxing-cpp) (NuGet package `ZXingCpp` 0.5.3; the release packages carry zxing-cpp 3.1.1 built from source so that it runs on older systems) for the preview and checks the content; the printer gets its own barcode command where its language has one. Where that command would print something else than the preview, Plakette sends the preview as a graphic instead – see [ZPL output](docs/zpl-output.md).

| Type | ZPL | Content |
|---|---|---|
| Code 128 | `^BC` (automatic mode) | any ASCII text |
| GS1-128 | `^BC` (mode D) | application identifiers in parentheses, `(01)…(10)…` |
| Code 39 | `^B3` | A–Z, 0–9, `- . $ / + %` and space; optional check digit |
| Code 93 | `^BA` | ASCII |
| EAN-13, EAN-8 | `^BE`, `^B8` | 12 or 13, 7 or 8 digits (check digit added or verified) |
| UPC-A, UPC-E | `^BU`, `^B9` | 11 or 12, 6 to 8 digits |
| Interleaved 2 of 5 | `^B2` | digits: an even number, or an odd number when the optional check digit is added |
| Codabar | `^BK` | start and stop character A–D, digits and `- $ : / . +` |
| QR code | `^BQ` | any text; error correction L, M, Q or H |
| Data Matrix, GS1 DataMatrix | `^BX` | any text; GS1 with application identifiers in parentheses |
| PDF417 | `^B7` | any text |
| Aztec | `^BO` | any text |
| Code 128-A/B/C, EAN-14, DUN-14, UPC Case Code, SSCC, SSCC-18 | `^BC` (mode N, code sets of the preview) | fixed code set A, B or C; GTIN-14 or SSCC with check digit added or verified |
| Code 39 Full ASCII, Tri-Optic, Code 32 | `^B3` | ASCII; Code 32: 8 or 9 digits |
| ITF-14, ITF-16 | `^B2` and `^GB` bearer bars | 13/14 or 15/16 digits |
| EAN/UPC with add-on, Bookland, UPC-E1 | `^BE`…`^B9` and `^BS` | main digits and 2 or 5 add-on digits |
| MSI, Plessey | `^BM`, `^BP` | digits; hex digits 0–9, A–F |
| Pharmacode, POSTNET, PLANET, RM4SCC, KIX | graphic (`^BZ` on request) | 3–131,070; 5/9/11 or 11/13 digits; digits and A–Z |
| GS1 DataBar (all variants), GS1 QR, Micro QR | graphic (`^BR` on request) | GTIN; application identifiers in parentheses; any text |
| MicroPDF417, MaxiCode (modes 2–6) | `^BF`, `^BD` | any text; MaxiCode modes 2/3: postal code, country and service class first (UPS message) |
| GS1 Digital Link (QR, Data Matrix) | `^BQ`, `^BX` | a Digital Link URI or application identifiers in parentheses |

Invalid content – a wrong check digit, a letter in an EAN, a lowercase letter in Code 39 – is an error on the object and is never printed. Types without an encoder yet (Intelligent Mail, BC412, Codablock F, Grid Matrix, Anker) are not offered, see [Limitations](docs/limitations.md#barcodes).

## Documentation

<table>
  <tr>
    <td width="50%" valign="top"><a href="docs/installation.md"><b>Installation</b></a><br><sub>Packages for Windows, Linux and macOS, requirements, checking a download, silent installation, first start, updates and uninstalling</sub></td>
    <td width="50%" valign="top"><a href="docs/usage.md"><b>Using the app</b></a><br><sub>Start, Designer, Forms, Library, Print, Printers, History, Settings and About with screenshots, keyboard shortcuts and workflows</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/printers.md"><b>Supported printers</b></a><br><sub>Every printer family by kind and manufacturer – industrial, desktop, Brother QL, Brother P-touch, mobile and office printers – with language, media and connection</sub></td>
    <td valign="top"><a href="docs/command-line.md"><b>Command line</b></a><br><sub><code>print</code>, <code>convert</code>, <code>export</code>, <code>import</code>, library, check, status, compare, production, MCP server, JSON output, exit codes, start switches</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/settings.md"><b>Settings</b></a><br><sub>Every setting with its default, <code>einstellungen.json</code> on each system, defaults and policies (ADMX), broken or locked files</sub></td>
    <td valign="top"><a href="docs/file-format.md"><b>File format</b></a><br><sub>The <code>.plakette</code> JSON: structure, every field with unit, range and default, variables, placeholders, versions, the JSON schema</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/export.md"><b>Export and exchange</b></a><br><sub>PDF, PNG and SVG, the ZPL template with fields, the data model and print values for other programs</sub></td>
    <td valign="top"><a href="docs/migration.md"><b>Moving labels from another program</b></a><br><sub>Print the old labels into a ZPL file or capture the print job and import it with a report; as a fallback, rebuild a label on a PDF or picture of it</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/symbols.md"><b>Symbols</b></a><br><sub>The symbol library in the designer: categories, search in five languages, white on black, sizes</sub></td>
    <td valign="top"><a href="docs/zpl-output.md"><b>ZPL output</b></a><br><sub>Which commands Plakette writes, how jobs with counters are built, escaping, and when an object is sent as a graphic</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/production.md"><b>Production and automation</b></a><br><sub>Hash-chained print log, reprints with a reason, approvals and approval lock, change log, read-only mode, batch printing, hotfolders, job files, local print API</sub></td>
    <td valign="top"><a href="docs/ai.md"><b>AI assistants</b></a><br><sub>Claude Code and other MCP clients: setup, the tools, the live connection, printing, settings and policies, privacy, security and permission rules</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/how-it-works.md"><b>How it works</b></a><br><sub>From the label to the printer: units, layout, preview, label data, printer data, the ways to print</sub></td>
    <td valign="top"><a href="docs/data-and-privacy.md"><b>Data &amp; privacy</b></a><br><sub>What is stored where, which connections Plakette makes (only to the printers, data sources and form targets you set up, a label server if you enter one, and the optional version check), removing everything</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/limitations.md"><b>Limitations</b></a><br><sub>What Plakette does not do yet or does differently from the printer, and how it reads what the printer manuals leave open</sub></td>
    <td valign="top"><a href="docs/hardware-test-plan.md"><b>Hardware test plan</b></a><br><sub>Test labels and steps for checking each printer language on a printer</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/development.md"><b>Development</b></a><br><sub>Building with .NET 10, tests and golden files, screenshots, language files, architecture (<a href="docs/architecture-platforms.md">platforms</a>, <a href="docs/platform-linux.md">CUPS on Linux and macOS</a>), CI and releases</sub></td>
    <td valign="top"><a href="CONTRIBUTING.md"><b>Contributing</b></a><br><sub>Rules for changes, the clean-room principle and the DCO sign-off</sub></td>
  </tr>
  <tr>
    <td valign="top"><a href="docs/server.md"><b>Working with a Setzerei</b></a><br><sub>For the optional label server, which is not available yet: what goes where, connect, shared templates, working offline, printing through the server, links from the browser; address, network and policies for administrators</sub></td>
    <td valign="top"></td>
  </tr>
</table>

## Limits, honestly

- **The printer font is approximated.** Text in the printer's built-in font is previewed with Inter Bold; widths and line breaks can differ on the printer. Use a graphic font where the exact look matters.
- **Graphics instead of printer commands** for content the printer commands cannot reproduce (rotated QR codes, non-ASCII content in 2D codes, some special characters, every raster language) – the job is larger and prints like the preview.
- **Open points of the printer manuals.** Where a public manual leaves a detail open – a bit order, a margin, a darkness scale – Plakette's reading is documented in [Limitations](docs/limitations.md#printer-languages-raster-printing-and-devices) together with a check in the [hardware test plan](docs/hardware-test-plan.md).
- **Code signing.** The release notes say whether the Windows files are signed and the Mac app notarised; if not, SmartScreen or Gatekeeper asks once. Every release has checksums and a build attestation.
- **Linux needs an X server** for the window (XWayland under Wayland); the command line works without a display.
- **Spanish, French and Chinese** are machine translations, not yet reviewed.
- **Licence: MIT.** Plakette is under the [MIT licence](LICENSE), like all software of ICT Baden GmbH – no editions, no licence check. The licences of the bundled third-party components (zxing-cpp, Avalonia, SkiaSharp, PDFium, Inter, .NET and more) are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt), which ships in every package and opens from *About › Included components › License texts*.
- **The ICT Baden logo is a trademark, not MIT.** The logo of ICT Baden GmbH on the test label (`src/Plakette.Core/Branding/`, colour originals and the one-colour versions printed on labels) is a trademark of ICT Baden GmbH and is not covered by the MIT licence.

Everything else: **[Limitations →](docs/limitations.md)**

## Build it yourself

```powershell
dotnet build Plakette.sln -c Release
tools/tests.sh                                                               # all tests; on Windows in Git Bash
dotnet run --project src/Plakette -f net10.0-windows10.0.19041.0 -- --demo   # Windows
dotnet run --project src/Plakette -f net10.0 -- --demo                       # Linux, macOS
```

Needs the .NET 10 SDK (`global.json`: 10.0.100, roll forward to the latest feature band). Tests, golden files, screenshots, MSI and CI: **[Development →](docs/development.md)** · **[Contributing](CONTRIBUTING.md)**

## Publisher

Plakette is published by **ICT Baden GmbH** – free and open source software under the [MIT licence](LICENSE).

| | |
|---|---|
| Product page | [ict-baden.de/produkte/plakette](https://ict-baden.de/produkte/plakette/) |
| Legal notice (Impressum) | [ict-baden.de/impressum](https://ict-baden.de/impressum/) |
| Privacy notice for Plakette (Datenschutz) | [ict-baden.de/datenschutz/plakette](https://ict-baden.de/datenschutz/plakette/) – what the app stores locally: [Data & privacy](docs/data-and-privacy.md) |
| Support | free via GitHub, guaranteed with a [support contract](SUPPORT.md) |
| Security | [SECURITY.md](SECURITY.md) |
| Changes | [CHANGELOG.md](CHANGELOG.md) |
| Third-party licences | [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) |

<sub>ZPL, EPL, CPCL, TSPL, DPL, SBPL, JScript, P-touch and the other names of printer languages and manufacturers are trademarks of their owners; they are used only to describe compatibility. Plakette is an independent program and is not affiliated with any printer manufacturer.</sub>

<br>

<p align="center">
  <img src="docs/assets/logo.svg" alt="" width="48"><br>
  <sub><b>Plakette</b> · Design labels. Print them anywhere. · published by ICT Baden GmbH</sub>
</p>
