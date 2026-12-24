// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Library;
using Plakette.Core.Platform;
using Plakette.Core.Resources;
using Plakette.Core.Security;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;

namespace Plakette.Core.Automation;

/// <summary>Was ein KI-Assistent tun will (für <see cref="AutomationPolicy.Check"/>).</summary>
public enum AutomationAction
{
    /// <summary>Lesen: öffnen, Übersicht, Schema, Prüfung, Vorschau, Druckercode als Text.</summary>
    Read,
    /// <summary>Ein Dokument im Speicher bearbeiten (<c>label_edit</c>, <c>label_undo</c>).</summary>
    Edit,
    /// <summary>Ein Etikett speichern (<c>label_save</c>).</summary>
    Save,
    /// <summary>In eine Datei exportieren (<c>label_export</c>; anders als Speichern in der Betriebsart „nur lesen“ als ZPL oder PDF).</summary>
    Export,
    /// <summary>Drucken und Druckerstatus (<c>print</c>, <c>printer_status</c>).</summary>
    Print,
    /// <summary>Datenbankinhalte und Datensätze lesen (Vorschau mit Datensatz, <c>data_resolve</c>, Druck mit Datensatz).</summary>
    ReadData,
    /// <summary>Die Live-Verbindung zur laufenden App benutzen.</summary>
    Live,
    /// <summary>
    /// Einrichtung durch die KI: einen Drucker in Plakette eintragen bzw. die geladene Rolle merken (<c>printer_add</c>,
    /// <c>printer_media_set</c>) – schreibt die Einstellungen; nur in der Betriebsart „Voll“ und mit <c>ai.allowWrite</c>.
    /// </summary>
    SetupPrinters,
}

/// <summary>Eine Einstellung der KI mit geltendem Wert und Herkunft (für <c>plakette_status</c>).</summary>
/// <param name="Key">Kurzname, z. B. <c>ai.enabled</c>.</param>
/// <param name="Property">Name in <see cref="PlaketteSettings"/>, z. B. <c>AiEnabled</c>.</param>
/// <param name="Value">Der geltende Wert.</param>
/// <param name="Origin">Woher er kommt.</param>
public sealed record AutomationSetting(string Key, string Property, JsonNode? Value, SettingOrigin Origin)
{
    /// <summary>Herkunft als Text: <c>default</c> (eingebaut oder Vorgabe des Rechners), <c>user</c>, <c>policy</c>.</summary>
    public string OriginKey => Origin switch
    {
        SettingOrigin.Policy => "policy",
        SettingOrigin.User => "user",
        _ => "default",
    };
}

/// <summary>Eine Ablehnung mit Code und übersetzter Meldung.</summary>
/// <param name="Code">Fester Code aus <see cref="AutomationCodes"/>.</param>
/// <param name="Message">Meldung in der Sprache der Oberfläche.</param>
public sealed record AutomationDenial(string Code, string Message)
{
    /// <summary>Als Ausnahme.</summary>
    public AutomationException ToException() => new(Code, Message);
}

/// <summary>
/// Die Leitplanken für KI-Assistenten (Spezifikation 0.3 §6.6, §6.8, E7): wertet die acht Einstellungen <c>ai.*</c>, die
/// Betriebsart (<see cref="OperatorMode"/>), die Funktionsschalter (<see cref="FeatureSwitches"/>) und die Schreibordner aus.
/// Die Schalter sind <b>keine Sicherheitsgrenze</b> (§2 Grundsatz): Wer Plakette über die Befehlszeile aufruft, umgeht sie;
/// echte Grenzen bleiben Betriebsart, Richtlinien, Druckerlisten, Funktionsschalter und der Pfad-Wächter.
/// </summary>
/// <remarks>
/// Wird bei jedem Aufruf neu aus den geltenden Einstellungen gebaut (Einstellungen und Richtlinien gelten ohne Neustart).
/// Reihenfolge der Prüfung: <c>ai.enabled</c>, dann Betriebsart, dann der Schalter der Handlung.
/// </remarks>
public sealed class AutomationPolicy
{
    /// <summary>Endungen, die lesende Pfad-Argumente ohne Import-Module haben dürfen (§6.8).</summary>
    public static IReadOnlyList<string> BaseReadExtensions { get; } = [".plakette", ".zpl", ".prn", ".txt"];

    /// <summary>Exportformate, die die Betriebsart „nur lesen“ erlaubt (§6.6: „Export ZPL/PDF“).</summary>
    public static IReadOnlyList<string> ReadOnlyExportFormats { get; } = ["zpl", "pdf"];

