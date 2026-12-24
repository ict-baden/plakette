// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Plakette.Tests.TestSupport;

/// <summary>
/// Schreibt den höchsten Speicherbedarf des Testprozesses in MB in die Datei aus <c>PLAKETTE_TEST_MEMORY</c> (setzt
/// <c>tools/tests.sh</c>; ohne die Variable passiert nichts). Laufend statt am Ende, weil vstest den Testprozess
/// beenden kann, bevor dessen Ende-Ereignisse gelaufen sind, und weil der Stand auch nach einem Abbruch etwas sagt.
/// </summary>
internal static class TestMemoryLog
{
    public const string EnvironmentVariable = "PLAKETTE_TEST_MEMORY";

    // Statisch gehalten, sonst räumt die Speicherbereinigung den Zeitgeber ab
    private static Timer? s_timer;
    private static long s_peak;

    [ModuleInitializer]
    internal static void Start()
    {
        if (Environment.GetEnvironmentVariable(EnvironmentVariable) is not { Length: > 0 } path) return;
        s_timer = new Timer(_ => Write(path), null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    private static void Write(string path)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            // Unter Windows zählt auch ausgelagerter Speicher; der Arbeitssatz schrumpft dort bei Speichermangel
            long now = OperatingSystem.IsWindows() ? Math.Max(process.WorkingSet64, process.PrivateMemorySize64) : process.WorkingSet64;
            if (now <= s_peak) return;
            s_peak = now;
            File.WriteAllText(path, (now / (1024 * 1024)).ToString(CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
            // Nächster Versuch in zwei Sekunden
        }
    }
}
