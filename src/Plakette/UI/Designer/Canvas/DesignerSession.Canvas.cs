// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Plakette.Core.Data;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Designer;

/// <summary>Eine Hilfslinie auf der Fläche (aus dem Lineal gezogen): waagerecht in Höhe Y oder senkrecht bei X (mm).</summary>
/// <param name="Horizontal">Waagerecht (aus dem oberen Lineal).</param>
/// <param name="PositionMm">Lage in mm auf der Seite.</param>
internal sealed record GuideLine(bool Horizontal, double PositionMm);

/// <summary>Aufgenommene Stileigenschaften für „Format übertragen“: JSON-Name → Wert, und die Objektart der Quelle.</summary>
/// <param name="SourceType">Objektart der Quelle (Anzeige).</param>
/// <param name="Properties">Die Eigenschaften (JSON-Namen in camelCase) mit ihren Werten.</param>
internal sealed record FormatPaint(string SourceType, IReadOnlyDictionary<string, JsonNode?> Properties);

/// <summary>
/// Arbeitsfläche (B3): Zwischenablage (eigenes Format, Text → Textobjekt, Bild → Bildobjekt, Einfügen an der Maus), Format
/// übertragen, Text direkt bearbeiten, freie Drehung, Ankerpunkt, Größe per Tastatur, Tab-Auswahl, Hilfslinien,
/// zusammengesetzte Schritte und ein eigener Rückgängig-Verlauf je Reiter.
/// </summary>
internal sealed partial class DesignerSession
{
    /// <summary>Kennung des Zwischenablage-Formats für Objekte (samt ihren Ebenen und eingebetteten Dateien).</summary>
    public const string ItemsFormat = "application/x-plakette-items+json";

    /// <summary>Kennung des Zwischenablage-Formats für ein ganzes Etikett (Datei).</summary>
    public const string DocumentFormat = "application/x-plakette-document+json";

    // Reiter, dessen Etikett die Sitzung zeigt, und der gemerkte Zustand der anderen Reiter
    private DocumentTab _tab;
    private readonly Dictionary<DocumentTab, TabState> _tabStates = new(ReferenceEqualityComparer.Instance);
    private int _transactionDepth;
    private bool _transactionChanged;
    private DocumentSnapshot? _transactionBefore;
    private string? _transactionDescription;

    private sealed record TabState(UndoHistory History, List<string> Selection, int LabelIndex, string? PageId, List<GuideLine> Guides);

    /// <summary>Hilfslinien der Fläche (je Reiter; je Etikettdatei in den Einstellungen gemerkt, <see cref="SaveGuides"/>).</summary>
    public List<GuideLine> Guides { get; private set; } = [];

    /// <summary>Merkt die Hilfslinien des Etiketts in den Einstellungen (nur mit Datei; ohne Linien wird der Eintrag entfernt).</summary>
    public void SaveGuides()
    {
        if (_state.DocumentPath is not { } path) return;
        var horizontal = Guides.Where(g => g.Horizontal).Select(g => g.PositionMm).ToList();
        var vertical = Guides.Where(g => !g.Horizontal).Select(g => g.PositionMm).ToList();
        var known = Core.Settings.ViewMemory.GuidesFor(_state.Settings, path);
        if (known is null && horizontal.Count + vertical.Count == 0) return;
        if (known is not null && known.Horizontal.SequenceEqual(horizontal.Select(v => Math.Round(v, 3)))
            && known.Vertical.SequenceEqual(vertical.Select(v => Math.Round(v, 3)))) return;
        _state.UpdateSettings(s => Core.Settings.ViewMemory.WithGuides(s, path, horizontal, vertical));
    }

    /// <summary>Die gemerkten Hilfslinien des Etiketts der aktiven Datei (sonst keine).</summary>
    private List<GuideLine> StoredGuides()
    {
        if (Core.Settings.ViewMemory.GuidesFor(_state.Settings, _state.DocumentPath) is not { } stored) return [];
        return [.. stored.Horizontal.Select(v => new GuideLine(true, v)), .. stored.Vertical.Select(v => new GuideLine(false, v))];
    }

