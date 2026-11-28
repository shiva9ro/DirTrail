using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using DirTrail.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DirTrail.Services;

internal static class ShellIconService
{
    // Type icons and per-item icons have separate budgets and workers. Slow custom
    // handlers must not prevent ordinary type icons from appearing in either pane.
    private static readonly PreviewCache Types = new(workers: 1, capacity: 192, maximumBytes: 8 * 1024 * 1024);
    private static readonly PreviewCache Items = new(workers: 1, capacity: 128, maximumBytes: 8 * 1024 * 1024);
    private static readonly int[] Sizes = { 16, 24, 32, 48, 64, 96, 128, 256 };

    internal static int PixelSize(double logicalSize, double scale)
    {
        double requested = logicalSize * scale;
        foreach (int size in Sizes)
            if (size >= requested) return size;
        return 256;
    }

    internal static bool NeedsIndividualIcon(FileItem item) => item.Name != ".." && (item.IsDirectory ||
        Path.GetExtension(item.Name).ToLowerInvariant() is ".exe" or ".bat" or ".cmd" or ".ahk" or
        ".lnk" or ".url" or ".ico" or ".cur" or ".ani" or ".scr" or ".msc" or ".appref-ms");

    private static string TypeKey(string extension, bool folder, int size) => $"{(folder ? "folder" : extension.ToLowerInvariant())}|{size}";
    internal static string TypeKey(FileItem item, int size) => TypeKey(item.Extension, item.IsDirectory, size);

    public static Task<byte[]?> GetTypeAsync(FileItem item, int size, CancellationToken token, bool retryFailed = false)
        => GetTypeAsync(item.Extension, item.IsDirectory, size, token, retryFailed);

    internal static Task<byte[]?> GetTypeAsync(string extension, bool folder, int size, CancellationToken token, bool retryFailed = false)
    {
        string key = TypeKey(extension, folder, size);
        return Types.GetAsync(key, () => ExtractAsync(folder ? "folder" : "file" + extension, folder, size, true), token, retryFailed);
    }

