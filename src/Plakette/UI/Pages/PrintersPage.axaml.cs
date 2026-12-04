// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Plakette.Core.Data;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Printers;

namespace Plakette.UI.Pages;

/// <summary>
/// Drucker (Spezifikation §9.3): die eingerichteten Drucker mit Name, Art, Ziel, dpi und Standard; Hinzufügen einer
/// System-Warteschlange, eines Netzwerkdruckers oder einer Datei; Testetikett und Entfernen. Jede Änderung gilt und
/// speichert sofort (wie die Seite Einstellungen), die Statuskarte des Hauptfensters folgt über
/// <see cref="AppState.SettingsChanged"/>.
/// </summary>
public partial class PrintersPage : UserControl, IPage
{
    private readonly AppState _state = null!;
    /// <summary>Der Druckdienst für das Testetikett, je Druck mit den geltenden Einstellungen.</summary>
    private PrintService CreatePrintService() => new(SystemClock.Instance, () => _state.Platform())
    {
        // B17: Sperrliste und Druckergruppen aus den geltenden Einstellungen
        Restrictions = () => Devices.DeviceSettings.Restrictions(_state.Settings),
        Directory = () => _state.Settings.Printers,
        // UX-007: Zustand des Netzwerkdruckers vor und nach dem Senden wie auf der Seite Drucken
        CheckStatus = _state.Settings.CheckPrinterStatus,
    };
    private readonly Dictionary<string, PrinterCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private Task? _queueLoad;
    private PlaketteSettings? _beforeScreenshot;

    /// <summary>Für den XAML-Vorschauer.</summary>
    public PrintersPage() => InitializeComponent();

    internal PrintersPage(AppState state)
    {
        InitializeComponent();
        _state = state;
        ConfirmRemove = printer => Dialogs.ConfirmAsync(this, PrinterStrings.Printers_RemoveTitle,
            string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_RemoveQuestion, printer.Name), warning: true);

        HostBox.KeyDown += (_, e) => OnEnter(e, AddNetwork);
        PortBox.KeyDown += (_, e) => OnEnter(e, AddNetwork);
        PathBox.KeyDown += (_, e) => OnEnter(e, AddFile);
        // Meldung zur Eingabe ausblenden, sobald sich die Eingabe ändert
        HideOnEdit(HostBox, NetworkError);
        HideOnEdit(PortBox, NetworkError);
        HideOnEdit(PathBox, FileError);
        // B17: Suche im Netz, serielle Drucker, Gruppen
        InitDevices();
        // Spezifikation 0.3 §7 C15: Kacheln je Druckerart und Hinweis nach dem Hinzufügen (PrinterUx/PrintersPage.PrinterUx.cs)
        InitPrinterUx();

