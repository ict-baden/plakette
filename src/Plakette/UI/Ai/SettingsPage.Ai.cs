// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Ai;
using Plakette.Core.Automation;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Options;

namespace Plakette.UI.Pages;

// Spezifikation 0.3 §7 C10 Nr. 8: Abschnitt „KI-Assistenten“ der Seite Einstellungen – alle acht ai.*-Werte (gesperrt mit
// Hinweis, wenn eine Richtlinie sie festlegt), der Auftrag „An Ihre KI auslagern“ mit „Kopieren“ und der Hinweis zum
// Datenschutz. Jede Änderung wirkt sofort (auch auf die Live-Verbindung und den laufenden MCP-Server).
public partial class SettingsPage
{
    private OptionsBuilder? _ai;
    private TextBox? _aiSetup;

    /// <summary>Der Auftrag „An Ihre KI auslagern“ (Tests).</summary>
    internal string AiSetupText => _aiSetup?.Text ?? "";

    /// <summary>Baut den Abschnitt „KI-Assistenten“ unter die übrigen Abschnitte und hängt ihn an die Sprungmarken.</summary>
    private void BuildAiSection()
    {
        var host = new StackPanel();
        OptionsHost.Children.Add(host);
        var b = new OptionsBuilder(_state, host);
        _ai = b;
        var header = b.Section("ai", LiveStrings.Live_Settings_Section);
        b.Note(LiveStrings.Live_Settings_Note);

        b.Card("", LiveStrings.Live_Settings_Enabled, LiveStrings.Live_Settings_EnabledDesc,
            b.Toggle(nameof(PlaketteSettings.AiEnabled), s => s.AiEnabled, (s, v) => s with { AiEnabled = v }), nameof(PlaketteSettings.AiEnabled));
        b.Card("", LiveStrings.Live_Settings_Live, LiveStrings.Live_Settings_LiveDesc,
            b.Toggle(nameof(PlaketteSettings.AiLive), s => s.AiLive, (s, v) => s with { AiLive = v }), nameof(PlaketteSettings.AiLive));
        BuildAiTrusted(b);
        b.Card("", LiveStrings.Live_Settings_AllowWrite, LiveStrings.Live_Settings_AllowWriteDesc,
            b.Toggle(nameof(PlaketteSettings.AiAllowWrite), s => s.AiAllowWrite, (s, v) => s with { AiAllowWrite = v }), nameof(PlaketteSettings.AiAllowWrite));
        BuildAiFolders(b);
        b.Card("", LiveStrings.Live_Settings_ReadData, LiveStrings.Live_Settings_ReadDataDesc,
            b.Toggle(nameof(PlaketteSettings.AiReadData), s => s.AiReadData, (s, v) => s with { AiReadData = v }), nameof(PlaketteSettings.AiReadData));
        b.Card("", LiveStrings.Live_Settings_AllowPrint, LiveStrings.Live_Settings_AllowPrintDesc,
            b.Toggle(nameof(PlaketteSettings.AiAllowPrint), s => s.AiAllowPrint, (s, v) => s with { AiAllowPrint = v }), nameof(PlaketteSettings.AiAllowPrint));
        b.Card("", LiveStrings.Live_Settings_MaxQuantity, LiveStrings.Live_Settings_MaxQuantityDesc,
            b.Number(nameof(PlaketteSettings.AiMaxQuantity), 1, SettingsStore.MaxAiMaxQuantity, 1, "0", null, s => s.AiMaxQuantity,
                (s, v) => s with { AiMaxQuantity = (int)Math.Round(v) }), nameof(PlaketteSettings.AiMaxQuantity));
        BuildAiSetup(b);
        b.Note(LiveStrings.Live_Settings_Privacy);

        var link = new Button { Content = LiveStrings.Live_Settings_Section, Padding = new Thickness(10, 4) };
        link.Click += (_, _) => header.BringIntoView();
        SectionLinks.Children.Add(link);
        _state.SettingsChanged += (_, now) => b.Load(now);
        b.Load(_state.Settings);
    }

