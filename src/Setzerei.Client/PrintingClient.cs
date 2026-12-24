// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;

namespace Setzerei.Client;

/// <summary>Drucken über die Warteschlangen des Servers.</summary>
public sealed class PrintingClient
{
    /// <summary>So lange wartet der Server höchstens auf ein Ergebnis.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);

    private const int Attempts = 3;

    private readonly SetzereiClient _client;

    internal PrintingClient(SetzereiClient client) => _client = client;

    /// <summary>Drucker und Verbünde, auf denen die Person drucken darf.</summary>
    /// <param name="widthMm">Breite des Etiketts; dann sagt <see cref="PrinterItem.Fits"/>, ob es auf das eingelegte Material passt.</param>
    /// <param name="heightMm">Höhe; ohne Angabe variable Länge.</param>
    /// <param name="ct">Abbruch.</param>
    public async Task<IReadOnlyList<PrinterItem>> PrintersAsync(double? widthMm = null, double? heightMm = null, CancellationToken ct = default) =>
        (await _client.GetAsync<ItemList<PrinterItem>>(SetzereiClient.Query("print/printers", ("width", widthMm), ("height", heightMm)), ct).ConfigureAwait(false)).Items;

    /// <summary>Eingabefelder einer Vorlage.</summary>
    /// <param name="template">Pfad oder Kennung.</param>
    /// <param name="revision">Fassung; ohne Angabe die druckbare.</param>
    /// <param name="ct">Abbruch.</param>
    public Task<PrintForm> FormAsync(string template, string? revision = null, CancellationToken ct = default) => _client.GetAsync<PrintForm>(SetzereiClient.Query("print/form", ("template", template), ("revision", revision)), ct);

    /// <summary>Prüft Werte, Drucker und Rechte, ohne zu drucken und ohne Nummern zu verbrauchen.</summary>
    public Task<PrintCheck> CheckAsync(PrintOrder order, CancellationToken ct = default) => _client.SendAsync<PrintCheck>(HttpMethod.Post, "print/check", Checked(order), ct);

