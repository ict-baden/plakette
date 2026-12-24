// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Plakette.Core.Catalog;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Zpl;
using Plakette.UI.Catalog;
using Plakette.UI.Designer;

namespace Plakette.UI.Pages;

// B11: Etiketteigenschaften, neues Etikett mit Assistent, Etikett-Prüfung (E9) und Live-ZPL-Ansicht (E14) im Designer
public partial class DesignerPage
{
    private CheckPanel _check = null!;
    private ZplView _zpl = null!;
    private ToggleButton _checkButton = null!, _zplButton = null!;
    private Button _propertiesButton = null!;

    /// <summary>Die Prüfung unter der Fläche (Tests).</summary>
    internal CheckPanel Check => _check;

    /// <summary>Die Live-ZPL-Ansicht (Tests).</summary>
    internal ZplView Zpl => _zpl;

    /// <summary>Das Menü am Knopf „Neues Etikett“ mit dem Assistenten (Tests).</summary>
    internal DropDownButton NewMenuButton { get; private set; } = null!;

    /// <summary>Der zuletzt geöffnete Dialog der Etiketteigenschaften (Tests).</summary>
    internal LabelPropertiesDialog? PropertiesDialog { get; private set; }

    /// <summary>Den Dialog zeigen (Tests: ohne Fenster beantworten); Standard: modal.</summary>
    internal Func<LabelPropertiesDialog, Task>? ShowPropertiesDialog { get; set; }

    private void InitializeCatalog()
    {
        _panel.ShowLabelProperties = ShowLabelProperties;
        _panel.Catalog = () => _state.Stocks;
        Canvas.EmptyDoubleClick += () => ShowLabelProperties(null);

        // Fläche: rechts daneben das ZPL, darunter die Prüfung
        var canvasBorder = BodyGrid.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 2);
        BodyGrid.Children.Remove(canvasBorder);
        Grid.SetColumn(canvasBorder, 0);
        var area = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetColumn(area, 2);
        area.Children.Add(canvasBorder);
        _zpl = new ZplView(WriteZpl, SelectFromZpl, () => SetZplVisible(false)) { IsVisible = _state.Settings.ShowZplView, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(_zpl, 1);
        area.Children.Add(_zpl);
        _check = new CheckPanel(RunCheck, SelectIssue, FixIssue, () => SetCheckVisible(false)) { IsVisible = _state.Settings.ShowLabelCheck, Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(_check, 1);
        Grid.SetColumnSpan(_check, 2);
        area.Children.Add(_check);
        BodyGrid.Children.Add(area);

        // Befehle: am Knopf „Neu“ das Menü mit dem Assistenten, vor „Drucken“ Eigenschaften, Prüfung und ZPL
        var newMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        newMenu.Items.Add(Entry(DesignerStrings.Designer_Command_New, () => Ui.Run(_state, () => _state.NewAsync(), Strings.App_Command_New), true, Primary("N")));
        newMenu.Items.Add(Entry(CatalogStrings.Catalog_Command_NewWizard, NewWithWizard, true, Primary("L")));
        NewMenuButton = new DropDownButton { Flyout = newMenu };
        NewMenuButton.Classes.Add("toolList");
        ToolTip.SetTip(NewMenuButton, CatalogStrings.Catalog_Command_NewMenu);
        AutomationProperties.SetName(NewMenuButton, CatalogStrings.Catalog_Command_NewMenu);
        CommandPanel.Children.Insert(CommandPanel.Children.IndexOf(NewButton) + 1, NewMenuButton);
        _propertiesButton = ToolButton("", CatalogStrings.Catalog_Command_Properties, CatalogStrings.Catalog_Command_PropertiesTip);
        _propertiesButton.Click += (_, _) => ShowLabelProperties(null);
        _checkButton = new ToggleButton { Content = CatalogStrings.Catalog_Command_Check, IsChecked = _check.IsVisible };
        _checkButton.Classes.Add("tool");
        ToolTip.SetTip(_checkButton, CatalogStrings.Catalog_Command_CheckTip);
        AutomationProperties.SetName(_checkButton, CatalogStrings.Catalog_Command_Check);
        _checkButton.Click += (_, _) => SetCheckVisible(_checkButton.IsChecked == true);
        _zplButton = new ToggleButton { Content = CatalogStrings.Catalog_Command_Zpl, IsChecked = _zpl.IsVisible };
        _zplButton.Classes.Add("tool");
        ToolTip.SetTip(_zplButton, CatalogStrings.Catalog_Command_ZplTip);
        AutomationProperties.SetName(_zplButton, CatalogStrings.Catalog_Command_Zpl);
        _zplButton.Click += (_, _) => SetZplVisible(_zplButton.IsChecked == true);
        int print = CommandPanel.Children.IndexOf(PrintButton);
        var separator = new Border();
        separator.Classes.Add("toolSeparator");
        CommandPanel.Children.Insert(print, separator);
        CommandPanel.Children.Insert(print, _zplButton);
        CommandPanel.Children.Insert(print, _checkButton);
        CommandPanel.Children.Insert(print, _propertiesButton);

        _session.Edited += RefreshCatalogViews;
        _session.Replaced += RefreshCatalogViews;
        _session.DataRefreshed += RefreshCatalogViews;
        _session.PageChanged += RefreshCatalogViews;
        _session.SelectionChanged += () => _zpl.Mark(MarkedIds());
        // Anzeigeeinheit des Etiketts geändert: Lineale und Statuszeile in der neuen Einheit
        _session.Edited += UpdateRulers;
        RefreshCatalogViews();
    }

    private static Button ToolButton(string glyph, string name, string tip)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 15 };
        icon.Classes.Add("icon");
        var button = new Button { Content = icon };
        button.Classes.Add("tool");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private void RefreshCatalogViews()
    {
        _check.Request();
        _zpl.Request();
    }

