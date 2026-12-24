// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Setzerei.Client;

namespace Plakette;

/// <summary>Kopie des offenen Etiketts für „Auf dem Server speichern“, mit dem, worauf sie verweist.</summary>
/// <param name="Copy">Kopie; ihre Pfade werden beim Speichern angepasst.</param>
/// <param name="Links">Bilder und Tabellen neben der Vorlage.</param>
/// <param name="Tab">Der Reiter, aus dem sie stammt.</param>
/// <param name="Content">Sein Inhalt zu diesem Zeitpunkt.</param>
/// <param name="Counters">Die Stände seiner gemerkten Zähler; ein Druck bis zum Speichern zählt darin weiter.</param>
/// <param name="Path">Die Datei auf diesem Computer, neben der die Stände liegen; null = nicht gespeichert oder selbst vom Server.</param>
internal sealed record ServerSaveDraft(LabelDocument Copy, IReadOnlyList<ServerLinkedFile> Links, DocumentTab Tab, string Content, UnsavedCounters Counters, string? Path);

/// <summary>
/// Die Seite <i>Bibliothek</i> für die Setzerei: Fassungen ansehen und vergleichen, einchecken und verwerfen auch ohne offenen
/// Reiter, das offene Etikett als neue Datei auf den Server legen.
/// </summary>
internal sealed partial class AppState
{
    private ServerLibrary? _serverLibrary;

    /// <summary>Die Ablage der Setzerei: Ordner, Vorlagen, Fassungen, Ordnen.</summary>
    internal ServerLibrary ServerLibrary => _serverLibrary is { } library && ReferenceEquals(library.Connection, Server) ? library : _serverLibrary = new ServerLibrary(Server);

    /// <summary>Der Reiter, in dem die Datei vom Server offen ist; null = in keinem.</summary>
    internal DocumentTab? ServerTabOf(string fileId) => Tabs.FirstOrDefault(t => ServerDocumentOf(t) is { } d && d.Id == fileId && ServerDocuments.IsCurrent(d));

    /// <summary>Gleicht ein offenes Dokument ab, nachdem sich die Datei auf dem Server geändert hat (umbenannt, verschoben, gelöscht, zurückgeholt).</summary>
    internal async Task RefreshServerTabAsync(string fileId)
    {
        if (ServerTabOf(fileId) is { } tab && ServerDocumentOf(tab) is { } document) await ServerDocuments.RefreshAsync(document);
    }

    // ================= Fassungen =================

    /// <summary>
    /// Lädt eine Fassung zum Ansehen oder Vergleichen. Bilder und Tabellen kommen aus dem Ordner der Arbeitsdatei, also so, wie sie jetzt
    /// auf dem Server liegen.
    /// </summary>
    /// <exception cref="ServerException">Nicht geladen.</exception>
    /// <exception cref="LabelFileException">Die Fassung ist unlesbar.</exception>
    private async Task<(LabelDocument Label, ServerDocument Document)> LoadServerRevisionAsync(string fileId, string revision, CancellationToken ct)
    {
        var document = await ServerDocuments.OpenAsync(fileId, keepContent: true, ct);
        var content = await ServerLibrary.RevisionAsync(fileId, revision, ct);
        var label = await Task.Run(() => LabelFile.Deserialize(Encoding.UTF8.GetString(content.Bytes)), ct);
        LabelImages.SetBaseDirectory(label, Path.GetDirectoryName(document.WorkFile));
        return (label, document);
    }