    /// <summary>
    /// Druckt. Bricht die Verbindung ab oder antwortet ein Proxy, dass der Server nicht rechtzeitig fertig wurde (502, 503, 504), fragt der Aufruf
    /// mit demselben Schlüssel noch zweimal nach; der Server druckt dadurch nichts doppelt.
    /// </summary>
    /// <exception cref="PrintUnansweredException">Es ist offen, ob der Auftrag angenommen ist. Nur mit demselben Schlüssel wiederholen.</exception>
    /// <exception cref="SetzereiException">Der Server hat abgelehnt; <see cref="SetzereiException.PrintKey"/> nennt den Schlüssel.</exception>
    /// <param name="order">Was gedruckt wird.</param>
    /// <param name="key">Eigene Kennung dieses Auftrags, z. B. die Belegnummer. Derselbe Schlüssel druckt 24 Stunden lang nur einmal; ohne Angabe ein zufälliger.</param>
    /// <param name="wait">So lange auf das Ergebnis warten, höchstens <see cref="LongestWait"/>.</param>
    /// <param name="ct">Bricht das Warten ab, nicht den Auftrag.</param>
    public async Task<PrintJob> PrintAsync(PrintOrder order, string? key = null, TimeSpan? wait = null, CancellationToken ct = default)
    {
        Checked(order);
        key ??= Guid.NewGuid().ToString("N");
        IReadOnlyList<(string, string)> headers = [("Idempotency-Key", key)];
        var open = false; // ein früherer Versuch blieb ohne Antwort des Servers
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _client.SendAsync<PrintJob>(HttpMethod.Post, SetzereiClient.Query("print/jobs", ("wait", Seconds(wait))), order, ct, headers: headers, longer: wait).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                if (attempt == Attempts) throw new PrintUnansweredException(key, ex, ex.StatusCode);
                if (ex.InnerException is TimeoutException) wait = null;
                open = true;
            }
            catch (SetzereiException ex)
            {
                ex.PrintKey = key;
                var again = ex.Status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                if (!again || attempt == Attempts)
                {
                    // Was die Setzerei selbst ablehnt, ist nicht angenommen. Kam sie aber nicht dazu, den Schlüssel anzusehen, ist ein früherer Versuch weiter offen.
                    var unseen = ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;
                    if ((again && ex.Code.Length == 0) || (open && unseen)) throw new PrintUnansweredException(key, ex, ex.Status);
                    throw;
                }
                open |= ex.Code.Length == 0;
                if (ex.Status == HttpStatusCode.GatewayTimeout) wait = null; // noch einmal so lange zu warten endete genauso; der Stand des Auftrags kommt sofort
            }
            await Task.Delay(TimeSpan.FromSeconds(attempt), _client.Time, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Zustand eines Auftrags; mit <paramref name="wait"/> erst, wenn er entschieden ist oder die Zeit um ist.</summary>
    public async Task<PrintJob> JobAsync(string id, TimeSpan? wait = null, CancellationToken ct = default) =>
        (await _client.SendAsync<JobAnswer>(HttpMethod.Get, SetzereiClient.Query($"print/jobs/{SetzereiClient.Part(id)}", ("wait", Seconds(wait))), null, ct, longer: wait).ConfigureAwait(false)).Item.Job;

    /// <summary>Bricht einen Auftrag ab, solange er nicht gesendet wird.</summary>
    public Task<PrintJob> CancelAsync(string id, CancellationToken ct = default) => _client.SendAsync<PrintJob>(HttpMethod.Post, $"print/jobs/{SetzereiClient.Part(id)}/control", new { action = "cancel" }, ct);

    /// <summary>Bild eines Etiketts mit Werten als PNG, so wie der Server es drucken würde.</summary>
    /// <param name="template">Pfad oder Kennung.</param>
    /// <param name="values">Werte nach Variable.</param>
    /// <param name="printerId">Für diesen Drucker gezeichnet.</param>
    /// <param name="index">Welches Etikett der Menge, ab 0.</param>
    /// <param name="maxSize">Längste Seite in Pixeln.</param>
    /// <param name="ct">Abbruch.</param>
    public Task<byte[]> PreviewAsync(string template, IReadOnlyDictionary<string, string>? values = null, string? printerId = null, int index = 0, int? maxSize = null, CancellationToken ct = default) =>
        _client.BytesAsync(HttpMethod.Post, "print/preview", new { template, values, printerId, index, maxSize }, ct);

    /// <summary>Etiketten als PDF statt auf Papier, je Etikett eine Seite.</summary>
    public Task<byte[]> PdfAsync(PrintOrder order, CancellationToken ct = default) => _client.BytesAsync(HttpMethod.Post, "print/pdf", Checked(order), ct);

    private static PrintOrder Checked(PrintOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order;
    }

    private static string? Seconds(TimeSpan? wait) => wait is { } time ? Math.Clamp((int)Math.Ceiling(time.TotalSeconds), 0, (int)LongestWait.TotalSeconds).ToString(CultureInfo.InvariantCulture) : null;

    private sealed record JobAnswer(JobItem Item);

    private sealed record JobItem(PrintJob Job);
}

/// <summary>Zustand eines Druckers.</summary>
public enum PrinterHealth
{
    /// <summary>Unbekannt.</summary>
    Unknown,

    /// <summary>Bereit.</summary>
    Ready,

    /// <summary>Druckt, braucht aber Aufmerksamkeit.</summary>
    Warning,

    /// <summary>Kann nicht drucken.</summary>
    Error,

