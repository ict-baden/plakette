// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Production;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Options;

namespace Plakette.UI.Production;

/// <summary>
/// Abschnitt „Produktion und Automatisierung“ der Seite Einstellungen (B19, Kapitel 14 UI-855, NL-179): Druckprotokoll,
/// Werte für Nachdrucke, Begründung, Freigabesperre, Vier-Augen-Prinzip, Nur-lesen, Hotfolder und lokale Druck-API.
/// Alles wirkt sofort; eine Richtlinie auf <c>production</c> sperrt den ganzen Abschnitt.
/// </summary>
internal static class ProductionOptions
{
    private const string Lock = nameof(PlaketteSettings.Production);

    /// <summary>Baut den Abschnitt in <paramref name="b"/>.</summary>
    public static void Build(AppState state, OptionsBuilder b)
    {
        b.Section("production", ProductionStrings.Production_Options_Section, "print");
        b.Note(ProductionStrings.Production_Options_Note);
        Toggle(b, "LogEnabled", ProductionStrings.Production_Options_LogEnabled, ProductionStrings.Production_Options_LogEnabledDesc,
            p => p.LogEnabled, (p, v) => p with { LogEnabled = v });
        Toggle(b, "StoreValues", ProductionStrings.Production_Options_StoreValues, ProductionStrings.Production_Options_StoreValuesDesc,
            p => p.StoreValues, (p, v) => p with { StoreValues = v });
        Toggle(b, "ReprintReasonRequired", ProductionStrings.Production_Options_Reason, ProductionStrings.Production_Options_ReasonDesc,
            p => p.ReprintReasonRequired, (p, v) => p with { ReprintReasonRequired = v });
        Toggle(b, "ApprovalLock", ProductionStrings.Production_Options_ApprovalLock, ProductionStrings.Production_Options_ApprovalLockDesc,
            p => p.ApprovalLock, (p, v) => p with { ApprovalLock = v });
        Toggle(b, "FourEyes", ProductionStrings.Production_Options_FourEyes, ProductionStrings.Production_Options_FourEyesDesc,
            p => p.FourEyes, (p, v) => p with { FourEyes = v });
        Toggle(b, "ReadOnly", ProductionStrings.Production_Options_ReadOnly, ProductionStrings.Production_Options_ReadOnlyDesc,
            p => p.ReadOnly, (p, v) => p with { ReadOnly = v });
        LogFolder(state, b);
        b.Card("\ue8fd", ProductionStrings.Production_Options_ApprovalList, ProductionStrings.Production_Options_ApprovalListDesc,
            b.Text("Production.ApprovalListPath", s => s.Production.ApprovalListPath, (s, v) => With(s, p => p with { ApprovalListPath = v.Trim() }),
                ProductionStrings.Production_Options_Default, 320), Lock);
        Hotfolders(state, b);
        Api(state, b);
    }

    private static PlaketteSettings With(PlaketteSettings s, Func<ProductionSettings, ProductionSettings> change) => s with { Production = change(s.Production) };

    private static void Toggle(OptionsBuilder b, string name, string header, string description, Func<ProductionSettings, bool> get, Func<ProductionSettings, bool, ProductionSettings> set) =>
        b.Card("\ue713", header, description, b.Toggle("Production." + name, s => get(s.Production), (s, v) => With(s, p => set(p, v))), Lock);

