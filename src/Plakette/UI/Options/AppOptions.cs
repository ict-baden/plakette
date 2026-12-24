// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Avalonia.Threading;
using Plakette.Core.Security;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Secrets;
using Plakette.Services.Options;
using Plakette.Services.Server;
using Plakette.UI.Theme;

namespace Plakette.UI.Options;

/// <summary>
/// Der Start der Oberfläche mit den Optionen (B18): Sprache, Theme, geheime Werte, Startangaben (Datei, <c>--neu</c>,
/// <c>--seite</c>, <c>--beispiel</c>), Startverhalten (Seite Start oder gleich ein neues Etikett), Einzelinstanz und die
/// freiwillige Versionsabfrage.
/// </summary>
internal static class AppOptions
{
    private static SingleInstance? _instance;

    /// <summary>Sprache beim Start: aus der Einstellungsdatei (oder <c>--einstellungen</c>) mit Vorgaben und Richtlinien des Rechners.</summary>
    public static string StartLanguage(StartOptions options) => StartSettings(options).Language;

    /// <summary>Die Einstellungen, wie sie beim Start gelten (nur lesen, nie schreiben).</summary>
    internal static PlaketteSettings StartSettings(StartOptions options)
    {
        try
        {
            var layers = SystemSettings.Layers;
            return layers.ApplyPolicies(SettingsStore.Load(options.SettingsPath, out _, out _, layers.Defaults));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new PlaketteSettings();
        }
    }

    /// <summary>
    /// Einzelinstanz: Läuft schon ein Plakette dieses Benutzers und ist die Einstellung an, bekommt es die Datei und
    /// dieser Start endet (true). <c>--neues-fenster</c>, Demo und Startangaben außer einer Datei starten immer neu – auch
    /// die der Formulare (<c>--formular</c>, <c>--druckstation</c>, <c>--neue-solution</c>, <c>--nur-formular</c>, C19), die
    /// das laufende Plakette sonst verlöre.
    /// </summary>
    public static bool HandOverToRunningInstance(StartOptions options)
    {
        // Verweise bekommt immer das laufende Plakette, auch ohne die Einstellung: Der Browser meint kein zweites Fenster
        if (options.FromLink)
        {
            AllowForeground();
            return SingleInstance.TrySend(PipeName(options), new InstanceMessage(null, options.Link?.ToString() ?? ""));
        }
        if (options.NewWindow || options.NewLabel || options.Sample is not null || options.Page is not null) return false;
        if (options.FormOnly is not null || options.RunForm is not null || options.PrintStation || options.NewSolution) return false;
        if (!StartSettings(options).SingleInstance) return false;
        return SingleInstance.TrySend(PipeName(options), new InstanceMessage(options.FilePath));
    }

    /// <summary>
    /// Windows lässt nur das Programm nach vorn, das der Benutzer gerade gestartet hat – das ist dieser Start, nicht das laufende
    /// Plakette, das den Verweis bekommt.
    /// </summary>
    private static void AllowForeground()
    {
        if (OperatingSystem.IsWindows()) Interop.Native.AllowSetForegroundWindow(Interop.Native.ASFW_ANY);
    }

    private static string PipeName(StartOptions options) =>
        SingleInstance.PipeName(Path.GetDirectoryName(options.SettingsPath ?? SettingsStore.DefaultPath) ?? "");

    /// <summary>
    /// Die vom System geschützte Ablage der geheimen Werte als Ablage des Programms (Oberfläche und Befehlszeile); sie
    /// entsteht erst beim ersten Zugriff.
    /// </summary>
    public static void UseSecretStore(StartOptions options) =>
        PlaketteSecrets.Use(new LazySecretStore(() => SecretStores.Create(StartSettings(options).AllowUnprotectedSecrets)));

