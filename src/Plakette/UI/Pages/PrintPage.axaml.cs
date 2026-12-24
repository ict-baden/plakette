// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Printing.Jobs;
using Plakette.Core.Printing.Languages;
using Plakette.Core.Rendering;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Core.Zpl;
using Plakette.UI.Print;
using Plakette.UI.Rendering;

namespace Plakette.UI.Pages;

/// <summary>
/// Drucken (Spezifikation §9.3): Drucker, Menge und Kopien, Eingabekarten für die Eingabevariablen und die abgefragten
/// Zählerstarts, Vorschau mit Blättern, „Drucken“ und „Als ZPL speichern …“. Fehler der Daten verhindern den Druck und
/// stehen an der Karte der Variablen bzw. in einer Liste (Objekte, Einrichtung).
/// </summary>
public partial class PrintPage : UserControl, IPage
{
    /// <summary>Höchstens so viele Etiketten werden für die Vorschau berechnet (Spezifikation §9.3).</summary>
    internal const int MaxPreviewLabels = 999;

    /// <summary>Längste Kante des Vorschaubilds in Pixeln (größere Etiketten werden verkleinert gerendert).</summary>
    private const int MaxPreviewSide = 1600;

    /// <summary>So oft wird geprüft, ob ein Datum/Uhrzeit-Wert der Vorschau veraltet ist.</summary>
    private static readonly TimeSpan ClockInterval = TimeSpan.FromSeconds(1);

    private readonly List<InputCard> _cards = [];
    private readonly List<string> _generalErrors = [];
    private readonly ObjectCheck _objectCheck = new();
    private readonly DispatcherTimer _clockTimer = new() { Interval = ClockInterval };
    private int _cardsGeneration;
    private string _signature = "";
    private string? _chosenPrinterId;
    private DateTimeOffset _previewTime;
    private int _previewIndex;
    private bool _visible;
    private bool _refreshPending;
    private bool _updatingPrinters;
    private CancellationTokenSource? _busy;
    private IDisposable? _work;
    private WriteableBitmap? _previewBitmap;
    private Func<IClock, IPrintService>? _createPrintService;
    private readonly Databases.RecordCard _records = null!;
    private Core.Data.Databases.DatabaseJob? _databaseJob;

    /// <summary>Für den XAML-Vorschauer.</summary>
    public PrintPage() => InitializeComponent();

    internal PrintPage(AppState state)
    {
        InitializeComponent();
        State = state;
        // B10: Bedienelemente des Auftrags (PrintPage.Job.cs)
        BuildJobControls();
        // Drucken über die Setzerei (Server/PrintPage.Server.cs)
        BuildServerControls();
        // Schmales Fenster: untereinander (Print/PrintPage.Narrow.cs)
        AttachNarrow();
        // Spezifikation 0.3 §4.2: „Anhängen“ gilt nicht für Raster (PDF) – nach „In Datei“ neu bestimmt
        _toFileBox.IsCheckedChanged += (_, _) => UpdateFileControls();
        _previewTime = Clock.Now;
        _cardsGeneration = state.LabelGeneration;
        // Nur solange die Seite im Baum hängt (verborgene Seiten sind gelöst): ein anderes Etikett erkennt sie trotzdem,
        // über AppState.LabelGeneration. Beim Lösen endet auch alles, was OnShown angemeldet hat.
        this.WhileAttached(() => State.DocumentChanged += OnDocumentChanged, () =>
        {
            State.DocumentChanged -= OnDocumentChanged;
            OnHidden();
        });
        // B9: Datensätze der Datenbanken über den Eingaben
        _records = new Databases.RecordCard(state, RequestRefresh);
        DatabaseHost.Content = _records;
        // B16: eigenes Druck- bzw. Store-Formular des Etiketts statt des eingebauten Druckdialogs
        FormBanner = Forms.FormPrintBanner.Attach(state, (StackPanel)Scroller.Content!);
        NumberInput.Watch(QuantityBox, AmountChanged, (typed, shown) => ReportReverted(PrintStrings.Print_Page_Quantity, typed, shown));
        NumberInput.Watch(CopiesBox, AmountChanged, (typed, shown) => ReportReverted(PrintStrings.Print_Page_Copies, typed, shown));
        // Einfache Ansicht: Drucker, Anzahl, Vorschau und Drucken (PrintPage.ViewMode.cs)
        SimpleView.Watch(this, state, ApplyViewMode);
    }

    /// <summary>Der gemeinsame Zustand.</summary>
    internal AppState State { get; } = null!;

    /// <summary>B16: Hinweis auf ein eigenes Druck- bzw. Store-Formular des Etiketts.</summary>
    internal Forms.FormPrintBanner? FormBanner { get; }

    /// <summary>Die Uhr für Vorschau und Auftrag (Tests: feste Zeit).</summary>
    internal IClock Clock { get; set; } = SystemClock.Instance;

    /// <summary>
    /// Legt den Druckdienst mit der Uhr des Auftrags an (Tests: eigener Dienst). Standard: System-Warteschlangen über
    /// <see cref="AppState.Platform"/> wie auf der Seite Drucker (Screenshots: Demo-Warteschlangen, Tests: Fake-Plattform);
    /// die Plattform wird erst beim Senden gelesen.
    /// </summary>
    internal Func<IClock, IPrintService> CreatePrintService
    {
        get => _createPrintService ?? DefaultPrintService;
        set => _createPrintService = value;
    }

    /// <summary>Der Standard-Druckdienst: System-Warteschlangen über <see cref="AppState.Platform"/> (beim Senden gelesen).</summary>
    private IPrintService DefaultPrintService(IClock clock) => new PrintService(clock, () => State.Platform())
    {
        // UX-007: Netzwerkdrucker vor und nach dem Senden nach ihrem Zustand fragen
        CheckStatus = State.Settings.CheckPrinterStatus,
        // B17: Sperrliste und Druckergruppen aus den geltenden Einstellungen
        Restrictions = () => Devices.DeviceSettings.Restrictions(State.Settings),
        Directory = () => State.Settings.Printers,
        Settings = State.Settings,
    };

    /// <summary>Der zuletzt gestartete Druck bzw. das zuletzt gestartete Speichern (Tests warten darauf).</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Die Eingabekarten in Dokumentreihenfolge.</summary>
    internal IReadOnlyList<InputCard> Cards => _cards;

    /// <summary>Fehler, die an keiner Karte stehen (Objekte, Einrichtung, Variablen ohne Karte).</summary>
    internal IReadOnlyList<string> GeneralErrors => _generalErrors;

    /// <summary>Es gibt Fehler (Menge, Kopien, Karten oder Liste) – Drucken und Speichern sind gesperrt.</summary>
    internal bool HasErrors { get; private set; }

    /// <summary>B9: Die Datensätze der Datenbanken (Tests).</summary>
    internal Databases.RecordCard Records => _records;

    /// <summary>B9: Der Plan der Datenbanken der letzten Prüfung; null ohne Datenbanken.</summary>
    internal Core.Data.Databases.DatabaseJob? DatabaseJob => _databaseJob;

    /// <summary>Die Werte des Etiketts in der Vorschau.</summary>
    internal ResolvedLabel? PreviewValues { get; private set; }

    /// <summary>Index des Etiketts in der Vorschau (0-basiert).</summary>
    internal int PreviewIndex => _previewIndex;

    /// <summary>Zahl der Etiketten, durch die man blättern kann (höchstens <see cref="MaxPreviewLabels"/>).</summary>
    internal int PreviewCount { get; private set; } = 1;

    /// <summary>Der gewählte Drucker; null ohne eingerichteten Drucker.</summary>
    internal PrinterDefinition? SelectedPrinter => (PrinterBox.SelectedItem as PrinterChoice)?.Printer;

    /// <summary>Läuft gerade ein Druck oder ein Speichern?</summary>
    internal bool IsBusy => _busy is not null;

    // ================= Seite =================

    /// <inheritdoc/>
    public void OnShown()
    {
        if (!_visible)
        {
            _visible = true;
            State.SettingsChanged += OnSettingsChanged;
            _clockTimer.Tick += OnClockTick;
            _clockTimer.Start();
            ShowServer();
        }
        // Das Etikett kann sich geändert haben, während die Seite verborgen war
        _objectCheck.Clear();
        ChooseLabels();
        UpdatePrinters();
        SyncDocument();
        RefreshNow();
        // B19: Hinweis auf Nur-lesen-Modus bzw. nicht freigegebene Vorlage
        UpdateProductionNotice();
    }

