// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Plakette.Core.Library;
using Plakette.Core.Resources;

namespace Plakette.Cli.Batch;

/// <summary>
/// Schreibt die Verknüpfung zum Drucken (Kapitel 14 UI-108, UI-133) auf den Desktop oder in einen Ordner: unter Windows
/// eine <c>.lnk</c> über die Shell, unter Linux einen Starter <c>.desktop</c>, unter macOS ein <c>.command</c>.
/// Die Verknüpfung startet Plakette mit dem Etikett auf der Seite Drucken.
/// </summary>
internal static class ShortcutWriter
{
    /// <summary>Der Desktop des Benutzers (Linux: XDG-Ordner).</summary>
    public static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Dieses Programm (unter macOS die Datei im Bündel).</summary>
    public static string Executable => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Plakette.exe" : "plakette");

    /// <summary>
    /// Legt die Verknüpfung für <paramref name="labelPath"/> in <paramref name="folder"/> an (vorhandene gleichen Namens
    /// wird ersetzt) und liefert ihren Pfad.
    /// </summary>
    /// <exception cref="IOException">
    /// Ordner fehlt, ist nicht beschreibbar oder gehört zu einem Dokument vom Server; ebenso, wenn die Verknüpfung auf eine solche
    /// Arbeitsdatei zeigen soll – sie wird später aufgeräumt (übersetzte Meldung).
    /// </exception>
    public static string Create(string labelPath, string folder, string executable, ShortcutKind kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(labelPath);
        if (ServerFiles.Contains(labelPath)) throw new IOException(ServerStrings.Server_NoShortcut);
        ServerFiles.RefuseWrite(Path.Combine(folder, PrintShortcut.FileName(labelPath, kind)));
        if (!Directory.Exists(folder)) throw new IOException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_FolderMissing, folder));
        var target = Path.Combine(folder, PrintShortcut.FileName(labelPath, kind));
        try
        {
            switch (kind)
            {
                case ShortcutKind.WindowsLink:
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                    WriteLink(target, executable, labelPath);
                    break;
                case ShortcutKind.MacCommand:
                    File.WriteAllText(target, PrintShortcut.MacCommandContent(executable, labelPath));
                    MakeExecutable(target);
                    break;
                default:
                    File.WriteAllText(target, PrintShortcut.DesktopEntryContent(executable, labelPath));
                    MakeExecutable(target);
                    break;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or PlatformNotSupportedException or InvalidCastException)
        {
            throw new IOException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Shortcut_Failed, target, ex.GetType().Name), ex);
        }
        return target;
    }

    private static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    [SupportedOSPlatform("windows")]
    private static void WriteLink(string target, string executable, string labelPath)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(executable);
            link.SetArguments(PrintShortcut.WindowsArguments(labelPath));
            link.SetWorkingDirectory(Path.GetDirectoryName(labelPath) ?? "");
            link.SetDescription(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Shortcut_Comment, Path.GetFileName(labelPath)));
            link.SetIconLocation(executable, 0);
            ((IPersistFile)link).Save(target, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    /// <summary>Die Methoden von IShellLinkW in der Reihenfolge der Schnittstelle (nur die Setzer werden benutzt).</summary>
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int max, IntPtr data, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(IntPtr name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory(IntPtr dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(IntPtr args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation(IntPtr path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}

/// <summary><c>verknuepfung</c>/<c>shortcut &lt;etikett&gt; [--ordner ORDNER]</c>: Verknüpfung zum Drucken anlegen.</summary>
internal static class ShortcutCommand
{
    private static readonly CliOption[] Options = [new("folder", true, false, "--ordner", "--folder")];

    public static int Run(IReadOnlyList<string> args, CliContext context)
    {
        var usage = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UsageShortcut, CommandLine.CommandName);
        var parsed = CliArgs.Parse(args, Options, usage);
        var response = new CliResponse("shortcut", parsed.Json, context);
        parsed.Expect(1, 1, usage);
        var label = CliArgs.FullPath(parsed.Positional[0], usage);
        if (!File.Exists(label))
        {
            response.Error(CliCodes.FileMissing, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_SourceMissing, label));
            return response.Finish(CommandLine.ExitError);
        }
        var folder = parsed.Value("folder") is { } given ? CliArgs.FullPath(given, usage) : context.DesktopFolder ?? ShortcutWriter.DesktopFolder;
        try
        {
            var path = ShortcutWriter.Create(label, folder, context.ExecutablePath ?? ShortcutWriter.Executable, PrintShortcut.ForThisSystem);
            response.Result["shortcut"] = path;
            response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Shortcut_Created, path));
            return response.Finish(CommandLine.ExitOk);
        }
        catch (IOException ex)
        {
            response.Error(CliCodes.Io, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
    }
}

/// <summary>
/// <c>schuetzen</c>/<c>protect &lt;etikett&gt; [--aufheben]</c> (IC-443): Kennwortschutz setzen oder aufheben. Das Kennwort
/// kommt aus stdin (erste Zeile), nie als Argument; zum Aufheben muss es stimmen.
/// </summary>
internal static class ProtectCommand
{
    private static readonly CliOption[] Options = [new("remove", false, false, "--aufheben", "--remove")];

    public static int Run(IReadOnlyList<string> args, CliContext context)
    {
        var usage = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UsageProtect, CommandLine.CommandName);
        var parsed = CliArgs.Parse(args, Options, usage);
        var response = new CliResponse("protect", parsed.Json, context);
        parsed.Expect(1, 1, usage);
        if (B14Commands.RefuseSave(context, response)) return response.Finish(CommandLine.ExitRefused);
        var path = CliArgs.FullPath(parsed.Positional[0], usage);
        Core.Model.LabelDocument document;
        try { document = Core.Format.LabelFile.Load(path); }
        catch (Core.Format.LabelFileException ex)
        {
            response.Error(CliCodes.FileInvalid, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
        var password = context.Input.ReadLine() ?? "";
        if (parsed.Has("remove"))
        {
            if (!DocumentProtector.Verify(document, password))
            {
                response.Error(CliCodes.Refused, LibraryStrings.Library_Protect_Wrong);
                return response.Finish(CommandLine.ExitRefused);
            }
            DocumentProtector.Unprotect(document);
        }
        else
        {
            if (password.Length == 0) throw new UsageException(LibraryStrings.Library_Protect_Empty, usage);
            if (DocumentProtector.IsProtected(document) && !DocumentProtector.Verify(document, context.Input.ReadLine() ?? ""))
            {
                response.Error(CliCodes.Refused, LibraryStrings.Library_Protect_AlreadyProtected);
                return response.Finish(CommandLine.ExitRefused);
            }
            DocumentProtector.Protect(document, password);
        }
        try { Core.Format.LabelFile.Save(document, path); }
        catch (Core.Format.LabelFileException ex)
        {
            response.Error(CliCodes.Io, ex.Message);
            return response.Finish(CommandLine.ExitError);
        }
        response.Result["protected"] = DocumentProtector.IsProtected(document);
        response.Line(string.Format(CultureInfo.CurrentCulture, parsed.Has("remove") ? LibraryStrings.Library_Protect_Removed : LibraryStrings.Library_Protect_Set, path));
        return response.Finish(CommandLine.ExitOk);
    }
}
