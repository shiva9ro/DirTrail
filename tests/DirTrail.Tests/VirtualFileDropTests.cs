using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public sealed class VirtualFileDropTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "DirTrail-VirtualDrop-Test-" + Guid.NewGuid().ToString("N"));
    public VirtualFileDropTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData("message.msg", "message.msg")]
    [InlineData("message.eml", "message.eml")]
    [InlineData("attachment", "attachment")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("LPT¹.pdf", "_LPT¹.pdf")]
    [InlineData("../outside.txt", "_outside.txt")]
    [InlineData("..", "Untitled")]
    public void NamesCannotEscapeStagingAndKeepExtensions(string input, string expected)
        => Assert.Equal(expected, VirtualFileDropService.SanitizeFileName(input));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DescriptorsReadUnicodeAndAnsi(bool unicode)
    {
        string name = unicode ? "添付資料.xlsx" : "attachment.xlsx";
        byte[] bytes = new byte[4 + (unicode ? 592 : 332)];
        BitConverter.GetBytes(1).CopyTo(bytes, 0);
        BitConverter.GetBytes(0x44u).CopyTo(bytes, 4);
        BitConverter.GetBytes(0x20u).CopyTo(bytes, 4 + 36);
        BitConverter.GetBytes(123u).CopyTo(bytes, 4 + 68);
        (unicode ? System.Text.Encoding.Unicode : System.Text.Encoding.ASCII).GetBytes(name).CopyTo(bytes, 4 + 72);
        var source = new Source(unicode ? "FileGroupDescriptorW" : "FileGroupDescriptor", _ => Global(bytes));
        var descriptor = Assert.Single(VirtualFileDropService.ReadDescriptors(source));
        Assert.Equal(name, descriptor.Name);
        Assert.Equal(123L, descriptor.Size);
        Assert.Equal(0x20u, descriptor.Attributes);
    }

    [Fact]
    public void TruncatedDescriptorArrayIsRejected()
    {
        var source = new Source("FileGroupDescriptorW", _ => Global(BitConverter.GetBytes(20)));
        Assert.Empty(VirtualFileDropService.ReadDescriptors(source));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 200000)]
    [InlineData(true, 200000)]
    public void FileContentsAreCopiedWithoutChangingBytes(bool stream, int length)
    {
        byte[] payload = Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();
        var source = new Source("FileContents", _ => stream ? Stream(payload) : Global(payload));
        var descriptor = new VirtualFileDropService.VirtualFileDescriptor("attachment", 0x40, 0, sizeLow: (uint)length);
        string path = Assert.Single(VirtualFileDropService.StageFiles(source, new[] { descriptor }, root));
        Assert.Equal("attachment", Path.GetFileName(path));
        Assert.Equal(payload, File.ReadAllBytes(path));
    }

    [Fact]
    public void DuplicateNamesUseDistinctStagingPathsAndCorrectIndices()
    {
        var source = new Source("FileContents", index => Global(new byte[] { (byte)index }));
        var descriptor = new VirtualFileDropService.VirtualFileDescriptor("same.txt", 0x40, 0, sizeLow: 1);
        var paths = VirtualFileDropService.StageFiles(source, new[] { descriptor, descriptor }, root);
        Assert.NotEqual(paths[0], paths[1]);
        Assert.Equal(new byte[] { 0 }, File.ReadAllBytes(paths[0]));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(paths[1]));
    }

    [Fact]
    public void VirtualFoldersPreserveHierarchyAndFileContentIndex()
    {
        var payload = VirtualFileDropService.CreateDescriptors(new[]
        {
            (@"写真\sample.jpg", false), ("写真", true), (@"写真\空", true)
        });
        var descriptors = VirtualFileDropService.ReadDescriptors(new Source("FileGroupDescriptorW", _ => Global(payload)));
        var source = new Source("FileContents", index => index == 0 ? Global(new byte[] { 42 }) : throw new InvalidOperationException());
        string folder = Assert.Single(VirtualFileDropService.StageFiles(source, descriptors, root));
        Assert.Equal("写真", Path.GetFileName(folder));
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(Path.Combine(folder, "sample.jpg")));
        Assert.True(Directory.Exists(Path.Combine(folder, "空")));
    }

    [Fact]
    public void VirtualFoldersRejectTraversal()
    {
        var folder = new VirtualFileDropService.VirtualFileDescriptor("folder", 4, 0, attributes: 0x10);
        var child = new VirtualFileDropService.VirtualFileDescriptor(@"folder\..\outside.txt", 0, 0);
        var source = new Source("FileContents", _ => throw new InvalidOperationException());
        Assert.Throws<InvalidDataException>(() => VirtualFileDropService.StageFiles(source, new[] { folder, child }, root));
    }

    [Fact]
    public void TruncatedStreamFailsAndRemovesIncompleteFile()
    {
        var source = new Source("FileContents", _ => Stream(new byte[] { 1, 2 }));
        var descriptor = new VirtualFileDropService.VirtualFileDescriptor("broken.bin", 0x40, 0, sizeLow: 3);
        Assert.Throws<InvalidDataException>(() => VirtualFileDropService.StageFiles(source, new[] { descriptor }, root));
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void FailureInSecondItemIsNotReportedAsSuccessfulBatch()
    {
        var source = new Source("FileContents", index => index == 0 ? Global(new byte[] { 1 }) : throw new COMException("source failed"));
        var descriptor = new VirtualFileDropService.VirtualFileDescriptor("mail.eml", 0x40, 0, sizeLow: 1);
        Assert.Throws<COMException>(() => VirtualFileDropService.StageFiles(source, new[] { descriptor, descriptor }, root));
        // The caller owns/cleans the entire staging directory; no destination copy has started.
    }

    [Fact]
    public void StructuredStoragePreservesNamedStreamContents()
    {
        Marshal.ThrowExceptionForHR(StgCreateDocfile(Path.Combine(root, "source.msg"), 0x12, 0, out TestStorage storage));
        byte[] payload = { 11, 22, 33, 44 };
        try
        {
            storage.CreateStream("__properties_version1.0", 0x12, 0, 0, out IStream stream);
            try { stream.Write(payload, payload.Length, IntPtr.Zero); stream.Commit(0); }
            finally { Marshal.ReleaseComObject(stream); }
            storage.Commit(0);
            var source = new Source("FileContents", _ => new STGMEDIUM
            {
                tymed = TYMED.TYMED_ISTORAGE,
                unionmember = Marshal.GetComInterfaceForObject(storage, typeof(TestStorage))
            });
            var descriptor = new VirtualFileDropService.VirtualFileDescriptor("mail.msg", 0, 0);
            string saved = Assert.Single(VirtualFileDropService.StageFiles(source, new[] { descriptor }, Path.Combine(root, "staged")));
            Marshal.ThrowExceptionForHR(StgOpenStorage(saved, IntPtr.Zero, 0x10, IntPtr.Zero, 0, out TestStorage copy));
            try
            {
                copy.OpenStream("__properties_version1.0", IntPtr.Zero, 0x10, 0, out IStream copiedStream);
                try
                {
                    byte[] actual = new byte[payload.Length];
                    copiedStream.Read(actual, actual.Length, IntPtr.Zero);
                    Assert.Equal(payload, actual);
                }
                finally { Marshal.ReleaseComObject(copiedStream); }
            }
            finally { Marshal.ReleaseComObject(copy); }
        }
        finally { Marshal.ReleaseComObject(storage); }
    }

    [ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface TestStorage
    {
        void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint r1, uint r2, out IStream stream);
        void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr r1, uint mode, uint r2, out IStream stream);
        void CreateStorage([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint r1, uint r2, out TestStorage storage);
        void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, uint mode, IntPtr exclude, uint reserved, out TestStorage storage);
        void CopyTo(uint count, IntPtr iids, IntPtr names, TestStorage destination);
        void MoveElementTo([MarshalAs(UnmanagedType.LPWStr)] string name, TestStorage destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, uint flags);
        void Commit(uint flags);
    }
    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StgCreateDocfile(string name, uint mode, uint reserved, out TestStorage storage);
    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StgOpenStorage(string name, IntPtr priority, uint mode, IntPtr exclude, uint reserved, out TestStorage storage);

    private static STGMEDIUM Global(byte[] bytes)
    {
        IntPtr handle = GlobalAlloc(0x42, (nuint)Math.Max(1, bytes.Length));
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        IntPtr pointer = GlobalLock(handle);
        try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
        finally { GlobalUnlock(handle); }
        return new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = handle };
    }
    private static STGMEDIUM Stream(byte[] bytes)
    {
        IntPtr pointer = SHCreateMemStream(bytes, (uint)bytes.Length);
        if (pointer == IntPtr.Zero) throw new OutOfMemoryException();
        return new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = pointer };
    }

    private sealed class Source(string formatName, Func<int, STGMEDIUM> contents) : IDataObject
    {
        private readonly short formatId = unchecked((short)RegisterClipboardFormat(formatName));
        public int QueryGetData(ref FORMATETC format) => format.cfFormat == formatId ? 0 : unchecked((int)0x80040064);
        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            Assert.Equal(formatId, format.cfFormat);
            Assert.Equal(DVASPECT.DVASPECT_CONTENT, format.dwAspect);
            medium = contents(format.lindex);
            Assert.NotEqual(0, (int)(format.tymed & medium.tymed));
        }
        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotSupportedException();
        public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = input; return 0; }
        public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) => throw new NotSupportedException();
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => throw new NotSupportedException();
        public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
        public void DUnadvise(int connection) => throw new NotSupportedException();
        public int EnumDAdvise(out IEnumSTATDATA? enumerator) { enumerator = null; return unchecked((int)0x80040003); }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("shlwapi.dll", ExactSpelling = true)] private static extern IntPtr SHCreateMemStream(byte[] data, uint length);
}
