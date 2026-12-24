// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Import.Zpl;

/// <summary>
/// Liest die Befehle einer ZPL-Datei wie ein Drucker – nur ohne zu drucken: Zustand des Druckers (Etikettbreite, Ursprung,
/// Schrift, <c>^BY</c> …) über die Formate hinweg, je Format (<c>^XA</c> … <c>^XZ</c>) ein Etikett, je Feld
/// (<c>^FO</c> … <c>^FS</c>) ein Objekt, gespeicherte Formate (<c>^DF</c>) mit Feldnummern als Variablen und ihre Abrufe
/// (<c>^XF</c>), abgelegte Grafiken (<c>~DG</c>, <c>~DY</c>). Jeder Befehl landet im Bericht: übernommen, angenähert oder
/// nicht übernommen, mit Stelle.
/// </summary>
internal sealed partial class ZplInterpreter
{
    /// <summary>Größte Zahl der Etiketten einer Datei.</summary>
    public const int MaxLabels = 1000;

    /// <summary>Größte Zahl der Objekte eines Etiketts.</summary>
    public const int MaxItemsPerLabel = 20_000;

    /// <summary>Größte Zahl der Objekte aller Etiketten.</summary>
    public const int MaxItemsTotal = 200_000;

    /// <summary>Größte Länge der Daten eines Feldes in Zeichen.</summary>
    public const int MaxFieldData = 100_000;

    /// <summary>Größte Zahl der Einträge im Bericht (danach eine Zusammenfassung).</summary>
    public const int MaxReportEntries = 5000;

    /// <summary>Größte Summe der entpackten Grafikdaten einer Datei in Bytes (Schutz vor Grafik-Bomben).</summary>
    public const long MaxDecodedGraphicBytes = 256L * 1024 * 1024;

    /// <summary>Größte Zahl der im Drucker abgelegten Grafiken einer Datei.</summary>
    public const int MaxStoredGraphics = 2000;

    private readonly int _dpi;
    private readonly bool _dpiGiven;
    private readonly CultureInfo _culture;
    private readonly ImportReport _report;
    private readonly ZplLexer _lexer;
    private readonly LabelDocument _document = new() { Labels = [] };
    private readonly PrinterState _printer = new();
    private readonly Dictionary<string, ZplBitmap> _graphics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LabelDefinition> _formats = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, string>> _formatFields = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recalled = new(StringComparer.Ordinal);
    private readonly List<(LabelDefinition Label, string? Format)> _output = [];
    private readonly HashSet<string> _reportedOnce = new(StringComparer.Ordinal);
    private int _truncatedEntries;
    private long _decodedBytes;
    private int _itemsTotal;
    private int _labelNumber;
    private FormatBlock? _format;
    private Field? _field;

    private readonly long _graphicBudget;

    /// <summary>Für eine Datei mit Auflösung und Bericht; <paramref name="graphicBudget"/> = Summe der entpackten Grafiken (Tests: kleiner).</summary>
    public ZplInterpreter(byte[] data, int dpi, bool dpiGiven, CultureInfo culture, ImportReport report, long graphicBudget = MaxDecodedGraphicBytes)
    {
        _graphicBudget = graphicBudget;
        _lexer = new ZplLexer(data);
        _dpi = dpi;
        _dpiGiven = dpiGiven;
        _culture = culture;
        _report = report;
    }

