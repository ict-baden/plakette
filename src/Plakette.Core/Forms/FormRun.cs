// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Data.Formulas;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

/// <summary>Ein geöffnetes Etikett im Ablauf („Etikett öffnen“): eine eigene Kopie, die Druckparameter ändern dürfen.</summary>
/// <param name="Document">Datei mit genau diesem Etikett (und den eingebetteten Dateien der Solution).</param>
/// <param name="Path">Pfad der Etikettdatei (dynamische Werte, relative Pfade); null = Teil der nicht gespeicherten Solution.</param>
/// <param name="Id">Kennung des Etiketts in der Solution bzw. der Pfad.</param>
public sealed record OpenedLabel(LabelDocument Document, string? Path, string Id);

/// <summary>
/// Gemeinsamer Zustand eines Ablaufs (FO-291): Drucker, Umleitung in eine Datei, Auftragsname, geöffnetes Etikett,
/// Sitzungsdruck, Datenfilter, Schleifentiefe. Er wirkt auf die nachfolgenden Aktionen desselben Ablaufs.
/// </summary>
public sealed class ActionContext
{
    /// <summary>Drucker für die folgenden Druckaktionen („Drucker setzen“); null = der des Etiketts bzw. der Standarddrucker.</summary>
    public string? PrinterName { get; internal set; }

    /// <summary>Umleitung in eine Datei; null = keine.</summary>
    public string? OutputFile { get; internal set; }

    /// <summary>An die Datei anhängen.</summary>
    public bool Append { get; internal set; }

    /// <summary>Die Umleitung gilt für alle folgenden Druckaktionen (sonst nur für die nächste).</summary>
    public bool RedirectAll { get; internal set; } = true;

    /// <summary>Umleitung in ein PDF; null = keine.</summary>
    public string? PdfFile { get; internal set; }

    /// <summary>An das PDF anhängen.</summary>
    public bool PdfAppend { get; internal set; }

    /// <summary>Die PDF-Umleitung gilt für alle folgenden Druckaktionen.</summary>
    public bool PdfAll { get; internal set; } = true;

    /// <summary>Name des Druckauftrags; null = Standard.</summary>
    public string? JobName { get; internal set; }

    /// <summary>Das geöffnete Etikett; null außerhalb von „Etikett öffnen“.</summary>
    public OpenedLabel? Label { get; internal set; }

    /// <summary>Gesammelte Druckdaten des Sitzungsdrucks; null außerhalb.</summary>
    internal List<byte[]>? SessionBuffer { get; set; }

    /// <summary>SEC-007: die gesammelten Teile des Sitzungsdrucks mit ihren Aufträgen (Prüfung und Protokoll beim Senden).</summary>
    internal List<FormRun.FormPrintPart>? SessionParts { get; set; }

    /// <summary>Drucker des Sitzungsdrucks (der erste Druck legt ihn fest).</summary>
    internal Printing.PrinterDefinition? SessionPrinter { get; set; }

    /// <summary>Ergebnis des letzten Datenfilters (Datenblöcke als Name → Wert).</summary>
    internal List<Dictionary<string, string>>? FilterBlocks { get; set; }

    /// <summary>Verschachtelungstiefe der Schleifen.</summary>
    public int LoopDepth { get; internal set; }

    /// <summary>Der Ablauf ist der Nachdruck der Druckstation: Ein gemerkter Zähler, der nach dem Startwert fragt, druckt dieselben Nummern noch einmal.</summary>
    internal bool Reprint { get; set; }

    /// <summary>Zähler je Aktion „Variable setzen“ mit Wiederholung (Kennung → Aufrufe).</summary>
    internal Dictionary<string, int> RepeatCounters { get; } = new(StringComparer.Ordinal);

    /// <summary>Hintergrundaktionen, die nach dem Ablauf laufen.</summary>
    internal List<(FormAction Action, int Depth)> Background { get; } = [];
}

