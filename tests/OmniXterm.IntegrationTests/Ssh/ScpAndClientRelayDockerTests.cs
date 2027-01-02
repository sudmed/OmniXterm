using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Transfers;
using Xunit;
using static OmniXterm.IntegrationTests.Ssh.SftpScpDockerTestHelpers;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class ScpAndClientRelayDockerTests
{
    [Fact]
    public async Task ScpUploadAndDownload_QuotesShellMetacharacters_AndPreventsCommandInjection()
    {
        string tempDir = CreateTempDir("scp-quote");
        string tag = Guid.NewGuid().ToString("N");
        string remoteDir = $"/tmp/ox-m303-scp-{tag}";
        string homeCanary = $"ox-pwned-{tag}";

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));

            await using ISftpClient sftp = await transport.OpenSftpAsync();
            await using IScpClient scp = await transport.OpenScpAsync();
            Assert.Equal(1, pool.ActiveSessionCount);

            try
            {
                await VerifyScpFileRoundTripWithMetacharactersAsync(sftp, scp, tempDir, remoteDir);
                await VerifyScpStreamRoundTripWithMetacharactersAsync(sftp, scp, remoteDir, homeCanary);
                await AssertNoInjectionArtifactsExistAsync(transport, homeCanary);
            }
            finally
            {
                await TryCleanupRemoteAsync(sftp, remoteDir);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task RemoteToRemoteClientRelay_StreamsBetweenTwoDockerOpenSshHosts_WithExactSha256AndZeroLocalTempFiles()
    {
        const long payloadBytes = 4L * 1024 * 1024;
        string tempDir = CreateTempDir("relay-docker");
        string tag = Guid.NewGuid().ToString("N");
        string remoteSrc = $"/tmp/ox-m303-relay-src-{tag}.bin";
        string remoteDst1 = $"/tmp/ox-m303-relay-dst1-{tag}.bin";
        string remoteDst2 = $"/tmp/ox-m303-relay-dst2-{tag}.bin";

        try
        {
            string localSeed = Path.Combine(tempDir, "seed-4mb.bin");
            byte[] expectedSha256 = await WriteDeterministicFileAsync(localSeed, payloadBytes);

            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transportA = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts_a"));
            await using ISshMultiplexedTransport transportB = await ConnectMultiplexedAsync(
                pool, HarnessHost, BastionSshPort, Path.Combine(tempDir, "known_hosts_b"));

            await using ISftpClient sftpA = await transportA.OpenSftpAsync();
            await using ISftpClient sftpB = await transportB.OpenSftpAsync();

            try
            {
                await sftpA.UploadFileAsync(localSeed, remoteSrc, 0, null);
                await VerifyDirectClientRelayAndZeroLocalTempFilesAsync(sftpA, sftpB, remoteSrc, remoteDst1, payloadBytes, expectedSha256);
                await VerifyQueuedClientRelayAndDirectFailClosedAsync(transportA, sftpA, sftpB, remoteSrc, remoteDst2, expectedSha256);
            }
            finally
            {
                await TryCleanupRemoteAsync(sftpA, remoteSrc);
                await TryCleanupRemoteAsync(sftpB, remoteDst1);
                await TryCleanupRemoteAsync(sftpB, remoteDst2);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static async Task VerifyScpFileRoundTripWithMetacharactersAsync(
        ISftpClient sftp,
        IScpClient scp,
        string tempDir,
        string remoteDir)
    {
        // Create literal parent directories via SFTP (binary, no shell) so the SCP path contains exact "$(touch /tmp/pwned)".
        await sftp.CreateDirectoryAsync($"{remoteDir}/space 'quote' $(touch /tmp", recursive: true);
        string remotePath = $"{remoteDir}/space 'quote' $(touch /tmp/pwned).txt";

        byte[] payload = RandomNumberGenerator.GetBytes(32 * 1024);
        string localSrc = Path.Combine(tempDir, "scp-upload.bin");
        string localDst = Path.Combine(tempDir, "scp-download.bin");
        await File.WriteAllBytesAsync(localSrc, payload);

        await scp.UploadFileAsync(localSrc, remotePath);
        Assert.True(await sftp.ExistsAsync(remotePath));

        await scp.DownloadFileAsync(remotePath, localDst);
        Assert.Equal(SHA256.HashData(payload), await ComputeLocalFileSha256Async(localDst));
    }

    private static async Task VerifyScpStreamRoundTripWithMetacharactersAsync(
        ISftpClient sftp,
        IScpClient scp,
        string remoteDir,
        string homeCanary)
    {
        string trickyName = $"semi;touch {homeCanary};&|\"dq\" `touch {homeCanary}2` $(touch {homeCanary}3).txt";
        string remotePath = $"{remoteDir}/{trickyName}";
        byte[] payload = RandomNumberGenerator.GetBytes(16 * 1024);

        using (var uploadStream = new MemoryStream(payload, writable: false))
        {
            await scp.UploadStreamAsync(uploadStream, remotePath);
        }

        Assert.True(await sftp.ExistsAsync(remotePath));

        using var downloadStream = new MemoryStream();
        await scp.DownloadStreamAsync(remotePath, downloadStream);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(downloadStream.ToArray()));
    }

    private static async Task AssertNoInjectionArtifactsExistAsync(
        ISshMultiplexedTransport transport,
        string homeCanary)
    {
        string checkCmd =
            $"test ! -e /tmp/pwned && " +
            $"test ! -e '/home/testuser/{homeCanary}' && " +
            $"test ! -e '/home/testuser/{homeCanary}2' && " +
            $"test ! -e '/home/testuser/{homeCanary}3' && " +
            $"echo SCP_NO_INJECTION_OK";

        SshExecResult res = await transport.ExecuteCommandAsync(checkCmd, TimeSpan.FromSeconds(10));
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("SCP_NO_INJECTION_OK", res.StandardOutput, StringComparison.Ordinal);
    }

    private static async Task VerifyDirectClientRelayAndZeroLocalTempFilesAsync(
        ISftpClient sftpA,
        ISftpClient sftpB,
        string remoteSrc,
        string remoteDst,
        long expectedBytes,
        byte[] expectedSha256)
    {
        HashSet<string> tempFilesBefore = Directory.EnumerateFiles(Path.GetTempPath())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        long lastReported = 0;
        var relayService = new RemoteToRemoteTransferService(chunkBytes: 128 * 1024, pipelineDepth: 4);
        await relayService.RelayFileAsync(
            sftpA,
            remoteSrc,
            sftpB,
            remoteDst,
            resumeOffset: 0,
            new SyncProgress(b => Volatile.Write(ref lastReported, b)));

        HashSet<string> tempFilesAfter = Directory.EnumerateFiles(Path.GetTempPath())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Empty(tempFilesAfter.Except(tempFilesBefore, StringComparer.OrdinalIgnoreCase));

        Assert.Equal(expectedSha256, await StreamRemoteSha256Async(sftpB, remoteDst));
        Assert.Equal(expectedBytes, Volatile.Read(ref lastReported));
    }

    private static async Task VerifyQueuedClientRelayAndDirectFailClosedAsync(
        ISshMultiplexedTransport transportA,
        ISftpClient sftpA,
        ISftpClient sftpB,
        string remoteSrc,
        string remoteDst,
        byte[] expectedSha256)
    {
        var registry = new TransferSessionRegistry();
        registry.Register("host-a", sftpA, transportA, new RemoteHostEndpoint(HarnessHost, TargetSshPort, TestUsername));
        registry.Register("host-b", sftpB, null, new RemoteHostEndpoint(HarnessHost, BastionSshPort, TestUsername));

        await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 1);
        string relayId = queue.Enqueue(new TransferRequest(
            SourceSessionId: "host-a",
            Direction: TransferDirection.RemoteToRemote,
            SourcePath: remoteSrc,
            DestinationPath: remoteDst,
            ConflictPolicy: TransferConflictPolicy.Overwrite,
            DestinationSessionId: "host-b"));

        TransferProgress done = await queue.WaitForCompletionAsync(relayId).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(TransferState.Completed, done.State);
        Assert.Equal(expectedSha256, await StreamRemoteSha256Async(sftpB, remoteDst));

        var relayService = new RemoteToRemoteTransferService();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => relayService.DirectTransferAsync(
            transportA,
            "openssh-target",
            remoteSrc,
            new RemoteHostEndpoint("openssh-bastion", 22, TestUsername),
            $"{remoteDst}.direct",
            confirmDirectTransferAsync: null));
    }
}
