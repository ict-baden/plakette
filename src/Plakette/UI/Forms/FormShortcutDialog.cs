// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.UI.Databases;

namespace Plakette.UI.Forms;

/// <summary>
/// Spezifikation §7 C19: „Verknüpfung erstellen …“ auf der Seite Formulare – eine Verknüpfung, die nur dieses Formular
/// startet (<c>--nur-formular</c>). Name wählbar, Ort ist der Desktop; Hinweis, wenn die Datei im Temp-Ordner liegt.
/// </summary>
internal sealed class FormShortcutDialog
{
    private readonly AppState _state;
    private readonly FormDefinition _form;
    private readonly string _folder;
    private readonly string _labelPath;
    private readonly TextBox _name = new() { Name = "ShortcutName", Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _error = FormUi.Text("", "caption");
    private string? _created;

    private FormShortcutDialog(AppState state, FormDefinition form, string folder, string labelPath, bool? inTemp = null)
    {
        _state = state;
        _form = form;
        _folder = folder;
        _labelPath = labelPath;
        Window = DatabaseUi.NewWindow(FormStrings.Form_Shortcut_Title, 520, 340);
        Window.SizeToContent = SizeToContent.Height;
        Window.CanResize = false;
        _name.Text = DisplayName(form);
        AutomationProperties.SetName(_name, FormStrings.Form_Shortcut_Name);
        _error.Name = "ShortcutError";
        _error.IsVisible = false;
        _error.SetResource(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20), Spacing = 10 };
        root.Children.Add(FormUi.Text(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Shortcut_Intro, DisplayName(form), Path.GetFileName(labelPath))));
        var nameLabel = FormUi.Text(FormStrings.Form_Shortcut_Name, "bodyStrong");
        var nameBlock = new StackPanel();
        nameBlock.Children.Add(nameLabel);
        nameBlock.Children.Add(_name);
        nameBlock.Children.Add(_error);
        root.Children.Add(nameBlock);
        var where = FormUi.Text(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Shortcut_Where, folder), "caption");
        where.Name = "ShortcutFolder";
        root.Children.Add(where);
        root.Children.Add(FormUi.Text(FormStrings.Form_Shortcut_FileHint, "caption"));
        if (inTemp ?? FormDesktopShortcuts.InTempFolder(labelPath))
        {
            var temp = FormUi.Text(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Shortcut_TempHint, Path.GetDirectoryName(labelPath)));
            temp.Name = "ShortcutTempHint";
            var card = new Border { Child = temp, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(4) };
            card.SetResource(Border.BackgroundProperty, "SystemFillColorCautionBackgroundBrush");
            root.Children.Add(card);
        }
        var create = FormUi.Button(FormStrings.Form_Shortcut_Create, accent: true);
        create.Name = "ShortcutCreate";
        create.IsDefault = true;
        create.Click += (_, _) => Create();
        var cancel = FormUi.Button(FormStrings.Form_Ui_Answer_cancel);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Window.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(create);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Window.Content = root;
        Window.Opened += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
    }

    /// <summary>Das Fenster (Tests, Screenshots).</summary>
    internal Window Window { get; }

    /// <summary>Der Pfad der angelegten Verknüpfung; null, solange keine angelegt ist.</summary>
    internal string? Created => _created;

    /// <summary>
    /// Fragt nach dem Namen und legt die Verknüpfung im Ordner <paramref name="folder"/> (sonst auf dem Desktop) an. Die Datei
    /// muss gespeichert sein. Liefert den Pfad der Verknüpfung oder null.
    /// </summary>
    public static async Task<string?> ShowAsync(Visual owner, AppState state, FormDefinition form, string? folder = null)
    {
        if (Prepare(state, form, folder) is not { } dialog) return null;
        await DatabaseUi.ShowAsync(dialog.Window, owner);
        return dialog.Created;
    }

    /// <summary>Baut den Dialog; null (mit Meldung), wenn die Datei nicht gespeichert ist oder es keinen Ordner gibt.</summary>
    internal static FormShortcutDialog? Prepare(AppState state, FormDefinition form, string? folder)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(form);
        if (state.DocumentPath is not { } path || state.IsDirty)
        {
            state.Report(NoticeKind.Warning, FormStrings.Form_Shortcut_SaveFirst);
            return null;
        }
        if (state.CurrentServerDocument is not null)
        {
            // Die Arbeitsdatei wird später aufgeräumt; eine Verknüpfung darauf ginge ins Leere
            state.Report(NoticeKind.Warning, ServerStrings.Server_NoShortcut);
            return null;
        }
        if ((folder ?? FormDesktopShortcuts.DefaultFolder()) is not { } target)
        {
            state.Report(NoticeKind.Warning, FormStrings.Form_Shortcut_NoFolder);
            return null;
        }
        return new FormShortcutDialog(state, form, target, path);
    }

    /// <summary>Der Dialog für <c>--screenshots</c>: feste Beispielpfade mit Hinweis auf den Temp-Ordner, nichts wird angelegt.</summary>
    internal static FormShortcutDialog ForScreenshot(AppState state, FormDefinition form, string folder, string labelPath) =>
        new(state, form, folder, labelPath, inTemp: true);

    private static string DisplayName(FormDefinition form) => form.Name.Length > 0 ? form.Name : form.Id;

    /// <summary>Legt die Verknüpfung an (Knopf „Erstellen“).</summary>
    internal void Create()
    {
        var name = (_name.Text ?? "").Trim();
        if (FormDesktopShortcuts.SafeName(name).Length == 0)
        {
            ShowError(FormStrings.Form_Shortcut_NameMissing);
            return;
        }
        if (Environment.ProcessPath is not { } exe)
        {
            ShowError(FormStrings.Form_Shortcut_NoProgram);
            return;
        }
        try
        {
            _created = FormDesktopShortcuts.Create(_folder, name, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Shortcut_Description, DisplayName(_form)),
                exe, _labelPath, _form.Id, _state.SettingsFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException or NotSupportedException)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Shortcut_Failed, ex.Message));
            return;
        }
        _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Shortcut_Created, _created));
        Window.Close();
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.IsVisible = true;
    }
}
