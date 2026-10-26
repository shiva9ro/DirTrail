using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace DirTrail;

public sealed partial class MainWindow
{
    private double _sidebarWidth = 220;
    private void SidebarWidth_Loaded(object sender, RoutedEventArgs e)
        => Views.ResizeCursor.Set((UIElement)sender, Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    private void ApplySidebarWidth()
    {
        if (PaneLayout is null || ToolbarLayout is null) return;
        double limit = PaneLayout.ActualWidth > 0 ? Math.Max(140, Math.Min(600, PaneLayout.ActualWidth - (_dualPane ? 480 : 280))) : 600;
        var width = new GridLength(Math.Clamp(_sidebarWidth, 140, limit));
        PaneLayout.ColumnDefinitions[0].Width = width;
        ToolbarLayout.ColumnDefinitions[0].Width = width;
    }
    private void PaneLayout_SizeChanged(object sender, SizeChangedEventArgs e) => ApplySidebarWidth();
    private void SidebarWidth_Delta(object sender, DragDeltaEventArgs e)
    {
        double limit = Math.Max(140, Math.Min(600, PaneLayout.ActualWidth - (_dualPane ? 480 : 280)));
        _sidebarWidth = Math.Clamp(PaneLayout.ColumnDefinitions[0].ActualWidth + e.HorizontalChange, 140, limit);
        ApplySidebarWidth();
    }
    private void SidebarWidth_Completed(object sender, DragCompletedEventArgs e) => SaveSidebarWidth();
    private void SidebarWidth_Reset(object sender, DoubleTappedRoutedEventArgs e)
    {
        _sidebarWidth = 220;
        ApplySidebarWidth();
        SaveSidebarWidth();
        e.Handled = true;
    }
    private void SaveSidebarWidth()
    {
        if (!_sessionReady || !_settingsWritable || _closing) return;
        _preferences = _preferences with { SidebarWidth = _sidebarWidth };
        _lastSave = PersistPreferencesAsync(_preferences);
    }
}
