// SPDX-License-Identifier: MIT
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Resources;

namespace Plakette.UI;

/// <summary>Antwort auf die Frage nach ungespeicherten Änderungen.</summary>
internal enum UnsavedChoice { Save, Discard, Cancel }

/// <summary>Rückfragen – Avalonia hat kein MessageBox; aufgebaut wie die übrigen Fenster.</summary>
internal static class Dialogs
{
    /// <summary>Fragt nach; true nur bei „Ja“ (Esc, Schließen und „Nein“ sind nein – Nein ist vorgewählt).</summary>
    public static async Task<bool> ConfirmAsync(Visual owner, string title, string text, bool warning = false)
    {
        var yes = new Button { Content = Strings.App_Dialog_Yes, MinWidth = 96 };
        var no = new Button { Content = Strings.App_Dialog_No, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        no.Classes.Add("accent");
        var answer = await ShowAsync(owner, title, text, warning, [(yes, 1), (no, 0)], focus: no, cancel: 0);
        return answer == 1;
    }

    /// <summary>
    /// „Änderungen an … speichern?“ mit Speichern (vorgewählt), Nicht speichern und Abbrechen. Esc und Schließen
    /// brechen ab.
    /// </summary>
    public static async Task<UnsavedChoice> AskUnsavedAsync(Visual owner, string documentName)
    {
        var save = new Button { Content = Strings.App_Unsaved_Save, MinWidth = 96, IsDefault = true };
        save.Classes.Add("accent");
        var discard = new Button { Content = Strings.App_Unsaved_Discard, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = Strings.App_Unsaved_Cancel, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var answer = await ShowAsync(owner, Strings.App_Unsaved_Title, string.Format(Strings.App_Unsaved_Text, documentName), warning: true,
            [(save, (int)UnsavedChoice.Save), (discard, (int)UnsavedChoice.Discard), (cancel, (int)UnsavedChoice.Cancel)],
            focus: save, cancel: (int)UnsavedChoice.Cancel);
        return (UnsavedChoice)answer;
    }

    internal static async Task<int> ShowAsync(Visual owner, string title, string text, bool warning,
        IReadOnlyList<(Button Button, int Result)> buttons, Button focus, int cancel)
    {
        var dialog = new Window
        {
            Title = title,
            // Drei lange Knöpfe brauchen mehr als die übliche Breite; der Text bleibt so schmal wie sonst
            MinWidth = 460,
            MaxWidth = 640,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.SetResource(TemplatedControl.BackgroundProperty, "ApplicationBackgroundBrush");
        dialog.SetResource(TemplatedControl.FontFamilyProperty, "UiFont");
        dialog.SetResource(TemplatedControl.ForegroundProperty, "TextFillColorPrimaryBrush");

        var icon = new TextBlock { Text = warning ? "" : "", FontSize = 22, Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.Classes.Add("icon");
        icon.SetResource(TextBlock.ForegroundProperty, warning ? "SystemFillColorCautionBrush" : "AccentTextFillColorPrimaryBrush");
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 374, HorizontalAlignment = HorizontalAlignment.Left };
        message.Classes.Add("body");

        int answer = cancel;
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        foreach (var (button, result) in buttons)
        {
            button.Click += (_, _) =>
            {
                answer = result;
                dialog.Close();
            };
            row.Children.Add(button);
        }
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            answer = cancel;
            dialog.Close();
        };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        body.Children.Add(icon);
        Grid.SetColumn(message, 1);
        body.Children.Add(message);
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(body);
        root.Children.Add(row);
        dialog.Content = root;
        dialog.Opened += (_, _) => focus.Focus();

        if (TopLevel.GetTopLevel(owner) is Window window && window.IsVisible)
        {
            await dialog.ShowDialog(window);
            return answer;
        }
        var done = new TaskCompletionSource<int>();
        dialog.Closed += (_, _) => done.TrySetResult(answer);
        dialog.Show();
        return await done.Task;
    }
}
