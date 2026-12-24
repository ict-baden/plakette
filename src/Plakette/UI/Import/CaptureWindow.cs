// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Plakette.Core.Import.Zpl;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.UI.Import;

/// <summary>
/// Mitschnitt-Assistent (IC-629): Plakette lauscht als Netzwerkdrucker, das alte Programm druckt dorthin, Plakette
/// übernimmt die empfangenen Druckdaten als Etikett. Wahlweise geht jeder Auftrag unverändert an den echten Drucker weiter
/// (Brücke). Nichts wird ausgeführt oder gedruckt; ohne „im Netz erreichbar“ nur von diesem Rechner aus. Ein Mitschnitt liegt
/// nur auf der Platte, bis der nächste kommt oder das Fenster schließt (auch nach dem Übernehmen).
/// </summary>
internal sealed class CaptureWindow : Window
{
    private readonly AppState _state;
    private readonly IReadOnlyDictionary<string, string> _settings;
    private readonly string _folder;
    // Die Mitschnitte dieses Fensters, die noch auf der Platte liegen, und der, der gerade übernommen wird (nur Thread der Oberfläche)
    private readonly List<string> _files = [];
    private string? _taking;
    private bool _closed;
    private readonly NumericUpDown _port = new() { Name = "CapturePort", Minimum = 0, Maximum = IPEndPoint.MaxPort, Value = NetworkTransport.DefaultPort, Increment = 1, FormatString = "0", Width = 140 };
    private readonly CheckBox _network = new() { Name = "CaptureNetwork", Content = ZplImportStrings.ZplImport_Capture_Network };
    private readonly TextBox _forward = new() { Name = "CaptureForward", Width = 260 };
    private readonly TextBox _senders = new() { Name = "CaptureSenders", Width = 260 };
    private readonly Button _start = new() { Name = "CaptureStart", Content = ZplImportStrings.ZplImport_Capture_Start, MinWidth = 96 };
    private readonly Button _take = new() { Name = "CaptureTake", Content = ZplImportStrings.ZplImport_Capture_Take, MinWidth = 96, IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _status = ZplImportUi.Text("", "caption");
    private CancellationTokenSource? _cancel;
    private Task? _loop;

    /// <summary>
    /// Für den Zustand der App und die Einstellungen des Imports (Auflösung); <paramref name="folder"/> = Ordner der Mitschnitte
    /// (Tests), null = <see cref="ZplCapture.DefaultFolder"/>.
    /// </summary>
    public CaptureWindow(AppState state, IReadOnlyDictionary<string, string> settings, string? folder = null)
    {
        _state = state;
        _settings = settings;
        _folder = folder ?? ZplCapture.DefaultFolder;
        // Reste eines Absturzes und früherer Versionen; jüngere Dateien können einem anderen Plakette gehören
        ZplCapture.RemoveOld(_folder, DateTimeOffset.Now.AddDays(-1));
        Title = ZplImportStrings.ZplImport_Capture_Title;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ZplImportUi.Style(this);
        Avalonia.Automation.AutomationProperties.SetName(_port, ZplImportStrings.ZplImport_Capture_Port);
        Avalonia.Automation.AutomationProperties.SetName(_forward, ZplImportStrings.ZplImport_Capture_Forward);
        Avalonia.Automation.AutomationProperties.SetName(_senders, ZplImportStrings.ZplImport_Capture_Senders);
        _start.Classes.Add("accent");
        _start.Click += (_, _) => Toggle();
        _take.Click += (_, _) => Take();

        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(ZplImportUi.Text(ZplImportStrings.ZplImport_Capture_Intro));
        fields.Children.Add(Labeled(ZplImportStrings.ZplImport_Capture_Port, _port));
        fields.Children.Add(_network);
        fields.Children.Add(Labeled(ZplImportStrings.ZplImport_Capture_Forward, _forward));
        fields.Children.Add(Labeled(ZplImportStrings.ZplImport_Capture_Senders, _senders));
        fields.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_start);
        buttons.Children.Add(_take);
        fields.Children.Add(buttons);
        Content = new Border { Padding = new Thickness(24, 20, 24, 20), Child = fields };
        Closed += (_, _) =>
        {
            _closed = true;
            Stop();
            Discard();
        };
    }

    /// <summary>Pfad des letzten Mitschnitts; null = noch keiner.</summary>
    internal string? CapturedFile { get; private set; }

    /// <summary>Port, auf dem gerade gelauscht wird (Tests, Anzeige); null = keiner.</summary>
    internal int? ListeningPort { get; private set; }

    /// <summary>Text der Statuszeile (Tests).</summary>
    internal string Status => _status.Text ?? "";

    /// <summary>Wartet auf den laufenden Mitschnitt (Tests).</summary>
    internal Task Running => _loop ?? Task.CompletedTask;

