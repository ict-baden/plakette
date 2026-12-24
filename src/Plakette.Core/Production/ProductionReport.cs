// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json;
using Plakette.Core.Resources;

namespace Plakette.Core.Production;

/// <summary>Format eines Prüfberichts.</summary>
public enum ReportFormat
{
    /// <summary>Eine HTML-Seite ohne äußere Verweise (zum Lesen, Drucken, Ablegen).</summary>
    Html,
    /// <summary>CSV mit Semikolon (Tabellenkalkulation).</summary>
    Csv,
    /// <summary>JSON (Weiterverarbeitung).</summary>
    Json,
}

/// <summary>
/// Prüfbericht des Druckprotokolls (Kapitel 14 IC-616, IC-617, IC-672): Einträge eines Zeitraums mit Ergebnis der
/// Kettenprüfung und Kontrollwert (letzter Hash) – als HTML, CSV oder JSON, in der Sprache der Oberfläche.
/// </summary>
public static class ProductionReport
{
    /// <summary>Text einer Art in der Sprache der Oberfläche.</summary>
    public static string KindName(ProductionEventKind kind) => kind switch
    {
        ProductionEventKind.Printed => ProductionStrings.Production_Kind_Printed,
        ProductionEventKind.Failed => ProductionStrings.Production_Kind_Failed,
        ProductionEventKind.Cancelled => ProductionStrings.Production_Kind_Cancelled,
        ProductionEventKind.Blocked => ProductionStrings.Production_Kind_Blocked,
        ProductionEventKind.Reprinted => ProductionStrings.Production_Kind_Reprinted,
        ProductionEventKind.Saved => ProductionStrings.Production_Kind_Saved,
        ProductionEventKind.Approved => ProductionStrings.Production_Kind_Approved,
        ProductionEventKind.Revoked => ProductionStrings.Production_Kind_Revoked,
        ProductionEventKind.Automation => ProductionStrings.Production_Kind_Automation,
        ProductionEventKind.Exported => ProductionStrings.Production_Kind_Exported,
        ProductionEventKind.Sent => ProductionStrings.Production_Kind_Sent,
        _ => kind.ToString(),
    };

    /// <summary>Text einer Herkunft in der Sprache der Oberfläche.</summary>
    public static string SourceName(ProductionSource source) => source switch
    {
        ProductionSource.App => ProductionStrings.Production_Source_App,
        ProductionSource.CommandLine => ProductionStrings.Production_Source_CommandLine,
        ProductionSource.Hotfolder => ProductionStrings.Production_Source_Hotfolder,
        ProductionSource.Api => ProductionStrings.Production_Source_Api,
        ProductionSource.Library => ProductionStrings.Production_Source_Library,
        _ => ProductionStrings.Production_Source_Other,
    };

    /// <summary>Eine Zeile zum Eintrag: was geschah (Vorlage, Menge, Drucker, Grund).</summary>
    public static string Describe(ProductionEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string template = entry.TemplateName.Length > 0 ? entry.TemplateName : entry.Template ?? "";
        return entry.Kind switch
        {
            ProductionEventKind.Printed or ProductionEventKind.Sent or ProductionEventKind.Reprinted or ProductionEventKind.Failed or ProductionEventKind.Cancelled or ProductionEventKind.Blocked
                => Format(ProductionStrings.Production_Describe_Print, template.Length > 0 ? template : Strings.App_Document_Untitled,
                    entry.Quantity, entry.Copies, entry.Printer ?? "")
                   + (entry.Reason is { Length: > 0 } reason ? " · " + Format(ProductionStrings.Production_Describe_Reason, reason) : "")
                   + (entry.Kind is ProductionEventKind.Failed or ProductionEventKind.Blocked && entry.Message is { Length: > 0 } message ? " · " + message : ""),
            ProductionEventKind.Saved => Format(ProductionStrings.Production_Describe_Saved, template, (entry.Changes ?? []).Count),
            ProductionEventKind.Approved => Format(ProductionStrings.Production_Describe_Approved, template, TemplateHash.Short(entry.TemplateHash), entry.Comment ?? ""),
            ProductionEventKind.Revoked => Format(ProductionStrings.Production_Describe_Revoked, template, TemplateHash.Short(entry.TemplateHash), entry.Reason ?? ""),
            _ => entry.Message ?? "",
        };
    }

