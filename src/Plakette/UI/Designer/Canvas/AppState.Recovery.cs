// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Diagnostics;
using Avalonia.Threading;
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
                RecoveryStore.WriteSource(path, active ? DocumentPath : tab.Path);
                LabelFile.Save(active ? Document : tab.Document, path);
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
                    var source = RecoveryStore.ReadSource(file);
                    bool sameFile = source is not null && !ChangedSince(source, file);
                    // Ein unberührter, leerer erster Reiter wird ersetzt, ebenso die beim Start schon geöffnete Datei selbst;
                    // sonst kommt ein neuer Reiter dazu
                    bool replace = restored == 0 && !IsDirty && (DocumentPath is null ? Document.Items.Count == 0
                        : sameFile && SettingsStore.PathComparer.Equals(DocumentPath, source));
                    if (!replace) NewTab();
                    RestoreFolder(document, source is null ? null : Path.GetDirectoryName(source), sameFile);
                    DocumentPath = sameFile ? source : null;
                    ActiveTab.RecoveryKey = RecoveryStore.KeyOf(file);
                    ReplaceDocument(document, edited: true);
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
