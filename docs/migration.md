<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Moving labels from another program</sub>

# Moving labels from another program

Plakette does not open the template files of other label programs. To take over your existing labels, let the old program **print** them – into a file or to Plakette posing as a printer – and open the print data with the ZPL import. As a fallback, import a PDF or a picture of the old label and rebuild it on top.

**Contents:** [Through print data](#through-print-data) · [Print to file](#print-to-file) · [Capture](#capture) · [Check the import report](#check-the-import-report) · [Command line](#command-line) · [Fallback: PDF or picture](#fallback-pdf-or-picture) · [What print data does not contain](#what-print-data-does-not-contain)

## Through print data

Label printers receive their labels as print data in their printer language. Plakette reads that print data and turns it into an editable label: texts in the printer fonts, barcodes with their type and size, lines, boxes, circles, graphics, the label size and the media settings (see [Using the app › Start](usage.md#start)). Besides ZPL, the print data of EPL2, CPCL, TSPL, DPL, SBPL and cab JScript is read as well (see [Print files of other printer languages](usage.md#print-files-of-other-printer-languages)).

The old program needs a printer driver for a label printer of that language, for example a driver for a ZPL printer. The printer itself does not have to be connected: the print data goes into a file or to Plakette.

### Print to file

1. In the old program, open the label and print it with the driver of the label printer into a **file** instead of to the printer (for example with *Print to file* in the print dialog, or a printer whose port is a file).
2. In Plakette, choose ***Import printer data*** on the page *Start*, set the ***Resolution of the file*** to the resolution of the old printer (ZPL does not state it; without a choice Plakette assumes 203 dpi and says so in the report), then ***Choose file …***. Besides `.zpl`, files named `.prn` or `.txt` are recognised by their content.
3. Every label in the file becomes a label of its own (tabs in the designer); save it as `.plakette`.

*Open label* › *Open …*, *Open with* and dragging the file onto the window open it the same way, with 203 dpi.

### Capture

Instead of a file, Plakette can receive the print job directly: ***Capture …*** on the card *Import printer data* opens the capture assistant. Plakette poses as a network printer (RAW, port 9100, only reachable from this computer unless you allow the network). Let the old program print to that printer – for example a printer with the ZPL driver whose port sends to this computer, port 9100 – and ***Take over*** opens the received data as a label. With *Forward to the printer* every job also goes unchanged to the real printer. Plakette never prints or answers the captured data; a program that waits for a status answer may report the printer as offline (see [Limitations › ZPL import](limitations.md#zpl-import)).

## Check the import report

If something was approximated or not taken over, the ***Import report*** lists it with its place in the file (line and command). Commands that would change the printer (network settings, passwords …) are never taken. Look at the report and at the label before you use it:

- **Resolution:** with the wrong resolution all sizes are scaled – import again with the right one.
- **Fonts:** the printer fonts 0 and A–H are taken; other printer fonts become font 0 (approximated). Texts and barcodes that the driver sent as **graphics** arrive as images – replace them with texts and barcodes in the designer, so that the content can change.
- **Stored formats** (`^DF` with fields `^FN`) become labels with variables `FN1`, `FN2` …, every recall (`^XF`) a label with its values.
- The complete list of what the ZPL import takes over and approximates is in [Limitations › ZPL import](limitations.md#zpl-import); the other languages are covered in the sections that follow it.

## Command line

The same import works without the window – for one file, a folder of print files or a capture:

```text
Plakette.exe import <file.zpl> [--output <target.plakette>] [--dpi 203|300|600] [--report]
Plakette.exe convert --batch <source folder> <target folder> [--recursive]
Plakette.exe capture [--port 9100] [--output <file.zpl>] [--import] [--dpi 203|300|600]
```

The report lists per file what was approximated or not taken (`--report`: everything). See [Command line › Import and capture](command-line.md#import-and-capture).

## Fallback: PDF or picture

When the old program cannot print through a label printer driver, or the import misses too much, rebuild the label on top of a picture of it:

1. Save the old label as a **PDF** (for example by printing it to a PDF printer) or as a **picture** (PNG, JPEG, BMP, GIF, TIFF, WebP).
2. In Plakette, choose ***Import PDF or image*** on the page *Start* (in the designer: *Import PDF*). The file becomes a new label of its size – from the page size of a PDF, from the resolution a picture states, otherwise 203 dpi with a note – with the picture on it; every page of a PDF becomes a label of its own. If the page is larger than the labels of your printer – a label printed on A4 –, choose the size and the section in the dialog [Label size](usage.md#pdf-pages-onto-your-labels).
3. Put texts, barcodes and other objects on the label where the picture shows them, then delete the picture.

See [Brother raster data and images](usage.md#import-of-raster-data-and-images) and [Limitations › Import of Brother raster data and images](limitations.md#import-of-brother-raster-data-and-images).

## What print data does not contain

Print data is the printed label: it contains the values of that print, not the logic behind them. Prompts, counters, date fields, formulas and database connections of the old template have to be set up again in Plakette – see [Variables and placeholders](usage.md#variables-and-placeholders), [Databases](usage.md#databases) and [Saved data sources](usage.md#saved-data-sources). What the printer language itself keeps in the print data is taken over as variables and counters: ZPL stored formats, EPL2 variables, counters and stored forms, CPCL and TSPL counters.
