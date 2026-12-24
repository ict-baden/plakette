// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Numerics;
using Plakette.Core.Resources;

namespace Plakette.Core.Data;

/// <summary>Einstellungen eines Zählers für einen Auftrag (aus einer Zählervariablen oder einer globalen Variablen).</summary>
internal sealed record CounterSpec
{
    public required string Name { get; init; }
    public CounterMode Mode { get; init; } = CounterMode.Numeric;
    /// <summary>Wert des ersten Etiketts (Startwert, abgefragter oder gemerkter Wert).</summary>
    public required string Initial { get; init; }
    /// <summary>Wert nach einem Neubeginn (Rücksetzen, Überlauf): der eingestellte Startwert.</summary>
    public required string Restart { get; init; }
    public long Step { get; init; } = 1;
    public int RepeatEach { get; init; } = 1;
    /// <summary>
    /// Wie viele Etiketten den Anfangswert schon hatten (gemerkter Stand der Wiederholung), höchstens <see cref="Each"/>: Dann ist er
    /// verbraucht, und der Auftrag beginnt mit dem nächsten.
    /// </summary>
    public int InitialRepeat { get => Math.Min(field, Each); init; }
    public string? Minimum { get; init; }
    public string? Maximum { get; init; }
    public bool Rollover { get; init; }
    public string? ResetOnChangeOf { get; init; }
    /// <summary>
    /// Kennzeichen des Werts, den <see cref="ResetOnChangeOf"/> beim letzten Etikett des vorigen Auftrags hatte: Hat das erste Etikett einen
    /// anderen, beginnt der Zähler neu. null = unbekannt, es geht mit <see cref="Initial"/> weiter.
    /// </summary>
    public string? LastSource { get; init; }
    public string? Alphabet { get; init; }
    /// <summary>Feste Breite (feste Länge) des gezählten Werts; null = wächst.</summary>
    public int? FixedWidth { get; init; }
    /// <summary>Die Datei der gemerkten Werte ließ sich nicht lesen: Der Stand ist unbekannt (Pfad); null = bekannt.</summary>
    public string? Unreadable { get; init; }

    /// <summary>Etiketten je Wert, mindestens 1.</summary>
    public int Each => Math.Max(1, RepeatEach);

    /// <summary>Ohne Grenzen, Neubeginn und Rücksetzen: der Wert ergibt sich direkt aus dem Index.</summary>
    public bool IsClosedForm => Mode == CounterMode.Numeric && !Rollover && ResetOnChangeOf is null && Minimum is null && Maximum is null && FixedWidth is null;
}

/// <summary>
/// Wert eines Zählers für ein Etikett: der gezählte Text (numerisch ohne Auffüllen) oder ein Fehler. Hinter einer Grenze stehen im Text
/// der letzte gültige Wert und in der Wiederholung, dass er verbraucht ist (<see cref="CounterSpec.InitialRepeat"/>): So gemerkt, nennt
/// der nächste Auftrag die Grenze, statt die letzten Nummern zu wiederholen.
/// </summary>
internal readonly record struct CounterValue(string? Text, long Number, Func<string>? Error, int Repeat)
{
    public bool Ok => Error is null;

    /// <summary>
    /// Wiederholung eines verbrauchten Werts, größer als jede Einstellung: Ein anderes Etikett der Datei kann „Etiketten je Wert“ höher
    /// einstellen und hielte den Wert sonst für angebrochen. In den Dateien steht dafür <see cref="Stored"/>.
    /// </summary>
    public const int Used = int.MaxValue;

    /// <summary>
    /// Die Wiederholung, wie sie in der Datei der gemerkten Werte und im Speicher der globalen Variablen steht: −1 = verbraucht. Versionen
    /// bis 1.6.0 lesen das als 0 und beginnen mit der letzten Nummer; eine große Zahl zählten sie ohne Grenzen als Schritte dazu.
    /// </summary>
    public static int Stored(int repeat) => repeat == Used ? -1 : repeat;

    /// <summary>Die gespeicherte Wiederholung (<see cref="Stored"/>) zum Rechnen.</summary>
    public static int Read(int stored) => stored < 0 ? Used : stored;

    /// <summary>Hinter einer Grenze der Wert, der als nächster käme (zum Anzeigen); null, wenn es keinen gibt.</summary>
    public string? Beyond { get; init; }
}

