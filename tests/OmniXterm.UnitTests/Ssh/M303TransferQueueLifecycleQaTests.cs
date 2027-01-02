using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Transfers;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M303TransferQueueLifecycleQaTests
{
    [Fact]
    public async Task DownloadConflictPolicies_HandleSkipOverwriteRenameCollisionAndOverwriteIfNewer()
    {
        string tempDir = CreateTempDir("qa-dl-conflicts");
        try
        {
            var sftp = new InMemorySftpTestDouble();
            DateTimeOffset older = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            DateTimeOffset newer = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
            sftp.SeedFile("/remote/src.txt", "REMOTE-V2"u8.ToArray(), newer);

            string skipPath = await WriteLocalAsync(tempDir, "skip.txt", "LOCAL-KEEP", older);
            string owPath = await WriteLocalAsync(tempDir, "ow.txt", "LOCAL-OLD", older);
            string renPath = await WriteLocalAsync(tempDir, "ren.txt", "LOCAL-0", older);
            _ = await WriteLocalAsync(tempDir, "ren (1).txt", "LOCAL-1", older);
            string newerYesPath = await WriteLocalAsync(tempDir, "newer-yes.txt", "LOCAL-STALE", older);
            string newerNoPath = await WriteLocalAsync(tempDir, "newer-no.txt", "LOCAL-FRESH", newer.AddDays(3));

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);
            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 2);

            string idSkip = queue.Enqueue("s1", TransferDirection.Download, "/remote/src.txt", skipPath, TransferConflictPolicy.Skip);
            string idOw = queue.Enqueue("s1", TransferDirection.Download, "/remote/src.txt", owPath, TransferConflictPolicy.Overwrite);
            string idRen = queue.Enqueue("s1", TransferDirection.Download, "/remote/src.txt", renPath, TransferConflictPolicy.Rename);
            string idYes = queue.Enqueue("s1", TransferDirection.Download, "/remote/src.txt", newerYesPath, TransferConflictPolicy.OverwriteIfNewer);
            string idNo = queue.Enqueue("s1", TransferDirection.Download, "/remote/src.txt", newerNoPath, TransferConflictPolicy.OverwriteIfNewer);

            TransferProgress renDone = await queue.WaitForCompletionAsync(idRen).WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(
                queue.WaitForCompletionAsync(idSkip),
                queue.WaitForCompletionAsync(idOw),
                queue.WaitForCompletionAsync(idYes),
                queue.WaitForCompletionAsync(idNo)).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("LOCAL-KEEP", await File.ReadAllTextAsync(skipPath));
            Assert.Equal("REMOTE-V2", await File.ReadAllTextAsync(owPath));
            Assert.Equal(Path.Combine(tempDir, "ren (2).txt"), renDone.DestinationPath);
            Assert.Equal("REMOTE-V2", await File.ReadAllTextAsync(renDone.DestinationPath));
            Assert.Equal("REMOTE-V2", await File.ReadAllTextAsync(newerYesPath));
            Assert.Equal("LOCAL-FRESH", await File.ReadAllTextAsync(newerNoPath));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task RunningTransfer_CancelTransitionsToCanceledAndRetryCompletes()
    {
        string tempDir = CreateTempDir("qa-cancel-run");
        try
        {
            var runningReached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int blockFirstAttempt = 1;

            var sftp = new InMemorySftpTestDouble(async (_, _, ct) =>
            {
                if (Interlocked.Exchange(ref blockFirstAttempt, 0) == 1)
                {
                    runningReached.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                }
            })
            {
                ChunkSizeBytes = 16 * 1024,
            };

            byte[] payload = RandomNumberGenerator.GetBytes(96 * 1024);
            sftp.SeedFile("/remote/live.bin", payload);

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);
            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);

            string dst = Path.Combine(tempDir, "live.bin");
            string id = queue.Enqueue("s1", TransferDirection.Download, "/remote/live.bin", dst, TransferConflictPolicy.Overwrite);
            await runningReached.Task.WaitAsync(TimeSpan.FromSeconds(5));

            queue.Cancel(id);
            TransferProgress canceled = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(TransferState.Canceled, canceled.State);
            Assert.Equal(TransferState.Canceled, queue.GetTransfer(id)?.State);

            Assert.True(queue.Retry(id));
            TransferProgress completed = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(TransferState.Completed, completed.State);
            Assert.Equal(SHA256.HashData(payload), SHA256.HashData(await File.ReadAllBytesAsync(dst)));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task ProgressEvents_ReportLifecycleTotalBytesThroughputAndSnapshot()
    {
        string tempDir = CreateTempDir("qa-progress");
        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(128 * 1024);
            var sftp = new InMemorySftpTestDouble { ChunkSizeBytes = 32 * 1024 };
            sftp.SeedFile("/remote/metrics.bin", payload);

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);
            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);

            var events = new List<TransferProgress>();
            queue.ProgressChanged += p =>
            {
                lock (events)
                {
                    events.Add(p);
                }
            };

            string dst = Path.Combine(tempDir, "metrics.bin");
            string id = queue.Enqueue("s1", TransferDirection.Download, "/remote/metrics.bin", dst, TransferConflictPolicy.Overwrite);
            TransferProgress done = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Completed, done.State);
            Assert.Equal(payload.Length, done.TotalBytes);
            Assert.Equal(payload.Length, done.BytesTransferred);
            Assert.True(done.BytesPerSecond >= 0);
            Assert.Single(queue.GetSnapshot(), p => p.TransferId == id && p.State == TransferState.Completed);

            lock (events)
            {
                Assert.Contains(events, e => e.State == TransferState.Queued);
                Assert.Contains(events, e => e.State == TransferState.Running);
                Assert.Contains(events, e => e.State == TransferState.Completed && e.BytesTransferred == payload.Length);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task RemoteToRemote_PauseAndResume_CompletesWithExactSha256ViaClientRelay()
    {
        byte[] payload = RandomNumberGenerator.GetBytes(256 * 1024);
        byte[] expectedHash = SHA256.HashData(payload);

        var halfway = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pausedOnce = 0;

        var hostA = new InMemorySftpTestDouble(async (_, transferred, ct) =>
        {
            if (transferred >= 64 * 1024 && Interlocked.Exchange(ref pausedOnce, 1) == 0)
            {
                halfway.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            }
        });
        var hostB = new InMemorySftpTestDouble();
        hostA.SeedFile("/a/relay.bin", payload);

        var registry = new TransferSessionRegistry();
        registry.Register("hostA", hostA, null, new RemoteHostEndpoint("192.0.2.1", 22, "alice"));
        registry.Register("hostB", hostB, null, new RemoteHostEndpoint("192.0.2.2", 22, "bob"));

        await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);
        queue.ProgressChanged += p => { if (p.State == TransferState.Paused) { paused.TrySetResult(true); } };

        string id = queue.Enqueue(new TransferRequest(
            "hostA", TransferDirection.RemoteToRemote, "/a/relay.bin", "/b/relay.bin",
            TransferConflictPolicy.Overwrite, DestinationSessionId: "hostB"));

        await halfway.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Pause(id);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));

        queue.Resume(id);
        TransferProgress done = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TransferState.Completed, done.State);
        Assert.Equal(expectedHash, SHA256.HashData(hostB.ReadStoredBytes("/b/relay.bin")));
    }

    [Fact]
    public async Task RemoteToRemote_AppliesSkipRenameAndOverwriteIfNewerConflictPolicies()
    {
        var hostA = new InMemorySftpTestDouble();
        var hostB = new InMemorySftpTestDouble();
        DateTimeOffset older = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset newer = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

        hostA.SeedFile("/a/item.txt", "HOST-A-NEW"u8.ToArray(), newer);
        hostB.SeedFile("/b/skip.txt", "HOST-B-KEEP"u8.ToArray(), older);
        hostB.SeedFile("/b/rename.txt", "HOST-B-ORIG"u8.ToArray(), older);
        hostB.SeedFile("/b/newer-yes.txt", "HOST-B-OLD"u8.ToArray(), older);
        hostB.SeedFile("/b/newer-no.txt", "HOST-B-FRESH"u8.ToArray(), newer.AddDays(2));

        var registry = new TransferSessionRegistry();
        registry.Register("hostA", hostA);
        registry.Register("hostB", hostB);

        await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 2);
        string idSkip = queue.Enqueue(new TransferRequest("hostA", TransferDirection.RemoteToRemote, "/a/item.txt", "/b/skip.txt", TransferConflictPolicy.Skip, "hostB"));
        string idRen = queue.Enqueue(new TransferRequest("hostA", TransferDirection.RemoteToRemote, "/a/item.txt", "/b/rename.txt", TransferConflictPolicy.Rename, "hostB"));
        string idYes = queue.Enqueue(new TransferRequest("hostA", TransferDirection.RemoteToRemote, "/a/item.txt", "/b/newer-yes.txt", TransferConflictPolicy.OverwriteIfNewer, "hostB"));
        string idNo = queue.Enqueue(new TransferRequest("hostA", TransferDirection.RemoteToRemote, "/a/item.txt", "/b/newer-no.txt", TransferConflictPolicy.OverwriteIfNewer, "hostB"));

        TransferProgress renDone = await queue.WaitForCompletionAsync(idRen).WaitAsync(TimeSpan.FromSeconds(5));
        await Task.WhenAll(
            queue.WaitForCompletionAsync(idSkip),
            queue.WaitForCompletionAsync(idYes),
            queue.WaitForCompletionAsync(idNo)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("HOST-B-KEEP"u8.ToArray(), hostB.ReadStoredBytes("/b/skip.txt"));
        Assert.Equal("/b/rename (1).txt", renDone.DestinationPath);
        Assert.Equal("HOST-A-NEW"u8.ToArray(), hostB.ReadStoredBytes("/b/rename (1).txt"));
        Assert.Equal("HOST-A-NEW"u8.ToArray(), hostB.ReadStoredBytes("/b/newer-yes.txt"));
        Assert.Equal("HOST-B-FRESH"u8.ToArray(), hostB.ReadStoredBytes("/b/newer-no.txt"));
    }

    private static async Task<string> WriteLocalAsync(string dir, string name, string content, DateTimeOffset utc)
    {
        string path = Path.Combine(dir, name);
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, utc.UtcDateTime);
        return path;
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"oxt-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
