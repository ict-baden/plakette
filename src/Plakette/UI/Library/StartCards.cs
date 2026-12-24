// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Cli.Batch;
using Plakette.Core.Extensibility;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.UI.Options;

namespace Plakette.UI.Library;

/// <summary>
/// Seite Start (B14): „Aus der Bibliothek öffnen“ (UI-030, UI-056) und „Alte Vorlagen umwandeln“ – der Migrationsweg
/// für Hunderte Altvorlagen (IC-679, E13): einen Ordner wählen, Ziel Ordner oder Bibliothek, Bericht je Datei.
/// </summary>
internal static class StartCards
{
    /// <summary>Hängt die Karten in <paramref name="host"/> ein.</summary>
    public static void Attach(Control page, AppState state, Panel host)
    {
        host.Children.Add(new SettingCard
        {
            Glyph = "\ue838",
            Header = LibraryStrings.Library_Start_Open,
            Description = LibraryStrings.Library_Start_OpenText,
            Content = OptionsBuilder.Button("\ue838", LibraryStrings.Library_Start_OpenButton, () => state.RequestPage("bibliothek")),
        });
        host.Children.Add(new SettingCard
        {
            Glyph = "\ue8e5",
            Header = LibraryStrings.Library_Start_Migrate,
            Description = LibraryStrings.Library_Start_MigrateText,
            Content = OptionsBuilder.Button("\ue8e5", LibraryStrings.Library_Start_MigrateButton, () => Ui.Run(state, () => MigrationDialog.ShowAsync(page, state), LibraryStrings.Library_Start_Migrate)),
        });
    }
}

/// <summary>Fenster der Stapel-Umwandlung: Quellordner, Ziel (Ordner oder Bibliothek), Unterordner, Überschreiben, Bericht je Datei.</summary>
internal static class MigrationDialog
{
    public static Task ShowAsync(Visual owner, AppState state)
    {
        var window = LibraryDialogs.NewWindow(LibraryStrings.Library_Start_Migrate, 760, 600);
        window.Content = View(state, window.Close, () => state.PickFolderAsync());
        return LibraryDialogs.ShowAsync(owner, window);
    }

