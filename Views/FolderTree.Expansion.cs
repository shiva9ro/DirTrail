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
        SetExpansionButton(PlacesExpansionButton, _placeExpansion.ContainsKey((_leftActive ? _left : _right).View), "場所");
        SetExpansionButton(HistoryExpansionButton, _historyExpansion is not null, "履歴");
    }

    private static void SetExpansionButton(Button button, bool restore, string section)
    {
        if (button is null) return;
        string label = restore ? section + "を直前の展開状態に戻す" : section + "の枝をすべて折りたたむ";
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
        if (button.Content is FontIcon icon) icon.Glyph = restore ? "\uE8E2" : "\uF165";
    }
}
