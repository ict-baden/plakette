// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plakette.Core.Security;
using Plakette.Core.Settings;

namespace Plakette.Core.Library;

/// <summary>Sperre einer Datei auf dem Server, wie sie die Begleitdatei festhält.</summary>
/// <param name="Mine">Die angemeldete Person hat sie selbst ausgecheckt.</param>
/// <param name="By">Name der Person.</param>
/// <param name="Since">Seit wann.</param>
/// <param name="SavedAt">Wann der Server zuletzt einen Zwischenstand bekam; null = noch keiner.</param>
public sealed record ServerFileLock(bool Mine, string? By, DateTimeOffset Since, DateTimeOffset? SavedAt);

/// <summary>Bild oder Tabelle neben der Vorlage, die mit in den Arbeitsordner geladen wurde.</summary>
/// <param name="Name">Verweis, wie er in der Vorlage steht (relativ zu ihr).</param>
/// <param name="FileId">Kennung der Datei auf dem Server.</param>
/// <param name="Sha256">Prüfwert der geladenen Fassung.</param>
public sealed record ServerFileReference(string Name, string FileId, string Sha256);

/// <summary>
/// Begleitdatei einer Arbeitsdatei: zu welcher Datei auf welchem Server sie gehört und welchen Stand der Server zuletzt
/// bekommen hat. Weicht der Inhalt der Arbeitsdatei von <see cref="TransferredSha256"/> ab, liegt der Stand nur lokal.
/// Zugangsdaten stehen hier nie.
/// </summary>
public sealed record ServerFileInfo
{
    /// <summary>Aufbau der Begleitdatei.</summary>
    public const int CurrentFormat = 1;

    /// <summary>Aufbau; eine neuere Zahl als <see cref="CurrentFormat"/> wird nicht gelesen.</summary>
    public int Format { get; init; } = CurrentFormat;

    /// <summary>Adresse des Servers mit Schrägstrich am Ende.</summary>
    public required string Server { get; init; }

    /// <summary>Kennung der angemeldeten Person.</summary>
    public required string UserId { get; init; }

    /// <summary>Name der angemeldeten Person.</summary>
    public string UserName { get; init; } = "";

    /// <summary>Kennung der Datei auf dem Server; bleibt beim Umbenennen und Verschieben.</summary>
    public required string FileId { get; init; }

    /// <summary>Pfad auf dem Server ohne führenden Schrägstrich, z. B. <c>Versand/Paket.plakette</c>.</summary>
    public required string Path { get; init; }

    /// <summary>Arbeitsdatei relativ zum Ordner der Begleitdatei.</summary>
    public required string LocalPath { get; init; }

    /// <summary>Kennung der Fassung, auf der der Stand beruht.</summary>
    public required string RevisionId { get; init; }

    /// <summary>Nummer dieser Fassung, z. B. <c>1.3</c>.</summary>
    public string Revision { get; init; } = "";

    /// <summary>Stand der Datei auf dem Server (Zähler, steigt mit jeder Änderung).</summary>
    public int Version { get; init; }

    /// <summary>Prüfwert (SHA-256) der Fassung <see cref="RevisionId"/>.</summary>
    public required string RevisionSha256 { get; init; }

    /// <summary>
    /// Prüfwert des Inhalts, den der Server zuletzt hat (Fassung oder Zwischenstand). Hat er den Inhalt der Arbeitsdatei verloren
    /// (Datei gelöscht, ältere Sicherung eingespielt), steht hier, was er jetzt hat: Was abweicht, gibt es nur noch auf diesem Computer.
    /// </summary>
    public required string TransferredSha256 { get; init; }

    /// <summary>Warum der Stand nicht einfach auf den Server kann (Name des Konflikts); null = nichts bekannt. Gilt für alle Fenster und nach einem Neustart.</summary>
    public string? Conflict { get; init; }

    /// <summary>Nummer einer neueren Fassung auf dem Server als der hier geladenen; null = keine bekannt.</summary>
    public string? NewerRevision { get; init; }

    /// <summary>Wer die Datei ausgecheckt hat; null = niemand.</summary>
    public ServerFileLock? Lock { get; init; }

    /// <summary>Auschecken ist möglich.</summary>
    public bool CanCheckOut { get; init; }

    /// <summary>Was dem Auschecken im Weg steht, in der Sprache der Oberfläche; null = nichts oder unbekannt.</summary>
    public string? CheckOutProblem { get; init; }

    /// <summary>Freigegebene Fassung; null = keine.</summary>
    public string? PublishedRevision { get; init; }

    /// <summary>Zuletzt mit dem Server abgeglichen.</summary>
    public DateTimeOffset CheckedAt { get; init; }

    /// <summary>Bilder und Tabellen neben der Vorlage.</summary>
    public IReadOnlyList<ServerFileReference> References { get; init; } = [];
}

