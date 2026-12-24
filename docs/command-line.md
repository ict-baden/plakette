<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Command line</sub>

# Command line

The same `Plakette.exe` that opens the window also prints labels without one: `print` sends a label to a printer, `convert` writes its ZPL to a file or to stdout (or, with `--template`, a ZPL template with fields), `export` writes it as PDF, PNG or SVG. All end with an exit code – for scripts, scheduled tasks and other programs. Messages follow the interface language (English, German, Spanish, French or Chinese – the system language, the setting *Language*, or `PLAKETTE_LANGUAGE`). On Linux the command is `plakette`, on macOS `/Applications/Plakette.app/Contents/MacOS/Plakette` – see [Linux and macOS](#linux-and-macos).

**Contents:** [Overview](#overview) · [print](#print) · [convert](#convert) · [Printer language override](#printer-language-override) · [export](#export) · [store and reprint](#store-and-reprint) · [fonts and load-font](#fonts-and-load-font) · [import and capture](#import-and-capture) · [Library and operation](#library-and-operation) · [Options](#options) · [status](#status) · [Device search output](#device-search-output) · [Inputs and counters](#inputs-and-counters) · [Databases](#databases) · [Checks and messages](#checks-and-messages) · [check and catalog](#check-and-catalog) · [Exit codes](#exit-codes) · [Waiting for the end](#waiting-for-the-end) · [Examples](#examples) · [Encoding](#encoding) · [Linux and macOS](#linux-and-macos) · [Production and automation](#production-and-automation) · [MCP server](#mcp-server) · [Start switches](#start-switches)

## Overview

```text
Plakette.exe                                    start the window
Plakette.exe <file.plakette>                    open a label in the window
Plakette.exe print <file.plakette> [target] [options]
Plakette.exe convert <file.plakette> <output.zpl | .png | .pdf | .svg | -> [options]
Plakette.exe convert <file.plakette> <template.zpl | -> --template [options]   ZPL template with fields (^DF, ^FN)
Plakette.exe export <file> <output.pdf | .png | .svg | -> [options]
Plakette.exe store <file.plakette> --name <NAME> [--storage R|E|B] [target] [--verify] [options]
Plakette.exe reprint <id> --reason "<text>" [--printer <name>] [--no-status-check]
Plakette.exe import <file|folder> [<target> | --output <target>] [--dpi 203|300|600] [--label <n>] [--report] [--recursive] [--overwrite] [--library <folder>]
Plakette.exe import <file.pdf | image> [<target>] --fit 100x150 [--crop …] [--rotate …] [--margin <mm>]   PDF page onto a label size
Plakette.exe capture [--port 9100] [--network] [--output <file.zpl>] [--forward <host:port>] [--count <n>] [--import] [--dpi …]
Plakette.exe check <file.plakette>… [--var …] [--start …] [--set …] [--records …] [--search …] [--quantity <n>] [--no-records] [--strict]
Plakette.exe status [<host[:port]> | --network <host[:port]> | --printer <name>] [--timeout <seconds>]
Plakette.exe catalog list [words] | export <file.json> [--all] | import <file.json> [--replace]
Plakette.exe data-sources [<name>] [--json]       list the saved data sources (without passwords)
Plakette.exe convert --batch <source folder> <target folder>   convert old labels (ZPL, EPL2, CPCL, TSPL …) to .plakette
Plakette.exe migrate | render | compare | library | shortcut | protect | fonts | load-font …
Plakette.exe log | approve | revoke | approvals | changes | run | watch | serve | api-token …
Plakette.exe --version                          version, build and .NET version
Plakette.exe --help                             help (also -h, -?, /?, /h, help, --hilfe, -hilfe, hilfe)
Plakette.exe --demo                             window with a demo label and a demo printer
Plakette.exe --screenshots <folder> [--theme light|dark|both]
```

These commands, options and values have a German and an English name, and both work in every language: `drucken`/`print`, `umwandeln`/`convert`, `exportieren`/`export`, `ablegen`/`store`, `nachdrucken`/`reprint`, `importieren`/`import`, `mitschneiden`/`capture`, `pruefen`/`check` (also `validate`), `zustand`/`status`, `katalog`/`catalog`, `datenquellen`/`data-sources`, `--datenquelle`/`--data-source`, `--werte`/`--values`, `--drucker`/`--printer`, `--netzwerk`/`--network`, `--datei`/`--file`, `--menge`/`--quantity`, `--kopien`/`--copies`, `--hilfe`/`--help`, `hell|dunkel|beide`/`light|dark|both`. `--var`, `--start`, `--version`, `--demo`, `--screenshots` and `--theme` have one name only. Commands and options are not case-sensitive. A value can follow its option as the next argument or after `=`: `--quantity 10` and `--quantity=10` are the same.
`migrate`, `render`, `compare`, `library`, `shortcut`, `protect` and `convert --batch` are described in [Library and operation](#library-and-operation), the production commands (`log`, `approve` …) in [Production and automation](#production-and-automation). `print`, `convert`, `store`, `import`, `check`, `status` and the commands of [Library and operation](#library-and-operation) answer with `--json` as JSON.

An unknown command or option, a missing value or a superfluous argument ends with an error, the usage line of the command and exit code 3:

```text
Error: Give only one target: --printer, --network or --file.
Usage: Plakette.exe print <file.plakette> [--printer <name> | --network <host[:port]> | --file <target.zpl>] [--quantity <n>] [--copies <n>] [--var <name>=<value>]… [--start <counter>=<n>]…
Help: Plakette.exe --help
```

A help word anywhere among the arguments of `print` or `convert` shows the help (exit code 0) before anything else is checked – except as the separate value of an option: `--printer help` means a printer named *help*.

## print

```bat
Plakette.exe print shipping.plakette
Plakette.exe print shipping.plakette --printer Warehouse --quantity 10
Plakette.exe print shipping.plakette --network 192.168.1.50
Plakette.exe print shipping.plakette --file C:\Out\shipping.zpl
```

Loads the label, checks it with the given values and sends the job through the same print service as the page *Print*. **At most one target:**

| Target | Prints to |
|---|---|
| *(none)* | the default printer from the settings – the one marked *Default* on the page *Printers*, otherwise the first printer set up |
| `--printer <name or ID>` | a printer **set up in Plakette** (page *Printers*), found by its ID first, then by its name (not case-sensitive). A name that matches several printers is an error – give the ID; the message lists the candidates. A system queue that is not set up in Plakette cannot be addressed. |
| `--network <host[:port]>` | a network printer over TCP, port 9100 unless given; IPv6 as `[fe80::1]:9100` or without brackets and port. Invalid addresses (e.g. `192.168.1`, port 0) are refused before anything else. |
| `--file <target.zpl>` | writes the ZPL into this file; an existing file is replaced. `--file -` is refused – use `convert … -` for stdout. |
| `--no-status-check` (`--ohne-status`) | does not ask a network printer for its state before and after sending (see below). |

**Printer state:** before sending to a network printer (ZPL or cab JScript, without TLS) Plakette asks it for its state (as `status` does; setting `CheckPrinterStatus`, default on). If the printer reports an error – paper or ribbon out, head open, paused, buffer full, too hot – nothing is sent: the message names the problem and the exit code is 3. If it does not answer, the job is sent, a note says that printing is not confirmed, and the print log records it as *Sent (not confirmed)*. After sending Plakette asks again; an error then (e.g. paper ran out) ends with exit code 1. The check is part of the shared print path, so every way of sending gets it – the page *Print*, the test label on the page *Printers*, `print` (also with `--csv`), `reprint`, forms, hotfolders and the print API; `--no-status-check` works for `print` and `reprint`. Policies, the operator mode, the approval lock and a missing reprint reason refuse the job with exit code 4.

On success, stdout shows the result of the print service, e.g. *10 label(s) sent to “Warehouse”.* or *… saved as ZPL to “…”.* The label is printed at **its own** resolution. If a printer set up in Plakette has a different one, a note goes to stderr (*The label is set up for 203 dpi, printer “…” has 300 dpi – printing uses 203 dpi.*) and the exit code stays 0; for `--network` and `--file` no resolution is known and no note is shown.

The settings file is only **read** – on every call for the language of the messages, and for the printer when it comes from the settings (no target or `--printer`). Only in that case is a problem with the file a note on stderr; Plakette then works with the defaults.

`--store <name>` stores the label in the printer instead of printing it (the same as the command [`store`](#store-and-reprint)); `--stored <name>` (`--gespeichert`, the same as `--recall`/`--abrufen`) prints a format stored before by sending only the values.

## convert

```bat
Plakette.exe convert shipping.plakette shipping.zpl
Plakette.exe convert shipping.plakette - > shipping.zpl
```

Writes the ZPL of the whole job – the same bytes a printer would get – into a file, or with `-` to stdout. It uses no printer from the settings – only the setting *Language* for its messages.

- **File:** written atomically (a temporary file next to it, then replaced); an existing file is replaced. The folder must exist. Success: *3 label(s) saved as ZPL to “…”.*
- **`-`:** only the ZPL goes to stdout, UTF-8 without byte order mark and without a success message; errors still go to stderr.
- **`.png`, `.pdf`, `.svg`** (or `--png`, `--pdf`, `--svg`): the print image, like [`render`](#library-and-operation). A label with the printer language *Raster* converted to `.pdf` gets its raster print output instead (sheets and back sides as printed); every other label goes through the PDF exporter.
- **`--template`** (`--vorlage`): a [ZPL template with fields](export.md#zpl-template-with-fields) instead of the print data – the label as a stored format (`^DF` … `^XZ`) with a field `^FN` for every object that shows data, the variable of each field and a recall example as `^FX` comments at the top. It is the same format as `--store`, so `--store <name>` (`--speichern`) sets the name of the format (default: from the label, e.g. `R:SHIPPING.ZPL`) and `--storage R|E|B` (`--speicherort`) its memory; `--recall` with `--template` is a usage error. One label with the values of the preview (`--var`, `--start` and `--values` set them; required inputs are not checked). What does not become a plain field (text mixed with values, data in printer form, objects sent as a graphic, counters, dates, functions and database fields the sending system has to supply) is listed as a note on stderr; the run still succeeds. Only for labels in ZPL: a label in another printer language, or `--printer-language` with another language, ends with exit code 3. Success: *ZPL template with 3 fields saved: …*. Writing the file is not storing in a printer, so the setting `devices.allowStore` does not apply.

```bat
Plakette.exe convert shipping.plakette shipping-template.zpl --template
Plakette.exe umwandeln versand.plakette versand-vorlage.zpl --vorlage --speichern VERSAND --speicherort E
```

## Printer language override

```bat
Plakette.exe convert shipping.plakette shipping.epl --printer-language epl2
Plakette.exe convert shipping.plakette shipping.jscript --printer-language jscript
Plakette.exe umwandeln versand.plakette versand.bin --druckersprache brotherQl
```

`convert` writes the job in the printer language of the label (`setup.printer.language`, ZPL when the label binds none; raster as PDF). `--printer-language <key>` (`--druckersprache <kürzel>`) writes it in another language instead, for example the EPL2 of a label made for ZPL. The key is the name of the language in the file format, without regard to case: `zpl`, `epl2`, `cpcl`, `tspl`, `dpl`, `sbpl`, `jscript` (cab JScript), `brotherQl` (Brother QL raster), `brotherPt` (Brother P-touch raster), `raster` (as PDF). The option works with `--csv` too – except `raster`: PDF files of several rows cannot be joined, so `--csv` with `raster` is refused with exit code 3 – and exists only for `convert`. With `--printer-language` the extension of the output file does not change what is written: `convert shipping.plakette shipping.pdf --printer-language raster` writes the PDF of the print job (the same file as print to file on the page *Print*), and `--printer-language epl2` writes EPL2 whatever the extension. Without the option, a target ending in `.png`, `.pdf` or `.svg` makes `convert` write the print image instead (see above) – except a label bound to raster, which `convert` writes as the PDF of its print job. A PDF cannot be appended to another one: raster with `--append` ends with an error and leaves the file as it was, and a file with several labels writes the PDF of the first label and then ends with that error. The success line names what was written, e.g. *1 label(s) saved as EPL2 to “shipping.epl”.* or *… saved as PDF to “shipping.pdf”.*

An unknown key, or a language this version does not print yet, is a usage error (exit code 3) that lists the possible keys, e.g. *Unknown printer language “foo”. Possible: zpl, epl2, cpcl, tspl, dpl, sbpl, jscript, brotherQl, brotherPt, raster.* Plakette 0.3 prints every language it knows; a language that is known but not printed yet (as cab JScript and Brother QL raster were before 0.3) is refused the same way. The same goes for a label that binds such a language (in the file or as an alternative printer): `convert`, `print` (also with `--csv`), the page *Print*, print to file, forms, hotfolders and the print API refuse it with *The setting “setup.printer.language” is not printed in this version yet* – nothing is sent as ZPL instead. Printers whose language comes from a newer Plakette never print (see [Settings › Unknown printer language](settings.md#unknown-printer-language)).

Every print path produces the bytes in the language that results from the printer and the label (a printer set to ZPL takes the language of the label): `print`, `print --csv`, forms, hotfolders, the print API, command files and print to file. Only the print API's `/zpl` and the recall of a format stored in the printer stay ZPL; they refuse a label bound to another language.

Finished printer data carry their language to the printer. The automatic status query before and after sending uses the status protocol of that language, not the one of the printer setting – an EPL2 label sent to a network printer set to ZPL gets no `~HS`. A member of a printer group gets the data only if it would print the label in exactly that language; otherwise it is skipped with *The printer data is in …, but the printer “…” takes …* and the next member is tried, so an EPL2 member never gets ZPL. Jobs of a hotfolder or the print API in different languages go in separate transmissions. A reprint from the print log (`reprint`, `log reprint`, the page *History*) goes only to a printer that takes the language of the original job (found from the original printer in the settings and the archived template; a printer group counts only under its own name, never as “the only group”, because groups have no address); when that cannot be determined – a printer or group that is no longer set up and printed raw data, a group that is no longer set up, raw data sent to a printer group, or a printer whose language this version does not know – only to the same printer or group. The print log names the group, not the member that printed: a label job of a group counts only when every member that can print the label would get it in the same language; when the members take different languages (for example an EPL2 and a ZPL member), or some take a language of their own and the others the language of a label whose archived version is missing, the language of the archived data cannot be determined and the reprint is refused on every printer, with that reason – print the label again instead. When the original printer, as it is set up now, can no longer print the label (for example an EPL2 label on a printer since set to CPCL), or no member of the original group can, its language was changed after printing: the reprint is refused on every printer. From 0.3 on, the print log records the printer language of a label job on a single printer (`language` of the entry); a reprint of such an entry goes only to a printer of that language, even when the original printer was removed or set to another language since (for example an EPL2 job of a label without binding never goes to a ZPL printer). Entries without it – jobs of printer groups, raw data and logs written before 0.3 – are judged as described above; for them a change after which the printer still prints the label (for example from ZPL to EPL2 for a label without binding) is not seen. Loading a font (`load-font`, *Load font*) sends ZPL and goes only to a printer that takes ZPL itself; a printer set to another language gets nothing. `query-printer` (*Query printer*), the button *Status* on the page *Print* (greyed out, with the reason as tooltip), the form action *Printer status* and `status` for a printer of the settings (`--printer`, or the default printer) send nothing to a printer whose language, or whose profile, has no query, or whose language is unknown or not printed yet (the reason then names the printer language, not the label) – `status` then ends with *UNKNOWN* and the reason (exit code 3; with `--json` under the code `printer.unreachable`, as for a printer that is not a network printer), the form action ends with the reason; otherwise they use the status protocol of the printer's language, over TLS when the printer has a pinned certificate. `status <host[:port]>` and `status --network` have no printer setting and ask with `~HS`/`~HQES` (ZPL) as before. When a send to a network printer breaks off in the middle of the data, Plakette asks the printer to discard the incomplete job with `~JA` only if the data were ZPL; a printer of another language gets nothing more, and the message says that the incomplete job was not discarded and may still be in the printer – clear it on the printer before printing again.

**Warnings of the printer profile:** if the profile of the printer does not evaluate a setting of the label (for example a ZPL emulation without speed command), `print` (also with `--csv`) still prints and writes each warning once as a note to stderr, e.g. *Note: print.profileOmitted: “setup.speedIps” is not evaluated by this printer.* With `--json` the warnings are also in `result.warnings`, each with `code` (`print.profileOmitted`, `print.profileUnchecked`), `message` and `path` (the setting, or `null` for the whole job). In the same way `print` reports a label that does not fit the labels loaded according to the printer card (`print.mediaSize`) or is wider than the printer can print (`print.headWidth`), see [Using the app › Print](usage.md#print); the exit code stays 0. The width is only checked for a printer from the settings, not with `--network` or `--file`. The same warnings appear on the page *Print*, in the log of a form and in the print log (`warnings` of each entry).

## export

```bat
Plakette.exe export shipping.plakette shipping.pdf --quantity 10
Plakette.exe export shipping.plakette label.png --dpi 300
Plakette.exe exportieren shipping.plakette - --format svg > shipping.svg
```

Exports the job as PDF (one page per label, or several labels on a sheet), PNG (exactly the 1-bit print raster, one file per label) or SVG – with the same data options as `convert`. All options (format, resolution, label of the file, vector or as printed, colours, sheet, columns, rows, margins, outline, proof, PDF/A): [Export and exchange › Command line](export.md#command-line). A file that is not a `.plakette` label but that an import module reads (built in: ZPL and the other printer languages, Brother raster data and images – see [import](#import-and-capture)) is opened through the import first; its report goes to stderr as a note.

## store and reprint

```text
Plakette.exe store <file.plakette> --name <NAME> [--storage R|E|B] [--printer <name> | --network <host[:port]> | --file <file>] [--var …] [--verify] [--json]
Plakette.exe reprint <id> --reason "<text>" [--printer <name>] [--no-status-check]
```

- **`store`** (`ablegen`) stores the label as a format in the printer, exactly like `print … --store NAME`: `^DF` with numbered fields `^FN` in the memory `--storage` (`--speicherort`: `R` RAM, `E` flash, `B` memory card; default from the label, else `R`), with every target and value option of `print`. `--verify` (`--pruefen`) then asks the network printer for its directory (`^HW`) and ends with exit code 2 if the format is not there; for other targets it ends with 3. Print the stored format with `print … --stored NAME`.
- **`reprint`** (`nachdrucken`) is the same as `log reprint`: it sends exactly the archived job of a print log entry again, with a reason – see [Production and automation › Command line](production.md#command-line).

## fonts and load-font

```
Plakette.exe fonts [--printer-only] [--dpi 203|300|600]
Plakette.exe load-font <file> (--printer NAME | --network HOST[:PORT] | --file PATH) [--name E:NAME.TTF] [--command dy|du] [--alias X]
```

German: `schriften [--nur-drucker]` and `schrift-laden … (--drucker, --netzwerk, --datei, --befehl, --kennung)`.

- `fonts` lists the printer fonts (0, A–H with their matrix at the given resolution, fonts loaded with Plakette) and, without `--printer-only`, all system fonts of this computer.
- `load-font` loads a TrueType (`.ttf`) or OpenType (`.otf`) file into a printer: `--command dy` (default) sends `~DY` with the data as hex, `--command du` sends `~DU` (needed for `.otf` and very large fonts). `--name` is the name in the printer (drive `R:`, `E:`, `B:` or `A:`, up to 16 letters, digits, `_` or `-`, `.TTF` or `.OTF`); without it the name comes from the file name on drive `E:`. `--alias` adds `^CW` so the font can also be used as `^A` with that letter. After sending, Plakette keeps a copy of the file for the preview. Exit code 0 when the font was sent, 3 otherwise (no file, not a font, unknown printer, send failure).

## import and capture

```
Plakette.exe import <file|folder> [<target>] [--output <target>] [--dpi 203|300|600] [--label N] [--fit WxH [--margin MM]] [--crop auto|page|X,Y,W,H] [--rotate auto|0|90|180|270] [--report] [--recursive] [--overwrite] [--library <folder>] [--json]
Plakette.exe capture [--port 9100] [--network] [--output FILE.zpl] [--forward HOST:PORT [--senders IP,…]] [--count N] [--import] [--dpi 203|300|600]
```

German: `importieren … (--ausgabe, --etikett, --einpassen, --ausschnitt, --drehen, --rand, --bericht, --rekursiv, --ueberschreiben, --bibliothek)` and `mitschneiden … (--netz, --ausgabe, --weiterleiten, --absender, --anzahl, --importieren)`.

- `import` converts a file that an import module can read (built in: ZPL `.zpl`, EPL2 `.epl`, CPCL `.cpcl`, TSPL `.tspl`, DPL `.dpl`, SBPL `.sbpl` and cab JScript `.jscript` – `.prn` and `.txt` are recognised by their content, ZPL wins for `^XA`; other formats with their modules) into a `.plakette` label, or every such file of a folder (`--recursive`: with its subfolders). The target is the argument after the source or `--output` (`-o`, `--ausgabe`), a file or a folder; without one the label goes next to the file. An existing target is replaced only with `--overwrite`; with `--library <folder>` the labels go into a template library as version 1. ZPL, EPL2, CPCL, TSPL, DPL and SBPL do not state their resolution: `--dpi` sets it (default 203 dpi with a note in the report); cab JScript takes it from the header of its first BMP image. Every format of a ZPL file, every print command of an EPL2 or TSPL file (`P`, `PRINT`) and every CPCL label session (`! …` … `PRINT`) becomes a label; `--label N` keeps only the N-th. Every label of a DPL, SBPL or cab JScript file becomes a label as well. The imported label is bound to the language of the file (EPL2, CPCL, TSPL, DPL, SBPL, cab JScript). The report lists per file what was approximated or not taken, with line and command (`--report`/`--bericht`, the same as `--details`: also everything taken over). Commands that change the printer or trigger an action there are reported and never taken. A file that fails does not stop a folder.
- **Brother raster data and images:** `import` and `convert --batch` also read Brother QL and Brother P-touch raster data (`.bin`, for example print to file from Plakette; recognised by the content, not only by the extension) and images (`.png`, `.jpg`/`.jpeg`, `.bmp`, `.gif`, `.tif`/`.tiff`, `.webp`, `.pdf`), each page as a label – see [usage › Brother raster data and images](usage.md#import-of-raster-data-and-images). With raster data `--dpi` only sets the resolution of P-touch labels (the printer always prints 180 dpi; QL labels always have 300 dpi); with images it sets the resolution when the file states none (otherwise 203 dpi with a note) and the resolution of the label. `--label N` keeps only the N-th label or page. Raster data driver output named `.prn` is not recognised: rename it to `.bin`. When `import` gets a folder, it converts the raster data in it but leaves image files out (see `convert --batch`); give an image file by name to import it.
- <a id="fit-a-pdf-onto-a-label"></a>**A PDF or image onto a label size:** `import parcel.pdf --fit 100x150` turns a parcel label on an A4 page into a label of 100 × 150 mm, one label per page. Sizes are in mm.
  - `--fit WxH` (`--einpassen`) is the size of the label. Only the width, for example `--fit 62`, gives a label on continuous media whose length follows the content.
  - `--crop` (`--ausschnitt`) is the part of the page to use: `auto` – the printed part of each page, the default with `--fit` –, `page` (`seite`) – the whole page, the default without `--fit` –, or `X,Y,W,H` from the top left corner, the same on every page (with semicolons between the numbers, decimal commas work, too: `10,5;20;100;150`). Without `--fit` the label gets the size of this part.
  - `--rotate` (`--drehen`) turns it clockwise: `0`, `90`, `180`, `270` or `auto` (default): 90° only if it then has to be reduced less.
  - `--margin MM` (`--rand`, 0 to 50, only with `--fit`) keeps this margin free on every side. Without it there is a margin of 2 mm only when the section has to be reduced.
  - The section is **never enlarged and is reduced only if it does not fit**, so barcodes keep the width of their bars. Up to 1 mm more than the label counts as fitting (a frame around the label is a little larger than the label); what sticks out is cut off. The report names the scale, and below 80 % it reminds you to check that the barcodes can still be read.
  - With another kind of file or with a folder these options end with exit code 3.
- **Labels of other label programs:** print them from the old program into a ZPL file (or capture the print job) and import that file – see [Moving labels from another program](migration.md).
- `capture` receives print data like a network printer (RAW): Plakette listens on `--port` (default 9100, `0` = any free port), only for this computer unless `--network`, never answers and never prints. Every job (until the sender closes the connection or 5 seconds without data, at most 64 MiB) is written to `--output` (default `capture-YYYYMMDD-hhmmss.zpl` in the current folder; with `--count N` the jobs are appended). `--forward HOST:PORT` passes each job on unchanged to the real printer (bridge). `--senders IP,…` (`--absender`) accepts jobs only from these addresses (and always from this computer); a bridge reachable from the network (`--network` with `--forward`) requires it, otherwise it would relay jobs of anyone to the printer. `--import` converts the file into a label afterwards (like `import … --overwrite`). <kbd>Ctrl</kbd>+<kbd>C</kbd> ends the capture.
- Exit codes: `import` ends with 0 when every file was converted, 1 when some failed, 3 when none could be converted or on a wrong call, 4 when the operator mode does not allow saving; `capture` ends with 0 when all jobs were captured, 3 otherwise (wrong call, port in use); with `--import` it ends with the exit code of `import`.

## Library and operation

```text
Plakette.exe convert --batch <source> <target> [--recursive] [--overwrite] [--library <folder>] [--details]
Plakette.exe migrate <file|folder> [--output <folder>] [--recursive] [--dry-run] [--no-backup]
Plakette.exe render <label.plakette> <image.png|.pdf|.svg> [--number <n>] [--scale <f>] [--var …] [--set …]
Plakette.exe compare <a> <b> [--image <difference.png>] [--report <report.md>]
Plakette.exe library <command> … [--library <folder>]
Plakette.exe shortcut <label.plakette> [--folder <folder>]
Plakette.exe protect <label.plakette> [--remove]
```

German names: `umwandeln --stapel`, `migrieren`, `bild`, `vergleichen`, `bibliothek`, `verknuepfung`, `schuetzen`; options `--rekursiv`, `--ueberschreiben`, `--bibliothek`, `--ziel`, `--probe`, `--ohne-sicherung`, `--nummer`, `--skalierung`, `--bild`, `--bericht`, `--ordner`, `--aufheben`. Every command takes `--json` and a help word.

- **`convert --batch`** converts every file of a folder that an installed import module reads (built in: ZPL, EPL2 `.epl`, CPCL `.cpcl`, TSPL `.tspl`, DPL `.dpl`, SBPL `.sbpl`, cab JScript `.jscript` – also as `.prn`/`.txt`, recognised by content) to `Name.plakette` in the target folder, subfolders as in the source. Existing targets stay unless `--overwrite` is given; a file that fails does not stop the batch. The report lists per file what was taken over 1:1, approximated or not taken (with `--details` also everything taken over). With `--library` the labels go into a template library as version 1 (*Converted from …*), below the folder given as target. Existing targets are reported as *skipped (exists)* and are not errors, so a second run resumes after an interruption (exit code 0 when everything else was converted). A file with a known extension but other content (e.g. a `.txt` without ZPL, EPL2, CPCL, TSPL, DPL, SBPL or cab JScript) fails with *… has a known extension, but … does not recognize its content as a label of this format* (when several imports share the extension, as for `.prn`/`.txt`: *… none of these imports recognizes its content as a label: …*).
- **`import`** does the same for one file or a folder, with the options of the ZPL import (`--dpi` also for EPL2, CPCL, TSPL, DPL and SBPL, `--label` also for EPL2, CPCL and TSPL) – see [import and capture](#import-and-capture).
- **Raster data and images:** `convert --batch` also converts the `.bin` files with Brother raster data of the folder. Image files (`.png`, `.jpg`, `.bmp`, `.gif`, `.tif`, `.webp`, `.pdf`) are left out – template folders usually contain logos and backgrounds that should not become labels of their own; convert an image with `import <file>` or open it.
- **`migrate`** reads `.plakette` files of an older format version and writes them in the current one, in place with a backup `name.plakette.v1.bak` (`--no-backup`: without) or into `--output`. Current files are left alone; `--dry-run` only reports.
- **`render`** writes the print image: PNG with one pixel per printer dot in 1 bit (`--scale` enlarges it); `--number` chooses a label of a series (counters). `.pdf` and `.svg` go through the built-in exporters (or an installed export module). `convert label.plakette image.png` (or `--png`, `--pdf`, `--svg`) does the same, except that `convert` writes a label with the printer language *Raster* to `.pdf` as its raster print output.
- **`compare`** compares two labels – `.plakette` or any file an installed module reads – by properties (objects matched by their ID, variables by their name) and by print image dot for dot. `--image` writes the difference (red: only in the first, green: only in the second, grey: in both), `--report` an acceptance report in Markdown.
- **`library`** works with a [template library](usage.md#library): `init <folder>`, `list [folder] [--tag t]`, `search <text>`, `info`, `add <file> [<path>] [--comment c] [--tag t] [--overwrite]`, `checkout`, `checkin [--comment c] [--file f]`, `discard`, `unlock` (release someone else's lock), `approve [--version n] [--comment c] --confirm <login name>`, `revoke --confirm <login name>` (the same e-signature light as `approve <file>`: without the login name typed again they are refused with exit code 4), `history`, `diff <path> <a> [<b>] [--image f]`, `rollback <path> <n>`, `get <path> <target> [--version n | --approved]`, `tags <path> [--add t] [--remove t]`, `describe <path> --description d`, `move <from> <to>`, `delete`, `trash`, `restore <id> [<path>]`, `purge <id> | --all`, `test`. German: `einrichten`, `liste`, `suche`, `hinzufuegen`, `auschecken`, `einchecken`, `verwerfen`, `entsperren`, `freigeben`, `widerrufen`, `verlauf`, `vergleichen`, `zurueckrollen`, `holen`, `schlagwoerter`, `beschreiben`, `verschieben`, `loeschen`, `papierkorb`, `wiederherstellen`, `leeren`, `verbindung`. Without `--library` the first library of the settings applies. The name in versions and locks is the setting *Name in the library*, otherwise the sign-in name.
- **`shortcut`** creates a desktop shortcut (Windows `.lnk`, Linux `.desktop`, macOS `.command`) that opens the label on the page *Print* (`Plakette.exe "label.plakette" --page print`).
- **`protect`** sets the password protection against editing; the password is the first line of stdin, never an argument (`echo Secret| Plakette.exe protect a.plakette`). An already protected label needs its current password on the second line; `--remove` removes the protection and needs the password.

Commands that write labels (`convert --batch`, `import`, `migrate`, `protect`, the writing `library` commands) are refused with exit code 4 in the operator modes without saving (*read only*, *print only*, *no saving* – setting or policy `operator.mode`), as is a template that someone else has checked out. In the operator mode *read only* – the same mode as `--read-only` – `print`, `store` and `reprint` send nothing to a printer.

### JSON output

With `--json` a command writes exactly one JSON object to stdout and nothing to stderr:

```json
{
  "command": "library.history",
  "exitCode": 0,
  "status": "ok",
  "messages": [ { "level": "error", "code": "library.locked", "text": "…" } ],
  "result": { }
}
```

`status` is `ok`, `partial`, `found`, `error` or `refused` (the exit code in words). Every message has a fixed `code` that does not depend on the language: `usage`, `file.notFound`, `file.invalid`, `io`, `data.error`, `import.failed`, `import.targetExists`, `import.noImporter`, `policy.refused`, `printer.unreachable`, `printer.problem`, `compare.different`, `export.noExporter`, and the library codes `library.notFound`, `library.notALibrary`, `library.locked`, `library.notCheckedOut`, `library.exists`, `library.invalidPath`, `library.invalidVersion`, `library.busy`, `library.invalidLabel`, `library.io`. `print … --json` and `convert … --json` report their messages the same way (`print.failed`, `convert.failed`, `print.note` …) and their success lines in `result.output`; `convert … - --json` is refused, because stdout belongs to the ZPL there. Times are ISO 8601 with offset. The JSON is plain ASCII, everything else is written as `\uXXXX`; a JSON reader gives the original text back.

## Options

| Option | Value | Default | Applies to |
|---|---|---|---|
| `--quantity <n>` (`--menge`) | 1 to 99,999 – the number of **different** labels; counters count across them | 1 | `print`, `convert`, `check` |
| `--copies <n>` (`--kopien`) | 1 to 999 – copies of each label | 1 | `print`, `convert` |
| `--var <name>=<value>` | value of a prompt; repeatable | the prompt's default value | `print`, `convert`, `check`, `render` |
| `--start <counter>=<n>` | start value of a counter that asks for it; repeatable | the counter's start value | `print`, `convert`, `check` |
| `--printer`, `--network`, `--file` | target, see [print](#print) | default printer | `print`, `store` |
| `--records [<database>=]<list>` (`--datensaetze`) | records to print, e.g. `1-10,15` (numbered after filter and sort); repeatable | as set in the label | `print`, `convert`, `check`, `render` |
| `--search [<database>=]<key>` (`--suche`) | look up the record whose search field has the key; repeatable | – | `print`, `convert`, `check`, `render` |
| `--data-source [<database>=]<name>` (`--datenquelle`) | use the [saved data source](usage.md#saved-data-sources) *name* (or its id) for the database of the label – without `<database>=` for its only leading database – for this run only; the file is not changed. Labels that refer to a data source use it anyway | – | `print`, `convert` |
| `--allow-remote` (`--netz-erlauben`) | open files on other computers (images, linked files, database files) and database servers that are not this computer without asking | off: they are blocked | `print`, `convert`, `check`, `render` |
| `--allow-sql` (`--sql-erlauben`) | run the label's own SQL query (always read-only) | off: the database reports an error | `print`, `convert`, `check`, `render` |
| `--values <file>` (`--werte`) | print values from a file: `.values`/`.defaults` (XML or `name=value` lines) or `.plakette-values`; `--var` and `--start` override them; names without a prompt or counter are a note | – | `print`, `convert`, `export` |
| `--pages <n>` (`--seiten`) | quantity in pages (several labels per page) | – | `print`, `convert` |
| `--unlimited` (`--unbegrenzt`) | all records, until a counter reaches its maximum, otherwise the printer repeats the label | – | `print`, `convert` |
| `--sets <n>` (`--saetze`) | repeat the whole sequence (1 to 999) | 1 | `print`, `convert` |
| `--skip <n>` (`--ueberspringen`) | empty positions on the first page | 0 | `print`, `convert` |
| `--test` | test print: one label with the initial values, required inputs not checked | – | `print`, `convert` |
| `--store <name>` (`--speichern`) | store the label in the printer (`^DF`) instead of printing | – | `print`, `convert` |
| `--recall <name>`, `--stored <name>` (`--abrufen`, `--gespeichert`) | recall the stored format (`^XF`) and send only the values | – | `print`, `convert` |
| `--storage R\|E\|B` (`--speicherort`) | printer memory for store/recall | from the label, else R | `print`, `convert` |
| `--template` (`--vorlage`) | write a [ZPL template with fields](export.md#zpl-template-with-fields) (`^DF` with `^FN` and the names of the fields as `^FX` comments) instead of the print data | – | `convert` |
| `--darkness <n>`, `--speed <n>`, `--print-mode <mode>` (`--schwaerzung`, `--geschwindigkeit`, `--druckmodus`) | printer settings for this job only; modes `tear-off`, `peel-off`, `cutter`, `delayed-cut`, `rewind`, `applicator`, `kiosk` (German names and the `^MM` letters work too) | the label's | `print`, `convert` |
| `--label <n>\|all` (`--etikett`) | label n of the file (from 1) or [all labels](#all-labels-of-a-file) one after another | 1 | `print`, `convert`, `export` |
| `--append` (`--anhaengen`) | write to the file by appending | replace | `print --file`, `convert` |
| `--allow-custom-zpl` (`--eigene-zpl-erlauben`) | send the label's **own printer commands** (before/after the label, per variable, per field) unchanged – without it, `print` sends nothing and names the commands, as the desktop app asks before sending them | not sent | `print`, `store` |
| `--allow-permanent` (`--dauerhaft-erlauben`) | allow **permanent RFID locks** and **storing permanently** in the printer (flash `E`, card `B`) – without it, `print` sends nothing | not sent | `print`, `store` |
| `--set <object>=<content>` (`--setzen`) | content of a text, text box, arc text or barcode (found by name, otherwise by ID) or the value of a constant, **for this run only** – the file is never changed; repeatable | as in the label | `print`, `convert`, `check`, `render` |
| `--csv <file>` | one label per row of a CSV file; columns named like a prompt set its value, other columns are skipped with a note; delimiter, encoding and header row are detected; with `--quantity` that many labels per row. Ordinary counters start again for every row; **global counters and counters with *Remember the last value* count on from row to row** (`--start` then gives the start of the first row). A counter with *Remember the last value* and *Reset when this data source changes* begins again with its configured start value when a row has another value of that data source than the row before, and counts on when the value is the same; the first row is compared with the last label printed before ([details](usage.md#variables-and-placeholders)). All rows are checked first: an error in one row prints nothing and uses no number. `print` reserves the global numbers of all rows before sending; `convert` changes neither the global variables nor the remembered values. Not for labels with their own databases. | – | `print`, `convert` |
| `--ip <host[:port]>` | the same as `--network` | – | `print` |
| `--anzahl <n>` | the same as `--quantity` | 1 | `print`, `convert` |
| `--json` | the answer as JSON on stdout, see [JSON output](#json-output) | – | every command |

`print` (also with `--csv`) goes through the same checks as the desktop app: a label that uses a function switched off by a setting or policy (`features.disabled`, also `print.customZpl`, `print.file`, `print.network`) is not processed (also not by `convert` and `export`), blocked printers stay blocked, a printer with a pinned certificate is reached over TLS only, and with the production settings read-only mode, approval lock and the print log apply to every row of a CSV run.

Numbers are whole numbers without thousands separators. Every option except `--var`, `--start`, `--set`, `--records` and `--search` may appear only once. `store` takes every option of `print`.

### All labels of a file

`--label all` prints every label of the file, for example all pages of an imported PDF. Each label is a job of its own with its size, printer language and entry in the print log; `--quantity`, `--copies` and the other options apply to each. Without a target (`--printer`, `--network` or `--file`) each label goes to the printer it is bound to, the others to the default printer. All labels are checked first: an error in one of them, a blocked printer or own printer commands without `--allow-custom-zpl` print nothing, and the message names the label (*Label 2 “Address”: …*). Then they are sent in their order; when sending fails, Plakette stops and says how many labels were sent. A `--file` target or the file of a file printer is replaced by the first label, the others are appended to it. Several labels cannot go into one file when it is a PDF (every label would replace the one before) or when the labels have different printer languages: then nothing is printed. If a printer of a group fails and the next one writes a PDF, Plakette stops after the first label in the PDF instead of replacing it. For PDF use `export … --label all` (one PDF with all labels) or *Save as PDF …* on the page *Print*.

Global counters and counters with *Remember the last value* count on from label to label; ordinary counters start again in every label. A counter with *Remember the last value* is the same one in all labels that have this name: `--start` gives the start of the first label that prints it (which must ask for the start value, otherwise `--start` is an error), the others count on; labels that only have the counter in their list of variables, or have it switched off, do not count. If a number could come out twice (opposite direction, other counting type or characters, another reset or *Start over at minimum/maximum*) or the limit does not leave enough numbers for all labels, `print`, `convert` and `export` refuse `--label all` with exit code 3 and give the reason; use `--label <n>` for each label ([details](usage.md#all-labels-of-a-file)). Labels that were certainly not sent give their numbers back. `--var` and `--start` go to the labels that ask for them; a name that no label knows is an error. `convert --label all` writes the output only when all labels could be converted. `export --label all` writes one PDF with all labels, or one PNG or SVG file per label (see [Export and exchange](export.md#command-line)).

## status

```
Plakette.exe status 192.168.1.50
Plakette.exe status --printer "Warehouse" --timeout 5
Plakette.exe zustand --netzwerk 192.168.1.50:9100 --json
```

`status` (German `zustand`) asks a network printer for its state (`~HS`, then `~HQES` if the printer knows it: paper out, head open, ribbon out, pause, buffer full, temperature, RAM, cutter, labels left in the batch) and prints one line such as `OK – ready` or `CRITICAL – Media out, Printhead open`. The printer is the address given as argument or with `--network`/`--ip` (`--netzwerk`), a printer set up in Plakette with `--printer` (`--drucker`), or without either the default printer of the settings; `--timeout` (`--zeitlimit`, 1 to 120 seconds) limits the wait. System queues and files have no state (*UNKNOWN*). Exit codes like a monitoring plugin: `0` OK, `1` warning, `2` critical, `3` unknown (no answer, not a network printer, wrong call). With `--json` the flags of the answer are in `result`.

## Device search output

```
Plakette.exe drucker-suchen --snmp
Plakette.exe discover-printers --mdns --snmp --json
Plakette.exe discover-printers --query-zpl-all
```

`discover-printers` (German `drucker-suchen`) prints one line per printer found, with tab-separated columns: **address**, **name**, **model**, **language**, **reason**. The first three columns are the same as before 0.3; *language* is the key of the suggested printer language (`zpl`, `epl2`, `cpcl`, `tspl`, `dpl`, `sbpl`, `jscript`, `brotherQl`, `brotherPt`) and *reason* explains it in the language of the user interface (for example `manufacturer cab (SNMP)`). Tabs, line breaks and other control characters (for example escape sequences sent by a device) inside a field are replaced by spaces. The number of printers found goes to stderr.

| Option | Meaning |
|---|---|
| `--mdns`, `--snmp` | also search via mDNS and ask the printers found via SNMP (as before; also on when switched on in the settings) |
| `--port N` | raw port to try (default 9100) |
| `--query-zpl-all` (`--zpl-alle`) | send the identity query `~HI` to **every** device found, as Plakette 0.2 did. Without it, `~HI` only goes to devices with evidence of ZPL (see [limitations](limitations.md#manufacturer-detection), SEC-043) |
| `--json` | one JSON object on stdout (see [JSON output](#json-output)), command `discover-printers` |

With `--json`, `result.count` is the number of printers and `result.printers` lists every field of each printer:

| Field | Content |
|---|---|
| `address`, `host`, `port` | address as used for a network printer, host and raw port |
| `name`, `model` | from mDNS, SNMP or `~HI`; `null` = unknown |
| `sources` | how the printer was found: `port`, `mdns`, `snmp`, `zpl` |
| `manufacturer` | recognised manufacturer (from the manufacturer table, otherwise `usb_MFG`); `null` = unknown |
| `commandSets` | command sets and data formats from mDNS (`usb_CMD`, `pdl`) |
| `identityQueried` | whether `~HI` was sent |
| `language`, `languageName` | key and display name of the suggested printer language |
| `profileId` | suggested printer profile; `null` = the default profile of the language |
| `confidence` | `high` (language named in the driver name or in `usb_CMD`/`pdl`, or ZPL answer to `~HI`), `medium` (main language of the manufacturer from the manufacturer table, or a driver keyword of a printer language – `reasonCode` `driver`), `low` (ZPL without a profile: no evidence – `reasonCode` `none` –, or a recognised manufacturer without a language Plakette builds – `reasonCode` `manufacturerNoLanguage`, `manufacturer` filled in) |
| `reason`, `reasonCode`, `reasonArgs` | the reason as text, its fixed code (`driver`, `commandSet`, `zplAnswer`, `manufacturer`, `manufacturerNoLanguage`, `none`) and its values (evidence and source `driver`/`mdns`/`snmp`/`zpl`; when the profile comes from the manufacturer table, followed by manufacturer and source) |

The suggestion is only a suggestion: the command changes no settings.

`query-printer <name or host[:port]>` (German `drucker-abfragen`) asks one network printer: a ZPL printer for its identity (`~HI`), status (`~HS`) and loaded fonts; a printer of the settings in another language with a status query (cab JScript) only for its status (`ESC s`) and the flags of its extended status (`ESC z`, shown as *Details: …*). The exit code is 0 when the printer answered readably – also when it reports a problem such as paper out – and 3 when it did not answer, its answer could not be read, it is not a network printer, or its language or profile has no query (then nothing is sent). If only the extended status (`ESC z`) fails, the status read before is still shown.

## Inputs and counters

- `--var Customer="Sample Ltd"` sets the prompt *Customer*. The name is matched without regard to case; the value is taken as it is, including spaces. `--var Name=` gives an empty value – which counts as an input, so a *required* prompt then fails instead of falling back to its default.
- `--start Serial=100` sets the start value of the counter *Serial*. It must be a whole number (a minus sign is allowed).
- Giving the same name twice (`--var Customer=A --var customer=B`) is a usage error, like a missing `=`: Plakette stops at once with the message, the usage line of the command and exit code 3.
- These are **errors**, each reported on its own line before anything is checked or printed:
  - a name that is not a prompt of the label (the message lists the prompts),
  - `--var` for a counter or a date/time,
  - `--start` for something other than a counter, or for a counter without *Ask for the start value when printing*.

A misspelt name therefore never prints silently with the default value.

**After its last number a global counter or a counter with *Remember the last value* stops:** `print`, `convert`, `export` and `render` end with exit code 3 and the message that the counter exceeds its limit, instead of giving the last numbers again. Raise the limit or tick *Start over at minimum/maximum*, or begin a new series once with `--start` – for a counter without *Ask for the start value when printing*, tick that first or delete the file `.dvv` next to the label. A global counter gets a new value in the dialog *Global variables*.

## Databases

A label with databases reads them before checking: relative paths count from the folder of the label file. Without `--quantity`, the records decide the number of labels (records × labels per record); with `--quantity` at most that many labels are printed, and more than the records give is an error. Without `<database>=`, `--records` applies to every leading database and `--search` to every leading database with a search field. Passwords come from the credential store (or the database asks for them in the app); a database that asks for them when opening cannot be used on the command line. Files on other computers and database servers that are not this computer are opened only with `--allow-remote`, and the label's own SQL query runs only with `--allow-sql` – the command line cannot ask, and it is exactly where labels from others are printed and checked. Without the option such a database is reported as an error, as in the Designer before you confirm it. A database that cannot be opened, has no records or does not find the searched key is reported, and nothing is printed.

```
Plakette print shipping.plakette --file out.zpl --search 4711
Plakette convert stock.plakette - --records Articles=1-20
```

**Saved data sources** ([page *Data sources*](usage.md#saved-data-sources)): a label that refers to one opens it with the connection of the data source, from the same `datenquellen.json` next to the settings (and the company and library files) as the app. A server or file on another computer of an own data source or a company default counts as confirmed, as in the app; `--allow-remote` is not needed for it. `--data-source [<database>=]<name>` connects a database of the label to a data source for this run (by name or id; the file is not changed), so one label can print from different lists. `data-sources` lists them – name, origin (`user`, `company`, `library`), type, target, sign-in and fields; with `--json` as `result.dataSources`.

```
Plakette data-sources --json
Plakette print shelf.plakette --file out.zpl --data-source "Article database" --search 4711
Plakette print shelf.plakette --data-source Articles=Customers.xlsx
```

## Checks and messages

Before anything is printed or written, Plakette checks the label data for the whole quantity (required inputs, length and allowed characters, counter overflow, date formats, placeholders) and every object as the ZPL writer would write it (barcode content, image data, position). For contents that depend on a counter, the first and the last label are checked. All errors come together on stderr:

```text
Error: Nothing was printed:
  “Customer” requires an input.
  Object “Barcode 1”: …
Note: Values for prompts: --var <name>=<value>
```

`convert` says *No ZPL was written:* instead. An error that occurs only at a label in between is reported when the ZPL is created; nothing is printed then either.

Other messages on stderr: a label file that is missing, damaged or from a newer Plakette (*“…” could not be opened: …*), a printer that is not set up (*There is no printer “…” set up in Plakette. Set up: …*), no printer at all (*No printer is set up: …*), and the errors of the printer connection, e.g. *The printer 192.168.1.50:9100 did not respond within 10 seconds.*

**The label file is never overwritten.** ZPL is never written to a file ending in `.plakette` – neither as output of `convert`, nor with `--file`, nor through a File printer from the settings; such a target ends with exit code 3 and writes nothing.

## check and catalog

`check` (German `pruefen`, also `validate`) checks one or more label files without printing anything: exactly like `convert` before writing (data, barcode contents, images, position – for every label of `--quantity`, with the values of `--var`, `--start`, `--set`, `--records` and `--search`) plus the [label check](usage.md#label-check) (font too small, quiet zone, outside the print area, contrast, catalog entry …). Every finding is printed with its kind, message and code, a line with the fix where there is one, and the number of errors and warnings per file. Databases are read relative to the label file; without `--records` or `--search` every record is checked (up to 2,000 labels; `--no-records`/`--ohne-datensaetze`: only the first). The catalog entry and the printers come from the settings. Exit codes: `0` no errors (warnings are listed), `2` errors – with `--strict` (`--streng`) warnings count as errors –, `3` a file that cannot be read or a wrong call. With `--json` every file comes with its findings (`level`, `code`, `text`, `itemId`, `fix`).

```text
Plakette.exe check shelf.plakette
Warning: Object “Price”: text height 1 mm is only 8 dots at 203 dpi – too small to read; legible from 12 dots (1.6 mm). [check.font.tooSmall]
    Fix: Enlarge the text to 1.6 mm
0 errors, 1 warnings
```

`catalog` (German `katalog`) works with the [label catalog](usage.md#label-catalog): `list` (`liste`) shows ID, name, family and source of every entry, optionally filtered by search words; `export <file.json>` writes the own entries (`--all`/`--alle`: all entries, including the built-in and the company catalog) as a catalog file; `import <file.json>` adds the entries of a catalog file to the own entries (`--replace`/`--ersetzen`: replace entries with the same ID). Exit codes `0` and `3`.

## Exit codes

| Exit code | Meaning |
|---|---|
| `0` | printed (the job was handed to the queue, the network printer or the file), or the ZPL written; also for `--help` and `--version` |
| `1` | partly done: a batch (`convert --batch`, `import`, `migrate`) converted some files, others failed – see the report per file; or `print` sent the job, but the network printer then reported an error (for example paper out) |
| `2` | found: `check` found errors (with `--strict` also warnings), `compare` found differences, `store --verify` did not find the format in the printer, `status`: the printer is in a critical state; nothing was changed |
| `3` | error: wrong call, label file missing or invalid, data or object errors, printer unknown or not reachable, file not writable – or cancelled with <kbd>Ctrl</kbd>+<kbd>C</kbd>. Nothing was printed, or – after a cancel or a broken network connection – possibly part of the job. A batch in which no file could be converted also ends with 3. |
| `4` | refused: the operator mode, a policy, the approval lock or a missing reason for a reprint does not allow it, or a library template is checked out by someone else |

The codes are fixed: scripts can rely on them in every version and language. `status` follows the convention of monitoring plugins: `0` OK, `1` warning, `2` critical, `3` unknown.

<kbd>Ctrl</kbd>+<kbd>C</kbd> cancels a running command cleanly (*Cancelled.*); a target file is never left half-written. A second <kbd>Ctrl</kbd>+<kbd>C</kbd> ends the process at once.

## Waiting for the end

`Plakette.exe` is a Windows program with a window. Started from a command prompt it attaches to that console for its output, but the prompt does not wait for it – the prompt can appear before Plakette's lines, and `%ERRORLEVEL%` or `$LASTEXITCODE` are not set yet. To wait:

| Where | Command |
|---|---|
| cmd, output in the console | `start /wait Plakette.exe print …` |
| PowerShell | `Plakette.exe print … \| Out-Default` |
| `.cmd` or `.bat` file | nothing needed – cmd waits by itself, and `%ERRORLEVEL%` is Plakette's exit code |
| Task Scheduler | nothing needed – it waits and records the exit code as *Last Run Result* |

> [!WARNING]
> **Do not combine `start /wait` with a redirection.** In `start /wait Plakette.exe convert a.plakette - > a.zpl` the redirection belongs to `start`, which does not pass it on – the file stays empty. Redirect without `start` (in a `.cmd` file that waits anyway), or give the output file directly: `convert a.plakette a.zpl`.

## Examples

**Print with values** – in a `.cmd` file next to the label; set the path to where Plakette is installed or unpacked:

```bat
@echo off
set PLAKETTE=C:\Tools\Plakette\Plakette.exe
"%PLAKETTE%" print "%~dp0order.plakette" --printer Shipping --var Order=%1 --quantity %2
if %ERRORLEVEL%==0 (echo Printed.) else (echo Not printed, see the message above.)
```

**Number a series** – 500 labels from serial number 1001, two copies each, straight to a network printer:

```bat
Plakette.exe print serial.plakette --network printer.example:9100 --start Serial=1001 --quantity 500 --copies 2
```

**Keep the ZPL** – for a check, or for another program that sends it:

```bat
Plakette.exe convert shipping.plakette shipping.zpl --var Customer="Sample Ltd"
```

## Encoding

Messages choose their encoding per destination, so umlauts arrive intact: a console window gets Unicode, a file (`> log.txt`, `2> errors.txt`) UTF-8 with a byte order mark (only when the file is still empty), a pipe the code page of the calling console. The answer of `--json` is plain ASCII and gets no byte order mark, so it is the same valid JSON in a window, a file and a pipe.

The **ZPL of `convert … -` is different**: it is always the raw UTF-8 bytes of the job (`^CI28`), unchanged. Windows PowerShell 5.1, PowerShell before 7.4, piping into PowerShell cmdlets and capturing the output in a variable decode native output with the console code page, so non-ASCII characters such as umlauts or `€` can be garbled. Use an output file instead of `-`, the redirection of cmd, or PowerShell 7.4 or later with `>`.

## Linux and macOS

Everything above applies, with these differences:

| | Linux | macOS |
|---|---|---|
| Command | `plakette` | `/Applications/Plakette.app/Contents/MacOS/Plakette` (no command on the `PATH`; an alias helps: `alias plakette=/Applications/Plakette.app/Contents/MacOS/Plakette`) |
| System queues | through CUPS (`lp`, `lpstat`) – see [CUPS on Linux and macOS](platform-linux.md) | same |
| Waiting, encoding | the shell waits; output is UTF-8 – nothing of [Waiting for the end](#waiting-for-the-end) applies | same |
| Display | not needed for `print`, `convert`, `--help`, `--version` | same |

```sh
plakette print shipping.plakette --printer Warehouse --var Customer="Sample Ltd"
case $? in 0) echo printed ;; *) echo "not printed" ;; esac
```

## Production and automation

`log` (show, `verify`, `export`, `reprint`; `reprint` alone is the same as `log reprint`), `approve`, `revoke`, `approvals`, `changes`, `run` (job files), `watch` (hotfolders), `serve` (hotfolders and the local print API) and `api-token`, and `--read-only`/`--nur-lesen` anywhere on the command line (nothing goes to a printer; the same mode as the operator mode *Read only*): see [Production and automation › Command line](production.md#command-line). `print` and `store` write every job into the print log when it is on.

## MCP server

`Plakette.exe mcp` (Linux `plakette mcp`, macOS the program inside the app bundle) runs Plakette as an
[MCP](https://modelcontextprotocol.io/) server over stdio, without a window. Claude Code and other MCP clients start it
and use its tools to create, open, import, edit, check, preview, export and save labels; the library is read only. What
an assistant may do and how to set it up is described in [AI assistants](ai.md).

```
Plakette.exe mcp
Plakette.exe mcp --setup [--json]          (also --anleitung)
```

- **Protocol:** MCP 2026-07-28 (`server/discover`, no session) and the older `initialize` handshake (2025-11-25). One
  JSON-RPC message per line, UTF-8 without BOM. Standard output carries only MCP messages; nothing else is ever written
  there. The server ends when standard input ends (end of file); there is no Ctrl+C handling and no console window.
- **Tools, resources, prompts:** the list of tools is fixed when the server starts. Settings and policies (`ai.*`, the
  operator mode, folders for writing, trusted hosts) are read again on every call, so a change in Plakette applies to the
  next call without a restart. Errors of a tool come as a tool result with `isError: true` and
  `{"code": "...", "message": "..."}`; the codes are fixed (e.g. `ai.disabled`, `ai.mode`, `ai.path.denied`,
  `ai.path.remote`, `ai.document.unknown`, `ai.argument`), the message is in the language of the user interface.
- **Passwords:** an import module that needs a secret value gets only the values stored in Plakette (*Settings ›
  Secret values*). No tool has a password argument. Do not write passwords into `.mcp.json`.
- **Activity log:** every tool call adds one line to `ki-protokoll.jsonl` in the data folder (Windows
  `%LocalAppData%\Plakette`, Linux `~/.local/share/plakette`, macOS `~/Library/Application Support/Plakette`): time, tool,
  document ID or path, result code, revision and client name – never contents or values. Several servers (one per
  session) write to the same file. At 5 MB the file is renamed to `ki-protokoll.1.jsonl` (the previous one is
  replaced). The environment variable `PLAKETTE_MCP_LOG_FOLDER` (an absolute folder) moves the log, e.g. one per project.
- **`mcp --setup`/`--anleitung`** only prints: the `claude mcp add` command for this installation (with the path of the
  running program) and a snippet for the `.mcp.json` of a project. It never changes the configuration of Claude Code or
  any other program. With `--json` the same as JSON (`command`, `args`, `claudeMcpAdd`, `mcpJson`). Exit code 0, or 3
  for an unknown option.

Example output of `Plakette.exe mcp --setup` on Windows:

```
claude mcp add --scope user --transport stdio plakette -- "C:\Program Files\Plakette\Plakette.exe" mcp
```

```json
{
  "mcpServers": {
    "plakette": {
      "type": "stdio",
      "command": "C:\\Program Files\\Plakette\\Plakette.exe",
      "args": ["mcp"]
    }
  }
}
```

## Start switches

| Switch | Does |
|---|---|
| `<file.plakette>` | Opens the label and shows the *Designer*. A file that does not exist or cannot be read is reported in the window. |
| `--link <plakette:open?…>` | Opens a template of the Setzerei that is set up; this is how the system hands over a [link from the browser](server.md#links-from-the-browser). It always goes to the running Plakette of the same user. Stands alone: anything after the link ends with exit code 3, and nothing is opened. |
| `--demo` | Opens the window with the demo label and a demo printer of the kind *File*, which writes into a new temporary folder removed when Plakette quits. Nothing is saved. Stands alone. |
| `--screenshots <folder> [--theme light\|dark\|both]` | Renders every page of the demo as PNG files (`start`, `designer`, `formulare`, `drucken`, `drucker`, `einstellungen`, `info`, each with `-hell` and/or `-dunkel`) into the folder – light, dark or both (default). Works without a visible desktop. Exit code 0, or 3 on errors. |
| `--version` | Prints the version, the build and the .NET version (*Plakette … · build … · .NET …*) – for bug reports. Stands alone. |
| `--new` (`--neu`) | Begins with a new, empty label in the *Designer* (size from *Settings › New objects and labels*). Not together with a file. |
| `--sample <name>` (`--beispiel`) | Begins with a sample label as a new, untitled label: `shipping-label-100x150`, `product-label-57x32`, `shelf-label-100x50`, `serial-number-50x25`, `asset-tag-50x25`, `ghs-hazard-100x100`, `sscc-pallet-100x150`, `shelf-bin-100x40`, `cable-patch-panel-50x12`, `lab-tube-25x13-600dpi`, `rating-plate-100x60`, `asset-counter-50x25`, `pipe-marker-200x40`, `packaging-data-100x50`, `batch-header-footer-100x50`. |
| `--page <name>` (`--seite`) | Begins on a page: `start`, `designer`, `forms`, `library`, `datasources`, `print`, `printers`, `history`, `settings`, `about` (German names `formulare`, `bibliothek`, `datenquellen`, `drucken`, `drucker`, `verlauf`, `einstellungen`, `info` too). `Plakette.exe label.plakette --page print` is what a *shortcut for printing* starts. |
| `--read-only` (`--nur-lesen`) | Read-only mode for this run, the same as the operator mode *Read only*: the *Designer* and saving are locked and nothing is sent to a printer; the preview and saving as ZPL or PDF still work. |
| `--language <code>` (`--sprache`) | The language for this run (`en`, `de`, `es`, `fr`, `zh-Hans`); the setting stays as it is. |
| `--settings <file.json>` (`--einstellungen`) | Uses another settings file for this run, e.g. for a second configuration or a test; created at the first change. |
| `--new-window` (`--neues-fenster`) | Always opens its own window, even with *Only one Plakette at a time*. |
| `--run-form[=<id>]` (`--formular`) | Runs a form of the file in its own window – the given one or the start form. |
| `--form-only[=<id>]` (`--nur-formular`) | Shows **only** the form of the file – the given one or the start form – without the main window and its taskbar entry; closing the form (also by the action *Quit*) ends Plakette. Always its own process, never handed to a running Plakette. `--printer`, `--value`, `--read-only`, `--language` and `--settings` apply; policies, the operator mode and the questions of form actions apply as with `--run-form`. No file, a missing or unreadable file, a file without forms, an unknown form, a start form that does not exist or – without `=<id>` – a file without a start form show a short message and end with exit code 3 (unlike `--run-form`, which then opens the first form). The action *Quit* in the event *loaded* ends Plakette at once, with exit code 0. Not together with `--run-form`, `--print-station`, `--new-solution`, `--new`, `--sample` or `--page`. Example: `Plakette.exe --form-only=receiving "D:\Labels\Receiving.plakette" --printer "Zebra ZD421"`. *Forms › Create shortcut …* creates such a call as a desktop shortcut. |
| `--print-station` (`--druckstation`) | Runs the print station (only the labels of the station template folder, see *Settings › Forms*). The open file is not changed. |
| `--new-solution` (`--neue-solution`) | Begins with a new file with one empty form on the page *Forms*. Not together with a file. |
| `--printer <name>` (`--drucker`) | Presets the printer of a form (variable `PrintPrinter`). |
| `--value <name>=<value>` (`--wert`) | Presets a variable of a form; can be given several times. |

The window switches can be combined with each other and with one file (`Plakette.exe label.plakette --page print`), also written as `--option=value`. An unknown option or a missing value ends with the help and exit code 3. With *Settings › Start › Only one Plakette at a time*, `Plakette.exe <file>` hands the file to the running Plakette of the same user and ends at once; the form switches (`--run-form`, `--form-only`, `--print-station`, `--new-solution`) always start their own Plakette.

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <b>Command line</b> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
