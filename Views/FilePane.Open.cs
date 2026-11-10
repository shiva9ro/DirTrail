using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private bool _openingItems;
    private async Task OpenEntriesAsync(FileItem[] entries)
    {
        if (_openingItems) { AppLog.Write("file-open", $"ignored: previous open pending pane={Name}"); return; }
        _openingItems = true;
        try { await OpenEntriesCoreAsync(entries); }
        catch (Exception ex) { SetCopyStatus(UiText.Get("FileOpenFailed"), UiText.ErrorMessage(ex.Message), InfoBarSeverity.Warning); }
        finally { _openingItems = false; }
    }
    private async Task OpenEntriesCoreAsync(FileItem[] entries)
    {
        if (entries.Length == 0) return;
        if (entries.Length > 1 && entries.Any(item => item.IsDirectory))
        { PaneStatus.Text = UiText.Get("SelectOneFolder"); return; }
        if (entries.Length == 1 && entries[0].IsDirectory)
        {
            AppLog.Write("navigation", $"open-folder duringOperation={_copyInProgress} path={entries[0].FullPath}");
            NavigateTo(entries[0].FullPath);
            return;
        }
        if (entries.Length > 10)
        {
            var confirmation = new ContentDialog { XamlRoot = XamlRoot, Title = UiText.Format("OpenFilesConfirm", entries.Length),
                PrimaryButtonText = UiText.Get("Open"), CloseButtonText = UiText.Get("CancelDialog") };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
        }
        foreach (var entry in entries)
        {
            try
            {
                AppLog.Write("file-open", $"request duringOperation={_copyInProgress} path={entry.FullPath}");
                if (entry.IsPortable)
                {
                    if (await TryLaunchPortableFileAsync(entry.FullPath)) continue;
                    SetCopyStatus(UiText.Get("FetchingTemporaryCopy"), UiText.Get("TemporaryCopyReason"), InfoBarSeverity.Informational);
                    string localPath = await PortableDeviceService.PrepareOpenAsync(entry.FullPath, System.Threading.CancellationToken.None);
                    await Task.Run(() => Process.Start(new ProcessStartInfo(localPath) {
                        UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(localPath)! }));
                    SetCopyStatus(UiText.Get("TemporaryCopyOpened"), UiText.Get("TemporaryCopyWarning"), InfoBarSeverity.Informational);
                    continue;
                }
                if (Path.GetExtension(entry.FullPath).Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                    await FolderShortcut.GetTargetAsync(entry.FullPath) is { } folder)
                {
                    if (entries.Length == 1) NavigateTo(folder);
                    else await AddTabAsync(folder);
                    continue;
                }
                await Task.Run(() => Process.Start(new ProcessStartInfo(entry.FullPath) {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(entry.FullPath)! }));
                AppLog.Write("file-open", $"launch-dispatched path={entry.FullPath}");
            }
            catch (Exception ex) { AppLog.Write("file-open", $"failed path={entry.FullPath}", ex); SetCopyStatus(UiText.Get("FileOpenFailed"), $"{entry.Name}: {UiText.ErrorMessage(ex.Message)}", InfoBarSeverity.Warning); break; }
        }
    }

    private async Task<bool> TryLaunchPortableFileAsync(string path)
    {
        // Resolve off the UI thread; Launcher itself needs the owning window/UI context.
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
        var file = await PortableDeviceService.GetFileAsync(path, timeout.Token);
        try
        {
            var options = new Windows.System.LauncherOptions();
            WinRT.Interop.InitializeWithWindow.Initialize(options, OwnerWindowHandle);
            bool launched = await Windows.System.Launcher.LaunchFileAsync(file, options);
            AppLog.Write("portable-open", $"direct launched={launched} path={path}");
            return launched;
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-open", $"direct launch failed; temporary-copy fallback path={path}", ex);
            return false;
        }
    }

    private bool _showingProperties;
    private async Task ShowPropertiesAsync(FileItem[] entries, string parent)
    {
        if (_showingProperties || PortableLocation.IsPortable(parent) || entries.Any(item => item.IsPortable)) return;
        var paths = entries.Length == 0 ? new[] { parent } : entries.Select(item => item.FullPath).ToArray();
        if (paths.Any(string.IsNullOrWhiteSpace)) return;
        AppLog.Write("shell-properties", $"request pane={Name} selected={entries.Length} parent={parent} paths={System.Text.Json.JsonSerializer.Serialize(paths)}");
        _showingProperties = true;
        try { await ShellProperties.ShowAsync(paths, OwnerWindowHandle); }
        catch (Exception ex)
        {
            AppLog.Write("shell-properties", $"request-failed pane={Name} hr=0x{ex.HResult:X8}", ex);
            SetCopyStatus(UiText.Get("PropertiesFailed"), UiText.ErrorMessage(ex.Message), InfoBarSeverity.Warning);
        }
        finally { _showingProperties = false; }

    }
}
