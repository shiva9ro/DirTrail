using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// Shared by both panes. Cancellation drops interest; already running native work
// retains its slot until it really completes, so slow providers cannot multiply.
internal sealed class PreviewCache
{
    private sealed class Work { public int Readers; public Task<byte[]?> Task = null!; }
    private sealed record Entry(string Key, byte[]? Bytes, DateTime Expires);
    private readonly object _sync = new();
    private readonly Dictionary<string, Work> _pending = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly SemaphoreSlim _slots;
    private readonly int _capacity, _maximumBytes, _maximumPending;
    private int _bytes;
    private readonly TimeSpan? _lifetime;
    private TaskCompletionSource<bool> _spaceAvailable = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PreviewCache(int workers = 2, int capacity = 128, int maximumBytes = 16 * 1024 * 1024, int maximumPending = 64, TimeSpan? lifetime = null)
    {
        if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
        _lifetime = lifetime;
        _slots = new(workers);
        _capacity = capacity;
        _maximumBytes = maximumBytes;
        _maximumPending = maximumPending;
    }

    public async Task<byte[]?> GetAsync(string key, Func<Task<byte[]?>> load, CancellationToken token, bool retryFailed = false)
    {
        token.ThrowIfCancellationRequested();
        Work work;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task wait;
            lock (_sync)
            {
                if (_entries.TryGetValue(key, out var node))
                {
                    if (node.Value.Expires > DateTime.UtcNow && !(retryFailed && node.Value.Bytes is null))
                    {
                        _lru.Remove(node); _lru.AddFirst(node);
                        return node.Value.Bytes;
                    }
                    Remove(node);
                }
                if (_pending.TryGetValue(key, out work!)) { ++work.Readers; break; }
                if (_pending.Count < _maximumPending)
                {
                    work = new Work { Readers = 1 };
                    _pending.Add(key, work);
                    work.Task = Task.Run(() => LoadAsync(key, work, load));
                    break;
                }
                wait = _spaceAvailable.Task;
            }
            // Keep visible requests alive; scrolling/unloading cancels the waiter.
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
        try { return await work.Task.WaitAsync(token); }
        finally { lock (_sync) --work.Readers; }
    }

    private async Task<byte[]?> LoadAsync(string key, Work work, Func<Task<byte[]?>> load)
    {
        await _slots.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync) if (work.Readers == 0) return null;
            byte[]? bytes;
            try { bytes = await load().ConfigureAwait(false); }
            catch (Exception) { bytes = null; }
            lock (_sync)
            {
                if (bytes is null || bytes.Length <= _maximumBytes)
                {
                    var node = _lru.AddFirst(new Entry(key, bytes, bytes is null ? DateTime.UtcNow.AddSeconds(30) : _lifetime is { } lifetime ? DateTime.UtcNow.Add(lifetime) : DateTime.MaxValue));
                    _entries.Add(key, node);
                    _bytes += bytes?.Length ?? 0;
                    while (_entries.Count > _capacity || _bytes > _maximumBytes) Remove(_lru.Last!);
                }
            }
            return bytes;
        }
        finally
        {
            lock (_sync)
            {
                _pending.Remove(key);
                var signal = _spaceAvailable;
                _spaceAvailable = new(TaskCreationOptions.RunContinuationsAsynchronously);
                signal.TrySetResult(true);
            }
            _slots.Release();
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _bytes -= node.Value.Bytes?.Length ?? 0;
        _entries.Remove(node.Value.Key);
        _lru.Remove(node);
    }
}
