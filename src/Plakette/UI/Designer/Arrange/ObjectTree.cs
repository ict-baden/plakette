// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

/// <summary>Eine Zeile des Objektbaums: ein Objekt (Kennung) oder eine Ebene, mit allem, was die Zeile zeigt.</summary>
/// <param name="Tag">Kennung des Objekts bzw. die Ebene.</param>
/// <param name="Depth">Einrückung (0 = Ebene bzw. Objekt ohne Ebenen).</param>
/// <param name="Name">Anzeigename.</param>
/// <param name="Caption">Zweite Zeile (Art, „gesperrt“ bzw. Ebene · nur Entwurf · bedingt).</param>
/// <param name="Expander">Schlüssel zum Auf-/Zuklappen (Gruppe: Kennung, Ebene: „layer:“ + Kennung); null = keiner.</param>
/// <param name="Collapsed">Zugeklappt.</param>
/// <param name="Visible">Auge an.</param>
/// <param name="Printed">Drucker an (Objekt druckbar bzw. Ebene nicht „nur Entwurf“).</param>
/// <param name="Locked">Schloss zu.</param>
/// <param name="Color">Farbe der Ebene (ARGB); null = keine.</param>
/// <param name="Error">Fehler am Objekt (rotes Zeichen, Tooltip); null = keiner.</param>
/// <param name="Renaming">Die Zeile zeigt das Eingabefeld zum Umbenennen.</param>
internal sealed record TreeRow(object Tag, int Depth, string Name, string Caption, string? Expander, bool Collapsed,
    bool Visible, bool Printed, bool Locked, uint? Color, string? Error, bool Renaming)
{
    /// <summary>Eine Ebenenzeile?</summary>
    public bool IsLayer => Tag is Layer;
}

/// <summary>
/// Der Objektbaum links im Designer (B2): Ebene › Gruppe › Objekt, das oberste zuerst (Reihenfolge im Baum = Reihenfolge im
/// ZPL, umgekehrt gelesen). Je Zeile Auge (sichtbar), Drucker (druckbar bzw. „nur Entwurf“) und Schloss (gesperrt); Gruppen und
/// Ebenen lassen sich auf- und zuklappen. Auswahl in beide Richtungen, Doppelklick bearbeitet den Inhalt, Umbenennen (F2,
/// Kontextmenü), Ziehen ändert Reihenfolge,
/// Gruppe und Ebene. Ohne eigene Ebenen gibt es keine Ebenenzeilen (die Standardebene).
/// </summary>
/// <remarks>
/// UX-002: Die Liste zeigt Datenzeilen (<see cref="TreeRow"/>) mit einer Vorlage; nur die sichtbaren Zeilen werden als
/// Steuerelemente angelegt (virtualisiert). Bei einer Änderung werden die Zeilen neu berechnet und nur die geänderten
/// ersetzt; die Auswahl wird in einem Schritt gesetzt. So bleiben Öffnen, Strg+A, Rückgängig und Gruppieren auch bei
/// 2.000 Objekten schnell.
/// </remarks>
internal sealed class ObjectTree
{
    private readonly DesignerSession _session;
    private readonly ListBox _list;
    private readonly AvaloniaList<TreeRow> _rows = [];
    private readonly Dictionary<object, int> _index = [];
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private bool _syncing;
    private object? _renaming;
    private Action<bool>? _finishRename;
    private string _renameText = "";
    // Ziehen im Baum
    private object? _dragTag;
    private Point _dragStart;
    private bool _dragging;

