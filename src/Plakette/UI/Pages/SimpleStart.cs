// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Plakette.Core.Devices;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.PrinterUx;

namespace Plakette.UI.Pages;

/// <summary>
/// Die Seite Start in der einfachen Ansicht: „Drucker einrichten“, solange kein echter Drucker eingerichtet ist (dann ein
/// allgemeines Etikett), und sonst „Neues Etikett“ für den aktuellen Drucker mit einem Klick – mit einer kleinen
/// Formatauswahl nur für diesen Drucker, in der das Format der geladenen Rolle vorn steht und vorgewählt ist. „Anderer
/// Drucker oder anderes Format“ führt zur vollständigen Auswahl „Für welchen Drucker?“ (<see cref="OtherRequested"/>).
/// Öffnen, Import und „Zuletzt verwendet“ stellt die Seite selbst.
/// </summary>
internal sealed class SimpleStart
{
    /// <summary>Höchstzahl der Formate als Knopf in der einfachen Ansicht.</summary>
    internal const int MaxFormatChips = 6;

    /// <summary>Symbol „Drucker“ der Symbolschrift (wie „Drucker einrichten“ auf der Seite Drucken).</summary>
    private const string PrinterGlyph = "";

    /// <summary>Symbol „Hinzufügen“ der Symbolschrift (wie „Etikett anlegen“).</summary>
    private const string AddGlyph = "";

    private readonly AppState _state;
    private readonly StackPanel _setupHost;
    private readonly StackPanel _newHost;
    private readonly Dictionary<string, ToggleButton> _chips = new(StringComparer.Ordinal);
    private TextBlock _formatText = null!;

