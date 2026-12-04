// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Plakette.Core.Catalog;
using Plakette.Core.Devices;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.UI.PrinterUx;

/// <summary>Wie weit die Abfrage des Druckers im Schritt „Welche Etiketten sind eingelegt?“ ist.</summary>
internal enum LoadedMediaQueryState
{
    /// <summary>Nicht gefragt (der Drucker kann sein Material nicht melden).</summary>
    None,
    /// <summary>Die Abfrage läuft.</summary>
    Asking,
    /// <summary>Der Drucker hat Material gemeldet; es steht zur Bestätigung da.</summary>
    Reported,
    /// <summary>Keine Antwort, Fehler oder Zeit abgelaufen: still nur die Auswahl.</summary>
    Failed,
}

/// <summary>
/// Der Schritt „Welche Etiketten sind eingelegt?“ nach dem Anlegen eines Druckers auf der Seite Drucker: kann der Drucker sein
/// Material melden (<see cref="MediaQuery.CanReport"/>), wird er mit Zeitlimit gefragt und das Ergebnis zur Bestätigung
/// gezeigt; Fehler bleiben still. Darunter stehen die passenden Formate seiner Familie zur Wahl; „Überspringen“ schließt den
/// Schritt. Der Schritt meldet nur die Wahl (<see cref="Chosen"/>); die Seite speichert sie als eingelegte Rolle des
/// Druckers (dieselbe Ablage wie die Druckerkarte und <c>printer_media_set</c>).
/// </summary>
internal sealed class LoadedMediaStep : Border
{
    /// <summary>Höchstdauer der Abfrage, danach gilt sie als gescheitert.</summary>
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(6);

