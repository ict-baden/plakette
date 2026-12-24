// SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;
using Plakette.Core.Settings;

namespace Plakette.Services.Server;

/// <summary>
/// Verweis der Setzerei auf eine Vorlage: <c>plakette:open?server=&lt;Adresse&gt;&amp;file=&lt;Kennung&gt;</c>, beide Werte prozentkodiert.
/// Jede Webseite und jede Mail kann so einen Verweis enthalten: Er ist fremde Eingabe. Gelesen werden nur diese beiden Werte, und
/// alles, was davon abweicht, macht den ganzen Verweis unbrauchbar. Er öffnet nur; er meldet nicht an, trägt keinen Server ein,
/// ändert und druckt nichts (<see cref="UI.MainWindow.OpenLink"/>).
/// </summary>
internal sealed partial record ServerLink
{
    /// <summary>Das Schema, das die Installationsprogramme für Plakette anmelden.</summary>
    internal const string Scheme = "plakette:";

    /// <summary>Angabe, mit der das System den Verweis übergibt: <c>plakette --link &lt;Verweis&gt;</c>.</summary>
    internal const string Option = "--link";

    /// <summary>Längere Verweise gibt es nicht.</summary>
    internal const int MaxLength = 2048;

    private const string Prefix = Scheme + "open?";

    private ServerLink(string server, string fileId) => (Server, FileId) = (server, fileId);

    /// <summary>Adresse des Servers mit Schrägstrich am Ende: https, http nur zu diesem Rechner; Umlaute im Rechnernamen als Punycode, damit nachgemachte Namen auffallen.</summary>
    public string Server { get; }

    /// <summary>Kennung der Datei.</summary>
    public string FileId { get; }

    [GeneratedRegex(@"\A(?:[A-Za-z0-9\-._~:/&=\[\]]|%[0-9A-Fa-f]{2})+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Allowed();

    [GeneratedRegex(@"\A[A-Za-z0-9_\-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Id();

    /// <summary>
    /// Ist das ein Aufruf mit einem Verweis? Nur das erste Argument zählt: Die angemeldeten Aufrufe beginnen mit <see cref="Option"/>
    /// oder dem Verweis, und was danach käme, stammt schon nicht mehr vom System.
    /// </summary>
    internal static bool IsCall(string[] args) =>
        args.Length > 0 && args[0].Trim() is var first && (first == Option || first.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase));

    /// <summary>Liest den Verweis; null, wenn irgendetwas daran nicht stimmt.</summary>
    public static ServerLink? Parse(string? text)
    {
        if (text is null || text.Length > MaxLength || !text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var query = text[Prefix.Length..];
        if (!Allowed().IsMatch(query)) return null;
        string? server = null, file = null;
        foreach (var part in query.Split('&'))
        {
            var pair = part.Split('=');
            if (pair.Length != 2) return null;
            var value = Uri.UnescapeDataString(pair[1]);
            switch (pair[0])
            {
                case "server" when server is null: server = value; break;
                case "file" when file is null: file = value; break;
                default: return null; // unbekannt oder doppelt
            }
        }
        return server is not null && file is not null && Id().IsMatch(file) && Normalize(server) is { } address ? new ServerLink(address, file) : null;
    }

    /// <summary>Gehört der Verweis zu diesem Server?</summary>
    public bool IsFor(Uri? address) => address is not null && Normalize(address.AbsoluteUri) == Server;

    private static string? Normalize(string address)
    {
        // Ein Rückstrich gälte als Schrägstrich, ein zweites Mal Kodiertes sähe anders aus, als es ist
        if (address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '\\' or '%' or '?' or '#' or '@' or '"' or '\'' or '<' or '>')) return null;
        if (SettingsStore.NormalizeServerUrl(address) is not { Length: > 0 } url) return null;
        var uri = new Uri(url);
        return uri.HostNameType == UriHostNameType.Dns ? new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri : uri.AbsoluteUri;
    }

    /// <summary>Der Verweis in seiner einen Schreibweise.</summary>
    public override string ToString() => $"{Prefix}server={Uri.EscapeDataString(Server)}&file={FileId}";
}