/// <summary>
/// Beantwortet für das ganze Programm: Gehört dieser Pfad zu einem Dokument vom Server Setzerei? Arbeitsdateien liegen unter
/// <c>&lt;Datenordner&gt;/server/&lt;Kennung aus Server und Benutzer&gt;/&lt;Datei-Id&gt;/files/…</c>, daneben die Begleitdatei
/// <see cref="InfoName"/>. Erkannt werden sie an diesem Aufbau und der Begleitdatei, also auch mit einem anderen Datenordner.
/// Ändern darf eine Arbeitsdatei nur die App über ihren Dienst für Server-Dokumente, nie Befehlszeile oder KI-Werkzeuge.
/// </summary>
public static class ServerFiles
{
    /// <summary>Name des Ordners im Datenordner.</summary>
    public const string FolderName = "server";

    /// <summary>Unterordner einer Datei, der die Ablage des Servers nachbildet.</summary>
    public const string ContentName = "files";

    /// <summary>Name der Begleitdatei.</summary>
    public const string InfoName = "setzerei.json";

    /// <summary>Ordner im Datenordner für gemerkte Werte von Vorlagen des Servers.</summary>
    private const string ValuesName = "server-values";

    // Ordner „server“ der Datenordner, mit denen dieses Programm arbeitet
    private static readonly ConcurrentDictionary<string, byte> Own = new(SettingsStore.PathComparer);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>
    /// Der Ordner der Datei auf dem Server (mit der Begleitdatei), wenn <paramref name="path"/> zu ihr gehört – die
    /// Arbeitsdatei selbst, ein Bild daneben, auch eine noch nicht vorhandene Datei darin; sonst null. Greift nur bei
    /// passendem Aufbau des Pfads auf die Platte zu und wirft nie.
    /// </summary>
    public static string? FolderOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            for (var folder = System.IO.Path.GetDirectoryName(full); folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
            {
                // <server>/<Kennung>/<Datei-Id>
                if (System.IO.Path.GetDirectoryName(folder) is not { } account || !IsAccount(System.IO.Path.GetFileName(account))) continue;
                if (!string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(account)), FolderName, StringComparison.OrdinalIgnoreCase)) continue;
                return File.Exists(System.IO.Path.Combine(folder, InfoName)) ? folder : null;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            // Kein brauchbarer Pfad: dann auch keine Arbeitsdatei
        }
        return null;
    }

    /// <summary>
    /// Gehört der Pfad zu einem Dokument vom Server? Gilt auch für einen Weg über Verknüpfungen dorthin. Die Frage vor jedem
    /// Schreiben an eine Stelle, die Benutzer, Befehlszeile oder KI-Werkzeuge nennen.
    /// </summary>
    public static bool Contains(string? path) => FolderOf(path) is not null
        || !string.IsNullOrWhiteSpace(path) && PathGuard.Classify(path) is { IsLocal: true } real && FolderOf(real.Target) is not null;

    /// <summary>
    /// Vor jedem Schreiben, Anhängen oder Löschen an einer Stelle, die Benutzer, Befehlszeile, Formulare oder KI-Werkzeuge nennen:
    /// wirft, wenn dort ein Dokument vom Server liegt. Was hineingeriete, bekäme der Server beim nächsten Abgleich.
    /// </summary>
    /// <exception cref="IOException">Dort schreibt nur Plakette selbst (übersetzte Meldung).</exception>
    public static void RefuseWrite(string? path)
    {
        if (Contains(path)) throw new IOException(Resources.ServerStrings.Server_Save_Internal);
    }

    /// <summary>Merkt den Datenordner <paramref name="dataFolder"/> als einen dieses Programms (<see cref="InfoOf"/>).</summary>
    internal static void Register(string dataFolder) => Own[System.IO.Path.Combine(System.IO.Path.GetFullPath(dataFolder), FolderName)] = 0;

    /// <summary>
    /// Liegt der Ordner <paramref name="folder"/> (aus <see cref="FolderOf"/>) im Datenordner dieses Programms? Anderswo kann den Aufbau
    /// jeder nachbilden, etwa in einem verschickten Ordner: Dann wird dort zwar nicht geschrieben, der Angabe zur Herkunft aber nicht geglaubt.
    /// </summary>
    private static bool IsOwn(string folder) => System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(folder)) is { } root
        && (Own.ContainsKey(root) || SettingsStore.PathComparer.Equals(root, System.IO.Path.Combine(AppPaths.DataDirectory, FolderName)));

    /// <summary>
    /// Datei für die gemerkten Werte (<see cref="Data.DynamicValues"/>) einer Vorlage vom Server: je Server und Datei, außerhalb des
    /// Arbeitsordners – der verschwindet beim Aufräumen, Abmelden und Umbenennen, die Zählerstände müssen bleiben, sonst kämen Nummern
    /// doppelt. null, wenn <paramref name="labelPath"/> kein Dokument vom Server dieses Programms ist.
    /// </summary>
    internal static string? ValuesPath(string labelPath)
    {
        if (FolderOf(labelPath) is not { } folder || !IsOwn(folder) || Read(folder) is not { } info) return null;
        var data = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(folder)))!;
        var server = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(info.Server)))[..32];
        return System.IO.Path.Combine(data, ValuesName, server, System.IO.Path.GetFileName(folder) + Data.DynamicValues.Extension);
    }

    /// <summary>
    /// Die Begleitdatei zur Arbeitsdatei <paramref name="path"/>; null, wenn der Pfad nicht zu einem Dokument vom Server im Datenordner
    /// dieses Programms gehört oder sie unlesbar ist.
    /// </summary>
    public static ServerFileInfo? InfoOf(string? path) => FolderOf(path) is { } folder && IsOwn(folder) ? Read(folder) : null;

    /// <summary>
    /// Pfad für die Anzeige: bei einer Arbeitsdatei ihr Pfad auf dem Server mit dessen Namen (<c>etiketten.example/Versand/Paket.plakette</c>),
    /// sonst der Pfad selbst. Der interne Ordner erscheint so nie in der Oberfläche.
    /// </summary>
    public static string DisplayPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return InfoOf(path) is { } info ? DisplayPath(info) : path;
    }

    /// <summary>
    /// Pfad und Ordner einer Etikettdatei, wie sie auf ein Etikett oder in ein Formular kommen (Sondervariablen): bei einer Arbeitsdatei
    /// der Pfad auf dem Server – so druckt ihn auch er –, sonst der volle Pfad; ohne Datei leer.
    /// </summary>
    internal static (string Path, string Folder) PrintedPath(string? labelPath)
    {
        if (string.IsNullOrEmpty(labelPath)) return ("", "");
        if (InfoOf(labelPath) is not { } info)
        {
            var full = System.IO.Path.GetFullPath(labelPath);
            return (full, System.IO.Path.GetDirectoryName(full) ?? "");
        }
        var path = "/" + info.Path.Replace('\\', '/').TrimStart('/');
        return (path, path.LastIndexOf('/') is > 0 and var end ? path[..end] : "/");
    }

    /// <summary>Pfad auf dem Server mit dessen Namen davor.</summary>
    public static string DisplayPath(ServerFileInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return (Uri.TryCreate(info.Server, UriKind.Absolute, out var server) ? server.Authority + "/" : "") + info.Path;
    }

    /// <summary>Liest die Begleitdatei im Ordner <paramref name="folder"/>; null, wenn sie fehlt, unlesbar oder von einer neueren Version ist.</summary>
    public static ServerFileInfo? Read(string folder)
    {
        try
        {
            var info = JsonSerializer.Deserialize<ServerFileInfo>(AtomicFile.ReadAllBytes(System.IO.Path.Combine(folder, InfoName)), Json);
            return info is null || info.Format != ServerFileInfo.CurrentFormat || LocalFile(folder, info) is null ? null : info;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException || FileProblems.IsExpected(ex))
        {
            return null;
        }
    }

    /// <summary>Schreibt die Begleitdatei (nur für den Benutzer lesbar).</summary>
    /// <exception cref="IOException">Nicht geschrieben.</exception>
    /// <exception cref="UnauthorizedAccessException">Keine Rechte.</exception>
    public static void Write(string folder, ServerFileInfo info) =>
        AtomicFile.Write(System.IO.Path.Combine(folder, InfoName), JsonSerializer.SerializeToUtf8Bytes(info, Json), ownerOnly: true);

    /// <summary>Voller Pfad der Arbeitsdatei; null, wenn die Angabe den Ordner der Datei verließe.</summary>
    public static string? LocalFile(string folder, ServerFileInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return Inside(folder, info.LocalPath);
    }

    /// <summary>
    /// <paramref name="relative"/> im Ordner <paramref name="folder"/>; null, wenn der Pfad ihn verließe, absolut ist oder unter
    /// Windows keine gewöhnliche Datei meint (Gerätename, Datenstrom). Für alle Pfade, die vom Server kommen.
    /// </summary>
    public static string? Inside(string folder, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        var parts = relative.Split('/', '\\');
        if (parts[0].Length == 0 || parts.Any(p => p is not (".." or ".") && !IsSafeName(p))) return null;
        try
        {
            var root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine([root, .. parts]));
            return full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Ist <paramref name="name"/> auf jedem System ein gewöhnlicher Datei- oder Ordnername: keine Steuer- und Sonderzeichen,
    /// kein Gerätename von Windows (CON, COM1 …), kein Punkt oder Leerzeichen am Ende, höchstens 200 Zeichen?
    /// </summary>
    public static bool IsSafeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is 0 or > 200 || name[^1] is '.' or ' ' || name[0] == ' ') return false;
        if (name.Any(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')) return false;
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³'));
    }

    private static bool IsAccount(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigit);
}
