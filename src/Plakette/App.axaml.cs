// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Plakette.Core.Resources;
using Plakette.UI;
using Plakette.UI.Theme;

namespace Plakette;

/// <summary>Die Oberfläche: ein Hauptfenster; Plakette endet mit ihm (nach Rückfrage bei ungespeicherten Änderungen).</summary>
public partial class App : Application
{
    private readonly StartOptions _options;
    private AppState? _state;

    /// <summary>Für den XAML-Vorschauer und die Oberflächentests; Plakette selbst startet über <see cref="Program"/>.</summary>
    public App() : this(new StartOptions(AppMode.Demo)) { }

    internal App(StartOptions options) => _options = options;

    /// <inheritdoc/>
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        Dispatcher.UIThread.UnhandledException += OnUnhandled;
        ThemeManager.Initialize(this);
        // Screenshots stellen Theme und Zustand selbst her (Screenshots.RunAsync); Tests haben keine Desktop-Lebensdauer
        if (_options.Mode == AppMode.Screenshots || ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        var state = _options.Mode == AppMode.Demo ? AppState.OpenDemo(strict: false)
            : _options.SettingsPath is { } settingsPath ? AppState.OpenWith(settingsPath, Services.Options.SystemSettings.Layers, watch: true)
            : AppState.Open();
        _state = state;
        // B18: Theme, geheime Werte, Startangaben (Datei, --new, --page, Beispiel), Einzelinstanz
        UI.Options.AppOptions.Start(state, _options);
        // Spezifikation §7 C19: nur das Formular – kein Hauptfenster, keine Wiederherstellung, Einzelinstanz, Hotfolder
        // oder Druck-API (die betreibt das übrige Plakette); Druckprotokoll und Freigabesperre gelten
        if (_options.FormOnly is not null && _options.Mode == AppMode.Normal)
        {
            UI.Forms.FormOnlyStart.Start(desktop, state, _options);
            return;
        }
        // Wiederherstellung nach einem Absturz (B3): Reste des letzten Laufs öffnen, dann regelmäßig sichern
        if (_options.Mode == AppMode.Normal) state.EnableRecovery();
        // B19: Druckprotokoll, Freigabesperre, Hotfolder und Druck-API (nicht in der Demo)
        if (_options.Mode == AppMode.Normal) state.StartProduction(_options.ReadOnly);
        desktop.Exit += (_, _) => state.StopProductionAsync().GetAwaiter().GetResult();
        desktop.Exit += (_, _) => state.Dispose();

        var window = new MainWindow(state);
        window.ShowStartDocument();
        UI.Options.AppOptions.ShowStart(window, state, _options);
        // B16: Formular ausführen, Druckstation, neue Solution (Startangaben)
        UI.Forms.FormStart.Apply(window, state, _options);
        // Einfache Ansicht: beim normalen Start fragen, bis „Nicht mehr anzeigen“ angehakt wurde
        if (UI.Options.ViewModePrompt.ShouldAsk(_options, state)) window.StartPrompt = () => UI.Options.ViewModePrompt.AskAsync(window, state);
        desktop.MainWindow = window;

        // macOS: Der Finder übergibt Dokumente (Doppelklick, „Öffnen mit“) nicht in argv, sondern als Ereignis. Es kommt
        // aus der Ereignisschleife, also erst nach diesem Aufruf – das Hauptfenster gibt es dann schon.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            void OnActivated(object? sender, ActivatedEventArgs e)
            {
                // Verweis aus dem Browser (application:openURLs: mit plakette:)
                if (e is ProtocolActivatedEventArgs { Kind: ActivationKind.OpenUri } protocol)
                {
                    window.OpenLink(Services.Server.ServerLink.Parse(protocol.Uri.OriginalString));
                    return;
                }
                if (ActivatedFile(e) is not { } path) return;
                Trace.TraceInformation($"Plakette: Datei vom System übergeben: {path}");
                window.OpenFromSystem(path);
            }
            activatable.Activated += OnActivated;
            desktop.Exit += (_, _) => activatable.Activated -= OnActivated;
        }
        window.Show();
    }

    /// <summary>
    /// Die erste lokale Datei einer Aktivierung vom Typ „Datei“ (macOS: <c>application:openURLs:</c>); null für alle
    /// anderen Aktivierungen (Reopen, Hintergrund, Adressen) und für Elemente ohne lokalen Pfad.
    /// </summary>
    internal static string? ActivatedFile(ActivatedEventArgs e) =>
        e is FileActivatedEventArgs { Kind: ActivationKind.File } files
            ? files.Files.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => !string.IsNullOrEmpty(p))
            : null;

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Niemals wegen eines Fehlers abstürzen – stattdessen freundlich melden (Screenshots: dort bricht der Lauf ab)
        if (_options.Mode == AppMode.Screenshots || _state is null) return;
        e.Handled = true;
        _state.Report(NoticeKind.Error, string.Format(Strings.App_UnexpectedError, e.Exception.Message));
    }
}
