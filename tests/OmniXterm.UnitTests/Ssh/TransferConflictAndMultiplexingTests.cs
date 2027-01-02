using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Transfers;
using Renci.SshNet;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class TransferConflictAndMultiplexingTests
{
    [Fact]
    public async Task TransferQueue_AskPolicy_FailsClosedWithoutResolver()
    {
        (string tempDir, string localSrc, InMemorySftpTestDouble sftp, TransferSessionRegistry registry) =
            await CreateConflictFixtureAsync("oxt-q-ask-fail");
        try
        {
            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);
            string id = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/existing.txt", TransferConflictPolicy.Ask);
            TransferProgress failed = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Failed, failed.State);
            Assert.Equal("REMOTE-OLD"u8.ToArray(), sftp.ReadStoredBytes("/remote/existing.txt"));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public async Task TransferQueue_AskPolicy_InvokesResolverAndAppliesDecision()
    {
        (string tempDir, string localSrc, InMemorySftpTestDouble sftp, TransferSessionRegistry registry) =
            await CreateConflictFixtureAsync("oxt-q-ask-ok");
        try
        {
            TransferConflictContext? captured = null;
            await using var queue = new TransferQueue(
                registry,
                maxConcurrentTransfers: 1,
                conflictResolver: (ctx, _) => { captured = ctx; return Task.FromResult(TransferConflictPolicy.Rename); });

            string id = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/existing.txt", TransferConflictPolicy.Ask);
            TransferProgress done = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.NotNull(captured);
            Assert.Equal("/remote/existing.txt", captured!.DestinationPath);
            Assert.Equal(TransferState.Completed, done.State);
            Assert.Equal("/remote/existing (1).txt", done.DestinationPath);
            Assert.Equal("REMOTE-OLD"u8.ToArray(), sftp.ReadStoredBytes("/remote/existing.txt"));
            Assert.Equal("LOCAL-NEW"u8.ToArray(), sftp.ReadStoredBytes("/remote/existing (1).txt"));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public async Task TransferQueue_UploadPauseAndResume_UsesRemotePartialOffsetAndMatchesSha256()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"oxt-q-up-resume-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string localSrc = Path.Combine(tempDir, "payload.bin");

        try
        {
            byte[] payload = RandomNumberGenerator.GetBytes(256 * 1024);
            await File.WriteAllBytesAsync(localSrc, payload);

            var reachedPartial = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pausedObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int pauseGate = 0;

            var sftp = new InMemorySftpTestDouble(async (_, transferred, ct) =>
            {
                if (transferred >= 96 * 1024 && Interlocked.Exchange(ref pauseGate, 1) == 0)
                {
                    reachedPartial.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                }
            })
            { ChunkSizeBytes = 32 * 1024 };

            var registry = new TransferSessionRegistry();
            registry.Register("s1", sftp);

            await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);
            queue.ProgressChanged += p => { if (p.State == TransferState.Paused) { pausedObserved.TrySetResult(true); } };

            string id = queue.Enqueue("s1", TransferDirection.Upload, localSrc, "/remote/up.bin", TransferConflictPolicy.Overwrite);
            await reachedPartial.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.Pause(id);
            await pausedObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            long partialRemoteLen = sftp.ReadStoredBytes("/remote/up.bin").Length;
            Assert.InRange(partialRemoteLen, 1, payload.Length - 1);

            queue.Resume(id);
            TransferProgress completed = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Completed, completed.State);
            Assert.Contains(partialRemoteLen, sftp.ObservedUploadResumeOffsets);
            Assert.Equal(SHA256.HashData(payload), SHA256.HashData(sftp.ReadStoredBytes("/remote/up.bin")));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public async Task SshConnectionPool_MultiplexedShellAndSftpLeases_MaintainSingleConnectionCount()
    {
        var connInfo = new ConnectionInfo("127.0.0.1", 22, "tester", new PasswordAuthenticationMethod("tester", "pw"));
        using var sshClient = new SshClient(connInfo);
        using var authBundle = new SshAuthenticationBundle([new PasswordAuthenticationMethod("tester", "pw")], []);
        using Session rawSession = CreateDetachedSession(connInfo);
        typeof(BaseClient).GetProperty("Session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(sshClient, rawSession);

        await using var pool = new SshConnectionPool();
        string leaseKey = SshConnectionPool.ComputeLeaseKey(new SshConnectionOptions(
            "127.0.0.1", 22, "tester", "pw", null, null, false, false, false, null, false, 0));

        await using var pooled = new PooledSshSession(leaseKey, sshClient, authBundle, null, null);
        var sessions = (ConcurrentDictionary<string, PooledSshSession>)typeof(SshConnectionPool)
            .GetField("_sessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pool)!;
        sessions[leaseKey] = pooled;
        typeof(PooledSshSession).GetField("_refCount", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(pooled, 2);

        await using var shellLease = new SshSessionLease(pooled, pool);
        await using var sftpLease = new SshSessionLease(pooled, pool);

        Assert.Equal(1, pool.ActiveSessionCount);
        Assert.Equal(2, shellLease.RefCount);

        await sftpLease.DisposeAsync();
        Assert.Equal(1, pool.ActiveSessionCount);
        Assert.Equal(1, shellLease.RefCount);

        await shellLease.DisposeAsync();
        Assert.Equal(0, pool.ActiveSessionCount);
    }

    private static async Task<(string TempDir, string LocalSrc, InMemorySftpTestDouble Sftp, TransferSessionRegistry Registry)>
        CreateConflictFixtureAsync(string prefix)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string localSrc = Path.Combine(tempDir, "local.txt");
        await File.WriteAllTextAsync(localSrc, "LOCAL-NEW");

        var sftp = new InMemorySftpTestDouble();
        sftp.SeedFile("/remote/existing.txt", "REMOTE-OLD"u8.ToArray());

        var registry = new TransferSessionRegistry();
        registry.Register("s1", sftp);
        return (tempDir, localSrc, sftp, registry);
    }

    private static Session CreateDetachedSession(ConnectionInfo connInfo)
    {
        Assembly asm = typeof(SshClient).Assembly;
        object serviceFactory = Activator.CreateInstance(asm.GetType("Renci.SshNet.ServiceFactory")!, nonPublic: true)!;
        object socketFactory = Activator.CreateInstance(asm.GetType("Renci.SshNet.Connection.SocketFactory")!, nonPublic: true)!;
        ConstructorInfo ctor = typeof(Session).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(ConnectionInfo), asm.GetType("Renci.SshNet.IServiceFactory")!, asm.GetType("Renci.SshNet.Connection.ISocketFactory")!],
            modifiers: null)!;
        return (Session)ctor.Invoke([connInfo, serviceFactory, socketFactory]);
    }

    private static void DeleteDirectorySafe(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