    /// <summary>Prüfung ein- bzw. ausblenden (gemerkt).</summary>
    internal void SetCheckVisible(bool visible)
    {
        _check.IsVisible = visible;
        _checkButton.IsChecked = visible;
        if (_state.Settings.ShowLabelCheck != visible) _state.UpdateSettings(s => s with { ShowLabelCheck = visible });
        if (visible) _check.RunNow(allRecords: false);
    }

    /// <summary>ZPL-Ansicht ein- bzw. ausblenden (gemerkt).</summary>
    internal void SetZplVisible(bool visible)
    {
        _zpl.IsVisible = visible;
        _zplButton.IsChecked = visible;
        if (_state.Settings.ShowZplView != visible) _state.UpdateSettings(s => s with { ShowZplView = visible });
        if (visible)
        {
            _zpl.Refresh();
            _zpl.Mark(MarkedIds());
        }
    }

    // ================= Etiketteigenschaften =================

    /// <summary>Öffnet die Etiketteigenschaften (UI-114, UI-569, UI-721, UI-764), optional auf einem Reiter.</summary>
    internal void ShowLabelProperties(string? page) => Ui.Run(_state, async () =>
    {
        CommitPendingInput();
        var dialog = new LabelPropertiesDialog(_session, _state.Stocks, ManageStocksAsync, page);
        PropertiesDialog = dialog;
        await (ShowPropertiesDialog ?? (d => d.ShowAsync(this)))(dialog);
        if (dialog.Applied)
        {
            _panel.Rebuild();
            UpdateRulers();
            UpdateSummary();
        }
    }, CatalogStrings.Catalog_Command_Properties);

    /// <summary>Katalog verwalten (UI-926); danach der neu geladene Katalog.</summary>
    internal async Task<StockCatalog?> ManageStocksAsync()
    {
        var manager = new StockManagerDialog(_state.Stocks, _session.CurrentLabel);
        await manager.ShowAsync(this);
        return manager.Changed ? _state.ReloadStockCatalog() : _state.Stocks;
    }

    /// <summary>Neues Etikett mit dem Assistenten (Strg+L).</summary>
    internal void NewWithWizard() => Ui.Run(_state, () => _state.NewWithWizardAsync(this), CatalogStrings.Catalog_Command_NewWizard);

    // ================= Prüfung =================

    private IReadOnlyList<LabelCheckIssue> RunCheck(bool allRecords)
    {
        var view = _session.View;
        var context = DataJob.PreviewContext(view, new DataJobOptions { LabelFilePath = _state.DocumentPath, GlobalVariablesPath = _state.Settings.GlobalVariablesPath });
        DatabaseJob? databases = _state.Databases.DesignerJob(view, _session.Clock);
        if (allRecords && DatabaseJob.HasDatabases(view))
        {
            var values = DatabaseJob.VariableValues(view, new Dictionary<string, string>(), new Dictionary<string, long>(), _session.Clock);
            if (_state.Databases.Data(view, values) is { } data) databases = DatabaseJob.Build(view, data, values, null);
            else _state.Report(NoticeKind.Info, CatalogStrings.Catalog_Check_Loading);
        }
        var options = new LabelCheckOptions
        {
            Catalog = _state.Stocks,
            Printers = _state.Settings.Printers,
            Clock = _session.Clock,
            Context = context with { Databases = databases },
            CheckRecords = allRecords,
        };
        try
        {
            return LabelCheck.Run(view, options);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InsufficientMemoryException)
        {
            return [new LabelCheckIssue(Core.Format.IssueSeverity.Error, "check.failed", ex.Message)];
        }
    }

    private void SelectIssue(LabelCheckIssue issue)
    {
        if (issue.ItemId is { } id && _session.Find(id) is not null) _session.Select([id]);
    }

    private bool FixIssue(LabelCheckIssue issue)
    {
        var label = _session.CurrentLabel;
        bool changed = _session.Edit(_ => LabelCheck.Apply(new LabelDocument { Labels = [label] }, issue),
            description: issue.FixText ?? CatalogStrings.Catalog_Check_Fix);
        if (changed) _panel.Rebuild();
        return changed;
    }

    // ================= ZPL =================

    private ZplPreview WriteZpl() => ZplWriter.WritePreview(_session.View, _session.Analysis.Data);

    private void SelectFromZpl(string? id)
    {
        if (id is null) _session.Select([]);
        else if (_session.Find(id) is not null) _session.Select([id]);
    }

    /// <summary>Die Kennungen der gewählten Objekte samt Kindern (eine Gruppe markiert die Zeilen ihrer Kinder).</summary>
    private IReadOnlyCollection<string> MarkedIds() =>
        _session.SelectedItems.SelectMany(ItemTree.SelfAndDescendants).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
}
