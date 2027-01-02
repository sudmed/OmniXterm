using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Scp;
using OmniXterm.Protocols.Ssh.Transfers;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M303ScpAndRemoteRelayQaTests
{
    [Theory]
    [InlineData("/tmp/space 'quote' \"double\" $(touch /tmp/pwned).txt")]
    [InlineData("/tmp/semi;id&echo|cat`uname`.bin")]
    [InlineData("/tmp/$HOME/${USER}/file*.txt")]
    [InlineData("/tmp/back\\slash?and[glob].log")]
    public void ScpPathSanitizer_MatchesShellQuoteForAllDangerousMetacharacters(string rawPath)
    {
        string quoted = ScpPathSanitizer.QuoteRemotePath(rawPath);

        Assert.Equal(Renci.SshNet.RemotePathTransformation.ShellQuote.Transform(rawPath), quoted);
        Assert.StartsWith("'", quoted, StringComparison.Ordinal);
        Assert.EndsWith("'", quoted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/tmp/null\0byte.txt")]
    [InlineData("/tmp/line1\n$(id)")]
    [InlineData("/tmp/line1\r\nline2.txt")]
    public void ScpPathSanitizer_RejectsEmptyControlAndNullBytePaths(string invalidPath)
    {
        var endpoint = new RemoteHostEndpoint("192.0.2.42", 22, "deploy");
        Assert.ThrowsAny<ArgumentException>(() => ScpPathSanitizer.ValidateRawRemotePath(invalidPath));
        Assert.ThrowsAny<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand(invalidPath, endpoint, "/tmp/dst.bin"));
        Assert.ThrowsAny<ArgumentException>(() => ScpPathSanitizer.BuildDirectHostToHostScpCommand("/tmp/src.bin", endpoint, invalidPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/tmp/null\0byte.txt")]
    public void ScpPathSanitizer_QuoteRemotePath_RejectsEmptyAndNullBytePaths(string invalidPath)
    {
        Assert.ThrowsAny<ArgumentException>(() => ScpPathSanitizer.QuoteRemotePath(invalidPath));
    }

    [Fact]
    public void ScpPathSanitizer_NeutralizesLeadingDashAndRelativeColonVectors()
    {
        var endpoint = new RemoteHostEndpoint("192.0.2.42", 22, "deploy");
        Assert.Equal("./-oProxyCommand=id", ScpPathSanitizer.ValidateRawRemotePath("-oProxyCommand=id"));
        Assert.Equal("./192.0.2.99:loot.bin", ScpPathSanitizer.SanitizeDirectScpSourcePath("192.0.2.99:loot.bin"));

        string dashCmd = ScpPathSanitizer.BuildDirectHostToHostScpCommand("-rf", endpoint, "/tmp/dst.bin");
        string colonCmd = ScpPathSanitizer.BuildDirectHostToHostScpCommand("192.0.2.99:loot.bin", endpoint, "/tmp/dst.bin");

        Assert.Contains(" -- './-rf' ", dashCmd, StringComparison.Ordinal);
        Assert.Contains(" -- './192.0.2.99:loot.bin' ", colonCmd, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("192.0.2.10", 0, "ops")]
    [InlineData("192.0.2.10", 70000, "ops")]
    [InlineData("-oProxyCommand=id", 22, "ops")]
    [InlineData("192.0.2.10;id", 22, "ops")]
    [InlineData("192.0.2.10", 22, "-baduser")]
    [InlineData("192.0.2.10", 22, "ops$(id)")]
    [InlineData("192.0.2.10", 22, "ops'quote")]
    public void ScpPathSanitizer_DirectCommand_RejectsInvalidEndpointArguments(
        string host,
        int port,
        string username)
    {
        var endpoint = new RemoteHostEndpoint(host, port, username);

        Assert.ThrowsAny<ArgumentException>(() =>
            ScpPathSanitizer.BuildDirectHostToHostScpCommand("/tmp/src.bin", endpoint, "/tmp/dst.bin"));
    }

    [Fact]
    public void ScpPathSanitizer_DirectCommand_QuotesSourceAndDestinationWithSyntheticRfc5737Host()
    {
        var endpoint = new RemoteHostEndpoint("192.0.2.42", 2222, "deploy");
        string command = ScpPathSanitizer.BuildDirectHostToHostScpCommand(
            "/tmp/space 'a' $(touch /tmp/pwned).txt",
            endpoint,
            "/var/tmp/dst;id`uname`.txt");

        Assert.StartsWith("scp -o BatchMode=yes -P 2222 -- ", command, StringComparison.Ordinal);
        Assert.Contains("'/tmp/space '\"'\"'a'\"'\"' $(touch /tmp/pwned).txt'", command, StringComparison.Ordinal);
        Assert.Contains("'deploy@192.0.2.42:/var/tmp/dst;id`uname`.txt'", command, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClientRelay_ReportsMonotonicProgressSupportsCancellationAndUsesZeroLocalTempFiles()
    {
        byte[] payload = RandomNumberGenerator.GetBytes(512 * 1024 + 4093);
        byte[] expectedHash = SHA256.HashData(payload);

        var hostA = new InMemorySftpTestDouble();
        var hostB = new InMemorySftpTestDouble();
        hostA.SeedFile("/src/stream.bin", payload);

        HashSet<string> tempBefore = Directory.EnumerateFiles(Path.GetTempPath())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var reported = new List<long>();
        var progress = new SyncProgress(v =>
        {
            lock (reported)
            {
                reported.Add(v);
            }
        });

        var service = new RemoteToRemoteTransferService(chunkBytes: 32 * 1024, pipelineDepth: 4);
        await service.RelayFileAsync(hostA, "/src/stream.bin", hostB, "/dst/stream.bin", 0, progress);

        Assert.Equal(expectedHash, SHA256.HashData(hostB.ReadStoredBytes("/dst/stream.bin")));
        Assert.NotEmpty(reported);
        Assert.Equal(payload.Length, reported[^1]);
        for (int i = 1; i < reported.Count; i++)
        {
            Assert.True(reported[i] >= reported[i - 1]);
        }

        HashSet<string> tempAfter = Directory.EnumerateFiles(Path.GetTempPath())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Empty(tempAfter.Except(tempBefore, StringComparer.OrdinalIgnoreCase));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RelayFileAsync(hostA, "/src/stream.bin", hostB, "/dst/canceled.bin", 0, null, cts.Token));
    }

    [Fact]
    public async Task DirectHostToHost_ThrowsOnNonZeroScpExitCodeEvenWhenConfirmed()
    {
        var transport = new StubExecTransport(new SshExecResult(1, string.Empty, "Permission denied (publickey)"));
        var service = new RemoteToRemoteTransferService();
        var dest = new RemoteHostEndpoint("192.0.2.55", 22, "deploy");

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(() => service.DirectTransferAsync(
            transport,
            "192.0.2.10",
            "/tmp/src.bin",
            dest,
            "/tmp/dst.bin",
            _ => Task.FromResult(true)));

        Assert.Single(transport.ExecutedCommands);
        Assert.Contains("Permission denied", ex.Message, StringComparison.Ordinal);
    }

    private sealed class SyncProgress(Action<long> onReport) : IProgress<long>
    {
        public void Report(long value) => onReport(value);
    }

    private sealed class StubExecTransport(SshExecResult result) : ISshTransport
    {
        public List<string> ExecutedCommands { get; } = [];
        public string SessionId => "qa-stub-ssh";
        public bool IsConnected => true;
        public bool IsRunning => true;
        public int? ProcessId => null;
        public int? ExitCode => null;

        public event Action<ReadOnlyMemory<byte>>? DataReceived { add { } remove { } }
        public event Action<int>? Exited { add { } remove { } }
        public event Action<bool, string?>? ConnectionStateChanged { add { } remove { } }

        public Task ConnectAsync(
            SshConnectionOptions options,
            Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
            Func<string, string, bool, Task<string?>> interactivePrompt,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) =>
            Task.FromResult<ISftpClient>(new InMemorySftpTestDouble());

        public Task<SshExecResult> ExecuteCommandAsync(
            string command,
            TimeSpan timeout,
            int maxOutputBytes = 65_536,
            CancellationToken ct = default)
        {
            ExecutedCommands.Add(command);
            return Task.FromResult(result);
        }

        public Task StartAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;
        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public Task TerminateAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
