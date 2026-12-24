// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Plakette.Services.Options;

/// <summary>Was ein zweiter Start an das laufende Plakette übergibt.</summary>
/// <param name="File">Zu öffnende Datei (voller Pfad) oder null (nur nach vorn holen).</param>
/// <param name="Link">Verweis auf eine Vorlage der Setzerei (<see cref="Server.ServerLink"/>), "" = ein unbrauchbarer; null = keiner.</param>
internal sealed record InstanceMessage(string? File, string? Link = null);

/// <summary>
/// Einzelinstanz (Kapitel 14 IC-384, Einstellung <see cref="Core.Settings.PlaketteSettings.SingleInstance"/>): Das erste
/// Plakette öffnet eine benannte Pipe nur für den eigenen Benutzer (<see cref="PipeOptions.CurrentUserOnly"/>, je
/// Benutzer und Einstellungsordner ein Name – mehrere Benutzer auf einem Terminalserver stören sich nicht). Ein zweiter
/// Start schickt seine Datei dorthin und endet. Antwortet niemand, startet er normal. Verweise aus dem Browser gehen diesen Weg
/// auch ohne die Einstellung.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 64 * 1024;
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);
    private readonly string _name;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    private SingleInstance(string name) => _name = name;

    /// <summary>Name der Pipe für diesen Benutzer und Einstellungsordner.</summary>
    internal static string PipeName(string configFolder)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + configFolder.ToLowerInvariant()));
        return "plakette-" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    /// <summary>Schickt <paramref name="message"/> an ein laufendes Plakette; false, wenn keins antwortet (innerhalb einer halben Sekunde).</summary>
    public static bool TrySend(string pipeName, InstanceMessage message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(500);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            client.Write(bytes);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Wartet auf Nachrichten zweiter Starts und gibt sie an <paramref name="received"/> (im Hintergrund-Thread).</summary>
    public static SingleInstance Listen(string pipeName, Action<InstanceMessage> received)
    {
        var instance = new SingleInstance(pipeName);
        instance._loop = Task.Run(() => instance.LoopAsync(received));
        return instance;
    }

    private async Task LoopAsync(Action<InstanceMessage> received)
    {
        bool warned = false;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[4096];
                int read;
                while ((read = await server.ReadAsync(chunk, _stop.Token).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxMessageBytes) break;
                }
                if (buffer.Length is 0 or > MaxMessageBytes) continue;
                InstanceMessage? message = null;
                try { message = JsonSerializer.Deserialize<InstanceMessage>(buffer.ToArray()); }
                catch (JsonException) { }
                if (message is not null) received(message);
                continue;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException ex)
            {
                // Name schon vergeben (ein anderes Fenster lauscht) oder Verbindung abgebrochen: später noch einmal – schließt das
                // andere Fenster, übernimmt dieses
                if (!warned) Trace.TraceWarning($"Plakette: Einzelinstanz gerade nicht verfügbar ({ex.GetType().Name})");
                warned = true;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
            try { await Task.Delay(Retry, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
        _stop.Dispose();
    }
}
