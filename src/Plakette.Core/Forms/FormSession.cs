// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

/// <summary>Zustand einer Datenbank im laufenden Formular: gelesene Datensätze, aktueller Datensatz, Auswahl.</summary>
public sealed class FormDatabaseState
{
    internal FormDatabaseState(DatabaseSource source) => Source = source;

    /// <summary>Die Datenbank.</summary>
    public DatabaseSource Source { get; }

    /// <summary>Die Datensätze (leer, bis sie gelesen sind).</summary>
    public RecordSet Records { get; internal set; } = RecordSet.Empty;

    /// <summary>Gelesen (auch mit Fehler).</summary>
    public bool Loaded { get; internal set; }

    /// <summary>Fehler beim Lesen; null = keiner.</summary>
    public string? Error { get; internal set; }

    /// <summary>Index des aktuellen Datensatzes; -1 = keiner.</summary>
    public int Current { get; set; } = -1;

    /// <summary>Gewählte Zeilen (Tabelle; Mehrfachauswahl).</summary>
    public List<int> Selected { get; } = [];

    /// <summary>Wert eines Felds im aktuellen Datensatz (null ohne Datensatz oder Feld).</summary>
    public string? Value(string field)
    {
        if (Current < 0 || Current >= Records.Count) return null;
        int column = Records.IndexOf(field);
        return column < 0 ? null : Records.Value(Current, column);
    }
}

/// <summary>
/// Die Laufzeit einer Solution (Formular ausführen, Kapitel 14 FO-288 … FO-326): Werte, Datenbanken, Verlauf der Formulare,
/// Ablauf der Aktionen mit Bedingungen, Schleifen, Fehlerbehandlung und Abbruch. Ein Ablauf läuft exklusiv je Sitzung
/// (Druckläufe überlappen nie); Zeitgeber entfallen, solange ein Ablauf läuft.
/// </summary>
public sealed partial class FormSession : IDisposable
{
    /// <summary>Größte Verschachtelung von Ereignissen „Variable geändert“ (gegen Endlosschleifen).</summary>
    public const int MaxChangeDepth = 16;

    /// <summary>Größte Zahl der Einträge im Ablaufprotokoll.</summary>
    public const int MaxTrace = 5000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<int> _depth = new();
    private readonly List<FormTraceEntry> _trace = [];
    private readonly Dictionary<string, FormDatabaseState> _databases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<string> _history = new();
    private readonly Dictionary<(FormRisk, string), bool> _confirmed = [];
    private int _changeDepth;

    /// <summary>Eine Sitzung für die Datei.</summary>
    /// <param name="document">Die Datei (Solution) mit Etiketten und Formularen; sie wird nicht verändert.</param>
    /// <param name="documentPath">Pfad der Datei (relative Pfade, Sondervariablen); null = nicht gespeichert.</param>
    /// <param name="host">Die Oberfläche.</param>
    /// <param name="services">Drucken, Programme, Netz, Geräte.</param>
    /// <param name="policy">Richtlinie für Aktionen mit Wirkung nach außen.</param>
    public FormSession(LabelDocument document, string? documentPath, IFormHost host, FormServices services, FormActionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(policy);
        Document = document;
        DocumentPath = documentPath;
        Host = host;
        Services = services;
        Policy = policy;
        Values = new FormValues(document);
        _unsaved = services.UnsavedCounters ?? new UnsavedCounters();
        if (Values.HasNext) ShowNextNumbers();
    }

    /// <summary>Die Datei.</summary>
    public LabelDocument Document { get; }

    /// <summary>Pfad der Datei; null = nicht gespeichert.</summary>
    public string? DocumentPath { get; }

    /// <summary>Die Oberfläche.</summary>
    public IFormHost Host { get; }

    /// <summary>Die Dienste.</summary>
    public FormServices Services { get; }

    /// <summary>Die Richtlinie.</summary>
    public FormActionPolicy Policy { get; }

    /// <summary>Die Werte (Variablen).</summary>
    public FormValues Values { get; }

    /// <summary>Das laufende Formular (eine Kopie: Objekteigenschaft setzen und übersetzen ändern nur sie); null = keins.</summary>
    public FormDefinition? Current { get; private set; }

    /// <summary>Kennungen der Formulare, zu denen „zurückkehren“ führt (neuestes zuerst, FO-322).</summary>
    public IReadOnlyList<string> History => _history.ToArray();

