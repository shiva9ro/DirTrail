using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace DirTrail.Views;
public sealed partial class FilePane
{
    private Window? _portablePropertiesWindow;
    private bool _measuringPortablePreview;

    private async Task MeasurePortablePreviewAsync(bool largeRun, bool candidateOnly)
    {
        if (_measuringPortablePreview) return;
        string path = CurrentPath;
        if (!PortableLocation.IsPortable(path) || PortableLocation.Parts(path).Length < 2)
        {
            PaneStatus.Text = UiText.Get("PortableBenchSelectFolder");
            return;
        }
        _measuringPortablePreview = true;
        int navigation = NavigationVersion;
        PaneStatus.Text = UiText.Get("PortableBenchRunning");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(largeRun ? candidateOnly ? 240 : 540 : 30));
        try
        {
            int count = await PortablePreviewMeasurement.RunAsync(path, largeRun, candidateOnly, stop.Token);
            if (NavigationVersion == navigation) PaneStatus.Text = UiText.Format("PortableBenchDone", count);
        }
        catch (Exception)
        {
            if (NavigationVersion == navigation) PaneStatus.Text = UiText.Get("PortableBenchFailed");
        }
        finally { _measuringPortablePreview = false; }
    }

    private async Task ShowPortablePropertiesAsync(FileItem[] entries, string parent)
    {
        var fields = new StackPanel { Spacing = 12 };
        void AddField(string key, string value)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = UiText.Get(key), TextWrapping = TextWrapping.Wrap });
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            fields.Children.Add(row);
        }

        var item = entries.Length == 1 ? entries[0] : null;
        string selectedPath = item?.FullPath ?? parent;
        string? location = entries.Length > 1 ? parent : PortableLocation.Parent(selectedPath);
        string unavailable = UiText.Get("PortablePropertyUnavailable");
        if (location is not null) AddField("FolderPath", PortableDeviceService.DisplayAddress(location));
        if (entries.Length <= 1)
        {
            AddField("Name", item?.Name ?? PortableDeviceService.DisplayName(selectedPath));
            AddField("Type", item is null || item.IsDirectory ? UiText.Get("Folder") : item.Type);
            if (item is { IsDirectory: false })
            {
                string size = item.Size >= 0 ? UiText.Format("PortablePropertyBytes", item.Size) : unavailable;
                if (item.Size >= 1024) size = $"{item.SizeText} ({size})";
                AddField("Size", size);
            }
            AddField("Created", item is null || item.Created == default ? unavailable : item.Created.ToString("G", UiText.Language));
            AddField("Modified", item is null || item.Modified == default ? unavailable : item.Modified.ToString("G", UiText.Language));
        }
        else
        {
            var files = entries.Where(entry => !entry.IsDirectory).ToArray();
            AddField("PortablePropertySelection", UiText.Format("PortablePropertyCounts", files.Length, entries.Length - files.Length));
            if (files.Length > 0)
            {
                var known = files.Where(entry => entry.Size >= 0).ToArray();
                string size = known.Length == 0 ? unavailable : UiText.Format("PortablePropertyBytes", known.Sum(entry => (decimal)entry.Size));
                if (known.Length > 0 && known.Length != files.Length) size += " " + UiText.Get("SizePartial");
                AddField("PortablePropertyFileSize", size);
            }
        }

        var root = new Grid { Padding = new Thickness(20), RowSpacing = 16, RequestedTheme = ActualTheme };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new ScrollViewer { Content = fields });
        var window = new Window { Title = UiText.Get("PortableProperties"), Content = root };
        var close = new Button { Content = UiText.Get("Close"), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => window.Close();
        Grid.SetRow(close, 1);
        root.Children.Add(close);
        var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) => { args.Handled = true; window.Close(); };
        root.KeyboardAccelerators.Add(escape);

        if (OwnerWindowHandle != IntPtr.Zero)
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            const int ownerIndex = -8; // GWLP_HWNDPARENT sets the owner of a top-level window.
            if (IntPtr.Size == 8) _ = SetWindowOwner64(handle, ownerIndex, OwnerWindowHandle);
            else _ = SetWindowOwner32(handle, ownerIndex, OwnerWindowHandle);
            var ownerId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(OwnerWindowHandle);
            var owner = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(ownerId);
            var work = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(ownerId,
                Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
            double scale = XamlRoot?.RasterizationScale ?? 1;
            int width = Math.Min(work.Width, (int)(540 * scale));
            int height = Math.Min(work.Height, (int)(360 * scale));
            int x = Math.Clamp(owner.Position.X + (owner.Size.Width - width) / 2, work.X, work.X + work.Width - width);
            int y = Math.Clamp(owner.Position.Y + (owner.Size.Height - height) / 2, work.Y, work.Y + work.Height - height);
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, width, height));
        }
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        _portablePropertiesWindow = window;
        try { window.Activate(); await closed.Task; }
        finally { _portablePropertiesWindow = null; }
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowOwner64(IntPtr window, int index, IntPtr owner);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern IntPtr SetWindowOwner32(IntPtr window, int index, IntPtr owner);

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
