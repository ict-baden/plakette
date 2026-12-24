// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Cli.Batch;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Options;

namespace Plakette.UI.Library;

/// <summary>
/// Abschnitt „Bibliothek und Betrieb“ der Seite Einstellungen (B14): Betriebsart für Bediener (per Richtlinie
/// <c>operator.mode</c> erzwingbar), Bibliotheksordner mit Verbindungsprüfung (UI-937/UI-938), Name in der Bibliothek,
/// „nur nach Auschecken bearbeiten“.
/// </summary>
internal static class LibraryOptions
{
    /// <summary>Baut den Abschnitt in die Seite Einstellungen.</summary>
    public static void Build(OptionsBuilder b, AppState state)
    {
        b.Section("library", LibraryStrings.Library_Options_Section, "files");
        var modes = Enum.GetValues<OperatorMode>().Select(m => (m, Modes.Name(m))).ToList();
        b.Card("\ue72e", LibraryStrings.Library_Options_Mode, LibraryStrings.Library_Options_ModeDesc,
            b.Choice(nameof(PlaketteSettings.OperatorMode), modes, s => s.OperatorMode, (s, v) => s with { OperatorMode = v }, 280),
            nameof(PlaketteSettings.OperatorMode));

        var list = new StackPanel { Spacing = 4, Tag = nameof(PlaketteSettings.LibraryFolders) };
        var add = OptionsBuilder.Button("\ue710", LibraryStrings.Library_Ui_AddLibrary, () => Ui.Run(state, async () =>
        {
            if (await state.PickFolderAsync() is not { } folder) return;
            AddFolder(state, folder);
        }, LibraryStrings.Library_Ui_AddLibrary));
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(list);
        panel.Children.Add(add);
        b.OnLoad(s => FillFolders(list, state, s));
        b.Group("", LibraryStrings.Library_Options_Folders, LibraryStrings.Library_Options_FoldersDesc, panel, nameof(PlaketteSettings.LibraryFolders));

        b.Card("\ue8d7", LibraryStrings.Library_Options_UserName, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Options_UserNameDesc, Environment.UserName),
            b.Text(nameof(PlaketteSettings.LibraryUserName), s => s.LibraryUserName, (s, v) => s with { LibraryUserName = v }, Environment.UserName),
            nameof(PlaketteSettings.LibraryUserName));
        b.Card("\ue72e", LibraryStrings.Library_Options_RequireCheckOut, LibraryStrings.Library_Options_RequireCheckOutDesc,
            b.Toggle(nameof(PlaketteSettings.LibraryRequireCheckOut), s => s.LibraryRequireCheckOut, (s, v) => s with { LibraryRequireCheckOut = v }),
            nameof(PlaketteSettings.LibraryRequireCheckOut));
    }

    /// <summary>Nimmt einen Ordner auf (ist er noch keine Bibliothek, wird er eingerichtet).</summary>
    internal static bool AddFolder(AppState state, string folder)
    {
        try
        {
            var library = TemplateLibrary.Create(folder, state.LibraryUser);
            state.UpdateSettings(s => s with { LibraryFolders = [.. s.LibraryFolders.Where(f => !SettingsStore.PathComparer.Equals(f, library.Root)), library.Root] });
            state.NotifyLibraryChanged();
            return true;
        }
        catch (LibraryException ex)
        {
            state.Report(NoticeKind.Error, ex.Message);
            return false;
        }
    }

    private static void FillFolders(StackPanel list, AppState state, PlaketteSettings settings)
    {
        list.Children.Clear();
        bool locked = state.IsLocked(nameof(PlaketteSettings.LibraryFolders));
        if (settings.LibraryFolders.Count == 0)
        {
            var none = new TextBlock { Text = LibraryStrings.Library_Options_NoFolders };
            none.Classes.Add("caption");
            list.Children.Add(none);
        }
        for (int i = 0; i < settings.LibraryFolders.Count; i++)
        {
            var folder = settings.LibraryFolders[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var name = new TextBlock { Text = (i == 0 ? LibraryStrings.Library_Options_Default + " " : "") + folder, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(name);
            var test = OptionsBuilder.Button("\ue73e", LibraryStrings.Library_Ui_Test, () =>
            {
                var check = TemplateLibrary.Check(folder);
                if (check.Problem is { } problem) state.Report(NoticeKind.Error, problem);
                else state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_TestOk, folder, check.Templates, check.Milliseconds));
            });
            test.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(test, 1);
            row.Children.Add(test);
            var remove = OptionsBuilder.Button("\ue74d", LibraryStrings.Library_Options_Remove, () =>
            {
                state.UpdateSettings(s => s with { LibraryFolders = s.LibraryFolders.Where(f => !SettingsStore.PathComparer.Equals(f, folder)).ToArray() });
                state.NotifyLibraryChanged();
            });
            remove.IsEnabled = !locked;
            remove.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            list.Children.Add(row);
        }
    }
}
