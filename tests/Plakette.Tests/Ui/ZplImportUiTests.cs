// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Extensibility;
using Plakette.Core.Import.Zpl;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Import;

namespace Plakette.Tests.Ui;

/// <summary>B12: Startseite „ZPL-Datei übernehmen“, Öffnen über AppState (auch „Öffnen mit“), Import-Bericht und Mitschnitt-Assistent.</summary>
public sealed class ZplImportUiTests
{
    /// <summary>Der eingebaute Importer, wie Program.cs ihn anmeldet (andere Tests setzen den Katalog des Prozesses um).</summary>
    private static void RegisterZpl() => ZplImporter.Register(PlaketteModules.Current);

    private const string Zpl = "^XA^PW400^LL200^FO10,10^A0N,30,30^FDAus ZPL^FS^QQ1^XZ^XA^FO10,10^A0N,30,30^FDZweites^FS^XZ";

    [Fact]
    public void Startseite_hat_die_Karte_und_ZPL_oeffnet_als_unbenanntes_Etikett_mit_Bericht()
    {
        using var temp = new TempFolder();
        var path = temp.File("alt.zpl");
        File.WriteAllText(path, Zpl);
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var start = window.PageFor("start");
                var card = start.GetLogicalDescendants().OfType<SettingCard>().Single(c => c.Name == "ZplImportCard");
                Assert.NotNull(card.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "ZplImportChoose"));
                var dpi = card.GetLogicalDescendants().OfType<ComboBox>().Single(b => b.Name == "ZplImportDpi");
                Assert.Equal(3, dpi.Items.Count);

                RegisterZpl();
                ImportResult? reported = null;
                state.Imported += r => reported = r;
                Assert.True(state.ImportFile(path, new Dictionary<string, string> { [ZplImporter.DpiSetting] = "300" }));
                Dispatcher.UIThread.RunJobs();
                Assert.Null(state.DocumentPath);
                Assert.True(state.IsDirty);
                Assert.Equal(2, state.Document.Labels.Count);
                Assert.Equal(300, state.Document.Setup.Dpi);
                Assert.Equal("Aus ZPL", ((TextItem)state.Document.Items[0]).Content);
                Assert.NotNull(reported);

                // Der Bericht erscheint, weil etwas nicht übernommen wurde (^QQ1)
                var shown = ZplImportUi.ShowReport(start, reported!);
                Assert.NotNull(shown);
                Assert.Contains(shown!.Lines, l => l.Contains("^QQ1", StringComparison.Ordinal));
                var only = shown.GetLogicalDescendants().OfType<CheckBox>().Single(c => c.Name == "OnlyProblems");
                int problems = shown.Lines.Count;
                only.IsChecked = false;
                Assert.True(shown.Lines.Count > problems);
                shown.Close();

