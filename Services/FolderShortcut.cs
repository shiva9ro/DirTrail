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
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            object? link = null;
            try
            {
                link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), true)!);
                ((IPersistFile)link!).Load(path, 0);
                var buffer = new StringBuilder(32768);
                ((IShellLinkPath)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);
                string target = Environment.ExpandEnvironmentVariables(buffer.ToString());
                completion.TrySetResult(Path.IsPathFullyQualified(target) && Directory.Exists(target) ? target : null);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { if (link is not null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link); }
        }) { IsBackground = true, Name = "Folder shortcut" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // Do not run Resolve: no search, repair, or interactive Shell prompt is needed.
        return await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    // Only the first IShellLinkW vtable method is used; IPersistFile loads the link.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkPath
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
    }
}
