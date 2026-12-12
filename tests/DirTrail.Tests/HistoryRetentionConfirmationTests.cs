using System.Text.Json;
using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public sealed class HistoryRetentionConfirmationTests
{
    [Fact]
    public async Task RetentionChangeRejectsMoreDeletionsThanWereConfirmed()
    {
        string directory = Path.Combine(Path.GetTempPath(), "DirTrail-HistoryRetention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "visit-history.json");
            var fixture = new VisitHistory.Document
            {
                Visits = Enumerable.Range(0, 101)
                    .Select(i => new FolderVisit(Path.Combine(directory, $"folder-{i}"), DateTimeOffset.UnixEpoch.AddSeconds(i), 1))
                    .ToList()
            };
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(fixture));
            var history = new VisitHistory(file);
            await history.LoadAsync();

            Assert.True(await history.TrySetRetentionLimitAsync(2000, allowedRemovals: 0));
            Assert.Equal(101, history.Visits.Count);
            await history.RecordAsync(Path.Combine(directory, "visit-after-confirmation"));
            string beforeRejectedChange = await File.ReadAllTextAsync(file);

            Assert.False(await history.TrySetRetentionLimitAsync(100, allowedRemovals: 1));
            Assert.Equal(2000, history.RetentionLimit);
            Assert.Equal(102, history.Visits.Count);
            Assert.Equal(beforeRejectedChange, await File.ReadAllTextAsync(file));

            Assert.True(await history.TrySetRetentionLimitAsync(100, allowedRemovals: 2));
            Assert.Equal(100, history.RetentionLimit);
            Assert.Equal(100, history.Visits.Count);
            var reopened = new VisitHistory(file);
            await reopened.LoadAsync();
            Assert.Equal(history.Visits.Select(v => v.Path), reopened.Visits.Select(v => v.Path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
