// SPDX-License-Identifier: MIT
using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Plakette.Core.Data;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.Services.Server;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using Plakette.UI.Pages;
using Plakette.UI.Print;

namespace Plakette.Tests.Ui;

/// <summary>
/// Seite „Drucken“ mit den Druckern einer Setzerei: eigene Gruppe, Grund und nächster Schritt, Ergebnis, Doppelklick, offene Aufträge
/// nach Verbindungsabbruch und Neustart. Gezählt wird, was der nachgebaute Server angenommen hat.
/// </summary>
public sealed class ServerPrintUiTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeSetzerei _server = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly FakePrinting _prints;
    private readonly List<(NoticeKind Kind, string Text)> _notices = [];

    public ServerPrintUiTests() => _prints = new FakePrinting(_server);

    public void Dispose() => _temp.Dispose();

    private AppState State(bool signedIn = true, string url = FakeSetzerei.Url)
    {
        if (signedIn && !_secrets.Contains(ServerTokenStore.Module, ServerTokenStore.KeyFor(new Uri(FakeSetzerei.Url)))) _server.SignIn(_secrets);
        var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        state.UpdateSettings(s => s with { ServerUrl = url, Printers = [new PrinterDefinition("datei", "Ablage", PrinterKind.File, _temp.File("ausgabe.zpl"), 203)], DefaultPrinterId = "datei" });
        state.UseServer(() => _secrets, _server.Handler);
        state.Notice += (kind, text) => _notices.Add((kind, text));
        return state;
    }

    /// <summary>50 × 25 mm mit Eingabe „Kunde“ und einem Zähler, der nach dem Startwert fragt.</summary>
    private static byte[] Label()
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new PromptVariable { Name = "Kunde", Required = true, DefaultValue = "Müller" });
        document.Variables.Add(new CounterVariable { Name = "Nr", Digits = 3, PromptForStart = true });
        document.Items.Add(new TextItem { Id = "zeile001", Name = "Zeile", Content = "{Kunde} {Nr}", X = 2, Y = 2 });
        return LabelFile.SerializeToUtf8(document);
    }

    /// <summary>Öffnet die Vorlage vom Server und wählt auf der Seite „Drucken“ den Drucker „Halle“.</summary>
    private void WithPage(Func<AppState, MainWindow, PrintPage, FakeFile, Task> test) => UiSession.Run(async () =>
    {
        var file = _server.Add("Versand/Paket.plakette", Label());
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            Choose(page, "Halle");
            await test(state, window, page, file);
        }
        finally { window.CloseDiscarding(); }
    });

    private static async Task<PrintPage> ShowAsync(MainWindow window, bool loaded = true)
    {
        var page = (PrintPage)window.PageFor("drucken");
        page.ConfirmServerPrint = text => throw new InvalidOperationException("Unerwartete Rückfrage: " + text);
        window.ShowPage("drucken");
        Dispatcher.UIThread.RunJobs();
        if (loaded) await Until(() => Entries(page).Any(e => e.Printer is not null));
        return page;
    }

    private static List<ServerPrinterChoice> Entries(PrintPage page) => [.. page.PrinterBox.ItemsSource!.OfType<ServerPrinterChoice>()];

    private static void Choose(PrintPage page, string name)
    {
        page.PrinterBox.SelectedItem = page.PrinterBox.ItemsSource!.OfType<PrinterEntry>().First(e => e.Label == name);
        Dispatcher.UIThread.RunJobs();
        page.RefreshNow();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task PrintAsync(PrintPage page)
    {
        Assert.True(page.PrintButton.IsEnabled);
        page.ServerClickPause = TimeSpan.Zero;
        Click(page.PrintButton);
        await page.Running;
        await page.ReadServerJobsAsync();
        Dispatcher.UIThread.RunJobs();
    }

    private static Button Tagged(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Tag, tag));

    /// <summary>
    /// Klickt einen Knopf der Karte „Offene Aufträge“. Geht eine Antwort verloren, meldet sich auch die Verbindung, und die Seite liest die
    /// Liste ein zweites Mal: Dann gilt nur dieser jüngere Stand, und der Knopf steht einen Augenblick später da.
    /// </summary>
    private static async Task ClickJobAsync(PrintPage page, string tag)
    {
        await Until(() => Offers(page.ServerJobsCard, tag));
        Click(Tagged(page.ServerJobsCard, tag));
    }

    private static bool Offers(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().Any(b => Equals(b.Tag, tag));

    private static string Texts(Control root) => string.Join("\n", root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    private int Sends => _server.Requests.Count(r => r.StartsWith("POST print/jobs", StringComparison.Ordinal));

    [Fact]
    public void Ohne_Server_bleibt_die_Seite_wie_sie_war_und_fragt_nichts()
    {
        UiSession.Run(async () =>
        {
            using var state = State(url: "");
            var window = new MainWindow(state);
            window.Show();
            try
            {
                var page = await ShowAsync(window, loaded: false);
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, page.PrinterBox.ItemCount);
                Assert.Equal("datei", page.SelectedPrinter?.Id);
                Assert.False(page.ServerCard.IsVisible || page.ServerJobsCard.IsVisible);
                Assert.True(page.JobHost.IsVisible && page.DatabaseHost.IsVisible);
                Assert.Empty(_server.Requests);
                Assert.False(Directory.Exists(_temp.File(ServerPrinting.FolderName)));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Eigene_Gruppe_und_Druck_mit_den_Werten_der_Seite()
    {
        WithPage(async (state, window, page, file) =>
        {
            var entries = Entries(page);
            Assert.Equal((ServerStrings.Server_Print_Group, null), (entries[0].Group, entries[1].Group));
            Assert.Contains(ServerStrings.Server_Print_PrinterHeld, entries[1].Detail);
            Assert.Contains(ServerStrings.Server_Print_PrinterNoFit, entries[1].Detail);
            Assert.Null(page.ServerPrintBlocked);
            Assert.Contains(ServerStrings.Server_Print_Hint, Texts(page.ServerCard));
            Assert.False(page.JobHost.IsVisible || page.DatabaseHost.IsVisible);

            page.Cards.First(c => c.Name == "Kunde").TextBox!.Text = "Grüße";
            page.Cards.First(c => c.Name == "Nr").StartBox!.Value = 41;
            page.QuantityBox.Value = 2;
            page.CopiesBox.Value = 3;
            await PrintAsync(page);

            var job = Assert.Single(_prints.Jobs);
            Assert.Equal(6, job.Labels);
            Assert.Equal((file.Id, "1.0", "p1"), (job.Order["template"]!.GetValue<string>(), job.Order["revision"]!.GetValue<string>(), job.Order["printer"]!.GetValue<string>()));
            Assert.Equal("Grüße", job.Order["values"]!["Kunde"]!.GetValue<string>());
            Assert.Equal(41, job.Order["counterStarts"]!["Nr"]!.GetValue<long>());
            Assert.Equal((NoticeKind.Success, ServerPrinting.Text(ServerStrings.Server_Print_Sent, Job(6))), _notices[^1]);
            await Until(() => !page.ServerJobsCard.IsVisible);
            Assert.False(File.Exists(_temp.File("ausgabe.zpl")));

            // Zurück zum eigenen Drucker: alles wie immer
            Choose(page, "Ablage");
            Assert.True(page.JobHost.IsVisible && !page.ServerCard.IsVisible);
            Click(page.PrintButton);
            await page.Running;
            Assert.Contains("Grüße 041", File.ReadAllText(_temp.File("ausgabe.zpl")));
            Assert.Single(_prints.Jobs);
        });
    }

    private static ServerPrintJob Job(int labels) => new()
    {
        Key = "k", Server = "s", UserId = "u", Template = "Versand/Paket.plakette", Printer = "Halle", Labels = labels, CreatedAt = DateTimeOffset.Now,
    };

    /// <summary>Etikett mit zwei Zählern, die nach dem Start fragen und sich den letzten Stand merken (einer zählt über Text).</summary>
    private static byte[] Serials()
    {
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new CounterVariable { Name = "Nr", Start = 1, PromptForStart = true, RememberLastValue = true });
        document.Variables.Add(new CounterVariable { Name = "Serie", Mode = CounterMode.Smart, StartText = "A001", PromptForStart = true, RememberLastValue = true });
        document.Items.Add(new TextItem { Id = "zeile001", Name = "Zeile", Content = "{Nr} {Serie}", X = 2, Y = 2 });
        return LabelFile.SerializeToUtf8(document);
    }

    [Fact]
    public void Seriennummern_laufen_ueber_mehrere_Auftraege_weiter() => UiSession.Run(async () =>
    {
        _prints.Next["Nr"] = 1;
        _prints.TextNext["Serie"] = "A001";
        var file = _server.Add("Seriennummern.plakette", Serials());
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            Choose(page, "Halle");
            InputCard Card(string name) => page.Cards.Single(c => c.Name == name);
            page.QuantityBox.Value = 3;
            await PrintAsync(page);
            Assert.Equal([1, 2, 3], _prints.Numbers);
            _prints.TextNext["Serie"] = "A004";
            // Die Karte zeigt, womit es weitergeht
            await Until(() => Card("Nr").Start == 4);
            await PrintAsync(page);
            Assert.Equal([1, 2, 3, 4, 5, 6], _prints.Numbers);
            await Until(() => Card("Serie").TextBox!.Text == "A004");
            Assert.All(_prints.Jobs, j => Assert.Null(j.Order["values"]?["Serie"]));

            // Ein eingegebener Start gilt für einen Auftrag; danach geht es dort weiter
            Card("Nr").StartBox!.Value = 50;
            Card("Serie").TextBox!.Text = "B100";
            Dispatcher.UIThread.RunJobs();
            await PrintAsync(page);
            Assert.Equal("B100", _prints.Jobs[2].Order["values"]!["Serie"]!.GetValue<string>());
            await PrintAsync(page);
            Assert.Equal([50, 51, 52, 53, 54, 55], _prints.Numbers[6..]);
            Assert.Null(_prints.Jobs[3].Order["values"]?["Serie"]);

            // Eigener Drucker: die Vorlage zählt hier für sich, und keiner der beiden Stände springt auf den anderen über
            Choose(page, "Ablage");
            await Until(() => Card("Nr").Start == 1);
            page.QuantityBox.Value = 1;
            Click(page.PrintButton);
            await page.Running;
            await Until(() => Card("Nr").Start == 2);
            Assert.Contains("1 A001", File.ReadAllText(_temp.File("ausgabe.zpl")));
            Choose(page, "Halle");
            await Until(() => Card("Nr").Start == 56);
            // Die Vorschau zeigt, was der Server druckt
            Assert.Equal("56", page.PreviewValues!.Values["Nr"]);
            await PrintAsync(page);
            Assert.Equal(56, _prints.Numbers[^1]);
            Assert.Empty(_prints.Jobs[^1].Order["counterStarts"]!.AsObject());
        }
        finally { window.CloseDiscarding(); }
    });

    private static string Numbers(string zpl) =>
        string.Join(" | ", System.Text.RegularExpressions.Regex.Matches(zpl, @"\d+ [AB]\d{3}").Select(m => m.Value));

    private async Task<string> SaveZplAsync(PrintPage page)
    {
        var path = _temp.File("gespeichert.zpl");
        File.Delete(path);
        Assert.True(page.SaveZplButton.IsEnabled);
        await page.SaveZplToAsync(path);
        Dispatcher.UIThread.RunJobs();
        return Numbers(File.ReadAllText(path));
    }

    private async Task<string> PrintHereAsync(PrintPage page)
    {
        Choose(page, "Ablage");
        File.Delete(_temp.File("ausgabe.zpl"));
        Click(page.PrintButton);
        await page.Running;
        Dispatcher.UIThread.RunJobs();
        return Numbers(File.ReadAllText(_temp.File("ausgabe.zpl")));
    }

    /// <summary>
    /// Ein Etikett auf diesem Computer druckt die Setzerei nicht: Auch wenn einer ihrer Drucker gewählt ist, gilt der Stand hier, sonst
    /// begännen „Als ZPL speichern“ und „Als PDF speichern“ wieder beim Startwert.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ein_eigenes_Etikett_zaehlt_in_Dateien_fort_auch_mit_einem_Drucker_der_Setzerei(bool saved) => UiSession.Run(async () =>
    {
        using var state = State();
        var path = _temp.File("Serie.plakette");
        if (saved)
        {
            File.WriteAllBytes(path, Serials());
            Assert.True(state.OpenFile(path));
        }
        else state.ReplaceDocument(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())), edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            InputCard Card(string name) => page.Cards.Single(c => c.Name == name);
            page.QuantityBox.Value = 2;
            Assert.Equal("1 A001 | 2 A002", await PrintHereAsync(page));
            Choose(page, "Halle");
            Assert.False(page.PrintButton.IsEnabled);
            Assert.Equal((3, "A003", "3"), (Card("Nr").Start, Card("Serie").TextBox!.Text, page.PreviewValues!.Values["Nr"]));
            Assert.Equal("3 A003 | 4 A004", await SaveZplAsync(page));
            Assert.Equal(5, Card("Nr").Start);
            await page.SavePdfToAsync(_temp.File("aus.pdf"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((7, "A007"), (Card("Nr").Start, Card("Serie").TextBox!.Text));
            Assert.DoesNotContain(_notices, n => n.Text.Contains(ServerStrings.Server_Print_FileCounts, StringComparison.Ordinal));

            // Ein Nachdruck geht nur mit einer eingegebenen Nummer und setzt den Zähler nicht zurück
            Card("Nr").StartBox!.Value = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("1 A007 | 2 A008", await SaveZplAsync(page));
            Assert.Equal("7 A009 | 8 A010", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>
    /// Eine Datei schreibt dieser Computer. Nähme sie die nächste Nummer der Setzerei, druckte der Server sie noch einmal, und der Zähler
    /// für die eigenen Drucker spränge dorthin.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dateien_nehmen_nie_die_naechste_Nummer_der_Setzerei(bool several) => UiSession.Run(async () =>
    {
        _prints.Next["Nr"] = 57;
        _prints.TextNext["Serie"] = "A057";
        var document = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials()));
        if (several) document.Labels.Add(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())).Labels[0]);
        var file = _server.Add("Seriennummern.plakette", LabelFile.SerializeToUtf8(document));
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            InputCard Card(string name) => page.Cards.Single(c => c.Name == name);
            Assert.Equal("1 A001", await PrintHereAsync(page));
            Choose(page, "Halle");
            await Until(() => Card("Nr").Start == 57);
            Assert.Equal("2 A002", await SaveZplAsync(page));
            Assert.Contains(ServerStrings.Server_Print_FileCounts, Texts(page.ServerCard));
            Assert.Contains(ServerStrings.Server_Print_FileCounts, _notices[^1].Text);
            await page.SavePdfToAsync(_temp.File("aus.pdf"));
            Assert.Contains(ServerStrings.Server_Print_FileCounts, _notices[^1].Text);
            if (several)
            {
                // Alle Etiketten druckt die Setzerei nicht: Da steht gleich der Stand, mit dem die Datei zählt
                page.ChooseLabel(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal((4, "4"), (Card("Nr").Start, page.PreviewValues!.Values["Nr"]));
                Assert.Equal("4 A004 | 5 A005", await SaveZplAsync(page));
                await page.SavePdfToAsync(_temp.File("alle.pdf"));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(8, Card("Nr").Start);
                page.ChooseLabel(0);
                Dispatcher.UIThread.RunJobs();
            }
            await Until(() => (Card("Nr").Start, Card("Serie").TextBox!.Text) == (57, "A057"));

            // Eine eingegebene Nummer gilt auch für die Datei
            Card("Nr").StartBox!.Value = 100;
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("100 A00", await SaveZplAsync(page));
            await Until(() => Card("Nr").Start == 57);

            // Der Server hat von allem nichts erfahren und zählt lückenlos weiter
            await PrintAsync(page);
            Assert.Equal([57], _prints.Numbers);
            Assert.StartsWith("101 A00", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>Eine Tabelle, in der die Nummer den Datensatz bestimmt: Die Datei bekommt den zu ihrer Nummer, nicht den zur Nummer der Setzerei.</summary>
    [Fact]
    public void Dateien_haben_den_Datensatz_zu_ihrer_eigenen_Nummer()
    {
        _prints.Next["Nr"] = 57;
        File.WriteAllText(_temp.File("artikel.csv"), "Nr;Name\n1;A001\n2;A002\n57;A057\n");
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.Variables.Add(new CounterVariable { Name = "Nr", Start = 1, PromptForStart = true, RememberLastValue = true });
        document.PrimaryLabel.Databases =
        [
            new DatabaseSource
            {
                Name = "Artikel", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = _temp.File("artikel.csv") }, TextFile = new TextFileSettings { Delimiter = ";" },
                Tables = [new DatabaseTable { Fields = [new DatabaseField { Name = "Nr" }, new DatabaseField { Name = "Name" }] }],
                Filter = new FilterGroup { Conditions = [new FilterCondition { Field = "Nr", Value = "{Nr}" }] }, Records = { SameRecordForJob = true },
            },
        ];
        document.Items.Add(new TextItem { Id = "zeile001", Name = "Zeile", Content = "{Nr} {Artikel.Name}", X = 2, Y = 2 });
        var file = _server.Add("Lager/Artikel.plakette", LabelFile.SerializeToUtf8(document));
        UiSession.Run(async () =>
        {
            using var state = State();
            state.Databases.Synchronous = true;
            Assert.True(await state.OpenServerFileAsync(file.Id));
            var window = new MainWindow(state) { Width = 1400, Height = 1000 };
            window.Show();
            try
            {
                var page = await ShowAsync(window);
                Assert.Equal("1 A001", await PrintHereAsync(page));
                Choose(page, "Halle");
                await Until(() => page.Cards.Single().Start == 57);
                page.RefreshNow();
                Assert.Equal("2 A002", await SaveZplAsync(page));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    /// <summary>Mit einer Option, die es dort nicht gibt, druckt die Setzerei nicht: Es bleibt die Datei, und die Karte zeigt ihre Nummer.</summary>
    [Fact]
    public void Mit_Optionen_nur_fuer_diesen_Computer_steht_dessen_naechste_Nummer_da() => UiSession.Run(async () =>
    {
        _prints.Next["Nr"] = 57;
        _prints.TextNext["Serie"] = "A057";
        var document = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials()));
        ((CounterVariable)document.Variables[0]).Maximum = "60";
        ((CounterVariable)document.Variables[1]).RememberLastValue = false;
        var file = _server.Add("Seriennummern.plakette", LabelFile.SerializeToUtf8(document));
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            page.QuantityBox.Value = 55;
            await PrintHereAsync(page);
            page.SetQuantityMode(Plakette.Core.Printing.Jobs.QuantityMode.Unlimited);
            Choose(page, "Halle");
            Assert.Equal(ServerStrings.Server_Print_Options, page.ServerPrintBlocked?.Text);
            Assert.Equal(56, page.Cards.Single(c => c.Name == "Nr").Start);
            Assert.StartsWith("56 A001 | 57 ", await SaveZplAsync(page));
            Assert.Equal(5, Numbers(File.ReadAllText(_temp.File("gespeichert.zpl"))).Split(" | ").Length);
            Click(Tagged(page.ServerCard, ServerStrings.Server_Print_OptionsReset));
            await Until(() => page.Cards.Single(c => c.Name == "Nr").Start == 57);
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>Gedruckt, dann auf dem Server gespeichert, dann weiter: Wie nach dem Speichern auf diesem Computer kommt keine Nummer zweimal.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auf_dem_Server_gespeichert_zaehlt_ein_neues_Etikett_weiter(bool reopen) => UiSession.Run(async () =>
    {
        using var state = State();
        await state.Server.LoadSignInAsync();
        state.ReplaceDocument(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())), edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            page.QuantityBox.Value = 2;
            Assert.Equal("1 A001 | 2 A002", await PrintHereAsync(page));
            var draft = (await state.DraftForServerAsync())!;
            // Auch, was gedruckt wird, während der Dialog offen ist
            Assert.Equal("3 A003 | 4 A004", await PrintHereAsync(page));
            var saved = await state.SaveNewOnServerAsync(draft, null, "Neu");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(saved.Id, state.CurrentServerDocument?.Id);
            if (reopen)
            {
                state.NewDocument();
                Assert.True(await state.OpenServerFileAsync(saved.Id));
                Dispatcher.UIThread.RunJobs();
                page.QuantityBox.Value = 2;
            }
            Assert.Equal("5 A005 | 6 A006", await PrintHereAsync(page));
            Assert.Equal("7 A007 | 8 A008", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>Während der Dialog offen war, kam etwas anderes in den Reiter: Es bekommt nicht die Stände des gespeicherten Etiketts.</summary>
    [Fact]
    public void Auf_dem_Server_gespeichert_zaehlt_nur_dieses_Etikett_weiter() => UiSession.Run(async () =>
    {
        using var state = State();
        await state.Server.LoadSignInAsync();
        LabelDocument Fresh() => LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials()));
        state.ReplaceDocument(Fresh(), edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            Assert.Equal("1 A001", await PrintHereAsync(page));
            var draft = (await state.DraftForServerAsync())!;
            state.NewDocument();
            var other = Fresh();
            other.Items[0].X = 9;
            state.ReplaceDocument(other, edited: false);
            Dispatcher.UIThread.RunJobs();
            var tab = state.ActiveTab;
            Assert.NotNull(await state.SaveNewOnServerAsync(draft, null, "Neu"));
            Dispatcher.UIThread.RunJobs();
            Assert.NotSame(tab, state.ActiveTab);
            Assert.Equal("2 A002", await PrintHereAsync(page));
            state.SwitchTab(tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("1 A001", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>Speichert auf dem Server, während der Druck läuft.</summary>
    private sealed class Saving(IPrintService inner, Func<Task> save) : IPrintService
    {
        public async Task<PrintResult> PrintAsync(PrintJob job, PrinterDefinition printer, CancellationToken ct)
        {
            await Dispatcher.UIThread.InvokeAsync(save);
            return await inner.PrintAsync(job, printer, ct);
        }
    }

    /// <summary>
    /// Während des Speicherns auf dem Server geändert, bleibt das Etikett ungespeichert in seinem Reiter: Es und die neue Datei zählen beide
    /// nach dem Gedruckten weiter, auch wenn der Druck erst nach dem Speichern endet, und das Etikett behält seinen Stand beim ersten
    /// Speichern hier.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Auf_dem_Server_und_hier_gespeichert_zaehlen_beide_nach_dem_Gedruckten_weiter(bool changed, bool printing) => UiSession.Run(async () =>
    {
        using var state = State();
        await state.Server.LoadSignInAsync();
        state.ReplaceDocument(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())), edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            var tab = state.ActiveTab;
            Assert.Equal("1 A001", await PrintHereAsync(page));
            async Task Save()
            {
                var draft = (await state.DraftForServerAsync())!;
                if (changed)
                {
                    state.Document.Items[0].X = 9;
                    state.MarkEdited();
                }
                Assert.NotNull(await state.SaveNewOnServerAsync(draft, null, "Neu"));
            }
            if (printing)
            {
                var previous = page.CreatePrintService;
                page.CreatePrintService = clock => new Saving(previous(clock), Save);
                Assert.Equal("2 A002", await PrintHereAsync(page));
                page.CreatePrintService = previous;
            }
            else
            {
                Assert.Equal("2 A002", await PrintHereAsync(page));
                await Save();
            }
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(state.CurrentServerDocument);
            Assert.Equal(changed, !ReferenceEquals(tab, state.ActiveTab));
            Assert.Equal("3 A003", await PrintHereAsync(page));
            Assert.Equal("4 A004", await PrintHereAsync(page));
            if (!changed) return;

            state.SwitchTab(tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(state.DocumentPath);
            Assert.Equal("3 A003", await PrintHereAsync(page));
            Assert.True(state.SaveTo(_temp.File("Hier.plakette")));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("4 A004", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>
    /// Speichern auf dem Server, während „Alle Etiketten“ druckt, und das Etikett ändert sich dabei: Auch die neue Vorlage zählt nach dem
    /// letzten der Etiketten weiter, nicht nach dem ersten.
    /// </summary>
    [Fact]
    public void Auf_dem_Server_gespeichert_zaehlen_alle_Etiketten_des_laufenden_Drucks() => UiSession.Run(async () =>
    {
        using var state = State();
        await state.Server.LoadSignInAsync();
        var document = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials()));
        for (int i = 0; i < 2; i++) document.Labels.Add(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())).Labels[0]);
        state.ReplaceDocument(document, edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            var tab = state.ActiveTab;
            page.ChooseLabel(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("1 A001 | 2 A002 | 3 A003", await PrintWhileAsync(page, () => SaveChangedAsync(state)));
            Assert.NotSame(tab, state.ActiveTab);
            page.ChooseLabel(0);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("4 A004", await PrintHereAsync(page));
            state.SwitchTab(tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("4 A004 | 5 A005 | 6 A006", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>
    /// Scheitert der Druck, der beim Speichern auf dem Server läuft, oder läuft gerade etwas anderes, zählt der nächste Druck des Etiketts
    /// nicht für die neue Vorlage: Sonst fehlten dort Nummern.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Auf_dem_Server_gespeichert_zaehlt_nur_der_laufende_Druck(bool failed) => UiSession.Run(async () =>
    {
        using var state = State();
        await state.Server.LoadSignInAsync();
        state.ReplaceDocument(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())), edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            var tab = state.ActiveTab;
            Assert.Equal("1 A001", await PrintHereAsync(page));
            if (failed) Assert.Equal("", await PrintWhileAsync(page, () => SaveChangedAsync(state), sends: false));
            else
                using (state.BeginWork(() => Task.CompletedTask)) await SaveChangedAsync(state);
            var copy = state.ActiveTab;
            Assert.NotSame(tab, copy);
            state.SwitchTab(tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("2 A002", await PrintHereAsync(page));
            state.SwitchTab(copy);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("2 A002", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>Erst hier gespeichert, dann auf dem Server: Die neue Vorlage zählt nach dem weiter, was mit der Datei gedruckt ist, auch gerade erst.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Eine_Datei_zaehlt_auf_dem_Server_weiter(bool changed, bool printing) => UiSession.Run(async () =>
    {
        using var state = State();
        await state.Server.LoadSignInAsync();
        state.ReplaceDocument(LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Serials())), edited: false);
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            var tab = state.ActiveTab;
            Assert.Equal("1 A001", await PrintHereAsync(page));
            Assert.True(state.SaveTo(_temp.File("Hier.plakette")));
            Task Save() => changed ? SaveChangedAsync(state) : SaveOnServerAsync(state);
            if (printing) Assert.Equal("2 A002", await PrintWhileAsync(page, Save));
            else
            {
                Assert.Equal("2 A002", await PrintHereAsync(page));
                await Save();
            }
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(state.CurrentServerDocument);
            Assert.Equal("3 A003", await PrintHereAsync(page));
            Assert.Equal("4 A004", await PrintHereAsync(page));
            if (changed) state.SwitchTab(tab);
            else Assert.True(state.OpenFile(_temp.File("Hier.plakette")));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("3 A003", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    /// <summary>
    /// Hält ein anderes Programm die Datei mit den gemerkten Werten einer Vorlage vom Server gerade offen, wenn der Druck fertig ist, geht der
    /// neue Stand nicht verloren: Der nächste Druck wiederholt keine Nummer.
    /// </summary>
    [WindowsFact]
    public void Ist_der_Stand_einer_Vorlage_vom_Server_nach_dem_Druck_gesperrt_wiederholt_sich_keine_Nummer() => UiSession.Run(async () =>
    {
        var file = _server.Add("Seriennummern.plakette", Serials());
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            Assert.Equal("1 A001", await PrintHereAsync(page));
            var values = Assert.Single(Directory.GetFiles(_temp.File("server-values"), "*.dvv", SearchOption.AllDirectories));
            FileStream? held = null;
            try
            {
                Assert.Equal("2 A002", await PrintWhileAsync(page, () =>
                {
                    held = new FileStream(values, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    return Task.CompletedTask;
                }));
            }
            finally { held?.Dispose(); }
            page.RefreshNow();
            Assert.Equal("3 A003", await PrintHereAsync(page));
            Assert.Equal("4 A004", await PrintHereAsync(page));
            // Wieder an einem Ort
            Assert.Equal(values, Assert.Single(Directory.GetFiles(_temp.File("server-values"), "*.dvv", SearchOption.AllDirectories)));
        }
        finally { window.CloseDiscarding(); }
    });

    private static async Task SaveOnServerAsync(AppState state) =>
        Assert.NotNull(await state.SaveNewOnServerAsync((await state.DraftForServerAsync())!, null, "Neu"));

    /// <summary>Speichert auf dem Server; das Etikett ändert sich dabei und bleibt in seinem Reiter.</summary>
    private static async Task SaveChangedAsync(AppState state)
    {
        var draft = (await state.DraftForServerAsync())!;
        state.Document.Items[0].X = 9;
        state.MarkEdited();
        Assert.NotNull(await state.SaveNewOnServerAsync(draft, null, "Neu"));
    }

    /// <summary>Druckt wie <see cref="PrintHereAsync"/>; beim Senden des ersten Etiketts geschieht <paramref name="work"/>. „“ = nichts gesendet.</summary>
    private async Task<string> PrintWhileAsync(PrintPage page, Func<Task> work, bool sends = true)
    {
        var previous = page.CreatePrintService;
        bool done = false;
        page.CreatePrintService = clock => new Saving(sends ? previous(clock) : new NotSending(), () =>
        {
            if (done) return Task.CompletedTask;
            done = true;
            return work();
        });
        try
        {
            if (sends) return await PrintHereAsync(page);
            Choose(page, "Ablage");
            Click(page.PrintButton);
            await page.Running;
            Dispatcher.UIThread.RunJobs();
            return "";
        }
        finally { page.CreatePrintService = previous; }
    }

    /// <summary>Der Drucker ist nicht zu erreichen: sicher nichts gesendet.</summary>
    private sealed class NotSending : IPrintService
    {
        public Task<PrintResult> PrintAsync(PrintJob job, PrinterDefinition printer, CancellationToken ct) =>
            Task.FromResult(new PrintResult(false, "nicht erreichbar", 0, 0));
    }

    /// <summary>
    /// Die gemerkten Werte einer Vorlage vom Server liegen nicht neben der Arbeitsdatei: Hält ein anderes Programm sie offen, wird hier nichts
    /// gedruckt, und die Meldung nennt die richtige Datei.
    /// </summary>
    [WindowsFact]
    public void Sind_die_Staende_einer_Vorlage_vom_Server_nicht_lesbar_wird_nichts_gedruckt() => UiSession.Run(async () =>
    {
        var file = _server.Add("Seriennummern.plakette", Serials());
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            Assert.Equal("1 A001", await PrintHereAsync(page));
            var values = Assert.Single(Directory.GetFiles(_temp.File("server-values"), "*.dvv", SearchOption.AllDirectories));
            File.Delete(_temp.File("ausgabe.zpl"));
            using (new FileStream(values, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Click(page.PrintButton);
                await page.Running;
                Dispatcher.UIThread.RunJobs();
                Assert.False(File.Exists(_temp.File("ausgabe.zpl")));
                Assert.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture, DataStrings.Data_Counter_Unreadable, "Nr", values), Texts(page), StringComparison.Ordinal);
                Assert.Equal("2", page.Cards[0].ShownValue);
            }
            page.RefreshNow();
            Assert.Equal("2 A002", await PrintHereAsync(page));
        }
        finally { window.CloseDiscarding(); }
    });

    [Fact]
    public void Nachfragen_nach_einem_frueheren_Auftrag_verwirft_keinen_neu_eingegebenen_Startwert() => UiSession.Run(async () =>
    {
        _prints.Next["Nr"] = 1;
        var file = _server.Add("Seriennummern.plakette", Serials());
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            Choose(page, "Halle");
            InputCard Nr() => page.Cards.Single(c => c.Name == "Nr");
            Nr().StartBox!.Value = 20;
            Dispatcher.UIThread.RunJobs();
            _server.LoseAnswers = "print/jobs";
            await PrintAsync(page);
            _server.LoseAnswers = null;
            Assert.Equal([20], _prints.Numbers);
            // Für den nächsten Auftrag ist schon etwas anderes eingegeben
            Nr().StartBox!.Value = 500;
            Dispatcher.UIThread.RunJobs();
            await ClickJobAsync(page, ServerStrings.Server_Print_Ask);
            await page.Running;
            await Task.Delay(100);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(500, Nr().Start);
            await PrintAsync(page);
            Assert.Equal([20, 500], _prints.Numbers);

            // Der eingegebene Start selbst ist nach dem Nachfragen verbraucht
            Nr().StartBox!.Value = 700;
            Dispatcher.UIThread.RunJobs();
            _server.LoseAnswers = "print/jobs";
            await PrintAsync(page);
            _server.LoseAnswers = null;
            await ClickJobAsync(page, ServerStrings.Server_Print_Ask);
            await page.Running;
            await Until(() => Nr().Start == 701);
            await PrintAsync(page);
            Assert.Equal([20, 500, 700, 701], _prints.Numbers);
        }
        finally { window.CloseDiscarding(); }
    });

    [Fact]
    public void Gedruckt_wird_nie_eine_andere_Fassung_als_das_Fenster_zeigt() => WithPage(async (state, _, page, file) =>
    {
        // Ein zweites Fenster checkt ein, dieses hat davon noch nichts gehört
        using (var other = State())
        {
            await other.OpenServerFileAsync(file.Id);
            Assert.True(await other.CheckOutServerAsync());
            other.Document.Items[0].X = 5;
            other.MarkEdited();
            Assert.True(await other.CheckInServerAsync(null));
        }
        page.ServerClickPause = TimeSpan.Zero;
        Click(page.PrintButton);
        await page.Running;
        Assert.Empty(_prints.Jobs);
        Assert.Contains(_notices, n => n.Text.Contains(string.Format(ServerStrings.Server_Window_Reloaded, "Versand/Paket.plakette")));
        // Neu geladen und zu sehen: jetzt
        Assert.Equal(5, state.Document.Items[0].X);
        await PrintAsync(page);
        Assert.Equal("1.1", Assert.Single(_prints.Jobs).Order["revision"]!.GetValue<string>());
    });

    /// <summary>Zwischen Abgleich und Annahme ersetzt jemand die Fassung unter ihrer Nummer: Der Server lehnt ab, und nichts bleibt offen.</summary>
    [Fact]
    public void Eine_im_letzten_Moment_ersetzte_Fassung_lehnt_der_Server_ab() => WithPage(async (state, _, page, file) =>
    {
        bool replaced = false;
        _server.Before = r =>
        {
            if (r.Path == "print/jobs" && !replaced) _server.ReplaceRevision(file, FakeSetzerei.Label("Ausgetauscht"), "saved");
            replaced |= r.Path == "print/jobs";
            return Task.CompletedTask;
        };
        page.ServerClickPause = TimeSpan.Zero;
        Click(page.PrintButton);
        await page.Running;
        Assert.True(replaced);
        Assert.Empty(_prints.Jobs);
        Assert.Empty(state.ServerPrinting.Jobs());
        Assert.Equal(NoticeKind.Error, _notices[^1].Kind);
        // Die Seite bietet gleich die neue Fassung an; geladen und zu sehen, druckt der nächste Klick sie
        Assert.False(page.PrintButton.IsEnabled);
        Click(Tagged(page.ServerCard, ServerStrings.Server_LoadNewer));
        await Until(() => page.PrintButton.IsEnabled);
        Assert.Equal("Ausgetauscht", ((TextItem)state.Document.Items[0]).Content);
        await PrintAsync(page);
        Assert.Equal(file.Latest.Id, Assert.Single(_prints.Jobs).Order["expectedRevisionId"]!.GetValue<string>());
    });

    /// <summary>
    /// Ein Auftrag blieb offen, dann ersetzt jemand die Fassung unter ihrer Nummer: Was jetzt zu sehen ist, ist ein anderer Auftrag und wird
    /// gedruckt; der alte bleibt zum Nachfragen stehen.
    /// </summary>
    [Fact]
    public void Ein_offener_Auftrag_der_ersetzten_Fassung_haelt_die_neue_nicht_auf() => WithPage(async (state, _, page, file) =>
    {
        string old = file.Latest.Id;
        _server.LoseAnswers = "print/jobs";
        await PrintAsync(page);
        _server.LoseAnswers = null;
        var changed = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Label()));
        ((TextItem)changed.Items[0]).Content = "NEU {Kunde} {Nr}";
        _server.ReplaceRevision(file, LabelFile.SerializeToUtf8(changed), "saved");
        await state.RefreshServerDocumentAsync();
        page.RefreshNow();
        Click(Tagged(page.ServerCard, ServerStrings.Server_LoadNewer));
        await Until(() => page.PrintButton.IsEnabled);
        Assert.Equal("NEU {Kunde} {Nr}", ((TextItem)state.Document.Items[0]).Content);
        await PrintAsync(page);
        Assert.Equal([old, file.Latest.Id], _prints.Jobs.Select(j => j.Order["expectedRevisionId"]!.GetValue<string>()));
        Assert.DoesNotContain(ServerStrings.Server_Print_Repeated, _notices[^1].Text);
        Assert.Equal(old, Assert.Single(state.ServerPrinting.Jobs()).Order!.ExpectedRevisionId);
        await Until(() => page.ServerJobsCard.IsVisible);
        // Nachfragen klärt den alten, ohne noch etwas zu drucken
        await ClickJobAsync(page, ServerStrings.Server_Print_Ask);
        await page.Running;
        await Until(() => !page.ServerJobsCard.IsVisible);
        Assert.Equal(2, _prints.Printed);
    });

    /// <summary>Ein älterer Server kennt die Angabe nicht und wiese den Auftrag ihretwegen zurück.</summary>
    [Fact]
    public void Ein_aelterer_Server_druckt_ohne_die_verlangte_Fassung()
    {
        WithPage(async (_, _, page, file) =>
        {
            await PrintAsync(page);
            Assert.Equal(file.Latest.Id, Assert.Single(_prints.Jobs).Order["expectedRevisionId"]!.GetValue<string>());
        });
        _prints.Jobs.Clear();
        _server.Files.Clear();
        _server.Features = [.. _server.Features.Except(["expectedRevision"])];
        WithPage(async (_, _, page, _) =>
        {
            await PrintAsync(page);
            Assert.Null(Assert.Single(_prints.Jobs).Order["expectedRevisionId"]);
        });
    }

    /// <summary>Die Setzerei druckt das erste Etikett einer Datei: Alle oder ein anderes sind gesperrt, mit Grund und einem Klick zum ersten.</summary>
    [Fact]
    public void Alle_Etiketten_einer_Datei_gehen_nicht_still_verkuerzt_an_den_Server() => UiSession.Run(async () =>
    {
        var document = LabelFile.Deserialize(System.Text.Encoding.UTF8.GetString(Label()));
        document.Labels[0].Name = "Karton";
        document.Labels.Add(new LabelDefinition { Name = "Palette", Setup = new LabelSetup { WidthMm = 100, HeightMm = 50 } });
        document.Labels[1].MainPage.Items.Add(new TextItem { Id = "zeile002", Name = "Zeile", Content = "Palette", X = 2, Y = 2 });
        var file = _server.Add("Versand/Satz.plakette", LabelFile.SerializeToUtf8(document));
        using var state = State();
        Assert.True(await state.OpenServerFileAsync(file.Id));
        var window = new MainWindow(state) { Width = 1400, Height = 1000 };
        window.Show();
        try
        {
            var page = await ShowAsync(window);
            page.ServerClickPause = TimeSpan.Zero;
            string reason = string.Format(ServerStrings.Server_Print_FirstLabelOnly, "Karton");
            foreach (int? choice in new int?[] { null, 1 })
            {
                page.ChooseLabel(choice);
                Choose(page, "Halle");
                Assert.Equal((reason, false), (page.ServerPrintBlocked?.Text, page.PrintButton.IsEnabled));
                Assert.Contains(reason, Texts(page.ServerCard));
                await page.PrintAsync();
                Assert.Empty(_prints.Jobs);
                // Auf einem Drucker dieses Computers geht es
                Choose(page, "Ablage");
                Assert.True(page.PrintButton.IsEnabled);
                Choose(page, "Halle");
                Click(Tagged(page.ServerCard, ServerStrings.Server_Print_FirstLabel));
                await Until(() => page.PrintButton.IsEnabled);
                Assert.False(page.AllLabels);
                Assert.Null(page.ServerPrintBlocked);
            }
            await PrintAsync(page);
            Assert.Equal(1, _prints.Printed);
        }
        finally { window.CloseDiscarding(); }
    });

    [Fact]
    public void Eine_andere_Schreibweise_der_Adresse_verbirgt_keinen_offenen_Auftrag() => WithPage(async (state, _, page, file) =>
    {
        _server.LoseAnswers = "print/jobs";
        await PrintAsync(page);
        Assert.Single(_prints.Jobs);
        _server.LoseAnswers = null;
        await Until(() => page.ServerJobsCard.IsVisible);
        // Dieselbe Setzerei unter einer anderen Adresse
        const string url = "https://etiketten.example:8443/";
        _server.SignIn(_secrets, url: url);
        state.UpdateSettings(s => s with { ServerUrl = url });
        Assert.True(await state.OpenServerFileAsync(file.Id));
        await Until(() => Entries(page).Any(e => e.Printer is not null));
        Choose(page, "Halle");
        await page.ReadServerJobsAsync();
        await Until(() => page.ServerJobsCard.IsVisible);
        Assert.Contains(page.ServerJobsCard.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text!.Contains("etiketten.example,") || t.Text.Contains("etiketten.example."));
        string? asked = null;
        page.ConfirmServerPrint = text => { asked = text; return Task.FromResult(false); };
        await Until(() => page.PrintButton.IsEnabled);
        await PrintAsync(page);
        Assert.Contains("etiketten.example", asked);
        Assert.Single(_prints.Jobs);
        // Bewusst noch einmal
        page.ConfirmServerPrint = _ => Task.FromResult(true);
        await PrintAsync(page);
        Assert.Equal(2, _prints.Jobs.Count);
        await Until(() => !page.ServerJobsCard.IsVisible);
    });

    [Fact]
    public void Doppelklick_druckt_einmal()
    {
        WithPage(async (_, _, page, _) =>
        {
            page.ServerClickPause = TimeSpan.FromMinutes(1);
            Click(page.PrintButton);
            Click(page.PrintButton);
            var running = page.Running;
            _ = page.PrintAsync();
            Assert.Same(running, page.Running);
            await running;
            // Auch wenn der Server schneller ist als der zweite Klick
            Dispatcher.UIThread.RunJobs();
            Click(page.PrintButton);
            await page.Running;
            Assert.Single(_prints.Jobs);

            page.ServerClickPause = TimeSpan.Zero;
            Click(page.PrintButton);
            await page.Running;
            Assert.Equal(2, _prints.Jobs.Select(j => j.Key).Distinct().Count());
        });
    }

    [Fact]
    public void Gedruckt_unklar_und_gescheitert_werden_getrennt_gemeldet()
    {
        WithPage(async (_, _, page, _) =>
        {
            _prints.NewState = "waiting";
            _prints.LaterState = "printed";
            await PrintAsync(page);
            Assert.Equal((NoticeKind.Success, ServerPrinting.Text(ServerStrings.Server_Print_Printed, Job(1))), _notices[^1]);

            _prints.LaterState = null;
            _prints.NewState = "failed";
            await PrintAsync(page);
            Assert.Equal((NoticeKind.Error, ServerPrinting.Text(ServerStrings.Server_Print_Failed, Job(1))), _notices[^1]);
            await Until(() => !page.ServerJobsCard.IsVisible);

            _prints.NewState = "unclear";
            await PrintAsync(page);
            string unclear = ServerPrinting.Text(ServerStrings.Server_Print_Unclear, Job(1));
            Assert.Equal((NoticeKind.Warning, unclear), _notices[^1]);
            // Bleibt stehen, bis jemand es gesehen hat; wiederholen lässt es sich nicht
            await Until(() => page.ServerJobsCard.IsVisible);
            Assert.Contains(unclear, Texts(page.ServerJobsCard));
            Assert.False(Offers(page.ServerJobsCard, ServerStrings.Server_Print_Ask));
            await ClickJobAsync(page, ServerStrings.Server_Print_Hide);
            await page.Running;
            await Until(() => !page.ServerJobsCard.IsVisible);
            Assert.Equal(3, _prints.Jobs.Count);
        });
    }

    [Fact]
    public void Ein_wartender_Auftrag_laesst_sich_ansehen_und_abbrechen()
    {
        WithPage(async (_, _, page, _) =>
        {
            _prints.NewState = "waiting";
            await PrintAsync(page);
            Assert.Equal((NoticeKind.Info, ServerPrinting.Text(ServerStrings.Server_Print_Waiting, Job(1))), _notices[^1]);
            await Until(() => page.ServerJobsCard.IsVisible);
            await ClickJobAsync(page, LibraryStrings.Library_Ui_Refresh);
            await page.Running;
            await page.ReadServerJobsAsync();
            await ClickJobAsync(page, ServerStrings.Server_Print_CancelJob);
            await page.Running;
            Assert.Equal((NoticeKind.Warning, ServerPrinting.Text(ServerStrings.Server_Print_Canceled, Job(1))), _notices[^1]);
            await Until(() => !page.ServerJobsCard.IsVisible);
            Assert.Equal("canceled", Assert.Single(_prints.Jobs).State);
        });
    }

    [Fact]
    public void Ohne_Antwort_fragt_auch_ein_neuer_Klick_nur_nach()
    {
        WithPage(async (_, _, page, _) =>
        {
            _server.LoseAnswers = "print/jobs";
            await PrintAsync(page);
            Assert.Equal(NoticeKind.Warning, _notices[^1].Kind);
            Assert.EndsWith(ServerPrinting.Text(ServerStrings.Server_Print_Open, Job(1)), _notices[^1].Text);
            await Until(() => page.ServerJobsCard.IsVisible);
            Assert.True(Offers(page.ServerJobsCard, ServerStrings.Server_Print_Ask));

            _server.LoseAnswers = null;
            await PrintAsync(page);
            Assert.EndsWith(ServerStrings.Server_Print_Repeated, _notices[^1].Text);
            Assert.Equal(1, _prints.Printed);
            await Until(() => !page.ServerJobsCard.IsVisible);
        });
    }

    [Fact]
    public void Nach_dem_Neustart_steht_der_offene_Auftrag_da_und_wird_nur_auf_Wunsch_nachgefragt()
    {
        WithPage(async (_, _, page, _) =>
        {
            _server.LoseAnswers = "print/jobs";
            await PrintAsync(page);
        });
        _server.LoseAnswers = null;
        int sends = Sends;
        _notices.Clear();
        UiSession.Run(async () =>
        {
            using var state = State();
            await state.StartServerAsync();
            Assert.Contains(_notices, n => n.Text.Contains(string.Format(ServerStrings.Server_Print_Notice, 1), StringComparison.Ordinal));
            var window = new MainWindow(state);
            window.Show();
            try
            {
                var page = await ShowAsync(window);
                await Until(() => page.ServerJobsCard.IsVisible);
                Assert.Equal((sends, 1), (Sends, _prints.Printed));
                await ClickJobAsync(page, ServerStrings.Server_Print_Ask);
                await page.Running;
                await Until(() => !page.ServerJobsCard.IsVisible);
                Assert.Equal((sends + 1, 1), (Sends, _prints.Printed));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Zu_alter_offener_Auftrag_wird_nur_nach_Rueckfrage_neu_gedruckt()
    {
        WithPage(async (_, _, page, _) =>
        {
            _server.LoseAnswers = "print/jobs";
            await PrintAsync(page);
            _server.LoseAnswers = null;
            // Gestern gemerkt
            var entry = Assert.Single(Directory.GetFiles(_temp.File(ServerPrinting.FolderName), "*.json", SearchOption.AllDirectories));
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(entry))!;
            json["createdAt"] = DateTimeOffset.UtcNow.AddHours(-25);
            File.WriteAllText(entry, json.ToJsonString());
            await page.ReadServerJobsAsync();
            await Until(() => page.ServerJobsCard.IsVisible && !Offers(page.ServerJobsCard, ServerStrings.Server_Print_Ask));

            string? asked = null;
            page.ConfirmServerPrint = text => { asked = text; return Task.FromResult(false); };
            await PrintAsync(page);
            Assert.NotNull(asked);
            Assert.Equal(1, _prints.Printed);
            page.ConfirmServerPrint = _ => Task.FromResult(true);
            await PrintAsync(page);
            Assert.Equal(2, _prints.Printed);
        });
    }

    [Fact]
    public void Abbrechen_und_Schliessen_waehrend_des_Sendens_lassen_den_Auftrag_offen()
    {
        WithPage(async (state, _, page, _) =>
        {
            var arrived = new TaskCompletionSource();
            _server.Before = async r =>
            {
                if (r.Path != "print/jobs") return;
                arrived.TrySetResult();
                await Task.Delay(300);
            };
            Click(page.PrintButton);
            await arrived.Task;
            Assert.True(page.IsBusy && page.CancelButton.IsVisible && !page.PrintButton.IsEnabled);
            await page.StopWorkAsync();
            Assert.Single(state.ServerPrinting.Jobs());
            Assert.EndsWith(ServerPrinting.Text(ServerStrings.Server_Print_Open, Job(1)), _notices[^1].Text);
        });
    }

    [Fact]
    public void Nur_unveraenderte_Vorlagen_vom_Server_sonst_Grund_und_naechster_Schritt()
    {
        WithPage(async (state, window, page, file) =>
        {
            // Eigene Änderungen
            Assert.True(await state.CheckOutServerAsync());
            ((TextItem)state.Document.Items[0]).Content = "Neu";
            state.MarkEdited();
            Dispatcher.UIThread.RunJobs();
            page.RefreshNow();
            Assert.False(page.PrintButton.IsEnabled);
            Assert.Equal(ServerStrings.Server_CheckIn_Menu, page.ServerPrintBlocked?.Button);
            Assert.Contains("Versand/Paket.plakette", page.ServerPrintBlocked!.Text);
            Assert.True(Offers(page.ServerCard, ServerStrings.Server_CheckIn_Menu));
            Assert.True(await state.SaveAsync());
            page.RefreshNow();
            Assert.False(page.PrintButton.IsEnabled);
            Assert.True(await state.CheckInServerAsync("fertig"));
            await Until(() => page.PrintButton.IsEnabled);

            // Neue Fassung von jemand anderem, erst beim Klick bemerkt
            _server.AddRevision(file, Label());
            await PrintAsync(page);
            Assert.Empty(_prints.Jobs);
            Assert.Equal(ServerStrings.Server_LoadNewer, page.ServerPrintBlocked?.Button);
            Click(Tagged(page.ServerCard, ServerStrings.Server_LoadNewer));
            await Until(() => page.PrintButton.IsEnabled);
            await PrintAsync(page);
            Assert.Equal("1.2", Assert.Single(_prints.Jobs).Order["revision"]!.GetValue<string>());

            // Etikett von diesem Computer
            File.WriteAllBytes(_temp.File("eigenes.plakette"), Label());
            Assert.True(await state.OpenPathAsync(_temp.File("eigenes.plakette")));
            Dispatcher.UIThread.RunJobs();
            page.RefreshNow();
            Assert.False(page.PrintButton.IsEnabled);
            Assert.Equal(ServerStrings.Server_Print_NotFromServer, page.ServerPrintBlocked?.Text);
            Click(Tagged(page.ServerCard, LibraryStrings.Library_Designer_OpenLibrary));
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.IsEffectivelyVisible && window.IsVisible && page.GetLogicalAncestors().Contains(window));
        });
    }

    [Fact]
    public void Freigegeben_waehrend_die_Seite_offen_ist_wird_von_selbst_druckbar()
    {
        _prints.FormRefused = () => FakeSetzerei.Error(HttpStatusCode.Conflict, "SET-3009", "Diese Fassung ist nicht freigegeben.");
        WithPage(async (state, _, page, file) =>
        {
            await Until(() => page.ServerPrintBlocked is not null);
            // Eine andere Vorlage: nichts gefragt
            int before = _server.Requests.Count(r => r.StartsWith("GET print/form", StringComparison.Ordinal));
            _prints.FormRefused = null;
            await state.ApplyServerChangesAsync([new() { Kind = "file", Id = "andere", Name = "Andere.plakette", Change = "published" }]);
            page.RefreshNow();
            Assert.NotNull(page.ServerPrintBlocked);
            Assert.Equal(before, _server.Requests.Count(r => r.StartsWith("GET print/form", StringComparison.Ordinal)));
            await state.ApplyServerChangesAsync([new() { Kind = "file", Id = file.Id, Name = file.Name, Change = "published" }]);
            await Until(() => page.ServerPrintBlocked is null);
        });
    }

    /// <summary>
    /// Freigeben gibt derselben Fassung eine neue Nummer. Hat die Seite noch mit der alten gefragt („Diese Fassung gibt es nicht“), fragt
    /// sie nach dem Abgleich mit der neuen noch einmal, statt gesperrt zu bleiben.
    /// </summary>
    [Fact]
    public void Eine_neue_Nummer_derselben_Fassung_wird_neu_gefragt()
    {
        _prints.FormRefused = () => FakeSetzerei.Error(HttpStatusCode.NotFound, "SET-2005", "Diese Fassung gibt es nicht.");
        WithPage(async (state, _, page, file) =>
        {
            await Until(() => page.ServerPrintBlocked?.Text == "Diese Fassung gibt es nicht.");
            _prints.FormRefused = null;
            file.Revisions[^1] = file.Latest with { Number = "7.0" };
            file.PublishedRevision = "7.0";
            file.Version++;
            Assert.True(await state.ServerDocuments.RefreshAsync(state.CurrentServerDocument!));
            Assert.Equal("7.0", state.CurrentServerDocument!.Info.Revision);
            // Die Sperre fällt schon, bevor die neue Anfrage beim Server ist
            await Until(() => _server.Requests.ToArray().Any(r => r.StartsWith("GET print/form", StringComparison.Ordinal) && r.Contains("revision=7.0", StringComparison.Ordinal)));
            await Until(() => page.ServerPrintBlocked is null);
        });
    }

    [Fact]
    public void Der_Grund_des_Servers_steht_vor_dem_Klick_da()
    {
        _prints.FormRefused = () => FakeSetzerei.Error(HttpStatusCode.Conflict, "SET-3009", "Diese Fassung ist nicht freigegeben.");
        WithPage(async (_, _, page, _) =>
        {
            await Until(() => page.ServerPrintBlocked is not null);
            Assert.Equal("Diese Fassung ist nicht freigegeben.", page.ServerPrintBlocked!.Text);
            Assert.False(page.PrintButton.IsEnabled);
            // Inzwischen freigegeben
            _prints.FormRefused = null;
            Click(Tagged(page.ServerCard, LibraryStrings.Library_Ui_Refresh));
            await Until(() => page.PrintButton.IsEnabled);
            // Was der Server beim Prüfen oder Drucken ablehnt, steht als Meldung da; nichts bleibt offen
            _prints.Refuse = _ => FakeSetzerei.Error(HttpStatusCode.UnprocessableEntity, "SET-1003", "Kunde ist gesperrt.");
            await PrintAsync(page);
            Assert.Equal((NoticeKind.Error, "Kunde ist gesperrt."), _notices[^1]);
            await Until(() => !page.ServerJobsCard.IsVisible);
        });
    }

    [Fact]
    public void Auftragsoptionen_ohne_Entsprechung_fallen_nicht_still_weg()
    {
        WithPage(async (_, _, page, _) =>
        {
            page.CopiesBox.Value = 2;
            page.JobControls.ToFile.IsChecked = true;
            page.JobControls.Sets.Value = 4;
            page.RefreshNow();
            Assert.Equal(ServerStrings.Server_Print_Options, page.ServerPrintBlocked?.Text);
            Click(page.PrintButton);
            await page.Running;
            Assert.Empty(_prints.Jobs);
            Click(Tagged(page.ServerCard, ServerStrings.Server_Print_OptionsReset));
            await Until(() => page.PrintButton.IsEnabled);
            await PrintAsync(page);
            Assert.Equal(2, _prints.Printed);
        });
    }

    [Fact]
    public void Die_Menge_einer_Datenbank_hier_geht_nicht_an_den_Server()
    {
        File.WriteAllText(_temp.File("artikel.csv"), "Nr;Name\n1;Schraube\n2;Mutter\n3;Scheibe\n");
        var document = new LabelDocument { Setup = { WidthMm = 50, HeightMm = 25 } };
        document.PrimaryLabel.Databases =
        [
            new DatabaseSource
            {
                Name = "Artikel", Kind = DatabaseKind.Csv, Connection = new DatabaseConnection { FilePath = _temp.File("artikel.csv") }, TextFile = new TextFileSettings { Delimiter = ";" },
                Tables = [new DatabaseTable { Fields = [new DatabaseField { Name = "Nr" }, new DatabaseField { Name = "Name" }] }],
            },
        ];
        document.Items.Add(new TextItem { Id = "zeile001", Name = "Zeile", Content = "{Artikel.Name}", X = 2, Y = 2 });
        var file = _server.Add("Lager/Artikel.plakette", LabelFile.SerializeToUtf8(document));
        UiSession.Run(async () =>
        {
            using var state = State();
            state.Databases.Synchronous = true;
            Assert.True(await state.OpenServerFileAsync(file.Id));
            var window = new MainWindow(state);
            window.Show();
            try
            {
                var page = await ShowAsync(window);
                page.RefreshNow();
                Assert.Equal((3, false), (page.Quantity, page.QuantityBox.IsEnabled));
                Choose(page, "Halle");
                Assert.Equal((1, true), (page.Quantity, page.QuantityBox.IsEnabled));
                Assert.False(page.SaveZplButton.IsEnabled);
                _prints.Records = 3;
                page.ConfirmServerPrint = _ => Task.FromResult(true);
                await PrintAsync(page);
                Assert.Equal((1, 3), (Assert.Single(_prints.Jobs).Order["quantity"]!.GetValue<int>(), _prints.Printed));
                // Zurück: hier zählen wieder die Datensätze von hier
                Choose(page, "Ablage");
                Assert.Equal(3, page.Quantity);
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Andere_Zahl_anderes_Material_und_grosse_Auftraege_fragen_vorher()
    {
        WithPage(async (state, _, page, _) =>
        {
            var asked = new List<string>();
            page.ConfirmServerPrint = text => { asked.Add(text); return Task.FromResult(false); };
            // Eine Datenquelle auf dem Server macht aus einem Etikett 37
            _prints.Records = 37;
            await PrintAsync(page);
            Assert.Equal(string.Format(ServerStrings.Server_Print_ConfirmCount, 37, "Halle"), Assert.Single(asked));
            _prints.Records = 1;
            _prints.Fits = false;
            await PrintAsync(page);
            Assert.Equal(string.Format(ServerStrings.Server_Print_NoFit, "Halle"), asked[^1]);
            _prints.Fits = true;
            state.UpdateSettings(s => s with { ConfirmPrintAbove = 10 });
            page.QuantityBox.Value = 11;
            await PrintAsync(page);
            Assert.Equal(3, asked.Count);
            Assert.Equal(0, Sends);
            page.ConfirmServerPrint = _ => Task.FromResult(true);
            _prints.Warnings = ["Barcode sehr\nklein."];
            await PrintAsync(page);
            Assert.Equal(11, _prints.Printed);
            Assert.EndsWith("Barcode sehr klein.", _notices[^1].Text);
        });
    }

    [Fact]
    public void Abgemeldet_oder_nicht_erreichbar_sagt_die_Gruppe_was_zu_tun_ist()
    {
        UiSession.Run(async () =>
        {
            using var state = State(signedIn: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                var page = await ShowAsync(window, loaded: false);
                await Until(() => Entries(page).Any(e => e.Label == ServerStrings.Server_Print_SignIn));
                Assert.Empty(_server.Requests);
                // Der eigene Drucker bleibt gewählt
                Assert.Equal("datei", page.SelectedPrinter?.Id);
                Choose(page, ServerStrings.Server_Print_SignIn);
                Assert.Equal(ServerStrings.Server_SignIn_Button, page.ServerPrintBlocked?.Button);
                Assert.False(page.PrintButton.IsEnabled);

                // Angemeldet: Drucker stehen da, gewählt ist noch keiner – auch nicht heimlich der eigene
                await state.Server.SignInAsync(_ => Task.CompletedTask);
                await Until(() => Entries(page).Any(e => e.Printer is not null));
                Assert.Null(page.PrinterBox.SelectedItem);
                Assert.False(page.PrintButton.IsEnabled);

                // Ohne Netz: ein Versuch, dann erst wieder auf Wunsch
                _server.Offline = true;
                window.ShowPage("designer");
                window.ShowPage("drucken");
                await Until(() => Entries(page).Any(e => e.Label == ServerStrings.Server_Print_Unavailable));
                Assert.Equal(LibraryStrings.Library_Ui_Refresh, page.ServerPrintBlocked?.Button);
                await Task.Delay(100);
                Dispatcher.UIThread.RunJobs();
                int requests = _server.Requests.Count;
                await Task.Delay(100);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(requests, _server.Requests.Count);
                _server.Offline = false;
                Click(Tagged(page.ServerCard, LibraryStrings.Library_Ui_Refresh));
                await Until(() => Entries(page).Any(e => e.Printer is not null));
            }
            finally { window.CloseDiscarding(); }
        });
    }

    [Fact]
    public void Ist_der_gewaehlte_Drucker_weg_wird_kein_anderer_untergeschoben()
    {
        WithPage(async (_, window, page, _) =>
        {
            _prints.Printers.RemoveAt(0);
            window.ShowPage("designer");
            window.ShowPage("drucken");
            await Until(() => Entries(page).Count == 1);
            Assert.Null(page.PrinterBox.SelectedItem);
            Assert.False(page.PrintButton.IsEnabled);
        });
    }

    [Fact]
    public void In_der_einfachen_Ansicht_druckt_es_genauso()
    {
        WithPage(async (state, _, page, _) =>
        {
            state.UpdateSettings(s => s with { ViewMode = Core.Settings.ViewMode.Simple });
            Dispatcher.UIThread.RunJobs();
            page.RefreshNow();
            Assert.True(page.SimpleViewActive);
            Assert.True(page.PrinterBox.IsVisible && page.ServerCard.IsVisible && !page.JobHost.IsVisible);
            await PrintAsync(page);
            Assert.Equal(1, _prints.Printed);
            Choose(page, "Ablage");
            Assert.False(page.JobHost.IsVisible);
        });
    }
}