    // ================= Reiter =================

    /// <summary>
    /// Anderer Reiter: Verlauf, Auswahl, Seite und Hilfslinien des bisherigen merken, die des neuen holen (oder neu
    /// beginnen). So gilt Rückgängig je Reiter, auch über Wechsel hinweg (IC-336).
    /// </summary>
    private void SwitchTabState()
    {
        if (_state.Tabs.Contains(_tab))
            _tabStates[_tab] = new TabState(History, _selection.ToList(), _labelIndex, _pageId, Guides);
        _tab = _state.ActiveTab;
        foreach (var gone in _tabStates.Keys.Where(t => !_state.Tabs.Contains(t)).ToList()) _tabStates.Remove(gone);
        ResetView();
        if (_tabStates.Remove(_tab, out var saved))
        {
            History = saved.History;
            _selection.AddRange(saved.Selection);
            _labelIndex = saved.LabelIndex;
            _pageId = saved.PageId;
            Guides = saved.Guides;
        }
        else
        {
            History = new UndoHistory();
            Guides = StoredGuides();
        }
    }

    /// <summary>
    /// Das Etikett der Datei, das der Designer im aktiven Reiter zeigt bzw. beim nächsten Mal zeigt (die Seite kann gerade
    /// verborgen sein und einen Wechsel des Reiters oder der Datei noch nicht kennen).
    /// </summary>
    internal int ShownLabelIndex
    {
        get
        {
            if (!ReferenceEquals(_tab, _state.ActiveTab)) return _tabStates.TryGetValue(_state.ActiveTab, out var saved) ? Math.Max(0, saved.LabelIndex) : 0;
            return ReferenceEquals(_document, _state.Document) ? LabelIndex : 0;
        }
    }

    // ================= Zusammengesetzte Schritte =================

    /// <summary>
    /// Beginnt einen zusammengesetzten Schritt: alle Änderungen bis zum Ende (Dispose) ergeben einen Eintrag im Verlauf
    /// (verschachtelbar; es zählt der äußerste).
    /// </summary>
    public IDisposable BeginTransaction(string description)
    {
        if (_transactionDepth++ == 0)
        {
            if (_gestureBefore is not null) EndGesture();
            History.EndMerge();
            _transactionBefore = DocumentSnapshot.Capture(Document);
            _transactionDescription = description;
            _transactionChanged = false;
        }
        return new Transaction(this);
    }

    private void EndTransaction()
    {
        if (--_transactionDepth > 0) return;
        var before = _transactionBefore;
        _transactionBefore = null;
        if (before is null || !_transactionChanged) return;
        var after = DocumentSnapshot.Capture(Document);
        if (after.SameAs(before)) return;
        History.Record(before, null, _transactionDescription);
        History.EndMerge();
        _known = after;
        HistoryChanged?.Invoke();
    }