    /// <inheritdoc/>
    public void OnHidden()
    {
        if (!_visible) return;
        _visible = false;
        State.SettingsChanged -= OnSettingsChanged;
        HideServer();
        _clockTimer.Stop();
        _clockTimer.Tick -= OnClockTick;
    }

    /// <inheritdoc/>
    public Task PrepareScreenshotAsync()
    {
        // Aussagekräftig: drei Etiketten, das zweite in der Vorschau (der Zähler des Demo-Etiketts steht auf 0002)
        UpdatePrinters();
        SyncDocument();
        QuantityBox.Value = 3;
        CopiesBox.Value = 1;
        _previewIndex = 1;
        RefreshNow();
        Scroller.Offset = default;
        return Ui.IdleAsync();
    }

    private void OnDocumentChanged()
    {
        if (!_visible) return;
        _objectCheck.Clear();
        SyncDocument();
        RequestRefresh();
    }

    private void OnSettingsChanged(PlaketteSettings old, PlaketteSettings now)
    {
        _objectCheck.Clear();
        UpdatePrinters();
        RequestRefresh();
    }

    // ================= Drucker =================

    /// <summary>Druckerliste aus den Einstellungen; gewählt bleibt die eigene Wahl, sonst der aktive Drucker.</summary>
    private void UpdatePrinters()
    {
        _updatingPrinters = true;
        try
        {
            var choices = State.Settings.Printers.Select(p => new PrinterChoice(p)).ToList();
            // B10: der an das Etikett gebundene Drucker vor dem aktiven (OB-087, UI-429)
            var bound = BoundPrinter;
            var pick = choices.FirstOrDefault(c => c.Printer.Id == _chosenPrinterId)
                ?? choices.FirstOrDefault(c => c.Printer.Id == bound?.Id)
                ?? choices.FirstOrDefault(c => c.Printer.Id == State.ActivePrinter?.Id)
                ?? choices.FirstOrDefault();
            // Dahinter die Drucker der Setzerei; gewählt ist einer nur, wenn die Person ihn gewählt hat
            PrinterBox.ItemsSource = new List<PrinterEntry>([.. choices, .. _serverEntries]);
            PrinterBox.SelectedItem = PickEntry(pick);
            NoPrinterNotice.IsVisible = choices.Count == 0 && !_serverEntries.Any(e => e.Printer is not null);
        }
        finally
        {
            _updatingPrinters = false;
        }
    }

