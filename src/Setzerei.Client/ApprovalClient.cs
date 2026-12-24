// SPDX-License-Identifier: MIT
using System.Net;
using System.Text.Json;

namespace Setzerei.Client;

/// <summary>Freigabestand von Vorlagen.</summary>
public sealed class ApprovalClient
{
    private readonly SetzereiClient _client;

    internal ApprovalClient(SetzereiClient client) => _client = client;

    /// <summary>Freigabestand einer Datei: Entwurf, freigegebene Fassung und was die Person jetzt tun kann.</summary>
    public Task<FileApproval> GetAsync(string fileId, CancellationToken ct = default) => _client.GetAsync<FileApproval>($"approval/files/{SetzereiClient.Part(fileId)}", ct);

    /// <summary>
    /// Setzt eine Fassung einen Schritt weiter, z. B. zur Prüfung. Verlangt der Schritt eine Unterschrift (<see cref="Transition.Signature"/>),
    /// geht das nur im Browser: Kennwörter gehören nicht in Programme. Dort führt <see cref="SetzereiClient.PageOf"/> hin.
    /// </summary>
    /// <param name="fileId">Datei.</param>
    /// <param name="revision">Fassung aus <see cref="GetAsync"/>. Steht sie inzwischen in einem anderen Schritt, lehnt der Server ab.</param>
    /// <param name="to">Zielschritt (<see cref="Transition.To"/>).</param>
    /// <param name="comment">Kommentar; Pflicht, wenn <see cref="Transition.CommentRequired"/>.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task MoveAsync(string fileId, RevisionApproval revision, string to, string? comment = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        var answer = await _client.SendAsync<BulkAnswer>(HttpMethod.Post, "approval/changes", new { items = new[] { new { fileId, revisionId = revision.RevisionId, stepId = revision.Step.Id } }, to, comment }, ct).ConfigureAwait(false);
        if (answer.Results.FirstOrDefault(r => !r.Ok) is { Error: { } error })
        {
            throw new SetzereiException(HttpStatusCode.Conflict, error.Code, error.Key, await _client.DescribeAsync(error, ct).ConfigureAwait(false)) { Args = error.Args ?? new Dictionary<string, JsonElement>() };
        }
    }

    private sealed record BulkAnswer(IReadOnlyList<BulkItem> Results);

    private sealed record BulkItem(string Id, bool Ok, ErrorInfo? Error);
}

/// <summary>Freigabe einer Datei.</summary>
/// <param name="FileId">Datei.</param>
/// <param name="Required">Für diesen Ordner gilt ein Ablauf; sonst ist jede Fassung sofort druckbar.</param>
/// <param name="Draft">Neueste, noch nicht freigegebene Fassung.</param>
/// <param name="Released">Freigegebene Fassung.</param>
public sealed record FileApproval(string FileId, bool Required, RevisionApproval? Draft, RevisionApproval? Released);

/// <summary>Stand einer Fassung.</summary>
/// <param name="RevisionId">Kennung.</param>
/// <param name="Revision">Nummer.</param>
/// <param name="Step">Schritt.</param>
/// <param name="Since">Seit wann.</param>
/// <param name="ChangedBy">Von wem.</param>
/// <param name="Comment">Kommentar dazu.</param>
/// <param name="Transitions">Mögliche Schritte von hier.</param>
public sealed record RevisionApproval(string RevisionId, string Revision, ApprovalStep Step, DateTimeOffset Since, PrincipalRef? ChangedBy, string? Comment, IReadOnlyList<Transition> Transitions);

/// <summary>Schritt eines Ablaufs.</summary>
/// <param name="Id">Kennung.</param>
/// <param name="Name">Name.</param>
/// <param name="Status">Bedeutung.</param>
public sealed record ApprovalStep(string Id, string Name, ApprovalStatus Status);

/// <summary>Möglicher Schrittwechsel.</summary>
/// <param name="To">Zielschritt.</param>
/// <param name="Name">Beschriftung, z. B. „Zur Prüfung geben“.</param>
/// <param name="CommentRequired">Kommentar ist Pflicht.</param>
/// <param name="Signature">Verlangt eine Unterschrift im Browser.</param>
/// <param name="Refusal">Warum die Person das jetzt nicht darf; <c>null</c> = sie darf.</param>
public sealed record Transition(string To, string Name, bool CommentRequired, bool Signature, ErrorInfo? Refusal);
