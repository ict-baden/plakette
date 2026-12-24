// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plakette.Core.Resources;

namespace Plakette.Core.Data;

/// <summary>Art einer globalen Variablen.</summary>
public enum GlobalVariableKind
{
    /// <summary>Ein Wert, den Formulare, Aktionen oder der Benutzer setzen.</summary>
    Value,
    /// <summary>Ein Zähler, der mit jedem gedruckten Etikett weiterzählt (über alle Etiketten und Neustarts).</summary>
    Counter,
}

/// <summary>
/// Eine globale Variable (Kapitel 14 DA-291, DA-297 … DA-300): gemeinsam für alle Etiketten eines Rechners bzw. eines
/// freigegebenen Ordners, ihr Wert bleibt über Neustarts erhalten. Etiketten verweisen mit
/// <see cref="GlobalVariableReference"/> darauf.
/// </summary>
public sealed class GlobalVariable
{
    /// <summary>Kennung (wird beim Anlegen vergeben, bleibt beim Umbenennen).</summary>
    public string Id { get; set; } = "";

    /// <summary>Name (Regeln wie <see cref="Variable.IsValidName"/>), eindeutig ohne Groß-/Kleinschreibung.</summary>
    public string Name { get; set; } = "";

    /// <summary>Beschreibung.</summary>
    public string Description { get; set; } = "";

    /// <summary>Art.</summary>
    public GlobalVariableKind Kind { get; set; } = GlobalVariableKind.Value;

    /// <summary>Aktueller Wert (bei Zählern der Wert des nächsten Etiketts).</summary>
    public string Value { get; set; } = "";

    /// <summary>Präfix.</summary>
    public string? Prefix { get; set; }

    /// <summary>Suffix.</summary>
    public string? Suffix { get; set; }

    /// <summary>Kleinster Wert; null = ohne.</summary>
    public string? Minimum { get; set; }

    /// <summary>Größter Wert; null = ohne.</summary>
    public string? Maximum { get; set; }

    /// <summary>Zeichensatz (bei Zählern über den Zeichenvorrat auch die Zählbasis).</summary>
    public AllowedCharacters Allowed { get; set; } = AllowedCharacters.Any;

    /// <summary>Eigener Zeichenvorrat.</summary>
    public string? CustomCharacters { get; set; }

    /// <summary>Auffüllen (Ausrichtung).</summary>
    public PaddingMode Padding { get; set; } = PaddingMode.None;

    /// <summary>Füllzeichen.</summary>
    public string PadCharacter { get; set; } = " ";

    /// <summary>Feste Länge.</summary>
    public bool FixedLength { get; set; }

    /// <summary>Länge (Auffüllen, feste Länge); null = ohne.</summary>
    public int? Length { get; set; }

    /// <summary>Wie gezählt wird.</summary>
    public CounterMode Mode { get; set; } = CounterMode.Numeric;

    /// <summary>Schrittweite (negativ = abwärts, Zählrichtung).</summary>
    public long Step { get; set; } = 1;

    /// <summary>Jeder Wert gilt für so viele Etiketten.</summary>
    public int RepeatEach { get; set; } = 1;

    /// <summary>Wie viele Etiketten den aktuellen Wert schon hatten; <see cref="RepeatEach"/> = verbraucht (der letzte vor dem Ende).</summary>
    public int RepeatState { get; set; }

    /// <summary>Bei Minimum/Maximum neu beginnen.</summary>
    public bool RolloverAtLimits { get; set; }

    /// <summary>Startwert beim Rücksetzen; null = Minimum bzw. „1“.</summary>
    public string? ResetValue { get; set; }

    /// <summary>Rücksetzen mit Datum bzw. Uhrzeit; null = nie.</summary>
    public CounterDateReset? DateReset { get; set; }

    /// <summary>Zeitpunkt der letzten Verwendung (für das Rücksetzen mit Datum/Uhrzeit).</summary>
    public DateTimeOffset? LastTime { get; set; }

    /// <summary>Unbekannte Felder; bleiben beim Speichern erhalten.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Tiefe Kopie.</summary>
    public GlobalVariable Clone() => JsonSerializer.Deserialize<GlobalVariable>(JsonSerializer.Serialize(this, GlobalVariableStore.JsonOptions), GlobalVariableStore.JsonOptions)!;
}

