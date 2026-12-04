// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Plakette.Core.Catalog;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Designer;

namespace Plakette.UI.Catalog;

/// <summary>Reiter „Papier“: Seitengröße (Rolle/Blatt, Format, Maße) und Ausrichtung mit Vorschau (UI-799 … UI-807).</summary>
internal sealed class PaperPage(LabelProperties model) : PropertyPage(model)
{
    private readonly PageSizePage _size = new(model, wizard: false);
    private readonly OrientationPage _orientation = new(model);

    public override string Key => "paper";
    public override string Title => CatalogStrings.Catalog_Page_Paper;

    /// <summary>Die Seitengröße (Tests).</summary>
    public PageSizePage Size => _size;

    /// <summary>Die Ausrichtung (Tests).</summary>
    public OrientationPage Orientation => _orientation;

    protected override Control Build()
    {
        var stack = Stack();
        stack.Children.Add(_size.View);
        stack.Children.Add(CatalogUi.Section(CatalogStrings.Catalog_Page_Layout));
        stack.Children.Add(_orientation.View);
        return stack;
    }

    public override void Refresh()
    {
        _size.Refresh();
        _orientation.Refresh();
    }

    public override string? Commit() => _size.Commit() ?? _orientation.Commit();
}

/// <summary>Rahmen mit Seitenliste links, Überschrift, Inhalt und Knöpfen unten (Assistent und Eigenschaften).</summary>
internal sealed class PagedFrame
{
    private readonly ListBox _list = new() { Width = 200, Margin = new Thickness(0, 0, 16, 0) };
    private readonly ContentControl _content = new();
    private readonly TextBlock _title = CatalogUi.Text("", "subtitle");
    private readonly (Grid Box, TextBlock Text) _error = Databases.DatabaseUi.ErrorLine();
    private readonly IReadOnlyList<PropertyPage> _pages;
    private bool _syncing;

    /// <summary>Mit den Seiten und den Knöpfen unten.</summary>
    public PagedFrame(IReadOnlyList<PropertyPage> pages, IEnumerable<Button> buttons, Func<int, bool> canSelect)
    {
        _pages = pages;
        _list.Classes.Add("choice");
        AutomationProperties.SetName(_list, CatalogStrings.Catalog_Pages);
        foreach (var page in pages) _list.Items.Add(new ListBoxItem { Content = page.Title, Tag = page });
        _list.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            int index = _list.SelectedIndex;
            if (index < 0) return;
            if (canSelect(index)) Show(index);
            else Sync();
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in buttons) row.Children.Add(button);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(row, Dock.Right);
        footer.Children.Add(row);
        _error.Box.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_error.Box);
        var scroller = new ScrollViewer { Content = _content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) };
        var right = new DockPanel();
        DockPanel.SetDock(_title, Dock.Top);
        _title.Margin = new Thickness(0, 0, 0, 12);
        right.Children.Add(_title);
        right.Children.Add(scroller);
        var body = new DockPanel();
        DockPanel.SetDock(_list, Dock.Left);
        body.Children.Add(_list);
        body.Children.Add(right);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        View = root;
    }

    /// <summary>Der Inhalt des Fensters.</summary>
    public Control View { get; }

    /// <summary>Stelle der gezeigten Seite.</summary>
    public int Index { get; private set; } = -1;

    /// <summary>Die gezeigte Seite.</summary>
    public PropertyPage Current => _pages[Math.Max(0, Index)];

    /// <summary>Die Fehlermeldung unten; leer = keine.</summary>
    public string ErrorText => _error.Text.Text ?? "";

    /// <summary>Zeigt die Seite.</summary>
    public void Show(int index)
    {
        Index = Math.Clamp(index, 0, _pages.Count - 1);
        var page = _pages[Index];
        page.Refresh();
        _title.Text = page.Title;
        _content.Content = page.View;
        ShowError(null);
        Sync();
    }

    /// <summary>Zeigt bzw. verbirgt einen Fehler.</summary>
    public void ShowError(string? message) => Databases.DatabaseUi.Show(_error, message);

    private void Sync()
    {
        _syncing = true;
        _list.SelectedIndex = Index;
        _syncing = false;
    }
}

