// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Plakette.Core.Catalog;
using Plakette.Core.Format;
using Plakette.Core.Resources;

namespace Plakette.UI.Catalog;

/// <summary>
/// Liste der Etikett-Prüfung (E9, UI-922/UI-923, IC-440): je Befund Symbol (Fehler/Warnung), Meldung und „Beheben“, wo
/// es geht; ein Klick auf die Zeile wählt das Objekt. Dazu „Alle beheben“ und „Datensätze prüfen“. Dieselbe Liste
/// zeigt der Dialog vor dem Druck.
/// </summary>
internal sealed class CheckList : StackPanel
{
    private readonly Action<LabelCheckIssue>? _select;
    private readonly Func<LabelCheckIssue, bool> _fix;

    /// <summary>Mit Wahl des Objekts und Behebung (false = nichts geändert).</summary>
    public CheckList(Action<LabelCheckIssue>? select, Func<LabelCheckIssue, bool> fix)
    {
        _select = select;
        _fix = fix;
        Spacing = 2;
    }

    /// <summary>Die gezeigten Befunde.</summary>
    public IReadOnlyList<LabelCheckIssue> Issues { get; private set; } = [];

    /// <summary>Eine Behebung wurde angewendet.</summary>
    public event Action? Fixed;

    /// <summary>Höchstens so viele Zeilen (UX-002: bei sehr vielen Befunden kostete jede Prüfung sonst Sekunden).</summary>
    internal const int MaxRows = 100;

