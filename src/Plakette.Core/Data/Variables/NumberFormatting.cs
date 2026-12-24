// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;

namespace Plakette.Core.Data;

/// <summary>
/// Zahlen- und Währungsformat (Kapitel 14 DA-184 … DA-192): Dezimaltrenner, Nachkommastellen, Tausendertrenner,
/// Währungssymbol und seine Lage bei positiven und negativen Werten. Gerechnet wird mit <see cref="decimal"/>, gerundet
/// kaufmännisch (Hälften von null weg).
/// </summary>
public static class NumberFormatting
{
    /// <summary>Größte Zahl der Nachkommastellen.</summary>
    public const int MaxDecimals = 15;

    /// <summary>
    /// Formatiert eine Zahl. Ohne <paramref name="format"/> mit so vielen Nachkommastellen wie nötig und dem Dezimaltrenner
    /// der Kultur; mit Format und ohne <see cref="NumberFormatSettings.Decimals"/> mit der Stellenzahl der Kultur (DA-186).
    /// </summary>
    /// <param name="value">Der Wert.</param>
    /// <param name="format">Das Format; null = Kultur.</param>
    /// <param name="culture">Die Kultur für alles, was das Format offen lässt.</param>
    /// <param name="currency">Währung: Symbol und Muster der Kultur als Standard.</param>
    public static string Format(decimal value, NumberFormatSettings? format, CultureInfo culture, bool currency)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var info = culture.NumberFormat;
        if (format is null && !currency)
            return value.ToString("0.############################", culture);

        int decimals = Math.Clamp(format?.Decimals ?? (currency ? info.CurrencyDecimalDigits : info.NumberDecimalDigits), 0, MaxDecimals);
        decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        decimal magnitude = Math.Abs(rounded);
        string decimalSeparator = format?.DecimalSeparator ?? (currency ? info.CurrencyDecimalSeparator : info.NumberDecimalSeparator);
        string groupSeparator = format?.ThousandsSeparator ?? (currency ? info.CurrencyGroupSeparator : info.NumberGroupSeparator);
        bool group = format?.UseThousandsSeparator ?? currency;

        string digits = magnitude.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        int point = digits.IndexOf('.', StringComparison.Ordinal);
        string integer = point < 0 ? digits : digits[..point];
        string fraction = point < 0 ? "" : digits[(point + 1)..];
        var number = new StringBuilder();
        if (group && integer.Length > 3)
        {
            int first = integer.Length % 3;
            if (first > 0) number.Append(integer, 0, first);
            for (int i = first; i < integer.Length; i += 3)
            {
                if (number.Length > 0) number.Append(groupSeparator);
                number.Append(integer, i, 3);
            }
        }
        else number.Append(integer);
        if (decimals > 0) number.Append(decimalSeparator).Append(fraction);