    /// <summary>Nicht erreichbar.</summary>
    Offline,
}

/// <summary>Zustand mit Gründen.</summary>
/// <param name="Health">Zustand.</param>
/// <param name="Reasons">Gründe, z. B. <c>paperOut</c>.</param>
/// <param name="CheckedAt">Zuletzt geprüft.</param>
public sealed record PrinterStatus(PrinterHealth Health, IReadOnlyList<string> Reasons, DateTimeOffset? CheckedAt);

/// <summary>Drucker oder Verbund.</summary>
public sealed record PrinterItem
{
    /// <summary>Kennung.</summary>
    public required string Id { get; init; }

    /// <summary>Name.</summary>
    public required string Name { get; init; }

    /// <summary>Verbindung, z. B. <c>network</c> oder <c>group</c> für einen Verbund.</summary>
    public required string Connection { get; init; }

    /// <summary>Druckersprache.</summary>
    public string? Language { get; init; }

    /// <summary>Auflösung.</summary>
    public int Dpi { get; init; }

    /// <summary>Warteschlange angehalten.</summary>
    public bool Held { get; init; }

    /// <summary>Zustand; <c>null</c>, wenn nicht geprüft wird.</summary>
    public PrinterStatus? Status { get; init; }

    /// <summary>Aufträge, die davor warten.</summary>
    public int Waiting { get; init; }

    /// <summary>Passt das gefragte Etikett auf das eingelegte Material? <c>null</c> = unbekannt.</summary>
    public bool? Fits { get; init; }
}

/// <summary>Eingabefelder einer Vorlage.</summary>
public sealed record PrintForm
{
    /// <summary>Vorlage.</summary>
    public required NamedRef Template { get; init; }

    /// <summary>Pfad.</summary>
    public required string Path { get; init; }

    /// <summary>Fassung, die gedruckt würde.</summary>
    public required string Revision { get; init; }

    /// <summary>Breite in Millimetern.</summary>
    public double WidthMm { get; init; }

    /// <summary>Höhe in Millimetern.</summary>
    public double HeightMm { get; init; }

    /// <summary>Felder.</summary>
    public IReadOnlyList<PrintField> Fields { get; init; } = [];

    /// <summary>In der Vorlage hinterlegter Drucker, wenn es ihn für die Person gibt.</summary>
    public string? PrinterId { get; init; }
}

/// <summary>Eingabefeld.</summary>
public sealed record PrintField
{
    /// <summary>Name der Variable.</summary>
    public required string Name { get; init; }

    /// <summary>Beschriftung.</summary>
    public required string Label { get; init; }

    /// <summary>Art, z. B. <c>text</c>, <c>number</c>, <c>date</c>, <c>choice</c>.</summary>
    public required string Type { get; init; }

    /// <summary>Pflicht.</summary>
    public bool Required { get; init; }

    /// <summary>Vorgabe.</summary>
    public string Default { get; init; } = "";

    /// <summary>Kleinste Länge.</summary>
    public int? MinLength { get; init; }

    /// <summary>Größte Länge.</summary>
    public int? MaxLength { get; init; }

    /// <summary>Mehrzeilig.</summary>
    public bool Multiline { get; init; }

    /// <summary>Auswahl.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>Nur Werte aus der Auswahl.</summary>
    public bool ChoicesOnly { get; init; }
}

/// <summary>Druckwunsch.</summary>
public sealed record PrintOrder
{
    /// <summary>Pfad oder Kennung der Vorlage.</summary>
    public required string Template { get; init; }

    /// <summary>Fassung; ohne Angabe die freigegebene.</summary>
    public string? Revision { get; init; }

    /// <summary>
    /// Kennung der Fassung, die die Person vor sich hat: Eine andere druckt der Server nicht (<see cref="SetzereiErrors.RevisionChanged"/>).
    /// Nur setzen, wenn er es kann (<see cref="ServerCompatibility.Has"/> mit <c>expectedRevision</c>); ältere weisen die Angabe zurück.
    /// </summary>
    public string? ExpectedRevisionId { get; init; }

    /// <summary>Name oder Kennung des Druckers; ohne Angabe der in der Vorlage hinterlegte.</summary>
    public string? Printer { get; init; }