    private readonly PrinterDefinition _printer;
    private readonly PrinterFamily? _family;
    private readonly IReadOnlyList<FamilyFormat> _formats;
    private readonly Dictionary<string, ToggleButton> _chips = new(StringComparer.Ordinal);
    private readonly ComboBox _more = new() { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
    private readonly StackPanel _queryPanel = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _status = PrinterUxUi.Text("", "body");
    private readonly TextBlock _noWidth = PrinterUxUi.Text(PrinterUxStrings.PrinterUx_Loaded_NoWidth, "caption");
    private readonly Button _useReported;
    private readonly Button _skip;
    private MediaReport? _report;
    private FamilyFormat? _matched;
    private bool _closed;
    private bool _syncing;

    /// <summary>Baut den Schritt für <paramref name="printer"/> mit den Formaten aus <paramref name="stocks"/>.</summary>
    public LoadedMediaStep(PrinterDefinition printer, IEnumerable<LabelStock> stocks)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(stocks);
        _printer = printer;
        _family = PrinterFamilies.ForPrinter(printer);
        _formats = _family is null ? [] : NewLabelChooser.FormatsFor(_family, stocks);
        Classes.Add("card");
        Margin = new Thickness(0, 4, 0, 4);

        var stack = new StackPanel();
        var icon = DeviceIcons.Circle(_family?.Type, 36, connection: DeviceIcons.ConnectionOf(printer.Kind));
        icon.VerticalAlignment = VerticalAlignment.Top;
        var title = PrinterUxUi.Text(string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Loaded_Question, printer.Name), "bodyStrong");
        var intro = PrinterUxUi.Text(PrinterUxStrings.PrinterUx_Loaded_Intro, "caption");
        intro.Margin = new Thickness(0, 2, 0, 0);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        head.Children.Add(icon);
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Children = { title, intro } };
        Grid.SetColumn(texts, 1);
        head.Children.Add(texts);
        stack.Children.Add(head);

        // Abfrage: Stand bzw. Ergebnis mit „Übernehmen“
        _useReported = new Button { Content = PrinterUxStrings.PrinterUx_Loaded_UseReported, Margin = new Thickness(0, 6, 8, 0), IsVisible = false };
        _useReported.Classes.Add("accent");
        _useReported.Click += (_, _) => UseReported();
        _noWidth.IsVisible = false;
        _noWidth.Margin = new Thickness(0, 4, 0, 0);
        _queryPanel.Children.Add(_status);
        _queryPanel.Children.Add(_noWidth);
        _queryPanel.Children.Add(_useReported);
        _queryPanel.IsVisible = false;
        stack.Children.Add(_queryPanel);

        // Auswahl der passenden Formate
        if (_formats.Count > 0)
        {
            stack.Children.Add(PrinterUxUi.Heading(PrinterUxStrings.PrinterUx_Loaded_Choose));
            AddChoices(stack);
        }

        _skip = PrinterUxUi.Link(PrinterUxStrings.PrinterUx_Loaded_Skip, back: false);
        _skip.Margin = new Thickness(-6, 8, 0, 0);
        _skip.Click += (_, _) => Close();
        stack.Children.Add(_skip);
        Child = stack;
    }

    /// <summary>Gestaltet wie ein <see cref="Border"/> (Stil „card“ des Themas).</summary>
    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>Gewählt bzw. bestätigt: die eingelegte Rolle zum Speichern.</summary>
    public event Action<LoadedMediaStep, LoadedMedia>? Chosen;

    /// <summary>Der Schritt wurde geschlossen (gewählt oder übersprungen).</summary>
    public event Action<LoadedMediaStep>? Closed;

    /// <summary>Kennung des Druckers.</summary>
    public string PrinterId => _printer.Id;

    /// <summary>Gibt es etwas zu fragen oder zu wählen?</summary>
    public bool HasContent => _formats.Count > 0 || _queryPanel.IsVisible;

    /// <summary>Stand der Abfrage (Tests).</summary>
    internal LoadedMediaQueryState QueryState { get; private set; }

    /// <summary>Die Knöpfe der Formate nach Schlüssel (Tests).</summary>
    internal IReadOnlyDictionary<string, ToggleButton> FormatChips => _chips;

    /// <summary>Die Formate zur Wahl, in der gezeigten Reihenfolge (Tests).</summary>
    internal IReadOnlyList<FamilyFormat> Formats => _formats;

    /// <summary>„Übernehmen“ für die Meldung des Druckers bzw. für das dazu passende, markierte Format (Tests).</summary>
    internal Button UseReportedButton => _useReported;

    /// <summary>Das zur Meldung des Druckers passende Format, das markiert ist und mit „Übernehmen“ gemerkt wird; null = keins.</summary>
    internal FamilyFormat? MatchedFormat => _matched;

    /// <summary>„Weitere Formate“ (Tests).</summary>
    internal ComboBox MoreBox => _more;

    /// <summary>„Überspringen“ (Tests).</summary>
    internal Button SkipButton => _skip;

    /// <summary>Der Text der Abfrage (Tests).</summary>
    internal string StatusText => _queryPanel.IsVisible ? _status.Text ?? "" : "";

    private void AddChoices(StackPanel stack)
    {
        bool all = _family!.Type is DeviceType.TapeLabeler or DeviceType.LabelRoll;
        var row = new WrapPanel();
        foreach (var format in all ? _formats : _formats.Take(NewLabelChooser.MaxFormatChips))
        {
            var chip = PrinterUxUi.Chip(format.Name, format.Name);
            chip.Click += (_, _) => Choose(format);
            _chips[format.Key] = chip;
            row.Children.Add(chip);
        }
        stack.Children.Add(row);
        if (all || _formats.Count <= NewLabelChooser.MaxFormatChips) return;
        foreach (var format in _formats.Skip(NewLabelChooser.MaxFormatChips)) _more.Items.Add(new ComboBoxItem { Content = format.Name, Tag = format });
        _more.PlaceholderText = string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_MoreCount, _more.Items.Count);
        AutomationProperties.SetName(_more, PrinterUxStrings.PrinterUx_Start_More);
        _more.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _more.SelectedItem is ComboBoxItem { Tag: FamilyFormat format }) Choose(format);
        };
        stack.Children.Add(_more);
    }

    /// <summary>
    /// Fragt den Drucker über <paramref name="query"/> (mit <see cref="QueryTimeout"/>) und zeigt das Ergebnis; jeder Fehler
    /// bleibt still, dann gilt nur die Auswahl. Läuft auf dem Thread der Oberfläche weiter.
    /// </summary>
    public async Task AskAsync(Func<PrinterDefinition, CancellationToken, Task<MediaReport>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        QueryState = LoadedMediaQueryState.Asking;
        _status.Text = PrinterUxStrings.PrinterUx_Loaded_Asking;
        _queryPanel.IsVisible = true;
        MediaReport? report = null;
        using var timeout = new CancellationTokenSource(QueryTimeout);
        try
        {
            report = await Task.Run(() => query(_printer, timeout.Token), timeout.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceInformation($"Plakette: eingelegte Etiketten von „{_printer.Name}“ nicht abgefragt: {ex.Message}");
        }
        if (_closed) return;
        ShowReport(report);
    }

    /// <summary>Zeigt eine Meldung des Druckers (null bzw. ohne Material = still nur die Auswahl).</summary>
    internal void ShowReport(MediaReport? report)
    {
        if (report?.Media is not { } media)
        {
            QueryState = LoadedMediaQueryState.Failed;
            _queryPanel.IsVisible = false;
            return;
        }
        _report = report;
        QueryState = LoadedMediaQueryState.Reported;
        _status.Text = string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Loaded_Reported, media.Describe());
        // Das passende Format ist markiert – als Knopf oder in „Weitere Formate“ –, gemerkt wird es aber erst mit dem
        // Bestätigungsknopf daneben (oder der Wahl eines Formats): nichts sieht gewählt aus, ohne gespeichert zu sein
        _matched = _family is not null ? LoadedFormats.Match(_family, _formats, media) : null;
        if (_matched is not null && !_formats.Any(f => f.Key == _matched.Key)) _matched = null;
        // Ohne gemeldete Breite (ZPL) wählt man das Format; die Meldung ergänzt dann das Druckverfahren
        bool confirmMatch = !report.WidthReported && _matched is not null;
        _useReported.Content = confirmMatch
            ? string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Loaded_UseMatch, _matched!.Name)
            : PrinterUxStrings.PrinterUx_Loaded_UseReported;
        AutomationProperties.SetName(_useReported, _useReported.Content as string);
        _useReported.IsVisible = report.WidthReported || _formats.Count == 0 || confirmMatch;
        _noWidth.IsVisible = !report.WidthReported && _formats.Count > 0 && _matched is null;
        _queryPanel.IsVisible = true;
        if (_matched is null) return;
        if (_chips.TryGetValue(_matched.Key, out var chip)) chip.IsChecked = true;
        else if (_more.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is FamilyFormat f && f.Key == _matched.Key) is { } item)
        {
            _syncing = true;
            _more.SelectedItem = item;
            _syncing = false;
        }
        _useReported.Focus();
    }

    /// <summary>Wählt ein Format als eingelegte Rolle (ein gemeldetes Druckverfahren kommt dazu).</summary>
    internal void Choose(FamilyFormat format)
    {
        if (_closed) return;
        Finish(LoadedFormats.ToMedia(format, _report?.Media?.Method));
    }

    /// <summary>
    /// „Übernehmen“: die Meldung des Druckers als eingelegte Rolle; ohne gemeldete Breite das dazu passende, markierte Format
    /// (mit dem gemeldeten Druckverfahren).
    /// </summary>
    internal void UseReported()
    {
        if (_closed || _report?.Media is not { } media) return;
        if (!_report.WidthReported && _matched is { } matched) Choose(matched);
        else Finish(media);
    }

    private void Finish(LoadedMedia media)
    {
        Chosen?.Invoke(this, media);
        Close();
    }

    /// <summary>Schließt den Schritt ohne Wahl.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        IsVisible = false;
        Closed?.Invoke(this);
    }
}
