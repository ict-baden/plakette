// SPDX-License-Identifier: MIT
using Plakette.Core.Devices.Discovery;
using Plakette.Core.Devices.Profiles;
using Plakette.Core.Devices.Usb;
using Plakette.Core.Model;
using Plakette.Platform.Linux;

namespace Plakette.Tests.Platform;

/// <summary>
/// USB-Drucker ohne Warteschlange unter macOS und Linux: Auswertung von <c>lpinfo -v</c> und <c>lpstat -v</c>, Anlegen der
/// Warteschlange mit <c>lpadmin</c> (Raw unter Linux, Zebra-Treiber unter macOS, Passwortabfrage über <c>osascript</c>) und
/// der Sprachvorschlag nach Hersteller und Modell am USB – ohne CUPS, über einen nachgebauten Befehlsstarter.
/// </summary>
public sealed class CupsUsbTests
{
    private const string Lp = "/usr/bin/lp", Lpstat = "/usr/bin/lpstat", Lpinfo = "/usr/sbin/lpinfo", Lpadmin = "/usr/sbin/lpadmin", Osascript = "/usr/bin/osascript";
    private const string DtUri = "usb://MFLABEL/DT426B?serial=264A20C190343";

    // ---------- Reine Logik ----------

    [Fact]
    public void Geraeteadresse_liefert_Hersteller_und_Modell()
    {
        var device = UsbQueueDevice.FromUri(DtUri);
        Assert.NotNull(device);
        Assert.Equal("MFLABEL", device.Make);
        Assert.Equal("DT426B", device.Model);
        Assert.Equal("MFLABEL DT426B", device.Description);
        Assert.Equal("DT426B", device.SuggestQueueName());

        var spaced = UsbQueueDevice.FromUri("usb://Zebra%20Technologies/ZTC%20GK420d?serial=1");
        Assert.Equal("Zebra Technologies", spaced!.Make);
        Assert.Equal("ZTC GK420d", spaced.Model);
        Assert.Equal("ZTC_GK420d", spaced.SuggestQueueName());

        Assert.Null(UsbQueueDevice.FromUri("socket://10.0.0.5:9100"));
        Assert.Null(UsbQueueDevice.FromUri("usb://A/B'; rm -rf ~"));
        Assert.Null(UsbQueueDevice.FromUri(null));
    }

    [Fact]
    public void Gleiches_Geraet_trotz_Zusatz_in_der_Adresse()
    {
        Assert.True(UsbQueueDevice.SameDevice(DtUri, DtUri + "&interface=0"));
        Assert.True(UsbQueueDevice.SameDevice("usb://MFLABEL/DT426B", "usb://mflabel/dt426b"));
        Assert.False(UsbQueueDevice.SameDevice(DtUri, "usb://MFLABEL/DT426B?serial=ANDERS"));
    }

    [Fact]
    public void Lpinfo_und_lpstat_werden_ausgewertet()
    {
        var devices = CupsOutput.ParseUsbDevices("network ipp\ndirect " + DtUri + "\ndirect usb://Zebra/ZD421?serial=X1\nnetwork socket\ndirect " + DtUri + "\n");
        Assert.Equal(["MFLABEL DT426B", "Zebra ZD421"], devices.Select(d => d.Description));

        var queues = CupsOutput.ParseQueueDevices("device for DT426B: " + DtUri + "\ndevice for Buero: ipp://10.0.0.2/ipp/print\nkein Eintrag\n");
        Assert.Equal(DtUri, queues["DT426B"]);
        Assert.Equal("ipp://10.0.0.2/ipp/print", queues["Buero"]);
    }

    [Fact]
    public void Freier_Name_und_sichere_Befehlszeile()
    {
        Assert.Equal("DT426B", CupsOutput.FreeQueueName("DT426B", ["Buero"]));
        Assert.Equal("DT426B_2", CupsOutput.FreeQueueName("DT426B", ["dt426b"]));
        Assert.Equal("a_b", CupsOutput.FreeQueueName("a b", []));
        Assert.Equal("USB_Label_Printer", CupsOutput.FreeQueueName("///", []));

        var args = CupsOutput.QueueArguments("DT426B", DtUri, CupsPrinters.FallbackModel, "MFLABEL DT426B");
        Assert.Equal("lpadmin -p DT426B -E -v '" + DtUri + "' -m drv:///sample.drv/zebra.ppd -D 'MFLABEL DT426B' -o printer-is-shared=false",
            CupsOutput.ShellCommand("lpadmin", args));
        Assert.Throws<ArgumentException>(() => CupsOutput.ShellCommand("lpadmin", ["x'y"]));
        Assert.Throws<ArgumentException>(() => CupsOutput.AdministratorScript("echo \"x\""));
        Assert.Equal("do shell script \"lpadmin -p A\" with administrator privileges", CupsOutput.AdministratorScript("lpadmin -p A"));
    }

