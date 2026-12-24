// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;

namespace Plakette.UI;

/// <summary>
/// Schmales Fenster (kleiner Bildschirm, hohe Skalierung – z. B. 1024 × 768 bei 125 % oder 150 %): Die Navigation
/// links zeigt nur noch Symbole (Name im Tooltip), Statuskarte und Kopf werden schmal, damit die Seiten den Platz
/// bekommen und nichts rechts abgeschnitten wird.
/// </summary>
public partial class MainWindow
{
    /// <summary>Unter dieser Fensterbreite (Bildpunkte) zeigt die Navigation nur Symbole.</summary>
    internal const double CompactBelow = 860;

    /// <summary>Breite der Navigation mit Namen bzw. nur mit Symbolen.</summary>
    private const double NavWidth = 250, CompactNavWidth = 72;

    private bool? _compact;

    /// <summary>Ob die Navigation gerade nur Symbole zeigt (Tests).</summary>
    internal bool IsCompact => _compact == true;

    private void AttachCompact()
    {
        SizeChanged += (_, e) => ApplyCompact(e.NewSize.Width);
        ApplyCompact(double.IsNaN(Width) ? NavWidth * 4 : Width);
        // Fenster niedriger gemacht: Die gewählte Seite bleibt in der Navigation zu sehen
        NavScroller.SizeChanged += (_, _) => _current?.Nav.BringIntoView();
    }

    /// <summary>Navigation passend zur Fensterbreite.</summary>
    private void ApplyCompact(double width)
    {
        bool compact = width < CompactBelow;
        if (_compact == compact) return;
        _compact = compact;
        Root.ColumnDefinitions[0].Width = new GridLength(compact ? CompactNavWidth : NavWidth);
        NavPanel.Margin = compact ? new Thickness(8, 12, 8, 12) : new Thickness(12, 12, 8, 12);
        AppHeader.Margin = compact ? new Thickness(11, 8, 0, 20) : new Thickness(12, 8, 0, 20);
        AppTitleBlock.IsVisible = !compact;
        StatusTextBlock.IsVisible = !compact;
        if (compact) StatusCard.Padding = new Thickness(5);
        else StatusCard.ClearValue(Button.PaddingProperty);
        ViewModeText.IsVisible = !compact;
        ViewModeIcon.Margin = compact ? default : new Thickness(0, 0, 14, 0);
        ViewModeSwitch.Classes.Set("compact", compact);
        PageHeader.Margin = compact ? new Thickness(20, 18, 20, 10) : new Thickness(36, 26, 36, 14);
        foreach (var page in _pages)
        {
            page.Nav.Classes.Set("compact", compact);
            // Ohne sichtbaren Namen steht er im Tooltip (der zugängliche Name kommt weiter aus dem Inhalt)
            ToolTip.SetTip(page.Nav, compact ? page.Nav.Content : null);
        }
    }
}
