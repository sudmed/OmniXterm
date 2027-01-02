using System.Reflection;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Scp;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SftpAndScpSecurityTests
{
    [Theory]
    [InlineData(0x1A4u, false, false, "-rw-r--r--")]
    [InlineData(0x1EDu, true, false, "drwxr-xr-x")]
    [InlineData(0x1FFu, false, true, "lrwxrwxrwx")]
    [InlineData(0x9EDu, false, false, "-rwsr-xr-x")]
    [InlineData(0x9A4u, false, false, "-rwSr--r--")]
    [InlineData(0x5EDu, true, false, "drwxr-sr-x")]
    [InlineData(0x3FFu, true, false, "drwxrwxrwt")]
    [InlineData(0x3B6u, true, false, "drw-rw-rwT")]
    public void UnixPermissionsFormatter_FormatsAllModeBits(
        uint unixMode,
        bool isDirectory,
        bool isSymlink,
        string expected)
    {
        var entry = new RemoteFileEntry(
            Name: ".secret",
            FullPath: "/home/user/.secret",
            IsDirectory: isDirectory,
            IsSymlink: isSymlink,
            SymlinkTarget: isSymlink ? "/target" : null,
            SizeBytes: 128,
            LastModifiedUtc: DateTimeOffset.UtcNow,
            UnixPermissions: unixMode,
            Owner: "1000",
            Group: "1000");

        Assert.Equal(expected, entry.SymbolicPermissions);
        Assert.True(entry.IsHidden);
    }

    [Theory]
    [InlineData("/home//user/./docs/../notes.txt", "/home/user/notes.txt")]
    [InlineData("/../../etc/passwd", "/etc/passwd")]
    [InlineData("/", "/")]
    [InlineData("a/b/../c/", "a/c")]
    [InlineData(".", ".")]
    public void NormalizeRemotePath_ProducesCanonicalPosixPaths(string raw, string expected)
    {
        Assert.Equal(expected, RemotePathHelper.NormalizeRemotePath(raw));
    }

    [Theory]
    [InlineData("/tmp/bad\0path")]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeRemotePath_RejectsNullBytesAndEmptyPaths(string invalid)
    {
        Assert.ThrowsAny<ArgumentException>(() => RemotePathHelper.NormalizeRemotePath(invalid));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("sub/../../escape.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("\\windows\\system32\\cmd.exe")]
    [InlineData("C:\\evil.exe")]
    [InlineData("nested/file.txt:ads")]
    [InlineData("sub/\0bad.txt")]
    [InlineData("..")]
    [InlineData(".")]
    public void ResolveSafeLocalPath_BlocksPathTraversalPayloads(string maliciousRelativePath)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"oxt-traversal-{Guid.NewGuid():N}");
        Assert.Throws<UnauthorizedAccessException>(
            () => RemotePathHelper.ResolveSafeLocalPath(tempRoot, maliciousRelativePath));
    }

    [Fact]
    public async Task DownloadDirectoryAsync_BlocksMaliciousRemoteTraversalEntries()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"oxt-sftp-guard-{Guid.NewGuid():N}");
        string targetDir = Path.Combine(tempRoot, "safe-target");
        Directory.CreateDirectory(targetDir);

        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedDirectory("/remote");
            sftp.SeedRawEntry(
                "/remote",
                new RemoteFileEntry(
                    Name: "../pwned.txt",
                    FullPath: "/remote/../pwned.txt",
                    IsDirectory: false,
                    IsSymlink: false,
                    SymlinkTarget: null,
                    SizeBytes: 10,
                    LastModifiedUtc: DateTimeOffset.UtcNow,
                    UnixPermissions: 0x1A4,
                    Owner: "0",
                    Group: "0"));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => sftp.DownloadDirectoryAsync("/remote", targetDir));

            Assert.False(File.Exists(Path.Combine(tempRoot, "pwned.txt")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task UploadAndDownloadDirectoryAsync_CopiesNestedTreeSafely()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"oxt-sftp-tree-{Guid.NewGuid():N}");
        string srcLocal = Path.Combine(tempRoot, "src");
        string dstLocal = Path.Combine(tempRoot, "dst");
        Directory.CreateDirectory(Path.Combine(srcLocal, "nested"));
        await File.WriteAllTextAsync(Path.Combine(srcLocal, "root.txt"), "hello-root");
        await File.WriteAllTextAsync(Path.Combine(srcLocal, "nested", "leaf.txt"), "hello-leaf");

        try
        {
            var sftp = new InMemorySftpTestDouble();
            await sftp.UploadDirectoryAsync(srcLocal, "/remote/backup");

            Assert.True(sftp.ContainsPath("/remote/backup/root.txt"));
            Assert.True(sftp.ContainsPath("/remote/backup/nested/leaf.txt"));

            await sftp.DownloadDirectoryAsync("/remote/backup", dstLocal);

            Assert.Equal("hello-root", await File.ReadAllTextAsync(Path.Combine(dstLocal, "root.txt")));
            Assert.Equal("hello-leaf", await File.ReadAllTextAsync(Path.Combine(dstLocal, "nested", "leaf.txt")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SearchAsync_SupportsGlobSubstringDepthCapsAndCycleProtection()
    {
        var sftp = new InMemorySftpTestDouble();
        sftp.SeedFile("/var/log/app.log", "a"u8.ToArray());
        sftp.SeedFile("/var/log/sub/error.log", "b"u8.ToArray());
        sftp.SeedFile("/var/log/sub/deep/trace.log", "c"u8.ToArray());
        sftp.SeedFile("/var/log/sub/readme.md", "d"u8.ToArray());
        // Symlink cycle back to /var/log
        sftp.SeedRawEntry(
            "/var/log/sub",
            new RemoteFileEntry(
                Name: "loop",
                FullPath: "/var/log/sub/loop",
                IsDirectory: true,
                IsSymlink: true,
                SymlinkTarget: "/var/log",
                SizeBytes: 0,
                LastModifiedUtc: DateTimeOffset.UtcNow,
                UnixPermissions: 0x1FF,
                Owner: "0",
                Group: "0"));

        IReadOnlyList<RemoteFileEntry> globMatches = await sftp.SearchAsync(
            "/var/log",
            new RemoteFileSearchOptions("*.log", UseGlob: true, MaxDepth: 1, FollowSymlinks: true));

        Assert.Equal(2, globMatches.Count);
        Assert.Contains(globMatches, e => e.Name == "app.log");
        Assert.Contains(globMatches, e => e.Name == "error.log");
        Assert.DoesNotContain(globMatches, e => e.Name == "trace.log");

        IReadOnlyList<RemoteFileEntry> capped = await sftp.SearchAsync(
            "/var/log",
            new RemoteFileSearchOptions("log", UseGlob: false, MaxDepth: 5, MaxResults: 1));
        Assert.Single(capped);
    }

    [Theory]
    [InlineData("/tmp/a;rm -rf /")]
    [InlineData("/tmp/$(whoami).txt")]
    [InlineData("/tmp/`id`.txt")]
    [InlineData("/tmp/it's a file.txt")]
    [InlineData("/tmp/a|b&c>d<e$HOME.txt")]
    public void ScpPathSanitizer_QuotesEveryShellMetacharacterWithShellQuote(string dangerousPath)
    {
        string quoted = ScpPathSanitizer.QuoteRemotePath(dangerousPath);

        Assert.Equal(RemotePathTransformation.ShellQuote.Transform(dangerousPath), quoted);
        Assert.StartsWith("'", quoted, StringComparison.Ordinal);
        Assert.EndsWith("'", quoted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/tmp/line1\nline2.txt")]
    [InlineData("/tmp/line1\rline2.txt")]
    [InlineData("/tmp/null\0byte.txt")]
    public void ScpPathSanitizer_RejectsNewlinesAndNullBytesInScpPaths(string injectedPath)
    {
        Assert.Throws<ArgumentException>(() => ScpPathSanitizer.ValidateRawRemotePath(injectedPath));
        var endpoint = new RemoteHostEndpoint("10.0.0.5", 22, "deploy");
        Assert.Throws<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand(injectedPath, endpoint, "/tmp/out"));
        Assert.Throws<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand("/tmp/in", endpoint, injectedPath));
    }

    [Fact]
    public void ScpPathSanitizer_NeutralizesLeadingDashAndRelativeHostColonVectors()
    {
        Assert.Equal("./-oProxyCommand=calc", ScpPathSanitizer.ValidateRawRemotePath("-oProxyCommand=calc"));
        Assert.Equal("./evilhost:secret.bin", ScpPathSanitizer.SanitizeDirectScpSourcePath("evilhost:secret.bin"));
        Assert.Equal("/abs:ok/file.bin", ScpPathSanitizer.SanitizeDirectScpSourcePath("/abs:ok/file.bin"));

        var endpoint = new RemoteHostEndpoint("10.0.0.5", 22, "deploy");
        string cmd1 = ScpPathSanitizer.BuildDirectHostToHostScpCommand("-oProxyCommand=id", endpoint, "/tmp/out");
        string cmd2 = ScpPathSanitizer.BuildDirectHostToHostScpCommand("evil:file.bin", endpoint, "/tmp/out");

        Assert.Contains(" -- './-oProxyCommand=id' ", cmd1, StringComparison.Ordinal);
        Assert.Contains(" -- './evil:file.bin' ", cmd2, StringComparison.Ordinal);
    }

    [Fact]
    public void ScpPathSanitizer_DirectCommand_UsesOptionTerminatorAndRejectsInjectedHostOrUser()
    {
        var endpoint = new RemoteHostEndpoint("10.0.0.5", 2222, "deploy");
        string command = ScpPathSanitizer.BuildDirectHostToHostScpCommand(
            "/tmp/$(id);evil.bin",
            endpoint,
            "/var/tmp/it's target.bin");

        Assert.StartsWith("scp -o BatchMode=yes -P 2222 -- ", command, StringComparison.Ordinal);
        Assert.Contains("'/tmp/$(id);evil.bin'", command, StringComparison.Ordinal);
        Assert.Contains("'deploy@10.0.0.5:/var/tmp/it'\"'\"'s target.bin'", command, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand(
            "/tmp/a",
            new RemoteHostEndpoint("evil;whoami", 22, "deploy"),
            "/tmp/b"));

        Assert.Throws<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand(
            "/tmp/a",
            new RemoteHostEndpoint("-oProxyCommand=calc", 22, "deploy"),
            "/tmp/b"));

        Assert.Throws<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand(
            "/tmp/a",
            new RemoteHostEndpoint("10.0.0.5", 22, "user$(id)"),
            "/tmp/b"));
    }

    [Fact]
    public void MultiplexedScpClient_AlwaysEnforcesShellQuoteAndSharesNonOwningSession()
    {
        var connInfo = new ConnectionInfo("127.0.0.1", 22, "user", new PasswordAuthenticationMethod("user", "pw"));
        Type sessionInterface = typeof(SshClient).Assembly.GetType("Renci.SshNet.ISession")!;

        // Create an unowned Session instance without connecting over TCP to verify interop bridge wiring.
        object factory = Activator.CreateInstance(
            typeof(SshClient).Assembly.GetType("Renci.SshNet.ServiceFactory")!,
            nonPublic: true)!;
        object socketFactory = Activator.CreateInstance(
            typeof(SshClient).Assembly.GetType("Renci.SshNet.Connection.SocketFactory")!,
            nonPublic: true)!;
        ConstructorInfo sessionCtor = typeof(Session).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [
                typeof(ConnectionInfo),
                typeof(SshClient).Assembly.GetType("Renci.SshNet.IServiceFactory")!,
                typeof(SshClient).Assembly.GetType("Renci.SshNet.Connection.ISocketFactory")!,
            ],
            modifiers: null)!;

        var rawSession = (Session)sessionCtor.Invoke([connInfo, factory, socketFactory]);
        try
        {
            using ScpClient multiplexedScp = SshNetInteropBridge.CreateMultiplexedScpClient(connInfo, rawSession);
            Assert.Same(RemotePathTransformation.ShellQuote, multiplexedScp.RemotePathTransformation);

            // Verify NonOwningSessionDispatchProxy treats ConnectAsync/Disconnect/Dispose as no-ops
            // so opening SFTP/SCP over an active session NEVER opens a second TCP socket or kills the shared session.
            MethodInfo createProxy = typeof(SshNetInteropBridge).GetMethod(
                "CreateNonOwningSessionProxy",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            object proxy = createProxy.Invoke(null, [rawSession])!;

            MethodInfo connectAsync = sessionInterface.GetMethod("ConnectAsync", [typeof(CancellationToken)])!;
            Task connectTask = (Task)connectAsync.Invoke(proxy, [CancellationToken.None])!;
            Assert.True(connectTask.IsCompletedSuccessfully);

            MethodInfo disconnect = sessionInterface.GetMethod("Disconnect", Type.EmptyTypes)!;
            disconnect.Invoke(proxy, null);

            ((IDisposable)proxy).Dispose();
            Assert.False(rawSession.IsConnected);
        }
        finally
        {
            rawSession.Dispose();
        }
    }
}
