using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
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
        public Task<bool>? RecycleTask;
        public int RecycleGeneration;
        public bool RecycleRefreshPending;
        public bool Closed, ResumeTransferredNavigation, RestorePending;
        public NavigationHistory History = new();
        public int View;
        public FolderScrollPositions ScrollPositions = new();
        public bool Descending, FilesOnly, Hidden, System;
        public bool? DateGrouping;
        public string[] Selection = Array.Empty<string>();
        public Guid? ExternalRequestId;
        public Guid? ExternalCreatedRequestId;
        public string[]? PendingExternalSelection;
        public string Columns = new FolderViewSettings().ColumnWidths;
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
        // Verify the scoped style as the standard TabView template materializes.
        // Some template/resource resolution paths may still use the theme default.
        PaneTabs.Loading += (_, _) => DisableTabStripTransitions("loading");
        PaneTabs.Loaded += (_, _) => DisableTabStripTransitions("loaded");
        _activeTab = new TabViewItem { Header = UiText.Get("Folder"), IsClosable = false, Tag = new PaneTabState { History = _history } };
        PaneTabs.TabItems.Add(_activeTab);
        ConfigureTabMenu(_activeTab);
        SetTabSelection(_activeTab);
    }
    private void DisableTabStripTransitions(string stage)
    {
        if (VisualChild<Microsoft.UI.Xaml.Controls.Primitives.TabViewListView>(PaneTabs) is not { } tabStrip)
        {
            StartupTiming.Mark($"window.tab-transitions.{Name}.{stage}.not-found");
            return;
        }
        int before = tabStrip.ItemContainerTransitions?.Count ?? 0;
        if (before != 0)
            tabStrip.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        int after = tabStrip.ItemContainerTransitions?.Count ?? 0;
        StartupTiming.Mark($"window.tab-transitions.{Name}.{stage}.{before}-to-{after}");
    }
    private void SetTabSelection(TabViewItem tab)
    {
        TraceTab("set-selection", tab);
        _settingTabSelection = true;
        PaneTabs.SelectedItem = tab;
        _settingTabSelection = false;
    }
    private static string TabLocationTitle(string path) => path == RecyclePath ? UiText.Get("RecycleBin") :
        PortableLocation.IsPortable(path) ? PortableDeviceService.DisplayName(path) :
        Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    private void UpdateTabLocation(string path)
    {
        if (_switchingTabs || _activeTab?.Tag is not PaneTabState state) return;
        state.Path = path;
        _activeTab.Header = TabLocationTitle(path);
        ToolTipService.SetToolTip(_activeTab, path);
    }
    private void CaptureTabState()
    {
        if (_activeTab?.Tag is not PaneTabState state) return;
        if (state.Read.Current is null || _pendingStartupPath is not null) state.Path = SessionPath;
        if (state.Read.Current is null || ReferenceEquals(state.HistoryApplied, state.Read.Current))
            state.CommittedPath = _currentPath;
        if (_scrollContentReady) state.Items = IsRecycleBinOpen ? _recycleItems.ToArray() : _directoryItems.ToArray();

        state.History = _history; state.Filter = FilterBox.Text;
        state.View = _viewMode; state.Sort = _sortColumn; state.Descending = _sortDescending;
        state.FilesOnly = FilesOnly; state.Hidden = ShowHidden; state.System = ShowSystem;
        state.Selection = SelectedEntries().Select(item => item.FullPath).ToArray();
        CaptureFolderScroll(state);
        state.Columns = ColumnWidthSettings;
        state.VisibleColumns = VisibleColumnSettings;
        state.DateGrouping = GroupByCreated;
    }
    private Task<bool> SelectTabAsync(TabViewItem target)
    {
        TraceTab("switch-request", target);
        if (target == _activeTab) return Task.FromResult(true);
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null)
        { TraceTab("switch-rejected", target, "reason=operation-or-editor"); if (_activeTab is not null) SetTabSelection(_activeTab); return Task.FromResult(false); }
        if (target.Tag is not PaneTabState next || next.Path.Length == 0) return Task.FromResult(false);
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
            _recycleItems = next.Path == RecyclePath ? next.Items ?? Array.Empty<FileItem>() : Array.Empty<FileItem>();
            _currentPath = next.RestorePending ? "" : next.CommittedPath.Length > 0 ? next.CommittedPath : next.Path;
            _pendingStartupPath = next.RestorePending ? next.Path : null;
            CloseLocationWarning();
            SetLocationRetryEnabled(true);
            FilesOnly = next.FilesOnly; ShowHidden = next.Hidden; ShowSystem = next.System;
            GroupByCreated = next.Path != RecyclePath && (next.DateGrouping ?? DownloadDateGroups.IsDownloads(next.Path));
            RestoreColumnWidths(next.Columns); RestoreVisibleColumns(next.VisibleColumns);
            FilterBox.Text = next.Filter;
            _sortColumn = next.Sort; _sortDescending = next.Descending;
            UpdateSortHeaders();
            SetViewMode(next.View, persist: false);

            if (next.Path != RecyclePath && next.Items is not null) _directoryItems.AddRange(next.Items);
            _selectionAfterRefresh = next.Selection;
            ApplySort();
            UpdateAddressCrumbs();
            PaneTitle.Text = target.Header?.ToString() ?? next.Path;
            SetTabSelection(target);
            BackButton.IsEnabled = !IsRecycleBinOpen && _history.BackTarget is not null;
            ForwardButton.IsEnabled = !IsRecycleBinOpen && _history.ForwardTarget is not null;
            CurrentPathChanged?.Invoke(this, CurrentPath);
        }
        finally { _switchingTabs = false; TraceTab("switch-visible", target); }
        if (next.Items is not null) RestoreFolderScroll(next);
        // Reuse an outstanding/completed request instead of enumerating again.
        if (next.Path == RecyclePath)
        {
            LoadingIndicator.IsActive = false; LoadingIndicator.Visibility = Visibility.Collapsed;
            _ = RunRecycleAsync();
        }
        else if (next.RestorePending || next.Items is null || (next.Read.Current is { } pendingRead &&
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
            if (next.PendingExternalSelection is not null) ApplyOrReloadExternalSelection(next);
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

    private static string TabLocationKey(string path)
    {
        // Lexical normalization only; no filesystem or network lookup.
        if (path == RecyclePath || PortableLocation.IsPortable(path)) return path;
        try { if (Path.IsPathFullyQualified(path)) path = Path.GetFullPath(path); }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        catch (PathTooLongException) { }
        return Path.TrimEndingDirectorySeparator(path);
    }

    private static bool SameTabLocation(string first, string second) =>
        string.Equals(TabLocationKey(first), TabLocationKey(second), StringComparison.OrdinalIgnoreCase);

    internal Task<bool> OpenLocationTabAsync(string path, ExternalOpenRequest? external = null, CancellationToken cancellationToken = default) =>
        AddTabAsync(TabLocationKey(path), external: external, cancellationToken: cancellationToken, reuseExisting: true);

    private TabViewItem? FindLocationTab(string path) =>
        _activeTab?.Tag is PaneTabState active && SameTabLocation(active.Path, path) ? _activeTab :
            PaneTabs.TabItems.OfType<TabViewItem>().FirstOrDefault(tab =>
                tab.Tag is PaneTabState state && !state.Closed && SameTabLocation(state.Path, path));

    private async Task<bool> ReuseLocationTabAsync(TabViewItem tab, ExternalOpenRequest? external)
    {
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null ||
            tab.Tag is not PaneTabState owner || owner.Closed) return false;
        // An existing tab belongs to the user, not to the incoming takeover.
        owner.ExternalCreatedRequestId = null;
        if (external is not null)
        {
            owner.ExternalRequestId = external.Id;
            owner.PendingExternalSelection = null;
        }
        if (!await SelectTabAsync(tab)) return false;
        if (external is not null && owner.Path != RecyclePath)
        {
            owner.PendingExternalSelection = external.Selection;
            ApplyOrReloadExternalSelection(owner, verifyNetwork: true);
        }
        if (external is not null) AppLog.Write("activation", $"reuse-tab id={external.Id} pane={Name} path={owner.Path}");
        return true;
    }

    private async Task<bool> AddTabAsync(string path, bool reset = false, ExternalOpenRequest? external = null, CancellationToken cancellationToken = default, bool reuseExisting = false)
    {
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null || (reset ? !CanResetTabs : SessionPath.Length == 0)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (reuseExisting && FindLocationTab(path) is { } existing) return await ReuseLocationTabAsync(existing, external);
        var state = new PaneTabState { Path = path, View = _viewMode, Sort = IsRecycleBinOpen ? "Name" : _sortColumn, Descending = !IsRecycleBinOpen && _sortDescending,
            FilesOnly = FilesOnly, Hidden = ShowHidden, System = ShowSystem, Columns = new Services.FolderViewSettings().ColumnWidths, VisibleColumns = IsRecycleBinOpen ? new FolderViewSettings().VisibleColumns : VisibleColumnSettings, DateGrouping = GroupByCreated };
        if (path == RecyclePath)
        {
            state.Sort = "Deleted"; state.Descending = true; state.DateGrouping = false; state.FilesOnly = false;
            state.VisibleColumns = "Name,OriginalLocation,Type,Size,Deleted";
        }
        else if (!Services.PortableLocation.IsPortable(path) && !string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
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
            if (version != _navigationVersion || _copyInProgress || _switchingTabs || (reset && !CanResetTabs)) return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        // The settings read can yield to another open request. Check again before inserting.
        if (reuseExisting && FindLocationTab(path) is { } opened) return await ReuseLocationTabAsync(opened, external);
        state.ExternalRequestId = state.ExternalCreatedRequestId = external?.Id;
        if (external?.Selection.Length > 0) state.PendingExternalSelection = external.Selection;
        var tab = new TabViewItem { Header = TabLocationTitle(path), Tag = state };
        ToolTipService.SetToolTip(tab, path == RecyclePath ? UiText.Get("RecycleBin") : path);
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
        return PaneTabs.TabItems.Contains(tab);
    }
    // A failed takeover must not leave a pending network tab to open after Explorer was restored.
    // Only discard the tab created for this request, never a tab the user has navigated elsewhere.
    internal async Task DiscardExternalOpenTabAsync(ExternalOpenRequest request)
    {
        if (request.Id is null) return;
        var tab = PaneTabs.TabItems.OfType<TabViewItem>().FirstOrDefault(item =>
            item.Tag is PaneTabState state && state.ExternalRequestId == request.Id &&
            SameTabLocation(state.Path, request.Path));
        if (tab?.Tag is not PaneTabState owner) return;
        if (owner.ExternalCreatedRequestId != request.Id)
        {
            // A failed request must neither close a reused tab nor apply a late selection to it.
            owner.ExternalRequestId = null;
            owner.PendingExternalSelection = null;
            return;
        }
        if (_copyInProgress || _switchingTabs || _inlineEditor is not null || PaneTabs.TabItems.Count < 2) return;
        if (ReferenceEquals(tab, _activeTab))
        {
            int index = PaneTabs.TabItems.IndexOf(tab);
            if (!await SelectTabAsync((TabViewItem)PaneTabs.TabItems[index > 0 ? index - 1 : 1])) return;
        }
        owner.Closed = true;
        owner.Read.Dispose();
        PaneTabs.TabItems.Remove(tab);
        UpdateTabCloseButtons();
        TabsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool HasFailedExternalOpen(ExternalOpenRequest request) => request.Id is not null &&
        PaneTabs.TabItems.OfType<TabViewItem>().Any(tab => tab.Tag is PaneTabState owner &&
            owner.ExternalRequestId == request.Id && owner.Error is not null);
    internal Task CloseActiveTabAsync() => _activeTab is null ? Task.CompletedTask : CloseTabAsync(_activeTab);

    internal Task SelectNumberedTabAsync(int index)
    {
        if (index == 8) index = PaneTabs.TabItems.Count - 1;
        return index >= 0 && index < PaneTabs.TabItems.Count && PaneTabs.TabItems[index] is TabViewItem tab
            ? SelectTabAsync(tab) : Task.CompletedTask;
    }

    internal Task SelectRelativeTabAsync(int offset)
    {
        int count = PaneTabs.TabItems.Count;
        if (_activeTab is null || count < 2) return Task.CompletedTask;
        int index = (PaneTabs.TabItems.IndexOf(_activeTab) + offset + count) % count;
        return PaneTabs.TabItems[index] is TabViewItem tab ? SelectTabAsync(tab) : Task.CompletedTask;
    }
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
            closed.ExternalCreatedRequestId = null;
            closed.Closed = true; closed.RecycleGeneration++; closed.RecycleTask = null; closed.Read.Dispose(); closed.HistoryApplied = null;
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
            Header = TabLocationTitle(state.Path),
            Tag = state,
        };
        ConfigureTabMenu(restored);
        ToolTipService.SetToolTip(restored, state.Path == RecyclePath ? UiText.Get("RecycleBin") : state.Path);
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
    internal string[] FileDialogTabPaths() => PaneTabs.TabItems.OfType<TabViewItem>()
        .Select(tab => ReferenceEquals(tab, _activeTab) ? SessionPath : (tab.Tag as PaneTabState)?.Path ?? "")
        .Where(path => path.Length > 0 && path != RecyclePath).ToArray();

    internal string ExportTabs()
    {
        if (!_switchingTabs) CaptureTabState();
        return System.Text.Json.JsonSerializer.Serialize(new SavedTabs(PaneTabs.TabItems.Cast<TabViewItem>().Select(tab =>
        {
            var state = (PaneTabState)tab.Tag;
            return new SavedTab(state.Path.Length > 0 ? state.Path : SessionPath, state.View, state.Sort, state.Descending, state.Hidden, state.System, state.FilesOnly, new Services.FolderViewSettings().ColumnWidths);
        }).ToArray(), _activeTab is null ? 0 : PaneTabs.TabItems.IndexOf(_activeTab)));
    }
    internal async Task RestoreTabsAsync(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        TabViewItem? selectRecycle = null;
        var initial = _activeTab!;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<SavedTabs>(json);
            if (saved is null || saved.Tabs is null || saved.Tabs.Length == 0 || saved.Active < 0 || saved.Active >= saved.Tabs.Length) return;
            if (saved.Tabs.Any(t => t is null || string.IsNullOrWhiteSpace(t.Path) ||
                (t.Path != RecyclePath && !Path.IsPathFullyQualified(t.Path) && !PortableLocation.IsValid(t.Path)))) return;
            _settingTabSelection = true;
            PaneTabs.TabItems.Clear();
            for (int i = 0; i < saved.Tabs.Length; i++)
            {
                var item = saved.Tabs[i];
                if (i == saved.Active && item.Path != RecyclePath) { PaneTabs.TabItems.Add(initial); continue; }
                bool recycle = item.Path == RecyclePath;
                var tab = new TabViewItem { Header = TabLocationTitle(item.Path),
                    Tag = new PaneTabState { Path = item.Path, RestorePending = !recycle, View = item.View, Sort = item.Sort, Descending = item.Descending,
                        Hidden = item.Hidden, System = item.System, FilesOnly = item.FilesOnly, Columns = new FolderViewSettings().ColumnWidths,
                        VisibleColumns = recycle ? "Name,OriginalLocation,Type,Size,Deleted" : new FolderViewSettings().VisibleColumns,
                        DateGrouping = recycle ? false : null } };
                ConfigureTabMenu(tab); ToolTipService.SetToolTip(tab, recycle ? UiText.Get("RecycleBin") : item.Path); PaneTabs.TabItems.Add(tab);
                if (i == saved.Active) selectRecycle = tab;
            }
            if (selectRecycle is null) PaneTabs.SelectedItem = initial;
            else PaneTabs.SelectedItem = selectRecycle;
            UpdateTabCloseButtons();
        }
        catch (System.Text.Json.JsonException) { /* Keep the initial tab if old session data is invalid. */ }
        finally { _settingTabSelection = false; }
        if (selectRecycle is not null && await SelectTabAsync(selectRecycle) && initial.Tag is PaneTabState unused)
        { unused.Closed = true; unused.Read.Dispose(); }
    }
}
