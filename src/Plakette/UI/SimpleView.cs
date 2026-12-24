// SPDX-License-Identifier: MIT
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Plakette.Core.Model;
using Plakette.Core.Resources;
using Plakette.Core.Settings;
using Plakette.UI.Designer;

namespace Plakette.UI;

/// <summary>
/// Die einfache Ansicht an einer Stelle (<see cref="PlaketteSettings.ViewMode"/>): welche Seiten, Werkzeuge und
/// Eigenschaftskarten sie ausblendet, ob ein Etikett Funktionen der vollständigen Ansicht nutzt, und das Binden von
/// Steuerelementen an die Ansicht. Ausgeblendet wird nur Oberfläche – das Etikett und alle Funktionen bleiben erhalten,
/// Befehle über Tastenkürzel, Befehlszeile und KI wirken weiter.
/// </summary>
internal static class SimpleView
{
    /// <summary>Seiten der Navigation, die die einfache Ansicht ausblendet (Kürzel aus <see cref="MainWindow.PageSlugs"/>).</summary>
    public static readonly IReadOnlyList<string> HiddenPages = ["formulare", "bibliothek", "datenquellen", "verlauf"];

    /// <summary>Werkzeuge des Werkzeugkastens in der einfachen Ansicht (ein QR-Code ist ein Barcode).</summary>
    public static readonly IReadOnlyList<ItemKind> Tools =
        [ItemKind.Text, ItemKind.Barcode, ItemKind.Image, ItemKind.Symbol, ItemKind.Line, ItemKind.Rectangle, ItemKind.Ellipse];

    /// <summary>Objektarten, die die einfache Ansicht selbst anlegen und bearbeiten kann.</summary>
    private static readonly Type[] SimpleItemTypes =
        [typeof(TextItem), typeof(BarcodeItem), typeof(ImageItem), typeof(SymbolItem), typeof(LineItem), typeof(RectangleItem),
         typeof(EllipseItem), typeof(GroupItem)];

    /// <summary>Gilt die einfache Ansicht?</summary>
    public static bool IsSimple(PlaketteSettings settings) => settings?.ViewMode == ViewMode.Simple;

    /// <summary>
    /// Zeigt die Navigation die Seite in der Ansicht? Mit einer eingerichteten Setzerei (<paramref name="server"/>) bleibt die Bibliothek
    /// auch in der einfachen Ansicht, als schlichte Liste der gemeinsamen Vorlagen.
    /// </summary>
    public static bool ShowsPage(string slug, bool simple, bool server = false) => !simple || !HiddenPages.Contains(slug) || server && slug == "bibliothek";

    /// <summary>Zeigt der Werkzeugkasten das Werkzeug in der Ansicht?</summary>
    public static bool ShowsTool(ItemKind kind, bool simple) => !simple || Tools.Contains(kind);

    /// <summary>
    /// Karten der Eigenschaften, die nur die vollständige Ansicht zeigt (Titel in der Sprache der Oberfläche): Druck- und
    /// Geräteeinstellungen, Produktion, Bedingungen, relative Lage, Prüfziffern und Feinheiten der Barcodes, Effekte.
    /// Grundlegendes – Inhalt, Lage und Größe, Schrift, Barcode-Art, Drehung, Strich und Füllung – bleibt.
    /// </summary>
    public static bool IsExpertCard(string title) => ExpertCards().Contains(title);

    private static HashSet<string> ExpertCards() => new(StringComparer.Ordinal)
    {
        ArrangeStrings.Arrange_Relative_Card, ArrangeStrings.Arrange_Props_ConditionCard, DesignerStrings.Designer_Props_ConditionCard,
        DesignerStrings.Designer_Props_Appearance, DesignerStrings.Designer_Props_Printing, DesignerStrings.Designer_Props_DocumentCard,
        CatalogStrings.Catalog_Card_Title,
        BarcodeStrings.Barcode_Card_CheckDigit, BarcodeStrings.Barcode_Card_Details, BarcodeStrings.Barcode_Card_BearerBar,
        BarcodeStrings.Barcode_Card_TwoD, BarcodeStrings.Barcode_Card_DataBar, BarcodeStrings.Barcode_Card_Rules,
        TextStrings.Text_Props_EffectsCard, TextStrings.Text_Props_MaskCard, ObjectStrings.Object_Props_TextFit, ObjectStrings.Object_Props_Boundaries,
        ImageStrings.Image_Props_ClipCard, ImageStrings.Image_Background_Card,
        JobStrings.Job_Ui_ModeCard, JobStrings.Job_Ui_CutterCard, JobStrings.Job_Ui_LayoutCard, JobStrings.Job_Ui_VariableLengthCard,
        JobStrings.Job_Ui_ZplCard, JobStrings.Job_Ui_JobCard, JobStrings.Job_Ui_StoreCard, JobStrings.Job_Ui_PrinterCard,
        JobStrings.Job_Ui_PrintItemCard, JobStrings.Job_Ui_ReadCard, JobStrings.Job_Ui_RfidCard,
        ProductionStrings.Production_Batch_Card, ProductionStrings.Production_Import_Card,
        DeviceStrings.Device_Ui_PrintPathCard, DeviceStrings.Device_Ui_SheetCard, DeviceStrings.Device_Ui_SerialCard,
        FormStrings.Form_Ui_GroupVariableEvents,
    };

