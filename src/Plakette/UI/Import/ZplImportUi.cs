// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Zpl;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Import;

/// <summary>
/// Oberfläche des ZPL-Imports (B12, Kapitel 14 IC-621 … IC-629): Karte „Druckdaten übernehmen“ auf der Startseite mit der
/// Auflösung der Datei, Mitschnitt-Assistent und das Fenster mit dem Import-Bericht (nach jedem Import mit Angenähertem oder
/// Fehlendem, auch über „Öffnen mit“).
/// </summary>
internal static class ZplImportUi
{
    /// <summary>Baut die Karte in <paramref name="host"/> und zeigt nach jedem Import den Bericht, solange <paramref name="page"/> lebt.</summary>
    public static void AttachStart(Control page, AppState state, Panel host)
    {
        ArgumentNullException.ThrowIfNull(state);
        var dpi = DpiBox();
        var choose = Options.OptionsBuilder.Button("", ZplImportStrings.ZplImport_Start_Choose, () => Ui.Run(state, async () =>
        {
            if (await ChooseAsync(state, Settings(dpi))) state.RequestPage("designer");
        }, ZplImportStrings.ZplImport_Start_Title));
        choose.Name = "ZplImportChoose";
        var capture = Options.OptionsBuilder.Button("", ZplImportStrings.ZplImport_Start_Capture, () =>
        {
            var window = new CaptureWindow(state, Settings(dpi));
            if (TopLevel.GetTopLevel(page) is Window owner && owner.IsVisible) window.Show(owner);
            else window.Show();
        });
        capture.Name = "ZplImportCapture";
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var dpiCell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var dpiLabel = new TextBlock { Text = ZplImportStrings.ZplImport_Start_Dpi, VerticalAlignment = VerticalAlignment.Center };
        dpiLabel.Classes.Add("caption");
        dpiCell.Children.Add(dpiLabel);
        dpiCell.Children.Add(dpi);
        row.Children.Add(dpiCell);
        row.Children.Add(choose);
        row.Children.Add(capture);
        host.Children.Add(new SettingCard
        {
            Name = "ZplImportCard",
            Glyph = "",
            Header = ZplImportStrings.ZplImport_Start_Title,
            Description = ZplImportStrings.ZplImport_Start_Text,
            Content = row,
        });
        void Show(ImportResult result) => ShowReport(page, result);
        page.WhileAttached(() => state.Imported += Show, () => state.Imported -= Show);
    }

    /// <summary>Auswahl der Auflösung (ZPL nennt sie nicht).</summary>
    internal static ComboBox DpiBox()
    {
        var box = new ComboBox { Name = "ZplImportDpi", Width = 120 };
        foreach (int value in Units.SupportedDpi)
            box.Items.Add(new ComboBoxItem { Content = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Start_DpiValue, value), Tag = value });
        box.SelectedIndex = 0;
        Avalonia.Automation.AutomationProperties.SetName(box, ZplImportStrings.ZplImport_Start_Dpi);
        return box;
    }

    /// <summary>Einstellungen des Importers aus der Auswahl.</summary>
    internal static Dictionary<string, string> Settings(ComboBox dpi) => new(StringComparer.OrdinalIgnoreCase)
    {
        [ZplImporter.DpiSetting] = (dpi.SelectedItem is ComboBoxItem { Tag: int value } ? value : ZplImporter.DefaultDpi).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Datei wählen (ZPL-Dateien) und übernehmen, nach Rückfrage bei ungespeicherten Änderungen.</summary>
    private static async Task<bool> ChooseAsync(AppState state, IReadOnlyDictionary<string, string> settings)
    {
        if (!await state.ConfirmLeaveAsync()) return false;
        if (state.Storage?.Invoke() is not { CanOpen: true } storage)
        {
            state.Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
            return false;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = ZplImportStrings.ZplImport_Start_Title,
            AllowMultiple = false,
            // C18: auch die Druckdaten der übrigen Sprachen (EPL2, CPCL, TSPL, DPL, SBPL, cab JScript) – sie bekommen die gewählte Auflösung
            FileTypeFilter = [new FilePickerFileType(ZplImportStrings.ZplImport_FileType) { Patterns = ["*.zpl", "*.prn", "*.txt"] }, OtherPrinterData(), FilePickerFileTypes.All],
        });
        if (files.Count == 0) return false;
        if (files[0].TryGetLocalPath() is not { } path)
        {
            state.Report(NoticeKind.Warning, Strings.App_Document_NoLocalPath);
            return false;
        }
        return await state.ImportFileAsync(path, settings);
    }

    /// <summary>Filter für die Druckdaten der übrigen Sprachen (C18a/C18b): die Endungen aller angemeldeten Importer für Druckdaten.</summary>
    internal static FilePickerFileType OtherPrinterData() => new(PrinterImportStrings.PrinterImport_Ui_FileType)
    {
        Patterns = [.. PlaketteModules.Current.Importers.Where(importer => importer is Core.Import.Printer.PrinterDataImporter or Core.Import.PrinterCode.PrinterCodeImporter)
            .SelectMany(importer => importer.Extensions).Distinct(StringComparer.OrdinalIgnoreCase).Select(extension => "*" + extension)],
    };

    /// <summary>Der zuletzt gezeigte Bericht (für <see cref="ShowReportOnce"/>; schwach gehalten).</summary>
    private static readonly WeakReference<ImportReport?> s_lastShown = new(null);

    /// <summary>Zeigt den Bericht, wenn etwas angenähert oder nicht übernommen wurde.</summary>
    internal static ImportReportWindow? ShowReport(Control page, ImportResult result)
    {
        var report = result.Report;
        if (report.Count(ImportOutcome.Approximated) + report.Count(ImportOutcome.Missing) == 0) return null;
        s_lastShown.SetTarget(report);
        var window = new ImportReportWindow(report, AppState.MessagesFor(report));
        if (TopLevel.GetTopLevel(page) is Window owner && owner.IsVisible) window.Show(owner);
        else window.Show();
        return window;
    }

    /// <summary>
    /// Wie <see cref="ShowReport"/>, aber nichts, wenn genau dieser Bericht eben schon gezeigt wurde (z. B. von der Karte der
    /// Startseite, die jeden Import meldet, solange sie im Baum hängt).
    /// </summary>
    internal static ImportReportWindow? ShowReportOnce(Control page, ImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (s_lastShown.TryGetTarget(out var shown) && ReferenceEquals(shown, result.Report)) return null;
        return ShowReport(page, result);
    }

    /// <summary>Fenster im Stil der übrigen Dialoge.</summary>
    internal static void Style(Window window)
    {
        window.SetResource(TemplatedControl.BackgroundProperty, "ApplicationBackgroundBrush");
        window.SetResource(TemplatedControl.FontFamilyProperty, "UiFont");
        window.SetResource(TemplatedControl.ForegroundProperty, "TextFillColorPrimaryBrush");
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close();
        };
    }

    internal static TextBlock Text(string text, string? style = "body")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (style is not null) block.Classes.Add(style);
        return block;
    }
}

