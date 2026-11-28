using System;
using System.Linq;
using DirTrail.Services;
using Microsoft.UI.Xaml.Controls;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;

namespace DirTrail.Views;
public sealed partial class FolderTree
{
    private DeviceWatcher? _portableWatcher;
    private void StartPortableWatcher()
    {
        if (_portableWatcher is not null) return;
        try
        {
            var watcher = DeviceInformation.CreateWatcher(StorageDevice.GetDeviceSelector(), PortableDeviceService.DeviceNameProperties);
            _portableWatcher = watcher;
            watcher.Added += (_, device) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_portableWatcher != watcher) return;
                if (PortableLocation.IsMountedVolumeDevice(device.Id)) return;
                SetPortableNode(device.Id, PortableDeviceService.GetDeviceDisplayName(device));
            });
            watcher.Removed += (_, device) =>
            {
                if (_portableWatcher != watcher) return;
                PortableWpdReader.ForgetDevice(device.Id);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_portableWatcher == watcher) SetPortableNode(device.Id, null);
                });
            };
            // Required DeviceWatcher subscription; names are supplied by Added on each connection.
            watcher.Updated += (_, _) => { };
            watcher.Start();
        }
        catch (Exception ex) { _portableWatcher = null; AppLog.Write("portable-devices", "watcher start failed", ex); }
    }
    private void StopPortableWatcher()
    {
        var watcher = _portableWatcher;
        _portableWatcher = null;
        if (watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
        foreach (var state in new[] { _left, _right })
            for (int i = state.Pc.Children.Count - 1; i >= 0; i--)
                if (state.Pc.Children[i].Content is FolderEntry { Kind: "portable" }) state.Pc.Children.RemoveAt(i);
    }
    private void SetPortableNode(string id, string? name)
    {
        string path = PortableLocation.Device(id);
        if (name is not null) PortableDeviceService.RememberDeviceName(id, name);
        bool suppressed = _suppressSelection;
        _suppressSelection = true;
        try
        {
            foreach (var state in new[] { _left, _right })
            {
                var node = state.Pc.Children.FirstOrDefault(n => n.Content is FolderEntry { Kind: "portable" } e && e.Path == path);
                if (name is null) { if (node is not null) state.Pc.Children.Remove(node); }
                else if (node is not null) node.Content = new FolderEntry(name, path, "portable");
                else state.Pc.Children.Add(new TreeViewNode { Content = new FolderEntry(name, path, "portable") });
            }
        }
        finally { _suppressSelection = suppressed; }
    }
}