    /// <summary>Liest alle Befehle und gibt das Dokument zurück (noch nicht normalisiert).</summary>
    /// <exception cref="LabelImportException">Kein Etikett in der Datei.</exception>
    public LabelDocument Run(string sourceName, CancellationToken cancellationToken)
    {
        foreach (var command in _lexer.Read(cancellationToken))
        {
            Handle(command);
        }
        if (_format is not null)
        {
            Add(ImportOutcome.Approximated, "format.unterminated", FileLocation(_format.StartLine, "^XA"));
            EndFormat(_format.StartLine);
        }
        // Gespeicherte Formate, die nie abgerufen werden, sind selbst ein Etikett; abgerufene stecken in ihren Abrufen
        foreach (var (label, format) in _output)
        {
            if (format is not null && _recalled.Contains(format)) continue;
            if (_document.Labels.Count >= MaxLabels)
            {
                Add(ImportOutcome.Missing, "limit.labels", null, null, Number(MaxLabels));
                break;
            }
            _document.Labels.Add(label);
        }
        if (_document.Labels.Count == 0)
            throw new LabelImportException(string.Format(_culture, ZplImportStrings.ZplImport_Error_NoLabel, sourceName));
        if (_lexer.StrayCharacters > 0) Add(ImportOutcome.Missing, "stray", null, null, Number(_lexer.StrayCharacters));
        if (_truncatedEntries > 0) _report.Add(ImportOutcome.Missing, "report.truncated", null, null, Number(_truncatedEntries));
        foreach (var label in _document.Labels) label.OriginalFileName = sourceName;
        return _document;
    }

    // ================= Zustand =================

    /// <summary>Zustand des Druckers, der über Formate hinweg gilt (wie im Drucker bis zur nächsten Änderung).</summary>
    private sealed class PrinterState
    {
        public int? PrintWidth, LabelLength, TopShift, LeftShift, Speed, Darkness, RelativeDarkness;
        public int HomeX, HomeY;
        public MediaType? Media;
        public Model.PrintMode? PrintMode;
        public bool Rotate180, Mirror, Reverse;
        public char DefaultFont = 'A';
        public int DefaultFontHeight = 9, DefaultFontWidth = 5;
        public char FieldOrientation = 'N';
        public int ModuleWidth = 2, BarHeight = 10;
        public double Ratio = 3.0;
        public int CodePage;
        public Encoding Encoding = ZplText.EncodingFor(0, out _);
        public double UnitFactor = 1;
        public readonly Dictionary<char, string> FontAliases = [];
    }

    /// <summary>Ein Format (<c>^XA</c> … <c>^XZ</c>), aus dem ein Etikett wird.</summary>
    private sealed class FormatBlock(int number, int startLine)
    {
        public int Number { get; } = number;
        public int StartLine { get; } = startLine;
        public LabelDefinition Label { get; } = new() { Pages = [new LabelPage()] };
        public List<LabelItem> Items => Label.MainPage.Items;
        public string? StoredName;
        public string? RecallName;
        public LabelDefinition? Recalled;
        public readonly Dictionary<int, PromptVariable> FieldVariables = [];
        public readonly Dictionary<int, string> RecallValues = [];
        public readonly Dictionary<string, string> Samples = new(StringComparer.OrdinalIgnoreCase);
        public int Serials;
        public int? SetupHomeX, SetupHomeY;
        public int MaxRight, MaxBottom;
        public int? Quantity;
        public readonly List<string> SetupCommands = [];
        public readonly StringBuilder Comments = new();
        public RfidTagItem? Rfid;

        /// <summary>1.5: im Kopf einer ZPL-Vorlage von Plakette (nach <see cref="Core.Zpl.ZplTemplate.Marker"/>, nur <c>^FX</c>/<c>^FS</c>).</summary>
        public bool TemplateHeader;

        /// <summary>1.5: Namen der Felder aus dem Kopf der Vorlage (<c>^FX FNn = Name</c>): Feldnummer → Variablenname.</summary>
        public readonly Dictionary<int, string> FieldNames = [];
    }

    /// <summary>Ein Feld (<c>^FO</c>/<c>^FT</c> … <c>^FS</c>).</summary>
    private sealed class Field(int line)
    {
        public int Line { get; } = line;
        public int? X, Y;
        public bool Typeset;
        public int Justify;
        public char? Font;
        public char? FontOrientation;
        public int? FontHeight, FontWidth;
        public string? FontFile;
        public string[]? FieldBlock;
        public string[]? TextBlock;
        public string? Data;
        public char? HexIndicator;
        public bool Reverse;
        public int? FieldNumber;
        public string? FieldPrompt;
        public string[]? Serial;
        public string[]? SerialMask;
        public ZplCommand? Barcode;
        public ZplCommand? Graphic;
        public ZplCommand? Rfid;
        public string[]? FieldParameter;
        public bool Clock;
        public string? FirstCommand;
    }

