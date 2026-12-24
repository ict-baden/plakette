// SPDX-License-Identifier: MIT
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Production;

/// <summary>
/// Fingerabdruck einer Vorlage: SHA-256 (Hex, Kleinbuchstaben) über das Dateiformat (<see cref="LabelFile.Serialize"/>),
/// das für gleiche Inhalte gleiche Bytes schreibt. Grundlage der Freigabeliste und des Änderungsprotokolls.
/// </summary>
public static class TemplateHash
{
    /// <summary>Der Fingerabdruck des Dokuments.</summary>
    public static string Of(LabelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Of(LabelFile.Serialize(document));
    }

    /// <summary>Der Fingerabdruck eines schon geschriebenen Dokuments (Text von <see cref="LabelFile.Serialize"/>).</summary>
    public static string Of(string serialized)
    {
        ArgumentNullException.ThrowIfNull(serialized);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)));
    }

    /// <summary>Der Fingerabdruck einer Datei, so wie Plakette sie öffnet (geladen und normalisiert).</summary>
    /// <exception cref="LabelFileException">Datei fehlt oder ist kaputt.</exception>
    public static string OfFile(string path) => Of(LabelFile.Load(path));

    /// <summary>Kurzform für die Anzeige (die ersten 12 Zeichen).</summary>
    public static string Short(string? hash) => hash is { Length: > 12 } ? hash[..12] : hash ?? "";
}

/// <summary>
/// Archiv neben dem Protokoll: jede gedruckte bzw. gespeicherte Fassung einer Vorlage (<c>vorlagen/&lt;hash&gt;.plakette</c>,
/// einmal je Inhalt) und – mit <see cref="ProductionSettings.StoreValues"/> – das gesendete ZPL je Auftrag
/// (<c>auftraege/JJJJ-MM/&lt;kennung&gt;.zpl.gz</c>) für den Nachdruck.
/// </summary>
public sealed class ProductionArchive(string folder)
{
    /// <summary>Größte Länge eines archivierten Auftrags beim Lesen (entpackt).</summary>
    public const long MaxJobBytes = Zpl.ZplWriter.MaxJobBytes;

    /// <summary>Der Ordner des Protokolls.</summary>
    public string Folder { get; } = Path.GetFullPath(folder);

    /// <summary>Legt die Fassung ab, wenn es sie noch nicht gibt.</summary>
    /// <exception cref="ProductionException">Nicht beschreibbar.</exception>
    public void StoreTemplate(string hash, string serialized)
    {
        ArgumentNullException.ThrowIfNull(serialized);
        string path = TemplatePath(hash);
        if (File.Exists(path)) return;
        Write(path, Encoding.UTF8.GetBytes(serialized));
    }

    /// <summary>Die abgelegte Fassung als Dokument; null = nicht im Archiv.</summary>
    public LabelDocument? LoadTemplate(string? hash)
    {
        if (hash is null || !ApiToken.IsHash(hash)) return null;
        string path = TemplatePath(hash);
        if (!File.Exists(path)) return null;
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            // Nur eine unveränderte Fassung zählt
            return TemplateHash.Of(text) == hash ? LabelFile.Deserialize(text) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LabelFileException)
        {
            return null;
        }
    }

    /// <summary>Legt das gesendete ZPL eines Auftrags gepackt ab.</summary>
    /// <returns>Pfad relativ zum Ordner des Protokolls (für <see cref="ProductionEvent.Archive"/>).</returns>
    /// <exception cref="ProductionException">Nicht beschreibbar.</exception>
    public string StoreJob(string id, DateTimeOffset time, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string relative = Path.Combine("auftraege", time.ToString("yyyy-MM", CultureInfo.InvariantCulture), id + ".zpl.gz");
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(data);
        Write(Path.Combine(Folder, relative), buffer.ToArray());
        return relative.Replace('\\', '/');
    }

    /// <summary>Das archivierte ZPL eines Eintrags; prüft den Hash. null = kein Archiv.</summary>
    /// <exception cref="ProductionException">Archiv fehlt, ist beschädigt oder verändert.</exception>
    public byte[]? LoadJob(ProductionEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Archive is not { Length: > 0 } relative) return null;
        // Nur Pfade im Archiv, nie außerhalb (die Zeile könnte verändert sein)
        string path = Path.GetFullPath(Path.Combine(Folder, relative));
        if (!path.StartsWith(Path.Combine(Folder, "auftraege") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ProductionException(ProductionStrings.Production_Archive_Damaged);
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = zip.Read(chunk)) > 0)
            {
                if (output.Length + read > MaxJobBytes) throw new ProductionException(ProductionStrings.Production_Archive_Damaged);
                output.Write(chunk, 0, read);
            }
            var data = output.ToArray();
            if (entry.ArchiveHash is { } expected && Convert.ToHexStringLower(SHA256.HashData(data)) != expected)
                throw new ProductionException(ProductionStrings.Production_Archive_Damaged);
            return data;
        }
        catch (FileNotFoundException ex)
        {
            throw new ProductionException(ProductionStrings.Production_Archive_Missing, ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new ProductionException(ProductionStrings.Production_Archive_Missing, ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new ProductionException(ProductionStrings.Production_Archive_Damaged, ex);
        }
    }

    private string TemplatePath(string hash) => Path.Combine(Folder, "vorlagen", hash.ToLowerInvariant() + LabelFile.Extension);

    private static void Write(string path, byte[] bytes)
    {
        try
        {
            Library.ServerFiles.RefuseWrite(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Settings.AtomicFile.Write(path, bytes, ownerOnly: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProductionException(string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Log_WriteFailed, path, ex.Message), ex);
        }
    }
}
