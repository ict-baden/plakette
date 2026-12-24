// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Import.Zpl;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.Cli;

/// <summary>
/// Mitschnitt des ZPL-Imports (B12): <c>mitschneiden</c>/<c>capture</c> nimmt Druckdaten eines anderen Programms als
/// Netzwerkdrucker entgegen (wahlweise mit Weiterleitung an den echten Drucker), schreibt sie in eine Datei und wandelt sie
/// mit <c>--importieren</c> in ein Etikett um. Exitcodes wie die übrigen Befehle: 0 = erfolgreich, 3 = Fehler oder Abbruch.
/// <c>importieren</c>/<c>import</c> ist seit der Zusammenführung mit B14 <see cref="Batch.BatchCommand"/>.
/// </summary>
internal static class ZplImportCommand
{
    /// <summary>Die Befehlswörter.</summary>
    internal static readonly string[] Words = ["mitschneiden", "capture"];

    /// <summary>Wird gerufen, sobald der Mitschnitt lauscht (Tests: Port erfahren); null = nichts.</summary>
    internal static Action<int>? Listening { get; set; }

    /// <summary>Führt den Befehl aus.</summary>
    /// <exception cref="UsageException">Falscher Aufruf.</exception>
    public static int Run(string command, IReadOnlyList<string> args, CliContext context)
    {
        if (args.Any(CommandLine.IsHelpWord))
        {
            context.Output.WriteLine(Help());
            return CommandLine.ExitOk;
        }
        return Capture(command, args, context);
    }

    /// <summary>Die Hilfe zu beiden Befehlen in der Sprache der Oberfläche.</summary>
    internal static string Help() => Format(ZplImportStrings.ZplImport_Cli_Help, CommandLine.CommandName, NetworkTransport.DefaultPort)
        + Environment.NewLine + ZplImportStrings.ZplImport_Cli_HelpSenders;

    // ================= mitschneiden =================

    private static int Capture(string command, IReadOnlyList<string> args, CliContext context)
    {
        int port = NetworkTransport.DefaultPort, count = 1;
        bool network = false, import = false;
        string? output = null, forward = null, dpi = null;
        IReadOnlyList<IPAddress> senders = [];
        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            if (arg.Length == 0) continue;
            switch (arg)
            {
                case "--port":
                {
                    var text = Value(args, ref i, arg);
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port > IPEndPoint.MaxPort)
                        throw new UsageException(Format(ZplImportStrings.ZplImport_Cli_PortInvalid, text), Help());
                    break;
                }
                case "--netz" or "--network":
                    network = true;
                    break;
                case "--ausgabe" or "--output" or "-o":
                    output = Value(args, ref i, arg);
                    break;
                case "--weiterleiten" or "--forward":
                    forward = Value(args, ref i, arg);
                    if (NetworkTransport.ParseAddress(forward) is null)
                        throw new UsageException(Format(ZplImportStrings.ZplImport_Capture_ForwardInvalid, forward), Help());
                    break;
                case "--absender" or "--senders":
                {
                    var text = Value(args, ref i, arg);
                    senders = CaptureOptions.ParseSenders(text) is { Count: > 0 } list
                        ? list : throw new UsageException(Format(ZplImportStrings.ZplImport_Capture_SendersInvalid, text), Help());
                    break;
                }
                case "--anzahl" or "--count":
                {
                    var text = Value(args, ref i, arg);
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > 1000)
                        throw new UsageException(Format(ZplImportStrings.ZplImport_Cli_CountInvalid, text), Help());
                    break;
                }
                case "--importieren" or "--import":
                    import = true;
                    break;
                case "--dpi":
                    dpi = Value(args, ref i, arg);
                    break;
                default:
                    throw new UsageException(Format(CliStrings.Cli_UnknownOption, arg, command), Help());
            }
        }
        // SEC-016: Eine Brücke im Netz nur mit erlaubten Absendern – sonst ein offenes Relay zum Drucker
        if (network && forward is not null && senders.Count == 0)
            throw new UsageException(ZplImportStrings.ZplImport_Capture_BridgeNeedsSenders, Help());
        string file = Path.GetFullPath(output ?? ZplCapture.FileName(context.Clock.Now));
        Core.Library.ServerFiles.RefuseWrite(file);
        var options = new CaptureOptions { Forward = forward, AllowedSenders = senders };
        var address = network ? IPAddress.Any : IPAddress.Loopback;
        try
        {
            using var capture = new ZplCapture(address, port);
            capture.Start();
            context.Output.WriteLine(Format(ZplImportStrings.ZplImport_Cli_Listening, address, capture.Port));
            Listening?.Invoke(capture.Port);
            for (int n = 0; n < count; n++)
            {
                var job = capture.ReceiveAsync(options, context.CancellationToken).GetAwaiter().GetResult();
                if (job.Truncated)
                {
                    context.Error.WriteLine(Format(ZplImportStrings.ZplImport_Cli_CaptureTruncated, options.MaxBytes / (1024 * 1024), job.Remote));
                    continue;
                }
                using (var stream = new FileStream(file, n == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.Read))
                    stream.Write(job.Data);
                context.Output.WriteLine(job.Forwarded
                    ? Format(ZplImportStrings.ZplImport_Cli_CapturedForwarded, job.Data.Length, job.Remote, file, forward)
                    : Format(ZplImportStrings.ZplImport_Cli_Captured, job.Data.Length, job.Remote, file));
            }
        }
        catch (SocketException ex)
        {
            context.Error.WriteLine(Format(CliStrings.Cli_Error, Format(ZplImportStrings.ZplImport_Capture_Failed, ex.SocketErrorCode)));
            return CommandLine.ExitError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Error.WriteLine(Format(CliStrings.Cli_Error, Format(ZplImportStrings.ZplImport_Capture_Failed, ex.Message)));
            return CommandLine.ExitError;
        }
        if (!import) return CommandLine.ExitOk;
        if (!File.Exists(file))
        {
            context.Error.WriteLine(Format(CliStrings.Cli_Error, ZplImportStrings.ZplImport_Capture_Empty));
            return CommandLine.ExitError;
        }
        var importArgs = new List<string> { file, "--ueberschreiben" };
        if (dpi is not null) importArgs.AddRange(["--dpi", dpi]);
        return Batch.BatchCommand.Run(false, importArgs, context);
    }

    private static string Value(IReadOnlyList<string> args, ref int i, string option)
    {
        if (i + 1 >= args.Count || args[i + 1].Trim().Length == 0)
            throw new UsageException(Format(ZplImportStrings.ZplImport_Cli_ValueMissing, option), Help());
        return args[++i].Trim();
    }

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
