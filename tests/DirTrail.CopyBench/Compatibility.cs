internal static class Compatibility
{
    public static async Task Run(CopyEngine[] engines, IEnumerable<(string Name, string Source, string Target)> scenarios,
        Dictionary<string, string?> checks, string batch, int parallelism, Csv output, CancellationToken token)
    {
        string[] cases = ["long_path", "overwrite", "cancellation", "timestamp", "attributes", "symbolic_link", "missing_source"];
        foreach (var scenario in scenarios)
        foreach (var engine in engines)
        foreach (var test in cases)
        {
            token.ThrowIfCancellationRequested();
            Guid id = Guid.NewGuid();
            string source = Path.Combine(scenario.Source, batch, id.ToString("N"));
            string target = Path.Combine(scenario.Target, batch, id.ToString("N"));
            string expected = test switch
            {
                "long_path" => "copied full path > 260",
                "overwrite" => "source contents replace destination",
                "cancellation" => "operation reports cancellation",
                "timestamp" => "UTC mtime difference <= 2 s",
                "attributes" => "hidden and read-only preserved",
                "symbolic_link" => "file symbolic link preserved",
                _ => "missing source rejected"
            };
            string? error = checks[scenario.Source] ?? checks[scenario.Target];
            string status = "blocked", actual = "";
            if (error is null)
            {
                try
                {
                    if (test == "overwrite" && engine.Name == "shell")
                        throw new NotSupportedException("Shell collision requires an interactive Windows confirmation.");
                    Directory.CreateDirectory(target);
                    string relative = test == "long_path"
                        ? Path.Combine(new string('a', 100), new string('b', 100), new string('c', 100), "日本語.txt")
                        : "日本語.txt";
                    string input = Path.Combine(source, relative);
                    string destination = Path.Combine(target, relative);
                    var timestamp = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
                    var attributes = FileAttributes.Hidden | FileAttributes.ReadOnly;
                    if (test != "missing_source")
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
                        File.WriteAllText(input, "source contents");
                    }
                    if (test == "overwrite")
                    {
                        File.WriteAllText(destination, "old");
                        File.SetLastWriteTimeUtc(destination, timestamp);
                    }
                    if (test == "timestamp") File.SetLastWriteTimeUtc(input, timestamp);
                    if (test == "attributes") File.SetAttributes(input, File.GetAttributes(input) | attributes);
                    if (test == "symbolic_link")
                    {
                        try { File.CreateSymbolicLink(Path.Combine(source, "link.txt"), relative); }
                        catch (IOException ex) { throw new NotSupportedException("Cannot create fixture symbolic link.", ex); }
                        catch (UnauthorizedAccessException ex) { throw new NotSupportedException("Cannot create fixture symbolic link.", ex); }
                    }
                    using var active = CancellationTokenSource.CreateLinkedTokenSource(token);
                    if (test == "cancellation")
                    {
                        for (int i = 0; i < 100; i++)
                            File.WriteAllBytes(Path.Combine(source, $"extra-{i}.bin"), new byte[64 * 1024]);
                        active.CancelAfter(TimeSpan.FromMilliseconds(10));
                    }
                    CopyResult? result = null;
                    bool cancelled = false;
                    try { result = await engine.CopyAsync(new(source, target, parallelism, test == "overwrite"), _ => { }, active.Token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && test == "cancellation")
                    { cancelled = true; }
                    catch (Exception ex) when (test == "missing_source" && ex is not NotSupportedException && ex.GetBaseException() is IOException)
                    { result = new(Error: ex.GetBaseException().Message); }
                    token.ThrowIfCancellationRequested();
                    bool exists = File.Exists(destination);
                    bool matches = exists && File.ReadAllText(destination) == "source contents";
                    bool link = new FileInfo(Path.Combine(target, "link.txt")).LinkTarget is not null;
                    bool pass = test switch
                    {
                        "long_path" or "overwrite" => matches,
                        "cancellation" => cancelled,
                        "timestamp" => exists && Math.Abs((File.GetLastWriteTimeUtc(destination) - timestamp).TotalSeconds) <= 2,
                        "attributes" => exists && (File.GetAttributes(destination) & attributes) == attributes,
                        "symbolic_link" => link,
                        _ => result?.Error is not null
                    };
                    if (test is not ("missing_source" or "cancellation") && result?.Error is not null) pass = false;
                    actual = test switch
                    {
                        "timestamp" when exists => File.GetLastWriteTimeUtc(destination).ToString("O"),
                        "attributes" when exists => File.GetAttributes(destination).ToString(),
                        "symbolic_link" => link ? "link" : "no link",
                        "cancellation" => cancelled ? "cancelled" : "copy returned before observing cancellation",
                        "missing_source" => result?.Error ?? "copy reported success",
                        _ => matches ? "contents match" : "missing or different contents"
                    };
                    status = pass ? "pass" : "fail";
                    error = result?.Error;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    var cause = ex.GetBaseException();
                    status = ex is NotSupportedException || cause is NotSupportedException or MissingMemberException
                        ? "unsupported" : "fail";
                    error = ex is NotSupportedException ? ex.Message : cause.Message;
                }
                finally
                {
                    try { BenchPaths.DeleteTrial(scenario.Target, batch, id); }
                    catch (Exception ex) { status = "fail"; error = $"{error} Cleanup: {ex.Message}".Trim(); }
                }
            }
            output.Write(id, "compatibility", test, expected, actual, status, error, engine.Name, scenario.Name, null);
            Console.WriteLine($"compatibility {engine.Name} {scenario.Name} {test}: {status}");
        }
    }
}
