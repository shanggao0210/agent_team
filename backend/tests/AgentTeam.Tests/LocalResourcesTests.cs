using AgentTeam.Core.Services;
using AgentTeam.Infrastructure.Local;
using AgentTeam.Infrastructure.Local.Database;
using AgentTeam.Infrastructure.Local.Secrets;
using AgentTeam.Infrastructure.Local.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AgentTeam.Tests;

public sealed class LocalResourcesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"at-local-{Guid.NewGuid():N}");

    private IOptions<LocalResourceOptions> CreateOptions() =>
        Options.Create(new LocalResourceOptions { DataDirectory = _tempDir });

    [Fact]
    public async Task SqliteDataStore_Persists_Data_Across_Reopen()
    {
        var opts = CreateOptions();
        var store1 = new SqliteDataStore(opts);
        await store1.InitializeAsync();
        await store1.ResetAllAsync(SeedDataFactory.CreateDefaultSeed());

        // Reopen with a brand-new SqliteDataStore instance pointing at the same SQLite file
        var store2 = new SqliteDataStore(opts);
        await store2.InitializeAsync();
        var snapshot = await store2.GetSnapshotAsync();

        Assert.Equal(3, snapshot.Agents.Count);
        Assert.Equal(4, snapshot.Runtimes.Count);
        Assert.True(snapshot.Runs.Count >= 6);
        Assert.Equal(4, snapshot.Schedules.Count);
    }

    [Fact]
    public async Task LocalFileArtifactStorage_RoundTrips_And_Blocks_PathTraversal()
    {
        var storage = new LocalFileArtifactStorage(CreateOptions());
        var stored = await storage.PutTextAsync("run-1", "art-1", "summary.md", "text/markdown", "# Hello");

        var content = await storage.GetTextAsync(stored.StorageKey);
        Assert.Equal("# Hello", content);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            storage.GetBytesAsync("../../outside.txt"));

        await storage.DeleteRunArtifactsAsync("run-1");
        Assert.Null(await storage.GetTextAsync(stored.StorageKey));
    }

    [Fact]
    public async Task LocalFileSecretProvider_Persists_And_Deletes_Secrets()
    {
        var secrets = new LocalFileSecretProvider(CreateOptions());
        await secrets.SetSecretAsync("TEST_AGENT_SECRET", "s3cr3t-value");

        Assert.Equal("s3cr3t-value", await secrets.GetSecretAsync("TEST_AGENT_SECRET"));

        await secrets.DeleteSecretAsync("TEST_AGENT_SECRET");
        Assert.Null(await secrets.GetSecretAsync("TEST_AGENT_SECRET"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
