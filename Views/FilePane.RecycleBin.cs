using System;
using System.Linq;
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
    private sealed record FolderPresentation(string Filter, string Sort, bool Descending, bool Group,
        string Columns, string Widths, string[] Selection);

    private FolderPresentation? _folderBeforeRecycleBin;
    private FileItem[] _recycleItems = Array.Empty<FileItem>();
    private bool _recycleBusy;
    private bool _recycleRefreshPending;
    internal bool IsRecycleBinOpen => _folderBeforeRecycleBin is not null;

    internal async Task OpenRecycleBinAsync()
    {
        if (_copyInProgress || _switchingTabs || _navigationCancellation is not null) return;
        if (!IsRecycleBinOpen)
        {
            CancelInlineEdit();
            if (_activeTab?.Tag is PaneTabState owner) CaptureFolderScroll(owner);
            InvalidateScrollContent();
            _folderBeforeRecycleBin = new(FilterBox.Text, _sortColumn, _sortDescending, GroupByCreated,
                VisibleColumnSettings, ColumnWidthSettings, SelectedEntries().Select(item => item.FullPath).ToArray());
            _sortColumn = "Deleted"; _sortDescending = true; GroupByCreated = false;
            FileList.SelectedItems.Clear();
            FilterBox.Text = "";
            RestoreColumnWidths(null);
            RestoreVisibleColumns("Name,OriginalLocation,Type,Size,Deleted");
            UpdateSortHeaders();
            UpdateAddressCrumbs();
            BackButton.IsEnabled = true;
            ApplySort();
            FileList.UpdateLayout();
            VisualChild<ScrollViewer>(FileList)?.ChangeView(null, 0, null, true);
            CommandStateChanged?.Invoke(this, EventArgs.Empty);
        }
        await RunRecycleAsync();
        if (IsRecycleBinOpen) FocusFileList();
    }

    private bool CloseRecycleBin()
    {
        if (_folderBeforeRecycleBin is not { } previous) return false;
        _folderBeforeRecycleBin = null;
        _recycleRefreshPending = false;
        _recycleItems = Array.Empty<FileItem>();
        _sortColumn = previous.Sort; _sortDescending = previous.Descending; GroupByCreated = previous.Group;
        RestoreColumnWidths(previous.Widths);
        RestoreVisibleColumns(previous.Columns);
        UpdateSortHeaders();
        FilterBox.Text = previous.Filter;
        _selectionAfterRefresh = previous.Selection;
        UpdateAddressCrumbs();
        BackButton.IsEnabled = _history.BackTarget is not null;
        ApplySort();
        if (_activeTab?.Tag is PaneTabState owner) RestoreFolderScroll(owner);
        CommandStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private async Task RunRecycleAsync(Func<Task>? operation = null)
    {
        if (_folderBeforeRecycleBin is not { } view) return;
        if (_recycleBusy)
        {
            if (operation is null) _recycleRefreshPending = true;
            return;
        }
        _recycleBusy = true;
        PaneStatus.Text = UiText.Get("Working");
        try
        {
            if (operation is not null) await operation();
            if (!ReferenceEquals(view, _folderBeforeRecycleBin)) return;
            var entries = await RecycleBinService.ReadAsync();
            if (!ReferenceEquals(view, _folderBeforeRecycleBin)) return;
            var scroll = VisualChild<ScrollViewer>(FileList)?.VerticalOffset;
            var previous = _recycleItems.ToDictionary(item => item.FullPath, StringComparer.Ordinal);
            _recycleItems = entries.Select(entry =>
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
            ApplySort(incremental: true);
            if (scroll is not null)
            {
                FileList.UpdateLayout();
                VisualChild<ScrollViewer>(FileList)?.ChangeView(null, scroll, null, true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("recycle-bin", "operation failed", ex);
            if (ReferenceEquals(view, _folderBeforeRecycleBin))
                OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
        }
        finally
        {
            _recycleBusy = false;
            if (_recycleRefreshPending)
            {
                _recycleRefreshPending = false;
                await RunRecycleAsync();
            }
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

    private void ShowRecycleMenu(RightTappedRoutedEventArgs args)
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
        menu.ShowAt(FileList, args.GetPosition(FileList));
    }
}
