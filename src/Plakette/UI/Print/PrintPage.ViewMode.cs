// SPDX-License-Identifier: MIT
namespace Plakette.UI.Pages;

// Einfache Ansicht auf der Seite Drucken (UI/SimpleView.cs): Drucker, Anzahl, Vorschau, Eingaben und Drucken bleiben
public partial class PrintPage
{
    private bool? _simpleView;

    /// <summary>Gilt auf der Seite gerade die einfache Ansicht (Tests)?</summary>
    internal bool SimpleViewActive => _simpleView == true;

    /// <summary>
    /// Blendet Kopien, Auftragsoptionen, „Als PDF/ZPL speichern“ und Druckwerte aus Dateien in der einfachen Ansicht aus.
    /// Beim Wechsel dorthin gelten die verborgenen Auftragsoptionen wieder mit ihren Vorgaben – sonst druckte ein
    /// unsichtbarer Wert (Kopien, „In Datei“, Sätze) still mit.
    /// </summary>
    private void ApplyViewMode(bool simple)
    {
        bool entering = simple && _simpleView != true;
        _simpleView = simple;
        CopiesLabel.IsVisible = CopiesBox.IsVisible = !simple;
        JobHost.IsVisible = !simple;
        SavePdfButton.IsVisible = SaveZplButton.IsVisible = !simple;
        ValuesButtons.IsVisible = !simple;
        if (entering) ResetHiddenJobOptions();
    }

    /// <summary>
    /// Kopien, Mengenart, Sätze, Überspringen, Druckereinstellungen und „In Datei“/„Abrufen“ auf ihre Vorgaben. Welche Etiketten
    /// der Datei gedruckt werden, wählt man in beiden Ansichten; das bleibt.
    /// </summary>
    private void ResetHiddenJobOptions()
    {
        CopiesBox.Value = 1;
        _labelsMode.IsChecked = true;
        _setsBox.Value = 1;
        _skippedBox.Value = 0;
        _darknessBox.Value = null;
        _speedBox.Value = null;
        _modeBox.SelectedIndex = 0;
        _toFileBox.IsChecked = false;
        _appendBox.IsChecked = false;
        _recallBox.IsChecked = false;
    }
}
