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
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = $"{paths.Length} 項目を完全に削除しますか？",
                Content = "スマートフォンの項目はごみ箱に入りません。フォルダーの内容も削除され、元に戻せません。",
                PrimaryButtonText = "削除", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            attempted = true;
            await PortableDeviceService.DeleteAsync(paths, CancellationToken.None);
            SetCopyStatus("削除が完了しました", "", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-device", "delete failed", ex);
            SetCopyStatus("削除できませんでした", "一部が削除済みの場合があります。" + ex.Message, InfoBarSeverity.Error);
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
            SetCopyStatus("コピーが完了しました", destination, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-device", "copy failed", ex);
            SetCopyStatus("コピーできませんでした", "一部がコピー済みの場合があります。" + ex.Message, InfoBarSeverity.Error);
        }
        finally { _copyInProgress = false; FilesCopied?.Invoke(this, destination); }
    }
}
