// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Interactivity;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.UI;

/// <summary>
/// Einfache Ansicht im Hauptfenster (<see cref="SimpleView"/>): Formulare, Bibliothek und Verlauf verschwinden aus der
/// Navigation (die Bibliothek bleibt, wenn eine Setzerei eingerichtet ist; wer gerade dort ist, kommt zur Seite Start), der Schalter unten links stellt um. Seiten, die ein Befehl
/// ausdrücklich verlangt (<c>--seite</c>, Knopf „Verlauf“ auf der Seite Drucken), bleiben erreichbar.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Läuft einmal, wenn das Fenster offen ist, vor allem anderen, was der Start noch fragt (Abfrage der Ansicht,
    /// <see cref="Options.ViewModePrompt"/>); null = nichts.
    /// </summary>
    internal Func<Task>? StartPrompt { get; set; }

    private void AttachViewMode()
    {
        bool locked = _state.IsLocked(nameof(PlaketteSettings.ViewMode));
        ViewModeSwitch.IsEnabled = !locked;
        if (locked) ToolTip.SetTip(ViewModeSwitch, OptionsStrings.Options_View_Locked);
        SimpleView.Watch(ViewModeSwitch, _state, ApplyViewMode);
        // Mit einer Setzerei gibt es die Bibliothek auch in der einfachen Ansicht
        bool server = _state.Server.IsConfigured;
        void OnServer()
        {
            if (server == _state.Server.IsConfigured) return;
            server = _state.Server.IsConfigured;
            ApplyViewMode(SimpleView.IsSimple(_state.Settings));
        }
        ViewModeSwitch.WhileAttached(() => _state.ServerChanged += OnServer, () => _state.ServerChanged -= OnServer);
    }

    /// <summary>Navigation passend zur Ansicht.</summary>
    private void ApplyViewMode(bool simple)
    {
        ViewModeSwitch.IsChecked = simple;
        bool server = _state.Server.IsConfigured;
        foreach (var page in _pages)
        {
            if (!SimpleView.HiddenPages.Contains(page.Slug)) continue;
            page.Nav.IsVisible = SimpleView.ShowsPage(page.Slug, simple, server);
        }
        // Wer beim Umschalten auf einer ausgeblendeten Seite steht, landet auf der Seite Start
        if (simple && _current is { } current && !SimpleView.ShowsPage(current.Slug, simple, server)) ShowPage("start");
    }

    private void ViewModeSwitch_Click(object? sender, RoutedEventArgs e)
    {
        SimpleView.Switch(_state, ViewModeSwitch.IsChecked == true ? ViewMode.Simple : ViewMode.Full);
        // Gilt (z. B. wegen einer Richtlinie) etwas anderes, zeigt der Schalter es
        ViewModeSwitch.IsChecked = SimpleView.IsSimple(_state.Settings);
    }
}
