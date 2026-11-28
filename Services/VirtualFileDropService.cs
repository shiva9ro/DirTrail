using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DirTrail.Services;

internal static class VirtualFileDropService
{
    internal static readonly short FormatDescriptorW = unchecked((short)RegisterClipboardFormat("FileGroupDescriptorW"));
    private static readonly short FormatDescriptorA = unchecked((short)RegisterClipboardFormat("FileGroupDescriptor"));
    internal static readonly short FormatContents = unchecked((short)RegisterClipboardFormat("FileContents"));

    private const uint FD_WRITESTIME = 0x00000020;
    private static void Log(string text) => AppLog.Write("native-drop", text);

    private const uint FD_FILESIZE = 0x00000040;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FILEDESCRIPTORW
    {
        public uint dwFlags;
        public Guid clsid;
        public int sizelCx;
        public int sizelCy;
        public int pointlX;
        public int pointlY;
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
    }

    internal static byte[] CreateDescriptors((string Name, bool Directory)[] entries)
    {
        int size = Marshal.SizeOf<FILEDESCRIPTORW>();
        var bytes = new byte[sizeof(int) + entries.Length * size];
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            IntPtr start = pin.AddrOfPinnedObject();
            Marshal.WriteInt32(start, entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                var descriptor = new FILEDESCRIPTORW
                {
                    dwFlags = 0x80000004, // FD_UNICODE | FD_ATTRIBUTES
                    dwFileAttributes = entry.Directory ? 0x10u : 0x80u,
                    cFileName = entry.Name
                };
                Marshal.StructureToPtr(descriptor, start + sizeof(int) + i * size, false);
            }
            return bytes;
        }
        finally { pin.Free(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct FILEDESCRIPTORA
    {
        public uint dwFlags;
        public Guid clsid;
        public int sizelCx;
        public int sizelCy;
        public int pointlX;
        public int pointlY;
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
    }

    internal sealed class VirtualFileDescriptor
    {
        public string Name { get; }
        public uint Flags { get; }
        public long FileTime { get; }
        public long? Size { get; }
        public uint Attributes { get; }

        public VirtualFileDescriptor(string name, uint flags, long fileTime, uint sizeHigh = 0, uint sizeLow = 0, uint attributes = 0)
        {
            Name = name;
            Flags = flags;
            FileTime = fileTime;
            Size = (flags & FD_FILESIZE) != 0 ? checked((long)(((ulong)sizeHigh << 32) | sizeLow)) : null;
            Attributes = (flags & 4) != 0 ? attributes : 0;
        }
    }

    public static VirtualFileDescriptor[] ReadDescriptors(IDataObject dataObject)
    {
        var descriptors = ReadDescriptorsInternal(dataObject, FormatDescriptorW, isUnicode: true);
        if (descriptors.Length == 0)
            descriptors = ReadDescriptorsInternal(dataObject, FormatDescriptorA, isUnicode: false);
        return descriptors;
    }

    private static VirtualFileDescriptor[] ReadDescriptorsInternal(IDataObject dataObject, short formatId, bool isUnicode)
    {
        var format = new FORMATETC
        {
            cfFormat = formatId,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL
        };

        int qhr = dataObject.QueryGetData(ref format);
        Log($"VirtualDescriptors QueryGetData format={formatId} unicode={isUnicode} hr=0x{qhr:X8}");
        if (qhr != 0) return Array.Empty<VirtualFileDescriptor>();

        STGMEDIUM medium;
        try { dataObject.GetData(ref format, out medium); }
        catch (Exception ex)
        {
            Log($"VirtualDescriptors GetData format={formatId} failed hr=0x{ex.HResult:X8}: {ex.Message}");
            return Array.Empty<VirtualFileDescriptor>();
        }

        try
        {
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero)
            {
                Log($"VirtualDescriptors invalid medium tymed={medium.tymed} pointer=0x{medium.unionmember.ToInt64():X}");
                return Array.Empty<VirtualFileDescriptor>();
            }

            IntPtr pointer = GlobalLock(medium.unionmember);
            if (pointer == IntPtr.Zero) return Array.Empty<VirtualFileDescriptor>();

            try
            {
                nuint totalSize = GlobalSize(medium.unionmember);
                if (totalSize < 4) throw new InvalidDataException("Incomplete file descriptor header.");
                int count = Marshal.ReadInt32(pointer);
                Log($"VirtualDescriptors header count={count} format={formatId}");
                if (count <= 0 || count > 10000) return Array.Empty<VirtualFileDescriptor>();

                int itemSize = isUnicode ? Marshal.SizeOf<FILEDESCRIPTORW>() : Marshal.SizeOf<FILEDESCRIPTORA>();
                if (totalSize < (nuint)(4 + count * itemSize))
                {
                    Log($"VirtualDescriptors buffer too small total={totalSize} needed={4 + count * itemSize}");
                    return Array.Empty<VirtualFileDescriptor>();
                }

                var result = new VirtualFileDescriptor[count];
                IntPtr current = IntPtr.Add(pointer, 4);

                for (int i = 0; i < count; i++)
                {
                    if (isUnicode)
                    {
                        var desc = Marshal.PtrToStructure<FILEDESCRIPTORW>(current);
                        long fileTime = ((desc.dwFlags & FD_WRITESTIME) != 0)
                            ? (((long)desc.ftLastWriteTime.dwHighDateTime << 32) | (uint)desc.ftLastWriteTime.dwLowDateTime)
                            : 0;
                        result[i] = new VirtualFileDescriptor(desc.cFileName, desc.dwFlags, fileTime, desc.nFileSizeHigh, desc.nFileSizeLow, desc.dwFileAttributes);
                    }
                    else
                    {
                        var desc = Marshal.PtrToStructure<FILEDESCRIPTORA>(current);
                        long fileTime = ((desc.dwFlags & FD_WRITESTIME) != 0)
                            ? (((long)desc.ftLastWriteTime.dwHighDateTime << 32) | (uint)desc.ftLastWriteTime.dwLowDateTime)
                            : 0;
                        result[i] = new VirtualFileDescriptor(desc.cFileName, desc.dwFlags, fileTime, desc.nFileSizeHigh, desc.nFileSizeLow, desc.dwFileAttributes);
                    }
                    current = IntPtr.Add(current, itemSize);
                }
                return result;
            }
            finally { GlobalUnlock(medium.unionmember); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    // Only write into our private staging directory. ShellCopyService handles destination collisions.
    internal static string[] StageFiles(IDataObject dataObject, VirtualFileDescriptor[] descriptors, string stagingFolder)
    {
        if (descriptors.Length == 0) throw new InvalidDataException("ドロップされたファイルの情報がありません。");
        var paths = new List<string>();
        var folderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folderRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in descriptors.Where(item => (item.Attributes & 0x10) != 0))
        {
            string[] parts = ReadRelativeParts(descriptor.Name);
            if (!folderNames.Add(string.Join("\\", parts)))
                throw new InvalidDataException("同じ仮想フォルダーが複数含まれています。");
        }
        for (int i = 0; i < descriptors.Length; i++)
        {
            var descriptor = descriptors[i];
            string container = Path.Combine(stagingFolder, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            bool directory = (descriptor.Attributes & 0x10) != 0;
            string target;
            if (folderNames.Count == 0 || (!directory && !descriptor.Name.Contains('\\')))
            {
                target = Path.Combine(container, SanitizeFileName(descriptor.Name));
                paths.Add(target);
            }
            else
            {
                string[] parts = ReadRelativeParts(descriptor.Name);
                if (!folderNames.Contains(parts[0]))
                    throw new InvalidDataException("仮想ファイルの親フォルダーが見つかりません。");
                if (!folderRoots.TryGetValue(parts[0], out string? root))
                {
                    root = Path.Combine(container, parts[0]);
                    folderRoots.Add(parts[0], root);
                    paths.Add(root);
                }
                target = Path.Combine(root, Path.Combine(parts[1..]));
            }
            if (directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var format = new FORMATETC
            {
                cfFormat = FormatContents, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = i,
                tymed = TYMED.TYMED_ISTORAGE | TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
            };
            Log($"Virtual content begin index={i} name={descriptor.Name} size={descriptor.Size} attributes=0x{descriptor.Attributes:X8}");
            // No whole-file buffers and no retry treating DV_E_FORMATETC as a readiness signal.
            dataObject.GetData(ref format, out var medium);
            try
            {
                Log($"Virtual content medium index={i} tymed={medium.tymed}");
                if (medium.unionmember == IntPtr.Zero) throw new InvalidDataException("Missing file-content medium.");
                switch (medium.tymed)
                {
                    case TYMED.TYMED_ISTORAGE: SaveStorage(medium.unionmember, target); break;
                    case TYMED.TYMED_ISTREAM: SaveStream(medium.unionmember, target, descriptor.Size); break;
                    case TYMED.TYMED_HGLOBAL: SaveGlobal(medium.unionmember, target, descriptor.Size); break;
                    default: throw new NotSupportedException($"Unsupported file-content medium: {medium.tymed}");
                }
                if (descriptor.FileTime > 0)
                    File.SetLastWriteTimeUtc(target, DateTime.FromFileTimeUtc(descriptor.FileTime));
                Log($"Virtual content complete index={i} bytes={new FileInfo(target).Length}");
            }
            catch
            {
                try { File.Delete(target); } catch (Exception ex) { Log($"Partial file cleanup failed: {ex.Message}"); }
                throw; // Never report a partial extraction as success.
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        return paths.ToArray();
    }

    private static string[] ReadRelativeParts(string name)
    {
        var parts = name.Split('\\');
        if (parts.Any(part => part is "." or ".." || SanitizeFileName(part) != part))
            throw new InvalidDataException("仮想フォルダー内の名前が不正です。");
        return parts;
    }

    private static void SaveStream(IntPtr pointer, string target, long? expectedSize)
    {
        object instance = Marshal.GetObjectForIUnknown(pointer);
        try
        {
            var stream = (IStream)instance;
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            byte[] buffer = new byte[81920];
            IntPtr read = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                while (true)
                {
                    Marshal.WriteInt32(read, 0);
                    stream.Read(buffer, buffer.Length, read);
                    int count = Marshal.ReadInt32(read);
                    if (count < 0 || count > buffer.Length) throw new InvalidDataException("Invalid IStream read count.");
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                }
                if (expectedSize.HasValue && output.Length != expectedSize.Value)
                    throw new InvalidDataException("File-content stream length does not match its descriptor.");
            }
            finally { Marshal.FreeHGlobal(read); }
        }
        finally { if (Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance); }
    }

    private static void SaveGlobal(IntPtr handle, string target, long? expectedSize)
    {
        ulong allocated = (ulong)GlobalSize(handle);
        ulong length = expectedSize.HasValue ? checked((ulong)expectedSize.Value) : allocated;
        if (length > allocated) throw new InvalidDataException("File-content buffer is shorter than its descriptor.");
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (length == 0) return;
        IntPtr pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero) throw new InvalidDataException("Cannot lock file-content buffer.");
        try
        {
            byte[] buffer = new byte[81920];
            for (ulong offset = 0; offset < length;)
            {
                int count = (int)Math.Min((ulong)buffer.Length, length - offset);
                Marshal.Copy(new IntPtr(checked(pointer.ToInt64() + (long)offset)), buffer, 0, count);
                output.Write(buffer, 0, count);
                offset += (uint)count;
            }
        }
        finally { GlobalUnlock(handle); }
    }

    private static void SaveStorage(IntPtr pointer, string target)
    {
        object instance = Marshal.GetObjectForIUnknown(pointer);
        IStorage? output = null;
        try
        {
            // STGM_READWRITE | STGM_SHARE_EXCLUSIVE; fail if the private staging name exists.
            Marshal.ThrowExceptionForHR(StgCreateDocfile(target, 0x12, 0, out output));
            ((IStorage)instance).CopyTo(0, IntPtr.Zero, IntPtr.Zero, output);
            output.Commit(0);
        }
        finally
        {
            if (output is not null && Marshal.IsComObject(output)) Marshal.ReleaseComObject(output);
            if (Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
        }
    }

    internal static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new StringBuilder();
        foreach (char c in name ?? "") text.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string result = text.ToString().Trim(' ', '.');
        if (result.Length == 0) result = "Untitled";
        string stem = result.Split('.')[0].TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && "123456789¹²³".Contains(stem[3])))
            result = "_" + result;
        return result; // Preserve the provided extension, including no extension.
    }

    // objidl.h vtable through Commit. Unused slots are retained in native order.
    [ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStorage
    {
        void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStream stream);
        void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr reserved1, uint mode, uint reserved2, out IStream stream);
        void CreateStorage([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStorage storage);
        void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, uint mode, IntPtr exclude, uint reserved, out IStorage storage);
        void CopyTo(uint count, IntPtr excludeIids, IntPtr excludeNames, IStorage destination);
        void MoveElementTo([MarshalAs(UnmanagedType.LPWStr)] string name, IStorage destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, uint flags);
        void Commit(uint flags);
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StgCreateDocfile(string name, uint mode, uint reserved, out IStorage storage);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(IntPtr hMem);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
}