    /// <summary>Baut die Karten in <paramref name="setupHost"/> („Drucker einrichten“) und <paramref name="newHost"/> („Neues Etikett“).</summary>
    public SimpleStart(AppState state, StackPanel setupHost, StackPanel newHost)
    {
        _state = state;
        _setupHost = setupHost;
        _newHost = newHost;

        SetupButton = new Button { Classes = { "accent" }, VerticalAlignment = VerticalAlignment.Center };
        SetupButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = PrinterGlyph, Classes = { "glyph" } }, new TextBlock { Text = PrinterStrings.Printers_SetUp, VerticalAlignment = VerticalAlignment.Center } },
        };
        AutomationProperties.SetName(SetupButton, PrinterStrings.Printers_SetUp);
        SetupButton.Click += (_, _) => _state.RequestPage("drucker");
        SetupCard = new SettingCard
        {
            Glyph = PrinterGlyph,
            Header = PageStrings.Page_Start_Simple_SetupTitle,
            Description = PageStrings.Page_Start_Simple_SetupText,
            Content = SetupButton,
        };
        _setupHost.Children.Add(SetupCard);

        CreateButton = new Button { Classes = { "accent" }, Padding = new Thickness(20, 10), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        CreateButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = AddGlyph, Classes = { "glyph" } }, new TextBlock { Text = PageStrings.Page_Start_Simple_Create, VerticalAlignment = VerticalAlignment.Center } },
        };
        AutomationProperties.SetName(CreateButton, PageStrings.Page_Start_Simple_Create);
        CreateButton.Click += (_, _) => Ui.Run(_state, async () =>
        {
            if (await CreateAsync()) _state.RequestPage("designer");
        }, Strings.App_Command_New);
        OtherLink = PrinterUxUi.Link(PageStrings.Page_Start_Simple_Other, back: false);
        OtherLink.Margin = new Thickness(-6, 8, 0, 0);
        OtherLink.HorizontalAlignment = HorizontalAlignment.Left;
        OtherLink.Click += (_, _) => OtherRequested?.Invoke();
        Refresh();
    }

    // ================= Zustand (auch für Tests) =================

    /// <summary>„Anderer Drucker oder anderes Format“ wurde gewählt.</summary>
    public event Action? OtherRequested;

    /// <summary>Karte „Drucker einrichten“.</summary>
    internal SettingCard SetupCard { get; }

    /// <summary>Knopf „Drucker einrichten“.</summary>
    internal Button SetupButton { get; }

    /// <summary>Die Karte „Neues Etikett“.</summary>
    internal Border NewCard { get; private set; } = null!;

    /// <summary>„Neues Etikett anlegen“.</summary>
    internal Button CreateButton { get; }

    /// <summary>„Anderer Drucker oder anderes Format“.</summary>
    internal Button OtherLink { get; }

    /// <summary>Der Drucker, für den das neue Etikett gedacht ist; null = keiner eingerichtet.</summary>
    public PrinterDefinition? Printer { get; private set; }

    /// <summary>Die Familie des Druckers; null ohne Drucker.</summary>
    public PrinterFamily? Family { get; private set; }

    /// <summary>Das gewählte Format; null = Größe wie zuletzt angelegt.</summary>
    public FamilyFormat? Format { get; private set; }

    /// <summary>Das Format der geladenen Rolle des Druckers (vorn in der Auswahl und vorgewählt); null = keine gemerkt.</summary>
    public FamilyFormat? LoadedFormat { get; private set; }

    /// <summary>Ist <see cref="Format"/> das der geladenen Rolle des Druckers?</summary>
    public bool FromLoadedMedia => LoadedFormat is { } loaded && Format?.Key == loaded.Key;

    /// <summary>Die Knöpfe der Formate nach Schlüssel (leer ohne Drucker oder ohne passende Formate).</summary>
    internal IReadOnlyDictionary<string, ToggleButton> FormatChips => _chips;

    /// <summary>Die Zeile mit Format bzw. Größe unter dem Druckernamen.</summary>
    internal string FormatText => _formatText.Text ?? "";

    // ================= Auswahl =================

    /// <summary>Ist ein echter Drucker eingerichtet (keine Datei und keine Gruppe)?</summary>
    internal static bool HasRealPrinter(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Printers.Any(p => p.Kind is not (PrinterKind.File or PrinterKind.Group));
    }

    /// <summary>
    /// Der Drucker für ein neues Etikett: der unter „Neue Etiketten“ eingestellte, sonst der Standarddrucker, sonst der erste
    /// eingerichtete – jeweils nur einer mit bekannter Familie (keine Gruppe); null = keiner. Solange kein echter Drucker
    /// eingerichtet ist (<see cref="HasRealPrinter"/>), gilt auch ein Datei-Drucker (z. B. der Demo-Drucker) nicht: dann steht
    /// über „Drucker einrichten“ kein „Für …“, sondern ein allgemeines Etikett.
    /// </summary>
    internal static PrinterDefinition? CurrentPrinter(PlaketteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!HasRealPrinter(settings)) return null;
        var usable = settings.Printers.Where(p => PrinterFamilies.ForPrinter(p) is not null).ToList();
        PrinterDefinition? ById(string? id) => id is null ? null : usable.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        return ById(settings.NewLabelPrinterId) ?? ById(settings.DefaultPrinterId) ?? usable.FirstOrDefault();
    }

    private static string Mm(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    // ================= Aufbau =================

    /// <summary>
    /// Baut beide Karten nach den Einstellungen neu (eingerichtete Drucker, geladene Rolle). Eine eigene Formatwahl bleibt,
    /// solange Drucker und eingelegte Rolle dieselben sind.
    /// </summary>
    public void Refresh()
    {
        var settings = _state.Settings;
        var (previousPrinter, previousKey, previousLoaded) = (Printer?.Id, Format?.Key, LoadedFormat?.Key);
        SetupCard.IsVisible = !HasRealPrinter(settings);
        Printer = CurrentPrinter(settings);
        Family = Printer is null ? null : PrinterFamilies.ForPrinter(Printer);
        _chips.Clear();
        Format = null;
        LoadedFormat = null;

        var stack = new StackPanel();
        stack.Children.Add(PrinterUxUi.Text(PageStrings.Page_Start_NewTitle, "subtitle"));

        var icon = DeviceIcons.Circle(Family?.Type, 44, connection: Printer is null ? ConnectionKinds.None : DeviceIcons.ConnectionOf(Printer.Kind));
        icon.VerticalAlignment = VerticalAlignment.Center;
        var name = PrinterUxUi.Text(Printer is null ? PageStrings.Page_Start_Simple_General
            : string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_Simple_For, Printer.Name), "bodyStrong");
        _formatText = PrinterUxUi.Text("", "caption");
        _formatText.Margin = new Thickness(0, 2, 0, 0);
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, _formatText } };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 12, 0, 0) };
        row.Children.Add(icon);
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);
        stack.Children.Add(row);

        if (Printer is { } printer && Family is { } family)
        {
            var formats = NewLabelChooser.FormatsFor(family, _state.Stocks.Entries);
            // Vorgewählt: das Format der eingelegten Rolle – dieselbe Vorwahl je Drucker wie in der vollständigen Auswahl,
            // im Assistenten und bei Strg+N (AppState.LoadedFormat); es steht vorn, die anderen Formate bleiben wählbar
            LoadedFormat = _state.LoadedFormat(printer);
            List<FamilyFormat> shown;
            FamilyFormat? preferred;
            if (LoadedFormat is { } loaded)
            {
                preferred = loaded;
                shown = [loaded, .. formats.Where(f => f.Key != loaded.Key).Take(MaxFormatChips - 1)];
            }
            else
            {
                preferred = NewLabelChooser.DefaultFormat(family, formats);
                shown = [.. formats.Take(MaxFormatChips)];
                if (preferred is not null && !shown.Contains(preferred)) shown = [preferred, .. formats.Where(f => f != preferred).Take(MaxFormatChips - 1)];
            }
            if (shown.Count > 0)
            {
                stack.Children.Add(PrinterUxUi.Heading(PageStrings.Page_Start_Simple_Format));
                var chips = new WrapPanel();
                foreach (var format in shown)
                {
                    bool isLoaded = format.Key == LoadedFormat?.Key;
                    var text = isLoaded ? string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Start_LoadedName, format.Name) : format.Name;
                    var chip = PrinterUxUi.Chip(text, text);
                    chip.Click += (_, _) => Select(format);
                    _chips[format.Key] = chip;
                    chips.Children.Add(chip);
                }
                stack.Children.Add(chips);
            }
            Format = preferred;
            if (previousKey is not null && previousPrinter == printer.Id && previousLoaded == LoadedFormat?.Key
                && shown.FirstOrDefault(f => f.Key == previousKey) is { } kept)
                Format = kept;
        }

        foreach (var reused in new Control[] { CreateButton, OtherLink })
            if (reused.Parent is Panel panel) panel.Children.Remove(reused);
        stack.Children.Add(CreateButton);
        stack.Children.Add(OtherLink);
        NewCard = new Border { Child = stack };
        NewCard.Classes.Add("hero");
        _newHost.Children.Clear();
        _newHost.Children.Add(NewCard);
        Select(Format);
    }

    /// <summary>Wählt ein Format (null = Größe wie zuletzt angelegt) und zeigt es an.</summary>
    public void Select(FamilyFormat? format)
    {
        Format = format;
        foreach (var (key, chip) in _chips) chip.IsChecked = format is not null && key == format.Key;
        if (format is null)
        {
            var settings = _state.Settings;
            _formatText.Text = string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_SizeMm, Mm(settings.NewLabelWidthMm), Mm(settings.NewLabelHeightMm));
        }
        else
        {
            _formatText.Text = FromLoadedMedia ? string.Format(CultureInfo.CurrentCulture, PageStrings.Page_Start_Simple_Loaded, format.Name) : format.Name;
        }
    }

    // ================= Anlegen =================

    /// <summary>
    /// Legt das Etikett an (nach Rückfrage bei ungespeicherten Änderungen): für den Drucker über
    /// <see cref="AppState.NewForPrinterAsync(PrinterDefinition, FamilyFormat?)"/> wie „Etikett anlegen“ der vollständigen
    /// Auswahl, ohne Drucker in der zuletzt angelegten Größe; false, wenn nichts angelegt wurde.
    /// </summary>
    public Task<bool> CreateAsync()
    {
        var settings = _state.Settings;
        if (Printer is not { } printer || Family is null)
            return _state.NewAsync(new LabelSetup { WidthMm = settings.NewLabelWidthMm, HeightMm = settings.NewLabelHeightMm, Dpi = settings.NewLabelDpi });
        return _state.NewForPrinterAsync(printer, Format);
    }
}
