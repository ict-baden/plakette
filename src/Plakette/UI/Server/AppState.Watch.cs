// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Threading;
using Plakette.Core.Resources;
using Plakette.Services.Server;
using Plakette.UI;
using Setzerei.Client;

namespace Plakette;

/// <summary>
/// Änderungen auf dem Server, solange das Fenster offen ist: Offene Dokumente gleichen ihren Zustand ab (Sperre, neuere Fassung), nie
/// ihren Inhalt; Ansichten der Ablage hören auf <see cref="ServerFilesChanged"/>.
/// </summary>
internal sealed partial class AppState
{
    private ServerWatcher? _serverWatcher;

    /// <summary>
    /// Auf dem Server hat sich etwas geändert (im Thread der Oberfläche), älteste zuerst. Eine leere Liste heißt: Alles kann sich
    /// geändert haben, etwa gleich nach dem Verbinden. Auch eigene Vorgänge kommen hier an.
    /// </summary>
    internal event Action<IReadOnlyList<LibraryChange>>? ServerFilesChanged;

    /// <summary>Verfolgt ab jetzt die Änderungen; ohne Server oder Anmeldung fragt das nichts. Mehrfach aufgerufen gilt der erste Aufruf.</summary>
    /// <param name="interval">Tests: kürzerer Abstand.</param>
    internal void WatchServer(TimeSpan? interval = null)
    {
        if (_settingsFile is null) return;
        _serverWatcher ??= new ServerWatcher(Server, changes => Dispatcher.UIThread.Post(() => Ui.Run(this, () => ApplyServerChangesAsync(changes), ServerStrings.Server_Options_Title)), interval);
    }

    /// <summary>Hört auf, Änderungen zu verfolgen.</summary>
    internal void StopWatchingServer()
    {
        _serverWatcher?.Dispose();
        _serverWatcher = null;
    }

    /// <summary>Gleicht die offenen Dokumente ab, die es betrifft, und meldet eine neuere Fassung oder einen Konflikt einmal.</summary>
    internal async Task ApplyServerChangesAsync(IReadOnlyList<LibraryChange> changes)
    {
        ServerFilesChanged?.Invoke(changes);
        // Was einem Ordner geschieht, betrifft alles darunter
        bool all = changes.Count == 0 || changes.Any(c => c.Kind != "file");
        foreach (var document in Tabs.Select(ServerDocumentOf).OfType<ServerDocument>().Distinct().ToList())
        {
            if (!ServerDocuments.IsCurrent(document) || !(all || changes.Any(c => c.Id == document.Id))) continue;
            var (newer, conflict) = (document.NewerRevision, document.Conflict);
            if (!await ServerDocuments.RefreshAsync(document)) continue;
            if (document.Conflict != ServerConflict.None)
            {
                if (document.Conflict != conflict) Report(NoticeKind.Warning, ServerDocuments.ConflictText(document) + (document.IsLocalOnly ? " " + ServerStrings.Server_Conflict_Safe : ""));
            }
            else if (document.NewerRevision is { } revision && revision != newer)
                Report(NoticeKind.Info, string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Watch_Newer, document.ServerPath, revision));
        }
    }
}
