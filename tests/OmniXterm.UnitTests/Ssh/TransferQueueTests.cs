using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Transfers;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class TransferQueueTests
{
    [Fact]
    public async Task PauseAndResume_UsesSftpFileOffsetAndMatchesSha256()
    {
        string tempDir = CreateTempDir("oxt-q-resume");
        string localDest = Path.Combine(tempDir, "downloaded.bin");

        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(256 * 1024);
            var reachedHalfway = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pausedObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int pauseTriggered = 0;

            var sftp = new InMemorySftpTestDouble(async (_, transferred, ct) =>
            {
                if (transferred >= 96 * 1024 && Interlocked.Exchange(ref pauseTriggered, 1) == 0)
                {
                    reachedHalfway.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                }
            })
            { ChunkSizeBytes = 32 * 1024 };
            sftp.SeedFile("/remote/archive.bin", payload);

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);

            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);
            queue.ProgressChanged += p => { if (p.State == TransferState.Paused) { pausedObserved.TrySetResult(true); } };

            string id = queue.Enqueue("s1", TransferDirection.Download, "/remote/archive.bin", localDest, TransferConflictPolicy.Overwrite);
            await reachedHalfway.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.Pause(id);
            await pausedObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            long partialLen = new FileInfo(localDest).Length;
            Assert.InRange(partialLen, 1, payload.Length - 1);

            queue.Resume(id);
            TransferProgress finalProgress = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Completed, finalProgress.State);
            Assert.Contains(partialLen, sftp.ObservedDownloadResumeOffsets);
            Assert.Equal(SHA256.HashData(payload), SHA256.HashData(await File.ReadAllBytesAsync(localDest)));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ResumeAfterShrunkPartialFile_ResetsProgressAndDoesNotFreezeOrExceedTotal()
    {
        string tempDir = CreateTempDir("oxt-q-reset");
        string localDest = Path.Combine(tempDir, "shrunk.bin");

        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(160 * 1024);
            (InMemorySftpTestDouble sftp, TaskCompletionSource<bool> reachedPartial) = CreatePauseAtOffsetDouble(96 * 1024);
            sftp.SeedFile("/remote/shrunk.bin", payload);

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);

            var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var runningBytes = new List<long>();
            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1, progressNotifyInterval: TimeSpan.Zero);
            queue.ProgressChanged += p =>
            {
                if (p.State == TransferState.Paused) { paused.TrySetResult(true); }
                if (p.State == TransferState.Running) { lock (runningBytes) { runningBytes.Add(p.BytesTransferred); } }
            };

            string id = queue.Enqueue("s1", TransferDirection.Download, "/remote/shrunk.bin", localDest, TransferConflictPolicy.Overwrite);
            await reachedPartial.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.Pause(id);
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            using (var fs = new FileStream(localDest, FileMode.Open, FileAccess.Write)) { fs.SetLength(32 * 1024); }
            lock (runningBytes) { runningBytes.Clear(); }
            queue.Resume(id);
            TransferProgress done = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Completed, done.State);
            Assert.Equal(payload.Length, done.BytesTransferred);
            Assert.Contains(32 * 1024L, sftp.ObservedDownloadResumeOffsets);
            Assert.Contains(64 * 1024L, runningBytes);
            Assert.All(runningBytes, b => Assert.True(b <= payload.Length));
            Assert.Equal(SHA256.HashData(payload), SHA256.HashData(await File.ReadAllBytesAsync(localDest)));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    private static (InMemorySftpTestDouble Client, TaskCompletionSource<bool> Reached) CreatePauseAtOffsetDouble(long threshold)
    {
        var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int once = 0;
        var client = new InMemorySftpTestDouble(async (_, transferred, ct) =>
        {
            if (transferred >= threshold && Interlocked.Exchange(ref once, 1) == 0)
            {
                reached.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            }
        })
        { ChunkSizeBytes = 32 * 1024 };
        return (client, reached);
    }

    [Fact]
    public async Task EnforcesBoundedConcurrencyCancelRetryAndClearCompleted()
    {
        int active = 0;
        int peakActive = 0;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var twoStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sftp = new InMemorySftpTestDouble(async (_, _, ct) =>
        {
            int now = Interlocked.Increment(ref active);
            UpdatePeak(ref peakActive, now);
            if (now >= 2) { twoStarted.TrySetResult(true); }
            try { await gate.Task.WaitAsync(ct); }
            finally { Interlocked.Decrement(ref active); }
        });

        for (int i = 0; i < 4; i++) { sftp.SeedFile($"/remote/f{i}.bin", new byte[1024]); }

        var registry = new TransferSessionRegistry();
        registry.Register("s1", sftp);
        string tempDir = CreateTempDir("oxt-q-conc");

        try
        {
            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 2);
            string[] ids = Enumerable.Range(0, 4)
                .Select(i => queue.Enqueue("s1", TransferDirection.Download, $"/remote/f{i}.bin", Path.Combine(tempDir, $"f{i}.bin"), TransferConflictPolicy.Overwrite))
                .ToArray();

            await twoStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(50);
            Assert.Equal(2, Volatile.Read(ref peakActive));

            queue.Cancel(ids[3]);
            Assert.Equal(TransferState.Canceled, (await queue.WaitForCompletionAsync(ids[3]).WaitAsync(TimeSpan.FromSeconds(5))).State);

            gate.TrySetResult(true);
            await Task.WhenAll(ids[..3].Select(id => queue.WaitForCompletionAsync(id))).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(queue.Retry(ids[3]));
            Assert.Equal(TransferState.Completed, (await queue.WaitForCompletionAsync(ids[3]).WaitAsync(TimeSpan.FromSeconds(5))).State);
            Assert.Equal(4, queue.ClearCompleted());
            Assert.Empty(queue.GetSnapshot());
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task AppliesConflictPoliciesCorrectly()
    {
        string tempDir = CreateTempDir("oxt-q-conflict");
        try
        {
            var sftp = new InMemorySftpTestDouble();
            DateTimeOffset older = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            DateTimeOffset newer = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

            string localSrc = Path.Combine(tempDir, "upload.txt");
            await File.WriteAllTextAsync(localSrc, "NEW-CONTENT");
            File.SetLastWriteTimeUtc(localSrc, newer.UtcDateTime);

            sftp.SeedFile("/remote/skip.txt", "EXISTING"u8.ToArray(), newer);
            sftp.SeedFile("/remote/overwrite.txt", "OLD"u8.ToArray(), older);
            sftp.SeedFile("/remote/rename.txt", "KEEP-ME"u8.ToArray(), older);
            sftp.SeedFile("/remote/newer-yes.txt", "STALE"u8.ToArray(), older);
            sftp.SeedFile("/remote/newer-no.txt", "FRESH"u8.ToArray(), newer.AddDays(5));

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);

            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 2);
            string skipId = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/skip.txt", TransferConflictPolicy.Skip);
            string owId = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/overwrite.txt", TransferConflictPolicy.Overwrite);
            string renId = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/rename.txt", TransferConflictPolicy.Rename);
            string yesId = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/newer-yes.txt", TransferConflictPolicy.OverwriteIfNewer);
            string noId = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/newer-no.txt", TransferConflictPolicy.OverwriteIfNewer);

            await Task.WhenAll(
                queue.WaitForCompletionAsync(skipId),
                queue.WaitForCompletionAsync(owId),
                queue.WaitForCompletionAsync(yesId),
                queue.WaitForCompletionAsync(noId)).WaitAsync(TimeSpan.FromSeconds(5));
            TransferProgress renResult = await queue.WaitForCompletionAsync(renId).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("EXISTING"u8.ToArray(), sftp.ReadStoredBytes("/remote/skip.txt"));
            Assert.Equal("NEW-CONTENT"u8.ToArray(), sftp.ReadStoredBytes("/remote/overwrite.txt"));
            Assert.Equal("KEEP-ME"u8.ToArray(), sftp.ReadStoredBytes("/remote/rename.txt"));
            Assert.Equal("/remote/rename (1).txt", renResult.DestinationPath);
            Assert.Equal("NEW-CONTENT"u8.ToArray(), sftp.ReadStoredBytes("/remote/rename (1).txt"));
            Assert.Equal("NEW-CONTENT"u8.ToArray(), sftp.ReadStoredBytes("/remote/newer-yes.txt"));
            Assert.Equal("FRESH"u8.ToArray(), sftp.ReadStoredBytes("/remote/newer-no.txt"));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static void UpdatePeak(ref int peak, int candidate)
    {
        int current;
        while (candidate > (current = Volatile.Read(ref peak)))
        {
            if (Interlocked.CompareExchange(ref peak, candidate, current) == current)
            {
                break;
            }
        }
    }
}
