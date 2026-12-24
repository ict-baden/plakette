// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Cli.Batch;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.UI.Library;

namespace Plakette.UI.Pages;

/// <summary>
/// B14 im Designer: Sperre beim Bearbeiten (Betriebsart „nur lesen“, Kennwortschutz, Vorlage nicht ausgecheckt) mit
/// verkleinerter Befehlsleiste – nur Drucken, Verknüpfung zum Drucken, Entsperren bzw. Auschecken (Kapitel 14 UI-015,
/// UI-016, UI-018, UI-133, UI-135, UI-136, UI-431) –, dazu das Menü „Schutz und Bibliothek“ in der Befehlsleiste
/// (Kennwortschutz UI-065/UI-862 ff., Ein-/Auschecken UI-175 … UI-178, Verknüpfung zum Drucken UI-108).
/// </summary>
public partial class DesignerPage
{
    private Border _lockBanner = null!;
    private TextBlock _lockText = null!;
    private WrapPanel _lockButtons = null!;
    private Border? _commandCard;
    private DropDownButton _libraryMenu = null!;

    /// <summary>Ordner für „Verknüpfung zum Drucken“ (Standard: der Desktop; Tests: ein Temp-Ordner).</summary>
    internal string ShortcutFolder { get; set; } = ShortcutWriter.DesktopFolder;

    /// <summary>Die Leiste der Sperre (Tests).</summary>
    internal Border LockBanner => _lockBanner;

    /// <summary>Das Menü „Schutz und Bibliothek“ (Tests).</summary>
    internal DropDownButton LibraryMenu => _libraryMenu;