    /// <summary>Schreibt den Bericht über <paramref name="entries"/> mit dem Ergebnis von <paramref name="verification"/>.</summary>
    public static string Write(IReadOnlyList<ProductionEvent> entries, LogVerification verification, ReportFormat format, DateTimeOffset created, string? from = null, string? to = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(verification);
        return format switch
        {
            ReportFormat.Csv => Csv(entries),
            ReportFormat.Json => JsonReport(entries, verification, created),
            _ => Html(entries, verification, created, from, to),
        };
    }

    private static string VerificationText(LogVerification v) => v.Valid
        ? Format(ProductionStrings.Production_Verify_Ok, v.Entries, v.Files, v.LastSequence, v.LastHash)
        : v.Problem ?? "";

    private static string Html(IReadOnlyList<ProductionEvent> entries, LogVerification verification, DateTimeOffset created, string? from, string? to)
    {
        // Nur die Zeichen mit Bedeutung in HTML; Umlaute bleiben lesbar (die Seite ist UTF-8)
        static string E(string? text) => (text ?? "").Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);
        var sb = new StringBuilder();
        string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        sb.Append("<!DOCTYPE html>\n<html lang=\"").Append(E(language)).Append("\">\n<head>\n<meta charset=\"utf-8\">\n<title>")
          .Append(E(ProductionStrings.Production_Report_Title)).Append("</title>\n<style>")
          .Append("body{font-family:sans-serif;margin:24px;color:#111}table{border-collapse:collapse;width:100%;font-size:12px}")
          .Append("th,td{border:1px solid #bbb;padding:4px 6px;text-align:left;vertical-align:top}th{background:#eee}")
          .Append(".ok{color:#0a6b2e}.bad{color:#a00}code{font-size:11px}")
          .Append("</style>\n</head>\n<body>\n<h1>").Append(E(ProductionStrings.Production_Report_Title)).Append("</h1>\n<p>")
          .Append(E(Format(ProductionStrings.Production_Report_Created, created.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), Signature.CurrentUser(), Signature.CurrentMachine())))
          .Append("</p>\n");
        if (from is not null || to is not null) sb.Append("<p>").Append(E(Format(ProductionStrings.Production_Report_Range, from ?? "…", to ?? "…"))).Append("</p>\n");
        sb.Append("<p class=\"").Append(verification.Valid ? "ok" : "bad").Append("\"><strong>").Append(E(VerificationText(verification))).Append("</strong></p>\n");
        sb.Append("<table>\n<tr>");
        foreach (var head in Headers()) sb.Append("<th>").Append(E(head)).Append("</th>");
        sb.Append("</tr>\n");
        foreach (var entry in entries)
        {
            sb.Append("<tr>");
            foreach (var cell in Cells(entry)) sb.Append("<td>").Append(E(cell)).Append("</td>");
            sb.Append("</tr>\n");
        }
        sb.Append("</table>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static string Csv(IReadOnlyList<ProductionEvent> entries)
    {
        static string Q(string text) => text.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
        var sb = new StringBuilder();
        sb.Append(string.Join(';', Headers().Select(Q))).Append("\r\n");
        foreach (var entry in entries) sb.Append(string.Join(';', Cells(entry).Select(Q))).Append("\r\n");
        return sb.ToString();
    }

    private static string JsonReport(IReadOnlyList<ProductionEvent> entries, LogVerification verification, DateTimeOffset created)
    {
        var report = new { created, verification, entries };
        return JsonSerializer.Serialize(report, new JsonSerializerOptions(ProductionLog.JsonOptions) { WriteIndented = true });
    }

    private static string[] Headers() =>
    [
        ProductionStrings.Production_Column_Sequence, ProductionStrings.Production_Column_Time, ProductionStrings.Production_Column_Kind,
        ProductionStrings.Production_Column_User, ProductionStrings.Production_Column_Source, ProductionStrings.Production_Column_Template,
        ProductionStrings.Production_Column_Version, ProductionStrings.Production_Column_Quantity, ProductionStrings.Production_Column_Printer,
        ProductionStrings.Production_Column_Result, ProductionStrings.Production_Column_Details, ProductionStrings.Production_Column_Id,
    ];

    private static string[] Cells(ProductionEvent e) =>
    [
        e.Sequence.ToString(CultureInfo.InvariantCulture),
        e.Time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        KindName(e.Kind),
        e.User,
        SourceName(e.Source),
        e.Template ?? "",
        TemplateHash.Short(e.TemplateHash),
        e.Quantity > 0 ? Format(ProductionStrings.Production_Report_Amount, e.Quantity, e.Copies, e.Labels) : "",
        e.Printer ?? "",
        e.Success ? ProductionStrings.Production_Report_Success : ProductionStrings.Production_Report_NoSuccess,
        Details(e),
        e.Id,
    ];

    /// <summary>„Etikett 2“ beim Druck eines Etiketts einer Vorlage mit mehreren (<see cref="ProductionEvent.Label"/>), sonst null.</summary>
    public static string? LabelName(ProductionEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Label is { } number ? Format(JobStrings.Job_Page_LabelNumber, number) : null;
    }

    private static string Details(ProductionEvent e)
    {
        var parts = new List<string>();
        if (LabelName(e) is { } label) parts.Add(label);
        if (e.Reason is { Length: > 0 }) parts.Add(Format(ProductionStrings.Production_Describe_Reason, e.Reason));
        if (e.Comment is { Length: > 0 }) parts.Add(e.Comment);
        if (e.ReprintOf is { Length: > 0 }) parts.Add(Format(ProductionStrings.Production_Describe_ReprintOf, e.ReprintOf));
        if (e.Trigger is { Length: > 0 }) parts.Add(Format(ProductionStrings.Production_Describe_Trigger, e.Trigger));
        // Spezifikation 0.3 §7 C11: Druck über einen KI-Assistenten (C13: auch im CSV/HTML-Prüfbericht)
        if (e.Agent is { Length: > 0 }) parts.Add(Format(ProductionStrings.Production_Ui_Agent, e.Agent));
        if (e.Values is { Count: > 0 } values) parts.Add(string.Join(", ", values.Select(v => v.Key + "=" + v.Value)));
        foreach (var change in e.Changes ?? []) parts.Add(TemplateDiff.Describe(change));
        if (e.Message is { Length: > 0 } && e.Kind is not (ProductionEventKind.Printed or ProductionEventKind.Reprinted)) parts.Add(e.Message);
        return string.Join(" · ", parts);
    }

    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}

