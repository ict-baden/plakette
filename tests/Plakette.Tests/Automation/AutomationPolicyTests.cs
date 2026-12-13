// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json.Nodes;
using Plakette.Core.Automation;
using Plakette.Core.Library;
using Plakette.Core.Resources;
using Plakette.Core.Security;
using Plakette.Core.Settings;
using Plakette.Core.Settings.Policies;
using Plakette.Tests.Security;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Automation;

/// <summary>
/// C8 Abnahme 8 und 9: Leitplanken der KI (Schalter × Betriebsarten, Herkunft), Schreibordner (E7) und Pfade (§6.8): Pfad-Argumente
/// und Schreibziele der KI (SEC-039), Bereich TrustedHostsOnly für Pfade in Dokumenten beim Zeichnen (SEC-044).
/// </summary>
[Collection(PathGuardCollection.Name)]
public sealed class AutomationPolicyTests : IDisposable
{
    private readonly C8TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    // ================= Abnahme 8: Tabellentest =================

    public static TheoryData<bool, bool, bool, bool, OperatorMode> Combinations()
    {
        var data = new TheoryData<bool, bool, bool, bool, OperatorMode>();
        foreach (var enabled in new[] { true, false })
            foreach (var allowWrite in new[] { true, false })
                foreach (var readData in new[] { true, false })
                    foreach (var allowPrint in new[] { true, false })
                        foreach (var mode in Enum.GetValues<OperatorMode>())
                            data.Add(enabled, allowWrite, readData, allowPrint, mode);
        return data;
    }

    [Theory]
    [MemberData(nameof(Combinations))]
    public void Alle_Kombinationen_aus_Schaltern_und_Betriebsarten(bool enabled, bool allowWrite, bool readData, bool allowPrint, OperatorMode mode)
    {
        var policy = new AutomationPolicy(new PlaketteSettings
        {
            AiEnabled = enabled, AiAllowWrite = allowWrite, AiReadData = readData, AiAllowPrint = allowPrint, OperatorMode = mode, AiLive = true,
        });

        // Erwartung nach Spezifikation 0.3 §6.6 (Tabelle der Betriebsarten), unabhängig von der Umsetzung aufgeschrieben;
        // ReadOnly erlaubt nur den Export als ZPL oder PDF
        string? Expected(AutomationAction action, string? format)
        {
            if (!enabled) return AutomationCodes.Disabled;
            switch (action)
            {
                case AutomationAction.Edit when mode is OperatorMode.ReadOnly or OperatorMode.PrintOnly:
                case AutomationAction.Save when mode != OperatorMode.Full:
                case AutomationAction.Export when mode is OperatorMode.NoSave or OperatorMode.PrintOnly:
                case AutomationAction.Export when mode == OperatorMode.ReadOnly && format is not ("zpl" or "pdf" or ".PDF"):
                case AutomationAction.Print when mode == OperatorMode.ReadOnly:
                // Einrichtung durch die KI: Drucker eintragen und geladene Rolle merken nur in der Betriebsart „Voll“
                case AutomationAction.SetupPrinters when mode != OperatorMode.Full:
                    return AutomationCodes.Mode;
                case AutomationAction.Save or AutomationAction.Export or AutomationAction.SetupPrinters when !allowWrite:
                    return AutomationCodes.WriteDisabled;
                case AutomationAction.Print when !allowPrint:
                    return AutomationCodes.PrintDisabled;
                case AutomationAction.ReadData when !readData:
                    return AutomationCodes.DataDisabled;
                default:
                    return null;
            }
        }

        foreach (var action in Enum.GetValues<AutomationAction>())
        {
            foreach (var format in action == AutomationAction.Export ? new[] { "zpl", ".PDF", "pdf", "png", "svg", null } : [null])
            {
                var denial = policy.Check(action, format);
                Assert.True(Expected(action, format) == denial?.Code, $"{action} {format}: erwartet {Expected(action, format) ?? "erlaubt"}, bekommen {denial?.Code ?? "erlaubt"}");
                if (denial is not null) Assert.False(string.IsNullOrWhiteSpace(denial.Message));
            }
        }
    }

