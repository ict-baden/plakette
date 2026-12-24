// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json.Nodes;
using Plakette.Core.Format;
using Plakette.Core.Library;
using Plakette.Core.Resources;

namespace Plakette.Cli.Batch;

/// <summary>
/// <c>bibliothek</c>/<c>library</c> (E11, Kapitel 14 IC-602 … IC-610): die Vorlagenbibliothek von der Befehlszeile –
/// einrichten, auflisten, suchen, hinzufügen, aus- und einchecken, Verlauf, Vergleich, zurückrollen, freigeben,
/// Schlagwörter, verschieben, Papierkorb, Verbindungsprüfung. Ohne <c>--bibliothek</c> gilt die erste Bibliothek aus den
/// Einstellungen. Schreibende Befehle verweigern die Betriebsarten ohne Speichern (Exitcode 4), ebenso eine Sperre
/// eines anderen Benutzers.
/// </summary>
internal static class LibraryCommand
{
    private static readonly CliOption[] Options =
    [
        new("library", true, false, "--bibliothek", "--library"),
        new("comment", true, false, "--kommentar", "--comment"),
        // UX-013: E-Signatur light wie bei „freigeben“/„approve“ – der Anmeldename noch einmal
        new("confirm", true, false, "--bestaetigung", "--bestätigung", "--confirm"),
        new("version", true, false, "--version"),
        new("approved", false, false, "--freigegeben", "--approved"),
        new("tag", true, true, "--schlagwort", "--tag"),
        new("add", true, true, "--hinzu", "--add"),
        new("remove", true, true, "--weg", "--remove"),
        new("search", true, false, "--suche", "--search"),
        new("file", true, false, "--datei", "--file"),
        new("image", true, false, "--bild", "--image"),
        new("name", true, false, "--name"),
        new("all", false, false, "--alle", "--all"),
        new("description", true, false, "--beschreibung", "--description"),
        new("overwrite", false, false, "--ueberschreiben", "--überschreiben", "--overwrite"),
    ];

