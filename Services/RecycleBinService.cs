using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using RecycleEntry = DirTrail.Models.FileItem.RecycleData;

namespace DirTrail.Services;

public static partial class ShellCopyService
{
    static partial void CheckRecyclingDisabled(string path, ref bool disabled)
        => disabled = RecycleBinService.HasVolumeWithRecyclingDisabled(new[] { path });

    internal static bool DeleteRecycleItems(byte[][] itemIds, IntPtr owner, Guid status)
    {
        var type = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!;
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        var items = new List<IntPtr>();
        var sink = new CopySink(Array.Empty<string>(), null, status);
        IntPtr progress = IntPtr.Zero;
        uint cookie = 0;
        bool advised = false;
        try
        {
            operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(SilentProgress | NoConfirmation | 0x0400u); // FOF_NOERRORUI
            foreach (byte[] id in itemIds)
            {
                IntPtr pidl = Marshal.AllocCoTaskMem(id.Length);
                try
                {
                    Marshal.Copy(id, 0, pidl, id.Length);
                    var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    Marshal.ThrowExceptionForHR(SHCreateItemFromIDList(pidl, ref iid, out IntPtr item));
                    items.Add(item);
                    operation.DeleteItem(item, IntPtr.Zero);
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            if (OperationCenter.IsCancellationRequested(status)) return false;
            progress = Marshal.GetComInterfaceForObject(sink, typeof(ICopyProgress));
            operation.Advise(progress, out cookie);
            advised = true;
            int hr = operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (OperationCenter.IsCancellationRequested(status)) return false;
            Marshal.ThrowExceptionForHR(hr);
            return !aborted;
        }
        finally
        {
            if (advised)
                try { operation.Unadvise(cookie); } catch (COMException) { }
            Marshal.FinalReleaseComObject(operation);
            if (progress != IntPtr.Zero) Marshal.Release(progress);
            foreach (IntPtr item in items) Marshal.Release(item);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid iid, out IntPtr item);
}

internal static class RecycleBinService
{
    private const string VolumeSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";

    internal static bool HasVolumeWithRecyclingDisabled(string[] paths)
    {
        using var settings = Registry.CurrentUser.OpenSubKey(VolumeSettingsPath);
        if (settings is null) return false;

        var disabledVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in settings.GetSubKeyNames())
        {
            using var volume = settings.OpenSubKey(name);
            if (volume?.GetValue("NukeOnDelete") is int value && value == 1)
                disabledVolumes.Add(@"\\?\Volume" + name + @"\");
        }
        if (disabledVolumes.Count == 0) return false;

        var mountPoint = new StringBuilder(32768);
        var volumePath = new StringBuilder(50);
        return paths.Any(path =>
            GetVolumePathNameW(path, mountPoint, (uint)mountPoint.Capacity) &&
            GetVolumeNameForVolumeMountPointW(mountPoint.ToString(), volumePath, (uint)volumePath.Capacity) &&
            disabledVolumes.Contains(volumePath.ToString()));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volumePath, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, uint length);

    // Only value data crosses the STA boundary. Do not treat $Recycle.Bin paths as ordinary files.
    internal static Task<RecycleEntry[]> ReadAsync() => ShellWorkLimits.SubmenuQueryAsync(() =>
    {
        object? shell = null, folder = null, items = null;
        var result = new List<RecycleEntry>();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace(10);
            if (folder is null) throw new InvalidOperationException("ごみ箱を開けませんでした。");
            items = ((dynamic)folder).Items();
            int count = ((dynamic)items).Count;
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                IntPtr pidl = IntPtr.Zero;
                try
                {
                    item = ((dynamic)items).Item(i);
                    Marshal.ThrowExceptionForHR(SHGetIDListFromObject(item!, out pidl));
                    if (pidl == IntPtr.Zero) throw new InvalidOperationException("ごみ箱の項目を識別できませんでした。");
                    var itemId = new byte[ILGetSize(pidl)];
                    Marshal.Copy(pidl, itemId, 0, itemId.Length);
                    string name = ((dynamic)item!).Name;
                    object? original = ((dynamic)item).ExtendedProperty("System.Recycle.DeletedFrom");
                    object? deleted = ((dynamic)item).ExtendedProperty("System.Recycle.DateDeleted");
                    string path = ReadFileSystemPath(pidl) ?? ((string?)((dynamic)item).Path ?? "");
                    string type = ((dynamic)item).Type;
                    object? size = ((dynamic)item).ExtendedProperty("System.Size");
                    bool isFolder = ((dynamic)item).IsFolder;
                    result.Add(new(name, Convert.ToString(original) ?? "", deleted is DateTime date ? date : null, itemId,
                        path, type, size is null ? null : Convert.ToInt64(size), isFolder,
                        ReadDate(item, "System.DateCreated"), ReadDate(item, "System.DateModified")));
                }
                finally
                {
                    if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
                    Release(item);
                }
            }
            return result.ToArray();
        }
        finally { Release(items); Release(folder); Release(shell); }
    });
    private static DateTime ReadDate(object item, string property)
        => ((dynamic)item).ExtendedProperty(property) is DateTime date ? date : default;
    internal static async Task RestoreDeletedAsync(string recyclePath, IntPtr owner)
    {
        string id = Guid.NewGuid().ToString("N")[..8];
        AppLog.Write("recycle-restore", $"id={id} stage=lookup origin=undo-delete source=\"{recyclePath}\"");
        if (!Path.IsPathFullyQualified(recyclePath))
            throw new IOException("削除時にごみ箱の項目を特定できませんでした。");
        var matches = (await ReadAsync().ConfigureAwait(false))
            .Where(item => string.Equals(item.RecyclePath, recyclePath, StringComparison.OrdinalIgnoreCase)).ToArray();
        AppLog.Write("recycle-restore", $"id={id} stage=lookup-result matches={matches.Length}");
        if (matches.Length != 1) throw new IOException("削除した項目をごみ箱で特定できませんでした。");
        await InvokeAsync(matches, true, owner, "undo-delete", id).ConfigureAwait(false);
    }
    private static string? ReadFileSystemPath(IntPtr pidl)
    {
        int hr = SHGetNameFromIDList(pidl, 0x80058000, out IntPtr name);
        try { return hr < 0 ? null : Marshal.PtrToStringUni(name); }
        finally { Marshal.FreeCoTaskMem(name); }
    }
    internal static async Task InvokeAsync(RecycleEntry[] entries, bool restore, IntPtr owner,
        string origin = "recycle-pane", string? traceId = null)
    {
        var itemIds = entries.Select(entry => entry.ItemId).ToArray();
        if (!restore)
        {
            await ConfirmRecycleOperationAsync("削除",
                new("PermanentDeletePrompt", "PermanentDelete", entries.Select(entry => entry.Name).ToArray(),
                    Items: entries.Select(entry => new OperationPromptItem(entry.RecyclePath, IsFolder: entry.IsFolder,
                        DisplayName: entry.Name, Location: entry.OriginalLocation)).ToArray()),
                status => ShellCopyService.DeleteRecycleItems(itemIds, owner, status), canCancel: true).ConfigureAwait(false);
            return;
        }

        string id = traceId ?? Guid.NewGuid().ToString("N")[..8];
        void LogPaths(string stage)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                string? expectedPath = Path.IsPathFullyQualified(entry.OriginalLocation)
                    && !string.IsNullOrEmpty(entry.Name) && !Path.IsPathRooted(entry.Name)
                    ? Path.Combine(entry.OriginalLocation, entry.Name) : null;
                string? internalName = Path.GetFileName(entry.RecyclePath);
                string? internalDestination = expectedPath is not null && !string.IsNullOrEmpty(internalName)
                    ? Path.Combine(entry.OriginalLocation, internalName) : null;
                AppLog.Write("recycle-restore",
                    $"id={id} stage={stage} origin={origin} item={i + 1}/{entries.Length} name=\"{entry.Name}\" deleted={entry.DeletedDate:O} size={entry.Size} " +
                    $"source=\"{entry.RecyclePath}\" sourceState={DescribePath(entry.RecyclePath)} " +
                    $"expected=\"{expectedPath}\" expectedState={DescribePath(expectedPath)} " +
                    $"internalDestination=\"{internalDestination}\" internalDestinationState={DescribePath(internalDestination)}");
            }
        }

