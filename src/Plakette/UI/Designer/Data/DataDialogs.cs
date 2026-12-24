// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Data;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

/// <summary>Dialoge der Datenquellen (B8): ein Fenster mit Inhalt, OK und Abbrechen im Stil der übrigen Dialoge.</summary>
internal static class DataDialogs
{
    /// <summary>Der zuletzt geöffnete Dialog (Tests ohne Bildschirm).</summary>
    internal static Window? Current { get; private set; }

    /// <summary>Zeigt <paramref name="content"/> mit OK/Abbrechen; true = OK.</summary>
    public static async Task<bool> ShowAsync(Visual owner, string title, Control content, double width = 520)
    {
        var dialog = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.SetResource(TemplatedControl.BackgroundProperty, "ApplicationBackgroundBrush");
        dialog.SetResource(TemplatedControl.FontFamilyProperty, "UiFont");
        dialog.SetResource(TemplatedControl.ForegroundProperty, "TextFillColorPrimaryBrush");
        bool ok = false;
        var accept = new Button { Content = DataStrings.Data_Ui_Ok, MinWidth = 96, IsDefault = true };
        accept.Classes.Add("accent");
        var cancel = new Button { Content = DataStrings.Data_Ui_Cancel, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        accept.Click += (_, _) =>
        {
            ok = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { accept, cancel } };
        dialog.Content = new StackPanel { Margin = new Thickness(24, 20, 24, 20), Children = { content, buttons } };
        Current = dialog;
        try
        {
            if (TopLevel.GetTopLevel(owner) is Window window && window.IsVisible)
            {
                await dialog.ShowDialog(window);
                return ok;
            }
            var done = new TaskCompletionSource<bool>();
            dialog.Closed += (_, _) => done.TrySetResult(ok);
            dialog.Show();
            return await done.Task;
        }
        finally
        {
            Current = null;
        }
    }
}

/// <summary>
/// Formeleditor (E10, DA-335/336, UI-919): Ausdruck mehrzeilig, Datenquelle einfügen, Funktion einfügen (Liste mit
/// Syntax, deutsche und englische Namen), Prüfen ohne Ausführung (Syntax, unbekannte Namen und Funktionen).
/// </summary>
internal static class FormulaEditor
{
    /// <summary>Zeigt den Editor; der neue Ausdruck oder null bei Abbruch.</summary>
    public static async Task<string?> ShowAsync(Visual owner, string expression, IReadOnlyCollection<string> names)
    {
        var box = new TextBox { Text = expression, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, FontFamily = new FontFamily("Consolas, Menlo, monospace") };
        Avalonia.Automation.AutomationProperties.SetName(box, DataStrings.Data_Ui_Expression);
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        void Insert(string text)
        {
            var current = box.Text ?? "";
            int at = Math.Clamp(box.CaretIndex, 0, current.Length);
            box.Text = current[..at] + text + current[at..];
            box.CaretIndex = at + text.Length;
        }
        var sources = new MenuFlyout();
        foreach (var name in names)
        {
            var item = new MenuItem { Header = "[" + name + "]" };
            item.Click += (_, _) => Insert("[" + name + "]");
            sources.Items.Add(item);
        }
        var functions = new MenuFlyout();
        foreach (var group in FormulaEngine.Functions.GroupBy(f => f.Category))
        {
            var menu = new MenuItem { Header = Category(group.Key) };
            foreach (var function in group)
            {
                var item = new MenuItem { Header = function.GermanName + " / " + function.Syntax };
                item.Click += (_, _) => Insert((CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? function.GermanName : function.Name) + "(");
                menu.Items.Add(item);
            }
            functions.Items.Add(menu);
        }
        var check = new Button { Content = DataStrings.Data_Ui_Check, Margin = new Thickness(0, 8, 8, 0) };
        check.Click += (_, _) =>
        {
            var outcome = FormulaEngine.Instance.Check(box.Text ?? "", names);
            result.Text = outcome.Error ?? DataStrings.Data_Ui_CheckOk;
            result.SetResource(TextBlock.ForegroundProperty, outcome.IsValid ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
        };
        var row = new WrapPanel
        {
            Children =
            {
                new DropDownButton { Content = DataStrings.Data_Ui_InsertSource, Flyout = sources, Margin = new Thickness(0, 8, 8, 0) },
                new DropDownButton { Content = DataStrings.Data_Ui_InsertFunction, Flyout = functions, Margin = new Thickness(0, 8, 8, 0) },
                check,
            },
        };
        var body = new StackPanel { Children = { new TextBlock { Text = DataStrings.Data_Ui_FormulaHint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }, box, row, result } };
        return await DataDialogs.ShowAsync(owner, DataStrings.Data_Ui_FormulaEditor, body, width: 640) ? box.Text ?? "" : null;
    }

    private static string Category(string key) => key switch
    {
        "logical" => DataStrings.Data_Ui_Category_Logical,
        "text" => DataStrings.Data_Ui_Category_Text,
        "math" => DataStrings.Data_Ui_Category_Math,
        "date" => DataStrings.Data_Ui_Category_Date,
        _ => DataStrings.Data_Ui_Category_Code,
    };
}

/// <summary>Bearbeitung der globalen Variablen: Datei, Liste, Name, Art, Wert und Zählereinstellungen.</summary>
internal sealed class GlobalVariableEditor
{
    private readonly TextBox _path;
    private readonly ListBox _list = new() { Height = 160 };
    private readonly StackPanel _details = new();
    private GlobalVariable? _current;

