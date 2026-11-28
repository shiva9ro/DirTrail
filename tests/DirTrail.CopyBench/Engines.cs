using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

internal record CopyRequest(string Source, string Target, int Parallelism, bool Overwrite = false);
internal sealed class CopyStillRunningException(string message) : IOException(message);
internal record CopyResult(int? ExitCode = null, string? Error = null, ProcessMetrics? Child = null);
internal record CopyEngine(string Name, string Version, int? Parallelism,
    Func<CopyRequest, Action<double>, CancellationToken, Task<CopyResult>> CopyAsync);
internal record ProcessMetrics(double CpuMs, long PeakBytes, ulong? ReadBytes, ulong? WriteBytes)
{
    public static ProcessMetrics Read(Process process)
    {
        process.Refresh();
        bool io = GetProcessIoCounters(process.Handle, out var counters);
        return new(process.TotalProcessorTime.TotalMilliseconds, process.PeakWorkingSet64,
            io ? counters.ReadBytes : null, io ? counters.WriteBytes : null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
}

internal static class Engines
{
    public static void EnableRobocopyCompression()
    {
        var options = Load("RoboSharp").GetType("RoboSharp.CopyOptions", throwOnError: true)!;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "robocopy.exe"), "/?")
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        using var process = Process.Start(start)!;
        string help = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        bool supported = help.Contains("/COMPRESS", StringComparison.OrdinalIgnoreCase);
        options.GetMethod("SetCanEnableCompression")!.Invoke(null, [supported]);
    }