    /// <summary>
    /// Nutzt das Dokument Funktionen, die die einfache Ansicht nicht zeigt (Variablen, Funktionen, Datenbanken, Formulare,
    /// Bedingungen, weitere Objektarten)? Dann weist der Designer dezent darauf hin.
    /// </summary>
    public static bool UsesFullFeatures(LabelDocument? document)
    {
        if (document is null) return false;
        if ((document.Forms?.Count ?? 0) > 0 || (document.SolutionVariables?.Count ?? 0) > 0) return true;
        foreach (var label in document.Labels ?? [])
        {
            if (label is null) continue;
            if ((label.Variables?.Count ?? 0) > 0 || (label.Functions?.Count ?? 0) > 0 || (label.Databases?.Count ?? 0) > 0
                || (label.DatabaseLinks?.Count ?? 0) > 0) return true;
        }
        return ItemTree.All(document).Any(l => l.Item.Condition is not null || !SimpleItemTypes.Contains(l.Item.GetType()));
    }

    /// <summary>
    /// Ruft <paramref name="apply"/> mit „einfach?“ jetzt und nach jedem Wechsel der Ansicht auf, solange
    /// <paramref name="owner"/> im Baum hängt (beim Anhängen wird nachgeholt). Vor dem ersten Anhängen aufrufen.
    /// </summary>
    public static void Watch(Control owner, AppState state, Action<bool> apply)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(apply);
        void OnSettings(PlaketteSettings old, PlaketteSettings now)
        {
            if (old.ViewMode != now.ViewMode) apply(IsSimple(now));
        }
        apply(IsSimple(state.Settings));
        owner.WhileAttached(() =>
        {
            apply(IsSimple(state.Settings));
            state.SettingsChanged += OnSettings;
        }, () => state.SettingsChanged -= OnSettings);
    }

    /// <summary>
    /// Stellt die Ansicht um (wirkt sofort, ohne Neustart) und sagt kurz, was sich geändert hat. Nichts, wenn eine
    /// Richtlinie die Ansicht festlegt (dann ein Hinweis) oder sie schon gilt.
    /// </summary>
    public static void Switch(AppState state, ViewMode mode)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Settings.ViewMode == mode) return;
        if (state.IsLocked(nameof(PlaketteSettings.ViewMode)))
        {
            state.Report(NoticeKind.Warning, OptionsStrings.Options_View_Locked);
            return;
        }
        state.UpdateSettings(s => s with { ViewMode = mode });
        state.Report(NoticeKind.Info, mode == ViewMode.Simple ? OptionsStrings.Options_View_NowSimple : OptionsStrings.Options_View_NowFull);
    }

    /// <summary>Blendet die Steuerelemente in der einfachen Ansicht aus (nur für Elemente, deren Sichtbarkeit sonst niemand setzt).</summary>
    public static void HideInSimple(AppState state, params Control[] controls)
    {
        foreach (var control in controls) Watch(control, state, simple => control.IsVisible = !simple);
    }

    /// <summary>
    /// Gezeichnetes Symbol einer Ansicht (die Symbolschrift hat keins): einfach = ein Etikett mit zwei Zeilen, vollständig =
    /// vier Bereiche. Folgt Hell/Dunkel über die Textfarbe.
    /// </summary>
    public static Control Icon(ViewMode mode, double size)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(mode == ViewMode.Simple
                ? "M1.5,3.5 H14.5 V12.5 H1.5 Z M4,6.5 H12 M4,9.5 H9.5"
                : "M1.5,1.5 H7 V7 H1.5 Z M9,1.5 H14.5 V7 H9 Z M1.5,9 H7 V14.5 H1.5 Z M9,9 H14.5 V14.5 H9 Z"),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        path.SetResource(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
        return path;
    }
}