    [Fact]
    public void Meldung_der_Betriebsart_nennt_ihren_uebersetzten_Namen()
    {
        foreach (var (mode, name) in new[] { (OperatorMode.ReadOnly, Core.Resources.LibraryStrings.Library_Mode_ReadOnly), (OperatorMode.PrintOnly, Core.Resources.LibraryStrings.Library_Mode_PrintOnly) })
        {
            var denial = new AutomationPolicy(new PlaketteSettings { OperatorMode = mode }).Check(AutomationAction.Edit);
            Assert.Equal(AutomationCodes.Mode, denial?.Code);
            Assert.Contains(name, denial!.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(mode.ToString(), denial.Message, StringComparison.Ordinal);
        }
        Assert.Contains(Core.Resources.LibraryStrings.Library_Mode_NoSave, new AutomationPolicy(new PlaketteSettings { OperatorMode = OperatorMode.NoSave }).Check(AutomationAction.Save)!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Live_braucht_ai_live()
    {
        Assert.Equal(AutomationCodes.LiveDisabled, new AutomationPolicy(new PlaketteSettings()).Check(AutomationAction.Live)?.Code);
        Assert.Null(new AutomationPolicy(new PlaketteSettings { AiLive = true }).Check(AutomationAction.Live));
        Assert.Equal(AutomationCodes.Disabled, new AutomationPolicy(new PlaketteSettings { AiLive = true, AiEnabled = false }).Check(AutomationAction.Live)?.Code);
    }

    [Fact]
    public void Herkunft_Standard_Benutzer_Richtlinie_wird_geliefert()
    {
        var file = _temp.File("einstellungen.json");
        File.WriteAllText(file, """{ "AiReadData": true, "aiMaxQuantity": 7, "AiAllowPrint": true }""");
        var layers = SettingsLayers.Load([], [new FixedSettingsSource("HKLM", JsonNode.Parse("""{ "ai.allowPrint": false, "ai.folders": ["C:\\Etiketten", "D:\\KI"] }""")!.AsObject())]);

        var policy = AutomationPolicy.Load(layers, file);
        var values = policy.Values.ToDictionary(v => v.Key);

        Assert.Equal(["ai.enabled", "ai.allowWrite", "ai.folders", "ai.readData", "ai.allowPrint", "ai.maxQuantity", "ai.live", "ai.liveTrusted"], policy.Values.Select(v => v.Key));
        Assert.Equal("default", values["ai.enabled"].OriginKey);
        Assert.Equal("user", values["ai.readData"].OriginKey);
        Assert.Equal("user", values["ai.maxQuantity"].OriginKey);
        Assert.Equal("policy", values["ai.allowPrint"].OriginKey);
        Assert.Equal("policy", values["ai.folders"].OriginKey);
        Assert.False(policy.Settings.AiAllowPrint); // Richtlinie vor Benutzer
        Assert.True(policy.Settings.AiReadData);
        Assert.Equal(7, (int)values["ai.maxQuantity"].Value!);
        Assert.Equal(AutomationCodes.PrintDisabled, policy.Check(AutomationAction.Print)?.Code);
    }

    [Fact]
    public void Richtlinie_ai_enabled_aus_policies_json_schaltet_alles_ab()
    {
        var policies = _temp.File("policies.json");
        File.WriteAllText(policies, """{ "ai.enabled": false }""");
        var layers = SettingsLayers.Load([], [new JsonFileSettingsSource(policies)]);

        var policy = AutomationPolicy.Load(layers, _temp.File("fehlt.json"));

        Assert.Empty(layers.Problems);
        Assert.True(layers.IsLocked(nameof(PlaketteSettings.AiEnabled)));
        foreach (var action in Enum.GetValues<AutomationAction>())
            Assert.Equal(AutomationCodes.Disabled, policy.Check(action)?.Code);
        Assert.Equal(AutomationCodes.Disabled, Assert.Throws<AutomationException>(() => policy.Demand(AutomationAction.Read)).Code);
    }

    // ================= Abnahme 9: Schreibordner (E7) und Pfade =================

    [Fact]
    public void Schreibordner_ohne_ai_folders_nach_E7()
    {
        var labels = _temp.File("etiketten");
        var project = _temp.File("projekt");
        Directory.CreateDirectory(project);
        var policy = new AutomationPolicy(new PlaketteSettings { LabelsFolder = labels }, environment: name => name == "CLAUDE_PROJECT_DIR" ? project : null);

        var folders = policy.WriteFolders;

        Assert.Equal([Path.GetFullPath(labels), Path.TrimEndingDirectorySeparator(Path.GetFullPath(policy.OwnFolder)), Path.GetFullPath(project)], folders);
        // Ohne Etikettenordner und ohne Projekt nur der eigene Ordner; ein relativer oder entfernter Projektordner gilt nicht
        Assert.Single(new AutomationPolicy(new PlaketteSettings(), environment: _ => null).WriteFolders);
        Assert.Single(new AutomationPolicy(new PlaketteSettings(), environment: n => n == "CLAUDE_PROJECT_DIR" ? "projekt" : null).WriteFolders);
        Assert.Single(new AutomationPolicy(new PlaketteSettings(), environment: n => n == "CLAUDE_PROJECT_DIR" ? @"\\server\projekt" : null).WriteFolders);
        if (OperatingSystem.IsWindows())
        {
            // Geräteschreibweise, die Windows auf einen anderen Rechner auflöst (nur die Loopback-Adresse, ohne Zugriff)
            var drive = Path.GetPathRoot(Path.GetFullPath(_temp.Path))![0];
            foreach (var remote in new[] { $@"\\.\{drive}:\..\UNC\127.0.0.1\c8nichtda", $"//./{drive}:/x/../../UNC/127.0.0.1/c8nichtda" })
            {
                var folders2 = new AutomationPolicy(new PlaketteSettings(), environment: n => n == "CLAUDE_PROJECT_DIR" ? remote : null).WriteFolders;
                Assert.Single(folders2);
                Assert.DoesNotContain(folders2, f => f.Contains("c8nichtda", StringComparison.OrdinalIgnoreCase));
            }
        }
        // Mit ai.folders nur diese
        Assert.Equal([Path.GetFullPath(project)], new AutomationPolicy(new PlaketteSettings { AiFolders = [project] }, environment: _ => null).WriteFolders);
    }

    [Fact]
    public void Eigener_Ordner_liegt_je_Benutzer_und_nie_im_gemeinsamen_tmp()
    {
        Assert.Equal(Path.Combine(Path.GetTempPath(), "plakette-ki"), AutomationPolicy.OwnFolderFor(true, false, _ => null));
        Assert.Equal(Path.Combine("/run/user/1000", "plakette-ki"), AutomationPolicy.OwnFolderFor(false, false, n => n switch { "XDG_RUNTIME_DIR" => "/run/user/1000", "HOME" => "/home/anna", _ => null }, _ => true));
        var state = AutomationPolicy.OwnFolderFor(false, false, n => n == "HOME" ? "/home/anna" : null);
        Assert.Equal(Path.Combine("/home/anna", ".local", "state", "plakette", "plakette-ki"), state);
        // Falsch eingestelltes XDG_RUNTIME_DIR (gemeinsamer Ordner oder mit Rechten für andere): zurück zum Zustandsordner
        foreach (var runtime in new[] { "/tmp", "/tmp/", "/var/tmp", "/dev/shm" })
            Assert.Equal(state, AutomationPolicy.OwnFolderFor(false, false, n => n switch { "XDG_RUNTIME_DIR" => runtime, "HOME" => "/home/anna", _ => null }, _ => true));
        Assert.Equal(state, AutomationPolicy.OwnFolderFor(false, false, n => n switch { "XDG_RUNTIME_DIR" => "/run/user/1000", "HOME" => "/home/anna", _ => null }, _ => false));
        Assert.Equal(Path.Combine("/home/anna", "Library", "Application Support", "Plakette", "plakette-ki"), AutomationPolicy.OwnFolderFor(false, true, n => n == "HOME" ? "/home/anna" : null));
        Assert.DoesNotContain("/tmp", state, StringComparison.Ordinal);
    }

    [Fact]
    public void Schreiben_nur_in_den_Ordnern_mit_Endung_und_ohne_Ueberschreiben()
    {
        var folder = _temp.File("ki");
        Directory.CreateDirectory(folder);
        var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [folder] }, environment: _ => null);
        string target = Path.Combine(folder, "a.plakette");

        Assert.Equal(target, policy.PrepareWrite(target, overwrite: false, [".plakette"]));
        File.WriteAllText(target, "{}");
        Assert.Equal(AutomationCodes.PathExists, Assert.Throws<AutomationException>(() => policy.PrepareWrite(target, false, [".plakette"])).Code);
        Assert.Equal(target, policy.PrepareWrite(target, overwrite: true, [".plakette"]));
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(Path.Combine(folder, "a.exe"), true, [".plakette"])).Code);
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(_temp.File("draussen.plakette"), true, [".plakette"])).Code);
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(Path.Combine(folder, "..", "a.plakette"), true, [".plakette"])).Code);
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(folder + "-nachbar" + Path.DirectorySeparatorChar + "a.plakette", true, [".plakette"])).Code);
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite("", true, [".plakette"])).Code);
    }

    [Fact]
    public void Stamm_eines_Laufwerks_als_Schreibordner()
    {
        // ai.folders = ["C:\"] bzw. ["/"]: der Trenner bleibt am Stamm, trotzdem liegt alles darunter im Ordner
        var root = Path.GetPathRoot(_temp.Path)!;
        var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [root] }, environment: _ => null);
        var target = _temp.File("stamm", "a.plakette");

        Assert.Equal(target, policy.PrepareWrite(target, overwrite: false, [".plakette"]));
        Assert.True(AutomationPolicy.IsInside(target, root));
        Assert.False(AutomationPolicy.IsInside(root, root));
        Assert.True(AutomationPolicy.IsInside(Path.Combine(_temp.Path, "x"), _temp.Path));
        Assert.False(AutomationPolicy.IsInside(_temp.Path + "-nachbar", _temp.Path));
    }

    [Fact]
    public void Bibliotheksordner_werden_nicht_beschrieben()
    {
        var folder = _temp.File("ki");
        var library = Path.Combine(folder, "bibliothek");
        Directory.CreateDirectory(library);
        var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [folder], LibraryFolders = [library] }, environment: _ => null);

        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(Path.Combine(library, "v.plakette"), true, [".plakette"])).Code);
    }

    /// <summary>SEC-039: Schreibziele und Pfad-Argumente auf anderen Rechnern werden ohne Zugriff abgelehnt.</summary>
    [Fact]
    public void Andere_Rechner_werden_ohne_Zugriff_abgelehnt()
    {
        var decided = new List<(string Path, string? Denial)>();
        void Handler(string path, string? denial) => decided.Add((path, denial));
        var before = PathGuard.DriveTarget;
        PathGuard.Decided += Handler;
        try
        {
            // Auch bei files.remote = allow: der Bereich der KI lässt nur files.trustedHosts zu
            PathGuard.Configure(RemoteFileAccess.Allow, ["fileserver"]);
            PathGuard.DriveTarget = letter => letter == 'Q' ? @"\??\UNC\angreifer\freigabe" : null;
            var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [@"\\angreifer\s", _temp.Path] }, environment: _ => null);

            foreach (var path in new[] { @"\\angreifer\s\a.plakette", @"//angreifer/s/a.plakette", @"\\?\UNC\angreifer\s\a.plakette", @"Q:\a.plakette" })
            {
                if (path.StartsWith('Q') && !OperatingSystem.IsWindows()) continue;
                var ex = Assert.Throws<AutomationException>(() => policy.PrepareWrite(path, true, [".plakette"]));
                Assert.Equal(AutomationCodes.PathRemote, ex.Code);
                Assert.Contains(decided, d => d.Path == path && d.Denial is not null);
                Assert.Equal(AutomationCodes.PathRemote, Assert.Throws<AutomationException>(() => policy.PrepareRead(path)).Code);
            }
        }
        finally
        {
            PathGuard.Decided -= Handler;
            PathGuard.DriveTarget = before;
            PathGuard.Configure(RemoteFileAccess.Ask, null);
        }
    }

    /// <summary>
    /// Ordner auf vertrauenswürdigen Rechnern (<c>files.trustedHosts</c>) können Schreibordner sein – als Freigabe oder über ein
    /// verbundenes Laufwerk; andere Rechner bleiben abgelehnt. Die Ziele werden nicht angelegt. Kein Zugriff auf das Netz: die
    /// Laufwerksbuchstaben gibt es hier nicht, die Freigabe liegt auf diesem Rechner (localhost) und existiert nicht.
    /// </summary>
    [WindowsFact]
    public void Schreibordner_auf_vertrauenswuerdigem_Rechner()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var free = Enumerable.Range('K', 16).Select(c => (char)c).Where(c => !used.Contains(c)).Take(2).ToArray();
        Assert.Equal(2, free.Length);
        string trusted = free[0] + ":", foreign = free[1] + ":";
        var before = PathGuard.DriveTarget;
        try
        {
            PathGuard.Configure(RemoteFileAccess.Ask, ["c8fileserver", "localhost"]);
            PathGuard.DriveTarget = letter => letter == free[0] ? @"\??\UNC\c8fileserver\freigabe" : letter == free[1] ? @"\??\UNC\c8fremd\freigabe" : null;
            var share = @"\\localhost\c8-keine-freigabe\ki";
            var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [trusted + @"\Etiketten", share, foreign + @"\Etiketten"] }, environment: _ => null);

            Assert.Equal(trusted + @"\Etiketten\a.plakette", policy.PrepareWrite(trusted + @"\Etiketten\a.plakette", false, [".plakette"]));
            Assert.Equal(share + @"\b.zpl", policy.PrepareWrite(share + @"\b.zpl", false, [".zpl"]));
            // Außerhalb der Schreibordner auf demselben Rechner: abgelehnt
            Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(trusted + @"\Anderes\a.plakette", false, [".plakette"])).Code);
            // Ein Rechner, der nicht vertrauenswürdig ist, auch wenn er in ai.folders steht (abgelehnt ohne Zugriff)
            Assert.Equal(AutomationCodes.PathRemote, Assert.Throws<AutomationException>(() => policy.PrepareWrite(foreign + @"\Etiketten\a.plakette", false, [".plakette"])).Code);
            Assert.Equal(AutomationCodes.PathRemote, Assert.Throws<AutomationException>(() => policy.PrepareWrite(@"\\c8fremd\freigabe\a.plakette", false, [".plakette"])).Code);
        }
        finally
        {
            PathGuard.DriveTarget = before;
            PathGuard.Configure(RemoteFileAccess.Ask, null);
        }
    }

    /// <summary>
    /// §6.8 „Bibliotheksordner werden nur über die Bibliothek beschrieben“ – auch in anderer Schreibweise: Schreibordner auf
    /// einem verbundenen Laufwerk und Bibliothek als Freigabe desselben Rechners und umgekehrt. Kein Zugriff auf das Netz: die
    /// Laufwerksbuchstaben gibt es hier nicht, der Haken <see cref="PathGuard.DriveTarget"/> nennt ihr Ziel; abgelehnt wird vor
    /// jedem Zugriff auf das Ziel.
    /// </summary>
    [WindowsFact]
    public void Bibliothek_in_anderer_Schreibweise_auf_demselben_Rechner_wird_nicht_beschrieben()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var free = Enumerable.Range('K', 16).Select(c => (char)c).Where(c => !used.Contains(c)).Take(4).ToArray();
        Assert.Equal(4, free.Length);
        char subst = free[0], mapped = free[1], unknown = free[2], other = free[3];
        var before = PathGuard.DriveTarget;
        try
        {
            PathGuard.Configure(RemoteFileAccess.Ask, ["c8fileserver", "c8anderer"]);
            PathGuard.DriveTarget = letter =>
                letter == subst ? @"\??\UNC\c8fileserver\daten"
                : letter == mapped ? @"\Device\LanmanRedirector\;" + mapped + @":0000000000012345\C8FileServer\Daten"
                : letter == unknown ? @"\Device\LanmanRedirector\"
                : letter == other ? @"\??\UNC\c8anderer\daten"
                : null;
            Assert.Equal(new PathVerdict(PathKind.Remote, @"\\c8fileserver"), PathGuard.Classify(subst + @":\Etiketten"));
            Assert.Equal(new PathVerdict(PathKind.Remote, @"\\c8fileserver"), PathGuard.Classify(mapped + @":\Etiketten"));
            Assert.Equal(new PathVerdict(PathKind.Remote, unknown + ":"), PathGuard.Classify(unknown + @":\Bibliothek"));
            var library = @"\\c8fileserver\daten\Etiketten\Bibliothek";

            // Schreibordner auf einem Laufwerk, Bibliothek als Freigabe (beide Arten, ein Laufwerk zu verbinden)
            foreach (var drive in new[] { subst, mapped })
            {
                var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [drive + @":\Etiketten"], LibraryFolders = [library] }, environment: _ => null);
                var target = drive + @":\Etiketten\Bibliothek\a.plakette";
                var ex = Assert.Throws<AutomationException>(() => policy.PrepareWrite(target, false, [".plakette"]));
                Assert.Equal(AutomationCodes.PathDenied, ex.Code);
                Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Library, target), ex.Message);
                Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(drive + @":\ETIKETTEN\bibliothek\Teil\b.zpl", false, [".zpl"])).Code);
                // Daneben bleibt erlaubt (das Laufwerk gibt es nicht: kein Zugriff)
                Assert.Equal(drive + @":\Etiketten\c.plakette", policy.PrepareWrite(drive + @":\Etiketten\c.plakette", false, [".plakette"]));
                Assert.Equal(drive + @":\Etiketten\Bibliothek-alt\c.plakette", policy.PrepareWrite(drive + @":\Etiketten\Bibliothek-alt\c.plakette", false, [".plakette"]));
            }

            // Umgekehrt: Schreibordner als Freigabe, Bibliothek auf einem Laufwerk (auch in der Schreibweise „\\?\UNC\“ und „//“)
            foreach (var drive in new[] { subst, mapped })
            {
                var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [@"\\c8fileserver\daten\Etiketten"], LibraryFolders = [drive + @":\Etiketten\Bibliothek"] }, environment: _ => null);
                foreach (var target in new[] { @"\\c8fileserver\daten\Etiketten\Bibliothek\a.plakette", @"\\?\UNC\c8fileserver\daten\Etiketten\Bibliothek\a.plakette", "//c8fileserver/daten/Etiketten/Bibliothek/a.plakette" })
                    Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(target, false, [".plakette"])).Code);
                // Schreibordner als Freigabe gilt auch über das Laufwerk desselben Ziels
                Assert.Equal(drive + @":\Etiketten\c.plakette", policy.PrepareWrite(drive + @":\Etiketten\c.plakette", false, [".plakette"]));
                Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(drive + @":\Etiketten\Bibliothek\a.plakette", false, [".plakette"])).Code);
            }

            // Im Zweifel abgelehnt: eine Bibliothek auf einem Netzlaufwerk ohne bekanntes Ziel; eine Bibliothek auf einem anderen
            // Rechner hindert nicht
            var doubt = new AutomationPolicy(new PlaketteSettings { AiFolders = [subst + @":\Etiketten"], LibraryFolders = [unknown + @":\Bibliothek"] }, environment: _ => null);
            Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => doubt.PrepareWrite(subst + @":\Etiketten\a.plakette", false, [".plakette"])).Code);
            var elsewhere = new AutomationPolicy(new PlaketteSettings { AiFolders = [subst + @":\Etiketten"], LibraryFolders = [other + @":\Etiketten"] }, environment: _ => null);
            Assert.Equal(subst + @":\Etiketten\a.plakette", elsewhere.PrepareWrite(subst + @":\Etiketten\a.plakette", false, [".plakette"]));
        }
        finally
        {
            PathGuard.DriveTarget = before;
            PathGuard.Configure(RemoteFileAccess.Ask, null);
        }
    }

    /// <summary>Kanonische Schreibweise für Vergleiche (Windows), ohne Zugriff: Laufwerke über den Haken, Freigaben einheitlich.</summary>
    [WindowsFact]
    public void Kanonische_Schreibweise_von_Laufwerken_und_Freigaben()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var free = Enumerable.Range('K', 16).Select(c => (char)c).Where(c => !used.Contains(c)).Take(3).ToArray();
        Assert.Equal(3, free.Length);
        var own = _temp.Path;
        var before = PathGuard.DriveTarget;
        try
        {
            PathGuard.DriveTarget = letter =>
                letter == free[0] ? @"\??\UNC\server\freigabe\"
                : letter == free[1] ? @"\??\" + own
                : letter == free[2] ? @"\Device\Mup\;LanmanRedirector\;" + free[2] + @":000\server@SSL@443\dav"
                : null;
            Assert.Equal(@"\\server\freigabe\a\b.zpl", AutomationPolicy.Canonical(free[0] + @":\a\b.zpl"));
            Assert.Equal(@"\\server\freigabe\", AutomationPolicy.Canonical(free[0] + @":\"));
            Assert.Equal(Path.Combine(own, "x.zpl"), AutomationPolicy.Canonical(free[1] + @":\x.zpl"));
            Assert.Equal(@"\\server\dav\x.zpl", AutomationPolicy.Canonical(free[2] + @":\x.zpl"));
            Assert.Equal(@"\\server\freigabe\x", AutomationPolicy.Canonical(@"\\?\UNC\server\freigabe\x"));
            Assert.Equal(@"\\server\freigabe\x", AutomationPolicy.Canonical(@"\\.\UNC\server\freigabe\x"));
            Assert.Equal(@"\\server\freigabe\x", AutomationPolicy.Canonical("//server/freigabe/x"));
            Assert.Equal(@"\\server\freigabe\x", AutomationPolicy.Canonical(@"\\?\GLOBALROOT\Device\Mup\;LanmanRedirector\server\freigabe\x"));
            Assert.Equal(Path.Combine(own, "y"), AutomationPolicy.Canonical(@"\\?\" + Path.Combine(own, "y")));
            Assert.Null(AutomationPolicy.Canonical(@"\\.\COM1"));
            // Ein lokaler Ordner unter seinem subst-Laufwerk
            Assert.True(AutomationPolicy.Inside(free[1] + @":\x.zpl", own));
            Assert.True(AutomationPolicy.Inside(free[0] + @":\a\b.zpl", @"\\SERVER\Freigabe\a"));
            Assert.False(AutomationPolicy.Inside(free[0] + @":\ab\b.zpl", @"\\server\freigabe\a"));
        }
        finally
        {
            PathGuard.DriveTarget = before;
        }
    }

    /// <summary>
    /// §6.8 „nach Verknüpfungen“: Eine Verzeichnisverbindung im lokalen Schreibordner, die auf ein Laufwerk eines
    /// vertrauenswürdigen Rechners führt, ist kein Schreibordner auf diesem Rechner – abgelehnt wie eine Verbindung auf einen
    /// lokalen Ordner außerhalb. Kein Zugriff auf das Netz: das Ziel ist ein nicht vorhandener Ordner auf einem zweiten lokalen
    /// Laufwerk, das der Haken <see cref="PathGuard.DriveTarget"/> als Freigabe ausgibt (fehlt ein zweites Laufwerk, prüft nur
    /// <see cref="Entscheidung_ueber_Schreib_und_Bibliotheksordner_nach_Verknuepfungen"/>).
    /// </summary>
    [WindowsFact]
    public void Verbindung_im_Schreibordner_auf_einen_vertrauenswuerdigen_Rechner_wird_abgelehnt()
    {
        var own = char.ToUpperInvariant(_temp.Path[0]);
        var second = DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
            .Select(d => char.ToUpperInvariant(d.Name[0])).FirstOrDefault(c => c != own && char.IsAsciiLetter(c));
        if (second == default) return;
        var folder = Directory.CreateDirectory(_temp.File("ki")).FullName;
        var outside = Directory.CreateDirectory(_temp.File("aussen")).FullName;
        var remote = Path.Combine(folder, "jn");
        var local = Path.Combine(folder, "jl");
        Junction(remote, second + @":\c8-gibt-es-nicht-" + Guid.NewGuid().ToString("N"));
        Junction(local, outside);
        var before = PathGuard.DriveTarget;
        try
        {
            PathGuard.Configure(RemoteFileAccess.Ask, ["c8fileserver"]);
            PathGuard.DriveTarget = letter => letter == second ? @"\??\UNC\c8fileserver\freigabe\anderes" : null;
            Assert.Equal(PathKind.Remote, PathGuard.Classify(Path.Combine(remote, "a.plakette")).Kind);
            var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [folder] }, environment: _ => null);

            // Abgelehnt mit eigener Meldung: der Pfad steht sichtbar im Schreibordner, führt aber über eine Verknüpfung hinaus
            // (das Ziel der Verknüpfung wird nicht genannt)
            foreach (var path in new[] { Path.Combine(remote, "a.plakette"), Path.Combine(local, "a.plakette") })
            {
                var ex = Assert.Throws<AutomationException>(() => policy.PrepareWrite(path, true, [".plakette"]));
                Assert.Equal(AutomationCodes.PathDenied, ex.Code);
                Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_LinkOutside, path), ex.Message);
                Assert.DoesNotContain("c8fileserver", ex.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(outside, ex.Message, StringComparison.OrdinalIgnoreCase);
            }
            // Außerhalb wie geschrieben: weiterhin die Meldung mit den Schreibordnern
            var away = Path.Combine(outside, "b.plakette");
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_NotInFolders, folder, away),
                Assert.Throws<AutomationException>(() => policy.PrepareWrite(away, true, [".plakette"])).Message);
            Assert.Equal(Path.Combine(folder, "a.plakette"), policy.PrepareWrite(Path.Combine(folder, "a.plakette"), false, [".plakette"]));

            // Eine Verbindung in einen zweiten lokalen Schreibordner: dort gilt das Ziel, mit dessen Bibliothek
            var second2 = Directory.CreateDirectory(_temp.File("zweiter")).FullName;
            Directory.CreateDirectory(Path.Combine(second2, "bib"));
            var into = Path.Combine(folder, "jz");
            Junction(into, second2);
            var both = new AutomationPolicy(new PlaketteSettings { AiFolders = [folder, second2], LibraryFolders = [Path.Combine(second2, "bib")] }, environment: _ => null);
            Assert.Equal(Path.Combine(into, "c.plakette"), both.PrepareWrite(Path.Combine(into, "c.plakette"), false, [".plakette"]));
            var library = Path.Combine(into, "bib", "c.plakette");
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Library, library),
                Assert.Throws<AutomationException>(() => both.PrepareWrite(library, false, [".plakette"])).Message);
            // Ohne den zweiten Ordner unter den Schreibordnern: die Verbindung führt aus dem Schreibordner hinaus
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_LinkOutside, Path.Combine(into, "c.plakette")),
                Assert.Throws<AutomationException>(() => policy.PrepareWrite(Path.Combine(into, "c.plakette"), false, [".plakette"])).Message);
        }
        finally
        {
            PathGuard.DriveTarget = before;
            PathGuard.Configure(RemoteFileAccess.Ask, null);
        }

        static void Junction(string link, string target)
        {
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            })!;
            mklink.WaitForExit();
            Assert.NotNull(new DirectoryInfo(link).LinkTarget);
        }
    }

    /// <summary>Die Entscheidung aus den Urteilen über Ziel und Ordner, ohne Zugriff und auf jedem System.</summary>
    [Fact]
    public void Entscheidung_ueber_Schreib_und_Bibliotheksordner_nach_Verknuepfungen()
    {
        var folder = Path.GetFullPath(_temp.File("ki"));
        var file = Path.Combine(folder, "jn", "a.plakette");
        var host = new PathVerdict(PathKind.Remote, @"\\c8fileserver");
        var local = new PathVerdict(PathKind.Local, folder);

        // Lokaler Ordner: ein anderer Rechner nach Verknüpfungen wird abgelehnt, ein lokales Ziel im Ordner nicht
        Assert.False(AutomationPolicy.InFolder(file, host, folder, local));
        Assert.True(AutomationPolicy.InFolder(file, new PathVerdict(PathKind.Local, file), folder, local));
        Assert.False(AutomationPolicy.InFolder(file, new PathVerdict(PathKind.Local, _temp.File("aussen", "a.plakette")), folder, local));
        // Ordner auf einem Rechner: nur derselbe Rechner
        Assert.True(AutomationPolicy.InFolder(file, host, folder, host));
        Assert.False(AutomationPolicy.InFolder(file, host, folder, new PathVerdict(PathKind.Remote, @"\\c8fremd")));
        Assert.False(AutomationPolicy.InFolder(file, new PathVerdict(PathKind.Device, file), folder, local));
        // Außerhalb des Ordners wie geschrieben
        Assert.False(AutomationPolicy.InFolder(_temp.File("a.plakette"), host, folder, host));

        // Bibliothek: lokal unter dem Ordner wie geschrieben oder unter seinem aufgelösten Ort
        var library = _temp.File("bibliothek");
        var real = _temp.File("echt");
        Assert.True(AutomationPolicy.InLibrary(file, new PathVerdict(PathKind.Local, Path.Combine(library, "a.plakette")), library, new PathVerdict(PathKind.Local, real)));
        Assert.True(AutomationPolicy.InLibrary(file, new PathVerdict(PathKind.Local, Path.Combine(real, "a.plakette")), library, new PathVerdict(PathKind.Local, real)));
        Assert.False(AutomationPolicy.InLibrary(file, new PathVerdict(PathKind.Local, file), library, new PathVerdict(PathKind.Local, real)));
        // Wie geschrieben in der Bibliothek, auch wenn das Ziel woanders liegt
        Assert.True(AutomationPolicy.InLibrary(Path.Combine(library, "a.plakette"), host, library, new PathVerdict(PathKind.Local, real)));
        // Ziel auf einem Rechner, Bibliothek lokal geschrieben, aber nach Verknüpfungen auf demselben Rechner: unter Windows
        // im Zweifel abgelehnt (für die Bibliothek lässt sich keine Freigabe bestimmen); ein anderer Rechner nicht
        Assert.Equal(OperatingSystem.IsWindows(), AutomationPolicy.InLibrary(file, host, library, host));
        Assert.False(AutomationPolicy.InLibrary(file, host, library, new PathVerdict(PathKind.Remote, @"\\c8fremd")));
    }

    /// <summary>
    /// §6.8: In der erweiterten Schreibweise (<c>\\?\</c>) lässt <see cref="Path.GetFullPath(string)"/> „.“ und „..“ stehen;
    /// solche Pfade führen aus dem Schreibordner hinaus bzw. in eine Bibliothek und werden als ungültiger Pfad abgelehnt. Kein
    /// Zugriff auf das Netz: das Laufwerk gibt es nicht, der Haken <see cref="PathGuard.DriveTarget"/> nennt sein Ziel.
    /// </summary>
    [WindowsFact]
    public void Punkte_in_der_erweiterten_Schreibweise_werden_abgelehnt()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var drive = Enumerable.Range('K', 16).Select(c => (char)c).First(c => !used.Contains(c));
        var before = PathGuard.DriveTarget;
        try
        {
            PathGuard.Configure(RemoteFileAccess.Ask, ["c8fileserver"]);
            PathGuard.DriveTarget = letter => letter == drive ? @"\??\UNC\c8fileserver\daten" : null;
            var cases = new (string Folder, string Library, string[] Targets)[]
            {
                (drive + @":\Etiketten", drive + @":\Etiketten\Bibliothek",
                [
                    @"\\?\" + drive + @":\Etiketten\..\Anderes\a.plakette",
                    @"\\?\" + drive + @":\Etiketten\x\..\Bibliothek\a.plakette",
                    @"\\?\" + drive + @":\Etiketten\.\Bibliothek\a.plakette",
                ]),
                (@"\\c8fileserver\daten\Etiketten", @"\\c8fileserver\daten\Etiketten\Bibliothek",
                [
                    @"\\?\UNC\c8fileserver\daten\Etiketten\..\Anderes\a.plakette",
                    @"\\?\UNC\c8fileserver\daten\Etiketten\x\..\Bibliothek\a.plakette",
                    @"\\?\UNC\c8fileserver\daten\Etiketten\.\Bibliothek\a.plakette",
                ]),
            };
            // „\\.\“ löst Path.GetFullPath auf: dann gilt die Bibliothek
            var device = @"\\.\UNC\c8fileserver\daten\Etiketten\.\Bibliothek\a.plakette";
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Library, @"\\.\UNC\c8fileserver\daten\Etiketten\Bibliothek\a.plakette"),
                Assert.Throws<AutomationException>(() => new AutomationPolicy(new PlaketteSettings { AiFolders = [cases[1].Folder], LibraryFolders = [cases[1].Library] }, environment: _ => null)
                    .PrepareWrite(device, false, [".plakette"])).Message);
            foreach (var (folder, library, targets) in cases)
            {
                var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [folder], LibraryFolders = [library] }, environment: _ => null);
                foreach (var target in targets)
                {
                    var ex = Assert.Throws<AutomationException>(() => policy.PrepareWrite(target, false, [".plakette"]));
                    Assert.Equal(AutomationCodes.PathDenied, ex.Code);
                    Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Invalid, target), ex.Message);
                }
                // Ohne Punkte: der Schreibordner erlaubt (nur über das Laufwerk, das es nicht gibt: kein Zugriff auf das Netz),
                // die Bibliothek abgelehnt
                if (folder[0] == drive) Assert.Equal(folder + @"\b.plakette", policy.PrepareWrite(folder + @"\b.plakette", false, [".plakette"]));
                Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(library + @"\a.plakette", false, [".plakette"])).Code);
            }

            // Lokal: kein Hinweis auf eine Verknüpfung, sondern ein ungültiger Pfad
            var local = Directory.CreateDirectory(_temp.File("schreiben")).FullName;
            var own = new AutomationPolicy(new PlaketteSettings { AiFolders = [local] }, environment: _ => null);
            foreach (var target in new[] { @"\\?\" + local + @"\..\a.plakette", @"\\?\" + local + @"\.\a.plakette" })
            {
                var ex = Assert.Throws<AutomationException>(() => own.PrepareWrite(target, false, [".plakette"]));
                Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Invalid, target), ex.Message);
                Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => own.PrepareRead(target)).Code);
            }
            Assert.Equal(@"\\?\" + local + @"\a.plakette", own.PrepareWrite(@"\\?\" + local + @"\a.plakette", false, [".plakette"]));
            // Ein Bibliotheksordner in dieser Schreibweise gilt aufgelöst
            var dotted = new AutomationPolicy(new PlaketteSettings { AiFolders = [local], LibraryFolders = [@"\\?\" + local + @"\x\..\bib"] }, environment: _ => null);
            var inLibrary = Path.Combine(local, "bib", "a.plakette");
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, AutomationStrings.Automation_Path_Library, inLibrary),
                Assert.Throws<AutomationException>(() => dotted.PrepareWrite(inLibrary, false, [".plakette"])).Message);

            // Am Namen erkannt, ohne Zugriff; die Vorsilbe zählt nicht, „...“ ist ein Name
            Assert.True(AutomationPolicy.HasDotSegment(@"\\?\C:\a\..\b"));
            Assert.True(AutomationPolicy.HasDotSegment(@"\\.\UNC\s\f\.\b"));
            Assert.True(AutomationPolicy.HasDotSegment("//?/C:/a/../b"));
            Assert.False(AutomationPolicy.HasDotSegment(@"\\?\C:\a\b"));
            Assert.False(AutomationPolicy.HasDotSegment(@"\\.\UNC\s\f\b"));
            Assert.False(AutomationPolicy.HasDotSegment(@"C:\a\...\b"));
            Assert.Null(AutomationPolicy.Canonical(@"\\?\UNC\c8fileserver\daten\Etiketten\..\Anderes"));
            Assert.Null(AutomationPolicy.Canonical(@"\\?\" + drive + @":\Etiketten\x\..\Bibliothek"));
            Assert.False(AutomationPolicy.Inside(@"\\?\UNC\c8fileserver\daten\Etiketten\..\Anderes\a", @"\\c8fileserver\daten\Etiketten"));
        }
        finally
        {
            PathGuard.DriveTarget = before;
            PathGuard.Configure(RemoteFileAccess.Ask, null);
        }
    }

    /// <summary>
    /// §6.8, SEC-039: In der Geräteschreibweise (<c>\\.\</c>, <c>//./</c>) löst <see cref="Path.GetFullPath(string)"/> „..“ über
    /// den Laufwerksteil hinweg auf (<c>\\.\C:\x\..\..\UNC\rechner\…</c> → <c>\\.\UNC\rechner\…</c>). Entschieden wird über den
    /// aufgelösten Pfad: ein anderer Rechner → <c>ai.path.remote</c>, ein Gerät (Named Pipe) → <c>ai.path.denied</c>, ohne
    /// Zugriff (Nachweis über <see cref="PathGuard.Decided"/>). Als Rechner dient nur die Loopback-Adresse; die Freigabe gibt es
    /// nicht.
    /// </summary>
    [WindowsFact]
    public void Punkte_in_der_Geraeteschreibweise_werden_aufgeloest_geprueft()
    {
        var drive = Path.GetPathRoot(Path.GetFullPath(_temp.Path))![0];
        var decided = new List<(string Path, string? Denial)>();
        void Handler(string path, string? denial) => decided.Add((path, denial));
        PathGuard.Decided += Handler;
        try
        {
            // Auch bei files.remote = allow und mit einem Ordner auf dem fremden Rechner in ai.folders
            PathGuard.Configure(RemoteFileAccess.Allow, ["c8vertraut"]);
            var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [_temp.Path, @"\\127.0.0.1\c8nichtda"] }, environment: _ => null);
            var cases = new (string Path, string Code)[]
            {
                ($@"\\.\{drive}:\x\..\..\UNC\127.0.0.1\c8nichtda\f.zpl", AutomationCodes.PathRemote),
                ($@"\\.\{drive}:\..\UNC\127.0.0.1\c8nichtda\f.zpl", AutomationCodes.PathRemote),
                ($"//./{drive}:/x/../../UNC/127.0.0.1/c8nichtda/f.zpl", AutomationCodes.PathRemote),
                ($@"\\.\{drive}:\x\..\..\GLOBALROOT\Device\Mup\127.0.0.1\c8nichtda\f.zpl", AutomationCodes.PathRemote),
                ($@"\\.\{drive}:\x\..\..\pipe\c8nichtda.zpl", AutomationCodes.PathDenied),
                ($@"\\.\{drive}:\..\pipe\c8nichtda.zpl", AutomationCodes.PathDenied),
            };
            foreach (var (path, code) in cases)
            {
                decided.Clear();
                Assert.Equal(code, Assert.Throws<AutomationException>(() => policy.PrepareRead(path)).Code);
                Assert.Equal(code, Assert.Throws<AutomationException>(() => policy.PrepareWrite(path, true, [".zpl"])).Code);
                // Schon der Pfad wie geschrieben wird im Bereich der KI abgelehnt, erlaubt wird keiner
                Assert.Contains(decided, d => d.Path == path && d.Denial is not null);
                Assert.DoesNotContain(decided, d => d.Denial is null);
                using (PathGuard.TrustedHostsOnly()) Assert.NotNull(PathGuard.Denial(path));
            }

            // Ohne Weg aus dem Laufwerk: weiterhin eine lokale Datei
            var file = Path.Combine(_temp.Path, "b.zpl");
            File.WriteAllText(file, "^XA^XZ");
            var local = $@"\\.\{file[..2]}\x\..{file[2..]}";
            Assert.Equal(@"\\.\" + file, policy.PrepareRead(local));
            using (PathGuard.TrustedHostsOnly()) Assert.Null(PathGuard.Denial(local));
        }
        finally
        {
            PathGuard.Decided -= Handler;
            PathGuard.Configure(RemoteFileAccess.Ask, null);
        }
    }

    /// <summary>§6.8: Datenströme (NTFS) umgehen die Endung – Schreib- und Leseziele mit „:“ nach dem Stamm werden abgelehnt.</summary>
    [WindowsFact]
    public void Datenstroeme_werden_abgelehnt()
    {
        var folder = _temp.Path;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "x");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        var policy = new AutomationPolicy(new PlaketteSettings { AiFolders = [folder] }, environment: _ => null);

        foreach (var name in new[] { "a.txt:x.zpl", "sub:x.zpl", "neu.zpl::$DATA" })
        {
            var path = Path.Combine(folder, name);
            Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(path, true, [".zpl"])).Code);
            Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareRead(path)).Code);
        }
        Assert.Equal("x", File.ReadAllText(Path.Combine(folder, "a.txt")));
        // Gewöhnliche Namen bleiben erlaubt
        Assert.Equal(Path.Combine(folder, "b.zpl"), policy.PrepareWrite(Path.Combine(folder, "b.zpl"), false, [".zpl"]));

        // Am Namen erkannt, ohne Zugriff
        Assert.True(AutomationPolicy.HasStream(@"C:\a\b.txt:x", windows: true));
        Assert.True(AutomationPolicy.HasStream(@"\\?\C:\a:x.zpl", windows: true));
        Assert.True(AutomationPolicy.HasStream(@"\\server\freigabe\a.txt:x.zpl", windows: true));
        Assert.False(AutomationPolicy.HasStream(@"\\?\C:\a\x.zpl", windows: true));
        Assert.False(AutomationPolicy.HasStream(@"C:\a\x.zpl", windows: true));
        Assert.False(AutomationPolicy.HasStream(@"C:\", windows: true));
    }

    [Fact]
    public void Doppelpunkt_ist_unter_Linux_und_macOS_ein_Zeichen_im_Namen()
    {
        Assert.False(AutomationPolicy.HasStream("/home/a/b:c.zpl", windows: false));
    }

    /// <summary>SEC-039: lesende Pfad-Argumente nur mit den Endungen unterstützter Formate und bis 32 MiB, ohne den Inhalt zu lesen.</summary>
    [Fact]
    public void Lesende_Pfade_nur_mit_unterstuetzter_Endung_und_bis_32_MiB()
    {
        var policy = new AutomationPolicy(new PlaketteSettings(), environment: _ => null);
        // Falsche Endung: abgelehnt, bevor die Datei gesucht wird (die Dateien gibt es gar nicht)
        foreach (var path in new[] { _temp.File(".ssh", "id_rsa"), _temp.File(".env"), _temp.File("geheim.json") })
            Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareRead(path)).Code);
        Assert.Equal(AutomationCodes.FileMissing, Assert.Throws<AutomationException>(() => policy.PrepareRead(_temp.File("fehlt.plakette"))).Code);

        var atLimit = _temp.File("gross.zpl");
        using (var stream = File.Create(atLimit)) stream.SetLength(AutomationLimits.MaxFileBytes);
        Assert.Equal(Path.GetFullPath(atLimit), policy.PrepareRead(atLimit));
        var above = _temp.File("zugross.plakette");
        using (var stream = File.Create(above)) stream.SetLength(AutomationLimits.MaxFileBytes + 1);
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareRead(above)).Code);
        // Endungen der Import-Module
        var module = _temp.File("x.sample");
        File.WriteAllText(module, "x");
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareRead(module)).Code);
        Assert.Equal(Path.GetFullPath(module), policy.PrepareRead(module, [".sample"]));
    }

    /// <summary>SEC-039, SEC-044: im Bereich der KI nur Rechner aus files.trustedHosts, ohne Rückfrage, Bestätigung oder files.remote = allow.</summary>
    [Fact]
    public void TrustedHostsOnly_laesst_nur_vertrauenswuerdige_Rechner_zu()
    {
        var blocked = new List<string>();
        void Handler(object? sender, string target) => blocked.Add(target);
        PathGuard.Blocked += Handler;
        try
        {
            PathGuard.Configure(RemoteFileAccess.Allow, ["fileserver"]);
            PathGuard.Confirm(@"\\c8-bestaetigt");
            Assert.Null(PathGuard.Denial(@"\\c8-fremd\s\a.png")); // außerhalb des Bereichs gilt files.remote = allow

            using (PathGuard.TrustedHostsOnly())
            {
                Assert.True(PathGuard.IsTrustedHostsOnly);
                Assert.NotNull(PathGuard.Denial(@"\\c8-fremd\s\a.png"));
                Assert.NotNull(PathGuard.Denial(@"\\c8-bestaetigt\s\a.png"));
                Assert.Null(PathGuard.Denial(@"\\fileserver\s\a.png"));
                using (PathGuard.TrustRemote()) Assert.NotNull(PathGuard.Denial(@"\\c8-fremd\s\a.png"));
                using (PathGuard.LocalOnly()) Assert.NotNull(PathGuard.Denial(@"\\fileserver\s\a.png"));
                Assert.Null(PathGuard.Denial(Path.Combine(Path.GetTempPath(), "lokal.png")));
            }
            Assert.False(PathGuard.IsTrustedHostsOnly);
            Assert.Empty(blocked); // keine Rückfrage aus dem Bereich der KI
        }
        finally
        {
            PathGuard.Blocked -= Handler;
            PathGuard.ResetForTests();
        }
    }

    [LinuxFact]
    public void Eigener_Ordner_unter_Linux_mit_0700_und_ohne_fremden_Besitzer_oder_Verknuepfung()
    {
        if (!OperatingSystem.IsLinux()) return; // LinuxFact; der Wächter für die Analyse der Plattform
        // XDG_RUNTIME_DIR gilt nur, wenn er allein dem Benutzer offensteht (0700 wie /run/user/<uid>); mit der üblichen umask
        // 022 bekäme ein neuer Ordner 0755, der eigene Ordner läge dann im echten ~/.local/state und der Test prüfte ihn nicht
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var runtime = _temp.File("run");
        Directory.CreateDirectory(runtime, Private);
        var policy = new AutomationPolicy(new PlaketteSettings(), environment: n => n == "XDG_RUNTIME_DIR" ? runtime : null);
        Assert.Equal(Path.Combine(runtime, AutomationPolicy.OwnFolderName), policy.OwnFolder);
        Assert.False(policy.OwnFolder.StartsWith("/tmp/plakette-ki", StringComparison.Ordinal));
        var target = Path.Combine(policy.OwnFolder, "a.plakette");

        Assert.Equal(target, policy.PrepareWrite(target, false, [".plakette"]));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(policy.OwnFolder));

        // Ein Ordner eines anderen Besitzers (Prüf-Haken: das Setzen der Rechte scheitert)
        AutomationPolicy.OwnerCheck = _ => false;
        try
        {
            Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => policy.PrepareWrite(target, false, [".plakette"])).Code);
        }
        finally
        {
            AutomationPolicy.OwnerCheck = null;
        }

        // Eine symbolische Verknüpfung an Stelle des Ordners
        var other = _temp.File("woanders");
        Directory.CreateDirectory(other);
        var runtime2 = _temp.File("run2");
        Directory.CreateDirectory(runtime2, Private);
        Directory.CreateSymbolicLink(Path.Combine(runtime2, "plakette-ki"), other);
        var linked = new AutomationPolicy(new PlaketteSettings(), environment: n => n == "XDG_RUNTIME_DIR" ? runtime2 : null);
        Assert.Equal(Path.Combine(runtime2, AutomationPolicy.OwnFolderName), linked.OwnFolder);
        Assert.Equal(AutomationCodes.PathDenied, Assert.Throws<AutomationException>(() => linked.PrepareWrite(Path.Combine(linked.OwnFolder, "a.plakette"), false, [".plakette"])).Code);
    }
}
