// SPDX-License-Identifier: MIT
using System.Globalization;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.Core.Forms;

/// <summary>Art eines eingebauten Druckformulars (Kapitel 14 DF-336, FO-063 … FO-066).</summary>
public enum BuiltInPrintForm
{
    /// <summary>Standard: Daten, Drucker mit Geschwindigkeit/Schwärzung, „In Datei drucken“, Menge, Vorschau.</summary>
    Standard,
    /// <summary>Einfach (kostenlose Stufe): Daten, Drucker, Menge, Vorschau.</summary>
    Simple,
    /// <summary>Ohne „In Datei drucken“ (Sondervariante).</summary>
    NoPrintToFile,
}

/// <summary>
/// Eingebaute Formulare als bearbeitbare Formulare der Datei: Druckformular (feste Kette FO-302: Etikett öffnen → Drucker
/// setzen → bedingt in Datei → drucken), Druckereinstellungen (FO-303), Store-Formular (FO-304), Store-Formular für
/// Entwickler (FO-067 … FO-081, DR-255 … DR-264) und die Druckstation (IC-575 … IC-580). Die Druckvariablen tragen feste
/// Namen (FO-062), damit Aktionen und Befehlsdateien sie ansprechen.
/// </summary>
public static class BuiltInForms
{
    /// <summary>Etikett des Druckformulars (Kennung, Name oder Pfad; FO-054).</summary>
    public const string LabelVariable = "PrintLabel";
    /// <summary>Drucker (FO-055).</summary>
    public const string PrinterVariable = "PrintPrinter";
    /// <summary>In Datei drucken, „True“/„False“ (FO-056).</summary>
    public const string ToFileVariable = "PrintToFile";
    /// <summary>Der letzte Scan der Druckstation; ihr Knopf „Nachdruck“ setzt ihn wieder ein.</summary>
    internal const string LastScanVariable = "StationLastScan";
    /// <summary>Dateiname der Umleitung.</summary>
    public const string FileVariable = "PrintFileName";
    /// <summary>Menge (FO-057).</summary>
    public const string QuantityVariable = "PrintQuantity";
    /// <summary>Übersprungene Etiketten (FO-058).</summary>
    public const string SkipVariable = "PrintSkip";
    /// <summary>Kopien (FO-059).</summary>
    public const string CopiesVariable = "PrintCopies";
    /// <summary>Sätze (FO-060).</summary>
    public const string SetsVariable = "PrintSets";
    /// <summary>Store-Variante (FO-061).</summary>
    public const string StoreVariantVariable = "StoreVariant";
    /// <summary>Name der Vorlage im Drucker.</summary>
    public const string StoreNameVariable = "StoreName";
    /// <summary>Geschwindigkeit.</summary>
    public const string SpeedVariable = "PrintSpeed";
    /// <summary>Schwärzung.</summary>
    public const string DarknessVariable = "PrintDarkness";

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static FormObject Add(FormDefinition form, string type, int left, int top, int width, int height, params (string Key, string Value)[] properties)
    {
        var obj = FormAccess.NewObject(form, type, left, top);
        obj.Set("width", N(width));
        obj.Set("height", N(height));
        foreach (var (key, value) in properties) obj.Set(key, value);
        form.Objects.Add(obj);
        return obj;
    }

    private static FormAction Action(FormDefinition form, string type, params (string Key, string Value)[] parameters)
    {
        var action = FormAccess.NewAction(type, form.ActionIds());
        foreach (var (key, value) in parameters) action.Set(key, value);
        return action;
    }

    private static void On(FormObject obj, string @event, params FormAction[] actions) =>
        obj.Events.Add(new FormEventBinding { Event = @event, Actions = [.. actions] });

    private static void Variables(LabelDocument document, params (string Name, string Default)[] variables)
    {
        foreach (var (name, value) in variables) SolutionOps.EnsureVariable(document, name, value);
    }

    private static string P(string name) => "{" + name + "}";

