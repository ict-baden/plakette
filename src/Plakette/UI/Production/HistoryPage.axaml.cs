// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Plakette.Core.Format;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Resources;

namespace Plakette.UI.Production;

/// <summary>
/// Seite „Verlauf“ (B19, Kapitel 14 IC-378, IC-535, UI-932, UI-939, IC-613, IC-615): gedruckte Aufträge mit Zeit, Vorlage,
/// Menge und Drucker als Baum nach Tagen, Nachdruck mit Begründung, Prüfung der Hash-Kette, Prüfbericht, Freigabe und
/// Änderungsprotokoll der offenen Vorlage, Stand der Hotfolder und der Druck-API.
/// </summary>
public partial class HistoryPage : UserControl, IPage
{
    /// <summary>Höchstzahl der Einträge, die die Seite zeigt (die neuesten; der Prüfbericht enthält alle).</summary>
    internal const int MaxShown = 500;

    private readonly AppState _state = null!;
    private readonly StackPanel _status = new() { Spacing = 4 };
    private readonly TextBlock _verify = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _template = new() { Spacing = 6 };
    private readonly StackPanel _automation = new() { Name = "HistoryAutomation", Spacing = 4 };
    private readonly StackPanel _days = new() { Spacing = 4 };
    private readonly TextBox _filter = new() { PlaceholderText = ProductionStrings.Production_Ui_Filter, MinWidth = 260 };
    private readonly CheckBox _printsOnly = new() { Content = ProductionStrings.Production_Ui_PrintsOnly };
    private bool _visible;
    private bool _refreshPending;

    /// <summary>Für den XAML-Vorschauer.</summary>
    public HistoryPage() => InitializeComponent();

    internal HistoryPage(AppState state)
    {
        InitializeComponent();
        _state = state;
        Build();
        this.WhileAttached(() => ProductionMonitor.Recorded += OnRecorded, () => ProductionMonitor.Recorded -= OnRecorded);
        _filter.TextChanged += (_, _) => ShowEntries();
        _printsOnly.IsCheckedChanged += (_, _) => ShowEntries();
    }

    /// <summary>Die zuletzt gelesenen Einträge (neueste zuerst; Tests).</summary>
    internal IReadOnlyList<ProductionEvent> Entries { get; private set; } = [];

    /// <summary>Die gezeigten Einträge nach Filter (Tests).</summary>
    internal IReadOnlyList<ProductionEvent> Shown { get; private set; } = [];

    /// <summary>Das Ergebnis der letzten Prüfung (Tests).</summary>
    internal LogVerification? LastVerification { get; private set; }

    /// <summary>Der laufende Nachdruck bzw. die laufende Freigabe (Tests warten darauf).</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    public void OnShown()
    {
        if (!_visible)
        {
            _visible = true;
            _state.DocumentChanged += OnDocumentChanged;
            if (_state.Production is { } host) host.Changed += OnAutomationChanged;
        }
        Refresh();
    }

    /// <inheritdoc/>
    public void OnHidden()
    {
        if (!_visible) return;
        _visible = false;
        _state.DocumentChanged -= OnDocumentChanged;
        if (_state.Production is { } host) host.Changed -= OnAutomationChanged;
    }

    /// <inheritdoc/>
    public Task PrepareScreenshotAsync()
    {
        Refresh();
        return Ui.IdleAsync();
    }

    // ================= Aufbau =================

    private void Build()
    {
        Host.Children.Add(Card(_status, _verify, Buttons(
            OptionsButton("\ue73e", ProductionStrings.Production_Ui_Verify, () => Verify()),
            OptionsButton("\ue74e", ProductionStrings.Production_Ui_Export, () => Ui.Run(_state, ExportAsync, ProductionStrings.Production_Ui_Export)),
            OptionsButton("\ue838", ProductionStrings.Production_Ui_OpenFolder, OpenFolder))));

        Host.Children.Add(Section(ProductionStrings.Production_Ui_SectionTemplate));
        Host.Children.Add(Card(_template));

        Host.Children.Add(Section(ProductionStrings.Production_Ui_SectionAutomation));
        Host.Children.Add(Card(_automation, Buttons(OptionsButton("\ue713", ProductionStrings.Production_Ui_Configure, () => _state.RequestPage("einstellungen")))));

        Host.Children.Add(Section(ProductionStrings.Production_Ui_SectionLog));
        var filters = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        Avalonia.Automation.AutomationProperties.SetName(_filter, ProductionStrings.Production_Ui_Filter);
        filters.Children.Add(_filter);
        filters.Children.Add(_printsOnly);
        filters.Children.Add(OptionsButton("\ue72c", ProductionStrings.Production_Ui_Refresh, Refresh));
        Host.Children.Add(filters);
        Host.Children.Add(_days);
    }

