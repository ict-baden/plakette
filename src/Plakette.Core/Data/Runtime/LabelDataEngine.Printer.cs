// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Resources;

namespace Plakette.Core.Data;

// Druckerzähler und Druckeruhr (Kapitel 14 DA-176 … DA-183, DA-220 … DA-237, DR-151/152, DR-207 … DR-225, DR-492 … DR-494)
public sealed partial class LabelDataEngine
{
    /// <summary>Größte Stellenzahl eines Druckerzählers (ZPL <c>^SN</c>: 12 Stellen).</summary>
    public const int MaxPrinterCounterDigits = 12;

    /// <summary>
    /// Entscheidet je Zähler mit <see cref="CounterVariable.PrinterCounter"/> und je Datum mit
    /// <see cref="DateTimeVariable.PrinterClock"/>, ob der Drucker den Wert bildet: nur wenn jede Verwendung ein Text in
    /// Druckerschrift ist (<see cref="PrinterFieldRules"/>), keine andere Datenquelle den Wert liest und der Drucker die
    /// Einstellungen kann (numerisch oder hexadezimal, ohne Neubeginn und Rücksetzen bei Änderung, feste Breite für Präfix
    /// und Suffix, höchstens 12 Stellen, nicht negativ; Uhr: Muster ohne einstellige Felder und ohne eigene Zeitzone,
    /// höchstens zwei verschiedene Versätze). Sonst zählt bzw. liest der Rechner – oder es ist bei „immer“ ein Fehler.
    /// </summary>
    private void DecidePrinterResources()
    {
        if (!_options.PrinterResources) return;
        var eligible = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var other = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var content in _contents)
        {
            foreach (var name in content.Names)
            {
                bool ok = content.IsMainText && content.Item is not null
                    && PrinterFieldRules.TryMatch(content.Item, content.Template.Source, _dpi, out _, out var matched, out _)
                    && string.Equals(matched, name, StringComparison.OrdinalIgnoreCase);
                var target = ok ? eligible : other;
                target[name] = target.GetValueOrDefault(name) + 1;
            }
        }
        foreach (var node in _nodes)
            foreach (var reference in node.References) other[reference] = other.GetValueOrDefault(reference) + 1;

        var accepted = new List<(CounterNode Node, CounterVariable Variable)>();
        foreach (var node in _nodes)
        {
            if (!ReferenceEquals(_byName.GetValueOrDefault(node.Name), node) || !_used.Contains(node.Name)) continue;
            if (node is CounterNode { Variable: CounterVariable { PrinterCounter: not PrinterResourceUse.Never } counter } counterNode)
            {
                var reason = other.GetValueOrDefault(node.Name) > 0 || eligible.GetValueOrDefault(node.Name) == 0
                    ? DataStrings.Data_Printer_NotElement
                    : CounterReason(counterNode, counter);
                if (reason is null) accepted.Add((counterNode, counter));
                else Reject(counter.Name, counter.PrinterCounter, reason, clock: false);
            }
        }
        // Ein Block für alle Etiketten: kein anderer Wert darf sich je Etikett ändern, alle Druckerzähler mit gleicher Wiederholung
        if (accepted.Count > 0)
        {
            var names = new HashSet<string>(accepted.Select(a => a.Node.Name), StringComparer.OrdinalIgnoreCase);
            bool perLabel = _contents.Any(c => c.Names.Any(n => !names.Contains(n) && IsDependent(n)));
            bool mixedRepeat = accepted.Select(a => a.Variable.RepeatEach).Distinct().Count() > 1;
            if (perLabel || mixedRepeat)
            {
                foreach (var (_, counter) in accepted)
                    Reject(counter.Name, counter.PrinterCounter, perLabel ? DataStrings.Data_Printer_PerLabel : DataStrings.Data_Printer_MixedRepeat, clock: false);
                accepted.Clear();
            }
        }
        foreach (var (node, counter) in accepted)
        {
            node.InPrinter = true;
            _printerFields[node.Name] = CounterField(node, counter);
            _replicates = Math.Max(1, counter.RepeatEach);
        }

