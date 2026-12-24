// SPDX-License-Identifier: MIT
using System.Runtime.Versioning;
using Plakette.Core.Settings.Policies;
using Plakette.Services.Options;
using Plakette.Tests.TestSupport;

namespace Plakette.Tests.Security;

/// <summary>SEC-009: Vorgaben und Richtlinien des Rechners gelten nur, wenn nur Administratoren sie ändern können.</summary>
public sealed class MachineFileTrustTests
{
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Nur_Administratoren_und_SYSTEM_mit_Schreibrecht_gelten_als_sicher()
    {
        // So legt das MSI den Ordner an
        Assert.Null(MachineFileTrust.WindowsProblem("O:BAG:SYD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;BU)"));
        // Nur für Kinder vererbbar (CREATOR OWNER) zählt am Objekt selbst nicht
        Assert.Null(MachineFileTrust.WindowsProblem("O:SYD:PAI(A;OICIIO;FA;;;CO)(A;;FA;;;BA)(A;;0x1200a9;;;BU)"));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Schreibrecht_oder_Besitz_anderer_Konten_ist_unsicher()
    {
        string[] unsafeDescriptors =
        [
            "O:S-1-5-21-1-2-3-1001G:SYD:PAI(A;;FA;;;BA)",           // Besitzer ist ein Benutzer
            "O:SYD:(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;CI;0x6;;;BU)", // Benutzer dürfen anlegen (Standard von ProgramData)
            "O:BAD:(A;;0x1301bf;;;AU)",                               // Authentifizierte Benutzer: Ändern
            "O:BAD:(A;;GW;;;WD)",                                     // Jeder: generisch Schreiben
            "O:BAD:(A;;SD;;;IU)",                                     // INTERACTIVE: Löschen
            "O:BAD:(A;;WD;;;S-1-5-21-1-2-3-1001)",                    // ein Benutzer: Rechte ändern
            "O:BA",                                                    // keine DACL: jeder darf alles
        ];
        foreach (var sddl in unsafeDescriptors) Assert.True(MachineFileTrust.WindowsProblem(sddl) is not null, sddl);
    }

    [Fact]
    public void Linux_und_macOS_ohne_Schreibrecht_fuer_Gruppe_Andere_und_Benutzer()
    {
        var mode644 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        Assert.Null(MachineFileTrust.UnixProblem(mode644, currentUserCanWrite: false, isRoot: false));
        Assert.Null(MachineFileTrust.UnixProblem(mode644, currentUserCanWrite: true, isRoot: true));
        Assert.NotNull(MachineFileTrust.UnixProblem(mode644 | UnixFileMode.GroupWrite, false, false));
        Assert.NotNull(MachineFileTrust.UnixProblem(mode644 | UnixFileMode.OtherWrite, false, true));
        Assert.NotNull(MachineFileTrust.UnixProblem(mode644, currentUserCanWrite: true, isRoot: false));
    }

    [NotRootFact]
    public void Vom_Benutzer_angelegte_Richtlinie_wird_uebergangen_und_gemeldet()
    {
        using var temp = new TempFolder();
        var file = temp.File("policies.json");
        File.WriteAllText(file, "{ \"FormActionsStartPrograms\": \"Allow\", \"features.disabled\": [] }");
        // Ein Ordner des Benutzers: Er darf schreiben, die Datei gehört ihm
        Assert.NotNull(MachineFileTrust.Problem(file));
        var layers = SettingsLayers.Load([], [new ProtectedFileSettingsSource(file)]);
        Assert.False(layers.HasPolicies);
        Assert.Contains(layers.Problems, p => p.Contains(file, StringComparison.Ordinal));
    }

    [Fact]
    public void Geschuetzte_Datei_gilt()
    {
        using var temp = new TempFolder();
        var file = temp.File("policies.json");
        File.WriteAllText(file, "{ \"CheckForUpdates\": false }");
        var layers = SettingsLayers.Load([], [new ProtectedFileSettingsSource(file, _ => null)]);
        Assert.True(layers.HasPolicies);
        Assert.Null(MachineFileTrust.Problem(temp.File("fehlt.json")));
    }
}