    /// <summary>Name des eigenen Schreibordners der KI (E7).</summary>
    public const string OwnFolderName = "plakette-ki";

    /// <summary>Die acht Einstellungen der KI: Kurzname → Eigenschaft.</summary>
    public static IReadOnlyList<(string Key, string Property)> SettingNames { get; } =
    [
        ("ai.enabled", nameof(PlaketteSettings.AiEnabled)),
        ("ai.allowWrite", nameof(PlaketteSettings.AiAllowWrite)),
        ("ai.folders", nameof(PlaketteSettings.AiFolders)),
        ("ai.readData", nameof(PlaketteSettings.AiReadData)),
        ("ai.allowPrint", nameof(PlaketteSettings.AiAllowPrint)),
        ("ai.maxQuantity", nameof(PlaketteSettings.AiMaxQuantity)),
        ("ai.live", nameof(PlaketteSettings.AiLive)),
        ("ai.liveTrusted", nameof(PlaketteSettings.AiLiveTrusted)),
    ];

    /// <summary>Nur für Tests: prüft, ob ein Ordner dem Benutzer gehört (Linux/macOS); null = über das Setzen der Rechte.</summary>
    internal static Func<string, bool>? OwnerCheck { get; set; }

    private readonly Func<string, SettingOrigin> _origin;
    private readonly Func<string, string?> _environment;

    /// <summary>
    /// Aus den geltenden Einstellungen (Richtlinien schon angewendet). <paramref name="origin"/> nennt die Herkunft je
    /// Eigenschaft (null = alles eingebaut); <paramref name="environment"/> liest Umgebungsvariablen (null = die des Prozesses).
    /// </summary>
    public AutomationPolicy(PlaketteSettings settings, Func<string, SettingOrigin>? origin = null, Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = SettingsStore.Normalize(settings);
        _origin = origin ?? (_ => SettingOrigin.BuiltIn);
        _environment = environment ?? Environment.GetEnvironmentVariable;
    }

    /// <summary>
    /// Liest die geltenden Einstellungen: die Datei des Benutzers (<paramref name="settingsPath"/>, null = Standardpfad) über
    /// den Vorgaben von <paramref name="layers"/>, darüber die Richtlinien; die Herkunft je Einstellung kommt mit. Wirft nie
    /// wegen der Datei.
    /// </summary>
    public static AutomationPolicy Load(SettingsLayers layers, string? settingsPath = null, Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(layers);
        var user = SettingsStore.Load(settingsPath, out _, out _, layers.Defaults);
        var effective = layers.ApplyPolicies(user);
        var inFile = UserKeys(settingsPath);
        return new AutomationPolicy(effective, property => layers.OriginOf(property, inFile.Contains(property)), environment);
    }

    /// <summary>Die geltenden Einstellungen (bereinigt).</summary>
    public PlaketteSettings Settings { get; }

    /// <summary>Die Betriebsart.</summary>
    public OperatorMode Mode => Settings.OperatorMode;

    /// <summary>Die acht Einstellungen <c>ai.*</c> mit Wert und Herkunft, in der Reihenfolge von §6.6.</summary>
    public IReadOnlyList<AutomationSetting> Values => SettingNames.Select(n =>
    {
        var value = typeof(PlaketteSettings).GetProperty(n.Property)!.GetValue(Settings);
        return new AutomationSetting(n.Key, n.Property, JsonSerializer.SerializeToNode(value), _origin(n.Property));
    }).ToList();

