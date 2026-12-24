// SPDX-License-Identifier: MIT
using System.Reflection;

namespace Plakette;

/// <summary>Angaben über das Programm: Herausgeber, Adressen, Version.</summary>
public static class AppInfo
{
    /// <summary>Das öffentliche Repository.</summary>
    public const string RepositoryUrl = "https://github.com/ict-baden/plakette";
    /// <summary>Herausgeber wie im Impressum; dieselbe Firmierung steht in Directory.Build.props (Company, Copyright).</summary>
    public const string Publisher = "ICT Baden GmbH";
    /// <summary>Die Webseite des Herausgebers.</summary>
    public const string WebsiteUrl = "https://ict-baden.de/";
    /// <summary>Anzeige der Webseite (ohne Schema).</summary>
    public const string WebsiteDisplay = "ict-baden.de";
    /// <summary>Anzeige des Repositorys (ohne Schema).</summary>
    public const string RepositoryDisplay = "github.com/ict-baden/plakette";
    /// <summary>1.5: Beschreibung des offenen Dateiformats (.plakette) mit Verweis auf das JSON-Schema.</summary>
    public const string FileFormatUrl = RepositoryUrl + "/blob/main/docs/file-format.md";
    /// <summary>Anzeige der Beschreibung des Dateiformats (ohne Schema).</summary>
    public const string FileFormatDisplay = RepositoryDisplay + "/blob/main/docs/file-format.md";

    /// <summary>„© 2026 …“ aus den Assembly-Angaben (Directory.Build.props).</summary>
    public static string Copyright { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

    private static readonly string Informational =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "1.7.0";

    /// <summary>Version ohne Build-Anhang, z. B. „0.1.0“.</summary>
    public static string Version { get; } = Informational.Split('+')[0];

    /// <summary>Commit-Kürzel des Builds (vom SDK als „+&lt;sha&gt;“ an die Version gehängt), leer ohne Git.</summary>
    public static string Build { get; } = BuildOf(Informational);

    internal static string BuildOf(string informationalVersion)
    {
        int plus = informationalVersion.IndexOf('+');
        if (plus < 0) return "";
        var sha = informationalVersion[(plus + 1)..];
        return sha.Length > 7 ? sha[..7] : sha;
    }
}
