<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Export and exchange</sub>

# Export and exchange

Plakette exports a label as **PDF**, **PNG** or **SVG** – from the designer, from the page *Print* and with the command `export` –, as a **ZPL template with fields** for ERP systems – from *Save as* and with `convert --template` – and exchanges its **data model** (variables and functions) and **print values** with files. Every export is drawn by the same code as the preview and the print: what you see is what you get. Draft layers, tracing images and objects that are not printable are never exported. An object with an error (invalid barcode content, missing image, *not shown in this version yet*) stops the export with a message; nothing is left out silently, and no half-written file is left behind.

**Contents:** [Formats](#formats) · [PDF options](#pdf-options) · [In the app](#in-the-app) · [Command line](#command-line) · [ZPL template with fields](#zpl-template-with-fields) · [Data model](#data-model) · [Print values](#print-values) · [For developers](#for-developers)

## Formats

| Format | What it contains | Several labels |
|---|---|---|
| **PDF** | *Vector* (default): shapes, barcodes and text as vector graphics with the fonts embedded (subsets), pictures as raster at print resolution. *As printed*: exactly the 1-bit raster the printer prints, as an image. | one page per label, or several labels on a sheet |
| **PNG** | always the **1-bit print raster**: one pixel per printer dot at the label's resolution or at 203, 300 or 600 dpi; bit depth 1, the resolution is stored in the file (`pHYs`), so other programs know the real size. With colours, a two-colour palette. | one file per label (`name-0001.png`, `name-0002.png` …) |
| **SVG** | the label at its real size in mm (`viewBox` in printer dots); shapes and barcodes as vectors, text as outlines (independent of installed fonts), pictures as embedded PNG. Inverted objects (`^FR`, inverse areas) are drawn as a 1-bit raster of their area – SVG cannot mix colours like the printer. *As printed* embeds the whole print raster. | one file per label |

Modules can add more formats (`Plakette.Export.*.dll`); they appear in the same menus and in `export --format`.

## PDF options

| Option | Setting | Default |
|---|---|---|
| Rendering | *Vector* or *As printed* (`mode`: `vector`, `printed`) | vector |
| Resolution | as the label, 203, 300 or 600 dpi (`--dpi`) – used for rounding and for the raster | the label's |
| Colours | colour of the print (black in the label) and of the background (white), `#RRGGBB` (`foreground`, `background`) | black on white |
| Sheet | *As the label is set up* (a sheet or several lanes from *Page layout* and *Paper* of the label), *One label per page*, or a paper size **A3, A4, A5, A6, Letter, Legal** or *width × height* in mm (`sheet`) | as set up |
| Orientation | portrait or landscape for a paper size (`orientation`) | portrait |
| Labels per sheet | columns and rows (`columns`, `rows`); empty = as many as fit | as many as fit |
| Margins, gaps | left and top margin, horizontal and vertical gap in mm (`marginLeft`, `marginTop`, `gapX`, `gapY`); empty = the label's page layout | the label's |
| Outline | a thin grey outline of each label (cut line, with the corner radius of the page layout) (`outline`) | off |
| Proof | a line below each label with title, size, resolution, number and date – for sending a proof for approval (`proof`, `proofDate`, `title`) | off |
| PDF/A | PDF/A-2b for archiving (`pdfa`) | off |

Labels fill the sheet row by row (or column by column) from the start corner of the label's page layout.

## In the app

- **Designer › *Export* › *Save as …*** (also <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd> and the command palette) offers next to *Plakette – open JSON format (\*.plakette)* the exports *ZPL template with fields*, *Print data* in the printer language of the label, *PDF document*, *SVG graphic* and *PNG image* – with the values of the preview and the default options. The open label keeps its file name and its *changed* mark; the message bar says what the file does not contain. See [Using the app › Save as](usage.md#save-as).
- **Designer › *Export*** (command bar, <kbd>Ctrl</kbd>+<kbd>E</kbd>, command palette): *As PDF document …*, *As PNG image (print raster) …*, *As SVG graphic …* export the label shown in the designer with the values of the preview (default values, start values, the current time) and the default options; ***Export …*** opens the dialog with every option above, including *All labels of the file*. The last choice is kept until the app closes.
- **Designer › *Export* › *Copy as picture*** puts the print raster of the label as a PNG picture (and as a system bitmap) on the clipboard, for e-mails, documents or tickets.
- **Print › *Save as PDF …*** writes the **whole job** as PDF – quantity, copies, inputs, counters and records exactly as they would be printed; no printer is needed. Like printing, it advances global counters and stores remembered values (it *redirects the print to PDF*).
- **Print › *Load values …*** fills the input cards from a file (see [Print values](#print-values)); ***Save values …*** stores the current inputs and start values.
- **Designer › variable list › +**: *Import data sources and replace …*, *Export data sources without references …*, *Export variables as a CSV list …* (see [Data model](#data-model)). *Import …* and *Export …* of the same menu exchange all data sources and give new names to duplicates.

## Command line

```text
Plakette.exe export <file> <output.pdf|.png|.svg|-> [options]
```

German: `exportieren`. The data options of `convert` apply (`--quantity`, `--copies`, `--var`, `--start`, `--values`, `--records`, `--search`); every label of the job (and every copy) is one page in the PDF, or one file for PNG and SVG. With `-` the file goes to stdout (one file only, `--format` required).

| Option | German | Value |
|---|---|---|
| `--format` | | `pdf`, `png`, `svg` or the ID of an exporter of a module; otherwise from the extension |
| `--dpi` | | 203, 300 or 600 |
| `--label <n>\|all` | `--etikett` | label n of the file (default 1), or all labels: one PDF with a page for each, PNG and SVG with one file per label (`name-0001.png` …) |
| `--mode` | `--modus` | `vector`/`vektor` or `printed`/`gedruckt` |
| `--color`, `--background` | `--farbe`, `--hintergrund` | `#RRGGBB` |
| `--sheet` | `--bogen` | `label`, `single`/`einzeln`, `A4` … or `<w>x<h>` |
| `--orientation` | `--ausrichtung` | `portrait`/`hoch`, `landscape`/`quer` |
| `--columns`, `--rows` | `--spalten`, `--zeilen` | 1–100 |
| `--margin-left`, `--margin-top`, `--gap-x`, `--gap-y` | `--rand-links`, `--rand-oben`, `--abstand-x`, `--abstand-y` | mm |
| `--outline`, `--proof`, `--pdfa` | `--umriss` | switches without a value |
| `--proof-date`, `--title` | `--proof-datum`, `--titel` | text |
| `--setting <key>=<value>` | `--einstellung` | a setting of a module's exporter; repeatable |

A file that an installed import module can open (for example ZPL with the ZPL import) is exported the same way – an offline renderer for printer files. Exit code 0 on success, 3 on an error (nothing written).

```bat
Plakette.exe export shipping.plakette proof.pdf --quantity 3 --sheet A4 --outline --proof --proof-date "28.11.2026"
Plakette.exe export shipping.plakette label.png --dpi 300 --var Customer=Meier
Plakette.exe exportieren regal.plakette - --format svg > regal.svg
```

## ZPL template with fields

*Save as …* › *ZPL template with fields (\*.zpl)* in the designer and [`convert --template`](command-line.md#convert) write the label as a **stored ZPL format**: `^XA`, `^DF<memory>:<NAME>.ZPL^FS`, the label with a field number (`^FN`) in place of the data of every object that shows data, `^XZ`. Sent to a printer once, it stays there; an ERP or warehouse system then prints a label by recalling it with `^XF` and sending only the values of the fields (`^FN1^FD…^FS`). It is exactly the format of *Store in printer* (page *Print*) and of the command `store` – the same memory, name and field numbers –, so the *Recall from the printer* of Plakette fills it as well. The memory and name come from the label's *Store in printer* settings, otherwise `R:` and the name of the label in capitals; `convert` sets them with `--store <name>` and `--storage R|E|B`.

At the top, right after `^CI28` (UTF-8), comments (`^FX`) say what each field is:

- `^FX plakette-template 1` marks a template written by Plakette.
- `^FX FN<n> = <name>` for every field: the variable whose value the field takes. An object that mixes text and values (`Nr. {Serial}`) takes its whole text in one field; its line names the object and shows the content in brackets.
- A line that explains the recall, then a commented recall with the values of the preview. A ZPL comment cannot contain `^` or `~`, so the commands of the example are written without the caret – put a `^` in front of each of them; a value with `^` or `~` shows `?` there.

The demo label (an EAN-13 with the prompt `Code`, a text `{Serial} · {Date}` with a counter and the date; the label has no name, so the format is `R:LABEL.ZPL`) gives, shortened:

```text
^XA
^DFR:LABEL.ZPL^FS
^CI28
^FX plakette-template 1^FS
^FX FN1 = Text_2 ({Serial} · {Date})^FS
^FX FN11 = Code^FS
^FX FN12 = Code^FS
^FX FN13 = Code^FS
^FX FN14 = Code^FS
^FX ZPL template from Plakette: the stored format R:LABEL.ZPL. Recall it with XF and send the value of each field with FN, for example (put a caret before each command):^FS
^FX XA XFR:LABEL.ZPL FS FN1 FD0001 · 08.12.2026 FS FN11 FD400638133393 FS FN12 FD4 FS FN13 FD006381 FS FN14 FD333931 FS PQ1 XZ^FS
^PW800
^LL400
…
^FO32,160
^A0N,24,24
^FN1^FS
^FO54,204
^BY2,3.0,64
^BEN,64,N,N
^FN11^FS
…
^XZ
```

**Field numbers.** As with *Store in printer*, every object that shows data gets ten numbers (1, 11, 21 … in the order of the objects): a text one field, a barcode one field for its bars and more for the parts of its human-readable line. A variable used by several objects has several fields with the same name. A field takes the data **as Plakette writes it for the printer** – an EAN-13 with 12 digits (the printer adds the check digit), a Code 128 with its code-set switches, an object with text and values its whole text; the example shows the form for each field.

**Before saving** Plakette lists what does not become a plain field and asks whether to save anyway: objects whose content mixes text and values, fields that expect the data in printer form, objects with data sent as a graphic (they keep the value of the preview), values the printer does not calculate (counters other than printer counters, date and time, functions and formulas, database fields – the sending system supplies them, already formatted), further labels of the file (only the label shown is in the template) and forms. `convert --template` writes the same list as notes to stderr. The template is offered only for labels in ZPL (not for EPL2, CPCL, TSPL … or raster through the driver, and not when the whole label is sent as a graphic); labels that *Store in printer* refuses (objects with conditions, several labels per page, variable length, batches, double-sided printing) are refused with the same message.

**Reading it back.** Opened in Plakette (*Open* or *Import printer data*), the stored format becomes a label. With the comments of Plakette, the variables get their names back – `Code` instead of `FN11` –, the fields of the same variable become one variable, and the comments do not go into the label's comments; the import report says *ZPL template of Plakette: the names of the variables come from its comments (^FX)*. Files without these comments (other programs, *Store in printer*) keep the names `FN1`, `FN2` … as before. The kind and the default values of the variables are not part of the template: they come back as prompts without a value.

## Data model

**Export** writes variables and functions as open JSON (`.plakette-data`, the marker `"plaketteDataSources": 1`, each entry in the same form as in a `.plakette` file, schema [`docs/schema/plakette-data-1.schema.json`](schema/plakette-data-1.schema.json)). Everything of a variable is kept: name, description, type and data type, default/start value, prompt, required, rules (allowed characters, lengths, minimum/maximum), formats, prefix/suffix, padding, multi-line, pick list, counter step/repetition/rollover/printer counter. *Export data sources without references* exports only data sources that do not refer to another data source of the label (placeholders, formulas, reset and link fields) and reports the others with their references.

The **CSV list** (`.csv`, UTF-8 with byte order mark, `;`, every field in quotes) has one line per variable with the columns `name;type;description;dataType;value;prompt;required;minLength;maxLength;fixedLength;minimum;maximum;allowed;prefix;suffix;padding;padCharacter;format;step;repeatEach;choices;references` – for lists and spreadsheets; the full definition is in the JSON.

**Import** reads `.plakette-data`, a `.plakette` label (its first label) or any file an installed import module reads. The structure is checked first: marker and version, lists, the kind (`type`) and valid, unique names of every entry; an invalid file is refused with the position (*Invalid structure for the data source import in “…”: $.variables[0]: the kind ("type") is missing.*). *Import data sources and replace* replaces a data source with the same name **and the same kind** by the imported definition (its spelling of the name stays); one with the same name and another kind gets a new name (`_2`), and references among the imported data sources follow. The import can be undone.

## Print values

*Load values …* (page *Print*) and `--values` (`print`, `convert`, `export`) read:

- **XML** (`.values`, `.defaults`, `.xml`): elements `variable` anywhere with the attribute `name`; the value is the attribute `value`, a child element `value` or the text of the element.
  ```xml
  <variables>
    <variable name="Customer">Meier &amp; Sons</variable>
    <variable name="Serial" value="100"/>
  </variables>
  ```
- **Lines** `name=value` (`.values`, `.defaults`, `.txt`); empty lines and lines starting with `#` or `;` are skipped; everything after the first `=` is the value.
- **JSON** (`.plakette-values`): `{ "plaketteValues": 1, "values": { … }, "counterStarts": { … } }` (schema [`docs/schema/plakette-values-1.schema.json`](schema/plakette-values-1.schema.json)), or a plain object of names and values.

Names are not case-sensitive; the last value of a name counts. A value goes to the prompt of that name, or – as a whole number – to a counter that asks for its start value. Other names are listed in a note. UTF-8 (with or without byte order mark), UTF-16 with byte order mark and older Windows-1252 files are read. On the command line, `--var` and `--start` override values from the file. *Save values …* always writes the JSON format.

## For developers

The ZPL template is written by `ZplTemplate` (`Plakette.Core.Zpl`) through the store of `ZplWriter` – `ZplTemplate.Write` for a print job, `WritePreview` with the values of the preview; `ZplTemplateResult` holds the bytes, the fields and the notes. The exporters implement `ILabelExporter` (`Plakette.Core.Extensibility`); the built-in ones are `PdfExporter`, `PngExporter` and `SvgExporter` in `Plakette.Core.Export`, registered at start-up with `LabelExport.Register`. `ExportOptions.Labels` passes several labels (one entry per page or file), `ExportOptions.Settings` the keys of `ExportKeys`; unknown keys and invalid values are errors, keys a format does not use are warnings. `LabelExport.WriteFiles` writes one file (PDF) or one file per label, atomically. `PrintValues` and `DataModelExchange` are the readers and writers of the exchange files.
