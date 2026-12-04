// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Interactivity;
using Plakette.Core.Settings;

namespace Plakette.UI.Pages;

// Einfache Ansicht im Designer (UI/SimpleView.cs): schlanke Befehlsleiste, weniger Werkzeuge, links nur die Objekte,
// ohne ZPL-Ansicht und Prüfliste, Eigenschaften nur das Grundlegende; nutzt das Etikett mehr, ein dezenter Hinweis mit Umschalten
public partial class DesignerPage
{
    private bool? _simpleView;
    private Border _objectsCard = null!, _variablesCard = null!;
    private HashSet<Control> _simpleCommands = null!;

    /// <summary>Gilt im Designer gerade die einfache Ansicht (Tests)?</summary>
    internal bool SimpleViewActive => _simpleView == true;

    /// <summary>Die Befehle, die die Leiste in der einfachen Ansicht zeigt (Tests).</summary>
    internal IReadOnlyCollection<Control> SimpleCommands => _simpleCommands;

    private void InitializeViewMode()
    {
        // Gestalten und drucken: Neu, Öffnen, PDF oder Bild importieren, Speichern, Rückgängig/Wiederholen, Einfügen, Drehen, Duplizieren, Löschen,
        // Drucken – Trenner ordnet die Leiste selbst. Die Zwischenablage bleibt über Strg+X/C/V und das Kontextmenü, damit
        // „Drucken“ auch in längeren Sprachen in der Leiste steht statt unter „Weitere Befehle“
        _simpleCommands =
        [
            NewButton, OpenButton, PictureImportButton, SaveButton, UndoButton, RedoButton, InsertButton, RotateButton, DuplicateButton, DeleteButton, PrintButton,
        ];
        CommandPanel.Include = command => _simpleView != true || command is Border || _simpleCommands.Contains(command);
        _objectsCard = SideGrid.Children.OfType<Border>().First(b => Grid.GetRow(b) == 0);
        _variablesCard = SideGrid.Children.OfType<Border>().First(b => Grid.GetRow(b) == 2);
        _session.Edited += UpdateFullFeaturesBar;
        _session.Replaced += UpdateFullFeaturesBar;
        _session.Switched += UpdateFullFeaturesBar;
        SimpleView.Watch(this, _state, ApplyViewMode);
    }

    /// <summary>Stellt die Oberfläche des Designers auf die Ansicht um (das Etikett bleibt, wie es ist).</summary>
    private void ApplyViewMode(bool simple)
    {
        bool changed = _simpleView is { } before && before != simple;
        _simpleView = simple;
        CommandPanel.InvalidateMeasure();
        ViewButton.IsVisible = !simple;
        _toolbox.ApplyViewMode(simple);
        // Links nur die Objekte: Variablen und Datenbanken (und der Trenner dazwischen) fehlen
        Grid.SetRowSpan(_objectsCard, simple ? 5 : 1);
        _variablesCard.IsVisible = !simple;
        DatabasePanel.IsVisible = !simple;
        SideSplitter.IsVisible = !simple;
        AddLayerButton.IsVisible = !simple;
        // ZPL-Ansicht und Liste der Etikett-Prüfung gehören der vollständigen Ansicht; ihre gemerkten Einstellungen bleiben
        // (geprüft wird vor dem Druck weiterhin, Fehler stehen weiter rot am Objekt)
        _zpl.IsVisible = !simple && _state.Settings.ShowZplView;
        _check.IsVisible = !simple && _state.Settings.ShowLabelCheck;
        if (changed)
        {
            _panel.Rebuild();
            // Wieder sichtbar: Prüfung und ZPL auf den Stand des Etiketts bringen (verborgen rechnen sie nicht mit)
            if (_check.IsVisible) _check.RunNow(allRecords: false);
            if (_zpl.IsVisible) _zpl.Refresh();
        }
        UpdateFullFeaturesBar();
    }

    /// <summary>Hinweis „Dieses Etikett nutzt Funktionen der vollständigen Ansicht“ nur in der einfachen Ansicht.</summary>
    private void UpdateFullFeaturesBar() =>
        FullFeaturesBar.IsVisible = _simpleView == true && SimpleView.UsesFullFeatures(_session.Document);

    private void ShowFull_Click(object? sender, RoutedEventArgs e) => SimpleView.Switch(_state, ViewMode.Full);
}
