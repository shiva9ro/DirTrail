using System.Diagnostics;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace DirTrail.Tests;

// Existing native/static-state checks retain process isolation. New logic tests use Fact/Theory directly.
public class ScriptTests(ITestOutputHelper output)
{
    private static readonly HashSet<string> Converted = ["BulkCollection", "IncrementalRefresh", "DropPolicy"];
    private static string Root {
        get {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DirTrail.csproj"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("Run from a repository checkout.");
        }
    }
    public static IEnumerable<object[]> SafeCases() => Cases("Safe");
    public static IEnumerable<object[]> FixtureCases() => Cases("Fixture");
    private static IEnumerable<object[]> Cases(string group)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "tests", "test-manifest.json")));
        return json.RootElement.EnumerateArray()
            .Where(e => e.GetProperty("Group").GetString() == group)
            .Select(e => e.GetProperty("Name").GetString()!)
            .Where(n => !Converted.Contains(n)).Select(n => new object[] {n}).ToArray();
    }
    [Theory, MemberData(nameof(SafeCases)), Trait("Category", "Safe")]
    public Task Safe(string name) => Run(name);
    [Theory, MemberData(nameof(FixtureCases)), Trait("Category", "Fixture")]
    public Task Fixture(string name) => Run(name);
    private async Task Run(string name)
    {
        Assert.True(OperatingSystem.IsWindows(), "Windows is required.");
        var start = new ProcessStartInfo("pwsh.exe") {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Root
        };
        foreach (var arg in new[] {"-NoProfile", "-NonInteractive", "-File", Path.Combine(Root, "tests", $"Test-{name}.ps1")}) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("PowerShell 7 could not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        bool timedOut = false;
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) {
            timedOut = true;
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        output.WriteLine(await stdout); output.WriteLine(await stderr);
        Assert.False(timedOut, $"{name} exceeded 60 seconds.");
        Assert.True(process.ExitCode == 0, $"{name} failed with exit code {process.ExitCode}; see test output.");
    }
}
