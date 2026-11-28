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
    public static bool IsEligible(FileItem item) => !item.IsDirectory && item.Size > 0 && item.Size <= 100 * 1024 * 1024 &&
        !item.FullPath.StartsWith(@"\\", StringComparison.Ordinal) &&
        (item.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint | (FileAttributes)0x400000)) == 0 &&
        Path.GetExtension(item.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".heic";

    public static Task<byte[]?> GetAsync(FileItem item, CancellationToken token, int requestedSize = 96, bool retryFailed = false)
    {
        if (!IsEligible(item)) return Task.FromResult<byte[]?>(null);
        int size = Math.Clamp(requestedSize, 16, 256);
        string key = $"{item.FullPath.ToUpperInvariant()}|{item.Size}|{item.Modified.Ticks}|{size}";
        return Cache.GetAsync(key, () => LoadAsync(item.FullPath, (uint)size), token, retryFailed);
    }

    private static async Task<byte[]?> LoadAsync(string path, uint size)
    {
        // Mapped network drives also stay on the instant icon path.
        if (GetDriveType(Path.GetPathRoot(path)!) == 4) return null;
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