    /// <summary>Sprache der Übersetzung (Aktion „Formular übersetzen“); null = keine.</summary>
    public string? Language { get; internal set; }

    /// <summary>Text des letzten Fehlers einer Aktion (Sondervariable <c>lastActionError</c>, FO-296); "" = keiner.</summary>
    public string LastError { get; private set; } = "";

    /// <summary>Nummer des letzten Fehlers (zählt die Fehler der Sitzung); 0 = keiner.</summary>
    public int LastErrorNumber { get; private set; }

    /// <summary>
    /// Auswahl der Datensätze je Datenbank eines Etiketts (Daten-Initialisierung mit Datenbanktabellen, FO-024); gilt für
    /// die folgenden Druckaktionen.
    /// </summary>
    public Dictionary<string, DatabaseSelection> DatabaseSelections { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Läuft gerade ein Ablauf?</summary>
    public bool IsRunning => _gate.CurrentCount == 0;

    /// <summary>Protokoll für den Debugger (FO-301) einschalten.</summary>
    public bool Tracing { get; set; }

    /// <summary>Das Ablaufprotokoll (nur mit <see cref="Tracing"/>, Fehler und Warnungen immer).</summary>
    public IReadOnlyList<FormTraceEntry> Trace
    {
        get { lock (_trace) return _trace.ToArray(); }
    }

    /// <summary>Ein neuer Eintrag im Ablaufprotokoll.</summary>
    public event Action<FormTraceEntry>? Traced;

    /// <summary>Die Werte haben sich geändert (nach einem Ablauf bzw. einer Eingabe).</summary>
    public event Action? ValuesChanged;

    internal void Log(FormTraceKind kind, string text, string? actionId, int depth)
    {
        if (!Tracing && kind is not (FormTraceKind.Error or FormTraceKind.Warning)) return;
        var entry = new FormTraceEntry(kind, text, actionId, depth);
        lock (_trace)
        {
            if (_trace.Count >= MaxTrace) _trace.RemoveAt(0);
            _trace.Add(entry);
        }
        if (kind is FormTraceKind.Error or FormTraceKind.Warning) System.Diagnostics.Trace.TraceInformation($"Plakette: Formular {kind}: {text}");
        Traced?.Invoke(entry);
    }

    // ================= Gemerkte Zähler =================

    // Die Stände, solange die Datei nicht gespeichert ist
    private readonly UnsavedCounters _unsaved;
    // Der laufende Ablauf hat Nummern verbraucht
    private bool _numbersUsed;
    // Die Aktionen des laufenden Ablaufs
    private IReadOnlyList<FormAction> _running = [];

    /// <summary>Umgebung der Daten eines Etiketts aus der Datei <paramref name="path"/>; null = die nicht gespeicherte Datei des Formulars.</summary>
    internal DataJobOptions DataOptions(string? path) =>
        new() { LabelFilePath = path, Unsaved = path is null || Settings.SettingsStore.PathComparer.Equals(path, DocumentPath) ? _unsaved : null };

    /// <summary>Zeigt die nächsten Nummern der Datei (<see cref="FormValues.ShowNext"/>).</summary>
    private void ShowNextNumbers() =>
        Values.ShowNext(DataJob.Remembered(DataOptions(string.IsNullOrWhiteSpace(DocumentPath) ? null : DocumentPath)), Services.Clock.Now);

    /// <summary>Ein Druck hat Nummern verbraucht: Bis zum Ende des Ablaufs steht im Feld die gedruckte, danach die nächste.</summary>
    /// <param name="job">Der abgeschlossene Auftrag.</param>
    /// <param name="given">Die Werte des Formulars, mit denen er vorbereitet wurde.</param>
    internal void NumbersUsed(DataJob job, IReadOnlyDictionary<string, string> given)
    {
        if (!Values.HasNext) return;
        foreach (var (counter, first, next) in job.Numbers())
            // Fragt das Etikett nicht nach dem Startwert, wartet eine Eingabe auf das nächste, das fragt
            if (counter.PromptForStart || !Values.IsStart(counter.Name)) Values.Printed(counter.Name, first, next, job.LabelPath, given.GetValueOrDefault(counter.Name));
            else Values.PrintedBeside(counter.Name, next);
        _numbersUsed = true;
    }

    private void FindCounting()
    {
        if (Values.HasNext) Values.SetCountedByForm(FormCounting.Names(Current, _running, Document));
    }

    // ================= Formulare =================

    /// <summary>Das Formular mit der Kennung (null = Startformular) aus der Datei; null, wenn es keins gibt.</summary>
    public FormDefinition? FindForm(string? id)
    {
        id ??= Document.StartFormId;
        return (Document.Forms ?? []).FirstOrDefault(f => f is not null && string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? (id is null ? Document.Forms?.FirstOrDefault() : null);
    }

    /// <summary>
    /// Öffnet ein Formular (null = Startformular): Kopie anlegen, Werte mit den Standardwerten der Objekte belegen, Ereignis
    /// „geladen“ auslösen. Ein vorheriges Formular kommt in den Verlauf, wenn <paramref name="remember"/>.
    /// </summary>
    /// <exception cref="FormActionException">Das Formular gibt es nicht.</exception>
    public async Task OpenAsync(string? formId, bool remember, CancellationToken ct)
    {
        var form = FindForm(formId) ?? throw new FormActionException(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_FormUnknown, formId ?? ""));
        if (Current is { } previous && remember) _history.Push(previous.Id);
        Current = Copy(form);
        FindCounting();
        Language = null;
        foreach (var obj in Current.AllObjects())
        {
            string variable = obj.Get("variable");
            string def = obj.Get("defaultValue");
            if (variable.Length > 0 && def.Length > 0 && (FormAccess.IsTrue(obj.Get("enforceDefaults")) || string.IsNullOrEmpty(Values.Get(variable))))
                Values.Set(variable, RenderOrRaw(def));
            if (obj.Type == FormObjectTypes.CheckBox && variable.Length > 0 && string.IsNullOrEmpty(Values.Get(variable)))
                Values.Set(variable, obj.Get(FormAccess.IsTrue(obj.Get("defaultChecked")) ? "checkedValue" : "uncheckedValue"));
        }
        Host.FormChanged();
        await RaiseAsync(null, FormEvents.Loaded, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Zeigt ein Formular im Designer: das Formular selbst (keine Kopie), ohne Ereignisse; Objekte mit Beispielwert zeigen ihn
    /// (FO-127).
    /// </summary>
    public void ShowForDesign(FormDefinition form)
    {
        ArgumentNullException.ThrowIfNull(form);
        Current = form;
        foreach (var obj in form.AllObjects())
            if (obj.Get("variable") is { Length: > 0 } variable && obj.Get("sampleValue") is { Length: > 0 } sample) Values.Set(variable, RenderOrRaw(sample));
        Host.FormChanged();
    }

    /// <summary>Schließt das Formular: Ereignis „schließen“ (auch beim Beenden des Programms, FO-313).</summary>
    public async Task CloseAsync(CancellationToken ct)
    {
        if (Current is null) return;
        try
        {
            await RaiseAsync(null, FormEvents.Closing, ct).ConfigureAwait(false);
        }
        finally
        {
            Current = null;
        }
    }

    /// <summary>Zurück zum vorherigen Formular (FO-322); false, wenn es keins gibt.</summary>
    public async Task<bool> ReturnAsync(CancellationToken ct)
    {
        if (_history.Count == 0) return false;
        var id = _history.Pop();
        await OpenAsync(id, remember: false, ct).ConfigureAwait(false);
        return true;
    }

    private static FormDefinition Copy(FormDefinition form)
    {
        var doc = new LabelDocument { Forms = [form] };
        var copy = LabelFile.Deserialize(LabelFile.Serialize(doc)).Forms[0];
        return copy;
    }

    // ================= Werte =================

    /// <summary>
    /// Alle Werte für Platzhalter und Formeln: Variablen, Felder des aktuellen Datensatzes jeder Datenbank
    /// (<c>Datenbank.Feld</c>) und die Sondervariablen der Solution (Formularname, Dateiname, letzter Fehler …).
    /// </summary>
    public Dictionary<string, string> Snapshot(ActionContext? context = null)
    {
        var values = Values.Snapshot();
        foreach (var (name, state) in _databases)
        {
            if (state.Current < 0 || state.Current >= state.Records.Count) continue;
            for (int c = 0; c < state.Records.Columns.Count; c++)
            {
                var column = state.Records.Columns[c];
                values[column.Contains('.', StringComparison.Ordinal) ? column : name + "." + column] = state.Records.Value(state.Current, c) ?? "";
            }
        }
        foreach (var name in values.Keys.ToList())
            if (Values.Definition(name) is SpecialVariable special) values[name] = Special(special.Value, context);
        return values;
    }

    private (string Path, string Folder)? _file;

    /// <summary>Wert einer Sondervariablen in der Laufzeit (Formular, Solution, letzter Fehler, Drucker).</summary>
    public string Special(SpecialValue value, ActionContext? context = null)
    {
        var (path, folder) = _file ??= Library.ServerFiles.PrintedPath(DocumentPath);
        var now = Services.Clock.Now;
        return value switch
        {
            SpecialValue.FormName => Current?.Name is { Length: > 0 } n ? n : Current?.Id ?? "",
            SpecialValue.SolutionFileName or SpecialValue.LabelFileName => path,
            SpecialValue.ShortSolutionFileName => Path.GetFileNameWithoutExtension(path),
            SpecialValue.SolutionFilePath => folder,
            SpecialValue.LastActionError => LastError,
            SpecialValue.PrinterName => context?.PrinterName ?? Services.Printing?.DefaultPrinter?.Name ?? "",
            SpecialValue.DefaultPrinterName => Services.Printing?.DefaultPrinter?.Name ?? "",
            SpecialValue.UserName => Environment.UserName,
            SpecialValue.ComputerName => Environment.MachineName,
            SpecialValue.Date => now.ToString("d", CultureInfo.CurrentCulture),
            SpecialValue.Time => now.ToString("T", CultureInfo.CurrentCulture),
            SpecialValue.DateDay => now.Day.ToString("D2", CultureInfo.InvariantCulture),
            SpecialValue.DateMonth => now.Month.ToString("D2", CultureInfo.InvariantCulture),
            SpecialValue.DateYear => now.Year.ToString("D4", CultureInfo.InvariantCulture),
            SpecialValue.TimeHour => now.Hour.ToString("D2", CultureInfo.InvariantCulture),
            SpecialValue.TimeMinute => now.Minute.ToString("D2", CultureInfo.InvariantCulture),
            SpecialValue.TimeSecond => now.Second.ToString("D2", CultureInfo.InvariantCulture),
            _ => "",
        };
    }

    /// <summary>Setzt den Platzhalter-Inhalt mit den Werten ein; ein fehlerhafter Inhalt bleibt wie er ist.</summary>
    internal string RenderOrRaw(string template)
    {
        try
        {
            return Render(template, null);
        }
        catch (FormActionException)
        {
            return template;
        }
    }

    /// <summary>Setzt einen Inhalt mit Platzhaltern ein.</summary>
    /// <exception cref="FormActionException">Syntaxfehler oder unbekannter Name.</exception>
    public string Render(string template, ActionContext? context)
    {
        if (string.IsNullOrEmpty(template) || !template.Contains('{', StringComparison.Ordinal))
            return SpecialCharacters.Decode(template ?? "");
        var parsed = Template.Parse(template);
        try
        {
            return parsed.Render(Snapshot(context));
        }
        catch (TemplateException ex)
        {
            throw new FormActionException(ex.Message);
        }
    }

    /// <summary>
    /// Setzt einen Wert aus der Oberfläche oder einer Aktion: prüft ihn (FO-326), setzt ihn (Sondervariablen bleiben,
    /// FO-325) und löst die Aktionen „Variable geändert“ aus (DA-074, FO-317). Gibt den Prüffehler zurück (der Wert wird
    /// trotzdem gesetzt, damit der Bediener weitertippen kann); null = gültig.
    /// </summary>
    public async Task<string?> SetValueAsync(string name, string value, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (Values.IsSystem(name)) return string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_SystemVariable, name);
        string? error = Values.Validate(name, value ?? "");
        string? old = Values.Get(name);
        Values.Set(name, value);
        if (old != value) await OnVariableChangedAsync(name, ct).ConfigureAwait(false);
        return error;
    }

    /// <summary>Die Aktionen „Variable geändert“ der Variablen (Solution bzw. Etikett).</summary>
    internal async Task OnVariableChangedAsync(string name, CancellationToken ct)
    {
        Log(FormTraceKind.Value, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Trace_Value, name, Values.Get(name) ?? ""), null, 0);
        var actions = Values.Definition(name)?.OnChange;
        if (actions is not { Count: > 0 }) return;
        if (_changeDepth >= MaxChangeDepth)
        {
            Log(FormTraceKind.Warning, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_ChangeLoop, name), null, 0);
            return;
        }
        _changeDepth++;
        try
        {
            await RunAsync(actions, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Trace_VariableEvent, name), ct).ConfigureAwait(false);
        }
        finally
        {
            _changeDepth--;
        }
    }

    /// <summary>
    /// Nach einem Druck: Objekte mit „nach dem Druck zurücksetzen“ leeren ihre Variable bzw. setzen den Standardwert
    /// (FO-145; Kontrollkästchen: „nicht angehakt“ bzw. ihr Standard).
    /// </summary>
    internal void ResetAfterPrint()
    {
        foreach (var obj in Current?.AllObjects() ?? [])
        {
            string mode = obj.Get("resetAfterPrint");
            string variable = obj.Get("variable");
            if (mode == "none" || variable.Length == 0 || Values.IsSystem(variable)) continue;
            string value = obj.Type == FormObjectTypes.CheckBox
                ? obj.Get(mode == "default" && FormAccess.IsTrue(obj.Get("defaultChecked")) ? "checkedValue" : "uncheckedValue")
                : mode == "default" ? RenderOrRaw(obj.Get("defaultValue")) : "";
            Values.Enter(variable);
            Values.Set(variable, value);
        }
    }

    // ================= Datenbanken =================

    /// <summary>Die Datenbank mit dem Namen (Formular, sonst Etiketten der Datei); null, wenn es sie nicht gibt.</summary>
    public FormDatabaseState? Database(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (_databases.TryGetValue(name, out var state)) return state;
        var source = (Current?.Databases ?? []).Concat(FindForm(null)?.Databases ?? [])
            .Concat((Document.Forms ?? []).SelectMany(f => f?.Databases ?? []))
            .Concat((Document.Labels ?? []).SelectMany(l => l?.Databases ?? []))
            .FirstOrDefault(d => d is not null && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        if (source is null) return null;
        state = new FormDatabaseState(source);
        _databases[name] = state;
        return state;
    }

    /// <summary>Liest die Datensätze einer Datenbank (neu); Fehler stehen in <see cref="FormDatabaseState.Error"/>.</summary>
    public FormDatabaseState? LoadDatabase(string? name, CancellationToken ct)
    {
        if (Database(name) is not { } state) return null;
        try
        {
            var context = Services.Databases;
            if (DocumentPath is { } path && context.LabelFolder is null)
                context = new DatabaseContext
                {
                    LabelFolder = Path.GetDirectoryName(Path.GetFullPath(path)),
                    Logins = context.Logins, AllowRemote = context.AllowRemote, ConfirmedTargets = context.ConfirmedTargets,
                    AllowCustomQueries = context.AllowCustomQueries, AllowUnencrypted = context.AllowUnencrypted,
                    ConnectTimeout = context.ConnectTimeout, CommandTimeout = context.CommandTimeout, MaxRecords = context.MaxRecords,
                    Culture = context.Culture, DataSources = context.DataSources,
                };
            // Verweis auf eine gespeicherte Datenquelle: deren Verbindung gilt
            var (effective, effectiveContext, _) = context.Effective(state.Source);
            state.Records = DatabaseReader.Read(effective, effectiveContext, Values.Snapshot(), null, ct);
            state.Error = null;
        }
        catch (DatabaseException ex)
        {
            state.Records = RecordSet.Empty;
            state.Error = ex.Message;
        }
        state.Loaded = true;
        state.Selected.RemoveAll(i => i >= state.Records.Count);
        if (state.Current >= state.Records.Count) state.Current = state.Records.Count - 1;
        if (state.Current < 0 && state.Records.Count > 0) state.Current = 0;
        return state;
    }

    /// <summary>Setzt die Datensätze einer Datenbank im Formular (Import in eine Tabelle, Tests).</summary>
    public void SetRecords(string name, RecordSet records)
    {
        if (Database(name) is not { } state) throw new FormActionException(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_DatabaseUnknown, name));
        state.Records = records;
        state.Loaded = true;
        state.Error = null;
        state.Selected.Clear();
        state.Current = records.Count > 0 ? 0 : -1;
    }

    // ================= Ereignisse und Abläufe =================

    /// <summary>
    /// Löst ein Ereignis aus (Formular: <paramref name="owner"/> null; sonst das Objekt) und führt seine Aktionen aus.
    /// Fehler zeigt die Oberfläche (FO-297); „Beenden“ schließt das Formular.
    /// </summary>
    public async Task RaiseAsync(FormObject? owner, string @event, CancellationToken ct)
    {
        var events = owner is null ? Current?.Events : owner.Events;
        var actions = FormAccess.ActionsFor(events, @event);
        if (actions.Count == 0) return;
        string text = owner is null
            ? string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Trace_FormEvent, FormCatalog.EventName(@event))
            : string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Trace_ObjectEvent, owner.Name.Length > 0 ? owner.Name : owner.Id, FormCatalog.EventName(@event));
        await RunAsync(actions, text, ct).ConfigureAwait(false);
    }

    /// <summary>Ein Zeitgeber bzw. die Inaktivität: entfällt, solange ein anderer Ablauf läuft (FO-289); false = entfallen.</summary>
    public async Task<bool> RaiseIfIdleAsync(string @event, CancellationToken ct)
    {
        if (IsRunning && _depth.Value == 0) return false;
        await RaiseAsync(null, @event, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Führt eine Aktionsliste exklusiv aus (FO-288). Fehler einer Aktion ohne „ignorieren“ brechen ab und erscheinen in der
    /// Oberfläche (FO-294, FO-297); „Beenden“ bricht still ab und schließt das Formular.
    /// </summary>
    public async Task RunAsync(IReadOnlyList<FormAction> actions, string eventText, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actions);
        bool nested = _depth.Value > 0;
        if (!nested) await _gate.WaitAsync(ct).ConfigureAwait(false);
        _depth.Value++;
        if (!nested) Host.Busy(true);
        try
        {
            if (!nested)
            {
                _running = actions;
                FindCounting();
            }
            Log(FormTraceKind.Event, eventText, null, 0);
            var run = new FormRun(this, new ActionContext());
            try
            {
                await run.ExecuteListAsync(actions, 0, ct).ConfigureAwait(false);
            }
            catch (FormAbortException abort) when (!nested)
            {
                if (abort.Close) Host.CloseForm();
            }
            catch (FormRunException ex) when (!nested)
            {
                Log(FormTraceKind.Error, ex.Message, ex.ActionId, 0);
                await Host.ShowMessageAsync(FormStrings.Form_Run_ErrorTitle, ex.Message, "ok", "error", CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await run.FinishAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _depth.Value--;
            if (!nested)
            {
                if (_numbersUsed || Values.HoldsPrinted)
                {
                    _numbersUsed = false;
                    ShowNextNumbers();
                }
                Host.Busy(false);
                _gate.Release();
                // Nach dem Ablauf die geänderten Variablen in die Oberfläche übernehmen (FO-290)
                Host.ValuesChanged();
                ValuesChanged?.Invoke();
            }
        }
    }

    /// <summary>Merkt den Fehler einer Aktion (Sondervariable letzter Fehler, FO-296).</summary>
    internal void RememberError(string message)
    {
        LastError = message;
        LastErrorNumber++;
    }

    /// <summary>
    /// Prüft die Richtlinie für eine Aktion mit Wirkung nach außen: erlaubt, nach Rückfrage (je Aktion einmal je Sitzung)
    /// oder nie.
    /// </summary>
    internal async Task CheckPolicyAsync(FormAction action, FormRisk risk, string text, CancellationToken ct)
    {
        if (risk == FormRisk.None) return;
        switch (Policy.For(risk))
        {
            case FormActionPermission.Allow:
                return;
            case FormActionPermission.Deny:
                throw new FormActionException(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Policy_Denied, RiskName(risk)));
        }
        var key = (risk, action.Id + "\u001F" + text);
        if (_confirmed.TryGetValue(key, out var ok) && ok) return;
        ok = await Host.ConfirmAsync(risk, text, ct).ConfigureAwait(false);
        if (!ok) throw new FormActionException(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Policy_Declined, RiskName(risk)));
        _confirmed[key] = true;
    }

    /// <summary>Anzeigename einer Wirkung nach außen.</summary>
    public static string RiskName(FormRisk risk) =>
        FormStrings.ResourceManager.GetString("Form_Risk_" + risk, FormStrings.Culture) ?? risk.ToString();

    /// <summary>Gibt die Sitzung frei.</summary>
    public void Dispose() => _gate.Dispose();
}
