// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Databases;

namespace Plakette.UI.DataSources;

/// <summary>Eine Vorlage für „Etikett aus Datenquelle drucken“.</summary>
/// <param name="Path">Datei des Etiketts.</param>
/// <param name="Name">Anzeigename (Dateiname).</param>
/// <param name="Database">Die Datenbank des Etiketts, die auf die Datenquelle verweist; null = keine (wird für den Druck verbunden).</param>
/// <param name="Databases">Die Hauptquellen des Etiketts (zum Verbinden).</param>
internal sealed record TemplateCandidate(string Path, string Name, string? Database, IReadOnlyList<string> Databases);

/// <summary>
/// „Etikett aus Datenquelle drucken“ (Seite Start, Seite Datenquellen): Datenquelle wählen → Vorlage wählen (zuletzt
/// verwendete Etiketten, die darauf verweisen, oder eine andere Datei, deren Datenbank für diesen Druck mit der Datenquelle
/// verbunden wird) → auf der Seite Drucken die Datensätze suchen, filtern und wählen → drucken. Für den regelmäßigen Fall
/// ohne Designer; „Neues Etikett mit dieser Datenquelle“ führt in den Designer.
/// </summary>
internal sealed class DataSourcePrintDialog
{
    private readonly AppState _state;
    private readonly ListBox _sources = new() { Tag = "sources" };
    private readonly ListBox _templates = new() { Tag = "templates" };
    private readonly ComboBox _bind = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "bind" };
    private readonly TextBlock _bindHint = DatabaseUi.Text("", "caption");
    private readonly StackPanel _bindPanel = new() { Spacing = 4, IsVisible = false };
    private readonly (Grid Box, TextBlock Text) _error = DatabaseUi.ErrorLine();
    private readonly Button _continue = DatabaseUi.Button(DatabaseStrings.Database_Print_Continue, "", accent: true);
    private readonly List<TemplateCandidate> _extra = [];

    public DataSourcePrintDialog(AppState state, SavedDataSourceEntry? preselected)
    {
        _state = state;
        Window = DatabaseUi.NewWindow(DatabaseStrings.Database_Print_Title, 860, 560);
        Window.Content = Build();
        foreach (var entry in state.DataSources.Entries)
        {
            var row = new StackPanel { Margin = new Thickness(4, 4) };
            row.Children.Add(DatabaseUi.Text(entry.Source.Name, "bodyStrong", wrap: false));
            row.Children.Add(DatabaseUi.Text(DataSourcesPage.Target(entry.Source.Definition), "caption", wrap: false));
            _sources.Items.Add(new ListBoxItem { Content = row, Tag = entry });
        }
        _sources.SelectedItem = _sources.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is SavedDataSourceEntry e && e.Source.Id == preselected?.Source.Id)
            ?? _sources.Items.OfType<ListBoxItem>().FirstOrDefault();
        FillTemplates();
    }

    /// <summary>Das Fenster.</summary>
    public Window Window { get; }

    /// <summary>Die gewählte Datenquelle.</summary>
    internal SavedDataSourceEntry? Source => (_sources.SelectedItem as ListBoxItem)?.Tag as SavedDataSourceEntry;

    /// <summary>Die angebotenen Vorlagen zur gewählten Datenquelle.</summary>
    internal IReadOnlyList<TemplateCandidate> Templates { get; private set; } = [];

    /// <summary>Die gewählte Vorlage.</summary>
    internal TemplateCandidate? Template => (_templates.SelectedItem as ListBoxItem)?.Tag as TemplateCandidate;

    /// <summary>Die angezeigte Fehlermeldung; leer = keine.</summary>
    internal string ErrorText => _error.Text.Text ?? "";

    /// <summary>Datei wählen (Tests: feste Antwort statt Dateidialog).</summary>
    internal Func<Task<string?>>? PickFile { get; set; }

    /// <summary>Wurde mit „Weiter“ bzw. „Neues Etikett“ abgeschlossen?</summary>
    internal bool Done { get; private set; }

    /// <summary>Zeigt das Fenster modal und wartet.</summary>
    public Task ShowAsync(Visual owner) => DatabaseUi.ShowAsync(Window, owner);

    /// <summary>Wählt eine Datenquelle nach Name (Tests).</summary>
    internal void SelectSource(string name)
    {
        _sources.SelectedItem = _sources.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is SavedDataSourceEntry e && string.Equals(e.Source.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Wählt eine Vorlage nach Pfad (Tests).</summary>
    internal void SelectTemplate(string path)
    {
        _templates.SelectedItem = _templates.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is TemplateCandidate t && Core.Settings.SettingsStore.PathComparer.Equals(t.Path, path));
    }

    private Control Build()
    {
        Avalonia.Automation.AutomationProperties.SetName(_sources, DatabaseStrings.Database_Print_Source);
        Avalonia.Automation.AutomationProperties.SetName(_templates, DatabaseStrings.Database_Print_Template);
        Avalonia.Automation.AutomationProperties.SetName(_bind, DatabaseStrings.Database_Print_Bind);
        _sources.SelectionChanged += (_, _) => FillTemplates();
        _templates.SelectionChanged += (_, _) => SyncTemplate();
        _templates.DoubleTapped += (_, _) => { if (Template is not null) _ = ContinueAsync(); };

        var other = DatabaseUi.Button(DatabaseStrings.Database_Print_OtherFile, "");
        other.Click += async (_, _) => await AddFileAsync();
        var create = DatabaseUi.Button(DatabaseStrings.Database_Print_NewLabel, "");
        create.Click += async (_, _) => await NewLabelAsync();
        _continue.IsDefault = true;
        _continue.Click += async (_, _) => await ContinueAsync();
        var cancel = DatabaseUi.Button(DatabaseStrings.Database_Wizard_Cancel);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Window.Close();

        var left = new DockPanel();
        var leftTitle = DatabaseUi.Text("1  " + DatabaseStrings.Database_Print_Source, "bodyStrong");
        leftTitle.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        left.Children.Add(Card(_sources));

        var right = new DockPanel();
        var rightTitle = DatabaseUi.Text("2  " + DatabaseStrings.Database_Print_Template, "bodyStrong");
        rightTitle.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(rightTitle, Dock.Top);
        right.Children.Add(rightTitle);
        var templateButtons = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        templateButtons.Children.Add(other);
        templateButtons.Children.Add(create);
        _bindPanel.Children.Add(DatabaseUi.Labeled(DatabaseStrings.Database_Print_Bind, _bind));
        _bindPanel.Children.Add(_bindHint);
        _bindPanel.Margin = new Thickness(0, 8, 0, 0);
        var below = new StackPanel();
        below.Children.Add(templateButtons);
        below.Children.Add(_bindPanel);
        DockPanel.SetDock(below, Dock.Bottom);
        right.Children.Add(below);
        right.Children.Add(Card(_templates));

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("280,16,*") };
        body.Children.Add(left);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        var intro = DatabaseUi.Text(DatabaseStrings.Database_Print_Intro);
        intro.Margin = new Thickness(0, 0, 0, 12);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_continue);
        buttons.Children.Add(cancel);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        _error.Box.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_error.Box);

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(intro);
        root.Children.Add(footer);
        root.Children.Add(body);
        return root;
    }

    private static Border Card(Control content)
    {
        var card = new Border { Child = content, Padding = new Thickness(6) };
        card.Classes.Add("card");
        return card;
    }

    // ================= Vorlagen =================

    /// <summary>
    /// Die Vorlagen zur gewählten Datenquelle: zuerst das offene und die zuletzt verwendeten Etiketten, die auf sie
    /// verweisen, dann die übrigen mit Datenbank (sie werden für den Druck verbunden) und selbst gewählte Dateien.
    /// </summary>
    private void FillTemplates()
    {
        _templates.Items.Clear();
        _error.Show(null);
        var source = Source;
        if (source is null)
        {
            Templates = [];
            _templates.Items.Add(new ListBoxItem { Content = DatabaseUi.Text(DatabaseStrings.Database_Print_NoSources, "caption"), IsEnabled = false });
            SyncTemplate();
            return;
        }
        var paths = new List<string>();
        if (_state.DocumentPath is { } open) paths.Add(open);
        paths.AddRange(_state.Settings.RecentFiles);
        var list = new List<TemplateCandidate>();
        foreach (var path in paths.Concat(_extra.Select(e => e.Path)).Distinct(Core.Settings.SettingsStore.PathComparer))
            if (Candidate(path, source) is { } candidate) list.Add(candidate);
        Templates = list.OrderBy(c => c.Database is null).ToList();
        foreach (var candidate in Templates)
        {
            var row = new StackPanel { Margin = new Thickness(4, 4) };
            row.Children.Add(DatabaseUi.Text(candidate.Name, "bodyStrong", wrap: false));
            var line = DatabaseUi.Text(candidate.Database is not null
                ? string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Print_Uses, candidate.Database)
                : DatabaseStrings.Database_Print_NotLinked, "caption", wrap: false);
            row.Children.Add(line);
            ToolTip.SetTip(row, _state.DisplayPath(candidate.Path));
            _templates.Items.Add(new ListBoxItem { Content = row, Tag = candidate });
        }
        if (Templates.Count == 0)
            _templates.Items.Add(new ListBoxItem { Content = DatabaseUi.Text(DatabaseStrings.Database_Print_NoTemplates, "caption"), IsEnabled = false });
        _templates.SelectedItem = _templates.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is TemplateCandidate);
        SyncTemplate();
    }

    /// <summary>Ein Etikett als Vorlage: mit Datenbank, die auf die Datenquelle verweist, oder mit Hauptquellen zum Verbinden; sonst null.</summary>
    internal TemplateCandidate? Candidate(string path, SavedDataSourceEntry source)
    {
        LabelDocument document;
        try
        {
            if (!LabelFile.IsLabelPath(path) || !File.Exists(path)) return null;
            document = Core.Settings.SettingsStore.PathComparer.Equals(path, _state.DocumentPath ?? "") ? _state.Document : LabelFile.Load(path);
        }
        catch (Exception ex) when (ex is LabelFileException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        var roots = DatabaseUi.Roots(document);
        if (roots.Count == 0) return null;
        var linked = roots.FirstOrDefault(d => _state.DataSources.Find(d.SavedSource) is { } e && e.Source.Id == source.Source.Id);
        return new TemplateCandidate(path, Path.GetFileNameWithoutExtension(_state.DisplayPath(path)), linked?.Name, roots.Select(r => r.Name).ToList());
    }

    private void SyncTemplate()
    {
        var template = Template;
        _continue.IsEnabled = template is not null && Source is not null;
        _bindPanel.IsVisible = template is { Database: null };
        if (template is not { Database: null }) return;
        _bind.ItemsSource = template.Databases;
        _bind.SelectedIndex = 0;
        _bindHint.Text = string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Print_BindHint, Source?.Source.Name);
    }

    private async Task AddFileAsync()
    {
        string? path = PickFile is { } pick ? await pick() : await PickLabelAsync();
        if (path is null || Source is not { } source) return;
        if (Candidate(path, source) is not { } candidate)
        {
            _error.Show(string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Print_NoDatabase, Path.GetFileName(path)));
            return;
        }
        _extra.Add(candidate);
        FillTemplates();
        SelectTemplate(path);
    }

    private async Task<string?> PickLabelAsync()
    {
        if (TopLevel.GetTopLevel(Window)?.StorageProvider is not { CanOpen: true } storage) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = DatabaseStrings.Database_Print_OtherFile,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Strings.App_FileType_Label) { Patterns = ["*" + LabelFile.Extension] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    // ================= Weiter =================

    /// <summary>
    /// Öffnet die Vorlage (nach Rückfrage bei ungespeicherten Änderungen), verbindet ihre Datenbank für diesen Druck mit der
    /// Datenquelle, wenn sie noch nicht darauf verweist, und wechselt zur Seite Drucken mit der Auswahl der Datensätze.
    /// </summary>
    internal async Task<bool> ContinueAsync()
    {
        if (Source is not { } source || Template is not { } template) return false;
        _error.Show(null);
        bool isOpen = _state.DocumentPath is { } open && Core.Settings.SettingsStore.PathComparer.Equals(open, template.Path);
        if (!isOpen && !await _state.OpenPathAsync(template.Path)) return false;
        string database = template.Database ?? (_bind.SelectedItem as string) ?? template.Databases[0];
        if (template.Database is null)
        {
            // Für diesen Druck verbinden: ungespeicherte Änderung, die der Benutzer speichern kann
            var copy = LabelFile.DeserializeExact(LabelFile.Serialize(_state.Document));
            if (copy.PrimaryLabel.Databases.FirstOrDefault(d => d is not null && string.Equals(d.Name, database, StringComparison.OrdinalIgnoreCase)) is not { } target)
            {
                _error.Show(string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Print_NoDatabase, template.Name));
                return false;
            }
            target.SavedSource = new DataSourceReference { Id = source.Source.Id, Name = source.Source.Name };
            _state.ReplaceDocument(copy, edited: true);
            _state.Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, DatabaseStrings.Database_Print_Bound, database, source.Source.Name));
        }
        Trust(source);
        _state.ChooseRecordsOnPrint = true;
        _state.RequestPage("drucken");
        Done = true;
        Window.Close();
        return true;
    }

    /// <summary>Neues Etikett mit der Datenquelle (Datenbank mit Verweis, je Feld ein Textobjekt) im Designer.</summary>
    internal async Task<bool> NewLabelAsync()
    {
        if (Source is not { } source) return false;
        if (!await _state.NewAsync()) return false;
        var copy = LabelFile.DeserializeExact(LabelFile.Serialize(_state.Document));
        var database = SavedDataSources.ForLabel(source, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        copy.PrimaryLabel.Databases.Add(database);
        double y = 2;
        foreach (var field in SqlQueryBuilder.AllFields(database).Where(f => f.Include).Take(12))
        {
            copy.Items.Add(new TextItem { Name = field.Name, Content = Core.Data.Template.Placeholder(database.Name + "." + field.Name), X = 2, Y = y });
            y += 5;
            if (y > copy.Setup.HeightMm - 5) y = 2;
        }
        _state.ReplaceDocument(copy, edited: true);
        Trust(source);
        _state.RequestPage("designer");
        Done = true;
        Window.Close();
        return true;
    }

    // Eigene Datenquellen und Firmenvorgaben: Ziel und Abfrage hat der Benutzer bzw. Administrator festgelegt
    private void Trust(SavedDataSourceEntry source)
    {
        if (!source.Trusted) return;
        var definition = source.Source.Definition ?? new DatabaseSource();
        var context = _state.Databases.Context();
        if (DatabaseConnector.RemoteTarget(definition, context) is { } target && !_state.Databases.IsConfirmed(target)) _state.Databases.Confirm(target);
    }
}
