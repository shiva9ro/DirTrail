using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests
{
    [Trait("Category", "Fixture")]
    public sealed class SearchCoordinationTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "DirTrail-SearchTest-" + Guid.NewGuid().ToString("N"));
        public SearchCoordinationTests()
        {
            Directory.CreateDirectory(root);
            for (int i = 0; i < 16; i++)
            {
                var folder = Path.Combine(root, "needle-folder-" + i, "child");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "needle.txt"), "text");
                File.WriteAllText(Path.Combine(folder, "document.pdf"), "not used as PDF");
            }
            Directory.CreateDirectory(Path.Combine(root, "needle-empty"));
        }
        [Fact]
        public async Task ParallelEnumerationPreservesNamesAndEmptyFolders()
        {
            var one = new SearchOptions { Mode = SearchMode.Names, EnumerationParallelism = 1 };
            var serial = await FileSearch.SearchAsync(root, "needle", one, null, CancellationToken.None);
            var parallel = await FileSearch.SearchAsync(root, "needle", one with { EnumerationParallelism = 4 }, null, CancellationToken.None);
            Assert.Equal(serial.Results.Select(x => x.Path).Order(), parallel.Results.Select(x => x.Path).Order());
            Assert.Equal(33, parallel.Results.Count);
            Assert.Contains(parallel.Results, x => x.Path.EndsWith("needle-empty") && x.IsDirectory);
        }

        [Theory]
        [InlineData(4, false, 1, 3)]
        [InlineData(4, true, 2, 2)]
        [InlineData(8, false, 3, 5)]
        [InlineData(8, true, 5, 3)]
        [InlineData(12, false, 4, 8)]
        [InlineData(12, true, 8, 4)]
        public void SearchPresetsLeaveCapacityForDiscoveryAndDocuments(int total, bool preferRipgrep, int expectedRg, int expectedShared)
        {
            int rg = SearchOptions.GetRipgrepThreads(total, preferRipgrep);
            Assert.Equal(expectedRg, rg);
            Assert.Equal(expectedShared, total - rg);
        }

        [Fact]
        public async Task TargetFiltersResultsWithoutPruningDescendants()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var folders = await FileSearch.SearchAsync(root, "needle",
                new SearchOptions { Target = SearchTarget.Folders, Mode = SearchMode.Both, Extensions = "pdf" },
                null, timeout.Token);
            Assert.Equal(17, folders.Results.Count);
            Assert.All(folders.Results, row => Assert.True(row.IsDirectory));

            var files = await FileSearch.SearchAsync(root, "needle",
                new SearchOptions { Target = SearchTarget.Files },
                null, timeout.Token);
            Assert.Equal(16, files.Results.Count);
            Assert.All(files.Results, row => Assert.False(row.IsDirectory));
        }

        [Fact]
        public async Task NoHitsStillReportsProgressAndCompletion()
        {
            var snapshots = new List<SearchProgress>();
            var report = await FileSearch.SearchAsync(root, "no-match", new SearchOptions { EnumerationParallelism = 4 }, null,
                CancellationToken.None, snapshots.Add);
            Assert.Empty(report.Results);
            Assert.NotEmpty(snapshots);
            Assert.True(snapshots[^1].EnumerationComplete);
            Assert.Equal(34, snapshots[^1].Directories);
            Assert.Equal(32, snapshots[^1].Files);
            Assert.Equal(0, snapshots[^1].ContentTotal);
        }
        [Fact]
        public async Task BrokenPdfsCompleteAllQueuedFilesWithoutHanging()
        {
            SearchProgress? last = null;
            var report = await FileSearch.SearchAsync(root, "x", new SearchOptions {
                Mode = SearchMode.Contents, Extensions = "pdf", EnumerationParallelism = 4, Parallelism = 8
                }, null, CancellationToken.None, value => last = value);
            Assert.Equal(16, report.FailedFiles);
            Assert.NotNull(last);
            Assert.True(last.EnumerationComplete);
            Assert.Equal(16, last.ContentTotal);
            Assert.Equal(last.ContentTotal, last.ContentCompleted);
        }
        [Fact]
        public async Task FinalSummarySeparatesTextExcludedAndUnsupportedFiles()
        {
            File.WriteAllText(Path.Combine(root, "macro.docm"), "ignored");
            var report = await FileSearch.SearchAsync(root, "absent-query", new SearchOptions
            {
                Mode = SearchMode.Contents, ContentExcludedExtensions = "pdf"
            }, null, CancellationToken.None);
            Assert.Equal(33, report.FilesFound);
            Assert.Equal(16, report.TextCandidates);
            Assert.Equal(16, report.ExcludedContentFiles);
            Assert.Equal(1, report.UnsupportedContentFiles);
            Assert.Equal(0, report.DocumentCandidates);
        }
        [Fact]
        public async Task ResultLimitAndCancellationDoNotBlockNextSearch()
        {
            var options = new SearchOptions { EnumerationParallelism = 4, MaxResults = 1 };
            var report = await FileSearch.SearchAsync(root, "needle", options, null, CancellationToken.None);
            Assert.True(report.Limited);
            Assert.Single(report.Results);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileSearch.SearchAsync(root, "needle", options, null, cancelled.Token));
            report = await FileSearch.SearchAsync(root, "needle", options with { MaxResults = 100 }, null, CancellationToken.None);
            Assert.Equal(33, report.Results.Count);
        }
        [Fact]
        public void TimingAggregatesConcurrentScopesAndHandlesUnusedStage()
        {
            var timing = new FileSearch.SearchTiming();
            long origin = System.Diagnostics.Stopwatch.GetTimestamp();
            Assert.Contains("count=0", timing.Describe(origin));
            Assert.Contains("lastEndMs=-1.000", timing.Describe(origin));
            Parallel.For(0, 1000, _ => { using var scope = timing.Measure(); });
            Assert.StartsWith("count=1000 ", timing.Describe(origin));
            Assert.DoesNotContain("lastEndMs=-", timing.Describe(origin));
        }
        [Fact]
        public void RipgrepStatsRemainSeparateFromNullDelimitedMatchPaths()
        {
            Assert.Equal(4572, SearchProcess.ParseRipgrepFilesSearched("C:\\hit.txt\0\n1 files contained matches\n4572 files searched\n"));
            Assert.Equal(0, SearchProcess.ParseRipgrepFilesSearched("\n0 files searched\n"));
            Assert.Null(SearchProcess.ParseRipgrepFilesSearched("C:\\hit.txt\0"));
        }
        [Fact]
        public async Task RipgrepCountReportsMatchingAndNonmatchingFiles()
        {
            string? rg = SearchTools.Resolve("rg", "");
            if (rg is null) return;
            string[] matches = Array.Empty<string>();
            int completed = 0, searched = -1;
            await SearchProcess.MatchAsync(rg,
                ["--no-config", "--no-ignore", "--count", "--include-zero", "--max-count", "1", "--stats", "--null", "--with-filename", "--fixed-strings", "--", "text", root],
                "text", false, true, 0, CancellationToken.None,
                pathMatch: path => matches = [.. matches, path],
                filesSearched: count => searched = count,
                fileCompleted: _ => completed++);
            Assert.Equal(32, completed);
            Assert.Equal(32, searched);
            Assert.Equal(16, matches.Length);
            Assert.All(matches, path => Assert.EndsWith("needle.txt", path));
        }
        [Fact]
        public void RipgrepFailuresCountDistinctPathsAcrossChunksAndBeyondLogLimit()
        {
            var counter = new SearchProcess.RipgrepErrorCounter();
            string errors = @"rg: C:\locked\one.vsidx: 使用中 (os error 32)" + "\r\n"
                + @"rg: c:\LOCKED\one.vsidx: 使用中 (os error 32)" + "\n"
                + new string('x', 9000) + "\n"
                + @"rg: \\server\share\two.txt: Access denied (os error 5)" + "\n"
                + "regex parse error:\n" + @"rg: C:\locked\three.txt: denied";
            foreach (char c in errors) counter.Append(c.ToString());
            counter.CompleteLine();
            Assert.Equal(3, counter.Count);
            Assert.Equal(3, new SearchProcess.RipgrepFailure("error", counter.Count).FailedPaths);
            Assert.Equal(1, new SearchProcess.RipgrepFailure("unknown error", 0).FailedPaths);
        }
        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}

namespace DirTrail.Services
{
    internal static class AppLog
    {
        public static bool DetailedLogging => false;
        public static void Write(string category, string message) { }
    }
}
