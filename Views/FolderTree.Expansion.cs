using DirTrail.Services;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DirTrail.Views;

public sealed partial class FolderTree
{
    private readonly Dictionary<TreeView, HashSet<TreeViewNode>> _placeExpansion = new();
    private HashSet<string>? _historyExpansion;
    private bool _restoringPlaceExpansion;

    private static IEnumerable<TreeViewNode> ExpansionNodes(IEnumerable<TreeViewNode> roots)
    {
        foreach (var node in roots)
        {
            yield return node;
            foreach (var child in ExpansionNodes(node.Children)) yield return child;
        }
    }

    private void UpdateExpansionButtons()
    {
        SetExpansionButton(PlacesExpansionButton, _placeExpansion.ContainsKey((_leftActive ? _left : _right).View), UiText.Get("PlacesExpanded"));
        SetExpansionButton(HistoryExpansionButton, _historyExpansion is not null, UiText.Get("History"));
    }

    private static void SetExpansionButton(Button button, bool restore, string section)
    {
        if (button is null) return;
        string label = restore ? UiText.Format("RestoreBranches", section) : UiText.Format("CollapseBranches", section);
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
        if (button.Content is FontIcon icon) icon.Glyph = restore ? "\uE8E2" : "\uF165";
    }
}
