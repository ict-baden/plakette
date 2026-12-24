// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Threading;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;

namespace Plakette;

/// <summary>B18 Optionen: Ebenen der Einstellungen, Richtlinien, Funktionsschalter, überwachte Einstellungsdatei.</summary>
internal sealed partial class AppState
{
    private FileSystemWatcher? _settingsWatcher;
    private DispatcherTimer? _settingsWatchDelay;

    /// <summary>Vorgaben und Richtlinien des Rechners (Demo und Tests: keine).</summary>
    public SettingsLayers Layers { get; private set; } = SettingsLayers.Empty;

    /// <summary>Legt eine Richtlinie die Einstellung fest (Name aus <see cref="PlaketteSettings"/>)?</summary>
    public bool IsLocked(string property) => Layers.IsLocked(property);

    /// <summary>Pfad der Einstellungsdatei; null in Demo und Screenshots.</summary>
    internal string? SettingsFilePath => _settingsFile?.FilePath;

    /// <summary>
    /// Start mit einer bestimmten Einstellungsdatei und eigenen Ebenen (Tests, <c>--settings</c>): wie <see cref="Open"/>,
    /// nur ohne die Vorgaben und Richtlinien des Rechners. <paramref name="watch"/>: Datei auf Änderungen überwachen.
    /// </summary>
    internal static AppState OpenWith(string settingsPath, SettingsLayers? layers = null, bool watch = false)
    {
        layers ??= SettingsLayers.Empty;
        var file = new SettingsFile(settingsPath, layers.Defaults);
        var state = new AppState(layers.ApplyPolicies(file.Current), file, isDemo: false, strict: false)
        {
            StartupProblem = file.LoadProblem,
            SettingsProblem = file.Problem,
            Layers = layers,
        };
        if (file.State == SettingsFileState.Unreadable) state.StartSettingsRetry();
        if (watch) state.WatchSettingsFile();
        return state;
    }

    /// <summary>Demo mit eigenen Ebenen (Tests der Richtlinien in der Oberfläche).</summary>
    internal static AppState OpenDemo(bool strict, SettingsLayers layers)
    {
        var state = OpenDemo(strict);
        state.Layers = layers;
        state.Settings = layers.ApplyPolicies(state.Settings);
        return state;
    }

