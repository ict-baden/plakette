// SPDX-License-Identifier: MIT
using System.Xml.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using Plakette.Cli;
using Plakette.Services.Options;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Server;

/// <summary>Verweise der Setzerei (<c>plakette:open?server=…&amp;file=…</c>): fremde Eingabe aus jeder Webseite.</summary>
public sealed class ServerLinkTests
{
    private const string Good = "plakette:open?server=https%3A%2F%2Flabels.example&file=01a2a7d2cc007849859720610d0fb991";

    [Theory]
    [InlineData(Good, "https://labels.example/", "01a2a7d2cc007849859720610d0fb991")]
    [InlineData("PLAKETTE:open?file=a_B-9&server=https%3a%2f%2fLABELS.example%2fsetzerei%2f", "https://labels.example/setzerei/", "a_B-9")]
    [InlineData("plakette:open?server=https://labels.example:8443&file=1", "https://labels.example:8443/", "1")]
    [InlineData("plakette:open?server=http%3A%2F%2F127.0.0.1%3A19320&file=1", "http://127.0.0.1:19320/", "1")]
    [InlineData("plakette:open?server=http%3A%2F%2Flocalhost%3A9320&file=1", "http://localhost:9320/", "1")]
    [InlineData("plakette:open?server=http%3A%2F%2F%5B%3A%3A1%5D%3A9320&file=1", "http://[::1]:9320/", "1")]
    // Nachgemachte Buchstaben fallen auf: Der Rechnername steht als Punycode da
    [InlineData("plakette:open?server=https%3A%2F%2Fl%D0%B0bels.example&file=1", "https://xn--lbels-4ve.example/", "1")]
    public void Gueltige_Verweise(string text, string server, string file)
    {
        var link = ServerLink.Parse(text);
        Assert.NotNull(link);
        Assert.Equal((server, file), (link.Server, link.FileId));
        // Übergeben wird die eine Schreibweise, und sie bedeutet dasselbe
        Assert.Equal(link, ServerLink.Parse(link.ToString()));
        Assert.True(link.IsFor(new Uri(server)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plakette:")]
    [InlineData("plakette:open")]
    [InlineData("plakette:open?")]
    [InlineData("plakette://open?server=https%3A%2F%2Fa.example&file=1")]
    [InlineData("plakette:print?server=https%3A%2F%2Fa.example&file=1")]
    [InlineData(" plakette:open?server=https%3A%2F%2Fa.example&file=1")]
    [InlineData("https://a.example/?server=https%3A%2F%2Fa.example&file=1")]
    [InlineData("file:///C:/Windows/win.ini")]
    // Werte fehlen, doppelt, unbekannt
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example")]
    [InlineData("plakette:open?file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1&file=2")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1&server=https%3A%2F%2Fb.example")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1&print=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1&")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1=2")]
    // Andere Schemata und unverschlüsselt zu einem anderen Rechner
    [InlineData("plakette:open?server=http%3A%2F%2Fa.example&file=1")]
    [InlineData("plakette:open?server=file%3A%2F%2F%2FC%3A%2FWindows&file=1")]
    [InlineData("plakette:open?server=ftp%3A%2F%2Fa.example&file=1")]
    [InlineData("plakette:open?server=javascript%3Aalert(1)&file=1")]
    [InlineData("plakette:open?server=a.example&file=1")]
    // Pfade und UNC-Pfade
    [InlineData("plakette:open?server=C%3A%5CWindows&file=1")]
    [InlineData("plakette:open?server=%5C%5Cevil.example%5Cshare&file=1")]
    [InlineData("plakette:open?server=%2F%2Fevil.example%2Fshare&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=..%2F..%2Fgeheim")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=%5C%5Cevil%5Cx.plakette")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=C%3A%5Cx.plakette")]
    // Anmeldung in der Adresse, Rückstrich, Angaben hinter dem Pfad
    [InlineData("plakette:open?server=https%3A%2F%2Flabels.example%40evil.example&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Flabels.example%5C%40evil.example&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example%3Fx&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example%23x&file=1")]
    // Kodierung: doppelt, kaputt, Steuerzeichen, Leerraum, Anführungszeichen, roh statt kodiert
    [InlineData("plakette:open?server=https%253A%252F%252Fa.example&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example%2F%252e%252e&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=%zz")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1%")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1%00")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1%0A")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example%0D%0AX%3A1&file=1")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1\n")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1%22%20--x")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=1\" --einstellungen \\\\evil.example\\x.json")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=ä")]
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=")]
    public void Alles_andere_ist_unbrauchbar(string? text) => Assert.Null(ServerLink.Parse(text));

    [Fact]
    public void Zu_lang_ist_unbrauchbar()
    {
        Assert.Null(ServerLink.Parse("plakette:open?server=https%3A%2F%2Fa.example&file=" + new string('a', 65)));
        Assert.NotNull(ServerLink.Parse("plakette:open?server=https%3A%2F%2Fa.example&file=" + new string('a', 64)));
        Assert.Null(ServerLink.Parse("plakette:open?file=1&server=https%3A%2F%2Fa.example%2F" + new string('a', ServerLink.MaxLength)));
    }

    [Fact]
    public void Gehoert_nur_zu_genau_diesem_Server()
    {
        var link = ServerLink.Parse(Good)!;
        Assert.True(link.IsFor(new Uri("https://LABELS.example")));
        Assert.False(link.IsFor(null));
        foreach (var other in new[] { "https://labels.example:8443", "http://labels.example", "https://labels.example.evil.example", "https://labels.example/anders", "https://evil.example" })
            Assert.False(link.IsFor(new Uri(other)), other);
    }

    // ----- Aufruf -----

    [Theory]
    [InlineData("--link", Good)]
    [InlineData(Good)]
    public void Aufruf_mit_einem_Verweis(params string[] args)
    {
        var options = StartOptions.Parse(args);
        Assert.Equal((AppMode.Normal, true), (options.Mode, options.FromLink));
        Assert.Equal(ServerLink.Parse(Good), options.Link);
        Assert.Null(options.FilePath);
        Assert.Null(options.SettingsPath);
    }

    [Theory]
    [InlineData("--link", "plakette:kaputt")]
    [InlineData("--link", "C:\\Windows\\win.ini")]
    [InlineData("--link", "\\\\evil.example\\share\\x.plakette")]
    [InlineData("--link", "--demo")]
    // Endet wie eine Etikettendatei, ist aber keine
    [InlineData("plakette:open?server=https%3A%2F%2Fa.example&file=x.plakette")]
    public void Ein_unbrauchbarer_Verweis_startet_nur_die_Oberflaeche_und_oeffnet_nichts(params string[] args)
    {
        var options = StartOptions.Parse(args);
        Assert.Equal((AppMode.Normal, true), (options.Mode, options.FromLink));
        Assert.Null(options.Link);
        Assert.Null(options.FilePath);
    }

    /// <summary>Bricht ein Verweis aus den Anführungszeichen aus, entstehen weitere Argumente: keins davon darf wirken.</summary>
    [Theory]
    [InlineData("--link")]
    [InlineData("--link", Good, "--einstellungen", "\\\\evil.example\\share\\x.json")]
    [InlineData("--link", "plakette:x", "drucken", "x.plakette")]
    [InlineData(Good, "--neu")]
    [InlineData("plakette:x", "--screenshots", "ordner")]
    [InlineData("Plakette:x", "mcp")]
    public void Weitere_Angaben_werden_abgelehnt(params string[] args)
    {
        Assert.Equal(AppMode.CommandLine, StartOptions.Parse(args).Mode);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(CommandLine.ExitError, CommandLine.Run(args, new CliContext(output, error)));
        Assert.Equal("", output.ToString());
        Assert.Contains(Core.Resources.ServerStrings.Server_Link_Arguments, error.ToString());
    }

    [Fact]
    public async Task Verweis_geht_an_das_laufende_Plakette()
    {
        var name = SingleInstance.PipeName(Path.Combine(Path.GetTempPath(), "plakette-test-" + Guid.NewGuid().ToString("N")));
        var received = new TaskCompletionSource<InstanceMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var instance = SingleInstance.Listen(name, m => received.TrySetResult(m));
        var link = ServerLink.Parse(Good)!;
        for (int i = 0; i < 20 && !SingleInstance.TrySend(name, new InstanceMessage(null, link.ToString())); i++) await Task.Delay(50);
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(message.File);
        Assert.Equal(link, ServerLink.Parse(message.Link));
    }

    /// <summary>Schließt das Fenster, das bisher lauschte, übernimmt ein anderes (unter Unix nimmt der Neueste den Namen gleich).</summary>
    [WindowsFact]
    public async Task Ein_zweites_Fenster_uebernimmt_wenn_das_erste_schliesst()
    {
        var name = SingleInstance.PipeName(Path.Combine(Path.GetTempPath(), "plakette-test-" + Guid.NewGuid().ToString("N")));
        var second = new TaskCompletionSource<InstanceMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = SingleInstance.Listen(name, _ => firstReady.TrySetResult());
        for (int i = 0; i < 20 && !SingleInstance.TrySend(name, new InstanceMessage("bereit")); i++) await Task.Delay(50);
        await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var other = SingleInstance.Listen(name, m => second.TrySetResult(m));
        await Task.Delay(200);
        first.Dispose();
        for (int i = 0; i < 40 && !SingleInstance.TrySend(name, new InstanceMessage("neu")); i++) await Task.Delay(100);
        Assert.Equal("neu", (await second.Task.WaitAsync(TimeSpan.FromSeconds(10))).File);
    }

    // ----- Anmeldung des Schemas in den Paketen -----

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string source = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", ".."));

    [Fact]
    public void Installer_uebergeben_den_Verweis_als_ein_Argument_hinter_link()
    {
        var wxs = XDocument.Load(Path.Combine(Repo(), "installer", "Package.wxs"));
        var values = wxs.Descendants().Where(e => e.Name.LocalName == "RegistryValue" && ((string?)e.Attribute("Key"))?.StartsWith(@"SOFTWARE\Classes\plakette", StringComparison.Ordinal) == true)
            .ToDictionary(e => (string)e.Attribute("Key")! + "|" + (string?)e.Attribute("Name"), e => (string)e.Attribute("Value")!);
        Assert.Equal("", values[@"SOFTWARE\Classes\plakette|URL Protocol"]);
        Assert.Equal($"\"[#PlaketteExe]\" {ServerLink.Option} \"%1\"", values[@"SOFTWARE\Classes\plakette\shell\open\command|"]);

        var linux = Path.Combine(Repo(), "packaging", "linux");
        var link = File.ReadAllLines(Path.Combine(linux, "plakette-link.desktop"));
        Assert.Contains($"Exec=plakette {ServerLink.Option} %u", link);
        Assert.Contains("MimeType=x-scheme-handler/plakette;", link);
        // Der Eintrag für Dateien bekommt keine Adressen
        Assert.DoesNotContain(File.ReadAllLines(Path.Combine(linux, "plakette.desktop")), l => l.Contains("x-scheme-handler", StringComparison.Ordinal) || l.EndsWith("%u", StringComparison.OrdinalIgnoreCase));
        Assert.Contains($"{ServerLink.Option} %u|", File.ReadAllText(Path.Combine(linux, "install.sh")));

        var plist = File.ReadAllText(Path.Combine(Repo(), "packaging", "macos", "Info.plist"));
        Assert.Contains("<key>CFBundleURLSchemes</key><array><string>" + ServerLink.Scheme.TrimEnd(':') + "</string></array>", plist);
    }

    [Fact]
    public void Eine_Adresse_ist_unter_macOS_keine_Datei() =>
        Assert.Null(App.ActivatedFile(new ProtocolActivatedEventArgs(new Uri(Good))));
}