    /// <summary>Liest Protokoll, Freigabe und Automatisierung neu.</summary>
    internal void Refresh()
    {
        _refreshPending = false;
        var monitor = ProductionMonitor.Current;
        ShowStatus(monitor);
        IReadOnlyList<ProductionEvent> all = [];
        if (monitor is not null)
        {
            try
            {
                all = monitor.Log.Read();
            }
            catch (ProductionException ex)
            {
                _state.Report(NoticeKind.Error, ex.Message);
            }
        }
        Entries = all.Reverse().ToList();
        ShowTemplate(monitor, all);
        ShowAutomation();
        ShowEntries();
    }

    private void ShowStatus(ProductionMonitor? monitor)
    {
        _status.Children.Clear();
        if (monitor is null)
        {
            _status.Children.Add(Line(ProductionStrings.Production_Ui_NoMonitor, caution: true));
            return;
        }
        var s = monitor.Settings;
        _status.Children.Add(Line(s.LogEnabled ? string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_LogOn, s.ResolvedLogFolder) : ProductionStrings.Production_Ui_LogOff, bold: true));
        if (s.ReadOnly) _status.Children.Add(Line(ProductionStrings.Production_Check_ReadOnly, caution: true));
        if (s.ApprovalLock) _status.Children.Add(Line(ProductionStrings.Production_Ui_ApprovalLockOn));
        _status.Children.Add(Line(s.StoreValues ? ProductionStrings.Production_Ui_ValuesStored : ProductionStrings.Production_Ui_ValuesNotStored));
    }

    private void ShowTemplate(ProductionMonitor? monitor, IReadOnlyList<ProductionEvent> log)
    {
        _template.Children.Clear();
        if (monitor is null) return;
        string? path = _state.DocumentPath;
        if (path is null)
        {
            _template.Children.Add(Line(ProductionStrings.Production_Ui_NotSaved));
            return;
        }
        string hash;
        try
        {
            hash = TemplateHash.Of(_state.Document);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            _template.Children.Add(Line(ex.Message, caution: true));
            return;
        }
        _template.Children.Add(Line(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_TemplateVersion, _state.DocumentName, TemplateHash.Short(hash)), bold: true));
        Approval? approval = null;
        try { approval = monitor.Approvals.Find(hash); }
        catch (ProductionException ex) { _template.Children.Add(Line(ex.Message, caution: true)); }
        if (_state.IsDirty) _template.Children.Add(Line(ProductionStrings.Production_Ui_Dirty, caution: true));
        else if (approval is not null)
            _template.Children.Add(Line(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_Approved, approval.ApprovedBy,
                approval.ApprovedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), approval.Comment)));
        else _template.Children.Add(Line(ProductionStrings.Production_Ui_NotApproved, caution: monitor.Settings.ApprovalLock));

        var approve = OptionsButton("\ue73e", ProductionStrings.Production_Ui_Approve, () => Running = ApproveAsync());
        approve.IsEnabled = !_state.IsDirty && approval is null;
        var revoke = OptionsButton("\ue711", ProductionStrings.Production_Ui_Revoke, () => Running = RevokeAsync(hash));
        revoke.IsEnabled = approval is not null;
        _template.Children.Add(Buttons(approve, revoke));

        // Änderungsprotokoll dieser Vorlage (IC-613)
        var history = TemplateHistory.For(log, path, hash).Where(e => e.Kind is ProductionEventKind.Saved or ProductionEventKind.Approved or ProductionEventKind.Revoked).Reverse().ToList();
        var list = new StackPanel { Spacing = 2 };
        if (history.Count == 0) list.Children.Add(Line(ProductionStrings.Production_Cli_NoChanges));
        foreach (var e in history.Take(MaxShown))
        {
            list.Children.Add(Line(Stamp(e) + "  " + ProductionReport.KindName(e.Kind) + " · " + e.User + " · " + ProductionReport.Describe(e)));
            foreach (var change in e.Changes ?? []) list.Children.Add(Line("      " + TemplateDiff.Describe(change)));
        }
        _template.Children.Add(new Expander { Header = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_ChangeLog, history.Count), Content = list, HorizontalAlignment = HorizontalAlignment.Stretch });
    }

    private void ShowAutomation()
    {
        _automation.Children.Clear();
        var host = _state.Production;
        var hotfolders = host?.Hotfolders ?? [];
        if (hotfolders.Count == 0) _automation.Children.Add(Line(ProductionStrings.Production_Ui_NoHotfolders));
        foreach (var hotfolder in hotfolders)
        {
            var s = hotfolder.Status;
            _automation.Children.Add(Line(string.Format(CultureInfo.CurrentCulture, s.Running ? ProductionStrings.Production_Ui_HotfolderRunning : ProductionStrings.Production_Ui_HotfolderStopped,
                s.Name, hotfolder.Definition.ResolvedFolder, s.Processed, s.Failed), bold: true));
            if (s.LastMessage is { } message)
                _automation.Children.Add(Line((s.LastTime is { } t ? t.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) + "  " : "") + message, caution: !s.LastSuccess));
        }
        if (host?.Api is { Running: false }) _automation.Children.Add(Line(ProductionStrings.Production_Api_Stopped, caution: true));
        else if (host?.Api is { } api)
        {
            _automation.Children.Add(Line(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Api_Started, api.Port,
                api.Binding == ApiBinding.Lan ? ProductionStrings.Production_Api_BindingLan : ProductionStrings.Production_Api_BindingLocal), bold: true));
            // SEC-012: LAN ohne Verschlüsselung deutlich zeigen
            if (api.Warning is { } warning) _automation.Children.Add(Line(warning, caution: true));
        }
        else if (host?.ApiProblem is { } problem) _automation.Children.Add(Line(problem, caution: true));
        else _automation.Children.Add(Line(ProductionStrings.Production_Ui_ApiOff));
    }

    /// <summary>Die Einträge als Baum: je Tag ein aufklappbarer Knoten, darin je Eintrag eine Zeile mit Einzelheiten.</summary>
    private void ShowEntries()
    {
        _days.Children.Clear();
        string filter = _filter.Text?.Trim() ?? "";
        bool printsOnly = _printsOnly.IsChecked == true;
        Shown = Entries
            .Where(e => !printsOnly || e.Kind is ProductionEventKind.Printed or ProductionEventKind.Sent or ProductionEventKind.Reprinted or ProductionEventKind.Failed or ProductionEventKind.Blocked)
            .Where(e => filter.Length == 0 || Matches(e, filter))
            .Take(MaxShown).ToList();
        if (Shown.Count == 0)
        {
            _days.Children.Add(Line(ProductionStrings.Production_Cli_LogEmpty));
            return;
        }
        bool first = true;
        foreach (var day in Shown.GroupBy(e => e.Time.ToLocalTime().Date))
        {
            var rows = new StackPanel { Spacing = 2 };
            foreach (var entry in day) rows.Children.Add(EntryRow(entry));
            var expander = new Expander
            {
                Header = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_Day, day.Key.ToString("D", CultureInfo.CurrentCulture), day.Count()),
                Content = rows,
                IsExpanded = first,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            first = false;
            _days.Children.Add(expander);
        }
        if (Entries.Count > MaxShown) _days.Children.Add(Line(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_More, MaxShown)));
    }

    private static bool Matches(ProductionEvent e, string filter) =>
        new[] { ProductionReport.Describe(e), e.User, e.Printer, e.Template, e.Id, e.JobName, e.Trigger, ProductionReport.KindName(e.Kind), e.Agent }
            .Any(t => t is not null && t.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
        || (e.Values?.Any(v => v.Value.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) ?? false);

    private Control EntryRow(ProductionEvent entry)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        var time = Line(entry.Time.ToLocalTime().ToString("T", CultureInfo.CurrentCulture));
        time.Margin = new Thickness(0, 0, 12, 0);
        var kind = Line(ProductionReport.KindName(entry.Kind), bold: true, caution: !entry.Success);
        kind.Margin = new Thickness(0, 0, 12, 0);
        kind.MinWidth = 110;
        var details = new StackPanel { Spacing = 2 };
        details.Children.Add(Line(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_EntryDetails, entry.Sequence, entry.Id, entry.User, entry.Machine,
            ProductionReport.SourceName(entry.Source), TemplateHash.Short(entry.TemplateHash), entry.Labels)));
        string template = string.Join(" · ", new[] { entry.Template, ProductionReport.LabelName(entry) }.OfType<string>());
        if (template.Length > 0) details.Children.Add(Line(template));
        if (entry.Values is { Count: > 0 } values) details.Children.Add(Line(string.Join(", ", values.Select(v => v.Key + " = " + v.Value))));
        if (entry.Message is { Length: > 0 } message) details.Children.Add(Line(message, caution: !entry.Success));
        foreach (var change in entry.Changes ?? []) details.Children.Add(Line(TemplateDiff.Describe(change)));
        var describe = new Expander
        {
            // Spezifikation 0.3 §7 C11: Hinweis „Über KI: …“ bei Drucken über einen KI-Assistenten (Kennzeichnung, keine Sperre)
            Header = ProductionReport.Describe(entry) + (entry.User.Length > 0 ? " · " + entry.User : "") + (entry.Agent is { Length: > 0 } via ? " · " + string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Ui_Agent, via) : ""),
            Content = details,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetColumn(kind, 1);
        Grid.SetColumn(describe, 2);
        grid.Children.Add(time);
        grid.Children.Add(kind);
        grid.Children.Add(describe);
        if (Reprint.IsPossible(entry))
        {
            var reprint = OptionsButton("\ue768", ProductionStrings.Production_Ui_Reprint, () => Running = ReprintAsync(entry));
            reprint.VerticalAlignment = VerticalAlignment.Top;
            reprint.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(reprint, 3);
            grid.Children.Add(reprint);
        }
        return grid;
    }

    // ================= Aktionen =================

    /// <summary>Prüft die Hash-Kette und zeigt das Ergebnis (IC-566, IC-620).</summary>
    internal LogVerification? Verify()
    {
        if (ProductionMonitor.Current is not { } monitor) return null;
        LastVerification = monitor.Log.Verify();
        _verify.IsVisible = true;
        _verify.Text = LastVerification.Valid
            ? string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Verify_Ok, LastVerification.Entries, LastVerification.Files, LastVerification.LastSequence, LastVerification.LastHash)
            : LastVerification.Problem;
        _verify.SetResource(TextBlock.ForegroundProperty, LastVerification.Valid ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
        _state.Report(LastVerification.Valid ? NoticeKind.Success : NoticeKind.Error, _verify.Text ?? "");
        return LastVerification;
    }

    /// <summary>Prüfbericht als HTML, CSV oder JSON (IC-616).</summary>
    private async Task ExportAsync()
    {
        if (ProductionMonitor.Current is null || _state.Storage?.Invoke() is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ProductionStrings.Production_Ui_Export,
            SuggestedFileName = "druckprotokoll-" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DefaultExtension = "html",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType("HTML") { Patterns = ["*.html"] },
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
                new FilePickerFileType("JSON") { Patterns = ["*.json"] },
            ],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        ExportTo(path);
    }

    /// <summary>Schreibt den Prüfbericht nach <paramref name="path"/> (Format nach Endung).</summary>
    internal void ExportTo(string path)
    {
        if (ProductionMonitor.Current is not { } monitor) return;
        var format = Path.GetExtension(path).ToLowerInvariant() switch { ".csv" => ReportFormat.Csv, ".json" => ReportFormat.Json, _ => ReportFormat.Html };
        var verification = monitor.Log.Verify();
        var entries = monitor.Log.Read();
        Core.Library.ServerFiles.RefuseWrite(path);
        File.WriteAllText(path, ProductionReport.Write(entries, verification, format, monitor.Clock.Now), new UTF8Encoding(format == ReportFormat.Csv));
        string message = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Exported, entries.Count, path);
        monitor.RecordExport(path, message, ProductionSource.App);
        _state.Report(verification.Valid ? NoticeKind.Success : NoticeKind.Warning, verification.Valid ? message : message + " " + verification.Problem);
    }

    private void OpenFolder()
    {
        if (ProductionMonitor.Current is not { } monitor) return;
        Directory.CreateDirectory(monitor.Log.Folder);
        if (Services.Shell.ShowInExplorer(monitor.Log.Folder) is { } error) _state.Report(NoticeKind.Warning, error);
    }

    /// <summary>Gibt die gespeicherte offene Vorlage frei (E-Signatur light).</summary>
    internal async Task ApproveAsync()
    {
        if (ProductionMonitor.Current is not { } monitor || _state.DocumentPath is not { } path) return;
        if (_state.IsDirty)
        {
            _state.Report(NoticeKind.Warning, ProductionStrings.Production_Ui_Dirty);
            return;
        }
        try
        {
            var saved = LabelFile.Load(path);
            string hash = TemplateHash.Of(saved);
            if (hash != TemplateHash.Of(_state.Document))
            {
                _state.Report(NoticeKind.Warning, ProductionStrings.Production_Ui_Dirty);
                return;
            }
            if (await ProductionDialogs.ApproveAsync(this, _state.DocumentName, hash, monitor.User) is not { } answer) return;
            var approval = monitor.Approve(path, saved, answer.Confirmation, answer.Meaning);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Approved, approval.Name, TemplateHash.Short(approval.Hash),
                approval.ApprovedBy, approval.ApprovedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
        }
        catch (Exception ex) when (ex is ProductionException or LabelFileException)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
        Refresh();
    }

    private async Task RevokeAsync(string hash)
    {
        if (ProductionMonitor.Current is not { } monitor || _state.DocumentPath is not { } path) return;
        if (await ProductionDialogs.RevokeAsync(this, _state.DocumentName, hash, monitor.User) is not { } answer) return;
        try
        {
            if (monitor.Revoke(hash, answer.Confirmation, answer.Reason) is { } revoked)
                _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Cli_Revoked, revoked.Name, TemplateHash.Short(revoked.Hash)));
        }
        catch (ProductionException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
        Refresh();
    }

    /// <summary>Nachdruck aus dem Verlauf: Drucker und Begründung wählen, dann das archivierte ZPL senden.</summary>
    internal async Task ReprintAsync(ProductionEvent entry)
    {
        if (ProductionMonitor.Current is not { } monitor) return;
        var printers = _state.Settings.Printers;
        var preselected = printers.FirstOrDefault(p => string.Equals(p.Name, entry.Printer, StringComparison.Ordinal) && string.Equals(p.Address, entry.PrinterAddress, StringComparison.Ordinal))
            ?? _state.ActivePrinter;
        if (printers.Count == 0)
        {
            _state.Report(NoticeKind.Warning, PrintStrings.Print_Page_NoPrinterTitle);
            return;
        }
        if (await ProductionDialogs.ReprintAsync(this, entry, printers, preselected, monitor.Settings.ReprintReasonRequired) is not { } answer) return;
        using var work = _state.BeginWork(() => Task.CompletedTask);
        var result = await Reprint.RunAsync(monitor, entry, answer.Printer, answer.Reason, _state.Platform, CancellationToken.None);
        _state.Report(result.Success ? NoticeKind.Success : NoticeKind.Error, result.Message);
        Refresh();
    }

    // ================= Ereignisse =================

    private void OnRecorded(ProductionEvent entry)
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_visible) Refresh();
            else _refreshPending = false;
        });
    }

    private void OnAutomationChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_visible) ShowAutomation();
    });

    private void OnDocumentChanged()
    {
        if (_visible) Refresh();
    }

    // ================= Bausteine =================

    private static string Stamp(ProductionEvent e) => e.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static TextBlock Line(string text, bool bold = false, bool caution = false)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        line.Classes.Add(bold ? "bodyStrong" : "caption");
        if (!bold) line.FontSize = 13;
        if (caution) line.SetResource(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        return line;
    }

    private static TextBlock Section(string title)
    {
        var header = new TextBlock { Text = title };
        header.Classes.Add("section");
        return header;
    }

    private static Border Card(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var child in children) panel.Children.Add(child);
        var card = new Border { Child = panel, Padding = new Thickness(16, 12), Margin = new Thickness(0, 0, 0, 4) };
        card.Classes.Add("card");
        return card;
    }

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    private static Button OptionsButton(string glyph, string text, Action click) => Options.OptionsBuilder.Button(glyph, text, click);
}
