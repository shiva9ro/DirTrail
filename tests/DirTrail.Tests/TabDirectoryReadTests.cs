using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class TabDirectoryReadTests
{
    [Fact]
    public async Task SwitchingTabsKeepsBothReadsAndResultsIndependent()
    {
        using var slow = new TabDirectoryRead<int>();
        using var local = new TabDirectoryRead<int>();
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nas = slow.Start("network", _ => pending.Task);
        var disk = local.Start("local", _ => Task.FromResult(42));
        Assert.Equal(42, await disk.Completion);
        Assert.False(nas.Cancellation.IsCancellationRequested);
        pending.SetResult(17);
        Assert.Equal(17, await nas.Completion);
        Assert.Same(nas, slow.Current);
        Assert.Equal(42, await local.Current!.Completion);
    }
    [Fact]
    public async Task NewNavigationSupersedesOnlyItsOwnTabAndCloseCancelsRead()
    {
        using var tab = new TabDirectoryRead<int>();
        var pending = new TaskCompletionSource<int>();
        var first = tab.Start("old", _ => pending.Task);
        var token = first.Cancellation.Token;
        var current = tab.Start("new", _ => Task.FromResult(2));
        Assert.True(token.IsCancellationRequested);
        pending.SetResult(1); // Native I/O may finish even after cancellation.
        Assert.Equal(1, await first.Completion);
        Assert.Same(current, tab.Current);
        Assert.Equal(2, await tab.Current!.Completion);
        var currentToken = current.Cancellation.Token;
        tab.Dispose();
        Assert.True(currentToken.IsCancellationRequested);
        Assert.Null(tab.Current);
    }
    [Fact]
    public async Task FailedReadIsRetainedWithoutRetryingOrAffectingOtherTabs()
    {
        using var tab = new TabDirectoryRead<int>();
        var failed = tab.Start("offline", _ => Task.FromException<int>(new IOException("offline")));
        await Assert.ThrowsAsync<IOException>(() => failed.Completion);
        Assert.Same(failed, tab.Current);
        await Assert.ThrowsAsync<IOException>(() => tab.Current!.Completion);
        var retry = tab.Start("offline", _ => Task.FromResult(3));
        Assert.Equal(3, await retry.Completion);
    }
}
