using System;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Services;
using Microsoft.UI.Xaml.Controls;
namespace DirTrail.Views;
public sealed partial class FilePane
{
    private async Task DeletePortableAsync(string[] paths)
    {
        if (_copyInProgress || paths.Length == 0 || !System.Linq.Enumerable.All(paths, PortableLocation.CanModify)) return;
        _copyInProgress = true;
        bool attempted = false;
        string parent = _currentPath;
        try
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = UiText.Format("DeleteItemsConfirm", paths.Length),
                Content = UiText.Get("PortableDeleteHelp"),
                PrimaryButtonText = UiText.Get("Delete"), CloseButtonText = UiText.Get("CancelDialog"), DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            attempted = true;
            await PortableDeviceService.DeleteAsync(paths, CancellationToken.None);
            SetCopyStatus(UiText.Get("PortableDeleteCompleted"), "", InfoBarSeverity.Success);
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
            SetCopyStatus(UiText.Get("CopyFinished"), destination, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-device", "copy failed", ex);
            SetCopyStatus(UiText.Get("CopyFailed"), UiText.Get("PartialCopyWarning") + UiText.ErrorMessage(ex.Message), InfoBarSeverity.Error);
        }
        finally { _copyInProgress = false; FilesCopied?.Invoke(this, destination); }
    }
}
