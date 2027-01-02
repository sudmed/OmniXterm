using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M303SftpSearchAndTraversalQaTests
{
    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("nested/../../escape.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("\\etc\\passwd")]
    [InlineData("..\\escape.txt")]
    [InlineData("C:\\Temp\\evil.txt")]
    [InlineData("normal.txt:Zone.Identifier")]
    [InlineData("bad\0name.txt")]
    public async Task DownloadDirectoryAsync_RejectsMaliciousRemoteFileNames(string maliciousName)
    {
        string tempRoot = CreateTempDir("qa-trav-file");
        string safeTarget = Path.Combine(tempRoot, "download");
        Directory.CreateDirectory(safeTarget);

        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedDirectory("/remote");
            sftp.SeedRawEntry("/remote", CreateEntry(maliciousName, $"/remote/{maliciousName}", isDir: false));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => sftp.DownloadDirectoryAsync("/remote", safeTarget));

            Assert.Empty(Directory.EnumerateFileSystemEntries(safeTarget));
            Assert.False(File.Exists(Path.Combine(tempRoot, "escape.txt")));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task DownloadDirectoryAsync_RejectsMaliciousRemoteDirectoryNames()
    {
        string tempRoot = CreateTempDir("qa-trav-dir");
        string safeTarget = Path.Combine(tempRoot, "download");
        Directory.CreateDirectory(safeTarget);

        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedDirectory("/remote");
            sftp.SeedRawEntry("/remote", CreateEntry("../escape-dir", "/remote/../escape-dir", isDir: true));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => sftp.DownloadDirectoryAsync("/remote", safeTarget));

            Assert.False(Directory.Exists(Path.Combine(tempRoot, "escape-dir")));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task SearchAsync_HonorsCancellationAndMaxVisitedEntriesSafetyCap()
    {
        var sftp = new InMemorySftpTestDouble();
        for (int i = 0; i < 40; i++)
        {
            sftp.SeedFile($"/srv/data/dir{i / 5}/item-{i}.log", "payload"u8.ToArray());
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sftp.SearchAsync(
            "/srv/data",
            new RemoteFileSearchOptions("*.log", UseGlob: true),
            cts.Token));

        IReadOnlyList<RemoteFileEntry> capped = await sftp.SearchAsync(
            "/srv/data",
            new RemoteFileSearchOptions(
                Pattern: "*.log",
                UseGlob: true,
                MaxDepth: 8,
                MaxResults: 100,
                MaxVisitedEntries: 5));

        Assert.True(capped.Count <= 5);
    }

    [Fact]
    public async Task SearchAsync_RespectsCaseSensitivityIncludeDirectoriesAndGlobEscaping()
    {
        var sftp = new InMemorySftpTestDouble();
        sftp.SeedDirectory("/app");
        sftp.SeedDirectory("/app/Logs");
        sftp.SeedFile("/app/Logs/Report[1]+(final).LOG", "a"u8.ToArray());
        sftp.SeedFile("/app/Logs/report[1]+(final).log", "b"u8.ToArray());
        sftp.SeedFile("/app/Logs/other.txt", "c"u8.ToArray());

        IReadOnlyList<RemoteFileEntry> filesOnly = await sftp.SearchAsync(
            "/app",
            new RemoteFileSearchOptions(
                Pattern: "log",
                UseGlob: false,
                IgnoreCase: true,
                IncludeDirectories: false));

        Assert.Equal(2, filesOnly.Count);
        Assert.All(filesOnly, e => Assert.False(e.IsDirectory));

        IReadOnlyList<RemoteFileEntry> caseSensitiveGlob = await sftp.SearchAsync(
            "/app",
            new RemoteFileSearchOptions(
                Pattern: "Report[1]+(final).L?G",
                UseGlob: true,
                IgnoreCase: false,
                IncludeDirectories: false));

        RemoteFileEntry single = Assert.Single(caseSensitiveGlob);
        Assert.Equal("Report[1]+(final).LOG", single.Name);
    }

    [Fact]
    public async Task SearchAsync_DoesNotDescendIntoSymlinkDirectoriesWhenFollowSymlinksIsFalse()
    {
        var sftp = new InMemorySftpTestDouble();
        sftp.SeedFile("/root/direct.txt", "1"u8.ToArray());
        sftp.SeedFile("/external/secret.txt", "2"u8.ToArray());
        sftp.SeedRawEntry(
            "/root",
            new RemoteFileEntry(
                Name: "ext-link",
                FullPath: "/root/ext-link",
                IsDirectory: true,
                IsSymlink: true,
                SymlinkTarget: "/external",
                SizeBytes: 0,
                LastModifiedUtc: DateTimeOffset.UtcNow,
                UnixPermissions: 0x1FF,
                Owner: "1000",
                Group: "1000"));

        IReadOnlyList<RemoteFileEntry> results = await sftp.SearchAsync(
            "/root",
            new RemoteFileSearchOptions("*.txt", UseGlob: true, FollowSymlinks: false));

        RemoteFileEntry found = Assert.Single(results);
        Assert.Equal("/root/direct.txt", found.FullPath);
    }

    [Fact]
    public async Task SftpContractOperations_MkdirRenameChmodChownAndRecursiveDeleteWorkEndToEnd()
    {
        var sftp = new InMemorySftpTestDouble();
        await sftp.CreateDirectoryAsync("/work/nested/deep", recursive: true);
        sftp.SeedFile("/work/nested/deep/file.txt", "abc"u8.ToArray());

        await sftp.RenameAsync("/work/nested/deep/file.txt", "/work/nested/deep/renamed.txt");
        Assert.False(await sftp.ExistsAsync("/work/nested/deep/file.txt"));
        Assert.True(await sftp.ExistsAsync("/work/nested/deep/renamed.txt"));

        await sftp.ChangePermissionsAsync("/work/nested/deep/renamed.txt", 0x1C0u, recursive: false);
        await sftp.ChangeOwnerAsync("/work/nested/deep/renamed.txt", userId: 2000, groupId: 2001, recursive: false);

        RemoteFileEntry? stat = await sftp.TryStatAsync("/work/nested/deep/renamed.txt");
        Assert.NotNull(stat);
        Assert.Equal("-rwx------", stat!.SymbolicPermissions);
        Assert.False(stat.IsHidden);
        Assert.Equal("2000", stat.Owner);
        Assert.Equal("2001", stat.Group);

        await sftp.DeleteAsync("/work", recursive: true);
        Assert.False(await sftp.ExistsAsync("/work"));
        Assert.False(await sftp.ExistsAsync("/work/nested/deep/renamed.txt"));
    }

    [Fact]
    public async Task RecursiveDelete_UnlinksSymlinkWithoutDescendingAndBlocksRootedChildren()
    {
        var deletedFiles = new List<string>();
        var deletedDirs = new List<string>();
        var listedDirs = new List<string>();

        Task<SftpNodeInfo> LStat(string path, CancellationToken _) => Task.FromResult(path switch
        {
            "/work" => new SftpNodeInfo(IsDirectory: true, IsSymlink: false),
            "/work/dir-link" => new SftpNodeInfo(IsDirectory: true, IsSymlink: true),
            _ => new SftpNodeInfo(IsDirectory: false, IsSymlink: false),
        });

        Task<IReadOnlyList<SftpChildEntry>> List(string dir, CancellationToken _)
        {
            listedDirs.Add(dir);
            return Task.FromResult<IReadOnlyList<SftpChildEntry>>([new SftpChildEntry("dir-link", true, true)]);
        }

        await SftpRecursiveOperations.DeleteAsync(
            "/work", true, LStat, List,
            (f, _) => { deletedFiles.Add(f); return Task.CompletedTask; },
            (d, _) => { deletedDirs.Add(d); return Task.CompletedTask; },
            default);

        Assert.Equal(["/work"], listedDirs);
        Assert.Equal(["/work/dir-link"], deletedFiles);
        Assert.Equal(["/work"], deletedDirs);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SftpRecursiveOperations.DeleteAsync(
            "/work", true, LStat,
            (_, _) => Task.FromResult<IReadOnlyList<SftpChildEntry>>([new SftpChildEntry("/etc/passwd", false, false)]),
            (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, default));
    }

    private static RemoteFileEntry CreateEntry(string name, string fullPath, bool isDir) => new(
        Name: name,
        FullPath: fullPath,
        IsDirectory: isDir,
        IsSymlink: false,
        SymlinkTarget: null,
        SizeBytes: isDir ? 0 : 16,
        LastModifiedUtc: DateTimeOffset.UtcNow,
        UnixPermissions: isDir ? 0x1EDu : 0x1A4u,
        Owner: "1000",
        Group: "1000");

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
