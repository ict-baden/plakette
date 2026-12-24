// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Data;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Policies;
using Plakette.Services.Server;
using Plakette.UI.Options;
using Plakette.UI.Print;
using Plakette.UI.Server;
using Setzerei.Client;
using QuantityMode = Plakette.Core.Printing.Jobs.QuantityMode;

namespace Plakette.UI.Pages;

/// <summary>Ein Drucker der Setzerei in der Druckerauswahl.</summary>
/// <param name="Printer">Der Drucker; null = Eintrag, der sagt, warum es keine Drucker gibt.</param>
/// <param name="Text">Name bzw. Satz.</param>
/// <param name="Info">Zweite Zeile.</param>
internal sealed record ServerPrinterChoice(PrinterItem? Printer, string Text, string Info) : PrinterEntry
{
    /// <inheritdoc/>
    public override string Label => Text;

    /// <inheritdoc/>
    public override string Detail => Info;
}

/// <summary>Warum gerade nicht über die Setzerei gedruckt wird und was als Nächstes hilft.</summary>
/// <param name="Text">Grund.</param>
/// <param name="Button">Beschriftung des nächsten Schritts; null = keiner.</param>
/// <param name="Glyph">Symbol dazu.</param>
/// <param name="Step">Der nächste Schritt.</param>
internal sealed record ServerPrintBlock(string Text, string? Button = null, string Glyph = "", Func<Task>? Step = null);

// Drucken über die Setzerei: eigene Gruppe in der Druckerauswahl, Grund und nächster Schritt, wenn es nicht geht, Ergebnis
// und die Aufträge, deren Ausgang noch offen ist. Ohne eingetragenen Server gibt es hier nichts zu sehen und keine Anfrage.
public partial class PrintPage
{
    private const string RefreshGlyph = "\uE72C", CancelGlyph = "\uE711", WarningGlyph = "\uE7BA";

    /// <summary>So lange zählt ein weiterer Klick auf „Drucken“ noch als Doppelklick.</summary>
    internal TimeSpan ServerClickPause { get; set; } = TimeSpan.FromMilliseconds(750);

    /// <summary>So lange wartet die Seite nach der Annahme auf das Ergebnis.</summary>
    internal TimeSpan ServerWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Rückfragen beim Drucken über die Setzerei (Tests: feste Antwort); Standard: Dialog.</summary>
    internal Func<string, Task<bool>>? ConfirmServerPrint { get; set; }

