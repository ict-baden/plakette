// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.RegularExpressions;
using Plakette.Core.Data;
using Plakette.Core.Model;

namespace Plakette.Core.Forms;

/// <summary>
/// Welche Werte ein Formular selbst weiterzählt: mit „Variable setzen“ und Schrittweite, mit einem Skript, das den Wert aus dem bisherigen
/// berechnet, oder über eine eigene Variable, aus der er kommt (<c>Serie = {Nr}</c>, danach <c>Nr + 1</c>). Ein gemerkter Zähler behält
/// dort seine Nummer, bis das Formular weiterzählt (<see cref="FormValues"/>).
/// </summary>
internal static class FormCounting
{
    /// <summary>Die Namen, die das Formular selbst weiterzählt.</summary>
    /// <param name="form">Das laufende Formular; null = keins.</param>
    /// <param name="running">Die Aktionen des laufenden Ablaufs.</param>
    /// <param name="document">Die Datei (Aktionen „Variable geändert“ der Variablen, die das Formular ändert).</param>
    public static IReadOnlySet<string> Names(FormDefinition? form, IReadOnlyList<FormAction> running, LabelDocument document)
    {
        var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Ziel → Namen, aus denen sein Wert kommt
        var sources = new List<(string Target, Func<string, bool> Uses)>();
        var changed = new Queue<string>();
        var actions = running.Concat((form?.AllBindings() ?? []).SelectMany(b => b.Binding.Actions ?? []));
        foreach (var obj in form?.AllObjects() ?? []) changed.Enqueue(obj.Get("variable"));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };
        while (true)
        {
            foreach (var action in Active(actions))
            {
                string target = action.Get(action.Type == FormActionTypes.ExecuteScript ? "resultVariable" : "variable");
                changed.Enqueue(target);
                if (target.Length == 0) continue;
                if (action.Type == FormActionTypes.SetVariable)
                {
                    if (action.Get("step").Trim() is not ("" or "0")) counted.Add(target);
                    else if (Template.Parse(action.Get("value")).ReferencedNames is { Count: > 0 } names) sources.Add((target, n => names.Contains(n, StringComparer.OrdinalIgnoreCase)));
                }
                else if (action.Type == FormActionTypes.ExecuteScript)
                {
                    string script = action.Get("script");
                    if (Mentions(script, target)) counted.Add(target);
                    else sources.Add((target, n => Mentions(script, n)));
                }
            }
            // Was das Formular ändert, löst die Aktionen „Variable geändert“ aus
            string? next = null;
            while (next is null && changed.TryDequeue(out var name)) if (seen.Add(name)) next = name;
            if (next is null) break;
            actions = (document.SolutionVariables ?? []).Concat((document.Labels ?? []).SelectMany(l => l?.Variables ?? []))
                .FirstOrDefault(v => string.Equals(v?.Name, next, StringComparison.OrdinalIgnoreCase))?.OnChange ?? [];
        }
        while (sources.RemoveAll(s => counted.Contains(s.Target) || (counted.Any(s.Uses) && counted.Add(s.Target))) > 0) { }
        return counted;
    }

    /// <summary>Alle eingeschalteten Aktionen des Baums.</summary>
    private static IEnumerable<FormAction> Active(IEnumerable<FormAction> actions) =>
        FormAccess.AllActions(actions).Where(a => a.Action.Enabled && a.Parents.All(p => p.Enabled)).Select(a => a.Action);

    /// <summary>Kommt der Name als eigenes Wort im Skript vor?</summary>
    private static bool Mentions(string script, string name) =>
        name.Length > 0 && Regex.IsMatch(script, string.Create(CultureInfo.InvariantCulture, $@"(?<!\w){Regex.Escape(name)}(?!\w)"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
