// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Barcodes;
using Plakette.Core.Barcodes.Symbologies;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Model;
using Plakette.Core.Rendering;
using CheckDigits = Plakette.Core.Barcodes.Symbologies.CheckDigits;
using ZplWriter = Plakette.Core.Zpl.ZplWriter;

namespace Plakette.Core.Import.Zpl;

// Barcodes: jeder Barcode-Befehl, den Plakette kennt, mit den Werten von ^BY
internal sealed partial class ZplInterpreter
{
    /// <summary>Barcode-Befehle ohne Gegenstück in Plakette (Code 11, Code 49, Industrial/Standard 2 of 5, TLC39).</summary>
    private static readonly HashSet<string> s_unsupportedBarcodes = new(StringComparer.Ordinal) { "B1", "B4", "BI", "BJ", "BT" };

    private void BarcodeField(Field field)
    {
        var f = _format!;
        var command = field.Barcode!;
        string display = command.Display;
        string location = Location(field.Line, display);
        if (s_unsupportedBarcodes.Contains(command.Name))
        {
            Add(ImportOutcome.Missing, "barcode.unsupported", location, null, display);
            return;
        }
        var p = command.Split();
        string data = Decode(field);
        var item = new BarcodeItem
        {
            ModuleWidthDots = _printer.ModuleWidth,
            Ratio = _printer.Ratio,
            HeightMm = Mm(_printer.BarHeight),
            QuietZones = false,
            Inverted = field.Reverse || _printer.Reverse,
        };
        char o = _printer.FieldOrientation;
        bool qr = false;
        // Klarschrift: f (Zeile drucken) und g (oberhalb) an den Stellen des Befehls
        void Text(int printIndex, int aboveIndex, bool defaultPrint = true)
        {
            bool print = Upper(p, printIndex) is { } c ? c == 'Y' : defaultPrint;
            bool above = Upper(p, aboveIndex) == 'Y';
            item.HumanReadable = !print ? HumanReadablePosition.None : above ? HumanReadablePosition.Above : HumanReadablePosition.Below;
        }
        void Height(int index)
        {
            if (Coordinate(p, index) is { } h and > 0) item.HeightMm = Mm(h);
        }
        void Approx(string detail) => Add(ImportOutcome.Approximated, "barcode.approximated", location, null, display, detail);

        switch (command.Name)
        {
            case "BC":
            {
                o = Orientation(p, 0) ?? o;
                Height(1);
                Text(2, 3);
                char mode = Upper(p, 5) ?? 'N';
                if (Upper(p, 4) == 'Y') Approx("e=Y");
                switch (mode)
                {
                    case 'D':
                    {
                        string gs1 = data.Replace(">8", "", StringComparison.Ordinal);
                        if (Gs1.Parse(gs1) is not null)
                        {
                            item.Symbology = Symbology.Gs1_128;
                            data = gs1;
                        }
                        else
                        {
                            item.Symbology = Symbology.Code128;
                            Approx("D");
                        }
                        break;
                    }
                    case 'A':
                        item.Symbology = Symbology.Code128;
                        break;
                    case 'U':
                        item.Symbology = Symbology.Code128;
                        Approx("U");
                        break;
                    default:
                        // Modus N: die Umschaltfolgen von ZPL kodiert Plakette genauso (manuell)
                        item.Symbology = Symbology.Code128;
                        item.Code128Mode = Code128Mode.Manual;
                        break;
                }
                break;
            }
            case "B3":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Code39;
                item.CheckDigit = Upper(p, 1) == 'Y';
                if (item.CheckDigit) item.CheckDigitAlgorithm = CheckDigits.Mod43;
                Height(2);
                Text(3, 4);
                break;
            case "BL":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Code39;
                item.CheckDigit = true;
                item.CheckDigitAlgorithm = CheckDigits.Mod43;
                Height(1);
                // ^BLo,h,g: die Klarschrift gehört immer dazu, wählbar ist nur ihre Lage
                Text(-1, 2);
                Approx("LOGMARS");
                break;
            case "BA":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Code93;
                Height(1);
                Text(2, 3);
                break;
            case "BE":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Ean13;
                Height(1);
                Text(2, 3);
                data = Digits(data, 12);
                break;
            case "B8":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Ean8;
                Height(1);
                Text(2, 3);
                data = Digits(data, 7);
                break;
            case "BU":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.UpcA;
                Height(1);
                Text(2, 3);
                data = Digits(data, 11);
                break;
            case "B9":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.UpcE;
                Height(1);
                Text(2, 3);
                if (UpcE(data) is { } upce) data = upce;
                else Approx("UPC-E");
                break;
            }
            case "B2":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Interleaved2of5;
                Height(1);
                Text(2, 3);
                if (Upper(p, 4) == 'Y')
                {
                    item.CheckDigit = true;
                    item.CheckDigitAlgorithm = CheckDigits.Mod10;
                }
                break;
            case "BK":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Codabar;
                Height(2);
                Text(3, 4);
                char start = Upper(p, 5) ?? 'A', stop = Upper(p, 6) ?? 'A';
                data = start + data + stop;
                break;
            }
            case "BM":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Msi;
                switch (Upper(p, 1) ?? 'B')
                {
                    case 'B':
                        item.CheckDigit = true;
                        item.CheckDigitAlgorithm = CheckDigits.Mod10;
                        break;
                    case 'C':
                        item.CheckDigit = true;
                        item.CheckDigitAlgorithm = CheckDigits.Mod1010;
                        break;
                    case 'D':
                        item.CheckDigit = true;
                        item.CheckDigitAlgorithm = CheckDigits.Mod1110;
                        break;
                }
                Height(2);
                Text(3, 4);
                break;
            case "BP":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Plessey;
                item.CheckDigit = Upper(p, 1) == 'Y';
                Height(2);
                Text(3, 4);
                break;
            case "BZ":
                o = Orientation(p, 0) ?? o;
                Height(1);
                Text(2, 3);
                item.Symbology = ZplGraphics.Number(p.Length > 4 ? p[4] : null) switch
                {
                    1 => Symbology.Planet,
                    2 or 3 => Symbology.IntelligentMail,
                    _ => Symbology.Postnet,
                };
                break;
            case "B5":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Planet;
                Height(1);
                Text(2, 3);
                break;
            case "BR":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Gs1DataBar;
                long type = ZplGraphics.Number(p.Length > 1 ? p[1] : null) ?? 1;
                item.DataBarType = type switch
                {
                    2 => DataBarType.Truncated,
                    3 => DataBarType.Stacked,
                    4 => DataBarType.StackedOmnidirectional,
                    5 => DataBarType.Limited,
                    6 => DataBarType.Expanded,
                    7 => DataBarType.UpcAComposite,
                    8 => DataBarType.UpcEComposite,
                    9 => DataBarType.Ean13Composite,
                    10 => DataBarType.Ean8Composite,
                    11 => DataBarType.Gs1_128CompositeA,
                    12 => DataBarType.Gs1_128CompositeC,
                    _ => DataBarType.Omnidirectional,
                };
                if (ZplGraphics.Number(p.Length > 2 ? p[2] : null) is { } magnification) item.ModuleWidthDots = (int)Math.Clamp(magnification, 1, 10);
                Height(4);
                if (ZplGraphics.Number(p.Length > 5 ? p[5] : null) is { } segments) item.DataBarSegmentsPerRow = (int)Math.Clamp(segments, 2, 22);
                item.HumanReadable = HumanReadablePosition.None;
                if (type > 6) Approx("composite");
                break;
            }
            case "BQ":
            {
                o = 'N';
                qr = true;
                item.Symbology = Symbology.QrCode;
                item.HumanReadable = HumanReadablePosition.None;
                if (ZplGraphics.Number(p.Length > 2 ? p[2] : null) is { } magnification) item.ModuleWidthDots = (int)Math.Clamp(magnification, 1, 10);
                if (ZplGraphics.Number(p.Length > 1 ? p[1] : null) == 1) Approx("model 1");
                item.QrErrorCorrection = QrLevel(Upper(p, 3)) ?? QrErrorCorrection.Q;
                data = QrData(data, item, Approx);
                break;
            }
            case "BX":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.DataMatrix;
                item.HumanReadable = HumanReadablePosition.None;
                if (Coordinate(p, 1) is { } module and > 0) item.ModuleWidthDots = Math.Clamp(module, 1, 10);
                long quality = ZplGraphics.Number(p.Length > 2 ? p[2] : null) ?? 200;
                if (quality != 200) Approx("ECC " + quality.ToString(CultureInfo.InvariantCulture));
                int columns = (int)(ZplGraphics.Number(p.Length > 3 ? p[3] : null) ?? 0), rows = (int)(ZplGraphics.Number(p.Length > 4 ? p[4] : null) ?? 0);
                if (columns > 0 && rows > 0)
                {
                    item.DataMatrixColumns = columns;
                    item.DataMatrixRows = rows;
                }
                if (ZplGraphics.Number(p.Length > 7 ? p[7] : null) == 2) item.DataMatrixShape = DataMatrixShape.Rectangle;
                char escape = p.Length > 6 && p[6].Length > 0 ? p[6][0] : '~';
                if (data.StartsWith(escape + "1", StringComparison.Ordinal) && Gs1FromFnc(data, escape + "1") is { } gs1)
                {
                    item.Symbology = Symbology.Gs1DataMatrix;
                    data = gs1;
                }
                else if (data.Contains(escape, StringComparison.Ordinal) || data.Contains('~', StringComparison.Ordinal))
                {
                    data = DataMatrixEscapes(data, escape, Approx);
                    item.TildeEscapes = true;
                }
                break;
            }
            case "B7":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Pdf417;
                item.HumanReadable = HumanReadablePosition.None;
                int rowHeight = Coordinate(p, 1) is { } rh and > 0 ? rh : _printer.BarHeight;
                item.Pdf417RowHeightFactor = Math.Max(1.5, (double)rowHeight / item.ModuleWidthDots);
                if (ZplGraphics.Number(p.Length > 2 ? p[2] : null) is { } security) item.Pdf417Security = (int)Math.Clamp(security, 0, 8);
                if (ZplGraphics.Number(p.Length > 3 ? p[3] : null) is { } columns and > 0) item.Pdf417Columns = (int)Math.Clamp(columns, 1, 30);
                if (ZplGraphics.Number(p.Length > 4 ? p[4] : null) is { } rows and > 0) item.Pdf417Rows = (int)Math.Clamp(rows, 3, 90);
                item.Pdf417Truncated = Upper(p, 5) == 'Y';
                break;
            }
            case "BF":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.MicroPdf417;
                item.HumanReadable = HumanReadablePosition.None;
                int rowHeight = Coordinate(p, 1) is { } rh and > 0 ? rh : _printer.BarHeight;
                item.Pdf417RowHeightFactor = Math.Max(1.5, (double)rowHeight / item.ModuleWidthDots);
                if (ZplGraphics.Number(p.Length > 2 ? p[2] : null) is { } mode && MicroPdfSize((int)mode) is { } size)
                    item.MicroPdfVersion = size.Columns.ToString(CultureInfo.InvariantCulture) + "x" + size.Rows.ToString(CultureInfo.InvariantCulture);
                break;
            }
            case "BO" or "B0":
            {
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.Aztec;
                item.HumanReadable = HumanReadablePosition.None;
                if (ZplGraphics.Number(p.Length > 1 ? p[1] : null) is { } magnification) item.ModuleWidthDots = (int)Math.Clamp(magnification, 1, 10);
                long size = ZplGraphics.Number(p.Length > 3 ? p[3] : null) ?? 0;
                switch (size)
                {
                    case >= 1 and <= 99:
                        item.AztecErrorCorrectionPercent = (int)size;
                        break;
                    case >= 101 and <= 104:
                        item.AztecFormat = AztecFormat.Compact;
                        item.AztecLayers = (int)(size - 100);
                        break;
                    case >= 201 and <= 232:
                        item.AztecFormat = AztecFormat.Full;
                        item.AztecLayers = (int)(size - 200);
                        break;
                    case 0 or 300:
                        break;
                    default:
                        Approx(size.ToString(CultureInfo.InvariantCulture));
                        break;
                }
                item.AztecMenu = Upper(p, 4) == 'Y';
                if (Upper(p, 2) == 'Y') Approx("ECI");
                break;
            }
            case "BD":
            {
                o = 'N';
                item.Symbology = Symbology.MaxiCode;
                item.HumanReadable = HumanReadablePosition.None;
                int mode = (int)Math.Clamp(ZplGraphics.Number(p.Length > 0 ? p[0] : null) ?? 2, 2, 6);
                item.MaxiCodeMode = mode;
                if (mode is 2 or 3)
                {
                    if (MaxiCodeContent(mode, data) is { } structured) data = structured;
                    else Approx("primary message");
                }
                if ((ZplGraphics.Number(p.Length > 2 ? p[2] : null) ?? 1) > 1) Approx("structured append");
                break;
            }
            case "BB":
                o = Orientation(p, 0) ?? o;
                item.Symbology = Symbology.CodablockF;
                item.HumanReadable = HumanReadablePosition.None;
                if (Coordinate(p, 1) is { } blockRow and > 0) item.HeightMm = Mm(blockRow);
                if (Upper(p, 5) is { } codablock && codablock != 'F') Approx("Codablock " + codablock);
                break;
            case "BS":
                if (AddOn(field, data, location)) return;
                Add(ImportOutcome.Missing, "barcode.addOnAlone", location, null, display);
                return;
            default:
                Add(ImportOutcome.Missing, "barcode.unsupported", location, null, display);
                return;
        }

        item.Angle = Angle(o);
        if (field.FieldNumber is not null || field.Serial is not null || field.SerialMask is not null)
            item.Content = Content(field, data, out _);
        else item.Content = Literal(data);
        PlaceBarcode(field, item, o, qr, location);
    }

    /// <summary>
    /// Lage eines Barcodes: der Drucker setzt die Striche an <c>^FO</c> (beim QR-Code um die Höhe aus <c>^BY</c> tiefer),
    /// das Modell hat die obere linke Ecke des ganzen Objekts (mit Klarschrift oben) – wie <c>ZplWriter</c> umgekehrt.
    /// </summary>
    private void PlaceBarcode(Field field, BarcodeItem item, char o, bool qr, string location)
    {
        var f = _format!;
        var (x, y) = Origin(field);
        string content = LabelRenderer.ResolveContent(item, Samples(), out _);
        using var drawing = BarcodeDrawing.Create(item, content, _dpi);
        int w = drawing.Width, h = drawing.Height;
        var bounds = LabelLayout.BoundsOf(item, w, h, _dpi);
        if (drawing.Layout is { } layout)
        {
            var bars = RotateBox(item.Rotation, layout.Width, layout.Height, layout.BarsX, layout.BarsY, layout.BarsWidth, layout.BarHeight);
            if (field.Typeset)
            {
                // ^FT: untere linke Ecke der Striche (gedreht mit dem Feld) → obere linke Ecke der Striche
                (x, y) = FromBaseline(x, y, o, layout.BarsWidth, layout.BarHeight, layout.BarHeight);
                if (o != 'N') Add(ImportOutcome.Approximated, "barcode.typeset", location);
            }
            else if (qr) y += _printer.BarHeight;
            x -= bars.X;
            y -= bars.Y;
        }
        if (field.Justify == 1) x -= bounds.Width;
        item.X = Mm(x);
        item.Y = Mm(y);
        Extend(f, x + bounds.Width, y + bounds.Height);
        if (!BarcodeEncoder.IsSupported(item.Symbology))
            Add(ImportOutcome.Approximated, "barcode.notShown", location, null, SymbologyNames.DisplayName(item.Symbology));
        else if (drawing.Result.Symbol is null)
            Add(ImportOutcome.Approximated, "barcode.content", location, null, SymbologyNames.DisplayName(item.Symbology));
        AddItem(item, location, "barcode", SymbologyNames.DisplayName(item.Symbology));
    }

    /// <summary>Rechteck im ungedrehten Objekt → Rechteck im gedrehten Objekt (wie ZplWriter).</summary>
    private static (int X, int Y, int Width, int Height) RotateBox(Rotation rotation, int w, int h, int bx, int by, int bw, int bh) => rotation switch
    {
        Rotation.R90 => (h - (by + bh), bx, bh, bw),
        Rotation.R180 => (w - (bx + bw), h - (by + bh), bw, bh),
        Rotation.R270 => (by, w - (bx + bw), bh, bw),
        _ => (bx, by, bw, bh),
    };

    /// <summary>Die ersten <paramref name="count"/> Ziffern (ohne Prüfziffer, die der Drucker selbst rechnet).</summary>
    private static string Digits(string data, int count)
    {
        string trimmed = data.Trim();
        return trimmed.Length > count && trimmed.All(char.IsAsciiDigit) ? trimmed[..count] : trimmed;
    }

    /// <summary>
    /// UPC-E aus den Daten von <c>^B9</c> (zehn Ziffern Hersteller und Artikel des UPC-A, wahlweise mit Zahlensystem
    /// davor): komprimiert nach den Regeln von UPC-E → Zahlensystem + sechs Ziffern; null, wenn es nicht geht.
    /// </summary>
    internal static string? UpcE(string data)
    {
        string d = data.Trim();
        if (!d.All(char.IsAsciiDigit)) return null;
        char system = '0';
        if (d.Length is 7 or 8) return d[..7];
        if (d.Length == 11 || d.Length == 12)
        {
            system = d[0];
            d = d.Substring(1, 10);
        }
        if (d.Length != 10 || system is not ('0' or '1')) return null;
        string m = d[..5], p = d[5..];
        string? six = null;
        if (m[2..] is "000" or "100" or "200" && p[..2] == "00") six = m[..2] + p[2..] + m[2];
        else if (m[3..] == "00" && p[..3] == "000") six = m[..3] + p[3..] + "3";
        else if (m[4] == '0' && p[..4] == "0000") six = m[..4] + p[4] + "4";
        else if (p[..4] == "0000" && p[4] is >= '5' and <= '9') six = m + p[4];
        return six is null ? null : system + six;
    }

    /// <summary>Fehlerkorrektur des QR-Codes zum Buchstaben.</summary>
    private static QrErrorCorrection? QrLevel(char? c) => c switch
    {
        'L' => QrErrorCorrection.L,
        'M' => QrErrorCorrection.M,
        'Q' => QrErrorCorrection.Q,
        'H' => QrErrorCorrection.H,
        _ => null,
    };

    /// <summary>
    /// Daten von <c>^BQ</c>: Fehlerkorrektur und Eingabeart vor dem Komma (<c>QA,</c>, <c>MM,N…</c>); der Rest ist der
    /// Inhalt. Manuelle Eingabe (Zeichenart, bei B die Länge) und gemischte Daten werden angenähert.
    /// </summary>
    private static string QrData(string data, BarcodeItem item, Action<string> approx)
    {
        int comma = data.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0 || comma > 4) return data;
        string head = data[..comma].ToUpperInvariant();
        string rest = data[(comma + 1)..];
        if (head.StartsWith('D'))
        {
            approx("mixed");
            int second = rest.IndexOf(',', StringComparison.Ordinal);
            head = second > 0 ? rest[..second].ToUpperInvariant() : "QA";
            rest = second > 0 ? rest[(second + 1)..] : rest;
        }
        if (head.Length > 0 && QrLevel(head[0]) is { } level) item.QrErrorCorrection = level;
        if (head.Length > 1 && head[1] == 'M' && rest.Length > 0)
        {
            char kind = char.ToUpperInvariant(rest[0]);
            rest = rest[1..];
            if (kind == 'B' && rest.Length >= 4 && rest[..4].All(char.IsAsciiDigit)) rest = rest[4..];
            item.QrEncoding = kind switch
            {
                'N' => QrEncoding.Numeric,
                'A' => QrEncoding.Alphanumeric,
                'K' => QrEncoding.Kanji,
                _ => QrEncoding.Byte,
            };
        }
        return rest;
    }

    /// <summary>
    /// Escape-Folgen von <c>^BX</c> (Zeichen <paramref name="escape"/>, Standard <c>~</c>) in die Tilde-Folgen von Plakette:
    /// <c>dNNN</c> Zeichencode, <c>7NNNNNN</c> ECI, ein Buchstabe = Steuerzeichen (A = 1 …); FNC1 mitten in den Daten,
    /// strukturiertes Anhängen und Makros werden angenähert. Ein „~“, das keine Folge ist, wird „~~“.
    /// </summary>
    internal static string DataMatrixEscapes(string data, char escape, Action<string> approx)
    {
        var sb = new StringBuilder(data.Length + 8);
        for (int i = 0; i < data.Length; i++)
        {
            char c = data[i];
            if (c != escape || i + 1 >= data.Length)
            {
                sb.Append(c == '~' ? "~~" : c.ToString());
                continue;
            }
            char code = data[i + 1];
            if (code == 'd' && data.Length >= i + 5 && data.Substring(i + 2, 3).All(char.IsAsciiDigit))
            {
                sb.Append("~d").Append(data, i + 2, 3);
                i += 4;
            }
            else if (code == '7' && data.Length >= i + 8 && data.Substring(i + 2, 6).All(char.IsAsciiDigit))
            {
                sb.Append("~e").Append(data, i + 2, 6);
                i += 7;
            }
            else if (code is >= 'A' and <= 'Z' or >= '@' and <= '_' && code != escape)
            {
                sb.Append("~d").Append(((int)code - 64).ToString("000", CultureInfo.InvariantCulture));
                i++;
            }
            else if (code == escape)
            {
                sb.Append(escape == '~' ? "~~" : escape.ToString());
                i++;
            }
            else
            {
                approx(escape.ToString() + code);
                i++;
            }
        }
        return sb.ToString();
    }

    /// <summary>MicroPDF417: Modus von <c>^BF</c> → Spalten × Zeilen (Umkehrung von ZplWriter.MicroPdfMode).</summary>
    private static (int Columns, int Rows)? MicroPdfSize(int mode)
    {
        for (int c = 1; c <= 4; c++)
        {
            foreach (var size in SymbolEncoder.MicroPdfSizes.Where(s => s.Columns == c))
            {
                if (ZplWriter.MicroPdfMode(size.Columns, size.Rows) == mode) return size;
            }
        }
        return null;
    }

    /// <summary>
    /// MaxiCode Modus 2/3: <c>^BD</c> erwartet Service (3), Land (3), Postleitzahl (9 Ziffern bzw. 6 Zeichen), dann die
    /// übrige Nachricht; Plakette schreibt „Postleitzahl GS Land GS Service GS Rest“.
    /// </summary>
    internal static string? MaxiCodeContent(int mode, string data)
    {
        int postal = mode == 2 ? 9 : 6;
        if (data.Length < 6 + 1) return null;
        string service = data[..3], country = data[3..6];
        if (!service.All(char.IsAsciiDigit) || !country.All(char.IsAsciiDigit)) return null;
        string rest = data[6..];
        int length = mode == 2 ? rest.TakeWhile(char.IsAsciiDigit).Take(postal).Count() : Math.Min(postal, rest.Length);
        if (length == 0) return null;
        string code = rest[..length], message = rest[length..];
        const string header = "[)>\u001E01\u001D";
        string prefix = "";
        if (message.StartsWith(header, StringComparison.Ordinal) && message.Length >= header.Length + 2)
        {
            prefix = message[..(header.Length + 2)];
            message = message[(header.Length + 2)..];
        }
        return prefix + code + '\u001D' + country + '\u001D' + service + '\u001D' + message;
    }

    /// <summary>
    /// GS1 aus Daten mit FNC1-Folge (<c>_1</c> bei <c>^BX</c>): Datenbezeichner nach dem GS1-Katalog, Länge fest oder bis
    /// zum nächsten FNC1 → Klammerschreibweise; null, wenn es sich so nicht lesen lässt.
    /// </summary>
    internal static string? Gs1FromFnc(string data, string fnc)
    {
        if (!data.StartsWith(fnc, StringComparison.Ordinal)) return null;
        string body = data[fnc.Length..];
        var sb = new StringBuilder();
        int i = 0;
        while (i < body.Length)
        {
            if (body.AsSpan(i).StartsWith(fnc, StringComparison.Ordinal))
            {
                i += fnc.Length;
                continue;
            }
            Gs1Ai? ai = null;
            for (int length = 2; length <= 4 && i + length <= body.Length; length++)
            {
                if (Gs1Catalog.Find(body.Substring(i, length)) is { } found)
                {
                    ai = found;
                    break;
                }
            }
            if (ai is null) return null;
            i += ai.Ai.Length;
            int end;
            if (ZplWriter.Gs1PredefinedLength(ai.Ai) && ai.FixedLength) end = Math.Min(body.Length, i + ai.MaxLength);
            else
            {
                int next = body.IndexOf(fnc, i, StringComparison.Ordinal);
                end = next < 0 ? body.Length : next;
                end = Math.Min(end, i + ai.MaxLength);
            }
            sb.Append('(').Append(ai.Ai).Append(')').Append(body, i, end - i);
            i = end;
        }
        string result = sb.ToString();
        return Gs1.Parse(result) is null ? null : result;
    }

    /// <summary>
    /// <c>^BS</c> gleich rechts neben einem EAN/UPC desselben Etiketts: Zusatzcode (+2/+5) zum vorigen Barcode (so schreibt
    /// ZplWriter ihn); true = angefügt.
    /// </summary>
    private bool AddOn(Field field, string data, string location)
    {
        var f = _format!;
        if (f.Items.Count == 0 || f.Items[^1] is not BarcodeItem previous) return false;
        string addOn = data.Trim();
        if (addOn.Length is not (2 or 5) || !addOn.All(char.IsAsciiDigit)) return false;
        bool five = addOn.Length == 5;
        Symbology? combined = previous.Symbology switch
        {
            Symbology.Ean13 => five ? Symbology.Ean13Plus5 : Symbology.Ean13Plus2,
            Symbology.Ean8 => five ? Symbology.Ean8Plus5 : Symbology.Ean8Plus2,
            Symbology.UpcA => five ? Symbology.UpcAPlus5 : Symbology.UpcAPlus2,
            Symbology.UpcE => five ? Symbology.UpcEPlus5 : Symbology.UpcEPlus2,
            _ => null,
        };
        if (combined is null || Template.Parse(previous.Content).HasPlaceholders) return false;
        previous.Symbology = combined.Value;
        previous.Content += " " + addOn;
        Add(ImportOutcome.Taken, "barcode.addOn", location, previous.Id, SymbologyNames.DisplayName(previous.Symbology));
        _ = field;
        return true;
    }
}
