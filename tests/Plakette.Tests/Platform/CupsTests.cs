// SPDX-License-Identifier: MIT
using System.ComponentModel;
using System.Text;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Platform.Linux;
using Plakette.Platform.MacOS;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Platform;

/// <summary>
/// CUPS über die Befehlszeile (Spezifikation §8): Argumente, Auswertung der lpstat-Ausgaben und Fehlerfälle – ohne CUPS,
/// über einen nachgebauten <see cref="ICommandRunner"/>.
/// </summary>
public sealed class CupsTests
{
    private const string Lp = "/usr/bin/lp";
    private const string Lpstat = "/usr/bin/lpstat";

    // ---------- Reine Logik ----------

    [Fact]
    public void Argumente_fuer_lp()
    {
        Assert.Equal(["-d", "Etikettendrucker", "-o", "raw", "-t", "Etikett 1"], CupsOutput.SendArguments("Etikettendrucker", "Etikett 1"));
        Assert.Equal(["-d", "Lager/etiketten", "-o", "raw", "-t", "a b"], CupsOutput.SendArguments("Lager/etiketten", "a\nb"));
        Assert.Equal(["-d", "Etikettendrucker", "-o", "raw"], CupsOutput.SendArguments("Etikettendrucker", " "));
        Assert.Equal(["-d", "Etikettendrucker", "-o", "raw"], CupsOutput.SendArguments("Etikettendrucker", null));
        // Sonderzeichen gehen unverändert als ein Argument durch – es gibt keine Shell
        Assert.Equal(["-d", "Etikettendrucker", "-o", "raw", "-t", "$(rm -rf ~); `x` 'y' \"z\""], CupsOutput.SendArguments("Etikettendrucker", "$(rm -rf ~); `x` 'y' \"z\""));
    }

    [Theory]
    [InlineData("Versand_203", true)]
    [InlineData("Lager/etiketten", true)]
    [InlineData("drucker-1", true)]
    [InlineData("", false)]
    [InlineData("-o", false)]
    [InlineData("a b", false)]
    [InlineData("a\tb", false)]
    [InlineData("a\nb", false)]
    [InlineData("a#b", false)]
    public void Namen_von_Warteschlangen(string name, bool valid)
    {
        Assert.Equal(valid, CupsOutput.IsValidQueueName(name));
    }

    [Fact]
    public void Liste_aus_lpstat_e()
    {
        var output = "Versand_203\nbuero\r\n\n  Lager/etiketten  \nVersand_203\nBuero\n";
        Assert.Equal(["Buero", "buero", "Lager/etiketten", "Versand_203"], CupsOutput.ParseDestinations(output));
        Assert.Empty(CupsOutput.ParseDestinations(""));
        Assert.Empty(CupsOutput.ParseDestinations("\n\n"));
    }

    [Theory]
    [InlineData("system default destination: Versand_203\n", "Versand_203")]
    [InlineData("system default destination: Lager/etiketten\r\n", "Lager/etiketten")]
    [InlineData("no system default destination\n", null)]
    [InlineData("Standardziel des Systems: Versand_203\n", "Versand_203")]
    [InlineData("Kein systemweites Standardziel\n", null)]
    [InlineData("", null)]
    [InlineData("system default destination: \n", null)]
    public void Standard_aus_lpstat_d(string output, string? expected)
    {
        Assert.Equal(expected, CupsOutput.ParseDefault(output));
    }

    [Fact]
    public void Meldungen_in_einer_Zeile()
    {
        Assert.Null(CupsOutput.OneLine(""));
        Assert.Null(CupsOutput.OneLine(" \n "));
        Assert.Equal("lp: Fehler eins zwei", CupsOutput.OneLine("lp: Fehler\n eins\r\nzwei\n"));
        var longText = CupsOutput.OneLine(new string('x', 1000))!;
        Assert.Equal(300, longText.Length);
        Assert.EndsWith("…", longText);
    }

    // ---------- Ohne CUPS ----------