/// <summary>Fehler beim Lesen oder Schreiben des Speichers der globalen Variablen (übersetzte Meldung).</summary>
public sealed class GlobalVariableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Der Speicher der globalen Variablen (Kapitel 14 DA-293 … DA-296, IC-507/508): eine JSON-Datei (Standard
/// <see cref="DefaultPath"/>, Pfad einstellbar, auch auf einer Freigabe).
/// Jeder Zugriff sperrt die Datei für andere Prozesse (Lesen, Ändern, Schreiben in einem Schritt), damit zwei
/// Druckaufträge nie dieselbe Nummer vergeben: Ein Auftrag reserviert die Werte vor dem Druck und gibt sie zurück, wenn
/// der Druck scheitert und niemand weitergezählt hat.
/// </summary>
public sealed class GlobalVariableStore
{
    /// <summary>Formatversion der Datei.</summary>
    public const int FormatVersion = 1;

    /// <summary>Wie lange auf eine Sperre gewartet wird.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Speicher an <paramref name="path"/>.</summary>
    public GlobalVariableStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = System.IO.Path.GetFullPath(path);
    }

    /// <summary>Der Pfad der Datei.</summary>
    public string Path { get; }

    private const string FileName = "global-variables.json";

    /// <summary>
    /// Der Standardpfad: unter Windows <c>Plakette/global-variables.json</c> im gemeinsamen Programmdatenordner, unter Linux und
    /// macOS die Datei im Datenordner des Benutzers (<see cref="Settings.AppPaths.DataDirectory"/>). Mehrere Benutzer stellen
    /// dort einen gemeinsamen Pfad ein.
    /// </summary>
    public static string DefaultPath =>
        ResolveDefaultPath(OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Settings.AppPaths.DataDirectory, File.Exists);

    /// <summary>
    /// Wählt den Standardpfad. Unter Linux und macOS ist der gemeinsame Ordner <c>/usr/share</c>, in dem nur der Administrator
    /// schreiben darf; eine Datei, die er dort für frühere Versionen angelegt hat, gilt weiter.
    /// </summary>
    internal static string ResolveDefaultPath(bool windows, string commonDirectory, string dataDirectory, Func<string, bool> exists)
    {
        var common = System.IO.Path.Combine(commonDirectory, "Plakette", FileName);
        return windows || exists(common) ? common : System.IO.Path.Combine(dataDirectory, FileName);
    }

    /// <summary>Alle Variablen (Kopie); eine fehlende Datei ist ein leerer Speicher.</summary>
    /// <exception cref="GlobalVariableException">Datei gesperrt, unlesbar oder kaputt.</exception>
    public IReadOnlyList<GlobalVariable> Load() => Update(list => (false, list.Select(v => v.Clone()).ToList()));

    /// <summary>
    /// Liest, ändert und schreibt unter Sperre in einem Schritt. <paramref name="change"/> bekommt die Liste und meldet, ob
    /// sie geschrieben werden soll.
    /// </summary>
    /// <remarks>
    /// SEC-032: Die Sperre ist eine eigene Sperrdatei; geschrieben wird atomar (Temp-Datei, dann Ersetzen). Ein Absturz
    /// mitten im Schreiben lässt den alten Stand stehen – nie eine leere Datei, mit der alle Zähler von vorn begännen.
    /// </remarks>
    /// <exception cref="GlobalVariableException">Datei gesperrt, unlesbar, kaputt oder nicht schreibbar.</exception>
    public T Update<T>(Func<List<GlobalVariable>, (bool Write, T Result)> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Settings.FileLock gate;
        try
        {
            gate = Settings.FileLock.Acquire(Path, LockTimeout);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new GlobalVariableException(Format(DataStrings.Data_Global_StoreLocked, Path), ex);
        }
        using (gate)
        {
            byte[] bytes;
            try
            {
                bytes = File.Exists(Path) ? Settings.AtomicFile.ReadAllBytes(Path) : [];
            }
            catch (FileNotFoundException)
            {
                bytes = [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new GlobalVariableException(Format(DataStrings.Data_Global_StoreLocked, Path), ex);
            }
            var list = Read(bytes);
            var (write, result) = change(list);
            if (write)
            {
                try
                {
                    Write(Path, list);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    throw new GlobalVariableException(Format(DataStrings.Data_Global_StoreLocked, Path), ex);
                }
            }
            return result;
        }
    }

    /// <summary>Speichert die ganze Liste (Verwaltung der globalen Variablen).</summary>
    public void Save(IReadOnlyList<GlobalVariable> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        Update(list =>
        {
            list.Clear();
            list.AddRange(variables.Select(v => v.Clone()));
            return (true, 0);
        });
    }

    private List<GlobalVariable> Read(byte[] bytes)
    {
        if (bytes.Length == 0) return [];
        try
        {
            var file = JsonSerializer.Deserialize<StoreFile>(bytes, JsonOptions);
            if (file is null) return [];
            if (file.FormatVersion > FormatVersion) throw new GlobalVariableException(Format(DataStrings.Data_Global_StoreTooNew, Path));
            var list = (file.Variables ?? []).Where(v => v is not null).ToList();
            foreach (var variable in list)
            {
                variable.Name = variable.Name?.Trim() ?? "";
                variable.Description ??= "";
                variable.Value ??= "";
                if (string.IsNullOrEmpty(variable.PadCharacter)) variable.PadCharacter = " ";
                if (variable.Step == 0) variable.Step = 1;
                variable.RepeatEach = Math.Max(1, variable.RepeatEach);
                // Gleich „Etiketten je Wert“ = verbraucht: der letzte Wert vor dem Ende des Zählers
                variable.RepeatState = Math.Clamp(variable.RepeatState, 0, variable.RepeatEach);
                if (string.IsNullOrEmpty(variable.Id)) variable.Id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            }
            return list;
        }
        catch (JsonException ex)
        {
            throw new GlobalVariableException(Format(DataStrings.Data_Global_StoreInvalid, Path, ex.Message), ex);
        }
    }

    private static void Write(string path, List<GlobalVariable> list)
    {
        var json = JsonSerializer.Serialize(new StoreFile { FormatVersion = FormatVersion, Variables = list }, JsonOptions).ReplaceLineEndings("\n") + "\n";
        // Gemeinsame Datei aller Benutzer: Rechte einer vorhandenen Datei bleiben (ownerOnly: false)
        Settings.FileLock.Replace(path, new UTF8Encoding(false).GetBytes(json));
    }

    /// <summary>
    /// Reserviert für einen Auftrag (IC-507): <paramref name="advance"/> bekommt die aktuellen Stände (Name → Kopie) und
    /// liefert die neuen Stände nach dem Druck; beides geschieht unter einer Sperre. Das Ergebnis enthält die Stände vor
    /// und nach dem Auftrag (für <see cref="Release"/>).
    /// </summary>
    public GlobalReservation Reserve(IReadOnlyCollection<string> names, Func<IReadOnlyDictionary<string, GlobalVariable>, IReadOnlyDictionary<string, GlobalVariable>> advance)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(advance);
        return Update(list =>
        {
            var before = new Dictionary<string, GlobalVariable>(StringComparer.OrdinalIgnoreCase);
            foreach (var variable in list)
                if (names.Contains(variable.Name, StringComparer.OrdinalIgnoreCase)) before.TryAdd(variable.Name, variable.Clone());
            var after = advance(before);
            bool changed = false;
            foreach (var (name, next) in after)
            {
                int index = list.FindIndex(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0) continue;
                list[index] = next.Clone();
                changed = true;
            }
            return (changed, new GlobalReservation(before, after));
        });
    }

    /// <summary>
    /// Gibt eine Reservierung zurück (der Druck ist gescheitert): Jede Variable bekommt ihren alten Stand, wenn sie noch
    /// genau den reservierten hat; hat inzwischen ein anderer Auftrag weitergezählt, bleibt sie (die Nummern sind dann
    /// verbraucht, aber nie doppelt).
    /// </summary>
    public void Release(GlobalReservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        Update(list =>
        {
            bool changed = false;
            foreach (var (name, after) in reservation.After)
            {
                int index = list.FindIndex(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || !reservation.Before.TryGetValue(name, out var before)) continue;
                if (list[index].Value == after.Value && list[index].RepeatState == after.RepeatState)
                {
                    list[index] = before.Clone();
                    changed = true;
                }
            }
            return (changed, 0);
        });
    }

    private static string Format(string pattern, params object[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);

    private sealed class StoreFile
    {
        public int FormatVersion { get; set; }
        public List<GlobalVariable>? Variables { get; set; }
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }
    }
}

/// <summary>Reservierte Stände globaler Variablen eines Auftrags (vorher und nachher, Name → Stand).</summary>
public sealed record GlobalReservation(IReadOnlyDictionary<string, GlobalVariable> Before, IReadOnlyDictionary<string, GlobalVariable> After);