    // ================= Verteilung =================

    private void Handle(ZplCommand command)
    {
        string display = command.Display;
        if (!command.Format)
        {
            Control(command, display);
            return;
        }
        switch (command.Name)
        {
            case "XA":
                if (_format is not null)
                {
                    Add(ImportOutcome.Approximated, "format.unterminated", FileLocation(_format.StartLine, "^XA"));
                    EndFormat(command.Line);
                }
                _format = new FormatBlock(++_labelNumber, command.Line);
                return;
            case "XZ":
                if (_format is null) return;
                EndFormat(command.Line);
                return;
            case "CC" or "CT" or "CD":
                // Präfixe und Trennzeichen stellt der Lexer um
                return;
        }
        if (_format is null)
        {
            // Formatbefehle außerhalb von ^XA … ^XZ beachtet der Drucker nicht
            Add(ImportOutcome.Missing, "outsideFormat", FileLocation(command.Line, display), null, display);
            return;
        }
        // 1.5: Der Kopf einer Vorlage endet mit dem ersten Befehl, der kein Kommentar ist
        if (_format.TemplateHeader && command.Name is not ("FX" or "FS")) _format.TemplateHeader = false;
        if (Setup(command)) return;
        if (FieldCommand(command)) return;
        Unhandled(command, display, Location(command.Line, display));
    }

    /// <summary>Steuerbefehle (<c>~</c>): Grafiken und Schriften laden, Schwärzung; alles andere nie übernommen.</summary>
    private void Control(ZplCommand command, string display)
    {
        switch (command.Name)
        {
            case "CC" or "CT" or "CD":
                return;
            case "SD":
                if (ZplGraphics.Number(command.Parameters) is { } darkness)
                {
                    _printer.Darkness = (int)Math.Clamp(darkness, 0, LabelValidator.MaxDarkness);
                    if (darkness > LabelValidator.MaxDarkness)
                        Add(ImportOutcome.Approximated, "setup.clamped", FileLocation(command.Line, display), null, display, Number(darkness), Number(LabelValidator.MaxDarkness));
                }
                _format?.SetupCommands.Add(display);
                return;
            case "DG":
                DownloadGraphic(command);
                return;
            case "DY":
                DownloadObject(command);
                return;
        }
        Unhandled(command, display, _format is null ? FileLocation(command.Line, display) : Location(command.Line, display));
    }

    private void Unhandled(ZplCommand command, string display, string location)
    {
        switch (ZplCommandKinds.Of(display))
        {
            case ZplCommandKind.Printer:
                Add(ImportOutcome.Missing, "printer", location, null, display);
                break;
            case ZplCommandKind.Action:
                Add(ImportOutcome.Missing, "action", location, null, display);
                break;
            default:
                Add(ImportOutcome.Missing, "unknown", location, null, Shorten(display + command.Parameters, 24));
                break;
        }
    }

    // ================= Einstellungen des Etiketts =================

