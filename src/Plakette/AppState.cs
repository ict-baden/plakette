// SPDX-License-Identifier: MIT
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI;

namespace Plakette;

/// <summary>Art einer Meldung in der Fußleiste.</summary>
public enum NoticeKind
{
    /// <summary>Neutraler Hinweis.</summary>
    Info,

    /// <summary>Eine Aktion ist gelungen (z. B. gespeichert).</summary>
    Success,

    /// <summary>Etwas ist nicht wie erwartet, die Arbeit geht aber weiter.</summary>
    Warning,

    /// <summary>Eine Aktion ist fehlgeschlagen.</summary>
    Error,
}

/// <summary>
/// Gemeinsamer Zustand aller Seiten und Fenster: Einstellungen, das eine offene Etikett (Pfad, ungespeicherte
/// Änderungen), Meldungen. Alle Methoden werden vom Oberflächen-Thread aufgerufen.
/// </summary>
internal sealed partial class AppState : IDisposable
{
    /// <summary>So oft wird eine beim Start gesperrte Einstellungsdatei erneut gelesen (alle 5 s, also gut zwei Minuten lang).</summary>
    private const int SettingsRetries = 25;

    /// <summary>Die Einstellungsdatei; null in Demo und Screenshots (dort wird nichts gespeichert).</summary>
    private readonly SettingsFile? _settingsFile;
    private DispatcherTimer? _settingsRetry;
    private string? _settingsProblem;

    private AppState(PlaketteSettings settings, SettingsFile? settingsFile, bool isDemo, bool strict)
    {
        Settings = settings;
        _settingsFile = settingsFile;
        IsDemo = isDemo;
        Strict = strict;
        Databases = new UI.Databases.DatabaseCache(this);
        (Server, ServerDocuments) = CreateServer(null, null);
        SettingsChanged += (_, now) => ServerSettingsChanged(now);
        DocumentChanged += KeepServerFiles;
        TabsChanged += KeepServerFiles;
    }

    /// <summary>B9: die geladenen Datenbanken des offenen Etiketts (Designer, Datensatz-Browser, Drucken).</summary>
    internal UI.Databases.DatabaseCache Databases { get; }

    /// <summary>Demo oder Screenshots: Einstellungen werden nicht gespeichert.</summary>
    public bool IsDemo { get; }

    /// <summary>
    /// Screenshot-Modus: Fehler nicht als Meldung abfangen, sondern durchreichen, damit ein unvollständiges Bild nie
    /// unbemerkt entsteht.
    /// </summary>
    public bool Strict { get; }

    /// <summary>Die geltenden Einstellungen.</summary>
    public PlaketteSettings Settings { get; private set; }

    /// <summary>Problem beim Start (z. B. Einstellungen oder Etikett nicht lesbar), wird nach dem Öffnen des Fensters gemeldet.</summary>
    public string? StartupProblem { get; private set; }

    /// <summary>
    /// Was mit der Einstellungsdatei gerade nicht stimmt (kaputt, gesperrt, Änderung nicht gespeichert) – für den Hinweis auf
    /// der Seite Einstellungen; null, sobald wieder gespeichert werden konnte.
    /// </summary>
    public string? SettingsProblem
    {
        get => _settingsProblem;
        private set
        {
            if (value == _settingsProblem) return;
            _settingsProblem = value;
            SettingsProblemChanged?.Invoke();
        }
    }

    /// <summary><see cref="SettingsProblem"/> hat sich geändert.</summary>
    public event Action? SettingsProblemChanged;

    /// <summary>Einstellungen geändert (alt, neu).</summary>
    public event Action<PlaketteSettings, PlaketteSettings>? SettingsChanged;
    /// <summary>Eine Meldung für die Fußleiste.</summary>
    public event Action<NoticeKind, string>? Notice;
    /// <summary>Zu einer Seite wechseln (Kürzel aus <see cref="MainWindow.PageSlugs"/>).</summary>
    public event Action<string>? PageRequested;

    // ================= Das Etikett =================

    /// <summary>
    /// Das offene Etikett (es gibt immer eins). Objekte ohne Namen bekommen beim Öffnen automatische Namen („Barcode 1“),
    /// damit Objektliste, Prüfung und Druckseite dieselben Namen nennen (UX-003) – nur im Speicher, die Datei und ihr
    /// Fingerabdruck (Freigabe) bleiben unverändert.
    /// </summary>
    public LabelDocument Document
    {
        get => _openDocument;
        private set
        {
            Core.Model.ItemNames.Register(value);
            _openDocument = value;
        }
    }

