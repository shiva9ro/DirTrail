using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace DirTrail.Views;

public sealed partial class FolderTree
{
    private static bool IsWithinKeyboardRegion(DependencyObject? focus, DependencyObject scope)
    {
        for (var node = focus; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, scope)) return true;
        return false;
    }

    internal bool IsHistoryFocus(DependencyObject? focus) =>
        IsWithinKeyboardRegion(focus, HistoryPanel) || IsWithinKeyboardRegion(focus, HistoryHeading) ||
        IsWithinKeyboardRegion(focus, HistoryExpansionButton) || IsWithinKeyboardRegion(focus, HistoryMenuButton);

    private static bool FocusVisibleTree(TreeView tree)
    {
        if (tree.Visibility != Visibility.Visible || tree.RootNodes.Count == 0) return false;
        // FollowPath already selects the closest visible ancestor; do not expand or navigate.
        if (tree.SelectedNode is { } selected && tree.ContainerFromNode(selected) is TreeViewItem row &&
            row.Focus(FocusState.Keyboard)) return true;
        return tree.Focus(FocusState.Keyboard);
    }

    internal bool TryFocusPlacesRegion() =>
        Visibility == Visibility.Visible && PlacesBody.Visibility == Visibility.Visible &&
        (FocusVisibleTree(_leftActive ? LeftTree : RightTree) || PlacesHeading.Focus(FocusState.Keyboard));

    internal bool TryFocusHistoryRegion() =>
        Visibility == Visibility.Visible && HistoryPanel.Visibility == Visibility.Visible &&
        (FocusVisibleTree(HistoryTree) || HistorySearch.Focus(FocusState.Keyboard));
}