    /// <summary>Baum für <paramref name="session"/> in der Liste <paramref name="list"/>.</summary>
    public ObjectTree(DesignerSession session, ListBox list)
    {
        _session = session;
        _list = list;
        _list.ItemTemplate = new FuncDataTemplate<TreeRow>((row, _) => row is null ? null : BuildRow(row), supportsRecycling: false);
        _list.ItemsSource = _rows;
        _list.SelectionChanged += (_, _) => OnListSelection();
        // Doppelklick bearbeitet den Inhalt (wie auf der Fläche), umbenennen mit F2 bzw. über das Kontextmenü
        _list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual v && (v.FindAncestorOfType<Button>() is not null || v.FindAncestorOfType<TextBox>() is not null)) return;
            if (_renaming is not null || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not TreeRow row) return;
            e.Handled = true;
            Activated?.Invoke(row.Tag);
        };
        _list.KeyDown += OnKeyDown;
        _list.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _list.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _list.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Die Liste (Tests).</summary>
    public ListBox List => _list;

    /// <summary>
    /// Doppelklick auf eine Zeile: Kennung des Objekts bzw. die Ebene. Die Seite bearbeitet den Inhalt (Objekt), betritt
    /// die Gruppe bzw. zeigt die Eigenschaften (Ebene).
    /// </summary>
    public event Action<object>? Activated;

    /// <summary>Eine Zeile wurde zum Ziehen genommen und auf eine andere fallen gelassen (Tests).</summary>
    public event Action? Dropped;

    /// <summary>Die Zeilen des Baums (Tests): Kennung des Objekts bzw. die Ebene, Tiefe der Einrückung.</summary>
    public IEnumerable<(object Tag, int Depth)> Rows => _rows.Select(r => (r.Tag, r.Depth));

    /// <summary>Die Datenzeile mit der Kennung bzw. Ebene; null, wenn es sie nicht gibt (Tests, Auswahl).</summary>
    public TreeRow? RowOf(object tag) => _index.TryGetValue(tag, out int i) ? _rows[i] : null;

    /// <summary>Das Steuerelement einer Zeile (rollt sie dazu in die Sicht); null, wenn es die Zeile nicht gibt (Tests).</summary>
    public ListBoxItem? ContainerOf(object tag)
    {
        if (!_index.TryGetValue(tag, out int i)) return null;
        if (_list.ContainerFromIndex(i) is not ListBoxItem container)
        {
            _list.ScrollIntoView(i);
            _list.UpdateLayout();
            container = (ListBoxItem)_list.ContainerFromIndex(i)!;
        }
        return container;
    }

    /// <summary>Das Raster einer Zeile (Erweitern, Text, Fehlerzeichen, Schalter) – Tests: Schalter anklicken.</summary>
    public Grid? RowGrid(object tag) => ContainerOf(tag)?.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Tag is TreeRow);

    private const double Indent = 14;

    // ================= Aufbau =================

    /// <summary>Zeilen neu berechnen und nur die geänderten in der Liste ersetzen (Objekte, Ebenen, Namen, Schalter, Fehler).</summary>
    public void Refresh() => Apply(ComputeRows());

    /// <summary>Alles neu (nach Neu, Öffnen, Rückgängig): ein laufendes Umbenennen endet ohne Übernahme.</summary>
    public void Rebuild()
    {
        _renaming = null;
        _finishRename = null;
        Apply(ComputeRows());
    }

    /// <summary>Fehlerzeichen und Tooltips (die Zeilen enthalten den Fehler; geänderte Zeilen werden ersetzt).</summary>
    public void UpdateErrors() => Refresh();

    private List<TreeRow> ComputeRows()
    {
        var rows = new List<TreeRow>();
        var analysis = _session.Analysis;
        var layers = _session.Layers;
        void AddItem(LabelItem? item, int depth)
        {
            if (item is null) return;
            var group = item as GroupItem;
            bool collapsed = group is not null && _collapsed.Contains(group.Id);
            rows.Add(new TreeRow(item.Id, depth, _session.DisplayName(item),
                DesignerSession.TypeLabel(item) + (item.Locked ? " · " + DesignerStrings.Designer_Locked : ""),
                group is not null ? group.Id : null, collapsed, item.Visible, item.Printable, item.Locked, null,
                analysis.For(item.Id)?.Error, Equals(_renaming, item.Id)));
            if (group is not null && !collapsed)
                for (int i = (group.Items?.Count ?? 0) - 1; i >= 0; i--) AddItem(group.Items![i], depth + 1);
        }
        if (layers.Count == 0)
        {
            // Oben in der Liste liegt, was oben auf dem Etikett liegt
            for (int i = _session.Items.Count - 1; i >= 0; i--) AddItem(_session.Items[i], 0);
            return rows;
        }
        // Je Ebene ihre Objekte (oberste Ebene zuerst); unbekannte Ebenen zählen zur untersten
        var byLayer = new Dictionary<Layer, List<LabelItem>>(ReferenceEqualityComparer.Instance);
        foreach (var layer in layers) byLayer[layer] = [];
        foreach (var item in _session.Items)
            if (item is not null && (_session.FindLayer(item.LayerId) ?? layers[0]) is { } layer && byLayer.TryGetValue(layer, out var list)) list.Add(item);
        for (int l = layers.Count - 1; l >= 0; l--)
        {
            var layer = layers[l];
            var details = new List<string> { ArrangeStrings.Arrange_Tree_Layer };
            if (layer.DesignOnly) details.Add(ArrangeStrings.Arrange_Layer_DesignOnly);
            if (layer.PrintCondition is not null) details.Add(ArrangeStrings.Arrange_Layer_Conditional);
            string key = "layer:" + layer.Id;
            bool collapsed = _collapsed.Contains(key);
            uint? color = Core.Model.LabelColor.TryParse(layer.Color, out var argb) ? argb : null;
            rows.Add(new TreeRow(layer, 0, _session.LayerName(layer), string.Join(" · ", details), key, collapsed,
                layer.VisibleInDesigner, !layer.DesignOnly, layer.Locked, color, null, ReferenceEquals(_renaming, layer)));
            if (collapsed) continue;
            var items = byLayer[layer];
            for (int i = items.Count - 1; i >= 0; i--) AddItem(items[i], 1);
        }
        return rows;
    }

    /// <summary>Übernimmt die neuen Zeilen: gleicher Anfang und gleiches Ende bleiben, nur der Teil dazwischen ändert sich.</summary>
    private void Apply(List<TreeRow> next)
    {
        _syncing = true;
        try
        {
            int prefix = 0, max = Math.Min(_rows.Count, next.Count);
            while (prefix < max && _rows[prefix].Equals(next[prefix])) prefix++;
            int suffix = 0;
            while (suffix < max - prefix && _rows[_rows.Count - 1 - suffix].Equals(next[next.Count - 1 - suffix])) suffix++;
            int oldMiddle = _rows.Count - prefix - suffix, newMiddle = next.Count - prefix - suffix;
            if (oldMiddle == 0 && newMiddle == 0) return;
            if (oldMiddle == newMiddle && oldMiddle <= 64)
            {
                // Gleich viele Zeilen: einzeln ersetzen (z. B. ein Schalter, ein Name, ein Fehler)
                for (int i = prefix; i < prefix + oldMiddle; i++)
                    if (!_rows[i].Equals(next[i])) _rows[i] = next[i];
            }
            else
            {
                if (oldMiddle > 0) _rows.RemoveRange(prefix, oldMiddle);
                if (newMiddle > 0) _rows.InsertRange(prefix, next.GetRange(prefix, newMiddle));
            }
            _index.Clear();
            for (int i = 0; i < _rows.Count; i++) _index.TryAdd(_rows[i].Tag, i);
        }
        finally { _syncing = false; }
        SyncSelection();
    }

    private Control BuildRow(TreeRow row)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        // DockPanel statt waagerechtem StackPanel: nur so kürzt ein langer Name in schmaler Spalte mit „…“
        var head = new DockPanel();
        if (row.Color is { } argb)
            head.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush(Color.FromUInt32(argb)) });
        head.Children.Add(new TextBlock { Text = row.Name, FontSize = 13, FontWeight = row.IsLayer ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
        text.Children.Add(head);
        var caption = new TextBlock { Text = row.Caption };
        caption.Classes.Add("listCaption");
        text.Children.Add(caption);
        var error = new TextBlock { Text = "\ue783", FontSize = 12, Margin = new Thickness(4, 0, 0, 0), IsVisible = row.Error is not null, VerticalAlignment = VerticalAlignment.Center };
        error.Classes.Add("icon");
        error.SetResource(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        var switches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (row.Tag is Layer layer)
        {
            switches.Children.Add(Switch(row.Visible ? DesignerIcons.Eye : DesignerIcons.EyeOff, row.Visible, ArrangeStrings.Arrange_Tree_LayerVisible,
                () => _session.SetLayerFlag(layer, ItemFlag.Visible, !layer.VisibleInDesigner)));
            switches.Children.Add(Switch(row.Printed ? DesignerIcons.Printer : DesignerIcons.NoPrinter, row.Printed, ArrangeStrings.Arrange_Tree_LayerPrinted,
                () => _session.SetLayerFlag(layer, ItemFlag.Printable, layer.DesignOnly)));
            switches.Children.Add(Switch(row.Locked ? DesignerIcons.Lock : DesignerIcons.Unlock, !row.Locked, ArrangeStrings.Arrange_Tree_LayerLocked,
                () => _session.SetLayerFlag(layer, ItemFlag.Locked, !layer.Locked)));
        }
        else if (row.Tag is string id)
        {
            // Das Objekt beim Klick suchen: nach Rückgängig sind es neue Objekte mit derselben Kennung
            bool Toggle(ItemFlag flag) => _session.Find(id)?.Item is { } item && _session.SetItemFlag(item, flag, flag switch
            {
                ItemFlag.Visible => !item.Visible,
                ItemFlag.Printable => !item.Printable,
                _ => !item.Locked,
            });
            switches.Children.Add(Switch(row.Visible ? DesignerIcons.Eye : DesignerIcons.EyeOff, row.Visible, ArrangeStrings.Arrange_Tree_Visible, () => Toggle(ItemFlag.Visible)));
            switches.Children.Add(Switch(row.Printed ? DesignerIcons.Printer : DesignerIcons.NoPrinter, row.Printed, ArrangeStrings.Arrange_Tree_Printable, () => Toggle(ItemFlag.Printable)));
            switches.Children.Add(Switch(row.Locked ? DesignerIcons.Lock : DesignerIcons.Unlock, !row.Locked, ArrangeStrings.Arrange_Tree_Locked, () => Toggle(ItemFlag.Locked)));
        }
        Control expander = row.Expander is { } key ? Expander(key, row.Collapsed) : new Border { Width = 14 };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(row.Depth * Indent + 4, 3, 4, 3), Tag = row };
        grid.Children.Add(expander);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(error, 2);
        grid.Children.Add(error);
        Grid.SetColumn(switches, 3);
        grid.Children.Add(switches);
        ToolTip.SetTip(grid, row.Error);
        // Zugänglicher Name der Zeile (Bildschirmleser): der Anzeigename, auch nach dem Ersetzen der Zeile
        grid.AttachedToVisualTree += (_, _) =>
        {
            if (grid.FindAncestorOfType<ListBoxItem>() is { } container) Avalonia.Automation.AutomationProperties.SetName(container, row.Name);
        };
        if (row.Renaming) AddRenameBox(grid, text);
        return grid;
    }

    /// <summary>Schalter (Auge, Drucker, Schloss) als kleiner Knopf; blass, wenn aus.</summary>
    private static Button Switch(string icon, bool on, string tip, Func<bool> toggle)
    {
        var button = new Button { Content = DesignerIcons.Create(icon, 12), Padding = new Thickness(3), MinWidth = 0, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Opacity = on ? 1 : 0.45, Focusable = false };
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, e) =>
        {
            toggle();
            e.Handled = true;
        };
        return button;
    }

    private Control Expander(string key, bool collapsed)
    {
        var button = new Button { Content = DesignerIcons.Create(collapsed ? DesignerIcons.Collapsed : DesignerIcons.Expanded, 10), Padding = new Thickness(2),
            MinWidth = 0, Width = 14, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(button, collapsed ? ArrangeStrings.Arrange_Tree_Expand : ArrangeStrings.Arrange_Tree_Collapse);
        button.Click += (_, e) =>
        {
            Toggle(key);
            e.Handled = true;
        };
        return button;
    }

    /// <summary>Klappt eine Gruppe (Kennung) bzw. Ebene („layer:“ + Kennung) auf oder zu.</summary>
    public void Toggle(string key)
    {
        if (!_collapsed.Remove(key)) _collapsed.Add(key);
        Refresh();
    }

    // ================= Auswahl =================

    /// <summary>Auswahl der Fläche in der Liste zeigen (in einem Schritt, auch bei sehr vielen Zeilen).</summary>
    public void SyncSelection()
    {
        _syncing = true;
        try
        {
            var selection = _list.Selection;
            var wanted = new List<int>();
            foreach (var id in _session.Selection)
                if (_index.TryGetValue(id, out int i)) wanted.Add(i);
            if (_session.SelectedLayer is { } layer && _index.TryGetValue(layer, out int li)) wanted.Add(li);
            wanted.Sort();
            if (wanted.SequenceEqual(selection.SelectedIndexes.Order())) return;
            selection.BeginBatchUpdate();
            try
            {
                selection.Clear();
                foreach (int i in wanted) selection.Select(i);
            }
            finally { selection.EndBatchUpdate(); }
        }
        finally { _syncing = false; }
    }

    private void OnListSelection()
    {
        if (_syncing) return;
        var rows = _list.Selection.SelectedItems.OfType<TreeRow>().ToList();
        var ids = rows.Select(r => r.Tag as string).OfType<string>().ToList();
        if (ids.Count == 0 && rows.Select(r => r.Tag).OfType<Layer>().FirstOrDefault() is { } layer) _session.SelectLayer(layer);
        else _session.Select(ids);
    }

    // ================= Tastatur, Umbenennen =================

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_renaming is not null) return;
        switch (e.Key)
        {
            case Key.F2: StartRename(); break;
            case Key.Delete when _session.SelectedLayer is { } layer && _session.Selection.Count == 0: _session.DeleteLayer(layer); break;
            case Key.Delete: _session.DeleteSelection(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Das Eingabefeld des Umbenennens, sonst null (Tests).</summary>
    public TextBox? RenameBox => _renaming is null ? null
        : _list.GetRealizedContainers().SelectMany(c => c.GetVisualDescendants()).OfType<TextBox>().FirstOrDefault(b => b.Tag is ObjectTree);

    /// <summary>Übernimmt ein laufendes Umbenennen (vor Tastenkürzeln, Schließen); false, wenn keins lief.</summary>
    public bool CommitRename(TextBox box)
    {
        if (_finishRename is not { } finish || !ReferenceEquals(box, RenameBox)) return false;
        finish(true);
        return true;
    }

    /// <summary>
    /// Umbenennen in der Liste (Objekt oder Ebene): der Name wird zum Eingabefeld (Eingabe übernimmt, Esc bricht ab).
    /// </summary>
    public void StartRename()
    {
        object tag;
        string current;
        Action<string> apply;
        if (_session.SingleItem is { } item)
        {
            tag = item.Id;
            current = _session.DisplayName(item);
            apply = name => { if (name != _session.DisplayName(item)) _session.Rename(item, name); };
        }
        else if (_session.SelectedLayer is { } layer && _session.Selection.Count == 0)
        {
            tag = layer;
            current = _session.LayerName(layer);
            apply = name => { if (name != _session.LayerName(layer)) _session.RenameLayer(layer, name); };
        }
        else return;
        if (!_index.ContainsKey(tag)) return;
        _renaming = tag;
        _renameText = current;
        bool done = false;
        _finishRename = commit =>
        {
            if (done) return;
            done = true;
            var name = RenameBox?.Text ?? _renameText;
            _renaming = null;
            _finishRename = null;
            if (commit) apply(name);
            _session.EndMerge();
            // Liste neu (auch ohne Änderung: das Eingabefeld verschwindet)
            Refresh();
        };
        Refresh();
        ContainerOf(tag);
    }

    /// <summary>Das Eingabefeld statt des Namens in der Zeile, die gerade umbenannt wird.</summary>
    private void AddRenameBox(Grid grid, Control text)
    {
        var box = new TextBox { Text = _renameText, FontSize = 13, MinHeight = 28, Padding = new Thickness(6, 3), Tag = this };
        Avalonia.Automation.AutomationProperties.SetName(box, DesignerStrings.Designer_Command_Rename);
        text.IsVisible = false;
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        box.TextChanged += (_, _) => _renameText = box.Text ?? "";
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                _finishRename?.Invoke(e.Key == Key.Enter);
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => _finishRename?.Invoke(true);
        box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
    }

    // ================= Ziehen =================

    private static object? TagAt(object? source) =>
        ((source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as TreeRow)?.Tag;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_renaming is not null || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<Button>() is not null) return;
        _dragTag = TagAt(e.Source);
        _dragStart = e.GetPosition(_list);
        _dragging = false;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTag is null) return;
        var point = e.GetPosition(_list);
        if (!_dragging && (Math.Abs(point.Y - _dragStart.Y) > 6 || Math.Abs(point.X - _dragStart.X) > 6)) _dragging = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var tag = _dragTag;
        bool dragging = _dragging;
        _dragTag = null;
        _dragging = false;
        if (!dragging || tag is null) return;
        var target = _list.InputHitTest(e.GetPosition(_list)) is Visual hit ? TagAt(hit) : null;
        if (target is null || Equals(target, tag)) return;
        if (Drop(tag, target)) e.Handled = true;
    }

    /// <summary>
    /// Lässt eine gezogene Zeile auf eine andere fallen: ein Objekt auf ein Objekt → davor (darüber, im selben Behälter),
    /// auf eine Gruppe → oben in die Gruppe, auf eine Ebene → oben auf die Ebene; eine Ebene auf eine Ebene → an deren Stelle.
    /// </summary>
    public bool Drop(object source, object target)
    {
        bool done = false;
        if (source is Layer layer && target is Layer onto)
        {
            int from = _session.Layers.IndexOf(layer), to = _session.Layers.IndexOf(onto);
            while (from >= 0 && from != to && _session.MoveLayer(layer, up: to > from)) from += to > from ? 1 : -1;
            done = true;
        }
        else if (source is string id && _session.Find(id)?.Item is { } item)
        {
            switch (target)
            {
                case Layer targetLayer:
                    done = _session.MoveItem(item, null, targetLayer, _session.Items.Count);
                    break;
                case string targetId when _session.Find(targetId) is { } place:
                    if (place.Item is GroupItem group && !ReferenceEquals(group, item))
                        done = _session.MoveItem(item, group, null, group.Items.Count);
                    else
                        done = _session.MoveItem(item, place.Parent, place.Parent is null ? _session.LayerOf(place.Item) : null, place.Index + 1);
                    break;
            }
        }
        if (done) Dropped?.Invoke();
        return done;
    }
}
