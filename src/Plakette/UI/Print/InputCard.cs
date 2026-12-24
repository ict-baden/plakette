// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Data;
using Plakette.Core.Resources;

namespace Plakette.UI.Print;

/// <summary>
/// Eine Eingabekarte der Seite Drucken: für eine <see cref="PromptVariable"/> (Textfeld, vorbelegt mit
/// <see cref="PromptVariable.DefaultValue"/>) oder für den Startwert eines Zählers mit
/// <see cref="CounterVariable.PromptForStart"/>. Fehler der Prüfung stehen rot unter dem Feld.
/// </summary>
internal sealed class InputCard
{
    private readonly TextBlock _error;
    private readonly StackPanel _text;
    private readonly object? _own;
    private object? _initial;

    private InputCard(Variable variable, Control editor, string header, string? description, string glyph, object? initial)
    {
        Variable = variable;
        _initial = _own = initial;
        Editor = editor;
        Header = header;

        _error = new TextBlock { Classes = { "caption" }, FontSize = 12, Margin = new(0, 6, 0, 0), IsVisible = false };
        _error.SetResource(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");

        var icon = new TextBlock { Text = glyph, Classes = { "icon" }, FontSize = 18, Margin = new(2, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = header, Classes = { "body" } });
        if (!string.IsNullOrEmpty(description))
            text.Children.Add(new TextBlock { Text = description, Classes = { "caption" }, Margin = new(0, 2, 0, 0) });
        editor.Margin = new(0, 8, 0, 0);
        text.Children.Add(editor);
        text.Children.Add(_error);
        _text = text;
        Grid.SetColumn(text, 1);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(icon);
        grid.Children.Add(text);
        Card = new Border { Classes = { "card" }, Child = grid };
        AutomationProperties.SetName(editor, header);
    }

    /// <summary>B17: Hängt ein Bedienelement unter das Eingabefeld (z. B. „Vom Gerät lesen“).</summary>
    internal void AddAction(Control control) => _text.Children.Insert(_text.Children.IndexOf(_error), control);

    /// <summary>Die Variable der Karte.</summary>
    public Variable Variable { get; }

    /// <summary>Name der Variablen.</summary>
    public string Name => Variable.Name;

    /// <summary>Bei „Alle Etiketten“: die Etiketten der Datei (0-basiert), die nach diesem Wert fragen.</summary>
    public HashSet<int> Labels { get; } = [];

    /// <summary>Nennt unter dem Titel die Etiketten, für die der Wert gilt (nur, wenn nicht alle danach fragen).</summary>
    public void ShowScope(string text) =>
        _text.Children.Insert(1, new TextBlock { Text = text, Classes = { "caption" }, Margin = new(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });

    /// <summary>Titel der Karte (Frage bzw. „Startwert von …“).</summary>
    public string Header { get; }

    /// <summary>Die ganze Karte.</summary>
    public Border Card { get; }

    /// <summary>Das Eingabefeld (<see cref="TextBox"/> bzw. <see cref="NumericUpDown"/>).</summary>
    public Control Editor { get; }

    private TextBox? _box;

    /// <summary>Das Textfeld der Eingabe (auch hinter Auswahlliste, Kalender und Uhrzeit); null bei einer numerischen Zählerkarte.</summary>
    public TextBox? TextBox => _box ?? Editor as TextBox;

    /// <summary>Der Startwert einer Zählerkarte; null bei einer Eingabekarte.</summary>
    public NumericUpDown? StartBox => Editor as NumericUpDown;

    /// <summary>Hat jemand den Wert gegenüber dem Standardwert beim Anlegen der Karte bzw. der gezeigten nächsten Nummer geändert?</summary>
    public bool IsModified => TextBox is { } box ? (box.Text ?? "") != (string?)_initial : !Equals(StartBox?.Value, _initial);

    /// <summary>
    /// Setzt die Vorgabe von außen (der Server merkt sich letzte Werte); null = wieder die der Vorlage. Was jemand eingegeben hat, bleibt.
    /// Karten, die eine nächste Nummer zeigen (<see cref="ShowsNext"/>), bekommen auch die des Servers über <see cref="ShowNext"/>.
    /// </summary>
    public void SetDefault(string? value)
    {
        if (ShowsNext) return;
        object? next = value is null ? _own : TextBox is not null ? value
            : long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? (decimal?)number : _own;
        bool modified = IsModified;
        _initial = next;
        if (modified) return;
        if (TextBox is { } box) box.Text = (string?)next ?? "";
        else if (StartBox is { } start) start.Value = (decimal?)next;
    }

    /// <summary>
    /// Karte eines Zählers, der seinen letzten Wert merkt: Sie zeigt die nächste Nummer (<see cref="ShowNext"/>), und nur eine andere, die
    /// jemand eingibt, ist ein Startwert – sonst begänne jeder Druck wieder damit.
    /// </summary>
    public bool ShowsNext => Variable is CounterVariable { RememberLastValue: true };

    /// <summary>Gilt der Wert der Karte als Eingabe? Nein nur bei der gezeigten nächsten Nummer eines gemerkten Zählers.</summary>
    public bool IsEntered => !ShowsNext || IsModified || (StartBox is not null && Start is null);

    /// <summary>Zeigt die nächste Nummer; eine eingegebene bleibt stehen, bis sie gedruckt ist (<see cref="Release"/>).</summary>
    public void ShowNext(string next)
    {
        bool entered = IsEntered;
        if (TextBox is { } box)
        {
            _initial = next;
            if (!entered && box.Text != next) box.Text = next;
        }
        else if (StartBox is { } start)
        {
            // Ein gemerkter Wert, der keine Zahl ist (die Zählart war einmal eine andere), gilt nicht: Es bleibt beim Startwert der Karte
            _initial = long.TryParse(next, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ? (decimal?)number : null;
            if (!entered && _initial is decimal value && start.Value != value) start.Value = value;
        }
    }

    /// <summary>Die eingegebene Nummer ist gedruckt: Ab jetzt zeigt die Karte wieder die nächste.</summary>
    public void Release() => _initial = TextBox is { } box ? box.Text ?? "" : StartBox?.Value;

    /// <summary>Der Wert der Karte als Text.</summary>
    public string ShownValue => TextBox is { } box ? box.Text ?? "" : Start?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>Der angezeigte Fehler (leer = keiner).</summary>
    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";

    /// <summary>
    /// Der eingegebene Startwert, wenn der getippte Text eine ganze Zahl im Bereich von <see cref="long"/> ergibt
    /// (<see cref="NumberInput.Read"/>). Null bei leerem oder ungültigem Feld und bei einer Eingabekarte.
    /// </summary>
    public long? Start => StartBox is { } box ? NumberInput.Read(box, long.MinValue, long.MaxValue) : null;

    /// <summary>Zeigt Fehler unter dem Feld (leer = keiner).</summary>
    public void ShowErrors(IReadOnlyList<string> messages)
    {
        _error.Text = string.Join("\n", messages);
        _error.IsVisible = messages.Count > 0;
    }

    /// <summary>Karte für eine Eingabe; <paramref name="value"/> ist der bisherige Wert (sonst der Standardwert).</summary>
    public static InputCard ForPrompt(PromptVariable prompt, string? value, Action changed)
    {
        var box = new TextBox { Text = value ?? prompt.DefaultValue ?? "", HorizontalAlignment = HorizontalAlignment.Stretch };
        if (prompt.Multiline is not null)
        {
            // Mehrzeilige Eingabe mit Zeilenumbruch (DA-064)
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 60;
        }
        box.TextChanged += (_, _) => changed();
        string header = string.IsNullOrWhiteSpace(prompt.Prompt) ? prompt.Name : prompt.Prompt;
        Control editor = PromptEditor(prompt, box);
        var card = new InputCard(prompt, editor, header, PromptDescription(prompt), "", prompt.DefaultValue ?? "") { _box = box };
        AutomationProperties.SetName(box, header);
        return card;
    }

    /// <summary>Karte für den Startwert eines Zählers, der über Text zählt (Smart, Zeichenvorrat).</summary>
    public static InputCard ForTextCounter(CounterVariable counter, string? value, Action changed)
    {
        var box = new TextBox { Text = value ?? counter.StartText ?? counter.Start.ToString(CultureInfo.InvariantCulture), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.TextChanged += (_, _) => changed();
        string header = string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Page_CounterStart, counter.Name);
        return new InputCard(counter, box, header, CounterDescription(counter), "", box.Text ?? "") { _box = box };
    }

    /// <summary>
    /// Das Eingabefeld je Datentyp (DA-063, UI-940/941): Auswahlliste (nur Liste oder mit freier Eingabe), Datum mit
    /// Kalender, Uhrzeit mit Uhrzeitauswahl; der Wert steht immer im Textfeld (Format der Eingabe).
    /// </summary>
    private static Control PromptEditor(PromptVariable prompt, TextBox box)
    {
        var culture = CultureInfo.CurrentCulture;
        if (prompt.Choices.Count > 0)
        {
            var choices = new ComboBox { ItemsSource = prompt.Choices, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = prompt.Choices.FirstOrDefault(c => c == box.Text) };
            choices.SelectionChanged += (_, _) =>
            {
                if (choices.SelectedItem is string chosen) box.Text = chosen;
            };
            box.TextChanged += (_, _) => choices.SelectedItem = prompt.Choices.FirstOrDefault(c => c == box.Text);
            AutomationProperties.SetName(choices, prompt.Name);
            if (prompt.ChoicesOnly)
            {
                box.IsVisible = false;
                return new StackPanel { Children = { choices, box } };
            }
            return new StackPanel { Spacing = 6, Children = { choices, box } };
        }
        switch (prompt.DataType)
        {
            case InputDataType.Date:
            {
                var picker = new CalendarDatePicker { Margin = new(0, 6, 0, 0) };
                if (DateTimeFormat.TryParse(box.Text, prompt.InputFormat, culture, out var current)) picker.SelectedDate = current;
                picker.SelectedDateChanged += (_, _) =>
                {
                    if (picker.SelectedDate is not { } date) return;
                    var format = prompt.InputFormat ?? "d";
                    box.Text = DateTimeFormat.Format(new DateTimeOffset(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified), TimeSpan.Zero), format, culture);
                };
                AutomationProperties.SetName(picker, prompt.Name);
                return new StackPanel { Children = { box, picker } };
            }
            case InputDataType.Time:
            {
                var picker = new TimePicker { Margin = new(0, 6, 0, 0) };
                if (DateTimeFormat.TryParse(box.Text, prompt.InputFormat, culture, out var current)) picker.SelectedTime = current.TimeOfDay;
                picker.SelectedTimeChanged += (_, _) =>
                {
                    if (picker.SelectedTime is not { } time) return;
                    var format = prompt.InputFormat ?? "t";
                    box.Text = DateTimeFormat.Format(new DateTimeOffset(DateTime.Today.Add(time), TimeSpan.Zero), format, culture);
                };
                AutomationProperties.SetName(picker, prompt.Name);
                return new StackPanel { Children = { box, picker } };
            }
            default:
                return box;
        }
    }

    /// <summary>
    /// Karte für den Startwert eines Zählers; <paramref name="value"/> ist der bisherige Wert (sonst
    /// <see cref="CounterVariable.Start"/>). <paramref name="reverted"/> erfährt, wenn das Feld ungültigen Text beim
    /// Verlassen zurückgesetzt hat (Titel der Karte, getippter Text, angezeigter Text).
    /// </summary>
    public static InputCard ForCounter(CounterVariable counter, long? value, Action changed, Action<string, string, string> reverted)
    {
        var box = new NumericUpDown
        {
            Minimum = long.MinValue,
            Maximum = long.MaxValue,
            Increment = 1,
            FormatString = "0",
            Value = value ?? counter.Start,
            Width = 220,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        string header = string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Page_CounterStart, counter.Name);
        NumberInput.Watch(box, changed, (typed, shown) => reverted(header, typed, shown));
        return new InputCard(counter, box, header, CounterDescription(counter), "", (decimal?)counter.Start);
    }

    /// <summary>Beschreibung unter dem Titel: Name (wenn die Frage ein anderer Text ist), Beschreibung und Regeln der Eingabe.</summary>
    internal static string PromptDescription(PromptVariable prompt)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(prompt.Prompt) && prompt.Prompt != prompt.Name) parts.Add(prompt.Name);
        if (!string.IsNullOrWhiteSpace(prompt.Description)) parts.Add(prompt.Description);
        if (prompt.Required) parts.Add(PrintStrings.Print_Page_HintRequired);
        if (prompt.MaxLength is { } max) parts.Add(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Page_HintMaxLength, max));
        // Präfix und Suffix zeigen, was um die Eingabe herum gedruckt wird (DA-062)
        if (!string.IsNullOrEmpty(prompt.Prefix) || !string.IsNullOrEmpty(prompt.Suffix))
            parts.Add(string.Format(CultureInfo.CurrentCulture, DataStrings.Data_Ui_PrintAffixes, prompt.Prefix ?? "", prompt.Suffix ?? ""));
        if (prompt.DataType != InputDataType.Text) parts.Add(Plakette.UI.Designer.DataLabels.DataType(prompt.DataType) + (prompt.InputFormat is { } f ? " (" + f + ")" : ""));
        if (prompt.Allowed == AllowedCharacters.Digits) parts.Add(PrintStrings.Print_Page_HintDigits);
        else if (prompt.Allowed == AllowedCharacters.Alphanumeric) parts.Add(PrintStrings.Print_Page_HintAlphanumeric);
        else if (prompt.Allowed != AllowedCharacters.Any) parts.Add(VariableRules.AllowedName(prompt.Allowed));
        return string.Join(" · ", parts);
    }

    /// <summary>Beschreibung eines Zählers: Beschreibung, Schrittweite, Wiederholung.</summary>
    internal static string CounterDescription(CounterVariable counter)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(counter.Description)) parts.Add(counter.Description);
        parts.Add(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Page_HintStep, counter.Step));
        if (counter.RepeatEach > 1) parts.Add(string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Page_HintRepeat, counter.RepeatEach));
        return string.Join(" · ", parts);
    }
}
