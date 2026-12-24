// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Runtime.CompilerServices;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.UI.Designer;

namespace Plakette;

/// <summary>Warum das offene Etikett gerade nicht bearbeitet werden darf.</summary>
internal enum EditLockReason
{
    /// <summary>Bearbeiten erlaubt.</summary>
    None,
    /// <summary>Betriebsart „nur lesen“ oder „nur drucken“ (Einstellung bzw. Richtlinie).</summary>
    Operator,
    /// <summary>Kennwortschutz, noch nicht entsperrt.</summary>
    Protected,
    /// <summary>Vorlage der Bibliothek, nicht ausgecheckt.</summary>
    NotCheckedOut,
    /// <summary>Vorlage der Bibliothek, von jemand anderem ausgecheckt.</summary>
    CheckedOutByOther,
    /// <summary>Dokument vom Server: ein Vorgang (Auschecken, Einchecken, Laden) läuft.</summary>
    ServerBusy,
    /// <summary>Dokument von einem anderen Server oder für eine andere Person.</summary>
    ServerOther,
}

/// <summary>Eine Vorlage der Bibliothek, die gerade offen ist.</summary>
/// <param name="Library">Die Bibliothek.</param>
/// <param name="Path">Pfad in der Bibliothek.</param>
/// <param name="CheckOut">Ausgecheckt von; null = frei.</param>
/// <param name="Mine">Von diesem Benutzer an diesem Rechner ausgecheckt.</param>
internal sealed record OpenLibraryItem(TemplateLibrary Library, string Path, LibraryCheckOut? CheckOut, bool Mine);

/// <summary>
/// B14 Bibliothek und Betrieb: Bibliotheken der Einstellungen, Sperren beim Bearbeiten (Betriebsart, Kennwortschutz,
/// Auschecken), Speichern verweigern, nach dem Speichern einchecken.
/// </summary>
internal sealed partial class AppState
{
    private readonly ConditionalWeakTable<DocumentTab, string> _unlocked = new();
    private string? _libraryItemPath;
    private OpenLibraryItem? _libraryItem;

    /// <summary>Bibliothek, Auschecken oder Kennwortschutz haben sich geändert (Designer und Seite Bibliothek zeigen es neu).</summary>
    public event Action? LibraryChanged;

    /// <summary>Der Benutzer in der Bibliothek (Einstellung „Name in der Bibliothek“, sonst Anmeldename).</summary>
    internal LibraryUser LibraryUser => LibraryUser.Current(Settings.LibraryUserName);

    /// <summary>Öffnet eine Bibliothek aus den Einstellungen (oder einen anderen Ordner).</summary>
    /// <exception cref="LibraryException">Ordner fehlt oder ist keine Bibliothek.</exception>
    internal TemplateLibrary OpenLibrary(string root) => TemplateLibrary.Open(root, LibraryUser);

    /// <summary>
    /// Die Vorlage der Bibliothek, wenn <paramref name="path"/> in einer der eingestellten Bibliotheken liegt; sonst null.
    /// Wirft nie.
    /// </summary>
    internal OpenLibraryItem? LibraryItemFor(string? path)
    {
        if (path is null) return null;
        foreach (var root in Settings.LibraryFolders)
        {
            if (!TemplateLibrary.IsLibrary(root)) continue;
            TemplateLibrary library;
            try { library = OpenLibrary(root); }
            catch (LibraryException) { continue; }
            if (library.RelativeOf(path) is not { } relative) continue;
            LibraryCheckOut? checkOut = null;
            try { if (File.Exists(path)) checkOut = library.Get(relative).CheckOut; }
            catch (LibraryException) { }
            return new OpenLibraryItem(library, relative, checkOut, checkOut is not null && library.User.Same(checkOut.User, checkOut.Machine));
        }
        return null;
    }

    /// <summary>Die offene Vorlage der Bibliothek (zwischengespeichert je Pfad, <see cref="RefreshLibraryItem"/> liest neu).</summary>
    internal OpenLibraryItem? CurrentLibraryItem
    {
        get
        {
            if (!string.Equals(_libraryItemPath, DocumentPath, StringComparison.Ordinal))
            {
                _libraryItemPath = DocumentPath;
                _libraryItem = LibraryItemFor(DocumentPath);
            }
            return _libraryItem;
        }
    }

