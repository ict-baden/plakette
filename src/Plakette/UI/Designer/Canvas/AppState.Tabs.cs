// SPDX-License-Identifier: MIT
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Designer;

namespace Plakette;

/// <summary>Ein Reiter des Designers: eine offene Datei mit Pfad und dem Zustand „ungespeichert“.</summary>
internal sealed class DocumentTab
{
    internal DocumentTab(LabelDocument document, string? path, bool dirty)
    {
        Document = document;
        Path = path;
        IsDirty = dirty;
    }

    /// <summary>Die Datei (gilt für den aktiven Reiter nur bis zum Wechsel; maßgeblich ist dann <see cref="AppState.Document"/>).</summary>
    internal LabelDocument Document { get; set; }

    /// <summary>Pfad der Datei; null = noch nie gespeichert.</summary>
    internal string? Path { get; set; }

    /// <summary>Ungespeicherte Änderungen.</summary>
    internal bool IsDirty { get; set; }

    /// <summary>Ein namenloses Etikett aus einer Fassung vom Server: Tabellen daneben liegen noch im Ordner dieses Dokuments.</summary>
    internal Services.Server.ServerDocument? ServerSource { get; set; }

    /// <summary>Kennung für die Wiederherstellungsdatei des Reiters.</summary>
    internal string RecoveryKey { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Welche Etiketten der Datei die Seite Drucken druckt; null = noch nicht gewählt (das im Designer gezeigte).</summary>
    internal PrintLabelChoice? PrintChoice { get; set; }

    /// <summary>
    /// Die Stände der gemerkten Zähler, solange die Datei nicht gespeichert ist (<see cref="Core.Data.DataJobOptions.Unsaved"/>); der Druck
    /// schreibt sie im Hintergrund. Ein anderes Etikett im Reiter bekommt eigene.
    /// </summary>
    internal Core.Data.UnsavedCounters Counters { get; set; } = new();
}

/// <summary>Die Wahl auf der Seite Drucken bei einer Datei mit mehreren Etiketten.</summary>
/// <param name="All">Alle Etiketten der Datei.</param>
/// <param name="Index">Sonst: welches (0-basiert).</param>
/// <param name="ShownThen">
/// Das Etikett, das der Designer bei der Wahl zeigte: Bearbeitet man danach ein anderes, gilt wieder das gezeigte.
/// </param>
internal sealed record PrintLabelChoice(bool All, int Index = 0, int ShownThen = 0);

/// <summary>Mehrere offene Dateien in Reitern (B3, IC-337/IC-388) und die Ansichtsoptionen des Designers.</summary>
internal sealed partial class AppState
{
    private readonly List<DocumentTab> _tabs = [];
    private DocumentTab? _activeTab;

    /// <summary>Ansichtsoptionen des Designers (Fang, Objektmarker, Rahmenauswahl …) für alle Reiter.</summary>
    public DesignerViewOptions View { get; } = new();

    /// <summary>Der aktive Reiter (es gibt immer einen).</summary>
    public DocumentTab ActiveTab
    {
        get
        {
            if (_activeTab is null)
            {
                _activeTab = new DocumentTab(Document, DocumentPath, IsDirty);
                _tabs.Add(_activeTab);
            }
            return _activeTab;
        }
    }

    /// <summary>Alle Reiter in ihrer Reihenfolge.</summary>
    public IReadOnlyList<DocumentTab> Tabs
    {
        get
        {
            _ = ActiveTab;
            return _tabs;
        }
    }

    /// <summary>Reiter geöffnet, geschlossen, gewechselt oder umbenannt.</summary>
    public event Action? TabsChanged;

    /// <summary>Name eines Reiters (Dateiname bzw. „Unbenannt“).</summary>
    public string TabName(DocumentTab tab)
    {
        string? path = ReferenceEquals(tab, _activeTab) ? DocumentPath : tab.Path;
        return path is null ? Strings.App_Document_Untitled : ServerDocuments.Find(path)?.Name ?? Path.GetFileName(path);
    }

    /// <summary>Hat der Reiter ungespeicherte Änderungen?</summary>
    public bool TabDirty(DocumentTab tab) => ReferenceEquals(tab, _activeTab) ? IsDirty : tab.IsDirty;

    /// <summary>Hat irgendein Reiter ungespeicherte Änderungen oder einen Stand, der nur auf diesem Computer statt auf dem Server liegt?</summary>
    public bool AnyDirty => Tabs.Any(TabUnsaved);

    /// <summary>Den Stand des aktiven Reiters in ihm ablegen (vor einem Wechsel).</summary>
    private void StoreActiveTab()
    {
        var tab = ActiveTab;
        tab.Document = Document;
        tab.Path = DocumentPath;
        tab.IsDirty = IsDirty;
    }

