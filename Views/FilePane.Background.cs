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
        _navigationCancellation?.Cancel();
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
        foreach (var preview in _previews.Keys.ToArray()) preview.SetItem(null, false);
        _previews.Clear();
        _items.Clear();
        _directoryItems.Clear();
        LoadingIndicator.IsActive = false;
        LoadingIndicator.Visibility = Visibility.Collapsed;
    }
    internal void ResumeFromBackground()
    {
        if (!_backgroundSuspended) return;
        _backgroundSuspended = false;
        if (_activeTab?.Tag is PaneTabState state) _selectionAfterRefresh = state.Selection;
        RefreshLocation();
    }
}
