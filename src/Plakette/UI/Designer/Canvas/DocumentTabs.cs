// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

/// <summary>
/// Reiter für mehrere offene Dateien (B3, IC-337/IC-388) über der Befehlsleiste: Name mit „*“ bei ungespeicherten
/// Änderungen, Schließen mit × oder mittlerer Maustaste, „+“ für einen neuen Reiter.
/// </summary>
internal sealed class DocumentTabs : DockPanel
{
    private readonly AppState _state;
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 2 };

    /// <summary>Reiter für den Zustand; <paramref name="run"/> führt eine Aufgabe mit Fehlermeldung aus (Schließen fragt nach).</summary>
    public DocumentTabs(AppState state, Action<Func<Task>, string> run)
    {
        _state = state;
        Run = run;
        Margin = new Thickness(0, 0, 0, 6);
        var add = new Button { Content = DesignerIcons.Create("M8,3 V13 M3,8 H13", 12), Padding = new Thickness(6, 4), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(add, CanvasStrings.Canvas_Tabs_New);
        Avalonia.Automation.AutomationProperties.SetName(add, CanvasStrings.Canvas_Tabs_New);
        add.Click += (_, _) => _state.NewTab();
        var open = new Button { Content = new TextBlock { Text = "", Classes = { "icon" }, FontSize = 12 }, Padding = new Thickness(6, 4), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(open, CanvasStrings.Canvas_Tabs_OpenInTab);
        Avalonia.Automation.AutomationProperties.SetName(open, CanvasStrings.Canvas_Tabs_OpenInTab);
        open.Click += (_, _) => Run(() => _state.OpenInNewTabAsync(), Strings.App_Command_Open);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(add);
        buttons.Children.Add(open);
        SetDock(buttons, Dock.Right);
        Children.Add(buttons);
        Children.Add(new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Rebuild();
    }

    private Action<Func<Task>, string> Run { get; }

    /// <summary>Die Reiter (Tests).</summary>
    public IReadOnlyList<Border> TabControls => _strip.Children.OfType<Border>().ToList();

    /// <summary>Neu aufbauen (Reiter geöffnet, geschlossen, gewechselt, Name oder „ungespeichert“ geändert).</summary>
    public void Rebuild()
    {
        _strip.Children.Clear();
        foreach (var tab in _state.Tabs) _strip.Children.Add(Tab(tab));
    }

    private Border Tab(DocumentTab tab)
    {
        bool active = ReferenceEquals(tab, _state.ActiveTab);
        string name = _state.TabName(tab) + (_state.TabUnsaved(tab) ? " *" : "");
        var text = new TextBlock { Text = name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis };
        if (active) text.FontWeight = FontWeight.SemiBold;
        var close = new Button { Content = new TextBlock { Text = "", Classes = { "icon" }, FontSize = 9 }, Padding = new Thickness(4), MinWidth = 0,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(4, 0, 0, 0) };
        string closeTip = string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Tabs_Close, _state.TabName(tab));
        ToolTip.SetTip(close, closeTip);
        Avalonia.Automation.AutomationProperties.SetName(close, closeTip);
        close.Click += (_, e) =>
        {
            Run(() => _state.CloseTabAsync(tab), Strings.App_Command_Close);
            e.Handled = true;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(close);
        var border = new Border
        {
            Child = row, Padding = new Thickness(10, 4, 4, 4), CornerRadius = new CornerRadius(6, 6, 0, 0), Tag = tab,
            BorderThickness = new Thickness(0, 0, 0, active ? 2 : 0), Cursor = new Cursor(StandardCursorType.Hand),
        };
        // Ein Hintergrund (auch durchsichtig) macht den ganzen Reiter anklickbar
        border.Background = Brushes.Transparent;
        if (active)
        {
            border.SetResource(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            border.SetResource(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        }
        Avalonia.Automation.AutomationProperties.SetName(border, name);
        ToolTip.SetTip(border, (ReferenceEquals(tab, _state.ActiveTab) ? _state.DocumentPath : tab.Path) is { } path ? _state.DisplayPath(path) : _state.TabName(tab));
        border.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(border).Properties;
            // Mittlere Maustaste schließt (UI-631)
            if (point.IsMiddleButtonPressed) Run(() => _state.CloseTabAsync(tab), Strings.App_Command_Close);
            else if (point.IsLeftButtonPressed) _state.SwitchTab(tab);
            e.Handled = true;
        };
        var menu = new ContextMenu();
        var closeItem = new MenuItem { Header = CanvasStrings.Canvas_Tabs_CloseShort, InputGesture = new KeyGesture(Key.F4, Shortcuts.Primary) };
        closeItem.Click += (_, _) => Run(() => _state.CloseTabAsync(tab), Strings.App_Command_Close);
        var newItem = new MenuItem { Header = CanvasStrings.Canvas_Tabs_New };
        newItem.Click += (_, _) => _state.NewTab();
        // Neu laden (UI-076): nur mit Datei
        var reload = new MenuItem { Header = CanvasStrings.Canvas_Tabs_Reload, IsEnabled = (active ? _state.DocumentPath : tab.Path) is not null };
        reload.Click += (_, _) => Run(async () =>
        {
            _state.SwitchTab(tab);
            await _state.ReloadAsync();
        }, CanvasStrings.Canvas_Tabs_Reload);
        menu.Items.Add(newItem);
        menu.Items.Add(reload);
        menu.Items.Add(closeItem);
        border.ContextMenu = menu;
        return border;
    }
}

/// <summary>
/// Unter der Fläche: Etiketten der Datei und ihre Seiten (Vorder-/Rückseite, Kopf, Rumpf, Fuß) zum Umschalten (UI-006,
/// B3) und „+“ zum Anlegen einer weiteren Seite bzw. eines weiteren Etiketts.
/// </summary>
internal sealed class PageTabs : StackPanel
{
    private readonly DesignerSession _session;

    /// <summary>Seitenleiste für die Sitzung.</summary>
    public PageTabs(DesignerSession session)
    {
        _session = session;
        Orientation = Orientation.Horizontal;
        Spacing = 2;
        Rebuild();
    }

    /// <summary>Neu aufbauen (andere Seite, neue Seite, anderes Etikett).</summary>
    public void Rebuild()
    {
        Children.Clear();
        var labels = _session.Document.Labels ?? [];
        if (labels.Count > 1)
        {
            var box = new ComboBox { FontSize = 12, MinWidth = 90, Margin = new Thickness(0, 0, 6, 0) };
            for (int i = 0; i < labels.Count; i++) box.Items.Add(new ComboBoxItem { Content = LabelName(labels[i], i) });
            box.SelectedIndex = _session.LabelIndex;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex >= 0 && box.SelectedIndex != _session.LabelIndex) _session.SelectPage(box.SelectedIndex, null);
            };
            Avalonia.Automation.AutomationProperties.SetName(box, CanvasStrings.Canvas_Pages_Label);
            Children.Add(box);
        }
        var label = _session.CurrentLabel;
        var pages = (label.Pages ?? []).Where(p => p is not null).OrderBy(p => p.Side).ThenBy(p => p.Role switch { PageRole.Header => 0, PageRole.Body => 1, _ => 2 }).ToList();
        if (pages.Count > 1 || labels.Count > 1)
        {
            foreach (var page in pages)
            {
                bool active = ReferenceEquals(page, _session.CurrentPage);
                var button = new ToggleButton { Content = PageName(page), IsChecked = active, FontSize = 12, Padding = new Thickness(8, 2) };
                Avalonia.Automation.AutomationProperties.SetName(button, PageName(page));
                button.Click += (_, _) => _session.SelectPage(_session.LabelIndex, page);
                Children.Add(button);
            }
        }
        var add = new DropDownButton { Content = "+", FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(add, CanvasStrings.Canvas_Pages_Add);
        Avalonia.Automation.AutomationProperties.SetName(add, CanvasStrings.Canvas_Pages_Add);
        var menu = new MenuFlyout();
        foreach (var (role, side) in new[] { (PageRole.Body, PageSide.Back), (PageRole.Header, PageSide.Front), (PageRole.Footer, PageSide.Front),
            (PageRole.Header, PageSide.Back), (PageRole.Footer, PageSide.Back) })
        {
            var entry = new MenuItem { Header = PageName(new LabelPage { Role = role, Side = side }), IsEnabled = label.FindPage(role, side) is null };
            entry.Click += (_, _) => _session.AddPage(role, side);
            menu.Items.Add(entry);
        }
        menu.Items.Add(new Separator());
        var addLabel = new MenuItem { Header = CanvasStrings.Canvas_Pages_AddLabel };
        addLabel.Click += (_, _) => _session.AddLabel();
        menu.Items.Add(addLabel);
        if (!_session.IsMainPage || _session.LabelIndex > 0)
        {
            var remove = new MenuItem { Header = _session.CurrentPage == label.MainPage ? CanvasStrings.Canvas_Pages_RemoveLabel : CanvasStrings.Canvas_Pages_Remove };
            remove.Click += (_, _) =>
            {
                if (ReferenceEquals(_session.CurrentPage, label.MainPage)) _session.RemoveLabel(_session.LabelIndex);
                else _session.RemovePage(_session.CurrentPage);
            };
            menu.Items.Add(remove);
        }
        add.Flyout = menu;
        Children.Add(add);
    }

    /// <summary>Anzeigename einer Seite: ihr Name, sonst Rolle und Seite („Rumpf · Rückseite“).</summary>
    public static string PageName(LabelPage page)
    {
        if (!string.IsNullOrWhiteSpace(page.Name)) return page.Name;
        string role = page.Role switch
        {
            PageRole.Header => CanvasStrings.Canvas_Pages_Header,
            PageRole.Footer => CanvasStrings.Canvas_Pages_Footer,
            _ => CanvasStrings.Canvas_Pages_Body,
        };
        string side = page.Side == PageSide.Back ? CanvasStrings.Canvas_Pages_Back : CanvasStrings.Canvas_Pages_Front;
        return string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Pages_Name, role, side);
    }

    private static string LabelName(LabelDefinition label, int index) =>
        !string.IsNullOrWhiteSpace(label.Name) ? label.Name : string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_Pages_LabelName, index + 1);
}