    public GlobalVariableEditor(List<GlobalVariable> variables, string path)
    {
        Variables = variables;
        _path = new TextBox { Text = path };
        Avalonia.Automation.AutomationProperties.SetName(_path, DataStrings.Data_Ui_GlobalFile);
        var add = new Button { Content = DataStrings.Data_Ui_GlobalAdd, Margin = new Thickness(0, 8, 8, 0) };
        add.Click += (_, _) =>
        {
            var name = DataSourceTransfer.FreeName("Global1", Variables.Select(v => v.Name).ToList());
            var variable = new GlobalVariable { Id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), Name = name, Kind = GlobalVariableKind.Counter, Value = "1" };
            Variables.Add(variable);
            Fill(variable);
        };
        var remove = new Button { Content = DataStrings.Data_Ui_GlobalRemove, Margin = new Thickness(0, 8, 0, 0) };
        remove.Click += (_, _) =>
        {
            if (_current is null) return;
            Variables.Remove(_current);
            Fill(null);
        };
        _list.SelectionChanged += (_, _) => Show((_list.SelectedItem as ListBoxItem)?.Tag as GlobalVariable);
        View = new StackPanel
        {
            Children =
            {
                Caption(DataStrings.Data_Ui_GlobalFile), _path, Caption(DataStrings.Data_Ui_GlobalHintStore),
                _list, new StackPanel { Orientation = Orientation.Horizontal, Children = { add, remove } }, _details,
            },
        };
        Fill(Variables.FirstOrDefault());
    }

    /// <summary>Die Ansicht.</summary>
    public Control View { get; }

    /// <summary>Die Variablen (geändert).</summary>
    public List<GlobalVariable> Variables { get; }

    /// <summary>Der gewählte Pfad.</summary>
    public string Path => string.IsNullOrWhiteSpace(_path.Text) ? GlobalVariableStore.DefaultPath : _path.Text.Trim();