    private LabelDocument _openDocument = NewDefaultDocument(null);

    /// <summary>Voller Pfad der Datei, null bei einem noch nie gespeicherten Etikett.</summary>
    public string? DocumentPath { get; private set; }

    /// <summary>Es gibt ungespeicherte Änderungen.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>Dateiname für Titelleiste und Rückfragen („Unbenannt“ ohne Datei); bei Dokumenten vom Server der Name dort.</summary>
    public string DocumentName => DocumentPath is null ? Strings.App_Document_Untitled : CurrentServerDocument?.Name ?? Path.GetFileName(DocumentPath);

    /// <summary>Titel des Hauptfensters: „Plakette – {Dateiname}{*}“.</summary>
    public string WindowTitle => string.Format(IsDemo && !Strict ? Strings.App_Main_WindowTitleDemo : Strings.App_Main_WindowTitle,
        DocumentName, HasUnsaved ? "*" : "");

    /// <summary>Anderes Etikett, anderer Pfad oder geänderter Zustand „ungespeichert“.</summary>
    public event Action? DocumentChanged;

    /// <summary>
    /// Zählt die Etiketten, die nacheinander offen waren: steigt bei Neu und Öffnen und beim Ersetzen des Inhalts ohne
    /// ungespeicherte Änderungen, nicht bei Rückgängig/Wiederholen, Speichern oder „Speichern unter“. So erkennt eine
    /// Seite ein anderes Etikett auch dann, wenn sie die Ereignisse dazwischen nicht gehört hat (aus dem Baum gelöst).
    /// </summary>
    internal int LabelGeneration { get; private set; }

    /// <summary>Rückgängig angefordert (Tastenkürzel); der Designer führt es aus.</summary>
    public event Action? UndoRequested;

    /// <summary>Wiederholen angefordert (Tastenkürzel); der Designer führt es aus.</summary>
    public event Action? RedoRequested;

    /// <summary>Fragt bei ungespeicherten Änderungen nach (setzt das Hauptfenster); null = nicht fragen.</summary>
    public Func<Task<UnsavedChoice>>? AskUnsaved { get; set; }

    /// <summary>Die Dateidialoge (setzt das Hauptfenster); null = keine.</summary>
    public Func<IStorageProvider?>? Storage { get; set; }

    /// <summary>Der aktive Drucker: der Standarddrucker, sonst der erste eingerichtete, sonst null.</summary>
    public PrinterDefinition? ActivePrinter =>
        Settings.Printers.FirstOrDefault(p => p.Id == Settings.DefaultPrinterId) ?? Settings.Printers.FirstOrDefault();

    /// <summary>B10: Fingerabdrücke eigener Druckerbefehle, die in dieser Sitzung bestätigt oder selbst eingegeben wurden (IC-596).</summary>
    private readonly HashSet<string> _trustedCustomCode = new(StringComparer.Ordinal);

    /// <summary>B10: Eigene Druckerbefehle mit diesem Fingerabdruck gelten als bestätigt; null = nichts.</summary>
    internal void TrustCustomCode(string? fingerprint)
    {
        if (fingerprint is not null) _trustedCustomCode.Add(fingerprint);
    }

    /// <summary>B10: Sind die eigenen Befehle mit diesem Fingerabdruck bestätigt (null = keine Befehle)?</summary>
    internal bool IsCustomCodeTrusted(string? fingerprint) => fingerprint is null || _trustedCustomCode.Contains(fingerprint);

    /// <summary>Ein neues, leeres Etikett (ohne Rückfrage).</summary>
    public void NewDocument(LabelSetup? setup = null)
    {
        Document = NewDefaultDocument(UI.Options.NewObjectDefaults.Setup(Settings, setup));
        // B10: Druckervorauswahl – ein neues Etikett ohne Vorgabe druckt mit der Auflösung des aktiven Druckers
        if (setup is null && ActivePrinter is { } printer && Core.Model.Units.SupportedDpi.Contains(printer.Dpi)) Document.Setup.Dpi = printer.Dpi;
        // Ohne Vorgabe bekommt das Etikett das Format der eingelegten Rolle seines Druckers (ohne gemerkte Rolle wie bisher)
        if (setup is null) ApplyLoadedFormat(Document.PrimaryLabel);
        DocumentPath = null;
        IsDirty = false;
        CountNewLabel();
        DocumentChanged?.Invoke();
    }

