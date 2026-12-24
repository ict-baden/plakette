<!-- SPDX-License-Identifier: MIT -->
# Supported printers

Plakette prints **without special drivers** in the printers' own languages – ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL raster and Brother P-touch raster, plus the ZPL and DPL emulations of other manufacturers – and on **every other printer** through its system driver (raster). Everything is written from the manufacturers' public programming manuals and data sheets; Plakette uses no manufacturer software, drivers, logos or pictures. Manufacturer names appear only to say which devices a family describes.

The app shows the same overview, with symbols for the kind of printer, the media and the connections, : ***Start › New label › All supported printers …*** and ***Printers › Add printer › All supported printers …***. The families are derived from the printer languages and the printer profiles (`src/Plakette.Core/Devices/PrinterFamilies.cs`); every language and every profile belongs to exactly one family.

Every language is checked against the preview, golden files and independent reference readers written from the public manuals. Where a manual leaves a detail open, Plakette's reading is listed in [limitations](limitations.md) and the matching check in the [hardware test plan](hardware-test-plan.md).

## Overview

| Kind of printer | Family | Manufacturer | Languages | Media | Connection | Resolutions |
|---|---|---|---|---|---|---|
| Industrial label printer | [Zebra ZPL](#zpl) | Zebra | ZPL | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Industrial label printer | [cab](#cab) | cab | cab JScript, ZPL (emulation) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Industrial label printer | [Honeywell / Datamax](#honeywell) | Honeywell (Datamax) | DPL, ZPL (ZSim) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Industrial label printer | [SATO](#sato) | SATO | SBPL, ZPL (SZPL) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Industrial label printer | [Toshiba BA400](#toshiba) | Toshiba | ZPL (emulation) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Industrial label printer | [Printronix T4000](#printronix) | Printronix | ZPL (ZGL) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Desktop label printer | [Zebra EPL2](#epl) | Zebra | EPL2 | labels on a liner | USB/system queue, network, file, serial | 203, 300 dpi |
| Desktop label printer | [TSC TSPL](#tspl) | TSC, Xprinter/MFLabel | TSPL | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Desktop label printer | [Brother TD/RJ](#brother-td) | Brother | ZPL (P-touch Template mode) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Desktop label printer | [Bixolon](#bixolon) | Bixolon | ZPL (BPL-Z) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Desktop label printer | [Godex](#godex) | Godex | ZPL (GZPL) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Desktop label printer | [Citizen](#citizen) | Citizen | ZPL (emulation) | labels on a liner | USB/system queue, network, file, serial | 203, 300, 600 dpi |
| Label roll printer | [Brother QL](#brother-ql) | Brother | Brother QL raster | continuous rolls and die-cut labels | USB/system queue, network, file | 300 dpi |
| Tape labeller | [Brother P-touch](#brother-pt) | Brother | Brother P-touch raster | laminated tape (TZe) | USB/system queue, file | 180 dpi |
| Mobile and receipt printer | [Mobile ZPL/CPCL](#mobile) | Zebra | CPCL, ZPL | labels on a liner, receipts | USB/system queue, network, file, serial | 203 dpi |
| Office and system printer | [Office printer](#office) | all manufacturers (driver) | raster (through the driver) | label sheets and paper | USB/system queue, file (PDF) | 203, 300, 600 dpi |

## Industrial label printers

<a id="zpl"></a>
### Zebra ZPL

ZPL label printers with print widths of 4, 6 and 8 inches – Plakette's home language: printer fonts, barcodes as printer elements, RFID, printer counters, status query. Connect by USB (the manufacturer's driver or *Generic / Text Only*, then choose the queue) or by network (port 9100). Profiles: *ZPL label printer, 4 inch (104 mm)*, *6 inch (168 mm)*, *8 inch (216 mm)*. Details: [ZPL output](zpl-output.md).

<a id="cab"></a>
### cab

SQUIX, MACH 4S, EOS and other cab printers in **cab JScript** (profiles for print widths of 2, 4, 6 and 8 inches), or in their **ZPL emulation** (profile *cab – ZPL emulation*, checked against cab's public command list). Network (port 9100) or the queue of the cab driver; for the emulation, switch the printer's interface to ZPL first. See [usage › cab JScript](usage.md#cab-jscript) and [usage › Emulation profiles](usage.md#emulation-profiles).

<a id="honeywell"></a>
### Honeywell / Datamax

Datamax and Honeywell printers in **DPL**, or in the **DSim** (DPL) and **ZSim** (ZPL) emulations. Network (port 9100) or a queue with a raw driver.

<a id="sato"></a>
### SATO

SATO printers in **SBPL**, or in the **SZPL** emulation (profile *SATO – SZPL (ZPL emulation)*).

<a id="toshiba"></a>
### Toshiba BA400

The Toshiba BA400 series in its **ZPL emulation**. Set the printer to the emulation, then connect by network or a raw queue.

<a id="printronix"></a>
### Printronix T4000

The Printronix T4000 in the **ZGL** (ZPL) emulation.

## Desktop label printers

<a id="epl"></a>
### Zebra EPL2

Older Zebra desktop printers with **EPL2**. A queue with a raw driver or network port 9100, then the language *EPL2* on the printer card. Existing EPL2 files (`.epl`, `.prn`, stored forms) can be imported as labels – see [Importing printer data](#import).

<a id="tspl"></a>
### TSC TSPL

TSC desktop and industrial printers with **TSPL/TSPL2**. A queue with the TSC driver gets *TSPL* suggested from its name. Existing TSPL files (`.tspl`, `.prn`) can be imported as labels – see [Importing printer data](#import).

**Xprinter / MFLabel** (for example the XP-DT426B, also sold as MFLabel DT426B: direct thermal, 203 dpi, up to 108 mm print width, USB). According to the data sheet it speaks TSPL as its own language and imitates EPL, ZPL and DPL. Plakette recognises the manufacturer *Xprinter* or *MFLABEL* that the printer reports over USB and suggests *TSPL*. ZPL also prints (tested with 100 × 200 mm through a queue on macOS); which language prints best – umlauts, barcodes, gap calibration – is still open in the [hardware test plan](hardware-test-plan.md#21--xprinter--mflabel-xp-dt426b). On macOS and Linux it is set up with ***Set up*** on the page *Printers* ([USB printers without a queue](platform-linux.md#usb-printers-without-a-queue)). Other low-cost 4-inch printers (Munbyn, Rollo, HPRT, iDPRT, other Xprinter models) often speak TSPL as well, but are not recognised yet: choose *TSPL* on the printer card.

<a id="brother-td"></a>
### Brother TD/RJ

Brother TD-2, TD-4 and RJ in **P-touch Template mode with ZPL II emulation** (profile *Brother TD/RJ – ZPL emulation*; every job is checked against Brother's public command list).

<a id="bixolon"></a>
### Bixolon

Bixolon desktop printers in the **BPL-Z** emulation.

<a id="godex"></a>
### Godex

Godex desktop printers in the **GZPL** emulation (automatic switching or set to GZPL).

<a id="citizen"></a>
### Citizen

Citizen desktop printers in their **ZPL emulation**.

## Label roll printers

<a id="brother-ql"></a>
### Brother QL

QL-800, QL-810W and QL-820NWB in **Brother QL raster**: continuous tape 12, 29, 38, 50, 54 and 62 mm (any length from 12.7 mm) and the die-cut labels of the media table, always at 300 dpi. USB through the Brother driver (a driver name with *Brother QL* gets the language suggested), the QL-810W/820NWB also by network (port 9100). See [usage › Brother QL raster](usage.md#brother-ql-raster). **Import:** QL raster data (`.bin`, for example from print to file) opens as a label with the printed picture, the medium and the cutting – see [usage › Brother raster data and images](usage.md#import-of-raster-data-and-images).

## Tape labellers

<a id="brother-pt"></a>
### Brother P-touch

The PT-P710BT in **Brother P-touch raster** on laminated TZe tape 6, 9, 12, 18 and 24 mm, at the printer's 180 dpi. The **label height is the tape width**, the **label width is the length** along the tape (5 to 400 mm). Connect it by USB and install Brother's driver; adding the queue *Brother PT-P710BT* on the page *Printers* sets the language and the profile automatically. In the designer the label lies on a tape strip; the chip above the work surface switches the tape width and the length, and the tape colour of the view (printing is always black). See [usage › Brother P-touch raster](usage.md#brother-p-touch-raster). **Import:** P-touch raster data (`.bin`) opens as a label with the printed picture, the tape width, the length and the cutting – see [usage › Brother raster data and images](usage.md#import-of-raster-data-and-images).

## Mobile and receipt printers

<a id="mobile"></a>
### Mobile ZPL/CPCL

Mobile ZPL and CPCL printers of 3 and 4 inches for labels and receipts (profiles *ZPL mobile printer, 3 inch (72 mm)* and *CPCL mobile printer, 4 inch*). Bluetooth or USB as a system queue or serial port, or Wi-Fi on port 9100. Existing CPCL files (`.cpcl`, `.prn`) can be imported as labels – see [Importing printer data](#import).

## Office and system printers

<a id="office"></a>
### Office printer

Any printer with a system driver – laser, inkjet, also label printers without a language of their own: Plakette prints the label as an image (**raster**) through the driver, including A4 and Letter label sheets from the label catalog, and writes PDF when printing to a file. See [how it works](how-it-works.md).

<a id="import"></a>
## Importing printer data

Besides printing, Plakette reads existing printer data back into editable labels – *Open label*, dragging onto the window, *Convert old templates*, `import`/`convert --batch` on the command line and the AI tool `label_import`. `.prn` and `.txt` files are recognised by their content; ZPL stays the default for `^XA`. See also [usage](usage.md#print-files-of-other-printer-languages).

| Language | Extensions | What becomes of it |
|---|---|---|
| ZPL | `.zpl`, `.prn`, `.txt` | texts, barcodes, graphics, shapes, stored formats and their recalls, serial numbers ([usage](usage.md#start)) |
| EPL2 | `.epl`, `.prn`, `.txt` | texts in the built-in fonts, 1D and 2D barcodes, lines, boxes, graphics (`GW`), size, gap/black mark, darkness, speed, quantity, variables, counters, stored forms with their values |
| CPCL | `.cpcl`, `.prn`, `.txt` | one label per session: texts, 1D barcodes, QR and PDF417, lines, boxes, inverse lines, graphics (`EG`, `CG`), page width and height, media, contrast, speed, quantity, `COUNT` counters |
| TSPL/TSPL2 | `.tspl`, `.prn`, `.txt` | texts and text blocks, 1D barcodes, QR, Data Matrix, PDF417, Aztec, MaxiCode, bars, boxes, circles, ellipses, diagonals, reverse and erased areas, graphics (`BITMAP`), size, gap/black mark, density, speed, direction, quantity, counters |
| DPL | `.dpl`, `.prn`, `.txt` | texts (fonts 0–9), barcodes incl. DataMatrix/QR/Aztec, lines and boxes, images loaded with `<STX>I` (BMP, PCX), continuous length, sensor, heat, quantity, cutter, increments (recognised by first command `<STX>` + letter) |
| SBPL | `.sbpl`, `.prn`, `.txt` | texts (fonts U, S, M, XU, XS, XM, XB, XL, WB, WL, OA, OB), barcodes incl. PDF417/MaxiCode/Postnet, lines and boxes, reverse areas, graphics (hex, binary, PCX), media size, darkness, speed, quantity, cutter, sequential numbering (recognised by `<ESC>A` at the start (also inside STX/ETX)) |
| cab JScript | `.jscript`, `.prn`, `.txt` | texts, barcodes (names and old short codes), lines, rectangles, circles and ellipses, images (BMP, PNG, GIF, PCX), label size and sensor, speed and heat, peel-off, cutter, rotation by 180°, quantity (recognised by `d TYPE;name` with image data, or `J`/`m` with `S` or fields) |

The imported label is bound to the language of the file. Printer fonts become Plakette's printer font of the same size; what is approximated or not taken is listed in the import report and in [limitations](limitations.md#import-of-epl2-cpcl-and-tspl) and [limitations › DPL, SBPL and cab JScript](limitations.md#import-of-dpl-sbpl-and-cab-jscript).

## Not supported yet

ESC/POS receipt printers (Epson TM series), Toshiba TPCL, Bixolon SLCS, Honeywell Fingerprint/DP, Intermec IPL, Godex EZPL, Printronix PGL and the P-touch Template mode of Brother printers are not built – most of these devices also speak one of the emulations above. Other P-touch models than the PT-P710BT print through their driver (raster). See [limitations](limitations.md).
