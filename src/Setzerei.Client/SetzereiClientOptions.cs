// SPDX-License-Identifier: MIT
using System.Globalization;

namespace Setzerei.Client;

/// <summary>Angaben eines Programms zu sich und zur Verbindung.</summary>
public sealed record SetzereiClientOptions
{
    /// <summary>Name des Programms, z. B. <c>Plakette</c>. Die Person sieht ihn, wenn sie das Gerät bestätigt.</summary>
    public required string Program { get; init; }

    /// <summary>Version des Programms, z. B. <c>1.6.0</c>. Die Verwaltung des Servers kann eine älteste erlaubte Version verlangen.</summary>
    public string? Version { get; init; }

    /// <summary>Name des Rechners; daran erkennt die Person ihre Geräte wieder.</summary>
    public string Device { get; init; } = Environment.MachineName;

    /// <summary>Sprache der Meldungen des Servers: <c>de</c>, <c>en</c>, <c>es</c>, <c>fr</c> oder <c>zh-Hans</c>. Was der Server nicht kennt, kommt auf Englisch.</summary>
    public string Language { get; init; } = CultureInfo.CurrentUICulture.Name;

    /// <summary>
    /// Wo die Anmeldung zwischen zwei Starts liegt, am besten im Tresor des Betriebssystems. Ohne Angabe gilt sie nur, solange das Programm läuft.
    /// </summary>
    public ISetzereiTokenStore? Tokens { get; init; }

    /// <summary>Schlüssel eines API-Zugangs statt der Anmeldung einer Person, für Dienste ohne Bedienung.</summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// Auch unverschlüsselt mit anderen Rechnern sprechen. Anmeldung und Vorlagen sind dann im Netz mitzulesen; nur für Prüfaufbauten.
    /// </summary>
    public bool AllowInsecure { get; init; }

    /// <summary>Längste Dauer einer Anfrage. Wartezeiten des Servers beim Drucken kommen hinzu.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Eigene Verbindung, z. B. mit Proxy oder in Tests. Sie darf Weiterleitungen nicht selbst folgen: Der Schlüssel käme sonst zu einem fremden
    /// Server. Der Aufrufer gibt sie frei.
    /// </summary>
    public HttpMessageHandler? Handler { get; init; }

    /// <summary>Uhr, für Tests.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>Anmeldung eines Geräts. Beide Schlüssel sind geheim.</summary>
/// <param name="AccessToken">Schlüssel der Anfragen, gilt etwa eine Stunde.</param>
/// <param name="ExpiresAt">Ende des Schlüssels.</param>
/// <param name="RefreshToken">Holt den nächsten Schlüssel; gilt einmal.</param>
/// <param name="User">Angemeldete Person.</param>
public sealed record SetzereiTokens(string AccessToken, DateTimeOffset ExpiresAt, string RefreshToken, PrincipalRef? User)
{
    /// <summary>Nennt die Schlüssel nicht, damit sie in keinem Protokoll landen.</summary>
    public override string ToString() => $"{nameof(SetzereiTokens)} ({User?.Name}, {ExpiresAt:u})";
}

/// <summary>
/// Merkt sich die Anmeldung. Arbeiten mehrere Prozesse mit derselben Ablage, muss sie bei jedem Aufruf den neuesten Stand liefern.
/// </summary>
public interface ISetzereiTokenStore
{
    /// <summary>Gemerkte Anmeldung oder <c>null</c>.</summary>
    Task<SetzereiTokens?> LoadAsync(CancellationToken ct);

    /// <summary>Merkt sich die Anmeldung. Kommt erst zurück, wenn sie sicher liegt: Der alte Schlüssel ist dann schon verbraucht.</summary>
    Task SaveAsync(SetzereiTokens tokens, CancellationToken ct);

    /// <summary>Vergisst die Anmeldung.</summary>
    Task ClearAsync(CancellationToken ct);
}

/// <summary>Anmeldung nur im Speicher.</summary>
internal sealed class MemoryTokenStore : ISetzereiTokenStore
{
    private SetzereiTokens? _tokens;

    public Task<SetzereiTokens?> LoadAsync(CancellationToken ct) => Task.FromResult(_tokens);

    public Task SaveAsync(SetzereiTokens tokens, CancellationToken ct)
    {
        _tokens = tokens;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct)
    {
        _tokens = null;
        return Task.CompletedTask;
    }
}
