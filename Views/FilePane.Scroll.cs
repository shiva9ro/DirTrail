using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    // A tab owns its positions. Separate view modes avoid reusing a pixel offset
    // from a different row/tile size. Nothing is persisted to disk.
    private sealed class FolderScrollPositions
    {
        private readonly Dictionary<string, double[]> _positions = new(StringComparer.OrdinalIgnoreCase);

        public double Get(string path, int view) => _positions.TryGetValue(path, out var offsets) ? offsets[view] : 0;

        public void Save(string path, int view, double offset)
        {
            if (path.Length == 0 || !double.IsFinite(offset) || offset < 0) return;
            if (!_positions.TryGetValue(path, out var offsets)) _positions[path] = offsets = new double[5];
            offsets[view] = offset;
        }

        public FolderScrollPositions Clone()
        {
            var copy = new FolderScrollPositions();
            foreach (var (path, offsets) in _positions) copy._positions.Add(path, (double[])offsets.Clone());
            return copy;
        }
    }

    private bool _scrollContentReady;
    private object? _pendingScrollRestore;

    private void InitializeScrollPreservation()
    {
        // User interaction wins over a queued layout/focus restoration.
        FileList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => CancelPendingScrollRestore()), true);
        FileList.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => CancelPendingScrollRestore()), true);
        FileList.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => CancelPendingScrollRestore()), true);
    }

    private void CancelPendingScrollRestore() => _pendingScrollRestore = null;

    private void InvalidateScrollContent()
    {
        CancelPendingScrollRestore();
        _scrollContentReady = false;
    }

    private void CaptureFolderScroll(PaneTabState owner)
    {
        // An empty placeholder, a pending restore or the recycle bin must never
        // overwrite the saved position of the actual directory.
        if (!_scrollContentReady || _pendingScrollRestore is not null || IsRecycleBinOpen || _backgroundSuspended ||
            _activeTab?.Tag != owner || !FileList.IsLoaded || FileList.ActualHeight <= 0) return;
        for (DependencyObject? node = FileList; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement element && element.Visibility == Visibility.Collapsed) return;
        if (VisualChild<ScrollViewer>(FileList) is { } scroll)
            owner.ScrollPositions.Save(_currentPath, _viewMode, scroll.VerticalOffset);
    }

    private void RestoreFolderScroll(PaneTabState owner, bool afterFocus = true)
    {
        _scrollContentReady = true;
        CancelPendingScrollRestore();
        string path = _currentPath;
        int view = _viewMode, version = _navigationVersion;
        double offset = owner.ScrollPositions.Get(path, view);
        var ticket = new object();
        _pendingScrollRestore = ticket;

        bool IsCurrent() => ReferenceEquals(_pendingScrollRestore, ticket) && _activeTab?.Tag == owner &&
            _navigationVersion == version && _viewMode == view && !IsRecycleBinOpen && !_backgroundSuspended &&
            string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase);

        void Apply()
        {
            if (!IsCurrent()) return;
            FileList.UpdateLayout();
            if (!IsCurrent() || VisualChild<ScrollViewer>(FileList) is not { } scroll) return;
            double target = Math.Clamp(offset, 0, scroll.ScrollableHeight);
            bool changed = scroll.ChangeView(null, target, null, true);
            if (AppLog.DetailedLogging)
                AppLog.Write("scroll-detail", $"pane={Name} request={version} path={path} view={view} saved={offset:F1} target={target:F1} actual={scroll.VerticalOffset:F1} accepted={changed}");
        }

        Apply();
        // ApplySort may queue focus restoration, which can bring a row into view.
        // Reapply once after that layout work, not on a timer or every scroll event.
        if (afterFocus && DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            try { Apply(); }
            finally { if (ReferenceEquals(_pendingScrollRestore, ticket)) CancelPendingScrollRestore(); }
        })) return;
        if (ReferenceEquals(_pendingScrollRestore, ticket)) CancelPendingScrollRestore();
    }
}
