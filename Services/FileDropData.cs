using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace DirTrail.Services;

internal static class FileDropData
{
    public const string Format = "FileDrop";
    private const string ShellFormat = "Shell IDList Array";
    private const int MaximumPayload = 16 * 1024 * 1024;

    public static IRandomAccessStream CreateStream(IEnumerable<string> paths)
    {
        return new MemoryStream(FileDropPayload.Create(paths), writable: false).AsRandomAccessStream();
    }

    public static async Task<IReadOnlyList<string>> ReadAsync(DataPackageView view)
    {
        if (view.Contains(Format))
        {
            try
            {
                if (await view.GetDataAsync(Format) is IRandomAccessStream stream)
                {
                    var paths = await ReadStreamAsync(stream);
                    if (paths.Count > 0) return paths;
                }
            }
            catch (Exception ex)
            {
                AppLog.Write("clipboard", "FileDrop read failed; trying StorageItems", ex);
                if (!view.Contains(StandardDataFormats.StorageItems) && !view.Contains(ShellFormat)) throw;
            }
        }
        if (view.Contains(StandardDataFormats.StorageItems))
        {
            try
            {
                var paths = (await view.GetStorageItemsAsync()).Select(item => item.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
                if (paths.Length > 0) return paths;
            }
            catch (Exception ex)
            {
                AppLog.Write("clipboard", "StorageItems read failed; trying Shell IDList", ex);
                if (!view.Contains(ShellFormat)) throw;
            }
        }
        if (view.Contains(ShellFormat) && await view.GetDataAsync(ShellFormat) is IRandomAccessStream shellStream)
            return ReadShellPaths(await ReadBytesAsync(shellStream));
        return Array.Empty<string>();
    }

    internal static async Task<IReadOnlyList<string>> ReadStreamAsync(IRandomAccessStream stream) =>
        FileDropPayload.Parse(await ReadBytesAsync(stream));

    private static async Task<byte[]> ReadBytesAsync(IRandomAccessStream stream)
    {
        // In-process DataPackage transfers retain the MemoryStream adapter. It cannot
        // clone, so GetInputStreamAt fails even though the same payload works via Explorer.
        // Do not dispose this borrowed stream; its DataPackage owns its lifetime.
        ulong position = stream.Position;
        using var reader = new DataReader(stream);
        try
        {
            ulong length = stream.Size;
            if (length < 4 || length > MaximumPayload)
                throw new InvalidDataException("Invalid FileDrop size.");
            stream.Seek(0);
            byte[] bytes = new byte[checked((int)length)];
            if (await reader.LoadAsync((uint)length) != length)
                throw new InvalidDataException("Truncated FileDrop data.");
            reader.ReadBytes(bytes);
            return bytes;
        }
        finally
        {
            reader.DetachStream();
            stream.Seek(position);
        }
    }

    private static string[] ReadShellPaths(byte[] bytes)
    {
        int[] offsets = ValidateShellOffsets(bytes);
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var paths = new string[offsets.Length - 1];
            for (int i = 1; i < offsets.Length; i++)
            {
                IntPtr absolute = ILCombine(IntPtr.Add(buffer, offsets[0]), IntPtr.Add(buffer, offsets[i]));
                if (absolute == IntPtr.Zero) throw new OutOfMemoryException();
                try
                {
                    var path = new StringBuilder(32768);
                    if (!SHGetPathFromIDListEx(absolute, path, (uint)path.Capacity, 0) ||
                        !Path.IsPathFullyQualified(path.ToString()))
                        throw new InvalidDataException("Shell drop contains a non-filesystem item.");
                    paths[i - 1] = path.ToString();
                }
                finally { Marshal.FreeCoTaskMem(absolute); }
            }
            return paths;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static int[] ValidateShellOffsets(byte[] bytes)
    {
        if (bytes.Length < 8) throw new InvalidDataException("Truncated Shell IDList header.");
        uint count = BitConverter.ToUInt32(bytes, 0);
        if (count > 100000 || (long)(count + 2) * 4 > bytes.Length)
            throw new InvalidDataException("Invalid Shell IDList count.");
        int tableEnd = checked(((int)count + 2) * 4);
        var offsets = new int[(int)count + 1];
        for (int i = 0; i < offsets.Length; i++)
        {
            uint offset = BitConverter.ToUInt32(bytes, 4 + i * 4);
            if (offset < tableEnd || offset > bytes.Length - 2)
                throw new InvalidDataException("Invalid Shell IDList offset.");
            offsets[i] = (int)offset;
            int position = (int)offset;
            while (true)
            {
                if (position > bytes.Length - 2) throw new InvalidDataException("Unterminated Shell IDList.");
                ushort size = BitConverter.ToUInt16(bytes, position);
                if (size == 0) break;
                if (size < 2 || size > bytes.Length - position)
                    throw new InvalidDataException("Invalid Shell IDList item.");
                position += size;
            }
        }
        return offsets;
    }

    [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr parent, IntPtr child);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr item, StringBuilder path, uint capacity, uint flags);

}

