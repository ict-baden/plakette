// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Plakette.Core.Platform;

/// <summary>
/// Die Plattform, mit der Plakette gerade läuft. Die App setzt sie beim Start mit <see cref="Use"/> (empfohlen, ohne
/// Reflexion). Ist keine gesetzt, sucht <see cref="Current"/> beim ersten Zugriff die zum laufenden System passende
/// Assembly (Plakette.Platform.Windows, .Linux oder .MacOS) und nimmt den Typ aus ihrem
/// <see cref="PlakettePlatformAttribute"/>. Fehlt sie, gilt <see cref="UnsupportedPlatform"/>, der System und fehlende
/// Bibliothek nennt.
/// </summary>
public static class PlakettePlatform
{
    private static readonly Lock Gate = new();
    private static IPlatform? s_current;

    /// <summary>Die aktive Plattform (nie null).</summary>
    public static IPlatform Current
    {
        get
        {
            var current = Volatile.Read(ref s_current);
            if (current is not null) return current;
            lock (Gate)
            {
                s_current ??= Discover(AssemblyNameForThisOs());
                return s_current;
            }
        }
    }

    /// <summary>Setzt die Plattform (App-Start, Tests). null setzt zurück – der nächste Zugriff sucht erneut.</summary>
    public static void Use(IPlatform? platform)
    {
        lock (Gate) s_current = platform;
    }

    /// <summary>Name der Plattform-Assembly für das laufende System, null bei einem unbekannten System.</summary>
    public static string? AssemblyNameForThisOs() =>
        OperatingSystem.IsWindows() ? "Plakette.Platform.Windows"
        : OperatingSystem.IsLinux() ? "Plakette.Platform.Linux"
        : OperatingSystem.IsMacOS() ? "Plakette.Platform.MacOS"
        : null;

    /// <summary>Die Anbindung aus <paramref name="library"/>; fehlt sie, eine ohne Warteschlangen, die sagt, was fehlt.</summary>
    internal static IPlatform Discover(string? library) =>
        library is null || OsName() is not { } system ? new UnsupportedPlatform() : Load(library) ?? UnsupportedPlatform.WithoutLibrary(system, library);

    /// <summary>Name des laufenden Systems, wie ihn auch die Anbindungen tragen; null bei einem unbekannten.</summary>
    private static string? OsName() =>
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsMacOS() ? "macOS" : null;

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Plattform-Typ ist per Attribut referenziert und wird von der App ohnehin über Use gesetzt.")]
    private static IPlatform? Load(string name)
    {
        try
        {
            var assembly = Assembly.Load(new AssemblyName(name));
            var type = assembly.GetCustomAttribute<PlakettePlatformAttribute>()?.PlatformType;
            if (type is null) return null;
            return Activator.CreateInstance(type) as IPlatform;
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException
            or TypeLoadException or MissingMethodException or TargetInvocationException)
        {
            Trace.TraceWarning($"Plakette: Plattform „{name}“ nicht ladbar: {ex.GetType().Name} {ex.Message}");
            return null;
        }
    }
}
