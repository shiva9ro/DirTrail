using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public sealed class SettingsDraftTests
{
    [Fact]
    public void ReturningToTheSavedValueClearsTheDraft()
    {
        string value = "original";
        var draft = new SettingsDraft(() => value);
        Assert.False(draft.Dirty);
        value = "changed";
        Assert.True(draft.Dirty);
        value = "original";
        Assert.False(draft.Dirty);
    }

    [Theory]
    [InlineData("newer")]
    [InlineData("original")]
    public void AcceptingAnInFlightWriteKeepsEditsMadeWhileWaiting(string nextValue)
    {
        string value = "original";
        var draft = new SettingsDraft(() => value);
        value = "in flight";
        string submitted = draft.Capture();
        value = nextValue;
        draft.Saved = submitted;
        Assert.True(draft.Dirty);
        Assert.Equal(nextValue, draft.Capture());
        draft.Saved = draft.Capture();
        Assert.False(draft.Dirty);
    }
}