    /// <summary>Fehler der Eingaben (ungültige oder doppelte Namen); null = in Ordnung.</summary>
    public string? Error
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var variable in Variables)
            {
                if (!Variable.IsValidName(variable.Name)) return string.Format(CultureInfo.CurrentCulture, Strings.Data_Variable_NameInvalid, variable.Name, Variable.MaxNameLength);
                if (!seen.Add(variable.Name)) return string.Format(CultureInfo.CurrentCulture, Strings.Data_Variable_NameDuplicate, variable.Name);
            }
            return null;
        }
    }

    private static TextBlock Caption(string text)
    {
        var caption = new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 4), TextWrapping = TextWrapping.Wrap };
        caption.Classes.Add("caption");
        return caption;
    }

    private void Fill(GlobalVariable? select)
    {
        _list.Items.Clear();
        foreach (var variable in Variables)
            _list.Items.Add(new ListBoxItem { Content = variable.Name + "  =  " + variable.Value, Tag = variable });
        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, select));
        Show(select);
    }

    private void Show(GlobalVariable? variable)
    {
        _current = variable;
        _details.Children.Clear();
        if (variable is null) return;
        TextBox Box(string label, string? value, Action<string> set)
        {
            var box = new TextBox { Text = value ?? "" };
            Avalonia.Automation.AutomationProperties.SetName(box, label);
            box.TextChanged += (_, _) => set(box.Text ?? "");
            _details.Children.Add(Caption(label));
            _details.Children.Add(box);
            return box;
        }
        Box(DesignerStrings.Designer_Props_Name, variable.Name, v => variable.Name = v.Trim());
        Box(DesignerStrings.Designer_Props_Description, variable.Description, v => variable.Description = v);
        var kind = new ComboBox { ItemsSource = new[] { DataStrings.Data_Ui_GlobalKind_Value, DataStrings.Data_Ui_GlobalKind_Counter }, SelectedIndex = (int)variable.Kind };
        kind.SelectionChanged += (_, _) => variable.Kind = (GlobalVariableKind)Math.Max(0, kind.SelectedIndex);
        _details.Children.Add(Caption(DataStrings.Data_Ui_GlobalKind));
        _details.Children.Add(kind);
        // Ein neuer Wert ist noch nicht verwendet
        Box(DataStrings.Data_Ui_Value, variable.Value, v => { if (v != variable.Value) (variable.Value, variable.RepeatState) = (v, 0); });
        Box(DesignerStrings.Designer_Props_Step, variable.Step.ToString(CultureInfo.CurrentCulture), v => { if (long.TryParse(v, out var s) && s != 0) variable.Step = s; });
        Box(DesignerStrings.Designer_Props_RepeatEach, variable.RepeatEach.ToString(CultureInfo.CurrentCulture), v => { if (int.TryParse(v, out var r) && r >= 1) variable.RepeatEach = r; });
        Box(DataStrings.Data_Ui_Minimum, variable.Minimum, v => variable.Minimum = v.Length == 0 ? null : v);
        Box(DataStrings.Data_Ui_Maximum, variable.Maximum, v => variable.Maximum = v.Length == 0 ? null : v);
        var rollover = new CheckBox { Content = DataStrings.Data_Ui_Rollover, IsChecked = variable.RolloverAtLimits };
        rollover.IsCheckedChanged += (_, _) => variable.RolloverAtLimits = rollover.IsChecked == true;
        _details.Children.Add(rollover);
        Box(DataStrings.Data_Ui_Prefix, variable.Prefix, v => variable.Prefix = v.Length == 0 ? null : v);
        Box(DataStrings.Data_Ui_Suffix, variable.Suffix, v => variable.Suffix = v.Length == 0 ? null : v);
        Box(DataStrings.Data_Ui_GlobalLength, variable.Length?.ToString(CultureInfo.CurrentCulture), v =>
        {
            variable.Length = int.TryParse(v, out var n) && n > 0 ? n : null;
            variable.Padding = variable.Length is null ? PaddingMode.None : PaddingMode.Left;
            variable.PadCharacter = "0";
        });
        var reset = new ComboBox
        {
            ItemsSource = new[] { DataStrings.Data_Ui_None }.Concat(Enum.GetValues<CounterResetKind>().Select(DataLabels.Reset)).ToList(),
            SelectedIndex = variable.DateReset is { } r ? (int)r.Kind + 1 : 0,
        };
        reset.SelectionChanged += (_, _) => variable.DateReset = reset.SelectedIndex <= 0 ? null : new CounterDateReset { Kind = (CounterResetKind)(reset.SelectedIndex - 1) };
        _details.Children.Add(Caption(DataStrings.Data_Ui_DateReset));
        _details.Children.Add(reset);
    }
}