    /// <summary>Liest den Zustand der offenen Vorlage neu (z. B. ein Kollege hat eingecheckt) und meldet die Änderung.</summary>
    internal void RefreshLibraryItem()
    {
        _libraryItemPath = null;
        _ = CurrentLibraryItem;
        LibraryChanged?.Invoke();
    }

    /// <summary>
    /// Die geltende Betriebsart: mit der Startangabe <c>--nur-lesen</c> (B19) „Nur lesen“, sonst die der Einstellungen bzw.
    /// Richtlinie (B14); der Nur-lesen-Schalter der Produktion (B19) wirkt genauso – ein Nur-lesen-Modus für Designer, Speichern und Druck.
    /// </summary>
    internal Core.Library.OperatorMode OperatorMode =>
        Production?.ReadOnlyStart == true || Settings.Production?.ReadOnly == true ? Core.Library.OperatorMode.ReadOnly : Settings.OperatorMode;

    /// <summary>Darf das offene Etikett gerade bearbeitet werden – und wenn nicht, warum?</summary>
    internal EditLockReason EditLock
    {
        get
        {
            if (!OperatorRules.CanEdit(OperatorMode)) return EditLockReason.Operator;
            if (Document.Protection is { } protection && !IsUnlocked(protection)) return EditLockReason.Protected;
            if (CurrentServerDocument is { } server) return ServerEditLock(server);
            if (CurrentLibraryItem is { } item)
            {
                if (item.CheckOut is not null && !item.Mine) return EditLockReason.CheckedOutByOther;
                if (item.CheckOut is null && Settings.LibraryRequireCheckOut) return EditLockReason.NotCheckedOut;
            }
            return EditLockReason.None;
        }
    }

    /// <summary>Ist Bearbeiten gesperrt?</summary>
    internal bool IsEditLocked => EditLock != EditLockReason.None;

    // ================= Kennwortschutz =================

    private bool IsUnlocked(Core.Model.DocumentProtection protection) =>
        _unlocked.TryGetValue(ActiveTab, out var hash) && string.Equals(hash, protection.Hash, StringComparison.Ordinal);

    /// <summary>Entsperrt das offene Etikett für diese Sitzung; false bei falschem Kennwort.</summary>
    internal bool TryUnlock(string password)
    {
        if (Document.Protection is not { } protection) return true;
        if (!DocumentProtector.Verify(Document, password)) return false;
        _unlocked.AddOrUpdate(ActiveTab, protection.Hash);
        LibraryChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Ändert das offene Etikett als ein Schritt, der sich rückgängig machen lässt (über den Designer, wenn er angemeldet
    /// ist; sonst direkt mit „ungespeichert“). false = nichts geändert.
    /// </summary>
    internal bool ApplyEdit(Action<Core.Model.LabelDocument> change, string description)
    {
        if (EditDocument is { } edit) return edit(change, description);
        change(Document);
        MarkEdited();
        DocumentChanged?.Invoke();
        return true;
    }

    /// <summary>Der Designer meldet hier seine Änderung mit Rückgängig an (Änderung, Beschreibung → geändert?).</summary>
    internal Func<Action<Core.Model.LabelDocument>, string, bool>? EditDocument { get; set; }

    /// <summary>Setzt den Kennwortschutz (das Etikett bleibt für diese Sitzung entsperrt) – eine Änderung, die gespeichert werden muss.</summary>
    internal void Protect(string password)
    {
        ApplyEdit(document => DocumentProtector.Protect(document, password), LibraryStrings.Library_Protect_Step);
        if (Document.Protection is { } protection) _unlocked.AddOrUpdate(ActiveTab, protection.Hash);
        LibraryChanged?.Invoke();
    }

    /// <summary>Hebt den Kennwortschutz auf (nur entsperrt möglich) – eine Änderung, die gespeichert werden muss.</summary>
    internal void Unprotect()
    {
        if (Document.Protection is null || IsEditLocked) return;
        ApplyEdit(DocumentProtector.Unprotect, LibraryStrings.Library_Unprotect_Step);
        LibraryChanged?.Invoke();
    }

    /// <summary>Sperrt ein entsperrtes, geschütztes Etikett wieder (bis zur nächsten Eingabe des Kennworts).</summary>
    internal void Relock()
    {
        _unlocked.Remove(ActiveTab);
        LibraryChanged?.Invoke();
    }

    // ================= Speichern =================

    /// <summary>
    /// Wird nicht gespeichert? Betriebsart ohne Speichern, gesperrter Kennwortschutz, Vorlage der Bibliothek nicht (von
    /// diesem Benutzer) ausgecheckt. true = verweigert (mit Meldung).
    /// </summary>
    private bool RefuseSave(string full)
    {
        string? reason = null;
        if (!OperatorRules.CanSave(OperatorMode))
            reason = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_SaveRefused, Cli.Batch.Modes.Name(OperatorMode));
        else if (Document.Protection is { } protection && !IsUnlocked(protection))
            reason = LibraryStrings.Library_Lock_ProtectedSave;
        else if (ServerSaveRefusal(full) is { } server)
            reason = server;
        else if (File.Exists(full) && LibraryItemFor(full) is { } item)
        {
            if (item.CheckOut is not null && !item.Mine)
                reason = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Error_Locked, item.Path, item.CheckOut.User, item.CheckOut.Machine,
                    item.CheckOut.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
            else if (item.CheckOut is null && Settings.LibraryRequireCheckOut)
                reason = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Lock_CheckOutFirst, item.Path);
        }
        if (reason is null) return false;
        Report(NoticeKind.Error, reason);
        return true;
    }

