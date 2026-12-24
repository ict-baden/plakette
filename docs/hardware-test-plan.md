<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Hardware test plan</sub>

# Hardware test plan

Plakette's output is checked in the tests against golden files, against its own import and against independent readers that rebuild the encoded data from the printer data using only the public programming manuals (`tests/Plakette.Tests/Zpl/Independent`, `tests/Plakette.Tests/Printing/Languages/Independent`). This plan lists the checks on printers that complement these tests, in order of risk: probability of a difference × damage (wrong data > unreadable > shifted).

## Equipment and method

- Printers: one 203 dpi (8 dots/mm), one 300 dpi (12 dots/mm) and, if available, one 600 dpi (24 dots/mm) ZPL printer; for test 7 an RFID printer (UHF Gen 2), ideally one model that supports memory bank `A` of `^RF` (auto-adjust PC bits; the reference names only some newer models) and one without.
- A hand scanner set to *transmit AIM ID* and *transmit control characters* (or a scanner app showing them), and where possible a barcode verifier (ISO/IEC 15416 for linear, 15415 for 2D codes).
- A steel ruler (0.5 mm) and a magnifier or a scanned image of the label at 600 dpi or more.
- Send the ZPL raw (Plakette → *Save as ZPL* and copy to the printer, or the snippets below via `nc printer 9100` / a raw queue). Snippets are complete formats; `^CI28` is always on, as in Plakette.

For each test write down: printer model and firmware (`~HI`), dpi, what was scanned or measured, and pass/fail. Report failures with the ZPL and a photo or scan.

## 1 · Code 128 code sets and special characters

Plakette sends code sets A and C as digit pairs, B as characters, `>` as `>0`, `^` as `><`, `~` as `>=`, DEL as `>1`; the character after Shift (`>4`) in the other code set (A: digit pair, B: character).

```text
^XA^CI28
^FO40,40^BY2^BCN,80,Y,N,N,N^FD>9333435171819^FS
^FO40,160^BY2^BCN,80,Y,N,N,N^FD>:AB>0CD><EF>=GH^FS
^FO40,280^BY2^BCN,80,Y,N,N,N^FD>:AB>473CD^FS
^FO40,400^BY2^BCN,80,Y,N,N,N^FD>9333435>4xy^FS
^XZ
```

Expected scans: `ABC123`; `AB>CD^EF~GH`; `AB` TAB `CD`; `ABC` then `x` and – after the shifted character, back in code set A – `y` is invalid (the printer should reject or drop it; note what happens). Then print a Plakette label with type *Code 128-A* content `ABC123`, type *Code 128* content `AB<TAB>CD>x` and a manual Code 128 `>9333435>4c33`, and compare the scans and the bar width in dots with the preview.

**Pass:** every scan equals the content; widths equal the preview.

## 2 · Field block line breaks and backslashes (ZPL-003, ZPL-012)

Plakette sends field blocks with `^FH_` (underscore as hex indicator) so that `\&` reaches `^FB`; a backslash in a field block is sent as a graphic.

```text
^XA^CI28
^FO40,40^A0N,30,30^FB500,3,0,L,0^FH\^FDLine one\&Line two^FS
^FO40,160^A0N,30,30^FB500,3,0,L,0^FH_^FDLine one\&Line two_5F^FS
^FO40,280^A0N,30,30^FB500,3,0,L,0^FDLine one\&Line two^FS
^FO40,400^A0N,30,30^FB500,3,0,L,0^FH_^FDa\\b and a\b^FS
^XZ
```

