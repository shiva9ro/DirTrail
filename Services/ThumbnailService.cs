using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using FileAttributes = System.IO.FileAttributes;

namespace DirTrail.Services;

internal static class ThumbnailService
{
    private static readonly PreviewCache Cache = new();
    // A slow network provider must never occupy a local thumbnail worker.
    private static readonly PreviewCache NetworkCache = new(workers: 1);
    // Some devices omit metadata. Keep a short cache scoped to the live WPD session.
    private static readonly PreviewCache PortableCache = new(workers: 1, lifetime: TimeSpan.FromSeconds(30));
    internal static bool IsPortableEligible(FileItem item) => item.IsPortable && !item.IsDirectory &&
        Path.GetExtension(item.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".heic" or ".heif" or ".avif" or ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".wmv";
    internal static async Task<byte[]?> GetPortableAsync(FileItem item, CancellationToken token)
    {
        if (!IsPortableEligible(item) || item.WpdObject is not { } reference || !PortableWpdReader.IsCurrent(reference))
            return null;
        string key = $"{reference.SessionId}|{reference.ObjectId}|{item.Size}|{item.Modified.Ticks}|{item.FullPath}";
        var bytes = await PortableCache.GetAsync(key,
            () => PortableDeviceService.RunAsync(() => PortableWpdReader.ReadThumbnailAsync(reference),
                CancellationToken.None, waitForPrevious: true), token);
        return PortableWpdReader.IsCurrent(reference) && item.WpdObject == reference ? bytes : null;
    }
    private static bool IsUncPath(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
        (path.StartsWith(@"\\", StringComparison.Ordinal) &&
         !path.StartsWith(@"\\?\", StringComparison.Ordinal) &&
         !path.StartsWith(@"\\.\", StringComparison.Ordinal));

    public static bool IsEligible(FileItem item, bool allowNetwork = false) => !item.IsDirectory && item.Size > 0 && item.Size <= 100 * 1024 * 1024 &&
        (!item.FullPath.StartsWith(@"\\", StringComparison.Ordinal) || (allowNetwork && IsUncPath(item.FullPath))) &&
        (item.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint | (FileAttributes)0x400000)) == 0 &&
        Path.GetExtension(item.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".heic";

    // Drive classification stays off the UI thread. Recheck mapped drive letters rather
    // than retaining a permanent classification after a drive is disconnected/remapped.
    internal static Task<bool> IsNetworkPathAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsUncPath(path)) return Task.FromResult(true);
        return Task.Run(() => Path.GetPathRoot(path) is { } root && GetDriveType(root) == 4, token);
    }

    public static async Task<byte[]?> GetAsync(FileItem item, CancellationToken token, int requestedSize = 96,
        bool retryFailed = false, bool allowNetwork = false)
    {
        if (!IsEligible(item, allowNetwork)) return null;
        bool isNetwork = await IsNetworkPathAsync(item.FullPath, token).ConfigureAwait(false);
        return await GetClassifiedAsync(item, token, requestedSize, retryFailed, allowNetwork, isNetwork).ConfigureAwait(false);
    }

    // The view classifies once so it can apply viewport cancellation before requesting I/O.
    internal static Task<byte[]?> GetClassifiedAsync(FileItem item, CancellationToken token, int requestedSize,
        bool retryFailed, bool allowNetwork, bool isNetwork)
    {
        token.ThrowIfCancellationRequested();
        string path = item.FullPath;
        isNetwork |= IsUncPath(path);
        if (!IsEligible(item, allowNetwork) || (isNetwork && !allowNetwork))
            return Task.FromResult<byte[]?>(null);
        int size = Math.Clamp(requestedSize, 16, 256);
        string key = $"{path.ToUpperInvariant()}|{item.Size}|{item.Modified.Ticks}|{size}";
        var cache = isNetwork ? NetworkCache : Cache;
        // Honor the negative-cache cooldown on network failures; recycling rows
        // should not repeatedly reopen an inaccessible share.
        return cache.GetAsync(key, () => LoadAsync(path, (uint)size), token, retryFailed && !isNetwork);
    }

    private static async Task<byte[]?> LoadAsync(string path, uint size)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        // PicturesView crops to a wide aspect ratio before XAML ever sees the image.
        // SingleItem preserves the original ratio; both cache and generation must use it.
        using var cached = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.ReturnOnlyIfCached | ThumbnailOptions.ResizeThumbnail);
        if (cached is not null && cached.Type == ThumbnailType.Image) return await ReadAsync(cached);
        using var generated = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.ResizeThumbnail);
        return generated is not null && generated.Type == ThumbnailType.Image ? await ReadAsync(generated) : null;
    }

    private static async Task<byte[]?> ReadAsync(StorageItemThumbnail thumbnail)
    {
        if (thumbnail.Size == 0 || thumbnail.Size > 512 * 1024) return null;
        using var reader = new DataReader(thumbnail);
        var bytes = new byte[(int)thumbnail.Size];
        if (await reader.LoadAsync((uint)bytes.Length) != bytes.Length) return null;
        reader.ReadBytes(bytes);
        return bytes;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string root);
}
