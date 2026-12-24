// SPDX-License-Identifier: MIT
namespace Plakette.Tests.TestSupport;

/// <summary>
/// Test, der das gebaute Programm braucht (Rauchtest von <c>Plakette.exe mcp</c>, Spezifikation 0.3 §7 C9 Abnahme 9): Windows
/// <c>Plakette.exe</c>, Linux und macOS <c>Plakette</c> (im Paket <c>plakette</c>) aus der Ausgabe von <c>src/Plakette</c> mit
/// derselben Konfiguration und demselben Ziel wie die Tests. Ohne gebautes Programm überspringt er sich.
/// </summary>
public sealed class ExeBuiltFactAttribute : FactAttribute
{
    /// <summary>Mit <paramref name="windowsOnly"/> nur unter Windows (Konsole mit Codepage).</summary>
    public ExeBuiltFactAttribute(bool windowsOnly = false)
    {
        if (windowsOnly && !OperatingSystem.IsWindows())
        {
            Skip = "Nur unter Windows.";
            return;
        }
        if (ExecutablePath() is null) Skip = "Plakette ist nicht gebaut (src/Plakette/bin/<Konfiguration>/<Ziel>/Plakette[.exe] fehlt).";
    }

    /// <summary>
    /// Das gebaute Programm: zuerst <c>PLAKETTE_EXE</c>, dann die Ausgabe von <c>src/Plakette</c> passend zur Konfiguration und
    /// zum Ziel dieser Tests (z. B. <c>bin/Release/net10.0-windows10.0.19041.0</c>); null = nicht gebaut.
    /// </summary>
    public static string? ExecutablePath()
    {
        if (Environment.GetEnvironmentVariable("PLAKETTE_EXE") is { Length: > 0 } given && File.Exists(given)) return given;
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        // …/tests/Plakette.Tests/bin/<Konfiguration>/<Ziel>
        var target = baseDir.Name;
        var configuration = baseDir.Parent?.Name;
        DirectoryInfo? root = baseDir;
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Plakette.sln"))) root = root.Parent;
        if (root is null || configuration is null) return null;
        // Unter Linux und macOS heißt das Programm im Build „Plakette“, im Paket „plakette“
        string[] names = OperatingSystem.IsWindows() ? ["Plakette.exe"] : ["plakette", "Plakette"];
        var folder = Path.Combine(root.FullName, "src", "Plakette", "bin", configuration, target);
        return names.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);
    }
}