    /// <summary>Ein anderes Etikett im aktiven Reiter (neu, geöffnet, importiert): Wahl und Zähler der Seite Drucken beginnen neu.</summary>
    private void CountNewLabel(PrintLabelChoice? choice = null)
    {
        LabelGeneration++;
        if (choice is not null || _activeTab is not null) ActiveTab.PrintChoice = choice;
        if (_activeTab is not null) _activeTab.Counters = new();
    }

    /// <summary>Das Etikett der Datei, das der Designer im aktiven Reiter zeigt (setzt die Seite Designer); null = Designer noch nie gezeigt.</summary>
    internal Func<int>? DesignerLabel { get; set; }

    private void Activate(DocumentTab tab)
    {
        _activeTab = tab;
        Document = tab.Document;
        DocumentPath = tab.Path;
        IsDirty = tab.IsDirty;
        LabelGeneration++;
        DocumentChanged?.Invoke();
        TabsChanged?.Invoke();
    }

    /// <summary>Ein neues, leeres Etikett in einem neuen Reiter (ohne Rückfrage, der bisherige bleibt offen).</summary>
    public DocumentTab NewTab(LabelSetup? setup = null)
    {
        StoreActiveTab();
        var tab = new DocumentTab(NewDefaultDocument(setup), null, false);
        _tabs.Insert(_tabs.IndexOf(ActiveTab) + 1, tab);
        Activate(tab);
        return tab;
    }

    /// <summary>Zum Reiter wechseln.</summary>
    public void SwitchTab(DocumentTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (ReferenceEquals(tab, ActiveTab) || !_tabs.Contains(tab)) return;
        StoreActiveTab();
        Activate(tab);
    }

    /// <summary>
    /// Schließt einen Reiter (nach Rückfrage bei ungespeicherten Änderungen; dafür wird er erst aktiv). Der letzte Reiter
    /// bekommt ein neues, leeres Etikett. false, wenn abgebrochen wurde.
    /// </summary>
    public async Task<bool> CloseTabAsync(DocumentTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!_tabs.Contains(tab)) return false;
        SwitchTab(tab);
        if (!await ConfirmLeaveAsync()) return false;
        int index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        ClosedTab?.Invoke(tab);
        if (_tabs.Count == 0)
        {
            var fresh = new DocumentTab(NewDefaultDocument(null), null, false);
            _tabs.Add(fresh);
            Activate(fresh);
        }
        else Activate(_tabs[Math.Clamp(index, 0, _tabs.Count - 1)]);
        return true;
    }

    /// <summary>Ein Reiter wurde geschlossen (der Designer vergisst seinen Rückgängig-Verlauf).</summary>
    public event Action<DocumentTab>? ClosedTab;

    /// <summary>
    /// Öffnet eine Datei in einem neuen Reiter (mit Dateidialog, ohne Rückfrage); ist sie schon offen, wird ihr Reiter
    /// aktiv. false, wenn nichts geöffnet wurde.
    /// </summary>
    public async Task<bool> OpenInNewTabAsync()
    {
        var path = await PickOpenPathAsync();
        return path is not null && await OpenInNewTabAskingAsync(path);
    }

    /// <summary>
    /// Öffnet <paramref name="path"/> in einem neuen Reiter. Die Frage nach der Größe eines PDF kommt vor dem neuen Reiter: Abbrechen
    /// lässt alles, wie es ist.
    /// </summary>
    private async Task<bool> OpenInNewTabAskingAsync(string path) =>
        await OpenServerPathAsync(path, newTab: true) ?? (await AskSizeAsync(path) is { } open && OpenInNewTab(path, open));

    /// <summary>
    /// Öffnet <paramref name="path"/> in einem neuen Reiter (bzw. wechselt zu dem, in dem die Datei schon offen ist). Scheitert
    /// das Öffnen, schließt der neue Reiter wieder (der bisherige Reiter bleibt unberührt). Gefragt wird nichts, auch nicht nach
    /// der Größe eines PDF (Live-Verbindung der KI).
    /// </summary>
    public async Task<bool> OpenInNewTabAsync(string path) => await OpenServerPathAsync(path, newTab: true) ?? OpenInNewTab(path, OpenFile);

