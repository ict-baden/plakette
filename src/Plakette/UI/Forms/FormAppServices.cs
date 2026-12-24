// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings.Policies;

namespace Plakette.UI.Forms;

/// <summary>Die Dienste der Formular-Laufzeit aus dem Zustand der App: Drucker, serielle Schnittstellen, geheime Werte, Schalter.</summary>
internal static class FormAppServices
{
    /// <summary>Die Dienste für eine Sitzung.</summary>
    public static FormServices For(AppState state)
    {
        var settings = state.Settings;
        return new FormServices
        {
            Printing = new FormPrinting(settings.Printers, state.ActivePrinter, state.Platform),
            // Zusammenführung B16/B17: serielle Schnittstellen über die Geräteschicht von B17
            Serial = new FormSerialPorts(Cli.DeviceCommand.SerialPorts),
            Secrets = new SecretsAdapter(),
            GlobalVariablesPath = settings.GlobalVariablesPath,
            UnsavedCounters = state.ActiveTab.Counters,
            StoreAllowed = FeatureSwitches.StoreAllowed(settings),
            Settings = settings,
            CustomZplAllowed = FeatureSwitches.IsEnabled(settings, FeatureSwitches.PrintCustomZpl),
            PrintToFileAllowed = FeatureSwitches.IsEnabled(settings, FeatureSwitches.PrintToFile),
            Databases = new DatabaseContext { LabelFolder = state.DocumentPath is { } path ? Path.GetDirectoryName(path) : null, DataSources = state.DataSources },
        };
    }

    /// <summary>Die Richtlinie der Formularaktionen aus den Einstellungen (Richtlinien gehen vor, B18).</summary>
    public static FormActionPolicy Policy(AppState state) => FormActionPolicy.From(state.Settings);
}

/// <summary>Die geheimen Werte des Programms (B18) als Quelle für die Anmeldung der Formularaktionen (Modul „forms“).</summary>
internal sealed class SecretsAdapter : Core.Extensibility.ISecretSource
{
    /// <inheritdoc/>
    public Core.Extensibility.SecretValue? Get(string moduleId, string key) => Core.Settings.Secrets.PlaketteSecrets.Current.Get(moduleId, key);
}
