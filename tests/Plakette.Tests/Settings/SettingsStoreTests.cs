// SPDX-License-Identifier: MIT
using System.Reflection;
using System.Text.Json;
using Plakette.Core.Printing;
using Plakette.Core.Settings;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Settings;

/// <summary>Einstellungsdatei: Rundlauf, tolerantes Lesen, kaputte Dateien, Normalisierung, atomares Speichern.</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private string FilePath => _temp.File("einstellungen.json");

    public void Dispose() => _temp.Dispose();

    private PlaketteSettings LoadJson(string json, out string? problem)
    {
        File.WriteAllText(FilePath, json);
        return SettingsStore.Load(FilePath, out problem);
    }

    /// <summary>Einstellungen, in denen jedes Feld vom Standard abweicht.</summary>
    internal static PlaketteSettings AllDifferent() => new()
    {
        Language = "fr",
        Unit = MeasureUnit.Inch,
        GridMm = 2.5,
        ShowGrid = false,
        SnapToGrid = false,
        Printers =
        [
            new PrinterDefinition("p1", "Lager 300 dpi", PrinterKind.Network, "10.0.0.7:9100", 300),
            new PrinterDefinition("p2", "Büro", PrinterKind.System, "Etiketten 203 dpi"),
        ],
        DefaultPrinterId = "p2",
        RecentFiles = [Path.Combine(Path.GetTempPath(), "Grüße.plakette"), Path.Combine(Path.GetTempPath(), "b.plakette")],
        LastFolder = Path.GetTempPath(),
        OpenLastOnStart = true,
        DefaultPrinterFont = "D",
        PrinterFontsOnly = true,
        CheckPrinterStatus = false,
        SystemFonts = SystemFontsMode.NeverHide,
        GlobalVariablesPath = "/srv/gemeinsam/globale.json",
        // B18 Optionen
        LabelsFolder = Path.Combine(Path.GetTempPath(), "Etiketten"),
        PicturesFolder = Path.Combine(Path.GetTempPath(), "Bilder"),
        DatabaseFolder = Path.Combine(Path.GetTempPath(), "Daten"),
        FormsFolder = Path.Combine(Path.GetTempPath(), "Formulare"),
        RecentFolders = [Path.GetTempPath(), Path.Combine(Path.GetTempPath(), "Grüße")],
        Theme = ThemePreference.Dark,
        Accent = AccentPreference.Plakette,
        NewTextFont = Core.Model.TextFont.Graphic,
        NewTextFontFamily = "DejaVu Sans",
        NewTextHeightMm = 6.5,
        NewTextBold = true,
        NewTextItalic = true,
        NewLineThicknessMm = 1.25,
        NewLineStyle = Core.Model.LineStyle.Dashed,
        NewLineColor = "#FF0000",
        NewRectangleThicknessMm = 2,
        NewRectangleOutlineStyle = Core.Model.LineStyle.Dotted,
        NewRectangleFillStyle = Core.Model.FillStyle.Gray50,
        NewRectangleLineColor = "#00FF00",
        NewRectangleFillColor = "#0000FF",
        NewRectangleRounding = 4,
        NewEllipseThicknessMm = 0.3,
        NewEllipseOutlineStyle = Core.Model.LineStyle.DashDot,
        NewEllipseFillStyle = Core.Model.FillStyle.Solid,
        NewEllipseLineColor = "#112233",
        NewEllipseFillColor = "#445566",
        RememberLastStyle = false,
        NewLabelWidthMm = 57,
        NewLabelHeightMm = 32,
        NewLabelDpi = 300,
        VariablePrefix = "Var",
        GridYMm = 2,
        GridOffsetXMm = 1.5,
        GridOffsetYMm = 0.5,
        SnapToObjects = false,
        RubberBand = RubberBandMode.Touching,
        ShowNameMarker = true,
        ShowPrinterElementMarker = false,
        ShowDataSourceMarker = false,
        ShowCounterMarker = false,
        ShowLockedMarker = false,
        ShowEventsMarker = false,
        ShowToolboxLabels = false,
        NewLabelPrinterId = "p1",
        PrinterSettingsSource = PrinterSettingsSource.Printer,
        PreviewMaxPages = 50,
        ShowThumbnails = false,
        ShowStartPage = false,
        OpenInNewWindow = true,
        SingleInstance = true,
        FirstRunDone = true,
        CheckForUpdates = true,
        UpdateFeedUrl = "https://example.org/plakette/version.json",
        ConfirmRemovePrinter = false,
        ConfirmPrintAbove = 0,
        AllowStoreInPrinter = false,
        AllowUnprotectedSecrets = false,
        DisabledFeatures = ["object.rfid", "print.store"],
        Links = new Dictionary<string, string> { ["Support"] = "https://example.org/support" },
        MainWindow = new WindowPlacement { X = 10, Y = 20, Width = 1200, Height = 800, Maximized = true },
        Panels = new Dictionary<string, double> { ["designer.left"] = 200, ["designer.objects"] = 0.5 },
        ProxyAddress = "http://proxy.example:8080",
        ProxyUser = "etiketten",
        ShowPrintArea = false,
        Guides = [new FileGuides { File = "C:/etiketten/a.plakette", Horizontal = [5, 12.5], Vertical = [20] }],
        SecretNames = new Dictionary<string, string> { ["database/erp:0123456789abcdef"] = "SQL Server · Server: db1 · Benutzer: anna" },
        // B17
        AllowedPrinters = ["Lager*"],
        BlockedPrinters = ["*Test*"],
        DiscoveryMdns = true,
        DiscoverySnmp = true,
        SnmpCommunity = "lesen",
        // B11
        CompanyStockCatalog = @"\server\plakette\katalog.json",
        UserStockCatalog = "eigen.json",
        ShowZplView = true,
        ShowLabelCheck = false,
        CheckBeforePrint = false,
        // B14
        OperatorMode = Core.Library.OperatorMode.PrintOnly,
        LibraryFolders = [@"\serverorlagen"],
        LibraryUserName = "Anna",
        LibraryRequireCheckOut = false,
        Production = new Core.Production.ProductionSettings
        {
            LogEnabled = false,
            StoreValues = false,
            ApprovalLock = true,
            ReadOnly = true,
            Hotfolders = [new Core.Production.HotfolderDefinition { Name = "ERP", Folder = "/srv/erp", Format = Core.Production.CommandFileFormat.Csv }],
            Api = new Core.Production.PrintApiSettings { Enabled = true, Binding = Core.Production.ApiBinding.Lan, Port = 9400 },
        },
        FormGridX = 5,
        FormGridY = 20,
        FormFontName = "Arial",
        FormActionsStartPrograms = Plakette.Core.Forms.FormActionPermission.Deny,
        FormActionsWriteFiles = Plakette.Core.Forms.FormActionPermission.Allow,
        FormActionsNetwork = Plakette.Core.Forms.FormActionPermission.Deny,
        FormActionsPrinter = Plakette.Core.Forms.FormActionPermission.Allow,
        FormActionsDevices = Plakette.Core.Forms.FormActionPermission.Deny,
        FormActionsDatabases = Plakette.Core.Forms.FormActionPermission.Allow,
        PrintStationFolder = Path.Combine(Path.GetTempPath(), "Freigegeben"),
        RemoteFiles = Plakette.Core.Security.RemoteFileAccess.Deny,
        TrustedFileHosts = ["fileserver"],
        AllowUnencryptedDatabases = true,
        DataSourcesFile = Path.Combine(Path.GetTempPath(), "firma", "datenquellen.json"),
        ApproverKeys = ["MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE"],
        // C8: KI-Assistenten
        AiEnabled = false,
        AiAllowWrite = false,
        AiFolders = [Path.Combine(Path.GetTempPath(), "plakette-ki-test")],
        AiReadData = true,
        AiAllowPrint = true,
        AiMaxQuantity = 25,
        AiLive = true,
        // Einfache Ansicht
        ViewMode = ViewMode.Simple,
        HideViewModePrompt = true,
        // Testetikett
        TestLabelBranding = false,
        // Vertraute Programme der Live-Verbindung
        AiLiveTrusted = ["claude-code"],
        // Server Setzerei
        ServerUrl = "https://etiketten.example/",
        ServerDisabled = true,
    };

    private static void AssertSame(PlaketteSettings expected, PlaketteSettings actual) => Assert.Equivalent(expected, actual, strict: true);

    [WindowsFact]
    public void Standardpfad_liegt_pro_Benutzer_unter_LocalAppData()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "Plakette", "einstellungen.json"), SettingsStore.DefaultPath, ignoreCase: true);
    }

    [Fact]
    public void Pfade_unter_Linux_und_macOS()
    {
        Func<string, string?> env = name => name switch { "HOME" => "/home/anna", _ => null };
        Assert.Equal(Path.Combine("/home/anna", ".config", "plakette"), AppPaths.Resolve(config: true, windows: false, macOS: false, env));
        Assert.Equal(Path.Combine("/home/anna", ".local", "share", "plakette"), AppPaths.Resolve(config: false, windows: false, macOS: false, env));
        Assert.Equal(Path.Combine("/home/anna", "Library", "Application Support", "Plakette"), AppPaths.Resolve(config: true, windows: false, macOS: true, env));
        Func<string, string?> xdg = name => name switch { "HOME" => "/home/anna", "XDG_CONFIG_HOME" => "/srv/conf", _ => null };
        Assert.Equal(Path.Combine("/srv/conf", "plakette"), AppPaths.Resolve(config: true, windows: false, macOS: false, xdg));
    }

    [Fact]
    public void Fehlende_Datei_ergibt_Standardwerte_ohne_Hinweis()
    {
        var path = _temp.File("gibt-es-nicht", "einstellungen.json");

        var settings = SettingsStore.Load(path, out var problem);

        AssertSame(new PlaketteSettings(), settings);
        Assert.Null(problem);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path))); // Laden legt nichts an
    }

    [Fact]
    public void Standardwerte_sind_wie_im_Vertrag()
    {
        var settings = SettingsStore.Load(FilePath);

        Assert.Equal("", settings.Language);
        Assert.Equal(MeasureUnit.Millimeter, settings.Unit);
        Assert.Equal(1.0, settings.GridMm);
        Assert.True(settings.ShowGrid);
        Assert.True(settings.SnapToGrid);
        Assert.Empty(settings.Printers);
        Assert.Null(settings.DefaultPrinterId);
        Assert.Empty(settings.RecentFiles);
        Assert.Equal("", settings.LastFolder);
        Assert.False(settings.OpenLastOnStart);
    }

    [Fact]
    public void Rundlauf_erhaelt_alle_Felder()
    {
        var original = AllDifferent();
        // Wächter: Kommt ein Feld dazu, muss es hier auch abweichend gesetzt werden
        foreach (var property in typeof(PlaketteSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var a = JsonSerializer.Serialize(property.GetValue(original));
            var b = JsonSerializer.Serialize(property.GetValue(new PlaketteSettings()));
            Assert.True(a != b, $"{property.Name} weicht im Testwert nicht vom Standard ab");
        }

        SettingsStore.Save(original, FilePath);
        var loaded = SettingsStore.Load(FilePath, out var problem);

        Assert.Null(problem);
        AssertSame(original, loaded);
    }

    [Fact]
    public void Datei_ist_lesbar_eingerueckt_mit_Enum_Namen_und_ohne_BOM()
    {
        SettingsStore.Save(AllDifferent(), FilePath);

        var text = File.ReadAllText(FilePath).ReplaceLineEndings("\n");

        Assert.Contains("\"Unit\": \"Inch\"", text);
        Assert.Contains("\"Kind\": \"Network\"", text);
        Assert.Contains("Grüße", text);
        Assert.Contains("\n  \"ShowGrid\": false", text);
        Assert.NotEqual(0xEF, File.ReadAllBytes(FilePath)[0]);
    }

    [Fact]
    public void Speichern_legt_den_Ordner_an_und_hinterlaesst_keine_Temp_Datei()
    {
        var path = _temp.File("Plakette", "einstellungen.json");

        SettingsStore.Save(new PlaketteSettings { ShowGrid = false }, path);
        SettingsStore.Save(new PlaketteSettings { ShowGrid = true }, path);

        Assert.True(SettingsStore.Load(path).ShowGrid);
        Assert.Equal(["einstellungen.json"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
    }

    [Fact]
    public void Fehlende_Felder_bekommen_Standardwerte()
    {
        var settings = LoadJson("""{ "ShowGrid": false, "GridMm": 2 }""", out var problem);

        AssertSame(new PlaketteSettings { ShowGrid = false, GridMm = 2 }, settings);
        Assert.Null(problem);
    }

    [Fact]
    public void Unbekannte_Felder_werden_ignoriert_und_Namen_ohne_Gross_Kleinschreibung_gelesen()
    {
        var settings = LoadJson("""
            {
              "showgrid": false,
              "Zukunft": { "Verschachtelt": [1, 2, { "x": null }] },
              // Kommentar
              "Printers": [ { "Id": "a", "Name": "A", "Kind": "File", "Address": "x.zpl", "Neu": true } ],
            }
            """, out var problem);

        Assert.False(settings.ShowGrid);
        Assert.Equal([new PrinterDefinition("a", "A", PrinterKind.File, "x.zpl")], settings.Printers);
        Assert.Null(problem);
    }

    [Fact]
    public void Ein_unbrauchbares_Feld_faellt_allein_auf_den_Standard()
    {
        var settings = LoadJson("""{ "ShowGrid": false, "GridMm": "viel", "Unit": "Elle" }""", out var problem);

        Assert.False(settings.ShowGrid);
        Assert.Equal(1.0, settings.GridMm);
        Assert.Equal(MeasureUnit.Millimeter, settings.Unit);
        Assert.NotNull(problem);
        Assert.Contains("Rastergröße", problem);
        Assert.Contains("Maßeinheit", problem);
    }

    [Fact]
    public void Unbrauchbare_Drucker_werden_einzeln_verworfen()
    {
        var settings = LoadJson("""
            {
              "Printers": [
                { "Id": "a", "Name": "A", "Kind": "Network", "Address": "host" },
                { "Id": "", "Name": "ohne Kennung", "Kind": "File", "Address": "x" },
                { "Name": "ohne Kennung", "Kind": "File" },
                { "Id": "b", "Name": "B", "Kind": "Fax", "Address": "x" },
                42,
                { "Id": "c", "Name": "C", "Kind": "System", "Address": "Q", "Dpi": 290 }
              ],
              "DefaultPrinterId": "c"
            }
            """, out var problem);

        Assert.Equal(["a", "c"], settings.Printers.Select(p => p.Id));
        Assert.Equal(300, settings.Printers[1].Dpi);
        Assert.Equal(203, settings.Printers[0].Dpi);
        Assert.Equal("c", settings.DefaultPrinterId);
        Assert.NotNull(problem);
        Assert.Contains("Drucker", problem);
    }

    [Fact]
    public void Kaputte_Datei_ergibt_Standardwerte_mit_Zeilenangabe()
    {
        var settings = LoadJson("{ \"ShowGrid\": false,\n  \"GridMm\": ", out var problem);

        AssertSame(new PlaketteSettings(), settings);
        Assert.NotNull(problem);
        Assert.Contains("beschädigt", problem);
        Assert.Contains("Zeile", problem);
    }

    [Fact]
    public void Leere_Datei_und_BOM_sind_kein_Problem()
    {
        AssertSame(new PlaketteSettings(), LoadJson("   \n", out var problem));
        Assert.Null(problem);

        File.WriteAllBytes(FilePath, [0xEF, 0xBB, 0xBF, .. "{ \"OpenLastOnStart\": true }"u8.ToArray()]);
        Assert.True(SettingsStore.Load(FilePath, out problem).OpenLastOnStart);
        Assert.Null(problem);
    }

    [Theory]
    [InlineData(0.0, 0.1)]
    [InlineData(-5.0, 0.1)]
    [InlineData(0.25, 0.25)]
    [InlineData(99.0, 20.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    public void Raster_wird_begrenzt(double value, double expected) =>
        Assert.Equal(expected, SettingsStore.Normalize(new PlaketteSettings { GridMm = value }).GridMm);

    [Fact]
    public void Normalisieren_bereinigt_Sprache_Standarddrucker_und_Texte()
    {
        var settings = SettingsStore.Normalize(new PlaketteSettings
        {
            Language = " DE ",
            Unit = (MeasureUnit)42,
            Printers = [new PrinterDefinition(" a ", " A ", PrinterKind.File, null!, 600), new PrinterDefinition("A", "doppelt", PrinterKind.File, "y")],
            DefaultPrinterId = "fehlt",
            LastFolder = null!,
        });

        Assert.Equal("de", settings.Language);
        Assert.Equal(MeasureUnit.Millimeter, settings.Unit);
        Assert.Equal([new PrinterDefinition("a", "A", PrinterKind.File, "", 600)], settings.Printers);
        Assert.Null(settings.DefaultPrinterId);
        Assert.Equal("", settings.LastFolder);
    }

    [Fact]
    public void Zuletzt_verwendete_Dateien_ohne_Doppelte_hoechstens_zehn()
    {
        var files = Enumerable.Range(1, 14).Select(i => Path.Combine(Path.GetTempPath(), $"e{i}.plakette")).ToList();
        var recent = SettingsStore.Normalize(new PlaketteSettings { RecentFiles = [" ", files[0], files[0], .. files] }).RecentFiles;

        Assert.Equal(files.Take(10), recent);

        var moved = SettingsStore.WithRecent(recent, files[5]);
        Assert.Equal(files[5], moved[0]);
        Assert.Equal(10, moved.Count);
        Assert.Single(moved, f => f == files[5]);
    }

    [Fact]
    public void Gleiche_Werte_trotz_neuer_Listen()
    {
        Assert.True(SettingsStore.SameValues(AllDifferent(), AllDifferent()));
        Assert.False(SettingsStore.SameValues(AllDifferent(), AllDifferent() with { GridMm = 3 }));
    }
}