    private void Printer_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingPrinters || State is null) return;
        if (PrinterBox.SelectedItem is ServerPrinterChoice server) ServerEntryChosen(server);
        else if (PrinterBox.SelectedItem is PrinterChoice choice)
        {
            _chosenPrinterId = choice.Printer.Id;
            _chosenServerPrinter = null;
        }
        RequestRefresh();
    }

    private void SetUpPrinter_Click(object? sender, RoutedEventArgs e) => State.RequestPage("drucker");

    // ================= Eingabekarten =================

    /// <summary>
    /// Übernimmt das offene Etikett: Karten neu, wenn sich die Variablen geändert haben. Eingegebene Werte bleiben beim
    /// selben Etikett (auch nach Rückgängig oder Speichern); ein neues oder anderes Etikett beginnt mit den Standardwerten
    /// (<see cref="AppState.LabelGeneration"/>, auch wenn es geöffnet wurde, während die Seite verborgen war).
    /// </summary>
    private void SyncDocument()
    {
        // B10: das gewählte Etikett der Datei bzw. alle (PrintPage.AllLabels.cs)
        ChooseLabels();
        int generation = State.LabelGeneration;
        bool sameLabel = generation == _cardsGeneration;
        if (!sameLabel) _previewIndex = 0;
        var labels = JobLabels;
        var document = SourceDocument;
        // Bei mehreren Etiketten bestimmt auch, wo ein gemerkter Zähler steht, welches seine Karte bekommt
        var counters = labels.Count > 1 ? new SequenceCounters(labels) : null;
        var signature = (AllLabels ? -1 : _labelIndex) + "\u001D" + string.Join("\u001D", labels.Select((l, i) => Signature(l)
            + (counters is null ? "" : string.Concat(l.Variables.OfType<CounterVariable>().Select(v => counters.Counts(i, v.Name) ? '1' : '0')))));
        if (!sameLabel || signature != _signature)
        {
            // Nur, was jemand geändert hat, bleibt; sonst gilt der (vielleicht geänderte) Standardwert
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var starts = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
            var key = CardKeys();
            foreach (var card in _cards.Where(_ => sameLabel))
            {
                string name = key(card.Name);
                if (!card.IsModified) continue;
                if (card.TextBox is { } box) texts[name] = box.Text ?? "";
                else starts[name] = card.Start;
            }
            BuildCards(labels, counters, texts, starts);
            _signature = signature;
        }
        _cardsGeneration = generation;
        // Etiketten mit Datenbank druckt „Alle“ nicht mit (RefreshAllLabels): keine Auswahl der Datensätze
        _records.Sync(AllLabels ? new LabelDocument() : document, generation, Clock);
        SyncJobControls(document);
    }

    /// <summary>
    /// Die Karten der abgefragten Variablen. Bei „Alle Etiketten“ bekommt dieselbe Variable in mehreren Etiketten eine Karte; eine
    /// andere mit demselben Namen (anderer Standardwert, andere Regeln) hat ihre eigene und nennt ihr Etikett. Ein gemerkter Zähler ist
    /// in allen Etiketten derselbe (<see cref="SequenceCounters"/>): Nur das erste kann nach dem Startwert der ganzen Folge fragen.
    /// </summary>
    private void BuildCards(IReadOnlyList<LabelDocument> labels, SequenceCounters? counters, Dictionary<string, string> texts, Dictionary<string, long?> starts)
    {
        _cards.Clear();
        InputPanel.Children.Clear();
        var key = CardKeys();
        for (int index = 0; index < labels.Count; index++)
        {
            var document = labels[index];
            // Abfragereihenfolge, nur abgefragte Variablen, gemerkte Werte als Vorbelegung (B8); bei doppelten Namen die erste
            var remembered = DataJob.PreviewContext(document, DataOptions()).Remembered;
            foreach (var variable in LabelDataEngine.PromptedVariables(document))
            {
                if (variable is CounterVariable && counters?.Begins(index, variable.Name) == false) continue;
                if (_cards.FirstOrDefault(c => Signature(c.Variable) == Signature(variable)) is { } shared)
                {
                    shared.Labels.Add(index);
                    continue;
                }
                string name = variable is PromptVariable or CounterVariable { PromptForStart: true } ? key(variable.Name) : variable.Name;
                InputCard? card = variable switch
                {
                    PromptVariable prompt => InputCard.ForPrompt(prompt, texts.GetValueOrDefault(name) ?? LabelDataEngine.InitialValue(prompt, remembered), RequestRefresh),
                    CounterVariable { PromptForStart: true, Mode: not CounterMode.Numeric } counter => InputCard.ForTextCounter(counter, null, RequestRefresh),
                    CounterVariable { PromptForStart: true } counter => InputCard.ForCounter(counter, null, RequestRefresh, ReportReverted),
                    _ => null,
                };
                if (card is null) continue;
                // Erst die nächste Nummer, dann die Eingabe von vorher: Sie kann der Startwert des Zählers sein und bleibt doch eine Eingabe
                if (card.ShowsNext) card.ShowNext(LabelDataEngine.InitialValue((CounterVariable)variable, remembered, Clock.Now));
                if (variable is CounterVariable && card.TextBox is { } counted && texts.TryGetValue(name, out var typed)) counted.Text = typed;
                if (card.StartBox is { } box && starts.TryGetValue(name, out var start) && start is not null) box.Value = start;
                card.Labels.Add(index);
                if (variable is CounterVariable { RememberLastValue: true } && counters is not null) card.Labels.UnionWith(counters.LabelsWith(variable.Name));
                // B17: Wert von einem seriellen Gerät (Waage, Scanner)
                if (variable is PromptVariable { SerialInput: not null } serial) Devices.SerialInputUi.Attach(card, serial, State);
                _cards.Add(card);
                InputPanel.Children.Add(card.Card);
            }
        }
        if (labels.Count > 1)
            foreach (var card in _cards.Where(c => c.Labels.Count < labels.Count)) card.ShowScope(Scope(labels, card));
        NoInputsText.IsVisible = _cards.Count == 0;
    }

    /// <summary>Was die Karten bestimmt: Art, Name und Einstellungen der abgefragten Variablen, dazu die Namen der gemerkten Zähler.</summary>
    private static string Signature(LabelDocument document) => string.Join("\u001F", document.Variables.Select(Signature));

    private static string Signature(Variable variable) => variable switch
    {
        PromptVariable p => $"P|{p.Name}|{p.Prompt}|{p.Description}|{p.DefaultValue}|{p.Required}|{p.MaxLength}|{p.Allowed}|{p.AskAtPrint}|{p.PromptOrder}|{p.DataType}|{p.InputFormat}|{string.Join("\u001E", p.Choices)}|{p.ChoicesOnly}|{p.Multiline is not null}|{p.Prefix}|{p.Suffix}|{p.Enabled}|{p.ValueFrom}",
        CounterVariable { PromptForStart: true } c => $"C|{c.Name}|{c.Start}|{c.Step}|{c.RepeatEach}|{c.Description}|{c.Mode}|{c.StartText}|{c.RememberLastValue}",
        CounterVariable { RememberLastValue: true } c => $"R|{c.Name}",
        _ => "",
    };

    /// <summary>Die Karten der gemerkten Zähler zeigen ihre nächste Nummer (<see cref="InputCard.ShowNext"/>); gelesen wird vor jeder Prüfung.</summary>
    private void ShowNextNumbers()
    {
        var cards = _cards.Where(c => c.ShowsNext).ToList();
        if (cards.Count == 0) return;
        Exception? problem = null;
        var remembered = ServerCounts ? null : DataJob.Remembered(DataOptions(), out problem);
        foreach (var card in cards)
        {
            // Der Stand ist gerade nicht lesbar: Die gezeigte Nummer bleibt. Der Startwert wäre falsch, und die Änderung der Karte löste eine
            // Prüfung aus, die die Meldung dazu gleich wieder wegnimmt
            if (problem is not null && remembered?.ContainsKey(card.Name) == false) continue;
            // Zählt der Server: seine nächste Nummer, solange sie nicht bekannt ist die der Vorlage – nie der Stand hier
            card.ShowNext(ServerNumber(card) ?? LabelDataEngine.InitialValue((CounterVariable)card.Variable, remembered, _previewTime));
        }
    }

    /// <summary>Die eingegebenen Startwerte gemerkter Zähler eines Auftrags: sie gelten für einen Druck.</summary>
    /// <param name="Generation">Das Etikett (<see cref="AppState.LabelGeneration"/>), auf dessen Karten sie stehen.</param>
    /// <param name="Cards">Name, Wert und erstes Etikett (0-basiert) der Karten.</param>
    private sealed record EnteredStarts(int Generation, IReadOnlyList<(string Name, string Value, int Label)> Cards)
    {
        public IReadOnlyCollection<string> Names => [.. Cards.Select(c => c.Name)];
    }

    private EnteredStarts EnteredNumbers() =>
        new(State.LabelGeneration, [.. _cards.Where(c => c is { ShowsNext: true, IsEntered: true }).Select(c => (c.Name, c.ShownValue, c.Labels.Min()))]);

    /// <summary>
    /// Die Nummern der ersten <paramref name="labels"/> Etiketten sind verbraucht (auch bei unklarem Ausgang, <see cref="DataJob.Settle"/>):
    /// Ihre Karten zeigen die nächste. Eine seither geänderte Eingabe bleibt.
    /// </summary>
    private void NumbersUsed(EnteredStarts entered, int labels)
    {
        if (labels <= 0) return;
        if (State.LabelGeneration == entered.Generation)
            foreach (var card in _cards.Where(c => c.ShowsNext && entered.Cards.Any(e => e.Label < labels && e.Value == c.ShownValue && string.Equals(e.Name, c.Name, StringComparison.OrdinalIgnoreCase)))) card.Release();
        if (_cards.Any(c => c.ShowsNext)) RequestRefresh();
    }

    /// <summary>Die Eingaben (Name → Text); ein geleertes Feld zählt als leere Eingabe. Zu <paramref name="shown"/> siehe <see cref="Starts"/>.</summary>
    private Dictionary<string, string> PromptValues(int? label = null, bool shown = false) =>
        CardsOf(label).Where(c => c.TextBox is not null && Starts(c, label, shown)).ToDictionary(c => c.Name, c => c.TextBox!.Text ?? "", StringComparer.OrdinalIgnoreCase);

    /// <summary>Die abgefragten Startwerte (nur gültige).</summary>
    private Dictionary<string, long> CounterStarts(int? label = null, bool shown = false) =>
        CardsOf(label).Where(c => c.Start is not null && Starts(c, label, shown)).ToDictionary(c => c.Name, c => c.Start!.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Was die Karten zeigen, auch die nächste Nummer eines gemerkten Zählers (Werte speichern, Filter der Datenbanken).</summary>
    private (Dictionary<string, string> Texts, Dictionary<string, long> Starts) ShownValues()
    {
        var cards = CardsOf(null).ToList();
        return (cards.Where(c => c.TextBox is not null).ToDictionary(c => c.Name, c => c.ShownValue, StringComparer.OrdinalIgnoreCase),
            cards.Where(c => c.Start is not null).ToDictionary(c => c.Name, c => c.Start!.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Wie <see cref="ShownValues"/> für die Abfragen der Datenbanken hier: Zählt die Setzerei, stehen statt ihrer Nummern die dieses
    /// Computers darin, sonst bekäme eine Datei zu ihren Nummern fremde Datensätze.
    /// </summary>
    private (Dictionary<string, string> Texts, Dictionary<string, long> Starts) OwnValues()
    {
        var (texts, starts) = ShownValues();
        var cards = CardsOf(null).Where(c => ServerCounts && c is { ShowsNext: true, IsEntered: false }).ToList();
        if (cards.Count == 0) return (texts, starts);
        var remembered = DataJob.Remembered(DataOptions());
        foreach (var card in cards)
        {
            string next = LabelDataEngine.InitialValue((CounterVariable)card.Variable, remembered, _previewTime);
            if (card.TextBox is not null) texts[card.Name] = next;
            else if (long.TryParse(next, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)) starts[card.Name] = number;
        }
        return (texts, starts);
    }

    // ================= Menge, Kopien =================

    /// <summary>
    /// Die Menge (1 … 99 999); null bei leerem oder ungültigem Feld – auch wenn der getippte Text (noch) nicht den Wert
    /// des Felds ergibt (<see cref="NumberInput.Read"/>).
    /// </summary>
    internal int? Quantity => Amount(QuantityBox, ZplWriter.MaxQuantity);

    /// <summary>Kopien je Etikett (1 … 999); null bei leerem oder ungültigem Feld (wie <see cref="Quantity"/>).</summary>
    internal int? Copies => Amount(CopiesBox, ZplWriter.MaxCopies);

    private static int? Amount(NumericUpDown box, int max) => (int?)NumberInput.Read(box, 1, max);

    private void AmountChanged() => RequestRefresh();

    /// <summary>Meldet, dass ein Zahlenfeld ungültigen Text beim Verlassen auf den gültigen Wert zurückgesetzt hat.</summary>
    private void ReportReverted(string field, string typed, string shown) =>
        State.Report(NoticeKind.Warning, Format(PrintStrings.Print_Page_InputReverted, field, typed, shown));

    // ================= Prüfen und Vorschau =================

    /// <summary>Prüfen und Vorschau nach der nächsten Eingabe (mehrere Änderungen auf einmal ergeben eine Prüfung).</summary>
    private void RequestRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPending = false;
            if (_visible) RefreshNow();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Prüft die Eingaben für die Menge, zeigt Fehler an Karten und in der Liste und zeichnet die Vorschau. Die Uhr wird
    /// dabei neu gelesen; derselbe Zeitpunkt gilt für den Auftrag, der gleich danach entsteht (Vorschau = Druck).
    /// </summary>
    internal void RefreshNow()
    {
        if (AllLabels)
        {
            RefreshAllLabels();
            return;
        }
        var document = SourceDocument;
        SyncServerDefaults();
        _previewTime = Clock.Now;
        ShowNextNumbers();
        // B9: Datenbanken bestimmen die Menge (Datensätze × Etiketten je Datensatz); solange sie laden, wird nicht gedruckt
        var (texts, starts) = OwnValues();
        var (databases, pending) = _records.Job(document, texts, starts, new FixedClock(_previewTime));
        _databaseJob = databases;
        bool driven = DrivenHere(databases is { DrivesQuantity: true, Errors.Count: 0 });
        QuantityBox.IsEnabled = !driven;
        if (driven && (int?)QuantityBox.Value != databases!.LabelCount) QuantityBox.Value = databases.LabelCount;
        int? quantity = Quantity, copies = Copies;
        bool amountErrors = ShowAmountErrors();

        // B10: Menge nach Mengenart (Seiten, unbegrenzt) und Zählergrenzen
        int count = ResolveQuantity(document, quantity ?? 1, copies ?? 1, ServerSelected ? null : databases, DataJob.PreviewContext(document, DataOptions()) with { Databases = databases });
        var context = DataJob.PreviewContext(document, DataOptions()) with { Quantity = count, Copies = copies ?? 1, Databases = databases };
        var engine = new LabelDataEngine(document, PromptValues(shown: true), CounterStarts(shown: true), new FixedClock(_previewTime), context);
        IReadOnlyList<DataError> dataErrors = engine.Validate(count);
        if (pending is not null) dataErrors = [.. dataErrors, new DataError(null, null, pending)];

        // B10: bei mehreren Etiketten je Seite blättert die Vorschau durch Seiten
        _previewEngine = engine;
        int? pages = PreviewPages(document);
        PreviewCount = pages ?? Math.Min(count, MaxPreviewLabels);
        _previewIndex = Math.Clamp(_previewIndex, 0, PreviewCount - 1);
        PreviewValues = engine.Resolve(pages is null ? _previewIndex : 0);

        ShowErrors(ErrorsHere([.. dataErrors, .. ShownErrors(document, PreviewValues, dataErrors)]));
        HasErrors |= amountErrors;
        RenderPreview(document);
        UpdateDpiNotice([document]);
        UpdateState();
    }

    /// <summary>Zeigt, ob Menge bzw. Kopien ungültig sind; true = ein Fehler.</summary>
    private bool ShowAmountErrors()
    {
        var errors = new List<string>();
        if (Quantity is null) errors.Add(Format(PrintStrings.Print_Page_QuantityInvalid, ZplWriter.MaxQuantity));
        if (Copies is null) errors.Add(Format(PrintStrings.Print_Page_CopiesInvalid, ZplWriter.MaxCopies));
        AmountError.Text = string.Join("\n", errors);
        AmountError.IsVisible = errors.Count > 0;
        return errors.Count > 0;
    }

    /// <summary>
    /// Fehler der Einrichtung und aller Objekte des gezeigten Etiketts (Barcode-Inhalt, Lage …), außer bei Objekten mit einem
    /// Datenfehler aus <paramref name="dataErrors"/> (der steht schon da).
    /// </summary>
    private IReadOnlyList<DataError> ShownErrors(LabelDocument document, ResolvedLabel values, IReadOnlyList<DataError> dataErrors)
    {
        var objectErrors = _objectCheck.Check(document, values)
            .Where(e => e.ItemId is null || !dataErrors.Any(d => d.ItemId == e.ItemId)).ToList();
        // Spezifikation 0.3 §7 C4: was Brother QL-Raster ablehnen würde (Format, Schwarzes im Rand), steht vor dem Druck da;
        // §7 C14: ebenso für Brother P-touch-Raster (Band, Länge, Schwarzes im Rand)
        return dataErrors.Count == 0 && objectErrors.Count == 0 && PrinterRefusal(document, SelectedPrinter) is null
            ? [.. BrotherQlPreview.Check(document, values, PrinterLanguages.Resolve(document, SelectedPrinter)),
                .. BrotherPtPreview.Check(document, values, PrinterLanguages.Resolve(document, SelectedPrinter))]
            : objectErrors;
    }

    /// <summary>Fehler mit Variable an deren Karte, alle anderen in die Liste; dazu ungültige Startwerte.</summary>
    private void ShowErrors(IReadOnlyList<DataError> errors) => ShowErrors([.. errors.Select(e => ((int?)null, e))]);

    /// <summary>Wie <see cref="ShowErrors(IReadOnlyList{DataError})"/>, bei „Alle Etiketten“ mit dem Etikett, zu dem der Fehler gehört.</summary>
    private void ShowErrors(IReadOnlyList<(int? Label, DataError Error)> errors)
    {
        var byCard = new Dictionary<InputCard, List<string>>();
        foreach (var card in _cards)
        {
            byCard[card] = [];
            if (card.StartBox is not null && card.Start is null) byCard[card].Add(PrintStrings.Print_Page_StartInvalid);
        }
        _generalErrors.Clear();
        foreach (var (label, error) in errors)
        {
            var card = error.VariableName is null ? null : CardsOf(label).FirstOrDefault(c => string.Equals(c.Name, error.VariableName, StringComparison.OrdinalIgnoreCase));
            string message = card is null && label is { } index ? AtLabel(index, error.Message) : error.Message;
            if (card is not null)
            {
                if (!byCard[card].Contains(message)) byCard[card].Add(message);
            }
            else if (!_generalErrors.Contains(message)) _generalErrors.Add(message);
        }
        foreach (var (card, messages) in byCard) card.ShowErrors(messages);
        ErrorList.ItemsSource = _generalErrors.ToArray();
        ErrorCard.IsVisible = _generalErrors.Count > 0;
        HasErrors = _generalErrors.Count > 0 || byCard.Values.Any(m => m.Count > 0);
    }

    private void RenderPreview(LabelDocument document)
    {
        bool pages = PreviewPages(document) is not null;
        PositionText.Text = AllLabels ? Format(JobStrings.Job_All_Position, _previewIndex + 1, PreviewCount, LabelName(_shownLabel))
            : Format(pages ? JobStrings.Job_Page_PagePosition : PrintStrings.Print_Page_PreviewPosition, _previewIndex + 1, PreviewCount);
        int quantity = AllLabels ? (int)Math.Min(int.MaxValue, _previewTotal) : pages ? PreviewCount : EffectiveQuantity;
        PreviewLimitText.IsVisible = quantity > MaxPreviewLabels;
        PreviewLimitText.Text = Format(PrintStrings.Print_Page_PreviewLimit, MaxPreviewLabels, quantity);

        WriteableBitmap? next = null;
        string? problem = null;
        try
        {
            int dpi = document.Setup.Dpi;
            double scale = PreviewBitmap.ScaleFor(LabelLayout.Dots(document.Setup.WidthMm, dpi), LabelLayout.Dots(document.Setup.HeightMm, dpi), MaxPreviewSide);
            // B10: Seite mit mehreren Etiketten, Rückseite, Kopf, Fuß, Beleg (PrintPage.Job.cs); sonst das Etikett
            var jobPreview = _previewEngine is { } jobEngine ? RenderJobPreview(document, PreviewValues ?? ResolvedLabel.Empty, jobEngine, MaxPreviewSide) : null;
            using var rendered = jobPreview ?? LabelRenderer.Render(document, PreviewValues ?? ResolvedLabel.Empty, PreviewOptions(document, SelectedPrinter, scale));
            // Spezifikation 0.3 §7 C4: bei Brother QL-Raster ist der nicht druckbare Rand des Mediums grau
            if (jobPreview is null) BrotherQlPreview.MarkMargin(rendered, document, PrinterLanguages.Resolve(document, SelectedPrinter), scale);
            // §7 C14: ebenso der nicht druckbare Rand des P-touch-Bandes
            if (jobPreview is null) BrotherPtPreview.MarkMargin(rendered, document, PrinterLanguages.Resolve(document, SelectedPrinter), scale);
            next = PreviewBitmap.ToAvalonia(rendered);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InsufficientMemoryException)
        {
            // Übersetzt: Renderer (Bilddaten, Speicher) bzw. PreviewBitmap (Umwandlung)
            problem = ex.Message;
        }
        catch (ArgumentException ex)
        {
            // Der Text von .NET ist nicht übersetzt (der Maßstab begrenzt die Größe schon): nur in den Trace
            Trace.TraceError($"Plakette: Vorschau nicht gezeichnet: {ex}");
            problem = Format(PrintStrings.Print_Service_Unexpected, ex.GetType().Name);
        }
        catch (OutOfMemoryException)
        {
            problem = PrintStrings.Print_Service_OutOfMemory;
        }
        var old = _previewBitmap;
        _previewBitmap = next;
        PreviewImage.Source = next;
        old?.Dispose();
        PreviewMessage.IsVisible = problem is not null;
        PreviewMessage.Text = problem is null ? "" : Format(PrintStrings.Print_Page_PreviewFailed, problem);
    }

    /// <summary>
    /// Spezifikation 0.3 §4.6: Optionen der Vorschau für Ziel Druck – mit dem Punktraster der Sprache, in der gedruckt wird
    /// (cab JScript und Brother QL: dpi / 25,4), damit Vorschau und Erzeuger dasselbe Raster haben; sonst wie in 0.2.
    /// </summary>
    internal static RenderOptions PreviewOptions(LabelDocument document, PrinterDefinition? printer, double scale) => new()
    {
        Scale = scale,
        ShowErrors = true,
        DotsPerMm = PrinterLanguageCatalog.Find(PrinterLanguages.Resolve(document, printer))?.DotsPerMm,
    };

    /// <summary>
    /// Hinweise vor dem Druck: zuerst, warum der gewählte Drucker nicht druckt (Spezifikation 0.3 §5.3: unbekannte bzw. noch
    /// nicht gedruckte Sprache; Sprachen von Etikett und Drucker passen nicht – der Druck ist dann gesperrt), dann Drucker mit
    /// anderem dpi als das Etikett, eingelegtes Material und Druckbreite (<see cref="MediaFit"/>, bei einer Gruppe die ihrer
    /// Mitglieder) und – §4.4 – die Profilwarnungen des gewählten Druckers (Einstellungen, die er nicht auswertet; ungeprüfte
    /// Befehle). Die übrigen Hinweise sperren den Druck nicht.
    /// </summary>
    /// <param name="labels">Das Etikett bzw. bei „Alle Etiketten“ jedes der Datei; derselbe Hinweis steht nur einmal da.</param>
    private void UpdateDpiNotice(IReadOnlyList<LabelDocument> labels)
    {
        var printer = SelectedPrinter;
        var lines = new List<string>();
        if (AllLabels && printer is not null && LabelSequence.Refusal(labels, printer, State.Settings.Printers) is { } together) lines.Add(together);
        foreach (var document in labels)
        {
            if (PrinterRefusal(document, printer) is { } refusal) lines.Add(refusal);
            // Spezifikation 0.3 §7 C14: Brother P-touch druckt immer mit 180 dpi – ein Unterschied der Auflösungen zählt dort nicht
            if (printer is not null && printer.Dpi != document.Setup.Dpi && !BrotherPtLanguage.IgnoresLabelDpi(PrinterLanguages.Resolve(document, printer)))
                lines.Add(Format(PrintStrings.Print_Page_DpiMismatch, document.Setup.Dpi, printer.Dpi));
            if (printer is { Kind: PrinterKind.Group })
                lines.AddRange(State.Settings.Printers.Where(p => printer.Members.Contains(p.Id, StringComparer.OrdinalIgnoreCase))
                    .SelectMany(p => MediaFit.Check(document, p)).Select(w => w.Message));
            lines.AddRange(ProfileNotices(document, printer));
        }
        lines = [.. lines.Distinct(StringComparer.Ordinal)];
        if (AllLabels && lines.Count > MaxNotices) lines = [.. lines.Take(MaxNotices), Format(JobStrings.Job_All_MoreNotes, lines.Count - MaxNotices)];
        DpiNotice.IsVisible = lines.Count > 0;
        DpiText.Text = string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Spezifikation 0.3 §5.3, §4.2: Warum <paramref name="printer"/> dieses Etikett nicht druckt (unbekannte bzw. noch nicht
    /// gedruckte Sprache, Sprachen passen nicht); null = er druckt bzw. kein Drucker. Solange das gilt, ist „Drucken“ gesperrt
    /// und „Druck in Datei“ schreibt die Sprache des Etiketts (wie ohne Drucker).
    /// </summary>
    internal static string? PrinterRefusal(LabelDocument document, PrinterDefinition? printer) =>
        printer is null ? null : PrinterLanguages.SendRefusal(printer) ?? PrinterLanguages.Conflict(document, printer);

    /// <summary>Spezifikation 0.3 §4.4: die Profilwarnungen der Druckprüfung für <paramref name="printer"/> (leer ohne Drucker).</summary>
    internal static IReadOnlyList<string> ProfileNotices(LabelDocument document, PrinterDefinition? printer) =>
        printer is null ? [] : [.. PrinterLanguages.ExpectedWarnings(document, printer).Distinct().Select(w => w.Message)];

    /// <summary>Knöpfe, Zusammenfassung und Sperren während des Druckens.</summary>
    private void UpdateState()
    {
        bool busy = IsBusy;
        // Spezifikation 0.3 §5.3: ein Drucker, der nie druckt (Sprache unbekannt bzw. noch nicht gedruckt), sperrt „Drucken“
        UpdateServerCard();
        var labels = JobLabels;
        // „Alle Etiketten“ in eine Datei: nur in einer Sprache, die sich aneinanderhängen lässt (PDF hat „Als PDF speichern …“)
        string? fileRefusal = AllLabels ? AllFileRefusal(labels) : null;
        PrintButton.IsEnabled = !busy && !HasErrors && (ServerSelected ? _serverBlock is null
            : PrintsToFile ? fileRefusal is null : SelectedPrinter is { } printer && labels.All(l => PrinterRefusal(l, printer) is null)
                && (!AllLabels || LabelSequence.Refusal(labels, printer, State.Settings.Printers) is null));
        JobHost.IsEnabled = !busy;
        // Über die Setzerei bestimmt der Server die Datensätze: Ein Druck in Datei hätte hier nicht die richtige Menge
        bool canSave = !busy && !HasErrors && !(ServerSelected && _databaseJob is { DrivesQuantity: true });
        SaveZplButton.IsEnabled = canSave && fileRefusal is null;
        ToolTip.SetTip(SaveZplButton, fileRefusal);
        ToolTip.SetShowOnDisabled(SaveZplButton, true);
        SavePdfButton.IsEnabled = canSave;
        UpdateFileControls();
        UpdateStatusButton();
        LoadValuesButton.IsEnabled = SaveValuesButton.IsEnabled = !busy;
        CancelButton.IsVisible = busy;
        BusyBar.IsVisible = busy;
        OptionsCard.IsEnabled = !busy;
        InputPanel.IsEnabled = !busy;
        SetUpPrinterButton.IsEnabled = !busy;
        PreviousButton.IsEnabled = _previewIndex > 0;
        NextButton.IsEnabled = _previewIndex < PreviewCount - 1;
        if (!busy)
            SummaryText.Text = Quantity is { } quantity && Copies is { } copies
                ? AllLabels ? Format(JobStrings.Job_All_Summary, (long)labels.Count * quantity * copies, labels.Count, quantity, copies)
                : Format(PrintStrings.Print_Page_Summary, (long)EffectiveQuantity * copies * Math.Max(1, (int)(_setsBox.Value ?? 1)), EffectiveQuantity, copies)
                : "";
    }

    private void OnClockTick(object? sender, EventArgs e) => RefreshIfTimeChanged();

    /// <summary>
    /// Zeichnet die Vorschau neu, wenn ein Datum/Uhrzeit-Wert des gezeigten Etiketts inzwischen anders lautet (neue
    /// Minute, neuer Tag): Die Vorschau zeigt nie einen veralteten Zeitpunkt, auch wenn die Seite lange offen bleibt.
    /// </summary>
    internal void RefreshIfTimeChanged()
    {
        if (!_visible || IsBusy || PreviewValues is not { } shown) return;
        var document = SourceDocument;
        if (!(document.Variables?.Any(v => v is DateTimeVariable) ?? false)) return;
        int? label = AllLabels ? _shownLabel : null;
        var now = new LabelDataEngine(document, PromptValues(label, shown: true), CounterStarts(label, shown: true), Clock,
            label is not null && _shownContext is { } context ? context : DataJob.PreviewContext(document, DataOptions()) with { Databases = _databaseJob }).Resolve(LabelPreviewIndex);
        bool same = now.Values.Count == shown.Values.Count
            && now.Values.All(p => shown.Values.TryGetValue(p.Key, out var old) && string.Equals(old, p.Value, StringComparison.Ordinal));
        if (!same) RefreshNow();
    }

    private void Previous_Click(object? sender, RoutedEventArgs e) => ShowLabel(_previewIndex - 1);

    private void Next_Click(object? sender, RoutedEventArgs e) => ShowLabel(_previewIndex + 1);

    /// <summary>Blättert zu Etikett <paramref name="index"/> (0-basiert, wird begrenzt).</summary>
    internal void ShowLabel(int index)
    {
        _previewIndex = Math.Clamp(index, 0, Math.Max(0, PreviewCount - 1));
        RefreshNow();
    }

    // ================= Drucken =================

    // B10: „In Datei drucken“ fragt nach der Datei (FO-007), sonst an den Drucker
    private void Print_Click(object? sender, RoutedEventArgs e) => Ui.Run(State, PrintsToFile && !ServerSelected ? SaveZplAsync : PrintAsync, PrintStrings.Print_Page_Print);

    private void SaveZpl_Click(object? sender, RoutedEventArgs e) => Ui.Run(State, SaveZplAsync, PrintStrings.Print_Page_SaveZplTitle);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _busy?.Cancel();

    /// <summary>Bricht den laufenden Druck bzw. das laufende Speichern ab und wartet, bis er beendet ist (Schließen des Fensters).</summary>
    internal async Task StopWorkAsync()
    {
        _busy?.Cancel();
        try { await Running; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Der Lauf meldet seine Fehler selbst; hier zählt nur, dass er zu Ende ist
            Trace.TraceWarning($"Plakette: Auftrag endete beim Schließen mit einem Fehler: {ex.Message}");
        }
    }

    /// <summary>Druckt auf dem gewählten Drucker; Erfolg und Fehler kommen als Meldung (mit Anzahl).</summary>
    internal Task PrintAsync()
    {
        if (ServerSelected) return PrintOnServerAsync();
        if (IsBusy) return Running;
        return Running = AllLabels ? PrintAllCoreAsync() : PrintCoreAsync();
    }

    private async Task PrintCoreAsync()
    {
        if (SelectedPrinter is not { } printer)
        {
            State.Report(NoticeKind.Warning, PrintStrings.Print_Page_NoPrinterTitle);
            return;
        }
        // B17: serielle Geräte mit „beim Druck lesen“ zuerst lesen; scheitert eines, wird nicht gedruckt
        if (!await Devices.SerialInputUi.ReadAtPrintAsync(_cards, State)) return;
        // B11: Etikett-Prüfung vor dem Druck mit „Beheben“ (Catalog/PrintCheck.cs)
        RefreshNow();
        if (!HasErrors && !await Catalog.PrintCheck.AllowAsync(this, State, [CheckTarget(SourceDocument, _labelIndex, PromptValues())], new FixedClock(_previewTime))) return;
        if (Prepare() is not { } prepared) return;
        // B18: abgeschaltete Druckwege und Rückfrage vor großen Aufträgen (Einstellungen › Rückfragen)
        if (!await Options.PrintChecks.AllowAsync(this, State, printer, [prepared.Job]))
        {
            prepared.Data.Abort();
            return;
        }
        // B10/SEC-006: eigene Befehle fremder Dateien, dauerhafte RFID-Sperren, dauerhaftes Speichern im Drucker – über den
        // gemeinsamen Druckweg; der Nachweis geht mit dem Auftrag an den Druckdienst (der sonst selbst ablehnt)
        if (await ConfirmJobAsync(prepared.Job) is not { } approvedJob)
        {
            prepared.Data.Abort();
            return;
        }
        prepared = prepared with { Job = approvedJob };
        using var busy = StartBusy(PrintStrings.Print_Page_Printing);
        try
        {
            var result = await CreatePrintService(prepared.Clock).PrintAsync(prepared.Job, printer, busy.Token);
            Finish(prepared, result.SendState);
            if (!result.Success && IsObjectFailure(result.Message)) await ShowJobErrorsAsync(prepared, busy.Token);
            // Spezifikation 0.3 §4.4: Profilwarnungen blockieren nicht, werden aber gezeigt
            State.Report(!result.Success ? NoticeKind.Error : result.Warnings.Count > 0 ? NoticeKind.Warning : NoticeKind.Success,
                string.Join(Environment.NewLine, [result.Message, .. result.Warnings.Select(w => w.Message)]));
        }
        catch (OperationCanceledException ex) when (busy.Token.IsCancellationRequested)
        {
            Finish(prepared, SendStates.Of(ex));
            State.Report(NoticeKind.Warning, PrintStrings.Print_Page_PrintCancelled);
        }
        finally
        {
            // Unerwartete Ausnahme: nichts gedruckt, die Reservierung zurückgeben (nach Finish ohne Wirkung)
            prepared.Data.Abort();
            EndBusy();
        }
    }

    /// <summary>
    /// Ist der Druck beim Erzeugen an einem Objekt gescheitert (Text von <see cref="PrintStrings.Print_Service_NotPrinted"/>),
    /// nicht am Senden und nicht an der Größe des ganzen Auftrags (<see cref="PrintStrings.Print_Zpl_JobTooLarge"/>)?
    /// Nur dann lohnt es, den Auftrag noch einmal zu erzeugen, um die Fehler zu zeigen: Er scheitert schnell am selben
    /// Etikett. Die Größengrenze dagegen erreicht man erst am Ende eines riesigen Auftrags; ihre Meldung genügt.
    /// </summary>
    internal static bool IsObjectFailure(string message)
    {
        if (!message.StartsWith(Prefix(PrintStrings.Print_Service_NotPrinted), StringComparison.Ordinal)) return false;
        string tooLarge = Prefix(PrintStrings.Print_Zpl_JobTooLarge);
        return tooLarge.Length == 0 || !message.Contains(tooLarge, StringComparison.Ordinal);
    }

    /// <summary>Der feste Anfang eines Meldungsmusters (Text vor dem ersten Platzhalter).</summary>
    private static string Prefix(string pattern)
    {
        int at = pattern.IndexOf('{', StringComparison.Ordinal);
        return at < 0 ? pattern : pattern[..at];
    }

    /// <summary>
    /// Der Druckdienst meldet einen Datenfehler nur als Text. Wie beim Speichern sollen die Fehler (etwa eines anderen
    /// Etiketts als dem gezeigten) in der Liste stehen und den Druck sperren: Der Auftrag wird dazu mit derselben Engine
    /// (derselbe Zeitpunkt) noch einmal erzeugt – nur in diesem Fehlerfall; er scheitert am selben Etikett.
    /// </summary>
    private async Task ShowJobErrorsAsync(Prepared prepared, CancellationToken token)
    {
        try
        {
            // Spezifikation 0.3 §4.2: in der Sprache und mit dem Profil, mit denen auch gedruckt wurde
            var language = FileLanguage;
            var profile = FileProfile;
            await Task.Run(() => PrinterLanguages.ConvertJobBytes(prepared.Job, prepared.Engine, ZplWriter.MaxJobBytes, token, language, profile), token);
        }
        catch (ZplException ex)
        {
            ShowJobErrors(prepared, ex.Errors);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InsufficientMemoryException or OutOfMemoryException)
        {
            // Die Meldung des Druckdienstes genügt
        }
    }

    /// <summary>
    /// Spezifikation 0.3 §4.2: Knopf, Hinweis ohne Drucker und „Anhängen“ von „Druck in Datei“ nach der Sprache der Datei – nie
    /// „als ZPL“, wenn EPL2 oder PDF geschrieben wird. Ein PDF (Raster) lässt sich nicht an ein anderes anhängen: Das
    /// Kästchen ist dann gesperrt, die Datei wird ersetzt.
    /// </summary>
    private void UpdateFileControls()
    {
        var language = FileLanguage;
        _appendBox.IsEnabled = PrintsToFile && PrinterLanguages.IsRaw(language);
        string save = SaveButtonText(language);
        SaveZplText.Text = save;
        Avalonia.Automation.AutomationProperties.SetName(SaveZplButton, save);
        NoPrinterText.Text = LanguageText(language, PrintStrings.Print_Page_NoPrinterText, DeviceStrings.Device_File_NoPrinterText);
    }

    /// <summary>Text des Knopfs „Als ZPL speichern …“ in der Sprache der Datei (ZPL wie bisher, sonst „Druckdaten speichern (EPL2) …“).</summary>
    internal static string SaveButtonText(PrinterLanguage language) => LanguageText(language, PrintStrings.Print_Page_SaveZpl, DeviceStrings.Device_File_SaveButton);

    /// <summary>
    /// Ein Text von „Druck in Datei“: bei ZPL der bisherige (<paramref name="zpl"/>), sonst <paramref name="pattern"/> mit dem
    /// Namen der geschriebenen Daten (<see cref="PrinterLanguages.DataName"/>).
    /// </summary>
    private static string LanguageText(PrinterLanguage language, string zpl, string pattern) =>
        language == PrinterLanguage.Zpl ? zpl : string.Format(CultureInfo.CurrentCulture, pattern, PrinterLanguages.DataName(language));

    /// <summary>Wird der Auftrag an die Datei angehängt? Nur bei Rohdaten – ein PDF (Raster) ersetzt die Datei immer.</summary>
    internal static bool AppendsToFile(JobSettings? settings, PrinterLanguage language) => settings?.AppendToFile == true && PrinterLanguages.IsRaw(language);

    /// <summary>„Als ZPL speichern …“: Dateidialog, dann <see cref="SaveZplToAsync"/>.</summary>
    private async Task SaveZplAsync()
    {
        if (IsBusy) return;
        RefreshNow();
        if (HasErrors)
        {
            State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
            return;
        }
        if (State.Storage?.Invoke() is not { CanSave: true } storage)
        {
            State.Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
            return;
        }
        var language = FileLanguage;
        IStorageFile? file;
        try
        {
            file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = SaveTitle(language),
                SuggestedFileName = State.DocumentPath is null ? Strings.App_Document_Untitled : Path.GetFileNameWithoutExtension(State.DocumentPath),
                // Spezifikation 0.3 §4.2: Endung, Dateityp und Muster der Sprache aus dem Katalog
                DefaultExtension = PrintToFile.DefaultExtension(language),
                ShowOverwritePrompt = !(_appendBox.IsChecked == true && PrintsToFile && PrinterLanguages.IsRaw(language)),
                FileTypeChoices = [FileType(language)],
                SuggestedStartLocation = await StartFolderAsync(storage),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            State.Report(NoticeKind.Error, string.Format(CultureInfo.CurrentCulture, Strings.App_Document_DialogFailed, ex.Message));
            return;
        }
        if (file is null) return;
        if (file.TryGetLocalPath() is not { } path)
        {
            State.Report(NoticeKind.Warning, Strings.App_Document_NoLocalPath);
            return;
        }
        await SaveZplToAsync(path);
    }

    /// <summary>
    /// Spezifikation 0.3 §4.2: Sprache von „Druck in Datei“ – die aufgelöste Sprache von Etikett und gewähltem Drucker (ohne
    /// Drucker bzw. mit einem, der dieses Etikett nicht druckt, die des Etiketts, <see cref="FilePrinter"/>); Raster schreibt PDF.
    /// </summary>
    internal PrinterLanguage FileLanguage => PrinterLanguages.Resolve(SourceDocument, FilePrinter);

    /// <summary>
    /// Der Drucker, für den „Druck in Datei“ schreibt: der gewählte – außer er druckt dieses Etikett nicht
    /// (<see cref="PrinterRefusal"/>); dann wie ohne Drucker die Sprache des Etiketts.
    /// </summary>
    internal PrinterDefinition? FilePrinter => FilePrinterFor(SourceDocument);

    private PrinterDefinition? FilePrinterFor(LabelDocument document) => SelectedPrinter is { } printer && PrinterRefusal(document, printer) is null ? printer : null;

    /// <summary>
    /// Spezifikation 0.3 §4.2, §4.4: Profil von „Druck in Datei“ – das des gewählten Druckers (dieselben Bytes wie beim Druck auf
    /// ihn, dieselben Profilwarnungen); ohne Drucker keines (Ausgabe wie 0.2).
    /// </summary>
    internal Core.Devices.Profiles.PrinterProfile? FileProfile => FilePrinter is { } printer ? Core.Devices.Profiles.PrinterProfiles.For(printer) : null;

    /// <summary>Titel des Speichern-Dialogs: wie bisher bei ZPL, sonst mit dem Namen der Sprache.</summary>
    internal static string SaveTitle(PrinterLanguage language) =>
        LanguageText(language, PrintStrings.Print_Page_SaveZplTitle, DeviceStrings.Device_File_SaveTitle);

    /// <summary>Dateityp des Speichern-Dialogs (Name, Muster, MIME-Typ) aus dem Katalog der Sprachen.</summary>
    internal static FilePickerFileType FileType(PrinterLanguage language) =>
        new(PrinterLanguages.FileTypeName(language)) { Patterns = [PrintToFile.Pattern(language)], MimeTypes = [PrintToFile.MimeType(language)] };

    /// <summary>Schreibt den ganzen Auftrag in seiner Sprache nach <paramref name="path"/> (atomar); bei einem Fehler wird nichts geschrieben.</summary>
    internal Task SaveZplToAsync(string path)
    {
        if (IsBusy) return Running;
        return Running = AllLabels ? SaveAllCoreAsync(path) : SaveZplCoreAsync(path);
    }

    private async Task SaveZplCoreAsync(string path)
    {
        if (Prepare() is not { } prepared) return;
        string? counts = FileCountsNote;
        // Spezifikation 0.3 §4.2: Druck in Datei in der aufgelösten Sprache (EPL2 als EPL2, Raster als PDF), nicht immer ZPL
        var language = FileLanguage;
        using var busy = StartBusy(LanguageText(language, PrintStrings.Print_Page_Saving, DeviceStrings.Device_File_Saving));
        var token = busy.Token;
        try
        {
            var job = prepared.Job;
            var engine = prepared.Engine;
            var profile = FileProfile;
            var warnings = new List<Core.Devices.Profiles.PrintWarning>();
            if (PrinterLanguages.Conflict(job.Document, FilePrinter) is { } conflict) throw ZplException.General(conflict);
            var bytes = await Task.Run(() => PrinterLanguages.ConvertJobBytes(job, engine, ZplWriter.MaxJobBytes, token, language, profile, warnings), token);
            // B10: Druck in Datei mit „anhängen“ (DR-113/114); ein PDF (Raster) hinter einem anderen wäre eine kaputte Datei –
            // es ersetzt sie wie beim Datei-Drucker in der Sprache Raster
            bool append = AppendsToFile(job.Settings, language);
            if (append) await FileTransport.AppendAsync(path, bytes, token);
            else await FileTransport.WriteAsync(path, bytes, token);
            Finish(prepared, SendState.Sent);
            // Spezifikation 0.3 §4.4: Profilwarnungen wie nach dem Druck – sie blockieren nicht, werden aber gezeigt
            var lines = new List<string> { PrinterLanguages.SavedMessage((long)job.Quantity * job.Copies, path, language) };
            if (!append && job.Settings?.AppendToFile == true) lines.Add(DeviceStrings.Device_File_PdfReplaced);
            if (counts is not null) lines.Add(counts);
            lines.AddRange(warnings.Distinct().Select(w => w.Message));
            State.Report(warnings.Count > 0 ? NoticeKind.Warning : NoticeKind.Success, string.Join(Environment.NewLine, lines));
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested)
        {
            Finish(prepared, SendStates.Of(ex));
            State.Report(NoticeKind.Warning, LanguageText(language, PrintStrings.Print_Page_SaveCancelled, DeviceStrings.Device_File_SaveCancelled));
        }
        catch (ZplException ex)
        {
            // Fehler eines anderen Etiketts als dem gezeigten (z. B. ein Zählerwert, der nicht in den Barcode passt)
            ShowJobErrors(prepared, ex.Errors);
            State.Report(NoticeKind.Error, Format(PrintStrings.Print_Page_NotSaved, ex.Message));
        }
        catch (IOException ex)
        {
            Finish(prepared, SendStates.Of(ex));
            State.Report(NoticeKind.Error, ex.Message);
        }
        catch (InsufficientMemoryException ex)
        {
            State.Report(NoticeKind.Error, ex.Message);
        }
        catch (OutOfMemoryException)
        {
            State.Report(NoticeKind.Error, PrintStrings.Print_Service_OutOfMemory);
        }
        finally
        {
            prepared.Data.Abort();
            EndBusy();
        }
    }

    /// <summary>
    /// Nach dem Druck: gemerkte Werte schreiben bzw. reservierte globale Zähler zurückgeben, wenn sicher nichts gesendet ist
    /// (<see cref="DataJob.Settle"/>).
    /// </summary>
    private void Finish(Prepared prepared, SendState state)
    {
        try
        {
            prepared.Data.Settle(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Plakette: gemerkte Werte nicht geschrieben: {ex.Message}");
        }
        NumbersUsed(prepared.Entered, state == SendState.NotSent ? 0 : int.MaxValue);
    }

    /// <summary>Ein vorbereiteter Auftrag; <paramref name="Source"/> und <paramref name="Content"/> nennen das Etikett, aus dem er stammt.</summary>
    private sealed record Prepared(PrintJob Job, LabelDataEngine Engine, IClock Clock, LabelDocument Source, byte[] Content, DataJob Data, EnteredStarts Entered);

    /// <summary>Umgebung der Daten (Etikettdatei, globale Variablen, Drucker) für Vorschau und Druck.</summary>
    private DataJobOptions DataOptions() => new()
    {
        LabelFilePath = State.DocumentPath,
        Unsaved = State.ActiveTab.Counters,
        GlobalVariablesPath = State.Settings.GlobalVariablesPath,
        PrinterName = SelectedPrinter?.Name ?? SelectedServerPrinter?.Name ?? "",
        DefaultPrinterName = State.Settings.Printers.FirstOrDefault(p => p.Id == State.Settings.DefaultPrinterId)?.Name ?? State.Settings.Printers.FirstOrDefault()?.Name ?? "",
    };

    /// <summary>Prüfsumme des gespeicherten Etiketts (erkennt Änderungen am selben Dokumentobjekt).</summary>
    private static byte[] ContentHash(string json) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json));

    /// <summary>
    /// Zeigt die Fehler eines gescheiterten Auftrags in der Liste – aber nur, wenn noch dasselbe Etikett im selben Stand
    /// offen ist. Wurde während des Laufs ein anderes Etikett geöffnet (Neu, Öffnen, Rückgängig) oder das Etikett
    /// geändert, gehören die Fehler nicht mehr dazu: dann gilt die Prüfung des jetzigen Etiketts.
    /// </summary>
    private void ShowJobErrors(Prepared prepared, IReadOnlyList<DataError> errors)
    {
        // Das Etikett einer Datei mit mehreren ist jedes Mal ein eigenes Dokumentobjekt: Es zählt sein Inhalt
        bool current = (_labelIndex > 0 || ReferenceEquals(State.Document, prepared.Source)) && SameContent(SourceDocument, prepared.Content);
        if (current) ShowErrors(errors);
        else RefreshNow();
        UpdateState();
    }

    private static bool SameContent(LabelDocument document, byte[] content)
    {
        try { return ContentHash(LabelFile.Serialize(document)).AsSpan().SequenceEqual(content); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException) { return false; }
    }

    /// <summary>
    /// Prüft alles und legt den Auftrag an: Kopie des Etiketts (der Designer darf weiterarbeiten), ein Zeitpunkt für den
    /// ganzen Auftrag, Prüfung für genau diese Menge. Null bei Fehlern (sie stehen an Karten und Liste, dazu eine Meldung).
    /// </summary>
    private Prepared? Prepare()
    {
        RefreshNow();
        if (HasErrors || Quantity is null || Copies is not { } copies)
        {
            State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
            return null;
        }
        // B10: Menge nach Mengenart; Testdruck und Store ein Etikett
        var settings = CurrentJobSettings(_storing);
        int quantity = _testPrint || _storing ? 1 : EffectiveQuantity;
        if (_testPrint || _storing) copies = 1;
        var source = SourceDocument;
        LabelDocument snapshot;
        byte[] content;
        try
        {
            string json = LabelFile.Serialize(source);
            content = ContentHash(json);
            // Kopie ohne Normalize: genau das Etikett, das der Designer zeigt; B10: Einstellungen nur für diesen Auftrag
            snapshot = JobPreparation.ApplyOverrides(JobPreparation.Snapshot(source, json), settings.Overrides);
        }
        catch (Exception ex) when (ex is LabelFileException or JsonException or NotSupportedException or ArgumentException)
        {
            Trace.TraceError($"Plakette: Etikett für den Druck nicht kopierbar: {ex}");
            State.Report(NoticeKind.Error, Format(PrintStrings.Print_Service_Unexpected, ex.GetType().Name));
            return null;
        }
        // Derselbe Zeitpunkt wie in der eben geprüften Vorschau
        var clock = new FixedClock(_previewTime);
        // B10: der Testdruck nimmt die Anfangswerte
        var prompts = _testPrint ? InitialPrompts(snapshot) : PromptValues();
        var starts = _testPrint ? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) : CounterStarts();
        // Der Testdruck nimmt die eingegebenen Startwerte nicht: Sie bleiben stehen
        var entered = _testPrint ? new EnteredStarts(State.LabelGeneration, []) : EnteredNumbers();
        var databases = _databaseJob;
        // Globale Zähler werden hier reserviert (keine doppelte Nummer), gemerkte Werte nach dem Druck geschrieben
        DataJob dataJob;
        try
        {
            dataJob = DataJob.Prepare(snapshot, quantity, copies, prompts, starts, clock, DataOptions() with
            {
                Databases = databases,
                StartOnce = entered.Names,
                Options = _testPrint ? DataEngineOptions.Default with { SkipRequiredCheck = true } : DataEngineOptions.Default,
            }, reserve: true);
        }
        catch (GlobalVariableException ex)
        {
            State.Report(NoticeKind.Error, ex.Message);
            return null;
        }
        var engine = dataJob.Engine;
        var errors = engine.Validate(quantity);
        if (errors.Count > 0)
        {
            dataJob.Abort();
            ShowErrors(errors);
            UpdateState();
            State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
            return null;
        }
        return new Prepared(new PrintJob(snapshot, quantity, copies, prompts, starts) { Data = dataJob.Context, Databases = databases, Settings = settings, Source = FileOfLabel() },
            engine, clock, source, content, dataJob, entered);
    }

    /// <summary>B10: die Anfangswerte der Eingaben (Testdruck).</summary>
    private static Dictionary<string, string> InitialPrompts(LabelDocument document) =>
        LabelDataEngine.PromptedVariables(document).OfType<PromptVariable>().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => LabelDataEngine.InitialValue(g.First(), null), StringComparer.OrdinalIgnoreCase);

    /// <summary>B10: die Daten-Engine der letzten Prüfung (Vorschau der Seiten).</summary>
    private LabelDataEngine? _previewEngine;

    private CancellationTokenSource StartBusy(string text)
    {
        _busy = new CancellationTokenSource();
        // Schließen des Fensters während des Auftrags: erst fragen und sauber abbrechen (MainWindow)
        _work = State.BeginWork(StopWorkAsync);
        UpdateState();
        SummaryText.Text = text;
        return _busy;
    }

    private void EndBusy()
    {
        _work?.Dispose();
        _work = null;
        _busy = null;
        UpdateState();
    }

    /// <summary>Der Standardordner als Startort des Dialogs, wenn es ihn gibt.</summary>
    private async Task<IStorageFolder?> StartFolderAsync(IStorageProvider storage)
    {
        var folder = State.Settings.LastFolder;
        if (folder.Length == 0 || !Directory.Exists(folder)) return null;
        try { return await storage.TryGetFolderFromPathAsync(folder); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);
}