    public static CopyEngine[] Create(string pcp, int parallelism) =>
    [
        RcloneEngine.Create(0),
        RcloneEngine.Create(1),
        RcloneEngine.Create(4),
        RcloneEngine.Create(8),
        RcloneEngine.Create(0, folder: true),
        RangeCopyEngine.Create(1),
        RangeCopyEngine.Create(8),
        new("copyfile2", Environment.OSVersion.Version.ToString(), 1, (request, _, token) =>
            Task.FromResult(CopyFile2Engine.Copy(request, token))),
        new("shell", Environment.OSVersion.Version.ToString(), null, async (request, progress, token) =>
        {
            await ShellEngine.Run(request.Source, request.Target, token,
                (done, total) => { if (total != 0) progress(100d * done / total); });
            return new();
        }),
        new("dirtrail", "workspace source", null, async (request, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            var paths = Directory.GetFileSystemEntries(request.Source);
            var copy = DirTrail.Services.ShellCopyService.CopyAsync(paths, request.Target, IntPtr.Zero);
            using var cancellation = token.Register(() =>
            {
                var operation = DirTrail.Services.OperationCenter.Snapshot()
                    .FirstOrDefault(item => item.Active && item.Destination == request.Target);
                if (operation is not null)
                    DirTrail.Services.OperationCenter.RequestCancellation(operation.Id);
            });
            bool completed = await copy;
            token.ThrowIfCancellationRequested();
            return new(Error: completed ? null : "DirTrail copy was aborted.");
        }),
        new("robosharp", "1.6.3 / " + FileVersionInfo.GetVersionInfo(Path.Combine(
            Environment.SystemDirectory, "robocopy.exe")).FileVersion, parallelism,
            (request, progress, token) => Robo(false, request, progress, token)),
        new("robosharp-j", "1.6.3 / J", parallelism,
            (request, progress, token) => Robo(false, request, progress, token, option: "UseUnbufferedIo")),
        new("robosharp-compress", "1.6.3 / COMPRESS", parallelism,
            (request, progress, token) => Robo(false, request, progress, token, option: "Compress")),
        new("framework", "1.0.2.1347 / completion check and retry", 1, Framework),
        new("portable", "1.6.3", null, (request, progress, token) => Robo(true, request, progress, token)),
        new("parcopy", File.Exists(pcp) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            File.ReadAllBytes(pcp))) : "unavailable", parallelism,
            (request, _, token) => Parcopy(pcp, request, token)),
    ];

    private static async Task<CopyResult> Robo(bool portable, CopyRequest request, Action<double> progress,
        CancellationToken token, string? option = null)
    {
        string assembly = portable ? "RoboSharp.Extensions" : "RoboSharp";
        var type = Load(assembly).GetExportedTypes().Single(t =>
            t.Name == (portable ? "RoboCommandPortable" : "RoboCommand") && !t.IsAbstract);
        object command;
        if (portable)
        {
            var factory = type.Assembly.GetType("RoboSharp.Extensions.StreamedCopierFactory", throwOnError: true)!
                .GetField("DefaultFactory")!.GetValue(null);
            command = type.GetConstructors().Single().Invoke([factory, null]);
        }
        else
        {
            var constructor = type.GetConstructors().Where(c => c.GetParameters().All(p => p.IsOptional))
                .OrderBy(c => c.GetParameters().Length).FirstOrDefault()
                ?? throw new NotSupportedException($"No default constructor for {type}.");
            command = constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray());
        }
        using var disposable = command as IDisposable;
        object copy = Get(command, "CopyOptions");
        Set(copy, "Source", request.Source);
        Set(copy, "Destination", request.Target);
        Set(copy, "CopySubdirectoriesIncludingEmpty", true);
        Set(copy, "MultiThreadedCopiesCount", request.Parallelism);
        if (option is not null) Set(copy, option, true);
        if (option == "Compress" && copy.GetType().GetProperty("CanEnableCompression")?.GetValue(null) is false)
            throw new NotSupportedException("This version of Robocopy does not support /COMPRESS.");
        object retry = Get(command, "RetryOptions");
        Set(retry, "RetryCount", 0);
        Set(retry, "RetryWaitTime", 0);
        object logging = Get(command, "LoggingOptions");
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Subscribe(command, "OnError", args => errors.Enqueue(args.ToString() ?? "Copy error"));
        Subscribe(command, "OnCommandError", args => errors.Enqueue(
            args.GetType().GetProperty("Error")?.GetValue(args)?.ToString() ?? args.ToString() ?? "Command error"));
        Subscribe(command, portable ? "OnCopyProgress" : "OnCopyProgressChanged", args =>
        {
            if (args.GetType().GetProperty("CurrentFileProgress")?.GetValue(args) is IConvertible value)
                progress(value.ToDouble(System.Globalization.CultureInfo.InvariantCulture));
        });
        Set(logging, "OutputAsUnicode", true);
        var start = type.GetMethods().Where(m => m.Name == "Start" && m.GetParameters().All(p => p.IsOptional))
            .OrderBy(m => m.GetParameters().Length).First();
        var stop = type.GetMethod("Stop", Type.EmptyTypes) ?? throw new MissingMethodException(type.FullName, "Stop");
        token.ThrowIfCancellationRequested();
        var work = (Task)start.Invoke(command, start.GetParameters().Select(p => p.DefaultValue).ToArray())!;
        using var registration = token.Register(() =>
        {
            try { stop.Invoke(command, null); }
            catch (Exception ex) { errors.Enqueue(ex.GetBaseException().Message); }
        });
        await work;
        token.ThrowIfCancellationRequested();
        object? results = type.GetMethod("GetResults", Type.EmptyTypes)?.Invoke(command, null);
        object? status = results?.GetType().GetProperty("Status")?.GetValue(results);
        object? exitCode = status?.GetType().GetProperty("ExitCode")?.GetValue(status);
        int? code = exitCode is null ? null : Convert.ToInt32(exitCode);
        return new(code, errors.IsEmpty && code is >= 0 and < 8 ? null :
            errors.IsEmpty ? $"RoboSharp exit status: {code?.ToString() ?? "missing"}" : string.Join(" | ", errors.Take(5)));
    }

    private static void Subscribe(object command, string name, Action<object> callback)
    {
        var evt = command.GetType().GetEvent(name);
        if (evt?.EventHandlerType is not Type handler) return;
        var parameters = handler.GetMethod("Invoke")!.GetParameters()
            .Select(p => System.Linq.Expressions.Expression.Parameter(p.ParameterType, p.Name)).ToArray();
        var body = System.Linq.Expressions.Expression.Invoke(
            System.Linq.Expressions.Expression.Constant(callback), parameters[^1]);
        evt.AddEventHandler(command, System.Linq.Expressions.Expression.Lambda(handler, body, parameters).Compile());
    }

    private static Task<CopyResult> Framework(CopyRequest request, Action<double> progress, CancellationToken token)
    {
        var method = Load("Corlib.Extensions").GetType("System.IO.FastFileOperations", throwOnError: true)!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "CopyToAsync" && m.GetParameters() is [var source, var target, ..] &&
                source.ParameterType == typeof(DirectoryInfo) && target.ParameterType == typeof(DirectoryInfo) &&
                m.GetParameters().Any(p => p.Name == "crawlerThreads"));
        var reportType = method.ReturnType.GetInterfaces().Single(t => t.Name == "IFileSystemReport");
        var operationProperty = reportType.GetProperty("Operation")!;
        var operationType = operationProperty.PropertyType;
        var abort = operationType.GetMethod("Abort")!;
        var wait = operationType.GetMethod("WaitTillDone", [typeof(TimeSpan)])!;
        var bytesTransferred = operationType.GetProperty("BytesTransferred")!;
        var exception = operationType.GetProperty("Exception")!;
        var source = new DirectoryInfo(request.Source);
        var target = new DirectoryInfo(request.Target);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            object report = method.Invoke(null, [source, target, request.Overwrite,
                false, false, true, false, null, null, 1, 1])!;
            object operation = operationProperty.GetValue(report)!;
            long previousBytes = -1;
            var idle = Stopwatch.StartNew();
            while (!(bool)wait.Invoke(operation, [TimeSpan.FromSeconds(1)])!)
            {
                long bytes = (long)bytesTransferred.GetValue(operation)!;
                if (bytes != previousBytes)
                {
                    previousBytes = bytes;
                    idle.Restart();
                }
                if (!token.IsCancellationRequested && idle.Elapsed < TimeSpan.FromSeconds(30)) continue;
                abort.Invoke(operation, null);
                if (!(bool)wait.Invoke(operation, [TimeSpan.FromSeconds(5)])!)
                    throw new CopyStillRunningException("FrameworkExtensions did not stop after Abort. Trial destination was retained.");
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new CopyResult(Error: "FrameworkExtensions stopped making progress for 30 seconds."));
            }
            token.ThrowIfCancellationRequested();
            if (exception.GetValue(operation) is Exception error)
                return Task.FromResult(new CopyResult(Error: error.GetBaseException().Message));
            if (HasAllEntries(source, target.FullName, token))
            {
                progress(100);
                return Task.FromResult(new CopyResult());
            }
        }
        return Task.FromResult(new CopyResult(Error: "FrameworkExtensions completed three times with missing or incomplete entries."));
    }

    private static bool HasAllEntries(DirectoryInfo source, string target, CancellationToken token)
    {
        foreach (var entry in source.EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(target, entry.Name);
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (!Path.Exists(path)) return false;
            }
            else if (entry is DirectoryInfo directory)
            {
                if (!Directory.Exists(path) || !HasAllEntries(directory, path, token)) return false;
            }
            else
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length != ((FileInfo)entry).Length) return false;
            }
        }
        return true;
    }

    private static async Task<CopyResult> Parcopy(string path, CopyRequest request, CancellationToken token)
    {
        if (!File.Exists(path)) throw new NotSupportedException($"pcp.exe unavailable: {path}");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        token.ThrowIfCancellationRequested();
        string[] entries = Directory.GetFileSystemEntries(request.Source);
        if (entries.Length == 0) return new(0);
        if (request.Overwrite) { start.ArgumentList.Add("-c"); start.ArgumentList.Add("overwrite"); }
        // Passing the source directory itself would nest it inside the existing destination.
        foreach (var argument in new[] { "-r", "-j", request.Parallelism.ToString(), "-t", request.Target, "--" })
            start.ArgumentList.Add(argument);
        foreach (string entry in entries)
            start.ArgumentList.Add(entry);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start)!;
        _ = process.Handle; // Keep the native handle open for exit-time counters.
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        await process.WaitForExitAsync();
        await output;
        string error = await errors;
        token.ThrowIfCancellationRequested();
        ProcessMetrics? metrics = null;
        try { metrics = ProcessMetrics.Read(process); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        return new(process.ExitCode, process.ExitCode == 0 ? null : error.Trim(), metrics);
    }

    private static Assembly Load(string name)
    {
        try { return Assembly.Load(name); }
        catch (FileNotFoundException ex) { throw new NotSupportedException($"{name} unavailable. Restore NuGet packages.", ex); }
    }

    private static object Get(object target, string name) =>
        target.GetType().GetProperty(name)?.GetValue(target) ?? throw new MissingMemberException(target.GetType().FullName, name);
    private static void Set(object target, string name, object value) =>
        (target.GetType().GetProperty(name) ?? throw new MissingMemberException(target.GetType().FullName, name))
            .SetValue(target, value);
}
