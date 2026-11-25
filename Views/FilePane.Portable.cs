using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml.Controls;
namespace DirTrail.Views;
public sealed partial class FilePane
{
    private async Task DeletePortableAsync(string[] paths, FileItem[] entries)
    {
        if (_copyInProgress || paths.Length == 0 || !System.Linq.Enumerable.All(paths, PortableLocation.CanModify)) return;
        _copyInProgress = true;
        bool attempted = false;
        string parent = _currentPath;
        try
        {
            using var icons = new CancellationTokenSource();
            var prompt = new OperationPrompt("DeleteItemsConfirm", "PermanentDelete", paths,
                Items: entries.Select(item => new OperationPromptItem(item.FullPath,
                    IsFolder: item.IsDirectory, DisplayName: item.Name)).ToArray());
            var dialog = MainWindow.BuildOperationDialog(prompt, XamlRoot, icons.Token);
            ContentDialogResult decision;
            try { decision = await dialog.ShowAsync(); }
            finally { icons.Cancel(); }
            if (decision != ContentDialogResult.Primary) return;
            attempted = true;
            await PortableDeviceService.DeleteAsync(paths, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-device", "delete failed", ex);
            OperationCenter.ReportFailure(UiText.Get("DeleteFailed"), UiText.Get("PartialDeleteWarning") + UiText.ErrorMessage(ex.Message), ex);
        }
        finally
        {
            _copyInProgress = false;
            if (attempted) FilesCopied?.Invoke(this, parent);
        }
    }
    private async Task CopyPortableToAsync(string[] paths, string destination)
    {
        if (_copyInProgress) return;
        _copyInProgress = true;
        try
        {
            await PortableDeviceService.CopyPathsAsync(paths, destination, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-device", "copy failed", ex);
            OperationCenter.ReportFailure(UiText.Get("CopyFailed"), UiText.Get("PartialCopyWarning") + UiText.ErrorMessage(ex.Message), ex);
        }
        finally { _copyInProgress = false; FilesCopied?.Invoke(this, destination); }
    }
}
