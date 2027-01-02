using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Protocols.Ssh.Sftp;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M304Osc7AndRemoteEditSyncTests
{
    [Theory]
    [InlineData("file://srv01.internal/home/deploy/app", "/home/deploy/app")]
    [InlineData("file:///var/log/nginx/", "/var/log/nginx")]
    [InlineData("file://localhost/home/user/my%20projects/sub%20dir", "/home/user/my projects/sub dir")]
    [InlineData("file://host/opt/a/b/../c/./d", "/opt/a/c/d")]
    [InlineData("file://host/etc/nginx?foo=1#sec", "/etc/nginx")]
    [InlineData("/srv/data/releases", "/srv/data/releases")]
    public void Osc7PathDecoder_Decodes_Valid_Posix_Paths(string payload, string expected)
    {
        bool ok = Osc7PathDecoder.TryDecodePosixPath(payload, out string decoded);
        Assert.True(ok);
        Assert.Equal(expected, decoded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/etc")]
    [InlineData("file:///C:/Users/Admin")]
    [InlineData("file://host/home/bad%00null")]
    [InlineData("file://host/home/bad%ZZescape")]
    [InlineData("file://host/home/esc%1Bseq")]
    [InlineData("file://host/home/bell%07dir")]
    [InlineData("file://host/home/tab%09dir")]
    [InlineData("file://host/home/del%7Fdir")]
    [InlineData("relative/path")]
    public void Osc7PathDecoder_Rejects_Invalid_Or_ControlChar_Payloads(string payload)
    {
        bool ok = Osc7PathDecoder.TryDecodePosixPath(payload, out string decoded);
        Assert.False(ok);
        Assert.Equal(string.Empty, decoded);
    }

    [Fact]
    public void Osc7PathDecoder_Decodes_Utf8_Percent_Encoded_Segments()
    {
        bool ok = Osc7PathDecoder.TryDecodePosixPath("file://host/home/user/caf%C3%A9", out string decoded);
        Assert.True(ok);
        Assert.Equal("/home/user/caf\u00e9", decoded);
    }

    [Fact]
    public void Osc7PathDecoder_Extracts_Passive_Prompt_Path_Safely()
    {
        Assert.True(Osc7PathDecoder.TryExtractPassivePromptPath(
            "deploy@app-01:~/services/api$ ", "/home/deploy", out string homeExpanded));
        Assert.Equal("/home/deploy/services/api", homeExpanded);

        Assert.True(Osc7PathDecoder.TryExtractPassivePromptPath(
            "root@db-01:/var/log/postgres# ", "/root", out string absolute));
        Assert.Equal("/var/log/postgres", absolute);

        Assert.False(Osc7PathDecoder.TryExtractPassivePromptPath(
            "normal terminal output line without prompt", "/home/deploy", out _));
    }

    [Theory]
    [InlineData("/etc/nginx/nginx.conf", "nginx.conf")]
    [InlineData("/tmp/../../etc/passwd", "passwd")]
    [InlineData("/tmp/CON", "file_CON")]
    [InlineData("/tmp/CON.foo.bar", "file_CON.foo.bar")]
    [InlineData("/tmp/CONIN$.txt", "file_CONIN$.txt")]
    [InlineData("/tmp/CONOUT$", "file_CONOUT$")]
    [InlineData("/tmp/nul.txt", "file_nul.txt")]
    [InlineData("/tmp/foo . ", "foo")]
    [InlineData("/tmp/bad:name*?.txt", "bad_name__.txt")]
    public void RemoteFileEditSyncService_Sanitizes_Temp_FileNames(string remotePath, string expected)
    {
        string sanitized = RemoteFileEditSyncService.SanitizeTempFileName(remotePath);
        Assert.Equal(expected, sanitized);
        Assert.DoesNotContain("..", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('\\', sanitized);
    }

    [Fact]
    public void SanitizeSessionSegment_Prevents_Collisions_And_Reserved_Names()
    {
        string segA = RemoteFileEditSyncService.SanitizeSessionSegment("a:b");
        string segB = RemoteFileEditSyncService.SanitizeSessionSegment("a/b");
        string segReserved = RemoteFileEditSyncService.SanitizeSessionSegment("CON");

        Assert.NotEqual(segA, segB);
        Assert.StartsWith("sess_", segReserved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuiltInEdit_Protects_Temp_Acl_Saves_Atomically_With_Bak_And_Cleans_Up()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedFile("/etc/app/config.yaml", Encoding.UTF8.GetBytes("port: 8080\nmode: dev\n"));

            var recordingAcl = new RecordingAclProtector();
            await using var service = new RemoteFileEditSyncService(tempRoot, recordingAcl);

            BuiltInRemoteFileDocument doc = await service.OpenForBuiltInEditAsync(
                "ssh-sess-1", sftp, "/etc/app/config.yaml", createBackupOnSave: true);

            Assert.Equal("port: 8080\nmode: dev\n", doc.Content);
            Assert.Contains(doc.Handle.LocalDirectory, recordingAcl.ProtectedDirectories);
            Assert.Contains(doc.Handle.LocalPath, recordingAcl.ProtectedFiles);

            await service.SaveBuiltInEditAsync(
                doc.Handle.EditId, "port: 9090\r\nmode: prod\r\n", usesCrLf: false, hasUtf8Bom: false, createBackup: true);

            Assert.Equal("port: 9090\nmode: prod\n", Encoding.UTF8.GetString(sftp.ReadStoredBytes("/etc/app/config.yaml")));
            Assert.Equal("port: 8080\nmode: dev\n", Encoding.UTF8.GetString(sftp.ReadStoredBytes("/etc/app/config.yaml.bak")));
            Assert.DoesNotContain(await sftp.ListDirectoryAsync("/etc/app"), e => e.Name.Contains(".oxtmp.", StringComparison.Ordinal));

            await service.CloseEditSessionAsync(doc.Handle.EditId);
            Assert.False(File.Exists(doc.Handle.LocalPath));
            Assert.False(Directory.Exists(doc.Handle.LocalDirectory));
            Assert.Equal(0, service.ActiveEditCount);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task ExternalEdit_Debounces_Direct_And_AtomicRename_Writes_And_Cleans_Session()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedFile("/home/ops/deploy.sh", Encoding.UTF8.GetBytes("#!/bin/sh\necho v1\n"));

            (TaskCompletionSource<RemoteEditSyncEvent> first, TaskCompletionSource<RemoteEditSyncEvent> second) =
                CreateSyncSignals(out Action<RemoteEditSyncEvent> listener);
            await using var service = new RemoteFileEditSyncService(
                tempRoot,
                aclProtector: OperatingSystem.IsWindows() ? new WindowsUserOnlyAclProtector() : null,
                debounceInterval: TimeSpan.FromMilliseconds(120));
            service.SyncStateChanged += listener;

            RemoteFileEditHandle handle = await service.OpenForExternalEditAsync(
                "ssh-ext-1", sftp, "/home/ops/deploy.sh", createBackupOnSave: true);
            AssertWindowsCurrentUserAcl(handle.LocalDirectory);

            await VerifyDirectAndAtomicExternalWritesAsync(handle, sftp, first.Task, second.Task);
            await VerifySessionCleanupAsync(service, handle);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public async Task CleanupOrphanTempDirectories_Removes_Stale_Dirs_And_Preserves_Active()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            string orphanDir = Path.Combine(tempRoot, "crashed-session-old");
            Directory.CreateDirectory(orphanDir);
            await File.WriteAllTextAsync(Path.Combine(orphanDir, "secret.conf"), "stale-secret");

            var sftp = new InMemorySftpTestDouble();
            sftp.SeedFile("/etc/hosts", Encoding.UTF8.GetBytes("127.0.0.1 localhost\n"));

            await using var service = new RemoteFileEditSyncService(tempRoot);
            BuiltInRemoteFileDocument active = await service.OpenForBuiltInEditAsync("active-sess", sftp, "/etc/hosts");

            Assert.Equal(1, service.CleanupOrphanTempDirectories());
            Assert.False(Directory.Exists(orphanDir));
            Assert.True(File.Exists(active.Handle.LocalPath));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static (TaskCompletionSource<RemoteEditSyncEvent>, TaskCompletionSource<RemoteEditSyncEvent>)
        CreateSyncSignals(out Action<RemoteEditSyncEvent> handler)
    {
        var first = new TaskCompletionSource<RemoteEditSyncEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<RemoteEditSyncEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        handler = ev =>
        {
            if (ev.State != RemoteEditSyncState.Synced) { return; }
            int n = Interlocked.Increment(ref count);
            if (n == 1) { first.TrySetResult(ev); }
            else if (n == 2) { second.TrySetResult(ev); }
        };
        return (first, second);
    }

    private static async Task VerifyDirectAndAtomicExternalWritesAsync(
        RemoteFileEditHandle handle,
        InMemorySftpTestDouble sftp,
        Task<RemoteEditSyncEvent> firstSyncTask,
        Task<RemoteEditSyncEvent> secondSyncTask)
    {
        await File.WriteAllTextAsync(handle.LocalPath, "#!/bin/sh\necho v2-draft\n");
        await File.WriteAllTextAsync(handle.LocalPath, "#!/bin/sh\necho v2-final\n");

        RemoteEditSyncEvent first = await firstSyncTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("/home/ops/deploy.sh", first.RemotePath);
        Assert.Equal("#!/bin/sh\necho v2-final\n", Encoding.UTF8.GetString(sftp.ReadStoredBytes("/home/ops/deploy.sh")));
        Assert.Equal("#!/bin/sh\necho v1\n", Encoding.UTF8.GetString(sftp.ReadStoredBytes("/home/ops/deploy.sh.bak")));

        string atomicTmp = Path.Combine(handle.LocalDirectory, "deploy.sh.tmp");
        await File.WriteAllTextAsync(atomicTmp, "#!/bin/sh\necho v3-atomic\n");
        File.Move(atomicTmp, handle.LocalPath, overwrite: true);

        RemoteEditSyncEvent second = await secondSyncTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("/home/ops/deploy.sh", second.RemotePath);
        Assert.Equal("#!/bin/sh\necho v3-atomic\n", Encoding.UTF8.GetString(sftp.ReadStoredBytes("/home/ops/deploy.sh")));
    }

    private static async Task VerifySessionCleanupAsync(RemoteFileEditSyncService service, RemoteFileEditHandle handle)
    {
        string sessionDir = Path.GetDirectoryName(handle.LocalDirectory)!;
        await service.CleanupSessionAsync("ssh-ext-1");
        Assert.False(File.Exists(handle.LocalPath));
        Assert.False(Directory.Exists(sessionDir));
        Assert.Equal(0, service.ActiveEditCount);
    }

    private static void AssertWindowsCurrentUserAcl(string directoryPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        DirectorySecurity security = new DirectoryInfo(directoryPath).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);

        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        SecurityIdentifier? currentSid = current.User;
        Assert.NotNull(currentSid);

        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        Assert.NotEmpty(rules);
        foreach (FileSystemAccessRule rule in rules.OfType<FileSystemAccessRule>())
        {
            Assert.Equal(currentSid, rule.IdentityReference);
        }
    }

    private static string CreateTempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ox-m304-unit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup in test teardown.
        }
    }

    private sealed class RecordingAclProtector : IUserOnlyPathAclProtector
    {
        public ConcurrentBag<string> ProtectedDirectories { get; } = [];
        public ConcurrentBag<string> ProtectedFiles { get; } = [];
        public void ProtectDirectory(string directoryPath) => ProtectedDirectories.Add(directoryPath);
        public void ProtectFile(string filePath) => ProtectedFiles.Add(filePath);
    }
}
