using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private bool _openingItems;

    internal static bool CanOpenWith(FileItem[] entries) =>
        entries is [{ IsDirectory: false, IsPortable: false, RecycleEntry: null } file] &&
        Path.IsPathFullyQualified(file.FullPath);

    private Task OpenWithAsync(FileItem[] entries)
    {
        if (!CanOpenWith(entries)) return Task.CompletedTask;
        try
        {
            var info = new OpenAsInfo { File = entries[0].FullPath, Flags = 0x4 }; // OAIF_EXEC
            int result = SHOpenWithDialog(OwnerWindowHandle, in info);
            if (result != unchecked((int)0x800704C7) && result != unchecked((int)0x80004004))
                Marshal.ThrowExceptionForHR(result);
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("FileOpenFailed"), UiText.ErrorMessage(ex.Message), ex); }
        return Task.CompletedTask;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        public string File;
        public string? Class;
        public uint Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHOpenWithDialog(IntPtr owner, in OpenAsInfo info);

    private async Task OpenEntriesAsync(FileItem[] entries)
    {
        if (_openingItems) { AppLog.Write("file-open", $"ignored: previous open pending pane={Name}"); return; }
        _openingItems = true;
        try { await OpenEntriesCoreAsync(entries); }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("FileOpenFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally { _openingItems = false; }
    }
    private async Task OpenEntriesCoreAsync(FileItem[] entries)
    {
        if (entries.Length == 0) return;
        if (entries.Length > 1 && entries.Any(item => item.IsDirectory))
        { PaneStatus.Text = UiText.Get("SelectOneFolder"); return; }
        if (entries.Length == 1 && entries[0].IsDirectory)
        {
            if (AppLog.DetailedLogging)
                AppLog.Write("navigation", $"open-folder duringOperation={_copyInProgress} path={entries[0].FullPath}");
            NavigateTo(entries[0].FullPath);
            return;
        }
        if (entries.Length > 10)
        {
            var prompt = new OperationPrompt("OpenFilesConfirm", "Open", entries.Select(item => item.FullPath).ToArray(),
                Items: Array.Empty<OperationPromptItem>());
            var confirmation = MainWindow.BuildOperationDialog(prompt, XamlRoot, System.Threading.CancellationToken.None);
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
        }
        foreach (var entry in entries)
        {
            try
            {
                if (AppLog.DetailedLogging)
                    AppLog.Write("file-open", $"request duringOperation={_copyInProgress} path={entry.FullPath}");
                if (entry.IsPortable)
                {
                    if (await TryLaunchPortableFileAsync(entry.FullPath)) continue;
                    PaneStatus.Text = UiText.Get("FetchingTemporaryCopy");
                    string localPath = await PortableDeviceService.PrepareOpenAsync(entry.FullPath, System.Threading.CancellationToken.None);
                    await Task.Run(() => Process.Start(new ProcessStartInfo(localPath) {
                        UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(localPath)! }));
                    PaneStatus.Text = UiText.Get("TemporaryCopyOpened");
                    continue;
                }
                if (Path.GetExtension(entry.FullPath).Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                    await FolderShortcut.GetTargetAsync(entry.FullPath) is { } folder)
                {
                    if (entries.Length == 1) NavigateTo(folder);
                    else await OpenLocationTabAsync(folder);
                    continue;
                }
                await Task.Run(() => Process.Start(new ProcessStartInfo(entry.FullPath) {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(entry.FullPath)! }));
                AppLog.Write("file-open", AppLog.DetailedLogging ? $"launch-dispatched path={entry.FullPath}" : "launch-dispatched");
            }
            catch (Exception ex) { AppLog.Write("file-open", $"failed path={entry.FullPath}", ex); OperationCenter.ReportFailure(UiText.Get("FileOpenFailed"), $"{entry.Name}: {UiText.ErrorMessage(ex.Message)}", ex); break; }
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
            AppLog.Write("portable-open", AppLog.DetailedLogging ? $"direct launched={launched} path={path}" : $"direct launched={launched}");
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
        if (_showingProperties) { _portablePropertiesWindow?.Activate(); return; }
        var paths = entries.Length == 0 ? new[] { parent } : entries.Select(item => item.FullPath).ToArray();
        if (paths.Any(string.IsNullOrWhiteSpace)) return;
        AppLog.Write("shell-properties", $"request pane={Name} selected={entries.Length} parent={parent} paths={System.Text.Json.JsonSerializer.Serialize(paths)}");
        _showingProperties = true;
        try
        {
            if (paths.All(PortableLocation.IsPortable)) await ShowPortablePropertiesAsync(entries, parent);
            else await ShellProperties.ShowAsync(paths, OwnerWindowHandle);
        }
        catch (Exception ex)
        {
            AppLog.Write("shell-properties", $"request-failed pane={Name} hr=0x{ex.HResult:X8}", ex);
            OperationCenter.ReportFailure(UiText.Get("PropertiesFailed"), UiText.ErrorMessage(ex.Message), ex);
        }
        finally { _showingProperties = false; }

    }
}