        // Abos am Zustand nur, solange die Seite im Baum hängt (verborgene Seiten sind gelöst); beim Anhängen neu zeichnen
        this.WhileAttached(() =>
        {
            state.SettingsChanged += OnSettingsChanged;
            state.DocumentChanged += Refresh;
            Refresh();
        }, () =>
        {
            state.SettingsChanged -= OnSettingsChanged;
            state.DocumentChanged -= Refresh;
        });
        Refresh();
    }

    private void OnSettingsChanged(PlaketteSettings old, PlaketteSettings now) => Refresh();

    /// <summary>Rückfrage vor dem Entfernen; true = entfernen. Tests ersetzen sie (kein Dialogfenster ohne Bildschirm).</summary>
    internal Func<PrinterDefinition, Task<bool>> ConfirmRemove { get; set; } = _ => Task.FromResult(false);

    /// <summary>Uhr für Datum und Uhrzeit auf dem Testetikett (Tests: feste Uhr).</summary>
    internal IClock Clock { get; set; } = SystemClock.Instance;

    /// <summary>Die Karten der eingerichteten Drucker in der Reihenfolge der Einstellungen.</summary>
    internal IReadOnlyList<PrinterCard> Cards => PrinterList.Children.OfType<PrinterCard>().ToArray();

    /// <inheritdoc/>
    public void OnShown()
    {
        Refresh();
        // Wie „Aktualisieren“: Fehler als Meldung (im Screenshot-Modus durchgereicht), nie still verloren
        Ui.Run(_state, LoadQueuesAsync, PrinterStrings.Printers_System_Refresh);
    }

    /// <inheritdoc/>
    public void OnHidden()
    {
        // Die Demo-Drucker des Screenshots gelten nur für das Bild dieser Seite: andere Seiten und das andere Design
        // sehen wieder den vorigen Stand
        if (_beforeScreenshot is not { } before) return;
        _beforeScreenshot = null;
        _state.UpdateSettings(_ => before);
    }

    /// <inheritdoc/>
    public async Task PrepareScreenshotAsync()
    {
        Scroller.Offset = default;
        // Neutrale Demo-Drucker statt des Temp-Pfads (gleiches Bild auf jedem Rechner, kein Benutzername) – mit einem
        // 300-dpi-Drucker, damit der Hinweis auf abweichende dpi zu sehen ist. Der Demo-Zustand speichert nichts; beim
        // Verlassen der Seite kommt der vorige Stand zurück (OnHidden).
        _beforeScreenshot ??= _state.Settings;
        _state.UpdateSettings(Demo.DemoData.ScreenshotPrinters);
        Refresh();
        await LoadQueuesAsync();
        await Ui.IdleAsync();
    }

    // ================= Liste =================

    /// <summary>Karten an die Einstellungen angleichen – vorhandene Karten bleiben (Fokus und Eingaben gehen nicht verloren).</summary>
    private void Refresh()
    {
        var printers = _state.Settings.Printers;
        var activeId = _state.ActivePrinter?.Id;
        int documentDpi = _state.Document.Setup.Dpi;

        foreach (var id in _cards.Keys.Where(id => !printers.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            PrinterList.Children.Remove(_cards[id]);
            _cards.Remove(id);
        }
        for (int i = 0; i < printers.Count; i++)
        {
            var printer = printers[i];
            if (!_cards.TryGetValue(printer.Id, out var card))
            {
                card = NewCard();
                _cards[printer.Id] = card;
            }
            int index = PrinterList.Children.IndexOf(card);
            if (index != i)
            {
                if (index >= 0) PrinterList.Children.RemoveAt(index);
                PrinterList.Children.Insert(i, card);
            }
            card.Show(printer, printer.Id == activeId, documentDpi);
        }
        EmptyCard.IsVisible = printers.Count == 0;
    }

    private PrinterCard NewCard()
    {
        var card = new PrinterCard();
        card.NameCommitted += Rename;
        card.DpiChosen += (c, dpi) => _state.UpdateSettings(s => PrinterSetup.SetDpi(s, c.PrinterId, dpi));
        card.DefaultRequested += c => SetDefault(c.PrinterId);
        card.TestRequested += c => Ui.Run(_state, () => PrintTestAsync(c.PrinterId), PrinterStrings.Printers_Test);
        card.RemoveRequested += c => Ui.Run(_state, () => RemoveAsync(c.PrinterId), PrinterStrings.Printers_Remove);
        // B17: Sprache, Familie, Köpfe, Abfrage, Treiber, TLS
        WireDevice(card);
        return card;
    }

    private void Rename(PrinterCard card, string name)
    {
        if (PrinterSetup.Find(_state.Settings, card.PrinterId) is not { } printer) return;
        if (name.Trim().Length == 0)
        {
            // Ohne Namen fiele der Drucker beim Speichern weg: alten Namen behalten
            _state.Report(NoticeKind.Warning, PrinterStrings.Printers_NameEmpty);
            card.NameBox.Text = printer.Name;
            return;
        }
        _state.UpdateSettings(s => PrinterSetup.Rename(s, printer.Id, name));
    }

    private void SetDefault(string id)
    {
        if (PrinterSetup.Find(_state.Settings, id) is not { } printer) return;
        if (Save(s => PrinterSetup.SetDefault(s, id)))
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_DefaultSet, printer.Name));
    }

    /// <summary>Nach Rückfrage entfernen; war es der Standard, gibt es danach keinen ausdrücklichen Standard mehr.</summary>
    internal async Task RemoveAsync(string id)
    {
        if (PrinterSetup.Find(_state.Settings, id) is not { } printer) return;
        // B18: Rückfrage abschaltbar (Einstellungen › Rückfragen)
        if (_state.Settings.ConfirmRemovePrinter && !await ConfirmRemove(printer)) return;
        if (Save(s => PrinterSetup.Remove(s, id)))
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Removed, printer.Name));
    }

    /// <summary>
    /// Testetikett im dpi des Druckers über den Druckdienst senden; das Ergebnis kommt als Meldung. Solange es läuft, ist
    /// es beim Zustand als Arbeit angemeldet (<see cref="AppState.BeginWork"/>): Schließen des Fensters fragt erst und
    /// bricht es dann ab, wie einen Druck der Seite Drucken.
    /// </summary>
    internal async Task PrintTestAsync(string id)
    {
        if (PrinterSetup.Find(_state.Settings, id) is not { } printer) return;
        _cards.TryGetValue(id, out var card);
        if (card is { Busy: true }) return;
        if (card is not null) card.Busy = true;
        using var cancel = new CancellationTokenSource();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var work = _state.BeginWork(() =>
        {
            cancel.Cancel();
            return done.Task;
        });
        try
        {
            // Spezifikation 0.3 §7 C14: bei Brother P-touch das auf der Karte gewählte Band, sonst das gewählte Format
            var result = await CreatePrintService().PrintAsync(TestLabel.Job(printer, Clock.Now, card?.TestTapeMm, card?.TestFormatKey, _state.Settings.TestLabelBranding), printer, cancel.Token);
            _state.Report(result.Success ? NoticeKind.Success : NoticeKind.Error,
                string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_TestResult, result.Message));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _state.Report(NoticeKind.Warning, PrinterStrings.Printers_TestCancelled);
        }
        finally
        {
            if (card is not null) card.Busy = false;
            done.TrySetResult();
        }
    }

    /// <summary>
    /// Einstellungen ändern und speichern; true, wenn dabei keine andere Meldung kam (z. B. „nicht gespeichert“) – dann
    /// darf die Erfolgsmeldung der Seite sie nicht verdecken.
    /// </summary>
    private bool Save(Func<PlaketteSettings, PlaketteSettings> change)
    {
        bool reported = false;
        void Seen(NoticeKind kind, string text) => reported = true;
        _state.Notice += Seen;
        try { _state.UpdateSettings(change); }
        finally { _state.Notice -= Seen; }
        return !reported;
    }

    // ================= Hinzufügen =================

    /// <summary>Legt einen Drucker an (Name aus dem Ziel, 203 dpi); false, wenn das Ziel schon eingerichtet ist.</summary>
    internal bool AddPrinter(PrinterKind kind, string address) => AddPrinter(kind, address, null);

    /// <summary>Wie <see cref="AddPrinter(PrinterKind, string)"/>, mit eigenem Namen (B17: Suche, Gruppen); null = aus dem Ziel.</summary>
    internal bool AddPrinter(PrinterKind kind, string address, string? suggestedName, Func<PrinterDefinition, PrinterDefinition>? adjust = null)
    {
        var name = string.IsNullOrWhiteSpace(suggestedName) ? PrinterSetup.SuggestedName(kind, address) : suggestedName.Trim();
        if (kind != PrinterKind.Group && PrinterSetup.FindSameTarget(_state.Settings, kind, address) is { } existing)
        {
            _state.Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_AlreadySetUp, PrinterSetup.Target(existing), existing.Name));
            return false;
        }
        // B17, Spezifikation 0.3 §7 C6: Sprache und Profil nach dem Treiber der Warteschlange vorschlagen; die Suche im Netz
        // übergibt ihren Vorschlag über adjust
        var printer = WithSuggestion(new PrinterDefinition(PrinterSetup.NewId(_state.Settings.Printers), name, kind, address));
        if (adjust is not null) printer = adjust(printer);
        // C15: ein von Hand eingegebener Netzwerkdrucker bekommt Sprache und Profil der unter „Drucker hinzufügen“ gewählten Familie
        var guided = WithGuideFamily(printer, manual: adjust is null);
        bool isGuided = !ReferenceEquals(guided, printer);
        // C15: eine Auflösung, die das vorgeschlagene Profil kann (Brother QL nur 300 dpi), auf jedem Weg des Hinzufügens
        printer = WithProfileDpi(guided);
        if (Save(s => PrinterSetup.Add(s, printer)))
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Added, name));
        // C15: zeigen, was erkannt bzw. gesetzt wurde
        if (kind != PrinterKind.Group && PrinterSetup.Find(_state.Settings, printer.Id) is { } added)
        {
            ShowAdded(added, isGuided);
            // Gleich mit abfragen: welche Etiketten liegen im Drucker (Abfrage, wo möglich, sonst Auswahl; überspringbar)
            ShowMediaStep(added, ask: true);
        }
        return true;
    }

    private void AddSystem_Click(object? sender, RoutedEventArgs e)
    {
        if (QueueBox.SelectedItem is not ComboBoxItem { Tag: SystemPrinter queue } || !AddPrinter(PrinterKind.System, queue.Name)) return;
        // Gleich die nächste noch nicht eingerichtete Warteschlange anbieten
        SelectQueue(null);
    }

    private void AddNetwork_Click(object? sender, RoutedEventArgs e) => AddNetwork();

    private void AddFile_Click(object? sender, RoutedEventArgs e) => AddFile();

    private void AddNetwork()
    {
        if (PrinterSetup.NetworkAddress(HostBox.Text, PortBox.Text, out var error) is not { } address)
        {
            ShowError(NetworkError, error);
            return;
        }
        if (!AddPrinter(PrinterKind.Network, address)) return;
        HostBox.Text = "";
        PortBox.Text = "";
        NetworkError.IsVisible = false;
    }

    private void AddFile()
    {
        // Spezifikation 0.3 §4.2: Sprache aus der eingegebenen Endung („.epl“ → EPL2), ohne Endung ZPL mit „.zpl“
        var language = PrinterSetup.FileLanguage(PathBox.Text);
        if (PrinterSetup.FilePath(PathBox.Text, out var error, language) is not { } path)
        {
            ShowError(FileError, error);
            return;
        }
        if (!AddPrinter(PrinterKind.File, path, null, p => p with { Language = language })) return;
        PathBox.Text = "";
        FileError.IsVisible = false;
    }

    private static void ShowError(TextBlock target, string? error)
    {
        target.Text = error ?? "";
        target.IsVisible = error is not null;
    }

    private static void HideOnEdit(TextBox box, TextBlock error) =>
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) error.IsVisible = false;
        };

    private static void OnEnter(KeyEventArgs e, Action action)
    {
        if (e.Key != Key.Enter) return;
        action();
        e.Handled = true;
    }

    private void Browse_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, async () =>
    {
        if (_state.Storage?.Invoke() is not { CanSave: true } storage)
        {
            _state.Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
            return;
        }
        IStorageFile? file;
        try
        {
            file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = PrinterStrings.Printers_File_DialogTitle,
                SuggestedFileName = PrinterStrings.Printers_File_SuggestedName,
                // Spezifikation 0.3 §4.2: ein neuer Datei-Drucker spricht ZPL; Endung, Dateityp und Muster jeder gedruckten Sprache
                // aus dem Katalog (die Sprache lässt sich danach auf der Druckerkarte wählen)
                DefaultExtension = Core.Printing.Languages.PrintToFile.DefaultExtension(Core.Model.PrinterLanguage.Zpl),
                // Jeder Druck ersetzt die Datei – das ist hier gewollt, keine Rückfrage
                ShowOverwritePrompt = false,
                FileTypeChoices = [.. Core.Printing.Languages.PrinterLanguages.All.Select(PrintPage.FileType), FilePickerFileTypes.All],
                SuggestedStartLocation = await StartFolderAsync(storage),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _state.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, Strings.App_Document_DialogFailed, ex.Message));
            return;
        }
        if (file is null) return;
        if (file.TryGetLocalPath() is not { } path)
        {
            _state.Report(NoticeKind.Warning, Strings.App_Document_NoLocalPath);
            return;
        }
        PathBox.Text = path;
        FileError.IsVisible = false;
    }, PrinterStrings.Printers_File_Browse);

    /// <summary>Der Standardordner als Startort des Dialogs, wenn es ihn gibt.</summary>
    private async Task<IStorageFolder?> StartFolderAsync(IStorageProvider storage)
    {
        var folder = _state.Settings.LastFolder;
        if (folder.Length == 0 || !Directory.Exists(folder)) return null;
        try { return await storage.TryGetFolderFromPathAsync(folder); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    // ================= System-Warteschlangen =================

    private void Refresh_Click(object? sender, RoutedEventArgs e) => Ui.Run(_state, LoadQueuesAsync, PrinterStrings.Printers_System_Refresh);

    /// <summary>Liest die Warteschlangen des Systems im Hintergrund (die Abfrage kann dauern); läuft schon eine, wird auf sie gewartet.</summary>
    internal Task LoadQueuesAsync()
    {
        if (_queueLoad is { IsCompleted: false } running) return running;
        return _queueLoad = LoadQueuesCoreAsync();
    }

    private async Task LoadQueuesCoreAsync()
    {
        var provider = _state.Platform().Printers;
        var previous = (QueueBox.SelectedItem as ComboBoxItem)?.Tag is SystemPrinter selected ? selected.Name : null;
        QueueBox.IsEnabled = false;
        AddSystemButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        ShowQueueHint(PrinterStrings.Printers_System_Loading, caution: false);

        IReadOnlyList<SystemPrinter> queues;
        bool supported;
        string? problem;
        try
        {
            (queues, supported, problem) = await Task.Run(() =>
            {
                bool ok = provider.IsSupported;
                IReadOnlyList<SystemPrinter> list = ok ? provider.List() : [];
                return (list, ok, provider.UnsupportedReason);
            });
        }
        catch (Exception ex) when (!_state.Strict && ex is not OutOfMemoryException)
        {
            // List() wirft laut Spezifikation nie; falls doch, als Problem zeigen statt abzustürzen
            (queues, supported, problem) = ([], true, ex.Message);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }

        QueueBox.Items.Clear();
        foreach (var queue in queues)
        {
            var label = queue.IsDefault ? string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_System_IsDefault, queue.Name) : queue.Name;
            var item = new ComboBoxItem { Content = label, Tag = queue };
            if (!string.IsNullOrWhiteSpace(queue.Description)) ToolTip.SetTip(item, queue.Description);
            QueueBox.Items.Add(item);
        }
        SelectQueue(previous);
        QueueBox.IsEnabled = queues.Count > 0;
        AddSystemButton.IsEnabled = queues.Count > 0;

        if (!supported)
            ShowQueueHint(problem ?? string.Format(CultureInfo.CurrentCulture, PrinterStrings.Printers_Platform_Unsupported, _state.Platform().Name), caution: true);
        else if (queues.Count == 0)
            ShowQueueHint(problem is null ? PrinterStrings.Printers_System_Empty : PrinterStrings.Printers_System_Empty + " " + problem, caution: problem is not null);
        else if (problem is not null)
            ShowQueueHint(problem, caution: true);
        else
            QueueHint.IsVisible = false;

        // macOS/Linux: USB-Drucker ohne Warteschlange mit „Einrichten“
        await LoadUsbDevicesAsync(provider);
    }

    /// <summary>
    /// Wählt die Warteschlange vor: die bisher gewählte (<paramref name="previous"/>), sonst den Standard des Systems,
    /// sonst die erste – jeweils zuerst unter den noch nicht eingerichteten, damit „Hinzufügen“ nicht nur „schon
    /// eingerichtet“ meldet. Sind alle eingerichtet, gilt dieselbe Reihenfolge unter allen. Ohne Standard des Systems
    /// (z. B. CUPS ohne „lpstat -d“) wird so die erste gewählt, damit „Hinzufügen“ nie ins Leere geht.
    /// </summary>
    private void SelectQueue(string? previous)
    {
        var items = QueueBox.Items.OfType<ComboBoxItem>().ToArray();
        var fresh = items.Where(i => PrinterSetup.FindSameTarget(_state.Settings, PrinterKind.System, ((SystemPrinter)i.Tag!).Name) is null).ToArray();
        QueueBox.SelectedItem = Pick(fresh) ?? Pick(items);

        ComboBoxItem? Pick(ComboBoxItem[] candidates) =>
            candidates.FirstOrDefault(i => previous is not null && ((SystemPrinter)i.Tag!).Name == previous)
            ?? candidates.FirstOrDefault(i => ((SystemPrinter)i.Tag!).IsDefault)
            ?? candidates.FirstOrDefault();
    }

    private void ShowQueueHint(string text, bool caution)
    {
        QueueHint.IsVisible = true;
        QueueHintText.Text = text;
        QueueHintIcon.Text = caution ? "" : "";
        QueueHintIcon.SetResource(TextBlock.ForegroundProperty, caution ? "SystemFillColorCautionBrush" : "AccentTextFillColorPrimaryBrush");
    }
}
