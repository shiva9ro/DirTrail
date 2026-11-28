using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;
using Windows.Storage;

namespace DirTrail.Services;

internal sealed record PortableEntry(string Name, StorageFolder? Folder, StorageFile? File, string? DeviceId = null);

internal static class PortableDeviceService
{
    private const string DeviceModelProperty = "System.Devices.ModelName";
    internal static readonly IReadOnlyList<string> DeviceNameProperties = Array.AsReadOnly(new[] { DeviceModelProperty });
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> DeviceNames = new();
    internal static void RememberDeviceName(string id, string name) => DeviceNames[id] = name;
    internal static string GetDeviceDisplayName(DeviceInformation device)
    {
        device.Properties.TryGetValue(DeviceModelProperty, out var model);
        return ChooseDeviceDisplayName(device.Name, model as string);
    }
    internal static string ChooseDeviceDisplayName(string? name, string? model)
    {
        static bool IsGeneric(string? text) => string.IsNullOrWhiteSpace(text) ||
            text.Equals("MTP", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("MTP Device", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("MTP USB Device", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("MTP デバイス", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("MTP USB デバイス", StringComparison.OrdinalIgnoreCase);

        name = name?.Trim();
        model = model?.Trim();
        if (!IsGeneric(name)) return name!;
        if (!IsGeneric(model)) return model!;
        return UiText.Get("PortableDeviceDisplayName");
    }
    internal static string DisplayName(string path)
    {
        var parts = PortableLocation.Parts(path);
        return parts.Length == 0 ? "スマートフォン・携帯端末" : parts.Length == 1
            ? DeviceNames.TryGetValue(parts[0], out var name) ? name : "携帯端末" : parts[^1];
    }
    internal static string DisplayAddress(string path)
    {
        if (!PortableLocation.IsPortable(path)) return path;
        var parts = PortableLocation.Parts(path);
        if (parts.Length == 0) return DisplayName(path);
        return string.Join("\\", parts.Skip(1).Prepend(DisplayName(PortableLocation.Device(parts[0]))));
    }
    internal static string? ResolveDisplayAddress(string input)
    {
        string address = input.Trim().Trim('"');
        if (string.Equals(address, DisplayName(PortableLocation.Root), StringComparison.OrdinalIgnoreCase))
            return PortableLocation.Root;
        var parts = address.Split('\\', StringSplitOptions.None);
        var matchingDevices = DeviceNames.Where(device => string.Equals(device.Value, parts[0], StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matchingDevices.Length == 0) return null;
        if (matchingDevices.Length > 1) throw new ArgumentException(UiText.Get("PortableAddressAmbiguous"));
        string path = PortableLocation.Device(matchingDevices[0].Key);
        foreach (string part in parts.Skip(1))
        {
            if (part.Length == 0) continue;
            path = PortableLocation.Child(path, part);
        }
        if (!PortableLocation.IsValid(path)) throw new ArgumentException(UiText.Get("PortableAddressInvalid"));
        return path;
    }
    // Accessed only by the serialized portable-device worker.
    private static (string Path, StorageFolder Folder, long Expires)? _previewFolder;

    private static async Task<StorageFolder> ResolveFolderAsync(string path, CancellationToken token, bool preview = false)
    {
        token.ThrowIfCancellationRequested();
        if (preview && _previewFolder is { } cached && cached.Path == path && cached.Expires > Environment.TickCount64)
            return cached.Folder;
        var parts = PortableLocation.Parts(path);
        if (parts.Length == 0) throw new InvalidOperationException("端末を選択してください。");
        var folder = OpenDevice(parts[0]);
        int depth = 0;
        foreach (string name in parts.Skip(1))
        {
            token.ThrowIfCancellationRequested();
            MarkStage($"resolve-folder depth={++depth} name={name}");
            folder = await folder.GetFolderAsync(name).AsTask(token);
            MarkStage($"resolve-folder-returned depth={depth}");
        }
        if (preview) _previewFolder = (path, folder, Environment.TickCount64 + 10_000);
        return folder;
    }
    internal static async Task<(DirTrail.Models.FileItem[] Items, int Skipped)> ReadLocationAsync(string path, CancellationToken token, IProgress<PortableReadProgress>? progress = null, Action? heartbeat = null)
    {
        PortableEntry[] entries;
        int skipped = 0;
        if (path == PortableLocation.Root)
        {
            entries = await DevicesAsync(token);
            foreach (var entry in entries) DeviceNames[entry.DeviceId!] = entry.Name;
        }
        else return await PortableWpdReader.ReadAsync(path, token, progress, heartbeat ?? (() => { }));
        return (entries.Select(entry => new DirTrail.Models.FileItem {
            Name = entry.Name, FullPath = entry.DeviceId is { } id ? PortableLocation.Device(id) : PortableLocation.Child(path, entry.Name),
            IsDirectory = entry.File is null
        }).ToArray(), skipped);
    }
    internal static Task<byte[]?> GetThumbnailAsync(string path, uint size) => RunAsync(async () =>
    {
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var item = await ResolveItemAsync(path, CancellationToken.None, preview: true);
            if (item is not StorageFile file) return null;
            long resolveMs = timer.ElapsedMilliseconds;
            MarkStage("thumbnail-request");
            using var thumbnail = await file.GetThumbnailAsync(
                Windows.Storage.FileProperties.ThumbnailMode.SingleItem, size,
                Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail);
            MarkStage("thumbnail-returned");
            if (AppLog.DetailedLogging)
                AppLog.Write("portable-thumbnail", $"resolveMs={resolveMs} thumbnailMs={timer.ElapsedMilliseconds - resolveMs} size={thumbnail?.Size ?? 0} path={path}");
            if (thumbnail is null || thumbnail.Type != Windows.Storage.FileProperties.ThumbnailType.Image ||
                thumbnail.Size == 0 || thumbnail.Size > 512 * 1024) return null;
            using var stream = thumbnail.AsStreamForRead();
            var data = await ReadPreviewBytesAsync(stream, 512 * 1024, CancellationToken.None);
            return data.Truncated ? null : data.Bytes;
        }
        catch (Exception ex) { _previewFolder = null; AppLog.Write("portable-thumbnail", $"failed path={path}", ex); throw; }
    }, CancellationToken.None, waitForPrevious: true);

    internal static Task<StorageFile> GetFileAsync(string path, CancellationToken token) => RunAsync(async () =>
    {
        MarkStage("resolve-file");
        var item = await ResolveItemAsync(path, token);
        token.ThrowIfCancellationRequested();
        return item as StorageFile ?? throw new InvalidOperationException("ファイルを選択してください。");
    }, token, waitForPrevious: true);

    internal static Task<(string Name, StorageFile? File)[]> GetDragEntriesAsync(string[] paths, CancellationToken token) => RunAsync(async () =>
    {
        var entries = new List<(string Name, StorageFile? File)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        async Task AddAsync(IStorageItem item, string name)
        {
            token.ThrowIfCancellationRequested();
            if (name.Length >= 260 || entries.Count >= 4096 || !names.Add(name))
                throw new IOException("ドラッグする項目の名前または件数が Windows の仮想ファイル形式に収まりません。");
            entries.Add((name, item as StorageFile));
            if (item is not StorageFolder folder) return;
            for (uint offset = 0; ; offset += 100)
            {
                var page = await folder.GetItemsAsync(offset, 100).AsTask(token);
                foreach (var child in page) await AddAsync(child, Path.Combine(name, child.Name));
                if (page.Count < 100) break;
            }
        }
        foreach (var path in paths)
        {
            var item = await ResolveItemAsync(path, token, preview: true);
            await AddAsync(item, item.Name);
        }
        return entries.ToArray();
    }, token, waitForPrevious: true);

    internal static Task<byte[]> ReadRenderInputAsync(string path, int limit, CancellationToken token) => RunAsync(async () =>
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        MarkStage("preview-resolve");
        if (await ResolveItemAsync(path, token, preview: true) is not StorageFile file)
            throw new InvalidOperationException("ファイルを選択してください。");
        long resolveMs = timer.ElapsedMilliseconds;
        MarkStage("preview-read");
        using var input = await file.OpenReadAsync();
        ulong size = input.Size;
        if (size > (ulong)limit) throw new IOException(UiText.Get("PreviewSizeLimit"));
        using var stream = input.AsStreamForRead(256 * 1024);
        byte[] bytes;
        if (size > 0)
        {
            bytes = new byte[(int)size];
            for (int offset = 0; offset < bytes.Length;)
            {
                int count = Math.Min(256 * 1024, bytes.Length - offset);
                await stream.ReadExactlyAsync(bytes.AsMemory(offset, count), token);
                offset += count;
            }
        }
        else
        {
            var data = await ReadPreviewBytesAsync(stream, limit, token);
            if (data.Truncated) throw new IOException(UiText.Get("PreviewSizeLimit"));
            bytes = data.Bytes;
        }
        AppLog.Write("portable-preview", $"input bytes={bytes.Length} resolveMs={resolveMs} readMs={timer.ElapsedMilliseconds - resolveMs} path={path}");
        return bytes;
    }, token, waitForPrevious: true);

    internal static async Task<(byte[] Bytes, bool Truncated)> ReadPreviewBytesAsync(System.IO.Stream stream, int limit, CancellationToken token)
    {
        if (limit < 1) throw new ArgumentOutOfRangeException(nameof(limit));
        using var buffer = new System.IO.MemoryStream();
        var block = new byte[65536];
        while (buffer.Length <= limit)
        {
            token.ThrowIfCancellationRequested();
            int count = await stream.ReadAsync(block.AsMemory(0, (int)Math.Min(block.Length, limit + 1L - buffer.Length)), token).ConfigureAwait(false);
            if (count == 0) break;
            buffer.Write(block, 0, count);
        }
        bool truncated = buffer.Length > limit;
        if (truncated) buffer.SetLength(limit);
        return (buffer.ToArray(), truncated);
    }

    // Keep the copy after launching: external viewers may continue reading it.
    // The OS temporary directory owns cleanup; edited copies are never written back to the phone.
    internal static Task<string> PrepareOpenAsync(string path, CancellationToken token) => RunAsync(async () =>
    {
        var item = await ResolveItemAsync(path, token);
        if (item is not StorageFile file) throw new InvalidOperationException("ファイルを選択してください。");
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DirTrail", "PortableOpen", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        await CopyAsync(new[] { new PortableEntry(file.Name, null, file) }, directory, token);
        string localPath = System.IO.Path.Combine(directory, file.Name);
        if (!System.IO.File.Exists(localPath)) throw new System.IO.IOException("一時コピーを確認できませんでした。");
        return localPath;
    }, token, waitForPrevious: true);

    internal static Task CopyPathsAsync(string[] paths, string destination, CancellationToken token) => RunAsync(async () =>
    {
        bool toDevice = PortableLocation.IsPortable(destination);
        if (toDevice && !PortableLocation.CanWriteTo(destination)) throw new InvalidOperationException("端末のストレージ内のコピー先を選択してください。");
        var entries = new List<PortableEntry>();
        foreach (string path in paths)
        {
            if (!PortableLocation.IsPortable(path))
            {
                if (!toDevice) throw new InvalidOperationException("通常ファイルのコピー経路を使用してください。");
                var attributes = System.IO.File.GetAttributes(path);
                if ((attributes & System.IO.FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("リンクは端末にコピーできません。");
                IStorageItem source = (attributes & System.IO.FileAttributes.Directory) != 0
                    ? await StorageFolder.GetFolderFromPathAsync(path).AsTask(token)
                    : await StorageFile.GetFileFromPathAsync(path).AsTask(token);
                entries.Add(new(source.Name, source as StorageFolder, source as StorageFile));
                continue;
            }
            if (toDevice) throw new InvalidOperationException("端末間のコピーは、一度PCにコピーしてから実行してください。");
            var parts = PortableLocation.Parts(path);
            if (parts.Length < 2) throw new InvalidOperationException("端末内の項目を選択してください。");
            var folder = await ResolveFolderAsync(PortableLocation.Parent(path)!, token);
            var item = await folder.GetItemAsync(parts[^1]).AsTask(token);
            entries.Add(new(item.Name, item as StorageFolder, item as StorageFile));
        }
        await CopyAsync(entries.ToArray(), destination, token);
        return true;
    }, token, waitForPrevious: true);
    private static async Task<IStorageItem> ResolveItemAsync(string path, CancellationToken token, bool preview = false)
    {
        if (!PortableLocation.CanModify(path)) throw new InvalidOperationException("端末やストレージ自体は変更できません。");
        var folder = await ResolveFolderAsync(PortableLocation.Parent(path)!, token, preview);
        try { return await folder.GetItemAsync(PortableLocation.Parts(path)[^1]).AsTask(token); }
        catch when (preview) { _previewFolder = null; throw; }
    }
    internal static Task RenameAsync(string path, string name, CancellationToken token) => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("ファイル名が不正です。");
        var item = await ResolveItemAsync(path, token);
        var status = OperationCenter.Begin("端末内の名前変更", new[] { path }, name);
        try
        {
            OperationCenter.Start(status);
            await item.RenameAsync(name, NameCollisionOption.FailIfExists).AsTask(token);
            OperationCenter.Complete(status, true);
        }
        catch (Exception ex) { OperationCenter.CompleteFailure(status, ex); AppLog.Write("portable-device", "rename failed", ex); throw; }
        return true;
    }, token);
    internal static Task DeleteAsync(string[] paths, CancellationToken token) => RunAsync(async () =>
    {
        if (paths.Length == 0 || paths.Any(path => !PortableLocation.CanModify(path))) throw new InvalidOperationException("削除できない項目が含まれています。");
        var items = new List<IStorageItem>();
        foreach (string path in paths) items.Add(await ResolveItemAsync(path, token));
        var status = OperationCenter.Begin("端末から完全削除", paths, null);
        try
        {
            OperationCenter.Start(status);
            for (int i = 0; i < items.Count; i++)
            {
                OperationCenter.Progress(status, (uint)items.Count, (uint)i);
                await items[i].DeleteAsync(StorageDeleteOption.PermanentDelete).AsTask(token);
                OperationCenter.ItemCompleted(status);
            }
            OperationCenter.Complete(status, true);
        }
        catch (Exception ex) { OperationCenter.CompleteFailure(status, ex, UiText.Get("PartialDeleteWarning") + UiText.ErrorMessage(ex.Message)); AppLog.Write("portable-device", "delete failed (may be partial)", ex); throw; }
        return true;
    }, token);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static long _operationId, _stageStarted;
    private static string _stage = "idle";
    internal static void MarkStage(string stage, bool detail = false)
    {
        Volatile.Write(ref _stage, stage);
        Interlocked.Exchange(ref _stageStarted, System.Diagnostics.Stopwatch.GetTimestamp());
        if (!detail || AppLog.DetailedLogging) AppLog.Write("portable-work", $"id={Interlocked.Read(ref _operationId)} stage={stage}");
    }
    private static string ActiveStage() => $"id={Interlocked.Read(ref _operationId)} stage={Volatile.Read(ref _stage)} stageElapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _stageStarted)).TotalMilliseconds:0}";
    // A caller timeout must not allow overlapping native mutations.
    internal static async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken token, bool waitForPrevious = false)
    {
        token.ThrowIfCancellationRequested();
        if (!Gate.Wait(0))
        {
            AppLog.Write("portable-work", "waiting " + ActiveStage());
            if (!waitForPrevious || !await Gate.WaitAsync(TimeSpan.FromSeconds(5), token))
                throw new InvalidOperationException("前の端末処理の終了を待っています。少し待ってから再試行してください。");
        }
        long id = Interlocked.Increment(ref _operationId);
        MarkStage("worker-queued");
        var task = Task.Run(async () =>
        {
            try { MarkStage("worker-start"); return await work(); }
            finally { MarkStage("worker-ended"); Gate.Release(); }
        });
        _ = task.ContinueWith(done => { _ = done.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        try { return await task.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            AppLog.Write("portable-work", $"wait-canceled requestId={id} nativeTaskCompleted={task.IsCompleted} active={ActiveStage()}");
            throw;
        }
    }
    internal static async Task<PortableEntry[]> DevicesAsync(CancellationToken token)
    {
        MarkStage("device-selector");
        string selector = StorageDevice.GetDeviceSelector();
        MarkStage("device-enumeration");
        var devices = await DeviceInformation.FindAllAsync(selector, DeviceNameProperties).AsTask(token);
        MarkStage("device-enumeration-returned");
        // Opening a device is deferred until selected.
        return devices.Where(device => !PortableLocation.IsMountedVolumeDevice(device.Id))
            .Select(device => new PortableEntry(GetDeviceDisplayName(device), null, null, device.Id)).ToArray();
    }
    internal static StorageFolder OpenDevice(string id)
    {
        MarkStage("device-open FromId");
        var root = StorageDevice.FromId(id);
        MarkStage("device-root-path");
        if (root.Path.Length >= 2 && root.Path[1] == ':')
            throw new InvalidOperationException("ドライブ文字のある機器は、左側のPCから開いてください。");
        return root;
    }
    internal static async Task CopyAsync(PortableEntry[] entries, string destination, CancellationToken token)
    {
        var status = OperationCenter.Begin(PortableLocation.IsPortable(destination) ? "端末へコピー" : "端末からコピー", entries.Select(entry => entry.Name).ToArray(), destination);
        try
        {
            OperationCenter.Start(status);
            var target = PortableLocation.IsPortable(destination) ? await ResolveFolderAsync(destination, token) : await StorageFolder.GetFolderFromPathAsync(destination).AsTask(token);
            for (int i = 0; i < entries.Length; i++)
            {
                OperationCenter.Progress(status, (uint)entries.Length, (uint)i);
                await CopyEntry(entries[i], target, token);
                OperationCenter.ItemCompleted(status);
            }
            OperationCenter.Complete(status, true);
        }
        catch (OperationCanceledException) { OperationCenter.Complete(status, false); throw; }
        catch (Exception ex) { OperationCenter.CompleteFailure(status, ex, UiText.Get("PartialCopyWarning") + UiText.ErrorMessage(ex.Message)); throw; }
    }
    private static async Task CopyEntry(PortableEntry entry, StorageFolder target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IStorageItem? source = (IStorageItem?)entry.File ?? entry.Folder;
        if (source is not null && (source.Attributes & Windows.Storage.FileAttributes.LocallyIncomplete) != 0)
            throw new InvalidOperationException("未取得のファイルは、PCにダウンロードしてからコピーしてください。");
        // Do not follow local junctions into an unbounded or unrelated directory tree.
        if (source is not null && ((source.Path.Length > 2 && source.Path[1] == ':') || source.Path.StartsWith(@"\\") && !source.Path.StartsWith(@"\\?\")) &&
            (System.IO.File.GetAttributes(source.Path) & System.IO.FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("リンクは端末にコピーできません。");
        if (entry.File is { } file)
            await file.CopyAsync(target, file.Name, NameCollisionOption.GenerateUniqueName).AsTask(token);
        else if (entry.Folder is { } folder)
        {
            var destination = await target.CreateFolderAsync(folder.Name, CreationCollisionOption.GenerateUniqueName).AsTask(token);
            for (uint offset = 0; ; offset += 100)
            {
                var page = await folder.GetItemsAsync(offset, 100).AsTask(token);
                foreach (var item in page)
                    await CopyEntry(new(item.Name, item as StorageFolder, item as StorageFile), destination, token);
                if (page.Count < 100) break;
            }
        }
        else throw new InvalidOperationException("端末そのものではなく、中のファイルまたはフォルダーを選択してください。");
    }
}