    /// <summary>
    /// Eine Datei, die kein Etikett ist, für die aber ein Import-Modul installiert ist (Doppelklick, „Öffnen mit“,
    /// Ziehen aufs Fenster): als neues, unbenanntes Etikett mit dem Ergebnis des Imports als Meldung. null, wenn die Datei
    /// ein Etikett ist oder kein Modul sie lesen kann (dann öffnet <see cref="OpenFile"/> wie bisher). <paramref name="adjust"/>
    /// ergänzt das gelesene Etikett, bevor es übernommen wird.
    /// </summary>
    private bool? OpenImported(string full, Core.Extensibility.ImportOptions? options = null, bool temporary = false, Action<LabelDocument>? adjust = null)
    {
        if (LabelFile.IsLabelPath(full)) return null;
        var catalog = Core.Extensibility.PlaketteModules.Current;
        if (!Core.Extensibility.LabelImport.HasImporterFor(catalog, full)) return null;
        Core.Extensibility.ImportResult result;
        // Geheime Werte eines Moduls: die gemerkten aus der geschützten Ablage
        options ??= new Core.Extensibility.ImportOptions { Secrets = ImportSecrets };
        try
        {
            // B12: Einstellungen des Imports (z. B. Auflösung einer ZPL-Datei) von der Startseite bzw. dem Mitschnitt
            result = Core.Extensibility.LabelImport.ImportFile(catalog, full, options, CancellationToken.None);
        }
        catch (Core.Extensibility.LabelImportException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        adjust?.Invoke(result.Document);
        return ApplyImported(full, result, temporary);
    }

    /// <summary>Geheime Werte für Importe aus der Oberfläche: die gemerkten aus der geschützten Ablage (Einstellungen › Geheime Werte).</summary>
    internal Core.Extensibility.ISecretSource ImportSecrets => Core.Settings.Secrets.PlaketteSecrets.Current;

    /// <summary>Übernimmt ein gelesenes Dokument als neues, unbenanntes Etikett (mit Meldung und Bericht); false, wenn abgelehnt.</summary>
    private bool ApplyImported(string full, Core.Extensibility.ImportResult result, bool temporary)
    {
        if (RefuseDisabledFeatures(result.Document, full)) return false;
        Document = result.Document;
        DocumentPath = null;
        IsDirty = true;
        // Mehrere Seiten (PDF, TIFF): Die Seite Drucken druckt zuerst alle, bis der Benutzer selbst wählt
        bool pages = result.Document.Labels.Count > 1 && string.Equals(result.Report.ImporterId, Core.Import.Raster.ImageFileImporter.ImporterId, StringComparison.OrdinalIgnoreCase);
        CountNewLabel(pages ? new PrintLabelChoice(All: true) : null);
        if (!temporary && Path.GetDirectoryName(full) is { } folder)
            UpdateSettings(s => s with { RecentFolders = SettingsStore.WithRecentFolder(s.RecentFolders, folder) });
        DocumentChanged?.Invoke();
        var report = result.Report;
        Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Import_Done, Path.GetFileName(full),
            report.Count(Core.Extensibility.ImportOutcome.Taken), report.Count(Core.Extensibility.ImportOutcome.Approximated),
            report.Count(Core.Extensibility.ImportOutcome.Missing)));
        // B12: Bericht für die Oberfläche (übernommen / angenähert / nicht übernommen mit Stelle)
        Imported?.Invoke(result);
        return true;
    }

    /// <summary>Nutzt das Etikett eine abgeschaltete Funktion, wird es nicht geöffnet (Meldung). true = abgelehnt.</summary>
    private bool RefuseDisabledFeatures(LabelDocument document, string path)
    {
        var used = FeatureSwitches.UsedDisabled(document, Settings);
        if (used.Count == 0) return false;
        Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Feature_Disabled,
            Path.GetFileName(path), string.Join(", ", used.Select(FeatureSwitches.DisplayName))));
        return true;
    }

    /// <summary>
    /// Kapitel 14 DF-615: Wird die Einstellungsdatei außerhalb geändert (von Hand, Verteilung, zweites Plakette), gelten
    /// ihre Werte nach einer halben Sekunde Ruhe. Eigene Schreibvorgänge ändern nichts (gleiche Werte).
    /// </summary>
    internal void WatchSettingsFile()
    {
        if (_settingsFile is null || _settingsWatcher is not null) return;
        var folder = Path.GetDirectoryName(_settingsFile.FilePath);
        if (folder is null || !Directory.Exists(folder)) return;
        try
        {
            _settingsWatcher = new FileSystemWatcher(folder, Path.GetFileName(_settingsFile.FilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            _settingsWatcher.Changed += OnSettingsFileEvent;
            _settingsWatcher.Created += OnSettingsFileEvent;
            _settingsWatcher.Renamed += OnSettingsFileEvent;
            _settingsWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // Ohne Überwachung (z. B. Netzlaufwerk, zu viele Überwachungen unter Linux) gilt die Datei wie in 0.1 nur beim Start
            _settingsWatcher?.Dispose();
            _settingsWatcher = null;
        }
    }

    private void OnSettingsFileEvent(object sender, FileSystemEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_settingsWatcher is null) return;
        _settingsWatchDelay ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) =>
        {
            _settingsWatchDelay?.Stop();
            ReloadSettingsFromDisk();
        });
        _settingsWatchDelay.Stop();
        _settingsWatchDelay.Start();
    });

    /// <summary>Übernimmt eine außerhalb geänderte Einstellungsdatei (siehe <see cref="WatchSettingsFile"/>); true, wenn sich etwas geändert hat.</summary>
    internal bool ReloadSettingsFromDisk()
    {
        if (_settingsFile is null) return false;
        SettingsSaveResult? result;
        try { result = _settingsFile.ReloadChanged(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        if (result is null) return false;
        var next = Layers.ApplyPolicies(result.Settings);
        SettingsProblem = _settingsFile.Problem;
        if (SettingsStore.SameValues(next, Settings)) return false;
        var old = Settings;
        Settings = next;
        if (result.Message is { } message) Report(NoticeKind.Info, message);
        SettingsChanged?.Invoke(old, next);
        return true;
    }

    private void StopWatchingSettingsFile()
    {
        _settingsWatchDelay?.Stop();
        _settingsWatchDelay = null;
        if (_settingsWatcher is null) return;
        _settingsWatcher.EnableRaisingEvents = false;
        _settingsWatcher.Dispose();
        _settingsWatcher = null;
    }
}
