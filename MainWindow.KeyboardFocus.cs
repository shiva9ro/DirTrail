using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace DirTrail;

public sealed partial class MainWindow
{
    private enum FocusRegion { FileList, Places, History, Address, Toolbar }

    private static bool IsWithinFocusScope(DependencyObject? focus, DependencyObject scope)
    {
        for (var node = focus; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, scope)) return true;
        return false;
    }

    private FocusRegion? CurrentFocusRegion(DependencyObject? focus, Views.FilePane pane)
    {
        if (IsWithinFocusScope(focus, ToolbarLayout)) return FocusRegion.Toolbar;
        if (IsWithinFocusScope(focus, SharedTree))
            return SharedTree.IsHistoryFocus(focus) ? FocusRegion.History : FocusRegion.Places;
        if (pane.IsAddressRegionFocus(focus)) return FocusRegion.Address;
        if (IsWithinFocusScope(focus, pane)) return FocusRegion.FileList;
        return null;
    }

    private bool MoveFocusRegion(bool reverse)
    {
        var pane = ActivePane;
        if (!CanInvokeAdditionalShortcut(pane) || _operationDialog is not null || _statusOpen ||
            WindowRoot.XamlRoot is not { } root) return false;
        var focus = FocusManager.GetFocusedElement(root) as DependencyObject;
        // Do not pull focus out of a popup, menu or modal surface.
        if (focus is not null && !IsWithinFocusScope(focus, WindowRoot)) return false;

        var current = CurrentFocusRegion(focus, pane);
        const int regionCount = 5;
        int index = current.HasValue ? (int)current.Value : reverse ? 1 : regionCount - 1;
        int step = reverse ? -1 : 1;
        for (int i = 0; i < regionCount; i++)
        {
            index = (index + step + regionCount) % regionCount;
            var target = (FocusRegion)index;
            bool moved = target switch
            {
                FocusRegion.FileList => pane.TryFocusFileListRegion(),
                FocusRegion.Places => SharedTree.TryFocusPlacesRegion(),
                FocusRegion.History => SharedTree.TryFocusHistoryRegion(),
                FocusRegion.Address => pane.TryFocusAddressRegion(),
                FocusRegion.Toolbar => TryFocusToolbarRegion(),
                _ => false
            };
            if (!moved) continue;
            if (Services.AppLog.DetailedLogging)
                Services.AppLog.Write("focus-detail", $"region-key reverse={reverse} pane={pane.Name} from={current} to={target} focus={DescribeFocusElement(FocusManager.GetFocusedElement(root))}");
            return true;
        }
        return false;
    }

    private bool TryFocusToolbarRegion()
    {
        // Prefer the first available command without invoking it or opening its flyout.
        foreach (var button in SharedCommands.PrimaryCommands)
            if (button is Control { IsEnabled: true, Visibility: Visibility.Visible } control &&
                control.Focus(FocusState.Keyboard)) return true;
        return StatusCenterButton.Focus(FocusState.Keyboard);
    }
}
