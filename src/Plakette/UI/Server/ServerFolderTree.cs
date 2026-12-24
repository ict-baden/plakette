// SPDX-License-Identifier: MIT
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Plakette.Core.Resources;
using Plakette.Services.Server;
using Setzerei.Client;

namespace Plakette.UI.Server;

/// <summary>Die Ordner der Setzerei als Baum; ganz oben steht die Ablage selbst. Auswahl und aufgeklappte Ordner bleiben beim Neuladen.</summary>
internal sealed class ServerFolderTree : TreeView
{
    private const string RootKey = "";

    private readonly string _rootName;
    private readonly HashSet<string> _open = [RootKey];
    private IReadOnlyList<FolderRight> _rootRights = [];
    private bool _filling;

    /// <summary>Baum; <paramref name="rootName"/> ist der Text des obersten Eintrags.</summary>
    public ServerFolderTree(string rootName)
    {
        _rootName = rootName;
        Tag = "folders";
        AutomationProperties.SetName(this, ServerStrings.Server_Library_Folder);
        SelectionChanged += (_, _) => { if (!_filling && SelectedItem is not null) FolderChanged?.Invoke(); };
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(TreeView);

    /// <summary>Ein anderer Ordner ist gewählt.</summary>
    public event Action? FolderChanged;

    /// <summary>Der gewählte Ordner; null = oberste Ebene.</summary>
    public FolderItem? Folder => (SelectedItem as TreeViewItem)?.Tag as FolderItem;

    /// <summary>Alle Ordner, wie der Server sie geliefert hat.</summary>
    public IReadOnlyList<FolderItem> Folders { get; private set; } = [];

    /// <summary>Darf die Person in den gewählten Ordner etwas ablegen?</summary>
    public bool CanWrite => (Folder?.Rights ?? _rootRights).Contains(FolderRight.Write);

    /// <summary>Zeigt die Ordner; die Auswahl bleibt, solange es den Ordner gibt.</summary>
    public void Fill(FolderTree tree)
    {
        var selected = Folder?.Id;
        foreach (var item in Nodes(Items)) Note(item);
        (Folders, _rootRights) = (tree.Items, tree.RootRights);
        var root = Node(_rootName, null);
        var nodes = new Dictionary<string, TreeViewItem>(StringComparer.Ordinal);
        // Eltern stehen zuerst; ein Ordner, dessen Eltern die Person nicht sieht, kommt nach oben
        foreach (var folder in tree.Items.OrderBy(f => f.Path.Count(c => c == '/')).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (nodes.ContainsKey(folder.Id)) continue;
            var node = nodes[folder.Id] = Node(ServerConnection.Clean(folder.Name), folder);
            (folder.ParentId is { } parent && nodes.TryGetValue(parent, out var above) ? above : root).Items.Add(node);
        }
        _filling = true;
        try
        {
            Items.Clear();
            Items.Add(root);
            SelectedItem = selected is not null && nodes.TryGetValue(selected, out var again) ? again : root;
        }
        finally
        {
            _filling = false;
        }
    }

    /// <summary>Wählt einen Ordner und klappt die darüber auf; null = oberste Ebene.</summary>
    public void Select(string? folderId)
    {
        var item = Nodes(Items).FirstOrDefault(n => (n.Tag as FolderItem)?.Id == folderId);
        if (item is null) return;
        for (var parent = item.Parent as TreeViewItem; parent is not null; parent = parent.Parent as TreeViewItem) parent.IsExpanded = true;
        SelectedItem = item;
    }

    private void Note(TreeViewItem item)
    {
        var key = (item.Tag as FolderItem)?.Id ?? RootKey;
        if (item.IsExpanded) _open.Add(key);
        else _open.Remove(key);
    }

    private TreeViewItem Node(string name, FolderItem? folder)
    {
        var item = new TreeViewItem
        {
            Header = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = folder, IsExpanded = _open.Contains(folder?.Id ?? RootKey),
        };
        AutomationProperties.SetName(item, name);
        if (folder?.Description is { Length: > 0 } description) ToolTip.SetTip(item, ServerConnection.Clean(description));
        return item;
    }

    private static IEnumerable<TreeViewItem> Nodes(IEnumerable<object?> items)
    {
        foreach (var item in items.OfType<TreeViewItem>())
        {
            yield return item;
            foreach (var child in Nodes(item.Items)) yield return child;
        }
    }
}
