using System;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// A caller timeout never frees a slot occupied by a native handler that is still running.
internal static class ShellWorkLimits
{
    private static readonly SemaphoreSlim Queries = new(2, 2);
    private static readonly SemaphoreSlim Commands = new(2, 2);
    internal static Task<T> QueryAsync<T>(Func<T> work) => RunAsync(work, Queries, TimeSpan.FromMilliseconds(1200));
    internal static Task<T> SubmenuQueryAsync<T>(Func<T> work) => RunAsync(work, Queries, TimeSpan.FromSeconds(15));
    internal static Task<T> CommandAsync<T>(Func<T> work) => RunAsync(work, Commands, null);
    private static async Task<T> RunAsync<T>(Func<T> work, SemaphoreSlim slots, TimeSpan? timeout)
    {
        if (!slots.Wait(0)) throw new InvalidOperationException("Windows拡張が応答待ちです。しばらくしてから再試行してください。");
        Task<T> task;
        try { task = OleStaWork.RunAsync(work); }
        catch { slots.Release(); throw; }
        _ = task.ContinueWith(done => { _ = done.Exception; slots.Release(); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return timeout is { } limit ? await task.WaitAsync(limit).ConfigureAwait(false) : await task.ConfigureAwait(false);
    }
}