/// <summary>
/// Zählt einen Zähler über die Etiketten eines Auftrags (Kapitel 14 DA-194 … DA-219): Schritt und Wiederholung, numerisch
/// oder über Text, Grenzen mit Neubeginn, Rücksetzen bei Änderung einer anderen Datenquelle. Reihenfolge je Etikett:
/// Weiterzählen mit Grenzen (Minimum/Maximum, feste Länge) → Änderung der anderen Datenquelle (DA-219; das Rücksetzen mit
/// Datum/Uhrzeit geschieht vor dem ersten Etikett, ein Auftrag hat genau einen Zeitpunkt). Der Zustand wird für den
/// zuletzt berechneten Index gemerkt, das Weiterzählen über aufeinanderfolgende Etiketten kostet je Etikett einen Schritt.
/// </summary>
internal sealed class CounterRun(CounterSpec spec)
{
    private int _index = -1;
    private CounterValue _current;
    private string? _lastSource;

    public CounterSpec Spec { get; } = spec;

    /// <summary>Der Wert für Etikett <paramref name="index"/>; <paramref name="source"/> liefert den Wert der Rücksetz-Datenquelle je Index.</summary>
    public CounterValue At(int index, Func<int, string?> source)
    {
        if (Spec.Unreadable is { } file) return Failure(() => Format(DataStrings.Data_Counter_Unreadable, Spec.Name, file));
        if (Spec.IsClosedForm) return Closed(index);
        if (index < _index || _index < 0)
        {
            _index = 0;
            _lastSource = Spec.ResetOnChangeOf is null ? null : source(0);
            bool changed = Spec.LastSource is { } last && _lastSource is { } first && RememberedValue.Mark(first) != last;
            _current = changed ? new CounterRun(Spec with { Initial = Spec.Restart, InitialRepeat = 0 }).Initial() : Initial();
        }
        while (_index < index)
        {
            int next = _index + 1;
            var value = _current;
            if (value.Ok) value = value.Repeat + 1 >= Spec.Each ? Advance(value, next) : value with { Repeat = value.Repeat + 1 };
            if (Spec.ResetOnChangeOf is not null)
            {
                var now = source(next);
                if (!string.Equals(now, _lastSource, StringComparison.Ordinal)) value = Parse(Spec.Restart, next) with { Repeat = 0 };
                _lastSource = now;
            }
            _current = value;
            _index = next;
        }
        return _current;
    }

    /// <summary>Wert und Stand nach <paramref name="count"/> Etiketten (für den gemerkten Wert und globale Variablen).</summary>
    public CounterValue After(int count, Func<int, string?> source) => At(count, source);

    private CounterValue Closed(int index)
    {
        if (!long.TryParse(Spec.Initial, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var start))
            return Failure(() => Format(DataStrings.Data_Counter_StartInvalid, Spec.Name, Spec.Initial));
        int repeatEach = Spec.Each;
        long position = (long)index + Spec.InitialRepeat;
        var result = (Int128)start + (Int128)Spec.Step * (position / repeatEach);
        if (result < long.MinValue || result > long.MaxValue)
        {
            int label = index + 1;
            string last = FirstOverflowIndex() is { } first && first > 0 ? Closed((int)(first - 1)).Text! : Spec.Initial;
            return Ended(() => Format(Strings.Data_Counter_Overflow, Spec.Name, label), last, null);
        }
        return new CounterValue(((long)result).ToString(CultureInfo.InvariantCulture), (long)result, null, (int)(position % repeatEach));
    }

    /// <summary>Index des ersten Etiketts, bei dem ein Zähler in geschlossener Form den Bereich von long verlässt.</summary>
    public Int128? FirstOverflowIndex()
    {
        if (!Spec.IsClosedForm || Spec.Step == 0 || Spec.RepeatEach < 1) return null;
        if (!long.TryParse(Spec.Initial, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var start)) return null;
        Int128 step = Spec.Step;
        Int128 begin = start;
        var room = step > 0 ? (Int128)long.MaxValue - begin : begin - long.MinValue;
        var stepSize = step > 0 ? step : -step;
        var firstStep = room / stepSize + 1;
        return firstStep * Spec.RepeatEach - Spec.InitialRepeat;
    }

