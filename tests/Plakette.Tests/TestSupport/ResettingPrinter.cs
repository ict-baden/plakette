// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Text;
using Plakette.Core.Printing;

namespace Plakette.Tests.TestSupport;

/// <summary>
/// Ein Netzwerkdrucker auf 127.0.0.1, der Aufträge ganz liest. Mit <c>reset</c> setzt er die Verbindung danach zurück (hartes
/// Schließen): Für den Sender ist dann unklar, ob gedruckt wurde. Die ersten <c>good</c> Aufträge nimmt er auch dann richtig an.
/// Er läuft in einem eigenen Thread: Plakette wartet nur 2 s auf das Schließen, danach gilt der Auftrag als gesendet.
/// </summary>
internal sealed class ResettingPrinter : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly StringBuilder _received = new();

    public ResettingPrinter(bool reset, string id = "n", int good = 0)
    {
        _listener.Start();
        Definition = new PrinterDefinition(id, id, PrinterKind.Network, _listener.LocalEndpoint.ToString()!);
        new Thread(() =>
        {
            try
            {
                for (int number = 0; ; number++)
                {
                    using var client = _listener.AcceptTcpClient();
                    bool resetting = reset && number >= good;
                    var stream = client.GetStream();
                    var buffer = new byte[64 * 1024];
                    int read;
                    while ((read = stream.Read(buffer)) > 0)
                    {
                        string all;
                        lock (_received) all = _received.Append(Encoding.UTF8.GetString(buffer, 0, read)).ToString();
                        if (resetting && all.TrimEnd().EndsWith("^XZ", StringComparison.Ordinal)) break;
                    }
                    if (!resetting) continue;
                    // Über den Socket: Dispose von TcpClient beendete die Verbindung vorher ordentlich
                    client.LingerState = new LingerOption(true, 0);
                    client.Client.Close();
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                // Listener zu
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>Der eingerichtete Drucker (Kennung = Name).</summary>
    public PrinterDefinition Definition { get; }

    /// <summary>Alles, was angekommen ist.</summary>
    public string Received
    {
        get { lock (_received) return _received.ToString(); }
    }

    public void Dispose() => _listener.Stop();
}

/// <summary>Verbindungen, die der Absender gleich nach dem Aufbau hart zurücksetzt (RST), immer an 127.0.0.1.</summary>
internal static class TcpReset
{
    /// <summary>Verbindet mit <paramref name="port"/> und setzt die Verbindung sofort zurück.</summary>
    public static void Send(int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.LingerState = new LingerOption(true, 0);
        try { socket.Connect(IPAddress.Loopback, port); }
        catch (SocketException) { return; } // Warteschlange voll
        socket.Close(0);
    }
}

/// <summary>
/// Ein Netzwerkdrucker auf 127.0.0.1, der jede Verbindung ablehnt. Der Port bleibt belegt, ohne dass jemand zuhört – ein
/// wieder freigegebener Port gehörte unter Last sofort dem Listener eines anderen Tests.
/// </summary>
internal sealed class UnreachablePrinter : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

    public UnreachablePrinter(string id = "weg")
    {
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Definition = new PrinterDefinition(id, id, PrinterKind.Network, _socket.LocalEndPoint!.ToString()!);
    }

    /// <summary>Der eingerichtete Drucker (Kennung = Name).</summary>
    public PrinterDefinition Definition { get; }

    public void Dispose() => _socket.Dispose();
}
