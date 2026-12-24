// SPDX-License-Identifier: MIT
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering;
using Plakette.Core.Rendering.Images;
using Setzerei.Client;

namespace Plakette.Tests.TestSupport;

/// <summary>
/// Ergänzt den nachgebauten Server um das, was die Seite <i>Bibliothek</i> braucht: Vorgänge mit Gründen, Vorschaubild, umbenennen,
/// verschieben, löschen, zurückholen, Ordner, Ablegen mit Unterordner und Freigabe.
/// </summary>
internal sealed class FakeLibrary
{
    private readonly FakeSetzerei _server;

    public FakeLibrary(FakeSetzerei server)
    {
        _server = server;
        server.Map("GET", "library/files/*", r => (r.Parts[0] == "find" ? server.Files.FirstOrDefault(f => f.Path == r.Value("path")) : Find(r)) is { } file ? FakeSetzerei.Ok(Detail(file, r.User)) : Missing());
        server.Map("GET", "library/files/*/preview", r => Find(r) is { } file && Preview(file) is { } png
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) } : FakeSetzerei.Error(HttpStatusCode.UnprocessableEntity, "SET-3001"));
        server.Map("PATCH", "library/files/*", r => Change(r, "rename", file =>
        {
            if (r.Json["version"]!.GetValue<int>() != file.Version) return FakeSetzerei.Error(HttpStatusCode.PreconditionFailed, SetzereiErrors.VersionConflict);
            var path = Join(FolderOf(file.Path), r.Json["name"]!.GetValue<string>());
            if (server.Files.Any(f => f != file && f.Path == path)) return FakeSetzerei.Error(HttpStatusCode.Conflict, SetzereiErrors.NameTaken, "Den Namen gibt es schon.");
            file.Path = path;
            file.Version++;
            return FakeSetzerei.Ok(Detail(file, r.User));
        }));
        server.Map("DELETE", "library/files/*", r => Change(r, "delete", file =>
        {
            if (r.Headers.IfMatch.FirstOrDefault()?.Tag != "\"" + file.Version + "\"") return FakeSetzerei.Error(HttpStatusCode.PreconditionFailed, SetzereiErrors.VersionConflict);
            server.Files.Remove(file);
            Trash.Add(file);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }));
        server.Map("POST", "library/files/*/rollback", r => Change(r, "rollback", file =>
        {
            var old = file.Revisions.First(v => v.Number == r.Json["revision"]!.GetValue<string>());
            server.AddRevision(file, old.Content, r.User, r.Json["comment"]?.GetValue<string>());
            return FakeSetzerei.Ok(Detail(file, r.User));
        }));
        server.Map("POST", "library/move", r =>
        {
            var file = server.Files.First(f => f.Id == r.Json["fileIds"]![0]!.GetValue<string>());
            if (Denied.TryGetValue("move", out var key)) return FakeSetzerei.Ok(new { results = new[] { new { id = file.Id, ok = false, error = new { code = SetzereiErrors.Forbidden, key } } } });
            file.Path = Join(r.Json["targetFolderId"]?.GetValue<string>()[2..] ?? "", file.Name);
            file.Version++;
            return FakeSetzerei.Ok(new { results = new[] { new { id = file.Id, ok = true } } });
        });
        server.Map("GET", "library/folders", _ =>
        {
            var folders = server.Files.Select(f => FolderOf(f.Path)).Concat(Folders).SelectMany(Parents).Distinct().Order(StringComparer.Ordinal).ToList();
            return FakeSetzerei.Ok(new { rootRights = Rights(""), rootFileCount = 0, items = folders.Select(f => Folder(f)).ToArray() });
        });
        server.Map("POST", "library/folders", r =>
        {
            var path = Join(r.Json["parentId"]?.GetValue<string>()[2..] ?? "", r.Json["name"]!.GetValue<string>());
            Folders.Add(path);
            return FakeSetzerei.Ok(Folder(path));
        });
        server.Map("POST", "library/files", r =>
        {
            var name = r.Value("name")!;
            if (Rejected.Contains(name)) return FakeSetzerei.Error(HttpStatusCode.BadRequest, SetzereiErrors.Invalid, "Diese Art von Datei nimmt der Server nicht.");
            string folder = Join(r.Value("folder") is { Length: > 2 } d ? d[2..] : "", r.Value("path") ?? ""), path = Join(folder, name);
            if (server.Files.Any(f => f.Path == path))
            {
                if (r.Value("conflict") != "rename") return FakeSetzerei.Error(HttpStatusCode.Conflict, SetzereiErrors.NameTaken);
                path = Join(folder, Path.GetFileNameWithoutExtension(name) + " (2)" + Path.GetExtension(name));
            }
            return FakeSetzerei.Ok(new { result = "created", file = Detail(server.Add(path, r.Body, r.User), r.User) });
        });
        server.Map("GET", "approval/files/*", r => Find(r) is not { } file ? Missing() : Steps.TryGetValue(file.Id, out var step)
            ? FakeSetzerei.Ok(new { fileId = file.Id, required = true, draft = Approval(file, step) }) : FakeSetzerei.Ok(new { fileId = file.Id, required = false }));
        server.Map("POST", "approval/changes", r =>
        {
            var item = r.Json["items"]![0]!;
            Steps[item["fileId"]!.GetValue<string>()] = r.Json["to"]!.GetValue<string>();
            Comments.Add(r.Json["comment"]?.GetValue<string>());
            return FakeSetzerei.Ok(new { results = new[] { new { id = item["fileId"]!.GetValue<string>(), ok = true } } });
        });
    }

    /// <summary>Vorgänge, die der Server verweigert, mit dem Schlüssel des Grundes.</summary>
    public Dictionary<string, string> Denied { get; } = [];
    /// <summary>Ordner, in die niemand etwas ablegen darf.</summary>
    public HashSet<string> ReadOnly { get; } = [];
    /// <summary>Leere Ordner.</summary>
    public List<string> Folders { get; } = [];
    /// <summary>Gelöschte Dateien.</summary>
    public List<FakeFile> Trash { get; } = [];
    /// <summary>Schritt der Freigabe je Datei (<c>entwurf</c> oder <c>pruefung</c>); ohne Eintrag gilt kein Ablauf.</summary>
    public Dictionary<string, string> Steps { get; } = [];
    /// <summary>Kommentare der Übergänge.</summary>
    public List<string?> Comments { get; } = [];
    /// <summary>Dateinamen, die der Server nicht nimmt.</summary>
    public HashSet<string> Rejected { get; } = [];

    private FakeFile? Find(FakeRequest r) => _server.Files.FirstOrDefault(f => f.Id == r.Parts[0]);

    private static HttpResponseMessage Missing() => FakeSetzerei.Error(HttpStatusCode.NotFound, SetzereiErrors.NotFound, "Die Datei gibt es nicht mehr.");

    private HttpResponseMessage Change(FakeRequest r, string action, Func<FakeFile, HttpResponseMessage> work) =>
        Find(r) is not { } file ? Missing() : Denied.TryGetValue(action, out var key) ? FakeSetzerei.Error(HttpStatusCode.Forbidden, SetzereiErrors.Forbidden, "Text zu " + key) : work(file);

    private JsonNode Detail(FakeFile file, string user)
    {
        var node = JsonSerializer.SerializeToNode(FakeSetzerei.Detail(file, user), JsonSerializerOptions.Web)!;
        var actions = node["actions"]!;
        actions["discard"] = actions["checkIn"]?.DeepClone();
        foreach (var action in (string[])["rename", "move", "delete", "rollback"]) actions[action] = null;
        foreach (var (action, key) in Denied) actions[action] = new JsonObject { ["code"] = SetzereiErrors.Forbidden, ["key"] = key };
        return node;
    }

    private string[] Rights(string folder) => ReadOnly.Contains(folder) ? ["see", "read"] : ["see", "read", "write", "print"];

    private object Folder(string path) => new { id = "d-" + path, parentId = FolderOf(path) is { Length: > 0 } p ? "d-" + p : null, name = path[(path.LastIndexOf('/') + 1)..], path, rights = Rights(path), passage = false, fileCount = 0, version = 1 };

    private static object Approval(FakeFile file, string step) => new
    {
        revisionId = file.Latest.Id, revision = file.Latest.Number, since = file.Latest.At,
        step = new { id = step, name = step == "entwurf" ? "Entwurf" : "Prüfung", status = step == "entwurf" ? "draft" : "requested" },
        transitions = step == "entwurf"
            ? new object[] { new { to = "pruefung", name = "Zur Prüfung geben", commentRequired = true, signature = false } }
            : [new { to = "frei", name = "Freigeben", commentRequired = false, signature = true }, new { to = "entwurf", name = "Zurückweisen", commentRequired = true, signature = false, refusal = new { code = SetzereiErrors.Forbidden, key = "approval.vierAugen" } }],
    };

    private static byte[]? Preview(FakeFile file)
    {
        try
        {
            var document = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(file.Latest.Content));
            using var stream = new MemoryStream();
            new Plakette.Core.Export.PngExporter().Export(document, stream, new Plakette.Core.Extensibility.ExportOptions { Data = Values(document) }, CancellationToken.None);
            return stream.ToArray();
        }
        catch (LabelFileException) { return null; }
    }

    /// <summary>Werte wie auf dem ersten Etikett, damit die Vorschau Texte und Codes zeigt.</summary>
    private static ResolvedLabel Values(LabelDocument document) =>
        new LabelDataEngine(document, new Dictionary<string, string>(), new Dictionary<string, long>(), new SystemClock()).Resolve(0);

    private static string Join(string folder, string name) => folder.Length == 0 ? name : name.Length == 0 ? folder : folder + "/" + name;

    private static string FolderOf(string path) => path.LastIndexOf('/') is > 0 and var at ? path[..at] : "";

    private static IEnumerable<string> Parents(string folder)
    {
        for (; folder.Length > 0; folder = FolderOf(folder)) yield return folder;
    }
}
