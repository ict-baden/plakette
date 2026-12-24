// SPDX-License-Identifier: MIT
namespace Plakette.Core.Printing;

/// <summary>
/// Wie weit ein Auftrag auf dem Weg zum Drucker kam. Danach richtet sich, was nach einem Fehler geschehen darf: Nur was sicher
/// nicht gesendet ist, geht an den nächsten Drucker einer Gruppe und gibt seine Zählernummern zurück
/// (<see cref="Data.DataJob.Settle(SendState)"/>) – sonst gäbe es Etiketten und Seriennummern doppelt.
/// </summary>
public enum SendState
{
    /// <summary>Nichts gesendet: Adresse, Verbindung, Sperre, Fehler des Druckers vor dem Senden, Fehler in den Daten.</summary>
    NotSent,
    /// <summary>Das Senden hatte begonnen und endete mit einem Fehler oder Abbruch: Etiketten können schon gedruckt sein.</summary>
    Unclear,
    /// <summary>Gesendet.</summary>
    Sent,
}

/// <summary>
/// Fehler beim Senden (übersetzte Meldung) mit der Angabe, wie weit der Auftrag kam. Transporte und Plattformen werfen eine
/// einfache <see cref="IOException"/>, solange nichts gesendet ist, und diese hier, sobald das erste Byte unterwegs war.
/// </summary>
public sealed class TransportException(string message, SendState state, Exception? inner = null) : IOException(message, inner)
{
    /// <summary>Wie weit der Auftrag kam.</summary>
    public SendState State { get; } = state;

    /// <summary>Der Fehler eines Transports: nach dem ersten Byte mit <see cref="SendState.Unclear"/>, vorher eine einfache <see cref="IOException"/>.</summary>
    public static IOException After(bool started, string message, Exception? inner = null) =>
        started ? new TransportException(message, SendState.Unclear, inner) : new IOException(message, inner);
}

/// <summary>Abbruch durch den Benutzer, nachdem das Senden begonnen hatte: Ein Teil des Auftrags kann gedruckt sein.</summary>
public sealed class SendCanceledException(Exception? inner, CancellationToken token)
    : OperationCanceledException(inner?.Message ?? new OperationCanceledException().Message, inner, token)
{
    /// <summary>Bricht ab, wenn <paramref name="ct"/> es verlangt: nach dem ersten Byte mit dieser Ausnahme, vorher wie sonst.</summary>
    public static void ThrowIfRequested(bool started, CancellationToken ct)
    {
        if (started && ct.IsCancellationRequested) throw new SendCanceledException(null, ct);
        ct.ThrowIfCancellationRequested();
    }
}

/// <summary>Der Sendezustand hinter einer Ausnahme.</summary>
public static class SendStates
{
    /// <summary>
    /// Wie weit kam ein Auftrag, der mit <paramref name="exception"/> endete? Einfache <see cref="IOException"/> und
    /// <see cref="NotSupportedException"/> werfen die Sendewege nur vor dem ersten Byte, ein Abbruch ohne eigene Angabe ebenso;
    /// alles Unerwartete gilt im Zweifel als unklar.
    /// </summary>
    public static SendState Of(Exception exception) => exception switch
    {
        TransportException transport => transport.State,
        SendCanceledException => SendState.Unclear,
        Forms.FormActionException action => action.SendState,
        IOException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException => SendState.NotSent,
        _ => SendState.Unclear,
    };
}