    public static Task<byte[]?> GetIndividualAsync(FileItem item, int size, CancellationToken token, bool retryFailed = false)
    {
        if (!NeedsIndividualIcon(item) || item.FullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            (item.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint | (FileAttributes)0x400000)) != 0)
            return Task.FromResult<byte[]?>(null);
        // Include metadata to invalidate renamed/replaced executable/icon files.
        string key = $"{item.FullPath.ToUpperInvariant()}|{item.Size}|{item.Modified.Ticks}|{size}";
        return Items.GetAsync(key, () => ExtractAsync(item.FullPath, item.IsDirectory, size, false), token, retryFailed);
    }

    internal static Task<byte[]?> GetCommandIconAsync(string location, int size) =>
        Items.GetAsync($"command|{location}|{size}",
            () => ExtractAsync(location, false, size, false, true), CancellationToken.None);

    private static byte[]? ExtractCommandPixels(string location, int size)
    {
        var path = new System.Text.StringBuilder(Environment.ExpandEnvironmentVariables(location));
        int index = PathParseIconLocation(path);
        string file = path.ToString().Trim().Trim('"');
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\", StringComparison.Ordinal) ||
            GetDriveType(Path.GetPathRoot(file)!) == 4) return null;
        IntPtr icon = IntPtr.Zero;
        try
        {
            int hr = SHDefExtractIcon(file, index, 0, out icon, IntPtr.Zero, (uint)size);
            return hr < 0 || icon == IntPtr.Zero ? null : RenderIcon(icon, size);
        }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "PathParseIconLocationW")]
    private static extern int PathParseIconLocation(System.Text.StringBuilder path);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHDefExtractIconW")]
    private static extern int SHDefExtractIcon(string path, int index, uint flags, out IntPtr large, IntPtr small, uint size);

    private static async Task<byte[]?> ExtractAsync(string path, bool folder, int size, bool generic, bool commandIcon = false)
    {
        var completion = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                if (!generic && !commandIcon && GetDriveType(Path.GetPathRoot(path)!) == 4) { completion.SetResult(null); return; }
                Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
                try { completion.SetResult(commandIcon ? ExtractCommandPixels(path, size) : ExtractPixels(path, folder, size, generic)); }
                finally { OleUninitialize(); }
            }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Name = "Shell icon extraction" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var pixels = await completion.Task.ConfigureAwait(false);
        if (pixels is null) return null;
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)size, (uint)size, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new DataReader(stream);
        var bytes = new byte[checked((int)stream.Size)];
        if (await reader.LoadAsync((uint)bytes.Length) != bytes.Length) return null;
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static byte[]? ExtractPixels(string path, bool folder, int size, bool generic)
    {
        const uint SysIconIndex = 0x4000, UseAttributes = 0x10, Icon = 0x100, LinkOverlay = 0x8000;
        uint flags = SysIconIndex | (generic ? UseAttributes : 0);
        // Shortcuts use Shell's composited link overlay; their result must not be
        // shared by extension. Other per-item icons use the system image list.
        bool shortcut = !generic && Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase);
        if (shortcut) flags |= Icon | LinkOverlay;
        var info = new ShellFileInfo();
        if (SHGetFileInfo(path, folder ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), flags) == IntPtr.Zero) return null;
        IntPtr icon = info.Icon;
        IImageList? list = null;
        try
        {
            if (!shortcut)
            {
                var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                int bucket = size <= 16 ? 1 : size <= 32 ? 0 : size <= 48 ? 2 : 4;
                Marshal.ThrowExceptionForHR(SHGetImageList(bucket, ref iid, out list));
                list.GetIcon(info.IconIndex, 1, out icon);
            }
            return icon == IntPtr.Zero ? null : RenderIcon(icon, size);
        }
        finally
        {
            if (icon != IntPtr.Zero) DestroyIcon(icon);
            if (list is not null) Marshal.FinalReleaseComObject(list);
        }
    }

    private static byte[] RenderIcon(IntPtr icon, int size)
    {
        var header = new BitmapInfo { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new InvalidOperationException("Cannot create icon DC.");
        IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            bitmap = CreateDIBSection(dc, ref header, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) throw new InvalidOperationException("Cannot create icon bitmap.");
            previous = SelectObject(dc, bitmap);
            var black = new byte[size * size * 4];
            Marshal.Copy(black, 0, bits, black.Length);
            if (!DrawIconEx(dc, 0, 0, icon, size, size, 0, IntPtr.Zero, 3)) throw new InvalidOperationException("Cannot draw icon.");
            Marshal.Copy(bits, black, 0, black.Length);
            // Derive alpha from two backgrounds. This also handles legacy icons
            // that use an AND mask rather than an alpha channel.
            var white = new byte[black.Length];
            Array.Fill(white, (byte)255);
            Marshal.Copy(white, 0, bits, white.Length);
            if (!DrawIconEx(dc, 0, 0, icon, size, size, 0, IntPtr.Zero, 3)) throw new InvalidOperationException("Cannot draw icon mask.");
            Marshal.Copy(bits, white, 0, white.Length);
            for (int i = 0; i < black.Length; i += 4)
            {
                int difference = Math.Max(white[i] - black[i], Math.Max(white[i + 1] - black[i + 1], white[i + 2] - black[i + 2]));
                black[i + 3] = (byte)Math.Clamp(255 - difference, 0, 255);
            }
            return black;
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(dc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ColorsUsed, ColorsImportant;
    }
    // IImageList inherits IUnknown. Keep all slots preceding GetIcon in ABI order.
    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        void Add(IntPtr image, IntPtr mask, out int index);
        void ReplaceIcon(int index, IntPtr icon, out int result);
        void SetOverlayImage(int image, int overlay);
        void Replace(int index, IntPtr image, IntPtr mask);
        void AddMasked(IntPtr image, uint mask, out int index);
        void Draw(IntPtr parameters);
        void Remove(int index);
        void GetIcon(int index, uint flags, out IntPtr icon);
    }
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IImageList list);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
}