    /// <summary>
    /// Gespeicherte Datenquellen für Befehlszeile und MCP (<see cref="Core.Data.Databases.SavedDataSources.Current"/>): eigene
    /// Datei neben den Einstellungen, Firmenvorgabe und Bibliotheken. Im Bereich der KI (<paramref name="ai"/>) nur
    /// gemeinsame Dateien auf diesem Rechner bzw. auf Rechnern aus <c>files.trustedHosts</c>; der MCP-Server prüft die Dateien
    /// beim Zugriff auf Änderungen (die App kann sie ändern, während er läuft) und gleicht die gemeinsamen Dateien bei jedem
    /// Werkzeugaufruf mit den Einstellungen ab (<see cref="SyncDataSources"/>).
    /// </summary>
    public static void UseDataSources(StartOptions options, bool ai)
    {
        var settings = StartSettings(options);
        var folder = Path.GetDirectoryName(Path.GetFullPath(options.SettingsPath ?? SettingsStore.DefaultPath)) ?? AppPaths.ConfigDirectory;
        Core.Data.Databases.SavedDataSources.Use(new Core.Data.Databases.SavedDataSources(Path.Combine(folder, Core.Data.Databases.SavedDataSources.FileName),
            SharedDataSources(settings, ai)) { RefreshOnChange = ai });
    }

    /// <summary>
    /// MCP: die gemeinsamen Dateien der Datenquellen nach den Einstellungen dieses Aufrufs (neue Bibliotheken, andere
    /// Firmendatei gelten ohne Neustart); ändern sie sich, gilt ab jetzt eine neue Liste mit derselben eigenen Datei. Ohne
    /// eigene Datei (nur im Speicher, Tests) bleibt alles, wie es ist.
    /// </summary>
    internal static void SyncDataSources(PlaketteSettings settings)
    {
        var current = Core.Data.Databases.SavedDataSources.Current;
        if (current.UserFile is null) return;
        var shared = SharedDataSources(settings, ai: true);
        if (shared.SequenceEqual(current.Shared)) return;
        Core.Data.Databases.SavedDataSources.Use(new Core.Data.Databases.SavedDataSources(current.UserFile, shared) { RefreshOnChange = current.RefreshOnChange });
    }

    /// <summary>Die gemeinsamen Dateien der Datenquellen; im Bereich der KI (<paramref name="ai"/>) nur von vertrauenswürdigen Rechnern.</summary>
    private static List<Core.Data.Databases.SharedDataSourceFile> SharedDataSources(PlaketteSettings settings, bool ai)
    {
        var shared = Core.Data.Databases.SavedDataSources.SharedFiles(settings).ToList();
        if (!ai) return shared;
        PathGuard.Configure(settings.RemoteFiles, settings.TrustedFileHosts);
        using (PathGuard.TrustedHostsOnly()) return shared.Where(f => PathGuard.Denial(f.Path) is null).ToList();
    }

    /// <summary>Vor dem Hauptfenster: Theme, Ablage der geheimen Werte, das Etikett zum Start.</summary>
    public static void Start(AppState state, StartOptions options)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        ThemeManager.ApplyPreference(state.Settings.Theme, state.Settings.Accent);
        state.SettingsChanged += (old, now) =>
        {
            if (old.Theme != now.Theme || old.Accent != now.Accent) ThemeManager.ApplyPreference(now.Theme, now.Accent);
        };
        if (!state.IsDemo && PlaketteSecrets.Current is not LazySecretStore)
            PlaketteSecrets.Use(new LazySecretStore(() => SecretStores.Create(state.Settings.AllowUnprotectedSecrets)));
        // Ordner der Optionen als Ausweich-Suchorte fehlender Bilder und Datenbanken in Vorschau und Druck (UI-844)
        if (!state.IsDemo)
        {
            FolderFallback.Active = state.Settings;
            state.SettingsChanged += (_, now) => FolderFallback.Active = now;
        }
        // Gespeicherte Datenquellen der App gelten auch für Formulare, Druck-API und Hintergrunddruck
        if (!state.IsDemo) state.PublishDataSources();
        // SEC-001: Dateien auf anderen Rechnern aus Dokumenten nur nach Einstellung bzw. Rückfrage
        PathGuard.Configure(state.Settings.RemoteFiles, state.Settings.TrustedFileHosts);
        state.SettingsChanged += (_, now) => PathGuard.Configure(now.RemoteFiles, now.TrustedFileHosts);
        // SEC-006/SEC-010: Funktionsschalter, Druckersperren und Gruppen für alle Sendewege (Formulare, Druck-API, Nachdruck …)
        if (!state.IsDemo) Core.Printing.PrintGate.UseSettings(() => state.Settings);
        if (options.Mode != AppMode.Normal) return;

