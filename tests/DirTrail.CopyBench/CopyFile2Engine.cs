using System.Runtime.InteropServices;

internal static class CopyFile2Engine
{
    private const uint FailIfExists = 0x00000001;

    internal static CopyResult Copy(CopyRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IntPtr cancel = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(cancel, 0);
            using var registration = token.Register(() => Marshal.WriteInt32(cancel, 1));
            var parameters = new ExtendedParameters
            {
                Size = (uint)Marshal.SizeOf<ExtendedParameters>(),
                Flags = request.Overwrite ? 0 : FailIfExists,
                Cancel = cancel
            };
            void CopyDirectory(DirectoryInfo source, string destination)
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(destination);
                foreach (var entry in source.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException($"Unexpected reparse point: {entry.FullName}");

                    string target = Path.Combine(destination, entry.Name);
                    if (entry is DirectoryInfo directory)
                        CopyDirectory(directory, target);
                    else
                    {
                        int result = CopyFile2(entry.FullName, target, ref parameters);
                        token.ThrowIfCancellationRequested();
                        Marshal.ThrowExceptionForHR(result);
                    }
                }
            }

            CopyDirectory(new DirectoryInfo(request.Source), request.Target);
            return new();
        }
        finally
        {
            Marshal.FreeHGlobal(cancel);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedParameters
    {
        public uint Size;
        public uint Flags;
        public IntPtr Cancel;
        public IntPtr ProgressRoutine;
        public IntPtr CallbackContext;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int CopyFile2(string source, string destination, ref ExtendedParameters parameters);
}