    private readonly Border _serverCard = new() { IsVisible = false, Tag = "serverPrint" };
    private readonly TextBlock _serverIcon = new() { Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _serverText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _serverStep = new() { Focusable = false, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _serverJobsCard = new() { IsVisible = false, Tag = "serverJobs" };
    private readonly StackPanel _serverJobs = new() { Spacing = 10 };

    private List<ServerPrinterChoice> _serverEntries = [];
    private string? _chosenServerPrinter;
    private object? _serverKey;
    private CancellationTokenSource? _serverLoad;
    private ServerPrintBlock? _serverBlock;
    private string? _formKey, _formProblem;
    private string? _defaultsKey;
    private Dictionary<string, string> _defaults = [];
    private (Dictionary<string, string>? Values, IReadOnlyList<InputCard> Cards) _defaultsShown = (null, []);
    private bool _quantityDriven;
    private long? _serverClick;
    private int _jobsRead;

    /// <summary>Der gewählte Drucker der Setzerei; null bei einem eigenen Drucker, ohne Auswahl und beim Eintrag ohne Drucker.</summary>
    internal PrinterItem? SelectedServerPrinter => (PrinterBox.SelectedItem as ServerPrinterChoice)?.Printer;

    /// <summary>Ist ein Eintrag der Gruppe „Drucker der Setzerei“ gewählt?</summary>
    private bool ServerSelected => PrinterBox.SelectedItem is ServerPrinterChoice;

    /// <summary>
    /// Zählt der Server, was die Seite zeigt? Nur bei dem, was er druckt: dem ersten Etikett einer Vorlage von ihm, ohne Optionen, die es dort
    /// nicht gibt. Bei allem anderen bleibt auch mit einem Drucker der Setzerei nur der Weg in eine Datei, und die zählt mit dem Stand
    /// dieses Computers.
    /// </summary>
    private bool ServerCounts => ServerSelected && !AllLabels && _labelIndex == 0 && !HasServerOptions && State.CurrentServerDocument is not null;

    /// <summary>
    /// Satz dazu, dass eine Datei anders zählt, als die Karten zeigen: Der Server erfährt nichts von ihr und druckte seine Nummern noch
    /// einmal. null, wenn beides dasselbe ist.
    /// </summary>
    private string? FileCountsNote => ServerCounts && _cards.Any(c => c is { ShowsNext: true, IsEntered: false }) ? ServerStrings.Server_Print_FileCounts : null;

    /// <summary>Warum gerade nicht über die Setzerei gedruckt wird (Tests); null = es geht, oder ein eigener Drucker ist gewählt.</summary>
    internal ServerPrintBlock? ServerPrintBlocked => _serverBlock;

    /// <summary>Karte mit Grund und nächstem Schritt (Tests).</summary>
    internal Border ServerCard => _serverCard;

    /// <summary>Karte mit den offenen Aufträgen (Tests).</summary>
    internal Border ServerJobsCard => _serverJobsCard;

    // ================= Aufbau =================

    private void BuildServerControls()
    {
        _serverIcon.Classes.Add("icon");
        _serverText.Classes.Add("caption");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(_serverIcon);
        Grid.SetColumn(_serverText, 1);
        grid.Children.Add(_serverText);
        Grid.SetColumn(_serverStep, 2);
        grid.Children.Add(_serverStep);
        _serverCard.Classes.Add("card");
        _serverCard.Child = grid;

        var title = new TextBlock { Text = ServerStrings.Server_Print_JobsTitle, Margin = new Thickness(0, 0, 0, 8) };
        title.Classes.Add("bodyStrong");
        _serverJobsCard.Classes.Add("card");
        _serverJobsCard.Child = new StackPanel { Children = { title, _serverJobs } };

        var page = (Panel)Scroller.Content!;
        int at = page.Children.IndexOf(OptionsCard) + 1;
        page.Children.Insert(at, _serverCard);
        page.Children.Insert(at + 1, _serverJobsCard);
    }

    private void ShowServer()
    {
        State.ServerChanged += OnServerChanged;
        State.ServerFilesChanged += OnServerFilesChanged;
        Ui.Run(State, LoadServerPrintersAsync, ServerStrings.Server_Print_Group);
        Ui.Run(State, ReadServerJobsAsync, ServerStrings.Server_Print_JobsTitle);
    }

    private void HideServer()
    {
        State.ServerChanged -= OnServerChanged;
        State.ServerFilesChanged -= OnServerFilesChanged;
        _serverLoad?.Cancel();
        _serverLoad = null;
        _serverKey = null;
        // Beim nächsten Zeigen neu fragen: Inzwischen kann die Fassung freigegeben sein
        _formKey = null;
    }

    private void OnServerChanged()
    {
        if (_serverLoad is null && !Equals(_serverKey, ServerKey())) Ui.Run(State, LoadServerPrintersAsync, ServerStrings.Server_Print_Group);
        Ui.Run(State, ReadServerJobsAsync, ServerStrings.Server_Print_JobsTitle);
        RequestRefresh();
    }

    /// <summary>Freigegeben, zurückgezogen oder andere Rechte: Ob der Server diese Fassung druckt, gilt danach neu.</summary>
    private void OnServerFilesChanged(IReadOnlyList<LibraryChange> changes)
    {
        if (State.CurrentServerDocument is not { } document || !(changes.Count == 0 || changes.Any(c => c.Kind != "file" || c.Id == document.Id))) return;
        _formKey = null;
        RequestRefresh();
    }

    private object ServerKey() => (State.Server.Address, State.Server.User?.Id, State.Server.State);

    // ================= Drucker =================

    /// <summary>Holt die Drucker im Hintergrund; ohne eingetragenen Server bleibt alles, wie es war.</summary>
    private async Task LoadServerPrintersAsync()
    {
        _serverLoad?.Cancel();
        _serverLoad = null;
        if (!State.Server.IsConfigured)
        {
            _serverKey = ServerKey();
            _chosenServerPrinter = null;
            SetServerEntries([]);
            return;
        }
        using var load = _serverLoad = new CancellationTokenSource();
        List<ServerPrinterChoice> entries;
        (Uri?, string?) account = default;
        if (_serverEntries.Count == 0) SetServerEntries([new(null, ServerStrings.Server_Print_Loading, State.Server.DisplayName)]);
        try
        {
            await State.Server.LoadSignInAsync();
            account = (State.Server.Address, State.Server.User?.Id);
            if (!State.Server.IsSignedIn) entries = [new(null, ServerStrings.Server_Print_SignIn, State.Server.DisplayName)];
            else
            {
                var setup = SourceDocument.Setup;
                var printers = await State.ServerPrinting.PrintersAsync(setup.WidthMm, setup.HeightMm, load.Token);
                entries = printers.Count == 0 ? [new(null, ServerStrings.Server_Print_NoPrinters, State.Server.DisplayName)] : [.. printers.Select(Choice)];
            }
        }
        catch (ServerException ex)
        {
            entries = ex.Problem == ServerProblem.SignInRequired ? [new(null, ServerStrings.Server_Print_SignIn, State.Server.DisplayName)]
                : [new(null, ServerStrings.Server_Print_Unavailable, ex.Message)];
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_serverLoad, load)) _serverLoad = null;
        }
        if (load.IsCancellationRequested || !_visible) return;
        if (account != (State.Server.Address, State.Server.User?.Id))
        {
            // Währenddessen ab- oder umgemeldet: Diese Drucker gelten nicht mehr
            await LoadServerPrintersAsync();
            return;
        }
        // Eine Setzerei ohne Druckdienst hat keine Drucker anzubieten
        if (State.Server.State == ServerState.Connected && !State.Server.Has("print")) entries = [];
        _serverKey = ServerKey();
        SetServerEntries(entries);
    }

