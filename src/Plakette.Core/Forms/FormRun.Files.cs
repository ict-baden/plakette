// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Xsl;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

// Dateioperationen, Auswahl einer Datei, XML-Umwandlung, Datenfilter
internal sealed partial class FormRun
{
    /// <summary>Größte Datei, die eine Aktion liest (64 MiB).</summary>
    internal const long MaxReadBytes = 64L * 1024 * 1024;

    private async Task ReadFileAsync(FormAction action, CancellationToken ct)
    {
        string path = PathOf(Text(action, "file"));
        long retries = Math.Clamp(Number(action, "retries"), 0, 100);
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(Number(action, "retryIntervalMs"), 0, 60_000));
        for (long attempt = 0; ; attempt++)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) throw new FileNotFoundException(Format(FormStrings.Form_Run_FileNotFound, path));
                if (info.Length > MaxReadBytes) throw new FormActionException(Format(FormStrings.Form_Run_FileTooLarge, path, MaxReadBytes / (1024 * 1024)));
                string text = await File.ReadAllTextAsync(path, EncodingOf(Raw(action, "encoding")), ct).ConfigureAwait(false);
                await SetAsync(Raw(action, "variable"), text, ct).ConfigureAwait(false);
                return;
            }
            catch (IOException) when (attempt < retries)
            {
                // Wiederholen (z. B. Datei noch gesperrt oder noch nicht da)
                await Task.Delay(interval, ct).ConfigureAwait(false);
            }
        }
    }

    private Task SaveFile(FormAction action)
    {
        string path = PathOf(Text(action, "file"));
        string content = Text(action, "content");
        Library.ServerFiles.RefuseWrite(path);
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        var encoding = EncodingOf(Raw(action, "encoding"));
        if (Flag(action, "createNew")) File.WriteAllText(path, content, encoding);
        else File.AppendAllText(path, content, encoding);
        return Task.CompletedTask;
    }

    private Task DeleteFile(FormAction action)
    {
        string path = PathOf(Text(action, "file"));
        if (!File.Exists(path)) throw new FormActionException(Format(FormStrings.Form_Run_FileNotFound, path));
        Library.ServerFiles.RefuseWrite(path);
        File.Delete(path);
        return Task.CompletedTask;
    }

    private async Task BrowseFileAsync(FormAction action, CancellationToken ct)
    {
        bool folder = Raw(action, "type") == "folder";
        string? chosen = await session.Host.BrowseAsync(folder, Raw(action, "filter"), Text(action, "startFolder"), Text(action, "title"),
            Flag(action, "allowNonExisting"), ct).ConfigureAwait(false);
        if (chosen is null) throw new FormAbortException();
        if (!Flag(action, "allowNonExisting") && !folder && !File.Exists(chosen)) throw new FormActionException(Format(FormStrings.Form_Run_FileNotFound, chosen));
        await SetAsync(Raw(action, "variable"), chosen, ct).ConfigureAwait(false);
    }

    /// <summary>XML mit XSLT umwandeln (FO-268): ohne Skripte, ohne DTD, ohne Nachladen fremder Dateien.</summary>
    private async Task XmlTransformAsync(FormAction action, CancellationToken ct)
    {
        string source = Raw(action, "sourceFile") is { Length: > 0 } ? await ReadLimitedAsync(PathOf(Text(action, "sourceFile")), ct).ConfigureAwait(false) : Text(action, "source");
        string xslt = Raw(action, "xsltFile") is { Length: > 0 } ? await ReadLimitedAsync(PathOf(Text(action, "xsltFile")), ct).ConfigureAwait(false) : Raw(action, "xslt");
        if (xslt.Trim().Length == 0) throw new FormActionException(FormStrings.Form_Run_XsltMissing);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxReadBytes };
        var transform = new XslCompiledTransform();
        using (var reader = XmlReader.Create(new StringReader(xslt), settings))
            transform.Load(reader, new XsltSettings(enableDocumentFunction: false, enableScript: false), null);
        var output = new StringBuilder();
        using (var reader = XmlReader.Create(new StringReader(source), settings))
        using (var writer = XmlWriter.Create(output, transform.OutputSettings))
            transform.Transform(reader, null, writer, null);
        await SetAsync(Raw(action, "variable"), output.ToString(), ct).ConfigureAwait(false);
    }

    private static async Task<string> ReadLimitedAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FormActionException(Format(FormStrings.Form_Run_FileNotFound, path));
        if (info.Length > MaxReadBytes) throw new FormActionException(Format(FormStrings.Form_Run_FileTooLarge, path, MaxReadBytes / (1024 * 1024)));
        return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Datenfilter (FO-269): zerlegt Daten in Datenblöcke – getrennte Felder (eine Zeile je Block, Kopfzeile mit Namen) oder
    /// regulärer Ausdruck (ein Treffer je Block, benannte Gruppen). Die Zuordnung „Feld=Variable“ setzt die Werte des ersten
    /// Blocks; die Unteraktionen (z. B. „Für jeden Datenblock“) sehen alle Blöcke.
    /// </summary>
    private async Task UseDataFilterAsync(FormAction action, int depth, CancellationToken ct)
    {
        string data = Raw(action, "source") == "file" ? await ReadLimitedAsync(PathOf(Text(action, "file")), ct).ConfigureAwait(false) : Text(action, "data");
        var blocks = DataFilter.Apply(data, Raw(action, "filterKind"), SeparatorOf(Raw(action, "separator")), Flag(action, "hasHeader"), Raw(action, "pattern"));
        var mapping = Pairs(Raw(action, "mapping"));
        var previous = context.FilterBlocks;
        context.FilterBlocks = blocks.Select(b => Map(b, mapping)).ToList();
        try
        {
            if (context.FilterBlocks.Count > 0) await AssignAsync(context.FilterBlocks[0], ct).ConfigureAwait(false);
            await ChildrenAsync(action, depth, ct).ConfigureAwait(false);
        }
        finally
        {
            context.FilterBlocks = previous;
        }
    }

    private static Dictionary<string, string> Map(Dictionary<string, string> block, List<(string Key, string Value)> mapping)
    {
        if (mapping.Count == 0) return block;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (field, variable) in mapping)
            if (block.TryGetValue(field, out var value)) result[variable] = value;
        return result;
    }

    private async Task AssignAsync(Dictionary<string, string> values, CancellationToken ct)
    {
        foreach (var (name, value) in values)
        {
            if (!Data.Variable.IsValidName(name) || session.Values.IsSystem(name)) continue;
            await SetAsync(name, value, ct).ConfigureAwait(false);
        }
    }

    private async Task ForEachDataBlockAsync(FormAction action, int depth, CancellationToken ct)
    {
        var blocks = context.FilterBlocks ?? throw new FormActionException(FormStrings.Form_Run_NoDataFilter);
        for (int i = 0; i < blocks.Count; i++)
        {
            await LoopRoundAsync(action, depth, i, async () =>
            {
                await AssignAsync(blocks[i], ct).ConfigureAwait(false);
                await ChildrenAsync(action, depth, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Eine Runde einer Schleife mit Meldung von Beginn und Ende (FO-299).</summary>
    internal async Task LoopRoundAsync(FormAction action, int depth, int index, Func<Task> body)
    {
        string round = (index + 1).ToString(CultureInfo.CurrentCulture);
        session.Log(FormTraceKind.LoopStart, Format(FormStrings.Form_Trace_LoopStart, NameOf(action), round), action.Id, depth);
        context.LoopDepth++;
        try
        {
            await body().ConfigureAwait(false);
        }
        finally
        {
            context.LoopDepth--;
            session.Log(FormTraceKind.LoopEnd, Format(FormStrings.Form_Trace_LoopEnd, NameOf(action), round), action.Id, depth);
        }
    }
}

/// <summary>Zerlegt Daten in Datenblöcke (Aktion „Datenfilter verwenden“).</summary>
public static class DataFilter
{
    /// <summary>Größte Zahl der Blöcke.</summary>
    public const int MaxBlocks = 100_000;

    /// <summary>Wendet den Filter an.</summary>
    /// <param name="data">Die Daten.</param>
    /// <param name="kind"><c>delimited</c> (Zeilen mit Trennzeichen) oder <c>regex</c> (benannte Gruppen).</param>
    /// <param name="separator">Trennzeichen.</param>
    /// <param name="hasHeader">Erste Zeile enthält die Feldnamen (sonst <c>Field1</c>, <c>Field2</c> …).</param>
    /// <param name="pattern">Regulärer Ausdruck (Zeitlimit 1 s).</param>
    /// <exception cref="FormActionException">Ungültiger Ausdruck oder Zeitüberschreitung.</exception>
    public static List<Dictionary<string, string>> Apply(string data, string kind, char separator, bool hasHeader, string pattern)
    {
        var blocks = new List<Dictionary<string, string>>();
        if (kind == "regex")
        {
            Regex regex;
            try
            {
                regex = new Regex(pattern, RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException)
            {
                throw new FormActionException(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_PatternInvalid, pattern));
            }
            try
            {
                foreach (Match match in regex.Matches(data))
                {
                    var block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var name in regex.GetGroupNames())
                        if (!int.TryParse(name, out _)) block[name] = match.Groups[name].Value;
                    blocks.Add(block);
                    if (blocks.Count >= MaxBlocks) break;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                throw new FormActionException(string.Format(CultureInfo.CurrentCulture, FormStrings.Form_Run_PatternTimeout, pattern));
            }
            return blocks;
        }
        var rows = VariableData.Rows(data, separator);
        if (rows.Count == 0) return blocks;
        List<string> header = hasHeader ? rows[0].Select(h => h.Trim()).ToList() : [];
        foreach (var row in rows.Skip(hasHeader ? 1 : 0))
        {
            var block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < row.Count; i++)
            {
                string name = i < header.Count && header[i].Length > 0 ? header[i] : "Field" + (i + 1).ToString(CultureInfo.InvariantCulture);
                block[name] = row[i];
            }
            blocks.Add(block);
            if (blocks.Count >= MaxBlocks) break;
        }
        return blocks;
    }
}