    /// <summary>Nach dem Speichern: eine neue Datei in einer Bibliothek bekommt gleich ihre erste Version.</summary>
    private void AfterSave(string full, bool existed)
    {
        if (existed) { RefreshLibraryItem(); return; }
        if (LibraryItemFor(full) is not { } item) return;
        try
        {
            item.Library.Commit(item.Path, LibraryStrings.Library_Version_Created);
            Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Saved_First, item.Path));
        }
        catch (LibraryException ex)
        {
            Report(NoticeKind.Warning, ex.Message);
        }
        RefreshLibraryItem();
    }

    // ================= Auschecken der offenen Vorlage =================

    /// <summary>Checkt die offene Vorlage aus (Sperre für alle anderen).</summary>
    internal void CheckOutCurrent()
    {
        if (CurrentLibraryItem is not { } item) return;
        try
        {
            // Erst den Stand der Bibliothek laden, falls jemand seit dem Öffnen eingecheckt hat
            var before = File.GetLastWriteTimeUtc(item.Library.FullPath(item.Path));
            item.Library.CheckOut(item.Path);
            if (!IsDirty && DocumentPath is { } path && File.GetLastWriteTimeUtc(path) != before) OpenFile(path);
            Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_CheckedOut, item.Path));
        }
        catch (LibraryException ex)
        {
            Report(NoticeKind.Error, ex.Message);
        }
        RefreshLibraryItem();
    }

    /// <summary>Speichert (falls nötig) und checkt die offene Vorlage mit Kommentar ein. false bei einem Fehler (mit Meldung).</summary>
    internal bool CheckInCurrent(string comment)
    {
        if (CurrentLibraryItem is not { } item || DocumentPath is not { } path) return false;
        if (IsDirty && !SaveTo(path)) return false;
        try
        {
            var version = item.Library.CheckIn(item.Path, comment);
            Report(NoticeKind.Success, version is null
                ? string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CheckedInUnchanged, item.Path)
                : string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_CheckedIn, item.Path, version.Number));
            RefreshLibraryItem();
            return true;
        }
        catch (LibraryException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            RefreshLibraryItem();
            return false;
        }
    }

    /// <summary>Verwirft das Auschecken: die Datei bekommt den Stand der letzten Version und wird neu geladen.</summary>
    internal void DiscardCheckOutCurrent()
    {
        if (CurrentLibraryItem is not { } item || DocumentPath is not { } path) return;
        try
        {
            item.Library.DiscardCheckOut(item.Path);
            OpenFile(path);
            Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Discarded, item.Path));
        }
        catch (LibraryException ex)
        {
            Report(NoticeKind.Error, ex.Message);
        }
        RefreshLibraryItem();
    }

    /// <summary>Meldet eine Änderung in der Bibliothek an alle Seiten.</summary>
    internal void NotifyLibraryChanged() => RefreshLibraryItem();
}
