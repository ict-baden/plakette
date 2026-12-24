// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;

namespace Plakette.Core.Extensibility;

/// <summary>Ergebnis einer Datei der Stapel-Umwandlung (E13).</summary>
/// <param name="Source">Quelldatei.</param>
/// <param name="Target">Geschriebene <c>.plakette</c>-Datei; null bei einem Fehler oder wenn übersprungen.</param>
/// <param name="Report">Bericht des Importers; null bei einem Fehler.</param>
/// <param name="Error">Fehler bzw. Grund des Überspringens in der Sprache der Oberfläche; null = umgewandelt.</param>
/// <param name="Skipped">Übersprungen statt gescheitert (UX-011): das Ziel gibt es schon.</param>
/// <param name="Problem">Maschinenlesbarer Grund des Fehlers (z. B. Passwort fehlt), wie <see cref="LabelImportException.Problem"/>.</param>
/// <param name="SecretKey">Schlüssel des geheimen Werts, der fehlt bzw. nicht passt; null = keiner.</param>
public sealed record BatchConversion(string Source, string? Target, ImportReport? Report, string? Error, BatchSkip Skipped = BatchSkip.None,
    ImportProblem Problem = ImportProblem.None, string? SecretKey = null);

/// <summary>Warum eine Datei der Stapel-Umwandlung übersprungen wurde.</summary>
public enum BatchSkip
{
    /// <summary>Nicht übersprungen (umgewandelt oder gescheitert).</summary>
    None,
    /// <summary>Die Zieldatei gibt es schon (ohne Überschreiben) – kein Fehler, ein zweiter Lauf setzt so wieder auf.</summary>
    TargetExists,
}

/// <summary>
/// Import über den <see cref="ModuleCatalog"/>: eine Datei öffnen (Oberfläche, Befehlszeile) oder einen ganzen Ordner
/// umwandeln (Stapel-Umwandlung E13, Befehl von B14). Das Ergebnis ist normalisiert.
/// </summary>
public static class LabelImport
{
    /// <summary>Größe des Kopfs, den <see cref="ILabelImporter.CanImport"/> sieht.</summary>
    public const int HeaderBytes = 4096;