    /// <summary>Legt das Druckformular für ein Etikett an (UI-103 „Druckformular neu erzeugen“) und verknüpft es (OB-082).</summary>
    public static FormDefinition CreatePrintForm(LabelDocument document, LabelDefinition label, BuiltInPrintForm kind = BuiltInPrintForm.Standard)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(label);
        Variables(document, (LabelVariable, label.Id), (PrinterVariable, ""), (ToFileVariable, "False"), (FileVariable, ""), (QuantityVariable, "1"),
            (SkipVariable, "0"), (CopiesVariable, "1"), (SetsVariable, "1"), (SpeedVariable, ""), (DarknessVariable, ""));
        var form = SolutionOps.AddForm(document, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_BuiltIn_PrintFormName, label.Name.Length > 0 ? label.Name : label.Id));
        form.Set("width", "957");
        form.Set("height", "700");
        form.Set("title", form.Name);
        form.Set("backgroundColor", "#FFF3F3F3");
        // Linke Spalte: Daten, Drucker, Menge in Rahmen; rechts die Vorschau (FO-003, FO-005, FO-033)
        Add(form, FormObjectTypes.Frame, 10, 10, 380, 300, ("caption", FormStrings.Form_BuiltIn_Data));
        var data = Add(form, FormObjectTypes.DataInitialization, 20, 36, 360, 264, ("label", P(LabelVariable)), ("growVertical", "true"), ("tabOrder", "1"));
        Add(form, FormObjectTypes.Frame, 10, 320, 380, kind == BuiltInPrintForm.Standard ? 150 : 110, ("caption", FormStrings.Form_BuiltIn_Printer));
        Add(form, FormObjectTypes.PrinterSettings, 20, 346, 360, 70, ("label", P(LabelVariable)), ("printerVariable", PrinterVariable),
            ("showSpeed", FormAccess.Text(kind == BuiltInPrintForm.Standard)), ("showDarkness", FormAccess.Text(kind == BuiltInPrintForm.Standard)),
            ("speedVariable", SpeedVariable), ("darknessVariable", DarknessVariable), ("tabOrder", "3"));
        int y = kind == BuiltInPrintForm.Standard ? 420 : 386;
        if (kind != BuiltInPrintForm.NoPrintToFile)
            Add(form, FormObjectTypes.CheckBox, 20, y, 200, 28, ("caption", FormStrings.Form_BuiltIn_PrintToFile), ("variable", ToFileVariable), ("tabOrder", "4"));
        var setup = Add(form, FormObjectTypes.Button, 230, y, 150, 30, ("caption", FormStrings.Form_BuiltIn_PrinterSettings), ("tabOrder", "5"));
        Add(form, FormObjectTypes.Text, 10, 480, 380, 24, ("caption", FormStrings.Form_BuiltIn_Quantity), ("fontWeight", "semiBold"));
        Add(form, FormObjectTypes.PrintQuantity, 10, 506, 380, 90, ("label", P(LabelVariable)), ("quantityVariable", QuantityVariable),
            ("showAdditional", FormAccess.Text(kind != BuiltInPrintForm.Simple)), ("copiesVariable", CopiesVariable), ("setsVariable", SetsVariable),
            ("skipVariable", SkipVariable), ("tabOrder", "6"));
        var print = Add(form, FormObjectTypes.Button, 10, 610, 178, 44, ("caption", FormStrings.Form_BuiltIn_Print), ("isDefault", "true"),
            ("fontSize", "18"), ("fontWeight", "semiBold"), ("tabOrder", "2"), ("showProgress", "true"));
        Add(form, FormObjectTypes.LabelPreview, 400, 10, 540, 611, ("label", P(LabelVariable)), ("previewPrinter", P(PrinterVariable)),
            ("quantity", P(QuantityVariable)), ("copies", P(CopiesVariable)), ("sets", P(SetsVariable)), ("skip", P(SkipVariable)),
            ("growHorizontal", "true"), ("growVertical", "true"), ("tabOrder", "7"));
        _ = data;

        // Feste Kette des Druckknopfs (FO-302) und des Einstellungsknopfs (FO-303)
        var open = Action(form, FormActionTypes.OpenLabel, ("label", P(LabelVariable)));
        open.Actions.Add(Action(form, FormActionTypes.SetPrinter, ("printer", P(PrinterVariable))));
        if (kind != BuiltInPrintForm.NoPrintToFile)
        {
            var redirect = Action(form, FormActionTypes.RedirectToFile, ("fileName", P(FileVariable)), ("askFileName", "true"), ("allFollowing", "false"));
            redirect.Condition = ToFileVariable + "=\"True\"";
            open.Actions.Add(redirect);
        }
        open.Actions.Add(Action(form, FormActionTypes.SetPrintParameter, ("speed", P(SpeedVariable)), ("darkness", P(DarknessVariable))));
        open.Actions.Add(Action(form, FormActionTypes.PrintLabel, ("quantityMode", "variable"), ("quantityVariable", QuantityVariable),
            ("copies", P(CopiesVariable)), ("sets", P(SetsVariable)), ("skip", P(SkipVariable))));
        On(print, FormEvents.Click, open);
        var openSetup = Action(form, FormActionTypes.OpenLabel, ("label", P(LabelVariable)));
        openSetup.Actions.Add(Action(form, FormActionTypes.SetPrinter, ("printer", P(PrinterVariable))));
        openSetup.Actions.Add(Action(form, FormActionTypes.DefinePrinterSettings, ("printer", P(PrinterVariable))));
        On(setup, FormEvents.Click, openSetup);
        label.PrintFormId = form.Id;
        return form;
    }

    /// <summary>Legt das Store-Formular für ein Etikett an (DF-337, FO-064, feste Kette FO-304) und verknüpft es (OB-083).</summary>
    public static FormDefinition CreateStoreForm(LabelDocument document, LabelDefinition label)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(label);
        Variables(document, (LabelVariable, label.Id), (PrinterVariable, ""), (ToFileVariable, "False"), (FileVariable, ""), (StoreVariantVariable, "E:"),
            (StoreNameVariable, StoredNameOf(label)), (QuantityVariable, "1"));
        var form = SolutionOps.AddForm(document, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_BuiltIn_StoreFormName, label.Name.Length > 0 ? label.Name : label.Id));
        form.Set("width", "957");
        form.Set("height", "700");
        form.Set("title", form.Name);
        Add(form, FormObjectTypes.Frame, 10, 10, 380, 300, ("caption", FormStrings.Form_BuiltIn_Data));
        Add(form, FormObjectTypes.DataInitialization, 20, 36, 360, 264, ("label", P(LabelVariable)), ("tabOrder", "1"));
        Add(form, FormObjectTypes.Frame, 10, 320, 380, 170, ("caption", FormStrings.Form_BuiltIn_Store));
        Add(form, FormObjectTypes.Text, 20, 346, 160, 24, ("caption", FormStrings.Form_BuiltIn_StoreVariant));
        Add(form, FormObjectTypes.ComboBox, 190, 346, 190, 28, ("variable", StoreVariantVariable), ("values", "R:\nE:\nB:\nA:"), ("sorted", "false"), ("tabOrder", "3"));
        Add(form, FormObjectTypes.Text, 20, 380, 160, 24, ("caption", FormStrings.Form_BuiltIn_StoreName));
        Add(form, FormObjectTypes.EditField, 190, 380, 190, 28, ("variable", StoreNameVariable), ("maxLength", "8"), ("allowed", "digitsAndUppercase"), ("tabOrder", "4"));
        Add(form, FormObjectTypes.CheckBox, 20, 416, 200, 28, ("caption", FormStrings.Form_BuiltIn_PrintToFile), ("variable", ToFileVariable), ("tabOrder", "5"));
        var store = Add(form, FormObjectTypes.Button, 10, 610, 178, 44, ("caption", FormStrings.Form_BuiltIn_StoreButton), ("isDefault", "true"),
            ("fontSize", "18"), ("fontWeight", "semiBold"), ("tabOrder", "2"));
        Add(form, FormObjectTypes.LabelPreview, 400, 10, 540, 611, ("label", P(LabelVariable)), ("growHorizontal", "true"), ("growVertical", "true"));
        var open = Action(form, FormActionTypes.OpenLabel, ("label", P(LabelVariable)));
        var redirect = Action(form, FormActionTypes.RedirectToFile, ("fileName", P(FileVariable)), ("askFileName", "true"), ("allFollowing", "false"));
        redirect.Condition = ToFileVariable + "=\"True\"";
        open.Actions.Add(Action(form, FormActionTypes.SetPrinter, ("printer", P(PrinterVariable))));
        open.Actions.Add(redirect);
        open.Actions.Add(Action(form, FormActionTypes.StoreLabel, ("storeVariant", P(StoreVariantVariable)), ("storedName", P(StoreNameVariable))));
        On(store, FormEvents.Click, open);
        label.StoreFormId = form.Id;
        return form;
    }

    /// <summary>Vorschlag für den Namen der Vorlage im Drucker (höchstens 8 Zeichen A–Z, 0–9).</summary>
    public static string StoredNameOf(LabelDefinition label)
    {
        var name = new string((label.Name.Length > 0 ? label.Name : label.Id).ToUpperInvariant().Where(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9').Take(8).ToArray());
        return name.Length > 0 ? name : "LABEL";
    }

    /// <summary>
    /// Store-Formular für Entwickler (FO-067 … FO-081, DR-255 … DR-264, NL-133): Methode (Drucker, Datei, IP), Aktion (speichern,
    /// speichern und Recall erzeugen, Druckdatenstrom), Format des Recall (ZPL, XML), Schriften, Vorlagenname, Zeitlimit,
    /// Auftragsnamen der Teile, Datei durchsuchen, Netzwerkdrucker hinzufügen, Hilfe, Ergebnis und Prüfmeldungen.
    /// </summary>
    public static FormDefinition CreateDeveloperStoreForm(LabelDocument document, LabelDefinition label)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(label);
        Variables(document, (LabelVariable, label.Id), (PrinterVariable, ""), (StoreNameVariable, StoredNameOf(label)), ("StoreMethod", "printer"),
            ("StoreMode", "store"), ("StoreRecallFormat", "zpl"), ("StoreFonts", "False"), ("StoreFile", ""), ("StoreHost", ""), ("StorePort", "9100"),
            ("StoreTimeout", "30"), ("StoreResult", ""), ("StoreJobHeader", ""), ("StoreJobBody", ""), ("StoreJobFooter", ""), ("StoreHint", ""),
            ("NewPrinterName", ""), ("NewPrinterHost", ""));
        var form = SolutionOps.AddForm(document, string.Format(CultureInfo.CurrentCulture, FormStrings.Form_BuiltIn_DeveloperStoreName, label.Name.Length > 0 ? label.Name : label.Id));
        form.Set("width", "720");
        form.Set("height", "560");
        form.Set("title", form.Name);
        form.Description = FormStrings.Form_BuiltIn_DeveloperHelp;
        int row = 16;
        FormObject Line(string caption, string type, params (string, string)[] props)
        {
            Add(form, FormObjectTypes.Text, 16, row, 200, 24, ("caption", caption));
            var obj = Add(form, type, 226, row, 300, 28, props);
            row += 36;
            return obj;
        }
        var mode = Line(FormStrings.Form_BuiltIn_StoreAction, FormObjectTypes.ComboBox, ("variable", "StoreMode"), ("values", "store\nstoreRecall\nprintStream"),
            ("sorted", "false"), ("tabOrder", "1"));
        Line(FormStrings.Form_BuiltIn_StoreMethod, FormObjectTypes.ComboBox, ("variable", "StoreMethod"), ("values", "printer\nfile\nip"), ("sorted", "false"), ("tabOrder", "2"));
        Line(FormStrings.Form_BuiltIn_StoreFonts, FormObjectTypes.ComboBox, ("variable", "StoreFonts"), ("values", "False\nTrue"), ("sorted", "false"), ("tabOrder", "3"));
        Line(FormStrings.Form_BuiltIn_RecallFormat, FormObjectTypes.ComboBox, ("variable", "StoreRecallFormat"), ("values", "zpl\nxml"), ("sorted", "false"), ("tabOrder", "4"));
        Line(FormStrings.Form_BuiltIn_StoreName, FormObjectTypes.EditField, ("variable", StoreNameVariable), ("maxLength", "8"), ("allowed", "digitsAndUppercase"), ("tabOrder", "5"));
        var file = Line(FormStrings.Form_BuiltIn_StoreFile, FormObjectTypes.EditField, ("variable", "StoreFile"), ("tabOrder", "6"));
        Line(FormStrings.Form_BuiltIn_StoreHost, FormObjectTypes.EditField, ("variable", "StoreHost"), ("tabOrder", "7"));
        Line(FormStrings.Form_BuiltIn_StorePort, FormObjectTypes.EditField, ("variable", "StorePort"), ("allowed", "digits"), ("tabOrder", "8"));
        Line(FormStrings.Form_BuiltIn_Timeout, FormObjectTypes.EditField, ("variable", "StoreTimeout"), ("allowed", "digits"), ("tabOrder", "9"));
        Line(FormStrings.Form_BuiltIn_JobHeader, FormObjectTypes.EditField, ("variable", "StoreJobHeader"), ("tabOrder", "10"));
        Line(FormStrings.Form_BuiltIn_JobBody, FormObjectTypes.EditField, ("variable", "StoreJobBody"), ("tabOrder", "11"));
        Line(FormStrings.Form_BuiltIn_JobFooter, FormObjectTypes.EditField, ("variable", "StoreJobFooter"), ("tabOrder", "12"));
        Add(form, FormObjectTypes.Text, 16, row, 510, 24, ("variable", "StoreHint"), ("fontColor", "#FF606060"));
        Add(form, FormObjectTypes.Text, 16, row + 28, 510, 24, ("variable", "StoreResult"), ("fontWeight", "semiBold"));
        var browse = Add(form, FormObjectTypes.Button, 536, 16 + 5 * 36, 160, 28, ("caption", FormStrings.Form_BuiltIn_Browse));
        var addPrinter = Add(form, FormObjectTypes.Button, 536, 16 + 6 * 36, 160, 28, ("caption", FormStrings.Form_BuiltIn_AddPrinter));
        var help = Add(form, FormObjectTypes.Button, 536, 480, 160, 36, ("caption", FormStrings.Form_BuiltIn_Help), ("shortcut", "F1"));
        var run = Add(form, FormObjectTypes.Button, 360, 480, 166, 36, ("caption", FormStrings.Form_BuiltIn_Execute), ("isDefault", "true"), ("showProgress", "true"));
        _ = file;

        // Änderung der Aktion setzt den Hinweis (FO-067: Änderung startet einen Ablauf statt eines Skripts)
        var hintStore = Action(form, FormActionTypes.SetVariable, ("variable", "StoreHint"), ("value", FormStrings.Form_BuiltIn_HintStore));
        hintStore.Condition = "StoreMode=\"store\"";
        var hintRecall = Action(form, FormActionTypes.SetVariable, ("variable", "StoreHint"), ("value", FormStrings.Form_BuiltIn_HintRecall));
        hintRecall.Condition = "StoreMode=\"storeRecall\"";
        var hintStream = Action(form, FormActionTypes.SetVariable, ("variable", "StoreHint"), ("value", FormStrings.Form_BuiltIn_HintStream));
        hintStream.Condition = "StoreMode=\"printStream\"";
        On(mode, FormEvents.Change, hintStore, hintRecall, hintStream);
        On(browse, FormEvents.Click, Action(form, FormActionTypes.BrowseFile, ("variable", "StoreFile"), ("allowNonExisting", "true"), ("filter", "*.zpl")));
        On(addPrinter, FormEvents.Click, Action(form, FormActionTypes.AddNetworkPrinter, ("name", "{StoreHost}"), ("host", "{StoreHost}"), ("port", "{StorePort}")));
        On(help, FormEvents.Click, Action(form, FormActionTypes.Message, ("title", form.Name), ("text", FormStrings.Form_BuiltIn_DeveloperHelp), ("icon", "information")));

        // Prüfmeldung vor dem Speichern (FO-075), dann der Ablauf mit den Werten der Kombinationsfelder und den Auftragsnamen der Teile (FO-076/077)
        var check = Action(form, FormActionTypes.Message, ("title", form.Name), ("text", FormStrings.Form_BuiltIn_NameMissing), ("icon", "warning"));
        check.Condition = "LEN(StoreName)=0";
        var open = Action(form, FormActionTypes.OpenLabel, ("label", P(LabelVariable)));
        open.Actions.Add(Action(form, FormActionTypes.SetPrinter, ("printer", P(PrinterVariable))));
        open.Actions.Add(Action(form, FormActionTypes.StoreLabel, ("storedName", P(StoreNameVariable)), ("method", "{StoreMethod}"), ("mode", "{StoreMode}"),
            ("recallFormat", "{StoreRecallFormat}"), ("storeFonts", "{StoreFonts}"), ("resultVariable", "StoreResult"), ("separateParts", "true"),
            ("jobNameHeader", "{StoreJobHeader}"), ("jobNameBody", "{StoreJobBody}"), ("jobNameFooter", "{StoreJobFooter}"),
            ("timeoutSeconds", "{StoreTimeout}"), ("fileName", "{StoreFile}"), ("host", "{StoreHost}"), ("port", "{StorePort}")));
        var tryStore = Action(form, FormActionTypes.Try);
        tryStore.Condition = "LEN(StoreName)>0";
        tryStore.ErrorVariable = "StoreResult";
        tryStore.Actions[0].Actions.Add(open);
        tryStore.Actions[0].Actions.Add(Action(form, FormActionTypes.Message, ("title", form.Name), ("text", FormStrings.Form_BuiltIn_Done), ("icon", "information")));
        tryStore.Actions[1].Actions.Add(Action(form, FormActionTypes.Message, ("title", form.Name), ("text", "{StoreResult}"), ("icon", "error")));
        On(run, FormEvents.Click, check, tryStore);
        label.StoreFormId ??= form.Id;
        return form;
    }

    /// <summary>
    /// Druckstation (IC-575 … IC-580, IC-663): einfache Bedienermaske ohne Designer – Vorlage wählen (nur freigegebene:
    /// Ordner <paramref name="releasedFolder"/>, sonst die Etiketten der Datei), Eingabefelder der Variablen, Scan-Feld
    /// (Enter druckt), Menge, Drucken und Nachdruck. Ohne Druckdialog.
    /// </summary>
    public static FormDefinition CreatePrintStation(LabelDocument document, string? releasedFolder)
    {
        ArgumentNullException.ThrowIfNull(document);
        var first = document.Labels.First();
        // UX-016: die Statuszeile sagt von Anfang an, was zu tun ist
        Variables(document, (LabelVariable, string.IsNullOrEmpty(releasedFolder) ? first.Id : ""), (QuantityVariable, "1"), ("StationScan", ""), (LastScanVariable, ""),
            ("StationStatus", FormStrings.Form_BuiltIn_StationReady));
        var form = SolutionOps.AddForm(document, FormStrings.Form_BuiltIn_StationName);
        form.Set("width", "640");
        form.Set("height", "480");
        form.Set("title", FormStrings.Form_BuiltIn_StationName);
        form.Set("enterAsTab", "true");
        int y = 20;
        Add(form, FormObjectTypes.Text, 20, y, 180, 28, ("caption", FormStrings.Form_BuiltIn_StationTemplate));
        var template = Add(form, FormObjectTypes.ComboBox, 210, y, 400, 28, ("variable", LabelVariable), ("tabOrder", "1"),
            ("valueSource", string.IsNullOrEmpty(releasedFolder) ? "solution" : "files"), ("solutionElements", "labels"),
            ("filePath", releasedFolder ?? ""), ("fileExtension", ".plakette"), ("showPath", "true"), ("readOnly", "false"));
        y += 44;
        int tab = 2;
        var prompted = string.IsNullOrEmpty(releasedFolder) ? document.Labels.SelectMany(l => l.Variables).OfType<Data.PromptVariable>().Where(p => p.AskAtPrint)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(8).ToList() : [];
        // Der Scan geht in die erste Eingabe des Etiketts (mit Ordner: in „StationScan“, das die Vorlagen verwenden)
        string scanVariable = prompted.FirstOrDefault()?.Name ?? "StationScan";
        foreach (var prompt in prompted.Skip(1))
        {
            Add(form, FormObjectTypes.Text, 20, y, 180, 28, ("caption", prompt.Prompt.Length > 0 ? prompt.Prompt : prompt.Name));
            Add(form, prompt.Choices.Count > 0 ? FormObjectTypes.ComboBox : FormObjectTypes.EditField, 210, y, 400, 28, ("variable", prompt.Name),
                ("values", string.Join('\n', prompt.Choices)), ("tabOrder", N(tab++)));
            y += 36;
        }
        Add(form, FormObjectTypes.Text, 20, y, 180, 28, ("caption", FormStrings.Form_BuiltIn_StationScan));
        // UX-016: hoch genug für die größere Schrift (sonst unten abgeschnitten)
        var scan = Add(form, FormObjectTypes.EditField, 210, y, 400, 36, ("variable", scanVariable), ("scanField", "true"), ("resetAfterPrint", "clear"),
            ("tabOrder", N(tab++)), ("fontSize", "14"));
        y += 52;
        Add(form, FormObjectTypes.Text, 20, y, 180, 28, ("caption", FormStrings.Form_BuiltIn_Quantity));
        Add(form, FormObjectTypes.EditField, 210, y, 120, 28, ("variable", QuantityVariable), ("allowed", "digits"), ("tabOrder", N(tab++)));
        y += 52;
        // UX-016: die Tasten stehen an den Knöpfen
        var print = Add(form, FormObjectTypes.Button, 210, y, 190, 44, ("caption", string.Format(CultureInfo.CurrentCulture, FormStrings.Form_BuiltIn_WithKey, FormStrings.Form_BuiltIn_Print, "F9")),
            ("isDefault", "true"), ("fontSize", "16"), ("shortcut", "F9"), ("tabOrder", N(tab++)), ("showProgress", "true"));
        var reprint = Add(form, FormObjectTypes.Button, 420, y, 190, 44, ("caption", string.Format(CultureInfo.CurrentCulture, FormStrings.Form_BuiltIn_WithKey, FormStrings.Form_BuiltIn_Reprint, "F10")),
            ("shortcut", "F10"), ("tabOrder", N(tab++)));
        Add(form, FormObjectTypes.Text, 20, y + 60, 590, 28, ("variable", "StationStatus"), ("growHorizontal", "true"));
        _ = template;

        FormAction PrintChain(bool again)
        {
            var group = Action(form, FormActionTypes.Group);
            if (again) group.Actions.Add(Action(form, FormActionTypes.SetVariable, ("variable", scanVariable), ("value", P(LastScanVariable))));
            // Erst merken (Nachdruck), dann drucken: der Druck leert das Scan-Feld (nach dem Druck zurücksetzen)
            group.Actions.Add(Action(form, FormActionTypes.SetVariable, ("variable", LastScanVariable), ("value", P(scanVariable))));
            var open = Action(form, FormActionTypes.OpenLabel, ("label", P(LabelVariable)));
            open.Actions.Add(Action(form, FormActionTypes.PrintLabel, ("quantityMode", "variable"), ("quantityVariable", QuantityVariable)));
            group.Actions.Add(open);
            // UX-016: Rückmeldung mit Menge und Scan des letzten Drucks
            group.Actions.Add(Action(form, FormActionTypes.SetVariable, ("variable", "StationStatus"),
                ("value", string.Format(CultureInfo.CurrentCulture, FormStrings.Form_BuiltIn_StationPrintedDetail, P(QuantityVariable), P(LastScanVariable)))));
            return group;
        }
        On(print, FormEvents.Click, PrintChain(false), Action(form, FormActionTypes.MoveFocus, ("target", "object"), ("object", scan.Id)));
        On(reprint, FormEvents.Click, PrintChain(true), Action(form, FormActionTypes.MoveFocus, ("target", "object"), ("object", scan.Id)));
        // UX-016: Das Scan-Feld beginnt leer (nicht mit dem Vorgabewert der Eingabe), der Fokus steht darin
        form.Events.Add(new FormEventBinding
        {
            Event = FormEvents.Loaded,
            Actions = [Action(form, FormActionTypes.SetVariable, ("variable", scanVariable), ("value", "")), Action(form, FormActionTypes.MoveFocus, ("target", "object"), ("object", scan.Id))],
        });
        document.StartFormId = form.Id;
        return form;
    }
}
