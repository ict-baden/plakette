// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Plakette.Core.Extensibility;
using Plakette.Core.Resources;

namespace Plakette.Core.Settings.Secrets;

/// <summary>Wie die geheimen Werte geschützt sind.</summary>
public enum SecretProtection
{
    /// <summary>Vom System verschlüsselt: Windows DPAPI (an das Benutzerkonto gebunden).</summary>
    WindowsDpapi,
    /// <summary>Im Schlüsselbund von macOS.</summary>
    MacKeychain,
    /// <summary>Im Schlüsselbund der Linux-Sitzung (Secret Service, libsecret).</summary>
    LinuxSecretService,
    /// <summary>Nur durch die Dateirechte geschützt (Datei 0600, nur für den Benutzer) – kein Schlüsselbund verfügbar.</summary>
    FileOnly,
    /// <summary>Keine dauerhafte Ablage (Richtlinie verbietet die ungeschützte Datei, oder Demo): nur bis zum Beenden.</summary>
    MemoryOnly,
}

/// <summary>Verschlüsselt Werte für die Datei (Windows DPAPI); ein Wert, der nicht entschlüsselt werden kann, ergibt eine <see cref="CryptographicException"/>.</summary>
public interface ISecretProtector
{
    /// <summary>Art des Schutzes.</summary>
    SecretProtection Protection { get; }

    /// <summary>Verschlüsselt.</summary>
    byte[] Protect(byte[] plain);

    /// <summary>Entschlüsselt.</summary>
    byte[] Unprotect(byte[] protectedData);
}

/// <summary>Ein Schlüsselbund des Systems (macOS, Linux): Werte liegen dort, die Datei kennt nur die Namen.</summary>
public interface ISecretVault
{
    /// <summary>Art des Schutzes.</summary>
    SecretProtection Protection { get; }

    /// <summary>Legt den Wert unter <paramref name="account"/> ab (ersetzt einen vorhandenen); wirft <see cref="SecretStoreException"/>.</summary>
    void Write(string account, byte[] value);

    /// <summary>Der Wert; null, wenn es ihn nicht gibt. Wirft <see cref="SecretStoreException"/>, wenn der Schlüsselbund nicht antwortet.</summary>
    byte[]? Read(string account);

    /// <summary>Löscht den Wert (fehlt er, passiert nichts).</summary>
    void Delete(string account);
}

/// <summary>Ein geheimer Wert ließ sich nicht ablegen oder lesen. Die Meldung ist übersetzt und enthält nie den Wert.</summary>
public sealed class SecretStoreException : Exception
{
    /// <summary>Mit übersetzter Meldung.</summary>
    public SecretStoreException(string message) : base(message) { }

    /// <summary>Mit übersetzter Meldung und Ursache.</summary>
    public SecretStoreException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Für die Serialisierung.</summary>
    public SecretStoreException() { }
}

/// <summary>Ein gesetzter geheimer Wert (nur die Namen, nie der Wert).</summary>
/// <param name="Module">Kennung des Moduls bzw. „database“ für Zugangsdaten von Datenquellen.</param>
/// <param name="Key">Schlüssel im Modul.</param>
public sealed record SecretEntry(string Module, string Key);

/// <summary>
/// Dauerhafte Ablage der geheimen Werte (Spezifikation §7.5): je Modul und Schlüssel ein Wert, nur schreiben, löschen und
/// über <see cref="ISecretSource"/> an das Modul lesen. Die Datei <c>geheimnisse.json</c> im Ordner der Einstellungen
/// (nur für den Benutzer lesbar) hält die Namen und – mit <see cref="ISecretProtector"/> – die vom System verschlüsselten
/// Werte; mit <see cref="ISecretVault"/> liegen die Werte im Schlüsselbund des Systems. Ohne beides (Linux ohne
/// Schlüsselbund) stehen die Werte Base64-kodiert nur durch die Dateirechte geschützt in der Datei
/// (<see cref="SecretProtection.FileOnly"/>, mit Warnung). Werte erscheinen nie in Meldungen, Logs oder Ausnahmen.
/// </summary>
public sealed partial class ProtectedSecretStore : IModuleSecretStore
{
    /// <summary>Name des Dienstes im Schlüsselbund.</summary>
    public const string ServiceName = "de.ict-baden.plakette";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly ISecretProtector? _protector;
    private readonly ISecretVault? _vault;
    private readonly Lock _lock = new();
    private readonly MemorySecretStore? _memory;

    /// <summary>
    /// Ablage in <paramref name="path"/>; Werte verschlüsselt mit <paramref name="protector"/>, im Schlüsselbund
    /// <paramref name="vault"/> oder (beide null) nur durch Dateirechte geschützt. <paramref name="memoryOnly"/>: gar nichts
    /// auf die Platte (Richtlinie, Demo).
    /// </summary>
    public ProtectedSecretStore(string path, ISecretProtector? protector, ISecretVault? vault, bool memoryOnly = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = Path.GetFullPath(path);
        _protector = protector;
        _vault = protector is null ? vault : null;
        if (memoryOnly) _memory = new MemorySecretStore();
        Protection = memoryOnly ? SecretProtection.MemoryOnly
            : _protector?.Protection ?? _vault?.Protection ?? SecretProtection.FileOnly;
    }

