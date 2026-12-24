// SPDX-License-Identifier: MIT
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Designer;

/// <summary>Speichern und „Speichern unter“ des offenen Etiketts: Pfade zu Dateien daneben, auch nach einem Fehlschlag.</summary>
public sealed class AppStateSaveTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly AppState _state;

    public AppStateSaveTests() => _state = AppState.OpenWith(_temp.File("einstellungen.json"));

    public void Dispose()
    {
        _state.Dispose();
        _temp.Dispose();
    }

    private string? Database => _state.Document.PrimaryLabel.Databases[0].Connection!.FilePath;

    private void AddDatabase(string path)
    {
        File.WriteAllText(path, "A\n1\n");
        _state.Document.PrimaryLabel.Databases.Add(new DatabaseSource { Name = "D", Connection = new DatabaseConnection { FilePath = path } });
        _state.MarkEdited();
    }

    /// <summary>Ein Ziel, in das kein System schreibt: ein Ordner mit dem Namen der Datei.</summary>
    private string Blocked(params string[] parts)
    {
        Directory.CreateDirectory(_temp.File(parts));
        return _temp.File(parts);
    }

    [Fact]
    public void Gescheitertes_erstes_Speichern_laesst_Datenbankpfade_absolut()
    {
        AddDatabase(_temp.File("artikel.csv"));
        string? problem = null;
        _state.Notice += (kind, text) => problem = kind == NoticeKind.Error ? text : problem;
        Assert.False(_state.SaveTo(Blocked("ziel.plakette")));
        Assert.NotNull(problem);
        Assert.Null(_state.DocumentPath);
        Assert.True(_state.IsDirty);
        Assert.Equal(_temp.File("artikel.csv"), Database);

        // Der zweite Versuch in einen anderen Ordner verweist weiter auf die vorhandene Datei
        Directory.CreateDirectory(_temp.File("anders"));
        Assert.True(_state.SaveTo(_temp.File("anders", "ziel.plakette")));
        Assert.Equal(_temp.File("artikel.csv"), Database);
        Assert.Equal(_temp.File("artikel.csv"), LabelFile.Load(_temp.File("anders", "ziel.plakette")).PrimaryLabel.Databases[0].Connection!.FilePath);
    }

    [Fact]
    public void Gescheitertes_Speichern_unter_laesst_das_offene_Etikett_unberuehrt()
    {
        AddDatabase(_temp.File("artikel.csv"));
        _state.Document.Items.Add(new ImageItem { Path = "logo.png" });
        Assert.True(_state.SaveTo(_temp.File("e.plakette")));
        Assert.Equal("artikel.csv", Database);

        var document = _state.Document;
        string before = LabelFile.Serialize(document);
        Assert.False(_state.SaveTo(Blocked("anders", "ziel.plakette")));
        Assert.Same(document, _state.Document); // der Designer behält Auswahl und Rückgängig
        Assert.Equal(before, LabelFile.Serialize(document));
        Assert.Equal(_temp.File("e.plakette"), _state.DocumentPath);
        Assert.False(_state.IsDirty);

        // Gelingt es, gelten Datei und offenes Etikett gleich, und das Dokument bleibt dasselbe
        Assert.True(_state.SaveTo(_temp.File("anders", "neu.plakette")));
        Assert.Same(document, _state.Document);
        Assert.Equal("../artikel.csv", Database);
        Assert.Equal(_temp.File("logo.png"), Assert.IsType<ImageItem>(document.Items[0]).Path);
        Assert.Equal(LabelFile.Serialize(document), File.ReadAllText(_temp.File("anders", "neu.plakette")));
    }

    [Fact]
    public void Gespeichert_wird_genau_das_offene_Etikett()
    {
        var complete = TestDocuments.Complete();
        complete.Protection = null; // gesperrt ließe es sich nicht speichern
        _state.ReplaceDocument(complete);
        Assert.NotEmpty(_state.Document.PrimaryLabel.Databases);
        Assert.True(_state.SaveTo(_temp.File("alles.plakette")));
        Assert.Equal(LabelFile.Serialize(_state.Document), File.ReadAllText(_temp.File("alles.plakette")));
    }
}
