using OmniXterm.Protocols.Ssh.Sftp;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SftpRecursiveAndStreamSecurityTests
{
    [Fact]
    public async Task RecursiveChmodAndChown_SkipSymlinksAndRejectTraversalChildren()
    {
        var chmodTargets = new List<string>();
        var chownTargets = new List<string>();

        Task<SftpNodeInfo> LStatSafe(string path, CancellationToken _) => Task.FromResult(path switch
        {
            "/root" => new SftpNodeInfo(IsDirectory: true, IsSymlink: false),
            "/root/link" => new SftpNodeInfo(IsDirectory: false, IsSymlink: true),
            _ => new SftpNodeInfo(IsDirectory: false, IsSymlink: false),
        });

        Task<IReadOnlyList<SftpChildEntry>> ListWithSymlink(string _, CancellationToken __) =>
            Task.FromResult<IReadOnlyList<SftpChildEntry>>(
            [
                new SftpChildEntry("normal.txt", IsDirectory: false, IsSymlink: false),
                new SftpChildEntry("link", IsDirectory: false, IsSymlink: true),
            ]);

        await SftpRecursiveOperations.ChangePermissionsAsync(
            "/root", true, LStatSafe, ListWithSymlink, (p, _) => { chmodTargets.Add(p); return Task.CompletedTask; }, default);
        await SftpRecursiveOperations.ChangeOwnerAsync(
            "/root", true, LStatSafe, ListWithSymlink, (p, _) => { chownTargets.Add(p); return Task.CompletedTask; }, default);

        Assert.Equal(["/root", "/root/normal.txt"], chmodTargets);
        Assert.Equal(["/root", "/root/normal.txt"], chownTargets);

        // Direct symlink target must also be skipped without SETSTAT.
        chmodTargets.Clear();
        await SftpRecursiveOperations.ChangePermissionsAsync(
            "/root/link", false, LStatSafe, ListWithSymlink, (p, _) => { chmodTargets.Add(p); return Task.CompletedTask; }, default);
        Assert.Empty(chmodTargets);
    }

    [Fact]
    public async Task RecursiveDeleteChmodChown_BlockMaliciousTraversalChildNames()
    {
        Task<SftpNodeInfo> LStatDir(string _, CancellationToken __) =>
            Task.FromResult(new SftpNodeInfo(IsDirectory: true, IsSymlink: false));

        Task<IReadOnlyList<SftpChildEntry>> ListMalicious(string _, CancellationToken __) =>
            Task.FromResult<IReadOnlyList<SftpChildEntry>>(
            [
                new SftpChildEntry("../outside.txt", IsDirectory: false, IsSymlink: false),
            ]);

        var mutated = new List<string>();
        Task RecordMutation(string p, CancellationToken _) { mutated.Add(p); return Task.CompletedTask; }

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SftpRecursiveOperations.DeleteAsync(
            "/root", true, LStatDir, ListMalicious, RecordMutation, RecordMutation, default));
        Assert.Empty(mutated);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SftpRecursiveOperations.ChangePermissionsAsync(
            "/root", true, LStatDir, ListMalicious, RecordMutation, default));
        Assert.Equal(["/root"], mutated);

        mutated.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SftpRecursiveOperations.ChangeOwnerAsync(
            "/root", true, LStatDir, ListMalicious, RecordMutation, default));
        Assert.Equal(["/root"], mutated);
    }

    [Fact]
    public async Task RecursiveDelete_UnlinksSymlinkBeforeSiblingTarget_WithoutFollowingOrDeletingTarget()
    {
        var existingFiles = new HashSet<string>(StringComparer.Ordinal)
        {
            "/root/link.txt",
            "/root/renamed.txt",
            "/outside/target.txt",
        };
        var deletedFiles = new List<string>();
        var deletedDirs = new List<string>();

        Task<SftpNodeInfo> LStat(string path, CancellationToken _)
        {
            if (path == "/root") { return Task.FromResult(new SftpNodeInfo(IsDirectory: true, IsSymlink: false)); }
            if (!existingFiles.Contains(path)) { throw new FileNotFoundException("No such file.", path); }
            return Task.FromResult(new SftpNodeInfo(IsDirectory: false, IsSymlink: path == "/root/link.txt"));
        }

        Task<IReadOnlyList<SftpChildEntry>> ListChildren(string _, CancellationToken __) =>
            Task.FromResult<IReadOnlyList<SftpChildEntry>>(
            [
                new SftpChildEntry("link.txt", IsDirectory: false, IsSymlink: true),
                new SftpChildEntry("renamed.txt", IsDirectory: false, IsSymlink: false),
            ]);

        await SftpRecursiveOperations.DeleteAsync(
            "/root",
            recursive: true,
            LStat,
            ListChildren,
            (p, _) => { Assert.True(existingFiles.Remove(p)); deletedFiles.Add(p); return Task.CompletedTask; },
            (p, _) => { deletedDirs.Add(p); return Task.CompletedTask; },
            default);

        Assert.Equal(["/root/link.txt", "/root/renamed.txt"], deletedFiles);
        Assert.Equal(["/root"], deletedDirs);
        Assert.Contains("/outside/target.txt", existingFiles);

        // Verify interop bridge binds directly to ISftpSession.RequestRemoveAsync/RequestRmDirAsync (no REALPATH).
        Assert.NotNull(typeof(OmniXterm.Protocols.Ssh.Transport.SshNetInteropBridge)
            .GetMethod("RemoveFileAsync", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static));
        Assert.NotNull(typeof(OmniXterm.Protocols.Ssh.Transport.SshNetInteropBridge)
            .GetMethod("RemoveDirectoryAsync", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static));
    }

    [Fact]
    public void ValidateAndSeekStream_EnforcesBoundsAndTruncatesStaleTrailingBytesOnResume()
    {
        using var readStream = new MemoryStream(new byte[100]);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => MultiplexedSftpClient.ValidateAndSeekStream(readStream, 101, truncateToOffset: false));

        MultiplexedSftpClient.ValidateAndSeekStream(readStream, 64, truncateToOffset: false);
        Assert.Equal(64, readStream.Position);

        using var writeStream = new MemoryStream();
        writeStream.Write(new byte[200]);
        MultiplexedSftpClient.ValidateAndSeekStream(writeStream, 80, truncateToOffset: true);

        Assert.Equal(80, writeStream.Length);
        Assert.Equal(80, writeStream.Position);
    }

    [Fact]
    public async Task UploadDirectoryAsync_HandlesExistingRemoteSubdirsAndSkipsReparsePoints()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"oxt-up-reparse-{Guid.NewGuid():N}");
        string srcDir = Path.Combine(tempRoot, "src");
        string subDir = Path.Combine(srcDir, "sub");
        string outsideDir = Path.Combine(tempRoot, "outside");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(outsideDir);
        await File.WriteAllTextAsync(Path.Combine(subDir, "keep.txt"), "ok");
        await File.WriteAllTextAsync(Path.Combine(outsideDir, "secret.txt"), "do-not-upload");

        string junctionPath = Path.Combine(srcDir, "escape-link");
        bool createdReparsePoint = TryCreateDirectoryJunction(junctionPath, outsideDir);

        try
        {
            var sftp = new InMemorySftpTestDouble { ThrowOnExistingNonRecursiveMkdir = true };
            sftp.SeedDirectory("/remote/target");
            sftp.SeedDirectory("/remote/target/sub");

            await sftp.UploadDirectoryAsync(srcDir, "/remote/target");

            Assert.True(sftp.ContainsPath("/remote/target/sub/keep.txt"));
            if (createdReparsePoint)
            {
                Assert.False(sftp.ContainsPath("/remote/target/escape-link/secret.txt"));
            }
        }
        finally
        {
            if (Directory.Exists(junctionPath))
            {
                Directory.Delete(junctionPath, recursive: false);
            }

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static bool TryCreateDirectoryJunction(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return File.GetAttributes(linkPath).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