    /// <summary>Die Standarddatei im Ordner der Einstellungen.</summary>
    public static string DefaultPath => Path.Combine(AppPaths.ConfigDirectory, "geheimnisse.json");

    /// <summary>Wie die Werte geschützt sind.</summary>
    public SecretProtection Protection { get; }

    /// <summary>Hinweis für die Oberfläche, wenn der Schutz schwächer ist als ein Schlüsselbund des Systems; sonst null.</summary>
    public string? Warning => Protection switch
    {
        SecretProtection.FileOnly => OptionsStrings.Options_Secrets_WarningFileOnly,
        SecretProtection.MemoryOnly => OptionsStrings.Options_Secrets_WarningMemoryOnly,
        _ => null,
    };

    /// <summary>Nach jedem Setzen und Löschen.</summary>
    public event Action? Changed;

    /// <summary>Die gesetzten Werte (nur Namen), sortiert.</summary>
    public IReadOnlyList<SecretEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                if (_memory is not null) return _memoryEntries.Order().Select(Split).ToArray();
                return ReadFile().Entries.Select(e => new SecretEntry(e.Module, e.Key)).OrderBy(e => e.Module, StringComparer.Ordinal)
                    .ThenBy(e => e.Key, StringComparer.Ordinal).ToArray();
            }
        }
    }

    private readonly SortedSet<string> _memoryEntries = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public void Set(string moduleId, string key, ReadOnlySpan<char> value)
    {
        var account = Account(moduleId, key);
        if (_memory is not null)
        {
            _memory.Set(moduleId, key, value);
            lock (_lock) _memoryEntries.Add(account);
            Changed?.Invoke();
            return;
        }
        var plain = new byte[Encoding.UTF8.GetByteCount(value)];
        Encoding.UTF8.GetBytes(value, plain);
        try
        {
            lock (_lock)
            {
                using var others = LockFile();
                var file = ReadFile();
                file.Entries.RemoveAll(e => Account(e.Module, e.Key) == account);
                var entry = new SecretFileEntry { Module = Normalize(moduleId), Key = Normalize(key) };
                if (_protector is not null) entry.Value = Convert.ToBase64String(Protect(plain));
                else if (_vault is not null) _vault.Write(account, Encoding.ASCII.GetBytes(Convert.ToBase64String(plain)));
                else entry.Value = Convert.ToBase64String(plain);
                file.Entries.Add(entry);
                file.Protection = Protection.ToString();
                WriteFile(file);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
        Changed?.Invoke();
    }

    /// <inheritdoc/>
    public void Remove(string moduleId, string key)
    {
        var account = Account(moduleId, key);
        if (_memory is not null)
        {
            _memory.Remove(moduleId, key);
            lock (_lock) _memoryEntries.Remove(account);
            Changed?.Invoke();
            return;
        }
        lock (_lock)
        {
            using var others = LockFile();
            var file = ReadFile();
            if (file.Entries.RemoveAll(e => Account(e.Module, e.Key) == account) == 0) return;
            _vault?.Delete(account);
            WriteFile(file);
        }
        Changed?.Invoke();
    }

    /// <inheritdoc/>
    public bool Contains(string moduleId, string key)
    {
        var account = Account(moduleId, key);
        lock (_lock)
        {
            if (_memory is not null) return _memoryEntries.Contains(account);
            return ReadFile().Entries.Any(e => Account(e.Module, e.Key) == account);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Ein Wert, der sich nicht mehr entschlüsseln lässt (anderes Benutzerkonto, Schlüsselbund gesperrt), gilt als nicht gesetzt.</remarks>
    public SecretValue? Get(string moduleId, string key)
    {
        var account = Account(moduleId, key);
        if (_memory is not null) return _memory.Get(moduleId, key);
        byte[]? plain = null;
        try
        {
            lock (_lock)
            {
                var entry = ReadFile().Entries.FirstOrDefault(e => Account(e.Module, e.Key) == account);
                if (entry is null) return null;
                if (_protector is not null)
                {
                    if (entry.Value is not { Length: > 0 } stored) return null;
                    plain = _protector.Unprotect(Convert.FromBase64String(stored));
                }
                else if (_vault is not null)
                {
                    var encoded = _vault.Read(account);
                    if (encoded is null) return null;
                    plain = Convert.FromBase64String(Encoding.ASCII.GetString(encoded));
                    CryptographicOperations.ZeroMemory(encoded);
                }
                else
                {
                    if (entry.Value is not { Length: > 0 } stored) return null;
                    plain = Convert.FromBase64String(stored);
                }
            }
            var chars = Encoding.UTF8.GetChars(plain);
            try { return new SecretValue(chars); }
            finally { Array.Clear(chars); }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or SecretStoreException)
        {
            // Nicht entschlüsselbar: wie nicht gesetzt (das Modul nimmt seinen Standard) – nur der Typ geht ins Protokoll
            System.Diagnostics.Trace.TraceWarning($"Plakette: geheimer Wert {account} nicht lesbar ({ex.GetType().Name})");
            return null;
        }
        finally
        {
            if (plain is not null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    private byte[] Protect(byte[] plain)
    {
        try { return _protector!.Protect(plain); }
        catch (CryptographicException ex)
        {
            throw new SecretStoreException(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Secrets_ProtectFailed, ex.GetType().Name), ex);
        }
    }

    // ================= Datei =================

    private sealed class SecretFile
    {
        public string Protection { get; set; } = "";
        public List<SecretFileEntry> Entries { get; set; } = [];
    }

    private sealed class SecretFileEntry
    {
        public string Module { get; set; } = "";
        public string Key { get; set; } = "";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Value { get; set; }
    }

    /// <summary>
    /// Sperre gegen andere Plakette-Prozesse, solange die Datei gelesen, geändert und ersetzt wird – sonst ginge ein Wert
    /// verloren, den ein zweites Fenster gleichzeitig setzt (etwa die gerade erneuerte Anmeldung am Server).
    /// </summary>
    private FileLock LockFile()
    {
        try { return FileLock.Acquire(_path, TimeSpan.FromSeconds(10)); }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new SecretStoreException(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Secrets_FileError, _path, FileProblems.Describe(ex)), ex);
        }
    }

    private SecretFile ReadFile()
    {
        byte[] bytes;
        try { bytes = AtomicFile.ReadAllBytes(_path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new SecretFile(); }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new SecretStoreException(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Secrets_FileError, _path, FileProblems.Describe(ex)), ex);
        }
        try
        {
            var file = JsonSerializer.Deserialize<SecretFile>(SettingsStore.SkipUtf8Bom(bytes), Json) ?? new SecretFile();
            file.Entries.RemoveAll(e => e is null || !ValidName().IsMatch(e.Module ?? "") || !ValidName().IsMatch(e.Key ?? ""));
            return file;
        }
        catch (JsonException)
        {
            // Kaputte Datei: als leer behandeln; beim nächsten Speichern wird sie ersetzt (die Werte wären ohnehin nicht lesbar)
            return new SecretFile();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private void WriteFile(SecretFile file)
    {
        try
        {
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(file, Json), ownerOnly: true);
        }
        catch (Exception ex) when (FileProblems.IsExpected(ex))
        {
            throw new SecretStoreException(string.Format(CultureInfo.CurrentCulture, OptionsStrings.Options_Secrets_FileError, _path, FileProblems.Describe(ex)), ex);
        }
    }

    // ================= Namen =================

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:\-]{0,99}$")]
    private static partial Regex ValidName();

    /// <summary>Ist <paramref name="name"/> als Modul oder Schlüssel erlaubt (Buchstaben, Ziffern, „. _ : -“, höchstens 100 Zeichen)?</summary>
    public static bool IsValidName(string? name) => name is not null && ValidName().IsMatch(name.Trim());

    private static string Normalize(string name) => name.Trim().ToLowerInvariant();

    /// <summary>„modul/schlüssel“ in Kleinbuchstaben (wie <see cref="MemorySecretStore"/>: ohne Groß-/Kleinschreibung).</summary>
    internal static string Account(string moduleId, string key)
    {
        if (!IsValidName(moduleId)) throw new ArgumentException(OptionsStrings.Options_Secrets_InvalidName, nameof(moduleId));
        if (!IsValidName(key)) throw new ArgumentException(OptionsStrings.Options_Secrets_InvalidName, nameof(key));
        return Normalize(moduleId) + "/" + Normalize(key);
    }

    private static SecretEntry Split(string account)
    {
        int slash = account.IndexOf('/');
        return new SecretEntry(account[..slash], account[(slash + 1)..]);
    }
}

/// <summary>Ein überschreibbarer geheimer Wert, den ein Modul anbietet (für die Auswahl in den Einstellungen).</summary>
/// <param name="Key">Schlüssel (wie in <see cref="ISecretSource.Get"/>).</param>
/// <param name="DisplayName">Bezeichnung in der Sprache der Oberfläche.</param>
public sealed record SecretDeclaration(string Key, string DisplayName);

/// <summary>Optional für Import- und Export-Module: welche geheimen Werte sich in den Einstellungen überschreiben lassen.</summary>
public interface ISecretDeclarations
{
    /// <summary>Die überschreibbaren Werte.</summary>
    IReadOnlyList<SecretDeclaration> Secrets { get; }
}

/// <summary>Die Ablage der geheimen Werte des Programms (die App setzt beim Start die vom System geschützte).</summary>
public static class PlaketteSecrets
{
    /// <summary>Modul-Kennung für Zugangsdaten von Datenquellen (<c>authentication: credentialStore</c> mit <c>credentialKey</c>).</summary>
    public const string DatabaseModule = "database";

    private static IModuleSecretStore _current = new MemorySecretStore();

    /// <summary>Die geltende Ablage; ohne <see cref="Use"/> nur im Speicher.</summary>
    public static IModuleSecretStore Current => Volatile.Read(ref _current);

    /// <summary>Setzt die Ablage (App beim Start, Tests).</summary>
    public static void Use(IModuleSecretStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        Volatile.Write(ref _current, store);
    }
}
