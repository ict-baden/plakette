// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Format;
using Plakette.Core.Settings;

namespace Plakette;

/// <summary>
/// Die Dateien der Wiederherstellung (IC-387): je laufendem Plakette ein eigener Unterordner mit einer offen gehaltenen
/// Sperrdatei. Mehrere Plakette mit denselben Einstellungen (mehrere Fenster) fassen so nie die Sicherungen eines anderen an.
/// Stirbt ein Plakette, gibt das System seine Sperre frei – erst dann übernimmt der nächste Start den Ordner. Dateien, die bis
/// 1.6.0 direkt im Hauptordner lagen, werden mit übernommen.
/// </summary>
internal sealed class RecoveryStore(string root) : IDisposable
{
    private const string LockFile = "sperre.lock";
    private const string Prefix = "reiter-";
    private FileStream? _lock;

    /// <summary>Der Ordner „Wiederherstellung“ mit den Unterordnern aller laufenden und abgestürzten Plakette.</summary>
    public string Root { get; } = root;

    /// <summary>Der eigene Unterordner; null, solange nichts zu sichern war.</summary>
    public string? Folder { get; private set; }

    /// <summary>Die Sicherung eines Reiters im eigenen Unterordner.</summary>
    public string PathOf(string key) => Path.Combine(Folder ?? throw new InvalidOperationException(), Prefix + key + LabelFile.Extension);

    /// <summary>Kennung des Reiters aus dem Namen seiner Sicherung (<see cref="PathOf"/>).</summary>
    public static string KeyOf(string file) => Path.GetFileNameWithoutExtension(file)[Prefix.Length..];

    /// <summary>Legt den eigenen Unterordner an und sperrt ihn (einmal).</summary>
    /// <exception cref="IOException">Der Ordner lässt sich nicht anlegen.</exception>
    public void Open()
    {
        if (_lock is not null) return;
        for (int attempt = 1; ; attempt++)
        {
            var folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(folder);
                _lock = new FileStream(Path.Combine(folder, LockFile), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                Folder = folder;
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                // Ein gleichzeitig startendes Plakette hielt den noch leeren Ordner für verlassen und hat ihn aufgeräumt
            }
        }
    }

    /// <summary>
    /// Holt die Sicherungen beendeter Plakette (Ordner ohne Sperre) und die aus dem Hauptordner (bis 1.6.0) in den eigenen
    /// Unterordner und liefert sie, die älteste zuerst. Sie bleiben dort liegen, bis ihr Reiter gespeichert oder geschlossen ist.
    /// </summary>
    public IReadOnlyList<string> TakeOver()
    {
        if (!Directory.Exists(Root)) return [];
        MoveHere(Root);
        foreach (var folder in Directory.EnumerateDirectories(Root).ToList())
        {
            if (string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase)) continue;
            FileStream claim;
            try { claim = new FileStream(Path.Combine(folder, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // läuft noch
            using (claim) MoveHere(folder);
            Remove(folder);
        }
        return Folder is null ? [] : Files("*" + LabelFile.Extension).OrderBy(File.GetLastWriteTimeUtc).ToList();
    }

    private void MoveHere(string from)
    {
        foreach (var file in Directory.EnumerateFiles(from, Prefix + "*" + LabelFile.Extension).ToList())
        {
            try
            {
                Open();
                if (File.Exists(SourceFile(file))) File.Move(SourceFile(file), SourceFile(PathOf(KeyOf(file))), overwrite: true);
                File.Move(file, PathOf(KeyOf(file)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Plakette: Wiederherstellung nicht übernommen: {ex.GetType().Name}");
            }
        }
    }

    /// <summary>Löscht im eigenen Unterordner alles außer den Sicherungen der Reiter <paramref name="keys"/>.</summary>
    public void Keep(IEnumerable<string> keys)
    {
        if (Folder is null) return;
        var keep = keys.Select(PathOf).SelectMany(p => new[] { p, SourceFile(p) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files("*").Where(f => !keep.Contains(f)).ToList()) File.Delete(file);
    }

    private IEnumerable<string> Files(string pattern) => Directory.EnumerateFiles(Folder!, Prefix + pattern);

    // ================= Woher das Etikett stammt =================

    private static string SourceFile(string file) => Path.ChangeExtension(file, ".json");

    /// <summary>Merkt neben der Sicherung <paramref name="file"/> den Pfad des Etiketts; null = noch nie gespeichert.</summary>
    public static void WriteSource(string file, string? path)
    {
        if (path is null) File.Delete(SourceFile(file));
        else if (ReadSource(file) != path) AtomicFile.Write(SourceFile(file), JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["path"] = path }));
    }

    /// <summary>Der gemerkte Pfad des Etiketts (<see cref="WriteSource"/>); null, wenn es keinen gibt.</summary>
    public static string? ReadSource(string file)
    {
        try
        {
            return File.Exists(SourceFile(file)) && JsonNode.Parse(AtomicFile.ReadAllBytes(SourceFile(file)))?["path"]?.GetValue<string>() is { } path
                && Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // ================= Ende =================

    /// <summary>
    /// Gibt die Sperre frei; der Unterordner verschwindet, wenn keine Sicherung mehr darin liegt. Danach legt
    /// <see cref="Open"/> bei Bedarf einen neuen an.
    /// </summary>
    public void Dispose()
    {
        _lock?.Dispose();
        _lock = null;
        if (Folder is { } folder) Remove(folder);
        Folder = null;
    }

    /// <summary>Entfernt einen Unterordner ohne Sicherungen samt Sperrdatei und halben Dateien eines Absturzes.</summary>
    private static void Remove(string folder)
    {
        try
        {
            if (Directory.EnumerateFiles(folder, Prefix + "*" + LabelFile.Extension).Any()) return;
            foreach (var file in Directory.EnumerateFiles(folder, Prefix + "*").ToList()) File.Delete(file);
            File.Delete(Path.Combine(folder, LockFile));
            Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bleibt liegen; der nächste Start versucht es wieder
            Trace.TraceWarning($"Plakette: Ordner der Wiederherstellung nicht gelöscht: {ex.GetType().Name}");
        }
    }
}
