// SPDX-License-Identifier: MIT
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Plakette.Services.Server;

/// <summary>Ordner, den nur dieser Benutzer lesen kann.</summary>
internal static class PrivateFolder
{
    /// <summary>
    /// Legt <paramref name="path"/> an, wenn es ihn nicht gibt: unter Linux und macOS 0700, unter Windows mit einer eigenen
    /// Zugriffsliste (dieser Benutzer, das System, Administratoren) ohne Vererbung von oben. Ein vorhandener Ordner bleibt, wie er ist.
    /// </summary>
    public static void Create(string path)
    {
        if (Directory.Exists(path)) return;
        if (OperatingSystem.IsWindows()) CreateOnWindows(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [SupportedOSPlatform("windows")]
    private static void CreateOnWindows(string path)
    {
        using var user = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Path.GetDirectoryName(path) is { } parent) Directory.CreateDirectory(parent);
        try
        {
            new DirectoryInfo(path).Create(security);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or NotSupportedException)
        {
            // Dateisystem ohne Zugriffslisten (FAT): dann gewöhnlich
            Directory.CreateDirectory(path);
        }
    }
}