    private CounterValue Initial()
    {
        var value = Parse(Spec.Initial, 0);
        if (!value.Ok) return value;
        bool used = Spec.InitialRepeat >= Spec.Each;
        if (used)
        {
            // Der gemerkte Wert ist verbraucht: weiter mit dem nächsten – hinter der Grenze mit dem Neubeginn, sonst ist der Zähler zu Ende
            value = Advance(value, 0);
            // Der Zähler beginnt je Wert der anderen Datenquelle neu (Kartons je Auftrag): Sein Ende gilt nur für diesen Wert
            if (!value.Ok && Spec.ResetOnChangeOf is not null) value = Parse(Spec.Restart, 0);
            if (!value.Ok) return value;
        }
        // Der Anfangswert muss in den Grenzen liegen
        if (Spec.Maximum is { } max && Compare(value.Text!, max) is > 0)
            return Failure(() => Format(DataStrings.Data_Counter_AboveMaximum, Spec.Name, 1, Spec.Maximum));
        if (Spec.Minimum is { } min && Compare(value.Text!, min) is < 0)
            return Failure(() => Format(DataStrings.Data_Counter_BelowMinimum, Spec.Name, 1, Spec.Minimum));
        return used ? value : value with { Repeat = Math.Max(0, Spec.InitialRepeat) };
    }

    private CounterValue Parse(string text, int index)
    {
        if (Spec.Mode == CounterMode.Numeric)
        {
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                return Failure(() => Format(DataStrings.Data_Counter_StartInvalid, Spec.Name, text));
            return new CounterValue(number.ToString(CultureInfo.InvariantCulture), number, null, 0);
        }
        if (CounterArithmetic.ToNumber(text, Spec.Mode, Spec.Alphabet) is null)
            return Failure(() => Format(DataStrings.Data_Counter_NotCountable, Spec.Name, text));
        var padded = Spec.FixedWidth is { } width ? CounterArithmetic.PadLeft(text, width, Spec.Mode, Spec.Alphabet) : text;
        _ = index;
        return new CounterValue(padded, 0, null, 0);
    }

    /// <summary>Weiterzählen um einen Schritt mit Grenzen und Neubeginn (DA-205, DA-218).</summary>
    private CounterValue Advance(CounterValue value, int index)
    {
        int label = index + 1;
        bool up = Spec.Step > 0;
        string? next;
        if (Spec.Mode == CounterMode.Numeric)
        {
            var sum = (Int128)value.Number + Spec.Step;
            if (sum < long.MinValue || sum > long.MaxValue) next = null;
            else next = ((long)sum).ToString(CultureInfo.InvariantCulture);
        }
        else next = CounterArithmetic.TryAdd(value.Text!, new BigInteger(Spec.Step), Spec.Mode, Spec.Alphabet, out var added) ? added : null;
        if (next is null || IsTooLong(next))
        {
            if (Spec.Rollover) return Restarted(up, index);
            return Ended(() => Format(Strings.Data_Counter_Overflow, Spec.Name, label), value.Text!, next);
        }
        if (up && Spec.Maximum is { } max && Compare(next, max) is > 0)
            return Spec.Rollover ? Restarted(up, index) : Ended(() => Format(DataStrings.Data_Counter_AboveMaximum, Spec.Name, label, max), value.Text!, next);
        if (!up && Spec.Minimum is { } min && Compare(next, min) is < 0)
            return Spec.Rollover ? Restarted(up, index) : Ended(() => Format(DataStrings.Data_Counter_BelowMinimum, Spec.Name, label, min), value.Text!, next);
        return Parse(next, index);
    }

    /// <summary>Passt der Wert nicht in die feste Länge (ein Vorzeichen zählt nicht)?</summary>
    private bool IsTooLong(string text) => Spec.FixedWidth is { } width && (Spec.Mode == CounterMode.Numeric ? text.TrimStart('-') : text).Length > width;