    private static StackPanel Labeled(string label, Control control)
    {
        var panel = new StackPanel { Spacing = 4 };
        var caption = new TextBlock { Text = label };
        caption.Classes.Add("caption");
        panel.Children.Add(caption);
        panel.Children.Add(control);
        return panel;
    }

    private void Toggle()
    {
        if (_cancel is not null)
        {
            Stop();
            return;
        }
        string? forward = string.IsNullOrWhiteSpace(_forward.Text) ? null : _forward.Text.Trim();
        if (forward is not null && NetworkTransport.ParseAddress(forward) is null)
        {
            _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_ForwardInvalid, forward);
            return;
        }
        if (CaptureOptions.ParseSenders(_senders.Text) is not { } senders)
        {
            _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_SendersInvalid, _senders.Text);
            return;
        }
        // SEC-016: Eine Brücke im Netz nur mit erlaubten Absendern – sonst ein offenes Relay zum Drucker
        if (_network.IsChecked == true && forward is not null && senders.Count == 0)
        {
            _status.Text = ZplImportStrings.ZplImport_Capture_BridgeNeedsSenders;
            return;
        }
        var address = _network.IsChecked == true ? IPAddress.Any : IPAddress.Loopback;
        ZplCapture capture;
        try
        {
            capture = new ZplCapture(address, (int)(_port.Value ?? NetworkTransport.DefaultPort));
            capture.Start();
        }
        catch (SocketException ex)
        {
            _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Failed, ex.SocketErrorCode);
            return;
        }
        _cancel = new CancellationTokenSource();
        ListeningPort = capture.Port;
        _start.Content = ZplImportStrings.ZplImport_Capture_Stop;
        _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Waiting, address, capture.Port);
        var token = _cancel.Token;
        var options = new CaptureOptions { Forward = forward, AllowedSenders = senders };
        _loop = Task.Run(async () =>
        {
            using (capture)
            {
                while (!token.IsCancellationRequested)
                {
                    CapturedJob job;
                    try
                    {
                        job = await capture.ReceiveAsync(options, token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is SocketException or IOException or InvalidOperationException)
                    {
                        Post(() => _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Failed, ex.Message));
                        continue;
                    }
                    Received(job, forward);
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>Ein Auftrag ist da: in eine Datei im Mitschnitt-Ordner, dann kann er übernommen werden.</summary>
    private void Received(CapturedJob job, string? forward)
    {
        if (job.Truncated)
        {
            Post(() => _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Truncated, ZplImporter.MaxZplBytes / (1024 * 1024)));
            return;
        }
        if (job.Data.Length == 0) return;
        string? file = null;
        string? error = null;
        try
        {
            // SEC-016: Ordner nur für den Benutzer, immer eine neue Datei (nie über eine vorhandene oder eine Verknüpfung)
            file = ZplCapture.WriteNew(_folder, DateTimeOffset.Now, job.Data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
        }
        Post(() =>
        {
            if (error is not null)
            {
                _status.Text = string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Failed, error);
                return;
            }
            // Nur der letzte Auftrag bleibt liegen, nach dem Schließen keiner
            Discard();
            if (_closed)
            {
                ZplCapture.Remove(file!);
                return;
            }
            _files.Add(file!);
            CapturedFile = file;
            _status.Text = job.Forwarded
                ? string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Forwarded, job.Data.Length, job.Remote, forward)
                : string.Format(CultureInfo.CurrentCulture, ZplImportStrings.ZplImport_Capture_Received, job.Data.Length, job.Remote);
            _take.IsEnabled = true;
        });
    }

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);

    /// <summary>Löscht die Mitschnitte dieses Fensters, außer dem, der gerade übernommen wird.</summary>
    private void Discard() => _files.RemoveAll(file => file != _taking && ZplCapture.Remove(file));

    /// <summary>
    /// Den letzten Mitschnitt als Etikett übernehmen (nach Rückfrage bei ungespeicherten Änderungen). Das Etikett enthält danach
    /// alles, die Datei löscht das Schließen des Fensters.
    /// </summary>
    private void Take() => Ui.Run(_state, async () =>
    {
        if (CapturedFile is not { } file) return;
        _taking = file;
        try
        {
            if (!await _state.ConfirmLeaveAsync()) return;
            if (!_state.ImportFile(file, _settings, temporary: true)) return;
        }
        finally
        {
            _taking = null;
            if (_closed) Discard();
        }
        Close();
        _state.RequestPage("designer");
    }, ZplImportStrings.ZplImport_Capture_Title);

    private void Stop()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        ListeningPort = null;
        _start.Content = ZplImportStrings.ZplImport_Capture_Start;
    }
}
