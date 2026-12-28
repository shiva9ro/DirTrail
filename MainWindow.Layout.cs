using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace DirTrail;

public sealed partial class MainWindow
{
    private double _sidebarWidth = 220;
    private bool _sidebarVisible = true;
    private void Sidebar_Click(object sender, RoutedEventArgs e) => SetSidebarVisible(SidebarCommand.IsChecked == true);

    private void SetSidebarVisible(bool visible)
    {
        if (_sidebarVisible == visible) return;
        // Move away from any control that is about to disappear, without switching panes.
        var pane = ActivePane;
        bool returnFocus = !visible && WindowRoot.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focus &&
            (IsWithinFocusScope(focus, SharedTree) || IsWithinFocusScope(focus, SidebarSplitter));
        bool focusMoved = !returnFocus || pane.TryFocusFileListRegion();
        _sidebarVisible = visible;
        ApplySidebarWidth();
        if (!focusMoved) pane.TryFocusFileListRegion();
        SaveSidebarPreferences();
    }

    private void RevealPaneInTree(bool left)
    {
        Activate(left);
        SetSidebarVisible(true);
        SharedTree.RevealCurrentPlace();
    }

    private void SidebarWidth_Loaded(object sender, RoutedEventArgs e)
        => Views.ResizeCursor.Set((UIElement)sender, Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    private void ApplySidebarWidth()
    {
        if (PaneLayout is null || SharedTree is null || SidebarSplitter is null || SidebarCommand is null) return;
        double limit = PaneLayout.ActualWidth > 0 ? Math.Max(140, Math.Min(600, PaneLayout.ActualWidth - (_dualPane ? 480 : 280))) : 600;
        PaneLayout.ColumnDefinitions[0].Width = new GridLength(_sidebarVisible ? Math.Clamp(_sidebarWidth, 140, limit) : 0);
        PaneLayout.ColumnDefinitions[1].Width = new GridLength(_sidebarVisible ? 12 : 0);
        SharedTree.Visibility = SidebarSplitter.Visibility = _sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        SidebarCommand.IsChecked = _sidebarVisible;
        ApplyPreviewLayout();
    }
    private void PaneLayout_SizeChanged(object sender, SizeChangedEventArgs e) => ApplySidebarWidth();
    private void SidebarWidth_Delta(object sender, DragDeltaEventArgs e)
    {
        if (!_sidebarVisible) return;
        double limit = Math.Max(140, Math.Min(600, PaneLayout.ActualWidth - (_dualPane ? 480 : 280)));
        _sidebarWidth = Math.Clamp(PaneLayout.ColumnDefinitions[0].ActualWidth + e.HorizontalChange, 140, limit);
        ApplySidebarWidth();
    }
    private void SidebarWidth_Completed(object sender, DragCompletedEventArgs e) => SaveSidebarPreferences();
    private void SidebarWidth_Reset(object sender, DoubleTappedRoutedEventArgs e)
    {
        _sidebarWidth = 220;
        ApplySidebarWidth();
        SaveSidebarPreferences();
        e.Handled = true;
    }
    private void SaveSidebarPreferences()
    {
        if (!_sessionReady || !_settingsWritable || _closing) return;
        _preferences = _preferences with { SidebarWidth = _sidebarWidth, SidebarVisible = _sidebarVisible };
        _lastSave = PersistPreferencesAsync(_preferences);
    }
}