/// <summary>
/// Änderungsprotokoll einer Vorlage (Kapitel 14 IC-613): alle Fassungen (Speichern), Freigaben, Rückzüge und Drucke, die zu
/// dieser Datei bzw. zu einer ihrer Fassungen gehören – verkettet über die Fingerabdrücke.
/// </summary>
public static class TemplateHistory
{
    /// <summary>
    /// Die Einträge zur Vorlage: beginnend bei <paramref name="currentHash"/> (bzw. bei der Datei <paramref name="path"/>) über
    /// die Vorgänger rückwärts; älteste zuerst.
    /// </summary>
    public static IReadOnlyList<ProductionEvent> For(IReadOnlyList<ProductionEvent> log, string? path, string? currentHash)
    {
        ArgumentNullException.ThrowIfNull(log);
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? full = null;
        if (path is { Length: > 0 })
        {
            try { full = Library.ServerFiles.DisplayPath(Path.GetFullPath(path)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { full = path; }
        }
        if (currentHash is { Length: > 0 }) hashes.Add(currentHash);
        // Fassungen dieser Datei und ihre Vorgänger (auch unter anderem Namen gespeichert)
        foreach (var entry in log.Where(e => e.Kind == ProductionEventKind.Saved && SamePath(e.Template, full)))
            if (entry.TemplateHash is { } h) hashes.Add(h);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var entry in log.Where(e => e.Kind == ProductionEventKind.Saved && e.TemplateHash is not null && hashes.Contains(e.TemplateHash)))
                if (entry.PreviousHash is { } previous && hashes.Add(previous)) grew = true;
        }
        return log.Where(e => (e.TemplateHash is not null && hashes.Contains(e.TemplateHash)) || (e.Kind == ProductionEventKind.Saved && SamePath(e.Template, full)))
            .OrderBy(e => e.Sequence).ThenBy(e => e.Time).ToList();
    }

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && Settings.SettingsStore.PathComparer.Equals(a, b);
}
