// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Diagnostics;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette;

/// <summary>
/// Wiederherstellung nach einem Absturz (IC-387): Reiter mit ungespeicherten Änderungen werden alle
/// <see cref="RecoveryInterval"/> in einen Ordner neben den Einstellungen geschrieben (je laufendem Plakette ein eigener
/// Unterordner, <see cref="RecoveryStore"/>). Endet Plakette ordentlich (Fenster geschlossen nach der Rückfrage), wird er
/// geleert; sonst öffnet der nächste Start die Etiketten wieder in Reitern.
/// </summary>
internal sealed partial class AppState
{
    private DispatcherTimer? _recoveryTimer;
    private RecoveryStore? _recovery;

    /// <summary>Wie oft gesichert wird.</summary>
    public static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(30);

    /// <summary>Ordner der Wiederherstellungsdateien; null = keine Wiederherstellung (Demo, Screenshots, Tests).</summary>
    public string? RecoveryFolder => _recovery?.Root;

    /// <summary>Läuft der Takt, der die Reiter sichert (Tests)?</summary>
    internal bool RecoveryRunning => _recoveryTimer is { IsEnabled: true };

    /// <summary>
    /// Schaltet die Wiederherstellung ein (Ordner „Wiederherstellung“ neben <c>einstellungen.json</c>): öffnet zuerst, was
    /// ein abgebrochener Lauf hinterlassen hat, dann sichert ein Zeitgeber die ungespeicherten Reiter.
    /// </summary>
    public void EnableRecovery()
    {
        if (_settingsFile is null || Path.GetDirectoryName(_settingsFile.FilePath) is not { } folder) return;
        EnableRecovery(Path.Combine(folder, "Wiederherstellung"), startTimer: true);
    }

