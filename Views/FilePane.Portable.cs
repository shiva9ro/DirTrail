using System;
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
            string question = entries.Length == 1
                ? UiText.Get(entries[0].IsDirectory ? "DeleteSingleFolderConfirm" : "DeleteSingleFileConfirm")
                : UiText.Format("DeleteItemsConfirm", entries.Length);
            if (!await ConfirmDeletionAsync(entries, question + "\n" + UiText.Get("PortableDeleteHelp"))) return;
            attempted = true;
            await PortableDeviceService.DeleteAsync(paths, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-device", "delete failed", ex);
            SetCopyStatus(UiText.Get("DeleteFailed"), UiText.Get("PartialDeleteWarning") + UiText.ErrorMessage(ex.Message), InfoBarSeverity.Error);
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
            SetCopyStatus(UiText.Get("CopyFailed"), UiText.Get("PartialCopyWarning") + UiText.ErrorMessage(ex.Message), InfoBarSeverity.Error);
        }
        finally { _copyInProgress = false; FilesCopied?.Invoke(this, destination); }
    }
}
