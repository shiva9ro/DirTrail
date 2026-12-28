using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private TabViewItem? _pressedTab;
    private Point _tabPressPoint;
    private uint _tabPointer;
    private bool _tabDragging, _tabTransferInProgress;
    private bool CanTransferTab => !_copyInProgress && !IsTabSwitching && _inlineEditor is null;

    private void InitializeTabDrag()
    {
        // OLE owns this window's file drop targets. Tab moves stay inside XAML
        // pointer capture and never publish a file IDataObject or start DoDragDrop.
        PaneTabs.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(TabPointerPressed), true);
        PaneTabs.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(TabPointerMoved), true);
        PaneTabs.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(TabPointerReleased), true);
        PaneTabs.PointerCaptureLost += (_, _) => CancelTabDrag();
        PaneTabs.PointerCanceled += (_, _) => CancelTabDrag();
        PaneTabs.PointerExited += (_, _) => { if (!_tabDragging) _pressedTab = null; };
        PaneTabs.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape && _pressedTab is not null) { CancelTabDrag(); e.Handled = true; } };
        Unloaded += (_, _) => CancelTabDrag();
    }

    private void TabPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!CanTransferTab || !e.GetCurrentPoint(PaneTabs).Properties.IsLeftButtonPressed) return;
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node is not null && node != PaneTabs; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase) return; // Close/add/scroll buttons keep their normal action.
            if (node is not TabViewItem tab || !PaneTabs.TabItems.Contains(tab)) continue;
            _pressedTab = tab; _tabPointer = e.Pointer.PointerId;
            _tabPressPoint = e.GetCurrentPoint(PaneTabs).Position;
            return;
        }
    }

    private void TabPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedTab is null || e.Pointer.PointerId != _tabPointer) return;
        var point = e.GetCurrentPoint(PaneTabs);
        if (!point.Properties.IsLeftButtonPressed || !CanTransferTab) { CancelTabDrag(); return; }
        if (!_tabDragging)
        {
            if (Math.Abs(point.Position.X - _tabPressPoint.X) < 8 && Math.Abs(point.Position.Y - _tabPressPoint.Y) < 8) return;
            if (!PaneTabs.CapturePointer(e.Pointer)) { CancelTabDrag(); return; }
            _tabDragging = true;
        }
        TabDropMarker.Visibility = Visibility.Collapsed;
        if (OtherPane is { } other) other.TabDropMarker.Visibility = Visibility.Collapsed;
        if (TabDropTarget(e) is { } target)
        {
            double pointerX = e.GetCurrentPoint(target.PaneTabs).Position.X;
            if (VisualChild<ScrollViewer>(target.PaneTabs) is { } scroll)
            {
                double delta = pointerX < 24 ? -20 : pointerX > target.PaneTabs.ActualWidth - 24 ? 20 : 0;
                if (delta != 0) scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset + delta, 0, scroll.ScrollableWidth), null, null, true);
            }
            int index = target.TabInsertionIndex(e.GetCurrentPoint(target.PaneTabs).Position.X);
            double x = 0;
            if (target.PaneTabs.TabItems.Count > 0)
            {
                var tab = (TabViewItem)target.PaneTabs.TabItems[Math.Min(index, target.PaneTabs.TabItems.Count - 1)];
                x = tab.TransformToVisual(target.PaneTabs).TransformPoint(new Point()).X;
                if (index == target.PaneTabs.TabItems.Count) x += tab.ActualWidth;
            }
            target.TabDropMarker.Margin = new Thickness(Math.Clamp(x, 0, Math.Max(0, target.PaneTabs.ActualWidth - 3)), 0, 0, 0);
            target.TabDropMarker.Visibility = Visibility.Visible;
        }
        e.Handled = true;
    }

    private FilePane? TabDropTarget(PointerRoutedEventArgs e)
    {
        foreach (var pane in new[] { this, OtherPane })
        {
            if (pane is null || !pane.CanTransferTab || pane.Visibility != Visibility.Visible) continue;
            bool visible = true;
            for (DependencyObject? node = pane; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is UIElement { Visibility: Visibility.Collapsed }) { visible = false; break; }
            if (!visible) continue;
            var p = e.GetCurrentPoint(pane.PaneTabs).Position;
            if (p.X >= 0 && p.X < pane.PaneTabs.ActualWidth && p.Y >= 0 && p.Y < pane.PaneTabs.ActualHeight) return pane;
        }
        return null;
    }

    private int TabInsertionIndex(double x)
    {
        for (int i = 0; i < PaneTabs.TabItems.Count; i++)
        {
            var tab = (TabViewItem)PaneTabs.TabItems[i];
            if (x < tab.TransformToVisual(PaneTabs).TransformPoint(new Point()).X + tab.ActualWidth / 2) return i;
        }
        return PaneTabs.TabItems.Count;
    }

    private async void TabPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedTab is not { } tab || e.Pointer.PointerId != _tabPointer) return;
        var target = _tabDragging ? TabDropTarget(e) : null;
        int index = target?.TabInsertionIndex(e.GetCurrentPoint(target.PaneTabs).Position.X) ?? 0;
        bool dragged = _tabDragging;
        CancelTabDrag();
        if (dragged) e.Handled = true;
        if (target is null) return;
        try { await MoveTabAsync(tab, target, index); }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("TabMoveFailed"), UiText.ErrorMessage(ex.Message), ex); }
    }

    private void CancelTabDrag()
    {
        bool captured = _tabDragging;
        _pressedTab = null; _tabDragging = false;
        TabDropMarker.Visibility = Visibility.Collapsed;
        if (OtherPane is { } other) other.TabDropMarker.Visibility = Visibility.Collapsed;
        if (captured) PaneTabs.ReleasePointerCaptures();
    }

    private static PaneTabState CopyTabState(PaneTabState state) => new()
    {
        Path = state.Path, CommittedPath = state.CommittedPath, History = state.History.Clone(),
        ExternalRequestId = state.ExternalRequestId, PendingExternalSelection = state.PendingExternalSelection?.ToArray(),
        ReadKind = state.ReadKind, RestorePending = state.RestorePending,
        ResumeTransferredNavigation = state.Read.Current is { } request && state.HistoryApplied != request,
        Filter = state.Filter, Sort = state.Sort, Descending = state.Descending, View = state.View,
        FilesOnly = state.FilesOnly, Hidden = state.Hidden, System = state.System,
        Columns = state.Columns, VisibleColumns = state.VisibleColumns, DateGrouping = state.DateGrouping,
        Selection = state.Selection.ToArray(), ScrollPositions = state.ScrollPositions.Clone(),
        Items = state.Read.Current is null || state.HistoryApplied == state.Read.Current ? state.Items?.ToArray() : null
    };

    private TabViewItem CreateTransferredTab(PaneTabState state)
    {
        var tab = new TabViewItem { Header = TabLocationTitle(state.Path), Tag = state };
        ToolTipService.SetToolTip(tab, state.Path == RecyclePath ? UiText.Get("RecycleBin") : state.Path); ConfigureTabMenu(tab); return tab;
    }

    private async Task MoveTabAsync(TabViewItem tab, FilePane target, int index)
    {
        if (!CanTransferTab || !target.CanTransferTab || !PaneTabs.TabItems.Contains(tab) || tab.Tag is not PaneTabState state) return;
        if (target == this)
        {
            int old = PaneTabs.TabItems.IndexOf(tab);
            if (index > old) index--;
            if (old == index) return;
            _settingTabSelection = true;
            try { PaneTabs.TabItems.RemoveAt(old); PaneTabs.TabItems.Insert(index, tab); PaneTabs.SelectedItem = _activeTab; }
            finally { _settingTabSelection = false; }
            TabsChanged?.Invoke(this, EventArgs.Empty); return;
        }
        CaptureTabState();
        if (state.Path.Length == 0) return;
        _tabTransferInProgress = target._tabTransferInProgress = true;
        var moved = target.CreateTransferredTab(CopyTabState(state));
        var previousTarget = target._activeTab;
        TabViewItem? replacement = null;
        bool committed = false, createdReplacement = false;
        try
        {
            target.PaneTabs.TabItems.Insert(Math.Clamp(index, 0, target.PaneTabs.TabItems.Count), moved);
            if (!await target.SelectTabAsync(moved)) return;
            if (tab == _activeTab)
            {
                if (PaneTabs.TabItems.Count == 1)
                {
                    replacement = CreateTransferredTab(CopyTabState(state));
                    createdReplacement = true;
                    PaneTabs.TabItems.Add(replacement);
                }
                else replacement = PaneTabs.TabItems.OfType<TabViewItem>().First(t => t != tab);
                if (!await SelectTabAsync(replacement)) return;
            }
            state.Closed = true; state.Read.Dispose();
            PaneTabs.TabItems.Remove(tab);
            committed = true;
            target.Activated?.Invoke(target, EventArgs.Empty);
        }
        finally
        {
            if (!committed)
            {
                if (previousTarget is not null) await target.SelectTabAsync(previousTarget);
                if (moved.Tag is PaneTabState abandoned) { abandoned.Closed = true; abandoned.Read.Dispose(); }
                target.PaneTabs.TabItems.Remove(moved);
                if (createdReplacement && replacement is not null && replacement != _activeTab)
                    PaneTabs.TabItems.Remove(replacement);
            }
            _tabTransferInProgress = target._tabTransferInProgress = false;
            UpdateTabCloseButtons(); target.UpdateTabCloseButtons();
            TabsChanged?.Invoke(this, EventArgs.Empty); target.TabsChanged?.Invoke(target, EventArgs.Empty);
        }
    }
}
