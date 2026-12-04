// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Thumbnails;

namespace Plakette.UI.Options;

/// <summary>
/// Was B18 auf der Seite Start ergänzt (Kapitel 14 UI-025 … UI-044, UI-053, UI-1149): die Begrüßung beim ersten
/// Start, „Neu aus einem Beispiel“, „Lernen und Hilfe“ (Hilfe, Anleitung, Schulung, Support, Startseite, Beispieldateien),
/// die Softwareinformation mit Version und Hinweis auf eine neue Version, und die Vorschaubilder der zuletzt verwendeten
/// Etiketten.
/// </summary>
internal static class StartExtras
{
    private static readonly ThumbnailCache Cache = new();

    /// <summary>Für Tests: eigener Zwischenspeicher der Vorschaubilder (null = Standard).</summary>
    internal static ThumbnailCache? TestCache { get; set; }

    /// <summary>Baut die Begrüßung in <paramref name="welcomeHost"/> und die übrigen Bereiche in <paramref name="extrasHost"/>.</summary>
    public static void Attach(Control page, AppState state, Panel welcomeHost, Panel extrasHost)
    {
        ArgumentNullException.ThrowIfNull(state);
        Help.SetTopic(page, "start");
        var welcome = Welcome(state);
        welcomeHost.Children.Add(welcome);

        // Neu aus einem Beispiel
        extrasHost.Children.Add(SectionTitle(OptionsStrings.Options_Start_Samples));
        var samples = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        foreach (var sample in Samples.All) samples.Children.Add(SampleTile(state, sample));
        extrasHost.Children.Add(samples);

        // Lernen und Hilfe
        extrasHost.Children.Add(SectionTitle(OptionsStrings.Options_Start_Learn));
        var learn = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        learn.Children.Add(OptionsBuilder.Button("", OptionsStrings.Options_Help_Open, () => OpenHelp(page, state, "start")));
        foreach (var key in new[] { "UserGuide", "Training", "KnowledgeBase", "Support", "HomePage" })
        {
            if (Help.Link(state.Settings, key) is null) continue;
            var text = OptionsStrings.ResourceManager.GetString("Options_Help_Link_" + key, OptionsStrings.Culture) ?? key;
            learn.Children.Add(OptionsBuilder.Button("", text, () => Help.OpenLink(state, key)));
        }
        learn.Children.Add(OptionsBuilder.Button("", OptionsStrings.Options_Help_SamplesFolder, () =>
        {
            try
            {
                if (Services.Shell.ShowInExplorer(Samples.Folder()) is { } error) state.Report(NoticeKind.Warning, error);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { state.Report(NoticeKind.Warning, ex.Message); }
        }));
        extrasHost.Children.Add(Caption(OptionsStrings.Options_Start_LearnText));
        extrasHost.Children.Add(learn);

        // Softwareinformation
        extrasHost.Children.Add(SectionTitle(OptionsStrings.Options_Start_Software));
        var software = new StackPanel { Spacing = 4 };
        software.Children.Add(Caption(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Start_Version, AppInfo.Version)));
        var update = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false };
        var updateText = Caption("");
        update.Children.Add(updateText);
        update.Children.Add(OptionsBuilder.Button("", OptionsStrings.Options_Start_Download, () =>
        {
            var url = UpdateNotice.Last?.Url is { } own ? new Uri(own) : Help.Link(state.Settings, "Download");
            if (url is not null && Services.Shell.OpenLink(url) is { } error) state.Report(NoticeKind.Warning, error);
        }));
        software.Children.Add(update);
        extrasHost.Children.Add(software);
        void ShowUpdate()
        {
            var last = UpdateNotice.Last;
            update.IsVisible = last is { NewerAvailable: true };
            if (last?.Latest is { } latest) updateText.Text = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Start_NewVersion, latest);
        }
        ShowUpdate();
        void OnUpdate() => Dispatcher.UIThread.Post(ShowUpdate);
        void OnSettings(Core.Settings.PlaketteSettings old, Core.Settings.PlaketteSettings now) => welcome.IsVisible = !now.FirstRunDone;
        page.WhileAttached(() =>
        {
            UpdateNotice.Changed += OnUpdate;
            state.SettingsChanged += OnSettings;
            welcome.IsVisible = !state.Settings.FirstRunDone;
        }, () =>
        {
            UpdateNotice.Changed -= OnUpdate;
            state.SettingsChanged -= OnSettings;
        });
    }

    private static Border Welcome(AppState state)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var icon = new TextBlock { Text = "", Margin = new Thickness(0, 0, 14, 0), FontSize = 18 };
        icon.Classes.Add("icon");
        var texts = new StackPanel();
        var title = new TextBlock { Text = OptionsStrings.Options_Start_Welcome };
        title.Classes.Add("bodyStrong");
        texts.Children.Add(title);
        var body = Caption(OptionsStrings.Options_Start_WelcomeText);
        // Einfache Ansicht: kurzer Satz ohne Beispiele (die zeigt sie nicht)
        SimpleView.Watch(body, state, simple => body.Text = simple ? OptionsStrings.Options_Start_WelcomeTextSimple : OptionsStrings.Options_Start_WelcomeText);
        texts.Children.Add(body);
        Grid.SetColumn(texts, 1);
        var close = new Button { Content = OptionsStrings.Options_Start_WelcomeClose, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        close.Click += (_, _) => state.UpdateSettings(s => s with { FirstRunDone = true });
        Grid.SetColumn(close, 2);
        grid.Children.Add(icon);
        grid.Children.Add(texts);
        grid.Children.Add(close);
        var border = new Border { Child = grid, Margin = new Thickness(0, 0, 0, 12), IsVisible = !state.Settings.FirstRunDone };
        border.Classes.Add("card");
        return border;
    }

    private static Button SampleTile(AppState state, SampleLabel sample)
    {
        var panel = new StackPanel { Width = 170, Spacing = 2 };
        var icon = new TextBlock { Text = sample.Glyph, FontSize = 20, Margin = new Thickness(0, 0, 0, 6) };
        icon.Classes.Add("icon");
        var title = new TextBlock { Text = sample.DisplayName, TextWrapping = TextWrapping.Wrap };
        title.Classes.Add("body");
        panel.Children.Add(icon);
        panel.Children.Add(title);
        panel.Children.Add(Caption(sample.Description));
        var button = new Button { Content = panel, Padding = new Thickness(12, 10), VerticalAlignment = VerticalAlignment.Stretch };
        button.Classes.Add("card");
        button.Tag = sample.Id;
        var tip = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Sample_OpenTip, sample.DisplayName);
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => Ui.Run(state, async () =>
        {
            if (AppOptions.StartInNewWindow(state, null)) return;
            if (!await state.ConfirmLeaveAsync()) return;
            AppOptions.OpenSample(state, sample);
            state.RequestPage("designer");
        }, Strings.App_Command_New);
        return button;
    }

    /// <summary>Öffnet die Hilfe über das Fenster der Seite.</summary>
    private static void OpenHelp(Control page, AppState state, string topic)
    {
        if (TopLevel.GetTopLevel(page) is Window window) HelpWindow.Show(window, state, topic);
    }

    /// <summary>
    /// Das Vorschaubild einer zuletzt verwendeten Datei (UI-032): erst das Symbol, das Bild kommt im Hintergrund aus dem
    /// Zwischenspeicher bzw. wird gezeichnet. Ohne Einstellung „Vorschaubilder“ nur das Symbol.
    /// </summary>
    public static Control RecentImage(AppState state, string path, TextBlock fallback, TextBlock? info = null)
    {
        // Demo und Screenshots: kein Zwischenspeicher im Ordner des Benutzers, keine Arbeit im Hintergrund
        if (!state.Settings.ShowThumbnails || (state.IsDemo && TestCache is null)) return fallback;
        var host = new Panel { Width = 64, Height = 48, Margin = new Thickness(0, 0, 12, 0) };
        fallback.HorizontalAlignment = HorizontalAlignment.Center;
        fallback.VerticalAlignment = VerticalAlignment.Center;
        host.Children.Add(fallback);
        var cache = TestCache ?? Cache;
        _ = Task.Run(() => cache.Get(path)).ContinueWith(task =>
        {
            if (task.Result is not { } thumbnail) return;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    using var stream = new MemoryStream(thumbnail.Png);
                    var image = new Image { Source = new Bitmap(stream), Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapInterpolationMode(image, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
                    host.Children.Clear();
                    host.Children.Add(new Border { Child = image, Background = Brushes.White, CornerRadius = new CornerRadius(3), ClipToBounds = true });
                    if (info is not null) info.Text = string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Start_RecentInfo, info.Text, thumbnail.Info);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException) { }
            });
        }, TaskScheduler.Default);
        return host;
    }

    private static TextBlock SectionTitle(string text)
    {
        var block = new TextBlock { Text = text };
        block.Classes.Add("section");
        return block;
    }

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
        block.Classes.Add("caption");
        return block;
    }
}
