using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FolderTree
{
    private readonly VisitHistory _visitHistory = new(Path.Combine(SettingsDirectory, "visit-history.json"));
    private Task<bool> _historyReady = Task.FromResult(false);
    private bool _rebuildingHistory;
    private bool _historyDirty = true;
    private bool _historyCleanupOpen;

    private MenuFlyout CreateHistoryMenu()
    {
        var menu = new MenuFlyout();
        var cleanup = new MenuFlyoutItem { Text = UiText.Get("HistoryCleanupMenu"), IsEnabled = !_historyCleanupOpen };
        AutomationProperties.SetAutomationId(cleanup, "Sidebar.History.Cleanup");
        cleanup.Click += async (_, _) =>
        {
            await Task.Yield(); // Let the menu finish processing the click before opening a dialog.
            await ShowHistoryCleanupAsync();
        };
        menu.Items.Add(cleanup);
        return menu;
    }

    private void HistoryMenu_Click(object sender, RoutedEventArgs e) => CreateHistoryMenu().ShowAt(HistoryMenuButton);

    private void HistoryHeading_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        CreateHistoryMenu().ShowAt(HistoryHeading, e.GetPosition(HistoryHeading));
        e.Handled = true;
    }

    private async Task ShowHistoryCleanupAsync()
    {
        if (_historyCleanupOpen || XamlRoot is null) return;
        _historyCleanupOpen = true;
        using var cancellation = new CancellationTokenSource();
        Task scan = Task.CompletedTask;
        try
        {
            if (!await _historyReady) throw new InvalidOperationException(UiText.Get("HistoryLoadFailed"));
            if (XamlRoot is null) return;
            var status = new TextBlock { Text = UiText.Get("Loading"), TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(status, "Sidebar.History.CleanupDialog.Status");
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(message, "Sidebar.History.CleanupDialog.Message");
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(status); body.Children.Add(message);
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = UiText.Get("SettingsHistoryCleanup"),
                Content = body, PrimaryButtonText = UiText.Get("HistoryCleanupAction"), IsPrimaryButtonEnabled = false,
                CloseButtonText = UiText.Get("CancelDialog"), DefaultButton = ContentDialogButton.Close };
            AutomationProperties.SetAutomationId(dialog, "Sidebar.History.CleanupDialog");
            Style ButtonStyle(string suffix)
            {
                var style = new Style { TargetType = typeof(Button) };
                style.Setters.Add(new Setter(AutomationProperties.AutomationIdProperty, $"Sidebar.History.CleanupDialog.{suffix}"));
                return style;
            }
            dialog.PrimaryButtonStyle = ButtonStyle("Confirm");
            dialog.CloseButtonStyle = ButtonStyle("Cancel");
            string[] missing = Array.Empty<string>();
            bool removing = false;
            async Task ScanAsync()
            {
                try
                {
                    var result = await HistoryCleanup.ScanAsync(HistoryPaths, cancellation.Token, progress =>
                    {
                        if (!cancellation.IsCancellationRequested)
                            status.Text = UiText.Format("SettingsHistoryScanResult", progress.Checked, progress.Total, progress.Missing, progress.Unknown);
                    });
                    if (cancellation.IsCancellationRequested) return;
                    missing = result.MissingPaths;
                    AppLog.Write("history-cleanup", $"stage=scan-complete checked={result.Progress.Checked} total={result.Progress.Total} missing={result.Progress.Missing} unknown={result.Progress.Unknown}");
                    message.Text = UiText.Get(missing.Length == 0 ? "HistoryCleanupNoCandidates" : "HistoryCleanupConfirm");
                    dialog.IsPrimaryButtonEnabled = missing.Length > 0;
                    if (missing.Length == 0) dialog.CloseButtonText = UiText.Get("Close");
                }
                catch (Exception ex)
                {
                    AppLog.Write("history-cleanup", "stage=scan-failed", ex);
                    if (!cancellation.IsCancellationRequested) message.Text = UiText.ErrorMessage(ex.Message);
                }
            }
            dialog.Opened += (_, _) =>
            {
                AppLog.Write("history-cleanup", "stage=dialog-opened");
                scan = ScanAsync();
            };
            dialog.Closing += (_, args) => { if (removing) args.Cancel = true; else cancellation.Cancel(); };
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                removing = true; dialog.IsPrimaryButtonEnabled = false;
                try { await RemoveHistoryAsync(missing, shared: false); AppLog.Write("history-cleanup", $"stage=removed count={missing.Length}"); }
                catch (Exception ex) { AppLog.Write("history-cleanup", "stage=remove-failed", ex); args.Cancel = true; message.Text = UiText.ErrorMessage(ex.Message); dialog.IsPrimaryButtonEnabled = true; }
                finally { removing = false; deferral.Complete(); }
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex) { HistoryError(ex); }
        finally
        {
            cancellation.Cancel();
            await scan;
            _historyCleanupOpen = false;
        }
    }
    internal async Task<int> GetHistoryTrimCountAsync(int limit)
    {
        if (!await _historyReady) throw new InvalidOperationException(UiText.Get("HistoryLoadFailed"));
        return Math.Max(0, _visitHistory.Visits.Count - limit);
    }

    internal async Task<bool> TryConfigureHistoryAsync(int limit, int allowedRemovals)
    {
        if (!await _historyReady) throw new InvalidOperationException(UiText.Get("HistoryLoadFailed"));
        if (!await _visitHistory.TrySetRetentionLimitAsync(limit, allowedRemovals)) return false;
        _historyDirty = true; RebuildHistory();
        return true;
    }
    internal string[] HistoryPaths => CombinedHistory.Select(v => v.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    internal Func<string[], Task>? RemoveSharedHistory { get; set; }
    internal async Task RemoveHistoryAsync(string[] paths, bool shared)
    {
        if (shared && RemoveSharedHistory is not null) await RemoveSharedHistory(paths);
        await _visitHistory.RemoveManyAsync(paths);
        _historyDirty = true;
        RebuildHistory();
    }
    internal async Task ConfigureHistoryAsync(int limit)
    {
        _visitHistory.RetentionLimit = Math.Clamp(limit, 100, 10000);
        if (!await _historyReady) return;
        await _visitHistory.TrimAsync();
        _historyDirty = true; RebuildHistory();
    }
    internal async Task ClearVisitHistoryAsync()
    {
        if (!await _historyReady) throw new InvalidOperationException(UiText.Get("HistoryLoadFailed"));
        await _visitHistory.ClearAsync();
        _historyDirty = true; RebuildHistory();
    }
    private string[] _externalHistory = Array.Empty<string>();
    private IEnumerable<FolderVisit> CombinedHistory => _visitHistory.Visits.Concat(_externalHistory
        .Where(path => !_visitHistory.Visits.Any(v => string.Equals(v.Path, path, StringComparison.OrdinalIgnoreCase)))
        .Select(path => new FolderVisit(path, DateTimeOffset.MinValue, 0))).Where(v => !_visitHistory.IsHidden(v.Path));
    internal void SetExternalHistory(string[] paths)
    {
        _externalHistory = paths.Select(VisitHistory.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _historyDirty = true;
        RebuildHistory();
    }
    internal void FocusHistorySearch()
    {
        _sidebarLayout = _sidebarLayout with { HistoryCollapsed = false };
        ApplySidebarLayout(); SaveSidebarLayout();
        HistorySearch.Focus(FocusState.Programmatic); HistorySearch.SelectAll();
    }
    private readonly DispatcherTimer _historySearchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    internal async Task<string[]> GetLocationCandidatesAsync()
    {
        await _historyReady;
        return _favorites.Concat(_visitHistory.Visits.Select(v => v.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void InitializeHistory()
    {
        _historyReady = LoadHistoryAsync();
        _historySearchTimer.Tick += (_, _) => { _historySearchTimer.Stop(); RebuildHistory(); };
        Unloaded += (_, _) => _historySearchTimer.Stop();
    }

    private async Task<bool> LoadHistoryAsync()
    {
        try { await _visitHistory.LoadAsync(); _historyDirty = true; RebuildHistory(); return true; }
        catch (Exception ex) { HistoryError(ex); return false; }
    }

    public async Task<bool> RecordVisitAsync(string path)
    {
        if (!await _historyReady) return false;
        try
        {
            await _visitHistory.RecordAsync(path);
            _historyDirty = true;
            if (!_sidebarLayout.HistoryCollapsed) RebuildHistory();
            return true;
        }
        catch (Exception ex) { HistoryError(ex); return false; }
    }

    private void HistoryError(Exception ex)
    {
        AppLog.Checkpoint("history error", ex);
        OperationCenter.ReportFailure(UiText.Get("HistorySaveFailed"), UiText.ErrorMessage(ex.Message), ex);
    }

    private void HistorySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        AppLog.Checkpoint($"history filter-change length={HistorySearch.Text.Length} initialized={_initialized}");
        if (!_initialized) return;
        _historyDirty = true;
        _historySearchTimer.Stop();
        _historySearchTimer.Start();
    }

    private int _historySelectionVersion;
    private int _lastHistoryQueryLength;

    // Reconcile by normalized path: TreeViewNode identity survives history updates,
    // including changes to the compressed hierarchy.
    private void RebuildHistory()
    {
        if (!_initialized) return;
        AppLog.Checkpoint($"history rebuild-begin reentrant={_rebuildingHistory} version={_historySelectionVersion} queryLength={HistorySearch.Text.Length}");
        _rebuildingHistory = true;
        ++_historySelectionVersion;
        try
        {
            AppLog.TreeStep = "history build-model";
            string query = HistorySearch.Text.Trim();
            var visits = CombinedHistory.ToArray();
            var branches = VisitHistory.Build(visits, query);

            var existing = new Dictionary<string, TreeViewNode>(StringComparer.OrdinalIgnoreCase);
            void Index(TreeViewNode node)
            {
                if (node.Content is HistoryBranch branch)
                    existing.TryAdd(branch.Path, node);
                foreach (var child in node.Children) Index(child);
            }
            AppLog.TreeStep = "history index-old-nodes";
            foreach (var root in HistoryTree.RootNodes) Index(root);

            int reused = 0, added = 0, removed = 0;
            var wanted = new HashSet<TreeViewNode>();

            TreeViewNode Resolve(HistoryBranch branch)
            {
                if (existing.TryGetValue(branch.Path, out var node) && wanted.Add(node))
                {
                    reused++;
                    // Avoid disrupting the container or bindings when display data is unchanged.
                    if (node.Content is not HistoryBranch old ||
                        old.Name != branch.Name || old.Visit != branch.Visit ||
                        !old.Segments.SequenceEqual(branch.Segments))
                    {
                        AppLog.TreeStep = $"history content path={branch.Path}";
                        node.Content = branch;
                    }
                    return node;
                }
                node = new TreeViewNode { Content = branch };
                wanted.Add(node);
                added++;
                node.IsExpanded = query.Length > 0 || _visitHistory.IsExpanded(branch.Path);
                return node;
            }

            // Build the target tree by reusing nodes and changing only affected collections.
            // A node whose parent changes is detached and reattached, not recreated.
            void Reconcile(IList<TreeViewNode> children, IReadOnlyList<HistoryBranch> models)
            {
                for (int i = 0; i < models.Count; i++)
                {
                    var model = models[i];
                    var node = Resolve(model);
                    int oldIndex = children.IndexOf(node);
                    if (oldIndex != i)
                    {
                        AppLog.TreeStep = $"history move path={model.Path} from={oldIndex} to={i} count={children.Count}";
                        if (oldIndex >= 0)
                            children.RemoveAt(oldIndex);
                        else if (node.Parent is TreeViewNode oldParent)
                            oldParent.Children.Remove(node);
                        else if (existing.ContainsKey(model.Path))
                            HistoryTree.RootNodes.Remove(node);

                        AppLog.TreeStep = $"history insert path={model.Path} index={i} count={children.Count}";
                        children.Insert(i, node);
                    }
                    Reconcile(node.Children, model.Children);
                    // Restore saved expansion state after a temporary search expansion.
                    bool expanded = query.Length > 0 || _visitHistory.IsExpanded(model.Path);
                    if (node.IsExpanded != expanded && (query.Length > 0 || _lastHistoryQueryLength > 0))
                    {
                        AppLog.TreeStep = $"history expand path={model.Path} expanded={expanded}";
                        node.IsExpanded = expanded;
                    }
                }
                while (children.Count > models.Count)
                {
                    AppLog.TreeStep = $"history remove-tail count={children.Count}";
                    children.RemoveAt(children.Count - 1);
                    removed++;
                }
            }

            AppLog.Checkpoint($"history reconcile-begin roots={HistoryTree.RootNodes.Count} targetRoots={branches.Count} existing={existing.Count}");
            Reconcile(HistoryTree.RootNodes, branches);
            AppLog.Checkpoint($"history reconcile-end reused={reused} added={added} removed={removed}");

            HistorySummary.Text = visits.Length == 0 ? UiText.Get("HistoryEmpty")
                : branches.Count == 0 ? UiText.Get("HistoryNoMatches")
                : UiText.Format("HistoryCount", visits.Length);
            _lastHistoryQueryLength = query.Length;
            _historyDirty = false;
            Trace("HistorySync", $"reused={reused} added={added} removed={removed}");
        }
        catch (Exception ex) { AppLog.Checkpoint("history rebuild-failed", ex); throw; }
        finally { _rebuildingHistory = false; AppLog.Checkpoint("history rebuild-exit"); }

        UpdateHistorySelection();
    }

    private static bool ContainsHistoryNode(IEnumerable<TreeViewNode> nodes, TreeViewNode target)
    {
        foreach (var node in nodes)
        {
            if (ReferenceEquals(node, target) || ContainsHistoryNode(node.Children, target))
                return true;
        }
        return false;
    }

    private void UpdateHistorySelection()
    {
        if (!_initialized || _sidebarLayout.HistoryCollapsed || _rebuildingHistory) return;

        // Never write SelectedNode synchronously while TreeView is updating its
        // native selection/containers. Coalesce consecutive updates on the UI queue.
        int version = ++_historySelectionVersion;
        AppLog.Checkpoint($"history selection-queued version={version} active={_activePath}");
        DispatcherQueue.TryEnqueue(() =>
        {
            AppLog.Checkpoint($"history selection-dispatch version={version} current={_historySelectionVersion} rebuilding={_rebuildingHistory}");
            if (version != _historySelectionVersion || !_initialized ||
                _sidebarLayout.HistoryCollapsed || _rebuildingHistory)
                return;

            var selected = SidebarSelection.Find(HistoryTree.RootNodes, _activePath,
                node => (node.Content as HistoryBranch)?.Path,
                node => node.IsExpanded, node => node.Children);

            if (selected is not null && !ContainsHistoryNode(HistoryTree.RootNodes, selected))
                return;

            var current = HistoryTree.SelectedNode;
            if (ReferenceEquals(current, selected)) return;

            // Changing a selection to null is only necessary when a still-attached
            // node is selected. Detached nodes are already invalidated by TreeView.
            if (selected is null && (current is null ||
                !ContainsHistoryNode(HistoryTree.RootNodes, current))) return;

            AppLog.TreeStep = $"history set-selection path={(selected?.Content as HistoryBranch)?.Path}";
            AppLog.Checkpoint($"history selection-set-begin version={version}");
            HistoryTree.SelectedNode = selected;
            AppLog.Checkpoint($"history selection-set-end version={version}");
        });
    }

    private void History_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        AppLog.Checkpoint($"history invoke-begin rebuilding={_rebuildingHistory} itemType={args.InvokedItem?.GetType().Name}");
        if (_rebuildingHistory) return;
        var branch = args.InvokedItem is TreeViewNode node ? node.Content as HistoryBranch : args.InvokedItem as HistoryBranch;
        AppLog.TreeStep = $"history navigate path={branch?.Path}";
        AppLog.Checkpoint("history navigate-begin");
        try { if (branch is not null) NavigateRequested?.Invoke(this, branch.Path); }
        catch (Exception ex) { AppLog.Checkpoint("history invoke-failed", ex); throw; }
        finally { AppLog.Checkpoint("history invoke-exit"); }
    }

    private async Task SaveHistoryExpansionAsync(TreeViewNode node, bool expanded)
    {
        if (_rebuildingHistory || HistorySearch.Text.Trim().Length > 0 || node.Content is not HistoryBranch branch || !await _historyReady) return;
        try { await _visitHistory.SetExpandedAsync(branch.Path, expanded); }
        catch (Exception ex) { HistoryError(ex); }
    }
    private async void History_Expanding(TreeView sender, TreeViewExpandingEventArgs e) => await SaveHistoryExpansionAsync(e.Node, true);
    private async void History_Collapsed(TreeView sender, TreeViewCollapsedEventArgs e) => await SaveHistoryExpansionAsync(e.Node, false);

    private void HistoryIcon_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is FontIcon icon)
            icon.Foreground = IconPalette.Brush(args.NewValue is TreeViewNode { Content: HistoryBranch branch }
                && branch.Path.StartsWith(@"\\", StringComparison.Ordinal) ? 0x65D5D0u : 0x80B7FFu);
    }

    private async void CollapseHistory()
    {
        var states = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var nodes = ExpansionNodes(HistoryTree.RootNodes).ToArray();
        var saved = _historyExpansion;
        bool restore = saved is not null;
        _historyExpansion = restore ? null : nodes.Where(n => n.IsExpanded && n.Content is HistoryBranch)
            .Select(n => ((HistoryBranch)n.Content).Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_historyExpansion?.Count == 0) _historyExpansion = null;
        _rebuildingHistory = true;
        try
        {
            foreach (var node in nodes.Reverse())
            {
                bool expanded = restore && node.Content is HistoryBranch branch && saved!.Contains(branch.Path);
                node.IsExpanded = expanded;
                if (node.Content is HistoryBranch entry) states[entry.Path] = expanded;
            }
        }
        finally { _rebuildingHistory = false; }
        UpdateExpansionButtons();
        UpdateHistorySelection();
        try { if (await _historyReady && HistorySearch.Text.Trim().Length == 0) await _visitHistory.SetExpansionsAsync(states); }
        catch (Exception ex) { HistoryError(ex); }
    }

    private void History_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeViewNode { Content: HistoryBranch branch } } element) return;
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = UiText.Get("Open") };
        open.Click += (_, _) => NavigateRequested?.Invoke(this, branch.Path);
        menu.Items.Add(open);
        AddLocationCommands?.Invoke(menu, branch.Path);
        menu.Items.Add(new MenuFlyoutSeparator());
        var favorite = new MenuFlyoutItem { Text = UiText.Get("AddFavorite") };
        favorite.Click += (_, _) => AddFavorite(branch.Path);
        menu.Items.Add(favorite);
        var parents = new MenuFlyoutSubItem { Text = UiText.Get("ParentLocations") };
        for (string? path = Path.GetDirectoryName(branch.Path); path is not null; path = Path.GetDirectoryName(path))
        {
            string target = path;
            var item = new MenuFlyoutItem { Text = target };
            item.Click += (_, _) => NavigateRequested?.Invoke(this, target);
            parents.Items.Add(item);
        }
        if (parents.Items.Count > 0) menu.Items.Add(parents);
        if (branch.Visit is not null)
        {
            var remove = new MenuFlyoutItem { Text = UiText.Get("RemoveHistory") };
            remove.Click += async (_, _) =>
            {
                try { await RemoveHistoryAsync(new[] { branch.Path }, false); }
                catch (Exception ex) { HistoryError(ex); }
            };
            menu.Items.Add(remove);
        }
        var removeBranch = new MenuFlyoutItem { Text = UiText.Get("SettingsRemoveHistoryBranch") };
        removeBranch.Click += (_, _) =>
        {
            string[] paths = HistoryPaths.Where(path => HistoryCleanup.IsWithin(path, branch.Path)).ToArray();
            var confirmation = new Flyout();
            var body = new StackPanel { Spacing = 8, MaxWidth = 360 };
            body.Children.Add(new TextBlock { Text = UiText.Format("SettingsRemoveHistoryConfirm", paths.Length), TextWrapping = TextWrapping.Wrap });
            var shared = new CheckBox { Content = new TextBlock { Text = UiText.Get("SettingsRemoveSharedHistory"), TextWrapping = TextWrapping.Wrap } };
            body.Children.Add(shared);
            body.Children.Add(new TextBlock { Text = UiText.Get("HistoryLocalRemovalHelp"), TextWrapping = TextWrapping.Wrap });
            var result = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var execute = new Button { Content = UiText.Get("RemoveHistory") };
            execute.Click += async (_, _) =>
            {
                execute.IsEnabled = shared.IsEnabled = false;
                try { await RemoveHistoryAsync(paths, shared.IsChecked == true); confirmation.Hide(); }
                catch (Exception ex) { result.Text = UiText.ErrorMessage(ex.Message); }
                finally { execute.IsEnabled = shared.IsEnabled = true; }
            };
            body.Children.Add(execute); body.Children.Add(result); confirmation.Content = body;
            confirmation.ShowAt(element);
        };
        menu.Items.Add(removeBranch);
        menu.ShowAt(element, e.GetPosition(element));
        e.Handled = true;
    }
}
