// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Plakette.Core.Data;
using Plakette.Core.Resources;
using Plakette.UI.Designer;

namespace Plakette.UI.Pages;

// Datenquellen-Ansicht des Designers (B8): Variablen und Funktionen in einer Liste, Anlegen aller Arten, Kopieren,
// Einfügen, Ausschneiden, Löschen, Import/Export, Abfragereihenfolge, globale Variablen, Formeleditor
public partial class DesignerPage
{
    /// <summary>Ergänzt das Menü „Variable hinzufügen“ um alle Arten, Funktionen und die Verwaltung.</summary>
    private void SetUpDataSources()
    {
        if (AddVariableButton.Flyout is not MenuFlyout menu) return;
        void Item(ItemCollection items, string header, Action action, string? gesture = null)
        {
            var entry = new MenuItem { Header = header };
            if (gesture is not null) entry.InputGesture = KeyGesture.Parse(gesture);
            entry.Click += (_, _) => action();
            items.Add(entry);
        }
        Item(menu.Items, DataStrings.Data_Ui_Kind_Constant, () => _session.AddSource(new ConstantVariable(), DataStrings.Data_Ui_NewConstant));
        var special = new MenuItem { Header = DataStrings.Data_Ui_Kind_Special };
        foreach (var value in Enum.GetValues<SpecialValue>())
            Item(special.Items, DataLabels.Special(value), () => _session.AddSource(new SpecialVariable { Value = value }, value.ToString()));
        menu.Items.Add(special);
        Item(menu.Items, DataStrings.Data_Ui_Kind_Global, () => _session.AddSource(new GlobalVariableReference(), DataStrings.Data_Ui_NewGlobal));
        menu.Items.Add(new Separator());
        var functions = new MenuItem { Header = DataStrings.Data_Ui_Functions };
        foreach (var factory in DataLabels.FunctionFactories)
        {
            var label = DataLabels.Function(factory());
            Item(functions.Items, label, () =>
            {
                var function = factory();
                _session.AddFunction(function, new string(label.Where(char.IsLetterOrDigit).ToArray()));
            });
        }
        menu.Items.Add(functions);
        menu.Items.Add(new Separator());
        Item(menu.Items, DataStrings.Data_Ui_Copy, () => Ui.Run(_state, CopySourceAsync, DataStrings.Data_Ui_Copy), Shortcuts.Gesture("C"));
        Item(menu.Items, DataStrings.Data_Ui_Paste, () => Ui.Run(_state, PasteSourceAsync, DataStrings.Data_Ui_Paste), Shortcuts.Gesture("V"));
        Item(menu.Items, DataStrings.Data_Ui_Cut, () => Ui.Run(_state, CutSourceAsync, DataStrings.Data_Ui_Cut), Shortcuts.Gesture("X"));
        menu.Items.Add(new Separator());
        Item(menu.Items, DataStrings.Data_Ui_PromptOrder + " …", () => Ui.Run(_state, PromptOrderAsync, DataStrings.Data_Ui_PromptOrder));
        Item(menu.Items, DataStrings.Data_Ui_GlobalVariables + " …", () => Ui.Run(_state, GlobalVariablesAsync, DataStrings.Data_Ui_GlobalVariables));
        Item(menu.Items, DataStrings.Data_Ui_Import + " …", () => Ui.Run(_state, ImportSourcesAsync, DataStrings.Data_Ui_Import));
        Item(menu.Items, DataStrings.Data_Ui_Export + " …", () => Ui.Run(_state, ExportSourcesAsync, DataStrings.Data_Ui_Export));

        VariableList.KeyDown += DataList_KeyDown;
        SetUpDataDrag();
        _panel.EditFormula = (expression, names) => FormulaEditor.ShowAsync(this, expression, names);
    }

