using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Protocols.Ssh.Sftp;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M304RemoteEditAndOsc7QaTests
{
    [Theory]
    [InlineData("file://192.0.2.10/var/log/app", "/var/log/app")]
    [InlineData("file://192.0.2.10/var/log/my%20app/sub%20dir", "/var/log/my app/sub dir")]
    [InlineData("file://192.0.2.10/", "/")]
    [InlineData("file:///opt/data/a/../b/./c", "/opt/data/b/c")]
    public void Osc7PathDecoder_Handles_Rfc5737Host_Root_And_PercentEncodedSpaces(string uri, string expected)
    {
        Assert.True(Osc7PathDecoder.TryDecodePosixPath(uri, out string decoded));
        Assert.Equal(expected, decoded);
    }

    [Theory]
    [InlineData("ftp://192.0.2.10/var/log")]
    [InlineData("ssh://192.0.2.10/var/log")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///D:/secret/file")]
    [InlineData("file://192.0.2.10/var/log/bad%00name")]
    [InlineData("file://192.0.2.10/var/log/bad%2")]
    public void Osc7PathDecoder_Rejects_NonFileSchemes_WindowsDrivePaths_And_MalformedEscapes(string payload)
    {
        Assert.False(Osc7PathDecoder.TryDecodePosixPath(payload, out string decoded));
        Assert.Equal(string.Empty, decoded);
    }

    [Theory]
    [InlineData("/tmp/../../evil.txt")]
    [InlineData("/tmp/..\\..\\evil.txt")]
    [InlineData("C:\\Windows\\System32\\evil.conf")]
    [InlineData("/tmp/CON")]
    [InlineData("/tmp/PRN.txt")]
    [InlineData("/tmp/AUX")]
    [InlineData("/tmp/NUL")]
    [InlineData("/tmp/COM1.cfg")]
    [InlineData("/tmp/LPT9.log")]
    [InlineData("/tmp/trailing.dot.")]
    [InlineData("/tmp/   ")]
    public async Task MaliciousRemoteFileNames_CannotEscape_PerSessionTempDirectory(string remotePath)
    {
        string sanitized = RemoteFileEditSyncService.SanitizeTempFileName(remotePath);
        Assert.False(string.IsNullOrWhiteSpace(sanitized));
        Assert.NotEqual(".", sanitized);
        Assert.NotEqual("..", sanitized);
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('\\', sanitized);
        Assert.DoesNotContain('\0', sanitized);
        Assert.DoesNotContain(':', sanitized);

        string tempRoot = CreateTempRoot();
        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedFile(remotePath, Encoding.UTF8.GetBytes("safe-payload\n"));

            await using var service = new RemoteFileEditSyncService(tempRoot);
            BuiltInRemoteFileDocument doc = await service.OpenForBuiltInEditAsync("sess-mal", sftp, remotePath);

            string fullEditDir = Path.GetFullPath(doc.Handle.LocalDirectory) + Path.DirectorySeparatorChar;
            string fullLocal = Path.GetFullPath(doc.Handle.LocalPath);
            Assert.StartsWith(fullEditDir, fullLocal, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Path.GetFullPath(doc.Handle.LocalDirectory), Path.GetDirectoryName(fullLocal));
            Assert.True(File.Exists(fullLocal));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task NullByteRemotePath_IsRejected_BySanitizerAndOpen()
    {
        Assert.Throws<ArgumentException>(() => RemoteFileEditSyncService.SanitizeTempFileName("/tmp/null\0byte.conf"));

        string tempRoot = CreateTempRoot();
        try
        {
            var sftp = new InMemorySftpTestDouble();
            await using var service = new RemoteFileEditSyncService(tempRoot);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.OpenForBuiltInEditAsync("sess-null", sftp, "/tmp/null\0byte.conf"));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task WindowsAclProtector_AppliesProtectedCurrentUserDacl_ToSessionDir_EditDir_And_File()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempRoot = CreateTempRoot();
        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedFile("/etc/app/secret.env", Encoding.UTF8.GetBytes("TOKEN=test\n"));

            await using var service = new RemoteFileEditSyncService(tempRoot, new WindowsUserOnlyAclProtector());
            BuiltInRemoteFileDocument doc = await service.OpenForBuiltInEditAsync("sess-acl", sftp, "/etc/app/secret.env");

            string sessionDir = Path.GetDirectoryName(doc.Handle.LocalDirectory)!;
            AssertProtectedCurrentUserDirectoryAcl(sessionDir);
            AssertProtectedCurrentUserDirectoryAcl(doc.Handle.LocalDirectory);
            AssertProtectedCurrentUserFileAcl(doc.Handle.LocalPath);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task StrictSftpV3_BuiltInSave_OverwritesExistingFile_WithAndWithoutBackup_AcrossRepeatedSaves()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            var inner = new InMemorySftpTestDouble();
            inner.SeedFile("/etc/app/no-bak.conf", Encoding.UTF8.GetBytes("v1\n"));
            inner.SeedFile("/etc/app/with-bak.conf", Encoding.UTF8.GetBytes("b1\n"));
            var strictSftp = new StrictSftpV3Client(inner);

            await using var service = new RemoteFileEditSyncService(tempRoot);

            BuiltInRemoteFileDocument noBak = await service.OpenForBuiltInEditAsync(
                "sess-v3", strictSftp, "/etc/app/no-bak.conf", createBackupOnSave: false);
            await service.SaveBuiltInEditAsync(noBak.Handle.EditId, "v2\n", false, false, createBackup: false);
            await service.SaveBuiltInEditAsync(noBak.Handle.EditId, "v3\n", false, false, createBackup: false);
            Assert.Equal("v3\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/etc/app/no-bak.conf")));
            Assert.False(inner.ContainsPath("/etc/app/no-bak.conf.bak"));

            BuiltInRemoteFileDocument withBak = await service.OpenForBuiltInEditAsync(
                "sess-v3", strictSftp, "/etc/app/with-bak.conf", createBackupOnSave: true);
            await service.SaveBuiltInEditAsync(withBak.Handle.EditId, "b2\n", false, false, createBackup: true);
            Assert.Equal("b2\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/etc/app/with-bak.conf")));
            Assert.Equal("b1\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/etc/app/with-bak.conf.bak")));

            await service.SaveBuiltInEditAsync(withBak.Handle.EditId, "b3\n", false, false, createBackup: true);
            Assert.Equal("b3\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/etc/app/with-bak.conf")));
            Assert.Equal("b2\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/etc/app/with-bak.conf.bak")));

            IReadOnlyList<RemoteFileEntry> entries = await inner.ListDirectoryAsync("/etc/app");
            Assert.DoesNotContain(entries, e => e.Name.Contains(".oxtmp.", StringComparison.Ordinal));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task StrictSftpV3_ExternalEdit_OverwritesExistingFile_WithAndWithoutBackup()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            var inner = new InMemorySftpTestDouble();
            inner.SeedFile("/srv/app/no-bak.txt", Encoding.UTF8.GetBytes("orig-nb\n"));
            inner.SeedFile("/srv/app/with-bak.txt", Encoding.UTF8.GetBytes("orig-wb\n"));
            var strictSftp = new StrictSftpV3Client(inner);

            var syncedPaths = new List<string>();
            var signal = new SemaphoreSlim(0);
            await using var service = new RemoteFileEditSyncService(
                tempRoot, debounceInterval: TimeSpan.FromMilliseconds(80));
            service.SyncStateChanged += ev =>
            {
                if (ev.State == RemoteEditSyncState.Synced)
                {
                    lock (syncedPaths) { syncedPaths.Add(ev.RemotePath); }
                    signal.Release();
                }
            };

            RemoteFileEditHandle hNoBak = await service.OpenForExternalEditAsync(
                "sess-ext-v3", strictSftp, "/srv/app/no-bak.txt", createBackupOnSave: false);
            await File.WriteAllTextAsync(hNoBak.LocalPath, "updated-nb\n");
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("updated-nb\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/srv/app/no-bak.txt")));
            Assert.False(inner.ContainsPath("/srv/app/no-bak.txt.bak"));

            RemoteFileEditHandle hWithBak = await service.OpenForExternalEditAsync(
                "sess-ext-v3", strictSftp, "/srv/app/with-bak.txt", createBackupOnSave: true);
            await File.WriteAllTextAsync(hWithBak.LocalPath, "updated-wb-1\n");
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("orig-wb\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/srv/app/with-bak.txt.bak")));

            string tmpSwap = Path.Combine(hWithBak.LocalDirectory, "with-bak.txt.atomic");
            await File.WriteAllTextAsync(tmpSwap, "updated-wb-2\n");
            File.Move(tmpSwap, hWithBak.LocalPath, overwrite: true);
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("updated-wb-2\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/srv/app/with-bak.txt")));
            Assert.Equal("updated-wb-1\n", Encoding.UTF8.GetString(inner.ReadStoredBytes("/srv/app/with-bak.txt.bak")));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task BuiltInEdit_PreservesCrLfAndUtf8Bom_AndDisposeAsyncCleansAllTempFiles()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            var inner = new InMemorySftpTestDouble();
            byte[] bomCrLf = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("line1\r\nline2\r\n")];
            inner.SeedFile("/etc/app/win.ini", bomCrLf);

            string localPath;
            string sessionDir;
            await using (var service = new RemoteFileEditSyncService(tempRoot))
            {
                BuiltInRemoteFileDocument doc = await service.OpenForBuiltInEditAsync("sess-bom", inner, "/etc/app/win.ini");
                Assert.True(doc.UsesCrLf);
                Assert.True(doc.HasUtf8Bom);
                localPath = doc.Handle.LocalPath;
                sessionDir = Path.GetDirectoryName(doc.Handle.LocalDirectory)!;

                await service.SaveBuiltInEditAsync(doc.Handle.EditId, "a\nb\n", usesCrLf: true, hasUtf8Bom: true, createBackup: false);
                byte[] saved = inner.ReadStoredBytes("/etc/app/win.ini");
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, saved[..3]);
                Assert.Equal("a\r\nb\r\n", Encoding.UTF8.GetString(saved[3..]));
            }

            Assert.False(File.Exists(localPath));
            Assert.False(Directory.Exists(sessionDir));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void AssertProtectedCurrentUserDirectoryAcl(string directoryPath)
    {
        if (!OperatingSystem.IsWindows()) { return; }
        DirectorySecurity security = new DirectoryInfo(directoryPath).GetAccessControl();
        AssertProtectedCurrentUserRules(security);
    }

    private static void AssertProtectedCurrentUserFileAcl(string filePath)
    {
        if (!OperatingSystem.IsWindows()) { return; }
        FileSecurity security = new FileInfo(filePath).GetAccessControl();
        AssertProtectedCurrentUserRules(security);
    }

    private static void AssertProtectedCurrentUserRules(FileSystemSecurity security)
    {
        if (!OperatingSystem.IsWindows()) { return; }
        Assert.True(security.AreAccessRulesProtected);
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        SecurityIdentifier? currentSid = current.User;
        Assert.NotNull(currentSid);
        AuthorizationRuleCollection rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        Assert.NotEmpty(rules);
        foreach (FileSystemAccessRule rule in rules.OfType<FileSystemAccessRule>())
        {
            Assert.Equal(currentSid, rule.IdentityReference);
        }
    }

    private static string CreateTempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ox-m304-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup in test teardown.
        }
    }

    private sealed class StrictSftpV3Client(InMemorySftpTestDouble inner) : ISftpClient
    {
        public bool IsConnected => inner.IsConnected;
        public Task<string> GetWorkingDirectoryAsync(CancellationToken ct = default) => inner.GetWorkingDirectoryAsync(ct);
        public Task<IReadOnlyList<RemoteFileEntry>> ListDirectoryAsync(string remotePath, CancellationToken ct = default) => inner.ListDirectoryAsync(remotePath, ct);
        public Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default) => inner.CreateDirectoryAsync(remotePath, ct);
        public Task CreateDirectoryAsync(string remotePath, bool recursive, CancellationToken ct = default) => inner.CreateDirectoryAsync(remotePath, recursive, ct);

        public async Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
        {
            if (await inner.ExistsAsync(newPath, ct))
            {
                throw new IOException($"SFTP v3 SSH_FX_FAILURE: destination '{newPath}' already exists.");
            }

            await inner.RenameAsync(oldPath, newPath, ct);
        }

        public Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default) => inner.DeleteAsync(remotePath, recursive, ct);
        public Task ChangePermissionsAsync(string remotePath, uint octalMode, bool recursive, CancellationToken ct = default) => inner.ChangePermissionsAsync(remotePath, octalMode, recursive, ct);
        public Task ChangeOwnerAsync(string remotePath, int? userId, int? groupId, bool recursive = false, CancellationToken ct = default) => inner.ChangeOwnerAsync(remotePath, userId, groupId, recursive, ct);
        public Task<RemoteFileEntry?> TryStatAsync(string remotePath, bool followSymlinks = true, CancellationToken ct = default) => inner.TryStatAsync(remotePath, followSymlinks, ct);
        public Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default) => inner.ExistsAsync(remotePath, ct);
        public Task<string?> ReadLinkAsync(string remotePath, CancellationToken ct = default) => inner.ReadLinkAsync(remotePath, ct);
        public Task<Stream> OpenReadAsync(string remotePath, long offset = 0, CancellationToken ct = default) => inner.OpenReadAsync(remotePath, offset, ct);
        public Task<Stream> OpenWriteAsync(string remotePath, long offset = 0, bool truncate = true, CancellationToken ct = default) => inner.OpenWriteAsync(remotePath, offset, truncate, ct);
        public Task UploadFileAsync(string localPath, string remotePath, long resumeOffset, IProgress<long>? progress, CancellationToken ct = default) => inner.UploadFileAsync(localPath, remotePath, resumeOffset, progress, ct);
        public Task DownloadFileAsync(string remotePath, string localPath, long resumeOffset, IProgress<long>? progress, CancellationToken ct = default) => inner.DownloadFileAsync(remotePath, localPath, resumeOffset, progress, ct);
        public Task UploadDirectoryAsync(string localDirectory, string remoteDirectory, IProgress<long>? progress = null, CancellationToken ct = default) => inner.UploadDirectoryAsync(localDirectory, remoteDirectory, progress, ct);
        public Task DownloadDirectoryAsync(string remoteDirectory, string localDirectory, IProgress<long>? progress = null, CancellationToken ct = default) => inner.DownloadDirectoryAsync(remoteDirectory, localDirectory, progress, ct);
        public Task<IReadOnlyList<RemoteFileEntry>> SearchAsync(string rootRemotePath, RemoteFileSearchOptions options, CancellationToken ct = default) => inner.SearchAsync(rootRemotePath, options, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
