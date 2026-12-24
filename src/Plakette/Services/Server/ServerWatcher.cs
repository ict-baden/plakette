// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Setzerei.Client;

namespace Plakette.Services.Server;

/// <summary>
/// Verfolgt, was sich in der Ablage des Servers ändert, solange jemand angemeldet ist: fragt in festem Abstand nach, nach Fehlern
/// immer seltener. Ohne Server oder Anmeldung wartet er, ohne etwas zu fragen. Gefragt wird über <see cref="ServerConnection.RunAsync{T}"/>
/// (statt <see cref="LibraryClient.WatchAsync"/>), damit der Zustand der Verbindung „nicht zu erreichen“ und „wieder da“ mitbekommt.
/// </summary>
internal sealed class ServerWatcher : IDisposable
{
    /// <summary>Üblicher Abstand zwischen zwei Fragen.</summary>
    internal static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);

    /// <summary>Längster Abstand nach Fehlern.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    private readonly ServerConnection _connection;
    private readonly Action<IReadOnlyList<LibraryChange>> _changed;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _signal = NewSignal();

    /// <summary>Beginnt sofort.</summary>
    /// <param name="connection">Verbindung.</param>
    /// <param name="changed">Bekommt die Änderungen, älteste zuerst (beliebiger Thread); eine leere Liste heißt: Alles kann sich geändert haben.</param>
    /// <param name="interval">Abstand; ohne Angabe <see cref="DefaultInterval"/>.</param>
    public ServerWatcher(ServerConnection connection, Action<IReadOnlyList<LibraryChange>> changed, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(changed);
        (_connection, _changed, _interval) = (connection, changed, interval ?? DefaultInterval);
        connection.Changed += Wake;
        Running = Task.Run(RunAsync);
    }

    /// <summary>Die laufende Schleife (Tests).</summary>
    internal Task Running { get; }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Wake() => Interlocked.Exchange(ref _signal, NewSignal()).TrySetResult();

    /// <summary>Server und Person, für die der gemerkte Stand gilt; null = niemand angemeldet.</summary>
    private string? Account => _connection is { IsSignedIn: true, User: { } user, Address: { } address } ? address.AbsoluteUri + "\n" + user.Id + "\n" + user.Name : null;

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        string? account = null, position = null;
        int failures = 0;
        try
        {
            while (true)
            {
                var now = Account;
                if (now != account) (account, position, failures) = (now, null, 0);
                if (account is null)
                {
                    await WaitAsync(Timeout.InfiniteTimeSpan, null, ct).ConfigureAwait(false);
                    continue;
                }
                TimeSpan pause;
                try
                {
                    var changes = await _connection.RunAsync(async (client, token) =>
                        _connection.Has("changes") ? await client.Library.ChangesAsync(position, ct: token).ConfigureAwait(false) : null, ct).ConfigureAwait(false);
                    failures = 0;
                    if (Account != account) continue; // inzwischen jemand anderes: Der Stand gehört nicht zu ihm
                    pause = changes is null ? Longest : changes is { More: true, Items.Count: > 0 } ? TimeSpan.Zero : _interval;
                    if (changes is not null)
                    {
                        // Der erste Stand: Was zwischen dem Lesen der Liste und jetzt geschah, steht in keiner Änderung
                        if (position is null || changes.Items.Count > 0) _changed(position is null ? [] : changes.Items);
                        position = changes.Next;
                    }
                }
                catch (ServerException ex) when (ex.Code == SetzereiErrors.ChangesGone)
                {
                    position = null; // zu alt oder der Server wurde zurückgespielt: von vorn
                    pause = failures == 0 ? TimeSpan.Zero : Later(failures);
                    failures++;
                }
                catch (ServerException ex)
                {
                    pause = Later(failures++);
                    if ((ex.InnerException as SetzereiException)?.RetryAfter is { } asked && asked > pause) pause = asked < Longest ? asked : Longest;
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Plakette: Änderungen auf dem Server nicht gelesen ({ex.GetType().Name})");
                    pause = Later(failures++);
                }
                await WaitAsync(pause, account, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private TimeSpan Later(int failures)
    {
        var pause = _interval * Math.Pow(2, Math.Min(failures, 10));
        return pause < Longest ? pause : Longest;
    }

    /// <summary>
    /// Wartet <paramref name="time"/>, höchstens aber, bis Server oder Person wechseln oder eine andere Anfrage den Server wieder erreicht hat.
    /// </summary>
    private async Task WaitAsync(TimeSpan time, string? account, CancellationToken ct)
    {
        bool offline = _connection.State == ServerState.Offline;
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var over = Task.Delay(time, ended.Token);
        while (!over.IsCompleted)
        {
            // Erst das Signal holen, dann nachsehen: Ein Wechsel dazwischen geht so nicht verloren
            var signal = Volatile.Read(ref _signal).Task;
            if (Account != account || (offline && _connection.State == ServerState.Connected)) break;
            await Task.WhenAny(over, signal).ConfigureAwait(false);
        }
        await ended.CancelAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _connection.Changed -= Wake;
        // Nicht freigeben: Die Schleife benutzt das Token noch, bis sie es bemerkt
        _stop.Cancel();
    }
}