Expected: block 1 is the old output (probably one line with a visible `&`); blocks 2 and 3 two lines (`Line two_` with an underscore); block 4: whether `\\` prints a backslash under `^CI28` (the reference says only under `^CI13`) and whether a single `\` disappears.

**Pass:** blocks 2 and 3 two lines. If block 4 prints `a\b` for `\\`, the graphic fallback for backslashes could be relaxed later.

## 3 · Printer counter with prefix and suffix (ZPL-005)

```text
^XA^CI28
^FO40,40^A0N,40,40^FDA-000041-Z^SF%%DDDDDD%%,100^FS
^FO40,100^A0N,40,40^FDA-000041-Z^SF%%DDDDDD%%,1^FS
^FO40,160^A0N,40,40^SN000041,1,Y^FS
^FO40,220^A0N,40,40^FD00FE^SFHHHH,1^FS
^PQ3,0,2,Y
^XZ
```

Expected on labels 1–6 (replicates 2): line 1 `A-000041-Z`, `…41…`, `…42…`, `…42…`, `…43…`, `…43…`; line 2 the old output (no counting); line 3 `000041` … `000043`; line 4 `00FE`, `00FF`, `0100`. Then print a Plakette label with a printer counter with prefix and suffix, quantity 3.

**Pass:** line 1, 3 and 4 count; Plakette's label counts.

## 4 · MaxiCode modes 2 and 3 (ZPL-004, ZPL-018)

Mode 2 is sent as a printer command only with a 9-digit postal code; mode 3 pads the postal code with spaces to six characters.

```text
^XA^CI28
^FO40,40^BD2,1,1^FH_^FD001840152382802[)>_1E01_1D961Z00004951_1DUPSN_1E_04^FS
^FO400,40^BD3,1,1^FH_^FD06627676131 [)>_1E01_1D961Z00004951_1DUPSN_1E_04^FS
^FO40,400^BD4,1,1^FDPLAKETTE MAXICODE^FS
^XZ
```

Expected: both structured symbols read back (postal code `152382802` resp. `76131` with or without the trailing space – note which), mode 4 reads `PLAKETTE MAXICODE`. Measure the symbol size (nominal 28.14 × 26.91 mm; the preview draws that size, an emulator drew about 25 × 24 mm at 203 dpi).

**Pass:** all three read; size noted for the MaxiCode limitation.

## 5 · Rotated field blocks (ZPL-006)

Plakette now sends a rotated text box at the origin of its bounding box (the printer is expected to put the first line at the right edge for `R`, at the bottom for `I`, at the left for `B`).

```text
^XA^CI28
^FO200,100^A0R,30,30^FB300,3,0,L,0^FH_^FDone\&two\&three^FS
^FO400,100^A0I,30,30^FB300,3,0,L,0^FH_^FDone\&two\&three^FS
^FO600,100^A0B,30,30^FB300,3,0,L,0^FH_^FDone\&two^FS
^FO200,500^A0R,30,30^FB300,4,0,L,0^FH_^FDone\&two^FS
^XZ
```

Mark `^FO` on the printout (or print a 2-dot cross `^GB` at each origin) and measure where the first line lies. Repeat with a bitmap font (`^ADR,36,20`). Then print a Plakette label with a 3-line text box in each rotation and compare with the preview.

**Pass:** the block's bounding box starts at `^FO` in all orientations, including `b` larger than the number of lines.

## 6 · Dots per millimetre at 300 and 600 dpi (ZPL-009)

Since 0.2 Plakette computes 8/12/24 dots per mm (203/300/600 dpi heads are 203.2/304.8/609.6 dpi). A 100 × 70 mm label at 300 dpi is `^PW1200 ^LL840`.

Print from Plakette at 300 and 600 dpi: a 100 × 70 mm label with a 0.5 mm frame and a horizontal 100 mm line; and the same at 203 dpi. Check gap detection with the new `^LL`.

**Pass:** the line is 100.0 mm ± 0.2 mm on all printers, the frame sits on the label edges, the gap is detected.

## 7 · RFID EPC length and PC bits (ZPL-010)

Plakette writes a whole EPC (start block 0) with `^RFW,H,,,E` for exactly 96 bits and `^RFW,H,,,A` (auto-adjust PC bits) for other lengths; a later start block still goes via bank 1 (`^RFW,H,{2+start},n,1`).

```text
^XA^CI28^RS8^RFW,H,,,E^FD3034257BF7194E4000001A85^FS^XZ
^XA^CI28^RS8^RFW,H,,,A^FD3034257BF7194E4000001A8500000000^FS^XZ
^XA^CI28^RS8^RFW,H,2,16,1^FD3034257BF7194E4000001A8500000000^FS^XZ
```

Read each tag with a hand reader: EPC and the length in the PC word. Repeat on a tag that was 128 bits before (96-bit write) and on a printer without `A` support (expect an error or VOID – note which). Also: access and kill password (`^RFW,H,P`), `^RLM`/`^RLB`, `^RS` with `F`/`B` position and VOID length, Read & Print `^RFR,H,,,E` with `^FN`.

**Pass:** the reader shows exactly the written EPC with the matching PC length; behaviour without `A` support documented.

## 8 · QR origin, EAN/UPC, ITF-14 (ZPL-011)

- QR code from Plakette at 203 and 300 dpi (`^BY…,10` and a field origin 10 dots higher): the symbol must sit where the preview shows it.
- EAN-13 and UPC-A with human-readable line: guard bars must not be doubled; EAN-13 + 5 add-on (`^BS`).
- ITF-14 with bearer frame: Plakette now always puts the 10 X quiet zone inside the bearer bars. Scan and, if possible, verify (grade).

**Pass:** positions as in the preview, ITF-14 reads with grade C or better.

## 9 · Wide-to-narrow ratio and font metrics (ZPL-008, ZPL-013, ZPL-017)

- Code 39 and Interleaved 2 of 5 with module 2 and 3 and ratio 2.2, 2.4, 2.55: Plakette now truncates the wide element (ratio rounded to 0.1 × module, cut to whole dots) and sends the smallest ratio that gives that width. Measure the barcode width in dots (scan at 600 dpi) and compare with the preview.
- Font 0 (`^A0`): width of `Font0 3mm`, cap height and baseline at 203/300/600 dpi; a justified paragraph and an auto-fit text field: line breaks and chosen size against the preview.
- Bitmap fonts E and H at 600 dpi: character cell size (the reference gives the 300 dpi matrix but 3.47 mm / 2.54 mm character sizes).

**Pass:** barcode widths equal the preview; font measurements recorded for calibrating the preview.

## 10 · Cutter, modes, store/recall, stored graphics (ZPL-016, ZPL-019, ZPL-020)

- `^MMC` with `^PQ6,3,1,Y` (cut after every 3 labels), `^XB` blocks, cut at the end of the job; `^MMD` (delayed cut): the last label is cut only after `~JK` – Plakette does not send `~JK`; pause `^PQ…,N`; `^PP`/`^PH` at the end of a batch.
- Store/recall: store a format with umlauts in a variable field, recall it with `^FN1^FH\^FDÄöü€^FS` and with a field-block field (`^FH_`): the recalled value must print correctly (does `^CI28` of the stored format apply to the recalled data?).
- `~DG` to `E:`: Plakette sends the graphic with every job; check that this does not wear the flash noticeably (flash write counter in `~HQES` if available) – otherwise download only on request.

**Pass:** cuts and pauses where expected, recalled text correct.

## 11 · cab JScript

Plakette sends the whole label as one monochrome BMP (`d BMP;PLKnnnnn`, data between `ESC .` with every `ESC` doubled, CR LF afterwards), then per block `m m`, `J`, `H` (only with a speed), `S`, `C` (only when cutting), `P` (only when peeling), `I 0,0,0;PLKnnnnn`, `A n` and `e IMG;PLKnnnnn`. Use a cab printer of each head width at hand (SQUIX 4/4.3, if possible SQUIX 2/6.3/8.3, a MACH 4S or EOS), set to JScript on the interface. Print from Plakette and also save the job with *Save printer data* (`.jscript`) to compare. Each finding names the point in `docs/limitations.md` › *cab JScript*.

| # | Step | Expected | Fallback if it fails |
|---|---|---|---|
| 11.1 | **mm rounding and BMP scaling:** a 100 × 50 mm label with a 0.5 mm frame and a 100 mm horizontal line at 300 and 600 dpi (and 203 dpi on a SQUIX 4.3). | Line 100.0 mm ± 0.2 mm, frame on the label edges, no rescaling (dots crisp). The printer accepts four decimals in `S`. | Send fewer decimals or the size in dots via the resolution of the header; adjust `BitmapFormats.PixelsPerMeter` if the printer scales by the header. |
| 11.2 | **Order `H` / `S` / no `O`:** label with speed 4 in/s and darkness 20, then the same with `H` after `S` (edit the `.jscript` file). | Both print alike; speed and heat as set. | Move `H` after `S` in `JscriptWriter`. |
| 11.3 | **Heat mapping:** darkness 0, 15, 30 at the same speed. | Visibly lighter at 0, darker at 30, no error on the display; speed rounded by the printer without error. | Change the mapping (e.g. a smaller range) and document it. |
| 11.4 | **Image erased after `A`:** quantity 3 with a counter (three blocks), and one block with 50 copies. | Every label prints completely; no missing or blank labels at the end of a block. | Erase each image only before the next one is loaded (deviation in the contract). |
| 11.5 | **`ESC s` during printing:** query *Query printer* while 200 labels print; also open the head and take out the material. | Answers `Y-…Y` while printing, then the error letter (`D`, `P` …) with the translated message; a print is refused while the printer reports an error or is offline. | Skip the query after sending if answers are unreliable while printing. |
| 11.6 | **Black mark `l2`:** material with black marks on the back, then on the front. | `l2` detects marks on the back; note the behaviour with marks on the front. | Offer `l0` for marks on top (needs a model change, deviation). |
| 11.7 | **`C e` together with `C n`:** cutter, *cut every 4* with *cut after the last label*, 5 labels. | Cuts after label 4 and after label 5, no error on the display. | Send only `C n` and document that the rest is not cut. |
| 11.8 | **Block size 9,999:** 10,000 labels without counter (two commands `A 9999`, `A 1`), cutter *at the end of the job*. | All labels print; one cut only after the last label. | Lower the block size; it is a constant in `JscriptWriter`. |
| 11.9 | **Peel-off and cutter print mode:** *Peel off* with a peel sensor; *Cutter* without cutter settings. | Printer stops after each label until it is taken; cuts after every label. | Document the behaviour; adjust the commands. |
| 11.10 | **Status letters:** provoke paper out (`P`), ribbon out (`F`), head open (`D`), and offline. | Message on the card and in the print refusal in the language of the interface, raw answer readable. | Correct the table in `JscriptStatusProtocol` from the manual. |

**Pass:** 11.1 … 11.10 as expected on at least one 4-inch printer at 300 dpi; findings with model and firmware in `docs/limitations.md`, and `ProfileNotes.NotCheckedOnHardware` removed only for the checked families.

## 12 · Brother QL raster

Plakette writes the raster commands of Brother's public *Raster Command Reference QL-800/810W/820NWB*, version 1.01 (see [limitations](limitations.md#brother-ql-raster)). Equipment: a QL-800, QL-810W or QL-820NWB with a 62 mm continuous roll, a 29 × 90 mm die-cut roll and, if available, a 12 mm continuous roll. Write down the model, the firmware (printer settings report) and the roll for each test.

How to send: set up the printer in Plakette with the language *Brother QL raster*, as a network printer (port 9100) or as a system queue on the printer's own driver; Plakette sends raw data in both cases. Alternatively, save the printer data as `.bin` and copy the file raw to the printer. All test labels have a 0.5 mm frame 4 mm inside the edge, the text *QL* at the top left and a line near the bottom.

1. **Orientation and mirroring.** Print a 62 × 40 mm continuous label with the text `QL 123` and an arrow (a symbol) pointing up at the top left.
   *Expected:* the label comes out with its top edge first, the text reads normally (not mirrored) and sits at the top left.
   *Finding:* the bit order of a raster line, the direction of the raster lines.
   *Fallback:* if the text is mirrored, reverse the bits of every line; if it is upside down, reverse the order of the lines. Either way, change the reading in the code comment of `BrotherQlWriter` and in the reference readers.
2. **Margin pins on narrow media.** Print a 12 × 30 mm continuous label and a 29 × 90 mm die-cut label, each with the frame 4 mm inside the edge.
   *Expected:* the whole frame is on the tape, with the same distance to both edges as in the preview (±0.3 mm).
   *Finding:* the number of left and right margin pins from §2.3.5.
   *Fallback:* if the frame is cut off at one side, swap the left and right margin pins in `BrotherQlMedia`.
3. **Polarity.** Covered by step 1.
   *Expected:* the frame is black on white, not white on black.
   *Fallback:* invert the raster bits.
4. **Length of continuous labels.** Print three 62 × 40 mm continuous labels with *At the end of the job*, and one 62 × 12.7 mm label.
   *Expected:* every piece is 40.0 mm ± 0.5 mm (12.7 mm for the short one), the frame is 4 mm from the cut edges, and nothing is printed in the first and last 3 mm.
   *Finding:* whether the feed set by `ESC i d` (35 dots) is part of the label length.
   *Fallback:* if every piece is 6 mm longer, send the full label length as raster lines; the feed then lies outside the label. Write it down as a deviation.
5. **Position on die-cut labels.** Print a 29 × 90 mm die-cut label and a 62 × 29 mm die-cut label (if available).
   *Expected:* the frame sits 4 mm inside the die-cut edge on all four sides (±0.5 mm), and the next label starts at its own die-cut edge.
   *Finding:* the length offset of 35 dots at the top.
6. **Cutting.**
   - Print 4 labels with *Every 2 labels*. *Expected:* cut after labels 2 and 4.
   - Print 5 labels with *Every 3 labels* and *Cut after the last label* switched off. *Expected:* cut after label 3 only, the last label stays on the roll.
   - Print 2 labels with *At the end of the job*. *Expected:* exactly one cut, after label 2.
   - Print 2 labels without a cutter. *Expected:* no cut at all.
   *Finding:* auto cut (`ESC i M`), `ESC i A` counting across pages, *cut at end* (`ESC i K`) with and without auto cut. With *Every 2 labels* and *Cut after the last label* (the default) Plakette sets *cut at end* even though label 4 is also the second label of its pair; the printer must cut once after label 4, not twice.
   *Fallback:* if the printer cuts twice after the last label, set *cut at end* only when the quantity is not a multiple of n, in `BrotherQlWriter` and in the cross-check of the reference reader.
7. **Several labels in one job, with a counter.** Print 3 labels with the counter `QL {N}`. *Expected:* `QL 1`, `QL 2`, `QL 3` in this order, without blank labels in between.
   *Finding:* the print command `0Ch` between pages and `1Ah` after the last page.
8. **Round labels** (if available): print a 24 mm round label with a circle of 18 mm. *Expected:* the circle is centred on the label.
9. **62 × 60 and 62 × 75 mm die-cut labels** (if available): print one label of each with the frame 4 mm inside the edge.
   *Expected:* the printer accepts the job without a media error (the lengths 60 and 75 mm in `ESC i z` are not in the status table of the reference), and the whole frame sits 4 mm inside the die-cut edge on all four sides (±0.5 mm).
   *Finding:* whether the media length 60/75 mm is accepted; the margin pins (12 / 696 / 12, taken from the other 62 mm media).
   *Fallback:* if the printer reports a media error, send these labels without the length flag (`ESC i z` n1 = 86h, n4 = 0) or remove them from `BrotherQlMedia`; if the frame is cut off at one side, correct the margin pins. Write it down as a deviation.
10. **Test label.** On the page *Printers*, press *Print test label* with the 62 mm continuous roll loaded.
   *Expected:* a 31 mm piece with the frame, title, printer name, dpi, time and barcode, all inside the printable area.
11. **Wrong roll.** Load the 29 mm die-cut roll and print a 62 mm continuous label. *Expected:* the printer refuses the job with a media error, and nothing is printed. Plakette cannot query the status and reports the job as sent; write down what the printer shows.

**Pass:** steps 1 to 7 as expected on at least one of the three models. After that, the flag `NotCheckedOnHardware` can be removed for this model in `PrinterProfiles.BrotherQl.cs` and the open points in `limitations.md` closed.

## 13 · Emulation profiles

The emulation profiles (`cab-zpl`, `honeywell-zsim`, `honeywell-dsim`, `brother-td-zpl`, `bixolon-bplz`, `godex-gzpl`, `citizen-zpl`, `toshiba-ba400-zpl`, `sato-szpl`, `printronix-zgl`) are built only from public documents. For each profile with a printer at hand: set up the printer in Plakette with the profile, switch the printer to the emulation as the note on the card says, and print the test label of the card and a label with text (font 0 and a TrueType font), a line, a frame, a dashed ellipse (graphic), Code 128, EAN-13, QR code and Data Matrix, at the printer's resolution.

**For every profile – pass:** all objects print at the positions of the preview; native barcodes scan with the content of the preview; the graphic (`^GFA`, uncompressed) prints; nothing prints as plain text (that would mean the emulation is not switched on). Record every object that is missing or different, and every warning Plakette showed.

**13.1 cab-zpl** (SQUIX or another X4 printer, firmware ≥ 5.35, interpreter of the interface set to ZPL):

- Status: *Query printer* and printing with the status check on, once in a normal state and once with the cover open or without media. **Pass:** the state is read correctly (`~HS`), or Plakette reports it as unknown – never as a false error that blocks printing.
- Print modes: a label with print mode *kiosk* and one with *delayed cut* (Plakette warns that cab uses `T` and `C`). **Pass:** the printer behaves as the manual says.
- Speed 2, 4 and 6 ips: the printer runs at 50, 100 and 150 mm/s (cab's table); darkness 10 and 25.
- A label from firmware older than 5.35 or an X2/X3 printer: **expected** to fail – the note on the card sends those to cab JScript.

**13.2 brother-td-zpl** (TD-4 or TD-2 in P-touch Template mode):

- A label with speed 4 ips: **pass** when it prints at the printer's own speed (no `^PR` in the job, warning shown).
- QR code and UPC-A without human-readable line: scan both; note whether the guard bars of UPC-A are longer than the other bars.
- Status: as in 13.1.
- A label with a Plessey barcode, a PLANET barcode, a cutter or a batch pause: **expected** – the object or setting is left out by the printer and Plakette warned about it. A POSTNET barcode on the same printer: **pass** when it scans.

**13.3 Profiles without a public command list** (Honeywell ZSim, Bixolon BPL-Z, Godex GZPL, Citizen, Toshiba BA400, SATO SZPL, Printronix ZGL): the common test above. Additionally Code 39, Interleaved 2 of 5, PDF417 and Aztec; and a label with darkness and speed. **Pass:** as above; differences go into `limitations.md` with the model and firmware.

**13.4 honeywell-dsim** (DSim): the DPL test label of section 14. **Pass:** as for the DPL family.

**Fallback:** if a profile prints wrongly in a way Plakette could avoid (for example a setting the printer misreads), the profile gets the setting in its omitted settings or a restriction, as a deviation with the evidence from this test.

## 14 · EPL2/CPCL/TSPL/DPL/SBPL assumptions

The writers of the five languages from 0.2 were corrected in 0.3 against the public manuals, and independent reference readers check their output dot for dot against the preview (see [limitations](limitations.md#independent-reference-readers--02-languages)). What follows are the points that only a printer can settle: readings where the manuals are silent, and DPL/SBPL points where only third-party copies of the manufacturer's reference were available. For each language use one printer at hand at 203 dpi (and 300 dpi if available), set to that language. Print from Plakette and also save the job with *Save printer data* to compare. Write down the model and firmware for each step.

Test labels: **A** – 40 × 20 mm, a filled 3 × 2 mm rectangle at the top left corner (0, 0), a 0.5 mm frame 1 mm inside the edge, a 0.1 mm line, the text *AB* and a Code 128; **B** – the same with offset 1 × 0.5 mm and *Rotate 180°*; **C** – 20.3 × 10.1 mm with the rectangle at (0, 0).

| # | Language | Step | Expected | Fallback if it fails |
|---|---|---|---|---|
| 14.1 | CPCL | **Row 0 and coordinates:** print A and C. | The rectangle starts at the top and left edge; frame and line have the preview's thickness (0.5 mm = 4 dots, 0.1 mm = 1 dot) and length; the vertical sides of the frame are as long as in the preview (`LINE x y x y+h−1 w−1`, end point included in X and Y); text and barcode (graphics, `EG`) line up with the frame exactly as in the preview. | If everything below row 0 is one row too low (row 0 is not blank but all coordinates count from row 1), send `LINE` without the row-0 `EG` and `EG` without Y + 1; if bars are one dot too long, send the end point exclusive. If only vertical bars are one dot too short, `LINE` has the compatibility rule of `BOX` (guide 6.5: “the Y coordinate used will be one less dot than the value specified”): send EndY one higher, as for `BOX`. Correct the CPCL reader in the same way (today it reads the end point as included in X and Y). |
| 14.2 | CPCL | **`CONTRAST` and `TONE`:** darkness 0, 20 and 30 (`CONTRAST` 0, 1, 2) with `print.tone` 0, then with a `TONE` set on the printer. | Visibly lighter at 0, darker at 30 while `TONE` is 0; with `TONE` ≠ 0 the printer's tone wins (as the guide says). | Document it; a `TONE` command would need a model change. |
| 14.3 | CPCL | **`SPEED` steps:** speed 2, 4 and 6 ips (`SPEED` 1, 3, 5). | The printer runs visibly slower at 2 and faster at 6; record mm/s per step. | Change the mapping in `CpclWriter` from the measured table. |
| 14.4 | CPCL | **Continuous media:** a 40 × 20 mm label on continuous media, quantity 3, after a job on gap media. | Three labels of 20 mm each, without blank feed between them (`JOURNAL`, no `FORM`). | Send `BAR-SENSE` in addition (the guide's recommendation for continuous media). |
| 14.5 | CPCL | **`PAGE-WIDTH` rounded up:** print C (`PAGE-WIDTH 168` for 162 dots). | The right edge of the rectangle and of the text is printed; nothing beyond the label edge. | Document it. |
| 14.6 | EPL2 | **Black mark with offset 0:** black-mark media, 3 labels (`Q160,B24,0`). The offset 0 is a reading: the *EPL Programming Guide* (Q, p. 139) says “Use only positive offset values” and does not name 0, and its examples write the offset without a comma as `+p3`. | The printer accepts `Q160,B24,0` (no command error, the job prints); each label starts at its mark, no drift over the three labels. | If the printer refuses `,0`, send `Q160,B24+0`, or else a small positive offset (`Q160,B24,1`). If the label is shifted by the mark, send a measured offset; document the media layout. |
| 14.7 | EPL2, TSPL | **Bit meaning and direction:** print A (`GW` and `BITMAP` with bit 0 = black; TSPL `BITMAP` in mode 1, OR, where the inverted bit meaning applies). | Black on white, not inverted; the top of the label leaves the printer first, as with ZPL without `^POI`. | Invert the graphic bits (`GW`, `BITMAP`), or send `ZB`/`DIRECTION 1`. |
| 14.8 | TSPL | **`SIZE` with decimals:** print C at 203 dpi (`SIZE 20.3 mm,10.13 mm`) and, on a 300 dpi printer, again (`SIZE 20.34 mm,10.1 mm`). At 300 dpi the TSPL manual contradicts itself (*Object Position Calculation*: note 1 says “300 DPI, 1mm=12 dots”, the example in note 2 computes “2 mm = 23.6 dots”, i.e. 11.8 dots per mm); Plakette uses 12 per mm. | 203 dpi: the label is 81 dots long and 162 dots wide. 300 dpi: 121 dots long and 244 dots wide (12 per mm). In both, content in the last dot row and column is printed, no extra feed. | Send the size in dots (`SIZE … dot`, firmware V6.27 EZ and later); at 300 dpi this is also the fallback if the printer uses 11.8 dots per mm (the label would be about 240 × 119 dots and the right and bottom edges lost). |
| 14.9 | DPL | **Image without `<SOH>D`:** print A on current firmware, over the network and, if available, over an 8-bit serial or parallel interface (the image goes as an 8-bit BMP with `<STX>IDB`). | The image prints; no garbage or partly executed commands (the BMP contains bytes 01h and 02h). | Send `<SOH>D` before `<STX>I` (E-Class manual); correct the reader option `DplSohRequired`. |
| 14.10 | DPL | **Origin and offset:** print B. | The content sits where the preview shows it, shifted by the offset and turned. | If the image sits at the wrong edge, check the origin (lower left in the DGL manual) and the image format `B` (flipped). |
| 14.11 | DPL | **Memory module `D` and BMP resolution:** print A at 300 dpi. | The printer accepts the module `D` and prints the image 1:1 (the BMP header says 203 dpi). | Use module `A`/`B` or set the resolution in the BMP header. |
| 14.12 | SBPL | **Position 0 and 1-dot lines:** print A. | The rectangle starts at the top and left edge (`<H>0000`/`<V>0000`), the 0.1 mm line (`<FW>01`) is printed. | If `<H>0`/`<V>0` or `<FW>01` give a command error, draw edge content and 1-dot lines as graphics (`<G>`), or shift by one dot if positions count from 1; switch off the reader options `SbplStartPointZero`/`SbplLineWidthOne`. |
| 14.13 | SBPL | **`<CS>` per model:** speed 10, 12 and 14 ips at 203 dpi on a CL4NX and, if available, a CL4NX Plus. | The CL4NX Plus prints at 14 ips; note whether the CL4NX refuses 12 and 14 (command error, old speed kept). | Limit `<CS>` per resolution to the CL4NX range (10/8/6) or add a profile per model. |
| 14.14 | SBPL | **Sensor type:** print A on gap, black-mark and continuous media. | The printer uses its own sensor setting (Plakette sends none); record what has to be set on the printer. | Document the printer settings; sending the sensor type needs the SBPL reference. |
| 14.15 | EPL2, TSPL, DPL, SBPL | **Darkness mapping:** darkness 0, 20 and 30 (`D`/`DENSITY` 0, 10, 15; `H` 00, 20, 30; `#E` 1, 4, 5). | Visibly lighter at 0, normal at 20, darker at 30, as on a ZPL printer with `~SD`. | Change the mapping in the writer and in the cross checks. |