    /// <summary>Strg+C/V/X und Entf in der Liste der Datenquellen (UI-704/705).</summary>
    private void DataList_KeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        switch (e.Key)
        {
            case Key.Delete:
                _session.DeleteSelectedSource();
                break;
            case Key.C when ctrl:
                Ui.Run(_state, CopySourceAsync, DataStrings.Data_Ui_Copy);
                break;
            case Key.V when ctrl:
                Ui.Run(_state, PasteSourceAsync, DataStrings.Data_Ui_Paste);
                break;
            case Key.X when ctrl:
                Ui.Run(_state, CutSourceAsync, DataStrings.Data_Ui_Cut);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Signatur der Liste: Variablen und Funktionen mit Art und Fehler.</summary>
    private string DataSignature() =>
        string.Join("\n", _session.Variables.Select(v => v.Name + "\t" + v.GetType().Name + "\t" + _session.Analysis.VariableError(v)))
        + "\u0001" + string.Join("\n", _session.Functions.Select(f => f.Name + "\t" + f.GetType().Name + "\t" + _session.Analysis.SourceError(f.Name)));

    /// <summary>Zeilen der Funktionen unter den Variablen.</summary>
    private void AddFunctionRows()
    {
        foreach (var function in _session.Functions)
        {
            var row = VariableRow(function.Name, DataLabels.Function(function) + (function.IsPrivate ? " · " + DataStrings.Data_Ui_Private : ""), _session.Analysis.SourceError(function.Name));
            row.Tag = function;
            VariableList.Items.Add(row);
        }
    }

    private async Task CopySourceAsync()
    {
        if (_session.CopySource() is { } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    private async Task CutSourceAsync()
    {
        await CopySourceAsync();
        _session.DeleteSelectedSource();
    }

    private async Task PasteSourceAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = await clipboard.TryGetTextAsync();
        if (text is null || !text.Contains(DataSourceTransfer.Marker, StringComparison.Ordinal) || DataSourceTransfer.Import(text) is not { } set) return;
        _session.InsertSources(set);
    }

    private static readonly FilePickerFileType s_dataType = new("Plakette") { Patterns = ["*" + DataSourceTransfer.Extension, "*.plakette"] };

    private async Task ImportSourcesAsync()
    {
        if (_state.Storage?.Invoke() is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = DataStrings.Data_Ui_Import, AllowMultiple = false, FileTypeFilter = [s_dataType] });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        var set = DataSourceTransfer.Import(await File.ReadAllTextAsync(path));
        if (set is null)
        {
            _state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Ui_ImportFailed, path));
            return;
        }
        int count = _session.InsertSources(set);
        _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Ui_Imported, count, path));
    }

    private async Task ExportSourcesAsync()
    {
        if (_state.Storage?.Invoke() is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = DataStrings.Data_Ui_Export,
            SuggestedFileName = Path.GetFileNameWithoutExtension(_state.DocumentPath ?? "Daten"),
            DefaultExtension = DataSourceTransfer.Extension.TrimStart('.'),
            FileTypeChoices = [s_dataType],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        Core.Library.ServerFiles.RefuseWrite(path);
        await File.WriteAllTextAsync(path, DataSourceTransfer.Export(_session.Variables, _session.Functions));
        _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Ui_Exported, path));
    }

    /// <summary>Dialog „Abfragereihenfolge“ (UI-279 … UI-282, DA-240 … DA-243): Spalten Variable und Frage, nach oben/unten.</summary>
    private async Task PromptOrderAsync()
    {
        var prompts = LabelDataEngine.PromptedVariables(_session.View).OfType<PromptVariable>().ToList();
        var list = new ListBox { Height = 260, SelectionMode = SelectionMode.Single };
        void Fill(int select)
        {
            list.Items.Clear();
            foreach (var p in prompts)
                list.Items.Add(new ListBoxItem { Content = p.Name + "  –  " + (string.IsNullOrWhiteSpace(p.Prompt) ? p.Name : p.Prompt), Tag = p });
            list.SelectedIndex = select;
        }
        Fill(prompts.Count > 0 ? 0 : -1);
        void Move(int delta)
        {
            int i = list.SelectedIndex, j = i + delta;
            if (i < 0 || j < 0 || j >= prompts.Count) return;
            (prompts[i], prompts[j]) = (prompts[j], prompts[i]);
            Fill(j);
        }
        var up = new Button { Content = DataStrings.Data_Ui_MoveUp, Margin = new Thickness(0, 8, 8, 0) };
        up.Click += (_, _) => Move(-1);
        var down = new Button { Content = DataStrings.Data_Ui_MoveDown, Margin = new Thickness(0, 8, 0, 0) };
        down.Click += (_, _) => Move(1);
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = DataStrings.Data_Ui_PromptOrderHint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        body.Children.Add(list);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { up, down } });
        if (await DataDialogs.ShowAsync(this, DataStrings.Data_Ui_PromptOrder, body)) _session.SetPromptOrder(prompts);
    }

    /// <summary>Globale Variablen verwalten (UI-852, DA-291 … DA-300): Datei, Liste, Werte und Zähler.</summary>
    private async Task GlobalVariablesAsync()
    {
        var path = string.IsNullOrWhiteSpace(_state.Settings.GlobalVariablesPath) ? GlobalVariableStore.DefaultPath : _state.Settings.GlobalVariablesPath;
        var store = new GlobalVariableStore(path);
        List<GlobalVariable> variables;
        try
        {
            variables = store.Load().ToList();
        }
        catch (GlobalVariableException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
            return;
        }
        var editor = new GlobalVariableEditor(variables, path);
        if (!await DataDialogs.ShowAsync(this, DataStrings.Data_Ui_GlobalVariables, editor.View, width: 640)) return;
        if (editor.Error is { } error)
        {
            _state.Report(NoticeKind.Error, error);
            return;
        }
        try
        {
            new GlobalVariableStore(editor.Path).Save(editor.Variables);
            if (!string.Equals(editor.Path, path, StringComparison.Ordinal))
                _state.UpdateSettings(s => s with { GlobalVariablesPath = editor.Path == GlobalVariableStore.DefaultPath ? "" : editor.Path });
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Ui_GlobalSaved, editor.Variables.Count, editor.Path));
        }
        catch (GlobalVariableException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
    }
}
