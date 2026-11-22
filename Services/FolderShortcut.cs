using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class FolderShortcut
{
    public static async Task<string?> GetTargetAsync(string path)
    {
        // Do not run Resolve: no search, repair, or interactive Shell prompt is needed.
        return await RunWithShellLinkAsync<string?>(link =>
        {
            ((IPersistFile)link).Load(path, 0);
            var buffer = new StringBuilder(32768);
            ((IShellLinkPath)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);
            string target = Environment.ExpandEnvironmentVariables(buffer.ToString());
            return Path.IsPathFullyQualified(target) && Directory.Exists(target) ? target : null;
        }).WaitAsync(TimeSpan.FromSeconds(15));
    }

    internal static Task<byte[]> CreateContentsAsync(string target)
    {
        return RunWithShellLinkAsync(link =>
        {
            ((IShellLinkPath)link).SetPath(target);
            string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.lnk");
            try
            {
                ((IPersistFile)link).Save(path, false);
                return File.ReadAllBytes(path);
            }
            finally { File.Delete(path); }
        });
    }

    private static Task<T> RunWithShellLinkAsync<T>(Func<object, T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            object? link = null;
            try
            {
                link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), true)!);
                completion.TrySetResult(action(link!));
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { if (link is not null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link); }
        }) { IsBackground = true, Name = "Shell link" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkPath
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
        void _VtblGap1_16();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
