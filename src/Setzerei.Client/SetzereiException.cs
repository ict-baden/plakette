// SPDX-License-Identifier: MIT
using System.Net;
using System.Text.Json;

namespace Setzerei.Client;

/// <summary>Grund an einem Feld.</summary>
/// <param name="Key">Schlüssel des Texts, z. B. <c>common.required</c>.</param>
/// <param name="Args">Werte dazu.</param>
/// <param name="Message">Text in der Sprache der Anfrage; <c>null</c> bei älteren Servern.</param>
public sealed record SetzereiFieldError(string Key, IReadOnlyDictionary<string, JsonElement>? Args, string? Message);

/// <summary>
/// Der Server hat eine Anfrage abgelehnt. <see cref="Exception.Message"/> ist der Satz für die Person in der gewünschten Sprache; entscheiden
/// sollte ein Programm nach <see cref="Code"/>. Ist der Server gar nicht zu erreichen, kommt eine <see cref="HttpRequestException"/>.
/// </summary>
public class SetzereiException : Exception
{
    /// <summary>Fehler mit Code, Schlüssel und Satz.</summary>
    public SetzereiException(HttpStatusCode status, string code, string key, string message, Exception? inner = null) : base(message, inner) => (Status, Code, Key) = (status, code, key);

    /// <summary>HTTP-Status.</summary>
    public HttpStatusCode Status { get; }

    /// <summary>Fester Code, z. B. <c>SET-2001</c>; siehe <see cref="SetzereiErrors"/>. Leer, wenn die Antwort nicht von der Setzerei kam.</summary>
    public string Code { get; }

    /// <summary>Schlüssel des Texts, z. B. <c>library.checkedOut</c>.</summary>
    public string Key { get; }

    /// <summary>Werte zum Schlüssel, z. B. wer eine Datei ausgecheckt hat.</summary>
    public IReadOnlyDictionary<string, JsonElement> Args { get; init; } = new Dictionary<string, JsonElement>();

    /// <summary>Gründe je Feld, wenn Angaben ungültig waren.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<SetzereiFieldError>> Fields { get; init; } = new Dictionary<string, IReadOnlyList<SetzereiFieldError>>();

    /// <summary>
    /// Schlüssel des Druckauftrags (<c>Idempotency-Key</c>), wenn der Fehler beim Drucken kam. Wer es noch einmal versucht, nimmt denselben:
    /// Dann druckt der Server nichts doppelt.
    /// </summary>
    public string? PrintKey { get; internal set; }

    /// <summary>Kennung der Anfrage im Protokoll des Servers.</summary>
    public string? RequestId { get; init; }

    /// <summary>So lange soll das Programm warten, bevor es wieder fragt.</summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>Niemand ist angemeldet, oder die Anmeldung ist zu Ende. Das Programm bietet an, sich neu anzumelden.</summary>
public sealed class SignInRequiredException : SetzereiException
{
    /// <summary>Anmeldung fehlt.</summary>
    public SignInRequiredException(string message, string code = SetzereiErrors.ProgramSignInRequired, Exception? inner = null) : base(HttpStatusCode.Unauthorized, code, "security.programSignInRequired", message, inner)
    {
    }
}

/// <summary>Programm und Server passen nicht zueinander.</summary>
public sealed class IncompatibleServerException : SetzereiException
{
    /// <summary>Unverträglichkeit mit Auskunft des Servers.</summary>
    public IncompatibleServerException(ServerCompatibility compatibility)
        : base(HttpStatusCode.UpgradeRequired, "", "", compatibility.Fit == ClientFit.ServerTooOld ? "The server is too old for this program." : "This program is too old for the server.") => Compatibility = compatibility;

    /// <summary>Auskunft des Servers, mit der verlangten Version und dem Hinweis der Verwaltung.</summary>
    public ServerCompatibility Compatibility { get; }
}

/// <summary>Codes, nach denen ein Programm oft entscheidet; der Server kennt weitere.</summary>
public static class SetzereiErrors
{
    /// <summary>Angaben ungültig; siehe <see cref="SetzereiException.Fields"/>.</summary>
    public const string Invalid = "SET-1003";

    /// <summary>Gibt es nicht, oder die Person darf es nicht sehen.</summary>
    public const string NotFound = "SET-1004";

    /// <summary>Recht fehlt.</summary>
    public const string Forbidden = "SET-1011";

    /// <summary>Jemand anderes hat inzwischen geändert; neu laden.</summary>
    public const string VersionConflict = "SET-1005";

    /// <summary>Name vergeben.</summary>
    public const string NameTaken = "SET-1006";

    /// <summary>Zu viele Anfragen; siehe <see cref="SetzereiException.RetryAfter"/>.</summary>
    public const string TooManyRequests = "SET-1008";

    /// <summary>Anmeldung des Programms ist zu Ende.</summary>
    public const string ProgramSignInRequired = "SET-1044";

    /// <summary>Die Person hat das Gerät abgelehnt.</summary>
    public const string ProgramDenied = "SET-1042";

    /// <summary>Der Code ist abgelaufen.</summary>
    public const string ProgramExpired = "SET-1043";

    /// <summary>
    /// Der Server nennt für die Anmeldung keine brauchbare Seite. Das stellt das Programm fest, nicht der Server; meist stimmt dort die Adresse
    /// in den Einstellungen nicht.
    /// </summary>
    public const string SignInAddress = "client.signInAddress";

    /// <summary>Jemand anderes hat die Datei ausgecheckt; <c>Args</c> nennt wer.</summary>
    public const string CheckedOut = "SET-2001";

    /// <summary>Die Datei ist nicht ausgecheckt.</summary>
    public const string NotCheckedOut = "SET-2002";

    /// <summary>Der Stand ist zu alt für die Liste der Änderungen; alles neu lesen.</summary>
    public const string ChangesGone = "SET-2024";

    /// <summary>Gedruckt würde eine andere Fassung als die verlangte (<see cref="PrintOrder.ExpectedRevisionId"/>); nichts ist angenommen.</summary>
    public const string RevisionChanged = "SET-3518";
}

/// <summary>
/// Auf einen Druckauftrag kam auch nach mehreren Versuchen keine Antwort des Servers. Womöglich hat er ihn angenommen: Ein zweiter Auftrag mit
/// einem neuen Schlüssel druckte doppelt, einer mit <see cref="PrintKey"/> nicht.
/// </summary>
public sealed class PrintUnansweredException : HttpRequestException
{
    internal PrintUnansweredException(string printKey, Exception inner, HttpStatusCode? status) : base("The server did not answer. The job may have been accepted; repeat it with the same key only.", inner, status) => PrintKey = printKey;

    /// <summary>Schlüssel des Auftrags; bei <see cref="PrintingClient.PrintAsync"/> als <c>key</c> wieder angeben, innerhalb von 24 Stunden.</summary>
    public string PrintKey { get; }
}
