using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Sftp;
using Xunit;
using static OmniXterm.IntegrationTests.Ssh.SftpScpDockerTestHelpers;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class RemoteFileEditSyncDockerTests
{
    [Fact]
    public async Task BuiltInEdit_ExistingRemoteFile_OverwritesOverRealOpenSshSftp_WithAndWithoutBackup()
    {
        string tempDir = CreateTempDir("m304-builtin");
        string remoteDir = $"/tmp/ox-m304-builtin-{Guid.NewGuid():N}";
        string editRoot = Path.Combine(tempDir, "temp-edit");
        Directory.CreateDirectory(editRoot);

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            await using ISftpClient sftp = await transport.OpenSftpAsync();

            try
            {
                await sftp.CreateDirectoryAsync(remoteDir, recursive: true);
                string noBakPath = $"{remoteDir}/no-bak.conf";
                string withBakPath = $"{remoteDir}/with-bak.conf";
                await WriteRemoteTextAsync(sftp, noBakPath, "initial-no-bak\n");
                await WriteRemoteTextAsync(sftp, withBakPath, "initial-with-bak\n");

                string localPathToCheck;
                await using (var service = new RemoteFileEditSyncService(editRoot))
                {
                    localPathToCheck = await VerifyBuiltInNoBackupOverwriteAsync(service, sftp, noBakPath);
                    await VerifyBuiltInWithBackupOverwriteAsync(service, sftp, withBakPath);
                }

                Assert.False(File.Exists(localPathToCheck));
                IReadOnlyList<RemoteFileEntry> entries = await sftp.ListDirectoryAsync(remoteDir);
                Assert.DoesNotContain(entries, e => e.Name.Contains(".oxtmp.", StringComparison.Ordinal));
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
    public async Task ExternalEdit_InPlaceAndAtomicRename_OverwritesExistingRemoteFile_WithAndWithoutBackup()
    {
        string tempDir = CreateTempDir("m304-external");
        string remoteDir = $"/tmp/ox-m304-external-{Guid.NewGuid():N}";
        string editRoot = Path.Combine(tempDir, "temp-edit");
        Directory.CreateDirectory(editRoot);

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            await using ISftpClient sftp = await transport.OpenSftpAsync();

            try
            {
                await sftp.CreateDirectoryAsync(remoteDir, recursive: true);
                string noBakPath = $"{remoteDir}/script-nobak.sh";
                string withBakPath = $"{remoteDir}/script-bak.sh";
                await WriteRemoteTextAsync(sftp, noBakPath, "#!/bin/sh\necho nb-v1\n");
                await WriteRemoteTextAsync(sftp, withBakPath, "#!/bin/sh\necho wb-v1\n");

                await VerifyExternalEditOverwriteFlowsAsync(editRoot, sftp, noBakPath, withBakPath);
                IReadOnlyList<RemoteFileEntry> entries = await sftp.ListDirectoryAsync(remoteDir);
                Assert.DoesNotContain(entries, e => e.Name.Contains(".oxtmp.", StringComparison.Ordinal));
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

    private static async Task<string> VerifyBuiltInNoBackupOverwriteAsync(
        RemoteFileEditSyncService service,
        ISftpClient sftp,
        string remotePath)
    {
        BuiltInRemoteFileDocument doc = await service.OpenForBuiltInEditAsync(
            "docker-builtin", sftp, remotePath, createBackupOnSave: false);
        Assert.Equal("initial-no-bak\n", doc.Content);

        await service.SaveBuiltInEditAsync(doc.Handle.EditId, "updated-no-bak-v2\n", false, false, createBackup: false);
        Assert.Equal("updated-no-bak-v2\n", await ReadRemoteTextAsync(sftp, remotePath));
        Assert.False(await sftp.ExistsAsync(remotePath + ".bak"));

        await service.SaveBuiltInEditAsync(doc.Handle.EditId, "updated-no-bak-v3\n", false, false, createBackup: false);
        Assert.Equal("updated-no-bak-v3\n", await ReadRemoteTextAsync(sftp, remotePath));
        Assert.False(await sftp.ExistsAsync(remotePath + ".bak"));
        return doc.Handle.LocalPath;
    }

    private static async Task VerifyBuiltInWithBackupOverwriteAsync(
        RemoteFileEditSyncService service,
        ISftpClient sftp,
        string remotePath)
    {
        BuiltInRemoteFileDocument doc = await service.OpenForBuiltInEditAsync(
            "docker-builtin", sftp, remotePath, createBackupOnSave: true);
        Assert.Equal("initial-with-bak\n", doc.Content);

        await service.SaveBuiltInEditAsync(doc.Handle.EditId, "updated-with-bak-v2\n", false, false, createBackup: true);
        Assert.Equal("updated-with-bak-v2\n", await ReadRemoteTextAsync(sftp, remotePath));
        Assert.Equal("initial-with-bak\n", await ReadRemoteTextAsync(sftp, remotePath + ".bak"));

        await service.SaveBuiltInEditAsync(doc.Handle.EditId, "updated-with-bak-v3\n", false, false, createBackup: true);
        Assert.Equal("updated-with-bak-v3\n", await ReadRemoteTextAsync(sftp, remotePath));
        Assert.Equal("updated-with-bak-v2\n", await ReadRemoteTextAsync(sftp, remotePath + ".bak"));
    }

    private static async Task VerifyExternalEditOverwriteFlowsAsync(
        string editRoot,
        ISftpClient sftp,
        string noBakPath,
        string withBakPath)
    {
        var syncSignal = new SemaphoreSlim(0);
        await using var service = new RemoteFileEditSyncService(
            editRoot, debounceInterval: TimeSpan.FromMilliseconds(150));
        service.SyncStateChanged += ev =>
        {
            if (ev.State == RemoteEditSyncState.Synced)
            {
                syncSignal.Release();
            }
        };

        RemoteFileEditHandle hNoBak = await service.OpenForExternalEditAsync(
            "docker-ext", sftp, noBakPath, createBackupOnSave: false);
        await File.WriteAllTextAsync(hNoBak.LocalPath, "#!/bin/sh\necho nb-v2\n");
        Assert.True(await syncSignal.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal("#!/bin/sh\necho nb-v2\n", await ReadRemoteTextAsync(sftp, noBakPath));
        Assert.False(await sftp.ExistsAsync(noBakPath + ".bak"));

        RemoteFileEditHandle hWithBak = await service.OpenForExternalEditAsync(
            "docker-ext", sftp, withBakPath, createBackupOnSave: true);
        await File.WriteAllTextAsync(hWithBak.LocalPath, "#!/bin/sh\necho wb-v2\n");
        Assert.True(await syncSignal.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal("#!/bin/sh\necho wb-v2\n", await ReadRemoteTextAsync(sftp, withBakPath));
        Assert.Equal("#!/bin/sh\necho wb-v1\n", await ReadRemoteTextAsync(sftp, withBakPath + ".bak"));

        string atomicTmp = Path.Combine(hWithBak.LocalDirectory, "script-bak.sh.tmp");
        await File.WriteAllTextAsync(atomicTmp, "#!/bin/sh\necho wb-v3-atomic\n");
        File.Move(atomicTmp, hWithBak.LocalPath, overwrite: true);
        Assert.True(await syncSignal.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal("#!/bin/sh\necho wb-v3-atomic\n", await ReadRemoteTextAsync(sftp, withBakPath));
        Assert.Equal("#!/bin/sh\necho wb-v2\n", await ReadRemoteTextAsync(sftp, withBakPath + ".bak"));

        string sessionDir = Path.GetDirectoryName(hWithBak.LocalDirectory)!;
        await service.CleanupSessionAsync("docker-ext");
        Assert.False(File.Exists(hNoBak.LocalPath));
        Assert.False(File.Exists(hWithBak.LocalPath));
        Assert.False(Directory.Exists(sessionDir));
    }

    private static async Task WriteRemoteTextAsync(ISftpClient sftp, string remotePath, string content)
    {
        await using Stream stream = await sftp.OpenWriteAsync(remotePath, offset: 0, truncate: true);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(content));
        await stream.FlushAsync();
    }

    private static async Task<string> ReadRemoteTextAsync(ISftpClient sftp, string remotePath)
    {
        await using Stream stream = await sftp.OpenReadAsync(remotePath);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }
}
