// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

// Eigenschaften der Datenquellen (B8): alle Variablenarten mit Regeln und Ausgabe, alle Funktionen
internal sealed partial class PropertyPanel
{
    /// <summary>Öffnet den Formeleditor für eine Formel (Seite setzt den Dialog).</summary>
    public Func<string, IReadOnlyCollection<string>, Task<string?>>? EditFormula { get; set; }

    /// <summary>Bezeichnung der Variablenart.</summary>
    public static string VariableTypeLabel(Variable variable) => DataLabels.Kind(variable);

    private static List<(string, T)> Choices<T>(Func<T, string> label) where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => (label(v), v)).ToList();

    private IReadOnlyList<string> SourceNames(object? except) =>
        _session.Variables.Where(v => !ReferenceEquals(v, except)).Select(v => v.Name)
            .Concat(_session.Functions.Where(f => !ReferenceEquals(f, except)).Select(f => f.Name)).ToList();

    /// <summary>Auswahl einer Datenquelle (oder keine) für Namensfelder.</summary>
    private ChoiceField<string> SourceChoice(string label, object? except, Func<string?> get, Action<string?> set) =>
        Add(new ChoiceField<string>(_context, label,
            new[] { (DataStrings.Data_Ui_None, "") }.Concat(SourceNames(except).Select(n => (n, n))).ToList(),
            () => get() ?? "", v => set(v.Length == 0 ? null : v), rebuild: true));

    private TextField InputText(string label, string key, Func<string?> get, Action<string?> set, bool live = true, bool multiline = false, string? placeholder = null, bool nullIfEmpty = true) =>
        Add(new TextField(_context, label, key, () => get() ?? "", v =>
        {
            set(nullIfEmpty && v.Length == 0 ? null : v);
            return null;
        }, live: live, multiline: multiline, placeholder: placeholder));

    private IntegerField Integer(string label, long min, long max, Func<long?> get, Action<long?> set, bool optional = false, string? placeholder = null) =>
        Add(new IntegerField(_context, label, min, max, get, v =>
        {
            set(v);
            return null;
        }, optional: optional, placeholder: placeholder));

    /// <summary>Menü „Sonderzeichen einfügen“ (DA-625) und „Platzhalter einfügen“ an einem Feld.</summary>
    private Control InsertMenu(TextField field, bool placeholders)
    {
        var menu = new MenuFlyout();
        if (placeholders)
        {
            foreach (var name in SourceNames(null))
            {
                var entry = new MenuItem { Header = Template.Placeholder(name) };
                entry.Click += (_, _) => field.InsertAtCaret(Template.Placeholder(name));
                menu.Items.Add(entry);
            }
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        }
        foreach (var info in SpecialCharacters.Catalog)
        {
            var entry = new MenuItem { Header = info.Token };
            entry.Click += (_, _) => field.InsertAtCaret(info.Token);
            menu.Items.Add(entry);
        }
        var button = new DropDownButton
        {
            Content = new TextBlock { Text = placeholders ? DataStrings.Data_Ui_InsertSourceOrCharacter : DataStrings.Data_Ui_InsertCharacter, TextTrimming = TextTrimming.CharacterEllipsis },
            Flyout = menu,
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Avalonia.Automation.AutomationProperties.SetName(button, DataStrings.Data_Ui_InsertCharacter);
        return button;
    }

    // ================= Variablen =================

    private void BuildVariable(Variable variable)
    {
        AddErrorCard(() => _session.Analysis.VariableError(variable));
        var name = Add(new TextField(_context, DesignerStrings.Designer_Props_Name, "variable-name",
            () => variable.Name, v => _session.RenameVariableInEdit(variable, v), live: false));
        var description = InputText(DesignerStrings.Designer_Props_Description, "variable-description", () => variable.Description, v => variable.Description = v ?? "", nullIfEmpty: false);
        var preview = Add(new InfoField(() => _session.Analysis.PreviewValue(variable) is { } value
            ? Text(DesignerStrings.Designer_Props_PreviewValue, SpecialCharacters.Encode(value, keepLineBreaks: true))
            : null));
        var enabled = Add(new CheckField(_context, DataStrings.Data_Ui_Enabled, () => variable.Enabled, v => variable.Enabled = v));
        var link = SourceChoice(DataStrings.Data_Ui_ValueFrom, variable, () => variable.ValueFrom, v => variable.ValueFrom = v);
        var sample = InputText(DataStrings.Data_Ui_SampleValue, "sample", () => variable.SampleValue, v => variable.SampleValue = v, placeholder: DataStrings.Data_Ui_Automatic);
        AddCard(Text(DesignerStrings.Designer_Props_VariableCard, VariableTypeLabel(variable)), name.View, description.View, preview.View, enabled.View, link.View, sample.View);

        switch (variable)
        {
            case PromptVariable prompt: BuildPrompt(prompt); break;
            case CounterVariable counter: BuildCounter(counter); break;
            case DateTimeVariable date: BuildDate(date); break;
            case ConstantVariable constant:
            {
                var value = InputText(DataStrings.Data_Ui_Value, "constant", () => constant.Value, v => constant.Value = v ?? "", multiline: true, nullIfEmpty: false);
                AddCard(DataLabels.Kind(constant), value.View, InsertMenu(value, placeholders: true), FieldLayout.Caption(Text(DataStrings.Data_Ui_ConstantHint, Template.Placeholder(DesignerStrings.Designer_Props_Name))));
                break;
            }
            case SpecialVariable special:
            {
                var value = Add(new ChoiceField<SpecialValue>(_context, DataStrings.Data_Ui_Value, Choices<SpecialValue>(DataLabels.Special), () => special.Value, v => special.Value = v));
                AddCard(DataLabels.Kind(special), value.View);
                break;
            }
            case GlobalVariableReference global:
            {
                var value = InputText(DataStrings.Data_Ui_GlobalName, "global", () => global.GlobalName, v => global.GlobalName = v ?? "", placeholder: global.Name, nullIfEmpty: false);
                AddCard(DataLabels.Kind(global), value.View, FieldLayout.Caption(DataStrings.Data_Ui_GlobalHint));
                break;
            }
        }
        // B10: eigene ZPL vor/nach jedem Feld mit der Variablen (Print/PropertyPanel.Print.cs)
        BuildVariableZpl(variable);
        BuildRules(variable);
        BuildOutput(variable);
        // B16: Aktionen bei Änderung (Formulare)
        BuildVariableEvents(variable);
    }

    private void BuildPrompt(PromptVariable prompt)
    {
        var question = InputText(DesignerStrings.Designer_Props_Prompt, "prompt", () => prompt.Prompt, v => prompt.Prompt = v ?? "", placeholder: DesignerStrings.Designer_Props_PromptPlaceholder, nullIfEmpty: false);
        var value = InputText(DesignerStrings.Designer_Props_Default, "default", () => prompt.DefaultValue, v => prompt.DefaultValue = v ?? "", nullIfEmpty: false);
        var required = Add(new CheckField(_context, DesignerStrings.Designer_Props_Required, () => prompt.Required, v => prompt.Required = v));
        var ask = Add(new CheckField(_context, DataStrings.Data_Ui_AskAtPrint, () => prompt.AskAtPrint, v => prompt.AskAtPrint = v));
        var order = Integer(DataStrings.Data_Ui_PromptOrder, 1, 9999, () => prompt.PromptOrder, v => prompt.PromptOrder = (int?)v, optional: true, placeholder: DataStrings.Data_Ui_ListOrder);
        var type = Add(new ChoiceField<InputDataType>(_context, DataStrings.Data_Ui_DataType, Choices<InputDataType>(DataLabels.DataType), () => prompt.DataType, v =>
        {
            // Gleitkomma/Währung: ein gesetzter Initialwert wird Minimum (DA-097)
            if (v is InputDataType.Number or InputDataType.Currency && prompt.Minimum is null && prompt.DefaultValue.Length > 0
                && NumberFormatting.TryRead(prompt.DefaultValue, null, CultureInfo.CurrentCulture, v == InputDataType.Currency, out _)) prompt.Minimum = prompt.DefaultValue;
            prompt.DataType = v;
        }, rebuild: true));
        var rows = new List<Control> { question.View, value.View, InsertMenu(value, placeholders: false), required.View, ask.View, order.View, type.View };
        if (prompt.DataType is InputDataType.Date or InputDataType.Time)
        {
            var formats = prompt.DataType == InputDataType.Date ? DateTimeFormat.DateFormats : DateTimeFormat.TimeFormats;
            rows.Add(FormatField(DataStrings.Data_Ui_InputFormat, "input-format", () => prompt.InputFormat, v => prompt.InputFormat = v, formats).View);
            rows.Add(FormatField(DataStrings.Data_Ui_OutputFormat, "output-format", () => prompt.OutputFormat, v => prompt.OutputFormat = v, formats).View);
            rows.Add(FieldLayout.Caption(DataStrings.Data_Ui_NowHint));
        }
        if (prompt.DataType is InputDataType.Number or InputDataType.Currency)
        {
            rows.AddRange(NumberFormatRows(DataStrings.Data_Ui_InputNumberFormat, () => prompt.InputNumberFormat, v => prompt.InputNumberFormat = v));
            rows.AddRange(NumberFormatRows(DataStrings.Data_Ui_OutputNumberFormat, () => prompt.OutputNumberFormat, v => prompt.OutputNumberFormat = v));
        }
        AddCard(DesignerStrings.Designer_VariableType_Prompt, rows.ToArray());

        var choices = Add(new TextField(_context, DataStrings.Data_Ui_Choices, "choices", () => string.Join("\n", prompt.Choices), v =>
        {
            prompt.Choices = v.Split('\n').Select(c => c.TrimEnd('\r')).Where(c => c.Length > 0).ToList();
            return null;
        }, multiline: true));
        var only = Add(new CheckField(_context, DataStrings.Data_Ui_ChoicesOnly, () => prompt.ChoicesOnly, v => prompt.ChoicesOnly = v));
        AddCard(DataStrings.Data_Ui_ChoicesCard, choices.View, FieldLayout.Caption(DataStrings.Data_Ui_ChoicesHint), only.View);
        // B17: Wert von einem seriellen Gerät (UI/Devices/PropertyPanel.Devices.cs)
        BuildSerialInput(prompt);
    }

    private TextField FormatField(string label, string key, Func<string?> get, Action<string?> set, IReadOnlyList<string> formats)
    {
        var field = Add(new TextField(_context, label, key, () => get() ?? "", v =>
        {
            if (v.Length > 0 && !DateTimeFormat.IsValid(v)) return Text(DesignerStrings.Designer_Error_FormatInvalid, v);
            set(v.Length == 0 ? null : v);
            return null;
        }, live: false, placeholder: DataStrings.Data_Ui_Culture));
        var menu = new MenuFlyout();
        foreach (var format in formats)
        {
            var entry = new MenuItem { Header = format + "  →  " + SafeFormat(format) };
            entry.Click += (_, _) =>
            {
                field.TextBox.Text = format;
                field.Commit();
            };
            menu.Items.Add(entry);
        }
        if (field.View is StackPanel panel)
        {
            var button = new DropDownButton { Content = DataStrings.Data_Ui_Formats, Flyout = menu, Margin = new Thickness(0, 4, 0, 0) };
            panel.Children.Add(button);
        }
        return field;
    }

    private static string SafeFormat(string format)
    {
        try
        {
            return DateTimeFormat.Format(DateTimeOffset.Now, format, CultureInfo.CurrentCulture);
        }
        catch (FormatException)
        {
            return "";
        }
    }

    private IEnumerable<Control> NumberFormatRows(string title, Func<NumberFormatSettings?> get, Action<NumberFormatSettings?> set)
    {
        NumberFormatSettings Ensure() => get() ?? Assign(new NumberFormatSettings());
        NumberFormatSettings Assign(NumberFormatSettings value)
        {
            set(value);
            return value;
        }
        yield return FieldLayout.Caption(title);
        yield return Integer(DataStrings.Data_Ui_Decimals, 0, NumberFormatting.MaxDecimals, () => get()?.Decimals, v => Ensure().Decimals = (int?)v, optional: true, placeholder: DataStrings.Data_Ui_Automatic).View;
        yield return FieldLayout.Pair(
            InputText(DataStrings.Data_Ui_DecimalSeparator, title + "ds", () => get()?.DecimalSeparator, v => Ensure().DecimalSeparator = v, placeholder: DataStrings.Data_Ui_Culture).View,
            InputText(DataStrings.Data_Ui_ThousandsSeparator, title + "ts", () => get()?.ThousandsSeparator, v => Ensure().ThousandsSeparator = v, placeholder: DataStrings.Data_Ui_Culture).View);
        yield return Add(new CheckField(_context, DataStrings.Data_Ui_UseThousands, () => get()?.UseThousandsSeparator ?? false, v => Ensure().UseThousandsSeparator = v)).View;
        yield return InputText(DataStrings.Data_Ui_CurrencySymbol, title + "cs", () => get()?.CurrencySymbol, v => Ensure().CurrencySymbol = v).View;
        yield return FieldLayout.Pair(
            InputText(DataStrings.Data_Ui_PositivePattern, title + "pp", () => get()?.PositivePattern, v => Ensure().PositivePattern = v, placeholder: "n $").View,
            InputText(DataStrings.Data_Ui_NegativePattern, title + "np", () => get()?.NegativePattern, v => Ensure().NegativePattern = v, placeholder: "-n $").View);
    }

    private void BuildCounter(CounterVariable counter)
    {
        var mode = Add(new ChoiceField<CounterMode>(_context, DataStrings.Data_Ui_CounterMode, Choices<CounterMode>(DataLabels.Mode), () => counter.Mode, v => counter.Mode = v, rebuild: true));
        var rows = new List<Control> { mode.View };
        if (counter.Mode == CounterMode.Numeric)
            rows.Add(Add(new IntegerField(_context, DesignerStrings.Designer_Props_Start, long.MinValue, long.MaxValue, () => counter.Start, v => { counter.Start = v!.Value; return null; })).View);
        else
            rows.Add(InputText(DataStrings.Data_Ui_StartText, "start-text", () => counter.StartText, v => counter.StartText = v, placeholder: counter.Start.ToString(CultureInfo.CurrentCulture)).View);
        var step = Add(new IntegerField(_context, DesignerStrings.Designer_Props_Step, long.MinValue, long.MaxValue, () => counter.Step, v =>
        {
            if (v == 0) return DesignerStrings.Designer_Error_StepZero;
            counter.Step = v!.Value;
            return null;
        }));
        var repeat = Integer(DesignerStrings.Designer_Props_RepeatEach, 1, int.MaxValue, () => counter.RepeatEach, v => counter.RepeatEach = (int)v!.Value);
        var digits = Integer(DesignerStrings.Designer_Props_Digits, 0, CounterVariable.MaxDigits, () => counter.Digits, v => counter.Digits = (int)v!.Value);
        var ask = Add(new CheckField(_context, DesignerStrings.Designer_Props_PromptForStart, () => counter.PromptForStart, v => counter.PromptForStart = v));
        var rollover = Add(new CheckField(_context, DataStrings.Data_Ui_Rollover, () => counter.RolloverAtLimits, v => counter.RolloverAtLimits = v));
        var reset = SourceChoice(DataStrings.Data_Ui_ResetOnChange, counter, () => counter.ResetOnChangeOf, v => counter.ResetOnChangeOf = v);
        var dateReset = Add(new ChoiceField<int>(_context, DataStrings.Data_Ui_DateReset,
            new[] { (DataStrings.Data_Ui_None, -1) }.Concat(Enum.GetValues<CounterResetKind>().Select(k => (DataLabels.Reset(k), (int)k))).ToList(),
            () => counter.DateReset is { } r ? (int)r.Kind : -1, v => counter.DateReset = v < 0 ? null : new CounterDateReset { Kind = (CounterResetKind)v, Day = counter.DateReset?.Day, Time = counter.DateReset?.Time }, rebuild: true));
        rows.AddRange([step.View, FieldLayout.Pair(repeat.View, digits.View), ask.View, rollover.View, reset.View, dateReset.View]);
        if (counter.DateReset is { Kind: CounterResetKind.DayOfMonth or CounterResetKind.Weekday } dayReset)
            rows.Add(Integer(DataStrings.Data_Ui_ResetDay, 1, dayReset.Kind == CounterResetKind.Weekday ? 7 : 31, () => dayReset.Day, v => dayReset.Day = (int?)v, optional: true, placeholder: DataStrings.Data_Ui_OnChange).View);
        if (counter.DateReset is { Kind: CounterResetKind.TimeOfDay } timeReset)
            rows.Add(InputText(DataStrings.Data_Ui_ResetTime, "reset-time", () => timeReset.Time, v => timeReset.Time = v, placeholder: "06:00:00").View);
        rows.Add(Add(new ChoiceField<PrinterResourceUse>(_context, DataStrings.Data_Ui_PrinterCounter, Choices<PrinterResourceUse>(DataLabels.PrinterCounter), () => counter.PrinterCounter, v => counter.PrinterCounter = v)).View);
        rows.Add(FieldLayout.Caption(DataStrings.Data_Ui_PrinterCounterHint));
        AddCard(DesignerStrings.Designer_VariableType_Counter, rows.ToArray());
    }

    private void BuildDate(DateTimeVariable date)
    {
        var kind = Add(new ChoiceField<DateTimeContent>(_context, DataStrings.Data_Ui_DateKind, Choices<DateTimeContent>(DataLabels.DateKind), () => date.Kind, v => date.Kind = v, rebuild: true));
        var formats = date.Kind == DateTimeContent.Time ? DateTimeFormat.TimeFormats : DateTimeFormat.DateFormats.Concat(date.Kind == DateTimeContent.DateTime ? DateTimeFormat.TimeFormats : []).ToList();
        var format = Add(new TextField(_context, DesignerStrings.Designer_Props_Format, "format", () => date.Format, v =>
        {
            if (!DateTimeFormat.IsValid(v)) return v.Length == 0 ? DesignerStrings.Designer_Error_FormatEmpty : Text(DesignerStrings.Designer_Error_FormatInvalid, v);
            date.Format = v;
            return null;
        }, live: false));
        var menu = new MenuFlyout();
        foreach (var f in formats)
        {
            var entry = new MenuItem { Header = f + "  →  " + SafeFormat(f) };
            entry.Click += (_, _) => _session.Edit(_ => date.Format = f);
            menu.Items.Add(entry);
        }
        var pick = new DropDownButton { Content = DataStrings.Data_Ui_Formats, Flyout = menu, Margin = new Thickness(0, 0, 0, 8) };
        var max = DateTimeVariable.MaxOffsetDays;
        var years = Integer(DataStrings.Data_Ui_OffsetYears, -100, 100, () => date.OffsetYears, v => date.OffsetYears = (int)v!.Value);
        var months = Integer(DataStrings.Data_Ui_OffsetMonths, -1200, 1200, () => date.OffsetMonths, v => date.OffsetMonths = (int)v!.Value);
        var days = Integer(DesignerStrings.Designer_Props_OffsetDays, -max, max, () => date.OffsetDays, v => date.OffsetDays = (int)v!.Value);
        var hours = Integer(DataStrings.Data_Ui_OffsetHours, -876000, 876000, () => date.OffsetHours, v => date.OffsetHours = (int)v!.Value);
        var minutes = Integer(DataStrings.Data_Ui_OffsetMinutes, -int.MaxValue, int.MaxValue, () => date.OffsetMinutes, v => date.OffsetMinutes = (int)v!.Value);
        var seconds = Integer(DataStrings.Data_Ui_OffsetSeconds, -int.MaxValue, int.MaxValue, () => date.OffsetSeconds, v => date.OffsetSeconds = (int)v!.Value);
        var clock = Add(new ChoiceField<PrinterResourceUse>(_context, DataStrings.Data_Ui_PrinterClock, Choices<PrinterResourceUse>(DataLabels.PrinterClock), () => date.PrinterClock, v => date.PrinterClock = v));
        var zone = InputText(DataStrings.Data_Ui_TimeZone, "zone", () => date.TimeZone, v => date.TimeZone = v, live: false, placeholder: DataStrings.Data_Ui_LocalZone);
        AddCard(DesignerStrings.Designer_VariableType_DateTime, kind.View, format.View, pick, FieldLayout.Caption(Text(DataStrings.Data_Ui_FormatTokens, "{AM,PM}")),
            FieldLayout.Pair(years.View, months.View), FieldLayout.Pair(days.View, hours.View), FieldLayout.Pair(minutes.View, seconds.View),
            clock.View, FieldLayout.Caption(DataStrings.Data_Ui_PrinterClockHint), zone.View);
    }

    private void BuildRules(Variable variable)
    {
        var allowed = Add(new ChoiceField<AllowedCharacters>(_context, DesignerStrings.Designer_Props_Allowed, Choices<AllowedCharacters>(VariableRules.AllowedName), () => variable.Allowed, v => variable.Allowed = v, rebuild: true));
        var rows = new List<Control> { allowed.View };
        if (variable.Allowed == AllowedCharacters.Custom)
            rows.Add(InputText(DataStrings.Data_Ui_CustomCharacters, "custom", () => variable.CustomCharacters, v => variable.CustomCharacters = v).View);
        var max = Integer(DesignerStrings.Designer_Props_MaxLength, 1, Variable.MaxLengthLimit, () => variable.MaxLength, v => variable.MaxLength = (int?)v, optional: true, placeholder: DesignerStrings.Designer_Props_NoLimit);
        var min = Integer(DataStrings.Data_Ui_MinLength, 1, Variable.MaxLengthLimit, () => variable.MinLength, v => variable.MinLength = (int?)v, optional: true, placeholder: DesignerStrings.Designer_Props_NoLimit);
        var fixedLength = Add(new CheckField(_context, DataStrings.Data_Ui_FixedLength, () => variable.FixedLength, v => variable.FixedLength = v));
        var minimum = InputText(DataStrings.Data_Ui_Minimum, "minimum", () => variable.Minimum, v => variable.Minimum = v, live: false, placeholder: DesignerStrings.Designer_Props_NoLimit);
        var maximum = InputText(DataStrings.Data_Ui_Maximum, "maximum", () => variable.Maximum, v => variable.Maximum = v, live: false, placeholder: DesignerStrings.Designer_Props_NoLimit);
        rows.AddRange([FieldLayout.Pair(max.View, min.View), fixedLength.View, FieldLayout.Pair(minimum.View, maximum.View)]);
        AddCard(DataStrings.Data_Ui_InputRules, rows.ToArray());
    }

    private void BuildOutput(Variable variable)
    {
        var prefix = InputText(DataStrings.Data_Ui_Prefix, "prefix", () => variable.Prefix, v => variable.Prefix = v);
        var suffix = InputText(DataStrings.Data_Ui_Suffix, "suffix", () => variable.Suffix, v => variable.Suffix = v);
        var padding = Add(new ChoiceField<PaddingMode>(_context, DataStrings.Data_Ui_Padding, Choices<PaddingMode>(DataLabels.Padding), () => variable.Padding, v => variable.Padding = v));
        var pad = InputText(DataStrings.Data_Ui_PadCharacter, "pad", () => variable.PadCharacter, v => variable.PadCharacter = string.IsNullOrEmpty(v) ? " " : v);
        var mask = InputText(DataStrings.Data_Ui_Mask, "mask", () => variable.Mask, v => variable.Mask = v);
        var maskCharacter = InputText(DataStrings.Data_Ui_MaskCharacter, "mask-char", () => variable.MaskCharacter, v => variable.MaskCharacter = string.IsNullOrEmpty(v) ? "*" : v);
        var multiline = Add(new CheckField(_context, DataStrings.Data_Ui_Multiline, () => variable.Multiline is not null,
            v => variable.Multiline = v ? variable.Multiline ?? new MultilineSettings { Lines = 2, LineLength = 20 } : null, rebuild: true));
        var rows = new List<Control> { FieldLayout.Pair(prefix.View, suffix.View), FieldLayout.Pair(padding.View, pad.View), FieldLayout.Pair(mask.View, maskCharacter.View), multiline.View };
        if (variable.Multiline is { } settings)
        {
            var lines = Integer(DataStrings.Data_Ui_Lines, 1, VariableRules.MaxLines, () => settings.Lines, v => settings.Lines = (int)v!.Value);
            var length = Integer(DataStrings.Data_Ui_LineLength, 1, Variable.MaxLengthLimit, () => settings.LineLength, v => settings.LineLength = (int)v!.Value);
            var wrap = Add(new CheckField(_context, DataStrings.Data_Ui_WordWrap, () => settings.WordWrap, v => settings.WordWrap = v));
            rows.AddRange([FieldLayout.Pair(lines.View, length.View), wrap.View]);
        }
        var culture = InputText(DataStrings.Data_Ui_Language, "culture", () => variable.Culture, v => variable.Culture = v, live: false, placeholder: CultureInfo.CurrentCulture.Name);
        var remember = Add(new CheckField(_context, DataStrings.Data_Ui_RememberLastValue, () => variable.RememberLastValue, v => variable.RememberLastValue = v));
        rows.AddRange([culture.View, remember.View, FieldLayout.Caption(DataStrings.Data_Ui_RememberHint)]);
        AddCard(DataStrings.Data_Ui_OutputRules, rows.ToArray());
    }

    // ================= Funktionen =================

    private void BuildFunction(DataFunction function)
    {
        AddErrorCard(() => _session.Analysis.SourceError(function.Name));
        var name = Add(new TextField(_context, DesignerStrings.Designer_Props_Name, "function-name", () => function.Name, v => _session.RenameFunctionInEdit(function, v), live: false));
        var description = InputText(DesignerStrings.Designer_Props_Description, "function-description", () => function.Description, v => function.Description = v ?? "", nullIfEmpty: false);
        var isPrivate = Add(new CheckField(_context, DataStrings.Data_Ui_Private, () => function.IsPrivate, v => function.IsPrivate = v));
        var preview = Add(new InfoField(() =>
        {
            var value = _session.Analysis.SourcePreview(function.Name, out var error);
            return value is not null ? Text(DesignerStrings.Designer_Props_PreviewValue, SpecialCharacters.Encode(value, keepLineBreaks: true)) : error;
        }));
        AddCard(DataLabels.Function(function), name.View, description.View, isPrivate.View, preview.View);

        TextField Input(string label, string key, Func<string> get, Action<string> set, bool multiline = false) =>
            InputText(label, key, get, v => set(v ?? ""), multiline: multiline, nullIfEmpty: false);
        var rows = new List<Control>();
        void InputRow(string label, string key, Func<string> get, Action<string> set)
        {
            var field = Input(label, key, get, set);
            rows.Add(field.View);
            rows.Add(InsertMenu(field, placeholders: true));
        }
        switch (function)
        {
            case ConcatenateFunction f:
            {
                var parts = Add(new TextField(_context, DataStrings.Data_Ui_Parts, "parts", () => string.Join("\n", f.Parts), v =>
                {
                    f.Parts = v.Split('\n').Select(p => p.TrimEnd('\r')).ToList();
                    return null;
                }, multiline: true));
                rows.AddRange([parts.View, InsertMenu(parts, placeholders: true), FieldLayout.Caption(Text(DataStrings.Data_Ui_PartsHint, Template.Placeholder(DesignerStrings.Designer_Props_Name)))]);
                var separator = Input(DataStrings.Data_Ui_Separator, "separator", () => f.Separator, v => f.Separator = v);
                rows.AddRange([separator.View, InsertMenu(separator, placeholders: false)]);
                rows.Add(Add(new CheckField(_context, DataStrings.Data_Ui_IgnoreEmpty, () => f.IgnoreEmpty, v => f.IgnoreEmpty = v)).View);
                break;
            }
            case SubstringFunction f:
                InputRow(DataStrings.Data_Ui_Input, "input", () => f.Input, v => f.Input = v);
                rows.Add(Add(new ChoiceField<SubstringMode>(_context, DataStrings.Data_Ui_SubstringMode, Choices<SubstringMode>(DataLabels.SubstringMode), () => f.Mode, v => f.Mode = v, rebuild: true)).View);
                if (f.Mode == SubstringMode.FixedPosition)
                    rows.Add(FieldLayout.Pair(Integer(DataStrings.Data_Ui_Offset, 0, int.MaxValue, () => f.Offset, v => f.Offset = (int)v!.Value).View,
                        Integer(DataStrings.Data_Ui_Length, 0, int.MaxValue, () => f.Length, v => f.Length = (int)v!.Value).View));
                else
                {
                    rows.Add(FieldLayout.Pair(Input(DataStrings.Data_Ui_Delimiter, "delimiter", () => f.Delimiter, v => f.Delimiter = v).View,
                        Input(DataStrings.Data_Ui_Qualifier, "qualifier", () => f.Qualifier, v => f.Qualifier = v).View));
                    rows.Add(Integer(DataStrings.Data_Ui_FieldNumber, 1, int.MaxValue, () => f.FieldNumber, v => f.FieldNumber = (int)v!.Value).View);
                }
                break;
            case LinearFunction f:
                InputRow(DataStrings.Data_Ui_Input, "input", () => f.Input, v => f.Input = v);
                rows.Add(Add(new ChoiceField<LinearOperation>(_context, DataStrings.Data_Ui_Operation, Choices<LinearOperation>(DataLabels.Operation), () => f.Operation, v => f.Operation = v)).View);
                rows.Add(FieldLayout.Pair(
                    Add(new NumberField(_context, DataStrings.Data_Ui_Factor, NumberKind.Decimal, -1e12, 1e12, () => (double)f.Factor, v => f.Factor = (decimal)v!.Value)).View,
                    Add(new NumberField(_context, DataStrings.Data_Ui_Addend, NumberKind.Decimal, -1e12, 1e12, () => (double)f.Addend, v => f.Addend = (decimal)v!.Value)).View));
                rows.AddRange(NumberFormatRows(DataStrings.Data_Ui_OutputNumberFormat, () => f.OutputFormat, v => f.OutputFormat = v));
                break;
            case DateOffsetFunction f:
                InputRow(DataStrings.Data_Ui_Input, "input", () => f.Input, v => f.Input = v);
                rows.Add(FormatField(DataStrings.Data_Ui_InputFormat, "input-format", () => f.InputFormat, v => f.InputFormat = v, DateTimeFormat.DateFormats).View);
                rows.Add(FieldLayout.Pair(Input(DataStrings.Data_Ui_Days, "days", () => f.Days, v => f.Days = v).View, Input(DataStrings.Data_Ui_Months, "months", () => f.Months, v => f.Months = v).View));
                rows.Add(Input(DataStrings.Data_Ui_Years, "years", () => f.Years, v => f.Years = v).View);
                rows.Add(FormatField(DataStrings.Data_Ui_OutputFormat, "output-format", () => f.OutputFormat, v => f.OutputFormat = v ?? DateTimeVariable.DefaultFormat, DateTimeFormat.DateFormats).View);
                break;
            case FormulaFunction f:
            {
                var expression = Input(DataStrings.Data_Ui_Expression, "expression", () => f.Expression, v => f.Expression = v, multiline: true);
                rows.Add(expression.View);
                var editor = new Button { Content = DataStrings.Data_Ui_FormulaEditor, Margin = new Thickness(0, 0, 0, 8) };
                editor.Click += async (_, _) =>
                {
                    if (EditFormula is null) return;
                    var result = await EditFormula(f.Expression, SourceNames(f));
                    if (result is not null) _session.Edit(_ => f.Expression = result);
                    Refresh();
                };
                rows.Add(editor);
                rows.Add(FieldLayout.Caption(DataStrings.Data_Ui_FormulaHint));
                break;
            }
            case FileLinkFunction f:
                InputRow(DataStrings.Data_Ui_FileName, "file", () => f.FileName, v => f.FileName = v);
                rows.Add(Add(new ChoiceField<FileEncoding>(_context, DataStrings.Data_Ui_Encoding, Choices<FileEncoding>(DataLabels.Encoding), () => f.Encoding, v => f.Encoding = v)).View);
                rows.Add(Add(new ChoiceField<FileLinkContent>(_context, DataStrings.Data_Ui_FileContent, Choices<FileLinkContent>(DataLabels.FileContent), () => f.Content, v => f.Content = v)).View);
                break;
            case ObjectLinkFunction f:
                rows.Add(Add(new ChoiceField<string>(_context, DataStrings.Data_Ui_Object,
                    new[] { (DataStrings.Data_Ui_None, "") }.Concat(ItemTree.Flatten(_session.Items).Select(i => (_session.DisplayName(i), i.Id))).ToList(),
                    () => f.ObjectId, v => f.ObjectId = v)).View);
                break;
            case Gs1Function f:
                rows.Add(LineList(DataStrings.Data_Ui_Gs1Elements, "gs1", () => string.Join("\n", f.Elements.Select(e => e.Ai + (e.AutoCheckDigit ? "*" : "") + (e.Multiplier is { } m ? "x" + m.ToString(CultureInfo.InvariantCulture) : "") + "=" + e.Value)),
                    v => f.Elements = v.Select(ParseGs1).ToList()));
                rows.Add(FieldLayout.Caption(DataStrings.Data_Ui_Gs1Hint));
                rows.Add(Add(new ChoiceField<Gs1Output>(_context, DataStrings.Data_Ui_Gs1Output, Choices<Gs1Output>(DataLabels.Gs1Output), () => f.Output, v => f.Output = v)).View);
                rows.Add(FieldLayout.Pair(Input(DataStrings.Data_Ui_LeftBracket, "lb", () => f.LeftBracket, v => f.LeftBracket = v).View, Input(DataStrings.Data_Ui_RightBracket, "rb", () => f.RightBracket, v => f.RightBracket = v).View));
                rows.Add(Input(DataStrings.Data_Ui_DigitalLinkBase, "dl", () => f.DigitalLinkBase, v => f.DigitalLinkBase = v).View);
                break;
            case Mh10Function f:
                rows.Add(LineList(DataStrings.Data_Ui_Mh10Elements, "mh10", () => string.Join("\n", f.Elements.Select(e => e.Identifier + "=" + e.Value)),
                    v => f.Elements = v.Select(l => l.Split('=', 2)).Select(p => new Mh10Element { Identifier = p[0].Trim(), Value = p.Length > 1 ? p[1] : "" }).ToList()));
                break;
            case HibcFunction f:
                rows.Add(Add(new ChoiceField<HibcMode>(_context, DataStrings.Data_Ui_HibcMode, Choices<HibcMode>(v => v.ToString()), () => f.Mode, v => f.Mode = v)).View);
                rows.Add(Add(new ChoiceField<HibcVersion>(_context, DataStrings.Data_Ui_HibcVersion, Choices<HibcVersion>(v => v.ToString()), () => f.Version, v => f.Version = v)).View);
                rows.Add(Add(new ChoiceField<HibcSecondaryFormat>(_context, DataStrings.Data_Ui_HibcSecondary, Choices<HibcSecondaryFormat>(v => v.ToString()), () => f.SecondaryFormat, v => f.SecondaryFormat = v)).View);
                rows.Add(Add(new ChoiceField<HibcDateFormat>(_context, DataStrings.Data_Ui_HibcDate, Choices<HibcDateFormat>(v => v.ToString().ToUpperInvariant()), () => f.DateFormat, v => f.DateFormat = v)).View);
                foreach (var (label, get, set) in new (string, Func<string>, Action<string>)[]
                {
                    ("LIC", () => f.LabelerId, v => f.LabelerId = v), ("PCN", () => f.Product, v => f.Product = v), ("UoM", () => f.UnitOfMeasure, v => f.UnitOfMeasure = v),
                    ("Qty", () => f.Quantity, v => f.Quantity = v), ("Date", () => f.Date, v => f.Date = v), ("Lot", () => f.Lot, v => f.Lot = v),
                    ("Serial", () => f.Serial, v => f.Serial = v), ("Prod.", () => f.ProductionDate, v => f.ProductionDate = v),
                })
                    rows.Add(Input(label, "hibc" + label, get, set).View);
                break;
            case TransferSyntaxFunction f:
                rows.Add(LineList(DataStrings.Data_Ui_TransferElements, "ts", () => f.Blocks.Count == 0 ? "" : string.Join("\n", f.Blocks[0].Elements), v =>
                {
                    if (f.Blocks.Count == 0) f.Blocks.Add(new TransferSyntaxBlock());
                    f.Blocks[0].Elements = v.ToList();
                }));
                if (f.Blocks.Count > 0)
                    rows.Add(Add(new ChoiceField<TransferSyntaxFormat>(_context, DataStrings.Data_Ui_TransferFormat, Choices<TransferSyntaxFormat>(v => v.ToString()), () => f.Blocks[0].Format, v => f.Blocks[0].Format = v)).View);
                break;
            case NfcFunction f:
                rows.Add(LineList(DataStrings.Data_Ui_NfcUris, "nfc", () => string.Join("\n", f.Records.Where(r => r.Kind == NdefRecordKind.Uri).Select(r => r.Uri)),
                    v => f.Records = f.Records.Where(r => r.Kind != NdefRecordKind.Uri).Concat(v.Select(u => new NdefRecord { Kind = NdefRecordKind.Uri, Uri = u })).ToList()));
                rows.Add(Add(new CheckField(_context, DataStrings.Data_Ui_CapabilityContainer, () => f.IncludeCapabilityContainer, v => f.IncludeCapabilityContainer = v)).View);
                break;
            default:
                rows.Add(FieldLayout.Caption(DataStrings.Data_Ui_EditInFile));
                break;
        }
        AddCard(DataStrings.Data_Ui_FunctionCard, rows.ToArray());
    }

    private Control LineList(string label, string key, Func<string> get, Action<IEnumerable<string>> set)
    {
        var field = Add(new TextField(_context, label, key, get, v =>
        {
            set(v.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0));
            return null;
        }, multiline: true));
        var panel = new StackPanel();
        panel.Children.Add(field.View);
        panel.Children.Add(InsertMenu(field, placeholders: true));
        return panel;
    }

    /// <summary>Eine Zeile „AI[*][xFaktor]=Wert“ (Stern = Prüfziffer, x = Multiplikator).</summary>
    internal static Gs1Element ParseGs1(string line)
    {
        var parts = line.Split('=', 2);
        var head = parts[0].Trim();
        var element = new Gs1Element { Value = parts.Length > 1 ? parts[1] : "" };
        int x = head.IndexOf('x', StringComparison.Ordinal);
        // Angezeigt wird invariant („x1.5“); getippt gilt auch die Kultur („x1,5“)
        if (x >= 0 && (decimal.TryParse(head[(x + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var multiplier)
            || NumberFormatting.TryParse(head[(x + 1)..], null, CultureInfo.CurrentCulture, currency: false, out multiplier)))
        {
            element.Multiplier = multiplier;
            head = head[..x];
        }
        element.AutoCheckDigit = head.EndsWith('*');
        element.Ai = head.TrimEnd('*');
        return element;
    }
}
