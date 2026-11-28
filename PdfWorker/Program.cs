using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using DirTrail.Services;

if (args is ["office-preview", var previewPath])
{
    try
    {
        string text = OfficeOxide.OfficeOxide.ExtractText(previewPath);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        await output.WriteAsync(text);
        return 0;
    }
    catch (Exception)
    {
        return 1;
    }
}

bool office = args is [_, "office-queue"];
if ((args.Length != 1 && !office) || !int.TryParse(args[0], out int lanes) || lanes < 1 || lanes > (office ? 12 : 8))
    return 2;

using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = !office };
using var outputLock = new SemaphoreSlim(1);
var jobs = Channel.CreateBounded<PdfSearchProtocol.Request>(new BoundedChannelOptions(lanes) { SingleWriter = true });
var replies = Channel.CreateUnbounded<PdfSearchProtocol.Response>(new UnboundedChannelOptions { SingleReader = true });
var workers = Enumerable.Range(0, lanes).Select(_ => Task.Run(ServeAsync)).ToArray();
var replyWriter = office ? WriteRepliesAsync() : Task.CompletedTask;
var stoppedWorker = Task.WhenAny(office ? workers.Append(replyWriter) : workers);
PdfSearchProtocol.DocumentQuery? documentQuery = null;
while (true)
{
    var input = reader.ReadLineAsync();
    if (await Task.WhenAny(stoppedWorker, input) == stoppedWorker) break;
    string? line = await input;
    // Windows closes stdin on parent exit, including when native extraction is blocked.
    if (line is null) Environment.Exit(0);
    if (office && line.Length == 0)
    {
        jobs.Writer.Complete();
        await Task.WhenAll(workers);
        replies.Writer.Complete();
        await replyWriter;
        return 0;
    }
    PdfSearchProtocol.Request request;
    if (office)
    {
        if (documentQuery is null)
        {
            documentQuery = JsonSerializer.Deserialize<PdfSearchProtocol.DocumentQuery>(line) ?? throw new InvalidDataException();
            continue;
        }
        var file = JsonSerializer.Deserialize<PdfSearchProtocol.DocumentPath>(line) ?? throw new InvalidDataException();
        request = new(file.Id, file.Path, documentQuery.Query, documentQuery.IgnoreCase, documentQuery.UseRegex);
    }
    else request = JsonSerializer.Deserialize<PdfSearchProtocol.Request>(line) ?? throw new InvalidDataException();
    await jobs.Writer.WriteAsync(request);
}
await await stoppedWorker;
return 0;

async Task ServeAsync()
{
    System.Text.RegularExpressions.Regex? pattern = null;
    await foreach (var request in jobs.Reader.ReadAllAsync())
    {
        PdfSearchProtocol.Response response;
        long started = Stopwatch.GetTimestamp();
        double extractMs = 0;
        try
        {
            string text;
            if (office)
                text = OfficeOxide.OfficeOxide.ExtractText(request.Path);
            else
                text = NativePdfText.Extract(request.Path);
            extractMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            long matchStart = Stopwatch.GetTimestamp();
            if (request.UseRegex) pattern ??= SearchProcess.CreatePattern(request.Query, request.IgnoreCase);
            bool matched = await SearchProcess.MatchTextAsync(text, request.Query, request.IgnoreCase, pattern, CancellationToken.None);
            response = new(request.Id, matched, null, extractMs, Stopwatch.GetElapsedTime(matchStart).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            string error = ex.GetType().Name + ": " + ex.Message;
            response = new(request.Id, false, error[..Math.Min(error.Length, 2048)], extractMs, 0);
        }
        if (office)
        {
            await replies.Writer.WriteAsync(response);
            continue;
        }
        await outputLock.WaitAsync();
        try { await writer.WriteLineAsync(JsonSerializer.Serialize(response)); }
        finally { outputLock.Release(); }
    }
}



async Task WriteRepliesAsync()
{
    var results = new List<PdfSearchProtocol.Response>();
    while (await replies.Reader.WaitToReadAsync())
    {
        results.Clear();
        while (replies.Reader.TryRead(out var result)) results.Add(result);
        await writer.WriteLineAsync(JsonSerializer.Serialize(results));
        await writer.FlushAsync();
    }
}
