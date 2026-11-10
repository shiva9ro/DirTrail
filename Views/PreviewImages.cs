using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DirTrail.Views;

internal static class PreviewImages
{
    // UI-thread use only. The byte cache owns the key lifetime. Sharing the
    // decoded image avoids a PNG decode and a bitmap allocation for every row.
    private static readonly ConditionalWeakTable<byte[], Task<BitmapImage>> Images = new();
    public static async Task<BitmapImage> GetAsync(byte[] bytes)
    {
        var task = Images.GetValue(bytes, DecodeAsync);
        try { return await task; }
        catch
        {
            // A transient decode failure must not poison every later row sharing these bytes.
            if (Images.TryGetValue(bytes, out var current) && ReferenceEquals(current, task)) Images.Remove(bytes);
            throw;
        }
    }
    private static async Task<BitmapImage> DecodeAsync(byte[] bytes)
    {
        var bitmap = new BitmapImage();
        using var stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }
}