    // ---------- Liste ----------

    [Fact]
    public void Nur_Geraete_ohne_Warteschlange_werden_gelistet()
    {
        var runner = Runner();
        runner.Respond(Lpinfo, "--include-schemes", new CommandResult(0, "direct " + DtUri + "\ndirect usb://Zebra/ZD421?serial=X1\n", ""));
        runner.Respond(Lpstat, "-v", new CommandResult(0, "device for ZD421: usb://Zebra/ZD421?serial=X1\n", ""));
        var cups = new CupsPrinters("Linux", runner);

        var devices = cups.ListUsbDevicesWithoutQueue();

        Assert.Equal(["MFLABEL DT426B"], devices.Select(d => d.Description));
        Assert.True(cups.CanCreateQueues);
    }

    [Fact]
    public void Ohne_lpinfo_keine_Liste_und_kein_Anlegen()
    {
        var runner = Runner();
        runner.Executables.Remove("lpinfo");
        var cups = new CupsPrinters("Linux", runner);
        Assert.Empty(cups.ListUsbDevicesWithoutQueue());
        Assert.False(cups.CanCreateQueues);
    }

    [Theory]
    [InlineData("", "lpinfo: Forbidden", 1)]
    [InlineData("", "", 0)]
    public void Darf_nur_ein_Administrator_fragen_bleibt_die_Liste_ohne_Meldung_leer(string output, string error, int exitCode)
    {
        var runner = Runner();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "Buero\n", ""));
        runner.Respond(Lpinfo, "--include-schemes", new CommandResult(exitCode, output, error));
        var cups = new CupsPrinters("Linux", runner);

        Assert.Single(cups.List());
        Assert.Empty(cups.ListUsbDevicesWithoutQueue());
        Assert.Null(cups.UnsupportedReason);
        // Kurze Zeitgrenze: Die Zeilen sind nur ein Angebot
        Assert.True(Assert.Single(runner.Timeouts, t => t.FileName == Lpinfo).Timeout <= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Ohne_Antwort_von_lpstat_wird_nichts_angeboten()
    {
        var runner = Runner();
        runner.Respond(Lpinfo, "--include-schemes", new CommandResult(0, "direct " + DtUri + "\n", ""));
        runner.Respond(Lpstat, "-v", new CommandResult(-1, "", "", TimedOut: true));
        // Sonst bekäme ein schon eingerichteter Drucker eine zweite Warteschlange
        Assert.Empty(new CupsPrinters("Linux", runner).ListUsbDevicesWithoutQueue());
    }

    // ---------- Anlegen ----------

    [Theory]
    [InlineData("usb://MFLABEL/DT426B?serial=1'")]
    [InlineData("usb://MFLABEL/DT426B?serial=1\"")]
    [InlineData("usb://MFLABEL/DT426B;reboot")]
    [InlineData("usb://MFLABEL/DT426B`id`")]
    [InlineData("usb://MFLABEL/$(id)")]
    [InlineData("socket://127.0.0.1:9100")]
    public async Task Unsichere_Geraeteadresse_wird_abgelehnt_ohne_einen_Prozess_zu_starten(string uri)
    {
        var runner = Runner();
        var cups = new CupsPrinters("macOS", runner) { RawQueues = false, AskForAdministrator = true };

        var ex = await Assert.ThrowsAsync<IOException>(() => cups.CreateQueueAsync(new UsbQueueDevice(uri, "MFLABEL", "DT426B"), null, CancellationToken.None));

        Assert.Empty(runner.Calls);
        Assert.Contains("MFLABEL DT426B", ex.Message);
        // Kein halber Befehl fürs Terminal
        Assert.DoesNotContain("lpadmin", ex.Message);
        Assert.Empty(CupsOutput.ParseUsbDevices("direct " + uri));
    }

    [Fact]
    public async Task Ohne_Rechte_unter_Linux_nennt_die_Meldung_den_Raw_Befehl_mit_sudo()
    {
        var runner = Runner();
        runner.Respond(Lpadmin, "-p", new CommandResult(1, "", "lpadmin: Forbidden"));
        var cups = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<IOException>(() => cups.CreateQueueAsync(UsbQueueDevice.FromUri(DtUri)!, null, CancellationToken.None));

        Assert.Contains("sudo lpadmin -p DT426B -E -v '" + DtUri + "' -m raw", ex.Message);
        Assert.Single(runner.Calls, c => c.FileName == Lpadmin);
        Assert.DoesNotContain(runner.Calls, c => c.FileName == Osascript);
    }

    [Fact]
    public async Task Linux_legt_eine_Raw_Warteschlange_an()
    {
        var runner = Runner();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "DT426B\n", ""));
        var cups = new CupsPrinters("Linux", runner);

        var name = await cups.CreateQueueAsync(UsbQueueDevice.FromUri(DtUri)!, null, CancellationToken.None);

        Assert.Equal("DT426B_2", name);
        var call = Assert.Single(runner.Calls, c => c.FileName == Lpadmin);
        Assert.Equal(["-p", "DT426B_2", "-E", "-v", DtUri, "-m", "raw", "-D", "MFLABEL DT426B", "-o", "printer-is-shared=false"], call.Arguments);
    }

    [Fact]
    public async Task Ohne_Raw_Warteschlangen_der_Zebra_Treiber_von_CUPS()
    {
        var runner = Runner();
        runner.Respond(Lpadmin, "-p", new CommandResult(1, "", "lpadmin: Raw queues are no longer supported on macOS."), onlyWhen: a => a.Contains("raw"));
        var cups = new CupsPrinters("Linux", runner);

        var name = await cups.CreateQueueAsync(UsbQueueDevice.FromUri(DtUri)!, "Etiketten", CancellationToken.None);

        Assert.Equal("Etiketten", name);
        var models = runner.Calls.Where(c => c.FileName == Lpadmin).Select(c => c.Arguments[6]).ToList();
        Assert.Equal(["raw", CupsPrinters.FallbackModel], models);
    }

    [Fact]
    public async Task MacOS_nimmt_gleich_den_Treiber_und_fragt_ohne_Rechte_nach_dem_Passwort()
    {
        var runner = Runner();
        runner.Respond(Lpadmin, "-p", new CommandResult(1, "", "lpadmin: Forbidden"));
        var cups = new CupsPrinters("macOS", runner) { RawQueues = false, AskForAdministrator = true };

        var name = await cups.CreateQueueAsync(UsbQueueDevice.FromUri(DtUri)!, null, CancellationToken.None);

        Assert.Equal("DT426B", name);
        var admin = Assert.Single(runner.Calls, c => c.FileName == Lpadmin);
        Assert.Equal(CupsPrinters.FallbackModel, admin.Arguments[6]);
        var script = Assert.Single(runner.Calls, c => c.FileName == Osascript);
        Assert.Equal("-e", script.Arguments[0]);
        Assert.StartsWith("do shell script \"" + Lpadmin + " -p DT426B -E -v '" + DtUri + "' -m drv:///sample.drv/zebra.ppd", script.Arguments[1]);
        Assert.EndsWith("\" with administrator privileges", script.Arguments[1]);
    }

    [Fact]
    public async Task Abgebrochene_Passwortabfrage_bricht_ab()
    {
        var runner = Runner();
        runner.Respond(Lpadmin, "-p", new CommandResult(1, "", "lpadmin: Forbidden"));
        runner.Respond(Osascript, "-e", new CommandResult(1, "", "execution error: User canceled. (-128)"));
        var cups = new CupsPrinters("macOS", runner) { RawQueues = false, AskForAdministrator = true };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cups.CreateQueueAsync(UsbQueueDevice.FromUri(DtUri)!, null, CancellationToken.None));
    }

    [Fact]
    public async Task Fehler_nennt_den_Befehl_fuer_das_Terminal()
    {
        var runner = Runner();
        runner.Respond(Lpadmin, "-p", new CommandResult(1, "", "lpadmin: Bad device-uri"));
        var cups = new CupsPrinters("macOS", runner) { RawQueues = false, AskForAdministrator = true };

        var ex = await Assert.ThrowsAsync<IOException>(() => cups.CreateQueueAsync(UsbQueueDevice.FromUri(DtUri)!, null, CancellationToken.None));

        Assert.Contains("Bad device-uri", ex.Message);
        Assert.Contains("lpadmin -p DT426B", ex.Message);
        Assert.DoesNotContain(runner.Calls, c => c.FileName == Osascript);
    }

    // ---------- Sprachvorschlag ----------

    [Fact]
    public void Xprinter_am_USB_bekommt_TSPL()
    {
        var local = new LocalPrinter(null, null, null, null, null, false, UsbQueueDevice.FromUri(DtUri)) { CanCreateQueue = true };

        Assert.True(local.IsUsb);
        Assert.True(local.CanSetUp);
        Assert.Equal("Xprinter", local.Manufacturer);
        Assert.Equal(PrinterLanguage.Tspl, local.Suggestion.Language);
        Assert.Equal("tspl", local.Suggestion.ProfileId);
        Assert.Equal(LanguageSuggestion.ReasonManufacturer, local.Suggestion.ReasonCode);
        Assert.Equal(["Xprinter", "usb"], local.Suggestion.ReasonArgs);
    }

    [Theory]
    [InlineData("usb://HP/LaserJet%20M404?serial=1", true)]
    [InlineData("usb://Brother/HL-L2350DW?serial=1", true)]
    [InlineData("usb://MFLABEL/DT426B?serial=1", false)]
    [InlineData("usb://Zebra/ZD421?serial=1", false)]
    [InlineData("usb://Brother/QL-820NWB?serial=1", false)]
    public void Unbekannte_Sprache_wird_nicht_als_ZPL_ausgegeben(string uri, bool unknown) =>
        Assert.Equal(unknown, new LocalPrinter(null, null, null, null, null, false, UsbQueueDevice.FromUri(uri)).IsLanguageUnknown);

    [Fact]
    public void Ohne_Moeglichkeit_zum_Anlegen_nicht_einrichtbar()
    {
        var local = new LocalPrinter(null, null, null, null, null, false, UsbQueueDevice.FromUri(DtUri));
        Assert.False(local.CanSetUp);
    }

    [Fact]
    public void Geliehener_Zebra_Treiber_zaehlt_nicht()
    {
        // Warteschlange mit dem Zebra-Treiber von CUPS an einem Xprinter (der Weg unter macOS)
        var borrowed = new LocalPrinter("DT426B", DtUri, null, "Zebra ZPL Label Printer", "Zebra ZPL Label Printer", false);
        Assert.Equal(PrinterLanguage.Tspl, borrowed.Suggestion.Language);
        Assert.True(borrowed.IsUsb);

        // Ein echter Zebra-Drucker mit demselben Treiber bleibt bei ZPL
        var zebra = new LocalPrinter("ZD421", "usb://Zebra/ZD421?serial=X1", null, "Zebra ZPL Label Printer", "Zebra ZPL Label Printer", false);
        Assert.Equal(PrinterLanguage.Zpl, zebra.Suggestion.Language);

        // Ohne Geräteadresse gilt der Treiber wie bisher
        var plain = new LocalPrinter("Lager", "USB001", null, "Zebra ZPL Label Printer", null, false);
        Assert.Equal(PrinterLanguage.Zpl, plain.Suggestion.Language);
    }

    [Theory]
    [InlineData("Xprinter XP-DT426B", true)]
    [InlineData("MFLABEL", true)]
    [InlineData("MFLabel DT426B", true)]
    [InlineData("DT426B", false)]
    [InlineData("XPS Document Writer", false)]
    [InlineData("XP-80C", false)]
    public void Herstellertabelle_erkennt_Xprinter(string text, bool xprinter) =>
        Assert.Equal(xprinter, ManufacturerTable.ByText(text)?.Name == "Xprinter");

    // ---------- Hilfen ----------

    private static FakeRunner Runner()
    {
        var runner = new FakeRunner();
        runner.Executables["lp"] = Lp;
        runner.Executables["lpstat"] = Lpstat;
        runner.Executables["lpinfo"] = Lpinfo;
        runner.Executables["lpadmin"] = Lpadmin;
        runner.Executables["osascript"] = Osascript;
        return runner;
    }

    /// <summary>Nachgebauter Befehlsstarter: Antworten je Programm und erstem Argument (wahlweise nur bei passenden Argumenten).</summary>
    private sealed class FakeRunner : ICommandRunner
    {
        private readonly List<(string File, string First, Func<IReadOnlyList<string>, bool>? When, CommandResult Result)> _responses = [];

        public Dictionary<string, string> Executables { get; } = [];

        public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        public List<(string FileName, TimeSpan Timeout)> Timeouts { get; } = [];

        public void Respond(string file, string first, CommandResult result, Func<IReadOnlyList<string>, bool>? onlyWhen = null) =>
            _responses.Add((file, first, onlyWhen, result));

        public string? FindExecutable(string name) => Executables.GetValueOrDefault(name);

        public Task<CommandResult> RunAsync(string fileName, IReadOnlyList<string> arguments, byte[]? standardInput, TimeSpan timeout, CancellationToken ct)
        {
            var args = arguments.ToArray();
            lock (Calls)
            {
                Calls.Add((fileName, args));
                Timeouts.Add((fileName, timeout));
            }
            var first = args.Length > 0 ? args[0] : "";
            var match = _responses.LastOrDefault(r => r.File == fileName && r.First == first && (r.When is null || r.When(args)));
            return Task.FromResult(match.Result ?? new CommandResult(0, "", ""));
        }
    }
}