    private bool OpenInNewTab(string path, Func<string, bool> open)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return OpenFile(path);
        }
        StoreActiveTab();
        if (_tabs.FirstOrDefault(t => t.Path is { } p && Core.Settings.SettingsStore.PathComparer.Equals(p, full)) is { } known)
        {
            SwitchTab(known);
            return true;
        }
        var previous = ActiveTab;
        var tab = NewTab();
        if (open(full)) return true;
        // Nicht lesbar: den leeren Reiter wieder schließen und zum bisherigen zurück
        bool active = ReferenceEquals(_activeTab, tab);
        _tabs.Remove(tab);
        if (active) Activate(_tabs.Contains(previous) ? previous : _tabs[0]);
        else TabsChanged?.Invoke();
        return false;
    }

    /// <summary>
    /// Lädt die Datei des aktiven Reiters neu von der Platte (nach Rückfrage bei ungespeicherten Änderungen); ohne Datei
    /// nichts. false, wenn nichts geladen wurde.
    /// </summary>
    public async Task<bool> ReloadAsync()
    {
        if (DocumentPath is not { } path) return false;
        if (!await ConfirmLeaveAsync()) return false;
        // Vom Server: den Stand dort holen; ein eigener, nicht übertragener bleibt und wird nur neu gelesen. Ungespeichert bleibt der
        // Reiter, bis der andere Stand wirklich da ist
        if (CurrentServerDocument is { IsLocalOnly: false, IsOutdated: false } server && ServerDocuments.IsCurrent(server)) return await LoadServerStateAsync();
        return OpenFile(path);
    }

    /// <summary>
    /// Vor dem Beenden: für jeden Reiter mit ungespeicherten Änderungen fragen (Speichern, Verwerfen, Abbrechen); false,
    /// wenn abgebrochen wurde.
    /// </summary>
    public async Task<bool> ConfirmLeaveAllAsync()
    {
        foreach (var tab in Tabs.ToList())
        {
            if (!TabUnsaved(tab)) continue;
            SwitchTab(tab);
            if (!await ConfirmLeaveAsync()) return false;
        }
        return true;
    }
}

/// <summary>Wie Objekte beim Ziehen einrasten.</summary>
internal enum SnapMode
{
    /// <summary>An Kanten und Mitten anderer Objekte, des Etiketts und an Hilfslinien (Standard).</summary>
    Objects,
    /// <summary>Am Raster.</summary>
    Grid,
    /// <summary>Gar nicht.</summary>
    None,
}

/// <summary>
/// Ansichtsoptionen des Designers, gelten für alle Reiter. Fangmodus, Marker, Rahmenauswahl, Werkzeugkasten und
/// Rasterversatz sind mit den Einstellungen verbunden (B18, <see cref="Options.DesignerViewSettings"/>); die übrigen
/// (Druckbereich, Pixelansicht, Format übertragen) gelten bis zum Beenden.
/// </summary>
internal sealed class DesignerViewOptions
{
    private SnapMode _snap = SnapMode.Objects;

    /// <summary>Wie Objekte einrasten.</summary>
    public SnapMode Snap
    {
        get => _snap;
        set
        {
            if (_snap == value) return;
            _snap = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Objektmarker: Namen aller Objekte (am gewählten und an dem unter der Maus steht der Name immer).</summary>
    public bool ShowNames { get; set; }

    /// <summary>Objektmarker: Datenquelle (Platzhalter im Inhalt).</summary>
    public bool ShowDataSources { get; set; } = true;

    /// <summary>Objektmarker: Druckerelement oder Grafik (Treue-Abzeichen).</summary>
    public bool ShowPrinterElements { get; set; }

    /// <summary>Objektmarker: Zähler.</summary>
    public bool ShowCounters { get; set; } = true;

    /// <summary>Objektmarker: gesperrt.</summary>
    public bool ShowLocked { get; set; } = true;

    /// <summary>Objektmarker: Ereignisse (Formulare, B16).</summary>
    public bool ShowEvents { get; set; }

    /// <summary>Rahmenauswahl wählt auch angeschnittene Objekte (sonst nur ganz eingeschlossene).</summary>
    public bool PartialFrame { get; set; }

    /// <summary>Beschriftungen im Werkzeugkasten zeigen.</summary>
    public bool ToolboxLabels { get; set; } = true;

    /// <summary>Druckbereich (rote Linie) und Ränder zeigen.</summary>
    public bool ShowPrintArea { get; set; } = true;

    /// <summary>Pixelansicht: das Druckraster ohne Glättung (auch verkleinert).</summary>
    public bool PixelView { get; set; }

    /// <summary>Waagerechter Versatz des Rasters in mm (vom Ursprung des Etiketts).</summary>
    public double GridOffsetXMm { get; set; }

    /// <summary>Senkrechter Versatz des Rasters in mm.</summary>
    public double GridOffsetYMm { get; set; }

    /// <summary>Mit den Einstellungen verbunden (B18, <see cref="Options.DesignerViewSettings"/>)?</summary>
    internal bool BoundToSettings { get; set; }

    /// <summary>Format übertragen: die zuletzt aufgenommenen Stileigenschaften (gilt auch zwischen Reitern), sonst null.</summary>
    public FormatPaint? Format { get; set; }

    /// <summary>Eine Option hat sich geändert (Fläche neu zeichnen).</summary>
    public event Action? Changed;

    /// <summary>Meldet eine Änderung der Optionen (nach dem Setzen einer Eigenschaft).</summary>
    public void Notify() => Changed?.Invoke();
}
