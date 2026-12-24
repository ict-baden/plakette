// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Plakette.Core.Data;
using Plakette.Core.Export;
using Plakette.Core.Extensibility;
using Plakette.Core.Printing;
using Plakette.Core.Resources;
using Plakette.UI.Export;

namespace Plakette.UI.Pages;

// B13 auf der Seite Drucken: „Als PDF …“ (der Auftrag mit Menge, Kopien, Eingaben und Datensätzen als PDF – Druck nach
// PDF umleiten), Druckwerte laden (.values, .defaults, .plakette-values) und speichern (.plakette-values)
public partial class PrintPage
{
    private void SavePdf_Click(object? sender, RoutedEventArgs e) => Ui.Run(State, SavePdfAsync, ExportStrings.Export_Print_SavePdf);

    private void LoadValues_Click(object? sender, RoutedEventArgs e) => Ui.Run(State, LoadValuesAsync, ExportStrings.Export_Print_LoadValues);

    private void SaveValues_Click(object? sender, RoutedEventArgs e) => Ui.Run(State, SaveValuesAsync, ExportStrings.Export_Print_SaveValues);

    /// <summary>„Als PDF …“: Optionen des PDF (Bogen, Darstellung, Farben …), dann der Dateidialog.</summary>
    private async Task SavePdfAsync()
    {
        if (IsBusy) return;
        RefreshNow();
        if (HasErrors)
        {
            State.Report(NoticeKind.Error, PrintStrings.Print_Page_FixErrors);
            return;
        }
        if (ExportFiles.Find("pdf") is not { } pdf) return;
        var request = await ExportDialog.ShowAsync(this, [pdf], "pdf", canAllLabels: false);
        if (request is null) return;
        if (await ExportFiles.PickTargetAsync(State, pdf, ExportStrings.Export_Print_SavePdf) is not { } path) return;
        await SavePdfToAsync(path, request);
    }

    /// <summary>
    /// Schreibt den ganzen Auftrag als PDF nach <paramref name="path"/> – je Etikett (und Kopie) eine Seite bzw. ein Feld
    /// des Bogens, genau die Werte des Drucks. Wie ein Druck: globale Zähler und gemerkte Werte gehen weiter.
    /// </summary>
    internal Task SavePdfToAsync(string path, ExportRequest? request = null)
    {
        if (IsBusy) return Running;
        request ??= new ExportRequest(ExportFiles.Find("pdf")!, null, new Dictionary<string, string>());
        return Running = AllLabels ? SavePdfAllCoreAsync(path, request) : SavePdfCoreAsync(path, request);
    }

    private async Task SavePdfCoreAsync(string path, ExportRequest request)
    {
        if (Prepare() is not { } prepared) return;
        string? counts = FileCountsNote;
        using var busy = StartBusy(ExportStrings.Export_Print_Saving);
        var token = busy.Token;
        bool done = false;
        try
        {
            var job = prepared.Job;
            var engine = prepared.Engine;
            var labels = await Task.Run(() =>
            {
                var list = new List<ExportLabel>(job.Quantity * job.Copies);
                var same = engine.DependsOnIndex ? null : engine.Resolve(0);
                for (int i = 0; i < job.Quantity; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var data = same ?? engine.Resolve(i);
                    for (int c = 0; c < job.Copies; c++) list.Add(new ExportLabel(0, data));
                }
                return (IReadOnlyList<ExportLabel>)list;
            }, token);
            var result = await ExportFiles.WriteAsync(State, request.Exporter, job.Document, path, ExportFiles.Options(request, labels), token, counts);
            done = result is not null;
            Finish(prepared, done ? SendState.Sent : SendState.NotSent);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            State.Report(NoticeKind.Warning, PrintStrings.Print_Page_SaveCancelled);
        }
        finally
        {
            if (!done) prepared.Data.Abort();
            EndBusy();
        }
    }

    // ================= Druckwerte =================

