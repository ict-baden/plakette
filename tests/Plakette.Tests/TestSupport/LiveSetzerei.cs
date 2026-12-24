// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Plakette.Tests.TestSupport;

/// <summary>
/// Test gegen eine laufende Setzerei. Läuft nur, wenn <c>PLAKETTE_SETZEREI_URL</c> (Adresse) und <c>PLAKETTE_SETZEREI_ACCOUNTS</c>
/// (Datei <c>{"accounts": {"&lt;Konto&gt;": {"password": "…"}}}</c>) gesetzt sind; sonst überspringt er sich.
/// </summary>
public sealed class LiveSetzereiFactAttribute : FactAttribute
{
    public LiveSetzereiFactAttribute()
    {
        if (LiveSetzerei.Url is null) Skip = "Keine Setzerei angegeben (PLAKETTE_SETZEREI_URL und PLAKETTE_SETZEREI_ACCOUNTS).";
    }
}

/// <summary>Wie <see cref="LiveSetzereiFactAttribute"/>, mit mehreren Fällen.</summary>
public sealed class LiveSetzereiTheoryAttribute : TheoryAttribute
{
    public LiveSetzereiTheoryAttribute() => Skip = new LiveSetzereiFactAttribute().Skip;
}

/// <summary>
/// Wie <see cref="LiveSetzereiFactAttribute"/>, dazu <c>PLAKETTE_SETZEREI_CONTROL</c>: ein Programm, das den Testserver anhält
/// (<c>stop [Sekunden]</c>), startet (<c>start</c>) und die Druckdaten der simulierten Drucker ausgibt, in denen ein Kennwort steht
/// (<c>labels &lt;Kennwort&gt;</c>). Nur für einen Server, den sonst niemand benutzt.
/// </summary>
public sealed class LiveSetzereiControlFactAttribute : FactAttribute
{
    public LiveSetzereiControlFactAttribute() => Skip = new LiveSetzereiFactAttribute().Skip ?? (LiveSetzerei.Control is null ? "Keine Steuerung des Testservers angegeben (PLAKETTE_SETZEREI_CONTROL)." : null);
}

/// <summary>
/// Person im Browser einer laufenden Setzerei: bestätigt den Code von Plakette und räumt den Testordner weg. Jeder Test arbeitet
/// in einem eigenen Ordner (<see cref="NewFolderName"/>), weil mehrere Läufe denselben Server benutzen.
/// </summary>
internal sealed class LiveSetzerei : IDisposable
{
    /// <summary>
    /// Alle Testklassen gegen die laufende Setzerei gehören in diese Sammlung, damit sie nacheinander laufen: Der Server kennt je Konto,
    /// Programm und Rechner einen Zugang; eine zweite Anmeldung beendet die erste.
    /// </summary>
    public const string Collection = "Laufende Setzerei";

    private readonly HttpClient _http;
    private readonly string _password;

    private LiveSetzerei(HttpClient http, string password) => (_http, _password) = (http, password);

    /// <summary>Adresse mit Schrägstrich am Ende; null = nicht angegeben.</summary>
    public static string? Url =>
        Environment.GetEnvironmentVariable("PLAKETTE_SETZEREI_URL") is { Length: > 0 } url && File.Exists(Environment.GetEnvironmentVariable("PLAKETTE_SETZEREI_ACCOUNTS")) ? url.TrimEnd('/') + "/" : null;

    /// <summary>Programm, das den Testserver anhält und startet und die Druckdaten ausgibt; null = nicht angegeben.</summary>
    public static string? Control => Environment.GetEnvironmentVariable("PLAKETTE_SETZEREI_CONTROL") is { Length: > 0 } file && File.Exists(file) ? file : null;

