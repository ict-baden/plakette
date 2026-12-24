// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Printing;
using Plakette.Core.Resources;

namespace Plakette.UI.Print;

/// <summary>Ein Eintrag der Druckerauswahl.</summary>
public abstract record PrinterEntry
{
    /// <summary>Anzeigename.</summary>
    public abstract string Label { get; }

    /// <summary>Zweite Zeile: Art und Auflösung.</summary>
    public abstract string Detail { get; }

    /// <summary>Überschrift über dem ersten Eintrag einer Gruppe; null bei allen anderen.</summary>
    public string? Group { get; init; }

    /// <summary>Steht über dem Eintrag eine Überschrift?</summary>
    public bool StartsGroup => Group is not null;

    /// <summary>Text für Bildschirmleser und Tastatursuche.</summary>
    public sealed override string ToString() => Label;
}

/// <summary>Ein eingerichteter Drucker: Name, darunter Art und Auflösung.</summary>
/// <param name="Printer">Der eingerichtete Drucker.</param>
public sealed record PrinterChoice(PrinterDefinition Printer) : PrinterEntry
{
    /// <summary>Anzeigename (ohne Namen die Adresse).</summary>
    public override string Label => string.IsNullOrWhiteSpace(Printer.Name) ? Printer.Address : Printer.Name;

    /// <summary>Art und Auflösung, z. B. „Netzwerk · 203 dpi“.</summary>
    public override string Detail => string.Format(CultureInfo.CurrentCulture, PrintStrings.Print_Page_PrinterDetail, MainWindow.KindLabel(Printer.Kind), Printer.Dpi);
}