                // Öffnen wie bei Doppelklick bzw. „Öffnen mit“ (B18): derselbe Weg, mit 203 dpi und Hinweis
                RegisterZpl();
                Assert.True(state.OpenFile(path));
                Assert.Equal(203, state.Document.Setup.Dpi);
                Assert.Contains(reported!.Report.Entries, e => e.Code == "setup.dpi");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Fehler_beim_Import_kommt_als_Meldung()
    {
        using var temp = new TempFolder();
        var path = temp.File("leer.zpl");
        File.WriteAllText(path, "nichts");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var notices = new List<string>();
            state.Notice += (_, text) => notices.Add(text);
            RegisterZpl();
            Assert.False(state.ImportFile(path, new Dictionary<string, string>()));
            Assert.Single(notices);
            Assert.False(state.ImportFile(temp.File("x.unbekannt"), new Dictionary<string, string>()));
            Assert.Equal(2, notices.Count);
        });
    }

    [Fact]
    public void Mitschnitt_Assistent_empfaengt_und_uebernimmt()
    {
        UiSession.Run(async () =>
        {
            using var temp = new TempFolder();
            using var state = AppState.OpenDemo(strict: false);
            string? page = null;
            state.PageRequested += slug => page = slug;
            var window = new CaptureWindow(state, new Dictionary<string, string> { [ZplImporter.DpiSetting] = "203" }, temp.Path);
            window.Show();
            try
            {
                window.GetLogicalDescendants().OfType<NumericUpDown>().Single(n => n.Name == "CapturePort").Value = 0;
                var start = window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "CaptureStart");
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(window.ListeningPort);
                Assert.Contains("127.0.0.1", window.Status, StringComparison.Ordinal);
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, window.ListeningPort!.Value);
                    await client.GetStream().WriteAsync("^XA^PW400^LL200^FO10,10^A0N,30,30^FDMitgeschnitten^FS^XZ"u8.ToArray());
                }
                var take = window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "CaptureTake");
                for (int i = 0; i < 200 && !take.IsEnabled; i++)
                {
                    await Task.Delay(50);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.True(take.IsEnabled, window.Status);
                Assert.True(File.Exists(window.CapturedFile));
                RegisterZpl();
                take.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 100 && page is null; i++)
                {
                    await Task.Delay(20);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Equal("designer", page);
                Assert.Equal("Mitgeschnitten", ((TextItem)state.Document.Items[0]).Content);
                // Das Etikett ist da, die mitgeschnittene Datei weg; ihr Ordner kommt nicht in die zuletzt benutzten
                Assert.Empty(Directory.GetFiles(temp.Path));
                Assert.DoesNotContain(temp.Path, state.Settings.RecentFolders);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Mitschnitte_liegen_nur_bis_zum_naechsten_Auftrag_und_bis_zum_Schliessen_auf_der_Platte()
    {
        UiSession.Run(async () =>
        {
            using var temp = new TempFolder();
            using var state = AppState.OpenDemo(strict: false);
            // Ein Rest von vorgestern verschwindet beim Öffnen, fremde Dateien bleiben immer
            var stale = temp.File("capture-20261202-024321.zpl");
            File.WriteAllText(stale, "alt");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
            var foreign = temp.File("etikett.zpl");
            File.WriteAllText(foreign, "fremd");
            var window = new CaptureWindow(state, new Dictionary<string, string>(), temp.Path);
            window.Show();
            try
            {
                Assert.Equal([foreign], Directory.GetFiles(temp.Path));
                window.GetLogicalDescendants().OfType<NumericUpDown>().Single(n => n.Name == "CapturePort").Value = 0;
                window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "CaptureStart").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string? previous = null;
                foreach (var text in new[] { "Eins", "Zwei" })
                {
                    using (var client = new TcpClient())
                    {
                        await client.ConnectAsync(IPAddress.Loopback, window.ListeningPort!.Value);
                        await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes("^XA^FD" + text + "^FS^XZ"));
                    }
                    for (int i = 0; i < 200 && window.CapturedFile == previous; i++)
                    {
                        await Task.Delay(50);
                        Dispatcher.UIThread.RunJobs();
                    }
                    Assert.NotEqual(previous, window.CapturedFile);
                    previous = window.CapturedFile!;
                    Assert.Contains(text, File.ReadAllText(previous), StringComparison.Ordinal);
                    // Nur der letzte Auftrag und die fremde Datei
                    Assert.Equal(new[] { previous, foreign }.Order(StringComparer.Ordinal), Directory.GetFiles(temp.Path).Order(StringComparer.Ordinal));
                }
            }
            finally
            {
                window.Close();
            }
            await window.Running;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([foreign], Directory.GetFiles(temp.Path));
            Assert.Equal("fremd", File.ReadAllText(foreign));
        });
    }

    [Fact]
    public void Falsche_Weiterleitung_wird_gemeldet()
    {
        UiSession.Run(() =>
        {
            using var temp = new TempFolder();
            using var state = AppState.OpenDemo(strict: false);
            var window = new CaptureWindow(state, new Dictionary<string, string>(), temp.Path);
            window.Show();
            try
            {
                window.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Name == "CaptureForward").Text = "drucker:99999";
                window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "CaptureStart").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(window.ListeningPort);
                Assert.Contains("drucker:99999", window.Status, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
