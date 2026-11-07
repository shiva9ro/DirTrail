using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
        var image = _previews.FirstOrDefault(pair => ReferenceEquals(pair.Value, item)).Key?.DragImageBytes;
        return (item?.Name ?? Path.GetFileName(path), item?.IsDirectory ?? false, image);
    }
    internal void ClearNativeDropFeedback()
    {
        NativeDragBadge.Visibility = Visibility.Collapsed;
    }
    internal string? NativeDropDestination(Point rootPoint, out string diagnosis)
    {
        diagnosis = IsPortableLocation ? "portable" : _copyInProgress ? "operation-busy" :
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

    internal bool ReceiveNativeDrop(string[] paths, string destination, uint effect)
    {
        if (_copyInProgress || paths.Length == 0 || effect is not (1 or 2)) return false;
        _copyInProgress = true;
        bool move = effect == 2;
        try
        {
            Activated?.Invoke(this, EventArgs.Empty);
            SetCopyStatus(move ? "移動中" : "コピー中", "", InfoBarSeverity.Informational);
            var operation = move ? ShellCopyService.MoveAsync(paths, destination, OwnerWindowHandle)
                : ShellCopyService.CopyAsync(paths, destination, OwnerWindowHandle);
            // OLE Drop must return the actual completed effect, especially for Move.
            // The file operation runs on its own STA; pump this STA while waiting.
            var wait = ((IAsyncResult)operation).AsyncWaitHandle;
            var handles = new[] { wait.SafeWaitHandle.DangerousGetHandle() };
            while (!operation.IsCompleted)
            {
                int hr = CoWaitForMultipleHandles(0x18, 100, 1, handles, out _);
                if (hr < 0 && hr != unchecked((int)0x80010115))
                    OleFileReceiver.Log($"CoWait hr=0x{hr:X8}");
            }
            bool completed = operation.GetAwaiter().GetResult();
            OleFileReceiver.Log($"OperationResult pane={Name} destination={destination} completed={completed} move={move}");
            SetCopyStatus(completed ? (move ? "移動完了" : "コピー完了") : "操作を中断しました", "",
                completed ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            return completed;
        }
        catch (Exception ex)
        {
            OleFileReceiver.Log("Operation " + ex);
            SetCopyStatus("操作できませんでした", ex.Message, InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            _copyInProgress = false;
            FilesCopied?.Invoke(this, destination);
            if (move)
                foreach (var parent in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                    FilesCopied?.Invoke(this, parent);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoWaitForMultipleHandles(uint flags, uint timeout, uint count, IntPtr[] handles, out uint index);
}