    /// <summary>Inhalt des Fensters (auch für Tests: <paramref name="pickFolder"/> liefert die Ordner).</summary>
    internal static Control View(AppState state, Action close, Func<Task<string?>> pickFolder)
    {
        var source = new TextBox { Tag = "source", IsReadOnly = true };
        var target = new ComboBox { Tag = "target", HorizontalAlignment = HorizontalAlignment.Stretch };
        target.Items.Add(new ComboBoxItem { Content = LibraryStrings.Library_Migrate_SameFolder, Tag = "" });
        foreach (var folder in state.Settings.LibraryFolders)
            target.Items.Add(new ComboBoxItem { Content = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Migrate_IntoLibrary, folder), Tag = folder });
        target.SelectedIndex = target.Items.Count > 1 ? 1 : 0;
        var recursive = new CheckBox { Content = LibraryStrings.Library_Migrate_Recursive, IsChecked = true, Tag = "recursive" };
        var overwrite = new CheckBox { Content = LibraryStrings.Library_Migrate_Overwrite, Tag = "overwrite" };
        var report = new ListBox { Tag = "report" };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Tag = "summary" };
        var catalog = PlaketteModules.Current;
        // Nur die Endungen, die die Umwandlung ganzer Ordner nimmt (ohne Bilddateien, C18c)
        var extensions = LabelImport.FolderImporters(catalog).SelectMany(i => i.Extensions).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        summary.Text = extensions.Count == 0 ? LibraryStrings.Library_Cli_NoImporters
            : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Importers, string.Join(", ", extensions));

        var pick = OptionsBuilder.Button("\ue838", LibraryStrings.Library_Migrate_Pick, () => Ui.Run(state, async () =>
        {
            if (await pickFolder() is { } folder) source.Text = folder;
        }, LibraryStrings.Library_Migrate_Pick));
        var run = LibraryDialogs.Button(LibraryStrings.Library_Migrate_Run, accent: true);
        run.Tag = "run";
        var closeButton = LibraryDialogs.Button(LibraryStrings.Library_Ui_Close);
        run.Click += async (_, _) =>
        {
            // Während eines Laufs (auch während der Passwortabfrage) nicht ein zweites Mal starten und nicht schließen
            if (!run.IsEnabled) return;
            run.IsEnabled = false;
            closeButton.IsEnabled = false;
            try
            {
                await RunAsync();
            }
            finally
            {
                run.IsEnabled = true;
                closeButton.IsEnabled = true;
            }
        };
        async Task RunAsync()
        {
            report.Items.Clear();
            if (string.IsNullOrWhiteSpace(source.Text) || !Directory.Exists(source.Text))
            {
                summary.Text = LibraryStrings.Library_Migrate_NoSource;
                return;
            }
            if (!OperatorRules.CanSave(state.OperatorMode))
            {
                summary.Text = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_SaveRefused, Modes.Name(state.OperatorMode));
                return;
            }
            var results = Convert(state, catalog, source.Text, (target.SelectedItem as ComboBoxItem)?.Tag as string ?? "", recursive.IsChecked == true, overwrite.IsChecked == true);
            int done = 0, failed = 0, exists = 0;
            foreach (var result in results)
            {
                // UX-011: vorhandene Ziele als übersprungen, mit Hinweis
                if (result.Skipped != BatchSkip.None)
                {
                    exists++;
                    report.Items.Add(Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileSkipped, result.Source, result.Error),
                        "TextFillColorSecondaryBrush"));
                    continue;
                }
                if (result.Error is { } error)
                {
                    failed++;
                    report.Items.Add(Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileFailed, result.Source, error), "SystemFillColorCriticalBrush"));
                    continue;
                }
                done++;
                var r = result.Report!;
                var importer = catalog.Importers.FirstOrDefault(i => i.Id == r.ImporterId);
                report.Items.Add(Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_FileDone, result.Source, result.Target,
                    r.Count(ImportOutcome.Taken), r.Count(ImportOutcome.Approximated), r.Count(ImportOutcome.Missing)), "TextFillColorPrimaryBrush"));
                foreach (var entry in r.Entries.Where(e => e.Outcome != ImportOutcome.Taken))
                    report.Items.Add(Line("    " + ImportReport.Describe(entry, importer?.Messages), "TextFillColorSecondaryBrush"));
            }
            summary.Text = results.Count == 0 ? LibraryStrings.Library_Cli_NothingToConvert
                : exists == 0 ? string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_BatchSummary, done, failed)
                : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_BatchSummarySkipped, done, exists, failed);
            state.NotifyLibraryChanged();
        }
        closeButton.IsCancel = true;
        closeButton.Click += (_, _) => close();

        var form = new StackPanel { Spacing = 6 };
        form.Children.Add(new TextBlock { Text = LibraryStrings.Library_Start_MigrateText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        form.Children.Add(LibraryDialogs.Caption(LibraryStrings.Library_Migrate_Source));
        var sourceRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        sourceRow.Children.Add(source);
        pick.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(pick, 1);
        sourceRow.Children.Add(pick);
        form.Children.Add(sourceRow);
        form.Children.Add(LibraryDialogs.Caption(LibraryStrings.Library_Migrate_Target));
        form.Children.Add(target);
        form.Children.Add(recursive);
        form.Children.Add(overwrite);
        form.Children.Add(summary);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(form, Dock.Top);
        root.Children.Add(form);
        var buttons = LibraryDialogs.ButtonRow(run, closeButton);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        report.Margin = new Thickness(0, 10, 0, 0);
        root.Children.Add(report);
        return root;
    }

    /// <summary>Wandelt um: in denselben Ordner oder (Ziel nicht leer) in die Bibliothek.</summary>
    internal static IReadOnlyList<BatchConversion> Convert(AppState state, ModuleCatalog catalog, string source, string libraryRoot, bool recursive, bool overwrite)
    {
        var options = new ImportOptions { Secrets = state.ImportSecrets };
        if (libraryRoot.Length == 0) return LabelImport.ConvertFolder(catalog, source, source, options, recursive, overwrite, CancellationToken.None);
        TemplateLibrary library;
        try { library = state.OpenLibrary(libraryRoot); }
        catch (LibraryException ex) { return [new BatchConversion(source, null, null, ex.Message)]; }
        var temp = Path.Combine(Path.GetTempPath(), "plakette-stapel-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var results = LabelImport.ConvertFolder(catalog, source, temp, options, recursive, overwrite: true, CancellationToken.None);
            return BatchCommand.IntoLibrary(results, temp, Path.GetFileName(source), overwrite, library);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Temp-Ordner bleibt – stört nicht */ }
        }
    }

    private static Control Line(string text, string brush)
    {
        var block = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResource(TextBlock.ForegroundProperty, brush);
        return block;
    }
}
