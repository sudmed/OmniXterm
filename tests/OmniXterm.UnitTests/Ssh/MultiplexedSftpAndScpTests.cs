using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Scp;
using OmniXterm.Protocols.Ssh.Sftp;
using Renci.SshNet;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class MultiplexedSftpAndScpTests
{
    [Fact]
    public async Task MultiplexedSftpClient_ExercisesAllDirectoryStatOwnerPermissionAndTransferOperations()
    {
        var backend = new FakeSftpBackend();
        var lease = new FakeAsyncLease();
        var client = new MultiplexedSftpClient(backend, lease, () => !lease.Disposed);

        Assert.True(client.IsConnected);
        Assert.Equal("/home/user", await client.GetWorkingDirectoryAsync());

        await VerifyDirectoryListingAndStatAsync(client, backend);
        await VerifyRenamePermissionsAndOwnerAsync(client, backend);
        await VerifyFileAndDirectoryTransfersAsync(client);

        await client.DeleteAsync("/work/a", recursive: true);
        Assert.False(await client.ExistsAsync("/work/a"));

        await client.DisposeAsync();
        await client.DisposeAsync();
        Assert.True(backend.Disposed);
        Assert.True(lease.Disposed);
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetWorkingDirectoryAsync());
    }

    [Fact]
    public async Task MultiplexedScpClient_EnforcesShellQuote_AndExercisesFileAndStreamTransfers()
    {
        var backend = new FakeScpBackend();
        var lease = new FakeAsyncLease();
        var scp = new MultiplexedScpClient(backend, lease, () => !lease.Disposed);

        Assert.True(scp.IsConnected);
        Assert.Same(ScpPathSanitizer.RequiredTransformation, scp.ActiveTransformation);

        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-m306-scp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await VerifyScpFileAndStreamRoundTripsAsync(scp, backend, tempDir);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        await scp.DisposeAsync();
        await scp.DisposeAsync();
        Assert.True(backend.Disposed);
        Assert.True(lease.Disposed);
        Assert.False(scp.IsConnected);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => scp.DownloadStreamAsync("/r", new MemoryStream()));
    }

    private static async Task VerifyDirectoryListingAndStatAsync(MultiplexedSftpClient client, FakeSftpBackend backend)
    {
        await client.CreateDirectoryAsync("/", recursive: true);
        await client.CreateDirectoryAsync(".", recursive: true);
        await client.CreateDirectoryAsync("/work/a/b", recursive: true);
        await client.CreateDirectoryAsync("/work/single");
        Assert.True(await client.ExistsAsync("/work/a/b"));
        Assert.True(await client.ExistsAsync("/work/single"));

        backend.SetFile("/work/a/b/hello.txt", Encoding.UTF8.GetBytes("0123456789"), mode: 0x8FFF);
        backend.SetSymlink("/work/a/b/link.txt", "/work/a/b/hello.txt");
        backend.SetSymlink("/work/a/b/broken.txt", null);

        IReadOnlyList<RemoteFileEntry> entries = await client.ListDirectoryAsync("/work/a/b");
        Assert.Equal(3, entries.Count);
        Assert.Equal(0x0FFFu, Assert.Single(entries, e => e.Name == "hello.txt").UnixPermissions);
        Assert.Equal("/work/a/b/hello.txt", Assert.Single(entries, e => e.Name == "link.txt").SymlinkTarget);
        Assert.Null(Assert.Single(entries, e => e.Name == "broken.txt").SymlinkTarget);

        backend.SetFile("/home/user/rel.txt", Encoding.UTF8.GetBytes("rel"));
        Assert.NotNull(await client.TryStatAsync("rel.txt", followSymlinks: true));
        Assert.NotNull(await client.TryStatAsync("/work/a/b/hello.txt", followSymlinks: true));
        RemoteFileEntry? statLink = await client.TryStatAsync("/work/a/b/link.txt", followSymlinks: false);
        Assert.NotNull(statLink);
        Assert.True(statLink.IsSymlink);
        Assert.Null(await client.TryStatAsync("/work/missing.txt"));
        Assert.Equal("/work/a/b/hello.txt", await client.ReadLinkAsync("/work/a/b/link.txt"));
    }

    private static async Task VerifyRenamePermissionsAndOwnerAsync(MultiplexedSftpClient client, FakeSftpBackend backend)
    {
        await client.RenameAsync("/work/a/b/hello.txt", "/work/a/b/renamed.txt");
        Assert.True(await client.ExistsAsync("/work/a/b/renamed.txt"));
        await client.ChangePermissionsAsync("/work/a/b/renamed.txt", 0x1EDu, recursive: false);
        Assert.Equal((short)755, backend.LastChangedMode);
        await Assert.ThrowsAsync<ArgumentException>(() => client.ChangeOwnerAsync("/work/a/b/renamed.txt", null, null));
        await client.ChangeOwnerAsync("/work/a/b", userId: 1001, groupId: 1002, recursive: true);
    }

    private static async Task VerifyFileAndDirectoryTransfersAsync(MultiplexedSftpClient client)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-m306-sftp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string localSrc = Path.Combine(tempDir, "src.bin");
            string localDst = Path.Combine(tempDir, "dst.bin");
            await File.WriteAllTextAsync(localSrc, "ABCDEFGHIJ");

            long uploadedBytes = 0;
            await client.UploadFileAsync(localSrc, "/work/uploaded.bin", resumeOffset: 0, new SyncProgress(b => uploadedBytes = b));
            Assert.Equal(10, uploadedBytes);

            await File.WriteAllTextAsync(localDst, "ABCD");
            long downloadedBytes = 0;
            await client.DownloadFileAsync("/work/uploaded.bin", localDst, resumeOffset: 4, new SyncProgress(b => downloadedBytes = b));
            Assert.Equal(10, downloadedBytes);
            Assert.Equal("ABCDEFGHIJ", await File.ReadAllTextAsync(localDst));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.OpenReadAsync("/work/uploaded.bin", offset: 999));

            string treeSrc = Path.Combine(tempDir, "tree");
            string treeDst = Path.Combine(tempDir, "tree-out");
            Directory.CreateDirectory(Path.Combine(treeSrc, "sub"));
            await File.WriteAllTextAsync(Path.Combine(treeSrc, "sub", "item.log"), "log-data");
            await client.UploadDirectoryAsync(treeSrc, "/work/tree");
            await client.DownloadDirectoryAsync("/work/tree", treeDst);
            Assert.Equal("log-data", await File.ReadAllTextAsync(Path.Combine(treeDst, "sub", "item.log")));

            IReadOnlyList<RemoteFileEntry> found = await client.SearchAsync("/work/tree", new RemoteFileSearchOptions("*.log", UseGlob: true));
            Assert.Single(found, f => f.Name == "item.log");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task VerifyScpFileAndStreamRoundTripsAsync(
        MultiplexedScpClient scp,
        FakeScpBackend backend,
        string tempDir)
    {
        string localSrc = Path.Combine(tempDir, "in.txt");
        string localDst = Path.Combine(tempDir, "nested", "out.txt");
        await File.WriteAllTextAsync(localSrc, "scp-payload");

        backend.RemotePathTransformation = RemotePathTransformation.None;

        long upProgress = 0;
        await scp.UploadFileAsync(localSrc, "/remote/file 'a'.txt", new SyncProgress(b => upProgress = b));
        Assert.Same(ScpPathSanitizer.RequiredTransformation, backend.RemotePathTransformation);
        Assert.Equal(11, upProgress);

        long downProgress = 0;
        await scp.DownloadFileAsync("/remote/file 'a'.txt", localDst, new SyncProgress(b => downProgress = b));
        Assert.Equal("scp-payload", await File.ReadAllTextAsync(localDst));
        Assert.Equal(11, downProgress);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            scp.UploadFileAsync(Path.Combine(tempDir, "missing.txt"), "/remote/x.txt"));

        using var upStream = new MemoryStream(Encoding.UTF8.GetBytes("stream-data"));
        await scp.UploadStreamAsync(upStream, "/remote/stream.bin", new SyncProgress(_ => { }));

        using var downStream = new MemoryStream();
        await scp.DownloadStreamAsync("/remote/stream.bin", downStream, new SyncProgress(_ => { }));
        Assert.Equal("stream-data", Encoding.UTF8.GetString(downStream.ToArray()));
    }
}
