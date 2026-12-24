<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › How it works</sub>

# How it works

What happens between the label on the screen and the printer: one model in millimetres, one layout for preview and print, the label data per label, the ZPL writer and the three ways a job leaves Plakette.

**Contents:** [The path of a label](#the-path-of-a-label) · [Millimetres and dots](#millimetres-and-dots) · [One layout](#one-layout) · [Text](#text) · [Barcodes](#barcodes) · [Images](#images) · [Label data](#label-data) · [Checks](#checks) · [Printing](#printing)

## The path of a label

```mermaid
flowchart LR
    F[".plakette<br>JSON"] --> M["Label model<br>millimetres"]
    M --> D["Label data<br>prompts, counters, date"]
    D --> L["Layout<br>printer dots"]
    L --> R["Renderer<br>preview, graphics"]
    L --> Z["ZPL writer"]
    R --> Z
    Z --> S["Print service"]
    S --> Q["System queue<br>spooler RAW / CUPS lp"]
    S --> N["Network printer<br>TCP 9100"]
    S --> P["ZPL file"]
```

1. **Model** – the label is a document in millimetres: setup, variables and objects ([File format](file-format.md)).
2. **Label data** – for every label of a job, the values of the placeholders: inputs, counter values, the date.
3. **Layout** – every object is measured in printer dots at the label's resolution. The designer, the preview on the page *Print*, the graphics inside the ZPL and the ZPL field origins all use this one layout.
4. **Renderer** – draws the label (or one object) with SkiaSharp, one pixel per dot.
5. **ZPL writer** – turns label and data into ZPL ([ZPL output](zpl-output.md)).
6. **Print service** – creates the job in the background and sends it.

## Millimetres and dots

The model is in millimetres; the printer counts dots. Plakette converts with **one** function everywhere: `dots = round(mm × dots per mm)`, halves away from zero, with the whole dots per millimetre of the print head (203/300/600 dpi = 8/12/24 dots/mm). Because the designer, the preview and the ZPL all use it, a line at 10 mm is at dot 80 (203 dpi) on screen and on paper alike. The display can show inches; the model stays in millimetres.

An object's position is the top left corner of the rectangle around it **after** rotation – exactly the ZPL field origin `^FO`. Rotating an object by 90° therefore turns it around the centre of that rectangle and changes `x` and `y`.

## One layout

The work surface of the designer shows the label rendered at the label's resolution, one pixel per printer dot, converted to 1 bit with the threshold 128 – the same conversion the ZPL uses for graphics – and scaled up without smoothing. What you see is what the printer gets, down to the dot, for everything Plakette sends as a graphic. Labels larger than 16 million dots are shown scaled down in grey to save memory. Errors are drawn on top of the label image, never into it.

The page *Print* renders each label of the job with its own data (up to 999 labels to page through), at most 1,600 pixels on the longer side.

## Text

- **Printer font** – the font built into the printer (ZPL font 0, `^A0`), scalable in height and width. Plakette cannot know its exact shapes, so the preview approximates it with Inter Bold, compressed so that the average character width is 0.6 × the character width. The printer may break lines and place characters slightly differently. Advantage: small jobs, crisp text at any size.
- **Graphic font** – any installed font family, or the built-in Inter. Plakette lays out and draws the text itself and sends it as a 1-bit graphic (`^GFA`), so the print is exactly the preview. Characters the font lacks (e.g. Chinese in Inter) are taken from an installed system font that has them. Bold and italic are imitated when the family has no such face.
- **Text box** – with a box width, text wraps at spaces (too long words between characters) into at most *Maximum lines*; the rest is cut off in the preview and not sent to the printer.

## Barcodes

Barcodes are encoded with zxing-cpp (which contains the zint encoder) at one dot per module; Code 128 with fixed code sets, MSI, Plessey, Pharmacode and the postal codes have their own encoders, and one layout (`BarcodeLayout`) places bars, quiet zones, human-readable line, add-on and bearer bars for the preview and for ZPL. Plakette checks the content first – check digits, digit counts, the characters allowed, GS1 application identifiers with fixed lengths, check digits of GS1 keys and dates – and reports errors in the interface language. Then the layout scales the modules: each module is *Narrow bar width* dots wide, 1D bars are *Bar height* high, the wide bars of Code 39, Interleaved 2 of 5 and Codabar follow *Ratio wide : narrow*. The human-readable line is drawn with Inter Regular, `max(9 × module, 18)` dots high.

For printing, the printer gets its own barcode command with the same module width, ratio and height, so it encodes the content itself; the encoding of the printer and of zxing-cpp can differ slightly (e.g. Code 128 code sets). Contents the printer command would print differently go as a graphic of the preview – see [ZPL output › Graphic instead of a command](zpl-output.md#graphic-instead-of-a-command).

## Images

An image object holds a PNG or JPEG file. Plakette decodes it (applying the EXIF orientation of photos), scales it to the object's size, flattens transparency onto white and converts it to 1 bit – with Floyd–Steinberg dithering or with the object's threshold (pixels darker than the threshold become black; 0 = all white). Damaged or truncated data, other formats and images above 64 million pixels are an error on the object instead of an empty print.

## Label data

The values of the placeholders are computed per label of a job:

- **Prompts** – the value entered on the page *Print* or with `--var`; without one, the default value. A key that is present counts as an input, even if empty.
- **Counters** – for label *i* (from 0): `start + step × (i ÷ labels per value)`, rounded down; the start is the value asked for when printing, if the counter asks for it. Padded with zeros to *Digits*, a minus sign before the zeros. Plakette computes with more than 64 bits and reports an overflow instead of wrapping around.
- **Date/time** – the moment the job starts plus *Offset in days*, formatted with the .NET pattern and the regional format of the computer. All labels of a job use the same moment, and the page *Print* prints with the moment its preview shows.

A job without counters prints the same label `quantity × copies` times in one ZPL block; with a counter every label gets its own block.

## Checks

Before a job is created, Plakette checks it completely – on the page *Print* while you type, on the command line before anything is sent, and in the print service once more:

| Check | Examples |
|---|---|
| Label data, for exactly the quantity of the job | a required input is empty, an input is too long or has the wrong characters, a counter overflows at label n, a date format is invalid, a placeholder names an unknown variable |
| Setup | resolution, size, darkness, speed or offset out of range |
| Objects | barcode content that cannot be encoded, missing or damaged image data, a field origin left of or above the label or more than 32,000 dots away |
| Job | quantity 1–99,999, copies 1–999, at most 512 MiB of ZPL |

If anything fails, **nothing is sent**, and every message names the variable or object. There is no "print anyway".

## Printing

The print service creates the ZPL in the background (cancellable between labels) and hands it to one of three transports:

| Kind | How | Success means |
|---|---|---|
| **System queue, Windows** | the print spooler with the data type RAW (`OpenPrinter`, `StartDocPrinter`, `WritePrinter` in 64 KiB pieces, `EndDocPrinter`). A failed or cancelled job is discarded with `AbortPrinter` instead of being printed half. | the spooler accepted the job |
| **System queue, Linux and macOS** | `lp -d <queue> -o raw -t <job name>` (the job name is *Plakette label* in the interface language) with the ZPL on standard input, started without a shell, at most 60 seconds | CUPS accepted the job ([details](platform-linux.md)) |
| **Network printer** | a TCP connection to `host:port` (default 9100); 10 seconds to connect and at most 10 seconds without progress per 64 KiB piece – a slow but steady printer is not cut off. After the last byte Plakette closes its side and waits at most 2 seconds for the printer to close. | the printer accepted all data |
| **File** | written atomically: a temporary file in the same folder, flushed to disk, then renamed over the target. The folder must exist; a `.plakette` file is never a target. | the file is complete |

"Success" therefore means *handed over*. A network printer whose language has a status query (ZPL, cab JScript; not over TLS) is also asked for its state before and after sending: with an error – paper out, head open, paused – nothing is sent, and a problem after sending or a missing answer is reported ([Command line › print](command-line.md#print)). For all other printers Plakette cannot know whether paper or ribbon ran out. If a network printer resets the connection after all data was written, Plakette reports that it is unclear whether the job arrived completely, so you can check the printer before printing again.

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <b>How it works</b> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
