// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Plakette.Cli;

/// <summary>
/// JSON auf der Standardausgabe: immer reines ASCII, alles andere als <c>\uXXXX</c>. In einer Pipe gilt die Codepage der
/// Konsole (<see cref="ConsoleSession"/>); dort fehlende Zeichen würden ersetzt, aus „ und “ entstünde ein <c>"</c> mitten im
/// Text und damit ungültiges JSON.
/// </summary>
internal static class CliJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary><paramref name="node"/> eingerückt und als reines ASCII.</summary>
    public static string Write(JsonNode node) => Ascii(node.ToJsonString(Options));

    /// <summary>
    /// Fertiges JSON als reines ASCII. Zeichen außerhalb von ASCII kommen in JSON nur in Zeichenketten vor, dort ist die
    /// Schreibweise <c>\uXXXX</c> gleichwertig (Zeichen über U+FFFF als zwei, RFC 8259 §7).
    /// </summary>
    public static string Ascii(string json)
    {
        if (System.Text.Ascii.IsValid(json)) return json;
        var text = new StringBuilder(json.Length + 64);
        foreach (char c in json)
        {
            if (char.IsAscii(c)) text.Append(c);
            else text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }
}
