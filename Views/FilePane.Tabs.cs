using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private sealed record TabDirectoryResult(FileItem[] Entries, int Skipped, FolderViewSettings? Settings);
    private sealed class PaneTabState
    {
        public string Path = "", Filter = "", Sort = "Name", CommittedPath = "";
        public readonly TabDirectoryRead<TabDirectoryResult> Read = new();
        public TabDirectoryRead<TabDirectoryResult>.Request? HistoryApplied;
        public NavigationKind ReadKind;
        public FileItem[]? Items;
        public string? Error;
        public bool Closed, ResumeTransferredNavigation;
        public NavigationHistory History = new();
        public int View;
        public FolderScrollPositions ScrollPositions = new();
        public bool Descending, FilesOnly, Hidden, System;
        public bool? DateGrouping;
        public string[] Selection = Array.Empty<string>();
        public string Columns = "4,2.6,1.2,1.2";
        public string VisibleColumns = "Name,Modified,Type,Size";
    }
    private TabViewItem? _activeTab;
    private bool _switchingTabs, _settingTabSelection, _resettingTabs;
    internal bool IsTabSwitching => _switchingTabs || _tabTransferInProgress || _resettingTabs;
    internal event EventHandler? TabsChanged;
    private readonly System.Collections.Generic.Stack<PaneTabState> _closedTabs = new();
    private string TabDiagnostic(TabViewItem? tab) => tab?.Tag is PaneTabState state
        ? $"index={PaneTabs.TabItems.IndexOf(tab)} path={state.Path}" : "none";
    private void TraceTab(string action, TabViewItem? target = null, string detail = "")
    {
        if (!Services.AppLog.DetailedLogging) return;
        Services.AppLog.Write("tab-detail", $"action={action} pane={Name} active=[{TabDiagnostic(_activeTab)}] selected=[{TabDiagnostic(PaneTabs.SelectedItem as TabViewItem)}] target=[{TabDiagnostic(target)}] current={_currentPath} pending={_pendingStartupPath} switching={_switchingTabs} busy={_copyInProgress} navigating={_navigationCancellation is not null} version={_navigationVersion} {detail}");
    }
    private void InitializeTabs()
    {
        InitializeTabDrag();
        _activeTab = new TabViewItem { Header = UiText.Get("Folder"), IsClosable = false, Tag = new PaneTabState { History = _history } };
        PaneTabs.TabItems.Add(_activeTab);
        ConfigureTabMenu(_activeTab);
        SetTabSelection(_activeTab);
    }
    private void SetTabSelection(TabViewItem tab)
    {
        TraceTab("set-selection", tab);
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
        if (state.Read.Current is null) state.Path = SessionPath;
        if (state.Read.Current is null || ReferenceEquals(state.HistoryApplied, state.Read.Current))
            state.CommittedPath = _currentPath;
        if (_scrollContentReady || IsRecycleBinOpen) state.Items = _directoryItems.ToArray();
        var previous = _folderBeforeRecycleBin;
        state.History = _history; state.Filter = previous?.Filter ?? FilterBox.Text;
        state.View = _viewMode; state.Sort = previous?.Sort ?? _sortColumn; state.Descending = previous?.Descending ?? _sortDescending;
        state.FilesOnly = FilesOnly; state.Hidden = ShowHidden; state.System = ShowSystem;
        state.Selection = previous?.Selection ?? SelectedEntries().Select(item => item.FullPath).ToArray();
        CaptureFolderScroll(state);
        state.Columns = previous?.Widths ?? ColumnWidthSettings;
        state.VisibleColumns = previous?.Columns ?? VisibleColumnSettings;
        state.DateGrouping = previous?.Group ?? GroupByCreated;
    }
    private Task<bool> SelectTabAsync(TabViewItem target)
    {
        TraceTab("switch-request", target);
        if (target == _activeTab) return Task.FromResult(true);
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null)
        { TraceTab("switch-rejected", target, "reason=operation-or-editor"); if (_activeTab is not null) SetTabSelection(_activeTab); return Task.FromResult(false); }
        if (target.Tag is not PaneTabState next || next.Path.Length == 0) return Task.FromResult(false);
        CloseRecycleBin();
        CaptureTabState();
        _switchingTabs = true;
        try
        {
            // Invalidate only UI continuations. Each tab's enumeration keeps running.
            ++_navigationVersion;
            InvalidateScrollContent();
            _navigationCancellation = null;
            StopDirectoryWatching(); CancelFolderSizes(); CancelInlineEdit();
            _pendingRefresh = null; _selectionAfterRefresh = null;
            foreach (var preview in _previews.Keys.ToArray()) preview.SetItem(null, false);
            _previews.Clear();
            _items.Clear(); _directoryItems.Clear(); UpdateDateGroups();
            _activeTab = target; _history = next.History;
            _currentPath = next.CommittedPath.Length > 0 ? next.CommittedPath : next.Path;
            _pendingStartupPath = null;
            ConnectionStatus.Visibility = Visibility.Collapsed;
            RestoreNetworkButton.Visibility = Visibility.Collapsed;
            FilesOnly = next.FilesOnly; ShowHidden = next.Hidden; ShowSystem = next.System;
            GroupByCreated = next.DateGrouping ?? DownloadDateGroups.IsDownloads(next.Path);
            RestoreColumnWidths(next.Columns); RestoreVisibleColumns(next.VisibleColumns);
            FilterBox.Text = next.Filter;
            _sortColumn = next.Sort; _sortDescending = next.Descending;
            SetViewMode(next.View, persist: false);
            if (next.Items is not null) _directoryItems.AddRange(next.Items);
            _selectionAfterRefresh = next.Selection;
            ApplySort();
            UpdateAddressCrumbs();
            PaneTitle.Text = target.Header?.ToString() ?? next.Path;
            SetTabSelection(target);
            BackButton.IsEnabled = _history.BackTarget is not null;
            ForwardButton.IsEnabled = _history.ForwardTarget is not null;
            CurrentPathChanged?.Invoke(this, _currentPath);
        }
        finally { _switchingTabs = false; TraceTab("switch-visible", target); }
        if (next.Items is not null) RestoreFolderScroll(next);
        // Reuse an outstanding/completed request instead of enumerating again.
        if (next.Items is null || (next.Read.Current is { } pendingRead &&
            (!pendingRead.Completion.IsCompletedSuccessfully || next.HistoryApplied != pendingRead)))
        {
            var kind = next.ResumeTransferredNavigation ? next.ReadKind : next.Read.Current is null ? NavigationKind.Refresh : next.ReadKind;
            next.ResumeTransferredNavigation = false;
            _ = LoadDirectoryAsync(next.Path, kind, resumeTab: true);
        }
        else
        {
            LoadingIndicator.IsActive = false; LoadingIndicator.Visibility = Visibility.Collapsed;
            WatchDirectory(_currentPath);
            // Show the cached list first; refresh after focus returns to pick up external changes.
            _watchDirty = true; _watchTimer.Start();
        }
        Activated?.Invoke(this, EventArgs.Empty);
        CommandStateChanged?.Invoke(this, EventArgs.Empty);
        TabsChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(true);
    }
    private void CancelTabReads()
    {
        foreach (var tab in PaneTabs.TabItems.OfType<TabViewItem>())
            if (tab.Tag is PaneTabState state) { state.Read.Dispose(); state.HistoryApplied = null; }
    }
    internal Task AddHomeTabAsync() =>
        AddTabAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal async Task AddTabAsync(string path, bool reset = false)
    {
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null || (reset ? !CanResetTabs : _currentPath.Length == 0)) return;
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
            catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("ViewLoadFailed"), UiText.ErrorMessage(ex.Message), ex); }
            if (version != _navigationVersion || _copyInProgress || _switchingTabs || (reset && !CanResetTabs)) return;
        }
        var tab = new TabViewItem { Header = Services.PortableLocation.IsPortable(path) ? Services.PortableDeviceService.DisplayName(path) : Path.GetFileName(path) is { Length: > 0 } name ? name : path, Tag = state };
        ToolTipService.SetToolTip(tab, path);
        ConfigureTabMenu(tab);
        var formerActive = _activeTab;
        var oldTabs = reset ? PaneTabs.TabItems.OfType<TabViewItem>().ToArray() : Array.Empty<TabViewItem>();
        _resettingTabs = reset;
        try
        {
            PaneTabs.TabItems.Add(tab);
            if (!await SelectTabAsync(tab)) PaneTabs.TabItems.Remove(tab);
            else if (reset)
            {
                // The replacement is selected before closing anything. Retire the
                // other tabs without navigating through them; reopen the formerly
                // active tab first if the user undoes the reset.
                foreach (var old in oldTabs.Where(old => old != formerActive)) RetireTab(old);
                if (formerActive is not null && oldTabs.Contains(formerActive)) RetireTab(formerActive);
            }
        }
        finally { _resettingTabs = false; }
        UpdateTabCloseButtons();
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }
    internal Task CloseActiveTabAsync() => _activeTab is null ? Task.CompletedTask : CloseTabAsync(_activeTab);
    private async Task CloseTabAsync(TabViewItem tab)
    {
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null || PaneTabs.TabItems.Count < 2) return;
        if (tab == _activeTab)
        {
            int index = PaneTabs.TabItems.IndexOf(tab);
            var replacement = (TabViewItem)PaneTabs.TabItems[index > 0 ? index - 1 : 1];
            if (!await SelectTabAsync(replacement)) return;
        }
        RetireTab(tab); UpdateTabCloseButtons();
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }
    private void RetireTab(TabViewItem tab)
    {
        if (tab.Tag is PaneTabState closed)
        {
            closed.Closed = true; closed.Read.Dispose(); closed.HistoryApplied = null;
            closed.Items = null; closed.CommittedPath = ""; _closedTabs.Push(closed);
        }
        PaneTabs.TabItems.Remove(tab);
    }
    private bool CanResetTabs => !_copyInProgress && !IsTabSwitching && !_backgroundSuspended && _inlineEditor is null && SessionPath.Length > 0;
    private Task ResetTabsAsync() => AddTabAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), reset: true);
    private void UpdateTabCloseButtons()
    {
        foreach (TabViewItem tab in PaneTabs.TabItems) tab.IsClosable = PaneTabs.TabItems.Count > 1;
    }
    private async void Tabs_Add(TabView sender, object args) => await AddHomeTabAsync();
    private async void Tabs_Close(TabView sender, TabViewTabCloseRequestedEventArgs args) => await CloseTabAsync(args.Tab);
    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        TraceTab("selection-changed", PaneTabs.SelectedItem as TabViewItem, $"programmatic={_settingTabSelection}");
        if (!_settingTabSelection && PaneTabs.SelectedItem is TabViewItem tab) await SelectTabAsync(tab);
    }

    private bool CanReopenClosedTab => _closedTabs.Count > 0 && !_copyInProgress && !_switchingTabs && _inlineEditor is null;

    internal async Task ReopenClosedTabAsync()
    {
        if (!CanReopenClosedTab) return;
        var state = _closedTabs.Peek();
        if (state.Path.Length == 0) return;
        state.Closed = false;
        var restored = new TabViewItem
        {
            Header = Services.PortableLocation.IsPortable(state.Path) ? Services.PortableDeviceService.DisplayName(state.Path)
                : Path.GetFileName(state.Path) is { Length: > 0 } name ? name : state.Path,
            Tag = state,
        };
        ConfigureTabMenu(restored);
        ToolTipService.SetToolTip(restored, state.Path);
        PaneTabs.TabItems.Add(restored);
        if (await SelectTabAsync(restored)) _closedTabs.Pop();
        else
        {
            state.Closed = true;
            PaneTabs.TabItems.Remove(restored);
        }
        UpdateTabCloseButtons();
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ConfigureTabMenu(TabViewItem tab)
    {
        tab.GotFocus += (_, args) => TraceTab("tab-focus", tab, $"source={args.OriginalSource?.GetType().Name} focusState={tab.FocusState}");
        var menu = new MenuFlyout();
        var duplicate = new MenuFlyoutItem { Text = UiText.Get("DuplicateTab") };
        duplicate.Click += async (_, _) => { if (tab.Tag is PaneTabState state) await AddTabAsync(state.Path); };
        var reopen = new MenuFlyoutItem { Text = UiText.Get("ReopenTab"), KeyboardAcceleratorTextOverride = "Ctrl+Shift+T" };
        reopen.Click += async (_, _) => await ReopenClosedTabAsync();
        var reset = new MenuFlyoutItem { Text = UiText.Get("ResetTabs") };
        reset.Click += async (_, _) => await ResetTabsAsync();
        menu.Opening += (_, _) =>
        {
            reopen.IsEnabled = CanReopenClosedTab;
            reset.IsEnabled = CanResetTabs;
            AutomationProperties.SetAutomationId(reset, $"{AutomationProperties.GetAutomationId(this)}.ResetTabs");
        };
        menu.Items.Add(duplicate); menu.Items.Add(reopen); menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(reset); tab.ContextFlyout = menu;
    }

    private sealed record SavedTab(string Path, int View, string Sort, bool Descending, bool Hidden, bool System, bool FilesOnly, string Columns);
    private sealed record SavedTabs(SavedTab[] Tabs, int Active);
    internal string ExportTabs()
    {
        if (!_switchingTabs) CaptureTabState();
        return System.Text.Json.JsonSerializer.Serialize(new SavedTabs(PaneTabs.TabItems.Cast<TabViewItem>().Select(tab =>
        {
            var state = (PaneTabState)tab.Tag;
            return new SavedTab(state.Path.Length > 0 ? state.Path : SessionPath, state.View, state.Sort, state.Descending, state.Hidden, state.System, state.FilesOnly, new Services.FolderViewSettings().ColumnWidths);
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
