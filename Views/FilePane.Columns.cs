using DirTrail.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private static (string Key, string Title)[]? _detailColumns;
    internal static (string Key, string Title)[] DetailColumns => _detailColumns ??= new (string Key, string Title)[]
    {
        ("Name", DirTrail.Services.UiText.Get("Name")), ("Modified", DirTrail.Services.UiText.Get("Modified")), ("Type", DirTrail.Services.UiText.Get("Type")), ("Size", DirTrail.Services.UiText.Get("Size")),
        ("Created", UiText.Get("Created")), ("Extension", UiText.Get("Extension")), ("Attributes", UiText.Get("Attributes")),
        ("OriginalLocation", UiText.Get("RecycleOriginalLocation")), ("Deleted", UiText.Get("RecycleDeletedDate"))
    };
    internal IEnumerable<(string Key, string Title)> AvailableDetailColumns =>
        DetailColumns.Where(column => IsRecycleBinOpen || column.Key is not ("OriginalLocation" or "Deleted"));
    // A weight of 1 corresponds to 100 DIP at the preferred table width.
    // The existing star ratios and adjacent-column resizing still apply below it.
    private static readonly double[] DefaultColumnWidths = { 4, 1.8, 1.2, 1, 1.8, 1.2, 1.2, 3.2, 1.8 };
    private double[] _columnWidths = (double[])DefaultColumnWidths.Clone();
    private bool[] _visibleColumns = { true, true, true, true, false, false, false, false, false };
    private string ColumnWidthSettings => string.Join(",", _columnWidths.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));
    private string VisibleColumnSettings => string.Join(",", DetailColumns.Where((_, i) => _visibleColumns[i]).Select(c => c.Key));

    private void RestoreVisibleColumns(string? value)
    {
        var keys = (value ?? "Name,Modified,Type,Size").Split(',').ToHashSet(StringComparer.Ordinal);
        _visibleColumns = DetailColumns.Select(c => c.Key == "Name" ||
            (IsRecycleBinOpen || c.Key is not ("OriginalLocation" or "Deleted")) && keys.Contains(c.Key)).ToArray();
        UpdateColumnWidths();
    }
    private void RestoreColumnWidths(string? value)
    {
        var parts = (value ?? "").Split(',');
        _columnWidths = (double[])DefaultColumnWidths.Clone();
        // Older settings contain four columns; retain those widths.
        for (int i = 0; i < Math.Min(parts.Length, _columnWidths.Length); i++)
            if (double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double width)
                && double.IsFinite(width) && width > 0 && width < 10000) _columnWidths[i] = width;
        UpdateColumnWidths();
    }
    private int NextVisibleColumn(int index)
    {
        for (int i = index + 1; i < _visibleColumns.Length; i++) if (_visibleColumns[i]) return i;
        return -1;
    }
    private void ApplyColumnWidths(Grid grid)
    {
        if (grid.ColumnDefinitions.Count != DetailColumns.Length) return;
        for (int i = 0; i < DetailColumns.Length; i++)
            grid.ColumnDefinitions[i].Width = _visibleColumns[i]
                ? new GridLength(_columnWidths[i], GridUnitType.Star) : new GridLength(0);
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            int index = Grid.GetColumn(child);
            child.Visibility = _visibleColumns[index] && (child is not Thumb || NextVisibleColumn(index) >= 0)
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    private void UpdateColumnWidths()
    {
        UpdateColumnGutter();
        ApplyColumnWidths(ColumnHeaders);
        foreach (var preview in _previews.Keys)
        {
            DependencyObject? current = preview;
            while (current is not null)
            {
                if (current is Grid { Name: "DetailsRow" } grid) { ApplyColumnWidths(grid); break; }
                current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
            }
        }
    }
    private void UpdateColumnGutter()
    {
        // Keep the unused width outside ListViewItem containers, just like the
        // original right-hand padding, so it remains a real background drop target.
        double desiredWidth = DefaultColumnWidths.Where((_, i) => _visibleColumns[i]).Sum() * 100;
        double right = PaneWidthPolicy.ListRightPadding(FileList.ActualWidth, desiredWidth, _viewMode == 0);
        if (FileList.Padding.Right != right)
            FileList.Padding = new Thickness(PaneWidthPolicy.ListLeftPadding, 0, right, 48);
        if (ColumnHeaders.Margin.Right != right)
            ColumnHeaders.Margin = new Thickness(PaneWidthPolicy.ListLeftPadding, 0, right, 4);
    }
    private void DetailsRow_Loaded(object sender, RoutedEventArgs e)
    { if (sender is Grid grid) ApplyColumnWidths(grid); }
    private void ColumnResize_Delta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { Tag: string tag } || !int.TryParse(tag, out int index)) return;
        int next = NextVisibleColumn(index);
        if (next < 0) return;
        double left = ColumnHeaders.ColumnDefinitions[index].ActualWidth;
        double right = ColumnHeaders.ColumnDefinitions[next].ActualWidth;
        if (left <= 0 || right <= 0) return;
        // Allow narrow columns to grow again, even when a small pane made them <48px.
        double minimum = Math.Min(48, (left + right) / 3);
        double delta = Math.Clamp(e.HorizontalChange, -Math.Max(0, left - minimum), Math.Max(0, right - minimum));
        double total = _columnWidths[index] + _columnWidths[next];
        _columnWidths[index] = total * (left + delta) / (left + right);
        _columnWidths[next] = total - _columnWidths[index];
        UpdateColumnWidths();
    }
    private void ColumnResize_Loaded(object sender, RoutedEventArgs e)
        => ResizeCursor.Set((UIElement)sender, Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    private void ColumnResize_Completed(object sender, DragCompletedEventArgs e) { /* Widths belong to this open tab only. */ }
    private void ColumnResize_Reset(object sender, DoubleTappedRoutedEventArgs e)
    { RestoreColumnWidths(null); e.Handled = true; }

    internal MenuFlyoutSubItem CreateColumnMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = UiText.Get("DetailColumns") };
        AddColumnOptions(menu.Items);
        return menu;
    }
    private void AddColumnOptions(System.Collections.Generic.IList<MenuFlyoutItemBase> items)
    {
        for (int i = 0; i < DetailColumns.Length; i++)
        {
            int index = i;
            if (!IsRecycleBinOpen && DetailColumns[i].Key is "OriginalLocation" or "Deleted") continue;
            var option = new ToggleMenuFlyoutItem { Text = DetailColumns[i].Title, IsChecked = _visibleColumns[i], IsEnabled = i != 0 };
            option.Click += (_, _) =>
            {
                _visibleColumns[index] = option.IsChecked;
                UpdateColumnWidths();
                SaveFolderViewSettings();
            };
            items.Add(option);
        }
    }
    private void ColumnHeaders_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        AddColumnOptions(menu.Items);
        menu.ShowAt(ColumnHeaders, e.GetPosition(ColumnHeaders));
        e.Handled = true;
    }
    private void UpdateSortHeaders()
    {
        foreach (var button in ColumnHeaders.Children.OfType<Button>())
            if (button.Tag is string key)
                button.Content = DetailColumns.First(c => c.Key == key).Title + (key == _sortColumn ? (_sortDescending ? " ▼" : " ▲") : "");
    }
}
