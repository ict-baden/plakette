// SPDX-License-Identifier: MIT
using Avalonia;
using Plakette.Core.Catalog;
using Plakette.Core.Format;
using Plakette.Core.Model;

namespace Plakette;

// B11: Etikettenkatalog des Programms und neues Etikett mit dem Assistenten
internal sealed partial class AppState
{
    private StockCatalog? _stockCatalog;
    private (string User, string Company) _stockCatalogKey;

    /// <summary>
    /// Der Etikettenkatalog (E7): eingebaute Einträge, Firmenkatalog aus der Einstellung bzw. Richtlinie
    /// <c>catalog.company</c> und die eigenen Einträge (Einstellung <c>catalog.user</c>, sonst im Datenordner; in der
    /// Demo nur mit eigener Einstellung). Wird neu geladen, wenn sich die Pfade ändern.
    /// </summary>
    public StockCatalog Stocks
    {
        get
        {
            var user = Settings.UserStockCatalog.Length > 0 ? Settings.UserStockCatalog : IsDemo ? "" : Core.Catalog.StockCatalog.DefaultUserPath;
            var key = (user, Settings.CompanyStockCatalog);
            if (_stockCatalog is null || key != _stockCatalogKey)
            {
                _stockCatalog = Core.Catalog.StockCatalog.Load(user, Settings.CompanyStockCatalog);
                _stockCatalogKey = key;
            }
            return _stockCatalog;
        }
    }

    /// <summary>Lädt den Katalog neu (nach Bearbeiten außerhalb).</summary>
    public StockCatalog ReloadStockCatalog()
    {
        _stockCatalog = null;
        return Stocks;
    }

    /// <summary>Den Assistenten zeigen (Tests: ohne Fenster beantworten); Standard: modal über <paramref name="owner"/>.</summary>
    internal Func<UI.Catalog.NewLabelWizard, Visual, Task>? ShowWizard { get; set; }

    /// <summary>
    /// Neues Etikett mit dem Assistenten (UI-027, UI-050, UI-635, UI-733): nach Rückfrage bei ungespeicherten Änderungen;
    /// „Fertig“ legt das Etikett mit den Angaben an und merkt Drucker und Maße. Abbrechen (Esc) bricht ab: das offene
    /// Etikett bleibt, wie es war (UX-004, Abweichung von UI-763). false, wenn nichts angelegt wurde.
    /// </summary>
    public async Task<bool> NewWithWizardAsync(Visual owner)
    {
        if (UI.Options.AppOptions.StartInNewWindow(this, null)) return false;
        if (!await ConfirmLeaveAsync()) return false;
        var wizard = new UI.Catalog.NewLabelWizard(this, Stocks);
        await (ShowWizard ?? ((w, o) => w.ShowAsync(o)))(wizard, owner);
        if (!wizard.Finished) return false;
        NewFromProperties(wizard.Model);
        return true;
    }

    /// <summary>Ein neues Etikett mit Einrichtung und Angaben aus dem Assistenten; merkt Drucker, Größe und Auflösung.</summary>
    internal void NewFromProperties(UI.Catalog.LabelProperties properties)
    {
        var setup = properties.Setup;
        var printer = properties.Printer;
        UpdateSettings(s => s with
        {
            NewLabelPrinterId = printer?.Id,
            NewLabelWidthMm = setup.WidthMm,
            NewLabelHeightMm = setup.HeightMm,
            NewLabelDpi = setup.Dpi,
        });
        var document = LabelValidator.Normalize(new LabelDocument());
        properties.ApplyTo(document.PrimaryLabel);
        Document = document;
        DocumentPath = null;
        IsDirty = false;
        CountNewLabel();
        DocumentChanged?.Invoke();
    }
}
