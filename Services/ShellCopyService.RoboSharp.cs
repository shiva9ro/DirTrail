using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using RoboSharp;

namespace DirTrail.Services;

public static partial class ShellCopyService
{
    private sealed record CopyItemPlan(string Source, string Staged, string Target, bool Directory);
    private sealed record CopyDestination(FileAttributes Attributes, long Length, DateTime Modified);
    private static bool CanReplaceCopyDestination(CopyItemPlan item, CopyDestination destination) =>
        !item.Directory && (destination.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool IsMergeDirectory(CopyDestination? destination) => destination is not null &&
        (destination.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static CopyDestination? ReadCopyDestination(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return new(attributes, 0, File.GetLastWriteTimeUtc(path));
            var file = new FileInfo(path);
            return new(attributes, file.Length, file.LastWriteTimeUtc);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    private sealed record CopyFilePlan(string Source, string Staged, long Length, DateTime LastWrite);
    private sealed record CopyJob(string Source, string Staging, bool Recursive,
        List<CopyFilePlan> Files, List<(string Source, string Staged)> Directories)
    {
        internal string[] RoboExclusions { get; set; } = Array.Empty<string>();
    }

    private static Dictionary<string, (string Name, CopyDestination State)>? ListCopyDestinations(
        string directory, long maxEntries, Func<bool> cancelled)
    {
        try
        {
            var entries = new Dictionary<string, (string Name, CopyDestination State)>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (cancelled() || entries.Count == maxEntries) return null;
                var attributes = entry.Attributes;
                long length = (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
                    entry is FileInfo file ? file.Length : 0;
                if (!entries.TryAdd(entry.Name, (entry.Name, new(attributes, length, entry.LastWriteTimeUtc)))) return null;
            }
            return entries;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool CanUseRoboExclusions(CopyJob job, List<string> excludedFiles)
    {
        // Use literal full paths so a file with the same name elsewhere can still be copied.
        // Leave room for RoboSharp's other switches in the Windows command line.
        if (excludedFiles.Count == 0 || job.Files.Count == 0 ||
            job.Source.Length + job.Staging.Length + excludedFiles.Sum(path => (long)path.Length + 3) > 24000 ||
            excludedFiles.Any(path => path.IndexOfAny(['*', '?', '"']) >= 0))
            return false;
        var excluded = new HashSet<string>(excludedFiles, StringComparer.OrdinalIgnoreCase);
        return !job.Files.Any(file => excluded.Contains(file.Source));
    }

    private static string CopyStagingPath(string target, Guid status)
        => Path.Combine(target, $".DirTrail-copy-{status:N}");

    static partial void TryCopyFileSystemItems(string[] paths, string target, IntPtr owner, string? name,
        Guid status, ref bool? result)
    {
        string staging = CopyStagingPath(target, status);
        var preflightTiming = System.Diagnostics.Stopwatch.StartNew();
        AppLog.Write("file-operation", $"kind=Copy phase=preflight-begin id={status:N} count={paths.Length} elapsedMs=0");
        bool networkTarget = NetworkLocation.IsNetwork(target);
        bool trace = networkTarget && AppLog.DetailedLogging;
        int tracedFiles = 0, tracedMoves = 0;
        void TraceDirectory(string stage, string path)
        {
            if (!trace) return;
            try
            {
                AppLog.Write("file-operation", $"kind=Copy phase={stage} id={status:N} attributes={File.GetAttributes(path)} path={path}");
            }
            catch (Exception ex)
            {
                AppLog.Write("file-operation", $"kind=Copy phase={stage} id={status:N} path={path}", ex);
            }
        }
        bool Cancelled() => OperationCenter.IsCancellationRequested(status);

        var jobs = new List<CopyJob>();
        var items = new List<CopyItemPlan>();
        var attributes = paths.Select(path => File.GetAttributes(path)).ToArray();
        var reserved = new HashSet<string>(paths.Select(path =>
            Path.Combine(target, name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)))),
            StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < paths.Length; index++)
        {
            if (Cancelled()) { result = false; return; }
            string source = Path.TrimEndingDirectorySeparator(paths[index]);
            string fileName = Path.GetFileName(source);
            string parent = Path.GetDirectoryName(source)!;
            string output = Path.Combine(target, name ?? fileName);
            bool isDirectory = attributes[index].HasFlag(FileAttributes.Directory);
            if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase))
            {
                string extension = isDirectory ? "" : Path.GetExtension(fileName);
                string stem = isDirectory ? fileName : Path.GetFileNameWithoutExtension(fileName);
                for (int suffix = 1; ; suffix++)
                {
                    string duplicate = suffix == 1 ? $"{stem} - Copy" : $"{stem} - Copy ({suffix})";
                    output = Path.Combine(target, duplicate + extension);
                    if (!Path.Exists(output) && reserved.Add(output)) break;
                }
            }

            // Keep selected files from the same directory in one Robocopy process.
            // Each selected folder gets its own recursive job and staging subtree.
            var job = isDirectory ? null : jobs.FirstOrDefault(candidate => !candidate.Recursive &&
                string.Equals(candidate.Source, parent, StringComparison.OrdinalIgnoreCase));
            if (job is null)
            {
                string batch = Path.Combine(staging, jobs.Count.ToString());
                job = new(isDirectory ? source : parent, isDirectory ? Path.Combine(batch, fileName) : batch,
                    isDirectory, new(), new());
                jobs.Add(job);
            }
            string staged = isDirectory ? job.Staging : Path.Combine(job.Staging, fileName);
            var item = new CopyItemPlan(source, staged, output, isDirectory);
            items.Add(item);

            FileSystemInfo entry = isDirectory ? new DirectoryInfo(source) : new FileInfo(source);
            if (!AddCopyEntries(entry, staged, attributes[index], job, Cancelled))
            {
                // Shell retains its handling of reparse points, including cloud placeholders.
                if (Cancelled()) result = false;
                return;
            }
        }

        // Publish whole new subtrees by rename. For existing directories publish only their children.
        var publish = new List<CopyItemPlan>();
        var mergeParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var preflightListings = new Dictionary<string, Dictionary<string, (string Name, CopyDestination State)>>(StringComparer.OrdinalIgnoreCase);
        ILookup<string?, CopyItemPlan>? plannedChildren = null;
        IEnumerable<CopyItemPlan> MergeChildren(CopyItemPlan item)
        {
            plannedChildren ??= jobs.Where(job => job.Recursive)
                .SelectMany(job => job.Directories.Skip(1).Select(entry => new CopyItemPlan(entry.Source, entry.Staged, "", true))
                    .Concat(job.Files.Select(entry => new CopyItemPlan(entry.Source, entry.Staged, "", false))))
                .ToLookup(entry => Path.GetDirectoryName(entry.Staged), StringComparer.OrdinalIgnoreCase);
            mergeParents.Add(item.Target);
            return plannedChildren[item.Staged].Select(child =>
                child with { Target = Path.Combine(item.Target, Path.GetFileName(child.Staged)) });
        }
        bool MergeParentsAreCurrent(string path)
        {
            for (string? parent = Path.GetDirectoryName(path);
                parent is not null && mergeParents.Contains(parent); parent = Path.GetDirectoryName(parent))
                if (!IsMergeDirectory(ReadCopyDestination(parent))) return false;
            return true;
        }
        CopyDestination? PreflightDestination(string path)
        {
            string? parent = Path.GetDirectoryName(path);
            string leaf = Path.GetFileName(path);
            if (parent is not null && !leaf.Contains('~') && !leaf.EndsWith('.') && !leaf.EndsWith(' ') &&
                preflightListings.TryGetValue(parent, out var listing))
            {
                if (!listing.TryGetValue(leaf, out var entry)) return null;
                if (entry.Name == leaf) return entry.State;
            }
            // Ask the filesystem about short-name aliases and case differences.
            return ReadCopyDestination(path);
        }
        void PlanPublication(CopyItemPlan item)
        {
            if (Cancelled()) return;
            if (!item.Directory || !IsMergeDirectory(PreflightDestination(item.Target)))
            {
                publish.Add(item);
                return;
            }
            var children = MergeChildren(item).ToArray();
            // Avoid scanning a large, mostly unrelated directory for a small selection.
            if (networkTarget && children.Length >= 8 && !preflightListings.ContainsKey(item.Target) &&
                ListCopyDestinations(item.Target, Math.Max(256, 4L * children.Length), Cancelled) is { } listing)
                preflightListings.Add(item.Target, listing);
            foreach (var child in children) PlanPublication(child);
        }
        foreach (var item in items) PlanPublication(item);
        if (Cancelled()) { result = false; return; }

        var existing = new Dictionary<string, CopyDestination>(StringComparer.OrdinalIgnoreCase);
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in publish)
        {
            if (Cancelled()) { result = false; return; }
            if (PreflightDestination(item.Target) is not { } state) continue;
            if (CanReplaceCopyDestination(item, state))
                existing[item.Target] = state;
            else
            {
                skipped.Add(item.Staged);
                OperationCenter.Issue(status, UiText.Format("CopyUnsupportedConflict", item.Target), OperationIssueKind.Unsupported);
            }
        }
        preflightListings.Clear();
        AppLog.Write("file-operation", $"kind=Copy phase=preflight-end id={status:N} conflicts={existing.Count} elapsedMs={preflightTiming.ElapsedMilliseconds}");
        OperationDecision decision = existing.Count == 0 ? OperationDecision.Proceed
            : OperationCenter.Confirm(status, new("CopyConflictPrompt", "OperationReplace", existing.Keys.ToArray(), CanSkip: true,
                Items: publish.Where(item => !skipped.Contains(item.Staged) && existing.ContainsKey(item.Target))
                    .Select(item => new OperationPromptItem(item.Source, item.Target, item.Directory)).ToArray()));
        if (decision == OperationDecision.Cancel) { result = false; return; }
        if (decision == OperationDecision.Skip)
        {
            skipped.UnionWith(publish.Where(item => existing.ContainsKey(item.Target)).Select(item => item.Staged));
        }
        var filteredJobs = new HashSet<CopyJob>();
        if (skipped.Count > 0)
        {
            publish.RemoveAll(item => skipped.Contains(item.Staged));
            bool IsSkipped(string path)
            {
                for (string? current = path; current is not null && current != staging; current = Path.GetDirectoryName(current))
                    if (skipped.Contains(current)) return true;
                return false;
            }
            foreach (var job in jobs)
            {
                if (!job.Recursive)
                    job.Files.RemoveAll(file => skipped.Contains(file.Staged));
                else if (!skipped.Contains(job.Staging))
                {
                    var excludedFiles = new List<string>();
                    job.Files.RemoveAll(file =>
                    {
                        if (!IsSkipped(file.Staged)) return false;
                        excludedFiles.Add(file.Source);
                        return true;
                    });
                    int removedDirectories = job.Directories.RemoveAll(dir => IsSkipped(dir.Staged));
                    if (removedDirectories == 0 && networkTarget && CanUseRoboExclusions(job, excludedFiles))
                        job.RoboExclusions = excludedFiles.ToArray();
                    else if (removedDirectories > 0 || excludedFiles.Count > 0)
                        filteredJobs.Add(job);
                }
            }
            jobs.RemoveAll(job => job.Recursive ? skipped.Contains(job.Staging) : job.Files.Count == 0);
        }
        if (publish.Count == 0) { result = true; return; }

        bool preferRoboSharp = jobs.Any(job => job.Recursive) || jobs.Sum(job => job.Files.Count) > 1;
        long totalBytes = jobs.SelectMany(job => job.Files).Sum(file => file.Length);
        long doneBytes = 0;
        double displayedBytes = 0;
        object progressGate = new();
        var copied = new CopySink(paths, target, status);
        bool remembered = false;
        void RememberMutation()
        {
            if (_replaying || remembered) return;
            remembered = true;
            lock (HistoryGate) _redoCopies.Clear();
        }
        void Report(double bytes)
        {
            if (totalBytes == 0) return;
            lock (progressGate)
            {
                if (bytes <= displayedBytes) return;
                displayedBytes = bytes;
                OperationCenter.Progress(status, 1000, (uint)Math.Min(990, bytes / totalBytes * 1000));
            }
        }

        OperationCenter.Progress(status, 0, 0);
        try
        {
            Directory.CreateDirectory(staging);
            TraceDirectory("staging-created", staging);
            foreach (var job in jobs)
            {
                if (Cancelled()) { result = false; return; }
                Directory.CreateDirectory(job.Staging);
                TraceDirectory("batch-created", job.Staging);
                TraceDirectory("source-directory", job.Source);
                // Filtered jobs without exact exclusions use only the selected CopyFile2 paths.
                bool complete = preferRoboSharp && !filteredJobs.Contains(job) &&
                    RunRoboSharp(job, status, bytes => Report(doneBytes + bytes));
                TraceDirectory("batch-after-transfer", job.Staging);
                TraceDirectory("staging-after-transfer", staging);
                if (Cancelled()) { result = false; return; }

                foreach (var directory in job.Directories)
                    Directory.CreateDirectory(directory.Staged);
                foreach (var file in job.Files)
                {
                    if (Cancelled()) { result = false; return; }
                    var stamp = new FileInfo(file.Source);
                    VerifyCopySource(stamp, file);
                    if (trace && tracedFiles++ < 16)
                        AppLog.Write("file-operation-item", $"kind=Copy phase=source-verified id={status:N} bytes={file.Length} attributes={stamp.Attributes} source={file.Source}");
                    var staged = new FileInfo(file.Staged);
                    bool copiedByRoboSharp = staged.Exists && !staged.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                        staged.Length == file.Length &&
                        (complete || SameStagedContents(file, staged, Cancelled));
                    if (Cancelled()) { result = false; return; }
                    if (!copiedByRoboSharp)
                    {
                        if (staged.Exists) DeleteStagedFile(staged.FullName);
                        while (true)
                        {
                            if (Cancelled()) { result = false; return; }
                            if (AppLog.DetailedLogging)
                                AppLog.Write("file-operation-item", $"kind=Copy engine=CopyFile2 source={file.Source} id={status:N}");
                            try
                            {
                                if (!CopyWithCopyFile2(file, Cancelled, bytes => Report(doneBytes + bytes)))
                                { result = false; return; }
                                break;
                            }
                            catch (Exception ex) when (!_replaying &&
                                ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
                            {
                                var prompt = new OperationPrompt("OperationLockedCopyPrompt", "OperationRetry", [file.Source]);
                                if (OperationCenter.Confirm(status, prompt) != OperationDecision.Proceed || Cancelled())
                                {
                                    OperationCenter.RequestCancellation(status);
                                    OperationCenter.Issue(status, $"{file.Source}: {ex.Message}",
                                        errorCode: ex.HResult, path: file.Source, reviewed: true);
                                    result = false;
                                    return;
                                }
                                // The source may have changed while the user was closing the locking app.
                                VerifyCopySource(new FileInfo(file.Source), file);
                                if (File.Exists(file.Staged)) DeleteStagedFile(file.Staged);
                            }
                        }
                        stamp.Refresh();
                        VerifyCopySource(stamp, file);
                    }
                    doneBytes += file.Length;
                    Report(doneBytes);
                }

                if (job.Recursive)
                {
                    var expected = new HashSet<string>(job.Files.Select(file => file.Staged)
                        .Concat(job.Directories.Skip(1).Select(dir => dir.Staged)), StringComparer.OrdinalIgnoreCase);
                    foreach (var directory in job.Directories)
                    {
                        if (Cancelled()) { result = false; return; }
                        if (new DirectoryInfo(directory.Staged).EnumerateFileSystemInfos()
                            .Any(entry => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                                !expected.Remove(entry.FullName)))
                            throw new IOException($"コピー中にフォルダーの内容が変更されました: {job.Source}");
                    }
                    if (expected.Count != 0)
                        throw new IOException($"コピー中にフォルダーの内容が変更されました: {job.Source}");
                    foreach (var directory in job.Directories.AsEnumerable().Reverse())
                        Directory.SetLastWriteTimeUtc(directory.Staged, Directory.GetLastWriteTimeUtc(directory.Source));
                }
            }

            OperationCenter.Progress(status, 100, 99);
            for (int index = 0; index < publish.Count; index++)
            {
                var item = publish[index];
                if (Cancelled()) { result = false; return; }
                if (!MergeParentsAreCurrent(item.Target))
                {
                    OperationCenter.Issue(status, $"コピー先フォルダーが変更されました: {item.Target}");
                    continue;
                }
                var current = ReadCopyDestination(item.Target);
                existing.TryGetValue(item.Target, out var approved);
                if (current is null)
                {
                    try
                    {
                        if (item.Directory) Directory.Move(item.Staged, item.Target);
                        else File.Move(item.Staged, item.Target, overwrite: false);
                        if (trace && tracedMoves++ < 16)
                            AppLog.Write("file-operation-item", $"kind=Copy phase=move-complete id={status:N} target={item.Target}");
                        RememberMutation();
                        copied.Results.Add((item.Source, item.Target));
                        OperationCenter.ItemCompleted(status);
                        continue;
                    }
                    catch (IOException) when ((current = ReadCopyDestination(item.Target)) is not null)
                    {
                        // A new collision appeared after planning.
                    }
                }

                if (item.Directory && IsMergeDirectory(current))
                {
                    publish.InsertRange(index + 1, MergeChildren(item));
                    continue;
                }
                if (!CanReplaceCopyDestination(item, current!))
                {
                    OperationCenter.Issue(status, UiText.Format("CopyUnsupportedConflict", item.Target), OperationIssueKind.Unsupported);
                    continue;
                }
                if (current != approved)
                {
                    var lateDecision = OperationCenter.Confirm(status,
                        new("CopyConflictPrompt", "OperationReplace", new[] { item.Target }, CanSkip: true,
                            Items: new[] { new OperationPromptItem(item.Source, item.Target, item.Directory) }));
                    if (lateDecision == OperationDecision.Cancel) { result = false; return; }
                    if (lateDecision == OperationDecision.Skip) continue;
                }
                if (Cancelled()) { result = false; return; }
                if (!MergeParentsAreCurrent(item.Target) || ReadCopyDestination(item.Target) != current)
                {
                    OperationCenter.Issue(status, $"確認後にコピー先が変更されました: {item.Target}");
                    continue;
                }
                File.Move(item.Staged, item.Target, overwrite: true);
                if (trace && tracedMoves++ < 16)
                    AppLog.Write("file-operation-item", $"kind=Copy phase=move-complete id={status:N} target={item.Target}");
                OperationCenter.ItemCompleted(status);
                RememberMutation();
                if (!_replaying)
                    InvalidateTransferHistory(false, paths, target, "copy-collision", affectedTargets: new[] { item.Target });
                copied.Results.RemoveAll(entry => IsSameOrChild(entry.Target, item.Target));
            }
            result = true;
        }
        finally
        {
            if (!_replaying) RecordCopies(copied, move: false, paths, target);
            long cleanupStart = Environment.TickCount64;
            string cleanupPath = staging;
            string cleanupStage = "exists-false";
            if (trace) AppLog.Write("file-operation", $"kind=Copy phase=cleanup-start id={status:N} path={staging}");
            try
            {
                if (Directory.Exists(staging))
                {
                    cleanupStage = "enumerate";
                    var root = new DirectoryInfo(staging);
                    PrepareStagingDirectory(root);
                    foreach (var entry in root.EnumerateFileSystemInfos("*", new EnumerationOptions
                    { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    {
                        cleanupPath = entry.FullName;
                        cleanupStage = entry is DirectoryInfo ? "prepare-directory" : "delete-file";
                        if (entry is DirectoryInfo directory) PrepareStagingDirectory(directory);
                        else DeleteStagedFile(entry.FullName);
                        cleanupStage = "enumerate";
                        cleanupPath = staging;
                    }
                    cleanupStage = "delete-directory";
                    Directory.Delete(staging, recursive: true);
                    cleanupStage = "deleted";
                }
                if (trace) AppLog.Write("file-operation", $"kind=Copy phase=cleanup-end id={status:N} stage={cleanupStage} elapsedMs={Environment.TickCount64 - cleanupStart}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("file-operation", $"kind=Copy phase=cleanup-failed id={status:N} stage={cleanupStage} elapsedMs={Environment.TickCount64 - cleanupStart} path={cleanupPath} reason={ex.Message}", ex);
                OperationCenter.Issue(status, $"一時コピーを削除できませんでした: {staging}");
                DiagnoseDeleteFailure(status, staging);
            }
        }
    }

    private static void VerifyCopySource(FileInfo source, CopyFilePlan plan)
    {
        if (source.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            source.Length != plan.Length || source.LastWriteTimeUtc != plan.LastWrite)
            throw new IOException($"コピー中にコピー元が変更されました: {source.FullName}");
    }

    private static bool AddCopyEntries(FileSystemInfo source, string staged, FileAttributes attributes, CopyJob job,
        Func<bool> cancelled)
    {
        if (cancelled() || attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        if (source is FileInfo file)
        {
            job.Files.Add(new(file.FullName, staged, file.Length, file.LastWriteTimeUtc));
            return true;
        }
        job.Directories.Add((source.FullName, staged));
        foreach (var entry in ((DirectoryInfo)source).EnumerateFileSystemInfos())
            if (!AddCopyEntries(entry, Path.Combine(staged, entry.Name), entry.Attributes, job, cancelled))
                return false;
        return true;
    }

    private static bool RunRoboSharp(CopyJob job, Guid status, Action<double> progress)
    {
        string executable = Path.Combine(Environment.SystemDirectory, "robocopy.exe");
        if (!File.Exists(executable) || (!job.Recursive &&
            job.Source.Length + job.Staging.Length + job.Files.Sum(file => Path.GetFileName(file.Source).Length + 3) > 24000))
            return false;

        using var command = new RoboCommand { StopIfDisposing = false };
        command.Configuration.RoboCopyExe = executable;
        command.CopyOptions.Source = job.Source;
        command.CopyOptions.Destination = job.Staging;
        if (job.Recursive)
        {
            command.CopyOptions.CopySubdirectoriesIncludingEmpty = true;
            command.CopyOptions.DirectoryCopyFlags = "DAT";
            command.SelectionOptions.ExcludeJunctionPoints = true;
            if (job.RoboExclusions.Length > 0)
                command.SelectionOptions.AddFileExclusion(job.RoboExclusions);
        }
        else
            command.CopyOptions.AddFileFilter(job.Files.Select(file => Path.GetFileName(file.Source)));
        command.CopyOptions.MultiThreadedCopiesCount = 8;
        command.CopyOptions.CopyFlags = "DAT";
        command.CopyOptions.CopySymbolicLink = true;
        command.RetryOptions.RetryCount = 0;
        command.RetryOptions.RetryWaitTime = 0;
        command.LoggingOptions.OutputAsUnicode = true;
        command.LoggingOptions.IncludeFullPathNames = true;

        var byPath = job.Files.ToDictionary(file => file.Source, StringComparer.OrdinalIgnoreCase);
        var byName = job.Files.GroupBy(file => Path.GetFileName(file.Source), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(),
                StringComparer.OrdinalIgnoreCase);
        var transferred = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var progressGate = new object();
        double transferredBytes = 0;
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        command.OnCopyProgressChanged += (_, args) =>
        {
            string? path = args.CurrentFile?.Name?.Trim('"');
            if (string.IsNullOrEmpty(path) || !double.IsFinite(args.CurrentFileProgress)) return;
            if (!byPath.TryGetValue(path, out var file) && !byName.TryGetValue(Path.GetFileName(path), out file))
                return;
            lock (progressGate)
            {
                double bytes = file.Length * Math.Clamp(args.CurrentFileProgress / 100, 0, 1);
                double previous = transferred.GetValueOrDefault(file.Source);
                if (bytes <= previous) return;
                transferred[file.Source] = bytes;
                transferredBytes += bytes - previous;
                progress(transferredBytes);
            }
        };
        command.OnError += (_, args) => errors.Enqueue(args.Error + " " + args.ErrorDescription);
        command.OnCommandError += (_, args) => errors.Enqueue(args.Error);

        try
        {
            if (OperationCenter.IsCancellationRequested(status)) return false;
            var transferTiming = System.Diagnostics.Stopwatch.StartNew();
            AppLog.Write("file-operation", $"kind=Copy engine=RoboSharp phase=start-begin count={job.Files.Count} id={status:N} elapsedMs=0");
            var copy = command.StartAsync();
            AppLog.Write("file-operation", $"kind=Copy engine=RoboSharp phase=start-returned count={job.Files.Count} id={status:N} elapsedMs={transferTiming.ElapsedMilliseconds}");
            bool stopRequested = false;
            while (!copy.IsCompleted)
            {
                if (!stopRequested && OperationCenter.IsCancellationRequested(status))
                {
                    try { command.Stop(); stopRequested = true; }
                    catch (InvalidOperationException) { /* The process may still be starting. */ }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        AppLog.Write("file-operation", $"kind=Copy engine=RoboSharp phase=stop id={status:N}", ex);
                        stopRequested = true;
                    }
                }
                Task.WhenAny(copy, Task.Delay(100)).GetAwaiter().GetResult();
            }

            if (OperationCenter.IsCancellationRequested(status)) return false;
            var result = copy.GetAwaiter().GetResult();
            int? exitCode = (int?)result?.Status?.ExitCode;
            if (!errors.IsEmpty || exitCode is null or < 0 or >= 8)
                throw new IOException(errors.TryPeek(out string? error) ? error : $"Robocopy 終了コード: {exitCode}");
            progress(job.Files.Sum(file => file.Length));
            AppLog.Write("file-operation", $"kind=Copy engine=RoboSharp phase=transferred id={status:N} elapsedMs={transferTiming.ElapsedMilliseconds}");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Write("file-operation", $"kind=Copy engine=RoboSharp fallback=CopyFile2 id={status:N}", ex);
            return false;
        }
    }

    private static bool SameStagedContents(CopyFilePlan file, FileInfo staged, Func<bool> cancelled)
    {
        if (staged.LastWriteTimeUtc != file.LastWrite) return false;
        try
        {
            // A same-size partial transfer can contain preallocated zeros or
            // an incomplete alternate stream. Verify every stream before reuse.
            var sourceStreams = ReadCopyStreams(file.Source);
            var destinationStreams = ReadCopyStreams(file.Staged);
            if (sourceStreams is null || destinationStreams is null ||
                !sourceStreams.SequenceEqual(destinationStreams))
                return false;

            byte[] sourceBuffer = new byte[128 * 1024];
            byte[] targetBuffer = new byte[sourceBuffer.Length];
            foreach (var stream in sourceStreams)
            {
                string suffix = stream.Key == "::$DATA" ? "" : stream.Key;
                using var source = File.OpenRead(ExtendedCopyPath(file.Source) + suffix);
                using var destination = File.OpenRead(ExtendedCopyPath(file.Staged) + suffix);
                while (!cancelled())
                {
                    int count = source.ReadAtLeast(sourceBuffer, sourceBuffer.Length, false);
                    int copied = destination.ReadAtLeast(targetBuffer, count, false);
                    if (copied != count || !sourceBuffer.AsSpan(0, count).SequenceEqual(targetBuffer.AsSpan(0, copied)))
                        return false;
                    if (count != 0) continue;
                    if (destination.ReadByte() != -1) return false;
                    break;
                }
                if (cancelled()) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static SortedDictionary<string, long>? ReadCopyStreams(string path)
    {
        IntPtr search = FindFirstStreamW(ExtendedCopyPath(path), 0, out var stream, 0);
        if (search == new IntPtr(-1)) return null;
        try
        {
            var streams = new SortedDictionary<string, long>(StringComparer.Ordinal);
            do { streams.Add(stream.Name, stream.Length); }
            while (FindNextStreamW(search, out stream));
            return Marshal.GetLastWin32Error() == 38 ? streams : null; // ERROR_HANDLE_EOF
        }
        finally { FindClose(search); }
    }

    private static void PrepareStagingDirectory(DirectoryInfo directory)
    {
        // Robocopy can copy the source parent's ReadOnly flag even for a file filter.
        var attributes = directory.Attributes;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException(directory.FullName);
        if ((attributes & FileAttributes.ReadOnly) != 0)
            directory.Attributes = attributes & ~FileAttributes.ReadOnly;
    }

    private static void DeleteStagedFile(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) == FileAttributes.ReadOnly)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    private static bool CopyWithCopyFile2(CopyFilePlan file, Func<bool> cancelled, Action<long> progress)
    {
        CopyFile2Callback callback = (message, _) =>
        {
            if (cancelled()) return 1; // COPYFILE2_PROGRESS_CANCEL
            if (Marshal.ReadInt32(message) == 2) // COPYFILE2_CALLBACK_CHUNK_FINISHED
                progress(Math.Clamp(Marshal.PtrToStructure<CopyFile2ChunkFinished>(message).TotalBytesTransferred,
                    0, file.Length));
            return 0;
        };
        var parameters = new CopyFile2Parameters
        {
            Size = (uint)Marshal.SizeOf<CopyFile2Parameters>(),
            Flags = 1, // COPY_FILE_FAIL_IF_EXISTS
            Progress = Marshal.GetFunctionPointerForDelegate(callback)
        };
        int hr = CopyFile2(ExtendedCopyPath(file.Source), ExtendedCopyPath(file.Staged), ref parameters);
        GC.KeepAlive(callback);
        if (cancelled()) return false;
        Marshal.ThrowExceptionForHR(hr);
        return true;
    }

    private static string ExtendedCopyPath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
        path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CopyFile2Callback(IntPtr message, IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyFile2ChunkFinished
    {
        public uint Type;
        public uint Padding;
        public uint StreamNumber;
        public uint Flags;
        public IntPtr Source;
        public IntPtr Destination;
        public long ChunkNumber;
        public long ChunkSize;
        public long StreamSize;
        public long StreamBytesTransferred;
        public long TotalFileSize;
        public long TotalBytesTransferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyFile2Parameters
    {
        public uint Size;
        public uint Flags;
        public IntPtr Cancel;
        public IntPtr Progress;
        public IntPtr Context;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int CopyFile2(string source, string destination, ref CopyFile2Parameters parameters);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CopyStreamInfo
    {
        public long Length;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string path, int level, out CopyStreamInfo stream, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(IntPtr search, out CopyStreamInfo stream);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr search);
}
