// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Text;
using Plakette.Core.Printing;

namespace Plakette.Tests.TestSupport;

/// <summary>
/// Ein Netzwerkdrucker auf 127.0.0.1, der Aufträge ganz liest. Mit <c>reset</c> setzt er die Verbindung danach zurück (hartes
/// Schließen): Für den Sender ist dann unklar, ob gedruckt wurde.
/// </summary>
internal sealed class ResettingPrinter : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly StringBuilder _received = new();

    public ResettingPrinter(bool reset, string id = "n")
    {
        _listener.Start();
        Definition = new PrinterDefinition(id, id, PrinterKind.Network, _listener.LocalEndpoint.ToString()!);
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    var stream = client.GetStream();
                    var buffer = new byte[64 * 1024];
                    int read;
                    while ((read = await stream.ReadAsync(buffer)) > 0)
                    {
                        string all;
                        lock (_received) all = _received.Append(Encoding.UTF8.GetString(buffer, 0, read)).ToString();
                        if (reset && all.TrimEnd().EndsWith("^XZ", StringComparison.Ordinal)) break;
                    }
                    if (!reset) continue;
                    // Über den Socket: Dispose von TcpClient beendete die Verbindung vorher ordentlich
                    client.LingerState = new LingerOption(true, 0);
                    client.Client.Close();
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                // Listener zu
            }
        });
    }

    /// <summary>Der eingerichtete Drucker (Kennung = Name).</summary>
    public PrinterDefinition Definition { get; }

    /// <summary>Alles, was angekommen ist.</summary>
    public string Received
    {
        get { lock (_received) return _received.ToString(); }
    }

    /// <summary>Ein Drucker an einem Port, an dem niemand zuhört.</summary>
    public static PrinterDefinition Unreachable(string id = "weg")
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new PrinterDefinition(id, id, PrinterKind.Network, listener.LocalEndpoint.ToString()!);
    }

    public void Dispose() => _listener.Stop();
}
