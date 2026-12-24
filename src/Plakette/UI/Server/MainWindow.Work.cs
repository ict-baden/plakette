// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia.Interactivity;
using Plakette.Core.Resources;

namespace Plakette.UI;

/// <summary>
/// Leiste unter der Seite, solange auf die Setzerei gewartet wird: Eine Vorlage wird geladen oder ein Vorgang läuft, und der
/// Benutzer kann abbrechen oder die Kopie auf diesem Computer nehmen. Im Designer steht ein laufender Vorgang in dessen eigener Leiste.
/// </summary>
public partial class MainWindow
{
    private void ShowServerWork()
    {
        var opening = _state.ServerOpening;
        bool work = opening is null && CurrentSlug != "designer" && _state.CanCancelServerWork;
        ServerWorkBar.IsVisible = opening is not null || work;
        ServerWorkCopy.IsVisible = opening?.Copy is not null;
        if (!ServerWorkBar.IsVisible) return;
        ServerWorkText.Text = opening is null or { IsWork: true } ? ServerStrings.Server_Lock_Busy
            : opening.Copy is { } copy ? string.Format(CultureInfo.CurrentCulture, ServerStrings.Server_Open_Loading, copy.ServerPath) : ServerStrings.Server_Open_LoadingAny;
    }

    private void ServerWorkCopy_Click(object? sender, RoutedEventArgs e) => _state.ServerOpening?.TakeCopy();

    private void ServerWorkCancel_Click(object? sender, RoutedEventArgs e)
    {
        if (_state.ServerOpening is { } opening) opening.Cancel.Cancel();
        else _state.CancelServerWork();
    }
}
