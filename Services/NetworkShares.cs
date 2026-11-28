using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using DirTrail.Models;

namespace DirTrail.Services;

internal static class NetworkShares
{
    public static bool IsServer(string path) => path.StartsWith(@"\\") &&
        path.TrimEnd('\\').Length > 2 && !path.TrimEnd('\\').Substring(2).Contains('\\') &&
        !path.Contains('/') && !path.StartsWith(@"\\?") && !path.StartsWith(@"\\.");

    public static FileItem[] Enumerate(string server)
    {
        var result = new List<FileItem>();
        uint resume = 0;
        int status;
        do
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                status = NetShareEnum(server.TrimEnd('\\'), 1, out buffer, -1, out uint count, out _, ref resume);
                if (status != 0 && status != 234) throw new Win32Exception(status);
                for (int i = 0; i < count; i++)
                {
                    var share = Marshal.PtrToStructure<ShareInfo>(IntPtr.Add(buffer, i * Marshal.SizeOf<ShareInfo>()));
                    if ((share.Type & 0xffff) != 0 || string.IsNullOrEmpty(share.Name)) continue;
                    result.Add(new FileItem { Name = share.Name, FullPath = server.TrimEnd('\\') + "\\" + share.Name,
                        IsDirectory = true, Attributes = System.IO.FileAttributes.Directory |
                            (share.Name.EndsWith('$') ? System.IO.FileAttributes.Hidden : 0) });
                }
            }
            finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
        } while (status == 234);
        return result.ToArray();
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string Remark;
    }
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string server, int level, out IntPtr buffer, int preferredLength,
        out uint read, out uint total, ref uint resume);
    [DllImport("Netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);
}