    /// <summary>Zeigt die Befunde (gleiche Befunde wie zuletzt: nichts zu tun); mehr als <see cref="MaxRows"/> mit einer Zeile „… weitere“.</summary>
    public void Show(IReadOnlyList<LabelCheckIssue> issues)
    {
        bool same = Children.Count > 0 && issues.Count == Issues.Count && issues.Zip(Issues).All(p => SameRow(p.First, p.Second));
        Issues = issues;
        if (same) return;
        Children.Clear();
        if (issues.Count == 0)
        {
            Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Check_None, "caption"));
            return;
        }
        foreach (var issue in issues.Take(MaxRows)) Children.Add(Row(issue));
        if (issues.Count > MaxRows)
            Children.Add(CatalogUi.Text(string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Check_More, issues.Count - MaxRows), "caption"));
    }

    private static bool SameRow(LabelCheckIssue a, LabelCheckIssue b) =>
        a.Severity == b.Severity && a.CanFix == b.CanFix && string.Equals(a.Message, b.Message, StringComparison.Ordinal)
        && string.Equals(a.ItemId, b.ItemId, StringComparison.Ordinal) && string.Equals(a.FixText, b.FixText, StringComparison.Ordinal);

    /// <summary>Behebt einen Befund (Knopf „Beheben“; Tests).</summary>
    public bool Fix(LabelCheckIssue issue)
    {
        if (!issue.CanFix || !_fix(issue)) return false;
        Fixed?.Invoke();
        return true;
    }

    private Control Row(LabelCheckIssue issue)
    {
        bool error = issue.Severity == IssueSeverity.Error;
        var icon = new TextBlock { Text = error ? "" : "", FontSize = 13, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.Classes.Add("icon");
        icon.SetResource(TextBlock.ForegroundProperty, error ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush");
        var text = new TextBlock { Text = issue.Message, TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(6, 3) };
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (issue.CanFix)
        {
            var fix = new Button { Content = CatalogStrings.Catalog_Check_Fix, Padding = new Thickness(8, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(fix, issue.FixText);
            AutomationProperties.SetName(fix, issue.FixText ?? CatalogStrings.Catalog_Check_Fix);
            fix.Click += (_, e) =>
            {
                e.Handled = true;
                Fix(issue);
            };
            Grid.SetColumn(fix, 2);
            grid.Children.Add(fix);
        }
        var row = new Border { Child = grid, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
        AutomationProperties.SetName(row, issue.Message);
        if (_select is not null && issue.ItemId is not null)
        {
            row.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            row.PointerPressed += (_, _) => _select(issue);
        }
        return row;
    }

    /// <summary>Kurzer Stand: „2 Fehler, 3 Warnungen“ bzw. „Keine Befunde“.</summary>
    public static string Summary(IReadOnlyList<LabelCheckIssue> issues)
    {
        int errors = issues.Count(i => i.Severity == IssueSeverity.Error), warnings = issues.Count - errors;
        return issues.Count == 0 ? CatalogStrings.Catalog_Check_None
            : string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Check_Summary, errors, warnings);
    }
}

/// <summary>Die Prüfung unter der Arbeitsfläche: Kopfzeile mit Stand und Knöpfen, darunter die Liste (aufklappbar).</summary>
internal sealed class CheckPanel : Border
{
    private readonly Func<bool, IReadOnlyList<LabelCheckIssue>> _run;
    private readonly TextBlock _summary = CatalogUi.Text("", "bodyStrong", wrap: false);
    private readonly Button _fixAll;
    private readonly ScrollViewer _scroller;
    private readonly Button _records, _hide, _toggle;
    private readonly TextBlock _toggleIcon = new() { FontSize = 11 };
    private bool _pending, _collapsed;

    /// <summary>Mit der Prüfung (Argument: alle Datensätze), Wahl des Objekts und Behebung.</summary>
    public CheckPanel(Func<bool, IReadOnlyList<LabelCheckIssue>> run, Action<LabelCheckIssue> select, Func<LabelCheckIssue, bool> fix, Action close)
    {
        _run = run;
        List = new CheckList(select, fix);
        List.Fixed += Request;
        _fixAll = CatalogUi.Button(CatalogStrings.Catalog_Check_FixAll);
        _fixAll.Click += (_, _) => FixAll();
        _records = CatalogUi.Button(CatalogStrings.Catalog_Check_Records);
        _records.Click += (_, _) => RunNow(allRecords: true);
        _hide = CatalogUi.Button(CatalogStrings.Catalog_Check_Hide);
        _hide.Click += (_, _) => close();
        // UX-005: Überschrift zuerst, die Knöpfe brechen bei schmaler Fläche um – die Überschrift verschwindet nie
        var header = new WrapPanel { Margin = new Thickness(8, 4), Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4 };
        _toggleIcon.Classes.Add("icon");
        _toggle = new Button { Content = _toggleIcon, Padding = new Thickness(6, 4), VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Tag = "findings" };
        _toggle.Click += (_, _) => ShowList(!_scroller!.IsVisible);
        header.Children.Add(_toggle);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.Margin = new Thickness(0, 0, 6, 0);
        header.Children.Add(_summary);
        header.Children.Add(_fixAll);
        header.Children.Add(_records);
        header.Children.Add(_hide);
        _scroller = new ScrollViewer { Content = List, MaxHeight = 120, Padding = new Thickness(4, 0, 12, 4) };
        var stack = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        stack.Children.Add(header);
        stack.Children.Add(_scroller);
        Child = stack;
        BorderThickness = new Thickness(0, 1, 0, 0);
        this.SetResource(BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        this.SetResource(BackgroundProperty, "ApplicationBackgroundBrush");
        AutomationProperties.SetName(this, CatalogStrings.Catalog_Check_Title);
    }

    /// <summary>
    /// Nur eine Zeile mit dem Stand, die Befunde auf Knopfdruck: für niedrige Fenster, in denen die Liste der Arbeitsfläche den Platz
    /// nähme. Was der Benutzer dort aufklappt, bleibt offen, bis wieder genug Platz ist.
    /// </summary>
    public bool Collapsed
    {
        get => _collapsed;
        set
        {
            if (_collapsed == value) return;
            _collapsed = _toggle.IsVisible = value;
            ShowList(!value);
        }
    }

    private void ShowList(bool show)
    {
        _scroller.IsVisible = _fixAll.IsVisible = _records.IsVisible = _hide.IsVisible = show;
        _toggleIcon.Text = show ? "\ue70d" : "\ue70e";
        var name = show ? CatalogStrings.Catalog_Check_HideList : CatalogStrings.Catalog_Check_ShowList;
        ToolTip.SetTip(_toggle, name);
        AutomationProperties.SetName(_toggle, name);
    }

    /// <summary>Die Liste (Tests).</summary>
    public CheckList List { get; }

    /// <summary>Der Stand in der Kopfzeile.</summary>
    public string SummaryText => _summary.Text ?? "";

    /// <summary>Prüft nach der laufenden Eingabe neu (gebündelt).</summary>
    public void Request()
    {
        if (_pending || !IsVisible) return;
        _pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_pending) return;
            RunNow(allRecords: false);
        }, DispatcherPriority.Background);
    }

    /// <summary>Prüft jetzt (mit <paramref name="allRecords"/> alle Datensätze der Datenbanken).</summary>
    public void RunNow(bool allRecords)
    {
        _pending = false;
        var issues = _run(allRecords);
        List.Show(issues);
        _summary.Text = string.Format(CultureInfo.CurrentCulture, CatalogStrings.Catalog_Check_Header, CheckList.Summary(issues));
        _fixAll.IsEnabled = issues.Any(i => i.CanFix);
    }

    /// <summary>Alle behebbaren Befunde beheben (je einer nach dem anderen, neu geprüft).</summary>
    public int FixAll()
    {
        int fixedCount = 0;
        var tried = new HashSet<(string, string?)>();
        for (int round = 0; round < 100; round++)
        {
            // Jede Behebung ändert das Etikett: danach neu prüfen; einen Befund nur einmal versuchen
            var next = _run(false).FirstOrDefault(i => i.CanFix && !tried.Contains((i.Code, i.ItemId)));
            if (next is null) break;
            tried.Add((next.Code, next.ItemId));
            if (List.Fix(next)) fixedCount++;
        }
        RunNow(allRecords: false);
        return fixedCount;
    }
}
