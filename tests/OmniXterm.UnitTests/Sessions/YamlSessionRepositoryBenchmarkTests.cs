using System.Diagnostics;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

[Collection("SerialPerformanceBenchmarks")]
public sealed class YamlSessionRepositoryBenchmarkTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _sessionsPath;

    public YamlSessionRepositoryBenchmarkTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_YamlBenchTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _sessionsPath = Path.Combine(_tempDir, "sessions.yaml");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_10000_Sessions_Completes_Under_200ms()
    {
        SessionTreeSnapshot large = BuildLargeSnapshot(10_000);
        using var repo = new YamlSessionRepository(_sessionsPath);
        await repo.SaveAsync(large);

        // Warmup JIT and OS page cache (>= 2 passes)
        Assert.Equal(10_000, (await repo.LoadAsync()).Sessions.Count);
        Assert.Equal(10_000, (await repo.LoadAsync()).Sessions.Count);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        double[] samplesMs = new double[3];
        SessionTreeSnapshot loaded = SessionTreeSnapshot.Empty;
        for (int i = 0; i < samplesMs.Length; i++)
        {
            var sw = Stopwatch.StartNew();
            loaded = await repo.LoadAsync();
            sw.Stop();
            samplesMs[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samplesMs);
        double bestMs = samplesMs[0];

        Assert.Equal(10_000, loaded.Sessions.Count);
        Assert.Equal(20, loaded.Folders.Count);
        Assert.True(
            bestMs < 200.0,
            $"Expected 10,000-session YAML load best-of-3 < 200 ms, actual best: {bestMs:F2} ms.");
    }

    private static SessionTreeSnapshot BuildLargeSnapshot(int count)
    {
        var folders = new SessionFolder[20];
        for (int i = 0; i < folders.Length; i++)
        {
            folders[i] = new SessionFolder(
                $"f-{i}",
                i >= 4 ? $"f-{i % 4}" : null,
                $"Folder-{i}",
                Overrides: new SessionOverrides(Username: "ops", Tags: ["corp"]));
        }

        var sessions = new SessionDefinition[count];
        for (int i = 0; i < count; i++)
        {
            sessions[i] = new SessionDefinition(
                Id: $"s-{i:D5}",
                FolderId: $"f-{i % folders.Length}",
                Name: $"server-{i:D5}",
                Protocol: ProtocolType.Ssh,
                Host: $"10.{(i / 256) % 255}.{i % 255}.{(i % 200) + 1}",
                Port: 22,
                Overrides: new SessionOverrides(
                    CredentialRef: $"vault:key-{i:D5}",
                    Tags: ["prod", "linux"]),
                IsFavorite: i % 100 == 0);
        }

        return new SessionTreeSnapshot(1, folders, sessions);
    }
}