        if (options.Sample is not null && Samples.Find(options.Sample) is { } sample) OpenSample(state, sample);
        else if (options.NewLabel) state.NewDocument();
        // C19: Nur das Formular öffnet seine Datei selbst (ohne zuletzt verwendete Dateien, mit Meldung statt Fußleiste)
        else if (options.FormOnly is null) state.OpenOnStart(options.FilePath);
    }

    /// <summary>Ein Beispiel als neues, unbenanntes Etikett (das Original bleibt unverändert).</summary>
    public static void OpenSample(AppState state, SampleLabel sample)
    {
        state.NewDocument();
        state.ReplaceDocument(Samples.Load(sample), edited: false);
    }

    /// <summary>
    /// Nach dem Anlegen des Hauptfensters: Startseite (<c>--seite</c>, neues Etikett, Einstellung „Mit der Seite Start
    /// beginnen“), Einzelinstanz, Versionsabfrage (nur wenn eingeschaltet).
    /// </summary>
    public static void ShowStart(MainWindow window, AppState state, StartOptions options)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(state);
        if (options.Page is { } page) window.ShowPage(page);
        else if (options.NewLabel || options.Sample is not null) window.ShowPage("designer");
        else if (options.Mode == AppMode.Normal && state.DocumentPath is null && !state.Settings.ShowStartPage)
        {
            state.NewDocument();
            window.ShowPage("designer");
        }

        // Auch ohne die Einstellung „Einzelinstanz“: Verweise aus dem Browser gehen an das laufende Plakette
        if (options.Mode == AppMode.Normal && !options.NewWindow)
        {
            _instance = SingleInstance.Listen(PipeName(options), message => Dispatcher.UIThread.Post(() =>
            {
                if (message.Link is { } link) window.OpenLink(ServerLink.Parse(link));
                else if (message.File is { } file) window.OpenFromSystem(file);
                else window.Activate();
            }));
            window.Closed += (_, _) =>
            {
                _instance?.Dispose();
                _instance = null;
            };
        }

        if (options.Mode == AppMode.Normal && state.Settings.CheckForUpdates)
            window.Opened += (_, _) => _ = UpdateNotice.CheckOnStartAsync(state);
        // Verbindung zur Setzerei nur mit eingetragenem Server
        if (options.Mode == AppMode.Normal && state.Server.IsConfigured)
            window.Opened += (_, _) => Ui.Run(state, state.StartServerAsync, Core.Resources.ServerStrings.Server_Options_Title);
        if (options.Mode == AppMode.Normal)
        {
            // Änderungen auf dem Server verfolgen, solange das Fenster offen und jemand angemeldet ist
            window.Opened += (_, _) => state.WatchServer();
            window.Closed += (_, _) => state.StopWatchingServer();
        }
        if (options.FromLink) window.Opened += (_, _) => window.OpenLink(options.Link);
    }

    /// <summary>
    /// Einstellung „Jedes Etikett im eigenen Fenster“ (UI-1092): Ist schon ein Etikett offen (gespeichert oder geändert),
    /// starten Neu und Öffnen ein eigenes Plakette (eigener Prozess). true, wenn gestartet wurde.
    /// </summary>
    public static bool StartInNewWindow(AppState state, string? file)
    {
        if (!state.Settings.OpenInNewWindow || state.IsDemo) return false;
        if (state.DocumentPath is null && !state.IsDirty) return false;
        if (Environment.ProcessPath is not { } exe) return false;
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            info.ArgumentList.Add("--neues-fenster");
            if (file is null) info.ArgumentList.Add("--neu");
            else info.ArgumentList.Add(file);
            if (state.SettingsFilePath is { } settings && !PathEquals(settings, SettingsStore.DefaultPath))
            {
                info.ArgumentList.Add("--einstellungen");
                info.ArgumentList.Add(settings);
            }
            Process.Start(info)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            state.Report(NoticeKind.Warning, string.Format(Core.Resources.OptionsStrings.Options_NewWindow_Failed, ex.Message));
            return false;
        }
    }

    private static bool PathEquals(string a, string b) => SettingsStore.PathComparer.Equals(Path.GetFullPath(a), Path.GetFullPath(b));
}