/// <summary>Der Import-Bericht (E3/E12): je Eintrag Ergebnis, Stelle und Meldung; wahlweise nur Angenähertes und Fehlendes.</summary>
internal sealed class ImportReportWindow : Window
{
    private readonly ImportReport _report;
    private readonly IImportMessages? _messages;
    private readonly StackPanel _list = new() { Spacing = 2 };

    /// <summary>Für einen Bericht und die Übersetzung seiner Codes.</summary>
    public ImportReportWindow(ImportReport report, IImportMessages? messages)
    {
        _report = report;
        _messages = messages;
        Title = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_ReportWindow_Title, report.SourceName);
        Width = 720;
        Height = 520;
        MinWidth = 420;
        MinHeight = 300;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ZplImportUi.Style(this);

        var summary = ZplImportUi.Text(string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_ReportWindow_Summary,
            report.Count(ImportOutcome.Taken), report.Count(ImportOutcome.Approximated), report.Count(ImportOutcome.Missing)), "subtitle");
        var onlyProblems = new CheckBox { Name = "OnlyProblems", Content = ZplImportStrings.ZplImport_ReportWindow_OnlyProblems, IsChecked = true, Margin = new Thickness(0, 8, 0, 8) };
        onlyProblems.IsCheckedChanged += (_, _) => Fill(onlyProblems.IsChecked == true);
        var close = new Button { Name = "CloseReport", Content = ZplImportStrings.ZplImport_ReportWindow_Close, MinWidth = 96, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.Classes.Add("accent");
        close.Click += (_, _) => Close();

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(summary, Dock.Top);
        DockPanel.SetDock(onlyProblems, Dock.Top);
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(summary);
        root.Children.Add(onlyProblems);
        root.Children.Add(close);
        root.Children.Add(new ScrollViewer { Content = _list });
        Content = root;
        Fill(true);
    }

    /// <summary>Die angezeigten Zeilen (Tests).</summary>
    internal IReadOnlyList<string> Lines => [.. _list.Children.OfType<TextBlock>().Select(t => t.Text ?? "")];

    private void Fill(bool onlyProblems)
    {
        _list.Children.Clear();
        foreach (var entry in _report.Entries)
        {
            if (onlyProblems && entry.Outcome == ImportOutcome.Taken) continue;
            var line = ZplImportUi.Text(ImportReport.Describe(entry, _messages));
            line.SetResource(TextBlock.ForegroundProperty, entry.Outcome switch
            {
                ImportOutcome.Missing => "SystemFillColorCriticalBrush",
                ImportOutcome.Approximated => "SystemFillColorCautionBrush",
                _ => "TextFillColorPrimaryBrush",
            });
            _list.Children.Add(line);
        }
    }
}