        string symbol = format?.CurrencySymbol ?? (currency ? info.CurrencySymbol : "");
        bool negative = rounded < 0;
        string pattern = negative
            ? format?.NegativePattern ?? (currency ? NegativeCurrencyPattern(info.CurrencyNegativePattern) : "-n")
            : format?.PositivePattern ?? (currency ? PositiveCurrencyPattern(info.CurrencyPositivePattern) : "n");
        return ApplyPattern(pattern, number.ToString(), symbol, negative ? info.NegativeSign : "");
    }

    /// <summary>
    /// Liest eine Zahl nach dem Eingabeformat (DA-099): Dezimal- und Tausendertrenner des Formats bzw. der Kultur,
    /// Währungssymbol, Minus vorn oder hinten, Klammern für negative Werte. Leerraum außen ist erlaubt; Tausendertrenner nur
    /// vor dem Dezimaltrenner und nur zwischen Dreiergruppen (<see cref="TryRead"/> für Werte mit Dezimalpunkt).
    /// </summary>
    public static bool TryParse(string? text, NumberFormatSettings? format, CultureInfo culture, bool currency, out decimal value)
    {
        ArgumentNullException.ThrowIfNull(culture);
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var info = culture.NumberFormat;
        string decimalSeparator = format?.DecimalSeparator ?? (currency ? info.CurrencyDecimalSeparator : info.NumberDecimalSeparator);
        string groupSeparator = format?.ThousandsSeparator ?? (currency ? info.CurrencyGroupSeparator : info.NumberGroupSeparator);
        string s = text.Trim();
        foreach (var symbol in new[] { format?.CurrencySymbol, currency ? info.CurrencySymbol : null })
            if (!string.IsNullOrEmpty(symbol)) s = s.Replace(symbol, "", StringComparison.Ordinal);
        bool negative = false;
        s = s.Trim();
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            negative = true;
            s = s[1..^1].Trim();
        }
        foreach (var sign in new[] { info.NegativeSign, "-", "−" })
        {
            if (string.IsNullOrEmpty(sign)) continue;
            if (s.StartsWith(sign, StringComparison.Ordinal)) { negative = !negative; s = s[sign.Length..].Trim(); break; }
            if (s.EndsWith(sign, StringComparison.Ordinal)) { negative = !negative; s = s[..^sign.Length].Trim(); break; }
        }
        if (s.StartsWith('+')) s = s[1..].Trim();
        int point = decimalSeparator.Length > 0 ? s.IndexOf(decimalSeparator, StringComparison.Ordinal) : -1;
        string integer = point < 0 ? s : s[..point];
        string fraction = point < 0 ? "" : s[(point + decimalSeparator.Length)..];
        if (groupSeparator.Length > 0 && groupSeparator != decimalSeparator) integer = WithoutGroups(integer, groupSeparator, currency ? info.CurrencyGroupSizes : info.NumberGroupSizes);
        if (integer.Length + fraction.Length == 0 || !integer.All(char.IsAsciiDigit) || !fraction.All(char.IsAsciiDigit)) return false;
        if (!decimal.TryParse(integer + "." + fraction, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)) return false;
        value = negative ? -parsed : parsed;
        return true;
    }

    /// <summary>
    /// Liest eine Zahl wie <see cref="TryParse"/> und, wenn das nicht geht, in invarianter Schreibweise (Punkt als
    /// Dezimaltrenner, ohne Gruppen) – der eine Weg für Werte, die eine Datei, Waage oder ein anderes Programm liefert.
    /// Im Deutschen ist „1.5“ damit 1,5; „1.234“ bleibt 1234, weil es eine gültige Gruppe ist.
    /// </summary>
    public static bool TryRead(string? text, NumberFormatSettings? format, CultureInfo culture, bool currency, out decimal value) =>
        TryParse(text, format, culture, currency, out value)
        || decimal.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Der Vorkommateil ohne Tausendertrenner. Sie gelten nur an den richtigen Stellen: vorn ein bis drei Ziffern ohne
    /// führende Null, dahinter Dreiergruppen (oder die Gruppen der Kultur, z. B. 12,34,567 in Indien). Sonst bleibt der
    /// Text stehen und ist damit keine Zahl – „1.5“ ist im Deutschen nicht 15 und „0.500“ nicht 500.
    /// </summary>
    private static string WithoutGroups(string integer, string separator, int[] sizes)
    {
        // Ein schmales oder geschütztes Leerzeichen der Kultur auch als normales Leerzeichen (nicht tippbar)
        if (separator.Trim().Length == 0)
        {
            integer = integer.Replace('\u00A0', ' ').Replace('\u202F', ' ');
            separator = " ";
        }
        var groups = integer.Split(separator);
        if (groups.Length == 1 || groups[0].Length is < 1 or > 3 || groups[0][0] == '0' || groups[^1].Length != 3) return integer;
        int inner = groups.Length == 2 ? 3 : groups[1].Length;
        bool valid = inner == 3 || (sizes is [3, var size, ..] && inner == size && groups[0].Length <= size);
        return valid && groups[1..^1].All(g => g.Length == inner) ? string.Concat(groups) : integer;
    }

    /// <summary>Anzahl der Ziffern einer Zahl als Text (ohne Vorzeichen, Trenner und Symbol) – für „Länge begrenzen“ bei Zahlen (DA-193).</summary>
    public static int DigitCount(string text) => (text ?? "").Count(char.IsAsciiDigit);

    private static string ApplyPattern(string pattern, string number, string symbol, string negativeSign)
    {
        var sb = new StringBuilder();
        foreach (char c in pattern)
        {
            switch (c)
            {
                case 'n': sb.Append(number); break;
                case '$': sb.Append(symbol); break;
                case '-': sb.Append(negativeSign.Length > 0 ? negativeSign : "-"); break;
                default: sb.Append(c); break;
            }
        }
        // Ohne Symbol kein doppelter Leerraum
        return symbol.Length == 0 ? sb.ToString().Trim() : sb.ToString();
    }

    private static string PositiveCurrencyPattern(int pattern) => pattern switch
    {
        0 => "$n",
        1 => "n$",
        2 => "$ n",
        _ => "n $",
    };

    private static string NegativeCurrencyPattern(int pattern) => pattern switch
    {
        0 => "($n)",
        1 => "-$n",
        2 => "$-n",
        3 => "$n-",
        4 => "(n$)",
        5 => "-n$",
        6 => "n-$",
        7 => "n$-",
        8 => "-n $",
        9 => "-$ n",
        10 => "n $-",
        11 => "$ n-",
        12 => "$ -n",
        13 => "n- $",
        14 => "($ n)",
        15 => "(n $)",
        _ => "$- n",
    };
}