    [Fact]
    public async Task Ohne_lp_und_lpstat_nicht_unterstuetzt_mit_Grund()
    {
        var runner = new FakeRunner();
        var printers = new CupsPrinters("Linux", runner);

        Assert.False(printers.IsSupported);
        Assert.Equal("System-Warteschlangen unter Linux brauchen CUPS (die Befehle lp und lpstat wurden nicht gefunden) – Netzwerkdrucker und Dateien brauchen es nicht.",
            printers.UnsupportedReason);
        Assert.Empty(printers.List());
        Assert.Null(printers.DefaultPrinterName);
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => printers.SendRawAsync("Etikettendrucker", [1], "Test", CancellationToken.None));
        Assert.Equal(printers.UnsupportedReason, ex.Message);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("lp")]
    [InlineData("lpstat")]
    public void Fehlt_ein_Befehl_nicht_unterstuetzt(string present)
    {
        var runner = new FakeRunner();
        runner.Executables[present] = "/usr/bin/" + present;
        var printers = new CupsPrinters("macOS", runner);

        Assert.False(printers.IsSupported);
        Assert.Contains("macOS", printers.UnsupportedReason);
        Assert.Empty(printers.List());
    }

    // ---------- Liste ----------

    [Fact]
    public void Liste_mit_Standard()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "Versand_203\nBuero\nLager/etiketten\n", ""));
        runner.Respond(Lpstat, "-d", new CommandResult(0, "system default destination: Buero\n", ""));
        var printers = new CupsPrinters("Linux", runner);

        Assert.True(printers.IsSupported);
        var list = printers.List();

        Assert.Equal(["Buero", "Lager/etiketten", "Versand_203"], list.Select(p => p.Name));
        Assert.Equal([true, false, false], list.Select(p => p.IsDefault));
        Assert.All(list, p => Assert.Null(p.Description));
        Assert.Null(printers.UnsupportedReason);
        Assert.Equal("Buero", printers.DefaultPrinterName);

        Assert.Equal([["-e"], ["-d"], ["-d"]], runner.Calls.Select(c => c.Arguments.ToArray()));
        Assert.All(runner.Calls, c =>
        {
            Assert.Equal(Lpstat, c.FileName);
            Assert.Null(c.StandardInput);
            Assert.Equal(CupsPrinters.QueryTimeout, c.Timeout);
        });
    }

    [Fact]
    public void Ohne_Standard_ist_kein_Drucker_Standard()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "Etikettendrucker\n", ""));
        runner.Respond(Lpstat, "-d", new CommandResult(0, "no system default destination\n", ""));
        var printers = new CupsPrinters("Linux", runner);

        Assert.False(Assert.Single(printers.List()).IsDefault);
        Assert.Null(printers.DefaultPrinterName);
    }

    // lpstat -e meldet nie einen Fehler: Läuft der CUPS-Dienst nicht, ist die Ausgabe leer und der Exitcode 0. Erst
    // lpstat -r sagt, ob der Dienst läuft („scheduler is running“ / „scheduler is not running“).

    [Fact]
    public void Keine_Ziele_bei_laufendem_Dienst_ist_eine_leere_Liste_ohne_Problem()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "", ""));
        runner.Respond(Lpstat, "-r", new CommandResult(0, "scheduler is running\n", ""));
        var printers = new CupsPrinters("Linux", runner);

        Assert.Empty(printers.List());
        Assert.True(printers.IsSupported);
        Assert.Null(printers.UnsupportedReason);
        Assert.Equal([["-e"], ["-r"]], runner.Calls.Select(c => c.Arguments.ToArray()));
    }

    [Fact]
    public void Dienst_laeuft_nicht_ergibt_leere_Liste_und_Grund()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "", ""));
        runner.Respond(Lpstat, "-r", new CommandResult(0, "scheduler is not running\n", ""));
        var printers = new CupsPrinters("Linux", runner);

        Assert.Empty(printers.List());
        Assert.True(printers.IsSupported);
        Assert.Equal("Der CUPS-Druckdienst (cupsd) läuft nicht – System-Warteschlangen unter Linux gibt es erst, wenn er gestartet ist.",
            printers.UnsupportedReason);

        // Läuft er beim nächsten Mal, ist der Grund weg
        runner.Respond(Lpstat, "-e", new CommandResult(0, "Etikettendrucker\n", ""));
        runner.Respond(Lpstat, "-d", new CommandResult(0, "no system default destination\n", ""));
        Assert.Single(printers.List());
        Assert.Null(printers.UnsupportedReason);
    }

    [Fact]
    public void Unklare_Antwort_von_lpstat_r_ist_kein_Problem()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "", ""));
        runner.Respond(Lpstat, "-r", new CommandResult(-1, "", "", TimedOut: true));
        var printers = new CupsPrinters("Linux", runner);

        Assert.Empty(printers.List());
        Assert.Null(printers.UnsupportedReason);
    }

    [Fact]
    public void Exitcode_von_lpstat_e_ergibt_leere_Liste_und_Grund()
    {
        // Robust, falls eine CUPS-Fassung doch einen Fehler meldet
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(1, "", "lpstat: Bad file descriptor\n"));
        runner.Respond(Lpstat, "-r", new CommandResult(0, "scheduler is running\n", ""));
        var printers = new CupsPrinters("Linux", runner);

        Assert.Empty(printers.List());
        Assert.Equal("Die CUPS-Warteschlangen konnten nicht aufgelistet werden: lpstat: Bad file descriptor (Exitcode 1).", printers.UnsupportedReason);

        // Läuft der Dienst nicht, ist das der Grund
        runner.Respond(Lpstat, "-r", new CommandResult(1, "scheduler is not running\n", ""));
        Assert.Empty(printers.List());
        Assert.StartsWith("Der CUPS-Druckdienst (cupsd) läuft nicht", printers.UnsupportedReason);
    }

    [Theory]
    [InlineData("scheduler is not running\n", true)]
    [InlineData("Scheduler is not running.\n", true)]
    [InlineData("scheduler is running\n", false)]
    [InlineData("", false)]
    // Deutsch, falls CUPS die feste Sprache „C“ nicht beachtet
    [InlineData("Scheduler läuft nicht\n", true)]
    [InlineData("Der Planer läuft nicht.\n", true)]
    [InlineData("Scheduler läuft\n", false)]
    public void Antwort_von_lpstat_r(string output, bool notRunning)
    {
        Assert.Equal(notRunning, CupsOutput.IsSchedulerNotRunning(output));
    }

    [Fact]
    public void Deutsche_Antwort_von_lpstat_r_ergibt_Grund()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(0, "", ""));
        runner.Respond(Lpstat, "-r", new CommandResult(1, "Scheduler läuft nicht\n", ""));
        var printers = new CupsPrinters("macOS", runner);

        Assert.Empty(printers.List());
        Assert.StartsWith("Der CUPS-Druckdienst (cupsd) läuft nicht", printers.UnsupportedReason);
    }

    [Fact]
    public void Zeitueberschreitung_von_lpstat_ergibt_leere_Liste_und_Grund()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lpstat, "-e", new CommandResult(-1, "", "", TimedOut: true));
        var printers = new CupsPrinters("Linux", runner);

        Assert.Empty(printers.List());
        Assert.Equal("Der Befehl „lpstat -e“ wurde nicht innerhalb von 10 Sekunden fertig.", printers.UnsupportedReason);
    }

    [Fact]
    public void Startfehler_von_lpstat_wirft_nicht()
    {
        var runner = FakeRunner.WithCups();
        runner.Throw(Lpstat, new Win32Exception(13, "Permission denied"));
        var printers = new CupsPrinters("Linux", runner);

        Assert.Empty(printers.List());
        Assert.Equal("Der Befehl „lpstat“ konnte nicht gestartet werden: Permission denied", printers.UnsupportedReason);
        Assert.Null(printers.DefaultPrinterName);
    }

    // ---------- Senden ----------

    [Fact]
    public async Task Senden_ruft_lp_mit_Daten_auf_stdin()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lp, "-d", new CommandResult(0, "request id is Etikettendrucker-12 (0 file(s))\n", ""));
        var printers = new CupsPrinters("Linux", runner);
        var data = Encoding.ASCII.GetBytes("^XA^FDTest^FS^XZ");

        await printers.SendRawAsync("Etikettendrucker", data, "Etikett 1", CancellationToken.None);

        var call = Assert.Single(runner.Calls);
        Assert.Equal(Lp, call.FileName);
        Assert.Equal(["-d", "Etikettendrucker", "-o", "raw", "-t", "Etikett 1"], call.Arguments);
        Assert.Equal(data, call.StandardInput);
        Assert.Equal(CupsPrinters.SendTimeout, call.Timeout);
    }

    [Fact]
    public async Task Abgelehnter_Auftrag_meldet_lp_Text_und_Exitcode()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lp, "-d", new CommandResult(1, "", "lp: The printer or class does not exist.\n"));
        var printers = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync("Fehlt", [1], "Test", CancellationToken.None));
        Assert.Equal("CUPS hat den Druckauftrag für „Fehlt“ nicht angenommen: lp: The printer or class does not exist. (Exitcode 1).", ex.Message);
    }

    [Fact]
    public async Task Abgelehnter_Auftrag_ohne_Text()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lp, "-d", new CommandResult(2, "", ""));
        var printers = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync("Etikettendrucker", [1], "Test", CancellationToken.None));
        Assert.Equal("CUPS hat den Druckauftrag für „Etikettendrucker“ nicht angenommen: keine weiteren Angaben (Exitcode 2).", ex.Message);
    }

    [Fact]
    public async Task Zeitueberschreitung_von_lp()
    {
        var runner = FakeRunner.WithCups();
        runner.Respond(Lp, "-d", new CommandResult(-1, "", "", TimedOut: true));
        var printers = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<TransportException>(() => printers.SendRawAsync("Etikettendrucker", [1], "Test", CancellationToken.None));
        Assert.Equal("Der Befehl „lp“ wurde nicht innerhalb von 60 Sekunden fertig.", ex.Message);
        // lp kann den Auftrag schon übergeben haben
        Assert.Equal(SendState.Unclear, ex.State);
    }

    [Fact]
    public async Task Startfehler_von_lp()
    {
        var runner = FakeRunner.WithCups();
        runner.Throw(Lp, new Win32Exception(2, "No such file or directory"));
        var printers = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync("Etikettendrucker", [1], "Test", CancellationToken.None));
        Assert.Equal("Der Befehl „lp“ konnte nicht gestartet werden: No such file or directory", ex.Message);
        Assert.IsType<Win32Exception>(ex.InnerException);
    }

    [Theory]
    [InlineData("-o")]
    [InlineData("a b")]
    [InlineData("a#b")]
    public async Task Ungueltiger_Name_wird_nicht_an_lp_gegeben(string queue)
    {
        var runner = FakeRunner.WithCups();
        var printers = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync(queue, [1], "Test", CancellationToken.None));
        Assert.Equal($"„{queue}“ ist kein gültiger Name für eine CUPS-Warteschlange.", ex.Message);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Ohne_Warteschlange_kein_Aufruf(string queue)
    {
        var runner = FakeRunner.WithCups();
        var printers = new CupsPrinters("Linux", runner);

        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync(queue, [1], "Test", CancellationToken.None));
        Assert.Equal("Für diesen Drucker ist keine System-Warteschlange eingetragen.", ex.Message);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Abbruch_vor_dem_Senden_ruft_lp_nicht()
    {
        var runner = FakeRunner.WithCups();
        var printers = new CupsPrinters("Linux", runner);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => printers.SendRawAsync("Etikettendrucker", [1], "Test", cts.Token));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Abbruch_waehrend_lp_bleibt_ein_Abbruch()
    {
        using var cts = new CancellationTokenSource();
        var runner = FakeRunner.WithCups();
        runner.OnRun = () =>
        {
            // Wie ein Befehlsstarter, der den Abbruch mit einem verknüpften Token meldet
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            cts.Cancel();
            linked.Token.ThrowIfCancellationRequested();
        };
        var printers = new CupsPrinters("Linux", runner);

        // Ein Abbruch, aber nicht „nichts gesendet“: lp kann den Auftrag schon übergeben haben
        var ex = await Assert.ThrowsAsync<SendCanceledException>(() => printers.SendRawAsync("Etikettendrucker", [1], "Test", cts.Token));
        Assert.Equal(cts.Token, ex.CancellationToken);
    }

    // ---------- Linux und macOS ----------

    [Fact]
    public async Task Linux_und_macOS_nutzen_die_gemeinsame_CUPS_Logik()
    {
        IPrinterProvider[] providers = [new LinuxPrinters(new FakeRunner()), new MacOSPrinters(new FakeRunner())];
        Assert.Contains("unter Linux brauchen CUPS", providers[0].UnsupportedReason);
        Assert.Contains("unter macOS brauchen CUPS", providers[1].UnsupportedReason);

        var runner = FakeRunner.WithCups();
        runner.Respond(Lp, "-d", new CommandResult(0, "", ""));
        var mac = new MacOSPrinters(runner);
        Assert.True(mac.IsSupported);
        await mac.SendRawAsync("Etikettendrucker", [1, 2], "Test", CancellationToken.None);
        Assert.Equal(["-d", "Etikettendrucker", "-o", "raw", "-t", "Test"], Assert.Single(runner.Calls).Arguments);
    }

    // ---------- Echter Prozessstart ----------

    [Fact]
    public void Fehlende_Programme_werden_nicht_gefunden()
    {
        var runner = new ProcessCommandRunner();
        Assert.Null(runner.FindExecutable("plakette-test-gibt-es-nicht-" + Guid.NewGuid().ToString("N")));
        Assert.Null(runner.FindExecutable(""));
        Assert.Null(runner.FindExecutable("/usr/bin/lp"));
        Assert.Null(runner.FindExecutable("..\\lp"));
    }

    [NotWindowsFact]
    public async Task Prozess_bekommt_stdin_Argumente_und_Sprache_C()
    {
        var runner = new ProcessCommandRunner();
        var cat = runner.FindExecutable("cat");
        var env = runner.FindExecutable("env");
        Assert.NotNull(cat);
        Assert.NotNull(env);

        var data = Encoding.UTF8.GetBytes("^XA^FDÄÖÜ^FS^XZ\n");
        var echoed = await runner.RunAsync(cat, [], data, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(0, echoed.ExitCode);
        Assert.Equal("^XA^FDÄÖÜ^FS^XZ\n", echoed.StandardOutput);

        var environment = await runner.RunAsync(env, [], null, TimeSpan.FromSeconds(10), CancellationToken.None);
        var lines = environment.StandardOutput.Split('\n');
        Assert.Contains("LC_ALL=C", lines);
        Assert.Contains("LC_MESSAGES=C", lines);
        Assert.Contains("LANG=C", lines);
        Assert.Contains(lines, line => line.StartsWith("SOFTWARE=", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.StartsWith("LANGUAGE=", StringComparison.Ordinal));
    }

    [NotWindowsFact]
    public async Task Prozess_mit_Zeitueberschreitung_wird_beendet()
    {
        var runner = new ProcessCommandRunner();
        var sleep = runner.FindExecutable("sleep");
        Assert.NotNull(sleep);

        var result = await runner.RunAsync(sleep, ["30"], null, TimeSpan.FromMilliseconds(200), CancellationToken.None);
        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
    }

    [NotWindowsFact]
    public async Task Prozess_wird_beim_Abbruch_beendet_und_meldet_den_Token_des_Aufrufers()
    {
        var runner = new ProcessCommandRunner();
        var sleep = runner.FindExecutable("sleep");
        Assert.NotNull(sleep);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(sleep, ["30"], null, TimeSpan.FromSeconds(20), cts.Token).WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(cts.Token, ex.CancellationToken);
    }

    /// <summary>Nachgebauter Befehlsstarter: feste Antworten je Programm und erstem Argument, zeichnet jeden Aufruf auf.</summary>
    private sealed class FakeRunner : ICommandRunner
    {
        private readonly Dictionary<(string File, string FirstArgument), CommandResult> _responses = [];
        private readonly Dictionary<string, Exception> _failures = [];

        public Dictionary<string, string> Executables { get; } = [];

        public List<(string FileName, IReadOnlyList<string> Arguments, byte[]? StandardInput, TimeSpan Timeout)> Calls { get; } = [];

        public Action? OnRun { get; set; }

        public static FakeRunner WithCups()
        {
            var runner = new FakeRunner();
            runner.Executables["lp"] = Lp;
            runner.Executables["lpstat"] = Lpstat;
            return runner;
        }

        public void Respond(string file, string firstArgument, CommandResult result) => _responses[(file, firstArgument)] = result;

        public void Throw(string file, Exception ex) => _failures[file] = ex;

        public string? FindExecutable(string name) => Executables.GetValueOrDefault(name);

        public Task<CommandResult> RunAsync(string fileName, IReadOnlyList<string> arguments, byte[]? standardInput, TimeSpan timeout, CancellationToken ct)
        {
            lock (Calls) Calls.Add((fileName, arguments.ToArray(), standardInput?.ToArray(), timeout));
            OnRun?.Invoke();
            if (_failures.TryGetValue(fileName, out var failure)) throw failure;
            var key = (fileName, arguments.Count > 0 ? arguments[0] : "");
            return Task.FromResult(_responses.TryGetValue(key, out var result) ? result : new CommandResult(0, "", ""));
        }
    }
}