    /// <summary>
    /// Darf die Handlung sein? null = ja, sonst Code und Meldung. Bei <see cref="AutomationAction.Export"/> nennt
    /// <paramref name="exportFormat"/> das Format (Kennung wie <c>zpl</c>, <c>pdf</c>, <c>png</c>, <c>svg</c>, auch mit Punkt):
    /// In der Betriebsart „nur lesen“ sind nur <see cref="ReadOnlyExportFormats"/> erlaubt, ohne Format gar keins.
    /// </summary>
    public AutomationDenial? Check(AutomationAction action, string? exportFormat = null)
    {
        if (!Settings.AiEnabled) return new AutomationDenial(AutomationCodes.Disabled, AutomationStrings.Automation_Disabled);
        bool modeAllows = action switch
        {
            AutomationAction.Edit => OperatorRules.CanEdit(Mode),
            AutomationAction.Save => OperatorRules.CanSave(Mode),
            AutomationAction.Export => Mode == OperatorMode.Full || (Mode == OperatorMode.ReadOnly && IsReadOnlyExport(exportFormat)),
            AutomationAction.Print => Mode is not OperatorMode.ReadOnly,
            AutomationAction.SetupPrinters => Mode == OperatorMode.Full,
            _ => true,
        };
        if (!modeAllows)
            return new AutomationDenial(AutomationCodes.Mode, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Mode, ModeName(Mode)));
        return action switch
        {
            AutomationAction.Save or AutomationAction.Export or AutomationAction.SetupPrinters when !Settings.AiAllowWrite =>
                new AutomationDenial(AutomationCodes.WriteDisabled, AutomationStrings.Automation_Write_Disabled),
            AutomationAction.Print when !Settings.AiAllowPrint => new AutomationDenial(AutomationCodes.PrintDisabled, AutomationStrings.Automation_Print_Disabled),
            AutomationAction.ReadData when !Settings.AiReadData => new AutomationDenial(AutomationCodes.DataDisabled, AutomationStrings.Automation_Data_Disabled),
            AutomationAction.Live when !Settings.AiLive => new AutomationDenial(AutomationCodes.LiveDisabled, AutomationStrings.Automation_Live_Disabled),
            _ => null,
        };
    }

    /// <summary>Der übersetzte Name der Betriebsart (Texte der Bibliothek, B14).</summary>
    internal static string ModeName(OperatorMode mode) => mode switch
    {
        OperatorMode.ReadOnly => LibraryStrings.Library_Mode_ReadOnly,
        OperatorMode.NoSave => LibraryStrings.Library_Mode_NoSave,
        OperatorMode.PrintOnly => LibraryStrings.Library_Mode_PrintOnly,
        _ => LibraryStrings.Library_Mode_Full,
    };

    private static bool IsReadOnlyExport(string? format)
    {
        var key = format?.Trim().TrimStart('.') ?? "";
        return ReadOnlyExportFormats.Contains(key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Wie <see cref="Check"/>, wirft aber.</summary>
    /// <exception cref="AutomationException">Die Handlung ist nicht erlaubt.</exception>
    public void Demand(AutomationAction action, string? exportFormat = null)
    {
        if (Check(action, exportFormat) is { } denial) throw denial.ToException();
    }

    /// <summary>Ist die Funktion (Kennung aus <see cref="FeatureSwitches"/>) eingeschaltet?</summary>
    public bool IsFeatureEnabled(string id) => FeatureSwitches.IsEnabled(Settings, id);

    /// <summary>Höchstzahl der Etiketten je Druck über die KI.</summary>
    public int MaxQuantity => Settings.AiMaxQuantity;

    // ================= Schreibordner (E7) =================

    /// <summary>
    /// Die Ordner, in die die KI schreiben darf: <c>ai.folders</c>; ist die Liste leer, der eingestellte Etikettenordner
    /// (nur wenn einer eingestellt ist), der eigene Ordner <see cref="OwnFolder"/> und <c>CLAUDE_PROJECT_DIR</c>, wenn er
    /// gesetzt, absolut und lokal ist. Volle Pfade ohne Trenner am Ende.
    /// </summary>
    public IReadOnlyList<string> WriteFolders
    {
        get
        {
            var result = new List<string>();
            void Add(string? folder)
            {
                if (string.IsNullOrWhiteSpace(folder)) return;
                try
                {
                    var full = Path.TrimEndingDirectorySeparator(PathGuard.FullPath(folder.Trim()));
                    if (!result.Contains(full, SettingsStore.PathComparer)) result.Add(full);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    // Ein ungültiger Eintrag gilt nicht
                }
            }
            if (Settings.AiFolders.Count > 0)
            {
                foreach (var folder in Settings.AiFolders) Add(folder);
                return result;
            }
            Add(Settings.LabelsFolder);
            Add(OwnFolder);
            if (_environment("CLAUDE_PROJECT_DIR") is { Length: > 0 } project && Path.IsPathFullyQualified(project) && PathGuard.Classify(project).IsLocal)
                Add(project);
            return result;
        }
    }

    /// <summary>
    /// Der eigene Schreibordner <c>plakette-ki</c> je Benutzer (E7): Windows <c>%TEMP%\plakette-ki</c>; Linux
    /// <c>$XDG_RUNTIME_DIR/plakette-ki</c>, sonst <c>$XDG_STATE_HOME/plakette/plakette-ki</c> (<c>~/.local/state</c>); macOS
    /// im Datenordner (<c>~/Library/Application Support/Plakette/plakette-ki</c>). Nie im gemeinsamen <c>/tmp</c>:
    /// <c>XDG_RUNTIME_DIR</c> gilt nur, wenn es nicht <c>/tmp</c> bzw. <c>/var/tmp</c> ist und nur dem Benutzer offensteht
    /// (keine Rechte für Gruppe und andere, wie die XDG-Spezifikation verlangt).
    /// </summary>
    public string OwnFolder => OwnFolderFor(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), _environment);

    /// <summary>
    /// Der eigene Ordner für ein System; <paramref name="isPrivate"/> prüft, ob <c>XDG_RUNTIME_DIR</c> nur dem Benutzer
    /// offensteht (null = über die Rechte im Dateisystem).
    /// </summary>
    internal static string OwnFolderFor(bool windows, bool macOS, Func<string, string?> env, Func<string, bool>? isPrivate = null)
    {
        if (windows) return Path.Combine(Path.GetTempPath(), OwnFolderName);
        if (!macOS && env("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && runtime.StartsWith('/') && !IsSharedTemp(runtime)
            && (isPrivate ?? IsPrivateFolder)(runtime))
            return Path.Combine(runtime, OwnFolderName);
        string home = env("HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        if (macOS) return Path.Combine(home, "Library", "Application Support", "Plakette", OwnFolderName);
        string state = env("XDG_STATE_HOME") is { Length: > 0 } s && s.StartsWith('/') ? s : Path.Combine(home, ".local", "state");
        return Path.Combine(state, "plakette", OwnFolderName);
    }

    // Die gemeinsamen Ordner für Zwischendateien aller Benutzer
    private static bool IsSharedTemp(string folder)
    {
        var trimmed = folder.TrimEnd('/');
        return trimmed is "" or "/tmp" or "/var/tmp" or "/dev/shm";
    }

    // Steht der Ordner nur dem Benutzer offen (vorhanden, keine Rechte für Gruppe und andere)? Unter Windows nicht prüfbar: ja
    private static bool IsPrivateFolder(string folder)
    {
        if (OperatingSystem.IsWindows()) return true;
        try
        {
            if (!Directory.Exists(folder)) return false;
            const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(folder) & others) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Prüft ein Schreibziel der KI und gibt den vollen Pfad zurück (Spezifikation 0.3 §6.8): erst der Pfad-Wächter ohne Zugriff
    /// (andere Rechner nur aus <c>files.trustedHosts</c>, Geräte nie), dann Endung, Schreibordner (nach Auflösen von
    /// Verknüpfungen), kein Bibliotheksordner (auch in anderer Schreibweise, z. B. verbundenes Laufwerk statt Freigabe), kein Überschreiben ohne <paramref name="overwrite"/>. Liegt das Ziel im eigenen
    /// Ordner <c>plakette-ki</c>, wird er angelegt (Linux/macOS 0700) und geprüft: eigener Benutzer, keine Verknüpfung.
    /// </summary>
    /// <param name="path">Pfad aus dem Aufruf.</param>
    /// <param name="overwrite">Eine vorhandene Datei ersetzen.</param>
    /// <param name="extensions">Erlaubte Endungen (mit Punkt, z. B. <c>.plakette</c>).</param>
    /// <exception cref="AutomationException"><see cref="AutomationCodes.PathRemote"/>, <see cref="AutomationCodes.PathDenied"/> oder <see cref="AutomationCodes.PathExists"/>.</exception>
    public string PrepareWrite(string path, bool overwrite, IReadOnlyCollection<string> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        var text = Guard(path);
        var full = TargetPath(text);
        if (!extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
            throw Denied(AutomationStrings.Automation_Path_Extension, string.Join(", ", extensions), full);
        // Ziel nach Verknüpfungen (Ordner, die auf einen anderen Ort zeigen); bei einem anderen Rechner nennt das Urteil nur den
        // Rechner (Guard hat nur Rechner aus files.trustedHosts durchgelassen)
        var verdict = PathGuard.Classify(full);
        var folders = WriteFolders;
        var folder = folders.FirstOrDefault(f => InFolder(full, verdict, f, PathGuard.Classify(f)));
        var written = folders.Where(f => Inside(full, f)).ToList();
        // Lokal darf eine Verknüpfung in einem Schreibordner in einen anderen Schreibordner führen: dann gilt dieser (das
        // aufgelöste Ziel unter seinem aufgelösten Ort), mit seinen Prüfungen (Bibliothek, eigener Ordner)
        if (folder is null && written.Count > 0 && verdict.IsLocal)
            folder = folders.FirstOrDefault(f => PathGuard.Classify(f) is { IsLocal: true } other && Inside(verdict.Target, other.Target));
        if (folder is null)
        {
            // Der Pfad steht wie geschrieben in einem Schreibordner, sein Ziel nach Verknüpfungen nicht: eigene Meldung (ohne
            // das Ziel der Verknüpfung zu nennen)
            if (written.Count > 0) throw Denied(AutomationStrings.Automation_Path_LinkOutside, full);
            throw Denied(AutomationStrings.Automation_Path_NotInFolders, folders.Count == 0 ? "–" : string.Join(", ", folders), full);
        }
        foreach (var library in Settings.LibraryFolders)
        {
            if (string.IsNullOrWhiteSpace(library)) continue;
            var libraryFolder = Normalize(FullPath(library));
            if (InLibrary(full, verdict, libraryFolder, PathGuard.Classify(libraryFolder)))
                throw Denied(AutomationStrings.Automation_Path_Library, full);
        }
        if (Library.ServerFiles.Contains(full)) throw Denied(ServerStrings.Server_Save_Internal);
        // Der eigene Ordner wird geprüft, wenn das Ziel wie geschrieben in ihm steht oder in ihn führt
        var own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(OwnFolder));
        if (written.Append(folder).Contains(own, SettingsStore.PathComparer)) EnsureOwnFolder(own);
        if (Directory.Exists(full)) throw Denied(AutomationStrings.Automation_Path_IsFolder, full);
        if (File.Exists(full) && !overwrite)
            throw new AutomationException(AutomationCodes.PathExists, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Exists, full));
        return full;
    }

    /// <summary>
    /// Prüft ein lesendes Pfad-Argument und gibt den vollen Pfad zurück (Spezifikation 0.3 §6.8): Pfad-Wächter ohne Zugriff, nur
    /// die Endungen unterstützter Formate (<see cref="BaseReadExtensions"/> und <paramref name="moduleExtensions"/>), höchstens
    /// <see cref="AutomationLimits.MaxFileBytes"/> – alles, ohne den Inhalt zu lesen.
    /// </summary>
    /// <exception cref="AutomationException"><see cref="AutomationCodes.PathRemote"/>, <see cref="AutomationCodes.PathDenied"/> oder <see cref="AutomationCodes.FileMissing"/>.</exception>
    public string PrepareRead(string path, IEnumerable<string>? moduleExtensions = null)
    {
        var text = Guard(path);
        var full = TargetPath(text);
        var allowed = BaseReadExtensions.Concat(moduleExtensions ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!allowed.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
            throw Denied(AutomationStrings.Automation_Path_Extension, string.Join(", ", allowed), full);
        var info = new FileInfo(full);
        if (!info.Exists)
            throw new AutomationException(AutomationCodes.FileMissing, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_NotFound, full));
        AutomationLimits.CheckFile(full, info.Length);
        return full;
    }

    // Pfad-Wächter zuerst, bevor irgendetwas auf den Pfad zugreift: andere Rechner nur aus files.trustedHosts (SEC-001, SEC-039)
    private static string Guard(string path)
    {
        var text = path?.Trim() ?? "";
        if (text.Length == 0 || text.IndexOf('\0') >= 0)
            throw new AutomationException(AutomationCodes.PathDenied, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Invalid, text.Replace("\0", "", StringComparison.Ordinal)));
        Check(text);
        return text;
    }

    // Pfad-Wächter im Bereich der KI, ohne Zugriff: ein anderer Rechner gibt ai.path.remote, ein Gerät ai.path.denied
    private static void Check(string path)
    {
        string? denial;
        using (PathGuard.TrustedHostsOnly()) denial = PathGuard.Denial(path);
        if (denial is null) return;
        // Die Art nach dem aufgelösten Pfad (wie der Zugriff ihn sähe); nicht auflösbar: wie geschrieben
        string resolved;
        try
        {
            resolved = PathGuard.FullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            resolved = path;
        }
        throw new AutomationException(PathGuard.Classify(resolved).Kind == PathKind.Remote ? AutomationCodes.PathRemote : AutomationCodes.PathDenied, denial);
    }

    private static string FullPath(string path)
    {
        try
        {
            return PathGuard.FullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AutomationException(AutomationCodes.PathDenied, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Invalid, path), ex);
        }
    }

    // Voller Pfad eines Pfad-Arguments; ein Datenstrom (NTFS) und ein Teil „.“ oder „..“, den Path.GetFullPath in der
    // erweiterten Schreibweise stehen lässt, gelten als ungültiger Pfad. Der volle Pfad geht erneut durch den Pfad-Wächter,
    // bevor irgendetwas auf ihn zugreift: In der Geräteschreibweise löst Path.GetFullPath „..“ über den Laufwerksteil hinweg
    // auf („\\.\C:\x\..\..\UNC\rechner\…“ → „\\.\UNC\rechner\…“, „\\.\C:\..\pipe\…“ → „\\.\pipe\…“), der Wächter sah den
    // Pfad wie geschrieben aber als lokale Datei („C:\UNC\rechner\…“)
    private static string TargetPath(string path)
    {
        var full = FullPath(path);
        if (HasStream(full, OperatingSystem.IsWindows()) || HasDotSegment(full))
            throw new AutomationException(AutomationCodes.PathDenied, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Invalid, path));
        if (!string.Equals(full, path, StringComparison.Ordinal)) Check(full);
        return full;
    }

    /// <summary>
    /// Enthält ein voller Pfad einen Teil „.“ oder „..“? <see cref="Path.GetFullPath(string)"/> lässt sie in der erweiterten
    /// Schreibweise (<c>\\?\C:\…</c>, <c>\\?\UNC\…</c>) stehen; ein Vergleich wie geschrieben oder in der kanonischen
    /// Schreibweise sähe den Pfad dann unter einem Ordner, aus dem er hinausführt. Die Vorsilbe (<c>\\?\</c>, <c>\\.\</c>,
    /// <c>\??\</c>) zählt nicht.
    /// </summary>
    internal static bool HasDotSegment(string fullPath)
    {
        var p = fullPath;
        if (OperatingSystem.IsWindows())
        {
            p = p.Replace('/', '\\');
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
                p = p[4..];
        }
        return p.Split(Path.DirectorySeparatorChar).Any(part => part is "." or "..");
    }

    // Ein Ordner aus den Einstellungen in der erweiterten Schreibweise mit „.“ oder „..“ (\\?\C:\a\..\b, \\?\UNC\…): ohne
    // Vorsilbe aufgelöst wie in der gewöhnlichen Schreibweise; sonst unverändert
    private static string Normalize(string full)
    {
        if (!OperatingSystem.IsWindows() || !HasDotSegment(full)) return full;
        var p = full.Replace('/', '\\');
        if (!p.StartsWith(@"\\?\", StringComparison.Ordinal) && !p.StartsWith(@"\\.\", StringComparison.Ordinal)) return full;
        var rest = p[4..];
        try
        {
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(@"\\" + rest[4..]);
            if (IsDriveRooted(rest)) return Path.GetFullPath(rest);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Nicht auflösbar: unverändert
        }
        return full;
    }

    /// <summary>
    /// Nennt ein voller Pfad unter Windows einen Datenstrom (NTFS, „a.txt:x.zpl“, „ordner:x.zpl“)? Ein „:“ nach dem Stamm
    /// (<c>C:\</c>, <c>\\?\C:\</c>) – die Endung des Namens gälte sonst nicht für die Datei, in die geschrieben bzw. aus der
    /// gelesen wird. Unter Linux/macOS ist „:“ ein gewöhnliches Zeichen im Namen.
    /// </summary>
    internal static bool HasStream(string fullPath, bool windows)
    {
        if (!windows) return false;
        var root = Path.GetPathRoot(fullPath) ?? "";
        return fullPath.IndexOf(':', root.Length) >= 0;
    }

    /// <summary>
    /// Liegt das Schreibziel <paramref name="full"/> (Urteil <paramref name="target"/> nach Verknüpfungen) im Schreibordner
    /// <paramref name="folder"/> (Urteil <paramref name="folderVerdict"/>)? Der Pfad muss unter dem Ordner stehen und das Ziel
    /// nach Verknüpfungen ebenso: lokal unter dem aufgelösten Ordner, auf einem anderen Rechner nur, wenn der Schreibordner
    /// selbst auf demselben Rechner liegt (Freigabe oder verbundenes Laufwerk). Ein anderer Rechner unter einem lokalen Ordner
    /// kann nur über eine Verknüpfung entstehen und wird abgelehnt. Verglichen wird wie geschrieben und in der kanonischen
    /// Schreibweise (<see cref="Canonical"/>: verbundenes Laufwerk und Freigabe gleich).
    /// </summary>
    internal static bool InFolder(string full, PathVerdict target, string folder, PathVerdict folderVerdict)
    {
        if (!Inside(full, folder)) return false;
        if (target.IsLocal) return folderVerdict.IsLocal && Inside(target.Target, folderVerdict.Target);
        return target.Kind == PathKind.Remote && folderVerdict.Kind == PathKind.Remote
            && string.Equals(target.Target, folderVerdict.Target, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Führt das Schreibziel <paramref name="full"/> (Urteil <paramref name="target"/> nach Verknüpfungen) in den
    /// Bibliotheksordner <paramref name="library"/> (voller Pfad, Urteil <paramref name="libraryVerdict"/>)? Der Pfad zählt
    /// wie geschrieben und in der kanonischen Schreibweise (<see cref="Canonical"/>: „K:\…“ eines verbundenen Laufwerks gleich
    /// „\\server\freigabe\…“); lokal zählt zudem das aufgelöste Ziel unter dem Ordner wie geschrieben und unter seinem
    /// aufgelösten Ort. Unter Windows wird im Zweifel abgelehnt: Liegen Ziel und Bibliothek auf einem anderen Rechner –
    /// demselben oder einem unbekannten (Netzlaufwerk ohne bekanntes Ziel) – und lässt sich für eine Seite keine Freigabe
    /// („\\server\freigabe\…“) bestimmen (z. B. eine lokale Verknüpfung als Bibliothek), gilt das Ziel als Bibliothek.
    /// </summary>
    internal static bool InLibrary(string full, PathVerdict target, string library, PathVerdict libraryVerdict)
    {
        if (Inside(full, library)) return true;
        if (target.IsLocal) return Inside(target.Target, library) || libraryVerdict.IsLocal && Inside(target.Target, libraryVerdict.Target);
        if (!OperatingSystem.IsWindows() || target.Kind != PathKind.Remote || libraryVerdict.Kind != PathKind.Remote) return false;
        bool related = string.Equals(target.Target, libraryVerdict.Target, StringComparison.OrdinalIgnoreCase)
            || IsDriveOnly(target.Target) || IsDriveOnly(libraryVerdict.Target);
        return related && !(IsShare(Canonical(full)) && IsShare(Canonical(library)));
    }

    // Urteil eines Netzlaufwerks, dessen Rechner unbekannt ist („Z:“)
    private static bool IsDriveOnly(string target) => target.Length == 2 && target[1] == ':';

    private static bool IsShare(string? canonical) => canonical is not null && canonical.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// Liegt <paramref name="path"/> unterhalb von <paramref name="folder"/> – wie geschrieben oder in der kanonischen
    /// Schreibweise beider Pfade (<see cref="Canonical"/>)?
    /// </summary>
    internal static bool Inside(string path, string folder) =>
        IsInside(path, folder) || Canonical(path) is { } p && Canonical(folder) is { } f && IsInside(p, f);

    /// <summary>
    /// Die kanonische Schreibweise eines vollen Pfads für Vergleiche, ohne Zugriff auf den Pfad. Unter Windows wird ein
    /// Laufwerk, das auf eine Freigabe oder einen anderen Ordner zeigt (verbundenes Laufwerk, subst), durch sein Ziel ersetzt
    /// (<see cref="PathGuard.DriveTarget"/> bzw. <see cref="IPathResolver"/>, „\??\UNC\server\freigabe“,
    /// „\Device\LanmanRedirector\;Z:…\server\freigabe“); „\\?\UNC\“, „\\.\UNC\“, „\\?\GLOBALROOT\Device\Mup\“ und „//“
    /// werden zu „\\“, „\\?\C:\“ zu „C:\“, WebDAV-Zusätze am Rechner („@SSL@443“) fallen weg. null = nicht bestimmbar
    /// (Netzlaufwerk ohne bekanntes Ziel, Gerätepfad, zu viele Umleitungen, ein Teil „.“ oder „..“ nach
    /// <see cref="HasDotSegment"/>). Unter Linux/macOS der Pfad selbst.
    /// </summary>
    internal static string? Canonical(string path) =>
        HasDotSegment(path) ? null : OperatingSystem.IsWindows() ? CanonicalWindows(path, 0) : path;

    private static string? CanonicalWindows(string path, int depth)
    {
        if (depth > PathGuard.MaxLinkDepth || HasDotSegment(path)) return null;
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = @"\\?\" + p[4..];
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            var rest = p[4..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return Share(rest[4..]);
            if (IsDriveRooted(rest)) return CanonicalWindows(rest, depth + 1);
            foreach (var mup in new[] { @"GLOBALROOT\Device\Mup\", @"GLOBALROOT\Device\LanmanRedirector\", @"GLOBALROOT\Device\WebDavRedirector\" })
                if (rest.StartsWith(mup, StringComparison.OrdinalIgnoreCase)) return Share(SkipRedirectors(rest[mup.Length..]));
            return null;
        }
        if (p.StartsWith(@"\\", StringComparison.Ordinal)) return Share(p[2..]);
        if (!IsDriveRooted(p)) return p;
        var letter = char.ToUpperInvariant(p[0]);
        var tail = p[2..];
        var target = PathGuard.DriveTarget is { } custom ? custom(letter) : (PlakettePlatform.Current as IPathResolver)?.DriveTarget(letter);
        if (target is { Length: > 0 })
        {
            var t = target.Replace('/', '\\');
            // subst: „\??\UNC\server\freigabe“ oder „\??\C:\ordner“
            if (t.StartsWith(@"\??\", StringComparison.Ordinal)) return CanonicalWindows(t.TrimEnd('\\') + tail, depth + 1);
            foreach (var redirector in new[] { @"\Device\Mup\", @"\Device\LanmanRedirector\", @"\Device\WebDavRedirector\" })
            {
                if (!t.StartsWith(redirector, StringComparison.OrdinalIgnoreCase)) continue;
                var after = SkipRedirectors(t[redirector.Length..]).TrimEnd('\\');
                return after.Length > 0 ? Share(after + tail) : null;
            }
            // Ein anderes Ziel, das ein Netzlaufwerk sein kann (z. B. ein anderer Umleiter): nicht bestimmbar
            if (t.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) && !t.StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase)
                && !t.StartsWith(@"\Device\CdRom", StringComparison.OrdinalIgnoreCase) && !t.StartsWith(@"\Device\Floppy", StringComparison.OrdinalIgnoreCase))
                return null;
        }
        try
        {
            // Ein Netzlaufwerk, dessen Ziel unbekannt ist
            if (new DriveInfo(letter + @":\").DriveType == DriveType.Network) return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return p;
    }

    private static bool IsDriveRooted(string p) => p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\';

    // „;LanmanRedirector\;Z:0000…\server\freigabe“ → „server\freigabe“
    private static string SkipRedirectors(string rest)
    {
        while (rest.StartsWith(';')) rest = rest.IndexOf('\\') is var i and >= 0 ? rest[(i + 1)..] : "";
        return rest;
    }

    // „server@SSL@443\freigabe\x“ → „\\server\freigabe\x“; ohne Rechner null
    private static string? Share(string rest)
    {
        int end = rest.IndexOf('\\');
        var host = end < 0 ? rest : rest[..end];
        int at = host.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0) host = host[..at];
        if (host.Length == 0 || host is "." or "?") return null;
        return @"\\" + host + (end < 0 ? "" : rest[end..]);
    }

    /// <summary>
    /// Liegt <paramref name="path"/> unterhalb von <paramref name="folder"/>? Ein Stamm (<c>C:\</c>, <c>/</c>) behält seinen
    /// Trenner am Ende; dann reicht der Anfang.
    /// </summary>
    internal static bool IsInside(string path, string folder)
    {
        var f = Path.TrimEndingDirectorySeparator(folder);
        var p = path;
        var comparison = SettingsStore.PathComparer.Equals("A", "a") ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!p.StartsWith(f, comparison)) return false;
        if (f.Length > 0 && IsSeparator(f[^1])) return p.Length > f.Length;
        return p.Length > f.Length + 1 && IsSeparator(p[f.Length]);
    }

    private static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

    /// <summary>
    /// Legt den eigenen Ordner an (Linux/macOS mit 0700) und prüft vor jedem Schreiben: keine Verknüpfung, eigener Benutzer.
    /// Unter Linux/macOS setzt Plakette die Rechte selbst auf 0700 – das gelingt nur dem Besitzer.
    /// </summary>
    private static void EnsureOwnFolder(string folder)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var info = new DirectoryInfo(folder);
            if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw Denied(AutomationStrings.Automation_Path_UnsafeFolder, folder);
            if (OperatingSystem.IsWindows()) return;
            if (OwnerCheck is { } check)
            {
                if (!check(folder)) throw Denied(AutomationStrings.Automation_Path_UnsafeFolder, folder);
                return;
            }
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new AutomationException(AutomationCodes.PathDenied, string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_UnsafeFolder, folder), ex);
        }
    }

    private static AutomationException Denied(string pattern, params object[] args) =>
        new(AutomationCodes.PathDenied, string.Format(CultureInfo.CurrentCulture, pattern, args));

    /// <summary>Die Einstellungen, die in der Datei des Benutzers stehen (Namen ohne Groß-/Kleinschreibung); leer, wenn sie fehlt.</summary>
    internal static IReadOnlySet<string> UserKeys(string? settingsPath)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var file = string.IsNullOrWhiteSpace(settingsPath) ? SettingsStore.DefaultPath : settingsPath;
            if (!File.Exists(file)) return result;
            var json = SettingsStore.SkipUtf8Bom(File.ReadAllBytes(file));
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject root)
                return result;
            var properties = typeof(PlaketteSettings).GetProperties().Select(p => p.Name).ToList();
            foreach (var (key, _) in root)
                if (properties.FirstOrDefault(p => p.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } name) result.Add(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Eine kaputte oder gesperrte Datei: keine Werte des Benutzers
        }
        return result;
    }
}