| 14.16 | SBPL | **Graphic units:** print A (graphics with `<ESC>GH`, width and height in units of 8 dots). | The text and the barcode have the size of the preview, not 8 times wider or narrower. | Change the unit in `SbplWriter` and in the reader. |
| 14.17 | EPL2, TSPL | **Gap:** print A on gap media with a gap other than 3 mm (`Q…,24` / `GAP 3 mm,0 mm`). | The printer finds each label after calibration; no drift over 10 labels. | Document the calibration step; a gap setting would need a model change. |

**Pass:** 14.1–14.17 as expected for every language with a printer at hand; findings with model and firmware in `docs/limitations.md`.

## 15 · Further ZPL assumptions

Points of the ZPL output that are readings of the public ZPL programming guide and are not covered by tests 1–10.

| # | Step | Expected | Fallback if it fails |
|---|---|---|---|
| 15.1 | **`^GD` diagonal line:** a diagonal line of 0.5 mm, 20 mm long, rising and falling. | The line has the thickness and the end points of the preview (the parallelogram of `^GD` with the thickness measured horizontally). | Send the line as a graphic of the preview. |
| 15.2 | **White text as a mask:** white text on a black rectangle and on an image. | The text is printed white through what lies beneath (`^FR`), exactly where the preview shows it. | Send the area as one graphic. |
| 15.3 | **Compressed graphics on older firmware:** a label with an image and *Graphic compression* Z64 and ACS, on the oldest firmware at hand. | The image prints as in the preview. | Document the oldest firmware that works; choose *None* for older printers. |
| 15.4 | **Double-sided printing:** a label with a back side on a duplex printer. | Front and back each come from their own format, in the right order and on the same label. | Document the order the printer expects. |

