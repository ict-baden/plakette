// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;

namespace Plakette.UI.Pages;

/// <summary>
/// Seite Drucken im schmalen Fenster: Menge und Kopien stehen unter dem Drucker, die Knöpfe unter der
/// Zusammenfassung. Nebeneinander bliebe für beides zu wenig Platz.
/// </summary>
public partial class PrintPage
{
    /// <summary>Unter dieser Breite der Karte (Bildpunkte) wird untereinander angeordnet.</summary>
    private const double NarrowBelow = 640;

    /// <summary>Ob gerade untereinander angeordnet ist (Tests).</summary>
    internal bool IsNarrow { get; private set; }

    private void AttachNarrow() => OptionsCard.SizeChanged += (_, e) => ApplyNarrow(e.NewSize.Width < NarrowBelow);

    private void ApplyNarrow(bool narrow)
    {
        if (IsNarrow == narrow) return;
        IsNarrow = narrow;
        OptionsGrid.ColumnDefinitions = new ColumnDefinitions(narrow ? "Auto,Auto,*" : "*,Auto,Auto");
        Grid.SetColumnSpan(PrinterLabel, narrow ? 3 : 1);
        Grid.SetColumnSpan(PrinterBox, narrow ? 3 : 1);
        Place(QuantityLabel, 0, narrow ? 0 : 1, narrow ? new Thickness(0, 10, 0, 4) : new Thickness(16, 0, 0, 4));
        Place(QuantityBox, 1, narrow ? 0 : 1, narrow ? default : new Thickness(16, 0, 0, 0));
        Place(CopiesLabel, 0, narrow ? 1 : 2, narrow ? new Thickness(16, 10, 0, 4) : new Thickness(16, 0, 0, 4));
        Place(CopiesBox, 1, narrow ? 1 : 2, new Thickness(16, 0, 0, 0));
        Grid.SetRow(ButtonRow, narrow ? 1 : 0);
        Grid.SetColumn(ButtonRow, narrow ? 0 : 1);
        Grid.SetColumnSpan(ButtonRow, narrow ? 2 : 1);

        void Place(Control control, int row, int column, Thickness margin)
        {
            Grid.SetRow(control, narrow ? row + 2 : row);
            Grid.SetColumn(control, column);
            control.Margin = margin;
        }
    }
}