/// <summary>
/// Etiketteigenschaften (UI-114, UI-764 … UI-767): Seitenliste links mit Drucker, Etikettmaße, Papier, Katalog, Stil,
/// Info (und den Reitern anderer Bausteine), OK/Abbrechen. Gearbeitet wird an einer Kopie; OK übernimmt alles als ein
/// Schritt „Etiketteigenschaften ändern“. Abbrechen, Esc oder Schließen mit Änderungen fragt nach.
/// </summary>
internal sealed class LabelPropertiesDialog
{
    private readonly DesignerSession _session;
    private readonly LabelDefinition _label;
    private readonly PagedFrame _frame;
    private bool _closing;

    /// <summary>Antwort auf die Rückfrage beim Schließen mit Änderungen (Tests: feste Antwort).</summary>
    internal static Func<Visual, Task<UnsavedChoice>>? AskChanges { get; set; }

    /// <summary>Für das bearbeitete Etikett des Designers; <paramref name="startPage"/> = Kennung der ersten Seite.</summary>
    public LabelPropertiesDialog(DesignerSession session, StockCatalog catalog, Func<Task<StockCatalog?>>? manage = null, string? startPage = null)
    {
        _session = session;
        _label = session.CurrentLabel;
        Model = new LabelProperties(_label, session.State.Settings, catalog);
        var pages = new List<PropertyPage>
        {
            new PrinterPage(Model, wizard: false),
            new DimensionsPage(Model),
            new PaperPage(Model),
            new StockPage(Model, manage),
            new StylePage(Model),
            new InfoPage(Model),
        };
        foreach (var extra in LabelPropertyPages.Extra) pages.Add(extra(Model));
        Pages = pages;
        var ok = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Ok, accent: true);
        ok.IsDefault = false;
        var cancel = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Cancel);
        ok.Click += (_, _) => Ok();
        cancel.Click += (_, _) => _ = CancelAsync();
        _frame = new PagedFrame(pages, [ok, cancel], _ => Commit());
        Model.Changed += () => _frame.Current.Refresh();
        Window = CatalogUi.NewWindow(CatalogStrings.Catalog_Props_Title, 920, 700, () => _ = CancelAsync());
        Window.Content = _frame.View;
        Window.Closing += OnClosing;
        int start = startPage is null ? 0 : Math.Max(0, pages.FindIndex(p => p.Key == startPage));
        _frame.Show(start);
    }

    /// <summary>Das Fenster.</summary>
    public Window Window { get; }

    /// <summary>Die bearbeitete Kopie.</summary>
    public LabelProperties Model { get; }

    /// <summary>Die Seiten.</summary>
    public IReadOnlyList<PropertyPage> Pages { get; }

    /// <summary>Die Seite mit der Art.</summary>
    public T Page<T>() where T : PropertyPage => Pages.OfType<T>().First();

    /// <summary>Wurde mit OK übernommen?</summary>
    public bool Applied { get; private set; }

    /// <summary>Der Rahmen (Tests).</summary>
    internal PagedFrame Frame => _frame;

    /// <summary>Zeigt den Dialog modal.</summary>
    public Task ShowAsync(Visual owner) => CatalogUi.ShowAsync(Window, owner);

    /// <summary>Zur Seite mit der Kennung.</summary>
    public void GoTo(string key) => _frame.Show(Math.Max(0, Pages.ToList().FindIndex(p => p.Key == key)));

    private bool Commit()
    {
        if (_frame.Current.Commit() is { } error)
        {
            _frame.ShowError(error);
            return false;
        }
        return true;
    }

    /// <summary>OK: laufende Eingabe prüfen, übernehmen (ein Schritt) und schließen; false bei einem Fehler.</summary>
    public bool Ok()
    {
        if (!Commit()) return false;
        Apply();
        Close();
        return true;
    }

    private void Apply()
    {
        if (!Model.Differs(_label)) return;
        _session.Edit(_ => Model.ApplyTo(_label), description: CatalogStrings.Catalog_History_Properties);
        _session.EndMerge();
        Applied = true;
    }

    /// <summary>Abbrechen (Esc, Knopf, Schließen): mit Änderungen nachfragen (UI-766).</summary>
    public async Task CancelAsync()
    {
        if (!Model.Differs(_label))
        {
            Close();
            return;
        }
        var ask = AskChanges ?? AskAsync;
        switch (await ask(Window))
        {
            case UnsavedChoice.Save:
                if (Commit())
                {
                    Apply();
                    Close();
                }
                break;
            case UnsavedChoice.Discard:
                Close();
                break;
        }
    }

    private void Close()
    {
        _closing = true;
        Window.Close();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing || e.IsProgrammatic || !Model.Differs(_label)) return;
        e.Cancel = true;
        Dispatcher.UIThread.Post(() => _ = CancelAsync());
    }

    /// <summary>Rückfrage „Änderungen an den Etiketteigenschaften speichern?“ mit Ja, Nein, Abbrechen.</summary>
    private static async Task<UnsavedChoice> AskAsync(Visual owner)
    {
        var dialog = CatalogUi.NewWindow(CatalogStrings.Catalog_Props_Title, 460, 200);
        dialog.SizeToContent = SizeToContent.Height;
        dialog.CanResize = false;
        var answer = UnsavedChoice.Cancel;
        var save = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Save, accent: true);
        var discard = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Discard);
        var cancel = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Cancel);
        save.Click += (_, _) => { answer = UnsavedChoice.Save; dialog.Close(); };
        discard.Click += (_, _) => { answer = UnsavedChoice.Discard; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        row.Children.Add(save);
        row.Children.Add(discard);
        row.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(24, 20) };
        root.Children.Add(CatalogUi.Text(CatalogStrings.Catalog_Props_AskSave));
        root.Children.Add(row);
        dialog.Content = root;
        dialog.Opened += (_, _) => save.Focus();
        await CatalogUi.ShowAsync(dialog, owner);
        return answer;
    }
}

