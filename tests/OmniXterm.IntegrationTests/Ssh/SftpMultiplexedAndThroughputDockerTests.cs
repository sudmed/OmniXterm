using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Transfers;
using Xunit;
using static OmniXterm.IntegrationTests.Ssh.SftpScpDockerTestHelpers;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class SftpMultiplexedAndThroughputDockerTests
{
    [Fact]
    public async Task MultiplexedSftp_RunsAlongsideActiveShell_SinglePoolLease_AndExercisesAllOperations()
    {
        string tempDir = CreateTempDir("sftp-ops");
        string remoteRoot = $"/tmp/ox-m303-ops-{Guid.NewGuid():N}";
        int promptCount = 0;

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"),
                () => Interlocked.Increment(ref promptCount));

            ShellProbeSession shell = await StartInteractiveShellAsync(transport);
            Assert.Equal(1, pool.ActiveSessionCount);
            Assert.Equal(1, transport.ActiveLeaseRefCount);

            await using (ISftpClient sftp = await transport.OpenSftpAsync())
            {
                Assert.True(sftp.IsConnected);
                Assert.Equal(1, pool.ActiveSessionCount);
                Assert.Equal(2, transport.ActiveLeaseRefCount);
                Assert.Equal(0, Volatile.Read(ref promptCount));

                try
                {
                    await VerifyCrudChmodAndSymlinkAsync(transport, sftp, tempDir, remoteRoot);
                    await VerifyRecursiveTransferSearchAndDeleteAsync(sftp, tempDir, remoteRoot);
                }
                finally
                {
                    await TryCleanupRemoteAsync(sftp, remoteRoot);
                }
            }

            Assert.Equal(1, transport.ActiveLeaseRefCount);
            TimeSpan postSftpLatency = await shell.SendEchoAndMeasureAsync("POST_SFTP_SHELL_OK", TimeSpan.FromSeconds(10));
            Assert.True(postSftpLatency < TimeSpan.FromSeconds(5));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task NonBlocking256MbSftpTransfer_KeepsConcurrentSshShellResponsive_AndMatchesSha256()
    {
        const long totalBytes = 256L * 1024 * 1024;
        string tempDir = CreateTempDir("sftp-256mb");
        string localFile = Path.Combine(tempDir, "payload-256mb.bin");
        string remoteFile = $"/tmp/ox-m303-256mb-{Guid.NewGuid():N}.bin";

        try
        {
            byte[] expectedSha256 = await WriteDeterministicFileAsync(localFile, totalBytes);

            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            ShellProbeSession shell = await StartInteractiveShellAsync(transport);

            await using ISftpClient sftp = await transport.OpenSftpAsync();
            Assert.Equal(1, pool.ActiveSessionCount);

            try
            {
                await Run256MbUploadWithConcurrentShellProbesAsync(sftp, shell, localFile, remoteFile);
                File.Delete(localFile);

                byte[] remoteSha256 = await StreamRemoteSha256Async(sftp, remoteFile);
                Assert.Equal(expectedSha256, remoteSha256);
            }
            finally
            {
                await TryCleanupRemoteAsync(sftp, remoteFile);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task SftpOffsetResume_DownloadUploadAndQueue_ProduceByteExactSha256()
    {
        const long totalBytes = 8L * 1024 * 1024;
        const int prefixBytes = 3 * 1024 * 1024;
        string tempDir = CreateTempDir("sftp-resume");
        string remoteDir = $"/tmp/ox-m303-resume-{Guid.NewGuid():N}";

        try
        {
            string localFull = Path.Combine(tempDir, "full-8mb.bin");
            byte[] expectedSha256 = await WriteDeterministicFileAsync(localFull, totalBytes);

            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            await using ISftpClient sftp = await transport.OpenSftpAsync();

            try
            {
                await sftp.CreateDirectoryAsync(remoteDir, recursive: true);
                await VerifyDownloadAndUploadOffsetResumeAsync(sftp, tempDir, localFull, remoteDir, prefixBytes, expectedSha256);
                await VerifyTransferQueueOnRealSftpAsync(sftp, tempDir, $"{remoteDir}/full.bin", expectedSha256);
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

    private static async Task VerifyCrudChmodAndSymlinkAsync(
        ISshMultiplexedTransport transport,
        ISftpClient sftp,
        string tempDir,
        string remoteRoot)
    {
        await sftp.CreateDirectoryAsync($"{remoteRoot}/sub", recursive: true);

        string localFile = Path.Combine(tempDir, "sample.txt");
        await File.WriteAllTextAsync(localFile, "omnixterm-sftp-crud");
        string remoteA = $"{remoteRoot}/sub/original.txt";
        string remoteB = $"{remoteRoot}/sub/renamed.txt";
        string remoteLink = $"{remoteRoot}/sub/link.txt";

        await sftp.UploadFileAsync(localFile, remoteA, 0, null);
        await sftp.RenameAsync(remoteA, remoteB);
        await sftp.ChangePermissionsAsync(remoteB, 0x1C0u, recursive: false);

        SshExecResult lnRes = await transport.ExecuteCommandAsync(
            $"ln -s '{remoteB}' '{remoteLink}'",
            TimeSpan.FromSeconds(10));
        Assert.Equal(0, lnRes.ExitCode);

        IReadOnlyList<RemoteFileEntry> entries = await sftp.ListDirectoryAsync($"{remoteRoot}/sub");
        RemoteFileEntry fileEntry = Assert.Single(entries, e => e.Name == "renamed.txt");
        Assert.Equal(0x1C0u, fileEntry.UnixPermissions & 0x1FFu);
        Assert.Equal("-rwx------", fileEntry.SymbolicPermissions);
        Assert.False(string.IsNullOrWhiteSpace(fileEntry.Owner));

        RemoteFileEntry linkEntry = Assert.Single(entries, e => e.Name == "link.txt");
        Assert.True(linkEntry.IsSymlink);
        Assert.Equal(remoteB, await sftp.ReadLinkAsync(remoteLink));
    }

    private static async Task VerifyRecursiveTransferSearchAndDeleteAsync(
        ISftpClient sftp,
        string tempDir,
        string remoteRoot)
    {
        string localTree = Path.Combine(tempDir, "upload-tree");
        string downloadTree = Path.Combine(tempDir, "download-tree");
        Directory.CreateDirectory(Path.Combine(localTree, "nested"));
        await File.WriteAllTextAsync(Path.Combine(localTree, "alpha.log"), "alpha-data");
        await File.WriteAllTextAsync(Path.Combine(localTree, "nested", "beta.log"), "beta-data");
        await File.WriteAllTextAsync(Path.Combine(localTree, "nested", "notes.txt"), "notes-data");

        string remoteTree = $"{remoteRoot}/tree";
        await sftp.UploadDirectoryAsync(localTree, remoteTree);
        await sftp.DownloadDirectoryAsync(remoteTree, downloadTree);

        Assert.Equal("alpha-data", await File.ReadAllTextAsync(Path.Combine(downloadTree, "alpha.log")));
        Assert.Equal("beta-data", await File.ReadAllTextAsync(Path.Combine(downloadTree, "nested", "beta.log")));

        IReadOnlyList<RemoteFileEntry> globMatches = await sftp.SearchAsync(
            remoteTree,
            new RemoteFileSearchOptions("*.log", UseGlob: true, MaxDepth: 4, MaxResults: 50));
        Assert.Equal(2, globMatches.Count);

        IReadOnlyList<RemoteFileEntry> subMatches = await sftp.SearchAsync(
            remoteTree,
            new RemoteFileSearchOptions("notes", UseGlob: false, MaxDepth: 4, MaxResults: 10));
        Assert.Single(subMatches, e => e.Name == "notes.txt");

        await sftp.DeleteAsync(remoteRoot, recursive: true);
        Assert.False(await sftp.ExistsAsync(remoteRoot));
    }

    private static async Task Run256MbUploadWithConcurrentShellProbesAsync(
        ISftpClient sftp,
        ShellProbeSession shell,
        string localFile,
        string remoteFile)
    {
        var uploadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new SyncProgress(bytes =>
        {
            if (bytes > 0)
            {
                uploadStarted.TrySetResult(true);
            }
        });

        Task uploadTask = sftp.UploadFileAsync(localFile, remoteFile, 0, progress);
        await uploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var latencies = new List<TimeSpan>(4);
        int probesDuringUpload = 0;
        for (int i = 0; i < 4; i++)
        {
            bool stillUploadingBefore = !uploadTask.IsCompleted;
            TimeSpan elapsed = await shell.SendEchoAndMeasureAsync(
                $"CONCURRENT_PROBE_{i}_{Guid.NewGuid():N}",
                TimeSpan.FromSeconds(10));
            latencies.Add(elapsed);
            if (stillUploadingBefore && !uploadTask.IsCompleted)
            {
                probesDuringUpload++;
            }
        }

        await uploadTask.WaitAsync(TimeSpan.FromMinutes(3));
        Assert.All(latencies, lat => Assert.True(lat < TimeSpan.FromSeconds(5), $"Shell latency too high: {lat}"));
        Assert.True(probesDuringUpload >= 1 || latencies.Max() < TimeSpan.FromSeconds(2));
    }

    private static async Task VerifyDownloadAndUploadOffsetResumeAsync(
        ISftpClient sftp,
        string tempDir,
        string localFull,
        string remoteDir,
        int prefixBytes,
        byte[] expectedSha256)
    {
        string remoteFull = $"{remoteDir}/full.bin";
        await sftp.UploadFileAsync(localFull, remoteFull, 0, null);

        string localResumed = Path.Combine(tempDir, "resumed-download.bin");
        byte[] prefix = new byte[prefixBytes];
        await using (var src = new FileStream(localFull, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await src.ReadExactlyAsync(prefix);
        }

        await File.WriteAllBytesAsync(localResumed, prefix);
        await sftp.DownloadFileAsync(remoteFull, localResumed, resumeOffset: prefixBytes, progress: null);
        Assert.Equal(expectedSha256, await ComputeLocalFileSha256Async(localResumed));

        string localPrefixFile = Path.Combine(tempDir, "prefix-3mb.bin");
        await File.WriteAllBytesAsync(localPrefixFile, prefix);
        string remoteUploadResume = $"{remoteDir}/resumed-upload.bin";
        await sftp.UploadFileAsync(localPrefixFile, remoteUploadResume, 0, null);
        await sftp.UploadFileAsync(localFull, remoteUploadResume, resumeOffset: prefixBytes, progress: null);

        Assert.Equal(expectedSha256, await StreamRemoteSha256Async(sftp, remoteUploadResume));
    }

    private static async Task VerifyTransferQueueOnRealSftpAsync(
        ISftpClient sftp,
        string tempDir,
        string remoteFull,
        byte[] expectedSha256)
    {
        var registry = new TransferSessionRegistry();
        registry.Register("docker-s1", sftp);
        await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 2);

        string localTarget = Path.Combine(tempDir, "queued-download.bin");
        string id1 = queue.Enqueue("docker-s1", TransferDirection.Download, remoteFull, localTarget, TransferConflictPolicy.Overwrite);
        TransferProgress done1 = await queue.WaitForCompletionAsync(id1).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(TransferState.Completed, done1.State);
        Assert.Equal(expectedSha256, await ComputeLocalFileSha256Async(localTarget));

        string idRename = queue.Enqueue("docker-s1", TransferDirection.Download, remoteFull, localTarget, TransferConflictPolicy.Rename);
        TransferProgress doneRename = await queue.WaitForCompletionAsync(idRename).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(TransferState.Completed, doneRename.State);
        Assert.NotEqual(localTarget, doneRename.DestinationPath);
        Assert.Equal(expectedSha256, await ComputeLocalFileSha256Async(doneRename.DestinationPath));
    }
}