    /// <summary>Hält den Testserver an; 0 = sofort, wie bei einem Absturz.</summary>
    public static Task StopAsync(int seconds = 10) => ControlAsync("stop", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Startet den Testserver und wartet, bis er antwortet.</summary>
    public static async Task StartAsync()
    {
        await ControlAsync("start");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        for (int i = 0; i < 240; i++)
        {
            try
            {
                using var answer = await http.GetAsync(Url + "api/v1/info");
                if (answer.IsSuccessStatusCode) return;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
            await Task.Delay(500);
        }
        Assert.Fail("Der Testserver antwortet nach dem Start nicht.");
    }

    /// <summary>Etiketten mit <paramref name="word"/>, die beim simulierten Drucker angekommen sind: Summe der <c>^PQ</c> aller Formate.</summary>
    public static async Task<int> LabelsAsync(string word)
    {
        var data = await ControlAsync("labels", word);
        return Regex.Matches(data, @"\^XA.*?\^XZ", RegexOptions.Singleline).Where(m => m.Value.Contains(word, StringComparison.Ordinal))
            .Sum(m => Regex.Match(m.Value, @"\^PQ(\d+)") is { Success: true } quantity ? int.Parse(quantity.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1);
    }

    private static async Task<string> ControlAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(Control!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
        Assert.True(process.ExitCode == 0, $"Steuerung des Testservers ({arguments[0]}): {process.ExitCode} {await error}");
        return await output;
    }

    public static string NewFolderName(string prefix = "Test-Plakette-") => prefix + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Meldet <paramref name="account"/> wie im Browser an.</summary>
    public static async Task<LiveSetzerei> SignInAsync(string account)
    {
        var accounts = JsonNode.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("PLAKETTE_SETZEREI_ACCOUNTS")!))!;
        var password = accounts["accounts"]![account]!["password"]!.GetValue<string>();
        var http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(Url + "api/v1/") };
        http.DefaultRequestHeaders.Add("X-Setzerei", "1");
        for (int i = 0; ; i++)
        {
            using var answer = await http.PostAsJsonAsync("session", new { userName = account, password });
            if (answer.StatusCode == HttpStatusCode.TooManyRequests && i < 6)
            {
                await Task.Delay(TimeSpan.FromSeconds(15));
                continue;
            }
            Assert.True(answer.IsSuccessStatusCode, $"Anmeldung von {account}: {(int)answer.StatusCode}");
            return new LiveSetzerei(http, password);
        }
    }

    /// <summary>Bestätigt den Code, den Plakette zeigt.</summary>
    public async Task ApproveAsync(string code)
    {
        using var answer = await _http.PostAsync($"client/requests/{Uri.EscapeDataString(code)}/approve", null);
        Assert.True(answer.IsSuccessStatusCode, $"Code bestätigen: {(int)answer.StatusCode}");
    }

    /// <summary>Führt den Entwurf einer Datei mit dem Schritt <paramref name="name"/> weiter; Schritte mit Unterschrift unterschreibt das Kennwort des Kontos.</summary>
    public async Task ApprovalAsync(string fileId, string name)
    {
        var state = await _http.GetFromJsonAsync<JsonElement>($"approval/files/{fileId}");
        var draft = state.GetProperty("draft");
        var transition = draft.GetProperty("transitions").EnumerateArray().FirstOrDefault(t => t.GetProperty("name").GetString() == name);
        Assert.True(transition.ValueKind == JsonValueKind.Object, $"{name} geht nicht von hier: {draft}");
        using var answer = await _http.PostAsJsonAsync("approval/changes", new
        {
            items = new[] { new { fileId, revisionId = draft.GetProperty("revisionId").GetString(), stepId = draft.GetProperty("step").GetProperty("id").GetString() } },
            to = transition.GetProperty("to").GetString(), workflowVersion = draft.GetProperty("workflow").GetProperty("version").GetInt32(), comment = "Geprüft", password = _password,
        });
        var result = await answer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(answer.IsSuccessStatusCode && result.GetProperty("results")[0].GetProperty("ok").GetBoolean(), $"{name}: {result}");
    }

    /// <summary>Löst die Sperre einer anderen Person.</summary>
    public async Task ReleaseAsync(string fileId)
    {
        using var answer = await _http.PostAsync($"library/files/{fileId}/release", null);
        Assert.True(answer.IsSuccessStatusCode, $"Sperre lösen: {(int)answer.StatusCode}");
    }

    /// <summary>Legt Dateien in den Papierkorb; was schon weg ist, wird übergangen.</summary>
    public async Task DeleteFilesAsync(params IEnumerable<string> files)
    {
        foreach (var file in files) (await DeleteAsync($"library/files/{file}")).Dispose();
    }

    /// <summary>Legt den Testordner mit <paramref name="files"/> in den Papierkorb.</summary>
    public async Task CleanUpAsync(string folderId, IEnumerable<string> files)
    {
        await DeleteFilesAsync(files);
        (await DeleteAsync($"library/folders/{folderId}")).Dispose();
    }

    private async Task<HttpResponseMessage> DeleteAsync(string path)
    {
        using var current = await _http.GetAsync(path);
        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        if (current.IsSuccessStatusCode && (await current.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("version", out var version))
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version.GetInt32()}\"");
        return await _http.SendAsync(request);
    }

    public void Dispose() => _http.Dispose();
}
