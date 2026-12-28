using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Microsoft.UI.Input;
using DirTrail.Models;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private Point? _selectionOrigin;
    private Point _selectionPointer;
    private bool _selectionActive, _selectionAdd, _selectionInvert;
    private HashSet<object> _selectionBefore = new();
    private readonly Dictionary<object, Rect> _selectionBounds = new();
    private ScrollViewer? _selectionScroll;
    private readonly DispatcherTimer _selectionTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };

    private void InitializeMouseSelection()
    {
        FileList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SelectionPressed), true);
        FileList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(SelectionMoved), true);
        FileList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SelectionReleased), true);
        FileList.PointerCanceled += (_, _) => EndMouseSelection();
        FileList.PointerCaptureLost += (_, _) => EndMouseSelection();
        Unloaded += (_, _) => EndMouseSelection();
        _items.CollectionChanged += (_, _) => EndMouseSelection();
        _selectionTimer.Tick += (_, _) =>
        {
            if (!_selectionActive || _selectionScroll is null) return;
            double delta = _selectionPointer.Y < 24 ? -18 : _selectionPointer.Y > FileList.ActualHeight - 24 ? 18 : 0;
            if (delta != 0) _selectionScroll.ChangeView(null, _selectionScroll.VerticalOffset + delta, null, true);
            UpdateMouseSelection();
        };
    }

    private static T? VisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) return result;
            if (VisualChild<T>(child) is T nested) return nested;
        }
        return null;
    }

    private void SelectionPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !e.GetCurrentPoint(FileList).Properties.IsLeftButtonPressed) return;
        // Item drags remain file D&D; rectangle selection starts in the background/gutter.
        for (var node = e.OriginalSource as DependencyObject; node is not null && node != FileList; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollBar or Button or TextBox) return;
            if (node is ListViewItem item)
            {
                _nativeDragOrigin = e.GetCurrentPoint(FileList).Position;
                _nativeDragItem = item;
                if ((Services.AppLog.DetailedLogging || Services.AppDataPaths.OverrideDirectory is not null) &&
                    FileList.ItemFromContainer(item) is FileItem pressed)
                    Services.OleFileReceiver.Log($"Source pointer pressed pane={Name} name={pressed.Name} position={_nativeDragOrigin}");
                return;
            }
        }
        _selectionScroll = VisualChild<ScrollViewer>(FileList);
        _selectionPointer = e.GetCurrentPoint(FileList).Position;
        _selectionOrigin = new Point(_selectionPointer.X, _selectionPointer.Y + (_selectionScroll?.VerticalOffset ?? 0));
        _selectionInvert = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        _selectionAdd = _selectionInvert ||
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
        _selectionBefore = FileList.SelectedItems.ToHashSet();
        _selectionBounds.Clear();
        FocusListBackground(_selectionScroll);
        if (!FileList.CapturePointer(e.Pointer)) { EndMouseSelection(); return; }
        e.Handled = true;
    }

    private void FocusListBackground(ScrollViewer? scroll, FocusState focusState = FocusState.Pointer)
    {
        bool moved = FileList.Focus(focusState);
        if (FileList.XamlRoot is not { } root) return;
        var actual = FocusManager.GetFocusedElement(root) as DependencyObject;
        bool? fallback = null;
        // An empty ListView may have no focusable row. Keep routed keys inside the list.
        if (!IsWithinVisual(actual, FileList) && scroll is not null)
        {
            bool temporary = !scroll.IsTabStop;
            if (temporary) scroll.IsTabStop = true;
            fallback = scroll.Focus(focusState);
            actual = FocusManager.GetFocusedElement(root) as DependencyObject;
            if (temporary)
            {
                if (ReferenceEquals(actual, scroll)) scroll.LostFocus += RestoreTabStop;
                else scroll.IsTabStop = false;
            }
        }
        if (Services.AppLog.DetailedLogging)
            Services.AppLog.Write("focus-detail", $"list-background pane={Name} items={FileList.Items.Count} moved={moved} fallback={fallback} inside={IsWithinVisual(actual, FileList)} actual={DescribeGroupFocusElement(actual)}");

        static void RestoreTabStop(object sender, RoutedEventArgs args)
        {
            var viewer = (ScrollViewer)sender;
            viewer.LostFocus -= RestoreTabStop;
            viewer.IsTabStop = false;
        }
    }

    private void SelectionMoved(object sender, PointerRoutedEventArgs e)
    {
        TryStartNativeDrag(e);
        if (_selectionOrigin is not Point origin) return;
        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsLeftButtonPressed) { EndMouseSelection(); return; }
        _selectionPointer = point.Position;
        if (!_selectionActive && Math.Abs(origin.X - point.Position.X) < 5 && Math.Abs(origin.Y - point.Position.Y - (_selectionScroll?.VerticalOffset ?? 0)) < 5) return;
        _selectionActive = true;
        _selectionTimer.Start();
        UpdateMouseSelection();
        e.Handled = true;
    }

    private void UpdateMouseSelection()
    {
        if (_selectionOrigin is not Point origin) return;
        double offset = _selectionScroll?.VerticalOffset ?? 0;
        var end = new Point(Math.Clamp(_selectionPointer.X, 0, FileList.ActualWidth), Math.Clamp(_selectionPointer.Y, 0, FileList.ActualHeight) + offset);
        var rect = new Rect(new Point(Math.Min(origin.X, end.X), Math.Min(origin.Y, end.Y)), new Point(Math.Max(origin.X, end.X), Math.Max(origin.Y, end.Y)));
        Canvas.SetLeft(SelectionBox, rect.X); Canvas.SetTop(SelectionBox, Math.Max(0, rect.Y - offset));
        SelectionBox.Width = rect.Width;
        SelectionBox.Height = Math.Max(0, Math.Min(FileList.ActualHeight, rect.Bottom - offset) - Math.Max(0, rect.Top - offset));
        SelectionBox.Visibility = Visibility.Visible;
        // Only realized containers; retain positions of items passed while auto-scrolling.
        if (FileList.ItemsPanelRoot is Panel panel)
            foreach (var container in panel.Children.OfType<ListViewItem>())
            {
                var item = FileList.ItemFromContainer(container);
                if (item is null) continue;
                var bounds = container.TransformToVisual(FileList).TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
                bounds.Y += offset; _selectionBounds[item] = bounds;
            }
        foreach (var pair in _selectionBounds)
        {
            bool hit = rect.Left < pair.Value.Right && rect.Right > pair.Value.Left && rect.Top < pair.Value.Bottom && rect.Bottom > pair.Value.Top;
            bool selected = _selectionInvert ? hit ^ _selectionBefore.Contains(pair.Key) : hit || (_selectionAdd && _selectionBefore.Contains(pair.Key));
            if (selected && !FileList.SelectedItems.Contains(pair.Key)) FileList.SelectedItems.Add(pair.Key);
            else if (!selected) FileList.SelectedItems.Remove(pair.Key);
        }
        if (!_selectionAdd)
            foreach (var item in FileList.SelectedItems.ToArray())
                if (!_selectionBounds.ContainsKey(item)) FileList.SelectedItems.Remove(item);
    }

    private void SelectionReleased(object sender, PointerRoutedEventArgs e)
    {
        _nativeDragOrigin = null; _nativeDragItem = null;
        if (_selectionOrigin is null) return;
        if (!_selectionActive && !_selectionAdd) FileList.SelectedItems.Clear();
        EndMouseSelection(); e.Handled = true;
    }
    private void EndMouseSelection()
    {
        _nativeDragOrigin = null; _nativeDragItem = null;
        _selectionOrigin = null; _selectionActive = false;
        _selectionTimer.Stop(); _selectionBounds.Clear();
        SelectionBox.Visibility = Visibility.Collapsed;
        FileList.ReleasePointerCaptures();
    }
}