/// <summary>Ein Ablauf: führt Aktionen der Reihe nach aus (FO-293), mit Bedingung, Fehlerbehandlung und Schleifen.</summary>
internal sealed partial class FormRun(FormSession session, ActionContext context)
{
    private readonly List<IDisposable> _resources = [];

    internal FormSession Session => session;
    internal ActionContext Context => context;
    private FormServices Services => session.Services;
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);

    /// <summary>Name einer Aktion für Meldungen: „Name (Id)“ (FO-211).</summary>
    internal static string NameOf(FormAction action)
    {
        // SEC-013: Den Namen bestimmt die Datei – ohne Steuer- und Richtungszeichen und gekürzt, damit er im Dialog nichts vortäuscht
        string name = action.Name is { Length: > 0 } n && Clean(n, 60) is { Length: > 0 } cleaned ? cleaned : FormCatalog.ActionName(action.Type);
        return Format(FormStrings.Form_Run_ActionName, name, Clean(action.Id ?? "", 40));
    }

    /// <summary>
    /// Text aus der Datei für Rückfragen: ohne Steuerzeichen und unsichtbare Formatzeichen (Richtungswechsel, Breite null),
    /// Zeilenumbrüche als Leerzeichen, höchstens <paramref name="max"/> Zeichen.
    /// </summary>
    internal static string Clean(string text, int max)
    {
        var builder = new System.Text.StringBuilder(Math.Min(text.Length, max + 1));
        foreach (char c in text)
        {
            if (char.IsControl(c)) { if (char.IsWhiteSpace(c)) builder.Append(' '); continue; }
            if (char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            builder.Append(c);
        }
        var result = builder.ToString().Trim();
        return result.Length <= max ? result : result[..max] + "...";
    }

    /// <summary>Führt eine Liste von Aktionen aus.</summary>
    public async Task ExecuteListAsync(IReadOnlyList<FormAction> actions, int depth, CancellationToken ct)
    {
        foreach (var action in actions.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (action is null) continue;
            await ExecuteAsync(action, depth, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Führt eine Aktion aus: inaktiv bzw. Bedingung falsch = übersprungen; Fehler nach den Regeln FO-294 … FO-298.</summary>
    public async Task ExecuteAsync(FormAction action, int depth, CancellationToken ct)
    {
        if (!action.Enabled)
        {
            session.Log(FormTraceKind.Skipped, Format(FormStrings.Form_Trace_Disabled, NameOf(action)), action.Id, depth);
            return;
        }
        if (action.Background && depth >= 0)
        {
            context.Background.Add((action, depth));
            return;
        }
        try
        {
            var descriptor = FormCatalog.Action(action.Type) ?? throw new FormActionException(Format(FormStrings.Form_Run_ActionUnknown, action.Type));
            // Eine fehlerhafte Bedingung ist ein Fehler der Aktion (FO-295)
            if (action.Condition is { } condition && !EvaluateCondition(condition, ct))
            {
                session.Log(FormTraceKind.Skipped, Format(FormStrings.Form_Trace_ConditionFalse, NameOf(action)), action.Id, depth);
                return;
            }
            session.Log(FormTraceKind.Started, NameOf(action), action.Id, depth);
            var risk = descriptor.RiskFor(action.Parameters ?? []);
            if (risk != FormRisk.None) await session.CheckPolicyAsync(action, risk, Describe(action), ct).ConfigureAwait(false);
            await ExecuteCoreAsync(action, depth, ct).ConfigureAwait(false);
            session.Log(FormTraceKind.Finished, NameOf(action), action.Id, depth);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (FormAbortException)
        {
            throw;
        }
        catch (FormRunException ex)
        {
            // Fehler einer Unteraktion: eine Gruppe mit „Fehler ignorieren“ schluckt ihn (FO-273), sonst weiter nach oben
            if (action.ErrorVariable is { } variable) session.Values.Set(variable, ex.InnerException?.Message ?? ex.Message);
            if (!action.IgnoreErrors) throw;
            session.Log(FormTraceKind.Warning, Format(FormStrings.Form_Trace_Ignored, ex.Message), action.Id, depth);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string message = Message(ex);
            session.RememberError(message);
            if (action.ErrorVariable is { } variable) session.Values.Set(variable, message);
            string full = Format(FormStrings.Form_Run_ActionFailed, NameOf(action), message);
            if (action.IgnoreErrors)
            {
                session.Log(FormTraceKind.Warning, Format(FormStrings.Form_Trace_Ignored, full), action.Id, depth);
                return;
            }
            session.Log(FormTraceKind.Error, full, action.Id, depth);
            throw new FormRunException(full, action.Id, ex);
        }
    }

    /// <summary>Übersetzte Meldung einer Ausnahme (unerwartete nur als Typ, Einzelheiten im Trace).</summary>
    internal static string Message(Exception ex)
    {
        switch (ex)
        {
            case FormActionException or Data.Databases.DatabaseException or Zpl.ZplException or TemplateException:
                return ex.Message;
            case IOException or UnauthorizedAccessException or HttpRequestException or System.Net.Sockets.SocketException or TimeoutException
                or System.Xml.XmlException or System.Xml.Xsl.XsltException or FormatException or InvalidOperationException or ArgumentException
                or NotSupportedException or System.ComponentModel.Win32Exception:
                return ex.Message;
            default:
                Trace.TraceError($"Plakette: Formularaktion unerwartet gescheitert: {ex}");
                return Format(FormStrings.Form_Run_Unexpected, ex.GetType().Name);
        }
    }

    /// <summary>Hintergrundaktionen ausführen (Fehler nur im Protokoll) und offene Verbindungen schließen.</summary>
    public async Task FinishAsync(CancellationToken ct)
    {
        try
        {
            while (context.Background.Count > 0)
            {
                var (action, depth) = context.Background[0];
                context.Background.RemoveAt(0);
                try
                {
                    await ExecuteCoreWrappedAsync(action, depth, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    session.Log(FormTraceKind.Warning, Format(FormStrings.Form_Trace_Background, NameOf(action), Message(ex)), action.Id, depth);
                }
            }
        }
        finally
        {
            foreach (var resource in _resources) resource.Dispose();
            _resources.Clear();
        }
    }

    private async Task ExecuteCoreWrappedAsync(FormAction action, int depth, CancellationToken ct)
    {
        var copy = new FormAction
        {
            Type = action.Type, Id = action.Id, Name = action.Name, Enabled = action.Enabled, Condition = action.Condition,
            IgnoreErrors = action.IgnoreErrors, ErrorVariable = action.ErrorVariable, Actions = action.Actions, Parameters = action.Parameters,
        };
        await ExecuteAsync(copy, depth, ct).ConfigureAwait(false);
    }

    // ================= Bedingungen und Formeln =================

    /// <summary>Wertet eine Bedingung aus (Formel; in Python/VBScript nach Übersetzung, nie als Skript).</summary>
    internal bool EvaluateCondition(string condition, CancellationToken ct)
    {
        var result = EvaluateFormula(condition, ScriptLanguageOf(session.Current?.ScriptLanguage), ct);
        return FormulaEngine.IsTrue(result);
    }

    /// <summary>Die Skriptsprache eines Texts (<c>formula</c>, <c>python</c>, <c>vbscript</c>); null = Formel.</summary>
    internal static ScriptLanguage? ScriptLanguageOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "python" => ScriptLanguage.Python,
        "vbscript" => ScriptLanguage.VbScript,
        null or "" or "formula" => null,
        _ => ScriptLanguage.Other,
    };

    /// <summary>
    /// Wertet einen Ausdruck mit der Formel-Engine aus (W2³): Python/VBScript werden vorher in eine Formel übersetzt; was
    /// sich nicht übersetzen lässt, ist ein Fehler. Code wird nie ausgeführt.
    /// </summary>
    internal string EvaluateFormula(string expression, ScriptLanguage? language, CancellationToken ct)
    {
        string formula = expression;
        if (language is { } lang)
        {
            if (FormulaEngines.Translator is not { } translator) throw new FormActionException(FormStrings.Form_Run_NoTranslator);
            var translated = translator.Translate(expression, lang);
            formula = translated.Formula ?? throw new FormActionException(Format(FormStrings.Form_Run_ScriptNotTranslated, translated.ReasonCode ?? ""));
        }
        if (FormulaEngines.Current is not { } engine) throw new FormActionException(Strings.Data_Condition_FormulaNotYetSupported);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DataEngineOptions.Default.FormulaTimeout);
        var result = engine.Evaluate(formula, session.Snapshot(context), timeout.Token);
        if (result.Error is { } error) throw new FormActionException(error);
        return result.Value ?? "";
    }

    // ================= Parameter =================

    /// <summary>Parameter als Text (ohne Platzhalter einzusetzen).</summary>
    internal static string Raw(FormAction action, string key) => action.Get(key);

    /// <summary>Parameter mit eingesetzten Platzhaltern.</summary>
    internal string Text(FormAction action, string key) => session.Render(action.Get(key), context);

    /// <summary>Parameter als ja/nein.</summary>
    internal bool Flag(FormAction action, string key) => FormAccess.IsTrue(Text(action, key));

    /// <summary>Parameter als ganze Zahl (mit Platzhaltern); ungültig ist ein Fehler.</summary>
    internal long Number(FormAction action, string key)
    {
        string text = Text(action, key).Trim();
        if (text.Length == 0) return 0;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || long.TryParse(text, NumberStyles.Integer, Culture, out n)) return n;
        throw new FormActionException(Format(FormStrings.Form_Run_NotANumber, FormCatalog.PropertyName(key), text));
    }

    /// <summary>Namen aus einer Liste „a, b, c“ (leer = keine).</summary>
    internal static List<string> Names(string list) =>
        list.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Zeilen eines mehrzeiligen Parameters (ohne leere).</summary>
    internal static List<string> Lines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Paare „Name=Wert“ eines mehrzeiligen Parameters.</summary>
    internal static List<(string Key, string Value)> Pairs(string text) =>
        Lines(text).Select(l =>
        {
            int eq = l.IndexOf('=');
            return eq < 0 ? (l, l) : (l[..eq].Trim(), l[(eq + 1)..].Trim());
        }).ToList();

    /// <summary>Setzt eine Variable aus einer Aktion (mit Ereignis „Variable geändert“); Sondervariablen sind ein Fehler.</summary>
    /// <param name="name">Name der Variablen.</param>
    /// <param name="value">Der neue Wert.</param>
    /// <param name="ct">Abbruch.</param>
    /// <param name="derived">Kommt der Wert aus dem bisherigen derselben Variablen? Dann ist die gedruckte Nummer eines Zählers keine neue Eingabe.</param>
    internal async Task SetAsync(string name, string value, CancellationToken ct, bool derived = false)
    {
        if (name.Length == 0) return;
        if (session.Values.IsSystem(name)) throw new FormActionException(Format(FormStrings.Form_Run_SystemVariable, name));
        // Vorher: „Variable geändert“ druckt vielleicht schon damit
        if (!derived) session.Values.Enter(name);
        await session.SetValueAsync(name, value, ct).ConfigureAwait(false);
    }

    /// <summary>Die Textkodierung eines Parameters.</summary>
    internal static System.Text.Encoding EncodingOf(string name) => name switch
    {
        "utf-16" => System.Text.Encoding.Unicode,
        "latin1" => System.Text.Encoding.Latin1,
        "ascii" => System.Text.Encoding.ASCII,
        _ => new System.Text.UTF8Encoding(false),
    };

    /// <summary>
    /// Ein Pfad aus einem Parameter, relativ zum Ordner der Datei. Pfade auf anderen Rechnern und Geräte nur nach dem
    /// Pfad-Wächter (SEC-001: schon der Zugriff sendet die Anmeldung des Benutzers dorthin).
    /// </summary>
    internal string PathOf(string text)
    {
        if (text.Length == 0) throw new FormActionException(FormStrings.Form_Run_FileMissing);
        string full;
        try
        {
            if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile)
                text = uri.LocalPath;
            // Wie Path.GetFullPath; unter Linux/macOS bleibt „\\server\…“ ein anderer Rechner (PathGuard.FullPath)
            var folder = Path.IsPathRooted(text) || session.DocumentPath is not { } p ? null : Path.GetDirectoryName(Path.GetFullPath(p));
            full = Security.PathGuard.FullPath(text, folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new FormActionException(Format(FormStrings.Form_Run_PathInvalid, text));
        }
        if (Security.PathGuard.Denial(full) is { } denied) throw new FormActionException(denied);
        return full;
    }

    /// <summary>Kurzbeschreibung einer Aktion für Rückfragen der Richtlinie (Art und das Ziel).</summary>
    internal string Describe(FormAction action)
    {
        if (action.Type == FormActionTypes.OpenDocument && DescribeOpenDocument(action) is { } program) return program;
        string target = action.Type switch
        {
            FormActionTypes.OpenDocument or FormActionTypes.PrintPdf or FormActionTypes.SaveFile or FormActionTypes.DeleteFile
                or FormActionTypes.SaveVariableData or FormActionTypes.RunCommandFile => SafeText(action, "file"),
            FormActionTypes.RedirectToFile or FormActionTypes.RedirectToPdf or FormActionTypes.CreateLabelVariant or FormActionTypes.PreviewLabel => SafeText(action, "fileName"),
            FormActionTypes.SendTcp => SafeText(action, "host") + ":" + SafeText(action, "port"),
            FormActionTypes.HttpRequest or FormActionTypes.WebService => SafeText(action, "url"),
            FormActionTypes.SendSerial or FormActionTypes.ReadSerial => SafeText(action, "port"),
            FormActionTypes.StoreLabel => SafeText(action, "storedName"),
            FormActionTypes.ExecuteSql or FormActionTypes.ExecuteTriggerSql => SafeText(action, "database"),
            FormActionTypes.AddNetworkPrinter => SafeText(action, "host"),
            _ => context.PrinterName ?? "",
        };
        return target.Length == 0 ? NameOf(action) : Format(FormStrings.Form_Policy_Target, NameOf(action), target);
    }

    private string SafeText(FormAction action, string key)
    {
        try
        {
            return Text(action, key);
        }
        catch (FormActionException)
        {
            return action.Get(key);
        }
    }

    // ================= Verteilung =================

    /// <summary>Führt die Aktion ihrer Art nach aus.</summary>
    private Task ExecuteCoreAsync(FormAction action, int depth, CancellationToken ct) => action.Type switch
    {
        FormActionTypes.OpenLabel => OpenLabelAsync(action, depth, ct),
        FormActionTypes.PrintLabel => PrintLabelAsync(action, ct),
        FormActionTypes.SetPrinter => SetPrinter(action),
        FormActionTypes.RedirectToFile => RedirectToFileAsync(action, ct),
        FormActionTypes.DefinePrinterSettings => DefinePrinterSettingsAsync(action, ct),
        FormActionTypes.StoreLabel => StoreLabelAsync(action, ct),
        FormActionTypes.OpenDocument => OpenDocumentAsync(action, ct),
        FormActionTypes.Message => MessageAsync(action, ct),
        FormActionTypes.SetPrintJobName => SetPrintJobName(action),
        FormActionTypes.ExecuteScript => ExecuteScriptAsync(action, ct),
        FormActionTypes.SetVariable => SetVariableAsync(action, ct),
        FormActionTypes.ClearVariables => ClearVariablesAsync(action, ct),
        FormActionTypes.StringManipulation => StringManipulationAsync(action, ct),
        FormActionTypes.LoadVariableData => LoadVariableDataAsync(action, ct),
        FormActionTypes.SaveVariableData => SaveVariableData(action),
        FormActionTypes.SetPrintParameter => SetPrintParameter(action),
        FormActionTypes.PrintPdf => PrintPdfAsync(action, ct),
        FormActionTypes.RedirectToPdf => RedirectToPdf(action),
        FormActionTypes.PreviewLabel => PreviewLabelAsync(action, ct),
        FormActionTypes.GetLabelInfo => GetLabelInfoAsync(action, ct),
        FormActionTypes.CreateLabelVariant => CreateLabelVariant(action),
        FormActionTypes.SessionPrint => SessionPrintAsync(action, depth, ct),
        FormActionTypes.PrinterStatus => PrinterStatusAsync(action, ct),
        FormActionTypes.SendCustomCommands => SendCustomCommandsAsync(action, ct),
        FormActionTypes.RunCommandFile => RunCommandFileAsync(action, ct),
        FormActionTypes.SendDataToPrinter => SendDataToPrinterAsync(action, ct),
        FormActionTypes.AddNetworkPrinter => AddNetworkPrinter(action),
        FormActionTypes.SendTcp => SendTcpAsync(action, ct),
        FormActionTypes.HttpRequest => HttpRequestAsync(action, ct),
        FormActionTypes.WebService => WebServiceAsync(action, ct),
        FormActionTypes.SendSerial => SendSerial(action, ct),
        FormActionTypes.ReadSerial => ReadSerialAsync(action, ct),
        FormActionTypes.ExecuteSql => ExecuteSqlAsync(action, ct),
        FormActionTypes.ExecuteTriggerSql => ExecuteTriggerSqlAsync(action, ct),
        FormActionTypes.ReadFile => ReadFileAsync(action, ct),
        FormActionTypes.SaveFile => SaveFile(action),
        FormActionTypes.DeleteFile => DeleteFile(action),
        FormActionTypes.BrowseFile => BrowseFileAsync(action, ct),
        FormActionTypes.XmlTransform => XmlTransformAsync(action, ct),
        FormActionTypes.UseDataFilter => UseDataFilterAsync(action, depth, ct),
        FormActionTypes.ForEachDataBlock => ForEachDataBlockAsync(action, depth, ct),
        FormActionTypes.ForEachRecord => ForEachRecordAsync(action, depth, ct),
        FormActionTypes.ForLoop => ForLoopAsync(action, depth, ct),
        FormActionTypes.Group or FormActionTypes.TryDo or FormActionTypes.TryOnError => ExecuteListAsync(action.Actions ?? [], depth + 1, ct),
        FormActionTypes.Try => TryAsync(action, depth, ct),
        FormActionTypes.GetSelectedTableRow => GetSelectedTableRowAsync(action, ct),
        FormActionTypes.SelectTableRow => SelectTableRow(action),
        FormActionTypes.ForEveryTableRecord => ForEveryTableRecordAsync(action, depth, ct),
        FormActionTypes.RefreshTable => RefreshTable(action, ct),
        FormActionTypes.ImportIntoTable => ImportIntoTable(action),
        FormActionTypes.MoveFocus => MoveFocus(action),
        FormActionTypes.OpenForm => OpenFormAsync(action, ct),
        FormActionTypes.TranslateForm => TranslateForm(action),
        FormActionTypes.SetObjectProperty => SetObjectProperty(action),
        FormActionTypes.Quit => throw new FormAbortException { Close = true },
        _ => throw new FormActionException(Format(FormStrings.Form_Run_ActionUnknown, action.Type)),
    };

    /// <summary>Führt die Kinder eines Behälters aus.</summary>
    internal Task ChildrenAsync(FormAction action, int depth, CancellationToken ct) => ExecuteListAsync(action.Actions ?? [], depth + 1, ct);
}