    /// <summary>Öffnet eine Fassung als neues, unbenanntes Etikett in einem eigenen Reiter; auf dem Server ändert sich nichts. false mit Meldung.</summary>
    internal async Task<bool> OpenServerRevisionAsync(string fileId, string revision, CancellationToken ct = default)
    {
        try
        {
            var (label, document) = await LoadServerRevisionAsync(fileId, revision, ct);
            // Der Ordner der Arbeitsdatei wird später aufgeräumt: Bilder kommen in das Etikett, Tabellen beim Speichern neben die Datei
            Detach(label, document, static full => full);
            LabelImages.SetBaseDirectory(label, null);
            NewTab().ServerSource = document;
            ReplaceDocument(label, edited: false);
            Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Library_RevisionOpened, revision, document.ServerPath));
            return true;
        }
        catch (Exception ex) when (ex is ServerException or LabelFileException or ImageDecodeException || FileProblems.IsExpected(ex))
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
    }

    /// <summary>Vergleicht zwei Fassungen; null mit Meldung, wenn es nicht geht.</summary>
    internal async Task<LabelComparison?> CompareServerRevisionsAsync(string fileId, string before, string after, CancellationToken ct = default)
    {
        try
        {
            var (old, _) = await LoadServerRevisionAsync(fileId, before, ct);
            var (now, _) = await LoadServerRevisionAsync(fileId, after, ct);
            return await Task.Run(() => LabelDiff.Compare(old, now, SystemClock.Instance), ct);
        }
        catch (Exception ex) when (ex is ServerException or LabelFileException)
        {
            Report(NoticeKind.Error, ex.Message);
            return null;
        }
    }

    // ================= Einchecken und verwerfen ohne offenen Reiter =================

    /// <summary>
    /// Checkt eine Datei ein: den Stand ihres Reiters oder, wenn sie nicht offen ist, den zuletzt gespeicherten Zwischenstand. false mit Meldung.
    /// </summary>
    internal async Task<bool> CheckInServerFileAsync(string fileId, string? comment)
    {
        if (ServerTabOf(fileId) is { } tab)
        {
            SwitchTab(tab);
            return await CheckInServerAsync(comment);
        }
        return await ServerFileWorkAsync(fileId, async (document, ct) =>
        {
            bool changed = await ServerDocuments.CheckInAsync(document, comment, ct);
            Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, changed ? ServerStrings.Server_CheckedIn : ServerStrings.Server_CheckedInUnchanged, document.ServerPath, document.Info.Revision));
        });
    }

    /// <summary>
    /// Ein Vorgang an einer Datei ohne offenen Reiter; der Benutzer kann ihn im Hauptfenster abbrechen. Den Zustand danach holt die
    /// Ansicht, die ihn begonnen hat. false mit Meldung.
    /// </summary>
    private async Task<bool> ServerFileWorkAsync(string fileId, Func<ServerDocument, CancellationToken, Task> work)
    {
        ServerOpening?.Cancel.Cancel();
        using var cancel = new CancellationTokenSource();
        var running = new ServerOpening(cancel) { IsWork = true };
        ShowOpening(running);
        ServerDocument? document = null;
        try
        {
            document = await ServerDocuments.OpenAsync(fileId, keepContent: true, cancel.Token);
            await work(document, cancel.Token);
            return true;
        }
        catch (ServerException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        catch (OperationCanceledException)
        {
            if (document is not null) Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Work_Cancelled, document.ServerPath));
            return false;
        }
        finally
        {
            if (ReferenceEquals(ServerOpening, running)) ShowOpening(null);
        }
    }

    /// <summary>Verwirft die eigenen Änderungen an einer Datei und gibt sie frei (nur nach Rückfrage). false mit Meldung.</summary>
    internal async Task<bool> DiscardServerFileAsync(string fileId)
    {
        if (ServerTabOf(fileId) is { } tab)
        {
            SwitchTab(tab);
            return await DiscardServerAsync();
        }
        return await ServerFileWorkAsync(fileId, async (document, ct) =>
        {
            await ServerDocuments.DiscardAsync(document, ct);
            Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Discarded, document.ServerPath));
        });
    }

    // ================= Neue Datei auf den Server =================

    /// <summary>
    /// Kopie des offenen Etiketts für den Server mit ihren Bildern und Tabellen; null mit Meldung, wenn es gerade nicht gespeichert werden darf.
    /// </summary>
    internal async Task<ServerSaveDraft?> DraftForServerAsync()
    {
        string? reason = !OperatorRules.CanSave(OperatorMode) ? string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_SaveRefused, Cli.Batch.Modes.Name(OperatorMode))
            : Document.Protection is { } protection && !IsUnlocked(protection) ? LibraryStrings.Library_Lock_ProtectedSave : null;
        if (reason is not null)
        {
            Report(NoticeKind.Error, reason);
            return null;
        }
        DataSources.RefreshEmbedded(Document);
        var content = LabelFile.Serialize(Document);
        var folder = LabelImages.BaseDirectory(Document) ?? (DocumentPath is { } path ? Path.GetDirectoryName(path) : null);
        var (tab, counters, server) = (ActiveTab, ActiveTab.Counters, Server.Address);
        // Eine zweite Vorlage aus einer vom Server zählt für sich
        var file = CurrentServerDocument is null ? DocumentPath : null;
        return await Task.Run(() =>
        {
            var copy = LabelFile.DeserializeExact(content);
            LabelImages.SetBaseDirectory(copy, folder);
            return new ServerSaveDraft(copy, ServerUpload.LinksOf(copy, folder, server), tab, content, counters, file);
        });
    }

    /// <summary>
    /// Legt den Entwurf als neue Datei auf den Server und öffnet sie: im selben Reiter, wenn sich dort seither nichts geändert hat und er
    /// nicht selbst ein Dokument vom Server zeigt, sonst in einem neuen. Ausgecheckt wird sie nicht.
    /// </summary>
    /// <returns>Die neue Datei.</returns>
    /// <exception cref="ServerException">Nicht gespeichert; auf dem Server und hier bleibt alles, wie es war.</exception>
    internal async Task<FileItem> SaveNewOnServerAsync(ServerSaveDraft draft, FolderItem? folder, string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        // Jeder Versuch mit einer frischen Kopie: Ein gescheiterter hat ihre Pfade schon angepasst
        var saved = await Task.Run(() =>
        {
            var copy = LabelFile.DeserializeExact(draft.Content);
            var directory = LabelImages.BaseDirectory(draft.Copy);
            LabelImages.SetBaseDirectory(copy, directory);
            var links = ServerUpload.LinksOf(copy, directory, Server.Address);
            foreach (var link in links) link.Upload = draft.Links.FirstOrDefault(l => l.Written == link.Written)?.Upload ?? false;
            return ServerUpload.SaveNewAsync(Server, copy, links, folder, name, ct);
        }, ct);

        string path = ServerConnection.Clean(saved.File.Path);
        bool here = ReferenceEquals(draft.Tab, ActiveTab) && CurrentServerDocument is null && LabelFile.Serialize(Document) == draft.Content;
        try
        {
            var document = await ServerDocuments.OpenAsync(saved.File.Id, ct: CancellationToken.None);
            // Während des Ladens kann weitergearbeitet worden sein
            here = here && ReferenceEquals(draft.Tab, ActiveTab) && LabelFile.Serialize(Document) == draft.Content;
            // Was davon schon gedruckt ist, bleibt vergeben (vor dem Öffnen: Die Seite Drucken zeigt gleich die nächste Nummer)
            draft.Counters.Copied(document.WorkFile, draft.Copy, draft.Path);
            if (!here) OpenInNewTab(document.WorkFile, OpenFile);
            // Wie nach dem ersten Speichern hier (SaveTo): Wer die Stände noch hält, zählt neben der Datei weiter
            else if (OpenFile(document.WorkFile)) draft.Counters.Saved(document.WorkFile, draft.Copy);
        }
        catch (ServerException ex)
        {
            Report(NoticeKind.Warning, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_Done, path) + " " + ex.Message);
            return saved.File;
        }
        var text = string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_Done, path);
        if (saved.Renamed.Count > 0) text += " " + string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_Renamed, string.Join(", ", saved.Renamed));
        if (saved.Missing.Count > 0) text += " " + string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Upload_Missing, string.Join(", ", saved.Missing));
        Report(saved.Missing.Count > 0 ? NoticeKind.Warning : NoticeKind.Success, text);
        return saved.File;
    }
}