    private sealed class Transaction(DesignerSession session) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            session.EndTransaction();
        }
    }

    // ================= Seiten und Etiketten =================

    /// <summary>Legt eine Seite (Rolle und Seite des Materials) im bearbeiteten Etikett an und bearbeitet sie.</summary>
    public LabelPage? AddPage(PageRole role, PageSide side)
    {
        var label = CurrentLabel;
        if (label.FindPage(role, side) is { } existing)
        {
            SelectPage(LabelIndex, existing);
            return existing;
        }
        var page = new LabelPage { Role = role, Side = side };
        Edit(_ =>
        {
            var ids = (label.Pages ?? []).Where(p => p is not null).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            for (int n = (label.Pages?.Count ?? 0) + 1; ; n++)
            {
                page.Id = "page-" + n.ToString(CultureInfo.InvariantCulture);
                if (!ids.Contains(page.Id)) break;
            }
            (label.Pages ??= []).Add(page);
        }, description: string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_History_AddPage, PageTabs.PageName(page)));
        SelectPage(LabelIndex, page);
        return page;
    }

    /// <summary>Entfernt eine Seite (nicht die Hauptseite) samt ihren Objekten; bearbeitet wird danach die Hauptseite.</summary>
    public bool RemovePage(LabelPage page)
    {
        var label = CurrentLabel;
        if (ReferenceEquals(page, label.MainPage) || !(label.Pages ?? []).Contains(page)) return false;
        bool changed = Edit(_ => label.Pages!.Remove(page), description: string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_History_RemovePage, PageTabs.PageName(page)));
        SelectPage(LabelIndex, null);
        return changed;
    }

    /// <summary>Legt ein weiteres Etikett in der Datei an (gleiche Einrichtung wie das bearbeitete) und bearbeitet es.</summary>
    public LabelDefinition AddLabel()
    {
        var setup = LabelFile.Deserialize(LabelFile.Serialize(new LabelDocument { Setup = Setup })).Setup;
        var label = new LabelDefinition { Setup = setup };
        Edit(d =>
        {
            var ids = d.Labels.Where(l => l is not null).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
            for (int n = d.Labels.Count + 1; ; n++)
            {
                label.Id = "label-" + n.ToString(CultureInfo.InvariantCulture);
                if (!ids.Contains(label.Id)) break;
            }
            d.Labels.Add(label);
        }, description: CanvasStrings.Canvas_History_AddLabel);
        SelectPage(Document.Labels.IndexOf(label), null);
        return label;
    }

    /// <summary>Entfernt ein Etikett der Datei (nicht das einzige); bearbeitet wird danach das erste.</summary>
    public bool RemoveLabel(int index)
    {
        if (Document.Labels.Count <= 1 || index < 0 || index >= Document.Labels.Count) return false;
        var label = Document.Labels[index];
        bool changed = Edit(d => d.Labels.Remove(label), description: CanvasStrings.Canvas_History_RemoveLabel);
        _labelIndex = -1;
        SelectPage(0, null);
        return changed;
    }

    // ================= Auswahl per Tastatur =================

    /// <summary>Tab/Umschalt+Tab: nächstes bzw. voriges wählbares Objekt der Seite (in Zeichenreihenfolge, ringsum).</summary>
    public LabelItem? SelectNext(bool backwards)
    {
        var candidates = (EnteredGroup?.Items ?? Items).Where(i => i is not null && i.Visible && IsLayerShown(i)).ToList();
        if (candidates.Count == 0) return null;
        int index = SingleItem is { } current ? candidates.IndexOf(current) : -1;
        int next = index < 0 ? (backwards ? candidates.Count - 1 : 0) : (index + (backwards ? -1 : 1) + candidates.Count) % candidates.Count;
        Select([candidates[next].Id]);
        return candidates[next];
    }

    // ================= Größe, Drehung, Anker =================

    /// <summary>
    /// Umschalt+Pfeiltasten: ändert die Größe der Auswahl an der rechten bzw. unteren Kante um einen Rasterschritt
    /// (<paramref name="fine"/>: 0,1 mm); Objekte ohne eigene Größe bleiben. Wie Pfeiltasten ein Schritt.
    /// </summary>
    public bool ResizeBy(int directionX, int directionY, bool fine)
    {
        long now = Time.GetTimestamp();
        if (_lastNudge is { } last && Time.GetElapsedTime(last, now) >= NudgePause) History.EndMerge();
        _lastNudge = now;
        var items = MovableSelection.Where(i => HandlesFor(i) != ResizeHandle.None).ToList();
        if (items.Count == 0) return false;
        double step = DesignerGeometry.NudgeStep(GridMm, fine);
        return Edit(_ =>
        {
            foreach (var item in items)
            {
                var original = ModelBoundsOf(item);
                var handles = HandlesFor(item);
                double dw = (handles & ResizeHandle.Right) != 0 ? directionX * step : 0;
                double dh = (handles & ResizeHandle.Bottom) != 0 ? directionY * step : 0;
                var next = original with
                {
                    Width = Math.Max(DesignerGeometry.MinSizeMm, original.Width + dw),
                    Height = Math.Max(DesignerGeometry.MinSizeMm, original.Height + dh),
                };
                ApplyBounds(item, next, original);
            }
        }, "resize-keys", DescribeSelection(CanvasStrings.Canvas_History_Resize, CanvasStrings.Canvas_History_ResizeMany));
    }

    /// <summary>Setzt den Drehwinkel (Eigenschaft „Drehwinkel“): um den Ankerpunkt, der stehen bleibt (Spezifikation §3).</summary>
    public bool SetAngle(LabelItem item, double angle) =>
        Edit(_ => item.Angle = ItemGeometry.NormalizeAngle(DesignerGeometry.Clean(angle)), "angle:" + item.Id, Describe(CanvasStrings.Canvas_History_Rotate, item));

    /// <summary>
    /// Setzt den Ankerpunkt, ohne dass das Objekt wandert (Strg+Klick auf einen Anfasser): X/Y kommen auf den neuen Punkt
    /// des umschließenden Rechtecks.
    /// </summary>
    public bool SetAnchor(LabelItem item, AnchorPoint anchor)
    {
        if (item.Anchor == anchor) return false;
        var bounds = ModelBoundsOf(item);
        var (oldX, oldY) = ItemGeometry.AnchorFraction(item.Anchor);
        var (newX, newY) = ItemGeometry.AnchorFraction(anchor);
        return Edit(_ =>
        {
            item.Anchor = anchor;
            // Gruppe: der Rahmen bestimmt den Ursprung der Kinder – der Rahmen bleibt, also wandert der Ankerpunkt am Rahmen
            double width = item is GroupItem g ? g.WidthMm : bounds.Width, height = item is GroupItem h ? h.HeightMm : bounds.Height;
            MoveBy(item, (newX - oldX) * width, (newY - oldY) * height);
        }, description: Describe(CanvasStrings.Canvas_History_Anchor, item));
    }

    /// <summary>Text direkt auf der Fläche bearbeiten (F2, Strg+Doppelklick): setzt den Inhalt als ein Schritt.</summary>
    public bool SetTextContent(LabelItem item, string content)
    {
        content ??= "";
        return item switch
        {
            TextItemBase text when text.Content != content => Edit(_ => text.Content = content, description: CanvasStrings.Canvas_History_SetText),
            _ => false,
        };
    }

    /// <summary>Lässt sich das Objekt direkt auf der Fläche bearbeiten (Text, Textfeld, Text auf Bogen)?</summary>
    public static bool CanEditInline(LabelItem item) => item is TextItemBase;

    /// <summary>Fügt ein Objekt in das aufgezogene Rechteck (mm) ein: Objekte mit eigener Größe bekommen sie, Text nur die Lage.</summary>
    public LabelItem InsertInRect(LabelItem item, RectMm rect)
    {
        // OB-265: Barcode im Rahmen – Strichhöhe = aufgezogene Höhe minus Klarschrift (mindestens 1 mm), die Breite wählt die Modulbreite
        if (item is BarcodeItem barcode && (rect.Width >= 1 || rect.Height >= 1))
        {
            // Erst die Modulbreite (sie bestimmt auch die Höhe der Klarschrift), dann die Strichhöhe
            var size = Measure(barcode);
            if (rect.Width >= 1) BarcodeResize.Apply(barcode, true, rect.Width, false, 0, size.Width, size.Height);
            size = Measure(barcode);
            if (rect.Height >= 1) BarcodeResize.Apply(barcode, false, 0, true, rect.Height, size.Width, size.Height);
        }
        else if (rect.Width >= 1 && rect.Height >= 1 && item is not TextItem && ItemSizes.Width(item) is not null)
        {
            ItemSizes.Set(item, rect.Width, item is LineItem ? null : rect.Height);
            if (item is ImageItem image && image.ImageBase64.Length == 0) image.HeightMm = ItemSizes.Clamp(item, rect.Height);
        }
        return InsertAt(item, rect.X, rect.Y);
    }

    // ================= Zwischenablage =================

    /// <summary>
    /// Die gewählten Objekte im eigenen Format (eine Plakette-Datei mit genau diesen Objekten, ihren Ebenen und den
    /// eingebetteten Dateien, auf die sie verweisen); null ohne Auswahl.
    /// </summary>
    public string? CopySelection()
    {
        var items = TopmostOfSelection();
        if (items.Count == 0) return null;
        return SerializeItems(items);
    }

    private string SerializeItems(IReadOnlyList<LabelItem> items)
    {
        var page = new LabelPage();
        var layerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var copy = LabelFile.CloneItem(item);
            // Kinder einer Gruppe kommen absolut auf die Seite der Ablage
            var (ox, oy) = ContainerOrigin(item);
            if (copy.RelativeX is not null) copy.RelativeX = null;
            if (copy.RelativeY is not null) copy.RelativeY = null;
            var (ax, ay) = AnchorPositionMm(item);
            copy.X = DesignerGeometry.Clean(ax + ox);
            copy.Y = DesignerGeometry.Clean(ay + oy);
            copy.LayerId = LayerOf(item)?.Id;
            if (copy.LayerId is { } id) layerIds.Add(id);
            page.Items.Add(copy);
        }
        page.Layers.AddRange(Layers.Where(l => layerIds.Contains(l.Id)));
        var assets = new HashSet<string>(ItemTree.Flatten(page.Items).Select(AssetIdOf).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var document = new LabelDocument
        {
            Labels = [new LabelDefinition { Setup = Setup, Pages = [page] }],
            Assets = (Document.Assets ?? []).Where(a => a is not null && assets.Contains(a.Id)).ToList(),
        };
        return LabelFile.Serialize(document);
    }

    private static string? AssetIdOf(LabelItem item) => item switch
    {
        ImageItem image => image.AssetId,
        TracingImageItem tracing => tracing.AssetId,
        _ => null,
    };

    /// <summary>Schneidet die gewählten Objekte aus (eigenes Format, siehe <see cref="CopySelection"/>); null ohne Auswahl.</summary>
    public string? CutSelection()
    {
        var content = CopySelection();
        if (content is null) return null;
        DeleteSelection(DescribeSelection(CanvasStrings.Canvas_History_Cut, CanvasStrings.Canvas_History_CutMany));
        return content;
    }

    /// <summary>
    /// Eine Ebene mit ihren Objekten im eigenen Format; die Ebene heißt dort „… (Kopie)“ und hat eine neue Kennung, damit
    /// Einfügen eine neue Ebene anlegt (Kontextmenü der Ebenen „Kopieren“/„Einfügen“).
    /// </summary>
    public string? CopyLayer(Layer layer)
    {
        if (!Layers.Contains(layer)) return null;
        var items = Items.Where(i => i is not null && ReferenceEquals(LayerOf(i), layer)).ToList();
        var copy = LabelFile.Deserialize(SerializeItems(items));
        var page = copy.PrimaryLabel.MainPage;
        string id = "copy-" + LabelItem.NewId();
        var pasted = page.Layers.FirstOrDefault() ?? new Layer();
        if (page.Layers.Count == 0)
        {
            pasted.VisibleInDesigner = layer.VisibleInDesigner;
            pasted.DesignOnly = layer.DesignOnly;
            pasted.Color = layer.Color;
            page.Layers.Add(pasted);
        }
        pasted.Id = id;
        pasted.Name = string.Format(CultureInfo.CurrentCulture, ArrangeStrings.Arrange_Layer_CopyName, LayerName(layer));
        pasted.Locked = false;
        foreach (var item in page.Items) item.LayerId = id;
        // Kennung mit „copy-“: Einfügen legt die Ebene immer neu an (auch auf einer Seite ohne eigene Ebenen)
        return LabelFile.Serialize(copy);
    }

    /// <summary>Die ganze Datei im eigenen Format (für „Etikett kopieren“).</summary>
    public string CopyDocument() => LabelFile.Serialize(Document);

    /// <summary>
    /// Fügt Objekte im eigenen Format ein: neue Kennungen und Namen, fehlende Ebenen werden angelegt, eingebettete Dateien
    /// übernommen. Mit <paramref name="at"/> (mm) liegt die obere linke Ecke aller Objekte dort (Einfügen an der Maus), sonst
    /// an der alten Stelle – liegen dort schon dieselben Objekte, um einen Rasterschritt versetzt. Die Objekte werden gewählt.
    /// </summary>
    public IReadOnlyList<LabelItem> PasteItems(string content, (double X, double Y)? at = null)
    {
        LabelDocument source;
        try { source = LabelFile.Deserialize(content); }
        catch (LabelFileException ex)
        {
            _state.Report(NoticeKind.Error, ex.Message);
            return [];
        }
        var page = source.PrimaryLabel.MainPage;
        var items = page.Items.Where(i => i is not null).ToList();
        if (items.Count == 0) return [];
        var pasted = new List<LabelItem>();
        var bounds = RectMm.Union(items.Select(i => SourceBounds(i, source)));
        double dx = 0, dy = 0;
        if (at is { } point)
        {
            dx = point.X - bounds.X;
            dy = point.Y - bounds.Y;
        }
        else if (items.Any(i => AllItems.Any(e => SameSpot(e, i))))
        {
            dx = dy = Math.Max(GridMm, 1);
        }
        string description = items.Count == 1
            ? string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_History_Paste, TypeLabel(items[0]))
            : string.Format(CultureInfo.CurrentCulture, CanvasStrings.Canvas_History_PasteMany, items.Count);
        Edit(_ =>
        {
            // Ebenen: gleicher Name, sonst neu (mit ihren Eigenschaften). Eine einzelne Ebene auf eine Seite ohne eigene
            // Ebenen kommt auf die Standardebene; sonst wird die Standardebene erst zum Eintrag (die vorhandenen Objekte
            // bleiben darauf), eine kopierte Ebene („copy-“) wird immer neu angelegt.
            var layerMap = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var sourceLayers = page.Layers.Where(l => l is not null).ToList();
            bool createLayers = Layers.Count > 0 || sourceLayers.Count > 1 || sourceLayers.Any(l => l.Id.StartsWith("copy-", StringComparison.Ordinal));
            if (createLayers && sourceLayers.Count > 0) PinLayers();
            foreach (var layer in sourceLayers)
            {
                string original = layer.Id;
                bool copied = layer.Id.StartsWith("copy-", StringComparison.Ordinal);
                string name = string.IsNullOrWhiteSpace(layer.Name) ? original : layer.Name;
                var existing = copied || !createLayers ? null
                    : Layers.FirstOrDefault(l => string.Equals(LayerName(l), name, StringComparison.CurrentCultureIgnoreCase));
                if (existing is null && createLayers)
                {
                    layer.Id = NewLayerId();
                    Layers.Add(layer);
                    existing = layer;
                }
                layerMap[original] = existing?.Id;
            }
            foreach (var asset in source.Assets ?? [])
                if (asset is not null && LabelAssets.Find(Document, asset.Id) is null) (Document.Assets ??= []).Add(asset);
            var taken = new List<string>();
            var ids = ItemTree.All(CurrentLabel).Select(l => l.Item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                foreach (var nested in ItemTree.SelfAndDescendants(item))
                {
                    while (ids.Contains(nested.Id)) nested.Id = LabelItem.NewId();
                    ids.Add(nested.Id);
                }
                if (AllItems.Any(e => string.Equals(DisplayName(e), item.Name, StringComparison.CurrentCultureIgnoreCase)) || taken.Contains(item.Name) || string.IsNullOrWhiteSpace(item.Name))
                {
                    item.Name = "";
                    item.Name = NextName(item, taken);
                }
                taken.Add(item.Name);
                item.X = DesignerGeometry.Clean(item.X + dx);
                item.Y = DesignerGeometry.Clean(item.Y + dy);
                item.LayerId = item.LayerId is { } layerId && layerMap.TryGetValue(layerId, out var mapped) ? mapped ?? InsertLayerId : InsertLayerId;
                item.Locked = false;
                Items.Add(item);
                pasted.Add(item);
            }
        }, description: description);
        Select(pasted.Select(i => i.Id));
        return pasted;
    }

    private bool SameSpot(LabelItem existing, LabelItem pasted) =>
        existing.GetType() == pasted.GetType() && Math.Abs(existing.X - pasted.X) < 1e-6 && Math.Abs(existing.Y - pasted.Y) < 1e-6;

    /// <summary>Rechteck eines Objekts der Ablage (mm) – grob aus den Modellwerten, für die Lage beim Einfügen an der Maus.</summary>
    private RectMm SourceBounds(LabelItem item, LabelDocument source)
    {
        var (w, h) = (ItemSizes.Width(item) ?? 10, item is LineItem l ? l.ThicknessMm : ItemSizes.Height(item) ?? 5);
        var (width, height) = RotatedSize(w, h, item.Angle);
        var (fx, fy) = ItemGeometry.AnchorFraction(item.Anchor);
        _ = source;
        return new RectMm(item.X - fx * width, item.Y - fy * height, width, height);
    }

    /// <summary>
    /// Fügt Text aus der Zwischenablage als Textobjekt ein (Platzhalter-Klammern werden geschützt; mehrere Zeilen bleiben
    /// mehrzeilig). Mit <paramref name="at"/> an dieser Stelle, sonst mitten auf dem Etikett.
    /// </summary>
    public LabelItem? PasteText(string text, (double X, double Y)? at = null)
    {
        text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        if (string.IsNullOrWhiteSpace(text)) return null;
        var item = new TextItem { Content = Template.Escape(text) };
        return PlacePasted(item, at, CanvasStrings.Canvas_History_PasteText);
    }

    /// <summary>Fügt HTML als Text ein: Kopf, Skripte und Stile fallen weg, Tags werden zu Text, Zeichen-Entitäten aufgelöst.</summary>
    public LabelItem? PasteHtml(string html, (double X, double Y)? at = null) => PasteText(HtmlToText(html), at);

    /// <summary>HTML als einfacher Text (UI-546): ohne Kopf, Skripte, Stile und Tags; Zeilen bei Absätzen und Umbrüchen.</summary>
    internal static string HtmlToText(string html)
    {
        html ??= "";
        // Windows legt „Version:… StartFragment:…“ vor das HTML: nur das Fragment
        int start = html.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        int end = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start) html = html[(start + 20)..end];
        var text = Regex.Replace(html, "<(head|script|style)[^>]*>.*?</\\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        text = Regex.Replace(text, "<(br|/p|/div|/li|/tr|/h[1-6])[^>]*>", "\n", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        text = Regex.Replace(text, "<[^>]+>", "", RegexOptions.None, TimeSpan.FromSeconds(1));
        text = System.Net.WebUtility.HtmlDecode(text);
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => Regex.Replace(l, "[ \\t\\u00A0]+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim());
        return string.Join("\n", lines.Where(l => l.Length > 0));
    }

    /// <summary>Fügt Bilddaten aus der Zwischenablage als eingebettetes Bildobjekt ein (PNG/JPEG); null bei ungeeigneten Daten.</summary>
    public ImageItem? PasteImage(byte[] data, (double X, double Y)? at = null)
    {
        if (ImageSize(data, 30, out var error) is not { } size)
        {
            _state.Report(NoticeKind.Error, error!);
            return null;
        }
        var image = new ImageItem { ImageBase64 = Convert.ToBase64String(data), WidthMm = size.Width, HeightMm = size.Height };
        return (ImageItem)PlacePasted(image, at, CanvasStrings.Canvas_History_PasteImage);
    }

    private LabelItem PlacePasted(LabelItem item, (double X, double Y)? at, string description)
    {
        if (at is { } point) return InsertAt(item, point.X, point.Y, description);
        var (width, height) = PageSizeMm;
        var size = Measure(item);
        return InsertAt(item, (width - size.Width) / 2, (height - size.Height) / 2, description);
    }

    // ================= Format übertragen =================

    /// <summary>Was „Format übertragen“ nicht überträgt: Kennung, Lage, Größe, Inhalt, Daten, Bezüge und Verhalten.</summary>
    private static readonly HashSet<string> s_notFormat = new(StringComparer.Ordinal)
    {
        "type", "id", "name", "description", "x", "y", "angle", "anchor", "relativeX", "relativeY", "layerId", "visible", "printable",
        "locked", "condition", "keepAspectRatio", "sampleValue", "rules", "clip", "fieldZpl", "content", "compositeContent", "items",
        "imageBase64", "path", "assetId", "points", "widthMm", "heightMm", "lengthMm", "boxWidthMm", "columns", "rows", "fields", "data",
        "library", "symbolId", "paragraphs", "symbology", "originalWidthMm", "originalHeightMm", "readFromTag",
    };

    /// <summary>JSON-Einstellungen mit allen Eigenschaften (auch Standardwerten und null) – für den Vergleich der Formate.</summary>
    private static readonly JsonSerializerOptions s_fullJson = CreateFullJson();

    private static JsonSerializerOptions CreateFullJson()
    {
        var options = new JsonSerializerOptions(LabelFile.JsonOptions)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>Nimmt die Stileigenschaften des einen gewählten Objekts auf (Strg+Umschalt+C, Pinsel); null ohne Einzelauswahl.</summary>
    public FormatPaint? PickFormat()
    {
        if (SingleItem is not { } item) return null;
        var node = JsonSerializer.SerializeToNode<LabelItem>(item, s_fullJson) as JsonObject;
        if (node is null) return null;
        var properties = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (key, value) in node)
            if (!s_notFormat.Contains(key) && !key.StartsWith('$') && !key.StartsWith("x-", StringComparison.Ordinal)
                && value is not null && item.Extra?.ContainsKey(key) != true)
                properties[key] = value.DeepClone();
        var paint = new FormatPaint(TypeLabel(item), properties);
        _state.View.Format = paint;
        return paint;
    }

    /// <summary>
    /// Überträgt die aufgenommenen Stileigenschaften auf die gewählten Objekte (Strg+Umschalt+V): jede Eigenschaft, die die
    /// Objektart des Ziels auch hat. Gilt auch zwischen Etiketten und Reitern. false, wenn nichts übertragen wurde.
    /// </summary>
    public bool ApplyFormat(IEnumerable<LabelItem>? targets = null)
    {
        if (_state.View.Format is not { } paint) return false;
        var list = (targets ?? MovableSelection).Where(i => !IsLocked(i)).ToList();
        if (list.Count == 0) return false;
        return Edit(_ =>
        {
            foreach (var item in list)
            {
                if (Find(item) is not { } place) continue;
                if (JsonSerializer.SerializeToNode<LabelItem>(item, s_fullJson) is not JsonObject node) continue;
                bool any = false;
                foreach (var (key, value) in paint.Properties)
                {
                    if (!node.ContainsKey(key)) continue;
                    node[key] = value?.DeepClone();
                    any = true;
                }
                if (!any) continue;
                LabelItem? updated;
                try { updated = node.Deserialize<LabelItem>(LabelFile.JsonOptions); }
                catch (JsonException) { continue; }
                if (updated is null) continue;
                place.Container[place.Container.IndexOf(item)] = updated;
            }
        }, description: CanvasStrings.Canvas_History_ApplyFormat);
    }
}