    private static ServerPrinterChoice Choice(PrinterItem printer)
    {
        var detail = string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Print_PrinterDetail, printer.Dpi);
        if (printer.Held) detail += " · " + ServerStrings.Server_Print_PrinterHeld;
        if (printer.Fits == false) detail += " · " + ServerStrings.Server_Print_PrinterNoFit;
        return new ServerPrinterChoice(printer, ServerConnection.Clean(printer.Name), detail);
    }

    private void SetServerEntries(List<ServerPrinterChoice> entries)
    {
        if (entries.Count > 0) entries[0] = entries[0] with { Group = ServerStrings.Server_Print_Group };
        if (_serverEntries.SequenceEqual(entries)) return;
        _serverEntries = entries;
        UpdatePrinters();
        RequestRefresh();
    }

    /// <summary>
    /// Der Eintrag, der gewählt bleibt: <paramref name="own"/>, solange niemand die Setzerei gewählt hat. Gibt es den gewählten Drucker
    /// der Setzerei nicht mehr, ist nichts gewählt – nie wird ein anderer untergeschoben.
    /// </summary>
    private PrinterEntry? PickEntry(PrinterChoice? own) => _chosenServerPrinter is not { } id ? own
        : _serverEntries.FirstOrDefault(e => e.Printer?.Id == id) ?? _serverEntries.FirstOrDefault(e => e.Printer is null);

    private void ServerEntryChosen(ServerPrinterChoice choice) => _chosenServerPrinter = choice.Printer?.Id ?? "";

    // ================= Zustand =================

    /// <summary>Blendet aus, was beim Drucken über die Setzerei nicht gilt.</summary>
    private void ShowServerParts()
    {
        JobHost.IsVisible = _simpleView != true && !ServerSelected;
        DatabaseHost.IsVisible = !ServerSelected;
    }

    /// <summary>
    /// Vor jeder Prüfung: Über die Setzerei bestimmt der Server die Datensätze. Die Menge, die hier eine Datenbank vorgegeben hat,
    /// darf nicht als eigene Menge mitgehen.
    /// </summary>
    private bool DrivenHere(bool driven)
    {
        ShowServerParts();
        if (ServerSelected)
        {
            if (_quantityDriven) QuantityBox.Value = 1;
            driven = false;
        }
        _quantityDriven = driven;
        return driven;
    }

    /// <summary>Beim Drucken über die Setzerei zählen hier nur Fehler an den Eingaben; alles andere prüft der Server mit seinen Daten.</summary>
    private IReadOnlyList<DataError> ErrorsHere(IReadOnlyList<DataError> errors) => !ServerSelected ? errors
        : [.. errors.Where(e => e.VariableName is { } name && _cards.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>Karte mit Grund und nächstem Schritt bzw. Hinweis; bei eigenen Druckern ist sie weg.</summary>
    private void UpdateServerCard()
    {
        _serverJobsCard.IsEnabled = !IsBusy;
        _serverBlock = ServerSelected ? ServerBlock() : null;
        PrinterBox.PlaceholderText = _serverEntries.Any(e => e.Printer is not null) ? ServerStrings.Server_Print_Choose : PrinterStrings.Printers_None;
        _serverCard.IsVisible = ServerSelected;
        if (!ServerSelected) return;
        if (_serverBlock is null) CheckServerForm();
        _serverCard.Classes.Set("caution", _serverBlock is not null);
        _serverIcon.Text = _serverBlock is null ? "\uE946" : WarningGlyph;
        _serverIcon.SetResource(TextBlock.ForegroundProperty, _serverBlock is null ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush");
        // Auch wenn der Druck gesperrt ist: Speichern geht trotzdem
        _serverText.Text = string.Join(" ", new[] { _serverBlock?.Text ?? ServerStrings.Server_Print_Hint, SaveZplButton.IsVisible ? FileCountsNote : null }.OfType<string>());
        var shown = (_serverStep.Content as Button)?.Tag as string;
        if (_serverBlock is not { Button: { } text, Step: { } step }) _serverStep.Content = null;
        // Derselbe Knopf bleibt stehen, sonst verlöre er bei jeder Prüfung den Fokus
        else if (shown != text) _serverStep.Content = ServerButton(_serverBlock.Glyph, text, () => _serverBlock?.Step?.Invoke() ?? step());
        _serverStep.IsEnabled = !IsBusy;
    }

    private Button ServerButton(string glyph, string text, Func<Task> work, string? tip = null)
    {
        var button = OptionsBuilder.Button(glyph, text, () => Ui.Run(State, work, text));
        button.Tag = text;
        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetHelpText(button, tip);
        }
        return button;
    }

    /// <summary>Warum über die Setzerei gerade nicht gedruckt wird; null = nichts spricht dagegen (das letzte Wort hat der Server).</summary>
    private ServerPrintBlock? ServerBlock()
    {
        string Text(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
        if (!State.Server.IsSignedIn) return new(ServerStrings.Server_Print_SignIn, ServerStrings.Server_SignIn_Button, "\uE8D7", SignInForPrintAsync);
        if (SelectedServerPrinter is null)
        {
            var entry = (ServerPrinterChoice)PrinterBox.SelectedItem!;
            if (entry.Text == ServerStrings.Server_Print_Unavailable) return new(entry.Info, LibraryStrings.Library_Ui_Refresh, RefreshGlyph, LoadServerPrintersAsync);
            return new(entry.Text, entry.Text == ServerStrings.Server_Print_Loading ? null : LibraryStrings.Library_Ui_Refresh, RefreshGlyph, LoadServerPrintersAsync);
        }
        if (ProductionNoticeMessage is { } locked) return new(locked);
        if (State.CurrentServerDocument is not { } document)
            return new(ServerStrings.Server_Print_NotFromServer, LibraryStrings.Library_Designer_OpenLibrary, "\uE838", () => { State.RequestPage("bibliothek"); return Task.CompletedTask; });
        if (!State.ServerDocuments.IsCurrent(document)) return new(Text(ServerStrings.Server_Lock_Other, document.ServerPath, new Uri(document.Info.Server).Authority, document.Info.UserName));
        if (document.IsOutdated) return new(Text(ServerStrings.Server_Window_Differs, document.ServerPath), Strings.App_Nav_Designer, "\uED14", ToDesigner);
        if (document.Conflict != ServerConflict.None) return new(ServerDocuments.ConflictText(document), Strings.App_Nav_Designer, "\uED14", ToDesigner);
        if (!State.IsUnchangedServerRevision)
            return OperatorRules.CanSave(State.OperatorMode) && document.IsCheckedOut
                ? new(Text(ServerStrings.Server_Print_CheckInFirst, document.ServerPath), ServerStrings.Server_CheckIn_Menu, "\uE73E", CheckInForPrintAsync)
                : new(Text(ServerStrings.Server_Print_CheckInFirst, document.ServerPath), Strings.App_Nav_Designer, "\uED14", ToDesigner);
        if (document.NewerRevision is { } newer) return new(Text(ServerStrings.Server_Print_NewerFirst, document.ServerPath, newer), ServerStrings.Server_LoadNewer, "\uE838", State.LoadServerStateAsync);
        // Die Setzerei druckt das erste Etikett einer Datei: Ein anderes oder alle fielen sonst still weg
        if (AllLabels || _labelIndex != 0) return new(Text(ServerStrings.Server_Print_FirstLabelOnly, LabelName(0)), ServerStrings.Server_Print_FirstLabel, "\uE8EC", () =>
        {
            ChooseLabel(0);
            return Task.CompletedTask;
        });
        if (HasServerOptions) return new(ServerStrings.Server_Print_Options, ServerStrings.Server_Print_OptionsReset, RefreshGlyph, ResetServerOptionsAsync);
        if (_formProblem is { } refused && _formKey == FormKey(document)) return new(refused, LibraryStrings.Library_Ui_Refresh, RefreshGlyph, RecheckServerFormAsync);
        return null;
    }

    private Task ToDesigner()
    {
        State.RequestPage("designer");
        return Task.CompletedTask;
    }

    private async Task SignInForPrintAsync()
    {
        if (await ServerDialogs.ConnectAsync(this, State)) await State.RefreshServerDocumentAsync();
    }

    private async Task CheckInForPrintAsync()
    {
        if (State.CurrentServerDocument is not { } document) return;
        if (await ServerDialogs.AskCheckInAsync(this, document.ServerPath, State.Server.CommentRequired) is { } comment) await State.CheckInServerAsync(comment);
        RequestRefresh();
    }

    /// <summary>Ist etwas eingestellt, das es über die Setzerei nicht gibt? Es fiele sonst still weg.</summary>
    private bool HasServerOptions => QuantityMode != QuantityMode.Labels || _setsBox.Value is not (null or 1) || _skippedBox.Value is not (null or 0)
        || !Overrides.IsEmpty || PrintsToFile || _recallBox.IsChecked == true;

    private Task ResetServerOptionsAsync()
    {
        var copies = CopiesBox.Value;
        ResetHiddenJobOptions();
        CopiesBox.Value = copies;
        RequestRefresh();
        return Task.CompletedTask;
    }

    /// <summary>Wofür der Server gefragt ist. Mit der Nummer: Beim Freigeben bekommt dieselbe Fassung eine neue, und unter der alten kennt er sie nicht mehr.</summary>
    private string FormKey(ServerDocument document) => document.Id + "\n" + document.Info.RevisionId + "\n" + document.Info.Revision + "\n" + State.Server.User?.Id;

    private Task RecheckServerFormAsync()
    {
        _formKey = _formProblem = null;
        RequestRefresh();
        return Task.CompletedTask;
    }

    /// <summary>Fragt je Fassung einmal, ob der Server sie druckt (Freigabe, Rechte), damit der Grund vor dem Klick dasteht.</summary>
    private void CheckServerForm()
    {
        if (!_visible || State.CurrentServerDocument is not { } document || _formKey == FormKey(document)) return;
        string key = _formKey = FormKey(document);
        _formProblem = null;
        Ui.Run(State, async () =>
        {
            try
            {
                TakeServerDefaults(key, await State.ServerPrinting.FormAsync(document.Id, document.Info.Revision));
                RequestRefresh();
            }
            catch (ServerException ex)
            {
                // Nur ein Nein des Servers sperrt; ist er nicht zu erreichen, meldet das der Druck
                if (ex.Problem != ServerProblem.Refused || _formKey != key) return;
                _formProblem = ex.Message;
                RequestRefresh();
            }
        }, PrintStrings.Print_Page_Print);
    }

    private void TakeServerDefaults(string key, PrintForm form) =>
        (_defaultsKey, _defaults) = (key, form.Fields.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f.Name, f => f.Default ?? "", StringComparer.OrdinalIgnoreCase));

    /// <summary>Die Vorgaben des Servers für die gezeigte Fassung; null bei einem eigenen Drucker, bei „Alle Etiketten“ und solange sie nicht bekannt sind.</summary>
    private Dictionary<string, string>? ServerDefaults =>
        ServerSelected && !AllLabels && _labelIndex == 0 && State.CurrentServerDocument is { } document && _defaultsKey == FormKey(document) ? _defaults : null;

    /// <summary>Die nächste Nummer eines gemerkten Zählers auf dem Server; null, wenn sie hier nicht gilt oder nicht zur Karte passt.</summary>
    private string? ServerNumber(InputCard card) =>
        ServerCounts && card.ShowsNext && ServerDefaults?.GetValueOrDefault(card.Name) is { Length: > 0 } next
            && (card.StartBox is null || long.TryParse(next, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) ? next : null;

    /// <summary>
    /// Über die Setzerei gelten die letzten Werte, die der Server sich gemerkt hat (Zähler, Eingaben), nicht die Startwerte der Vorlage:
    /// Die Karten zeigen sie. Bei einem eigenen Drucker stehen wieder die eigenen Vorgaben da.
    /// </summary>
    private void SyncServerDefaults()
    {
        var values = ServerDefaults;
        if (ReferenceEquals(values, _defaultsShown.Values) && _cards.SequenceEqual(_defaultsShown.Cards)) return;
        // Ohne Vorgaben vom Server bleibt stehen, was die Karten beim Anlegen selbst gewählt haben
        if (values is not null || _defaultsShown.Values is not null)
            foreach (var card in _cards) card.SetDefault(values?.GetValueOrDefault(card.Name));
        _defaultsShown = (values, [.. _cards]);
    }

    /// <summary>Eingaben für den Server: Zähler nur, wenn jemand ihren Start geändert hat – sonst zählt der Server von seinem Stand weiter.</summary>
    private Dictionary<string, string> ServerValues() =>
        PromptValues().Where(v => _cards.First(c => string.Equals(c.Name, v.Key, StringComparison.OrdinalIgnoreCase)) is { Variable: not CounterVariable } or { IsModified: true })
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, long> ServerStarts() =>
        _cards.Where(c => c.IsModified && c.Start is not null).ToDictionary(c => c.Name, c => c.Start!.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Der Server hat den Auftrag <paramref name="order"/>: Seine eingegebenen Startwerte von Zählern mit gemerktem Stand sind verbraucht, der
    /// nächste Auftrag zählt dort weiter. Die neuen Vorgaben kommen vom Server. Was seither eingegeben wurde, gilt weiter – nachgefragt
    /// wird auch nach früheren Aufträgen und anderen Vorlagen.
    /// </summary>
    private void ServerCountersUsed(PrintOrder? order)
    {
        if (order is not null && order.Template == State.CurrentServerDocument?.Id)
        {
            var (values, starts) = (ServerValues(), ServerStarts());
            foreach (var card in _cards.Where(c => c.Variable is CounterVariable { RememberLastValue: true }))
                if (values.TryGetValue(card.Name, out var value) && order.Values?.GetValueOrDefault(card.Name) == value
                    || starts.TryGetValue(card.Name, out var start) && order.CounterStarts is { } used && used.TryGetValue(card.Name, out var from) && start == from)
                    card.Release();
        }
        _formKey = null;
        RequestRefresh();
    }

    // ================= Drucken =================

    /// <summary>
    /// Druckt über die Setzerei. Ein zweiter Klick während des Laufs oder kurz nach dem ersten (Doppelklick, schneller Server) zählt nicht.
    /// </summary>
    private Task PrintOnServerAsync()
    {
        long now = Environment.TickCount64;
        bool doubled = _serverClick is { } last && now - last < ServerClickPause.TotalMilliseconds;
        _serverClick = now;
        if (IsBusy || doubled || !Running.IsCompleted) return Running;
        return Running = PrintOnServerCoreAsync();
    }

    private async Task PrintOnServerCoreAsync()
    {
        if (ShowServerBlock() || SelectedServerPrinter is not { } printer || State.CurrentServerDocument is not { } document) return;
        // Serielle Geräte mit „beim Druck lesen“ zuerst lesen; scheitert eines, wird nicht gedruckt
        if (!await Devices.SerialInputUi.ReadAtPrintAsync(_cards, State)) return;
        await ServerWorkAsync(async token =>
        {
            // Hat inzwischen jemand eine neue Fassung eingecheckt, oder zeigt der Reiter etwas anderes als die Arbeitsdatei?
            var shown = document.LoadedSha256;
            if (!await State.ServerDocuments.RefreshAsync(document, token))
            {
                State.Report(NoticeKind.Error, State.Server.Problem ?? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Error_Offline, State.Server.DisplayName));
                return;
            }
            await State.LookAtServerFilesAsync();
            UpdateProductionNotice();
            RefreshNow();
            // Eben neu geladen (mit Meldung): Das hat hier noch niemand gesehen
            if (document.LoadedSha256 != shown) return;
            if (ShowServerBlock() || !ReferenceEquals(document, State.CurrentServerDocument) || SelectedServerPrinter?.Id != printer.Id) return;
            if (FeatureSwitches.UsedDisabled(State.Document, State.Settings) is { Count: > 0 } used)
            {
                State.Report(NoticeKind.Error, Format(OptionsStrings.Options_Feature_DisabledInsert, string.Join(", ", used.Select(FeatureSwitches.DisplayName))));
                return;
            }
            if (HasErrors || Quantity is not { } quantity || Copies is not { } copies)
            {
                State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
                return;
            }
            var order = new PrintOrder
            {
                Template = document.Id, Revision = document.Info.Revision, Printer = printer.Id, Quantity = quantity, Copies = copies,
                Values = ServerValues(), CounterStarts = ServerStarts(), Computer = Environment.MachineName,
                // Zwischen dem Abgleich eben und der Annahme kann jemand die Fassung austauschen: Der Server druckt nur die, die hier zu sehen ist
                ExpectedRevisionId = State.Server.Has("expectedRevision") ? document.Info.RevisionId : null,
            };
            string name = ServerConnection.Clean(printer.Name);
            try
            {
                var check = await State.ServerPrinting.CheckAsync(order, token);
                if (!await AllowServerPrintAsync(order, check, name)) return;
                token.ThrowIfCancellationRequested();
                await SendServerAsync(order, document.ServerPath, name, [.. check.Warnings.Select(ServerConnection.Clean)], token);
            }
            catch (ServerException ex) when (ex.InnerException is SetzereiException { Code: SetzereiErrors.RevisionChanged })
            {
                // Abgelehnt, nichts gedruckt: Die Seite bietet gleich an, die neue Fassung zu laden
                if (await State.ServerDocuments.RefreshAsync(document, token)) await State.LookAtServerFilesAsync();
                UpdateProductionNotice();
                RefreshNow();
                throw;
            }
        }, ServerStrings.Server_Print_Aborted);
    }

    /// <summary>Meldet, was gegen den Druck spricht; false = nichts.</summary>
    private bool ShowServerBlock()
    {
        if (ServerBlock() is not { } block) return false;
        State.Report(NoticeKind.Warning, block.Text);
        return true;
    }

    /// <summary>Fragt nach bei anderem Material, bei großen Aufträgen und wenn der Server eine andere Zahl druckt, als hier steht (Datensätze).</summary>
    private async Task<bool> AllowServerPrintAsync(PrintOrder order, PrintCheck check, string printer)
    {
        if (check.Fits == false && !await AskServerPrintAsync(Format(ServerStrings.Server_Print_NoFit, printer))) return false;
        bool large = State.Settings.ConfirmPrintAbove > 0 && check.Labels > State.Settings.ConfirmPrintAbove;
        return !large && check.Labels == (long)order.Quantity * order.Copies || await AskServerPrintAsync(Format(ServerStrings.Server_Print_ConfirmCount, check.Labels, printer));
    }

    private Task<bool> AskServerPrintAsync(string text) => ConfirmServerPrint?.Invoke(text) ?? Dialogs.ConfirmAsync(this, PrintStrings.Print_Page_Print, text, warning: true);

    private async Task SendServerAsync(PrintOrder order, string template, string printer, IReadOnlyList<string> warnings, CancellationToken token)
    {
        ServerPrintResult result;
        try
        {
            result = await State.ServerPrinting.PrintAsync(order, template, printer, token);
        }
        catch (ServerPrintPendingException pending)
        {
            bool elsewhere = !State.ServerPrinting.IsHere(pending.Job);
            if (!elsewhere && State.ServerPrinting.MayAsk(pending.Job))
            {
                // Derselbe Auftrag ist noch offen: nachfragen statt ein zweites Mal drucken
                await AskServerJobAsync(pending.Job, token);
                return;
            }
            if (!await AskServerPrintAsync(ServerPrinting.Text(elsewhere ? ServerStrings.Server_Print_ElsewhereAnew : ServerStrings.Server_Print_PrintAnew, pending.Job))) return;
            State.ServerPrinting.Forget(pending.Job);
            result = await State.ServerPrinting.PrintAsync(order, template, printer, token);
        }
        await ShowServerResultAsync(result, order, warnings, token);
    }

    private async Task AskServerJobAsync(ServerPrintJob job, CancellationToken token)
    {
        ServerPrintResult result;
        try
        {
            result = await State.ServerPrinting.AskAgainAsync(job, token);
        }
        catch (OperationCanceledException)
        {
            result = new ServerPrintResult(ServerPrintOutcome.Open, job);
        }
        await ShowServerResultAsync(result, job.Order, result.Repeated && result.Outcome == ServerPrintOutcome.Accepted ? [ServerStrings.Server_Print_Repeated] : [], token);
    }

    /// <summary>Wartet kurz auf das Ergebnis und meldet es: gesendet, gedruckt, unklar, noch in der Warteschlange, gescheitert.</summary>
    private async Task ShowServerResultAsync(ServerPrintResult result, PrintOrder? order, IReadOnlyList<string> notes, CancellationToken token)
    {
        var job = result.Job;
        if (result.Outcome != ServerPrintOutcome.Accepted)
        {
            var text = ServerPrinting.Text(result.Outcome == ServerPrintOutcome.Open ? ServerStrings.Server_Print_Open : ServerStrings.Server_Print_KnownBefore, job);
            State.Report(NoticeKind.Warning, string.Join(Environment.NewLine, new[] { result.Problem, text }.OfType<string>()));
            return;
        }
        ServerCountersUsed(order);
        if (!job.IsFinished)
        {
            SummaryText.Text = ServerStrings.Server_Print_Following;
            try
            {
                job = await State.ServerPrinting.FollowAsync(job, ServerWait, token);
            }
            catch (OperationCanceledException)
            {
                // Nur das Warten ist zu Ende; der Auftrag steht weiter in der Liste
            }
            catch (ServerException ex)
            {
                State.Report(NoticeKind.Warning, string.Join(Environment.NewLine, [ServerPrinting.Text(ServerStrings.Server_Print_StateUnknown, job), ex.Message, .. notes]));
                return;
            }
        }
        ReportServerJob(job, notes);
    }

    private void ReportServerJob(ServerPrintJob job, IReadOnlyList<string> notes)
    {
        var kind = job.State switch
        {
            PrintJobState.Sent or PrintJobState.Printed => notes.Count > 0 ? NoticeKind.Warning : NoticeKind.Success,
            PrintJobState.Failed => NoticeKind.Error,
            PrintJobState.Unclear or PrintJobState.Canceled or PrintJobState.Held => NoticeKind.Warning,
            _ => NoticeKind.Info,
        };
        State.Report(kind, string.Join(Environment.NewLine, [StateText(job), .. notes]));
    }

    private static string StateText(ServerPrintJob job)
    {
        var text = ServerPrinting.Text(job.State switch
        {
            PrintJobState.Sent => ServerStrings.Server_Print_Sent,
            PrintJobState.Printed => ServerStrings.Server_Print_Printed,
            PrintJobState.Unclear => ServerStrings.Server_Print_Unclear,
            PrintJobState.Failed => ServerStrings.Server_Print_Failed,
            PrintJobState.Canceled => ServerStrings.Server_Print_Canceled,
            PrintJobState.Held => ServerStrings.Server_Print_Held,
            PrintJobState.Unknown => ServerStrings.Server_Print_StateUnknown,
            _ => ServerStrings.Server_Print_Waiting,
        }, job);
        return job.Error is { Length: > 0 } error ? text + " " + error : text;
    }

    /// <summary>Ein Vorgang mit dem Server: Knöpfe gesperrt, abbrechbar, Fehler als Meldung; <paramref name="aborted"/> nach einem Abbruch.</summary>
    private async Task ServerWorkAsync(Func<CancellationToken, Task> work, string? aborted = null)
    {
        using var busy = StartBusy(PrintStrings.Print_Page_Printing);
        try
        {
            await work(busy.Token);
        }
        catch (ServerException ex)
        {
            State.Report(NoticeKind.Error, ex.Message);
        }
        catch (OperationCanceledException)
        {
            if (aborted is not null) State.Report(NoticeKind.Warning, aborted);
        }
        finally
        {
            EndBusy();
            RequestRefresh();
            Ui.Run(State, ReadServerJobsAsync, ServerStrings.Server_Print_JobsTitle);
        }
    }

    // ================= Offene Aufträge =================

    /// <summary>Liest die gemerkten Aufträge und zeigt sie. Gefragt wird der Server dabei nicht.</summary>
    internal async Task ReadServerJobsAsync()
    {
        int turn = ++_jobsRead;
        var jobs = State.Server.IsConfigured ? await Task.Run(State.ServerPrinting.Jobs) : [];
        // Der eigene Auftrag, der gerade unterwegs ist, ist noch nicht „offen“
        if (turn != _jobsRead || IsBusy) return;
        _serverJobs.Children.Clear();
        foreach (var job in jobs) _serverJobs.Children.Add(JobRow(job));
        _serverJobsCard.IsVisible = jobs.Count > 0;
    }

    private Control JobRow(ServerPrintJob job)
    {
        bool here = State.ServerPrinting.IsHere(job), mayAsk = here && State.ServerPrinting.MayAsk(job);
        var text = new TextBlock
        {
            Text = job.IsOpen ? ServerPrinting.Text(!here ? ServerStrings.Server_Print_OpenElsewhere : mayAsk ? ServerStrings.Server_Print_OpenJob : ServerStrings.Server_Print_OpenOld, job) : StateText(job),
            FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        };
        text.Classes.Add("caption");
        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        void Add(string glyph, string label, Func<CancellationToken, Task> work, string? tip = null) => buttons.Children.Add(ServerButton(glyph, label, () => ServerJobAsync(work), tip));
        if (job.IsOpen)
        {
            if (mayAsk) Add(RefreshGlyph, ServerStrings.Server_Print_Ask, token => AskServerJobAsync(job, token), ServerStrings.Server_Print_AskTip);
            Add(CancelGlyph, ServerStrings.Server_Print_Forget, async _ =>
            {
                if (await AskServerPrintAsync(ServerPrinting.Text(ServerStrings.Server_Print_ForgetText, job))) State.ServerPrinting.Forget(job);
            });
        }
        else if (job.IsRunning)
        {
            Add(RefreshGlyph, LibraryStrings.Library_Ui_Refresh, async token => ReportServerJob(await State.ServerPrinting.FollowAsync(job, TimeSpan.Zero, token), []));
            Add(CancelGlyph, ServerStrings.Server_Print_CancelJob, async token => ReportServerJob(await State.ServerPrinting.CancelAsync(job, token), []));
        }
        else Add(CancelGlyph, ServerStrings.Server_Print_Hide, _ =>
        {
            State.ServerPrinting.Forget(job);
            return Task.CompletedTask;
        });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Tag = job.Key };
        row.Children.Add(text);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    private Task ServerJobAsync(Func<CancellationToken, Task> work)
    {
        if (IsBusy || !Running.IsCompleted) return Running;
        return Running = ServerWorkAsync(work);
    }
}