    private static void LogFolder(AppState state, OptionsBuilder b)
    {
        var choose = OptionsBuilder.Button("\ue838", PageStrings.Page_Settings_FolderChoose, () => Ui.Run(state, async () =>
        {
            if (await state.PickFolderAsync() is { } folder) state.UpdateSettings(s => With(s, p => p with { LogFolder = folder }));
        }, Strings.App_Command_ChooseFolder));
        var reset = OptionsBuilder.Button("\ue72c", OptionsStrings.Options_Folder_Reset, () => state.UpdateSettings(s => With(s, p => p with { LogFolder = "" })));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(reset);
        buttons.Children.Add(choose);
        var card = b.Card("\ue838", ProductionStrings.Production_Options_LogFolder, null, buttons, Lock);
        b.OnLoad(s =>
        {
            card.Description = s.Production.LogFolder.Length == 0
                ? string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Options_DefaultFolder, ProductionSettings.DefaultFolder)
                : s.Production.LogFolder;
            reset.IsVisible = s.Production.LogFolder.Length > 0;
        });
    }

    // ================= Hotfolder =================

    private static readonly (CommandFileFormat Format, string Label)[] Formats =
    [
        (CommandFileFormat.Auto, ProductionStrings.Production_Format_Auto), (CommandFileFormat.Csv, ProductionStrings.Production_Format_Csv),
        (CommandFileFormat.Json, ProductionStrings.Production_Format_Json), (CommandFileFormat.Xml, ProductionStrings.Production_Format_Xml),
        (CommandFileFormat.Job, ProductionStrings.Production_Format_Job), (CommandFileFormat.OracleXml, ProductionStrings.Production_Format_Oracle),
        (CommandFileFormat.SapXml, ProductionStrings.Production_Format_Sap), (CommandFileFormat.XmlRecords, ProductionStrings.Production_Format_XmlRecords),
        (CommandFileFormat.KeyValue, ProductionStrings.Production_Format_KeyValue),
    ];

    private static void Hotfolders(AppState state, OptionsBuilder b)
    {
        var list = new StackPanel { Spacing = 8, MinWidth = 520 };
        var add = OptionsBuilder.Button("\ue710", ProductionStrings.Production_Options_HotfolderAdd, () => state.UpdateSettings(s => With(s, p => p with
        {
            Hotfolders = [.. p.Hotfolders, new HotfolderDefinition { Name = string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Options_HotfolderName, p.Hotfolders.Count + 1) }],
        })));
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(list);
        panel.Children.Add(add);
        b.Group("", ProductionStrings.Production_Options_Hotfolders, ProductionStrings.Production_Options_HotfoldersDesc, panel, Lock);
        string built = "";
        b.OnLoad(s =>
        {
            string json = JsonSerializer.Serialize(s.Production.Hotfolders, ProductionLog.JsonOptions) + "|" + string.Join(",", s.Printers.Select(p => p.Id));
            if (json == built) return;
            built = json;
            list.Children.Clear();
            for (int i = 0; i < s.Production.Hotfolders.Count; i++) list.Children.Add(HotfolderCard(state, s, i));
            add.IsEnabled = !state.IsLocked(Lock);
        });
    }

    private static Border HotfolderCard(AppState state, PlaketteSettings settings, int index)
    {
        var h = settings.Production.Hotfolders[index];
        void Change(Func<HotfolderDefinition, HotfolderDefinition> change) => state.UpdateSettings(s => With(s, p =>
        {
            if (index >= p.Hotfolders.Count) return p;
            var list = p.Hotfolders.ToList();
            list[index] = change(list[index]);
            return p with { Hotfolders = list };
        }));

        var enabled = new CheckBox { Content = ProductionStrings.Production_Options_HotfolderEnabled, IsChecked = h.Enabled, Tag = "Production.Hotfolders.Enabled" };
        enabled.IsCheckedChanged += (_, _) => Change(x => x with { Enabled = enabled.IsChecked == true });
        var preview = new CheckBox { Content = ProductionStrings.Production_Options_HotfolderPreview, IsChecked = h.Preview, Tag = "Production.Hotfolders.Preview" };
        preview.IsCheckedChanged += (_, _) => Change(x => x with { Preview = preview.IsChecked == true });
        var format = new ComboBox { Width = 200, Tag = "Production.Hotfolders.Format" };
        foreach (var (value, label) in Formats) format.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        format.SelectedItem = format.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, h.Format));
        format.SelectionChanged += (_, _) =>
        {
            if (format.SelectedItem is ComboBoxItem { Tag: CommandFileFormat value }) Change(x => x with { Format = value });
        };
        var printer = new ComboBox { Width = 200, Tag = "Production.Hotfolders.Printer" };
        printer.Items.Add(new ComboBoxItem { Content = ProductionStrings.Production_Options_DefaultPrinter, Tag = "" });
        foreach (var p in settings.Printers) printer.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
        printer.SelectedItem = printer.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, h.Printer)
            || settings.Printers.Any(p => p.Id == (string?)i.Tag && p.Name.Equals(h.Printer, StringComparison.OrdinalIgnoreCase))) ?? printer.Items[0];
        printer.SelectionChanged += (_, _) =>
        {
            if (printer.SelectedItem is ComboBoxItem { Tag: string id }) Change(x => x with { Printer = id });
        };
        var remove = OptionsBuilder.Button("\ue74d", ProductionStrings.Production_Options_HotfolderRemove, () => state.UpdateSettings(s => With(s, p =>
            index < p.Hotfolders.Count ? p with { Hotfolders = p.Hotfolders.Where((_, i) => i != index).ToArray() } : p)));
        var choose = OptionsBuilder.Button("\ue838", PageStrings.Page_Settings_FolderChoose, () => Ui.Run(state, async () =>
        {
            if (await state.PickFolderAsync() is { } folder) Change(x => x with { Folder = folder });
        }, Strings.App_Command_ChooseFolder));

        var fields = OptionsBuilder.Row(
            (ProductionStrings.Production_Options_HotfolderNameLabel, Field(h.Name, v => Change(x => x with { Name = v }), "Production.Hotfolders.Name", 160)),
            (ProductionStrings.Production_Options_HotfolderFolder, Field(h.Folder, v => Change(x => x with { Folder = v }), "Production.Hotfolders.Folder", 260)),
            (ProductionStrings.Production_Options_HotfolderPattern, Field(h.Pattern, v => Change(x => x with { Pattern = v }), "Production.Hotfolders.Pattern", 100, "*.*")),
            (ProductionStrings.Production_Options_HotfolderFormat, format),
            (ProductionStrings.Production_Options_HotfolderTemplateFolder, Field(h.TemplateFolder, v => Change(x => x with { TemplateFolder = v }), "Production.Hotfolders.TemplateFolder", 260, ProductionStrings.Production_Options_HotfolderSameFolder)),
            (ProductionStrings.Production_Options_HotfolderTemplate, Field(h.DefaultTemplate, v => Change(x => x with { DefaultTemplate = v }), "Production.Hotfolders.DefaultTemplate", 200)),
            (ProductionStrings.Production_Options_HotfolderPrinter, printer));
        fields.HorizontalAlignment = HorizontalAlignment.Left;
        var flags = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 16, LineSpacing = 8 };
        flags.Children.Add(enabled);
        flags.Children.Add(preview);
        flags.Children.Add(choose);
        flags.Children.Add(remove);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = HotfolderInfo(h) };
        status.Classes.Add("caption");
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(fields);
        content.Children.Add(flags);
        content.Children.Add(status);
        var card = new Border { Child = content, Padding = new Thickness(12, 10), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) };
        card.SetResource(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        return card;
    }

    private static string HotfolderInfo(HotfolderDefinition h)
    {
        if (h.Folder.Length == 0) return ProductionStrings.Production_Options_HotfolderNoFolder;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Options_HotfolderInfo, h.ResolvedDoneFolder, h.ResolvedErrorFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ex.Message;
        }
    }

    private static TextBox Field(string value, Action<string> commit, string tag, double width, string? watermark = null)
    {
        var box = new TextBox { Text = value, Width = width, Tag = tag, PlaceholderText = watermark };
        string last = value;
        void Commit()
        {
            var text = box.Text ?? "";
            if (text == last) return;
            last = text;
            commit(text);
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
        };
        box.LostFocus += (_, _) => Commit();
        return box;
    }

    // ================= Druck-API =================

    private static void Api(AppState state, OptionsBuilder b)
    {
        static PlaketteSettings Api(PlaketteSettings s, Func<PrintApiSettings, PrintApiSettings> change) => With(s, p => p with { Api = change(p.Api) });
        b.Card("\ue71b", ProductionStrings.Production_Options_ApiEnabled, ProductionStrings.Production_Options_ApiEnabledDesc,
            b.Toggle("Production.Api.Enabled", s => s.Production.Api.Enabled, (s, v) => Api(s, a => a with { Enabled = v })), Lock);
        b.Card("\ue7f4", ProductionStrings.Production_Options_ApiBinding, ProductionStrings.Production_Options_ApiBindingDesc,
            b.Choice("Production.Api.Binding", [(ApiBinding.Localhost, ProductionStrings.Production_Api_BindingLocal), (ApiBinding.Lan, ProductionStrings.Production_Api_BindingLan)],
                s => s.Production.Api.Binding, (s, v) => Api(s, a => a with { Binding = v }), 260), Lock);
        b.Card("\ue713", ProductionStrings.Production_Options_ApiPort, null,
            b.Number("Production.Api.Port", 1024, 65535, 1, "0", null, s => s.Production.Api.Port, (s, v) => Api(s, a => a with { Port = (int)Math.Round(v) })), Lock);
        b.Card("\ue838", ProductionStrings.Production_Options_ApiTemplates, ProductionStrings.Production_Options_ApiTemplatesDesc,
            b.Text("Production.Api.TemplateFolder", s => s.Production.Api.TemplateFolder, (s, v) => Api(s, a => a with { TemplateFolder = v.Trim() }),
                ProductionStrings.Production_Options_ApiTemplatesRequired, 320), Lock);
        // SEC-012: HTTPS mit Zertifikat; unverschlüsselt im LAN nur ausdrücklich
        b.Card("\ue8d7", ProductionStrings.Production_Options_ApiCertificate, ProductionStrings.Production_Options_ApiCertificateDesc,
            b.Text("Production.Api.CertificateFile", s => s.Production.Api.CertificateFile, (s, v) => Api(s, a => a with { CertificateFile = v.Trim() }), "", 320), Lock);
        b.Card("\ue7ba", ProductionStrings.Production_Options_ApiInsecure, ProductionStrings.Production_Options_ApiInsecureDesc,
            b.Toggle("Production.Api.AllowUnencryptedLan", s => s.Production.Api.AllowUnencryptedLan, (s, v) => Api(s, a => a with { AllowUnencryptedLan = v })), Lock);
        b.Card("\ue7ef", ProductionStrings.Production_Options_ApiClients, ProductionStrings.Production_Options_ApiClientsDesc,
            b.Text("Production.Api.AllowedClients", s => s.Production.Api.AllowedClients, (s, v) => Api(s, a => a with { AllowedClients = v.Trim() }), "", 320), Lock);

        var shown = new TextBox { IsReadOnly = true, Width = 360, IsVisible = false, Tag = "Production.Api.Token" };
        var copy = OptionsBuilder.Button("\ue8c8", ProductionStrings.Production_Options_ApiCopy, () => Ui.Run(state, async () =>
        {
            if (TopLevel.GetTopLevel(shown)?.Clipboard is { } clipboard && shown.Text is { Length: > 0 } text) await clipboard.SetTextAsync(text);
        }, ProductionStrings.Production_Options_ApiCopy));
        copy.IsVisible = false;
        var create = OptionsBuilder.Button("\ue8d7", ProductionStrings.Production_Options_ApiNewToken, () =>
        {
            string token = ApiToken.Create();
            state.UpdateSettings(s => Api(s, a => a with { TokenHash = ApiToken.Hash(token) }));
            shown.Text = token;
            shown.IsVisible = copy.IsVisible = true;
            state.Report(NoticeKind.Success, ProductionStrings.Production_Options_ApiTokenShown);
        });
        var panel = new StackPanel { Spacing = 8 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(create);
        row.Children.Add(copy);
        panel.Children.Add(row);
        panel.Children.Add(shown);
        var group = b.Group("", ProductionStrings.Production_Options_ApiToken, null, panel, Lock);
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap };
        description.Classes.Add("caption");
        panel.Children.Insert(0, description);
        b.OnLoad(s => description.Text = ApiToken.IsHash(s.Production.Api.TokenHash)
            ? ProductionStrings.Production_Options_ApiTokenSet
            : ProductionStrings.Production_Options_ApiTokenMissing);
    }
}
