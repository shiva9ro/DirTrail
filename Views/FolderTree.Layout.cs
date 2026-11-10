using System;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using DirTrail.Services;
using Windows.System;

namespace DirTrail.Views;

public sealed partial class FolderTree
{
    private SidebarLayout _sidebarLayout = new();
    private readonly SidebarLayoutStore _layoutStore = new(Path.Combine(SettingsDirectory, "sidebar-layout.json"));
    private bool _layoutTouched;
    private void SidebarDivider_Loaded(object sender, RoutedEventArgs e)
        => ResizeCursor.Set((UIElement)sender, Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth);

    private async void InitializeSidebarLayout()
    {
        ApplySidebarLayout();
        try
        {
            var saved = await _layoutStore.LoadAsync();
            // An early user action takes precedence over a delayed settings load.
            if (!_layoutTouched) { _sidebarLayout = saved; ApplySidebarLayout(); }
        }
        catch (Exception ex) { LayoutError(ex); }
    }

    private void ApplySidebarLayout()
    {
        bool places = !_sidebarLayout.PlacesCollapsed;
        bool history = !_sidebarLayout.HistoryCollapsed;
        PlacesBody.Visibility = places ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        PlacesRow.Height = places ? new GridLength(history ? _sidebarLayout.PlacesRatio : 1, GridUnitType.Star) : new GridLength(0);
        HistoryRow.Height = history ? new GridLength(places ? 1 - _sidebarLayout.PlacesRatio : 1, GridUnitType.Star) : new GridLength(0);
        SidebarDivider.Visibility = places && history ? Visibility.Visible : Visibility.Collapsed;
        PlacesHeading.Content = places ? DirTrail.Services.UiText.Get("PlacesExpanded") : DirTrail.Services.UiText.Get("PlacesCollapsed");
        HistoryHeading.Content = history ? DirTrail.Services.UiText.Get("HistoryExpanded") : DirTrail.Services.UiText.Get("HistoryCollapsed");
        AutomationProperties.SetName(PlacesHeading, places ? DirTrail.Services.UiText.Get("CollapsePlaces") : DirTrail.Services.UiText.Get("ExpandPlaces"));
        AutomationProperties.SetName(HistoryHeading, history ? DirTrail.Services.UiText.Get("CollapseHistory") : DirTrail.Services.UiText.Get("ExpandHistory"));
        if (history && _historyDirty) RebuildHistory();
        if (history) UpdateHistorySelection();
    }

    private async void SaveSidebarLayout()
    {
        _layoutTouched = true;
        try { await _layoutStore.SaveAsync(_sidebarLayout); }
        catch (Exception ex) { LayoutError(ex); }
    }

    private void LayoutError(Exception ex)
    {
        SidebarStatus.Title = UiText.Get("SidebarSaveFailed");
        SidebarStatus.Message = UiText.ErrorMessage(ex.Message);
        SidebarStatus.IsOpen = true;
    }

    private void PlacesHeading_Click(object sender, RoutedEventArgs e)
    {
        _sidebarLayout = _sidebarLayout with { PlacesCollapsed = !_sidebarLayout.PlacesCollapsed };
        ApplySidebarLayout(); SaveSidebarLayout();
    }

    private void HistoryHeading_Click(object sender, RoutedEventArgs e)
    {
        _sidebarLayout = _sidebarLayout with { HistoryCollapsed = !_sidebarLayout.HistoryCollapsed };
        ApplySidebarLayout(); SaveSidebarLayout();
    }

    private void ExpandPlaces()
    {
        if (!_sidebarLayout.PlacesCollapsed) return;
        _sidebarLayout = _sidebarLayout with { PlacesCollapsed = false };
        ApplySidebarLayout(); SaveSidebarLayout();
    }

    private void SidebarDivider_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double available = PlacesRow.ActualHeight + HistoryRow.ActualHeight;
        if (available <= 0 || _sidebarLayout.PlacesCollapsed || _sidebarLayout.HistoryCollapsed) return;
        _layoutTouched = true;
        _sidebarLayout = (_sidebarLayout with { PlacesRatio = (PlacesRow.ActualHeight + e.VerticalChange) / available }).Normalize();
        ApplySidebarLayout();
    }

    private void SidebarDivider_DragCompleted(object sender, DragCompletedEventArgs e) => SaveSidebarLayout();
    private void SidebarDivider_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _sidebarLayout = _sidebarLayout with { PlacesRatio = 0.5 };
        ApplySidebarLayout(); SaveSidebarLayout(); e.Handled = true;
    }

    private void SidebarDivider_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home)) return;
        double ratio = e.Key == VirtualKey.Home ? 0.5 : _sidebarLayout.PlacesRatio + (e.Key == VirtualKey.Up ? -0.05 : 0.05);
        _sidebarLayout = (_sidebarLayout with { PlacesRatio = ratio }).Normalize();
        ApplySidebarLayout(); SaveSidebarLayout(); e.Handled = true;
    }

    private void CollapseHistory_Click(object sender, RoutedEventArgs e) => CollapseHistory();
}