    private static readonly FilePickerFileType s_valuesType = new(ExportStrings.Export_Print_ValuesFileType)
    {
        Patterns = [.. PrintValues.ReadExtensions.Select(e => "*" + e)],
    };

    /// <summary>„Werte laden …“: Dateidialog, dann <see cref="LoadValuesFromAsync"/>.</summary>
    private async Task LoadValuesAsync()
    {
        if (State.Storage?.Invoke() is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = ExportStrings.Export_Print_LoadValues, AllowMultiple = false, FileTypeFilter = [s_valuesType] });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        await LoadValuesFromAsync(path);
    }

    /// <summary>
    /// Setzt die Werte aus <paramref name="path"/> in die Eingabekarten (Eingaben und abgefragte Zähler); Namen ohne Karte
    /// stehen in der Meldung. Gibt die Zahl der gesetzten Werte zurück.
    /// </summary>
    internal async Task<int> LoadValuesFromAsync(string path)
    {
        PrintValueSet set;
        try
        {
            set = await Task.Run(() => PrintValues.Load(path));
        }
        catch (PrintValueException ex)
        {
            State.Report(NoticeKind.Error, ex.Message);
            return 0;
        }
        int applied = 0;
        var unused = new List<string>();
        foreach (var (name, value) in set.Values)
        {
            // Bei „Alle Etiketten“ kann es mehrere Karten mit demselben Namen geben: Der Wert gilt für jede
            bool used = false;
            foreach (var card in _cards.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                if (card.TextBox is { } box) box.Text = value;
                else if (card.StartBox is { } start && long.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n)) start.Value = n;
                else continue;
                used = true;
            }
            if (used) applied++;
            else if (!unused.Contains(name, StringComparer.OrdinalIgnoreCase)) unused.Add(name);
        }
        RefreshNow();
        string text = string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Print_ValuesLoaded, applied, path);
        if (unused.Count > 0) text += " " + string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Values_Unused, string.Join(", ", unused));
        State.Report(unused.Count > 0 ? NoticeKind.Warning : NoticeKind.Success, text);
        return applied;
    }

    /// <summary>„Werte speichern …“: Dateidialog, dann <see cref="SaveValuesToAsync"/>.</summary>
    private async Task SaveValuesAsync()
    {
        if (State.Storage?.Invoke() is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ExportStrings.Export_Print_SaveValues,
            SuggestedFileName = State.DocumentPath is null ? Strings.App_Document_Untitled : Path.GetFileNameWithoutExtension(State.DocumentPath),
            DefaultExtension = PrintValues.Extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            // B10: auch .values/.defaults als Zeilen name=wert
            FileTypeChoices = [new FilePickerFileType(ExportStrings.Export_Print_ValuesFileType) { Patterns = ["*" + PrintValues.Extension, "*.values", "*.defaults"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        await SaveValuesToAsync(path);
    }

    /// <summary>
    /// Speichert die Eingaben und Startwerte als <c>.plakette-values</c>; mit der Endung <c>.values</c>/<c>.defaults</c>
    /// als Zeilen <c>name=wert</c> (B10, nur die Eingaben).
    /// </summary>
    internal async Task SaveValuesToAsync(string path)
    {
        string extension = Path.GetExtension(path);
        bool lines = extension.Equals(".values", StringComparison.OrdinalIgnoreCase) || extension.Equals(".defaults", StringComparison.OrdinalIgnoreCase);
        var (texts, starts) = ShownValues();
        string text = lines
            ? PrintValues.ToLines(texts)
            : PrintValues.ToJson(texts, starts, State.DocumentPath is null ? null : Path.GetFileName(State.DocumentPath));
        Core.Library.ServerFiles.RefuseWrite(path);
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
        State.Report(NoticeKind.Success, string.Format(CultureInfo.CurrentCulture, ExportStrings.Export_Print_ValuesSaved, path));
    }
}