**Pass:** 15.1–15.4 as expected; findings with model and firmware in `docs/limitations.md`.

## 16 · Brother P-touch raster (PT-P710BT)

Plakette writes the raster commands of Brother's public *Software Developer's Manual – Raster Command Reference PT-E550W/P750W/P710BT*, version 1.02 (see [limitations](limitations.md#brother-p-touch-raster)). Equipment: a PT-P710BT on USB with Brother's Windows driver (queue for example *Brother PT-P710BT* on `USB001`), a 12 mm TZe tape and, if available, a 24 mm and a 6 mm tape. Write down the firmware, the tape and the driver version for each test.

How to send: on the page *Printers*, add the system queue of the printer (it gets the language *Brother P-touch raster* and the family *Brother PT-P710BT* from its driver name) and print from Plakette; Plakette sends the job directly over USB (steps 13–17) or, with the switch *Send directly over USB* off, raw data to the queue (step 12). Alternatively, save the printer data as `.bin` and copy the file raw to the shared queue. Unless a step says otherwise, the labels are 50 mm long with a 0.3 mm frame 3 mm from the start and end and 1.5 mm from the edges of 12 mm tape, the text *PT* at the top left and a line near the bottom.

1. **Test label.** Load the 12 mm tape, leave *Test label tape* on the card at *12 mm tape* and press *Print test label*. If available, repeat with 6 mm and 24 mm tape, each chosen on the card.
   *Expected:* a piece of about 64 mm with the frame, the title, the printer name and the time (6 mm: frame and title; 9 mm: without the name), all on the tape and readable.
   *Finding:* the whole job (invalidate, `ESC i a`, `ESC i ! 00h`, `ESC i z`, TIFF lines, `1Ah`).
2. **Orientation and mirroring.** Print a 50 × 12 mm label with the text `PT 123` at the top left and an arrow (a symbol) pointing to the right.
   *Expected:* the text reads normally (not mirrored), sits at the start of the label that comes out first, and its top is at the top edge of the tape as the label is read.
   *Finding:* the order of the raster lines and the bit order of a line (first byte = top edge).
   *Fallback:* if the text is mirrored along the tape, reverse the order of the raster lines; if it is upside down or mirrored across the tape, reverse the bits of every line. Change the reading in the comment of `BrotherPtWriter`, in `BrotherPtReferenceReader` and in `limitations.md`.
3. **Polarity.** Covered by step 2. *Expected:* black on white. *Fallback:* invert the raster bits.
4. **Margins across the tape.** Print the frame label on 12 mm tape and, if available, on 6 mm and 24 mm tape (6 mm: frame 1 mm from the edges; 24 mm: 3.5 mm).
   *Expected:* the whole frame is on the tape, with the same distance to both edges as in the preview (±0.3 mm).
   *Finding:* the margin pins of §2.3.5 and the width offset of §2.3.2 (a).
   *Fallback:* if the frame is cut off at one edge, correct the pins in `BrotherPtMedia` and write it down as a deviation.
5. **Length.** Print three 50 mm labels with *Every n labels* = 1, and one 30 mm label.
   *Expected:* every piece is 50.0 mm ± 0.5 mm (30 mm for the short one), the frame is 3 mm from the cut edges.
   *Finding:* whether the margin of `ESC i d` (14 dots, 2 mm) lies inside the label length.
   *Fallback:* if every piece is 4 mm longer, send the full label length as raster lines; the margin then lies outside the label. Write it down as a deviation.
6. **Short label.** Print a 15 mm label. *Expected:* a piece of 24.5 mm. Write down where the frame sits on it.
7. **Cutting.**
   - 3 labels with *Every n labels* = 1. *Expected:* three separate pieces.
   - 2 labels with *At the end of the job*. *Expected:* one strip with both labels, cut after the second.
   - 2 labels without a cutter setting. *Expected:* as *At the end of the job*.
   - 2 labels with *Every n labels* = 1 and *Cut after the last label* switched off. *Expected:* the first label is cut off, the second stays in the printer until the next job (chain printing).
   *Finding:* auto cut (`ESC i M` 40h) and *no chain printing* (`ESC i K` 08h) with and without auto cut.
   *Fallback:* if *At the end of the job* does not cut, send auto cut on the last page only; write it down as a deviation.
8. **Several labels with a counter.** Print 3 labels with the counter `PT {N}`. *Expected:* `PT 1`, `PT 2`, `PT 3` in this order, no blank piece in between.
   *Finding:* `0Ch` between the pages and `1Ah` after the last one, `n9` of `ESC i z`.
9. **Rotation.** Print a 40 × 18 mm label (18 mm tape) with *Rotate 180°*. *Expected:* the content is upside down compared with step 2, the frame still 1.6 mm from the edges.
10. **Wrong tape.** Load the 24 mm tape and print a 12 mm label; then load the 12 mm tape and print a 24 mm label. *Open:* Plakette sends only the width as valid in `ESC i z` (84h); the manual promises an error status only when kind, width and length are all valid. Write down whether the printer refuses the job, shows an error or prints (and where on the tape). Plakette reports the job as sent either way.
   *Fallback:* if the printer prints on the wrong tape, consider setting the kind and length flags as well (`ESC i z` n1) and write it down as a deviation.
11. **Status notifications.** After the tests, print once more from Brother's own software (P-touch Editor). *Expected:* it works as before. Plakette sends `ESC i ! 00h` (notifications on, the printer's default); a setting only lasts until the printer is switched off.
12. **No spooler crash, exactly one label** (do this first, before steps 1–11; with the direct way over USB only with *Send directly over USB* switched off on the printer card, switch it on again afterwards). Before the test: in *Services*, the *Print Spooler* runs; the queue of the printer is empty; if Windows still has jobs from an earlier crash, stop the service, delete the files in `%SystemRoot%\System32\spool\PRINTERS` (administrator) and start the service again. Then print **one** 50 × 12 mm label with a Code 128 barcode on 12 mm tape, wait 30 seconds, and print a second one.
   *Expected:* each print gives exactly one label; the queue is empty afterwards; the Windows event log (*Windows Logs › Application*) has no error of `spoolsv.exe`; the second print works without *RPC server is unavailable*.
   *Finding:* `ESC i ! 00h` instead of `01h` on every page, no `ESC i S`, no driver job ID, invalidate 100 bytes, `1Ah` at the end (see [limitations](limitations.md#brother-p-touch-raster), *Print spooler crash*).
   *If the spooler crashes again:* Plakette must now say that the Windows print service is not running (instead of error 1722) and send nothing. Then, as a diagnosis, switch off *Enable bidirectional support* on the *Ports* tab of the printer properties (this takes the driver's language monitor out of the way), clean up as above and repeat the test; write down both results. As a workaround, print with the language *Raster* (through the Brother driver). Write the result down as a deviation.
   *Also check once:* with the *Print Spooler* stopped (*Services*), *Print* in Plakette shows the message about the print service and the folder of the waiting jobs and sends nothing; start the service again afterwards.

Steps 13–17 check the direct way over USB (see [limitations](limitations.md#brother-p-touch-raster), *Directly over USB*). On the printer card the switch *Send directly over USB (bypassing the Windows print service)* is on (default). Close P-touch Editor and make sure the Windows queue of the printer is empty. Steps 1–11 above are also valid for the direct way; with the switch on they print over USB.

13. **Query printer over USB.** Load the 12 mm tape and press *Query printer* on the card.
    *Expected:* *Directly over USB (USB001, PT-P710BT)*, the tape *12 mm tape, laminated* with its colours (for example *white*, text *black*) and *Ready*; *Test label tape* switches to 12 mm. Repeat with the 24 mm tape: 24 mm is shown and chosen.
    *Finding:* the device is found by the port name from *Base Name*/*Port Number* of the USB printer interface; the answer to `ESC i S` (bytes 10, 11, 24, 25).
    *If it says "not found at USB port":* write down the port of the queue (printer properties, *Ports*) and the device in the Device Manager (*USB printing support*, details *Device instance path*); the reading of the port name is then wrong – write it down as a deviation.
14. **Print directly, exactly one label.** Print a 50 × 12 mm label with a Code 128 barcode, then three labels with a counter (*Every n labels* = 1).
    *Expected:* one label, then three labels `1`–`3`; the message says sent (no *not confirmed*); the Windows queue stays empty, the event log has no error of `spoolsv.exe`. It should also work while the *Print Spooler* service is stopped.
    *Finding:* page by page after *Printing completed* (status type 01h); whether the printer sends its status messages to Plakette over USB.
    *If the message says "not confirmed":* the printer did not send *Printing completed* within 60 s – write down whether the labels came out.
15. **Wrong tape over USB.** Load the 24 mm tape and print a 12 mm label.
    *Expected:* nothing is printed; the message says that a 24 mm tape is loaded but the label needs a 12 mm tape.
16. **Errors.** Open the cover and print; then print with no tape cassette.
    *Expected:* nothing is printed; the message names *cover open* and *no tape inserted*. During a long print (several labels), open the cover: the job ends with *sent, but the printer reports an error* and the error; no further label comes out.
17. **Busy and switch off.** Start a print from P-touch Editor and print from Plakette at the same time; then switch the printer off and print.
    *Expected:* Plakette reports the device as busy or not answering and prints nothing; it never sends to the Windows queue instead. Then switch *Send directly over USB* off and print once: the job goes through the Windows queue as in step 12.

**Pass:** steps 1 to 8, 12 and 13–15 as expected. After that, the flag `NotCheckedOnHardware` can be removed in `PrinterProfiles.BrotherPt.cs` and the open points in `limitations.md` closed.

## 17 · Import of DPL, SBPL and cab JScript

The importers read print files as described in the manuals (see [limitations](limitations.md#import-of-dpl-sbpl-and-cab-jscript)); some readings could not be checked without a printer. For each step, write the file below with a text editor (ASCII; `<STX>` = byte 02h, `<ESC>` = byte 1Bh, `<CR>` = 0Dh; JScript lines end with CR LF), send it unchanged to the printer (raw copy to the queue, or a network printer on port 9100), then open the same file in Plakette (*Open label*) and compare the print with the preview of the imported label. Write down model, firmware and resolution.

| # | Step | File to print | Expected | Fallback if it fails |
|---|---|---|---|---|
| 17.1 | **JScript direction of rotation** (the manual gives the angle, not the direction). | `m m`, `J`, `S l1;0,0,40,43,60`, `T 30,20,0,3,4;R0`, `T 30,20,90,3,4;R90`, `A 1` | Plakette reads 90 as clockwise: *R90* runs downwards from the baseline point of *R0*. The print matches the preview. | If *R90* runs upwards, read the angle counter-clockwise in `JscriptInterpreter.Rotate` (and for `G`/`B`) and update `limitations.md`. |
| 17.2 | **JScript baseline** (texts are placed with an assumed ascent of 0.8 × height). | `m m`, `J`, `S l1;0,0,40,43,60`, `G 5,20,0;L:50,0.2`, `T 5,20,0,3,10;Hxg`, `A 1` | The line runs along the baseline: the bottom of *H* touches the line, the descender of *g* goes below it; the preview matches within 0.3 mm. | Measure the distance from the top of *H* to the line and change the factor 0.8 in `JscriptInterpreter.Text`. |
| 17.3 | **DPL rotations 2–4** around the lower left corner of the field. | `<STX>L<CR>D11<CR>`, `121100001000100ROT1<CR>`, `221100001000100ROT2<CR>`, `321100001000100ROT3<CR>`, `421100001000100ROT4<CR>`, `E<CR>` (font 2, row and column 1.00 inch) | Plakette reads 2/3/4 as 90°/180°/270° counter-clockwise around the lower left corner of the unrotated field: the four texts form a cross around one point, as in the preview. | If they turn the other way or around another corner, change the table in `DplInterpreter.Place` and the C7a reading in `limitations.md`. |
| 17.4 | **DPL dot size `D` with images.** | `<STX>IDBLOGO<CR>` + a 16 × 16 dot black 1-bit BMP, then `<STX>L<CR>D22<CR>1Y1100000500050LOGO<CR>E<CR>` | Plakette (DGL reading) does not enlarge images with `D22`: the square is 16 × 16 dots. | If the printer prints 32 × 32 dots (E-Class reading), scale images with the dot size in `DplInterpreter.ImageRecord` and remove the note in `limitations.md`. |
| 17.5 | **SBPL rotation `<%>` and base reference point `<R>`.** | `<ESC>A<ESC>A104000600`, then `<ESC>%0<ESC>H0200<ESC>V0200<ESC>MROT0`, `<ESC>%1<ESC>H0200<ESC>V0200<ESC>MROT1`, the same with `%2`/`ROT2` and `%3`/`ROT3`, `<ESC>Q1<ESC>Z` | Plakette reads `<%>` 1–3 as 90°/180°/270° counter-clockwise around the print position; the texts form a cross as in the preview. Repeat with `<ESC>R` before the fields: Plakette approximates it as a rotation by 90°. | Correct the table in `SbplInterpreter` and the reading in `limitations.md`; for `<R>`, write down where the fields land. |

**Pass:** 17.1 … 17.5 on at least one printer per language (any resolution); findings in `docs/limitations.md` › *Import of DPL, SBPL and cab JScript*.

## 18 · Import of EPL2, CPCL and TSPL

The importers follow the manuals (see [limitations](limitations.md#import-of-epl2-cpcl-and-tspl)); the readings below were not checked on printers. Write each file with a text editor (ASCII, lines end with CR LF; CPCL: `<CR><LF>`), send it unchanged to the printer (raw copy to the queue, or a network printer on port 9100), then open the same file in Plakette (*Open label*, resolution of the printer) and compare the print with the preview. Write down model, firmware and resolution.

| # | Step | File to print | Expected | Fallback if it fails |
|---|---|---|---|---|
| 18.1 | **EPL2 rotation** (clockwise about the start point). | `N`, `q406`, `A150,150,0,3,1,1,N,"R0"`, `A150,150,1,3,1,1,N,"R1"`, `A150,150,2,3,1,1,N,"R2"`, `A150,150,3,3,1,1,N,"R3"`, `P1` | The four texts form a cross around one point, turned clockwise, as in the preview. | Change the direction in the EPL2 importer and the *Rotation* point in `limitations.md`. |
| 18.2 | **TSPL rotation and `BOX`.** | `SIZE 50 mm,30 mm`, `GAP 2 mm,0`, `CLS`, `TEXT 150,100,"3",0,1,1,"R0"`, `TEXT 150,100,"3",90,1,1,"R90"`, `BOX 20,20,300,200,4`, `PRINT 1` | *R90* runs downwards from the start point of *R0*; the box ends at 300/200 with the line inside, as in the preview (±1 dot). | Correct the rotation or the box reading in the TSPL importer and in `limitations.md`. |
| 18.3 | **CPCL `T90` and font heights.** | `! 0 200 200 240 1`, `TEXT 4 0 100 150 R0`, `T90 4 0 100 150 R90`, `TEXT 7 0 250 40 F7`, `PRINT` | *R90* runs upwards (counter-clockwise); the height of *F7* matches the preview within 1 dot. | Correct the direction or the font table of the CPCL importer and `limitations.md`. |
| 18.4 | **EPL2 `X` box.** | `N`, `q406`, `X50,50,4,250,150`, `P1` | The outer edge ends at 250/150, the line thickness lies inside, as in the preview (±1 dot). | Read the end point as the inner corner and update `limitations.md`. |

**Pass:** 18.1 … 18.4 on at least one printer per language; findings in `docs/limitations.md` › *Import of EPL2, CPCL and TSPL*.

## 19 · Import of Brother raster data

Only Plakette's own raster output and data built from the manuals were tested (see [limitations](limitations.md#import-of-brother-raster-data-and-images)).

| # | Step | File | Expected | Fallback if it fails |
|---|---|---|---|---|
| 19.1 | **Driver output.** Print a label from another program through the Brother driver (QL and P-touch) to a file, rename it to `.bin` and open it in Plakette. | driver print to file | One label per page with the right medium/tape and length; unknown driver commands are listed in the import report; printing the label again gives the same picture. | Write down the commands named in the report; add the known job commands to the raster importer and update `limitations.md`. |

**Pass:** 19.1 with one QL and one P-touch driver.

## 20 · Test label in every layout

The test label has its own layout for each size ([pictures](assets/test-labels)). On the page *Printers*, choose the loaded size in *Test label size* (or the tape in *Test label tape*) and press *Print test label*.

| # | Step | Expected | Fallback if it fails |
|---|---|---|---|
| 20.1 | **Label sizes** 25 × 25, 38 × 25, 50 × 25, 57 × 32, 76 × 51, 100 × 50, 100 × 150 mm on a ZPL printer at 203 dpi and at 300 dpi. | Nothing is cut off; the frame lies just inside the label edge; the logo has clean black edges without grey dots; the QR code opens the Plakette page of ICT Baden with a phone camera; a hand scanner reads the Code 128 `TEST-<dpi>`; the umlauts print. | Write down size and resolution; enlarge the margins or the QR module in `TestLabelDesigner` and update the pictures. |
| 20.2 | **Other languages** (EPL2, CPCL, TSPL, DPL, SBPL, cab JScript) with 50 × 25 mm. | As 20.1. | As 20.1, for the language. |
| 20.3 | **Brother QL** 62 mm continuous and 29 × 90 mm; **Brother P-touch** 12 mm and 24 mm tape. | Everything inside the printable area; on 24 mm tape the QR code scans. | Correct the printable area of the medium in `TestLabelFormats`. |
| 20.4 | **A4 or Letter** through the driver of an office printer. | The frame is printed completely (5 mm inside the paper edge). | Enlarge `SheetMarginMm` and update `limitations.md`. |

**Pass:** 20.1 … 20.4 on at least one printer each.

## 21 · Xprinter / MFLabel XP-DT426B

Direct thermal, 203 dpi, USB; the data sheet names TSPL, EPL, ZPL and DPL. Plakette suggests TSPL. Already seen on macOS 26 (2026-12-02): ZPL through a queue with the CUPS Zebra driver prints a 100 × 200 mm label cleanly.

| # | Step | Expected | Fallback if it fails |
|---|---|---|---|
| 21.1 | **Setup without Terminal.** Remove the queue of the printer (if any), connect it, open *Printers*, press *Set up* next to *MFLABEL DT426B*, then *Print test label*. | The printer appears without a queue, the queue is created (on macOS with the Zebra driver, perhaps after the administrator password), the printer is added with TSPL and the test label comes out. | Write down the message; check `lpinfo --include-schemes usb -v` and the `lpadmin` command from the message. |
| 21.2 | **Language comparison.** Print the test label 100 × 150 mm in TSPL, ZPL, EPL2 and DPL (change the language on the printer card). | Note per language: frame, umlauts, Code 128 and QR scannable, logo edges. | Keep the language that prints best as the suggestion (change `ManufacturerTable`) and note the others in `limitations.md`. |
| 21.3 | **Gap and calibration.** 10 labels 100 × 150 mm with 3 mm gap in TSPL; then with another gap. | Every label starts at the gap, no drift. | Note the calibration step (feed button) in `printers.md`. |
| 21.4 | **Darkness and speed.** Darkness 0, 20, 30 and speed 2/4/6 ips in TSPL. | Lighter/darker as set; no smearing at 6 ips. | Adjust the darkness mapping (14.15). |

| 21.5 | **Office printer.** On a Mac or Linux computer connect a USB office printer without a queue (for example HP) and open *Printers*. | The printer is listed without a suggested language, *Set up* works only after choosing one. Do not set it up here, but in the system settings. | Write down the device URI from `lpinfo --include-schemes usb -v`. |

**Pass:** 21.1 … 21.4 on the XP-DT426B, 21.5 with one office printer.

## 22 · All labels of a file

A PDF with five different pages, imported as labels (*Print › Label of the file › All labels of the file*, or `print --label all`).

| # | Step | Expected | Fallback if it fails |
|---|---|---|---|
| 22.1 | **Network printer.** Print all labels with quantity 1, then with quantity 2. | Five (ten) labels in the order of the pages, no empty label in between, no pause that makes the printer feed back. | Write down where it stops and the message; print the labels one at a time. |
| 22.2 | **Paper out in between.** Take the roll out so that only two labels print. | With the status query on, Plakette stops at the next label and says how many were sent. | Note what the printer reports (`status`). |
| 22.3 | **Printer group** of two printers, the first switched off. | All labels come out of the second printer in the right order. | Print to the second printer directly. |

**Pass:** 22.1 on one network printer, 22.2 and 22.3 where the printers are available.

## 23 · PDF pages onto the label size

The tests read the barcodes back from the print image. Only a real printer and a scanner show whether they can be read on paper. You need a real parcel label as an A4 or A5 PDF and labels of 100 × 150 mm.

| No. | Do | Expected | If not |
|---|---|---|---|
| 23.1 | **Original size.** Open the PDF, keep the suggested values, *Import*, print. Read every code with a hand scanner. | *Scale: 100 %*; all codes are read at once, also the one at the edge. | Note printer, dpi, darkness, speed and the bar width; try 300 dpi. |
| 23.2 | **Reduced.** Choose a section that is larger than the label, so that the scale is about 80 %, then about 60 %. | The codes at 80 % are read; at 60 % the warning is justified. | Write down the smallest scale that still works. |
| 23.3 | **Brother QL**, 62 mm continuous roll: the same PDF with the suggested values. | Nothing is missing at the left and right edge, the length follows the content. | Note which side is cut and by how much. |

**Pass:** 23.1 at 203 dpi; the others where the printers are available.

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
</sub></p>
