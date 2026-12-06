using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using DirTrail.Models;
using DirTrail.Services;
using Windows.Foundation;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal (string Name, bool Folder, byte[]? Image) DragAppearance(string path)
    {
        var item = _directoryItems.FirstOrDefault(item => string.Equals(item.FullPath, path, StringComparison.OrdinalIgnoreCase));
        var image = item is null ? null : VisibleThumbnail(item);
        return (item?.Name ?? Path.GetFileName(path), item?.IsDirectory ?? false, image);
    }
    internal byte[]? VisibleThumbnail(FileItem item) =>
        _previews.FirstOrDefault(pair => ReferenceEquals(pair.Value, item)).Key?.DragImageBytes;

    internal void ClearNativeDropFeedback()
    {
        NativeDragBadge.Visibility = Visibility.Collapsed;
    }
    internal string? NativeDropDestination(Point rootPoint, out string diagnosis)
    {
        diagnosis = IsRecycleBinOpen ? "recycle-bin" : _copyInProgress ? "operation-busy" :
            _navigationCancellation is not null ? "navigation-busy" : XamlRoot is null ? "no-xaml-root" :
            !IsEnabled ? "disabled" : string.IsNullOrEmpty(_currentPath) ? "empty-path" :
            NetworkShares.IsServer(_currentPath) ? "server-root" : "eligible";
        if (diagnosis != "eligible") return null;
        var origin = FileList.TransformToVisual(XamlRoot!.Content).TransformPoint(new Point());
        bool outside = rootPoint.X < origin.X || rootPoint.Y < origin.Y || rootPoint.X >= origin.X + FileList.ActualWidth ||
            rootPoint.Y >= origin.Y + FileList.ActualHeight;
        diagnosis = $"{(outside ? "outside-list" : "inside-list")} bounds=({origin.X:F1},{origin.Y:F1},{FileList.ActualWidth:F1},{FileList.ActualHeight:F1})";
        if (outside) return null;
        foreach (var hit in VisualTreeHelper.FindElementsInHostCoordinates(rootPoint, FileList))
        {
            DependencyObject? element = hit;
            while (element is not null && element != FileList)
            {
                if (element is ListViewItem { Content: FileItem item })
                    return item.IsDirectory && item.Name != ".." ? item.FullPath : _currentPath;
                element = VisualTreeHelper.GetParent(element);
            }
        }
        return _currentPath;
    }

    internal async System.Threading.Tasks.Task<bool> ReceiveLocalDropAsync(string[] paths, string destination, uint effect)
    {
        if (_copyInProgress || paths.Length == 0 || effect is not (1 or 2)) return false;
        // Keep the existing portable-device path; only filesystem drops use the new await.
        if (PortableLocation.IsPortable(destination) || paths.Any(PortableLocation.IsPortable))
            return ReceiveNativeDrop(paths, destination, effect);
        bool move = effect == 2;
        try
        {
            Activated?.Invoke(this, EventArgs.Empty);
            OleFileReceiver.Log($"LocalOperation pane={Name} destination={destination} count={paths.Length} move={move}");
            bool completed = move
                ? await ShellCopyService.MoveAsync(paths, destination, OwnerWindowHandle)
                : await ShellCopyService.CopyAsync(paths, destination, OwnerWindowHandle);
            OleFileReceiver.Log($"OperationResult pane={Name} destination={destination} completed={completed} move={move}");
            return completed;
        }
        catch (Exception ex)
        {
            OleFileReceiver.Log("Operation " + ex);
            OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
            return false;
        }
        finally
        {
            FilesCopied?.Invoke(this, destination);
            if (move)
                foreach (var parent in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                    FilesCopied?.Invoke(this, parent);
        }
    }

    internal bool ReceiveNativeDrop(string[] paths, string destination, uint effect)
    {
        if (_copyInProgress || paths.Length == 0 || effect is not (1 or 2)) return false;
        if (PortableLocation.IsPortable(destination) || paths.Any(PortableLocation.IsPortable))
        {
            if (effect != 1) return false;
            Activated?.Invoke(this, EventArgs.Empty);
            _ = CopyPortableToAsync(paths, destination);
            return true;
        }
        bool move = effect == 2;
        try
        {
            Activated?.Invoke(this, EventArgs.Empty);
            var operation = move ? ShellCopyService.MoveAsync(paths, destination, OwnerWindowHandle)
                : ShellCopyService.CopyAsync(paths, destination, OwnerWindowHandle);
            // OLE Drop must return the actual completed effect, especially for Move.
            // The file operation runs on its own STA; pump this STA while waiting.
            using var wait = ((IAsyncResult)operation).AsyncWaitHandle;
            var handles = new[] { wait.SafeWaitHandle.DangerousGetHandle() };
            while (!operation.IsCompleted)
            {
                int hr = CoWaitForMultipleHandles(0x18, 100, 1, handles, out _);
                if (hr < 0 && hr != unchecked((int)0x80010115))
                    OleFileReceiver.Log($"CoWait hr=0x{hr:X8}");
            }
            bool completed = operation.GetAwaiter().GetResult();
            OleFileReceiver.Log($"OperationResult pane={Name} destination={destination} completed={completed} move={move}");
            return completed;
        }
        catch (Exception ex)
        {
            OleFileReceiver.Log("Operation " + ex);
            OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
            return false;
        }
        finally
        {
            FilesCopied?.Invoke(this, destination);
            if (move)
                foreach (var parent in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                    FilesCopied?.Invoke(this, parent);
        }
    }

    internal bool ReceiveVirtualDrop(VirtualFileDropService.VirtualFileDescriptor[] descriptors, IDataObject dataObject, string destination, bool delayed)
    {
        if (_copyInProgress) return false;
        _copyInProgress = true;
        OleDropTransfer? transfer = null;
        bool queued = false;
        try
        {
            Activated?.Invoke(this, EventArgs.Empty);
            transfer = new OleDropTransfer(dataObject, requireAsync: delayed);
            IntPtr owner = OwnerWindowHandle;
            if (transfer.IsAsync)
            {
                var accepted = transfer;
                // No GetData here: dispatch only after the OLE Drop callback returns to the UI loop.
                if (!DispatcherQueue.TryEnqueue(() => StartAsyncVirtualDrop(accepted, descriptors, destination, owner)))
                    throw new InvalidOperationException(UiText.Get("DropStartFailed"));
                queued = true;
                OleFileReceiver.Log($"Virtual drop accepted pane={Name} async=True destination={destination}");
                return true; // Accepted, not completed; EndOperation reports the actual outcome.
            }

            transfer.Start(descriptors, destination, owner);
            // A synchronous source cannot discard its data until extraction finishes.
            // Pump the receiving STA so marshaled calls and UI messages can still be dispatched.
            using var wait = ((IAsyncResult)transfer.Completion).AsyncWaitHandle;
            var handles = new[] { wait.SafeWaitHandle.DangerousGetHandle() };
            while (!transfer.Completion.IsCompleted)
                CoWaitForMultipleHandles(0x18, 100, 1, handles, out _);
            return transfer.Completion.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            OleFileReceiver.Log("VirtualOperation " + ex);
            OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
            return false;
        }
        finally
        {
            // Async ownership moves to StartAsyncVirtualDrop only after successful queuing.
            if (!queued)
                FinishVirtualDrop(transfer, destination);
        }
    }

    private async void StartAsyncVirtualDrop(OleDropTransfer transfer,
        VirtualFileDropService.VirtualFileDescriptor[] descriptors, string destination, IntPtr owner)
    {
        try
        {
            transfer.Start(descriptors, destination, owner);
            await transfer.Completion;
        }
        catch (Exception ex)
        {
            OleFileReceiver.Log("AsyncVirtualOperation " + ex);
            OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
        }
        finally { FinishVirtualDrop(transfer, destination); }
    }

    private void FinishVirtualDrop(OleDropTransfer? transfer, string destination)
    {
        try { transfer?.Dispose(); }
        catch (Exception ex) { OleFileReceiver.Log("VirtualOperation cleanup " + ex); }
        finally
        {
            _copyInProgress = false;
            FilesCopied?.Invoke(this, destination);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoWaitForMultipleHandles(uint flags, uint timeout, uint count, IntPtr[] handles, out uint index);
}
