using System;
using System.Linq;
using Microsoft.UI.Xaml;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private bool _backgroundSuspended;
    internal void SuspendForBackground()
    {
        CaptureTabState();
        _backgroundSuspended = true;
        ++_contextMenuRequest;
        ++_navigationVersion;
        CancelTabReads();
        _navigationCancellation = null;
        _pendingRefresh = null;
        CancelFolderSizes();
        CancelInlineEdit();
        StopDirectoryWatching();
        ReleaseBackgroundItems();
    }
    private void ReleaseBackgroundItems()
    {
        if (!_backgroundSuspended || _copyInProgress || _switchingTabs) return;
        InvalidateScrollContent();
        foreach (var preview in _previews.Keys.ToArray()) preview.SetItem(null, false);
        _previews.Clear();
        _items.Clear();
        _directoryItems.Clear();
        _recycleItems = Array.Empty<DirTrail.Models.FileItem>();
        foreach (var tab in PaneTabs.TabItems.OfType<Microsoft.UI.Xaml.Controls.TabViewItem>())
            if (tab.Tag is PaneTabState state)
            {
                state.Items = null; state.RecycleGeneration++; state.RecycleTask = null;
            }
        LoadingIndicator.IsActive = false;
        LoadingIndicator.Visibility = Visibility.Collapsed;
    }
    internal System.Threading.Tasks.Task ResumeFromBackground()
    {
        if (!_backgroundSuspended) return System.Threading.Tasks.Task.CompletedTask;
        _backgroundSuspended = false;
        if (_activeTab?.Tag is PaneTabState state) _selectionAfterRefresh = state.Selection;
        return RefreshLocationAsync();
    }
}