    /// <summary>Neubeginn: aufwärts beim Minimum (sonst Startwert), abwärts beim Maximum (sonst Startwert).</summary>
    private CounterValue Restarted(bool up, int index) => Parse((up ? Spec.Minimum : Spec.Maximum) ?? Spec.Restart, index);

    /// <summary>Vergleich im Zählsystem; null = nicht vergleichbar.</summary>
    public int? Compare(string a, string b)
    {
        if (Spec.Mode == CounterMode.Numeric)
            return long.TryParse(a, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var x)
                && long.TryParse(b.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var y) ? x.CompareTo(y) : null;
        return CounterArithmetic.Compare(a, b.Trim(), Spec.Mode, Spec.Alphabet);
    }

    /// <summary>Der Zähler ist nach <paramref name="last"/> zu Ende; <paramref name="beyond"/> läge hinter der Grenze.</summary>
    private CounterValue Ended(Func<string> message, string last, string? beyond) => new(last, 0, message, CounterValue.Used) { Beyond = beyond };

    private static CounterValue Failure(Func<string> message) => new(null, 0, message, 0);

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}

/// <summary>Rücksetzen eines Zählers mit Datum bzw. Uhrzeit (DA-207 … DA-217): Wurde seit dem letzten Lauf eine Grenze überschritten?</summary>
internal static class DateResets
{
    /// <summary>Liegt zwischen <paramref name="last"/> und <paramref name="now"/> ein Rücksetzzeitpunkt?</summary>
    public static bool Crossed(CounterDateReset reset, DateTimeOffset last, DateTimeOffset now)
    {
        var a = last.DateTime;
        var b = now.DateTime;
        if (b <= a) return false;
        switch (reset.Kind)
        {
            case CounterResetKind.Second:
                return Truncate(a, TimeSpan.TicksPerSecond) != Truncate(b, TimeSpan.TicksPerSecond);
            case CounterResetKind.Minute:
                return Truncate(a, TimeSpan.TicksPerMinute) != Truncate(b, TimeSpan.TicksPerMinute);
            case CounterResetKind.Hour:
                return Truncate(a, TimeSpan.TicksPerHour) != Truncate(b, TimeSpan.TicksPerHour);
            case CounterResetKind.Date:
                return a.Date != b.Date;
            case CounterResetKind.Month:
                return a.Year != b.Year || a.Month != b.Month;
            case CounterResetKind.Year:
                return a.Year != b.Year;
            case CounterResetKind.DayOfMonth:
            {
                int day = Math.Clamp(reset.Day ?? 1, 1, 31);
                // Nächster Monatstag nach dem letzten Lauf (in kurzen Monaten der letzte Tag)
                var month = new DateTime(a.Year, a.Month, 1);
                for (int i = 0; i < 2400; i++, month = month.AddMonths(1))
                {
                    var candidate = month.AddDays(Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
                    if (candidate > a) return candidate <= b;
                }
                return false;
            }
            case CounterResetKind.Weekday:
            {
                if (reset.Day is not { } weekday) return ISOWeek.GetYear(a) != ISOWeek.GetYear(b) || ISOWeek.GetWeekOfYear(a) != ISOWeek.GetWeekOfYear(b);
                int target = Math.Clamp(weekday, 1, 7);
                var candidate = a.Date.AddDays(1);
                while (DateTimeFormat.WeekdayNumber(candidate.DayOfWeek) != target) candidate = candidate.AddDays(1);
                return candidate <= b;
            }
            case CounterResetKind.TimeOfDay:
            {
                if (!TimeSpan.TryParseExact(reset.Time ?? "00:00:00", ["hh\\:mm\\:ss", "hh\\:mm", "h\\:mm"], CultureInfo.InvariantCulture, out var time)) time = TimeSpan.Zero;
                var candidate = a.Date + time;
                if (candidate <= a) candidate = candidate.AddDays(1);
                return candidate <= b;
            }
            default:
                return false;
        }
    }

    private static long Truncate(DateTime time, long unit) => time.Ticks / unit;
}