        var offsets = new List<PrinterClockOffset>();
        foreach (var node in _nodes)
        {
            if (node is not DateNode { Variable: DateTimeVariable { PrinterClock: not PrinterResourceUse.Never } date } dateNode) continue;
            if (!ReferenceEquals(_byName.GetValueOrDefault(node.Name), node) || !_used.Contains(node.Name)) continue;
            string? reason = null;
            string? pattern = null;
            var offset = new PrinterClockOffset(date.OffsetMonths, date.OffsetDays, date.OffsetYears, date.OffsetHours, date.OffsetMinutes, date.OffsetSeconds);
            if (other.GetValueOrDefault(node.Name) > 0 || eligible.GetValueOrDefault(node.Name) == 0) reason = DataStrings.Data_Printer_NotElement;
            else if (!string.IsNullOrWhiteSpace(date.TimeZone)) reason = DataStrings.Data_Printer_TimeZone;
            else if (date.Padding != PaddingMode.None || date.Multiline is not null) reason = DataStrings.Data_Printer_Padding;
            else if ((pattern = DateTimeFormat.ToPrinterClock(dateNode.Pattern, dateNode.Culture, '\u0001')) is null
                     || !IsPlainZplText(date.Prefix) || !IsPlainZplText(date.Suffix))
                reason = string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Printer_ClockFormat, dateNode.Pattern);
            else if (!offset.IsZero && !offsets.Contains(offset) && offsets.Count >= 2) reason = DataStrings.Data_Printer_ClockOffsets;
            if (reason is not null)
            {
                Reject(date.Name, date.PrinterClock, reason, clock: true);
                continue;
            }
            if (!offset.IsZero && !offsets.Contains(offset)) offsets.Add(offset);
            dateNode.InPrinter = true;
            var value = dateNode.Compute(new Evaluation(this, 0));
            _printerFields[node.Name] = new PrinterField(PrinterFieldKind.Clock, value.Value ?? "",
                ClockPattern: (date.Prefix ?? "") + pattern + (date.Suffix ?? ""), Offset: offset);
        }
    }

    private void Reject(string name, PrinterResourceUse use, string reason, bool clock)
    {
        if (use != PrinterResourceUse.Always) return;
        var pattern = clock ? DataStrings.Data_Printer_ClockImpossible : DataStrings.Data_Printer_CounterImpossible;
        _printerErrors.TryAdd(name, () => string.Format(CultureInfo.CurrentCulture, pattern, name, reason));
    }

    /// <summary>Warum der Drucker diesen Zähler nicht zählen kann; null = er kann es.</summary>
    private string? CounterReason(CounterNode node, CounterVariable counter)
    {
        var spec = node.Run.Spec;
        bool hex = spec.Mode == CounterMode.CharacterSet && counter.Allowed == AllowedCharacters.Hexadecimal;
        if (spec.Mode != CounterMode.Numeric && !hex)
            return string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Printer_Charset, VariableRules.AllowedName(counter.Allowed));
        if (spec.Rollover) return DataStrings.Data_Printer_Rollover;
        if (spec.ResetOnChangeOf is not null) return DataStrings.Data_Printer_Reset;
        if (counter.Multiline is not null) return DataStrings.Data_Printer_Padding;
        if (counter.Padding is not (PaddingMode.None or PaddingMode.Left) || (counter.Padding == PaddingMode.Left && counter.PadCharacter != "0"))
            return DataStrings.Data_Printer_Padding;
        bool affixes = !string.IsNullOrEmpty(counter.Prefix) || !string.IsNullOrEmpty(counter.Suffix);
        if (affixes && spec.Step < 0) return string.IsNullOrEmpty(counter.Prefix) ? DataStrings.Data_Printer_Suffix : DataStrings.Data_Printer_Prefix;
        if (!IsPlainZplText(counter.Prefix)) return DataStrings.Data_Printer_Prefix;
        if (!IsPlainZplText(counter.Suffix)) return DataStrings.Data_Printer_Suffix;
        // Ein angebrochener Wert; ein verbrauchter nicht: Der Auftrag beginnt mit dem nächsten
        var evaluation = new Evaluation(this, 0);
        var firstValue = node.ValueAt(evaluation, 0);
        if (firstValue is { Ok: true, Repeat: not 0 }) return DataStrings.Data_Printer_MixedRepeat;
        bool fixedWidth = counter.Digits > 0 || counter.Padding == PaddingMode.Left || (counter.FixedLength && counter.MaxLength is not null);
        if ((affixes || hex) && !fixedWidth) return DataStrings.Data_Printer_FixedWidth;

        // Erster und letzter Wert des Auftrags: nicht negativ, höchstens 12 Stellen, feste Breite bleibt
        var lastValue = node.ValueAt(evaluation, Math.Max(0, _context.Quantity - 1));
        if (!firstValue.Ok || !lastValue.Ok) return null;
        string firstText = Counted(node, counter, firstValue), lastText = Counted(node, counter, lastValue);
        if (spec.Mode == CounterMode.Numeric && (firstValue.Number < 0 || lastValue.Number < 0)) return DataStrings.Data_Printer_Negative;
        if (firstText.Length > MaxPrinterCounterDigits || lastText.Length > MaxPrinterCounterDigits)
            return string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Printer_Length, MaxPrinterCounterDigits);
        if ((affixes || hex) && firstText.Length != lastText.Length) return DataStrings.Data_Printer_FixedWidth;
        return null;
    }

    /// <summary>Der gezählte Teil ohne Präfix und Suffix, aufgefüllt wie in der Ausgabe.</summary>
    private static string Counted(CounterNode node, CounterVariable counter, CounterValue value)
    {
        string text = node.Run.Spec.Mode == CounterMode.Numeric ? FormatCounter(value.Number, Math.Clamp(counter.Digits, 0, CounterVariable.MaxDigits)) : value.Text!;
        if (counter.Padding == PaddingMode.Left && counter.MaxLength is { } length) text = VariableRules.Pad(text, length, PaddingMode.Left, '0');
        return text;
    }

    private PrinterField CounterField(CounterNode node, CounterVariable counter)
    {
        var evaluation = new Evaluation(this, 0);
        var first = node.ValueAt(evaluation, 0);
        string counted = first.Ok ? Counted(node, counter, first) : "";
        var value = node.Compute(evaluation).Value ?? "";
        bool hex = node.Run.Spec.Mode == CounterMode.CharacterSet;
        bool zeros = counter.Digits > 0 || counter.Padding == PaddingMode.Left;
        return new PrinterField(PrinterFieldKind.Counter, value, counter.Prefix ?? "", counted, counter.Suffix ?? "", counter.Step, hex, LeadingZeros: zeros);
    }

    /// <summary>Text ohne Zeichen, die ZPL im Feld maskieren müsste (die Maske von <c>^SF</c> zählt Zeichen der Daten).</summary>
    private static bool IsPlainZplText(string? text) => (text ?? "").All(c => c is >= ' ' and <= '~' and not '^' and not '~' and not '\\');
}
