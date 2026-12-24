// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Plakette.Core.Extensibility;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Extensibility;

/// <summary>Erweiterungspunkte: Module aus dem Programmordner, Import mit Bericht, Stapel-Umwandlung, geheime Werte.</summary>
public sealed class ModuleTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder(string name) => Directory.CreateDirectory(_temp.File(name)).FullName;

    private static ModuleCatalog LoadSample()
    {
        var catalog = new ModuleCatalog();
        catalog.LoadFrom(AppContext.BaseDirectory);
        return catalog;
    }

    [Fact]
    public void Modul_aus_dem_Programmordner_meldet_seinen_Importer_an()
    {
        var catalog = LoadSample();

        Assert.Contains("Plakette.Import.Sample", catalog.Modules);
        Assert.Empty(catalog.Problems);
        var importer = Assert.Single(catalog.Importers);
        Assert.Equal("sample", importer.Id);
        Assert.Equal([".sample"], importer.Extensions);
        // Eigener Ladekontext, aber dieselben Schnittstellen wie die App
        Assert.NotEqual(System.Runtime.Loader.AssemblyLoadContext.Default, System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(importer.GetType().Assembly));
        Assert.Same(typeof(ILabelImporter).Assembly, importer.GetType().GetInterfaces().First(i => i == typeof(ILabelImporter)).Assembly);
    }

    [Fact]
    public void Import_liefert_Dokument_und_Bericht()
    {
        var catalog = LoadSample();
        var path = _temp.File("alt.sample");
        File.WriteAllText(path, "SAMPLE\ntext:Hallo\nfont:Arial\nscript:x\n");

        var result = LabelImport.ImportFile(catalog, path, new ImportOptions(), CancellationToken.None);

        Assert.Equal("Hallo", Assert.IsType<TextItem>(Assert.Single(result.Document.Items)).Content);
        Assert.Equal("alt.sample", result.Document.PrimaryLabel.OriginalFileName);
        Assert.Equal((1, 1, 1), (result.Report.Count(ImportOutcome.Taken), result.Report.Count(ImportOutcome.Approximated), result.Report.Count(ImportOutcome.Missing)));
        var importer = catalog.Importers[0];
        var lines = result.Report.Entries.Select(e => ImportReport.Describe(e, importer.Messages, CultureInfo.GetCultureInfo("de-DE"))).ToList();
        Assert.Equal(["Übernommen – Zeile 2: text", "Angenähert – Zeile 3: Schrift Arial durch Inter ersetzt", "Nicht übernommen – Zeile 4: Skript nicht übernommen"], lines);
        // Ohne Übersetzung des Importers: Code und Werte
        Assert.Equal("Angenähert – Zeile 3: font.substituted (Arial, Inter)", ImportReport.Describe(result.Report.Entries[1], null));
    }

    [Fact]
    public void Ohne_passendes_Modul_eine_klare_Meldung()
    {
        var catalog = LoadSample();
        var wrong = _temp.File("fremd.sample");
        File.WriteAllText(wrong, "ANDERS");
        var ex = Assert.Throws<LabelImportException>(() => LabelImport.ImportFile(catalog, wrong, new ImportOptions(), CancellationToken.None));
        Assert.StartsWith("„fremd.sample“ hat eine bekannte Endung, aber", ex.Message);
        Assert.False(LabelImport.HasImporterFor(catalog, "x.fremd"));

        var big = _temp.File("gross.sample");
        File.WriteAllText(big, "SAMPLE\n" + new string('x', 2000));
        var tooLarge = Assert.Throws<LabelImportException>(() => LabelImport.ImportFile(catalog, big, new ImportOptions { MaxInputBytes = 1000 }, CancellationToken.None));
        Assert.StartsWith("„gross.sample“ ist größer als", tooLarge.Message);
    }

    /// <summary>Ein Importer mit einem Programmfehler.</summary>
    private sealed class BrokenImporter(Exception error) : ILabelImporter
    {
        public string Id => "broken";
        public string DisplayName => "Broken";
        public IReadOnlyList<string> Extensions => [".kaputt"];
        public IImportMessages? Messages => null;
        public bool CanImport(string fileName, ReadOnlySpan<byte> header) => true;
        public ImportResult Import(Stream input, string sourceName, ImportOptions options, CancellationToken cancellationToken) => throw error;
    }

    [Fact]
    public void Programmfehler_eines_Importers_wird_uebersetzt_gemeldet_ohne_seine_Meldung()
    {
        var path = _temp.File("alt.kaputt");
        File.WriteAllText(path, "x");
        ImportResult Import(Exception error)
        {
            var catalog = new ModuleCatalog();
            catalog.AddImporter(new BrokenImporter(error));
            return LabelImport.ImportFile(catalog, path, new ImportOptions(), CancellationToken.None);
        }

        var ex = Assert.Throws<LabelImportException>(() => Import(new IndexOutOfRangeException("Kennwort geheim")));
        Assert.Equal("„alt.kaputt“ ließ sich nicht importieren: IndexOutOfRangeException", ex.Message);
        Assert.Null(ex.InnerException);
        // Übersetzte Meldungen, Abbruch und Speichermangel bleiben, was sie sind
        var known = new LabelImportException("Kein Etikett");
        Assert.Same(known, Assert.Throws<LabelImportException>(() => Import(known)));
        Assert.Throws<OperationCanceledException>(() => Import(new OperationCanceledException()));
        Assert.Equal("Etikett zu neu", Assert.Throws<LabelImportException>(() => Import(new LabelFileException("Etikett zu neu"))).Message);
    }

    [Fact]
    public void Geheimer_Wert_erreicht_nur_das_Modul()
    {
        var catalog = LoadSample();
        var path = _temp.File("zu.sample");
        File.WriteAllText(path, "SAMPLE\nlocked\ntext:frei\n");
        var store = new MemorySecretStore();

        Assert.Throws<LabelImportException>(() => LabelImport.ImportFile(catalog, path, new ImportOptions { Secrets = store }, CancellationToken.None));
        store.Set("sample", "key", "geheim");
        Assert.True(store.Contains("SAMPLE", "KEY"));
        var result = LabelImport.ImportFile(catalog, path, new ImportOptions { Secrets = store }, CancellationToken.None);
        Assert.Single(result.Document.Items);
        Assert.DoesNotContain("geheim", LabelFile.Serialize(result.Document), StringComparison.Ordinal);
        Assert.DoesNotContain(result.Report.Entries, e => e.Arguments.Contains("geheim"));

        using var secret = store.Get("sample", "key")!;
        Assert.Equal("***", secret.ToString());
        Assert.Equal(6, secret.Length);
        store.Remove("sample", "key");
        Assert.Null(store.Get("sample", "key"));
    }

    [Fact]
    public void Stapel_Umwandlung_eines_Ordners()
    {
        var catalog = LoadSample();
        var input = Folder("ein");
        Directory.CreateDirectory(Path.Combine(input, "unter"));
        File.WriteAllText(Path.Combine(input, "a.sample"), "SAMPLE\ntext:A\n");
        File.WriteAllText(Path.Combine(input, "unter", "b.sample"), "SAMPLE\ntext:B\n");
        File.WriteAllText(Path.Combine(input, "kaputt.sample"), "NICHTS\n");
        File.WriteAllText(Path.Combine(input, "ignoriert.txt"), "x");
        var output = Folder("aus");

        var results = LabelImport.ConvertFolder(catalog, input, output, new ImportOptions(), recursive: true, overwrite: false, CancellationToken.None);

        Assert.Equal(3, results.Count);
        Assert.Equal(2, results.Count(r => r.Error is null));
        Assert.Equal("B", LabelFile.Load(Path.Combine(output, "unter", "b.plakette")).Items.OfType<TextItem>().Single().Content);
        // UX-011: bekannte Endung, falscher Inhalt – die Meldung nennt den Inhalt als Ursache
        Assert.Contains(results, r => r.Error is { } e && e.StartsWith("„kaputt.sample“ hat eine bekannte Endung", StringComparison.Ordinal) && r.Skipped == BatchSkip.None);

        var again = LabelImport.ConvertFolder(catalog, input, output, new ImportOptions(), recursive: true, overwrite: false, CancellationToken.None);
        Assert.Contains(again, r => r.Error == "„a.plakette“ gibt es schon; nicht überschrieben." && r.Skipped == BatchSkip.TargetExists);
    }

    [Fact]
    public void Kaputte_Module_werden_gemeldet_statt_zu_werfen()
    {
        var folder = Folder("module");
        File.WriteAllText(Path.Combine(folder, "Plakette.Import.Kaputt.dll"), "keine DLL");
        File.Copy(typeof(ModuleTests).Assembly.Location, Path.Combine(folder, "Plakette.Export.Leer.dll"));

        var catalog = new ModuleCatalog();
        catalog.LoadFrom(folder);

        Assert.Empty(catalog.Modules);
        Assert.Equal(2, catalog.Problems.Count);
        Assert.Contains(catalog.Problems, p => p.Message.StartsWith("Das Modul „Plakette.Import.Kaputt.dll“ ließ sich nicht laden", StringComparison.Ordinal));
        Assert.Contains(catalog.Problems, p => p.Message == "„Plakette.Export.Leer.dll“ enthält kein Plakette-Modul.");
        // Ein fehlender Ordner ist kein Fehler
        new ModuleCatalog().LoadFrom(Path.Combine(folder, "fehlt"));
    }

    [Fact]
    public void Katalog_ersetzt_Kennungen_und_findet_Exporter()
    {
        var catalog = new ModuleCatalog();
        var exporter = new NullExporter();
        catalog.AddExporter(new NullExporter());
        catalog.AddExporter(exporter);
        Assert.Same(exporter, Assert.Single(catalog.Exporters));
        Assert.Same(exporter, catalog.FindExporter("etikett.NUL"));
        Assert.Null(catalog.FindExporter("etikett.pdf"));

        PlaketteModules.Use(catalog);
        Assert.Same(catalog, PlaketteModules.Current);
    }

    private sealed class NullExporter : ILabelExporter
    {
        public string Id => "null";
        public string DisplayName => "Null";
        public IReadOnlyList<string> Extensions { get; } = [".nul"];

        public ExportResult Export(LabelDocument document, Stream output, ExportOptions options, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(LabelFile.Serialize(document));
            output.Write(bytes);
            return new ExportResult(bytes.Length, []);
        }
    }
}
