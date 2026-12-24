// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Plakette.Core.Resources;

namespace Plakette.Core.Data.Databases;

/// <summary>
/// Prüft eine eigene Abfrage aus der Datei (SEC-005): genau eine Anweisung, die mit SELECT bzw. WITH beginnt, ohne
/// Schlüsselwörter und Funktionen, die schreiben, Dateien oder das Netz erreichen oder Prozeduren ausführen. Texte in
/// Anführungszeichen, Namen in Klammern bzw. Anführungszeichen und Kommentare zählen nicht – außer den Kommentaren
/// <c>/*! … */</c>, die MySQL und MariaDB ausführen: Damit ist die Abfrage immer abgelehnt.
/// </summary>
/// <remarks>
/// Das ist eine Allow-List der Form, keine vollständige SQL-Prüfung: Benutzerdefinierte Funktionen mit Nebenwirkungen
/// erkennt sie nicht. Deshalb liest Plakette zusätzlich in einer Transaktion, die zurückgerollt wird (PostgreSQL und MySQL
/// „READ ONLY“), und die eigentliche Grenze bleiben die Rechte des Datenbankkontos.
/// </remarks>
public static partial class SqlReadOnly
{
    /// <summary>Wörter, die eine lesende Abfrage nie braucht (außerhalb von Texten und Namen).</summary>
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        // Anweisungen, die innerhalb eines SELECT/WITH vorkommen können (SELECT … INTO, WITH x AS (DELETE …), FOR UPDATE)
        "INTO", "INSERT", "UPDATE", "DELETE", "MERGE", "UPSERT", "REPLACE_INTO", "DROP", "ALTER", "CREATE", "TRUNCATE", "GRANT",
        "REVOKE", "DENY", "EXEC", "EXECUTE", "CALL", "DECLARE", "PRAGMA", "ATTACH", "DETACH", "VACUUM", "COMMIT", "ROLLBACK",
        "SAVEPOINT", "PREPARE", "DEALLOCATE", "NOTIFY", "IMPERSONATE",
        // Zugriff auf Dateien, das Netz oder andere Server
        "OPENROWSET", "OPENDATASOURCE", "OPENQUERY", "OPENXML", "BULK", "COPY", "LOAD_FILE", "OUTFILE", "DUMPFILE", "HANDLER",
        // Warten, Server steuern
        "WAITFOR", "SHUTDOWN", "DBCC", "BACKUP", "RESTORE", "RECONFIGURE",
    };

    /// <summary>Funktionen und Prozeduren mit Zugriff auf Dateien, Netz, Zeit oder System (Anfang des Namens).</summary>
    [GeneratedRegex(@"^(xp_|sp_|pg_read|pg_ls_|pg_stat_file|pg_file|pg_sleep|pg_terminate|pg_cancel|pg_reload|lo_import|lo_export|lo_from|dblink|sys_exec|sys_eval|sleep$|benchmark$|get_lock$|utl_|dbms_|fn_xe_|fn_get_audit|fn_trace)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenFunction();

    // Wie Texte, Kommentare und Sonderzeichen gelesen werden, unterscheidet sich je Datenbank. Eine Abfrage muss nach jeder
    // Lesart harmlos sein – sonst ließe sich hinter einem Zeichen, das nur ein Dialekt als Kommentar oder Escape kennt, eine
    // zweite Anweisung verstecken.
    private readonly record struct Lexing(bool HashComment, bool BackslashEscape, bool DollarQuote, bool DashNeedsSpace);

    private static readonly Lexing[] Dialects =
    [
        new(false, false, false, false), // SQL-Norm, SQL Server, SQLite, Access, ODBC
        new(true, true, false, true),    // MySQL/MariaDB
        new(false, false, true, false),  // PostgreSQL
    ];

    /// <summary>Prüft die Abfrage; null = in Ordnung, sonst der Grund (übersetzt).</summary>
    public static string? Problem(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return DatabaseStrings.Database_Error_QueryNotReadOnly;
        foreach (var lexing in Dialects)
            if (Problem(sql, lexing) is { } problem) return problem;
        return null;
    }

    private static string? Problem(string sql, Lexing lexing)
    {
        if (!Strip(sql, lexing, out var code)) return DatabaseStrings.Database_Error_QueryNotReadOnly;
        var text = code.Trim();
        // Ein Semikolon am Ende ist erlaubt, sonst keins (eine Anweisung)
        text = text.TrimEnd();
        while (text.EndsWith(';')) text = text[..^1].TrimEnd();
        if (text.Contains(';', StringComparison.Ordinal)) return DatabaseStrings.Database_Error_QueryNotReadOnly;
        var words = Word().Matches(text).Select(m => m.Value).ToList();
        var first = words.FirstOrDefault();
        if (first is null || !(first.Equals("SELECT", StringComparison.OrdinalIgnoreCase) || first.Equals("WITH", StringComparison.OrdinalIgnoreCase)))
            return DatabaseStrings.Database_Error_QueryNotReadOnly;
        foreach (var word in words)
        {
            if (Forbidden.Contains(word) || ForbiddenFunction().IsMatch(word))
                return string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Error_QueryForbiddenWord, word.ToUpperInvariant());
        }
        return null;
    }

    /// <summary>Wie <see cref="Problem"/>, wirft aber.</summary>
    /// <exception cref="DatabaseException"><see cref="DatabaseErrorKind.Invalid"/> mit dem Grund.</exception>
    public static void Check(string? sql, string databaseName)
    {
        if (Problem(sql) is { } problem)
            throw new DatabaseException(DatabaseErrorKind.Invalid, string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Error_QueryRejected, databaseName, problem));
    }

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_$]*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    // MySQL (Reference Manual, „Comments“) führt den Inhalt von /*! … */ und /*!50000 … */ aus, MariaDB (Dokumentation,
    // „Comment Syntax“) dazu den von /*M! … */: für die Datenbank ist das kein Kommentar. Hinweise an den Optimierer
    // (/*+ … */) sind harmlos.
    private static bool IsExecutableComment(string sql, int start) =>
        string.CompareOrdinal(sql, start, "/*!", 0, 3) == 0 || string.Compare(sql, start, "/*M!", 0, 4, StringComparison.OrdinalIgnoreCase) == 0;

    // Entfernt Texte ('…', $tag$…$tag$), Namen ("…", `…`, […]) und Kommentare (--, #, /* */); false = nicht abgeschlossen
    // oder ein Kommentar, den der Server ausführt
    private static bool Strip(string sql, Lexing lexing, out string code)
    {
        var sb = new StringBuilder(sql.Length);
        int i = 0;
        while (i < sql.Length)
        {
            char c = sql[i];
            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-' && (!lexing.DashNeedsSpace || i + 2 >= sql.Length || char.IsWhiteSpace(sql[i + 2])) || c == '#' && lexing.HashComment)
            {
                while (i < sql.Length && sql[i] is not ('\n' or '\r')) i++;
                sb.Append(' ');
                continue;
            }
            if (c == '/' && next == '*')
            {
                int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0 || IsExecutableComment(sql, i)) { code = ""; return false; }
                i = end + 2;
                sb.Append(' ');
                continue;
            }
            if (c is '\'' or '"' or '`' or '[')
            {
                char close = c == '[' ? ']' : c;
                int j = i + 1;
                while (true)
                {
                    if (j >= sql.Length) { code = ""; return false; }
                    if (sql[j] == '\\' && lexing.BackslashEscape && c != '[' && j + 1 < sql.Length) { j += 2; continue; }
                    if (sql[j] == close)
                    {
                        if (j + 1 < sql.Length && sql[j + 1] == close) { j += 2; continue; }
                        break;
                    }
                    j++;
                }
                // Texte werden zu „''“, Namen zu einem neutralen Namen
                sb.Append(c is '\'' ? " '' " : " q ");
                i = j + 1;
                continue;
            }
            if (c == '$' && lexing.DollarQuote && DollarTag().Match(sql, i) is { Success: true } tag)
            {
                int end = sql.IndexOf(tag.Value, i + tag.Length, StringComparison.Ordinal);
                if (end < 0) { code = ""; return false; }
                sb.Append(" '' ");
                i = end + tag.Length;
                continue;
            }
            sb.Append(c);
            i++;
        }
        code = sb.ToString();
        return true;
    }

    [GeneratedRegex(@"\G\$[A-Za-z_]*\$", RegexOptions.CultureInvariant)]
    private static partial Regex DollarTag();
}
