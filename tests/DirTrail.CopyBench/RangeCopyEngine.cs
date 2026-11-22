internal static class RangeCopyEngine
{
    private const int BufferBytes = 2 * 1024 * 1024;

    internal static CopyEngine Create(int workers) => new(
        $"range-{workers}", ".NET RandomAccess", workers,
        (request, progress, token) => CopyAsync(request, workers, progress, token));

    private static async Task<CopyResult> CopyAsync(CopyRequest request, int workers,
        Action<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var entries = Directory.GetFileSystemEntries(request.Source);
        if (entries.Length != 1 || !File.Exists(entries[0]) ||
            File.GetAttributes(entries[0]).HasFlag(FileAttributes.ReparsePoint))
            throw new NotSupportedException("Range comparison requires exactly one regular source file.");

        string source = entries[0];
        string destination = Path.Combine(request.Target, Path.GetFileName(source));
        string temporary = Path.Combine(request.Target, $".range-{Guid.NewGuid():N}.partial");
        long copied = 0;
        int pendingReads = 0;
        int maxPendingReads = 0;
        object readCounter = new();
        using var input = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous);
        long length = RandomAccess.GetLength(input);
        long rangeLength = (length + workers - 1) / workers;
        using (var output = File.OpenHandle(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.Asynchronous))
        {
            RandomAccess.SetLength(output, length);
            async Task TransferAsync(int worker)
            {
                long offset = worker * rangeLength;
                long end = Math.Min(length, offset + rangeLength);
                var buffer = new byte[BufferBytes];
                while (offset < end)
                {
                    token.ThrowIfCancellationRequested();
                    var read = RandomAccess.ReadAsync(input, buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - offset)), offset, token);
                    bool pending = !read.IsCompleted;
                    if (pending)
                    {
                        lock (readCounter) maxPendingReads = Math.Max(maxPendingReads, ++pendingReads);
                    }
                    int count;
                    try { count = await read; }
                    finally
                    {
                        if (pending) lock (readCounter) pendingReads--;
                    }
                    if (count == 0) throw new EndOfStreamException($"Unexpected end of {source} at {offset}.");
                    await RandomAccess.WriteAsync(output, buffer.AsMemory(0, count), offset, token);
                    offset += count;
                    progress(99d * Interlocked.Add(ref copied, count) / length);
                }
            }
            await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Run(() => TransferAsync(worker), token)));
        }
        token.ThrowIfCancellationRequested();
        File.Move(temporary, destination, request.Overwrite);
        Console.WriteLine($"range-{workers}: max pending read awaits = {maxPendingReads}");
        return new();
    }
}
