using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private CancellationTokenSource? _sizeCancellation;
    private readonly Dictionary<string, FolderSizeResult> _folderSizes = new(StringComparer.OrdinalIgnoreCase);

    private void ApplyFolderSizeCache(IEnumerable<FileItem> entries)
    {
        foreach (var item in entries.Where(item => item.IsDirectory))
            if (_folderSizes.TryGetValue(item.FullPath, out var result))
                item.SetFolderSize(result.Bytes, result.Skipped > 0, result.MeasuredAt);
    }
    private void CancelFolderSizes()
    {
        var cancellation = _sizeCancellation;
        _sizeCancellation = null;
        cancellation?.Cancel();
        foreach (var item in _directoryItems.Where(item => item.IsDirectory))
        {
            if (_folderSizes.TryGetValue(item.FullPath, out var result))
                item.SetFolderSize(result.Bytes, result.Skipped > 0, result.MeasuredAt);
            else item.SetFolderSize(null);
        }
        FolderSizeStatus.Visibility = Visibility.Collapsed;
    }
    private void FolderSizeCancel_Click(object sender, RoutedEventArgs e) => CancelFolderSizes();
    private async void FolderSize_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FileItem { IsDirectory: true } item })
            await CalculateFolderSizesAsync(new[] { item });
    }
    private async Task CalculateFolderSizesAsync(FileItem[] selection)
    {
        if (selection.Any(item => item.IsPortable)) return;
        if (_copyInProgress) return;
        var paths = selection.Where(item => item.IsDirectory && item.Name != "..").Select(item => item.FullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) return;
        CancelFolderSizes();
        using var cancellation = new CancellationTokenSource();
        _sizeCancellation = cancellation;
        var token = cancellation.Token;
        string parent = _currentPath;
        FolderSizeStatus.Visibility = Visibility.Visible;
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                string path = paths[i];
                string caption = $"{i + 1}/{paths.Length} {System.IO.Path.GetFileName(path)}";
                FolderSizeProgress.Text = caption + UiText.Get("FolderSizeCalculating");
                foreach (var item in _directoryItems.Where(item => string.Equals(item.FullPath, path, StringComparison.OrdinalIgnoreCase)))
                    item.SetFolderSize(item.FolderBytes, busy: true);
                var progress = new Progress<long>(files =>
                {
                    if (_sizeCancellation == cancellation && !token.IsCancellationRequested)
                        FolderSizeProgress.Text = caption + UiText.Format("FolderSizeFiles", files);
                });
                var result = await FolderSizeService.CalculateAsync(path, token, progress);
                token.ThrowIfCancellationRequested();
                if (!string.Equals(parent, _currentPath, StringComparison.OrdinalIgnoreCase)) return;
                _folderSizes[path] = result;
                if (_folderSizes.Count > 256) _folderSizes.Remove(_folderSizes.Keys.First());
                ApplyFolderSizeCache(_directoryItems.Where(item => string.Equals(item.FullPath, path, StringComparison.OrdinalIgnoreCase)));
            }
            // Only resort on an explicit size sort; do not disturb the current selection.
            if (_sortColumn == "Size") ApplySort(incremental: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetCopyStatus(UiText.Get("FolderSizeFailed"), UiText.ErrorMessage(ex.Message), InfoBarSeverity.Warning); }
        finally
        {
            if (_sizeCancellation == cancellation) CancelFolderSizes();
        }
    }
}