/// <summary>
/// Assistent „Neues Etikett“ (UI-733 … UI-763, IC-447, IC-745): Drucker mit Auflösung und Material, Seitengröße (Rolle,
/// Bogen, Vorlage aus dem Katalog, Beleg), Seitenlayout (Ausrichtung, gedreht, Vorschau), Maße mit Rändern und
/// mehrbahnigem Layout, Stil und Zusammenfassung. Zurück/Weiter/Fertig, Eingabe = Weiter, Esc bricht ab (das neue
/// Etikett bekommt dann die Standardwerte). Er bearbeitet dieselben Daten wie die Etiketteigenschaften.
/// </summary>
internal sealed class NewLabelWizard
{
    private readonly PagedFrame _frame;
    private readonly Button _back, _next, _finish;

    /// <summary>Mit den Einstellungen (Vorgaben, zuletzt gewählter Drucker) und dem Katalog.</summary>
    public NewLabelWizard(AppState state, StockCatalog catalog)
    {
        var settings = state.Settings;
        var setup = Options.NewObjectDefaults.Setup(settings, new LabelSetup { WidthMm = settings.NewLabelWidthMm, HeightMm = settings.NewLabelHeightMm, Dpi = settings.NewLabelDpi });
        Model = new LabelProperties(new LabelDefinition { Setup = setup }, settings, catalog);
        // UI-737: der zuletzt gewählte Drucker, sonst der Standarddrucker
        var printer = settings.Printers.FirstOrDefault(p => p.Id == settings.NewLabelPrinterId) ?? state.ActivePrinter;
        if (printer is not null)
        {
            Model.SetPrinter(printer, fallbackToRoll: false);
            // Wie bei der Wahl auf der Seite Drucker: das Format der eingelegten Rolle ist vorausgewählt
            if (Plakette.Core.Devices.LoadedFormats.For(printer, catalog.Entries) is { } loaded)
                Model.Change(label => Plakette.Core.Devices.PrinterFamilies.Apply(label, null, loaded));
        }
        Pages =
        [
            new PrinterPage(Model, wizard: true),
            new PageSizePage(Model, wizard: true),
            new OrientationPage(Model),
            new DimensionsPage(Model),
            new StylePage(Model),
            new SummaryPage(Model),
        ];
        _back = CatalogUi.Button(CatalogStrings.Catalog_Wizard_Back);
        _next = CatalogUi.Button(CatalogStrings.Catalog_Wizard_Next, accent: true);
        _finish = CatalogUi.Button(CatalogStrings.Catalog_Wizard_Finish, accent: true);
        var cancel = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Cancel);
        _back.Click += (_, _) => Move(-1);
        _next.Click += (_, _) => Move(+1);
        _finish.Click += (_, _) => Finish();
        cancel.Click += (_, _) => Cancel();
        _frame = new PagedFrame(Pages, [_back, _next, _finish, cancel], index => index <= _frame!.Index || Commit());
        Model.Changed += () => _frame.Current.Refresh();
        Window = CatalogUi.NewWindow(CatalogStrings.Catalog_Wizard_Title, 920, 700, Cancel);
        Window.Content = _frame.View;
        // UI-703: Eingabe geht weiter (im mehrzeiligen Feld nicht)
        Window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            if (TopLevel.GetTopLevel(Window)?.FocusManager?.GetFocusedElement() is TextBox { AcceptsReturn: true }) return;
            e.Handled = true;
            if (Step == Pages.Count - 1) Finish();
            else Move(+1);
        };
        GoTo(0);
    }

    /// <summary>Das Fenster.</summary>
    public Window Window { get; }

    /// <summary>Die bearbeiteten Eigenschaften des neuen Etiketts.</summary>
    public LabelProperties Model { get; }

    /// <summary>Die Seiten in Reihenfolge.</summary>
    public IReadOnlyList<PropertyPage> Pages { get; }

    /// <summary>Die Seite mit der Art.</summary>
    public T Page<T>() where T : PropertyPage => Pages.OfType<T>().First();

    /// <summary>Stelle der gezeigten Seite.</summary>
    public int Step => _frame.Index;

    /// <summary>Wurde mit „Fertig“ beendet?</summary>
    public bool Finished { get; private set; }

    /// <summary>Die Fehlermeldung unten; leer = keine.</summary>
    public string ErrorText => _frame.ErrorText;

    /// <summary>Zeigt den Assistenten modal.</summary>
    public Task ShowAsync(Visual owner) => CatalogUi.ShowAsync(Window, owner);

    private bool Commit()
    {
        if (_frame.Current.Commit() is { } error)
        {
            _frame.ShowError(error);
            return false;
        }
        return true;
    }

    /// <summary>Zur Seite (ohne Prüfung).</summary>
    public void GoTo(int index)
    {
        _frame.Show(index);
        _back.IsEnabled = Step > 0;
        _next.IsVisible = Step < Pages.Count - 1;
        _finish.IsVisible = true;
    }

    /// <summary>Weiter bzw. zurück; Weiter prüft die Eingaben der Seite (false mit Meldung).</summary>
    public bool Move(int step)
    {
        if (step > 0 && !Commit()) return false;
        int target = Step + step;
        if (target < 0 || target >= Pages.Count) return false;
        GoTo(target);
        return true;
    }

    /// <summary>Fertig: Eingaben prüfen und schließen.</summary>
    public bool Finish()
    {
        if (!Commit()) return false;
        Finished = true;
        Window.Close();
        return true;
    }

    /// <summary>Abbrechen (Esc): schließen ohne Ergebnis.</summary>
    public void Cancel()
    {
        Finished = false;
        Window.Close();
    }
}
