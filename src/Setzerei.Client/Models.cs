// SPDX-License-Identifier: MIT
using System.Text.Json;

namespace Setzerei.Client;

/// <summary>Art eines Handelnden.</summary>
public enum ActorKind
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>Person.</summary>
    User,

    /// <summary>API-Zugang.</summary>
    ApiClient,

    /// <summary>Der Server selbst.</summary>
    System,

    /// <summary>Nicht angemeldet.</summary>
    Anonymous,
}

/// <summary>Person, Programm oder Server als Handelnder.</summary>
/// <param name="Id">Kennung; <c>null</c>, wenn es ihn nicht mehr gibt.</param>
/// <param name="Name">Anzeigename.</param>
/// <param name="Kind">Art.</param>
public sealed record PrincipalRef(string? Id, string Name, ActorKind Kind);

/// <summary>Kennung und Name.</summary>
/// <param name="Id">Kennung.</param>
/// <param name="Name">Name.</param>
public sealed record NamedRef(string Id, string Name);

/// <summary>Fehler als Angabe, z. B. was einem Vorgang im Weg steht. Texte dazu stehen unter <c>/i18n/&lt;modul&gt;.&lt;sprache&gt;.json</c> des Servers.</summary>
/// <param name="Code">Fester Code.</param>
/// <param name="Key">Schlüssel des Texts.</param>
/// <param name="Args">Werte dazu.</param>
public sealed record ErrorInfo(string Code, string Key, IReadOnlyDictionary<string, JsonElement>? Args);

/// <summary>Eine Seite einer Liste.</summary>
/// <typeparam name="T">Einträge.</typeparam>
/// <param name="Items">Einträge.</param>
/// <param name="Total">Zahl aller Treffer, wenn der Server sie kennt.</param>
/// <param name="Next">Weiter mit dieser Marke; <c>null</c> = Ende.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, long? Total, string? Next);

/// <summary>Ob Programm und Server zueinander passen.</summary>
public enum ClientFit
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>Passt.</summary>
    Ok,

    /// <summary>Das Programm muss erneuert werden.</summary>
    ClientTooOld,

    /// <summary>Der Server muss erneuert werden.</summary>
    ServerTooOld,
}

/// <summary>Auskunft über die Verträglichkeit.</summary>
/// <param name="Product">Name des Servers.</param>
/// <param name="ApiVersion">Stand seiner Schnittstelle.</param>
/// <param name="MinimumApiVersion">Ältester Stand, den er noch versteht.</param>
/// <param name="Features">Was er kann; siehe <see cref="Has"/>.</param>
/// <param name="Fit">Ergebnis.</param>
/// <param name="MinimumVersion">Älteste erlaubte Version dieses Programms, wenn die Verwaltung eine verlangt.</param>
/// <param name="Message">Hinweis der Verwaltung, etwa wo es die neue Version gibt.</param>
public sealed record ServerCompatibility(string Product, int ApiVersion, int MinimumApiVersion, IReadOnlyList<string> Features, ClientFit Fit, string? MinimumVersion, string? Message)
{
    /// <summary>Der Server kann das, z. B. <c>watch</c>, <c>reports</c> oder <c>webdav</c>. Fehlt etwas, blendet das Programm es aus.</summary>
    public bool Has(string feature) => Features.Contains(feature, StringComparer.Ordinal);
}

/// <summary>Umgebung eines Servers.</summary>
/// <param name="Kind">Rolle: <c>production</c>, <c>test</c>, <c>development</c> oder <c>other</c>.</param>
/// <param name="Name">Eigener Name.</param>
/// <param name="Color">Kennfarbe als <c>#rrggbb</c>.</param>
public sealed record ServerEnvironment(string Kind, string? Name, string? Color)
{
    /// <summary>Dieser Server dient der Produktion.</summary>
    public bool IsProduction => Kind == "production";
}

/// <summary>Angemeldetes Programm.</summary>
/// <param name="User">Person.</param>
/// <param name="Permissions">Allgemeine Rechte, z. B. <c>print.submit</c>. Rechte an Ordnern stehen im Ordnerbaum.</param>
/// <param name="ServerVersion">Version des Servers.</param>
/// <param name="PlaketteVersion">Version von Plakette, mit der er zeichnet und druckt.</param>
/// <param name="Library">Regeln der Ablage.</param>
/// <param name="ServerName">Name des Servers.</param>
/// <param name="Environment">Umgebung des Servers. Was nicht der Produktion dient, soll das Programm deutlich zeigen.</param>
public sealed record ClientSession(PrincipalRef User, IReadOnlyList<string> Permissions, string ServerVersion, string PlaketteVersion, LibraryRules Library, string ServerName, ServerEnvironment Environment)
{
    /// <summary>Die Person hat dieses allgemeine Recht.</summary>
    public bool May(string permission) => Permissions.Contains(permission, StringComparer.Ordinal);
}

/// <summary>Regeln der Ablage.</summary>
/// <param name="Versioning">Jedes Speichern legt eine Fassung an.</param>
/// <param name="CommentRequired">Eine neue Fassung verlangt einen Kommentar; das Programm fragt danach, bevor es speichert.</param>
/// <param name="MaxFileBytes">Größte Datei.</param>
/// <param name="Extensions">Angenommene Endungen mit Punkt.</param>
/// <param name="FontFolderId">Ordner mit den Schriften des Servers.</param>
public sealed record LibraryRules(bool Versioning, bool CommentRequired, long MaxFileBytes, IReadOnlyList<string> Extensions, string? FontFolderId);

/// <summary>Einträge ohne Seiten.</summary>
internal sealed record ItemList<T>(IReadOnlyList<T> Items);
