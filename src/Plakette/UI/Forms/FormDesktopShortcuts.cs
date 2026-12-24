// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Settings;

namespace Plakette.UI.Forms;

/// <summary>
/// Spezifikation §7 C19: Verknüpfungen, die Plakette nur mit einem Formular starten (<c>--form-only=Kennung datei</c>).
/// Windows: <c>.lnk</c> auf dem Desktop; Linux: <c>.desktop</c>-Datei (Desktop Entry Specification 1.5, Abschnitte
/// „Recognized desktop entry keys“ und „The Exec key“) auf dem Desktop bzw., ohne Desktop-Ordner, im Anwendungsmenü
/// (<c>$XDG_DATA_HOME/applications</c>). macOS kennt keine solche Datei – dort gibt es den Befehl nicht.
/// </summary>
internal static class FormDesktopShortcuts
{
    /// <summary>Kann dieses System Verknüpfungen anlegen?</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>Endung der Verknüpfung auf diesem System.</summary>
    public static string Extension => OperatingSystem.IsWindows() ? ".lnk" : ".desktop";

    /// <summary>
    /// Die Argumente für Plakette: <c>--form-only=Kennung</c>, die Datei und – wenn nicht die des Benutzers – die
    /// Einstellungsdatei.
    /// </summary>
    public static IReadOnlyList<string> Arguments(string labelPath, string formId, string? settingsPath)
    {
        var args = new List<string> { "--form-only=" + formId, labelPath };
        if (settingsPath is not null && !SettingsStore.PathComparer.Equals(Path.GetFullPath(settingsPath), Path.GetFullPath(SettingsStore.DefaultPath)))
        {
            args.Add("--settings");
            args.Add(settingsPath);
        }
        return args;
    }

    /// <summary>
    /// Der Ordner für neue Verknüpfungen: der Desktop des Benutzers; unter Linux ohne Desktop-Ordner das Anwendungsmenü.
    /// null, wenn es keinen gibt.
    /// </summary>
    public static string? DefaultFolder()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desktop.Length > 0 && Directory.Exists(desktop)) return desktop;
        if (!OperatingSystem.IsLinux()) return null;
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data) || !Path.IsPathRooted(data))
            data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(data, "applications");
    }

    /// <summary>Liegt die Datei im Temp-Ordner (wird vom System aufgeräumt)?</summary>
    public static bool InTempFolder(string path)
    {
        try
        {
            var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            var full = Path.GetFullPath(path);
            return full.StartsWith(temp + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Der Name als Dateiname (ohne verbotene Zeichen); "" = kein brauchbarer Name.</summary>
    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var text = new string((name ?? "").Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        text = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        return text.Length > 100 ? text[..100].TrimEnd('.', ' ') : text;
    }

    /// <summary>Ein freier Pfad im Ordner: „Name.lnk“, sonst „Name (2).lnk“ …</summary>
    public static string FreePath(string folder, string safeName, string extension)
    {
        var path = Path.Combine(folder, safeName + extension);
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, string.Format(CultureInfo.InvariantCulture, "{0} ({1}){2}", safeName, i, extension));
        return path;
    }

    /// <summary>Eine Befehlszeile für Windows aus einzelnen Argumenten (Regeln von <c>CommandLineToArgvW</c>).</summary>
    public static string WindowsCommandLine(IEnumerable<string> args) => string.Join(' ', args.Select(QuoteWindows));

    private static string QuoteWindows(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => c is ' ' or '\t' or '\n' or '\v' or '"')) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            // Backslashes vor einem Anführungszeichen verdoppeln, das Zeichen selbst maskieren
            sb.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
            backslashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }

    /// <summary>Der Inhalt einer <c>.desktop</c>-Datei (Desktop Entry Specification 1.5).</summary>
    public static string DesktopEntry(string name, string comment, string exe, IReadOnlyList<string> args)
    {
        var exec = string.Join(' ', new[] { exe }.Concat(args).Select(ExecArgument));
        var sb = new StringBuilder();
        sb.Append("[Desktop Entry]\n");
        sb.Append("Type=Application\n");
        sb.Append("Version=1.5\n");
        sb.Append("Name=").Append(EscapeValue(name)).Append('\n');
        sb.Append("Comment=").Append(EscapeValue(comment)).Append('\n');
        sb.Append("Exec=").Append(EscapeValue(exec)).Append('\n');
        // Arbeitsordner = Ordner der Etikettendatei (Unix-Pfad, auch wenn die Datei unter Windows gebaut wird)
        if (args.Count > 1 && args[1].LastIndexOf('/') is > 0 and var slash) sb.Append("Path=").Append(EscapeValue(args[1][..slash])).Append('\n');
        sb.Append("Icon=plakette\n");
        sb.Append("Terminal=false\n");
        return sb.ToString();
    }

    // „The Exec key“: Argumente mit reservierten Zeichen in Anführungszeichen, darin " ` $ \ mit Backslash; % als %%
    private static string ExecArgument(string arg)
    {
        var text = arg.Replace("%", "%%", StringComparison.Ordinal);
        if (text.Length > 0 && !text.Any(c => " \t\n\"'\\<>~|&;$*?#()`".Contains(c))) return text;
        var sb = new StringBuilder("\"");
        foreach (char c in text)
        {
            if (c is '"' or '`' or '$' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    // „Possible value types“ (string): Backslash, Zeilenumbruch, Tabulator und Wagenrücklauf maskiert
    private static string EscapeValue(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal);

    /// <summary>
    /// Legt die Verknüpfung im Ordner an und liefert ihren Pfad. <paramref name="exe"/> ist das Programm (Plakette selbst).
    /// </summary>
    /// <exception cref="IOException">Ordner oder Datei nicht schreibbar.</exception>
    /// <exception cref="UnauthorizedAccessException">Kein Zugriff.</exception>
    /// <exception cref="System.Runtime.InteropServices.COMException">Die Shell (Windows) hat abgelehnt.</exception>
    public static string Create(string folder, string name, string description, string exe, string labelPath, string formId, string? settingsPath)
    {
        var safe = SafeName(name);
        if (safe.Length == 0) throw new ArgumentException(null, nameof(name));
        Core.Library.ServerFiles.RefuseWrite(Path.Combine(folder, safe + Extension));
        Directory.CreateDirectory(folder);
        var args = Arguments(labelPath, formId, settingsPath);
        var path = FreePath(folder, safe, Extension);
        if (OperatingSystem.IsWindows())
        {
            Interop.ShellLink.Save(path, new Interop.ShellLink.Contents(exe, WindowsCommandLine(args),
                Path.GetDirectoryName(labelPath) ?? "", description, exe));
            return path;
        }
        File.WriteAllText(path, DesktopEntry(name.Trim(), description, exe, args), new UTF8Encoding(false));
        // Startbar nur mit Ausführungsrecht (GNOME, KDE fragen sonst nach)
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return path;
    }
}
