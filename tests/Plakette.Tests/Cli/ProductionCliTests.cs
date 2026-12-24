// SPDX-License-Identifier: MIT
using System.Text.Json;
using Plakette.Cli;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Platform;
using Plakette.Core.Printing;
using Plakette.Core.Production;
using Plakette.Core.Settings;
using Plakette.Tests.Production;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Cli;

/// <summary>
/// Befehlszeile der Produktion (Kapitel 14 IC-566, IC-569, IC-583, IC-584, IC-615, IC-616, IC-620, FO-265): protokoll,
/// freigeben, zurueckziehen, aenderungen, befehlsdatei, ueberwachen --einmal, api-token, --nur-lesen.
/// </summary>
[Collection(ProductionCollection.Name)]
public sealed class ProductionCliTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _settings;
    private readonly string _label;

    public ProductionCliTests()
    {
        _settings = _temp.File("einstellungen.json");
        SettingsStore.Save(new PlaketteSettings
        {
            Printers = [new PrinterDefinition("p1", "Datei", PrinterKind.File, _temp.File("aus.zpl"))],
            DefaultPrinterId = "p1",
            Production = new ProductionSettings { LogFolder = _temp.File("protokoll") },
        }, _settings);
        _label = _temp.File("vorlage.plakette");
        LabelFile.Save(ProductionMonitorTests.Document(), _label);
    }

    public void Dispose() => _temp.Dispose();

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var before = ProductionMonitor.Current;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error) { SettingsPath = _settings, Platform = () => new UnsupportedPlatform(), Production = true };
        var code = CommandLine.Run(args, context);
        Assert.Same(before, ProductionMonitor.Current); // der Lauf stellt den Monitor zurück
        return (code, output.ToString(), error.ToString());
    }

    private ProductionLog Log => new(_temp.File("protokoll"));

    [Fact]
    public void Protokoll_als_JSON_ist_reines_ASCII_und_die_Datei_bleibt_wie_sie_ist()
    {
        Assert.Equal(CommandLine.ExitOk, Run("drucken", _label, "--var", "Charge=„5 €“").Code);
        var show = Run("log", "show", "--json");
        Assert.Equal(CommandLine.ExitOk, show.Code);
        Assert.DoesNotContain(show.Out, c => c >= '\u0080');
        using var json = JsonDocument.Parse(show.Out);
        Assert.Contains(json.RootElement.EnumerateArray(), e => e.TryGetProperty("values", out var values) && values.GetProperty("Charge").GetString() == "„5 €“");
        // Das Protokoll selbst schreibt weiter lesbares UTF-8, sonst stimmte die Kette der Prüfsummen nicht mehr
        Assert.Contains("„5 €“", File.ReadAllText(Directory.GetFiles(_temp.File("protokoll"), "*.jsonl").Single()));
        Assert.Equal(CommandLine.ExitOk, Run("log", "verify").Code);
    }

    [Fact]
    public void Drucken_wird_protokolliert_und_protokoll_pruefen_meldet_den_Kontrollwert()
    {
        var print = Run("drucken", _label, "--var", "Charge=L5");
        var show = Run("protokoll");
        var verify = Run("log", "verify");

        Assert.Equal(0, print.Code);
        Assert.Equal(ProductionSource.CommandLine, Assert.Single(Log.Read()).Source);
        Assert.Contains("Gedruckt", show.Out);
        Assert.Equal(0, verify.Code);
        Assert.Contains("unversehrt", verify.Out);
        Assert.Contains(Log.Verify().LastHash, verify.Out);

        File.AppendAllText(Log.Files().Single(), "{\"prev\":\"x\",\"hash\":\"y\",\"entry\":{\"sequence\":2}}\n");
        var broken = Run("protokoll", "pruefen");
        Assert.Equal(CommandLine.ExitError, broken.Code);
        Assert.Contains("Zeile 2", broken.Err);
    }

    [Fact]
    public void Nur_lesen_an_beliebiger_Stelle_druckt_nichts()
    {
        var (code, _, error) = Run("drucken", "--nur-lesen", _label);

        // UX-014: abgelehnt (Bedienermodus) – Exitcode 4 wie in der Hilfe
        Assert.Equal(CommandLine.ExitRefused, code);
        Assert.Contains("Nur-lesen-Modus", error);
        Assert.False(File.Exists(_temp.File("aus.zpl")));
        Assert.Equal(ProductionEventKind.Blocked, Assert.Single(Log.Read()).Kind);
        // Umwandeln (kein Drucker) geht weiter
        Assert.Equal(0, Run("--read-only", "umwandeln", _label, _temp.File("x.zpl")).Code);
    }

    [Fact]
    public void Nur_lesen_auch_ohne_Protokoll_in_Tests_der_Befehlszeile()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(["drucken", _label, "--read-only"], new CliContext(output, error) { SettingsPath = _settings, Platform = () => new UnsupportedPlatform() });

        Assert.Equal(CommandLine.ExitRefused, code);
        Assert.False(File.Exists(_temp.File("aus.zpl")));
        Assert.Empty(Log.Read());
        Assert.Null(ProductionMonitor.Current);
    }

    [Fact]
    public void Freigeben_mit_Bestaetigung_Freigaben_Aenderungen_und_Zurueckziehen()
    {
        string user = Signature.CurrentUser();
        string name = user.Contains('\\') ? user[(user.LastIndexOf('\\') + 1)..] : user;

        var wrong = Run("freigeben", _label, "--bestaetigung", "niemand-" + name);
        var approve = Run("approve", _label, "--confirm", name, "--comment", "Freigegeben für Linie 3");
        var list = Run("freigaben");
        var changes = Run("aenderungen", _label);
        var revoke = Run("zurueckziehen", _label, "--bestaetigung", name, "--grund", "Text falsch");
        var listAll = Run("approvals", "--all");

        Assert.Equal(CommandLine.ExitError, wrong.Code);
        Assert.Contains(user, wrong.Err);
        Assert.Equal(0, approve.Code);
        Assert.Contains(TemplateHash.OfFile(_label), approve.Out);
        Assert.Contains("Freigegeben für Linie 3", list.Out);
        Assert.Contains("Freigegeben", changes.Out);
        Assert.Contains("freigegeben von", changes.Out);
        Assert.Equal(0, revoke.Code);
        Assert.Contains("Text falsch", listAll.Out);
        Assert.Equal([ProductionEventKind.Approved, ProductionEventKind.Revoked], Log.Read().Select(e => e.Kind));
    }

    [Fact]
    public void Befehlsdatei_ueberwachen_einmal_und_Pruefbericht()
    {
        File.WriteAllText(_temp.File("auftrag.job"), "LABEL vorlage\nSET Charge=X1\nPRINT 2\n");
        var run = Run("befehlsdatei", _temp.File("auftrag.job"));
        Assert.Contains("X1", File.ReadAllText(_temp.File("aus.zpl")));
        var folder = _temp.File("eingang");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.json"), "{ \"label\": \"vorlage\", \"Charge\": \"X2\" }");
        var watch = Run("watch", folder, "--template-folder", _temp.Path, "--once");
        var export = Run("protokoll", "export", _temp.File("bericht.html"));
        var json = Run("protokoll", "export", _temp.File("bericht.json"), "--von", "2000-01-01");

        Assert.Equal(0, run.Code);
        Assert.Equal(0, watch.Code);
        Assert.True(File.Exists(Path.Combine(folder, "Erledigt", "a.json")));
        Assert.Equal(0, export.Code);
        Assert.Contains("Prüfbericht", File.ReadAllText(_temp.File("bericht.html")));
        Assert.Equal(0, json.Code);
        using var document = JsonDocument.Parse(File.ReadAllText(_temp.File("bericht.json")));
        Assert.True(document.RootElement.GetProperty("entries").GetArrayLength() >= 2);
        Assert.Contains(Log.Read(), e => e.Kind == ProductionEventKind.Exported);
    }

    [Fact]
    public void Nachdrucken_ueber_die_Befehlszeile_mit_Grund()
    {
        Run("drucken", _label, "--var", "Charge=N1");
        var id = Log.Read()[0].Id;
        File.Delete(_temp.File("aus.zpl"));

        var noReason = Run("protokoll", "nachdrucken", id);
        var reprint = Run("log", "reprint", id, "--reason", "Drucker hatte Stau");
        var unknown = Run("log", "reprint", "gibtsnicht", "--reason", "x");

        Assert.Equal(CommandLine.ExitError, noReason.Code);
        Assert.Equal(0, reprint.Code);
        Assert.Contains("N1", File.ReadAllText(_temp.File("aus.zpl")));
        Assert.Equal(CommandLine.ExitError, unknown.Code);
        Assert.Equal(id, Log.Read().Last().ReprintOf);
    }

    [Fact]
    public void Api_Token_wird_einmal_gezeigt_und_nur_als_Hash_gespeichert()
    {
        var (code, output, _) = Run("api-token");

        Assert.Equal(0, code);
        var token = output.Trim().Split(' ').Last();
        var settings = SettingsStore.Load(_settings);
        Assert.True(ApiToken.Matches(token, settings.Production.Api.TokenHash));
        Assert.DoesNotContain(token, File.ReadAllText(_settings));
    }

    [Fact]
    public void Hilfe_nennt_die_Befehle_der_Produktion()
    {
        var (code, output, _) = Run("protokoll", "--hilfe");
        var all = Run("--hilfe");

        Assert.Equal(0, code);
        Assert.Contains("protokoll pruefen", output);
        Assert.Contains("befehlsdatei", all.Out);
        Assert.Contains("--nur-lesen", all.Out);
    }
}
