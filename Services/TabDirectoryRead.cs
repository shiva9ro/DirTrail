using System;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// Owned by one tab. Switching the visible tab does not cancel this request.
internal sealed class TabDirectoryRead<T> : IDisposable
{
    internal sealed class Request
    {
        public string Path { get; }
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<T> Completion { get; private set; } = null!;
        public Request(string path) => Path = path;
        public void Start(Func<CancellationTokenSource, Task<T>> read)
        {
            try { Completion = read(Cancellation); }
            catch (Exception ex) { Completion = Task.FromException<T>(ex); }
            _ = Completion.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        public void Cancel()
        {
            Cancellation.Cancel();
            _ = Completion.ContinueWith(_ => Cancellation.Dispose(), TaskScheduler.Default);
        }
    }
    public Request? Current { get; private set; }
    public Request Start(string path, Func<CancellationTokenSource, Task<T>> read)
    {
        Dispose();
        var request = new Request(path);
        Current = request;
        request.Start(read);
        return request;
    }
    public void Dispose()
    {
        var previous = Current;
        Current = null;
        previous?.Cancel();
    }
}
