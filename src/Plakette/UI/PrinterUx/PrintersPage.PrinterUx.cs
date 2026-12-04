// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Plakette.Core.Devices;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Resources;
using Plakette.UI.PrinterUx;
using Plakette.UI.Printers;

namespace Plakette.UI.Pages;

/// <summary>
/// Spezifikation 0.3 §7 C15 Nr. 3: „Drucker hinzufügen“ mit Kacheln je Druckerart, die erklären, wie verbunden wird und was
/// Plakette dafür braucht; der nächste Netzwerkdrucker, der danach von Hand hinzugefügt wird, bekommt Sprache und Profil
/// der gewählten Familie (danach ist die Wahl aufgehoben). Nach dem Hinzufügen bzw. aus der Suche zeigt ein Hinweis unter
/// der Liste, was erkannt und gesetzt wurde.
/// </summary>
public partial class PrintersPage
{
    private readonly TileGrid _guideTiles = new() { MinTileWidth = 230 };
    private readonly Dictionary<DeviceType, Button> _guideTypeTiles = [];
    private readonly Border _guidePanel = new() { IsVisible = false, Margin = new Thickness(0, 8, 0, 4) };
    private readonly Border _addedHint = new() { IsVisible = false, Margin = new Thickness(0, 4, 0, 4), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10) };
    private readonly TextBlock _addedHintText = PrinterUxUi.Text("", "body");
    private readonly ContentControl _addedHintIcon = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Top };

    /// <summary>Die für „Drucker hinzufügen“ gewählte Familie; null = keine (Tests).</summary>
    internal PrinterFamily? GuideFamily { get; private set; }

    /// <summary>Die Kacheln der Druckerarten unter „Drucker hinzufügen“ (Tests).</summary>
    internal IReadOnlyDictionary<DeviceType, Button> GuideTiles => _guideTypeTiles;

    /// <summary>Die Erklärung zur gewählten Druckerart (Tests).</summary>
    internal Border GuidePanel => _guidePanel;

    /// <summary>Der Hinweis nach dem Hinzufügen (Tests).</summary>
    internal Border AddedHint => _addedHint;

    /// <summary>Der Text des Hinweises nach dem Hinzufügen (Tests).</summary>
    internal string AddedHintText => _addedHintText.Text ?? "";

    /// <summary>Öffnet die Übersicht „Unterstützte Drucker“ (Tests ersetzen das Fenster).</summary>
    internal Func<Task>? ShowOverview { get; set; }

    /// <summary>
    /// Darf und kann der neue Drucker nach seinem Material gefragt werden? Standard: <see cref="MediaQuery.CanReport"/> und
    /// keine Sperre durch Sperrliste bzw. Freigabeliste. Tests ersetzen es (nie ein echter Drucker).
    /// </summary>
    internal Func<PrinterDefinition, bool>? CanQueryMedia { get; set; }

    /// <summary>Fragt den Drucker nach dem Material (Standard: <see cref="MediaQuery.QueryAsync"/>; Tests: Fake-Drucker).</summary>
    internal Func<PrinterDefinition, CancellationToken, Task<MediaReport>>? QueryMedia { get; set; }

    /// <summary>Der Schritt „Welche Etiketten sind eingelegt?“ nach dem Anlegen; null = keiner (Tests).</summary>
    internal LoadedMediaStep? MediaStep { get; private set; }

    /// <summary>Die laufende Abfrage des Schritts (Tests warten darauf); null = keine.</summary>
    internal Task? MediaStepQuery { get; private set; }

    private void InitPrinterUx()
    {
        // Hinweis nach dem Hinzufügen: unter der Liste, wo die neue Karte erscheint
        var close = new Button { Content = DeviceIcons.Outline("M7 7 L17 17 M17 7 L7 17", 12, "TextFillColorSecondaryBrush", 2), Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Top };
        close.Classes.Add("ghost");
        AutomationProperties.SetName(close, PrinterUxStrings.PrinterUx_Added_Close);
        ToolTip.SetTip(close, PrinterUxStrings.PrinterUx_Added_Close);
        close.Click += (_, _) => _addedHint.IsVisible = false;
        _addedHintText.Margin = new Thickness(12, 2, 8, 0);
        var hintGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        hintGrid.Children.Add(_addedHintIcon);
        Grid.SetColumn(_addedHintText, 1);
        hintGrid.Children.Add(_addedHintText);
        Grid.SetColumn(close, 2);
        hintGrid.Children.Add(close);
        _addedHint.Child = hintGrid;
        _addedHint.SetResource(Border.BackgroundProperty, "SystemFillColorSuccessBackgroundBrush");
        AddedHintHost.Children.Add(_addedHint);

        // Kacheln je Druckerart mit Erklärung
        AddGuideHost.Children.Add(PrinterUxUi.Text(PrinterUxStrings.PrinterUx_Add_Intro, "caption"));
        foreach (var type in PrinterFamilies.Types)
        {
            var families = PrinterFamilies.All.Where(f => f.Type == type).ToList();
            var tile = PrinterUxUi.Tile(type, PrinterFamilies.TypeName(type), string.Join(", ", families.Select(f => f.ManufacturerName).Distinct()), null,
                families[0].Media);
            tile.Click += (_, _) =>
            {
                // Zweiter Klick auf die gewählte Kachel: Wahl aufheben
                if (GuideFamily?.Type == type) ClearGuide();
                else ChooseGuideType(type);
            };
            _guideTypeTiles[type] = tile;
            _guideTiles.Children.Add(tile);
        }
        _guideTiles.Margin = new Thickness(0, 8, 0, 0);
        AddGuideHost.Children.Add(_guideTiles);
        var overview = PrinterUxUi.Link(PrinterUxStrings.PrinterUx_Overview_Open, back: false);
        overview.Margin = new Thickness(-6, 6, 0, 0);
        overview.Click += (_, _) => Ui.Run(_state, ShowOverview ?? (() => SupportedPrintersWindow.ShowAsync(this, _state)), PrinterUxStrings.PrinterUx_Overview_Title);
        AddGuideHost.Children.Add(overview);
        _guidePanel.Classes.Add("card");
        AddGuideHost.Children.Add(_guidePanel);
        // Verborgene Seiten hängen nicht im Baum: wer die Seite verlässt, hat nur geschaut
        DetachedFromVisualTree += (_, _) => ClearGuide();
    }

    /// <summary>Wählt eine Druckerart unter „Drucker hinzufügen“ (die erste Familie dieser Art).</summary>
    internal void ChooseGuideType(DeviceType type) => ChooseGuideFamily(PrinterFamilies.All.First(f => f.Type == type));

    /// <summary>Wählt eine Familie und zeigt, wie sie angeschlossen wird.</summary>
    internal void ChooseGuideFamily(PrinterFamily family)
    {
        GuideFamily = family;
        foreach (var (type, tile) in _guideTypeTiles)
        {
            if (type == family.Type) tile.Classes.Add("selected");
            else tile.Classes.Remove("selected");
        }
        var stack = new StackPanel();
        stack.Children.Add(PrinterUxUi.FamilyHeader(family));
        var siblings = PrinterFamilies.All.Where(f => f.Type == family.Type).ToList();
        if (siblings.Count > 1)
        {
            stack.Children.Add(PrinterUxUi.Heading(PrinterUxStrings.PrinterUx_Start_FamilyChoice));
            var row = new WrapPanel();
            foreach (var sibling in siblings)
            {
                var chip = PrinterUxUi.Chip(sibling.DisplayName, sibling.DisplayName);
                chip.IsChecked = sibling == family;
                chip.Click += (_, _) => ChooseGuideFamily(sibling);
                row.Children.Add(chip);
            }
            stack.Children.Add(row);
        }
        stack.Children.Add(PrinterUxUi.Heading(PrinterUxStrings.PrinterUx_Add_HowTo));
        stack.Children.Add(PrinterUxUi.Text(family.SetupText, "body"));
        var connections = PrinterUxUi.Text(string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Add_Connections, family.ConnectionText), "caption");
        connections.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(connections);
        if (family.Connections.HasFlag(ConnectionKinds.Network))
        {
            var profile = family.DefaultProfile;
            var network = PrinterUxUi.Text(string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Add_NetworkPreset,
                PrinterLanguages.DisplayName(profile.Language), profile.DisplayName), "caption");
            network.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(network);
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (family.Connections.HasFlag(ConnectionKinds.SystemQueue)) buttons.Children.Add(GuideButton(PrinterUxStrings.PrinterUx_Add_GoSystem, ConnectionKinds.SystemQueue, QueueBox));
        if (family.Connections.HasFlag(ConnectionKinds.Network)) buttons.Children.Add(GuideButton(PrinterUxStrings.PrinterUx_Add_GoNetwork, ConnectionKinds.Network, HostBox));
        if (family.Connections.HasFlag(ConnectionKinds.File)) buttons.Children.Add(GuideButton(PrinterUxStrings.PrinterUx_Add_GoFile, ConnectionKinds.File, PathBox));
        stack.Children.Add(buttons);
        _guidePanel.Child = stack;
        _guidePanel.IsVisible = true;
    }

    /// <summary>Ein Knopf, der zum Feld eines Anschlusses springt (mit dem Symbol des Anschlusses, C16c).</summary>
    private static Button GuideButton(string text, ConnectionKinds connection, Control target)
    {
        var content = DeviceIcons.WithText(DeviceIcons.Create(connection, 16), text, "body");
        var button = new Button { Content = content, Margin = new Thickness(0, 0, 8, 6) };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) =>
        {
            target.BringIntoView();
            target.Focus();
        };
        return button;
    }

    /// <summary>
    /// Ein von Hand eingegebener Netzwerkdrucker bekommt Sprache, Standardprofil und eine Auflösung dieses Profils von der
    /// gewählten Familie (falls sie über das Netz angeschlossen wird; Brother QL z. B. nur 300 dpi); alles andere bleibt, wie
    /// Erkennung bzw. Suche es gesetzt haben.
    /// </summary>
    private PrinterDefinition WithGuideFamily(PrinterDefinition printer, bool manual)
    {
        if (!manual || printer.Kind != PrinterKind.Network || GuideFamily is not { } family || !family.Connections.HasFlag(ConnectionKinds.Network)) return printer;
        var profile = family.DefaultProfile;
        return WithProfileDpi(printer with { Language = profile.Language, ProfileId = profile.Id });
    }

    /// <summary>
    /// Gibt einem neuen Drucker mit Profil eine Auflösung dieses Profils, falls seine (Standard 203 dpi) dort fehlt – für
    /// jeden Weg des Hinzufügens (Warteschlange nach Treiber, Suche im Netz, Wahl unter „Drucker hinzufügen“): Brother QL
    /// z. B. druckt nur mit 300 dpi, sonst bekäme ein neues Etikett für ihn sofort den Hinweis „falsche Auflösung“. Eine
    /// Auflösung, die Etiketten nicht haben können (P-touch 180 dpi), bleibt beim Standard.
    /// </summary>
    internal static PrinterDefinition WithProfileDpi(PrinterDefinition printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (printer.Kind == PrinterKind.Group || printer.ProfileId is null) return printer;
        var resolutions = PrinterProfiles.For(printer).Resolutions;
        if (resolutions.Contains(printer.Dpi)) return printer;
        return printer with { Dpi = resolutions.FirstOrDefault(Units.SupportedDpi.Contains, printer.Dpi) };
    }

    /// <summary>
    /// Hebt die Wahl unter „Drucker hinzufügen“ auf (nach einem geführten Hinzufügen, beim Verlassen der Seite, beim zweiten
    /// Klick auf die gewählte Kachel): spätere Netzwerkdrucker bekommen wieder den Vorschlag der Erkennung bzw. ZPL.
    /// </summary>
    internal void ClearGuide()
    {
        GuideFamily = null;
        foreach (var tile in _guideTypeTiles.Values) tile.Classes.Remove("selected");
        _guidePanel.Child = null;
        _guidePanel.IsVisible = false;
    }

    /// <summary>
    /// Zeigt unter der Liste, was beim Hinzufügen erkannt bzw. gesetzt wurde (Spezifikation 0.3 §7 C15 Nr. 3), z. B. „Brother
    /// P-touch erkannt – Sprache Brother P-touch-Raster und Profil PT-P710BT gesetzt“.
    /// </summary>
    private void ShowAdded(PrinterDefinition printer, bool guided)
    {
        var family = PrinterFamilies.ForPrinter(printer);
        _addedHintText.Text = AddedText(printer, family, guided);
        _addedHintIcon.Content = DeviceIcons.Circle(family?.Type, 36, connection: DeviceIcons.ConnectionOf(printer.Kind));
        _addedHint.IsVisible = true;
        // Die Familie gilt für genau einen Drucker: der nächste von Hand eingegebene bekommt wieder den Vorschlag
        if (guided) ClearGuide();
        _addedHint.BringIntoView();
    }

    /// <summary>
    /// Zeigt nach dem Anlegen unter dem Hinweis den Schritt „Welche Etiketten sind eingelegt?“: wo der Drucker sein Material
    /// meldet, wird er gefragt (<paramref name="ask"/>), sonst bzw. zusätzlich stehen die passenden Formate zur Wahl. Die Wahl
    /// wird die eingelegte Rolle des Druckers (wie auf der Druckerkarte).
    /// </summary>
    private void ShowMediaStep(PrinterDefinition printer, bool ask)
    {
        CloseMediaStep();
        if (printer.Kind == PrinterKind.Group) return;
        var step = new LoadedMediaStep(printer, _state.Stocks.Entries);
        bool query = ask && (CanQueryMedia ?? DefaultCanQueryMedia)(printer);
        if (!query && !step.HasContent) return;
        step.Chosen += (s, media) => SaveLoadedMedia(s.PrinterId, media);
        step.Closed += s =>
        {
            AddedHintHost.Children.Remove(s);
            if (ReferenceEquals(MediaStep, s)) MediaStep = null;
        };
        MediaStep = step;
        AddedHintHost.Children.Add(step);
        MediaStepQuery = query ? step.AskAsync(QueryMedia ?? DefaultQueryMedia) : null;
    }

    private void CloseMediaStep()
    {
        MediaStep?.Close();
        MediaStepQuery = null;
    }

    private bool DefaultCanQueryMedia(PrinterDefinition printer) =>
        Devices.DeviceSettings.Restrictions(_state.Settings).Check(printer) is null && MediaQuery.CanReport(printer, _state.Platform());

    private Task<MediaReport> DefaultQueryMedia(PrinterDefinition printer, CancellationToken ct) => MediaQuery.QueryAsync(printer, _state.Platform(), ct);

    /// <summary>Merkt die eingelegte Rolle des Druckers (dieselbe Ablage wie die Druckerkarte) und meldet es.</summary>
    private void SaveLoadedMedia(string id, LoadedMedia media)
    {
        if (PrinterSetup.Find(_state.Settings, id) is not { } printer) return;
        if (Save(s => s with { Printers = [.. s.Printers.Select(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) ? p with { LoadedMedia = LoadedMedia.Normalize(media) } : p)] }))
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, PrinterUxStrings.PrinterUx_Loaded_Saved, printer.Name, media.Describe()));
    }

    /// <summary>
    /// Nur <c>--screenshots</c>: der Schritt „Welche Etiketten sind eingelegt?“ für den Drucker <paramref name="id"/> mit der
    /// Meldung <paramref name="report"/>, als hätte er geantwortet (es wird nichts gefragt).
    /// </summary>
    internal void ShowMediaStepForScreenshot(string id, MediaReport report)
    {
        if (PrinterSetup.Find(_state.Settings, id) is not { } printer) return;
        ShowMediaStep(printer, ask: false);
        MediaStep?.ShowReport(report);
    }

    /// <summary>Nur <c>--screenshots</c>: der Hinweis, als wäre der Drucker <paramref name="id"/> eben hinzugefügt worden.</summary>
    internal void ShowAddedForScreenshot(string id)
    {
        if (PrinterSetup.Find(_state.Settings, id) is { } printer) ShowAdded(printer, guided: false);
    }

    /// <summary>Rollt so, dass der Hinweis nach dem Hinzufügen und „Drucker hinzufügen“ oben stehen (Screenshots).</summary>
    internal void ScrollToAdd()
    {
        if (Scroller.Content is Visual content && AddedHintHost.TranslatePoint(new Point(0, 0), content) is { } at)
            Scroller.Offset = new Vector(0, Math.Max(0, at.Y - 8));
    }

    /// <summary>Der Text des Hinweises nach dem Hinzufügen.</summary>
    internal static string AddedText(PrinterDefinition printer, PrinterFamily? family, bool guided)
    {
        string language = PrinterLanguages.DisplayName(printer.Language);
        string profile = PrinterProfiles.For(printer).DisplayName;
        string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
        if (guided && family is not null) return Format(PrinterUxStrings.PrinterUx_Added_Guided, printer.Name, family.DisplayName, language, profile);
        // Erkannt: ein Profil oder eine eigene Sprache wurde vorgeschlagen (ohne Beleg bleibt es beim Standard)
        bool recognized = printer.Kind != PrinterKind.File && (printer.ProfileId is not null || PrinterLanguages.Fixed(printer) is not null);
        if (recognized && family is not null) return Format(PrinterUxStrings.PrinterUx_Added_Recognized, family.DisplayName, language, profile);
        if (printer.Kind == PrinterKind.File) return Format(PrinterUxStrings.PrinterUx_Added_File, printer.Name, language);
        return Format(PrinterUxStrings.PrinterUx_Added_Default, printer.Name, language);
    }
}
