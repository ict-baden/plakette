<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Using the app</sub>

# Using the app

A walk through every page of the Plakette window, the keyboard shortcuts and a few typical workflows. The interface follows the system language (English, German, Spanish, French or Chinese); the screenshots and this guide show the English labels. The [Glossary](#glossary) lists the German equivalents of the most important ones.

**Contents:** [Start and navigate](#start-and-navigate) · [Keyboard shortcuts](#keyboard-shortcuts) · [Start](#start) · [Designer](#designer) · [Forms](#forms) · [Variables and placeholders](#variables-and-placeholders) · [Databases](#databases) · [Print](#print) · [History](#history) · [Printers](#printers) · [Library](#library) · [Operator modes and protection](#operator-modes-and-protection) · [Settings](#settings) · [About](#about) · [Workflows](#workflows) · [Glossary](#glossary)

> [!NOTE]
> All screenshots show the built-in demo. Start `Plakette.exe --demo` to try every page: it opens a 100 × 50 mm sample label with a prompt (*Code*), a counter (*Serial*) and a date, and a *Demo printer (file)* that writes ZPL into a new temporary folder, removed when Plakette quits. The demo saves no settings and never reaches a real printer. The screenshots follow GitHub's light or dark theme; Plakette itself follows the system setting.

## Start and navigate

Start Plakette from the Start menu, the app menu or by running `Plakette.exe` without arguments. The window has a navigation bar on the left: *Start*, *Designer*, *Forms*, *Library*, *Data sources*, *Print*, *Printers*, *History*, *Settings*, and at the bottom *About*.

- **The status card** above the navigation shows the active printer – its name and kind (*System queue*, *Network*, *File*). A click opens the page *Printers*. Without a printer it says *No printer* · *Set up a printer*.
- **The title bar** shows *Plakette – file name*, followed by `*` while there are unsaved changes; a new label is *Untitled*.
- **Messages** appear in a bar at the bottom of the window. Successes and hints disappear after 8 seconds; warnings and errors stay until you close them.
- **Help** – <kbd>F1</kbd> opens the help for the page you are on (or the area of the page *Settings* you are in): topics on the left with a search, the text on the right, links to the user guide, technical support and the home page at the bottom. It works offline and in all five languages. The page *Start* and the page *About* open it too.
- **Drag and drop** – drag a `.plakette` file (or a file an installed import module can read) onto the window to open it; Plakette asks about unsaved changes first.
- **The window** opens where you closed it, with the same size; the separators in the *Designer* keep their position. It is never larger than the screen: a size remembered on a larger screen shrinks to fit.
- **Small screens** – in a narrow window (for example 1024 × 768 at 125 % or 150 % scaling) the navigation shows only the symbols, with the names as tooltips; the *Designer* narrows its side panels and *Forms* its tree and properties, and rows of buttons wrap instead of being cut off. The smallest window is 640 × 480.
- **Closing** with unsaved changes asks *Save the changes to “…”?* – *Save*, *Don’t save* or *Cancel*. While a print job, *Save as ZPL …* or a test label is still running, Plakette first asks whether to cancel it.
- **Simple view** – the switch *Simple view* at the bottom left of the navigation shows only what you need to design and print a label; see [Simple view](#simple-view).

### Simple view

For occasional users who just want to make a label and print it. When Plakette starts normally, it asks **How would you like to use Plakette?** with two cards:

- ***Simple*** – design and print a label, just the essentials.
- ***Full*** – all features: databases, forms, library, print log and all properties.

Your current choice is preselected; *Continue* (or a double-click on a card) takes the selected one, closing the window with <kbd>Esc</kbd> or × keeps the current view. The question comes at every start until you tick ***Don’t show again***. On the very first start it is also the welcome. It does not appear with the command line, the MCP server, `--screenshots`, `--demo`, `--form-only`, a form or print station started with a start switch, the read-only or print-only operator mode, a second window, or when a policy fixes the view.

Switch at any time, without restarting, with the switch ***Simple view*** at the bottom left of the navigation or under *Settings › Appearance › View*; *Settings › Start › Ask for the view at start* brings the question back.

The simple view only slims down the interface – labels keep everything and print exactly as before:

| Area | What the simple view shows |
|---|---|
| Navigation | *Start*, *Designer*, *Print*, *Printers*, *Settings*, *About* – without *Forms*, *Library* and *History* (if you are on one of them when you switch, Plakette goes to *Start*) |
| Start | a few large steps: *Set up a printer* (while no real printer is set up – a file printer does not count), *New label* for the current printer (the printer for new labels, otherwise the default printer) with one click and a small choice of formats for this printer – its loaded labels first and preselected when they are known; while only a file printer is set up, a general label in the last size instead; *Other printer or format* opens the full choice with the chosen format. Then *Open*, *Print label from data source* (only with a data source) and the last five labels – without the gallery of printer kinds, templates, ZPL import, capture, library cards, samples and help links |
| Designer | commands *New*, *Open*, *Save*, *Undo*, *Redo*, *Insert*, *Rotate*, *Duplicate*, *Delete*, *Print*, the zoom (cut, copy and paste with the keyboard and the context menu); the tools *Text*, *Barcode* (also QR codes), *Image*, *Rectangle*, *Line*, *Ellipse*, *Symbol*; on the left only the objects; the basic property cards (name, content, position and size, rotation, font, barcode type, stroke and fill). Variables, databases, the live ZPL view, the label check list, conditions, relative positions, print, device and production settings are hidden. |
| Print | printer, quantity, the labels of the file (when there are several), preview, inputs and *Print* – without copies, quantity modes, job settings, *Save as PDF/ZPL* and loading or saving values. Switching to the simple view resets these hidden job options to their defaults. |

If an open label uses features of the full view (variables, databases, forms, conditions, other kinds of objects), the Designer says so in a small bar above the label: *This label uses features of the full view* · *Show full view*.

## Keyboard shortcuts

On macOS the command key <kbd>⌘</kbd> takes the place of <kbd>Ctrl</kbd> for every shortcut (as in text fields, where copy, paste and undo follow the system), menus show <kbd>⌘</kbd> too. Only switching tabs uses <kbd>⌃ Control</kbd>+<kbd>Tab</kbd> on macOS as well, because <kbd>⌘</kbd>+<kbd>Tab</kbd> belongs to the system. Function keys may need <kbd>fn</kbd> on a Mac keyboard.

| Windows, Linux | macOS | Where | Does |
|---|---|---|---|
| <kbd>Ctrl</kbd>+<kbd>N</kbd> | <kbd>⌘</kbd>+<kbd>N</kbd> | everywhere | New label in the current tab (asks first if there are unsaved changes), then the *Designer* |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>N</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>N</kbd> | everywhere | New label in a new tab (the current tab stays open) |
| <kbd>Ctrl</kbd>+<kbd>L</kbd> | <kbd>⌘</kbd>+<kbd>L</kbd> | everywhere | New label with the wizard (printer, page size, label catalog, layout, dimensions, style); *Cancel* or <kbd>Esc</kbd> in the wizard leaves the open label as it was |
| <kbd>Ctrl</kbd>+<kbd>O</kbd> | <kbd>⌘</kbd>+<kbd>O</kbd> | everywhere | Open a `.plakette` file (*Plakette – open JSON format* in the dialog) in the current tab, then the *Designer* |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>O</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>O</kbd> | everywhere | Open a file in a new tab (a file that is already open switches to its tab) |
| <kbd>Ctrl</kbd>+<kbd>S</kbd> | <kbd>⌘</kbd>+<kbd>S</kbd> | everywhere | Save (a new label asks for the file name) |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>S</kbd> | everywhere | Save as – as `.plakette` (open JSON format) or as an export: ZPL template with fields, print data, PDF, SVG, PNG (see [Save as](#save-as)) |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | <kbd>⌘</kbd>+<kbd>P</kbd> | everywhere | Go to the page *Print* |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> | <kbd>⌘</kbd>+<kbd>K</kbd> | *Designer* | Command palette: type part of a command name, <kbd>Enter</kbd> runs it |
| <kbd>Ctrl</kbd>+<kbd>W</kbd>, <kbd>Ctrl</kbd>+<kbd>F4</kbd> | <kbd>⌘</kbd>+<kbd>W</kbd>, <kbd>⌘</kbd>+<kbd>F4</kbd> | everywhere | Close the current tab (asks first if there are unsaved changes) |
| <kbd>Ctrl</kbd>+<kbd>Tab</kbd>, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Tab</kbd> | <kbd>⌃ Control</kbd>+<kbd>Tab</kbd>, <kbd>⌃ Control</kbd>+<kbd>⇧</kbd>+<kbd>Tab</kbd> | everywhere | Next or previous tab |
| <kbd>F1</kbd> | <kbd>F1</kbd> | everywhere | Help for the current page or area |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F12</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>F12</kbd> | everywhere | Developer console for the open label (see [Operator modes and protection](#operator-modes-and-protection)) |
| <kbd>Ctrl</kbd>+<kbd>,</kbd> | <kbd>⌘</kbd>+<kbd>,</kbd> | everywhere | Go to the page *Settings* |
| <kbd>Ctrl</kbd>+<kbd>F</kbd> | <kbd>⌘</kbd>+<kbd>F</kbd> | *Settings*, *Library*, help | Go to the search field of the page (pages without a search field ignore it); <kbd>Esc</kbd> in the field clears the search |
| <kbd>Ctrl</kbd>+<kbd>Z</kbd> | <kbd>⌘</kbd>+<kbd>Z</kbd> | *Designer* | Undo |
| <kbd>Ctrl</kbd>+<kbd>Y</kbd>, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Z</kbd> | <kbd>⌘</kbd>+<kbd>Y</kbd>, <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>Z</kbd> | *Designer* | Redo |
| <kbd>Ctrl</kbd>+<kbd>C</kbd>, <kbd>Ctrl</kbd>+<kbd>X</kbd>, <kbd>Ctrl</kbd>+<kbd>V</kbd> | <kbd>⌘</kbd>+<kbd>C</kbd>, <kbd>⌘</kbd>+<kbd>X</kbd>, <kbd>⌘</kbd>+<kbd>V</kbd> | work surface | Copy, cut, paste (paste at the mouse position when the mouse is over the surface) |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd>, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>V</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>C</kbd>, <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>V</kbd> | work surface | Copy the format of the selected object, apply it to the selection |
| <kbd>Ctrl</kbd>+<kbd>A</kbd> | <kbd>⌘</kbd>+<kbd>A</kbd> | work surface | Select all objects (not those on hidden or locked layers) |
| <kbd>Ctrl</kbd>+<kbd>D</kbd> | <kbd>⌘</kbd>+<kbd>D</kbd> | work surface | Duplicate the selection |
| <kbd>Ctrl</kbd>+<kbd>G</kbd>, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>G</kbd> | <kbd>⌘</kbd>+<kbd>G</kbd>, <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>G</kbd> | work surface | Group, ungroup |
| <kbd>Page Up</kbd>, <kbd>Page Down</kbd> | <kbd>fn</kbd>+<kbd>↑</kbd>, <kbd>fn</kbd>+<kbd>↓</kbd> | work surface | Bring forward, send backward (within the layer or group) |
| <kbd>Ctrl</kbd>+<kbd>Page Up</kbd>, <kbd>Ctrl</kbd>+<kbd>Page Down</kbd> | <kbd>⌘</kbd>+<kbd>fn</kbd>+<kbd>↑</kbd>, <kbd>⌘</kbd>+<kbd>fn</kbd>+<kbd>↓</kbd> | work surface | Bring to front, send to back |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | <kbd>⌘</kbd>+<kbd>R</kbd> | work surface | Rotate the selection by 90° clockwise |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>L</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>L</kbd> | work surface | Lock or unlock the selection |
| <kbd>Delete</kbd>, <kbd>Backspace</kbd> | <kbd>⌫</kbd>, <kbd>⌦</kbd> | work surface | Delete the selection (<kbd>Delete</kbd> also in the object tree) |
| <kbd>Esc</kbd> | <kbd>⎋ Esc</kbd> | work surface | Cancel a tool or the format painter, leave a group, end text editing, clear the selection |
| arrow keys | arrow keys | work surface | Move the selection by one grid step |
| <kbd>Ctrl</kbd>+arrow keys | <kbd>⌘</kbd>+arrow keys | work surface | Move the selection by 0.1 mm |
| <kbd>Shift</kbd>+arrow keys | <kbd>⇧</kbd>+arrow keys | work surface | Resize the selection (right and bottom edge) by one grid step |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+arrow keys | <kbd>⌘</kbd>+<kbd>⇧</kbd>+arrow keys | work surface | Resize by 0.1 mm |
| <kbd>Tab</kbd>, <kbd>Shift</kbd>+<kbd>Tab</kbd> | <kbd>Tab</kbd>, <kbd>⇧</kbd>+<kbd>Tab</kbd> | work surface | Select the next or previous object |
| <kbd>F6</kbd>, <kbd>Shift</kbd>+<kbd>F6</kbd> | <kbd>F6</kbd>, <kbd>⇧</kbd>+<kbd>F6</kbd> | *Designer* | Move the focus to the next or previous area: object list, work surface, properties |
| <kbd>Ctrl</kbd>+<kbd>B</kbd>, <kbd>Ctrl</kbd>+<kbd>I</kbd>, <kbd>Ctrl</kbd>+<kbd>U</kbd> | <kbd>⌘</kbd>+<kbd>B</kbd>, <kbd>⌘</kbd>+<kbd>I</kbd>, <kbd>⌘</kbd>+<kbd>U</kbd> | *Designer* | Bold, italic, underline for the selected texts and text fields (on for all, or off if all have it) |
| <kbd>F2</kbd> | <kbd>F2</kbd> | work surface | Edit the text of the selected text object on the label |
| <kbd>F2</kbd> | <kbd>F2</kbd> | object tree | Rename the object or layer |
| <kbd>Enter</kbd> | <kbd>↩</kbd> | work surface | Show the properties of the selection |
| <kbd>F4</kbd> | <kbd>F4</kbd> | work surface | Show or hide the property cards |
| <kbd>Ctrl</kbd>+<kbd>Num +</kbd>, <kbd>Ctrl</kbd>+<kbd>Num −</kbd> | <kbd>⌘</kbd>+<kbd>Num +</kbd>, <kbd>⌘</kbd>+<kbd>Num −</kbd> | work surface | Zoom in or out by 10 % |
| <kbd>Ctrl</kbd>+<kbd>0</kbd> | <kbd>⌘</kbd>+<kbd>0</kbd> | work surface | Fit the whole label |
| <kbd>Ctrl</kbd>+mouse wheel | <kbd>⌘</kbd>+mouse wheel | work surface | Zoom in or out around the mouse position (about 20 % per notch) |
| mouse wheel, <kbd>Shift</kbd>+mouse wheel | mouse wheel, <kbd>⇧</kbd>+mouse wheel | work surface | Scroll vertically, horizontally |
| <kbd>Space</kbd>+drag, middle mouse button | <kbd>Space</kbd>+drag, middle mouse button | work surface | Move the view (pan) |
| <kbd>Shift</kbd>/<kbd>Ctrl</kbd>+click | <kbd>⇧</kbd>/<kbd>⌘</kbd>+click | work surface | Add an object to the selection or remove it |
| <kbd>Alt</kbd>+click | <kbd>⌥</kbd>+click | work surface | Select a member of a group directly |
| double-click | double-click | work surface | Edit the content: text, text field and text on arc directly on the label with the cursor where you click, formatted text in its editor, barcodes and other objects in the properties with the content field; on a group: edit its members; on an empty area: label properties |
| double-click | double-click | object tree | Edit the content of the object as on the work surface; on a group: edit its members; on a layer: its properties |
| <kbd>Ctrl</kbd>+click on a handle | <kbd>⌘</kbd>+click on a handle | work surface | Make this point the anchor point |
| <kbd>Shift</kbd> while dragging | <kbd>⇧</kbd> while dragging | work surface | Move only horizontally or vertically; keep the aspect ratio while resizing; rotate in 15° steps |
| <kbd>Ctrl</kbd>+click on *Align* entries | <kbd>⌘</kbd>+click on *Align* entries | command bar | Align or distribute relative to the label |
| middle click | middle click | tab | Close the tab |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | <kbd>⌘</kbd>+<kbd>R</kbd> | *Forms* | Run the form in its own window |
| <kbd>Ctrl</kbd>+<kbd>F9</kbd> | <kbd>⌘</kbd>+<kbd>F9</kbd> | *Forms* | Run the form with the debugger |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>R</kbd> | <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>R</kbd> | *Forms* | Show the start form |
| <kbd>Ctrl</kbd>+<kbd>D</kbd>, <kbd>Ctrl</kbd>+<kbd>G</kbd>, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>G</kbd> | <kbd>⌘</kbd>+<kbd>D</kbd>, <kbd>⌘</kbd>+<kbd>G</kbd>, <kbd>⌘</kbd>+<kbd>⇧</kbd>+<kbd>G</kbd> | form work surface | Duplicate, group, ungroup |
| <kbd>Ctrl</kbd>+<kbd>C</kbd>, <kbd>Ctrl</kbd>+<kbd>X</kbd>, <kbd>Ctrl</kbd>+<kbd>V</kbd> | <kbd>⌘</kbd>+<kbd>C</kbd>, <kbd>⌘</kbd>+<kbd>X</kbd>, <kbd>⌘</kbd>+<kbd>V</kbd> | form work surface, action editor | Copy, cut, paste objects or actions |
| arrow keys (with <kbd>Shift</kbd>: grid step) | arrow keys (with <kbd>⇧</kbd>: grid step) | form work surface | Move the selection by one pixel |

Inside a text field, <kbd>Ctrl</kbd>+<kbd>Z</kbd> and <kbd>Ctrl</kbd>+<kbd>Y</kbd> belong to the field's own text. Before <kbd>Ctrl</kbd>+<kbd>N</kbd>, <kbd>O</kbd>, <kbd>S</kbd>, <kbd>Shift</kbd>+<kbd>S</kbd> and <kbd>P</kbd>, a value you are still typing in a property field is applied first, so it is saved or printed.

## Start

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/start-dark.png">
  <img alt="Start page: the card “New label” asks “For which printer?”, with “Skip” at the top right; under “My printers” the demo printer with its printer symbol, a small file badge and “Zebra ZPL”; under “All kinds of printers” tiles with their own symbols for industrial label printers, desktop label printers, label roll printers, tape labellers, mobile and receipt printers and office printers, each with manufacturers, a short sentence and the media with its own symbol." src="assets/screenshots/start-light.png" width="900">
</picture>

- ***New label*** asks first ***For which printer?*** (since 0.3):
  - ***My printers*** – the printers you have set up, each with the symbol of its kind, a small badge for its connection (USB/system queue, network, file, serial) and its family. A click binds the new label to that printer.
  - ***All kinds of printers*** – a tile per kind (industrial, desktop, label roll printer, tape labeller, mobile and receipt printer, office printer) with the manufacturers, a short sentence and the media with its symbol (labels on a liner, rolls, laminated tape, sheets). Where a kind has several families (for example *Zebra ZPL*, *cab*, *Honeywell / Datamax* … for industrial printers), choose *Manufacturer and language* in the next step.
  - ***Not sure*** – a general label: width, height and resolution as before.
  - The next step starts with the family: its symbol, manufacturer, languages and resolutions, and its media and connections, each with its symbol. It shows only **matching formats**: for Brother P-touch the tapes 6, 9, 12, 18 and 24 mm plus the *Length*; for Brother QL the continuous rolls (with *Length*) and the die-cut labels of the media table; for label printers the matching entries of the [label catalog](#label-catalog) (the common sizes first, the rest under *More formats from the catalogue*), for office printers the label sheets. *Width* and *Height* stay free. The new label gets the printer language of the family (for example *Brother P-touch raster*), or the binding to the chosen printer, and the size, media and resolution of the format; ***Create label*** opens it in the designer. ***All supported printers …*** opens the [overview](printers.md).
  - ***Skip*** – straight to the fields as before: width (5 to 400 mm), height (5 to 1,000 mm) and *Resolution* (203, 300 or 600 dpi), then ***Create label***. A button under *Common sizes* fills in the size. With the unit set to inches, width and height are entered in inches. ***Choose printer*** goes back.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/new-label-ptouch-dark.png">
  <img alt="New label for Brother P-touch: the family with its symbol, “Brother”, “Brother P-touch raster · 180 dpi” and the symbols with “Laminated tape (TZe)”, “USB/system queue” and “File”; the tape widths 6, 9, 12, 18 and 24 mm as buttons with a small tape strip each, 12 mm chosen; Length 50 mm, “Always prints at 180 dpi”, the summary “New label 50 × 12 mm · Continuous media · Brother P-touch raster” and “Create label”." src="assets/screenshots/new-label-ptouch-light.png" width="900">
</picture>

- ***New label with wizard …*** (also <kbd>Ctrl</kbd>+<kbd>L</kbd>) – the [new-label wizard](#new-label-wizard) with the label catalog.
- ***Open label*** › ***Open …*** – a `.plakette` file or a file of another format an import module can read (built in: ZPL, EPL2, CPCL, TSPL, the print files of DPL, SBPL and cab JScript – see [Print files of other printer languages](#print-files-of-other-printer-languages) –, Brother raster data and images – see [Brother raster data and images](#import-of-raster-data-and-images); *Open with* and dragging onto the window work the same way). Labels of other label programs come over through their print data – see [Moving labels from another program](migration.md). The dialog starts in the default folder (see [Settings](#settings)).
- ***Import printer data*** – opens ZPL (`.zpl`, `.prn`, `.txt`, print-to-file output, stored formats) and printer data of other languages (see below) as a new, untitled label. Choose the *Resolution of the file* first (ZPL does not state it; 203 dpi when you open a ZPL file in another way), then ***Choose file …***. Every format (`^XA` … `^XZ`) becomes a label of its own (tabs in the designer), a stored format (`^DF`) with field numbers (`^FN`) becomes a label with variables `FN1`, `FN2` …, every recall (`^XF`) a label with its values. If something was approximated or not taken, the ***Import report*** lists it with its place in the file (line and command); commands that would change the printer (`^JUS`, network settings, passwords …) are never taken. ***Capture …*** opens the capture assistant: Plakette poses as a network printer (RAW, port 9100, only reachable from this computer unless you allow the network), the old program prints to it, and ***Take over*** opens the received data as a label; with *Forward to the printer* every job also goes unchanged to the real printer. Reachable from the network, forwarding needs *Allowed senders* (IP addresses); jobs of other senders are dropped. Only the last job is kept in a file, until the next one arrives or the window closes ([where](data-and-privacy.md#temporary-files)). Plakette never prints or answers the captured data.
- **Printer data of other languages** – *Open label* › *Open …* (and *Open with*, dragging onto the window, *Convert old templates*, the command line and the AI tool `label_import`) also reads **EPL2** (`.epl`), **CPCL** (`.cpcl`) and **TSPL/TSPL2** (`.tspl`) – including Plakette's own *print to file* output and `.prn`/`.txt` files, which are recognised by their content (a file with `^XA` stays ZPL). Every print command becomes a label: EPL2 `P`, a CPCL label session (`! 0 200 200 …` … `PRINT`), TSPL `PRINT`. Texts in the built-in printer fonts become printer-font texts of the same height and character width (the glyphs differ – noted once per font in the report), barcodes keep their type, module width, ratio and height, lines, boxes, circles, inverted and erased areas become objects, graphics (`GW`, `EG`/`CG`, `BITMAP`) become images dot for dot, and the label size, gap/black mark/continuous media, darkness, speed and quantity are taken from the file. EPL2 variables (`V00`), counters (`C0`) and stored forms (`FS` … `FE`, recalled with `FR` and the values after `?`) become variables and counters with their values; CPCL `COUNT` and TSPL counters (`SET COUNTER @1`, `@1 = "0001"`) become counters. The imported label is bound to its printer language, so printers set to the default ZPL also receive it in that language (noted in the report); to print an old template as ZPL, change *Printer language of the label* under *Print path* in the designer. None of these languages states its resolution: when opening via *Import printer data* the chosen *Resolution of the file* applies (its file filter *Printer data of other languages* lists these files), otherwise 203 dpi with a note in the report. What is not taken (stored graphics and files in the printer, printer settings, programs and expressions) is listed in the import report with line and command – see [Limitations](limitations.md#import-of-epl2-cpcl-and-tspl).
- <a id="import-of-raster-data-and-images"></a>**Brother raster data and images** – *Open …*, *Open with* and dragging onto the window also take Brother QL and Brother P-touch raster data (`.bin`, recognised by the content – for example Plakette's own print to file) and images (`.png`, `.jpg`, `.bmp`, `.gif`, `.tif`, `.webp`, `.pdf`), each as a new, untitled label. **Raster data:** every page becomes a label with **one** black-and-white image in its original size at its place in the print area, with the printer language, the medium (QL) or the tape width (P-touch), the length and the cutting from the file; identical pages one after the other (copies) become one label. Printing that label again gives the same raster lines; texts and barcodes in it cannot be edited any more – it is the printed picture. **Images:** a label of the size of the image – from the resolution the file states (PDF: the page size), otherwise 203 dpi with a note –, every page of a TIFF or PDF a label of its own ([print them all](#all-labels-of-a-file)); an image larger than 400 × 1,000 mm is scaled down. A page that does not fit the labels of your printer asks for the size first, see [PDF pages onto your labels](#pdf-pages-onto-your-labels). To put a picture on an existing label, use *Image* in the designer instead. The ***Import report*** lists what was approximated or not taken (with page and byte for raster data).
- ***Recently used*** – the last ten labels you opened or saved, each with a small preview and its size; a click opens one. A file that no longer exists is removed from the list with a message.
- ***New from a sample*** – the sample labels (*Shipping label 100 × 150 mm*, *Product label 57 × 32 mm* with EAN-13, *Shelf label 100 × 50 mm*, *Serial number 50 × 25 mm* with a counter, *Asset tag 50 × 25 mm*) and [templates for typical jobs](production.md#sample-templates) such as hazardous substances, pallets, shelves, cables, laboratory tubes and rating plates. A sample opens as a new, untitled label; the sample itself stays unchanged.
- ***Learn and get help*** – *Help* (offline), *User guide*, *Knowledge base*, *Technical support*, *Home page* (in the browser; your administrator may replace them) and *Sample files*, which opens the folder with the samples and the sample data `articles.csv`.
- ***Software information*** – the version and, after a version check you switched on, *New version available* with *Download*.
- At the very first start a ***Welcome*** at the top points to the samples and the help; *Got it* hides it.

Creating or opening a label leads to the *Designer*. If the current label has unsaved changes, Plakette asks first. The size you create becomes the size of the next new label, also for <kbd>Ctrl</kbd>+<kbd>N</kbd>.

### PDF pages onto your labels

Parcel labels and delivery labels often come as an A4 or A5 page. When you open such a PDF or picture – ***Import PDF or image***, *Open …*, dragging onto the window, *Open with* – and its first page is larger than the labels loaded in the active printer, or wider than that printer can print, Plakette asks for the ***Label size***. Everything that fits opens without a question, in its own size.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/fit-pdf-dark.png">
  <img alt="Dialog “Label size”: “parcel.pdf is 210 × 297 mm and does not fit the labels of Label printer shipping”; on the left the A4 page with a blue frame around the shipping label at the top left, the rest of the page darkened; on the right “Fit onto a label” chosen, the label “Loaded: 100 × 150 mm”, rotation “Automatic”, “Find content” and “Whole page”, the section in mm, and “Scale: 100 % (original size)”; at the bottom “Import” and “Cancel”." src="assets/screenshots/fit-pdf-light.png" width="720">
</picture>

Usually ***Import*** is enough: the printed part of the page is already framed, and the loaded labels are chosen (without an entry on the printer card, 100 × 150 mm; with a Brother QL, the widest continuous roll). Otherwise:

- **Fit onto a label / Keep the original size** – the original size is what Plakette did before: a label as large as the page.
- **Label** – the loaded labels, the formats that suit the printer, or *Own size*. On continuous media the length follows the content.
- **Rotation** – *Automatic* turns the section by 90° only if it then has to be reduced less.
- **Section** – drag the frame or its handles, or draw a new one next to it; with the keyboard, the arrow keys move the frame by 1 mm, and with <kbd>Shift</kbd> they change its size; or type the four numbers. *Find content* puts the frame around everything printed on the page, *Whole page* around the page. With several pages, *Find content* works on each page separately; your own section applies to all of them, and every page becomes a label of its own ([print them all](#all-labels-of-a-file)).
- **Scale** – the section is never enlarged, and it is reduced only if it does not fit. At 100 % barcodes keep the width of their bars. Below 80 % Plakette warns you: check with a scanner before you print many. If a page also carries terms or folding instructions, frame only the label.

Up to 1 mm more than the label counts as fitting, because a frame around a label is a little larger than the label; what sticks out is cut off. Black and white are separated at a fixed threshold, so that barcodes and small text stay sharp; a photo is dithered (*Image* properties in the designer change both). The label file contains the complete PDF, also the part outside the section – keep that in mind before you pass it on. A picture is really cut.

The command line does the same with [`import … --fit`](command-line.md#fit-a-pdf-onto-a-label), and AI assistants with `label_import`. When an AI assistant opens a file in the running app, nothing asks, and the label gets the size of the page.

### Print files of other printer languages

Print files in **DPL** (`.dpl`), **SBPL** (`.sbpl`) and **cab JScript** (`.jscript`) – also as `.prn` or `.txt`, recognised by their content – open like any other file: ***Open label***, *Open with*, dragging onto the window, `import`, `convert --batch`, *Convert old templates* and the AI tool `label_import`. Every label of the file (DPL `<STX>L` … `E`, SBPL `<ESC>A` … `<ESC>Z`, JScript `J` … `A`) becomes a label bound to that printer language; texts, barcodes, lines, rectangles, circles, images, size, media, quantity, cutter and counters are taken over, the printers' own fonts are replaced by printer font 0 of similar size. DPL and SBPL do not state the resolution: *Open label*, *Open with*, dragging onto the window and *Convert old templates* assume 203 dpi (noted in the report). To choose it, open the file with ***Import printer data*** – its *Resolution of the file* applies to these print files as well (file type *Printer data of other languages* or *All files*) – or use `import --dpi`. cab JScript takes the resolution from the header of its first BMP image; that resolution wins over a chosen one (noted in the report). The ***Import report*** lists what was approximated or not taken, with line (SBPL: command number) and command; nothing in the file is ever executed or sent to a printer. See [limitations](limitations.md#import-of-dpl-sbpl-and-cab-jscript).

## Designer

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/designer-dark.png">
  <img alt="Designer page: the command bar; on the left “Objects” (texts, the ICT Baden image, barcodes, line and rectangle of the demo label) and “Variables” (Code – Prompt, Serial – Counter, Date – Date/time); in the middle the 100 × 50 mm demo label with the ICT Baden logo, headline, short text, counter and date, an EAN-13, a QR code and the footer, the EAN-13 selected; on the right the cards Barcode (name), Position (X 5 mm, Y 25.5 mm, rotation 0°, Locked) and further cards; at the bottom the label check “No findings”." src="assets/screenshots/designer-light.png" width="900">
</picture>

### Tabs, pages and labels

Several files can be open at the same time, each in its own **tab** above the command bar; the name carries `*` while there are unsaved changes. **+** opens a new, empty label in a new tab, the folder button opens a file in a new tab. A click switches tabs, **×**, the middle mouse button or <kbd>Ctrl</kbd>+<kbd>F4</kbd> closes one (with the usual question about unsaved changes), and closing the window asks for every tab with changes. Each tab keeps its own undo history and its guides. *New label* and *Open* in the command bar replace the label in the current tab, as before. The context menu of a tab offers *Reload from file*.

**Recovery:** every 30 seconds Plakette keeps a copy of each tab with unsaved changes in the folder `Wiederherstellung` next to `einstellungen.json`. After a crash or a power cut, the next start opens these labels again, each in its own tab with its file name and marked as unsaved, and says so in the message bar; *Save* writes them into their file. If that file is gone or was changed after the crash, the label opens as *Untitled* and *Save* asks for a name. Labels of another Plakette that is still running are left alone. Closing Plakette normally (after the question about unsaved changes) removes the copies.

The **command palette** (<kbd>Ctrl</kbd>+<kbd>K</kbd>) lists every designer command; typing filters (all words must occur), the arrow keys choose, <kbd>Enter</kbd> runs, <kbd>Esc</kbd> closes.

Below the work surface, the **page bar** switches between the pages of the label – front and back side, header, body and footer – and between several labels of the same file. **+** adds a page (back side, header, footer) or another label, and removes the page or label being edited. Printing uses the front body page of the label chosen on the page *Print*, the back side with double-sided printing and the header and footer with batches or receipts (see [Limitations](limitations.md#model-and-file-format-format-versions-2-and-3)).

### Command bar

From left to right: *New label* – the arrow next to it opens a menu with *New label with wizard …* –, *Open label*, *Save label*, ***Export*** (*Save as …* – see [Save as](#save-as) –, *As PDF document …*, *As PNG image (print raster) …*, *As SVG graphic …*, *Export …* with all options, *Copy as picture* – see [Export and exchange](export.md)); *Undo* and *Redo*, each with a list of the steps (choosing the third entry undoes three steps); *Cut*, *Copy*, *Paste*, *Format painter*; ***Insert*** (*Text*, *Barcode*, *Line*, *Rectangle*, *Ellipse*, *Image …*, *Linked picture …*, *Picture from clipboard*, then *Text field*, *Formatted text*, *Formatted text from clipboard*, *Text on arc*, *Table*, *Polygon*, *Arrow*, *Inverse area*, *Symbol*, *Tracing image …*, *RFID tag*, *NFC tag*); ***Align*** (*Left*, *Centre horizontally*, *Right*, *Top*, *Centre vertically*, *Bottom*, *Distribute horizontally*, *Distribute vertically* and the same *Relative to the label*); *Group*, *Ungroup*, *Bring forward*, *Send backward*, ***Arrange*** (*Bring to front*, *Bring forward*, *Send backward*, *Send to back*, *Lock*/*Unlock*, *Move to layer*); *Rotate by 90°*; *Duplicate*; *Delete*; ***Print*** (goes to the page *Print*). On the right: ***View*** (snapping, grid, object markers, frame selection, print area, pixel view, toolbox labels, *All objects*, *Rotate view*, *Remove all guides*, *Copy the whole label*), *Zoom out*, the zoom field (10 % to 3,000 %, any value can be typed) and *Zoom in*, *Whole label*. The bar always stays one line: in a narrow window the commands that do not fit move into the menu *More commands* (**…**), and ***Print*** always stays visible at the right end of the bar.

- **Insert** puts the new object in the middle of the label, on the grid, with a name such as *Text 3*. *Image …* asks for a picture file of up to 64 MB in any supported format (PNG, JPEG, BMP, GIF, TIFF, WebP, ICO, PCX, PSD, TGA, PNM, JPEG 2000, fax, SVG, PDF, EMF/WMF on Windows) and embeds it in its original size (reduced to 80 % of the label if it is larger); *Linked picture …* links the file instead (relative to the label file when it lies in its folder); *Picture from clipboard* embeds a copied picture. *Tracing image …* asks for a picture file in any supported format and gets the width of the label. A new line, rectangle, ellipse, polygon or arrow takes over the line thickness, styles, colours and corner radius of the last object of the same kind on the label. *Formatted text from clipboard* creates a formatted text object from RTF (e.g. copied from a word processor) or plain text in the clipboard.
- **Align** aligns one object to the label. Several objects are aligned to the outermost edge of all of them; *centre* uses the centre of the object selected first. <kbd>Ctrl</kbd>+click on an entry (or *Relative to the label*) always aligns to the label.
- **Distribute** spaces at least three objects evenly between the outermost ones; relative to the label, the gaps to the label edges are equal too (from one object on).
- **Rotate** turns the selection by 90° clockwise around its centre (also objects with a free angle).
- **Duplicate** places the copy one grid step (at least 1 mm) to the right and down.
- **Locked** objects stay where they are when you move, align, rotate or resize.
- **Format painter**: select an object, press the brush, then click the objects that should get its style (font, line, fill, inverted …, but not position, size or content); <kbd>Esc</kbd> ends. The style stays available in other tabs.

### Save as

***Save as …*** (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd>, the menu ***Export*** of the command bar, the command palette) offers these file types; the first one is preselected:

| File type in the dialog | What is written |
|---|---|
| *Plakette – open JSON format (\*.plakette)* | The label file – everything: labels, variables, data sources, forms, settings. This is the only type that **saves** the label: the tab gets the new name and is no longer marked as changed. The format is open and documented: [File format](file-format.md) with its JSON schema. |
| *ZPL template with fields (\*.zpl)* | The label as a stored ZPL format (`^DF` … `^XZ`) with a field (`^FN`) for every object that shows data – the way ERP systems recall templates with `^XF` and send the values for `^FN`. The comments at the top name the variable of every field and show a recall. Offered only for labels in ZPL. See [Export › ZPL template with fields](export.md#zpl-template-with-fields). |
| *Print data ZPL (\*.zpl)* – or EPL2, CPCL, TSPL … | The print data in the printer language of the label with the values of the preview, the same bytes as *Save as ZPL …* on the page *Print* or `convert` for one label. Not offered for labels printed as raster through the driver. |
| *PDF document (\*.pdf)*, *SVG graphic (\*.svg)*, *PNG image (\*.png)* | The label with the values of the preview and the default options – the same as the quick exports in *Export* (see [Export and exchange](export.md)). |

Every type except `.plakette` is an **export**: the open label keeps its file name, its tab title and its *changed* mark, and the message bar says what the written file does not contain (for example *The file is a picture of the label with the preview values – without variables, data sources and settings.*) and that the label itself is not saved – to keep working on it, save it as `.plakette`. The type follows the extension you type when it is clear (`.pdf`, `.svg`, `.png`, `.plakette`); for `.zpl` the chosen type decides between template and print data. A file name without an extension gets the one of the chosen type, and nothing but a label is ever written into a `.plakette` file. *Save label* (<kbd>Ctrl</kbd>+<kbd>S</kbd>) always saves as `.plakette`; for a new label it asks for the name with the `.plakette` type only.

Before a ZPL template is written, Plakette lists what does not become a plain field and asks whether to save anyway: objects whose content mixes text and values (the field takes the whole text), fields that expect the data in the form Plakette writes for the printer (for example the code sets of a Code 128 or the digits of an EAN-13 without the check digit), objects with data that are sent as a graphic (they keep the value of the preview), values the printer does not calculate (counters, date and time, functions, database fields – the sending system supplies them), further labels of the file (only the one shown is in the template) and forms.

### Toolbox

The strip on the left of the work surface holds every object type: *Text*, *Text field*, *Rich text*, *Text on arc*, *Barcode*, *Image*, *Rectangle*, *Line*, *Ellipse*, *Inverse area*, *Polygon*, *Symbol*, *Table*, *Tracing image*, *RFID tag*, *NFC tag*. Click a tool and then click on the label (the object is placed there) or drag a frame (the object gets that size); drag a tool onto the label; or press <kbd>Enter</kbd> on a focused tool to insert it in the middle. <kbd>Esc</kbd> cancels a chosen tool. The small arrow next to *Text*, *Text field* and *Barcode* is the **quick data source**: pick an existing variable or create a new prompt, counter, current date or current time – the object is inserted with that placeholder as its content. A barcode drawn as a frame takes its module width from the width and its bar height from the height minus the human-readable line. Drag a variable or function from the data source list onto the label: dropped on a text or barcode it becomes its content, elsewhere it creates a text object. The context menu of the toolbox switches the labels under the symbols on and off. Object types the preview cannot draw yet are inserted and saved, and shown as *not shown in this version yet*. *Symbol* (from the toolbox, *Insert*, the command palette or the context menu) opens the **symbol library** with search, categories, size and appearance – see [Symbols](symbols.md#symbol-library-in-the-designer).

### Objects, layers and variables

On the left, ***Objects*** is a tree: **layer › group › object**, the topmost first – the order in the tree is the order in the printout (ZPL), read from the bottom. Without own layers there is only the standard layer and no layer rows. Every row has an **eye** (visible; a hidden object is neither shown nor printed), a **printer** (printable; for a layer: printed – off means *design only*) and a **lock** (locked; objects on a locked layer cannot be selected). The arrows open and close groups and layers. A click selects (in both directions with the surface), a double-click edits the content of the object as on the work surface, <kbd>F2</kbd> or *Rename* in the context menu renames an object or a layer, dragging a row onto another moves the object above it, into a group or onto a layer – the position on the label stays.

The layer button above the tree adds a **layer**. The context menu of a layer offers *New layer*, *Copy*, *Paste*, *Duplicate*, *Rename*, *Hide other layers*, *Show all layers*, *Lock other layers*, *Unlock all layers*, *Move up*, *Move down*, *Merge down*, *Merge visible unlocked layers*, *Delete layer* and *Properties*; deleting a layer moves its objects to the layer below. A selected layer shows its card: name, colour, *Visible in the designer*, *Locked*, *Design only (never printed or exported)* and a **print condition** (*Print only if …* a value compared with another, both may contain placeholders).

***Variables*** lists the variables of the label; **+** adds a prompt, a counter or a date/time, the bin deletes the selected one. See [Variables and placeholders](#variables-and-placeholders).

### Work surface

The label sits white on a dark background, with rulers in mm or inches and the grid as dots (if *Show grid* is on). It shows the label **as it is printed**: drawn at the label's resolution, one pixel per printer dot, and converted to black and white with the same threshold as the print. Labels larger than 16 million dots are shown scaled down in grey. Several labels across, margins and sheets of paper are drawn around the label (other labels grey, a sheet yellow, the margins as a black dashed line); a red line marks the print area – what lies right of or below it is cut off by the origin offset.

- **Select** with a click; <kbd>Shift</kbd>- or <kbd>Ctrl</kbd>-click adds or removes; dragging on an empty area (from 5 points on) draws a frame that selects every object lying completely inside it (with *View › Frame selects touched objects too*, also those it touches). A click on a group selects the group; double-click it to select its members, <kbd>Esc</kbd> leaves it; <kbd>Alt</kbd>+click selects a member directly. Unfilled rectangles and ellipses are hit only on their outline.
- **Move** by dragging (<kbd>Shift</kbd>: only horizontally or vertically) or with the arrow keys. With *View › Alignment and grid › Snap to objects* (the default) edges and centres snap to other objects, to the label and to guides, shown as magenta lines; otherwise to the grid, or not at all.
- **Resize** with the 8 handles at the corners and edge centres (lines: their two end points; polygons: the points are stretched; text: the box width). <kbd>Shift</kbd> or *Keep aspect ratio* keeps the ratio. A barcode changes its module width in whole dots (width; 2D codes in both directions) and its bar height; text without a box gets its size from the content. A group scales all its members. An object with a free angle has its handles on its rotated frame and is resized along its own axes.
- **Rotate freely** with the round handle above the object (around its centre; it snaps at 0, 90, 180 and 270°, <kbd>Shift</kbd> gives 15° steps), or type the *Rotation angle* in the property card (around the anchor point). An object with a free angle is drawn by the preview and printed as a graphic.
- **Tracing images** lie semi-transparent over the label so that you can redraw an old label on top of them; they are never printed or exported. **RFID and NFC tags** are invisible on the label; the designer shows them as a dashed marker labelled *RFID* or *NFC* that you can select and move.
- **Anchor point**: the diamond marks the point that stays put when the content grows. <kbd>Ctrl</kbd>+click on a handle (or the centre) makes it the anchor point without moving the object.
- **Guides**: drag from a ruler onto the label; drag a guide back onto the ruler to remove it. The guides of a saved label are kept and come back when it is opened again (*Settings › Designer › Guides* forgets them).
- **Text on the label**: a double-click opens an editor over the text with the cursor where you clicked, <kbd>F2</kbd> opens it with the whole text selected; <kbd>Enter</kbd> applies, <kbd>Shift</kbd>+<kbd>Enter</kbd> starts a new line, <kbd>Esc</kbd> ends.
- **Clipboard**: copied objects keep their layers and embedded images and can be pasted into other labels, tabs and Plakette windows; text from other programs becomes a text object, a picture an embedded image object, HTML plain text.
- **Errors** – invalid barcode content, a missing image, an object left of or above the label (or more than 32,000 dots away), a property that is not shown yet – are drawn as a red overlay with a red mark at the corner and explained in the property card and in the tooltip.
- **Hover**: a translucent outline in the object's shape and a tooltip with the object name and its data source. Markers at the bottom right show *locked*, *data source*, *counter* and – if switched on in *View › Object markers* – printer element (*P*) or graphic (*G*). The name is shown above the object under the mouse and above the selected objects; *View › Object markers › Names of all objects* shows it on every object.
- **View**: zoom from 10 % to 3,000 % (any value, the wheel with <kbd>Ctrl</kbd> zooms around the mouse), *Whole label* and *All objects* round down to 10 % steps, the view can be rotated in 90° steps (rulers follow; the printout does not change), <kbd>Space</kbd>+drag pans.
- **Context menu** (right-click): on objects *Properties*, *Cut*, *Copy*, *Paste*, *Duplicate*, *Delete*, *Arrange*, *Lock*, *Align*, *Group*/*Ungroup*, *Move to layer*, *Rotate by 90°*, *Rename*, *Edit text*, *Copy format*/*Apply format*; on an empty area *Paste* (at that point), *Insert*, *Select all*, *Alignment and grid*, *Object markers*, *Zoom* and *New layer*.

**The medium around the label** (since 0.3) follows the printer language of the label or of the printer it is bound to (otherwise the active printer) – it is only a view and never changes the label or the printout:

- **Brother P-touch**: the label lies on a tape strip across the surface (the label height is the tape width); the non-printable edges of the tape and the 2 mm at the start and end are hatched grey, dashed lines mark the cuts.
- **Brother QL**: a continuous roll running from top to bottom with the cuts, or die-cut labels on their backing; the non-printable margins of the media table are hatched.
- **Label printers**: the label with rounded corners on its liner with the neighbouring labels above and below (a black mark in the gap for black-mark media); continuous media as a strip with cut lines. A label wider than the print width of the printer's family is hatched beyond it.
- Sheets and several labels across keep the paper view described above.

The **chip** in the strip above the surface shows the symbol and family of the printer, the tape or medium with the symbol of its media and the size (for example *Brother P-touch · 12 mm tape · 75 mm long*). A click opens its panel: for P-touch the *Tape width* (6–24 mm), the *Length* and the *Tape colour (view only)* – white, yellow, red, blue, green or clear; printing is always black on the tape that is loaded –, for Brother QL the continuous rolls and die-cut labels and the length (12.7 to 1000 mm, as the media table allows), for continuous media the length, and always *Printer and label setup …*. Changing the tape, medium or length is one step that *Undo* takes back; when the label then no longer matches its label stock, the binding to the stock is released (instead of a check warning that would undo the change).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/designer-ptouch-dark.png">
  <img alt="Designer with a cable label on 12 mm tape: the label “Patch panel A · Port 12” lies on a yellow tape strip that runs across the dark surface and fades out at the ends, the non-printable edges are hatched, dashed cut lines at the start and end; at the top left the chip “Brother P-touch · 12 mm tape · 75 mm long”." src="assets/screenshots/designer-ptouch-light.png" width="900">
</picture>

The status line below the surface shows size, resolution, the number of objects and variables, the mouse position with the grid size and a zoom slider; the hint line below it explains what the mouse and keys do in the current situation.

### Property cards

On the right, the properties of the selection. Changes apply as you type; invalid values are rejected with a message under the field.

| Selection | Cards |
|---|---|
| **nothing** | *Label*: width, height, *Resolution*, *Media* (die-cut labels with gap, continuous media, die-cut labels with black mark). *Printing*: *Darkness* (0–30) and *Print speed* (1–14 in/s) – empty means the printer's own setting –, *Print rotated by 180°*, *Offset right* and *Offset down* (0–50 mm). *Document*: a free *Description*. *Background*: *Use a background*, the material colour (designer only), the picture (load, link, embed, save, remove), its position (centred, fit, stretched, tiled), rotation, *Print background picture*, page and the same picture style as an image. |
| **any object** | *Name*; *Position* – *X (left)*, *Y (top)* of the anchor point (for a relative position the computed position), *Rotation angle* with a slider, *Anchor point*, *Keep aspect ratio*, *Locked*, *Visible*, *Printable* and the *Layer*; *Relative position* – per axis absolute, to the edge of the label (in a group: its frame) or to another object, with edge and distance; *Appearance* – *Print inverted (white on black)*. |
| **Group** | *Width* and *Height* of the frame (scales the members), *Edit members*, *Ungroup*. |
| **Text** | *Content* with *Insert placeholder*; *Font* – the font list (printer fonts with a printer symbol first, then every system font; *Show printer fonts only*), *Character height* (mm) and *Size (pt)* with the buttons − and + (steps 4 … 283 pt), *Character width* (mm, empty = as height) and *Font scaling (%)* with *Reset scaling*, information on the printer font (matrix, heights, whether the text goes as a graphic), *Load font into printer …* and *Use for new texts*; *Style* – *Bold*, *Italic*, *Underline*, *Strikethrough*, *Alignment* (left, centred, right, justified), *Character spacing*, *Line spacing*; *Text box* – *Wrap text in a box*, *Box width*, *Maximum lines* (1–99), *Auto-fit* (none, font size down to the *Smallest size*, font width down to the *Narrowest width*); *Effects* – *Mirror*, *Right to left*, *Stacked text*; *Content mask* – *Mask* and *Mask character*. |
| **Barcode** | *Content* with *Insert placeholder*; *Barcode settings* – *Type* (all encoded types), *Narrow bar width* or *Module size* (1–10 dots) with the size in mm and mil at the label's resolution, *Ratio wide : narrow* (2.0–3.0) with the actual ratio on the dot grid, *Bar height*, *Row height* (PDF417), and whether the printer gets its barcode command or a graphic (with the reason). The further cards depend on the type: *Human-readable line* (below, above, none, floating below or above – floating text is not part of the object's size; alignment; own font with size, bold, italic and scaling with the barcode; start/stop characters of Code 39; EAN quiet zone markers), *Check digit* (include, calculate or verify, method such as Modulo 10/11/43/16, show in the human-readable line), *Details* (quiet zones, space correction, inter-character gap, descender bars, Code 128 mode with manual control sequences, add-on length, UPC-E number system, mirroring), *Bearer bar* (top and bottom or frame, thickness), *2D details* (QR/Micro QR error correction, version and encoding; Data Matrix shape and size including rectangular and DMRE; PDF417 security level, columns, rows, truncated; MicroPDF417 size; Aztec format, layers and error correction; MaxiCode mode; code page and tilde sequences), *GS1 DataBar* (variant, segments per row), *GS1 assistant*, *Structured content* and *Content rules* (mask, allowed characters, lengths). |
| **Line** | *Size* – *Length*, *Line thickness*, *Angle*, *Start X/Y*, *End X/Y*; *Stroke* – *Line style* (solid, dashed, dotted, dash-dot, dash-dot-dot, clear = white), *Colour*. |
| **Rectangle** | *Width*, *Height*, *Line thickness*, *Corner radius* (in steps of 1/8 of half the shorter side, like the printer); *Outline and fill* – *Outline style* (none or a line style), *Outline colour*, *Fill style* (none, solid, clear = opaque white, grey 25/50/75 %, six hatches), *Fill colour*. |
| **Ellipse** | *Width*, *Height*, *Line thickness*; *Outline and fill* as for the rectangle. |
| **Inverse area** | *Width*, *Height*. It turns black into white and white into black for everything beneath it. |
| **Polygon, arrow** | *Closed (fillable)*, *Points* (one “x; y” per line, measured from the top left corner of the object), *Line thickness*; closed: *Outline and fill*; open: *Arrow heads* at the start and end (none, filled, open), *Arrow head length*, *Outline style* and *Colour*. |
| **Text field** | *Content* with *Insert placeholder*; *Font*, styles, spacing and effects as for text; *Frame* – *Width*, *Height*; *Text fit* – *Automatic fit* (none, adjust font size, adjust font width, fit height to content), *Smallest font* / *Largest font* or *Smallest width* / *Largest width* (%), *Size group*, *Ignore excess text*; *Boundaries* – a preview and the *Left border* and *Right border* (straight, bevelled at top or bottom, cut out at top, bottom or in the middle) with the size of the cut-out. |
| **Formatted text** | *Content* – *Edit …* opens the editor (below), *Paste RTF* replaces the content with the clipboard; *Frame* – *Width*, *Height*, *Automatic fit* (none, adjust font size, fit height to content), *Smallest font*, *Ignore excess text*, *Text colour* (for pieces without their own colour). |
| **Text on arc** | *Content*; *Font* as for the text field; *Arc* – *Width*, *Height* of the ellipse, *Start angle* (0° = top, clockwise), *Character angle*, *Character spacing*, *Clockwise*. The alignment puts the start, middle or end of the text at the start angle. |
| **Symbol** | ***Choose symbol …*** (the symbol library with search and preview; position, size and colour stay), *Library* (warning and safety, GHS hazard pictograms, electrical and IT, arrows, packaging, marks, recycling, tools, building and rooms, communication), *Symbol*, *Width*, *Height*, *Colour*. The symbol is fitted proportionally and centred. A symbol inserted *white on black area* is a group of a filled rectangle and the inverted symbol. The symbols are listed in [Symbols](symbols.md). |
| **Table** | *Columns*, *Rows*, *Column widths* and *Row heights* (separated by “;”); *Borders* – *Line thickness* (0 = none), *Cell padding*, *Line style*, *Lines between the cells*, *Colour*; *Cell* – choose *Row* and *Column*, then its *Content* (empty, text or barcode) with its own fields, and how many columns and rows it *spans*. |
| **Tracing image** | *Load image …* (embedded), *Link picture file …* (the file stays outside the label, any supported picture format), *Width*, *Height*, *Opacity* (1–100 %). |
| **RFID tag, NFC tag** | RFID: *Write to the tag*, *Tag type*, *Memory bank* and *Data* of the first field; NFC: *NDEF data (hex)*, *Tag type*, *Lock the tag*. Placeholders such as `{Epc}` are allowed. |
| **Image** | *Size*: width, height, *Keep aspect ratio*, *Fit* (stretch to the designed size, keep original size, resize proportionally, fill proportionally, tile), *Crop to the frame*, the original size and *Revert to original picture size*. *Clip contours*: corners “x; y” per line relative to the frame (an empty line starts the next contour), *Frame as contour*, *Remove contours* – only what lies inside is shown and printed. *Image source*: *Embedded in the label* (*Load image …*, *Paste from clipboard*, *Save embedded picture to file …*, *Edit picture …*, *Remove embedded picture*), *Linked file* (path, *Choose file …*, *Embed picture in the label*) or *From a data source* (a placeholder such as `{Image}` whose value is a file path or the picture as Base64); *Page* for TIFF and PDF. *Picture style*: *Dithering* (error diffusion, threshold, ordered, automatic), *Threshold* (0–255), *Mirror horizontally/vertically*, *Force picture colour* with its colour, *Send to the printer* (with every label or stored once in the printer). |
| **several objects** | the number of selected objects and the **shared properties**: *X*, *Y*, *Rotation angle* (empty when the values differ; a value applies to all), *Locked*, *Visible*, *Printable*, *Print inverted*; for texts also font and character height, for areas width and height. |
| **a layer** | see [Objects, layers and variables](#objects-layers-and-variables). |

The **printer fonts** are built into the printer: the scalable font 0 (the preview approximates it, so widths can differ slightly on paper) and the bitmap fonts A–H (exact positions and line breaks from the ZPL reference, shapes approximated), or a TrueType font loaded into the printer (*Load font into printer …*: choose the file, the name in the printer such as `E:ARIAL.TTF`, `~DY` or `~DU` and the printer; Plakette keeps a copy for the preview). A printer-font text that the printer cannot print as text – bold, italic, underlined, mirrored, right to left, stacked, or with characters the font does not have – is sent as a graphic of the preview instead. The **graphic font** can be any installed font: Plakette draws the text itself and sends it as a graphic, exactly as in the preview. Details in [ZPL output](zpl-output.md) and [Limitations › Text and fonts](limitations.md#text-and-fonts).

### Printing settings of the label

Without a selection the property cards also show the printing settings of the label: *Print mode and correction*, *Cutter* (when to cut, condition, always after the last label), *Page layout* (labels across and down, gaps, margins, fill order, first label, corner radii, roll or sheet with paper format), *Variable length (receipt)*, *Own printer commands* before and after the label, *Print job* (identical labels as copies, combining and compressing graphics, variable content only in printer elements, reverse order, pause, job name, double-sided, batches with header and footer), *Store in printer* (recall instead of sending, memory, name) and *Printer* (bound printer, always the default printer, ignore stored printer settings, alternative printer). An object shows *Printing optimization* (printer element if supported, always printer element, always graphic) and its own ZPL; texts and barcodes can read their content from an RFID tag (*Read & Print*), RFID tags have the card *RFID when printing* (data type, start block, EPC header, locks, passwords, power, antenna, position, retries, VOID length, error handling). A variable can send own ZPL before and after each field that uses it.
### Batch printing

With nothing selected, the card ***Batch printing*** turns on a header and a footer label per batch (the pages *Header* and *Footer* of the label): a batch is the whole job, a fixed number of labels, as many labels as a variable says or a new batch when a variable changes; with an optional condition and a printer action after each batch (pause or feed a blank label). The card *Job files* creates input variables from a job file (Oracle WMS XML, CSV, JSON …). See [Production and automation › Batch printing](production.md#batch-printing-with-header-and-footer-labels).

### Barcodes

- **Types:** Plakette encodes the 0.1 types and Code 128-A/B/C, Code 32, Code 39 Full ASCII and Tri-Optic, DUN-14, EAN-14, UPC Case Code, ITF-14, ITF-16, SSCC, SSCC-18, Bookland, EAN-13/EAN-8/UPC-A/UPC-E with 2- or 5-digit add-on, UPC-E1, MSI, Plessey, Pharmacode, POSTNET, PLANET, RM4SCC, KIX, GS1 DataBar (omnidirectional, truncated, stacked, stacked omnidirectional, limited, expanded, expanded stacked), GS1 QR, Micro QR, MicroPDF417, MaxiCode (modes 2–6) and GS1 Digital Link as QR code or Data Matrix. What is not encoded yet is listed in [Limitations › Barcodes](limitations.md#barcodes).
- **Add-on:** write it after the main digits, separated by a space or `+` (`5901234123457 12`) or directly behind them (`590123412345712`).
- **GS1:** GS1-128, GS1 DataMatrix, GS1 QR, GS1 DataBar Expanded and GS1 Digital Link take application identifiers in brackets, e.g. `(01)09521234543213(10){Lot}`. The *GS1 assistant* card lists them one per row: choose the identifier from the catalogue, type a fixed value or pick a *Data source*; fixed values are checked for length, check digit, date and character set 82. For GS1 Digital Link the bracket notation is converted to a URI (`https://id.gs1.org/01/…/10/…?17=…`); a URI can also be entered directly and is checked.
- **Structured content:** the card *Structured content* creates a function – *HIBC*, *ANSI MH10.8.2*, *Transfer data syntax (ISO/IEC 15434)*, *MaxiCode* or *GS1* – and puts `{Name}` into the content; its fields are then edited in the barcode's cards with a preview of the result (control characters shown as ␞ ␝ ␄).
- **Content rules:** a mask replaces each mask character (default `*`) in order by the next character of the content and keeps everything else (`AD951` with `**C - **/*/` → `ADC - 95/1/`); allowed characters and lengths are checked before.
- **Code 128 manual mode:** `>9`, `>:`, `>;` start code set A, B, C; `>5`, `>6`, `>7` switch to C, B, A; `>8` is FNC1, `>3` FNC2, `>2` FNC3, `>4` Shift; `>0` is the character `>`, `><` is `^`, `>=` is `~`, `>1` is DEL. In code sets A and C every character is written as a pair of digits – in A its symbol value (`33` = `A`, `73` = tab), also the one character after Shift – and in B as itself. These are the same sequences as ZPL `^BC` in mode N (until 0.2, Plakette took letters in code set A and `><` as `>`).
- **Function characters** `<FNC1>` … `<FNC4>` work in every Code 128 mode (also typed as ¼ ½ ¾ ¿ with Alt+0188 … 0191). `<FNC1>` at the start of a QR code, Data Matrix or Aztec makes it a GS1 symbol (e.g. `<FNC1>0109521234543213` `10ABC<FNC1>21XYZ`); GS1-128 accepts the same unformatted form. Elsewhere in a 2D code `<FNC1>` is a group separator.
- **Tilde sequences** (2D codes, when switched on): `~dNNN` a byte in decimal, `~xHH` a byte in hexadecimal (two of them for a Kanji double byte), `~eNNNNNN` an ECI at the start, `~~` a tilde.

### Formatted text editor

*Edit …* on a formatted text opens its editor. At the top the formatting of the selected text – ***B*** bold, *I* italic, U underline, S strikethrough (the letters follow the UI language), font, size in points and colour – and of the paragraph – alignment and additional line spacing; formatting without a selection applies to what you type next. Below that *Find*, *Replace with*, *Match case*, *Find next*, *Replace* and *Replace all*; *Paste RTF* replaces everything with the clipboard. A line break in the text starts a new paragraph. The preview at the bottom is drawn by the same renderer as the print, with the values of the placeholders. *Apply* writes the text to the object as one undo step, *Cancel* or <kbd>Esc</kbd> discards it.

### Label properties

***Label properties …*** (command bar, double-click on an empty area of the work surface, the context menu of the work surface, or the button in the card *Label stock and layout* that the property column shows when nothing is selected) opens the properties of the label being edited. The list on the left holds the pages:

- **Printer** – the printer the label is bound to (or *No fixed printer*: the printer chosen on the page *Print*), resolution and media (gap, continuous, black mark). Choosing a printer takes over its resolution.
- **Label dimensions** – unit of measurement (millimetres, centimetres, inches, printer dots, screen pixels at 100 %, points of 1/72 in, mil), width and height, margins (on a sheet, the right and bottom margins follow from the paper size minus the layout; they are shown, not typed), rounded corners (at most half the width or height; shown in the designer, not printed), labels across and down with gaps and the processing order (across or down first, starting in any of the four corners). Below, the layout is described per direction: margin + labels + gaps + margin = total.
- **Paper** – labels on a roll (the page follows the label) or a sheet with paper format (41 standard formats such as A4, Letter or C5, or custom), width and height; orientation portrait or landscape, *Rotated* (printed turned by 180°) and a preview of the screen layout and of the label as it leaves the printer. When the label uses the printer's own settings, a note says that the printer defines the rotation.
- **Catalog** – the [label catalog](#label-catalog): choose an entry and *Use this entry*, *Revert to stock dimensions* when the dimensions no longer match (a warning says so), *Detach from catalog*, *Save as my entry*, *Update my entry from the label* and *Manage catalog …*.
- **Style** – the background colour of the label material (designer only); the background picture is in the card *Background*.
- **Info** – name, description, author and comments.
- **Cutter**, **Own printer commands** (ZPL before and after the label) and **Header and footer label per batch** – the same settings as the cards of the property column (see [Printing settings of the label](#printing-settings-of-the-label) and [Batch printing](#batch-printing)).

*OK* applies everything as **one** undo step (*Update label properties*). *Cancel*, <kbd>Esc</kbd> or closing the window with changes asks whether to save them. The unit chosen here belongs to the label (file field `displayUnit`) and is used for every length in the designer, the rulers and the status line; *As in the settings* (card *Label stock and layout*) uses the unit of the settings again.

### New-label wizard

***New label with wizard …*** (command bar: the arrow next to *New label*, page *Start*, <kbd>Ctrl</kbd>+<kbd>L</kbd>) asks about unsaved changes first, then leads through **Printer** (preselected: the printer of the last new label, otherwise the default printer; resolution and media), **Page size** (roll, sheet with paper format and size, *Load the settings from the label catalog* with search and details, or a receipt with variable length on continuous media), **Page layout** (orientation, rotated, preview), **Label dimensions** (as in the properties; a receipt has width and bottom offset), **Style** and a **Summary**. *Back*, *Next* (also <kbd>Enter</kbd>) and *Finish* move through the pages; a wrong value stops *Next* with a message. When the printer changes, a sheet falls back to a roll. <kbd>Esc</kbd> or *Cancel* creates a label with the standard values. *Finish* creates the label and remembers printer, size and resolution for the next new label. The wizard edits the same data as the label properties.

### Label catalog

The label catalog uses an open JSON file format (`"format": "plakette-label-catalog"`, see [File format](file-format.md#label-catalog)) and has three sources:

- **Plakette** – generic entries with our own dimensions: thermal labels on a roll in mm and inches, shipping labels (A6, 4 × 6 in, 100 × 150 mm …), laboratory labels for tubes, vials, slides, cassettes and sample bags (also three across), shelf and warehouse labels, continuous media and receipts, A4 sheets (1 to 65 labels, also with rounded corners) and Letter sheets. The catalog contains no manufacturer data or part numbers.
- **Company catalog** – a catalog file named by the setting or policy `CompanyStockCatalog` (`catalog.company`, e.g. on a share); read-only.
- **My entries** – `etikettenkatalog.json` in the user's data folder (setting `UserStockCatalog`, `catalog.user`); editable.

The list shows source › manufacturer › family › entry; the search finds names, sizes (`100x50`), families, properties, part numbers and descriptions. The details show dimensions, labels across, gaps, media, sheet, corner radius, recommended resolution, family, manufacturer, part number, properties, title, description and author. *Manage catalog …* edits own entries (new, from the label, copy any entry to own entries, delete), imports a catalog file into own entries (same ID: replace) and exports own entries (or, without own entries, the listed ones) – e.g. as a company catalog for other computers. Within a family and manufacturer, names must be unique. A label remembers the ID and the name of its entry (`stockId`, `stockName`), so it names the stock even on a computer without that catalog; the card *Label stock and layout* and the check warn when the dimensions no longer match.

### Label check

***Check*** in the command bar shows the **label check** below the work surface, updated after every change. It lists errors first, then warnings, each with the object it belongs to (a click selects it) and, where possible, ***Fix*** (an undo step; *Fix all* fixes one after another):

| Finding | Fix |
|---|---|
| Text too small for the resolution (fewer than 12 printer dots high, e.g. 1 mm at 203 dpi) | enlarge to the smallest legible size |
| Barcode narrow bar width below 0.25 mm | set the smallest module of at least 0.25 mm |
| Quiet zone extends beyond the label edge | move the barcode inwards |
| Another object lies in the quiet zone; barcodes overlap | – |
| Object partly or entirely outside the print area | move it inside |
| Barcode printed inverted; an inverse area or inverted object over a barcode; barcode on a dark (solid) area | print the barcode normally (inverted only) |
| Colour so light that it prints white | print in black |
| Label dimensions no longer match the chosen catalog entry | revert to the stock dimensions |
| The bound printer has another resolution than the label | set the printer's resolution |
| Content invalid for some records (*Check all records*: every label of the databases, up to 2,000) | – |
| Settings that are not printed yet, errors on objects and data sources, and the rules of the file format | – |

Before printing, the page *Print* runs the same check with the values of the job (all records); if it finds something, a dialog lists the findings with *Fix* (an undo step in the designer), *Print anyway* and *Cancel*. The setting `CheckBeforePrint` switches this off. The command line has the same check: [`check`](command-line.md#check-and-catalog).

### Live ZPL view

***ZPL*** in the command bar shows the ZPL that printing would send for the label (with the values of the preview) next to the work surface, line by line. Selecting an object highlights its lines (for a group, the lines of its children); clicking a line selects its object (a line of the label header selects nothing). Very long lines, such as graphic data, are shortened in the view; *Copy* copies the whole ZPL. Errors on the label are shown instead of the ZPL. Whether the check and the ZPL view are shown is remembered.

### Undo

Every change can be undone, up to 1,000 steps (and 128 MiB). Typing in a field until you leave it, one drag, a series of arrow keys or a command such as *Group* counts as one step; the lists next to *Undo* and *Redo* name every step (*Move Rectangle 1*, *Group 2 elements*, *Paste Text* …). *New label* and *Open* start a new history; every tab keeps its own.

## Forms

The page *Forms* designs and runs forms: operator screens, print stations and own print or store forms of a label. A `.plakette` file is a **solution**: it can hold several labels, several forms and the variables of the solution.

### Solution

The tree on the left lists the labels, the forms (the start form with ★) and the solution variables. The buttons above it add a form (empty, a print form for the selected label, a simple print form, one without *print to file*, a store form, the store form for developers, a print station), add a label or a solution variable, set the selected form as start form, duplicate, delete, import labels and forms from another `.plakette` file and export the selected form. The status line shows a summary (labels, forms, errors, warnings, start form).

Selecting a **label** shows its print form and store form: *(built-in print dialog)* or one of the forms. *Recreate print form* builds a new print form for the label (data, printer with speed and darkness, *print to file*, quantity with copies, sets and skipped labels, preview) with the fixed chain of the print button: open label → set printer → redirect to file if *print to file* is on → print. The page *Print* then offers *Open print form* instead of its own dialog. Selecting a **solution variable** edits its default value and its *actions on change*.

### Designer

The toolbox inserts the 18 form objects: frame, text, picture, button, button group, edit field, memo field, combo box, list box, option group, check box, database table, database navigator, database search, label preview, data initialization, printer settings and print quantity. The work surface shows the form as it runs, with its own grid (*Settings › Forms*); drag to move, drag a handle to resize (*lock position* and *keep aspect ratio* apply), <kbd>Shift</kbd>/<kbd>Ctrl</kbd>+click to select several. Objects with actions carry a ⚡ marker, locked ones a 🔒, and *Show tab order* numbers them.

The tab *Properties* shows the selected object grouped as in the catalogue: its own settings, value (variable binding, default value, allowed characters, length, required, minimum/maximum, input mask), list entries (own values, installed printers, file names of a folder, font names, database values, solution elements; sorted, duplicates, default entry), position and size (fixed, relative to the form or to another object, reference edge and offset, anchor point, grow with the window), appearance (font, size in points, weight, colour, background, right to left, tooltip, tab order) and visibility and behaviour (visible and enabled, also only when a variable equals or differs from a value, reset after print, enforce defaults). A database table also has its columns (field, title, width, alias, visible, variable, alignment). Without a selection the tab shows the form: name, description (shown with <kbd>F1</kbd>), script language (text only), window (title bar, close, resize, position, state, size, title, scroll bars below a minimum size, text rendering), background colour or picture, timer interval and inactivity, distributed printing (job file or TCP/IP), protection (form password, lock password – stored only as a salted hash), serial ports (variable, start and end filter) and the databases of the form.

The tab *Events* lists the events of the selection (form: loaded, closing, timer, inactivity, serial data; objects: click, change, got focus, leave, mouse enter, mouse leave, selection changed) with the number of actions. The action editor below adds actions grouped by area (general, printer, variables, batch printing, connectivity, other, form, file operations, flow control), deletes, moves, indents into the action above and outdents, copies and pastes them (own clipboard format) and enables or disables them. Each action has a name, description, condition (a formula; Python and VBScript conditions are translated, never run), *ignore errors*, an error variable, *run in the background* and its parameters. Actions that print, set printers, store, preview or clear variables are offered only inside *Open label*. The tab *Check* lists the design-time problems of the form (double-click selects the object).

Undo and redo (<kbd>Ctrl</kbd>+<kbd>Z</kbd>, <kbd>Ctrl</kbd>+<kbd>Y</kbd>) cover every change on the page.

### Running a form

*Run form* (<kbd>Ctrl</kbd>+<kbd>R</kbd>) opens the form in its own window, *Run with debugger* (<kbd>Ctrl</kbd>+<kbd>F9</kbd>) adds a list of every event, action, loop round and changed value, *Run here* runs it inside the page. Values typed into the form go into the variables with the same name: a label printed by *Print label* gets its inputs from them. A value is checked against its variable (data type, minimum and maximum, allowed characters, length, required); an error shows as a red frame with the message as tooltip. Actions run one after the other, one event at a time; a timer does not fire while actions run. An error stops the actions and shows “The action could not be executed: name (id)”, unless the action ignores errors.

The action *Run command file* prints a [job file](production.md#job-files) (CSV, JSON, XML, command lines, Oracle WMS XML, SAP AII XML …) like a hotfolder, with templates from its template folder only. *Redirect printing to PDF* uses the built-in PDF exporter, *Store label in printer* the store/recall of printing (`^DF` with numbered fields, optionally with the loaded fonts).

Actions that start programs, write files, use the network, change printers, use serial ports or change databases ask the operator once per action, or run without asking or never – as set in *Settings › Forms* or by a policy. The question names the kind of action, the program and every argument; it holds for exactly these arguments (other values ask again). *Open document or program* passes each word of its arguments as one argument, so an inserted value (scanner, database) stays one argument; for programs that run commands (scripts such as `.cmd`, `.ps1`, `.vbs`, shells, `msiexec` …) it warns, and inserted values in their arguments need the policy *Allow*. Serial ports of a form are opened at its start only as the policy for devices allows. Stored sign-ins of HTTP and web service actions are named `key:computer:port` in *Settings › Secret values* (area *Form sign-ins*), e.g. `erp:erp.example.com:443`, and are sent only over https to exactly this computer and port.

### Only the form

`Plakette.exe --form-only <file.plakette>` (or `--form-only=<id>` for another form than the start form; German `--nur-formular`) shows only the form – an operator sees exactly the screen that was designed, without the main window, the pages or the designer. The window has the form's title and size and the Plakette icon; closing it, also by the action *Quit*, ends Plakette. If the form cannot start (file missing or unreadable, no form, unknown form, or no start form while no form is named – it never picks one by itself), a short message says why and Plakette ends with exit code 3. A form whose event *loaded* ends with the action *Quit* (for example print, then quit) ends Plakette without showing a window. Printers, values (`--printer`, `--value`), policies, the operator mode, the print log and the approval lock apply as in the app; hotfolders and the print API keep running only in the normal Plakette, and messages that would appear in the footer appear as a small message over the form. See [Command line](command-line.md#start-switches).

*Create shortcut …* in the command bar of the page *Forms* creates such a start for the selected form: a shortcut on the desktop (Windows `.lnk`; Linux a `.desktop` file, in the application menu `~/.local/share/applications` when there is no desktop folder) with a name of your choice, which starts Plakette with `--form-only=<id>` and the file (and your settings file, if you use another one). Save the file first – the shortcut opens the saved file at its place, so keep it in a permanent folder: for a file in the temporary folder the dialog warns that the system may delete it. If the file is moved or renamed, create the shortcut again. macOS has no such command.

### Print station

`Plakette.exe --print-station` (or the form *Print station*) shows a simple operator screen: choose the template, scan (<kbd>Enter</kbd> prints), enter the quantity, *Print* (<kbd>F9</kbd>) and *Reprint* (<kbd>F10</kbd>). With *Settings › Forms › Station template folder* (also a policy) it offers only the labels in that folder – a plain folder, not an approval (approve in the library); the scan then goes into the variable `StationScan`. The scan field starts empty, *Print (F9)* and *Reprint (F10)* name their keys, and the status line shows the quantity and the scan of the last print.

## Variables and placeholders

A variable gives a value to the placeholder `{Name}` in the content of a text or a barcode – for example `Order {Order}` or `LS-{Serial}`. *Insert placeholder* inserts one; `{{` and `}}` stand for literal braces. An unknown name or an unclosed brace is an error on the object.

| Type | Value on each label | Properties |
|---|---|---|
| ***Prompt*** | asked when printing (page *Print* or `--var` on the command line) | *Question when printing* (empty = the name), *Default value*, *Input required*, *Maximum length* (1–4,000), *Allowed characters* (any, digits 0–9 only, letters and digits) |
| ***Counter*** | start + step × (label number ÷ labels per value) | *Start value*, *Step* (not 0, may be negative), *Labels per value*, *Digits* (0 = no padding, otherwise leading zeros up to 20 digits), *Ask for the start value when printing* |
| ***Date/time*** | the moment the job starts, shifted by years, months, days, hours, minutes and seconds | *Format* (e.g. `dd.MM.yyyy`, `yyyy-MM-dd`, `HH:mm`, `JJJ` day of the year, `WW` calendar week, `N` weekday, `hh:mm {AM,PM}`), offsets, *Printer clock*, *Time zone* |
| ***Fixed value*** | the value; with placeholders it follows other data sources | *Value* |
| ***Special variable*** | a value Plakette knows: quantity, copies, label number, total printed, printer, default printer, user, computer, label file, revision, date and time parts … | *Value* |
| ***Global variable*** | the current value of a global variable (shared by all labels, kept across restarts); a global counter counts on with every printed label | *Name of the global variable* |

Every variable also has **input rules** (allowed characters – digits, letters, hexadecimal, Code 39, Code 128 A/B/C, Codabar, custom … –, maximum, minimum and fixed length, minimum and maximum value) and **output rules** applied in this order: padding to the maximum length (left, right or both, with a pad character), content mask, prefix and suffix, multi-line output (lines, characters per line, word wrap). *Active* switches a variable off (empty value, not asked), *Value from another data source* takes the value of another variable or function, *Remember the last value* keeps the last input or the next counter value for the next job (file `Name.dvv` next to the saved label).

**Prompts** have a data type (text, date, time, floating point, currency, whole number) with input and output format (dates: same notation as above, `.` = today; numbers: decimal separator, decimals, thousands separator, currency symbol and patterns such as `n $`), a pick list (only list values or free input), *Ask when printing* and a *Prompt order*. **Counters** count numerically, *smart* (digits and letters each with carry: `A12` → `A13`, `AZ9` → `BA0`) or over the allowed characters (hexadecimal `…09` → `…0A`); they can start over at the minimum/maximum, reset when another data source changes or with the date/time (second, minute, hour, date, day of month, month, year, week or weekday, time of day), and count in the printer (`^SN`/`^SF`, *Printer counter*).

**Functions** are data sources computed from other data sources: *Concatenate* (parts with separator, ignore empty values), *Substring* (fixed position or n-th delimited field), *Linear* (x·a ± b, x/a ± b with number format), *Date offset*, *Formula*, *Link to file* (text of a file or the file as graphic), *Link to object* (the content of another object), *GS1 data* (bracketed, unformatted with FNC1 or GS1 Digital Link), *HIBC*, *ANSI MH10.8.2*, *Transfer Data Syntax* (ISO/IEC 15434) and *NFC (NDEF)*. Inputs are contents with placeholders.

**Numbers with decimals** – in number prompts, *Linear*, the multiplier of *GS1 data*, *Labels per record* and the filters and sorting of databases – are read in your regional format first and otherwise with a decimal point. The thousands separator counts only between groups of three digits in front of the decimals. With German settings `1,5`, `1.5` and `0.500` are one and a half, one and a half and a half; `1.234,5` is 1234.5. With English settings `1,5` is not a number and gives an error (a filter then compares the value as text). One case is ambiguous: with German settings `1.234` is 1234 (thousands separator), not 1.234. If a scale or an ERP system sends values with a decimal point and exactly three decimals, put a formula function in between – formulas read the decimal point first: `[Weight]*1` turns `1.234` into `1,234` (or `[Database.Weight]*1` for a database field), and the GS1 or linear function uses the formula.

**Special characters** in fixed text: `<CR>`, `<LF>`, `<HT>`, `<GS>`, `<RS>`, `<EOT>` and all other control characters by their short names, `<FNC1>` … `<FNC4>`, any character as `<#hh>` (hex), and `<<` for a literal `<`. *Insert special character* offers them at the input fields.

The variable list of the designer shows variables and functions; the **+** menu adds every kind, copies, pastes and cuts data sources (Ctrl+C/V/X, Del), sets the **prompt order**, manages the **global variables** (file and values) and imports or exports data sources (`.plakette-data` or another `.plakette`). *Import data sources and replace …* replaces data sources of the same name and kind and checks the structure first, *Export data sources without references …* reports what it left out, *Export variables as a CSV list …* writes a list for spreadsheets – see [Export and exchange](export.md#data-model).

Names start with a letter or an underscore, followed by letters, digits or underscores, at most 50 characters; upper and lower case are not distinguished. Renaming a variable or function updates every reference in the label (placeholders, formulas, reset and link fields). In the designer, a placeholder shows the value of the first label of a job without inputs: the default value, the start value, the current date. The variable's card shows that *Value in the preview*.

## Databases

A label can print one label per record of a database. The list ***Databases*** in the designer (below the variables) shows each database with its state (*Text file (CSV) · 3 records*, an error in red, or *Choose the connection again*) and its fields. **Drag a field onto the label** to get a text object with the placeholder `{Database.Field}`, or double-click it to place it in the middle; *Insert placeholder* in the content card also lists the fields. The designer shows the first record (or the one chosen with *Show in the designer* in the record browser); switch off ***Open databases*** to see the placeholders instead.

| Type | Connection |
|---|---|
| ***Text file (CSV)*** | `.csv`, `.txt`, `.tsv`; delimited (tab, semicolon, comma or any other text) or fixed width, text qualifier, header row, start row, encoding *Automatic* (UTF-8/UTF-16 with or without byte order mark, otherwise Windows-1252) or a code page |
| ***Excel*** | `.xlsx`, `.xlsm`, `.xls` without Office; each worksheet is a table, the first row holds the field names; values print as Excel shows them, so `00123` stays `00123` |
| ***Access*** | `.accdb`, `.mdb` through the ODBC driver of Microsoft (Windows only; the 64-bit *Microsoft Access Database Engine* must be installed) |
| ***SQL Server*** | server (also `server\instance`), port, database; Windows sign-in or user and password; also an `.mdf` file (LocalDB) |
| ***ODBC data source*** | a DSN on Windows, Linux (unixODBC) or macOS; *Manage ODBC data sources* opens the Windows tool, on Linux and macOS the page names the `odbc.ini` files |
| ***SQLite***, ***PostgreSQL***, ***MySQL/MariaDB*** | file (SQLite, read-only) or server, port, database, user |
| ***Oracle*** | through an ODBC data source with the Oracle ODBC driver |
| ***dBASE*** | `.dbf` (dBASE III/IV, FoxPro); memo fields stay empty |

**The database wizard** (*+* in the list, by type or *All databases …*) works step by step: *Welcome*, *Database type*, *Connection settings* (with *Test connection*; under *Advanced* a time limit and further driver parameters as `name=value`), *Define the text file* (CSV only, with a live preview, *Detect settings* and suggested column breaks for fixed width), *Tables and fields* (several tables become one database each; *Custom SQL query* with parameters such as `@nr` whose values may be placeholders; *Convert table to query*; per field *Read field*, name, type, date format, order), *Data and table settings* (tabs *Data* with search, *Filter* with nested groups of conditions combined by AND, OR or XOR and *Not*, *Sorting*, *SQL* showing the query as it is sent, *Search and link* with the search field for scan lookup, the preview limit and the link to a main database), *Label copies per record* and *Create objects* (one text object per field or none). Editing a database shows the same pages freely, plus *Usage*. A field that the label uses cannot be deleted, nor can a database that the label uses.

**Labels per record** is a number, a field of the record (`{Articles.Quantity}`) or any placeholder; 0 skips the record. *Default print* chooses all records, only the first or last, the records selected when printing, or exactly one; *Skip the first records* skips n records. *Use the same record for the entire print job* prints the quantity of the job with one record. *Collect several records into one label* joins the values of several records with a delimiter (at most n per label, optionally spanning several labels). A database linked to a main database prints, for each record of the main database, one label per matching record (or all of them collected on one label).

**Passwords are never stored in the label file.** *Ask for user and password when opening* keeps them in memory until Plakette is closed; *Password from the credential store* stores them under a key, bound to type, server, database and user, so a foreign label with the same key and another server does not get the password. Relative paths are saved for files in the label's folder or below it, and *Save as* into another folder updates them. A file on another computer (`\\server\share\…`, a network drive or a link to one) or a server that is not this computer is opened only after you confirm it (*Allow access*), so that no sign-in data reaches a foreign computer; the sign-in dialog names the server, port and database the password goes to. Further driver parameters are limited to harmless ones (time limits, pool sizes, application name …): server, file, driver, sign-in, encryption and mode come only from the connection settings. A **custom SQL query** from a label file runs only after you confirm it (*Run query*, bound to the text and the target; what you enter in the wizard yourself counts as confirmed), must be a single `SELECT` or `WITH` statement and is read inside a transaction that is rolled back (PostgreSQL and MySQL additionally read-only); the rights of the database account remain the real limit. Servers on other computers are reached only with verified TLS (certificate and name); the setting or policy `database.allowUnencrypted` turns that off, a label file never can.

### Saved data sources

A database or list you need again and again – the article database, `Customers.xlsx` – is set up **once** on the page ***Data sources*** (full view only) and then used by any number of labels. *New data source* opens the same database wizard (by type or *All databases …*); its last page *Name and save* asks for a name (for example *Article database*), a description and the name of the fields in labels (`{Articles.Number}`). The list on the left has a search; on the right you see the type, connection, sign-in (*Password from the credential store (stored)*), tables, fields, filter, sorting and search field. *Test connection* opens the source and counts the records, *View records* opens the record browser with its search, *Copy* makes an own, changeable copy, *Delete* removes it, *Use in designer* adds it to the open label and *Print label …* starts the print below.

**Labels refer to a data source instead of copying it.** In the designer, *Databases › + › Saved data source* adds one as a database of the label; its row names the data source. When the label is opened, printed, checked or previewed, the type, connection and text file settings come from the data source – a new server, path or user applies to every label at once. Tables, fields, filter, sorting and record selection stay those of the label. The label keeps a copy of the definition (without a password), brought up to date whenever it is saved: on a computer without the data source, or when the label is passed on, that copy is used. *Save as data source* in the context menu of a database turns an existing database into a data source (and refers to it); *Remove reference to data source* keeps the current connection for this label only. Changing the connection of a referring database in the wizard removes the reference too (the wizard says so).

**Print label from data source** (page *Start*, and *Print label …* on the page *Data sources*) is the regular case without the designer: choose the data source, then the label – recently used labels that use the data source come first, others with a database are connected to it for this print (*Not connected yet – is connected for printing*; save the label to keep it), *Other label …* picks a file and *New label with this data source* creates one with a text object per field. *Choose records* opens the page *Print* and right away the record browser: search, tick, choose a range, then print as usual. In the simple view the card on the page *Start* appears only when there is a data source (for example a company default).

**Passwords** of data sources are only kept in the protected credential store of the system (*Password from the credential store*), bound to the target; the file of the data sources never contains one. A server or file on another computer of an **own** data source or a company default counts as confirmed (you or the administrator chose it – a foreign label cannot change the target); data sources of a library and every label without a data source ask as before. An AI assistant never gets such a confirmation.

**Shared and set by the administrator.** A file `datenquellen.json` in the folder of a template library offers its data sources to everyone who uses the library; the setting or policy `dataSources.file` names a company file (for example on a network drive). Both appear read only (*Company default*, *Library …*); a company default wins over an own data source of the same name. Own data sources are stored in `datenquellen.json` next to the settings ([file format](file-format.md#saved-data-sources)).

## Print

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/print-dark.png">
  <img alt="Print page: “Printer: Demo printer (file), File · 203 dpi”, quantity 3, copies per label 1, the summary “3 label(s) in total: 3 × 1 copy(ies)”, the buttons “Save as ZPL …” and “Print”; the preview “Label 2 of 3” showing counter 0002; and the input card “Item number – Code · required · at most 13 characters · digits only” with 4006381333931." src="assets/screenshots/print-light.png" width="900">
</picture>

***Label of the file*** (only for files with several labels, for example an imported PDF with one label per page) – a single label or ***All labels of the file***, see [All labels of a file](#all-labels-of-a-file).

1. ***Printer*** – any printer set up on the page *Printers*; the default printer is preselected. The choice applies to this page only and does not change the default. If the printer's resolution differs from the label's, a hint says so: the label is printed with **its own** resolution. A hint also appears when the label does not fit the labels that are loaded according to the printer card (more than 1 mm off in width or length, on continuous material only in width), or when it is wider than the printer can print (printer family or print heads on the printer card; several labels side by side count together). These hints block nothing: check the label, or enter the loaded labels on the page *Printers*. There is no such check for sheets and for printing through the driver.
2. ***Quantity*** (1–99,999) – the number of different labels; counters count across them. ***Copies per label*** (1–999) – how often each one is printed. The line below shows the total. The thousands separator of your regional format is accepted, but only between groups of three digits (`1,000` or `1.000`).
3. ***Records*** (labels with a database) – the number of records and what is printed (*All records*, *2 selected*, *looked up: “4711”*). ***Select records …*** opens the record browser: tick records, a range *From … to*, *All* or *None*, search in all columns, page with « ‹ › ». ***Look up*** finds the record whose search field has the scanned or typed key (Enter). If the label allows it, ***Labels per record*** can be changed here. The quantity then follows the records and cannot be typed; the refresh button reads the databases again.
4. ***Inputs*** – a card for every prompt, prefilled with its default value, and for every counter that asks for its start value. Hints under the name show the rules (*required*, *at most 13 characters*, *digits only*).
5. ***Preview*** – the label with its data; the arrows page through labels 1 to n (up to 999). A date follows the clock, and the print uses the same moment as the preview.
6. ***Print*** sends the job in the background; ***Cancel*** stops it. The message at the bottom names the number of labels (*3 label(s) sent to “…”*). ***Save as ZPL …*** writes the same job into a `.zpl` file instead – no printer needed. ***Save as PDF …*** writes the job as a PDF (one page per label or several labels on a sheet, vector or as printed, see [Export and exchange](export.md)).
7. ***Load values …*** fills the input cards from a file (`.values`, `.defaults` as XML or `name=value` lines, `.plakette-values`); ***Save values …*** stores the inputs and start values as `.plakette-values`, or the inputs as `name=value` lines when you choose the extension `.values` or `.defaults`.

**Errors block printing.** A missing input, a value with the wrong characters, an invalid quantity or a barcode that cannot encode its content is shown on its card or in the list *Correct before printing*, and *Print* and *Save as ZPL …* stay disabled until it is fixed. Errors that appear only on a later label of the job (for example a counter value that does not fit the barcode) are found when the job is created; then nothing is printed and the list shows them.

The values you enter stay while you edit the same label, also after saving or undoing in the designer; a new or another label starts with its default values.

### All labels of a file

When the file has several labels, the field ***Label of the file*** at the top of the page chooses what is printed, in the simple and the full view. After importing a PDF or picture with several pages it is set to ***All labels of the file***; otherwise to the label shown in the designer. Your own choice stays with the open file, a single label until you edit another one in the designer.

With *All labels of the file*, *Quantity* and *Copies per label* apply to each label, the preview pages through all of them (*Label 3 of 10: ship-a4 – page 3*), and the summary shows the total. An input that several labels ask for in the same way has one card; if two labels use the same name with another default value or other rules, each has its own card with the name of the label.

- **All or nothing before sending:** Plakette checks every label first. If one has an error, nothing is printed and the list names the label.
- **One job per label:** the labels go to the printer one after another, each in its own size and with its own entry in the print log. If sending fails or you cancel, the message says how many labels were sent (*1 of 3 labels of the file sent. Label 2 “Address”: …*).
- **Counters:** global counters and counters with *Remember the last value* count on from label to label; ordinary counters start again in every label.
- **Into files:** a printer of the kind *File* and *Save as ZPL …* put all labels into one file, *Save as PDF …* writes one PDF with all of them. A printer that writes a PDF cannot print all labels, because each would replace the one before.
- Only for a single label: *Number of pages*, *All (unlimited)*, *Label sets*, *Skipped labels*, *Test print* and *Store in printer*. A label that reads a database is also printed on its own.

**More for the job** (below the quantity):

- ***Number of labels*** / ***Number of pages*** (only with several labels per page) / ***All (unlimited)*** – unlimited prints all records, otherwise until a counter reaches its maximum, otherwise the printer repeats the label. A hint shows where the quantity comes from.
- ***More quantity settings*** – *Label sets* (repeat the whole sequence) and *Skipped labels* (empty positions on the first page of a sheet or roll).
- ***Printer settings for this job*** – darkness, speed and print mode for this job only (not stored in the label), *Print to file* (asks for the file, optionally *Append to the file*), *Test print* (one label with the initial values) and *Printer status* for network printers.
- ***Store in printer*** – memory (RAM, flash, memory card) and name in the printer; *Store in printer* stores the label as a format with numbered fields, *Recall from the printer* then sends only the values.
- With several labels per page the preview shows whole pages (*Page 1 of 3*); a list next to the preview switches to the back side, header or footer.
- Before printing, Plakette asks if the label contains own printer commands that were not typed in this session, locks RFID tags, or stores permanently in flash or on a card.

> [!NOTE]
> **Cancelling** a job to a network printer can leave part of it on the printer. For a network printer, *sent* means the printer accepted the data – see [Limitations › Printing](limitations.md#printing).

## History

The page ***History*** shows the hash-chained print log as a tree by day – every print, reprint, save, approval and hotfolder or API event with time, user, template, quantity and printer; open an entry for its details. ***Reprint …*** sends exactly the archived job again with a reason, ***Verify log*** checks the chain, ***Export audit report …*** writes it as HTML, CSV or JSON. The card *Open template* shows the version of the open label, its approval with ***Approve …*** (sign with your login name) and ***Withdraw approval …***, and its change log; the card *Automation* shows the hotfolders and the print API. Settings in *Settings › Production and automation*. Everything about it: [Production and automation](production.md).

On the page *Print*, a note says when the read-only mode is on or the open template is not approved under the approval lock.

## Printers

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/printers-dark.png">
  <img alt="Printers page: “Set-up printers” with “Demo printer (file)” (File · C:\Plakette\demo.zpl, 203 dpi, marked Default), “Label printer office” (Network · 192.168.1.50:9100, 300 dpi, hint “Label is set up for 203 dpi, printer has 300 dpi”) and “Label printer shipping” (System queue), each with Resolution, Set as default, Test label size (50 × 25 mm), Print test label and Remove, printer language, family and “Loaded labels” with Change; below “Add printer” with the system queue “Label printer warehouse”, a refresh button and Add." src="assets/screenshots/printers-light.png" width="900">
</picture>

***Set-up printers*** lists every printer with its kind and target. Per printer:

- **Name** – edit it in the field; <kbd>Enter</kbd> or leaving the field saves, <kbd>Esc</kbd> restores it.
- ***Resolution*** – 203, 300 or 600 dpi, entered by hand. A hint appears when it differs from the open label. *Query printer* ([below](#print-paths-and-devices)) tells you when a ZPL network printer reports another resolution; the value on the card stays as you set it.
- ***Default*** / ***Set as default*** – the printer that the page *Print*, the status card and the command line use unless another one is chosen.
- ***Test label size*** and ***Print test label*** – sends the Plakette test label at the printer's resolution, laid out for the size chosen in *Test label size* – preselected are the *Loaded labels* remembered for the printer (with their media type; continuous media in its width), otherwise 50 × 25 mm (office printers through the driver: A4 or Letter; the choice is not saved); on Brother P-touch the loaded tape is preselected in *Test label tape*. The AI assistant uses the same size. Every size has its own layout – from tape strips and small 25 × 25 mm labels through 50 × 25, 57 × 32, 100 × 50 up to 100 × 150 mm shipping labels and A4/Letter sheets: the ICT Baden logo, a short line about Plakette, a QR code to the Plakette page of ICT Baden and the footer *Built with Plakette by ICT Baden* (on small labels at least *Plakette · ICT Baden*), together with the parts for finding faults: a frame at the printable area, the printer name, printer language, resolution, date and time, the umlauts *ÄÖÜ äöü ß* and a Code 128 `TEST-<dpi>`. The QR code is only printed where it scans (at least 0.25 mm per module, read back with zxing-cpp before printing). The pictures of all sizes and a template (`.plakette`) for each are in [`docs/assets/test-labels`](assets/test-labels). With *Settings › Printing › Promotion on the test label* switched off (policy `testLabel.branding`), the test label is neutral: frame and check parts only.
- ***Remove*** – after a confirmation; labels and the printer itself are not affected.
- ***Loaded labels*** – which labels or which tape are in the printer right now: width, length per label (none for continuous media), media (gap, black mark, continuous), print method (direct thermal or thermal transfer) and a name such as the part number. ***Change*** opens the fields, ***Apply*** saves them, ***Remove*** forgets them. Many printers cannot report this themselves; an AI assistant asks the printer where it can and you otherwise, and remembers it here ([AI assistants › Printer setup](ai.md#printer-setup)). Values the printer reported are marked *reported by the printer*. Printing does not change because of it; it preselects sizes, and the page *Print* warns when a label does not fit ([Print](#print)).

***Add printer*** has three cards:

| Card | Enter | Notes |
|---|---|---|
| ***System queue*** | choose a queue (Windows spooler or CUPS); the refresh button reads the list again | Plakette sends the ZPL unchanged (raw). Without CUPS on Linux or macOS, the card explains why. |
| ***Network printer*** | *Host name or IP address*, optional *Port* | TCP, port 9100 unless another is given. IPv6 addresses work with or without brackets. Incomplete addresses such as `192.168.1` are rejected. |
| ***ZPL file*** | *Path of the .zpl file*, or *Browse …* | A full path in an existing folder; `.zpl` is added if there is no extension. Each print replaces the file. A path ending in `.plakette` is refused, so a label is never overwritten with ZPL. |

**Which kind of printer?** (since 0.3) – above the three cards, a tile per kind of printer (with manufacturers and media) explains for the chosen family how it is connected and what Plakette needs – for example *USB: install the Brother driver, then choose the queue “Brother PT-P710BT” – Plakette recognises it and sets the language and profile* – and which connections it has; the buttons below, each with the symbol of its connection, lead to the matching card. The next network printer that you enter by hand while a family is chosen gets that family's language, profile and a resolution of that profile (for example cab JScript); after that, or when you leave the page or click the chosen tile again, the choice is cleared. A printer group has its own symbol (two printers), because its members can belong to different families. ***All supported printers …*** opens the [overview of all printer families](printers.md).

After adding – also from the [printer search](#print-paths-and-devices) – a hint under the list says what was recognised and set, for example *Brother P-touch recognised – language Brother P-touch raster and family “Brother PT-P710BT, tapes 6–24 mm” set*, or that no particular printer was recognised and ZPL was set. Every printer card shows the symbol of its kind with a small badge for its connection (USB/system queue, network, file, serial) and, under the name, its family, kind and media (for example *Brother P-touch · Tape labeller · Laminated tape (TZe)*).

A new printer is named after its queue, host or file and starts at 203 dpi; the first one becomes the default. Adding the same target twice is refused. The target and the kind cannot be edited later – remove the printer and add it again.

### Print paths and devices

Each printer card also has:

- ***Printer language*** – ZPL (default), EPL2, CPCL, TSPL/TSPL2, DPL, SBPL or *Raster (system printer driver)*. A new system queue gets a suggestion from its driver name: a driver that names a label language sends raw data in that language, any other driver keeps ZPL; choose *Raster* for laser, inkjet and other printers without a label language. A label whose own language is not ZPL goes in that language to a ZPL printer; two different raw languages are an error.
- ***More printer languages (0.3)*** – *cab JScript* and *Brother QL raster* join the list as soon as Plakette prints them (sections below). A language that is not printed yet is not offered; a printer that uses it (for example from the *Printers* policy) shows the name of the language and *The printer language “…” is not printed in this version yet – this printer does not print.* under the card, and a label or printer that uses it is refused with *… is not printed in this version yet* on every print path, nothing is sent as ZPL instead. A printer whose language this version does not know at all shows *Printer language unknown – set up with a newer Plakette* and does not print; its name, address, resolution and the other known fields can still be changed on the card, the unknown language stays as it is. A form that prints a label in another language than ZPL leaves out the print metadata (with a note in the form's log) and refuses skipped labels and header or footer labels in a different printer language – a job is never a mix of ZPL and another language.
- ***Print to file*** writes the language that results from the label and the chosen printer, with the profile of that printer – the same bytes and the same warnings as printing to it: *Save printer data* suggests the matching extension and file type (`.zpl`, `.epl`, `.cpcl`, `.tspl`, `.dpl`, `.sbpl`, raster as `.pdf`). A new file printer takes its language from the extension typed (`.epl` → EPL2, `.pdf` → raster; without an extension ZPL and `.zpl`); when the language of a file printer changes and its file has the extension of the old language, the file gets the extension of the new one. The button, its progress and the message afterwards name what is written (*Save printer data (EPL2) …*, *… saved as PDF …*; ZPL as before *Save as ZPL …*). A PDF cannot be appended to another one: for raster *Append to the file* is greyed out and the file is replaced, with a note. Plakette never writes printer data into a file it opens as a label (`.plakette` and the files of installed import modules) – also not from forms (*Redirect printing to file*, *Redirect printing to PDF*, job files of distributed printing, storing a format into a file): the action stops with a message and the file stays as it is. The preview of the page *Print* uses the dot pitch of the language that is printed.
- ***Profile notes*** – some printer families carry a note under the card (for example how to switch an emulation to ZPL) and their public source. Settings that such a profile does not evaluate are printed anyway and reported as a warning (*… is not evaluated by this printer*): on the page *Print* already before printing (under the quantity) and after printing or saving to a file, on stderr of `print` (also with `--csv`) and in `warnings` of `print --json`, in the log of a form and in the print log. *Query printer* (below) asks printers of other languages with a status query only for the status – encrypted when the printer is set up for TLS – and keeps at least the minimum interval of the language between two queries, also right after printing.
- ***Printer family*** – the capabilities of the family (resolutions, print width, maximum quantity, rotation step, colours, duplex, fonts) are listed under the card. ***Print heads*** – for multi-head printers; the designer draws dashed lines at the head boundaries.
- ***Query printer*** (network printers) – for ZPL the identity, status and fonts loaded in the printer, and a different resolution is reported. A printer of another language with a status query (cab JScript) reports its status only, plus the flags of its extended status (*Details: …*, `ESC z`); a ready printer of another language is shown like a ready ZPL printer, not as an error. Printers whose language or profile has no query (EPL2, CPCL, TSPL, DPL, SBPL, Brother QL raster, most emulation families) get nothing, and the card says why. On the command line: `query-printer` (exit code 0 when the printer answered readably; an unreadable answer counts as no answer, as for ZPL).
- ***Printer properties*** (system queues on Windows) – the properties dialog of the printer driver. On macOS and Linux the button is called ***Printer system settings***: on Linux it opens the CUPS web page of the queue when the CUPS web interface is running; otherwise, and always on macOS, a window shows the queue, model and driver, connection and the driver options (from `lpoptions`), with *Open Printers & Scanners* on macOS and *Open CUPS web interface* when it is running. When the web interface is switched off (the default on macOS), the window says so instead of leading to the error page *Web Interface is Disabled*; Plakette never switches it on itself (`cupsctl` changes a system setting). Labels in the printer language are sent raw, so the driver does not matter for them.
- ***Encrypt (TLS)*** (network printers) – reads the printer's certificate, shows its SHA-256 fingerprint to compare with the printer and from then on prints only over TLS to that certificate (port 9143 unless the address has a port).

Below the add cards:

- ***Find printers in the network*** – tries port 9100 on every address of the own networks and suggests a printer language and profile for each printer found; *mDNS* and *SNMP* are used only when switched on. Each result has ***Add***.
- ***Serial or Bluetooth printer*** – a serial port and baud rate (8 data bits, no parity, 1 stop bit); Bluetooth printers through their serial port.
- ***Printer group*** – a name, the members and *First reachable printer* or *In turn*. The next member prints only when it is certain that the one before received nothing (not reachable, error reported before sending). If the connection breaks after sending has begun, no other member prints – the labels could come out twice –, and the message says that it is unclear whether the job arrived: check that printer first.

In the designer, with nothing selected, ***Print path*** sets the printer language of the label, *Print the whole label as a graphic* and the ***Driver settings …*** of the active system printer (saved in the label, used for raster printing with the same driver). ***Sheet and page layout*** sets roll or sheet, paper size and orientation, labels across and down, gaps, margins, fill order, the corner of the first label and two-sided printing – for system printers and PDF files. A prompt variable can ***Read the value from a serial device*** (scale, scanner) with port settings and receive rules; *Read now* tests it, the Print page has *Read from device*, and with *Read automatically when printing* the value is read before every job.

#### cab JScript

cab printers speak their own language, *JScript*; only some newer models also have a ZPL emulation (see *Emulation profiles*). To print on a cab printer in JScript:

1. Add the printer as a ***Network printer*** (port 9100 unless the printer uses another raw port), as a ***System queue*** with a raw/text driver, or as a serial printer.
2. Set ***Printer language*** to *cab JScript*. A system queue whose driver name names cab or a cab family (*SQUIX*, *MACH 4S*, *EOS*, *HERMES*, *AXON* …) gets this suggestion already.
3. Choose the ***Printer family*** by head width: *cab JScript, 4 inch (104 mm)* (default; SQUIX 4/4.3, MACH 4S, EOS2/5 …), *2 inch (54.1 mm)* (SQUIX 2 …), *6 inch (162.6 mm)* (SQUIX 6.3 …) or *8 inch (216 mm)* (SQUIX 8.3 …). The card lists resolutions and print width from the public SQUIX data, names the source and says that the quantity per command (9,999) is chosen by Plakette, not a limit of the printer. Details of the language: [limitations](limitations.md#cab-jscript).
4. Set the label's resolution to that of the printer head (203, 300 or 600 dpi). cab heads have true 300/600 dpi, so Plakette computes 11.81 and 23.62 dots per mm for this language; the preview of the page *Print* uses the same dot pitch.

How Plakette prints in JScript:

- The **whole label goes as one image**: it is loaded into the printer as a monochrome BMP before each block, printed at the top left corner and erased again afterwards. Fonts and barcodes of the printer are not used, so the printout looks exactly like the preview. Rotation by 180° and the offset are already in the image.
- **Material:** gap (`l1`), continuous (`e`) and black mark (reflective sensor below the material, `l2`). The label height plus 3 mm is sent as the distance to the next label; printers measure the real gap when calibrating.
- **Speed and darkness:** the speed is sent in mm/s (inches per second × 25.4, rounded); the darkness 0 … 30 becomes the heat setting −20 … +20 and is only sent together with a speed – a label with darkness but no speed is refused with an explanation. Thermal transfer or direct thermal is never sent; the printer menu decides.
- **Print mode:** *Tear off* sends nothing (printer default), *Peel off* sends the peel-off command, *Cutter* cuts after every label unless the label has cutter settings. Other print modes are *not printed yet*.
- **Cutter:** *At the end of the job* cuts once after the last label. *Every N labels* (1 … 9,999) works only when the whole job is one print command: without a counter and with at most 9,999 labels. With a counter (one command per label) or more labels the job is refused with an explanation. With *Cut after the last label* and a remainder, an extra cut at the end is added. Cutting on a value change, by a variable quantity or with a condition is *not printed yet*.
- **Quantity:** at most 9,999 labels go in one print command; more are sent as further commands of the same job. *Unlimited* quantity and the job settings for pages, sets, skipped labels and storing in the printer are not available in JScript.
- **Status:** before and after printing over the network, Plakette asks the printer for its status (at least 0.5 s apart). An offline printer or one that reports an error letter is not sent anything; the message names the error in the language of the interface. *Query printer* on the card shows the same status.
- **Print to file** writes the JScript data as `.jscript` (not `.lbl`, which templates of other label programs use); `convert --printer-language jscript` does the same on the command line.

**JScript or ZPL emulation?** Newer cab models (SQUIX, MACH 4S, EOS 2/5, AXON 1/2, HERMES Q, PX Q from firmware 5.35) can also be set to ZPL on an interface; then use the profile for the cab ZPL emulation instead and keep the language ZPL. All other cab printers (and these, when the interface stays on JScript) use *cab JScript*. A label saved with *cab JScript* as its printer language is written as format version 3.

#### Brother QL raster

The Brother QL-800, QL-810W and QL-820NWB print in their raster mode. Plakette sends the whole label as one image at 300 dpi; the printer has no fonts or barcodes in this mode. Details of the language: [limitations](limitations.md#brother-ql-raster).

- **Set up the printer** on the page *Printers*: as a network printer (port 9100, QL-810W/820NWB) or as the system queue of the printer's own driver (USB). Choose the language *Brother QL raster*. A new system queue whose driver name contains *Brother QL* gets this language as a suggestion. The profile *Brother QL-800/810W/820NWB, 62 mm* has a 300 dpi resolution and a print width of up to 58.9 mm. It has no *Query printer*: Plakette cannot read the status of these printers over the network.
- **Set up the label** with 300 dpi and the size of the loaded roll, in portrait:
  - for continuous media, choose the medium *Continuous*, the width of the tape (12, 29, 38, 50, 54 or 62 mm) and a length from 12.7 to 1,000 mm;
  - for die-cut labels, choose *Gap* and the size of the label: 17 × 54, 17 × 87, 23 × 23, 29 × 42, 29 × 90, 38 × 90, 39 × 48, 52 × 29, 54 × 29, 60 × 86, 62 × 29, 62 × 60, 62 × 75 or 62 × 100 mm, or the round 12 or 24 mm labels (12 × 12, 24 × 24).
  
  The name size and the real size of the reference both fit, within ±0.3 mm: 29 × 90 and 29 × 89.8 are the same label. Any other size, a resolution other than 300 dpi, black mark media, a darkness or a print speed is refused with a message that names the setting and the reason.
- **Keep the margin free.** These printers do not print about 1.5 mm at the sides and 3 mm at the start and end of each label (2 mm on round labels). If anything black is in this margin, printing stops with *something black lies in the non-printable margin*, with the place in mm on the label. Plakette never cuts it off silently. The preview on the page *Print* shows the margin in grey and lists the error before printing. On continuous media the 3 mm feed is part of the label, so a 40 mm label is also a 40 mm piece.
- **Cutting** (cutter settings of the label): *At the end of the job* cuts once after the last label. *Every n labels* (1 to 255) cuts after every n labels and, with *Cut after the last label*, also after the last one. Without a cutter setting, the printer does not cut.
- **Test label:** *Print test label* on the page *Printers* prints on the medium chosen in *Test label size* (62 mm continuous, a 50 mm piece, unless changed), inside the printable area of that medium.
- **Quantity and copies** print one page per label. A counter gives every label its own value.
- **Print to file** saves the raw printer data as `.bin` (*Save printer data (Brother QL raster) …*, or `umwandeln … --druckersprache brotherQl` on the command line). The file can be sent to the printer later, for example with `copy /b etikett.bin \\computer\queue` or to port 9100.

#### Brother P-touch raster

The Brother PT-P710BT prints TZe tapes in its raster mode. Plakette sends the whole label as one image at the printer's 180 dpi; the printer has no fonts or barcodes in this mode. Details of the language: [limitations](limitations.md#brother-p-touch-raster).

- **Add the printer** on the page *Printers*. Connect it by USB and install Brother's Windows driver, so that Windows has a queue for it (for example *Brother PT-P710BT* on port `USB001`). In *System queue*, choose that queue and press *Add*. Because the driver name contains *Brother PT-P710BT*, the printer gets the language *Brother P-touch raster* and the family *Brother PT-P710BT, tapes 6–24 mm* at once; otherwise choose both on the card. When the queue is on a USB port, Plakette sends **directly over USB** (see below); otherwise it sends raw data to the queue and the driver does not render anything.
- **Directly over USB (bypassing the Windows print service).** For a P-touch printer on a queue with a USB port (`USB001` …), the printer card has the switch *Send directly over USB (bypassing the Windows print service)*, on by default. Plakette then finds the printer by that port, writes the job straight to it and never goes through the print spooler or the Brother driver, which made the spooler crash on some systems (see [limitations](limitations.md#brother-p-touch-raster)). Before printing it asks the printer for its status: with no tape, an open cover, a cutter jam, overheating or another error, or with a tape of another width than the label, nothing is printed and the message says why (for a wrong tape it names both widths, for example *a 24 mm tape … needs a 12 mm tape*). It sends the labels one by one and waits for the printer to report each one printed; an error while printing is reported as *sent, but the printer reports an error*. If the printer is not found at the port, is switched off or is busy (for example while P-touch Editor prints), the message says so and **nothing goes to the queue instead**. Switch the option off to print through the Windows queue and the driver again; a queue on Bluetooth or another non-USB port always prints through the queue. The direct way exists only under Windows and only for the PT-P710BT.
- **Query printer** (P-touch over USB): reads the loaded tape (width, laminated or not, tape and text colour) and errors from the printer – nothing is printed – and sets *Test label tape* on the card to the loaded tape.
- **Choose the tape.** A P-touch label lies across the tape: the **label height is the tape width** and the **label width is the length** along the tape. In the label setup choose the medium *Continuous*, a height of 6, 9, 12, 18 or 24 mm (the name or the real width of the tape, ±0.3 mm) and a width (length) from 5 to 400 mm. The label catalog has the entries *TZe 6 mm* to *TZe 24 mm* (50 mm long; change the width for another length). The resolution of the label (203, 300 or 600 dpi) does not change the printout: the printer always prints at 180 dpi, and the preview of the page *Print* uses the same dot pitch. For the same reason, neither the card nor the page *Print* warns when the resolution of the label and of the printer differ, and the *Resolution* on the card does not change the printout.
- **Keep the margin free.** The printer does not print at the edges of the tape (about 0.7 mm on 6 mm tape, 1 mm on 9 and 12 mm, 1.1 mm on 18 mm and 3 mm on 24 mm tape, whose print area is 18 mm high) and in the first and last 2 mm of each label. If anything black is in this margin, printing stops with *something black lies in the non-printable margin* and the place in mm; nothing is cut off silently. The preview on the page *Print* shows the margin in grey and lists the error before printing.
- **Cutting** (cutter settings of the label): without a setting and with *At the end of the job*, the labels come out as one strip that is cut after the last label. *Every n labels* with n = 1 cuts after every label; the PT-P710BT cannot cut after every second or third label, so any other n is refused. With *Cut after the last label* switched off, the last label stays in the printer until the next job (chain printing).
- **Short labels.** The printer feeds out at least 24.5 mm of tape, so a shorter label comes out on a 24.5 mm piece. How much tape the printer feeds before the first label of a job is set by the printer (see [limitations](limitations.md#brother-p-touch-raster)).
- **Test label:** choose the loaded tape in *Test label tape* on the printer card (6 to 24 mm, 12 mm unless changed; the choice is not saved when Plakette closes) and press *Print test label*. It prints a piece of that tape (64 mm, on 18 and 24 mm tape 100 mm) with a frame at the printable area, the ICT Baden mark and *Plakette · ICT Baden*, the printer language with the resolution and the umlauts, and the printer name, as far as they fit across the tape (6 mm: only *Plakette · ICT Baden*); on 18 and 24 mm tape with the logo, the footer, a Code 128 and a QR code. **Load the tape you chose:** over USB, *Query printer* chooses the loaded tape for you and Plakette refuses to print on another one; through the Windows queue Plakette cannot read the loaded tape back (see [limitations](limitations.md#brother-p-touch-raster)).
- **Quantity and copies** print one page per label. A counter gives every label its own value.
- **Print to file** saves the raw printer data as `.bin` (*Save printer data (Brother P-touch raster) …*, or `umwandeln … --druckersprache brotherPt` on the command line). The file can be sent to the printer later, for example with `copy /b etikett.bin \\computer\queue` when the queue is shared.
- Gap or black mark media, a darkness or a print speed are refused with a message that names the setting. A label saved with *Brother P-touch raster* as its printer language is written as format version 3.
- **Status line of the designer:** for a label that prints on Brother P-touch (bound to the language or printed on the active P-touch printer), the status line under the work surface shows *180 dpi*, the resolution the printer prints with, instead of the resolution of the label. The label keeps its resolution.
- **If the Windows print service is not running:** a label that came out several times and then the message *The Windows print service (Print Spooler) is not running – it has probably crashed …* mean that the print spooler crashed and Windows printed the open job again after each restart (see [limitations](limitations.md#brother-p-touch-raster)). Plakette checks the service before every job to a system queue and then sends nothing. To recover: as an administrator, delete the waiting jobs (the files in the folder named in the message, usually `C:\Windows\System32\spool\PRINTERS`), then start *Print Spooler* in *Services* again – in this order, otherwise the old jobs print once more.

#### Emulation profiles

Printers of other manufacturers that understand ZPL – or DPL – through an emulation have their own ***Printer family*** on the card. Keep the printer language at *ZPL* (*DPL* for Honeywell DSim), choose the family, and switch the printer itself to the emulation as the note under the card says. Plakette keeps using its ZPL (or DPL) output; the family only restricts it and warns about what the printer does not evaluate. Every family shows its note and its public source; the details of each emulation are listed in [limitations](limitations.md).

| Printer family | Language | Printers | On the printer | What Plakette does differently |
|---|---|---|---|---|
| *cab – ZPL emulation* (`cab-zpl`) | ZPL | cab X4 generation from firmware 5.35: SQUIX, MACH 4S, EOS2/EOS5, HERMES Q, PX Q, AXON, XC Q, XD Q | set the interpreter of the interface (RawIP, LPR, FTP, USB) to ZPL | graphics uncompressed; every job is checked against cab's public ZPL command list |
| *Honeywell – ZSim* (`honeywell-zsim`) | ZPL | Honeywell printers with ZSim (e.g. PM43) | command language ZSim | graphics uncompressed, no status query; RFID and printer-counter commands are sent but reported; commands unchecked |
| *Honeywell – DSim* (`honeywell-dsim`) | DPL | Honeywell printers with DSim | command language DSim | as the DPL family, no status query |
| *Brother TD/RJ – ZPL emulation* (`brother-td-zpl`) | ZPL | Brother TD-2, TD-4 and RJ | P-touch Template mode (ZPL II emulation) | no speed (`^PR`), graphics uncompressed; every job is checked against Brother's public command list |
| *Bixolon – BPL-Z* (`bixolon-bplz`) | ZPL | Bixolon printers with BPL-Z | language BPL-Z | graphics uncompressed, no status query; RFID and printer-counter commands are sent but reported; commands unchecked |
| *Godex – GZPL* (`godex-gzpl`) | ZPL | Godex printers with GZPL | automatic language detection or GZPL | as above |
| *Citizen – ZPL II emulation* (`citizen-zpl`) | ZPL | Citizen printers with Cross-Emulation (e.g. CL-E321) | automatic switching or Zebra emulation | as above |
| *Toshiba BA400 – ZPL emulation* (`toshiba-ba400-zpl`) | ZPL | Toshiba BA400 series | language ZPL II (depends on model and firmware) | as above |
| *SATO – SZPL* (`sato-szpl`) | ZPL | SATO CL4NX Plus/CL6NX Plus | emulation SZPL or automatic detection | as above |
| *Printronix – ZGL* (`printronix-zgl`) | ZPL | Printronix Auto ID printers with ZGL (e.g. T4000) | language ZGL | as above |

- *cab – ZPL emulation* is only for the cab X4 generation. Older cab printers (X2, X3, Ax) have no ZPL – use *cab JScript* (above) for them.
- **Warnings instead of silent loss.** Emulations ignore commands they do not know without a message. Plakette therefore reports, on the page *Print* after printing or saving to a file, on stderr of `print`, in `warnings` of `print --json`, in the log of a form and in the print log, a warning `print.profileOmitted` for: a setting the family does not send (*Brother*: the speed – the printer uses its own); graphic compression set in the label, when the job contains a graphic of an object (sent uncompressed instead); every command of the job that is not in the manufacturer's public command list (*cab*, *Brother*), named with the object or setting it comes from – for example *Command “^BP” of object “Stock” …* (Plessey barcode on Brother) or *Command “^XB” for “setup.cutter” …*; RFID and printer-counter commands for families that Plakette assumes have none (they are still sent as the label defines them); and known restrictions of single commands (Brother: QR codes with a fixed mask pattern, no pause after a number of labels, POSTNET and Intelligent Mail only – no PLANET; cab: print modes kiosk and delayed cut replaced, POSTNET only, no calendar week in the printer clock). Families without a public command list add one warning per job, `print.profileUnchecked` (*Commands for this printer are unchecked; native barcodes may be missing*). The print check before printing already shows the settings that are not sent and the unchecked warning. Nothing is blocked: the label is printed, the warnings say what to look at.
- **Status query:** *cab* and *Brother* list `~HS` and `~HI` in their command lists, so *Query printer* and the status check before and after printing stay on for them; all other families never query the printer.
- Resolutions, print width and maximum quantity of the families are those of *ZPL 4 inch* (DSim: *DPL*); check the data sheet of your model.

### Suggested language

Plakette suggests a printer language and profile for printers it finds and for new system queues, and says why. The suggestion is taken over only when you add a printer; printers that are already set up are never changed.

- ***Find printers in the network*** shows under each result *Suggestion: cab JScript – because: manufacturer cab (SNMP)*. ***Add*** sets that language and profile on the new printer. A result that is already set up shows *Already set up as “…” – it stays unchanged.*
- The suggestion uses, in this order: a language the device or driver names (for example ZPL in the mDNS command sets), a ZPL answer to the identity query `~HI`, the manufacturer (from mDNS, the SNMP description or its enterprise number, or the driver name), and otherwise ZPL. A cab printer is always suggested as *cab JScript*; the profile *cab-zpl* only if the device says that it speaks ZPL.
- The identity query `~HI` is sent only to devices that show evidence of ZPL through mDNS or SNMP. Without that, a result shows *Identity not queried – turn on mDNS or SNMP* (or only the switch that is still off). Switch on *mDNS* and *SNMP* above the search for better suggestions; on the command line, `discover-printers --query-zpl-all` asks every device as before.
- A new ***System queue*** gets its suggestion from the driver name (for example a cab driver → *cab JScript* with the profile *jscript-4in*, a driver naming EPL → EPL2); a driver without a label language, manufacturer or device family keeps ZPL.

Check the suggestion on the printer card before the first print; see [limitations](limitations.md#manufacturer-detection) for what is detected.

## Library

The page **Library** manages shared templates in a **template library**: a folder on this computer or on a network drive (`\\server\labels`, a mounted share). Several users can work in the same library at once; every change runs under a lock of the library, so nobody overwrites anyone else. A library is set up with *Set up a library…* (or *Add library…* for an existing one) or on *Settings › Library and operation*; several libraries can be set up, the first is the default. *Test connection* checks that the folder is reachable and writable.

- **Folders and templates:** on the left the folders, in the middle the templates with thumbnail, folder, version, state (*draft*, *approved*, *changed since the last version*, *checked out by …*) and tags. The search box finds words in the name, folder, tags, description, version comments and all texts of the label; the tag list filters by tag.
- **Open** opens a template read-only – the Designer shows *… is a template of the library and opened read-only*. **Check out and open** (or *Check out* in the bar of the Designer) locks it for everyone else; then it can be edited and saved. **Check in** asks for a comment and makes the saved state a new version (the lock ends); **Discard check-out** restores the last version. A lock of someone who is not there can be released with *Release lock*.
- **History:** every version with number, time, user, computer and comment, approvals marked. Select two versions and *Compare* shows both print images, the difference (red: only in the first, green: only in the second) and every changed property; with one version selected it is compared with the current file. *Roll back…* makes the content of an older version the newest version – nothing is lost. *Open version* opens it as a new, untitled label; *Copy history* puts the history as text on the clipboard.
- **Approval:** *Approve…* records the approval of the newest version with name, time and comment; *Revoke approval…* withdraws it. Both go into the approval list of production (e-signature light with the login name, four-eyes principle and print log as set in *Settings › Production and automation*); if production refuses the approval, the library does not approve either, and with the approval lock only approved versions print. Every new version is recorded in the change log. *Open approved version* opens the approved state even if newer versions exist.
- **Tags and description** are saved with *Save tags and description*.
- **Recycle bin:** *Move to the recycle bin* removes a template with all versions; the button *Recycle bin* shows deleted templates with *Restore* and *Delete for good*, or *Empty the recycle bin*.
- **Save open label here…** saves the open label as a new template (version 1) into the chosen folder; saving a new file into a library folder from the Designer does the same.
- **Create shortcut for printing** puts a shortcut on the desktop that opens the template on the page *Print* – for a print station.

The templates are ordinary `.plakette` files; the versions, approvals, tags and locks are in the hidden folder `.plakette-bibliothek` of the library. The page *Start* has *Open from the library* and **Convert old templates**: a whole folder of print files of other programs (ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript and Brother raster data built in, other formats with their import modules; see [Moving labels from another program](migration.md)) is converted next to the old files or into the library, with a report per file (taken over, approximated, not taken). The same works on the command line: `convert --batch`, `import`, `library` – see [Command line](command-line.md#library-and-operation).

## Operator modes and protection

**Operator mode** (*Settings › Library and operation*, policy `operator.mode`):

| Mode | Designer | Save | Print |
|---|---|---|---|
| *Everything allowed* (default) | edit | yes | yes |
| *Edit and print, no saving* | edit | no – changes only for printing | yes |
| *Read only* | view; the bar shows only *Print* and *Create shortcut for printing* | no | no – nothing is sent to a printer; the preview, *Save as ZPL …* and *Save as PDF …* work |
| *Print only* | hidden; Plakette opens on *Print* | no | yes |

*Read only* is the same mode as the start option `--read-only` (`--nur-lesen`).

An administrator can enforce the mode for a print station with a policy; the user cannot change it then.

**Password protection:** in the Designer, the menu **Protection and library** (lock symbol in the command bar) has *Protect against editing…*: a password with confirmation and *Show password*. A protected label opens locked (*Label editing is locked. Unlock to start editing.*); it can be viewed and printed, and *Unlock* asks for the password (*Incorrect password.* when it is wrong). *Lock again*, *Change password…* and *Remove protection* are in the same menu. Plakette stores only a check value of the password (PBKDF2), never the password; the protection keeps editing in Plakette out, it does not encrypt the file and does not protect its content or integrity – whoever removes the `protection` entry from the file with a text editor removes the lock. New passwords use 600 000 rounds; files of earlier versions keep their check value.

The same menu has *Check out*, *Check in…*, *Discard check-out* for a library template, *Create shortcut for printing* and *Go to the library*.

**Developer console:** <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F12</kbd> opens a small console for quickly building test labels: `add text <content>`, `add barcode <content>`, `add variable <name> [default]`, `set <object> <content>`, `remove <object or variable>`, `list`, `help` (German: `neu text`, `inhalt`, `entfernen`, `liste`, `hilfe`). Every change is a step that <kbd>Ctrl</kbd>+<kbd>Z</kbd> undoes; the console runs no code.

## Settings

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/settings-dark.png">
  <img alt="Settings page: the search field “Search settings (Ctrl+F)” and a button for each section, from “General” to “AI assistants”; below General – Language “System language”, Unit of measurement “Millimetres”; Grid – Grid size 1.0 mm, Show grid On, Snap to grid On." src="assets/screenshots/settings-light.png" width="900">
</picture>

Changes apply and are saved immediately – there is no *Save* button. The **search field** at the top (<kbd>Ctrl</kbd>+<kbd>F</kbd>, on macOS <kbd>⌘</kbd>+<kbd>F</kbd>) filters all sections while you type: by title and description, by the texts of the controls, by the name of the setting (for example `OpenLastOnStart`) and of its policy (for example `ai.allowPrint`), by synonyms (*grid* also finds *snap*) and – in the other languages – by the English texts; upper and lower case and accents do not matter, several words must all match. Matching settings get a coloured frame, sections without a match are hidden, and *No settings match “…”* says when nothing fits. <kbd>Esc</kbd> clears the search. The buttons at the top jump to a section: *General*, *Grid*, *Files*, *Appearance* (theme, accent colour), *Folders* (labels, pictures, databases, forms and the file of the global variables; missing linked pictures and database files are also searched there), *New objects and labels* (font, line, fill and size of new objects, the last used style, names of variables), *Grid and snapping*, *Designer* (also system fonts in the font list, printer font of new texts, print area and guides), *Printing*, *Production and automation*, *Forms* (what form actions may do), *Start*, *Confirmations*, *Privacy and updates* (the optional version check), *Secret values*, *Library and operation*, *Administration* (defaults and policies of the computer) and *AI assistants*. *Language* takes effect at the next start, everything else at once. A lock means your organisation set the value. At the bottom, the location of the settings file with *Open folder*. Every setting with its default and the file behind it: **[Settings](settings.md)**.

## About

Version, build and .NET version; publisher *ICT Baden GmbH* with *Website*; *License* (*MIT licence – © 2026 ICT Baden GmbH*) with *Show*; *Included components* (Avalonia, SkiaSharp, zxing-cpp with libzint) with *License texts*, which opens the licence texts of all bundled components; *Source code and questions* with a link to the repository; *File format* – the open JSON format `.plakette`, with a link to its description and JSON schema ([File format](file-format.md)); *Read me* and *Help* (the offline help); *Modules* – the installed import and export modules, the file types Plakette can open and modules that could not be loaded; *Updates* – *Check now* and, if there is a newer version, *Download*.

## Workflows

### A shipping label with a serial number

1. *Start* › choose your printer › a format of 100 × 50 mm › *Create label* (or *Skip*, then *100 × 50 mm* under *Common sizes*).
2. *Variables* › **+** › *Counter*; name it `Serial`, *Digits* `6`, tick *Ask for the start value when printing*.
3. *Insert* › *Barcode*, *Type* *Code 128*, *Content* `LS-{Serial}`.
4. <kbd>Ctrl</kbd>+<kbd>S</kbd>, then <kbd>Ctrl</kbd>+<kbd>P</kbd>: enter the start value, *Quantity* `50`, check the first and last label in the preview, *Print*.

### Values from a script

Give every value that changes a prompt (`{Customer}`, `{Order}`), save the label once, and print it from the command line or a scheduled task:

```bat
Plakette.exe print order.plakette --printer Shipping --var Customer="Sample Ltd" --var Order=4711
```

A missing required value or a misspelt variable name ends with exit code 3 and prints nothing. See [Command line](command-line.md).

### Formulas

A formula function computes a value like a spreadsheet cell, without running any code: `IF([Quantity] > 10; "carton"; "piece")`, `LEFT([Item]; 4) & "-" & PADLEFT([Serial]; 6; "0")`, `TEXT(EDATE(TODAY(); 6); "dd.MM.yyyy")`, `CHECKDIGIT([GTIN])`. Data sources are written `[Name]` or just `Name`, texts in double quotes. German and English function names both work (`WENN`/`IF`, `LINKS`/`LEFT`, `HEUTE`/`TODAY` …); with `;` between arguments the comma is the decimal separator (`RUNDEN(2,5; 0)`), otherwise use `,` between arguments and `.` for decimals. Comparisons are numeric when both sides are numbers and ignore upper/lower case for texts. `TODAY()`/`NOW()` give the moment of the job. The formula editor lists all functions (logical, text, math, date and time, codes and check digits) and *Check* reports syntax errors and unknown names. A formula is stopped after one second, 100,000 steps or texts longer than 1,000,000 characters. Conditions of objects and layers can be formulas as well.

Scripts in labels of other programs are translated when importing, for simple VBScript expressions (`Left`, `Right`, `Mid`, `Len`, `Trim`, `UCase`, `LCase`, `Replace`, `InStr`, `&`, `+`, `Mod`, `If … Then … Else`, `IIf`, `Date`, `Now`, `DateAdd`, `Format`, `CStr`, `CInt` …) and Python assignments to `Result.Value`; everything else is listed in the import report.

### Check the output without a printer

Set up a *ZPL file* printer, or use *Save as ZPL …* (or *Save as …* › *Print data ZPL* in the designer): the `.zpl` file is exactly what a printer would get – see [ZPL output](zpl-output.md). A ZPL viewer shows it before it reaches a real printer.

## Glossary

The labels of the English interface and their counterparts in the German one (all languages: [`glossary.csv`](glossary.csv)):

| English | German | Notes |
|---|---|---|
| *Designer / Print / Printers / Settings / About* | *Designer / Drucken / Drucker / Einstellungen / Info* | the pages |
| *Printer font / Graphic font* | *Druckerschrift / Grafikschrift* | ZPL font 0 or a font drawn by Plakette |
| *Prompt / Counter / Date/time* | *Eingabe / Zähler / Datum/Uhrzeit* | the variable types |
| *Insert placeholder* | *Platzhalter einfügen* | `{Name}` in a content |
| *Human-readable line* | *Klarschrift* | the text under or above a barcode |
| *Quiet zones / Bearer bar / Descender bars* | *Ruhezonen / Trägerbalken / Verlängerte Begrenzungsstriche* | barcode details |
| *Content mask* | *Inhaltsmaske* | card *Content rules* |
| *GS1 assistant* | *GS1-Assistent* | application identifiers of a GS1 barcode |
| *System queue / Network printer / ZPL file* | *System-Warteschlange / Netzwerkdrucker / ZPL-Datei* | the kinds of printer |
| *Quantity / Copies per label* | *Menge / Kopien je Etikett* | on the page *Print* |
| *Print test label* | *Testetikett drucken* | page *Printers* |
| *Darkness / Print speed* | *Schwärzung / Druckgeschwindigkeit* | label properties |
| *Die-cut labels with gap / black mark, Continuous media* | *Einzeletiketten mit Lücke / Schwarzmarke, Endlosmaterial* | *Media* |
| *Grid / Snap to grid* | *Raster / Am Raster ausrichten* | |
| *Ctrl / Shift / Delete / Enter* | *Strg / Umschalt / Entf / Eingabe* | key names |

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <b>Using the app</b> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