    /// <summary>Zahl verschiedener Etiketten; Zähler laufen weiter.</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>Kopien je Etikett.</summary>
    public int Copies { get; init; } = 1;

    /// <summary>Werte nach Variable.</summary>
    public IReadOnlyDictionary<string, string>? Values { get; init; }

    /// <summary>Startwerte von Zählern, die danach fragen.</summary>
    public IReadOnlyDictionary<string, long>? CounterStarts { get; init; }

    /// <summary>Mehrere Datensätze als ein Auftrag.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>>? Records { get; init; }

    /// <summary>Name in der Warteschlange.</summary>
    public string? JobName { get; init; }

    /// <summary>Arbeitsplatz, für Etikett und Verlauf.</summary>
    public string? Computer { get; init; }

    /// <summary>Eigene Angaben für den Verlauf.</summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}

/// <summary>Ergebnis der Prüfung.</summary>
/// <param name="Quantity">Zahl verschiedener Etiketten.</param>
/// <param name="Labels">Zahl gedruckter Etiketten.</param>
/// <param name="Values">Werte, wie sie gedruckt würden.</param>
/// <param name="Warnings">Hinweise.</param>
/// <param name="Fits">Passt auf das eingelegte Material; <c>null</c> = unbekannt.</param>
public sealed record PrintCheck(int Quantity, int Labels, IReadOnlyDictionary<string, string> Values, IReadOnlyList<string> Warnings, bool? Fits);

/// <summary>Zustand eines Druckauftrags.</summary>
public enum PrintJobState
{
    /// <summary>Diesem Paket unbekannt.</summary>
    Unknown,

    /// <summary>Eingereiht.</summary>
    Queued,

    /// <summary>Angehalten.</summary>
    Held,

    /// <summary>Drucker nicht bereit; der Server versucht es weiter.</summary>
    Waiting,

    /// <summary>Wird übertragen.</summary>
    Sending,

    /// <summary>Der Drucker hat alles angenommen.</summary>
    Sent,

    /// <summary>Druck bestätigt.</summary>
    Printed,

    /// <summary>Abgebrochen, nachdem die Übertragung begonnen hatte: Jemand muss am Drucker nachsehen. Nie selbst wiederholen.</summary>
    Unclear,

    /// <summary>Gescheitert, nichts gedruckt.</summary>
    Failed,

    /// <summary>Abgebrochen, nichts gedruckt.</summary>
    Canceled,
}

/// <summary>Druckauftrag.</summary>
public sealed record PrintJob
{
    /// <summary>Kennung.</summary>
    public required string Id { get; init; }

    /// <summary>Zustand.</summary>
    public PrintJobState State { get; init; }

    /// <summary>Name.</summary>
    public string? Name { get; init; }

    /// <summary>Drucker.</summary>
    public required NamedRef Printer { get; init; }

    /// <summary>Vorlage.</summary>
    public NamedRef? Template { get; init; }

    /// <summary>Gedruckte Fassung.</summary>
    public string? Revision { get; init; }

    /// <summary>Zahl der Etiketten.</summary>
    public int Labels { get; init; }

    /// <summary>Angelegt.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Letzter Wechsel.</summary>
    public DateTimeOffset ChangedAt { get; init; }

    /// <summary>Warum er wartet, scheiterte oder unklar ist.</summary>
    public ErrorInfo? Error { get; init; }

    /// <summary>Es gab ihn unter demselben Schlüssel schon; er wurde nicht noch einmal gedruckt.</summary>
    public bool Repeated { get; init; }

    /// <summary>Es kommt nichts mehr: gedruckt, übergeben, unklar, gescheitert oder abgebrochen.</summary>
    public bool Finished => State is PrintJobState.Sent or PrintJobState.Printed or PrintJobState.Unclear or PrintJobState.Failed or PrintJobState.Canceled;
}