    /// <summary>Öffnet eine Datei (ohne Rückfrage). Fehler kommen als Meldung; false, wenn nichts geöffnet wurde.</summary>
    public bool OpenFile(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Report(NoticeKind.Error, string.Format(Strings.Core_Format_LoadFailed, path, Strings.Core_File_InvalidPath));
            return false;
        }
        if (!File.Exists(full) && ServerDocuments.IsInternal(full))
        {
            Report(NoticeKind.Warning, ServerStrings.Server_Open_Forgotten);
            return false;
        }
        if (!File.Exists(full) && Settings.RecentFiles.Contains(full, SettingsStore.PathComparer))
        {
            UpdateSettings(s => s with { RecentFiles = s.RecentFiles.Where(p => !SettingsStore.PathComparer.Equals(p, full)).ToArray() });
            Report(NoticeKind.Warning, string.Format(Strings.App_Document_RecentMissing, Path.GetFileName(full)));
            return false;
        }
        // B18: Dateien anderer Formate (Import-Module, z. B. ZPL) als neues, unbenanntes Etikett
        if (OpenImported(full) is { } imported) return imported;
        LabelDocument document;
        byte[] content;
        try
        {
            document = LabelFile.Load(full, out content);
        }
        catch (LabelFileException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        if (RefuseDisabledFeatures(document, full)) return false;
        // B14: ein frisch geöffnetes, geschütztes Etikett ist wieder gesperrt
        Relock();
        Document = document;
        DocumentPath = full;
        IsDirty = false;
        CountNewLabel();
        ServerFileLoaded(full, content);
        Remember(full);
        DocumentChanged?.Invoke();
        return true;
    }

