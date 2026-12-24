// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Rendering.Images;
using Plakette.Tests.TestSupport;
using Plakette.Tests.Ui;

namespace Plakette.Tests.Designer;

/// <summary>Wiederherstellung nach einem Absturz: mehrere Plakette zugleich, Name und Ordner des Etiketts, Dateien bis 1.6.0.</summary>
public sealed class AppStateRecoveryTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly List<AppState> _running = [];

    public void Dispose()
    {
        foreach (var state in _running) state.Dispose();
        _temp.Dispose();
    }

    private string Folder => _temp.File("Wiederherstellung");

    /// <summary>Ein Plakette mit denselben Einstellungen; <paramref name="open"/> = Datei aus der Befehlszeile.</summary>
    private AppState Start(string? open = null)
    {
        var state = AppState.OpenWith(_temp.File("einstellungen.json"));
        _running.Add(state);
        if (open is not null) state.OpenOnStart(open);
        state.EnableRecovery(Folder, startTimer: false);
        return state;
    }

    private static void Edit(AppState state, string content)
    {
        state.Document.Items.Add(new TextItem { Content = content });
        state.MarkEdited();
    }

    private string[] Copies() => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "reiter-*.plakette", SearchOption.AllDirectories).Order().ToArray() : [];

    private static string Text(AppState state) => string.Join("|", state.Document.Items.OfType<TextItem>().Select(t => t.Content));

    [Fact]
    public void Zweites_Plakette_fasst_die_Sicherungen_des_ersten_nicht_an()
    {
        var a = Start();
        Edit(a, "Arbeit in A");
        Assert.Equal(1, a.SaveRecovery());
        var copy = Assert.Single(Copies());

        var b = Start();
        Assert.Null(b.StartupProblem);
        Assert.False(b.AnyDirty);
        Assert.Empty(b.Document.Items);
        Assert.Equal(0, b.SaveRecovery());
        Assert.Equal([copy], Copies());
        Edit(b, "Arbeit in B");
        Assert.Equal(1, b.SaveRecovery());
        Assert.Equal(2, Copies().Length);
        b.ClearRecovery();
        Assert.Equal([copy], Copies());
        Assert.Equal(1, a.SaveRecovery());
        Assert.Equal([copy], Copies());
        a.ClearRecovery();
        Assert.Empty(Directory.GetFileSystemEntries(Folder)); // auch keine leeren Ordner
    }

    [Fact]
    public void Nach_einem_Absturz_uebernimmt_genau_ein_Start_die_Sicherungen()
    {
        var a = Start();
        Edit(a, "Arbeit in A");
        a.SaveRecovery();
        a.Dispose(); // ohne ordentliches Ende: nur die Sperre ist frei

        var b = Start();
        Assert.Equal("Arbeit in A", Text(b));
        Assert.True(b.IsDirty);
        Assert.Null(b.DocumentPath);
        Assert.Contains("1", b.StartupProblem);
        // Bis zum nächsten Takt darf nichts verloren gehen: Die Sicherung liegt weiter da, gesperrt für andere
        Assert.Single(Copies());
        var c = Start();
        Assert.Null(c.StartupProblem);
        Assert.False(c.AnyDirty);
        Assert.Equal(1, b.SaveRecovery());
        Assert.Single(Copies());

        b.Dispose();
        var d = Start();
        Assert.Equal("Arbeit in A", Text(d));
        d.ClearRecovery();
        Assert.Empty(Copies());
    }

    [Fact]
    public void Sicherungen_bis_1_6_0_direkt_im_Ordner_werden_einmal_uebernommen()
    {
        Directory.CreateDirectory(Folder);
        var document = new LabelDocument();
        document.Items.Add(new TextItem { Content = "aus 1.6.0" });
        LabelFile.Save(document, _temp.File("Wiederherstellung", "reiter-0123456789abcdef0123456789abcdef.plakette"));

        var a = Start();
        Assert.Equal("aus 1.6.0", Text(a));
        Assert.True(a.IsDirty);
        Assert.Empty(Directory.GetFiles(Folder));
        Assert.Null(Start().StartupProblem);
        a.ClearRecovery();
        Assert.Empty(Copies());
    }

    /// <summary>Ein gespeichertes Etikett mit Bild und Datenbank neben der Datei, danach geändert und gesichert, dann der Absturz.</summary>
    private string CrashWithFile()
    {
        Directory.CreateDirectory(_temp.File("etiketten"));
        File.WriteAllBytes(_temp.File("etiketten", "logo.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        File.WriteAllText(_temp.File("etiketten", "artikel.csv"), "A\n1\n");
        string path = _temp.File("etiketten", "e.plakette");
        var a = Start();
        a.Document.Items.Add(new ImageItem { Path = "logo.png" });
        a.Document.PrimaryLabel.Databases.Add(new DatabaseSource { Name = "D", Connection = new DatabaseConnection { FilePath = "artikel.csv" } });
        Assert.True(a.SaveTo(path));
        Edit(a, "ungespeichert");
        a.SaveRecovery();
        a.Dispose();
        return path;
    }

    [Fact]
    public void Wiederhergestelltes_Etikett_behaelt_Namen_und_Ordner_seiner_Datei()
    {
        string path = CrashWithFile();
        var b = Start();
        Assert.Equal("ungespeichert", Text(b));
        Assert.True(b.IsDirty);
        Assert.Equal(path, b.DocumentPath);
        Assert.Equal(_temp.File("etiketten"), LabelImages.BaseDirectory(b.Document));
        Assert.Equal("logo.png", Assert.IsType<ImageItem>(b.Document.Items[0]).Path);
        Assert.Equal("artikel.csv", b.Document.PrimaryLabel.Databases[0].Connection!.FilePath);
        // Speichern schreibt wieder in die eigene Datei
        Assert.True(b.SaveTo(b.DocumentPath!));
        Assert.Equal(2, LabelFile.Load(path).Items.Count);
        b.SaveRecovery();
        Assert.Empty(Copies());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fehlt_die_Datei_oder_ist_sie_neuer_oeffnet_die_Sicherung_ohne_Namen(bool missing)
    {
        string path = CrashWithFile();
        if (missing) File.Delete(path);
        else File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5)); // jemand hat sie nach dem Absturz geändert

        var b = Start();
        Assert.Equal("ungespeichert", Text(b));
        Assert.Null(b.DocumentPath); // Speichern fragt nach einem Namen
        Assert.True(b.IsDirty);
        Assert.Equal(_temp.File("etiketten"), LabelImages.BaseDirectory(b.Document));
        Assert.Equal(_temp.File("etiketten", "artikel.csv"), b.Document.PrimaryLabel.Databases[0].Connection!.FilePath);
        // Rückgängig ersetzt das Dokument; der Ordner für relative Bilder bleibt
        b.ReplaceDocument(LabelFile.Deserialize(LabelFile.Serialize(b.Document)));
        Assert.Equal(_temp.File("etiketten"), LabelImages.BaseDirectory(b.Document));

        // An einem anderen Ort gespeichert zeigt alles weiter auf dieselben Dateien
        Directory.CreateDirectory(_temp.File("anders"));
        Assert.True(b.SaveTo(_temp.File("anders", "neu.plakette")));
        Assert.Equal(_temp.File("etiketten", "logo.png"), Assert.IsType<ImageItem>(b.Document.Items[0]).Path);
        Assert.Equal(_temp.File("etiketten", "artikel.csv"), b.Document.PrimaryLabel.Databases[0].Connection!.FilePath);
    }

    [Fact]
    public void Oeffnet_der_Start_schon_dieselbe_Datei_ersetzt_die_Sicherung_diesen_Reiter()
    {
        string path = CrashWithFile();
        var b = Start(open: path);
        Assert.Single(b.Tabs);
        Assert.Equal(path, b.DocumentPath);
        Assert.Equal("ungespeichert", Text(b));
        Assert.True(b.IsDirty);
        b.Dispose();

        // Eine andere Datei behält ihren Reiter
        File.Copy(path, _temp.File("etiketten", "zweite.plakette"));
        var c = Start(open: _temp.File("etiketten", "zweite.plakette"));
        Assert.Equal(2, c.Tabs.Count);
        Assert.Equal(path, c.DocumentPath);
    }

    /// <summary>
    /// Vor dem Absturz gedruckte Nummern bleiben vergeben, auch wenn das Etikett keine Datei hat oder ohne ihren Namen aufgeht, und auch nach
    /// einem zweiten Absturz.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gemerkte_Zaehler_zaehlen_nach_einem_Absturz_weiter(bool changedSince)
    {
        // Auf dem UI-Thread: Ein Druck sichert den Zählerstand über Dispatcher.UIThread. Außerhalb der Sitzung entstünde der
        // Dispatcher auf dem Thread dieses Tests, und alle Oberflächentests desselben Laufs scheiterten.
        UiSession.Run(() =>
        {
            static string Print(AppState state)
            {
                var job = DataJob.Prepare(state.Document, 1, 1, new Dictionary<string, string>(), new Dictionary<string, long>(), new FixedClock(DateTimeOffset.Now),
                    new DataJobOptions { LabelFilePath = state.DocumentPath, Unsaved = state.ActiveTab.Counters }, reserve: true);
                job.Complete();
                return job.Engine.Resolve(0).Values["Nr"];
            }
            var path = _temp.File("Etikett.plakette");
            var a = Start();
            a.Document.Variables.Add(new CounterVariable { Name = "Nr", Start = 100, RememberLastValue = true });
            if (changedSince) Assert.True(a.SaveTo(path));
            Edit(a, "{Nr}");
            Assert.Equal(["100", "101"], new[] { Print(a), Print(a) });
            a.SaveRecovery();
            a.Dispose();
            if (changedSince) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

            var b = Start();
            Assert.Null(b.DocumentPath);
            Assert.Equal("102", Print(b));
            b.SaveRecovery();
            b.Dispose();

            var c = Start();
            Assert.Equal("103", Print(c));
            Assert.True(c.SaveTo(_temp.File("Neu.plakette")));
            Assert.Equal("104", Print(c));
            c.SaveRecovery();
            c.ClearRecovery();
            Assert.Empty(Directory.GetFileSystemEntries(Folder));
        });
    }
}