        await Task.Run(() => LogPaths("before")).ConfigureAwait(false);
        try { await LegacyContextMenu.InvokeRecycleItemsAsync(itemIds, "undelete", owner, id).ConfigureAwait(false); }
        catch (Exception ex)
        {
            AppLog.Write("recycle-restore", $"id={id} stage=shell-failed", ex);
            throw;
        }
        finally { await Task.Run(() => LogPaths("after")).ConfigureAwait(false); }
    }

    private static string DescribePath(string? path)
    {
        if (path is null || !Path.IsPathFullyQualified(path)) return "unknown";
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) return "directory";
            var file = new FileInfo(path);
            return $"file(bytes={file.Length},createdUtc={file.CreationTimeUtc:O},modifiedUtc={file.LastWriteTimeUtc:O})";
        }
        catch (FileNotFoundException) { return "missing"; }
        catch (DirectoryNotFoundException) { return "missing"; }
        catch (Exception ex) { return $"unavailable(0x{ex.HResult:X8})"; }
    }
    internal static Task EmptyAsync(IntPtr owner) => ConfirmRecycleOperationAsync("削除",
        new("EmptyRecycleBinPrompt", "EmptyRecycleBin", Array.Empty<string>()), _ =>
        {
            Marshal.ThrowExceptionForHR(SHEmptyRecycleBin(owner, null, 0x7)); // No native confirmation, progress or sound.
            return true;
        }, canCancel: false);

    private static async Task ConfirmRecycleOperationAsync(string title, OperationPrompt prompt,
        Func<Guid, bool> action, bool canCancel)
    {
        Guid status = OperationCenter.Begin(title, prompt.Paths, null, canCancel);
        try
        {
            OperationCenter.Start(status);
            bool approved = await Task.Run(() => OperationCenter.Confirm(status, prompt) == OperationDecision.Proceed)
                .ConfigureAwait(false);
            bool success = approved && await ShellWorkLimits.CommandAsync(() =>
            {
                if (OperationCenter.IsCancellationRequested(status)) return false;
                OperationCenter.Progress(status, 0, 0);
                return action(status);
            }).ConfigureAwait(false);
            OperationCenter.Complete(status, success);
        }
        catch (Exception ex)
        {
            OperationCenter.Complete(status, false, ex.Message);
            throw;
        }
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    [DllImport("shell32.dll")] private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object value, out IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int ILGetSize(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint kind, out IntPtr name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr owner, string? root, uint flags);
}