    /// <summary>Speichert in <paramref name="path"/> (ohne Dialog; fehlt die Endung, kommt „.plakette“ dazu). false bei einem Fehler (mit Meldung).</summary>
    public bool SaveTo(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
            if (Path.GetExtension(full).Length == 0) full += LabelFile.Extension;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Report(NoticeKind.Error, string.Format(Strings.Core_Format_SaveFailed, path, Strings.Core_File_InvalidPath));
            return false;
        }
        // B14: Betriebsart, Kennwortschutz und Auschecken der Bibliothek
        if (RefuseSave(full)) return false;
        if (CurrentServerDocument is { } server && SettingsStore.PathComparer.Equals(full, server.WorkFile)) return SaveServerDocument(server);
        bool existed = File.Exists(full);
        // B7: an einem anderen Ort gespeichert – feste relative Bildpfade zeigen weiter auf dieselben Dateien
        string? oldFolder = Core.Rendering.Images.LabelImages.BaseDirectory(Document), newFolder = Path.GetDirectoryName(full);
        bool moved = oldFolder is not null && newFolder is not null && !SettingsStore.PathComparer.Equals(oldFolder, newFolder);
        // Vom Server: Die neue Datei darf nicht auf den internen Ordner zeigen
        var source = moved ? CurrentServerDocument : DocumentPath is null ? ActiveTab.ServerSource : null;
        var detach = source is null ? null : DetachFromServer(source, newFolder!);
        void Prepare(LabelDocument document)
        {
            detach?.Invoke(document);
            if (moved) Core.Rendering.Images.LabelImages.Rebase(document, oldFolder, newFolder);
            // Verweise auf gespeicherte Datenquellen: die mitgenommene Kopie (ohne Passwort) auf den aktuellen Stand
            DataSources.RefreshEmbedded(document);
            // B9: relative Datenbankpfade auf den neuen Ordner umrechnen bzw. Dateien neben dem Etikett relativ speichern
            Core.Data.Databases.DatabasePaths.PrepareSave(document, DocumentPath is { } old ? Path.GetDirectoryName(old) : null, newFolder ?? "");
        }
        // B19: Fassung davor für das Änderungsprotokoll
        var productionBefore = ProductionBefore(full);
        try
        {
            // Erst an einer Kopie: Scheitert das Schreiben, zeigen die Pfade des offenen Etiketts weiter auf dieselben Dateien
            var saved = Document;
            if (moved || detach is not null || Document.Labels.Any(l => l.Databases.Count > 0)) Prepare(saved = LabelFile.DeserializeExact(LabelFile.Serialize(Document)));
            LabelFile.Save(saved, full);
        }
        catch (Exception ex) when (detach is not null && (ex is Core.Rendering.Images.ImageDecodeException || FileProblems.IsExpected(ex)))
        {
            Report(NoticeKind.Error, string.Format(Strings.Core_Format_SaveFailed, Path.GetFileName(full), ex.Message));
            return false;
        }
        catch (LabelFileException ex)
        {
            Report(NoticeKind.Error, ex.Message);
            return false;
        }
        // Dieselben Änderungen am offenen Etikett – nicht die Kopie einsetzen: Auswahl und Rückgängig bleiben
        Prepare(Document);
        Core.Rendering.Images.LabelImages.SetBaseDirectory(Document, newFolder);
        // Vor dem Speichern gedruckt: Die gemerkten Zähler zählen in der Datei weiter
        if (DocumentPath is null) ActiveTab.Counters.Saved(full, Document);
        DocumentPath = full;
        ActiveTab.ServerSource = null;
        IsDirty = false;
        Remember(full);
        ProductionSaved(full, productionBefore);
        DocumentChanged?.Invoke();
        Report(NoticeKind.Success, string.Format(Strings.App_Document_Saved, Path.GetFileName(full)));
        AfterSave(full, existed);
        return true;
    }

    /// <summary>Das Etikett wurde geändert (Designer): jetzt ungespeichert.</summary>
    public void MarkEdited()
    {
        if (IsDirty) return;
        IsDirty = true;
        DocumentChanged?.Invoke();
    }

    /// <summary>Ersetzt den Inhalt des offenen Etiketts (z. B. Rückgängig mit einem Schnappschuss); Pfad bleibt.</summary>
    public void ReplaceDocument(LabelDocument document, bool edited = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        // B7: Rückgängig liefert ein neues Dokument – der Ordner für relative Bildpfade bleibt der der Datei (ohne Datei der
        // bisherige: nach der Wiederherstellung kann es ihn auch ohne Namen geben)
        if (Core.Rendering.Images.LabelImages.BaseDirectory(document) is null)
            Core.Rendering.Images.LabelImages.SetBaseDirectory(document, DocumentPath is { } path
                ? Path.GetDirectoryName(path) : Core.Rendering.Images.LabelImages.BaseDirectory(Document));
        Document = document;
        IsDirty = IsDirty || edited;
        if (!IsDirty) CountNewLabel();
        DocumentChanged?.Invoke();
    }

    /// <summary>Darf das offene Etikett weg? Bei ungespeicherten Änderungen fragen: Speichern, Verwerfen oder Abbrechen.</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (IsDirty && AskUnsaved is not null)
        {
            switch (await AskUnsaved())
            {
                case UnsavedChoice.Save:
                    // Vom Server und nicht übertragen: Darüber entscheidet die nächste Frage
                    if (!await SaveAsync() && (IsDirty || CurrentServerDocument is null)) return false;
                    break;
                case UnsavedChoice.Discard:
                    break;
                default:
                    return false;
            }
        }
        return await ConfirmLeaveServerAsync();
    }

    /// <summary>Neues Etikett (nach Rückfrage bei ungespeicherten Änderungen).</summary>
    public async Task<bool> NewAsync(LabelSetup? setup = null)
    {
        // B18: „Jedes Etikett im eigenen Fenster“ – ein eigenes Plakette statt Ersetzen
        if (UI.Options.AppOptions.StartInNewWindow(this, null)) return false;
        if (!await ConfirmLeaveAsync()) return false;
        NewDocument(setup);
        return true;
    }

    /// <summary>Öffnen mit Dateidialog (nach Rückfrage).</summary>
    public Task<bool> OpenAsync() => OpenPickedAsync(PickOpenPathAsync);

    /// <summary>
    /// Öffnen mit einer eigenen Dateiwahl <paramref name="pick"/> (z. B. „PDF oder Bild importieren“, nur Bilddateien im
    /// Dialog): derselbe Ablauf wie <see cref="OpenAsync"/> – Rückfrage bei ungespeicherten Änderungen, „Jedes Etikett im
    /// eigenen Fenster“. false, wenn nichts geöffnet wurde.
    /// </summary>
    internal async Task<bool> OpenPickedAsync(Func<Task<string?>> pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        if (Settings.OpenInNewWindow && (DocumentPath is not null || IsDirty))
        {
            // B18: erst wählen, dann im eigenen Fenster öffnen – das offene Etikett bleibt unberührt
            var chosen = await pick();
            if (chosen is null) return false;
            if (UI.Options.AppOptions.StartInNewWindow(this, chosen)) return false;
            if (!await ConfirmLeaveAsync()) return false;
            return await OpenFileAskingAsync(chosen);
        }
        if (!await ConfirmLeaveAsync()) return false;
        var path = await pick();
        return path is not null && await OpenFileAskingAsync(path);
    }

    /// <summary>Eine zuletzt verwendete Datei öffnen (nach Rückfrage).</summary>
    public Task<bool> OpenRecentAsync(string path) => OpenPathAsync(path);

    /// <summary>
    /// Eine bestimmte Datei öffnen (nach Rückfrage bei ungespeicherten Änderungen) – zuletzt verwendet oder vom System
    /// übergeben (unter macOS Doppelklick im Finder bzw. „Öffnen mit“, siehe <see cref="App"/>).
    /// </summary>
    public async Task<bool> OpenPathAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (await OpenServerPathAsync(path, newTab: false) is { } opened) return opened;
        if (!await ConfirmLeaveAsync()) return false;
        return await OpenFileAskingAsync(path);
    }

    /// <summary>Speichern; ohne Datei wie „Speichern unter“ (nur als .plakette – Speichern heißt, das Etikett zu sichern).</summary>
    /// <returns>true = gespeichert; bei einem Dokument vom Server erst, wenn der Server den Stand hat.</returns>
    public async Task<bool> SaveAsync()
    {
        if (DocumentPath is not { } path) return await SaveAsAsync();
        if (!SaveTo(path)) return false;
        return CurrentServerDocument is not { } document || await ServerTransferAsync(document);
    }

    /// <summary>Speichern unter mit Dateidialog, nur als .plakette (die weiteren Dateitypen bietet der Designer an).</summary>
    public async Task<bool> SaveAsAsync()
    {
        var target = await PickSaveTargetAsync(Strings.App_Dialog_SaveTitle, [LabelFileType()], LabelFile.Extension);
        return target is { } picked && SaveTo(picked.Path);
    }

    /// <summary>
    /// 1.5: Der Speichern-Dialog mit den Dateitypen <paramref name="types"/> (der erste ist vorgewählt), Name wie das
    /// Etikett, Startort wie beim Öffnen. Gibt den Pfad und den Namen des gewählten Dateityps zurück (null, wenn das System
    /// ihn nicht meldet); null bei Abbruch oder Fehler (mit Meldung).
    /// </summary>
    internal async Task<(string Path, string? SelectedType)?> PickSaveTargetAsync(string title, IReadOnlyList<FilePickerFileType> types, string defaultExtension)
    {
        if (Storage?.Invoke() is not { CanSave: true } storage)
        {
            Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
            return null;
        }
        SaveFilePickerResult result;
        try
        {
            result = await storage.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = DocumentPath is null ? Strings.App_Document_Untitled : Path.GetFileNameWithoutExtension(DocumentName),
                DefaultExtension = defaultExtension.TrimStart('.'),
                ShowOverwritePrompt = true,
                FileTypeChoices = types,
                SuggestedFileType = types.Count > 0 ? types[0] : null,
                SuggestedStartLocation = await StartFolderAsync(storage),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(NoticeKind.Error, string.Format(Strings.App_Document_DialogFailed, ex.Message));
            return null;
        }
        if (result.File is not { } file) return null;
        if (file.TryGetLocalPath() is not { } path)
        {
            Report(NoticeKind.Warning, Strings.App_Document_NoLocalPath);
            return null;
        }
        return (path, result.SelectedFileType?.Name);
    }

    /// <summary>Ordner wählen (Standardordner in den Einstellungen); null bei Abbruch oder Fehler (mit Meldung).</summary>
    public async Task<string?> PickFolderAsync()
    {
        if (Storage?.Invoke() is not { CanPickFolder: true } storage)
        {
            Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
            return null;
        }
        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Strings.App_Dialog_FolderTitle,
                AllowMultiple = false,
                SuggestedStartLocation = await StartFolderAsync(storage),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(NoticeKind.Error, string.Format(Strings.App_Document_DialogFailed, ex.Message));
            return null;
        }
        if (folders.Count == 0) return null;
        if (folders[0].TryGetLocalPath() is { } path) return path;
        Report(NoticeKind.Warning, Strings.App_Document_NoLocalPath);
        return null;
    }

    /// <summary>Rückgängig anfordern (Tastenkürzel).</summary>
    public void RequestUndo()
    {
        // B14: gesperrtes Etikett (nur lesen, Kennwort, nicht ausgecheckt) bleibt, wie es ist
        if (!IsEditLocked) UndoRequested?.Invoke();
    }

    /// <summary>Wiederholen anfordern (Tastenkürzel).</summary>
    public void RequestRedo()
    {
        if (!IsEditLocked) RedoRequested?.Invoke();
    }

    // B12: Dateiarten der Import-Module (eingebaut: ZPL)
    private Task<string?> PickOpenPathAsync() =>
        PickFileAsync(Strings.App_Dialog_OpenTitle, [LabelFileType(), .. ImportFileTypes(), FilePickerFileTypes.All]);

    /// <summary>
    /// Dateidialog zum Öffnen einer Datei mit <paramref name="title"/> und den Dateiarten <paramref name="types"/> (die erste
    /// ist vorgewählt), Startort wie beim Öffnen; null bei Abbruch oder Fehler (mit Meldung).
    /// </summary>
    internal async Task<string?> PickFileAsync(string title, IReadOnlyList<FilePickerFileType> types)
    {
        if (Storage?.Invoke() is not { CanOpen: true } storage)
        {
            Report(NoticeKind.Error, Strings.App_Document_DialogUnavailable);
            return null;
        }
        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = types,
                SuggestedStartLocation = await StartFolderAsync(storage),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(NoticeKind.Error, string.Format(Strings.App_Document_DialogFailed, ex.Message));
            return null;
        }
        if (files.Count == 0) return null;
        if (files[0].TryGetLocalPath() is { } path) return path;
        Report(NoticeKind.Warning, Strings.App_Document_NoLocalPath);
        return null;
    }

    /// <summary>Der Dateityp „Plakette – offenes JSON-Format (*.plakette)“ der Dialoge.</summary>
    internal static FilePickerFileType LabelFileType() => new(Strings.App_FileType_Label)
    {
        Patterns = ["*" + LabelFile.Extension],
        MimeTypes = [LabelFile.MimeType],
    };

    /// <summary>Der Standardordner als Startort der Dialoge, wenn es ihn gibt.</summary>
    private async Task<IStorageFolder?> StartFolderAsync(IStorageProvider storage)
    {
        var folder = Settings.LastFolder;
        if (folder.Length == 0 || !Directory.Exists(folder)) folder = Settings.LabelsFolder;
        if (folder.Length == 0 || !Directory.Exists(folder)) return null;
        try { return await storage.TryGetFolderFromPathAsync(folder); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Datei oben in „zuletzt verwendet“, ihr Ordner wird Standardordner.</summary>
    private void Remember(string path)
    {
        if (ServerDocuments.Find(path) is not null)
        {
            // Vom Server: nur die Datei merken, der interne Ordner taugt nicht als Startort der Dialoge
            UpdateSettings(s => s with { RecentFiles = SettingsStore.WithRecent(s.RecentFiles, path) });
            return;
        }
        UpdateSettings(s => s with
        {
            RecentFiles = SettingsStore.WithRecent(s.RecentFiles, path),
            LastFolder = Path.GetDirectoryName(path) ?? s.LastFolder,
            RecentFolders = Path.GetDirectoryName(path) is { } folder ? SettingsStore.WithRecentFolder(s.RecentFolders, folder) : s.RecentFolders,
        });
    }

    private static LabelDocument NewDefaultDocument(LabelSetup? setup) => LabelValidator.Normalize(new LabelDocument { Setup = setup ?? new LabelSetup() });

    // ================= Öffnen =================

    /// <summary>Normaler Start mit den Einstellungen im Ordner des Benutzers (Windows: %LocalAppData%\Plakette).</summary>
    public static AppState Open()
    {
        var problems = new List<string>();
        SettingsFile? file = null;
        PlaketteSettings settings;
        var layers = Services.Options.SystemSettings.Layers;
        try
        {
            file = new SettingsFile(null, layers.Defaults);
            settings = layers.ApplyPolicies(file.Current);
            if (file.LoadProblem is { } loadProblem) problems.Add(loadProblem);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            settings = new PlaketteSettings();
            problems.Add(string.Format(Strings.App_State_SettingsUnreadable, ex.Message));
        }

        var state = new AppState(settings, file, isDemo: false, strict: false)
        {
            StartupProblem = problems.Count == 0 ? null : string.Join(" ", problems),
            SettingsProblem = file is null ? problems.FirstOrDefault() : file.Problem,
            Layers = layers,
        };
        if (file?.State == SettingsFileState.Unreadable) state.StartSettingsRetry();
        state.WatchSettingsFile();
        return state;
    }

    /// <summary>
    /// Demo und Screenshots: Demo-Etikett und Demo-Drucker (Datei), nichts wird gespeichert. Die Demo legt für den
    /// Demo-Drucker einen eigenen Temp-Ordner an; Screenshots nennen nur einen Pfad und schreiben nichts.
    /// </summary>
    public static AppState OpenDemo(bool strict)
    {
        string folder = strict ? Path.Combine(Path.GetTempPath(), "plakette-demo") : Demo.DemoData.CreateFolder();
        var state = new AppState(Demo.DemoData.Settings(folder), null, isDemo: true, strict) { Document = Demo.DemoData.Document(), DemoFolder = folder };
        return state;
    }

    /// <summary>Zum Start: die Datei aus der Befehlszeile, sonst (falls eingestellt) die zuletzt verwendete.</summary>
    public void OpenOnStart(string? path)
    {
        if (path is null && Settings.OpenLastOnStart && Settings.RecentFiles.FirstOrDefault() is { } last && File.Exists(last)) path = last;
        if (path is null) return;
        // Passt ein PDF oder Bild nicht auf die Etiketten, fragt das Hauptfenster nach der Größe, sobald es offen ist
        if (UI.Import.PictureSizeRequest.For(this, path) is not null)
        {
            PendingPicture = path;
            return;
        }
        // Fehler erst nach dem Öffnen des Fensters zeigen (dann hört jemand zu)
        string? problem = null;
        void Capture(NoticeKind kind, string text) => problem = text;
        Notice += Capture;
        try { OpenFile(path); }
        finally { Notice -= Capture; }
        if (problem is not null) StartupProblem = StartupProblem is null ? problem : StartupProblem + " " + problem;
    }

    // ================= Einstellungen =================

    /// <summary>
    /// Einstellungen ändern und sofort speichern (außer in der Demo). Konnte die Datei beim Start nicht gelesen werden,
    /// sorgt <see cref="SettingsFile"/> dafür, dass sie nicht mit Standardwerten überschrieben wird (Sicherung bzw.
    /// Zusammenführen) – der Hinweis dazu erscheint als Meldung.
    /// </summary>
    public void UpdateSettings(Func<PlaketteSettings, PlaketteSettings> change)
    {
        var old = Settings;
        // Was eine Richtlinie festlegt, bleibt; in die Datei kommt dort der eigene Wert des Benutzers
        var next = Layers.ApplyPolicies(SettingsStore.Normalize(change(old)));
        if (SettingsStore.SameValues(next, old)) return;
        if (_settingsFile is not null)
        {
            SettingsSaveResult result;
            try { result = _settingsFile.Save(Layers.UserPart(next, _settingsFile.Current)); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = new SettingsSaveResult(SettingsSaveStatus.Failed, next, string.Format(Strings.App_State_SettingsSaveFailed, ex.Message));
            }
            next = Layers.ApplyPolicies(result.Settings);
            SettingsProblem = _settingsFile.Problem;
            if (result.Message is { } message)
                Report(result.Status switch
                {
                    SettingsSaveStatus.Failed => NoticeKind.Error,
                    SettingsSaveStatus.Deferred => NoticeKind.Warning,
                    _ => NoticeKind.Info,
                }, message);
            // Noch immer gesperrt: weiter im Hintergrund versuchen, damit die Änderung nicht erst mit der nächsten gespeichert wird
            if (result.Status != SettingsSaveStatus.Deferred) StopSettingsRetry();
            else if (_settingsRetry is null) StartSettingsRetry();
        }
        Settings = next;
        SettingsChanged?.Invoke(old, next);
    }

    /// <summary>Beim Start gesperrte Einstellungsdatei: eine Weile im Hintergrund erneut lesen, statt die ganze Sitzung mit Standardwerten zu laufen.</summary>
    private void StartSettingsRetry()
    {
        int attempts = 0;
        _settingsRetry = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) =>
        {
            if (++attempts >= SettingsRetries) StopSettingsRetry();
            if (_settingsFile is null) return;
            SettingsSaveResult? result;
            try { result = _settingsFile.Reload(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
            if (_settingsFile.State == SettingsFileState.Unreadable) return; // noch gesperrt
            StopSettingsRetry();
            SettingsProblem = _settingsFile.Problem;
            // Ohne Ergebnis: jetzt lesbar, aber kaputt und nichts zu speichern – dann den Hinweis dazu zeigen
            if ((result is null ? _settingsFile.Problem : result.Message) is { } message)
                Report(result is null || result.IsProblem ? NoticeKind.Warning : NoticeKind.Info, message);
            if (result is not null && !SettingsStore.SameValues(Layers.ApplyPolicies(result.Settings), Settings))
            {
                var old = Settings;
                Settings = Layers.ApplyPolicies(result.Settings);
                SettingsChanged?.Invoke(old, Settings);
            }
        });
        _settingsRetry.Start();
    }

    private void StopSettingsRetry()
    {
        _settingsRetry?.Stop();
        _settingsRetry = null;
    }

    // ================= Zwischen Seiten und Fenstern =================

    /// <summary>Meldung in der Fußleiste.</summary>
    public void Report(NoticeKind kind, string text) => Notice?.Invoke(kind, text);

    /// <summary>Zu einer Seite wechseln.</summary>
    public void RequestPage(string slug) => PageRequested?.Invoke(slug);

    public void Dispose()
    {
        StopSettingsRetry();
        StopWatchingSettingsFile();
        StopWatchingServer();
        Server.Dispose();
        ServerDocuments.Dispose();
        CloseRecovery();
        // Einstellungsdatei war die ganze Zeit gesperrt: Änderungen dieser Sitzung ein letztes Mal zu speichern versuchen
        // (zusammengeführt mit dem Inhalt der Datei, siehe SettingsFile.Reload)
        if (_settingsFile is { State: SettingsFileState.Unreadable })
        {
            try { _settingsFile.Reload(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* beim Beenden nichts mehr melden */ }
        }
    }

    // ===== Drucker-Seite =====

    private Func<Core.Platform.IPlatform>? _platform;

    /// <summary>
    /// Die Plattform für System-Warteschlangen (Liste und Senden auf den Seiten Drucker und Drucken). Standard:
    /// <see cref="Core.Platform.PlakettePlatform.Current"/>; in Screenshots die Demo-Warteschlangen aus
    /// <see cref="Demo.DemoData.ScreenshotPlatform"/> (gleiche Bilder auf jedem Rechner, nie ein echter Drucker). Tests
    /// hängen hier eine eigene Plattform ein.
    /// </summary>
    internal Func<Core.Platform.IPlatform> Platform
    {
        get => _platform ?? (Strict && IsDemo ? static () => Demo.DemoData.ScreenshotPlatform : static () => Core.Platform.PlakettePlatform.Current);
        set => _platform = value;
    }

    // ===== Laufende Arbeiten und Beenden =====

    // Laufende Arbeiten aller Seiten (Drucken, „Als ZPL speichern“, Testetikett), je mit ihrem Abbruch
    private readonly List<Func<Task>> _work = [];

    /// <summary>
    /// Meldet eine Arbeit an, die das Schließen des Fensters nicht still abbrechen darf (Seite Drucken: Drucken oder
    /// „Als ZPL speichern“, Seite Drucker: Testetikett). <paramref name="stop"/> bricht sie ab und wartet auf ihr Ende.
    /// Jede Seite meldet jede Arbeit selbst an, keine überschreibt die einer anderen; das Ergebnis meldet beim Freigeben ab.
    /// Nur im Thread der Oberfläche.
    /// </summary>
    internal IDisposable BeginWork(Func<Task> stop)
    {
        ArgumentNullException.ThrowIfNull(stop);
        _work.Add(stop);
        return new WorkRegistration(this, stop);
    }

    /// <summary>Läuft gerade eine angemeldete Arbeit (<see cref="BeginWork"/>)?</summary>
    internal bool IsWorking => _work.Count > 0;

    /// <summary>Bricht alle laufenden Arbeiten ab und wartet, bis jede beendet ist (Schließen des Fensters).</summary>
    internal async Task StopWorkAsync()
    {
        foreach (var stop in _work.ToArray()) await stop();
    }

    private sealed class WorkRegistration(AppState state, Func<Task> stop) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            state._work.Remove(stop);
        }
    }
}
