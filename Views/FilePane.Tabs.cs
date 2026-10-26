using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private sealed class PaneTabState
    {
        public string Path = "", Filter = "", Sort = "Name";
        public NavigationHistory History = new();
        public int View;
        public double ScrollOffset;
        public bool Descending, FilesOnly, Hidden, System;
        public bool? DateGrouping;
        public string[] Selection = Array.Empty<string>();
        public string Columns = "4,2.6,1.2,1.2";
        public string VisibleColumns = "Name,Modified,Type,Size";
    }
    private TabViewItem? _activeTab;
    private bool _switchingTabs, _settingTabSelection;
    internal bool IsTabSwitching => _switchingTabs;
    internal event EventHandler? TabsChanged;
    private readonly System.Collections.Generic.Stack<PaneTabState> _closedTabs = new();
    private void InitializeTabs()
    {
        _activeTab = new TabViewItem { Header = "フォルダー", IsClosable = false, Tag = new PaneTabState { History = _history } };
        PaneTabs.TabItems.Add(_activeTab);
        ConfigureTabMenu(_activeTab);
        SetTabSelection(_activeTab);
    }
    private void SetTabSelection(TabViewItem tab)
    {
        _settingTabSelection = true;
        PaneTabs.SelectedItem = tab;
        _settingTabSelection = false;
    }
    private void UpdateTabLocation(string path)
    {
        if (_switchingTabs || _activeTab?.Tag is not PaneTabState state) return;
        state.Path = path;
        _activeTab.Header = Services.PortableLocation.IsPortable(path) ? Services.PortableDeviceService.DisplayName(path) : Path.GetFileName(path) is { Length: > 0 } name ? name : path;
        ToolTipService.SetToolTip(_activeTab, path);
    }
    private void CaptureTabState()
    {
        if (_activeTab?.Tag is not PaneTabState state) return;
        state.Path = SessionPath; state.History = _history; state.Filter = FilterBox.Text;
        state.View = _viewMode; state.Sort = _sortColumn; state.Descending = _sortDescending;
        state.FilesOnly = FilesOnly; state.Hidden = ShowHidden; state.System = ShowSystem;
        state.Selection = SelectedEntries().Select(item => item.FullPath).ToArray();
        state.ScrollOffset = VisualChild<ScrollViewer>(FileList)?.VerticalOffset ?? 0;
        state.Columns = ColumnWidthSettings;
        state.VisibleColumns = VisibleColumnSettings;
        state.DateGrouping = GroupByCreated;
    }
    private async Task<bool> SelectTabAsync(TabViewItem target)
    {
        if (target == _activeTab) return true;
        if (_copyInProgress || _switchingTabs || (_navigationCancellation is not null && _pendingStartupPath is null))
        { if (_activeTab is not null) SetTabSelection(_activeTab); return false; }
        if (target.Tag is not PaneTabState next || next.Path.Length == 0) return false;
        CaptureTabState();
        _switchingTabs = true; _copyInProgress = true; PaneTabs.IsEnabled = false;
        try
        {
            bool loaded = await LoadDirectoryAsync(next.Path, NavigationKind.Refresh);
            if (!loaded || !string.Equals(_currentPath, next.Path, StringComparison.OrdinalIgnoreCase))
            { if (_activeTab is not null) SetTabSelection(_activeTab); return false; }
            _activeTab = target; _history = next.History;
            _pendingStartupPath = null;
            RestoreNetworkButton.Visibility = Visibility.Collapsed;
            FilesOnly = next.FilesOnly; ShowHidden = next.Hidden; ShowSystem = next.System;
            GroupByCreated = next.DateGrouping ?? Services.DownloadDateGroups.IsDownloads(next.Path);
            RestoreColumnWidths(next.Columns);
            RestoreVisibleColumns(next.VisibleColumns);
            FilterBox.Text = next.Filter;
            SetViewMode(next.View, persist: false);
            _selectionAfterRefresh = next.Selection;
            SetSort(next.Sort, next.Descending, persist: false);
            FileList.UpdateLayout();
            VisualChild<ScrollViewer>(FileList)?.ChangeView(null, next.ScrollOffset, null, true);
            SetTabSelection(target);
            BackButton.IsEnabled = _history.BackTarget is not null;
            ForwardButton.IsEnabled = _history.ForwardTarget is not null;
            Activated?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally { _switchingTabs = false; _copyInProgress = false; PaneTabs.IsEnabled = true; TabsChanged?.Invoke(this, EventArgs.Empty); }
    }
    internal async Task AddTabAsync(string? path = null)
    {
        if (_copyInProgress || _switchingTabs || _navigationCancellation is not null || _currentPath.Length == 0) return;
        path ??= _currentPath;
        var state = new PaneTabState { Path = path, View = _viewMode, Sort = _sortColumn, Descending = _sortDescending,
            FilesOnly = FilesOnly, Hidden = ShowHidden, System = ShowSystem, Columns = new Services.FolderViewSettings().ColumnWidths, VisibleColumns = VisibleColumnSettings, DateGrouping = GroupByCreated };
        if (!Services.PortableLocation.IsPortable(path) && !string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
        {
            int version = _navigationVersion;
            try
            {
                var saved = await Services.FolderViewSettingsStore.Shared.LoadAsync(path);
                state.View = saved.ViewMode; state.Sort = saved.SortColumn; state.Descending = saved.SortDescending;
                state.Hidden = saved.ShowHidden; state.System = saved.ShowSystem;
                // Ignore widths persisted by older versions.
                state.VisibleColumns = saved.VisibleColumns;
                state.DateGrouping = saved.GroupByCreated ?? Services.DownloadDateGroups.IsDownloads(path);
            }
            catch (Exception ex) { SetCopyStatus("表示設定を読み込めませんでした", ex.Message, InfoBarSeverity.Warning); }
            if (version != _navigationVersion || _copyInProgress || _switchingTabs) return;
        }
        var tab = new TabViewItem { Header = Services.PortableLocation.IsPortable(path) ? Services.PortableDeviceService.DisplayName(path) : Path.GetFileName(path) is { Length: > 0 } name ? name : path, Tag = state };
        ToolTipService.SetToolTip(tab, path);
        ConfigureTabMenu(tab);
        PaneTabs.TabItems.Add(tab);
        if (!await SelectTabAsync(tab)) PaneTabs.TabItems.Remove(tab);
        UpdateTabCloseButtons();
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }
    internal Task CloseActiveTabAsync() => _activeTab is null ? Task.CompletedTask : CloseTabAsync(_activeTab);
    private async Task CloseTabAsync(TabViewItem tab)
    {
        if (_copyInProgress || _switchingTabs || _navigationCancellation is not null || PaneTabs.TabItems.Count < 2) return;
        if (tab == _activeTab)
        {
            int index = PaneTabs.TabItems.IndexOf(tab);
            var replacement = (TabViewItem)PaneTabs.TabItems[index > 0 ? index - 1 : 1];
            if (!await SelectTabAsync(replacement)) return;
        }
        if (tab.Tag is PaneTabState closed) _closedTabs.Push(closed);
        PaneTabs.TabItems.Remove(tab); UpdateTabCloseButtons();
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }
    private void UpdateTabCloseButtons()
    {
        foreach (TabViewItem tab in PaneTabs.TabItems) tab.IsClosable = PaneTabs.TabItems.Count > 1;
    }
    private async void Tabs_Add(TabView sender, object args) => await AddTabAsync();
    private async void Tabs_Close(TabView sender, TabViewTabCloseRequestedEventArgs args) => await CloseTabAsync(args.Tab);
    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_settingTabSelection && PaneTabs.SelectedItem is TabViewItem tab) await SelectTabAsync(tab);
    }

    private void ConfigureTabMenu(TabViewItem tab)
    {
        var menu = new MenuFlyout();
        var duplicate = new MenuFlyoutItem { Text = "タブを複製" };
        duplicate.Click += async (_, _) => { if (tab.Tag is PaneTabState state) await AddTabAsync(state.Path); };
        var reopen = new MenuFlyoutItem { Text = "閉じたタブを開き直す" };
        reopen.Click += async (_, _) =>
        {
            if (_closedTabs.Count == 0 || _copyInProgress || _switchingTabs || _navigationCancellation is not null) return;
            var state = _closedTabs.Peek();
            var restored = new TabViewItem { Header = Services.PortableLocation.IsPortable(state.Path) ? Services.PortableDeviceService.DisplayName(state.Path) : Path.GetFileName(state.Path), Tag = state };
            ConfigureTabMenu(restored); ToolTipService.SetToolTip(restored, state.Path);
            PaneTabs.TabItems.Add(restored);
            if (await SelectTabAsync(restored)) _closedTabs.Pop(); else PaneTabs.TabItems.Remove(restored);
            UpdateTabCloseButtons(); TabsChanged?.Invoke(this, EventArgs.Empty);
        };
        menu.Opening += (_, _) => reopen.IsEnabled = _closedTabs.Count > 0;
        menu.Items.Add(duplicate); menu.Items.Add(reopen); tab.ContextFlyout = menu;
    }

    private sealed record SavedTab(string Path, int View, string Sort, bool Descending, bool Hidden, bool System, bool FilesOnly, string Columns);
    private sealed record SavedTabs(SavedTab[] Tabs, int Active);
    internal string ExportTabs()
    {
        if (!_switchingTabs) CaptureTabState();
        return System.Text.Json.JsonSerializer.Serialize(new SavedTabs(PaneTabs.TabItems.Cast<TabViewItem>().Select(tab =>
        {
            var state = (PaneTabState)tab.Tag;
            return new SavedTab(tab == _activeTab ? SessionPath : state.Path, state.View, state.Sort, state.Descending, state.Hidden, state.System, state.FilesOnly, new Services.FolderViewSettings().ColumnWidths);
        }).ToArray(), _activeTab is null ? 0 : PaneTabs.TabItems.IndexOf(_activeTab)));
    }
    internal void RestoreTabs(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<SavedTabs>(json);
            if (saved is null || saved.Tabs is null || saved.Tabs.Length == 0 || saved.Active < 0 || saved.Active >= saved.Tabs.Length) return;
            if (saved.Tabs.Any(t => t is null || string.IsNullOrWhiteSpace(t.Path) || (!Path.IsPathFullyQualified(t.Path) && !Services.PortableLocation.IsValid(t.Path)))) return;
            _settingTabSelection = true;
            var active = _activeTab!;
            PaneTabs.TabItems.Clear();
            for (int i = 0; i < saved.Tabs.Length; i++)
            {
                var item = saved.Tabs[i];
                if (i == saved.Active) { PaneTabs.TabItems.Add(active); continue; }
                var tab = new TabViewItem { Header = Services.PortableLocation.IsPortable(item.Path) ? Services.PortableDeviceService.DisplayName(item.Path) : Path.GetFileName(item.Path) is { Length: > 0 } name ? name : item.Path,
                    Tag = new PaneTabState { Path = item.Path, View = item.View, Sort = item.Sort, Descending = item.Descending,
                        Hidden = item.Hidden, System = item.System, FilesOnly = item.FilesOnly, Columns = new Services.FolderViewSettings().ColumnWidths } };
                ConfigureTabMenu(tab); ToolTipService.SetToolTip(tab, item.Path); PaneTabs.TabItems.Add(tab);
            }
            PaneTabs.SelectedItem = active; UpdateTabCloseButtons();
        }
        catch (System.Text.Json.JsonException) { /* Keep the initial tab if old session data is invalid. */ }
        finally { _settingTabSelection = false; }
    }
}
