using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal void AddSidebarCommands(MenuFlyout menu, string path)
    {
        bool portable = PortableLocation.IsPortable(path);
        if (!portable && !Path.IsPathFullyQualified(path)) return;
        var entry = new FileItem { FullPath = path, Name = portable ? PortableDeviceService.DisplayName(path)
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), IsDirectory = true };
        var entries = new[] { entry };
        bool server = !portable && NetworkShares.IsServer(path);
        bool root = !portable && string.Equals(Path.TrimEndingDirectorySeparator(path),
            Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path) ?? ""), StringComparison.OrdinalIgnoreCase);
        void Add(string key, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = UiText.Get(key), IsEnabled = enabled };
            item.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("CommandFailed"), UiText.ErrorMessage(ex.Message), ex); }
            };
            menu.Items.Add(item);
        }
        Add("MenuTab", () => OpenLocationTabAsync(path), !_copyInProgress);
        Add("SidebarOpenOtherPane", () => { OtherPane?.NavigateTo(path); return Task.CompletedTask; }, OtherPane is not null);
        Add("MenuPath", () => CopyPathsAsync(false, entries));
        if (!portable)
            Add("SidebarOpenExplorer", () => {
                ExplorerTakeover.AllowExplicitExplorerLaunch();
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                start.ArgumentList.Add(path); Process.Start(start); return Task.CompletedTask;
            });
        Add("Properties", () => ShowPropertiesAsync(entries, path));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Copy", () => SetClipboardAsync(false, entries), !root && !server);
        if (!portable && !server) AddSearchExtensions(menu, entries, sidebar: true);
    }
}
