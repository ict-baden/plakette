// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Devices;
using Plakette.Core.Devices.Discovery;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Devices.Serial;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Devices;
using Plakette.UI.Printers;

namespace Plakette.UI.Pages;

/// <summary>
/// B17: Druckwege auf der Seite Drucker – Sprache und Familie je Drucker, Abfrage, Treibereigenschaften, TLS mit
/// gepinntem Zertifikat; Druckersuche im Netz (Port 9100, mDNS/SNMP nur nach Zustimmung), serielle und
/// Bluetooth-Drucker (über ihre serielle Verbindung), Druckergruppen.
/// </summary>
public partial class PrintersPage
{
    private StackPanel _discoveryResults = null!;
    private Button _discoverButton = null!;
    private TextBlock _discoveryStatus = null!;
    private CheckBox _mdnsBox = null!, _snmpBox = null!;
    private ComboBox _serialPortBox = null!, _serialBaudBox = null!;
    private TextBox _groupNameBox = null!;
    private StackPanel _groupMembers = null!;
    private ComboBox _groupModeBox = null!;

    /// <summary>Serielle Ports (Tests: Simulator).</summary>
    internal ISerialPorts SerialPorts { get; set; } = SystemSerialPorts.Instance;

    /// <summary>Bestätigung des Fingerabdrucks vor dem Pinnen; true = übernehmen. Tests ersetzen sie.</summary>
    internal Func<PrinterDefinition, string, Task<bool>> ConfirmFingerprint { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Die Adressen, die die Suche durchsucht; null = die eigenen Netze (Tests: nur der eigene Rechner).</summary>
    internal IReadOnlyList<System.Net.IPAddress>? DiscoveryAddresses { get; set; }

    /// <summary>Port der Suche (Tests: Simulator).</summary>
    internal int DiscoveryPort { get; set; } = NetworkTransport.DefaultPort;

    /// <summary>SNMP-Port der Suche (Tests: Simulator).</summary>
    internal int DiscoverySnmpPort { get; set; } = 161;

    /// <summary>Wartezeit je SNMP-Anfrage der Suche (Tests: länger).</summary>
    internal TimeSpan DiscoverySnmpTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Die Treffer der letzten Suche.</summary>
    internal IReadOnlyList<DiscoveredPrinter> Discovered { get; private set; } = [];

    private void InitDevices()
    {
        if (_state is not null)
            ConfirmFingerprint = (printer, fingerprint) => Dialogs.ConfirmAsync(this, DeviceStrings.Device_Ui_TlsConfirmTitle,
                DeviceUi.Format(DeviceStrings.Device_Ui_TlsConfirm, printer.Name, Grouped(fingerprint)));
        DeviceCards.Children.Add(DiscoveryCard());
        DeviceCards.Children.Add(SerialCard());
        DeviceCards.Children.Add(GroupCard());
    }

    private void WireDevice(PrinterCard card)
    {
        // Spezifikation 0.3 §4.2: ein Datei-Drucker mit der Endung der alten Sprache bekommt die der neuen
        card.LanguageChosen += (c, language) => Change(c.PrinterId, p => PrinterSetup.WithLanguage(p, language));
        card.ProfileChosen += (c, id) => Change(c.PrinterId, p => p with { ProfileId = id });
        card.HeadsChosen += (c, heads) => Change(c.PrinterId, p => p with
        {
            Heads = heads,
            HeadWidthMm = heads > 1 ? PrinterProfiles.For(p).MaxPrintWidthMm : null,
        });
        card.QueryRequested += c => Ui.Run(_state, () => QueryAsync(c), DeviceStrings.Device_Ui_Query);
        card.DriverRequested += c => ShowDriver(c);
        card.TlsRequested += c => Ui.Run(_state, () => ToggleTlsAsync(c), DeviceStrings.Device_Ui_TlsOn);
        // Einrichtung durch die KI: geladene Rolle merken
        card.LoadedMediaChosen += (c, media) => Change(c.PrinterId, p => p with { LoadedMedia = media });
        // Spezifikation 0.3 §7 C17: Brother P-touch direkt über USB
        WirePtUsb(card);
    }

    private void Change(string id, Func<PrinterDefinition, PrinterDefinition> change) =>
        _state.UpdateSettings(s => s with { Printers = s.Printers.Select(p => p.Id == id ? change(p) : p).ToArray() });

    /// <summary>
    /// Sprache und Profil eines neuen Druckers (DR-026, DR-027, DR-033, DR-045; Spezifikation 0.3 §7 C6 Nr. 7): eine
    /// Warteschlange nach ihrem Treiber über <see cref="LanguageSuggestion"/> (Sprachname im Treibernamen, sonst Hersteller,
    /// z. B. ein cab-Treiber → cab JScript, sonst Treiberwörter des Sprachkatalogs); alles andere und ein Treiber ohne Beleg → ZPL wie bisher. Raster für Büro- und
    /// Fremddrucker wählt der Anwender auf der Karte (ein falsches Raster würde ZPL-Drucker bremsen).
    /// </summary>
    private PrinterDefinition WithSuggestion(PrinterDefinition printer)
    {
        if (printer.Kind != PrinterKind.System) return printer with { Language = PrinterLanguage.Zpl };
        string? driver = null, model = null, port = null;
        try
        {
            var info = (_state.Platform().Printers as IPrinterDriverSettings)?.DriverInfo(printer.Address);
            driver = info?.DriverName;
            model = info?.Model;
            port = info?.Port;
            if (driver is null && QueueBox.SelectedItem is ComboBoxItem { Tag: SystemPrinter queue } && queue.Name == printer.Address) driver = queue.Description;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning($"Plakette: Treiber von „{printer.Address}“ nicht lesbar: {ex.Message}");
        }
        // Mit der Geräteadresse der Warteschlange (CUPS: usb://Hersteller/Modell): ein geliehener Treiber (z. B. der
        // Zebra-Treiber von CUPS für einen Xprinter) zählt dann nicht als Beleg
        var suggestion = new LocalPrinter(printer.Address, port, null, driver, model, false).Suggestion;
        return printer with { Language = suggestion.Language, ProfileId = suggestion.ProfileId };
    }

    /// <summary>Fragt einen Netzwerkdrucker ab und merkt sich seine geladenen Schriften (Schriftliste).</summary>
    internal async Task QueryAsync(PrinterCard card)
    {
        if (PrinterSetup.Find(_state.Settings, card.PrinterId) is not { } printer) return;
        // Spezifikation 0.3 §7 C17: P-touch an einer Warteschlange über USB
        if (await QueryPtUsbAsync(card, printer)) return;
        card.ShowReport(DeviceStrings.Device_Ui_Querying, false);
        try
        {
            var report = await PrinterQuery.QueryAsync(printer, CancellationToken.None);
            // Fehlerfarbe nur ohne Antwort; ein bereiter Drucker einer anderen Sprache (Spezifikation 0.3 §4.5) ist kein Fehler
            card.ShowReport(DeviceUi.Report(report), !report.Answered);
            if (report.IsZpl && !report.Fonts.SequenceEqual(printer.Fonts)) Change(printer.Id, p => p with { Fonts = report.Fonts.ToArray() });
            if (report.Identity?.Dpi is { } dpi && Units.SupportedDpi.Contains(dpi) && dpi != printer.Dpi)
                _state.Report(NoticeKind.Warning, DeviceUi.Format(DeviceStrings.Device_Ui_QueryDpi, printer.Name, dpi, printer.Dpi));
        }
        catch (IOException ex)
        {
            card.ShowReport(ex.Message, true);
        }
    }

    /// <summary>
    /// Druckereigenschaften des Systems: unter Windows der Dialog des Treibers; unter macOS und Linux (CUPS) die
    /// Weboberfläche nur, wenn sie läuft, sonst die Angaben der Warteschlange mit dem Weg zu den Systemeinstellungen
    /// (<see cref="SystemPrinterSettings"/>) – nie die Fehlerseite „Web Interface is Disabled“.
    /// </summary>
    private void ShowDriver(PrinterCard card)
    {
        if (PrinterSetup.Find(_state.Settings, card.PrinterId) is not { Kind: PrinterKind.System } printer) return;
        var driver = _state.Platform().Printers as IPrinterDriverSettings;
        if (driver is { HasDialog: true })
        {
            if (!driver.ShowPrinterProperties(printer.Address, DeviceUi.OwnerHandle(this)))
                _state.Report(NoticeKind.Warning, DeviceUi.Format(DeviceStrings.Device_Ui_DriverUnavailable, printer.Name));
            return;
        }
        Ui.Run(_state, () => SystemPrinterSettings.ShowAsync(this, _state, driver, printer.Name, printer.Address, OperatingSystem.IsMacOS()),
            DeviceStrings.Device_Ui_SystemSettings);
    }

    /// <summary>TLS ein: Fingerabdruck holen, bestätigen lassen, pinnen. TLS aus: Pin entfernen.</summary>
    internal async Task ToggleTlsAsync(PrinterCard card)
    {
        if (PrinterSetup.Find(_state.Settings, card.PrinterId) is not { Kind: PrinterKind.Network } printer) return;
        if (printer.CertificateSha256 is not null)
        {
            Change(printer.Id, p => p with { CertificateSha256 = null });
            return;
        }
        try
        {
            var fingerprint = await TlsTransport.FetchFingerprintAsync(printer.Address, CancellationToken.None);
            if (!await ConfirmFingerprint(printer, fingerprint)) return;
            Change(printer.Id, p => p with { CertificateSha256 = fingerprint });
            _state.Report(NoticeKind.Success, DeviceUi.Format(DeviceStrings.Device_Ui_TlsPinned, Grouped(fingerprint)));
        }
        catch (IOException ex)
        {
            card.ShowReport(ex.Message, true);
        }
    }

    private static string Grouped(string fingerprint) =>
        string.Join(":", Enumerable.Range(0, fingerprint.Length / 2).Select(i => fingerprint.Substring(i * 2, 2)));

    // ================= Suche im Netz =================

    private Border DiscoveryCard()
    {
        _discoverButton = new Button { Content = DeviceStrings.Device_Ui_Discover, Margin = new Thickness(0, 10, 0, 0) };
        _discoverButton.Click += (_, _) => Ui.Run(_state, DiscoverAsync, DeviceStrings.Device_Ui_Discover);
        _mdnsBox = new CheckBox { Content = DeviceStrings.Device_Ui_DiscoverMdns, IsChecked = _state.Settings.DiscoveryMdns };
        _snmpBox = new CheckBox { Content = DeviceStrings.Device_Ui_DiscoverSnmp, IsChecked = _state.Settings.DiscoverySnmp };
        _mdnsBox.IsCheckedChanged += (_, _) => _state.UpdateSettings(s => s with { DiscoveryMdns = _mdnsBox.IsChecked == true });
        _snmpBox.IsCheckedChanged += (_, _) => _state.UpdateSettings(s => s with { DiscoverySnmp = _snmpBox.IsChecked == true });
        _discoveryStatus = new TextBlock { Classes = { "caption" }, FontSize = 13, Margin = new Thickness(0, 8, 0, 0), IsVisible = false, TextWrapping = TextWrapping.Wrap };
        _discoveryResults = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        return Card("", DeviceStrings.Device_Ui_DiscoverTitle, DeviceStrings.Device_Ui_DiscoverText,
            new StackPanel { Children = { IdentityRule(), _mdnsBox, _snmpBox, _discoverButton, _discoveryStatus, _discoveryResults } });
    }

    /// <summary>SEC-043 (Spezifikation 0.3 §7 C6 Nr. 6): Hinweis, dass <c>~HI</c> nur an Geräte mit einem Beleg auf ZPL geht.</summary>
    private static TextBlock IdentityRule() => new()
    {
        Text = DiscoveryStrings.Discovery_Ui_IdentityRule,
        Classes = { "caption" },
        Margin = new Thickness(0, 6, 0, 2),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>Sucht Drucker im Netz und zeigt jeden mit „Hinzufügen“.</summary>
    internal async Task DiscoverAsync()
    {
        _discoverButton.IsEnabled = false;
        _discoveryResults.Children.Clear();
        _discoveryStatus.Text = DeviceStrings.Device_Ui_Discovering;
        _discoveryStatus.IsVisible = true;
        try
        {
            var settings = _state.Settings;
            var options = new DiscoveryOptions
            {
                Addresses = DiscoveryAddresses,
                Port = DiscoveryPort,
                UseMdns = settings.DiscoveryMdns,
                UseSnmp = settings.DiscoverySnmp,
                SnmpCommunity = settings.SnmpCommunity,
                SnmpPort = DiscoverySnmpPort,
                SnmpTimeout = DiscoverySnmpTimeout,
            };
            Discovered = await Task.Run(() => PrinterDiscovery.DiscoverAsync(options, null, CancellationToken.None));
            foreach (var printer in Discovered) _discoveryResults.Children.Add(ResultRow(printer));
            _discoveryStatus.Text = Discovered.Count == 0 ? DeviceStrings.Device_Ui_DiscoverNone : DeviceUi.Format(DeviceStrings.Device_Ui_DiscoverFound, Discovered.Count);
        }
        finally
        {
            _discoverButton.IsEnabled = true;
        }
    }

    private Grid ResultRow(DiscoveredPrinter printer)
    {
        // Spezifikation 0.3 §7 C6 Nr. 7: Vorschlag mit Begründung; ohne ~HI ein Hinweis, für bestehende Drucker nur ein Hinweis
        var suggestion = printer.Suggestion;
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = printer.Name ?? printer.Model ?? printer.Host, Classes = { "body" } },
                new TextBlock { Text = string.Join(" · ", new[] { printer.Address, printer.Model }.Where(t => !string.IsNullOrEmpty(t))), Classes = { "caption" } },
                new TextBlock
                {
                    Text = DeviceUi.Format(DiscoveryStrings.Discovery_Ui_Suggestion, LanguageSuggestion.DisplayName(suggestion), suggestion.Reason),
                    Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Tag = SuggestionTag,
                },
            },
        };
        // SEC-043: ohne Beleg ging kein ~HI hinaus – mit mDNS bzw. SNMP gäbe es vielleicht einen; der Hinweis nennt nur
        // den Schalter, der aus ist
        if (!printer.Evidence.ZplQueried && suggestion.ReasonCode == LanguageSuggestion.ReasonNone
            && NotQueriedHint(_state.Settings.DiscoveryMdns, _state.Settings.DiscoverySnmp) is { } hint)
            text.Children.Add(new TextBlock { Text = hint, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Tag = NotQueriedTag });
        if (PrinterSetup.FindSameTarget(_state.Settings, PrinterKind.Network, printer.Address) is { } existing)
            text.Children.Add(new TextBlock { Text = DeviceUi.Format(DiscoveryStrings.Discovery_Ui_AlreadySetUp, existing.Name), Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Tag = AlreadySetUpTag });
        var add = new Button { Content = PrinterStrings.Printers_Add, VerticalAlignment = VerticalAlignment.Center };
        add.Click += (_, _) => AddDiscovered(printer);
        Grid.SetColumn(add, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 4), Children = { text, add }, Tag = printer };
    }

    /// <summary>
    /// Hinweis „Kennung nicht abgefragt“ (SEC-043) mit dem Schalter, der aus ist: beide aus → mDNS oder SNMP, nur einer aus
    /// → dieser; beide an → kein Hinweis (null).
    /// </summary>
    internal static string? NotQueriedHint(bool mdns, bool snmp) => (mdns, snmp) switch
    {
        (false, false) => DiscoveryStrings.Discovery_Ui_NotQueried,
        (false, true) => DiscoveryStrings.Discovery_Ui_NotQueriedMdns,
        (true, false) => DiscoveryStrings.Discovery_Ui_NotQueriedSnmp,
        _ => null,
    };

    /// <summary>Markierung der Zeile mit dem Vorschlag (Tests).</summary>
    internal const string SuggestionTag = "suggestion", NotQueriedTag = "notQueried", AlreadySetUpTag = "alreadySetUp";

    /// <summary>Die Ergebniszeilen der letzten Suche (Tests).</summary>
    internal IReadOnlyList<Grid> DiscoveryRows => _discoveryResults.Children.OfType<Grid>().ToList();

    /// <summary>
    /// „Hinzufügen“ eines gefundenen Druckers: übernimmt die vorgeschlagene Sprache und das Profil (Spezifikation 0.3 §7 C6
    /// Nr. 7); ein schon eingerichteter Drucker bleibt unverändert (Meldung „schon eingerichtet“).
    /// </summary>
    internal bool AddDiscovered(DiscoveredPrinter printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        var suggestion = printer.Suggestion;
        return AddPrinter(PrinterKind.Network, printer.Address, printer.Name ?? printer.Model,
            p => p with { Language = suggestion.Language, ProfileId = suggestion.ProfileId });
    }

    // ================= Seriell, Bluetooth =================

    private Border SerialCard()
    {
        _serialPortBox = new ComboBox { Width = 200, PlaceholderText = DeviceStrings.Device_Ui_SerialPort };
        foreach (var name in SafeNames()) _serialPortBox.Items.Add(name);
        if (_serialPortBox.Items.Count > 0) _serialPortBox.SelectedIndex = 0;
        Avalonia.Automation.AutomationProperties.SetName(_serialPortBox, DeviceStrings.Device_Ui_SerialPort);
        _serialBaudBox = new ComboBox { Width = 120 };
        foreach (var baud in SerialPortSettings.CommonBaudRates) _serialBaudBox.Items.Add(baud);
        _serialBaudBox.SelectedItem = 9600;
        Avalonia.Automation.AutomationProperties.SetName(_serialBaudBox, DeviceStrings.Device_Ui_SerialBaud);
        var add = new Button { Content = PrinterStrings.Printers_Add };
        add.Click += (_, _) => AddSerial();
        // Umbrechend: bei schmalem Fenster rückt „Hinzufügen“ in die nächste Zeile statt über den Rand
        return Card("", DeviceStrings.Device_Ui_SerialTitle, DeviceStrings.Device_Ui_SerialText,
            new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _serialPortBox, _serialBaudBox, add } });
    }

    private IReadOnlyList<string> SafeNames()
    {
        try
        {
            return SerialPorts.Names();
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Legt einen seriellen Drucker an (8 Datenbits, keine Parität, 1 Stoppbit).</summary>
    internal bool AddSerial()
    {
        if (_serialPortBox.SelectedItem is not string port || _serialBaudBox.SelectedItem is not int baud)
        {
            _state.Report(NoticeKind.Warning, DeviceStrings.Device_Serial_NoPort);
            return false;
        }
        var settings = new SerialPortSettings { PortName = port, BaudRate = baud };
        return AddPrinter(PrinterKind.Serial, settings.ToAddress(), port);
    }

    // ================= Gruppen =================

    private Border GroupCard()
    {
        _groupNameBox = new TextBox { Width = 220, PlaceholderText = DeviceStrings.Device_Ui_GroupName };
        Avalonia.Automation.AutomationProperties.SetName(_groupNameBox, DeviceStrings.Device_Ui_GroupName);
        _groupModeBox = new ComboBox { Width = 220 };
        _groupModeBox.Items.Add(new ComboBoxItem { Content = DeviceStrings.Device_Ui_GroupFailover, Tag = PrinterGroupMode.Failover });
        _groupModeBox.Items.Add(new ComboBoxItem { Content = DeviceStrings.Device_Ui_GroupRoundRobin, Tag = PrinterGroupMode.RoundRobin });
        _groupModeBox.SelectedIndex = 0;
        _groupMembers = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var add = new Button { Content = PrinterStrings.Printers_Add };
        add.Click += (_, _) => AddGroup();
        if (_state is not null)
        {
            this.WhileAttached(() => _state.SettingsChanged += RefreshMembers, () => _state.SettingsChanged -= RefreshMembers);
            RefreshMembers(_state.Settings, _state.Settings);
        }
        return Card("", DeviceStrings.Device_Ui_GroupTitle, DeviceStrings.Device_Ui_GroupText, new StackPanel
        {
            Children =
            {
                new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _groupNameBox, _groupModeBox, add } },
                _groupMembers,
            },
        });
    }

    private void RefreshMembers(PlaketteSettings old, PlaketteSettings now)
    {
        var checkedIds = _groupMembers.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToHashSet();
        _groupMembers.Children.Clear();
        foreach (var printer in now.Printers.Where(p => p.Kind != PrinterKind.Group))
            _groupMembers.Children.Add(new CheckBox { Content = printer.Name, Tag = printer.Id, IsChecked = checkedIds.Contains(printer.Id) });
    }

    /// <summary>Die Auswahl der Mitglieder (Tests).</summary>
    internal IReadOnlyList<CheckBox> GroupMemberBoxes => _groupMembers.Children.OfType<CheckBox>().ToList();

    /// <summary>Das Namensfeld der Gruppe (Tests).</summary>
    internal TextBox GroupNameBox => _groupNameBox;

    /// <summary>Legt eine Gruppe aus den gewählten Druckern an.</summary>
    internal bool AddGroup()
    {
        var members = _groupMembers.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToArray();
        var name = _groupNameBox.Text?.Trim() ?? "";
        if (members.Length == 0 || name.Length == 0)
        {
            _state.Report(NoticeKind.Warning, DeviceStrings.Device_Ui_GroupIncomplete);
            return false;
        }
        var mode = (_groupModeBox.SelectedItem as ComboBoxItem)?.Tag is PrinterGroupMode m ? m : PrinterGroupMode.Failover;
        if (!AddPrinter(PrinterKind.Group, "", name, p => p with { Members = members, GroupMode = mode })) return false;
        _groupNameBox.Text = "";
        return true;
    }

    private static Border Card(string glyph, string title, string text, Control body)
    {
        var icon = new TextBlock { Text = glyph, Classes = { "icon" }, FontSize = 18, Margin = new Thickness(2, 2, 18, 0), VerticalAlignment = VerticalAlignment.Top };
        var content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, Classes = { "body" } },
                new TextBlock { Text = text, Classes = { "caption" }, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap },
                body,
            },
        };
        Grid.SetColumn(content, 1);
        return new Border { Classes = { "card" }, Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { icon, content } } };
    }
}
