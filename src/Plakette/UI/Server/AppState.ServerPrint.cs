// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Resources;
using Plakette.Services.Server;

namespace Plakette;

// Drucken über die Setzerei: gemerkte Aufträge und der Hinweis darauf nach dem Start
internal sealed partial class AppState
{
    private ServerPrinting? _serverPrinting;

    /// <summary>Drucken über die Setzerei mit den auf diesem Computer gemerkten Aufträgen.</summary>
    internal ServerPrinting ServerPrinting => _serverPrinting!;

    private void CreateServerPrinting(ServerConnection connection, string folder)
    {
        _serverPrinting = new ServerPrinting(connection, folder);
        _serverPrinting.Changed += NotifyServer;
    }

    /// <summary>Satz zu Aufträgen, deren Ergebnis noch offen ist; null = keine. Gefragt oder gesendet wird dabei nichts.</summary>
    private async Task<string?> OpenServerPrintsAsync()
    {
        int open = await Task.Run(() => ServerPrinting.Jobs().Count);
        return open == 0 ? null : string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Print_Notice, open);
    }
}
