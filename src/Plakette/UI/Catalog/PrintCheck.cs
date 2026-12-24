// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Plakette.Core.Catalog;
using Plakette.Core.Data;
using Plakette.Core.Model;
using Plakette.Core.Resources;

namespace Plakette.UI.Catalog;

/// <summary>Ein Etikett, das die Prüfung vor dem Druck ansieht.</summary>
/// <param name="Document">Das Etikett im jetzigen Stand (nach „Beheben“ neu gefragt).</param>
/// <param name="Index">Seine Stelle in der Datei.</param>
/// <param name="Title">Name in den Befunden, wenn mehrere Etiketten gedruckt werden; null = nur dieses.</param>
/// <param name="Context">Umgebung der Daten.</param>
/// <param name="Prompts">Die Eingaben.</param>
internal sealed record PrintCheckTarget(Func<LabelDocument> Document, int Index, string? Title, DataContext? Context, IReadOnlyDictionary<string, string> Prompts);

/// <summary>
/// Etikett-Prüfung vor dem Druck (E9, IC-440): findet sie etwas, zeigt ein Dialog die Befunde mit „Beheben“ (als Schritt
/// im Designer, rückgängig zu machen), „Trotzdem drucken“ und „Abbrechen“. Ausschalten in den Einstellungen
/// (<c>CheckBeforePrint</c>).
/// </summary>
internal static class PrintCheck
{
    /// <summary>Antwort des Dialogs (Tests: ohne Fenster; die Liste kann Behebungen anwenden).</summary>
    internal static Func<Visual, CheckList, Task<bool>>? Confirm { get; set; }

    /// <summary>Prüft die Etiketten mit den Werten des Drucks; true = drucken.</summary>
    public static async Task<bool> AllowAsync(Visual owner, AppState state, IReadOnlyList<PrintCheckTarget> targets, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(targets);
        if (!state.Settings.CheckBeforePrint) return true;
        // Zu welchem Etikett der Datei ein gezeigter Befund gehört
        var labels = new Dictionary<LabelCheckIssue, int>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<LabelCheckIssue> Run()
        {
            labels.Clear();
            var issues = new List<LabelCheckIssue>();
            foreach (var target in targets)
                foreach (var issue in LabelCheck.Run(target.Document(), new LabelCheckOptions
                {
                    Catalog = state.Stocks,
                    Printers = state.Settings.Printers,
                    Clock = clock,
                    Context = target.Context,
                    PromptValues = target.Prompts,
                    CheckRecords = true,
                    IncludeValidation = false,
                }))
                {
                    var shown = target.Title is null ? issue : issue with { Message = string.Format(CultureInfo.CurrentCulture, JobStrings.Job_All_At, target.Title, issue.Message) };
                    labels[shown] = target.Index;
                    issues.Add(shown);
                }
            return issues;
        }
        var issues = Run();
        if (issues.Count == 0) return true;
        var list = new CheckList(null, issue => Fix(owner, state, issue, labels.GetValueOrDefault(issue)));
        list.Show(issues);
        list.Fixed += () => list.Show(Run());
        return await (Confirm ?? ShowAsync)(owner, list);
    }

    /// <summary>Behebt am Etikett <paramref name="index"/> der Datei im Designer (ein Schritt für Rückgängig); ohne Designer direkt.</summary>
    private static bool Fix(Visual owner, AppState state, LabelCheckIssue issue, int index)
    {
        var label = state.Document.Labels.ElementAtOrDefault(index) ?? state.Document.PrimaryLabel;
        if (TopLevel.GetTopLevel(owner) is MainWindow window && window.PageFor("designer") is Pages.DesignerPage designer)
            return designer.Session.Edit(_ => LabelCheck.Apply(new LabelDocument { Labels = [label] }, issue),
                description: issue.FixText ?? CatalogStrings.Catalog_Check_Fix);
        bool changed = LabelCheck.Apply(new LabelDocument { Labels = [label] }, issue);
        if (changed) state.MarkEdited();
        return changed;
    }

    private static async Task<bool> ShowAsync(Visual owner, CheckList list)
    {
        var window = CatalogUi.NewWindow(CatalogStrings.Catalog_PrintCheck_Title, 640, 460);
        bool print = false;
        var go = CatalogUi.Button(CatalogStrings.Catalog_PrintCheck_Print, "", accent: true);
        var cancel = CatalogUi.Button(CatalogStrings.Catalog_Dialog_Cancel);
        go.Click += (_, _) => { print = true; window.Close(); };
        cancel.Click += (_, _) => window.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(go);
        buttons.Children.Add(cancel);
        var root = new DockPanel { Margin = new Thickness(20) };
        var text = CatalogUi.Text(CatalogStrings.Catalog_PrintCheck_Text);
        text.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(text, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(text);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = list });
        window.Content = root;
        window.Opened += (_, _) => cancel.Focus();
        await CatalogUi.ShowAsync(window, owner);
        return print;
    }
}
