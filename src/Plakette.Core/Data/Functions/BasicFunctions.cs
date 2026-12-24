// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Resources;

namespace Plakette.Core.Data;

/// <summary>
/// Die einfachen Funktionen (Kapitel 14 DA-321 … DA-371): Verketten, Teilstring, Linear, Datumsversatz, Formel, Mit
/// Datei verknüpfen, Mit Objekt verknüpfen.
/// </summary>
internal static class BasicFunctions
{
    /// <summary>Größte Datei für „Mit Datei verknüpfen“ als Text.</summary>
    public const int MaxLinkedFileBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Liest eine verknüpfte Datei höchstens bis <see cref="MaxLinkedFileBytes"/> (SEC-022: nie erst alles lesen und dann
    /// prüfen); größer = <see cref="FileTooLargeException"/>.
    /// </summary>
    internal static byte[] ReadLimited(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxLinkedFileBytes) throw new FileTooLargeException();
        }
        return buffer.ToArray();
    }

    /// <summary>Die verknüpfte Datei ist größer als <see cref="MaxLinkedFileBytes"/>.</summary>
    internal sealed class FileTooLargeException : IOException;

    /// <summary>
    /// Verketten: die Teile in Reihenfolge, das Trennzeichen (mit Sonderzeichen-Syntax) nur zwischen zwei Teilen; mit
    /// „Leere Werte ignorieren“ fallen leere Teile weg, sodass kein doppeltes Trennzeichen entsteht (DA-325 … DA-330).
    /// Das gilt in Vorschau, Druck und Export gleich (DA-712).
    /// </summary>
    public static FunctionResult Concatenate(ConcatenateFunction function, IFunctionContext context)
    {
        var values = new List<string>();
        foreach (var part in function.Parts ?? [])
        {
            var result = context.Render(part);
            if (result.Error is not null) return result;
            if (function.IgnoreEmpty && !context.Options.PrintEmptyElements && result.Value!.Length == 0) continue;
            values.Add(result.Value!);
        }
        return FunctionResult.Ok(string.Join(SpecialCharacters.Decode(function.Separator ?? ""), values));
    }

    /// <summary>
    /// Teilstring: feste Position (Zeichen überspringen, Länge, 0 = bis zum Ende) oder das n-te Feld zwischen
    /// Trennzeichen mit Textqualifizierer (DA-349 … DA-354). Gezählt werden Textelemente (ein Zeichen mit Akzent oder ein
    /// Emoji ist eines).
    /// </summary>
    public static FunctionResult Substring(SubstringFunction function, IFunctionContext context)
    {
        var input = context.Render(function.Input);
        if (input.Error is not null) return input;
        string text = input.Value!;
        if (function.Mode == SubstringMode.Delimited)
        {
            var fields = SplitDelimited(text, SpecialCharacters.Decode(function.Delimiter ?? ","), function.Qualifier ?? "");
            int number = Math.Max(1, function.FieldNumber);
            return FunctionResult.Ok(number <= fields.Count ? fields[number - 1] : "");
        }
        var elements = TextElements(text);
        int offset = Math.Max(0, function.Offset);
        if (offset >= elements.Count) return FunctionResult.Ok("");
        int length = function.Length <= 0 ? elements.Count - offset : Math.Min(function.Length, elements.Count - offset);
        return FunctionResult.Ok(string.Concat(elements.Skip(offset).Take(length)));
    }

    /// <summary>Teilt eine Zeile in Felder; ein Feld in Qualifizierern darf den Trenner enthalten, ein doppelter Qualifizierer ist ein Zeichen.</summary>
    internal static List<string> SplitDelimited(string text, string delimiter, string qualifier)
    {
        var fields = new List<string>();
        if (delimiter.Length == 0)
        {
            fields.Add(text);
            return fields;
        }
        var current = new StringBuilder();
        bool quoted = false;
        int i = 0;
        while (i < text.Length)
        {
            if (qualifier.Length > 0 && string.CompareOrdinal(text, i, qualifier, 0, qualifier.Length) == 0)
            {
                if (quoted && string.CompareOrdinal(text, i + qualifier.Length, qualifier, 0, qualifier.Length) == 0)
                {
                    current.Append(qualifier);
                    i += 2 * qualifier.Length;
                    continue;
                }
                quoted = !quoted;
                i += qualifier.Length;
                continue;
            }
            if (!quoted && string.CompareOrdinal(text, i, delimiter, 0, delimiter.Length) == 0)
            {
                fields.Add(current.ToString());
                current.Clear();
                i += delimiter.Length;
                continue;
            }
            current.Append(text[i]);
            i++;
        }
        fields.Add(current.ToString());
        return fields;
    }

    private static List<string> TextElements(string text)
    {
        var list = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext()) list.Add(enumerator.GetTextElement());
        return list;
    }

    /// <summary>Linear: x · a + b, x / a + b, x · a − b oder x / a − b mit Ausgabe-Zahlformat (DA-360 … DA-368).</summary>
    public static FunctionResult Linear(LinearFunction function, IFunctionContext context)
    {
        var input = context.Render(function.Input);
        if (input.Error is not null) return input;
        if (!TryNumber(input.Value!, context.Culture, out var x))
            return FunctionResult.Fail(Format(DataStrings.Data_Function_NotANumber, input.Value!));
        decimal a = function.Factor, b = function.Addend;
        bool divide = function.Operation is LinearOperation.DivideAdd or LinearOperation.DivideSubtract;
        if (divide && a == 0) return FunctionResult.Fail(DataStrings.Data_Function_DivideByZero);
        decimal result;
        try
        {
            decimal scaled = divide ? x / a : x * a;
            result = function.Operation is LinearOperation.MultiplySubtract or LinearOperation.DivideSubtract ? scaled - b : scaled + b;
        }
        catch (OverflowException)
        {
            return FunctionResult.Fail(DataStrings.Data_Function_Overflow);
        }
        return FunctionResult.Ok(NumberFormatting.Format(result, function.OutputFormat, context.Culture, currency: false));
    }

    /// <summary>Eine Zahl in der Kultur der Variablen, sonst in invarianter Schreibweise (Punkt als Dezimaltrenner).</summary>
    internal static bool TryNumber(string text, CultureInfo culture, out decimal value) =>
        NumberFormatting.TryRead(text, null, culture, currency: false, out value);

    /// <summary>
    /// Datumsversatz: das Datum des Eingangs (Format oder Kultur) um Jahre, Monate und Tage versetzt (je fest oder aus
    /// einer Datenquelle, negativ erlaubt) im Ausgabeformat (DA-355 … DA-359).
    /// </summary>
    public static FunctionResult DateOffset(DateOffsetFunction function, IFunctionContext context)
    {
        var input = context.Render(function.Input);
        if (input.Error is not null) return input;
        if (!DateTimeFormat.TryParse(input.Value, function.InputFormat, context.Culture, out var date))
            return FunctionResult.Fail(Format(DataStrings.Data_Function_NotADate, input.Value!, function.InputFormat ?? ""));
        int[] amounts = new int[3];
        string?[] sources = [function.Years, function.Months, function.Days];
        for (int i = 0; i < 3; i++)
        {
            var amount = context.Render(string.IsNullOrWhiteSpace(sources[i]) ? "0" : sources[i]);
            if (amount.Error is not null) return amount;
            if (!int.TryParse(amount.Value!.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amounts[i]))
                return FunctionResult.Fail(Format(DataStrings.Data_Function_NotAnInteger, amount.Value!));
        }
        try
        {
            var shifted = date.AddYears(amounts[0]).AddMonths(amounts[1]).AddDays(amounts[2]);
            var format = string.IsNullOrEmpty(function.OutputFormat) ? DateTimeVariable.DefaultFormat : function.OutputFormat;
            return FunctionResult.Ok(DateTimeFormat.Format(new DateTimeOffset(DateTime.SpecifyKind(shifted, DateTimeKind.Unspecified), TimeSpan.Zero), format, context.Culture));
        }
        catch (ArgumentOutOfRangeException)
        {
            return FunctionResult.Fail(DataStrings.Data_Function_DateOutOfRange);
        }
        catch (FormatException)
        {
            return FunctionResult.Fail(Format(DataStrings.Data_Function_FormatInvalid, function.OutputFormat ?? ""));
        }
    }

    /// <summary>Formel (E10) über die Formel-Engine; ohne Engine bzw. mit abgeschalteten Formeln ein Fehler.</summary>
    public static FunctionResult Formula(FormulaFunction function, IFunctionContext context)
    {
        if (!context.Options.ExecuteFormulas) return FunctionResult.Ok("");
        if (FormulaEngines.Current is not { } engine) return FunctionResult.Fail(DataStrings.Data_Function_NoFormulaEngine);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(context.Options.FormulaTimeout);
        var result = engine.Evaluate(function.Expression ?? "", context.Values, timeout.Token);
        return result.Error is { } error ? FunctionResult.Fail(error) : FunctionResult.Ok(result.Value ?? "");
    }

    /// <summary>
    /// Mit Datei verknüpfen (DA-369 … DA-371): der Text der Datei in der gewählten Kodierung (Auto = nach BOM, sonst
    /// UTF-8) oder – als Grafik – der vollständige Pfad (für Bildobjekte). Relative Namen gelten zum Ordner des Etiketts.
    /// </summary>
    public static FunctionResult FileLink(FileLinkFunction function, IFunctionContext context)
    {
        var name = context.Render(function.FileName);
        if (name.Error is not null) return name;
        string fileName = name.Value!.Trim();
        if (fileName.Length == 0) return FunctionResult.Fail(DataStrings.Data_Function_FileNameEmpty);
        string path;
        try
        {
            // Wie Path.GetFullPath; unter Linux/macOS bleibt „\\server\…“ (auch als Ordner des Etiketts) ein anderer Rechner
            path = Security.PathGuard.FullPath(fileName, context.LabelDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return FunctionResult.Fail(Format(DataStrings.Data_Function_FileUnreadable, fileName));
        }
        if (function.Content == FileLinkContent.Graphic) return FunctionResult.Ok(path);
        // SEC-001/SEC-022: Dateien auf anderen Rechnern nur nach dem Pfad-Wächter, Geräte (CON, /dev/zero) nie – vor dem Zugriff
        if (Security.PathGuard.Denial(path) is { } denied) return FunctionResult.Fail(denied);
        byte[] bytes;
        try
        {
            bytes = context.ReadFile(path);
        }
        catch (FileTooLargeException)
        {
            return FunctionResult.Fail(Format(DataStrings.Data_Function_FileTooLarge, path, MaxLinkedFileBytes / (1024 * 1024)));
        }
        catch (FileNotFoundException)
        {
            return FunctionResult.Fail(Format(DataStrings.Data_Function_FileMissing, path));
        }
        catch (DirectoryNotFoundException)
        {
            return FunctionResult.Fail(Format(DataStrings.Data_Function_FileMissing, path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return FunctionResult.Fail(Format(DataStrings.Data_Function_FileUnreadable, path));
        }
        if (bytes.Length > MaxLinkedFileBytes) return FunctionResult.Fail(Format(DataStrings.Data_Function_FileTooLarge, path, MaxLinkedFileBytes / (1024 * 1024)));
        return FunctionResult.Ok(Decode(bytes, function.Encoding));
    }

    /// <summary>Text einer Datei in der Kodierung; Auto erkennt UTF-8, UTF-16 LE/BE am BOM, sonst UTF-8.</summary>
    internal static string Decode(byte[] bytes, FileEncoding encoding)
    {
        switch (encoding)
        {
            case FileEncoding.Ascii:
                return Encoding.ASCII.GetString(bytes);
            case FileEncoding.Utf16:
                return StripBom(Encoding.Unicode.GetString(bytes));
            case FileEncoding.Utf16BigEndian:
                return StripBom(Encoding.BigEndianUnicode.GetString(bytes));
            case FileEncoding.Windows1252:
                return Latin1252.GetString(bytes);
            case FileEncoding.Utf8:
                return StripBom(new UTF8Encoding(false).GetString(bytes));
            default:
                if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
                return StripBom(new UTF8Encoding(false).GetString(bytes));
        }
    }

    private static string StripBom(string text) => text.Length > 0 && text[0] == '﻿' ? text[1..] : text;

    private static Encoding Latin1252
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1252);
        }
    }

    /// <summary>Mit Objekt verknüpfen: der aufgelöste Inhalt des Objekts (DA-626).</summary>
    public static FunctionResult ObjectLink(ObjectLinkFunction function, IFunctionContext context) => context.ObjectContent(function.ObjectId ?? "");

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
