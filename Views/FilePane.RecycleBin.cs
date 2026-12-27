using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RecycleEntry = DirTrail.Models.FileItem.RecycleData;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal const string RecyclePath = "--recycle";
    private FileItem[] _recycleItems = Array.Empty<FileItem>();
    internal bool IsRecycleBinOpen => _activeTab?.Tag is PaneTabState state && state.Path == RecyclePath;
    private bool _recycleBusy => _activeTab?.Tag is PaneTabState state &&
        state.RecycleTask is { IsCompleted: false };

    internal async Task<bool> OpenRecycleBinAsync(ExternalOpenRequest? external = null, CancellationToken token = default)
    {
        if (_copyInProgress || _switchingTabs || _navigationCancellation is not null) return false;
        token.ThrowIfCancellationRequested();
        // A toolbar request on the current recycle tab refreshes it.
        if (external is null && IsRecycleBinOpen)
        {
            bool loaded = await RunRecycleAsync();
            if (IsRecycleBinOpen) FocusFileList();
            return loaded;
        }
        bool wasActive = IsRecycleBinOpen;
        if (!await OpenLocationTabAsync(RecyclePath, external: external, cancellationToken: token)) return false;
        if (_activeTab?.Tag is not PaneTabState owner || owner.Path != RecyclePath) return false;
        bool confirmed = false;
        try
        {
            var read = wasActive ? RunRecycleAsync() : owner.RecycleTask ?? RunRecycleAsync();
            if (!await read.WaitAsync(token) || !ReferenceEquals(_activeTab?.Tag, owner)) return false;
            token.ThrowIfCancellationRequested();
            if (external is not null)
            {
                FileList.SelectedItems.Clear();
                owner.Selection = Array.Empty<string>();
            }
            confirmed = true;
            FocusFileList();
            return true;
        }
        finally
        {
            if (!confirmed && external is not null) await DiscardExternalOpenTabAsync(external);
        }
    }

    // Navigating out of a recycle tab converts it into a normal folder tab. A tab switch
    // does not call this: it keeps the virtual location and its tab-owned presentation.
    private bool CloseRecycleBin()
    {
        if (!IsRecycleBinOpen || _activeTab?.Tag is not PaneTabState owner) return false;
        InvalidateScrollContent(); owner.RecycleGeneration++; owner.RecycleTask = null;
        owner.Items = null;
        owner.Error = null;
        owner.ExternalRequestId = owner.ExternalCreatedRequestId = null;
        owner.PendingExternalSelection = null;
        owner.Path = "";
        owner.CommittedPath = "";
        owner.History = _history = new NavigationHistory();
        owner.Read.Dispose(); owner.HistoryApplied = null;
        _currentPath = owner.Path;
        _recycleItems = Array.Empty<FileItem>();
        _directoryItems.Clear();
        FileList.SelectedItems.Clear();
        FilterBox.Text = "";
        var defaults = new FolderViewSettings();
        _sortColumn = defaults.SortColumn; _sortDescending = defaults.SortDescending; GroupByCreated = false;
        RestoreColumnWidths(null);
        RestoreVisibleColumns(defaults.VisibleColumns);
        UpdateSortHeaders();
        _activeTab.Header = UiText.Get("Folder");
        ToolTipService.SetToolTip(_activeTab, null);
        PaneTitle.Text = UiText.Get("Folder");
        UpdateAddressCrumbs();
        BackButton.IsEnabled = ForwardButton.IsEnabled = false;
        ApplySort();
        CommandStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private Task<bool> RunRecycleAsync(Func<Task>? operation = null)
    {
        if (!IsRecycleBinOpen || _activeTab?.Tag is not PaneTabState owner) return Task.FromResult(false);
        if (owner.RecycleTask is { IsCompleted: false } pending)
        {
            if (operation is null) owner.RecycleRefreshPending = true;
            return operation is null ? pending : Task.FromResult(false);
        }
        owner.RecycleRefreshPending = false;
        return owner.RecycleTask = ReadRecycleTabAsync(owner, ++owner.RecycleGeneration, operation);
    }

    private async Task<bool> ReadRecycleTabAsync(PaneTabState owner, int generation, Func<Task>? operation)
    {
        bool loaded;
        do
        {
            owner.RecycleRefreshPending = false;
            loaded = await ReadRecycleTabOnceAsync(owner, generation, operation);
            operation = null;
        }
        while (!owner.Closed && owner.Path == RecyclePath && owner.RecycleGeneration == generation &&
            owner.RecycleRefreshPending);
        return loaded;
    }

    private async Task<bool> ReadRecycleTabOnceAsync(PaneTabState owner, int generation, Func<Task>? operation)
    {
        bool IsValid() => !owner.Closed && owner.Path == RecyclePath && owner.RecycleGeneration == generation;
        bool IsCurrent() => IsValid() && ReferenceEquals(_activeTab?.Tag, owner) && !_backgroundSuspended;
        if (IsCurrent()) PaneStatus.Text = UiText.Get("Working");
        owner.Error = null;
        try
        {
            if (operation is not null) await operation();
            if (!IsValid()) return false;
            var entries = await RecycleBinService.ReadAsync();
            if (!IsValid()) return false;
            var previous = (owner.Items ?? Array.Empty<FileItem>()).ToDictionary(item => item.FullPath, StringComparer.Ordinal);
            owner.Items = entries.Select(entry =>
            {
                string id = Convert.ToHexString(entry.ItemId);
                if (previous.TryGetValue(id, out var old) && old.RecycleEntry is { } oldEntry &&
                    oldEntry == (entry with { ItemId = oldEntry.ItemId }))
                    return old;
                return new FileItem
                {
                    Name = entry.Name, FullPath = id, RecycleEntry = entry,
                    IsDirectory = entry.IsFolder, Size = entry.Size ?? 0, Modified = entry.Modified, Created = entry.Created
                };
            }).ToArray();
            if (IsCurrent())
            {
                bool restore = !_scrollContentReady;
                var scroll = VisualChild<ScrollViewer>(FileList)?.VerticalOffset;
                _recycleItems = owner.Items;
                if (restore) _selectionAfterRefresh = owner.Selection;
                ApplySort(incremental: true);
                if (restore) RestoreFolderScroll(owner);
                else if (scroll is not null)
                {
                    FileList.UpdateLayout();
                    VisualChild<ScrollViewer>(FileList)?.ChangeView(null, scroll, null, true);
                }
                owner.PendingExternalSelection = null;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Write("recycle-bin", "operation failed", ex);
            if (IsValid()) owner.Error = ex.Message;
            if (IsCurrent()) OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
            return false;
        }
    }

    private Task OperateRecycleSelectionAsync(bool restore, RecycleEntry[]? selection = null)
    {
        var entries = selection ?? FileList.SelectedItems.OfType<FileItem>().Select(item => item.RecycleEntry)
            .OfType<RecycleEntry>().ToArray();
        if (entries.Length == 0) return Task.CompletedTask;
        return RunRecycleAsync(async () =>
        {
            try { await RecycleBinService.InvokeAsync(entries, restore, OwnerWindowHandle); }
            finally
            {
                if (restore)
                    foreach (string folder in entries.Select(item => item.OriginalLocation)
                        .Where(System.IO.Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase))
                        FilesCopied?.Invoke(this, folder);
            }
        });
    }

    private void ShowRecycleMenu(Windows.Foundation.Point position)
    {
        var menu = new MenuFlyout();
        bool selected = FileList.SelectedItems.Count > 0;
        void Add(string label, Symbol icon, bool enabled, Func<Task> action)
        {
            var command = new MenuFlyoutItem { Text = UiText.Get(label), Icon = new SymbolIcon(icon), IsEnabled = enabled && !_recycleBusy };
            command.Click += async (_, _) => await action();
            menu.Items.Add(command);
        }
        Add("RecycleRestore", Symbol.Undo, selected, () => OperateRecycleSelectionAsync(true));
        Add("PermanentDelete", Symbol.Delete, selected, () => OperateRecycleSelectionAsync(false));
        Add("EmptyRecycleBin", Symbol.Delete, _recycleItems.Length > 0,
            () => RunRecycleAsync(() => RecycleBinService.EmptyAsync(OwnerWindowHandle)));
        Add("Refresh", Symbol.Refresh, true, () => RunRecycleAsync());
        menu.Items.Add(new MenuFlyoutSeparator());
        AddHistoryCommands(menu, !_recycleBusy && !_copyInProgress && OtherPane?.IsOperationBusy != true, redo => UndoCopyAsync(redo));
        menu.ShowAt(FileList, position);
    }
}
