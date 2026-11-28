using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// Keep native COM objects inside one apartment. Only managed results cross threads.
internal static class OleStaWork
{
    internal static Task<T> RunAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
                T result;
                try { result = work(); }
                finally { OleUninitialize(); }
                completion.SetResult(result);
            }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Name = "Shell command STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}