    /// <summary>Gibt es einen Importer für die Datei (nur nach Endung)?</summary>
    public static bool HasImporterFor(ModuleCatalog catalog, string path)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(path);
        var extension = Path.GetExtension(path);
        return catalog.Importers.Any(i => i.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Die Importer, die die Umwandlung ganzer Ordner nimmt: alle außer dem Import von Bilddateien (C18c,
    /// <see cref="Import.Raster.PictureImports.IsSkippedInFolders"/>) – Vorlagenordner enthalten Logos und Hintergrundbilder,
    /// die keine eigenen Etiketten werden sollen. Eine einzelne Bilddatei öffnet und importiert sich weiter.
    /// </summary>
    public static IEnumerable<ILabelImporter> FolderImporters(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.Importers.Where(i => !Import.Raster.PictureImports.IsSkippedInFolders(i));
    }

    /// <summary>Nimmt die Umwandlung ganzer Ordner die Datei (nur nach Endung, <see cref="FolderImporters"/>)?</summary>
    public static bool HasFolderImporterFor(ModuleCatalog catalog, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var extension = Path.GetExtension(path);
        return FolderImporters(catalog).Any(i => i.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Liest eine Datei mit dem passenden Importer; Fehler als <see cref="LabelImportException"/> (übersetzt, ohne Geheimnisse).</summary>
    public static ImportResult ImportFile(ModuleCatalog catalog, string path, ImportOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        string name = Path.GetFileName(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > options.MaxInputBytes)
                throw new LabelImportException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_TooLarge, name, options.MaxInputBytes / (1024 * 1024)));
            var header = new byte[(int)Math.Min(HeaderBytes, stream.Length)];
            stream.ReadExactly(header);
            stream.Position = 0;
            var importer = catalog.FindImporter(path, header) ?? throw new LabelImportException(NoImporterMessage(catalog, path));
            // Ausschnitt und Etikettengröße gibt es nur bei Seiten eines PDF oder Bildes – nie still übergehen
            if (Import.Raster.PageFitOptions.IsRequested(options) && !string.Equals(importer.Id, Import.Raster.ImageFileImporter.ImporterId, StringComparison.OrdinalIgnoreCase))
                throw new LabelImportException(string.Format(CultureInfo.CurrentCulture, PrinterImportStrings.PrinterImport_Fit_Error_NotPicture, name));
            var effective = options.SourcePath is null ? WithSource(options, Path.GetFullPath(path)) : options;
            var result = importer.Import(stream, name, effective, cancellationToken);
            LabelValidator.Normalize(result.Document);
            // UX-003: lesbare Namen statt Kennungen in Objektliste und Meldungen
            ItemNames.AssignMissing(result.Document);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LabelImportException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_Failed, name, FileProblems.Describe(ex)), ex);
        }
        catch (LabelFileException ex)
        {
            throw new LabelImportException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is not (LabelImportException or OperationCanceledException or OutOfMemoryException))
        {
            // Unerwarteter Fehler eines Importers: nur der Typ, seine Meldung ist nicht übersetzt und kann Geheimnisse enthalten
            Trace.TraceWarning($"Plakette: Import von {name} gescheitert: {ex.GetType().Name}{Environment.NewLine}{ex.StackTrace}");
            throw new LabelImportException(string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_Failed, name, ex.GetType().Name));
        }
    }

    /// <summary>
    /// Warum kein Importer die Datei liest: Inhalt passt nicht zur Endung (z. B. eine <c>.txt</c> ohne ZPL) oder keine
    /// bekannte Endung.
    /// </summary>
    private static string NoImporterMessage(ModuleCatalog catalog, string path)
    {
        string name = Path.GetFileName(path);
        var extension = Path.GetExtension(path);
        var matching = catalog.Importers.Where(i => i.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)).Select(i => i.DisplayName).ToList();
        if (matching.Count == 1)
            return string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_NotRecognized, name, matching[0]);
        // Mehrere Importer für die Endung (z. B. .prn/.txt seit C18): Liste statt Satz in der Einzahl
        if (matching.Count > 1)
            return string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_NotRecognizedAny, name, string.Join(", ", matching));
        return string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_NoImporter, name);
    }

    /// <summary>
    /// Wandelt alle Dateien eines Ordners um, für die es einen Importer gibt (ohne Bilddateien, <see cref="FolderImporters"/>), und schreibt je Datei
    /// <c>Name.plakette</c> nach <paramref name="outputFolder"/> (Unterordner wie in der Quelle). Vorhandene Dateien bleiben,
    /// außer mit <paramref name="overwrite"/> (übersprungen, kein Fehler). Eine Datei, die scheitert, hält den Stapel nicht
    /// auf.
    /// </summary>
    public static IReadOnlyList<BatchConversion> ConvertFolder(ModuleCatalog catalog, string inputFolder, string outputFolder, ImportOptions options,
        bool recursive, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrEmpty(inputFolder);
        ArgumentException.ThrowIfNullOrEmpty(outputFolder);
        ArgumentNullException.ThrowIfNull(options);
        var results = new List<BatchConversion>();
        var files = Directory.EnumerateFiles(inputFolder, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .Where(f => !LabelFile.IsLabelPath(f) && HasFolderImporterFor(catalog, f)).Order(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(inputFolder, file);
            var target = Path.Combine(outputFolder, Path.ChangeExtension(relative, LabelFile.Extension));
            if (!overwrite && File.Exists(target))
            {
                results.Add(new BatchConversion(file, null, null, string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_TargetExists, Path.GetFileName(target)), BatchSkip.TargetExists));
                continue;
            }
            try
            {
                var result = ImportFile(catalog, file, WithSource(options, Path.GetFullPath(file)), cancellationToken);
                LabelFile.Save(result.Document, target);
                results.Add(new BatchConversion(file, target, result.Report, null));
            }
            catch (LabelImportException ex)
            {
                results.Add(new BatchConversion(file, null, null, ex.Message, BatchSkip.None, ex.Problem, ex.SecretKey));
            }
            catch (LabelFileException ex)
            {
                results.Add(new BatchConversion(file, null, null, ex.Message));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                // Fehler eines Moduls: nur der Typ, seine Meldung kann Geheimnisse enthalten
                Trace.TraceWarning($"Plakette: Import von {Path.GetFileName(file)} gescheitert: {ex.GetType().Name}");
                results.Add(new BatchConversion(file, null, null, string.Format(CultureInfo.CurrentCulture, Strings.Core_Import_Failed, Path.GetFileName(file), ex.GetType().Name)));
            }
        }
        return results;
    }

    private static ImportOptions WithSource(ImportOptions options, string path) => new()
    {
        SourcePath = path,
        Settings = options.Settings,
        Secrets = options.Secrets,
        Culture = options.Culture,
        MaxInputBytes = options.MaxInputBytes,
    };
}
