using System;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class DirectoryWork
{
    // A timed-out Windows network call may keep running. Bound those workers rather
    // than spawning an unlimited number when the user repeatedly retries a share.
    private static readonly SemaphoreSlim Slots = new(4);
    private static readonly SemaphoreSlim NetworkSlots = new(4);
    public static async Task<T> RunAsync<T>(Func<T> read, CancellationToken cancellationToken = default, bool network = false)
    {
        var slots = network ? NetworkSlots : Slots;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            await slots.WaitAsync(timeout.Token);
            Task<T> work = Task.Run(() =>
            {
                try { token.ThrowIfCancellationRequested(); return read(); }
                finally { slots.Release(); }
            });
            _ = work.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return await work.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("フォルダーから15秒以内に応答がありませんでした。接続先を確認して再試行してください。");
        }
    }
}