    private void InitializeLibrary()
    {
        InitializeServerBar();
        _commandCard = PageRoot.Children.OfType<Border>().FirstOrDefault(b => Grid.GetRow(b) == 1);
        _lockText = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Tag = "lockText" };
        _lockText.Classes.Add("body");
        var icon = new TextBlock { Text = "\ue72e", FontSize = 18, Margin = new Thickness(4, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.Classes.Add("icon");
        _lockButtons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(icon);
        Grid.SetColumn(_lockText, 1);
        grid.Children.Add(_lockText);
        Grid.SetColumn(_lockButtons, 2);
        grid.Children.Add(_lockButtons);
        _lockBanner = new Border { Child = grid, Padding = new Thickness(10, 8), Margin = new Thickness(0, 0, 0, 10), IsVisible = false, Tag = "lockBanner" };
        _lockBanner.Classes.Add("card");
        _lockBanner.SetResource(Border.BackgroundProperty, "SystemFillColorCautionBackgroundBrush");
        Grid.SetRow(_lockBanner, 1);
        PageRoot.Children.Add(_lockBanner);

        _libraryMenu = new DropDownButton { Content = new TextBlock { Text = "\ue72e", Classes = { "icon" }, FontSize = 15 }, Flyout = new MenuFlyout() };
        _libraryMenu.Classes.Add("tool");
        ToolTip.SetTip(_libraryMenu, LibraryStrings.Library_Designer_Menu);
        Avalonia.Automation.AutomationProperties.SetName(_libraryMenu, LibraryStrings.Library_Designer_Menu);
        ((MenuFlyout)_libraryMenu.Flyout).Opening += (_, _) => FillLibraryMenu();
        var separator = new Border();
        separator.Classes.Add("toolSeparator");
        CommandPanel.Children.Add(separator);
        CommandPanel.Children.Add(_libraryMenu);

        // Änderungen aus Konsole und Kennwortschutz als Schritt mit Rückgängig
        _state.EditDocument = (change, description) =>
        {
            if (!ReferenceEquals(_session.Document, _state.Document))
            {
                change(_state.Document);
                _state.MarkEdited();
                return true;
            }
            return _session.Edit(change, description: description);
        };

        void Update() => UpdateLock();
        void OnSettings(Core.Settings.PlaketteSettings a, Core.Settings.PlaketteSettings b) => UpdateLock();
        this.WhileAttached(() =>
        {
            _state.DocumentChanged += Update;
            _state.TabsChanged += Update;
            _state.LibraryChanged += Update;
            _state.SettingsChanged += OnSettings;
            UpdateLock();
        }, () =>
        {
            _state.DocumentChanged -= Update;
            _state.TabsChanged -= Update;
            _state.LibraryChanged -= Update;
            _state.SettingsChanged -= OnSettings;
        });
        UpdateLock();
    }

    /// <summary>Zeigt die Sperre (verkleinerte Leiste statt der Befehle, Bearbeiten aus) oder die normale Befehlsleiste.</summary>
    internal void UpdateLock()
    {
        var reason = _state.EditLock;
        bool locked = reason != EditLockReason.None;
        // Die Leiste für Dokumente vom Server nennt den Grund selbst und hat ihre eigenen Knöpfe
        bool byServer = _state.CurrentServerDocument is not null && reason is not (EditLockReason.None or EditLockReason.Operator or EditLockReason.Protected);
        // Während einer Anfrage nur kurz ausgrauen, damit die Seite nicht springt
        bool busy = reason == EditLockReason.ServerBusy;
        if (_commandCard is not null)
        {
            _commandCard.IsVisible = !locked || busy;
            _commandCard.IsEnabled = !busy;
        }
        UpdateServerBar(reason);
        _lockBanner.IsVisible = locked && !byServer;
        BodyGrid.IsEnabled = !locked;
        _lockButtons.Children.Clear();
        if (!locked || byServer) return;
        var item = _state.CurrentLibraryItem;
        _lockText.Text = reason switch
        {
            EditLockReason.Protected => LibraryStrings.Library_Lock_Protected,
            EditLockReason.NotCheckedOut => string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Lock_NotCheckedOut, item?.Path),
            EditLockReason.CheckedOutByOther => string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Lock_ByOther, item?.Path, item?.CheckOut?.User,
                item?.CheckOut?.Machine, item?.CheckOut is { } c ? LibraryCommand.Local(c.Time) : ""),
            _ => string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Lock_Operator, Modes.Name(_state.OperatorMode)),
        };
        if (reason == EditLockReason.Protected)
            _lockButtons.Children.Add(BannerButton("\ue8d7", LibraryStrings.Library_Unlock_Button, () => Ui.Run(_state, () => LibraryDialogs.UnlockAsync(this, _state), LibraryStrings.Library_Unlock_Button)));
        if (reason == EditLockReason.NotCheckedOut && OperatorRules.CanSave(_state.OperatorMode))
            _lockButtons.Children.Add(BannerButton("\ue72e", LibraryStrings.Library_Ui_CheckOut, _state.CheckOutCurrent));
        if (reason is EditLockReason.NotCheckedOut or EditLockReason.CheckedOutByOther)
            _lockButtons.Children.Add(BannerButton("\ue72c", LibraryStrings.Library_Ui_Refresh, _state.RefreshLibraryItem));
        _lockButtons.Children.Add(BannerButton("\ue768", Strings.App_Nav_Print, () => _state.RequestPage("drucken")));
        if (_state.DocumentPath is not null && _state.CurrentServerDocument is null)
            _lockButtons.Children.Add(BannerButton("\ue71b", LibraryStrings.Library_Ui_Shortcut, CreatePrintShortcut));
    }

    /// <summary>Baut das Menü „Schutz und Bibliothek“ für den aktuellen Zustand.</summary>
    internal void FillLibraryMenu()
    {
        var menu = (MenuFlyout)_libraryMenu.Flyout!;
        menu.Items.Clear();
        bool protectedDoc = _state.Document.Protection is not null;
        bool canSave = OperatorRules.CanSave(_state.OperatorMode);
        if (canSave)
            menu.Items.Add(MenuItem(protectedDoc ? LibraryStrings.Library_Protect_Change : LibraryStrings.Library_Protect_Menu, () => Ui.Run(_state, async () =>
            {
                if (await LibraryDialogs.AskNewPasswordAsync(this) is { } password) _state.Protect(password);
            }, LibraryStrings.Library_Protect_Menu)));
        if (protectedDoc && canSave) menu.Items.Add(MenuItem(LibraryStrings.Library_Unprotect_Menu, _state.Unprotect));
        if (protectedDoc) menu.Items.Add(MenuItem(LibraryStrings.Library_Relock_Menu, _state.Relock));
        if (_state.CurrentLibraryItem is { } item && canSave)
        {
            menu.Items.Add(new Separator());
            if (item.CheckOut is null) menu.Items.Add(MenuItem(LibraryStrings.Library_Ui_CheckOut, _state.CheckOutCurrent));
            if (item.Mine)
            {
                menu.Items.Add(MenuItem(LibraryStrings.Library_Ui_CheckIn + "…", () => Ui.Run(_state, CheckInCurrentAsync, LibraryStrings.Library_Ui_CheckIn)));
                menu.Items.Add(MenuItem(LibraryStrings.Library_Ui_Discard, _state.DiscardCheckOutCurrent));
            }
        }
        FillServerMenu(menu);
        menu.Items.Add(new Separator());
        if (_state.DocumentPath is not null && _state.CurrentServerDocument is null) menu.Items.Add(MenuItem(LibraryStrings.Library_Ui_Shortcut, CreatePrintShortcut));
        menu.Items.Add(MenuItem(LibraryStrings.Library_Designer_OpenLibrary, () => _state.RequestPage("bibliothek")));
    }

    /// <summary>Einchecken der offenen Vorlage mit Kommentar (UI-176, UI-936).</summary>
    internal async Task CheckInCurrentAsync()
    {
        if (_state.CurrentLibraryItem is not { } item) return;
        var comment = await LibraryDialogs.AskTextAsync(this, LibraryStrings.Library_Ui_CheckInTitle, LibraryStrings.Library_Ui_Comment,
            string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Ui_CheckInInfo, item.Path, item.Library.User.Name));
        if (comment is not null) _state.CheckInCurrent(comment);
    }

    /// <summary>„Verknüpfung zum Drucken erstellen“ für das offene, gespeicherte Etikett.</summary>
    internal void CreatePrintShortcut()
    {
        if (_state.DocumentPath is not { } path)
        {
            _state.Report(NoticeKind.Warning, LibraryStrings.Library_Shortcut_SaveFirst);
            return;
        }
        if (_state.CurrentServerDocument is not null)
        {
            _state.Report(NoticeKind.Warning, ServerStrings.Server_NoShortcut);
            return;
        }
        try
        {
            var target = ShortcutWriter.Create(path, ShortcutFolder, ShortcutWriter.Executable, PrintShortcut.ForThisSystem);
            _state.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Shortcut_Created, target));
        }
        catch (IOException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
        }
    }

    private static MenuItem MenuItem(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    private static Button BannerButton(string glyph, string text, Action click)
    {
        var button = Options.OptionsBuilder.Button(glyph, text, click);
        button.Tag = text;
        Avalonia.Automation.AutomationProperties.SetName(button, text);
        return button;
    }
}