    /// <summary>Schreibordner der KI (<c>ai.folders</c>): Liste mit Entfernen, „Ordner hinzufügen“; leer = Regel E7.</summary>
    private void BuildAiFolders(OptionsBuilder b)
    {
        var list = new StackPanel { Spacing = 4 };
        var add = OptionsBuilder.Button("", LiveStrings.Live_Settings_FolderAdd, () => Ui.Run(_state, async () =>
        {
            if (await _state.PickFolderAsync() is { } folder) _state.UpdateSettings(s => s with { AiFolders = [.. s.AiFolders, folder] });
        }, Strings.App_Command_ChooseFolder));
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(list);
        panel.Children.Add(add);
        b.Group("", LiveStrings.Live_Settings_Folders, LiveStrings.Live_Settings_FoldersDesc, panel, nameof(PlaketteSettings.AiFolders));
        bool locked = _state.IsLocked(nameof(PlaketteSettings.AiFolders));
        b.OnLoad(s =>
        {
            list.Children.Clear();
            foreach (var folder in s.AiFolders)
            {
                var row = new DockPanel();
                var remove = OptionsBuilder.Button("", LiveStrings.Live_Settings_FolderRemove,
                    () => _state.UpdateSettings(x => x with { AiFolders = [.. x.AiFolders.Where(f => !SettingsStore.PathComparer.Equals(f, folder))] }));
                remove.IsEnabled = !locked;
                DockPanel.SetDock(remove, Dock.Right);
                var text = new TextBlock { Text = folder, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                text.Classes.Add("caption");
                row.Children.Add(remove);
                row.Children.Add(text);
                list.Children.Add(row);
            }
            if (s.AiFolders.Count == 0)
            {
                var none = new TextBlock { Text = LiveStrings.Live_Settings_FoldersDefault, TextWrapping = TextWrapping.Wrap };
                none.Classes.Add("caption");
                list.Children.Add(none);
            }
        });
    }

    /// <summary>
    /// Vertraute Programme der Live-Verbindung (<c>ai.liveTrusted</c>): Liste mit Entfernen, ohne „Hinzufügen“ – eingetragen
    /// wird über das Kästchen im Zustimmungsdialog oder von Hand bzw. per Richtlinie in den Einstellungen.
    /// </summary>
    private void BuildAiTrusted(OptionsBuilder b)
    {
        // Tag: die Suche findet die Gruppe auch über AiLiveTrusted bzw. ai.liveTrusted
        var list = new StackPanel { Spacing = 4, Tag = nameof(PlaketteSettings.AiLiveTrusted) };
        b.Group("", LiveStrings.Live_Settings_Trusted, LiveStrings.Live_Settings_TrustedDesc, list, nameof(PlaketteSettings.AiLiveTrusted));
        bool locked = _state.IsLocked(nameof(PlaketteSettings.AiLiveTrusted));
        b.OnLoad(s =>
        {
            list.Children.Clear();
            foreach (var program in s.AiLiveTrusted)
            {
                var row = new DockPanel();
                var remove = OptionsBuilder.Button("\ue74d", LiveStrings.Live_Settings_FolderRemove,
                    () => _state.UpdateSettings(x => x with { AiLiveTrusted = [.. x.AiLiveTrusted.Where(p => !p.Equals(program, StringComparison.OrdinalIgnoreCase))] }));
                remove.IsEnabled = !locked;
                DockPanel.SetDock(remove, Dock.Right);
                var text = new TextBlock { Text = program, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                text.Classes.Add("caption");
                row.Children.Add(remove);
                row.Children.Add(text);
                list.Children.Add(row);
            }
            if (s.AiLiveTrusted.Count == 0)
            {
                var none = new TextBlock { Text = LiveStrings.Live_Settings_TrustedNone, TextWrapping = TextWrapping.Wrap };
                none.Classes.Add("caption");
                list.Children.Add(none);
            }
        });
    }

    /// <summary>
    /// „An Ihre KI auslagern“: der fertige Auftrag für die KI (<see cref="McpSetupCommand.HandOffText"/> – Pfad dieser
    /// Installation, Einrichtungsbefehl, Prüfung, Drucker einrichten, ICT-Testetikett in der Vorschau) mit „Kopieren“.
    /// </summary>
    private void BuildAiSetup(OptionsBuilder b)
    {
        var text = McpSetupCommand.HandOffText(Environment.ProcessPath);
        _aiSetup = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            MaxWidth = 760,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace"),
            FontSize = 12,
        };
        Avalonia.Automation.AutomationProperties.SetName(_aiSetup, LiveStrings.Live_Settings_Setup);
        var copy = OptionsBuilder.Button("", LiveStrings.Live_Settings_Copy, () => Ui.Run(_state, async () =>
        {
            await new Designer.SystemClipboard(() => TopLevel.GetTopLevel(this)?.Clipboard).SetAsync(new Designer.ClipboardContent(Text: text));
            _state.Report(NoticeKind.Success, LiveStrings.Live_Settings_Copied);
        }, LiveStrings.Live_Settings_Copy));
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_aiSetup);
        panel.Children.Add(copy);
        b.Group("", LiveStrings.Live_Settings_Setup, LiveStrings.Live_Settings_SetupDesc, panel);
    }
}
