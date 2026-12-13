// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Plakette.Core.Resources;

namespace Plakette.UI.Ai;

/// <summary>
/// Rückfrage vor der Live-Verbindung (Spezifikation 0.3 §7 C10 Nr. 3, E5): „{Client} möchte Plakette bedienen: geöffnetes
/// Etikett lesen und ändern, Seiten wechseln, Bilder dieses Fensters“ mit [Für diese Sitzung zulassen] [Ablehnen]. Die
/// Antwort gilt nur für diese Verbindung; gemerkt wird nur, wenn der Benutzer „{Programm} immer ohne Rückfrage zulassen“
/// ankreuzt (Kästchen aus, ausgeblendet ohne Namen des Programms oder wenn eine Richtlinie die vertrauten Programme
/// festlegt). Ohne Antwort innerhalb der Wartezeit schließt der Dialog als Ablehnung. Die Eingabetaste lehnt ab (zulassen
/// nur mit einem gezielten Klick).
/// </summary>
public partial class LiveConsentDialog : Window
{
    private bool _allowed;

    /// <summary>Für den XAML-Vorschauer.</summary>
    public LiveConsentDialog() => InitializeComponent();

    /// <summary>
    /// Für den Client <paramref name="client"/> und die Wartezeit <paramref name="timeout"/>; mit <paramref name="program"/>
    /// (Name ohne Version) das Kästchen „immer ohne Rückfrage zulassen“, ohne es nicht.
    /// </summary>
    internal LiveConsentDialog(string client, TimeSpan timeout, string? program = null) : this()
    {
        QuestionText.Text = string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Consent_Text, client);
        HintText.Text = string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Consent_Hint, (int)Math.Ceiling(timeout.TotalSeconds));
        if (program is null) return;
        var label = string.Format(CultureInfo.CurrentCulture, LiveStrings.Live_Consent_Remember, program);
        RememberText.Text = label;
        Avalonia.Automation.AutomationProperties.SetName(RememberBox, label);
        RememberBox.IsVisible = true;
    }

    /// <summary>Der gerade offene Dialog (Tests); nach dem Schließen wieder null.</summary>
    internal static LiveConsentDialog? LastOpened { get; private set; }

    /// <summary>Wurde zugelassen?</summary>
    internal bool Allowed => _allowed;

    /// <summary>„Für diese Sitzung zulassen“ (Tests).</summary>
    internal Button Allow => AllowButton;

    /// <summary>„Ablehnen“ (Tests).</summary>
    internal Button Deny => DenyButton;

    /// <summary>„… immer ohne Rückfrage zulassen“ (Tests).</summary>
    internal CheckBox Remember => RememberBox;

    /// <summary>Soll das Programm gemerkt werden (zugelassen und Kästchen sichtbar und angekreuzt)?</summary>
    internal bool RememberChosen => _allowed && RememberBox.IsVisible && RememberBox.IsChecked == true;

    private void Allow_Click(object? sender, RoutedEventArgs e)
    {
        _allowed = true;
        Close();
    }

    private void Deny_Click(object? sender, RoutedEventArgs e)
    {
        _allowed = false;
        Close();
    }

    /// <summary>Stellt ein minimiertes Fenster wieder her und holt es nach vorn (sonst blinkt es in der Taskleiste).</summary>
    internal static void BringToFront(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>
    /// Fragt modal über <paramref name="owner"/> (bzw. dem obersten modalen Fenster darüber). Endet die Wartezeit
    /// (<paramref name="cancellationToken"/>), schließt der Dialog als Ablehnung. <paramref name="program"/> wie im Konstruktor.
    /// </summary>
    /// <returns>Zugelassen? Und soll das Programm künftig ohne Rückfrage zugelassen werden?</returns>
    internal static async Task<(bool Allowed, bool Remember)> AskAsync(Window owner, string client, string? program, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (cancellationToken.IsCancellationRequested) return (false, false);
        var dialog = new LiveConsentDialog(client, timeout, program);
        LastOpened = dialog;
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            dialog._allowed = false;
            dialog.Close();
        }));
        // C13 (Live-Test des Benutzers): Die Anfrage kommt aus einem anderen Programm (Terminal); die App liegt oft im
        // Hintergrund oder ist minimiert. Fenster wiederherstellen und nach vorn holen (verweigert Windows den Vordergrund,
        // blinkt die Taskleiste), den Dialog über allen Fenstern zeigen – sonst läuft die Wartezeit ungesehen ab.
        BringToFront(owner);
        dialog.Topmost = true;
        dialog.Opened += (_, _) => dialog.Activate();
        try
        {
            await dialog.ShowDialog(TopmostOwned(owner));
        }
        finally
        {
            if (ReferenceEquals(LastOpened, dialog)) LastOpened = null;
        }
        bool allowed = dialog._allowed && !cancellationToken.IsCancellationRequested;
        return (allowed, allowed && dialog.RememberChosen);
    }

    /// <summary>
    /// Besitzer der Rückfrage: das zuletzt geöffnete sichtbare modale Fenster (<see cref="Window.IsDialog"/>), das
    /// <paramref name="window"/> (mittelbar) gehört, sonst <paramref name="window"/> selbst. Nicht modale Fenster
    /// (Importbericht, Hilfe, Formular …) werden übergangen – über ihnen wäre die Rückfrage nur zu ihnen modal und das
    /// Hauptfenster währenddessen bedienbar; modale Fenster in ihnen zählen aber mit.
    /// </summary>
    private static Window TopmostOwned(Window window) => TopmostModal(window) ?? window;

    private static Window? TopmostModal(Window window)
    {
        var owned = window.OwnedWindows;
        for (int i = owned.Count - 1; i >= 0; i--)
        {
            var child = owned[i];
            if (!child.IsVisible) continue;
            if (TopmostModal(child) is { } deeper) return deeper;
            if (child.IsDialog) return child;
        }
        return null;
    }
}