    /// <summary>Befehle der Einrichtung; true = behandelt.</summary>
    private bool Setup(ZplCommand command)
    {
        var p = command.Split();
        var f = _format!;
        string display = command.Display;
        switch (command.Name)
        {
            case "PW":
                if (Coordinate(p, 0) is { } width) _printer.PrintWidth = width;
                break;
            case "LL":
                if (Coordinate(p, 0) is { } length) _printer.LabelLength = length;
                break;
            case "LH":
                _printer.HomeX = Coordinate(p, 0) ?? _printer.HomeX;
                _printer.HomeY = Coordinate(p, 1) ?? _printer.HomeY;
                break;
            case "LT":
                _printer.TopShift = Signed(p, 0);
                break;
            case "LS":
                _printer.LeftShift = Signed(p, 0);
                break;
            case "MN":
                _printer.Media = Upper(p, 0) switch
                {
                    'N' => MediaType.Continuous,
                    'M' => MediaType.BlackMark,
                    'Y' or 'W' => MediaType.Gap,
                    _ => null,
                };
                if (Upper(p, 0) is 'A' or 'V')
                {
                    _printer.Media = Upper(p, 0) == 'V' ? MediaType.Continuous : MediaType.Gap;
                    Add(ImportOutcome.Approximated, "setup.media", Location(command.Line, display), null, display + p[0].Trim());
                }
                break;
            case "MM":
                _printer.PrintMode = Upper(p, 0) switch
                {
                    'T' => Model.PrintMode.TearOff,
                    'P' => Model.PrintMode.PeelOff,
                    'C' => Model.PrintMode.Cutter,
                    'D' => Model.PrintMode.DelayedCut,
                    'R' => Model.PrintMode.Rewind,
                    'A' => Model.PrintMode.Applicator,
                    'K' => Model.PrintMode.Kiosk,
                    _ => _printer.PrintMode,
                };
                if (Upper(p, 0) is not ('T' or 'P' or 'C' or 'D' or 'R' or 'A' or 'K'))
                    Add(ImportOutcome.Missing, "setup.printMode", Location(command.Line, display), null, display + (p.Length > 0 ? p[0].Trim() : ""));
                break;
            case "PO":
                _printer.Rotate180 = Upper(p, 0) == 'I';
                break;
            case "PM":
                _printer.Mirror = Upper(p, 0) == 'Y';
                if (_printer.Mirror) Add(ImportOutcome.Missing, "setup.mirror", Location(command.Line, display));
                break;
            case "PR":
                if (Speed(p, 0) is { } speed) _printer.Speed = speed;
                break;
            case "MD":
                if (Signed(p, 0) is { } relative)
                {
                    _printer.RelativeDarkness = relative;
                    Add(ImportOutcome.Approximated, "setup.relativeDarkness", Location(command.Line, display), null, Number(relative));
                }
                break;
            case "CI":
            {
                int ci = (int)(ZplGraphics.Number(p[0]) ?? 0);
                _printer.CodePage = ci;
                _printer.Encoding = ZplText.EncodingFor(ci, out bool exact);
                if (!exact || p.Length > 1) Add(ImportOutcome.Approximated, "encoding", Location(command.Line, display), null, Number(ci));
                break;
            }
            case "CF":
            {
                if (p.Length > 0 && p[0].Trim().Length > 0) _printer.DefaultFont = char.ToUpperInvariant(p[0].Trim()[0]);
                int? h = Coordinate(p, 1), w = Coordinate(p, 2);
                if (h is not null) _printer.DefaultFontHeight = h.Value;
                if (w is not null) _printer.DefaultFontWidth = w.Value;
                else if (h is not null && _printer.DefaultFont == '0') _printer.DefaultFontWidth = h.Value;
                break;
            }
            case "FW":
                if (Orientation(p, 0) is { } o) _printer.FieldOrientation = o;
                break;
            case "BY":
                if (ZplGraphics.Number(p[0]) is { } module) _printer.ModuleWidth = (int)Math.Clamp(module, 1, 10);
                if (p.Length > 1 && double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ratio))
                    _printer.Ratio = Math.Clamp(ratio, 2.0, 3.0);
                if (Coordinate(p, 2) is { } barHeight) _printer.BarHeight = Math.Max(1, barHeight);
                return true;
            case "LR":
                _printer.Reverse = Upper(p, 0) == 'Y';
                break;
            case "MU":
                _printer.UnitFactor = Upper(p, 0) switch
                {
                    'I' => Units.DotsPerMm(_dpi) * Units.MmPerInch,
                    'M' => Units.DotsPerMm(_dpi),
                    _ => 1,
                };
                if (p.Length > 2 && ZplGraphics.Number(p[1]) is { } from and > 0 && ZplGraphics.Number(p[2]) is { } to and > 0 && from != to)
                {
                    _printer.UnitFactor *= (double)to / from;
                    Add(ImportOutcome.Approximated, "setup.units", Location(command.Line, display), null, Number(from), Number(to));
                }
                break;
            case "CW":
                FontAlias(command, p);
                return true;
            case "PQ":
                if (ZplGraphics.Number(p[0]) is { } quantity and > 0)
                {
                    f.Quantity = (int)Math.Min(quantity, int.MaxValue);
                    Add(ImportOutcome.Approximated, "quantity", Location(command.Line, display), null, Number(quantity));
                }
                return true;
            case "FX":
            {
                // 1.5: Kopf einer ZPL-Vorlage von Plakette – die Namen der Felder, nicht in die Kommentare des Etiketts
                string comment = ZplText.Plain(command.Parameters.Trim(), _printer.Encoding);
                if (comment == Core.Zpl.ZplTemplate.Marker)
                {
                    f.TemplateHeader = true;
                    Once(ImportOutcome.Taken, "template", Location(command.Line, display));
                    return true;
                }
                if (f.TemplateHeader)
                {
                    if (Core.Zpl.ZplTemplate.TryParseMapping(comment, out int number, out string name)) f.FieldNames[number] = name;
                    return true;
                }
                if (comment.Length > 0)
                {
                    if (f.Comments.Length > 0) f.Comments.Append('\n');
                    f.Comments.Append(comment);
                    Once(ImportOutcome.Taken, "comment", Location(command.Line, display));
                }
                return true;
            }
            case "DF":
                f.StoredName = StoredName(command.Parameters, ".ZPL");
                return true;
            case "XF":
                Recall(command);
                return true;
            case "FC":
                if (_field is not null) _field.Clock = true;
                return true;
            case "IL":
                ImageLoad(command);
                return true;
            default:
                return false;
        }
        f.SetupCommands.Add(display);
        return true;
    }

    private void FontAlias(ZplCommand command, string[] p)
    {
        if (p.Length < 2 || p[0].Trim().Length == 0) return;
        char letter = char.ToUpperInvariant(p[0].Trim()[0]);
        string name = StoredName(p[1], ".FNT");
        _printer.FontAliases[letter] = name;
        Add(ImportOutcome.Approximated, "font.alias", Location(command.Line, command.Display), null, letter.ToString(), name);
    }

    // ================= Ende eines Formats =================

    private void EndFormat(int line)
    {
        var f = _format!;
        if (_field is not null) EndField(line);
        MergeHumanReadable(f);
        _format = null;
        var label = f.Label;
        var setup = label.Setup;
        setup.Dpi = _dpi;

        bool hasContent = f.Items.Count > 0 || f.Recalled is not null || f.Rfid is not null;
        if (!hasContent && f.StoredName is null)
        {
            // Nur Einstellungen (z. B. Kopfblock eines Druckertreibers): gilt für die folgenden Formate
            if (f.SetupCommands.Count > 0)
                Add(ImportOutcome.Taken, "settingsBlock", FileLocation(f.StartLine, "^XA"), null, string.Join(", ", f.SetupCommands.Distinct()));
            _labelNumber--;
            return;
        }

        // Abruf: Werte der Feldnummern in die Variablen des abgerufenen Formats
        foreach (var (number, value) in f.RecallValues)
        {
            // 1.5: über die Feldnummer (die Variable kann den Namen aus einer Vorlage tragen)
            if (f.FieldVariables.TryGetValue(number, out var variable)) variable.DefaultValue = value;
            else Add(ImportOutcome.Missing, "recall.field", Location(f.StartLine, "^FN"), null, Number(number));
        }
        if (f.Rfid is not null) f.Items.Add(f.Rfid);

        ApplySetup(f, setup);
        if (f.Comments.Length > 0) label.Comments = f.Comments.ToString();
        label.Name = f.StoredName is { } stored ? StoredBaseName(stored)
            : f.RecallName is { } recall ? string.Format(_culture, ZplImportStrings.ZplImport_LabelRecallName, StoredBaseName(recall), f.Number)
            : string.Format(_culture, ZplImportStrings.ZplImport_LabelName, f.Number);
        if (f.Quantity is { } quantity)
        {
            label.Extra ??= [];
            label.Extra["x-zpl"] = JsonSerializer.SerializeToElement(new Dictionary<string, int> { ["printQuantity"] = quantity });
        }
        if (f.SetupCommands.Count > 0)
            Add(ImportOutcome.Taken, "setup", LabelLocation(f, f.StartLine), null, string.Join(", ", f.SetupCommands.Distinct()));

        if (f.StoredName is { } formatName)
        {
            _formats[formatName] = label;
            _formatFields[formatName] = f.FieldVariables.ToDictionary(p => p.Key, p => p.Value.Name);
            Add(ImportOutcome.Approximated, "storedFormat", LabelLocation(f, f.StartLine), null, formatName, Number(f.FieldVariables.Count));
            _output.Add((label, formatName));
        }
        else
        {
            Add(ImportOutcome.Taken, "label", LabelLocation(f, f.StartLine), null, label.Name, Number(label.MainPage.Items.Count));
            _output.Add((label, null));
        }
    }

    /// <summary>Einrichtung aus dem Zustand des Druckers am Ende des Formats.</summary>
    private void ApplySetup(FormatBlock f, LabelSetup setup)
    {
        string location = LabelLocation(f, f.StartLine);
        // Die Auflösung nennt ZPL nicht: einmal je Datei melden, welche angenommen ist
        if (!_dpiGiven) Once(ImportOutcome.Approximated, "setup.dpi", null, Number(_dpi));
        // Größe: ^PW/^LL, sonst aus dem Inhalt geschätzt
        bool estimated = false;
        int width = _printer.PrintWidth ?? 0, height = _printer.LabelLength ?? 0;
        if (width <= 0)
        {
            width = Math.Max(f.MaxRight + (f.SetupHomeX ?? _printer.HomeX), Dots(LabelSetup.MinWidthMm));
            estimated = true;
        }
        if (height <= 0)
        {
            height = Math.Max(f.MaxBottom + (f.SetupHomeY ?? _printer.HomeY), Dots(LabelSetup.MinHeightMm));
            estimated = true;
        }
        setup.WidthMm = ClampMm(Mm(width), LabelSetup.MinWidthMm, LabelSetup.MaxWidthMm, "^PW", location);
        setup.HeightMm = ClampMm(Mm(height), LabelSetup.MinHeightMm, LabelSetup.MaxHeightMm, "^LL", location);
        if (estimated) Add(ImportOutcome.Approximated, "setup.size", location, null, Mm2(setup.WidthMm), Mm2(setup.HeightMm));

        setup.OffsetXMm = ClampMm(Mm(f.SetupHomeX ?? _printer.HomeX), 0, LabelValidator.MaxOffsetMm, "^LH", location);
        setup.OffsetYMm = ClampMm(Mm(f.SetupHomeY ?? _printer.HomeY), 0, LabelValidator.MaxOffsetMm, "^LH", location);
        if (_printer.TopShift is { } top) setup.TopShiftMm = ClampMm(Mm(top), -LabelValidator.MaxShiftMm, LabelValidator.MaxShiftMm, "^LT", location);
        if (_printer.LeftShift is { } left) setup.LeftShiftMm = ClampMm(Mm(left), -LabelValidator.MaxShiftMm, LabelValidator.MaxShiftMm, "^LS", location);
        if (_printer.Media is { } media) setup.Media = media;
        if (_printer.PrintMode is { } mode) setup.PrintMode = mode;
        setup.Rotate180 = _printer.Rotate180;
        if (_printer.Speed is { } speed) setup.SpeedIps = Math.Clamp(speed, LabelValidator.MinSpeedIps, LabelValidator.MaxSpeedIps);
        if (_printer.Darkness is { } darkness)
            setup.Darkness = Math.Clamp(darkness + (_printer.RelativeDarkness ?? 0), 0, LabelValidator.MaxDarkness);
    }

    private double ClampMm(double mm, double min, double max, string command, string location)
    {
        if (mm >= min && mm <= max) return mm;
        double clamped = Math.Clamp(mm, min, max);
        Add(ImportOutcome.Approximated, "setup.clamped", location, null, command, Mm2(mm), Mm2(clamped));
        return clamped;
    }

    // ================= Gespeicherte Formate =================

    /// <summary><c>^XF</c>: das gespeicherte Format (aus dieser Datei) wird Grundlage des Etiketts.</summary>
    private void Recall(ZplCommand command)
    {
        var f = _format!;
        string name = StoredName(command.Parameters, ".ZPL");
        if (f.Recalled is not null)
        {
            Add(ImportOutcome.Missing, "recall.second", Location(command.Line, command.Display), null, name);
            return;
        }
        f.RecallName = name;
        if (!_formats.TryGetValue(name, out var stored))
        {
            Add(ImportOutcome.Missing, "recall.formatMissing", Location(command.Line, command.Display), null, name);
            return;
        }
        // SEC-017: Jeder Abruf kopiert alle Objekte des Formats – vorher gegen die Grenzen rechnen, sonst vervielfachen
        // wenige Bytes die Objekte
        int storedItems = stored.MainPage.Items.Count;
        if (f.Items.Count + storedItems > MaxItemsPerLabel || _itemsTotal + storedItems > MaxItemsTotal)
        {
            Once(ImportOutcome.Missing, "limit.items", Location(command.Line, command.Display),
                Number(f.Items.Count + storedItems > MaxItemsPerLabel ? MaxItemsPerLabel : MaxItemsTotal));
            return;
        }
        _recalled.Add(name);
        // Tiefe Kopie über das Dateiformat; die Objekte des Abrufs kommen danach dazu
        var copy = LabelFile.Deserialize(LabelFile.Serialize(new LabelDocument { Labels = [stored] })).Labels[0];
        f.Recalled = copy;
        f.Label.Variables.AddRange(copy.Variables);
        f.Items.AddRange(copy.MainPage.Items);
        foreach (var variable in copy.Variables.OfType<PromptVariable>()) f.Samples[variable.Name] = variable.DefaultValue;
        // Feldnummern der Variablen wie im gespeicherten Format (1.5: auch mit Namen aus einer Vorlage)
        foreach (var (number, variableName) in _formatFields.GetValueOrDefault(name) ?? [])
        {
            if (copy.Variables.OfType<PromptVariable>().FirstOrDefault(v => v.Name.Equals(variableName, StringComparison.OrdinalIgnoreCase)) is { } variable)
                f.FieldVariables[number] = variable;
        }
        _itemsTotal += copy.MainPage.Items.Count;
        Add(ImportOutcome.Taken, "recall", Location(command.Line, command.Display), null, name);
    }

    /// <summary>Name einer Variablen zur Feldnummer von <c>^FN</c>.</summary>
    internal static string VariableName(int number) => "FN" + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Name eines Objekts im Drucker: Laufwerk (Standard <c>R:</c>), Name in Großbuchstaben, Endung (Standard
    /// <paramref name="defaultExtension"/>); Zeichen außerhalb von A–Z, 0–9, _ und - werden entfernt (nie ein Pfad).
    /// </summary>
    internal static string StoredName(string text, string defaultExtension)
    {
        string value = text.Split(',')[0].Trim().ToUpperInvariant();
        char drive = 'R';
        if (value.Length >= 2 && value[1] == ':')
        {
            drive = value[0] is 'R' or 'E' or 'B' or 'A' or 'Z' ? value[0] : 'R';
            value = value[2..];
        }
        // Nie ein Pfad: nur der Teil nach dem letzten Trenner
        int separator = value.LastIndexOfAny(['/', '\\']);
        if (separator >= 0) value = value[(separator + 1)..];
        string extension = defaultExtension;
        int dot = value.LastIndexOf('.');
        if (dot >= 0)
        {
            extension = "." + Clean(value[(dot + 1)..], 3);
            value = value[..dot];
        }
        string name = Clean(value, 16);
        if (name.Length == 0) name = "UNKNOWN";
        return drive + ":" + name + (extension.Length > 1 ? extension : defaultExtension);

        static string Clean(string s, int max)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-') sb.Append(c);
                if (sb.Length >= max) break;
            }
            return sb.ToString();
        }
    }

    /// <summary>Name ohne Laufwerk und Endung (für Etikettnamen).</summary>
    private static string StoredBaseName(string stored)
    {
        string value = stored.Length > 2 && stored[1] == ':' ? stored[2..] : stored;
        int dot = value.LastIndexOf('.');
        return dot > 0 ? value[..dot] : value;
    }

    // ================= Bericht =================

    private void Add(ImportOutcome outcome, string code, string? location, string? itemId = null, params string[] arguments)
    {
        // Grenzen stehen immer im Bericht, auch wenn er schon voll ist
        if (_report.Entries.Count >= MaxReportEntries && !code.StartsWith("limit.", StringComparison.Ordinal))
        {
            _truncatedEntries++;
            return;
        }
        _report.Add(outcome, code, location, itemId, arguments);
    }

    /// <summary>Einen Eintrag nur einmal je Datei (z. B. die angenommene Auflösung); true, wenn er jetzt dazukam.</summary>
    private bool Once(ImportOutcome outcome, string code, string? location, params string[] arguments)
    {
        if (!_reportedOnce.Add(code)) return false;
        Add(outcome, code, location, null, arguments);
        return true;
    }

    private string Location(int line, string command) =>
        _format is { } f ? LabelLocation(f, line, command) : FileLocation(line, command);

    private string LabelLocation(FormatBlock f, int line, string? command = null) => command is null
        ? string.Format(_culture, ZplImportStrings.ZplImport_LocationLabel, f.Number, line)
        : string.Format(_culture, ZplImportStrings.ZplImport_LocationLabelCommand, f.Number, line, command);

    private string FileLocation(int line, string command) => string.Format(_culture, ZplImportStrings.ZplImport_Location, line, command);

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private string Mm2(double mm) => mm.ToString("0.##", _culture);

    private static string Shorten(string text, int max)
    {
        var clean = new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]);
        return clean.Length <= max ? clean : clean[..max] + "…";
    }

    // ================= Zahlen und Einheiten =================

    /// <summary>Punkte → mm (Modell).</summary>
    private double Mm(int dots) => Units.ToMm(dots, _dpi);

    /// <summary>mm → Punkte (wie das Modell rundet).</summary>
    private int Dots(double mm) => Units.ToDots(mm, _dpi);

    /// <summary>Koordinate in Punkten (mit <c>^MU</c>), nicht negativ, höchstens 32000; null = leer oder ungültig.</summary>
    private int? Coordinate(string[] p, int index)
    {
        if (index >= p.Length) return null;
        if (!double.TryParse(p[index].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)) return null;
        return (int)Math.Clamp(Math.Round(value * _printer.UnitFactor, MidpointRounding.AwayFromZero), 0, 32_000);
    }

    /// <summary>Ganze Zahl mit Vorzeichen (<c>^LT</c>, <c>^LS</c>, <c>^MD</c>); null = leer oder ungültig.</summary>
    private int? Signed(string[] p, int index)
    {
        if (index >= p.Length) return null;
        return double.TryParse(p[index].Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
            ? (int)Math.Clamp(Math.Round(value * _printer.UnitFactor, MidpointRounding.AwayFromZero), -32_000, 32_000)
            : null;
    }

    /// <summary>Erster Buchstabe der Angabe, groß; null = leer oder ein Befehl ohne diese Angabe (<paramref name="index"/> −1).</summary>
    private static char? Upper(string[] p, int index) =>
        index >= 0 && index < p.Length && p[index].Trim().Length > 0 ? char.ToUpperInvariant(p[index].Trim()[0]) : null;

    private static char? Orientation(string[] p, int index) => Upper(p, index) is { } c && c is 'N' or 'R' or 'I' or 'B' ? c : null;

    /// <summary><c>^PR</c>: Zahl in Zoll je Sekunde oder Buchstabe A–E (2, 4, 6, 8, 10).</summary>
    private static int? Speed(string[] p, int index)
    {
        if (index >= p.Length) return null;
        string text = p[index].Trim().ToUpperInvariant();
        if (text.Length == 1 && text[0] is >= 'A' and <= 'E') return (text[0] - 'A' + 1) * 2;
        return ZplGraphics.Number(text) is { } n and > 0 ? (int)Math.Min(n, 99) : null;
    }

    /// <summary>Winkel des Modells zur ZPL-Orientierung.</summary>
    private static double Angle(char orientation) => orientation switch
    {
        'R' => 90,
        'I' => 180,
        'B' => 270,
        _ => 0,
    };
}
