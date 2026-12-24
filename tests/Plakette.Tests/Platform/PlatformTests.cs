// SPDX-License-Identifier: MIT
using Plakette.Core.Platform;
using Plakette.Platform.Linux;
using Plakette.Platform.MacOS;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Platform;

/// <summary>Plattformschicht (Spezifikation §8): Auswahl der Anbindung und „nicht unterstützt“ mit Grund.</summary>
public sealed class PlatformTests
{
    [Fact]
    public void Plattform_Assembly_je_System()
    {
        var expected = OperatingSystem.IsWindows() ? "Plakette.Platform.Windows"
            : OperatingSystem.IsLinux() ? "Plakette.Platform.Linux"
            : OperatingSystem.IsMacOS() ? "Plakette.Platform.MacOS" : null;
        Assert.Equal(expected, PlakettePlatform.AssemblyNameForThisOs());
        Assert.NotNull(PlakettePlatform.Current);
        Assert.NotNull(PlakettePlatform.Current.Printers);
    }

    [Fact]
    public void Ohne_Anbindung_gibt_es_keine_Warteschlangen_aber_einen_Grund()
    {
        var platform = new UnsupportedPlatform("Testsystem");

        Assert.Equal("Testsystem", platform.Name);
        Assert.False(platform.Printers.IsSupported);
        Assert.Equal("Drucken über System-Warteschlangen ist unter Testsystem nicht verfügbar.", platform.Printers.UnsupportedReason);
        Assert.Empty(platform.Printers.List());
        Assert.Null(platform.Printers.DefaultPrinterName);
    }

    [Fact]
    public async Task Ohne_Anbindung_scheitert_das_Senden_mit_dem_Grund()
    {
        var platform = new UnsupportedPlatform("Testsystem");
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => platform.Printers.SendRawAsync("Q", [1], "Test", CancellationToken.None));
        Assert.Equal(platform.Printers.UnsupportedReason, ex.Message);
    }

    [Fact]
    public void Unbekanntes_System_heisst_so()
    {
        Assert.Equal("unbekanntes System", new UnsupportedPlatform().Name);
    }

    [Fact]
    public void Fehlt_die_Bibliothek_eines_bekannten_Systems_nennt_die_Meldung_beides()
    {
        var system = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "macOS";

        var platform = PlakettePlatform.Discover("Plakette.Platform.Fehlt");

        Assert.Equal(system, platform.Name);
        Assert.False(platform.Printers.IsSupported);
        Assert.Contains($"„Plakette.Platform.Fehlt“ für {system}", platform.Printers.UnsupportedReason);
        // Ein wirklich unbekanntes System heißt weiter so
        Assert.Equal("unbekanntes System", PlakettePlatform.Discover(null).Name);
    }

    [Fact]
    public void Linux_und_macOS_fragen_CUPS_ohne_Ausnahme()
    {
        // Mit den echten Befehlen: Auf einem System ohne CUPS (z. B. Windows) nicht unterstützt mit Grund, sonst eine Liste
        IPlatform[] platforms = [new LinuxPlatform(), new MacOSPlatform()];
        foreach (var platform in platforms)
        {
            var printers = platform.Printers;
            var list = printers.List();
            if (!printers.IsSupported)
            {
                Assert.Contains(platform.Name, printers.UnsupportedReason);
                Assert.Contains("brauchen CUPS", printers.UnsupportedReason);
                Assert.Empty(list);
                Assert.Null(printers.DefaultPrinterName);
            }
            Assert.All(list, p => Assert.False(string.IsNullOrWhiteSpace(p.Name)));
            Assert.True(list.Count(p => p.IsDefault) <= 1);
        }
        Assert.Equal(["Linux", "macOS"], platforms.Select(p => p.Name));
    }

    [Fact]
    public void Jede_Anbindung_traegt_das_Assembly_Attribut()
    {
        Type[] types =
        [
            typeof(LinuxPlatform), typeof(MacOSPlatform),
#if PLAKETTE_WINDOWS
            typeof(Plakette.Platform.Windows.WindowsPlatform),
#endif
        ];
        foreach (var type in types)
        {
            var attribute = (PlakettePlatformAttribute?)Attribute.GetCustomAttribute(type.Assembly, typeof(PlakettePlatformAttribute));
            Assert.NotNull(attribute);
            Assert.Equal(type, attribute.PlatformType);
        }
    }

#if PLAKETTE_WINDOWS
    [WindowsFact]
    public void Windows_Spooler_ist_angebunden_und_die_Liste_wirft_nicht()
    {
        var platform = new Plakette.Platform.Windows.WindowsPlatform();
        Assert.Equal("Windows", platform.Name);
        Assert.True(platform.Printers.IsSupported);

        var list = platform.Printers.List();
        Assert.All(list, p => Assert.False(string.IsNullOrWhiteSpace(p.Name)));
        Assert.Equal(list.Count, list.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(list.Count(p => p.IsDefault) <= 1);
        // Den Standard nur lesen – nie etwas an einen vorhandenen Drucker senden
        var defaultName = platform.Printers.DefaultPrinterName;
        foreach (var printer in list)
            if (string.Equals(printer.Name, defaultName, StringComparison.OrdinalIgnoreCase)) Assert.True(printer.IsDefault);
    }

    [WindowsFact]
    public async Task Windows_Senden_an_nicht_vorhandene_Warteschlange_meldet_Fehler()
    {
        // Zufälliger Name, den es garantiert nicht gibt: OpenPrinterW scheitert, es wird nie ein Auftrag angelegt
        var queue = "Plakette-Test-gibt-es-nicht-" + Guid.NewGuid().ToString("N");
        var printers = new Plakette.Platform.Windows.WindowsPlatform().Printers;
        Assert.DoesNotContain(printers.List(), p => string.Equals(p.Name, queue, StringComparison.OrdinalIgnoreCase));

        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync(queue, "^XA^XZ"u8.ToArray(), "Plakette-Test", CancellationToken.None));
        // Spezifikation 0.3 §7 C16a: läuft der Druckdienst des Testrechners nicht (z. B. nach einem Absturz), kommt statt des
        // RPC-Fehlers die klare Meldung – vor jedem Spooler-Aufruf; der Dienst wird nur abgefragt, nie angefasst
        if (Plakette.Platform.Windows.SpoolerService.Query() == Plakette.Platform.Windows.SpoolerState.NotRunning)
        {
            Assert.Equal(Plakette.Platform.Windows.SpoolerService.NotRunningMessage(), ex.Message);
            return;
        }
        Assert.Contains($"„{queue}“", ex.Message);
        Assert.Contains("(Fehler ", ex.Message);
    }

    [WindowsFact]
    public async Task Windows_Senden_ohne_Warteschlange_oder_nach_Abbruch()
    {
        var printers = new Plakette.Platform.Windows.WindowsPlatform().Printers;
        var ex = await Assert.ThrowsAsync<IOException>(() => printers.SendRawAsync(" ", [1], "Test", CancellationToken.None));
        Assert.Equal("Für diesen Drucker ist keine System-Warteschlange eingetragen.", ex.Message);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var queue = "Plakette-Test-gibt-es-nicht-" + Guid.NewGuid().ToString("N");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => printers.SendRawAsync(queue, [1], "Test", cts.Token));
    }
#endif
}