    /// <summary>Wie <see cref="EnableRecovery()"/> mit eigenem Ordner (Tests ohne Zeitgeber).</summary>
    internal void EnableRecovery(string folder, bool startTimer)
    {
        _recovery = new RecoveryStore(folder);
        int restored = RestoreRecovery();
        if (restored > 0)
        {
            var message = string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Recovery_Restored, restored);
            StartupProblem = StartupProblem is null ? message : StartupProblem + " " + message;
        }
        if (!startTimer) return;
        _recoveryTimer = new DispatcherTimer { Interval = RecoveryInterval };
        _recoveryTimer.Tick += (_, _) => SaveRecovery();
        _recoveryTimer.Start();
    }

    /// <summary>Sichert jeden Reiter mit ungespeicherten Änderungen, löscht die Sicherung der übrigen; liefert die Zahl der Sicherungen.</summary>
    public int SaveRecovery()
    {
        if (_recovery is null) return 0;
        int saved = 0;
        try
        {
            var dirty = Tabs.Where(TabDirty).ToList();
            if (dirty.Count > 0) _recovery.Open();
            foreach (var tab in dirty)
            {
                bool active = ReferenceEquals(tab, ActiveTab);
                var path = _recovery.PathOf(tab.RecoveryKey);
                var file = active ? DocumentPath : tab.Path;
                RecoveryStore.WriteSource(path, RecoverySourceOf(tab, file));
                LabelFile.Save(active ? Document : tab.Document, path);
                // Mit Datei liegen die Stände neben ihr
                RecoveryStore.WriteCounters(path, file is null ? tab.Counters.Snapshot() : new Dictionary<string, RememberedValue>());
                SaveWhenCounted(tab);
                saved++;
            }
            // Sicherungen gespeicherter und geschlossener Reiter
            _recovery.Keep(dirty.Select(t => t.RecoveryKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LabelFileException)
        {
            // Die Sicherung darf die Arbeit nie stören; der nächste Takt versucht es wieder
            Trace.TraceWarning($"Plakette: Wiederherstellung nicht gesichert: {ex.GetType().Name}");
        }
        return saved;
    }

    /// <summary>Druckt der gesicherte Reiter, kommen die vergebenen Nummern gleich in die Sicherung, nicht erst mit dem nächsten Takt.</summary>
    private void SaveWhenCounted(DocumentTab tab)
    {
        tab.Counters.Changed -= CountersChanged;
        tab.Counters.Changed += CountersChanged;
    }

    private void CountersChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (RecoveryRunning) SaveRecovery();
    });

    private RecoverySource? RecoverySourceOf(DocumentTab tab, string? path)
    {
        if (path is null) return tab.ServerSource is { } origin ? new RecoverySource(origin.WorkFile, IsUnnamed: true) : null;
        return new RecoverySource(path, ServerDocuments.Find(path)?.LoadedSha256);
    }

    /// <summary>
    /// Öffnet die Sicherungen eines abgebrochenen Laufs in neuen Reitern (ungespeichert, mit dem Namen und dem Ordner ihrer
    /// Datei); liefert ihre Zahl.
    /// </summary>
    private int RestoreRecovery()
    {
        if (_recovery is null) return 0;
        int restored = 0;
        try
        {
            foreach (var file in _recovery.TakeOver())
            {
                try
                {
                    var document = LabelFile.Load(file);
                    var origin = RecoveryStore.ReadSource(file);
                    var counters = RecoveryStore.ReadCounters(file);
                    var server = ServerDocuments.Find(origin?.Path);
                    // Wieder mit der Arbeitsdatei verbunden, damit Speichern dorthin geht – außer ein anderer Reiter zeigt sie schon
                    bool bound = server is not null && origin is { IsUnnamed: false } && !Tabs.Any(t => ServerDocumentOf(t) == server && (!ReferenceEquals(t, ActiveTab) || IsDirty || restored > 0));
                    // Ein Ordner von Arbeitsdateien, den es nicht mehr gibt, taugt nicht als Ordner des Etiketts
                    var source = server?.WorkFile ?? (origin is null || ServerDocuments.IsInternal(origin.Path) ? null : origin.Path);
                    bool sameFile = server is not null ? bound : source is not null && !ChangedSince(source, file);
                    // Ein unberührter, leerer erster Reiter wird ersetzt, ebenso die beim Start schon geöffnete Datei selbst;
                    // sonst kommt ein neuer Reiter dazu
                    bool replace = restored == 0 && !IsDirty && (DocumentPath is null ? Document.Items.Count == 0
                        : sameFile && SettingsStore.PathComparer.Equals(DocumentPath, source));
                    if (!replace) NewTab();
                    RestoreFolder(document, source is null ? null : Path.GetDirectoryName(source), sameFile);
                    DocumentPath = sameFile ? source : null;
                    // Nicht der Inhalt von jetzt: Ein anderes Fenster kann ihn seither geändert haben, dann ersetzt Speichern ihn nicht
                    if (bound) server!.LoadedSha256 = origin!.Sha256 is { Length: > 0 } basis ? basis : "?";
                    ActiveTab.ServerSource = bound ? null : server;
                    ActiveTab.RecoveryKey = RecoveryStore.KeyOf(file);
                    ReplaceDocument(document, edited: true);
                    // Ohne seine Datei zählt es für sich weiter, nach dem, was mit ihr gedruckt ist
                    if (!sameFile) ActiveTab.Counters.Restore(source is null || origin!.IsUnnamed ? counters : DynamicValues.Read(source));
                    SaveWhenCounted(ActiveTab);
                    restored++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LabelFileException)
                {
                    Trace.TraceWarning($"Plakette: Wiederherstellung nicht lesbar: {ex.GetType().Name}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: Wiederherstellung nicht lesbar: {ex.GetType().Name}");
        }
        return restored;
    }

    /// <summary>
    /// Fehlt die Datei des Etiketts oder hat sie seit der letzten Sicherung jemand geändert? Dann öffnet die Sicherung ohne
    /// Namen, damit Speichern nicht still den neueren Stand überschreibt.
    /// </summary>
    private static bool ChangedSince(string source, string recovery) =>
        !File.Exists(source) || File.GetLastWriteTimeUtc(source) > File.GetLastWriteTimeUtc(recovery);

    /// <summary>
    /// Relative Pfade gelten wieder ab dem Ordner des Etiketts, nicht ab dem der Sicherung. Ohne Namen gibt es für
    /// Datenbanken keinen Ordner: ihre Pfade werden absolut, wie bei jedem noch nicht gespeicherten Etikett.
    /// </summary>
    private static void RestoreFolder(LabelDocument document, string? folder, bool named)
    {
        LabelImages.SetBaseDirectory(document, folder);
        if (named || folder is null) return;
        foreach (var connection in document.Labels.SelectMany(l => l.Databases).Select(d => d.Connection))
            if (connection is { FilePath.Length: > 0 }) connection.FilePath = DatabasePaths.Resolve(connection.FilePath, folder);
    }

    /// <summary>Ordentliches Ende: alle Sicherungen löschen (nach der Rückfrage zu ungespeicherten Änderungen).</summary>
    public void ClearRecovery()
    {
        _recoveryTimer?.Stop();
        try
        {
            _recovery?.Keep([]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: Wiederherstellung nicht gelöscht: {ex.GetType().Name}");
        }
        _recovery?.Dispose();
    }

    /// <summary>Programmende: Sperre freigeben. Was noch gesichert ist (Abmelden vom System), öffnet der nächste Start.</summary>
    private void CloseRecovery()
    {
        _recoveryTimer?.Stop();
        _recovery?.Dispose();
    }
}