    /// <summary>Unterbefehle (deutsch, englisch) → feste Kennung.</summary>
    private static readonly Dictionary<string, string> Verbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["einrichten"] = "init", ["init"] = "init",
        ["liste"] = "list", ["list"] = "list",
        ["suche"] = "search", ["suchen"] = "search", ["search"] = "search",
        ["info"] = "info",
        ["hinzufuegen"] = "add", ["hinzufügen"] = "add", ["add"] = "add",
        ["einchecken"] = "checkin", ["checkin"] = "checkin", ["check-in"] = "checkin",
        ["auschecken"] = "checkout", ["checkout"] = "checkout", ["check-out"] = "checkout",
        ["verwerfen"] = "discard", ["discard"] = "discard",
        ["entsperren"] = "unlock", ["unlock"] = "unlock",
        ["freigeben"] = "approve", ["approve"] = "approve",
        ["widerrufen"] = "revoke", ["revoke"] = "revoke",
        ["verlauf"] = "history", ["history"] = "history",
        ["vergleichen"] = "diff", ["diff"] = "diff", ["compare"] = "diff",
        ["zurueckrollen"] = "rollback", ["zurückrollen"] = "rollback", ["rollback"] = "rollback",
        ["holen"] = "get", ["get"] = "get",
        ["schlagwoerter"] = "tags", ["schlagwörter"] = "tags", ["tags"] = "tags",
        ["beschreiben"] = "describe", ["describe"] = "describe",
        ["verschieben"] = "move", ["move"] = "move",
        ["loeschen"] = "delete", ["löschen"] = "delete", ["delete"] = "delete",
        ["papierkorb"] = "trash", ["trash"] = "trash",
        ["wiederherstellen"] = "restore", ["restore"] = "restore",
        ["leeren"] = "purge", ["purge"] = "purge",
        ["verbindung"] = "test", ["test"] = "test",
    };

    /// <summary>Befehle, die schreiben (in den Betriebsarten ohne Speichern verweigert).</summary>
    private static readonly HashSet<string> Writing = ["init", "add", "checkin", "checkout", "discard", "unlock", "approve", "revoke", "rollback", "tags", "describe", "move", "delete", "restore", "purge"];

    /// <summary>Der Benutzer für Versionen und Sperren (Einstellung „Name in der Bibliothek“, sonst Anmeldename).</summary>
    public static LibraryUser User(CliContext context) => LibraryUser.Current(B14Commands.Settings(context).LibraryUserName);

    /// <summary>Passt die Bestätigung zum Anmeldenamen des Systems bzw. zum Benutzernamen der Bibliothek (Einstellung)?</summary>
    private static bool Confirmed(string? typed, LibraryUser user) =>
        Core.Production.Signature.Confirms(typed, Core.Production.Signature.CurrentUser()) || Core.Production.Signature.Confirms(typed, user.Name);

    public static int Run(IReadOnlyList<string> args, CliContext context)
    {
        var usage = string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UsageLibrary, CommandLine.CommandName);
        var parsed = CliArgs.Parse(args, Options, usage);
        if (parsed.Positional.Count == 0) throw new UsageException(LibraryStrings.Library_Cli_MissingVerb, usage);
        if (!Verbs.TryGetValue(parsed.Positional[0], out var verb))
            throw new UsageException(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_UnknownVerb, parsed.Positional[0]), usage);
        var response = new CliResponse("library." + verb, parsed.Json, context);
        var rest = parsed.Positional.Skip(1).ToList();
        if (Writing.Contains(verb) && B14Commands.RefuseSave(context, response)) return response.Finish(CommandLine.ExitRefused);

        string root;
        if (parsed.Value("library") is { } given) root = CliArgs.FullPath(given, usage);
        else if (verb == "init" && rest.Count > 0) root = CliArgs.FullPath(rest[0], usage);
        else if (B14Commands.Settings(context).LibraryFolders.FirstOrDefault() is { } configured) root = configured;
        else throw new UsageException(LibraryStrings.Library_Cli_NoLibrary, usage);

        try
        {
            if (verb == "test") return Test(root, response);
            if (verb == "init")
            {
                var created = TemplateLibrary.Create(root, User(context), context.Clock, parsed.Value("name"));
                response.Result["library"] = created.Root;
                response.Result["name"] = created.Name;
                response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_Created, created.Root));
                return response.Finish(CommandLine.ExitOk);
            }
            var library = TemplateLibrary.Open(root, User(context), context.Clock);
            response.Result["library"] = library.Root;
            // UX-013: Freigeben und Zurückziehen nur mit Bestätigung des Anmeldenamens (wie „approve <datei>“)
            if (verb is "approve" or "revoke" && !Confirmed(parsed.Value("confirm"), library.User))
            {
                response.Error(CliCodes.Refused, string.Format(CultureInfo.CurrentCulture, ProductionStrings.Production_Approval_SignatureWrong, Core.Production.Signature.CurrentUser()));
                return response.Finish(CommandLine.ExitRefused);
            }
            return verb switch
            {
                "list" => List(library, Arg(rest, 0, optional: true, usage), null, parsed, response),
                "search" => List(library, null, Arg(rest, 0, optional: true, usage) ?? parsed.Value("search") ?? "", parsed, response),
                "info" => Info(library, Arg(rest, 0, false, usage)!, response),
                "add" => Add(library, rest, parsed, response, usage),
                "checkin" => CheckIn(library, Arg(rest, 0, false, usage)!, parsed, response, usage),
                "checkout" => Simple(library, response, rest, usage, (l, p) => { var c = l.CheckOut(p); return Format(LibraryStrings.Library_Cli_CheckedOut, p, c.User); }),
                "discard" => Simple(library, response, rest, usage, (l, p) => { l.DiscardCheckOut(p); return Format(LibraryStrings.Library_Cli_Discarded, p); }),
                "unlock" => Simple(library, response, rest, usage, (l, p) => { l.ReleaseCheckOut(p); return Format(LibraryStrings.Library_Cli_Unlocked, p); }),
                "approve" => Approve(library, Arg(rest, 0, false, usage)!, parsed, response, usage),
                "revoke" => Simple(library, response, rest, usage, (l, p) => { var r = l.Revoke(p, parsed.Value("comment") ?? ""); return Format(LibraryStrings.Library_Cli_Revoked, p, r.Version); }),
                "history" => History(library, Arg(rest, 0, false, usage)!, response),
                "diff" => Diff(library, rest, parsed, response, usage),
                "rollback" => Rollback(library, rest, parsed, response, usage),
                "get" => Get(library, rest, parsed, response, usage),
                "tags" => Tags(library, Arg(rest, 0, false, usage)!, parsed, response),
                "describe" => Simple(library, response, rest, usage, (l, p) => { l.SetDescription(p, parsed.Value("description") ?? ""); return Format(LibraryStrings.Library_Cli_Described, p); }),
                "move" => Move(library, rest, response, usage),
                "delete" => Simple(library, response, rest, usage, (l, p) => { var t = l.Delete(p); return Format(LibraryStrings.Library_Cli_Deleted, p, t.Id); }),
                "trash" => Trash(library, response),
                "restore" => Restore(library, rest, response, usage),
                _ => Purge(library, rest, parsed, response, usage),
            };
        }
        catch (LibraryException ex)
        {
            response.Error(ex.Code, ex.Message);
            return response.Finish(ex.Kind is LibraryErrorKind.Locked or LibraryErrorKind.NotCheckedOut ? CommandLine.ExitRefused : CommandLine.ExitError);
        }
    }

    // ================= Unterbefehle =================

    private static int Test(string root, CliResponse response)
    {
        var check = TemplateLibrary.Check(root);
        response.Result["library"] = root;
        response.Result["reachable"] = check.Exists;
        response.Result["isLibrary"] = check.IsLibrary;
        response.Result["writable"] = check.CanWrite;
        response.Result["templates"] = check.Templates;
        response.Result["milliseconds"] = check.Milliseconds;
        if (check.Problem is { } problem)
        {
            response.Error(check.Exists ? "library.notALibrary" : "library.notFound", problem);
            return response.Finish(CommandLine.ExitError);
        }
        response.Line(string.Format(CultureInfo.CurrentCulture, LibraryStrings.Library_Cli_TestOk, root, check.Templates, check.Milliseconds));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int List(TemplateLibrary library, string? folder, string? query, CliArgs parsed, CliResponse response)
    {
        var tags = parsed.Values("tag");
        var entries = query is null && tags.Count == 0 ? library.List(folder) : library.Search(query, tags.ToList());
        if (query is null && tags.Count > 0 && folder is not null) entries = entries.Where(e => e.Path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        var list = new JsonArray();
        foreach (var entry in entries)
        {
            list.Add(Entry(entry));
            response.Line(Format(LibraryStrings.Library_Cli_ListLine, entry.Path, entry.Latest?.Number ?? 0, Status(entry),
                entry.Tags.Count == 0 ? "" : string.Join(", ", entry.Tags)));
        }
        response.Result["templates"] = list;
        response.Line(Format(LibraryStrings.Library_Cli_ListSummary, entries.Count));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Info(TemplateLibrary library, string path, CliResponse response)
    {
        var entry = library.Get(path);
        response.Result["template"] = Entry(entry);
        response.Line(Format(LibraryStrings.Library_Cli_ListLine, entry.Path, entry.Latest?.Number ?? 0, Status(entry), string.Join(", ", entry.Tags)));
        if (entry.Description.Length > 0) response.Line("    " + entry.Description);
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Add(TemplateLibrary library, List<string> rest, CliArgs parsed, CliResponse response, string usage)
    {
        var file = CliArgs.FullPath(Arg(rest, 0, false, usage)!, usage);
        var target = Arg(rest, 1, optional: true, usage) ?? Path.GetFileName(file);
        if (!File.Exists(file))
        {
            response.Error(CliCodes.FileMissing, Format(LibraryStrings.Library_Cli_SourceMissing, file));
            return response.Finish(CommandLine.ExitError);
        }
        var bytes = File.ReadAllBytes(file);
        var comment = parsed.Value("comment") ?? Format(LibraryStrings.Library_Version_Added, Path.GetFileName(file));
        var path = LibraryPaths.Normalize(target, template: true);
        LibraryVersion version;
        if (parsed.Has("overwrite") && File.Exists(library.FullPath(path))) version = library.Commit(path, bytes, comment);
        else version = library.Add(path, bytes, comment);
        if (parsed.Values("tag").Count > 0) library.SetTags(path, parsed.Values("tag"));
        response.Result["template"] = Entry(library.Get(path));
        response.Line(Format(LibraryStrings.Library_Cli_Added, path, version.Number));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int CheckIn(TemplateLibrary library, string path, CliArgs parsed, CliResponse response, string usage)
    {
        byte[]? content = parsed.Value("file") is { } file ? File.ReadAllBytes(CliArgs.FullPath(file, usage)) : null;
        var version = library.CheckIn(path, parsed.Value("comment") ?? "", content);
        var normalized = LibraryPaths.Normalize(path, template: true);
        response.Result["template"] = Entry(library.Get(normalized));
        response.Result["newVersion"] = version is not null;
        response.Line(version is null ? Format(LibraryStrings.Library_Cli_CheckedInUnchanged, normalized) : Format(LibraryStrings.Library_Cli_CheckedIn, normalized, version.Number));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Approve(TemplateLibrary library, string path, CliArgs parsed, CliResponse response, string usage)
    {
        int? version = parsed.Has("version") ? parsed.Number("version", 1, int.MaxValue, 1, usage) : null;
        var approval = library.Approve(path, version, parsed.Value("comment") ?? "");
        response.Result["approval"] = Approval(approval);
        response.Line(Format(LibraryStrings.Library_Cli_Approved, LibraryPaths.Normalize(path, true), approval.Version, approval.User, Local(approval.Time)));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int History(TemplateLibrary library, string path, CliResponse response)
    {
        var entry = library.Get(path);
        var versions = new JsonArray();
        foreach (var version in entry.Versions)
        {
            versions.Add(Version(version));
            response.Line(VersionLine(version, entry.Approval));
        }
        var approvals = new JsonArray();
        foreach (var approval in library.Approvals(path)) approvals.Add(Approval(approval));
        response.Result["template"] = entry.Path;
        response.Result["versions"] = versions;
        response.Result["approvals"] = approvals;
        return response.Finish(CommandLine.ExitOk);
    }

    /// <summary>Eine Zeile des Verlaufs: Nummer, Zeit, Benutzer, Kommentar, Freigabe – wie im Verlaufsfenster.</summary>
    internal static string VersionLine(LibraryVersion version, LibraryApproval? approval)
    {
        var line = Format(LibraryStrings.Library_History_Line, version.Number, Local(version.Time), version.User, version.Machine,
            version.Comment.Length == 0 ? LibraryStrings.Library_History_NoComment : version.Comment);
        if (version.Kind == LibraryVersionKind.Rollback && version.BasedOn is { } basedOn) line += " " + Format(LibraryStrings.Library_History_RolledBack, basedOn);
        if (approval?.Version == version.Number) line += " " + Format(LibraryStrings.Library_History_Approved, approval.User, Local(approval.Time));
        return line;
    }

    private static int Diff(TemplateLibrary library, List<string> rest, CliArgs parsed, CliResponse response, string usage)
    {
        var path = Arg(rest, 0, false, usage)!;
        int a = Version(Arg(rest, 1, false, usage)!, usage);
        int? b = Arg(rest, 2, true, usage) is { } second ? Version(second, usage) : null;
        var comparison = library.Compare(path, a, b);
        return CompareCommand.Report(comparison, parsed.Value("image") is { } image ? CliArgs.FullPath(image, usage) : null, response);
    }

    private static int Rollback(TemplateLibrary library, List<string> rest, CliArgs parsed, CliResponse response, string usage)
    {
        var path = Arg(rest, 0, false, usage)!;
        int number = Version(Arg(rest, 1, false, usage)!, usage);
        var version = library.Rollback(path, number, parsed.Value("comment") ?? Format(LibraryStrings.Library_Version_RolledBack, number));
        response.Result["version"] = Version(version);
        response.Line(Format(LibraryStrings.Library_Cli_RolledBack, LibraryPaths.Normalize(path, true), number, version.Number));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Get(TemplateLibrary library, List<string> rest, CliArgs parsed, CliResponse response, string usage)
    {
        var path = Arg(rest, 0, false, usage)!;
        var output = CliArgs.FullPath(Arg(rest, 1, false, usage)!, usage);
        if (!LabelFile.IsLabelPath(output)) output += LabelFile.Extension;
        if (ServerFiles.Contains(output))
        {
            response.Error(CliCodes.Io, ServerStrings.Server_Save_Internal);
            return response.Finish(CommandLine.ExitError);
        }
        if (File.Exists(output) && !parsed.Has("overwrite"))
        {
            response.Error(CliCodes.ImportTargetExists, Format(LibraryStrings.Library_Error_Exists, output));
            return response.Finish(CommandLine.ExitError);
        }
        int number;
        if (parsed.Has("approved"))
            number = library.ApprovedVersion(path)?.Number ?? throw new LibraryException(LibraryErrorKind.InvalidVersion, Format(LibraryStrings.Library_Error_NotApproved, path));
        else if (parsed.Has("version")) number = parsed.Number("version", 1, int.MaxValue, 1, usage);
        else number = library.Get(path).Latest?.Number ?? throw new LibraryException(LibraryErrorKind.InvalidVersion, Format(LibraryStrings.Library_Error_NoVersions, path));
        var bytes = library.ReadVersion(path, number);
        Core.Settings.AtomicFile.Write(output, bytes, ownerOnly: false);
        response.Result["version"] = number;
        response.Result["output"] = output;
        response.Line(Format(LibraryStrings.Library_Cli_Got, LibraryPaths.Normalize(path, true), number, output));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Tags(TemplateLibrary library, string path, CliArgs parsed, CliResponse response)
    {
        var tags = library.Get(path).Tags.ToList();
        tags.AddRange(parsed.Values("add"));
        tags.RemoveAll(t => parsed.Values("remove").Contains(t, StringComparer.OrdinalIgnoreCase));
        var result = parsed.Values("add").Count + parsed.Values("remove").Count > 0 ? library.SetTags(path, tags) : TemplateLibrary.NormalizeTags(tags);
        response.Result["tags"] = new JsonArray(result.Select(t => (JsonNode?)t).ToArray());
        response.Line(result.Count == 0 ? LibraryStrings.Library_Cli_NoTags : string.Join(", ", result));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Move(TemplateLibrary library, List<string> rest, CliResponse response, string usage)
    {
        var from = Arg(rest, 0, false, usage)!;
        var to = Arg(rest, 1, false, usage)!;
        library.Move(from, to);
        response.Line(Format(LibraryStrings.Library_Cli_Moved, LibraryPaths.Normalize(from, true), LibraryPaths.Normalize(to, true)));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Trash(TemplateLibrary library, CliResponse response)
    {
        var list = new JsonArray();
        var entries = library.Trash();
        foreach (var entry in entries)
        {
            list.Add(new JsonObject
            {
                ["id"] = entry.Id, ["originalPath"] = entry.OriginalPath, ["deletedBy"] = entry.DeletedBy,
                ["deletedAt"] = CliResponse.Time(entry.DeletedAt), ["versions"] = entry.Versions,
            });
            response.Line(Format(LibraryStrings.Library_Cli_TrashLine, entry.Id, entry.OriginalPath, entry.DeletedBy, Local(entry.DeletedAt), entry.Versions));
        }
        response.Result["trash"] = list;
        if (entries.Count == 0) response.Line(LibraryStrings.Library_Trash_Empty);
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Restore(TemplateLibrary library, List<string> rest, CliResponse response, string usage)
    {
        var path = library.Restore(Arg(rest, 0, false, usage)!, Arg(rest, 1, true, usage));
        response.Result["template"] = path;
        response.Line(Format(LibraryStrings.Library_Cli_Restored, path));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Purge(TemplateLibrary library, List<string> rest, CliArgs parsed, CliResponse response, string usage)
    {
        if (parsed.Has("all"))
        {
            int count = library.EmptyTrash();
            response.Result["purged"] = count;
            response.Line(Format(LibraryStrings.Library_Cli_Purged, count));
            return response.Finish(CommandLine.ExitOk);
        }
        library.Purge(Arg(rest, 0, false, usage)!);
        response.Result["purged"] = 1;
        response.Line(Format(LibraryStrings.Library_Cli_Purged, 1));
        return response.Finish(CommandLine.ExitOk);
    }

    private static int Simple(TemplateLibrary library, CliResponse response, List<string> rest, string usage, Func<TemplateLibrary, string, string> action)
    {
        var path = LibraryPaths.Normalize(Arg(rest, 0, false, usage)!, template: true);
        var text = action(library, path);
        response.Result["template"] = File.Exists(library.FullPath(path)) ? Entry(library.Get(path)) : path;
        response.Line(text);
        return response.Finish(CommandLine.ExitOk);
    }

    // ================= JSON und Text =================

    internal static JsonObject Entry(LibraryEntry entry) => new()
    {
        ["path"] = entry.Path,
        ["name"] = entry.Name,
        ["folder"] = entry.Folder,
        ["tags"] = new JsonArray(entry.Tags.Select(t => (JsonNode?)t).ToArray()),
        ["description"] = entry.Description,
        ["latestVersion"] = entry.Latest?.Number ?? 0,
        ["versions"] = entry.Versions.Count,
        ["modified"] = entry.Modified,
        ["approvedVersion"] = entry.Approval?.Version,
        ["latestApproved"] = entry.LatestApproved,
        ["checkedOutBy"] = entry.CheckOut?.User,
        ["checkedOutOn"] = entry.CheckOut?.Machine,
        ["checkedOutSince"] = entry.CheckOut is { } c ? CliResponse.Time(c.Time) : null,
    };

    private static JsonObject Version(LibraryVersion version) => new()
    {
        ["number"] = version.Number,
        ["comment"] = version.Comment,
        ["user"] = version.User,
        ["machine"] = version.Machine,
        ["time"] = CliResponse.Time(version.Time),
        ["sha256"] = version.Sha256,
        ["size"] = version.Size,
        ["kind"] = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(version.Kind.ToString()),
        ["basedOn"] = version.BasedOn,
    };

    private static JsonObject Approval(LibraryApproval approval) => new()
    {
        ["version"] = approval.Version,
        ["user"] = approval.User,
        ["machine"] = approval.Machine,
        ["time"] = CliResponse.Time(approval.Time),
        ["comment"] = approval.Comment,
        ["revoked"] = approval.Revoked,
    };

    /// <summary>Zustand in einem Wort: freigegeben, geändert, ausgecheckt von …, neu.</summary>
    internal static string Status(LibraryEntry entry)
    {
        var parts = new List<string>();
        if (entry.Latest is null) parts.Add(LibraryStrings.Library_State_New);
        else if (entry.Modified) parts.Add(LibraryStrings.Library_State_Modified);
        if (entry.Approval is { } approval) parts.Add(entry.LatestApproved ? LibraryStrings.Library_State_Approved : Format(LibraryStrings.Library_State_ApprovedOlder, approval.Version));
        if (entry.CheckOut is { } checkOut) parts.Add(Format(LibraryStrings.Library_State_CheckedOut, checkOut.User));
        return parts.Count == 0 ? LibraryStrings.Library_State_Draft : string.Join(", ", parts);
    }

    internal static string Local(DateTimeOffset time) => time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static string? Arg(List<string> rest, int index, bool optional, string usage)
    {
        if (index < rest.Count) return rest[index];
        if (optional) return null;
        throw new UsageException(LibraryStrings.Library_Cli_MissingArgument, usage);
    }

    private static int Version(string text, string usage) =>
        int.TryParse(text.Trim().TrimStart('v', 'V'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n : throw new UsageException(Format(LibraryStrings.Library_Cli_BadVersion, text), usage);

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
