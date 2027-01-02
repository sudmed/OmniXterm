using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Transfers;
using OmniXterm.UI.Composition;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class RemoteToRemoteTransferTests
{
    [Fact]
    public async Task ClientRelay_StreamsLargePayloadWithZeroDiskTempFilesAndSupportsResume()
    {
        byte[] payload = RandomNumberGenerator.GetBytes(1_048_576 + 13_377);
        byte[] expectedHash = SHA256.HashData(payload);

        var hostA = new InMemorySftpTestDouble();
        var hostB = new InMemorySftpTestDouble();
        hostA.SeedFile("/src/big.bin", payload);

        string tempDir = Path.GetTempPath();
        HashSet<string> before = Directory.EnumerateFiles(tempDir).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var service = new RemoteToRemoteTransferService(chunkBytes: 65_536, pipelineDepth: 4);
        long lastReported = 0;
        var progress = new SyncProgress(b => Volatile.Write(ref lastReported, b));

        await service.RelayFileAsync(hostA, "/src/big.bin", hostB, "/dst/big.bin", resumeOffset: 0, progress);

        Assert.Equal(payload.Length, Volatile.Read(ref lastReported));
        Assert.Equal(expectedHash, SHA256.HashData(hostB.ReadStoredBytes("/dst/big.bin")));

        HashSet<string> after = Directory.EnumerateFiles(tempDir).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Empty(after.Except(before, StringComparer.OrdinalIgnoreCase));

        int partialLength = 300_000;
        hostB.SeedFile("/dst/partial.bin", payload[..partialLength]);
        await service.RelayFileAsync(hostA, "/src/big.bin", hostB, "/dst/partial.bin", resumeOffset: partialLength);

        Assert.Equal(expectedHash, SHA256.HashData(hostB.ReadStoredBytes("/dst/partial.bin")));
        Assert.Contains(partialLength, hostA.ObservedOpenReadOffsets);
        Assert.Contains(partialLength, hostB.ObservedOpenWriteOffsets);
    }

    [Fact]
    public async Task ClientRelay_DestinationWriteError_SurfacesAsFailedWithOriginalException()
    {
        var hostA = new InMemorySftpTestDouble();
        var hostB = new InMemorySftpTestDouble
        {
            OnWriteChunkFault = (_, pos) => pos >= 65_536 ? new IOException("Remote disk quota exceeded.") : null,
        };
        hostA.SeedFile("/a/huge.bin", RandomNumberGenerator.GetBytes(512 * 1024));

        var service = new RemoteToRemoteTransferService(chunkBytes: 65_536, pipelineDepth: 2);
        IOException directEx = await Assert.ThrowsAsync<IOException>(
            () => service.RelayFileAsync(hostA, "/a/huge.bin", hostB, "/b/huge.bin"));
        Assert.Contains("quota exceeded", directEx.Message, StringComparison.OrdinalIgnoreCase);

        var registry = new TransferSessionRegistry();
        registry.Register("hostA", hostA);
        registry.Register("hostB", hostB);

        await using var queue = new TransferQueue(registry, service, maxConcurrentTransfers: 1);
        string id = queue.Enqueue(new TransferRequest(
            SourceSessionId: "hostA",
            Direction: TransferDirection.RemoteToRemote,
            SourcePath: "/a/huge.bin",
            DestinationPath: "/b/huge2.bin",
            ConflictPolicy: TransferConflictPolicy.Overwrite,
            DestinationSessionId: "hostB"));

        TransferProgress final = await queue.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Failed, final.State);
        Assert.Contains("quota exceeded", final.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DirectHostToHost_FailsClosedWithoutConfirmationAndRunsSanitizedScpWhenConfirmed()
    {
        var transport = new RecordingSshTransport();
        var service = new RemoteToRemoteTransferService();
        var destination = new RemoteHostEndpoint("10.10.20.30", 2222, "ops");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DirectTransferAsync(
            transport, "host-a", "/data/file.bin", destination, "/srv/file.bin", confirmDirectTransferAsync: null));
        Assert.Empty(transport.ExecutedCommands);

        DirectTransferSecurityWarning? capturedWarning = null;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DirectTransferAsync(
            transport, "host-a", "/data/file.bin", destination, "/srv/file.bin",
            warning => { capturedWarning = warning; return Task.FromResult(false); }));
        Assert.NotNull(capturedWarning);
        Assert.Equal("host-a", capturedWarning!.SourceHost);
        Assert.Empty(transport.ExecutedCommands);

        await service.DirectTransferAsync(
            transport, "host-a", "/data/a;b $(id).bin", destination, "/srv/target's.bin",
            _ => Task.FromResult(true));

        string cmd = Assert.Single(transport.ExecutedCommands);
        Assert.Contains("scp -o BatchMode=yes -P 2222 -- ", cmd, StringComparison.Ordinal);
        Assert.Contains("'/data/a;b $(id).bin'", cmd, StringComparison.Ordinal);
        Assert.Contains("'ops@10.10.20.30:/srv/target'\"'\"'s.bin'", cmd, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransferQueue_RemoteToRemote_DefaultsToClientRelayAndFailsClosedOnUnconfirmedDirect()
    {
        var hostA = new InMemorySftpTestDouble();
        var hostB = new InMemorySftpTestDouble();
        var transportA = new RecordingSshTransport();
        byte[] content = RandomNumberGenerator.GetBytes(128 * 1024);
        hostA.SeedFile("/a/data.bin", content);

        var registry = new TransferSessionRegistry();
        registry.Register("hostA", hostA, transportA, new RemoteHostEndpoint("10.0.0.1", 22, "alice"));
        registry.Register("hostB", hostB, null, new RemoteHostEndpoint("10.0.0.2", 22, "bob"));

        await using var queue = new TransferQueue(registry, maxConcurrentTransfers: 2);

        string relayId = queue.Enqueue(new TransferRequest(
            "hostA", TransferDirection.RemoteToRemote, "/a/data.bin", "/b/data.bin",
            TransferConflictPolicy.Overwrite, "hostB"));
        TransferProgress relayDone = await queue.WaitForCompletionAsync(relayId).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Completed, relayDone.State);
        Assert.Equal(content, hostB.ReadStoredBytes("/b/data.bin"));

        string directId = queue.Enqueue(new TransferRequest(
            "hostA", TransferDirection.RemoteToRemote, "/a/data.bin", "/b/direct.bin",
            TransferConflictPolicy.Overwrite, "hostB", RemoteTransferMode.DirectHostToHost));
        TransferProgress directDone = await queue.WaitForCompletionAsync(directId).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Failed, directDone.State);
        Assert.Empty(transportA.ExecutedCommands);
    }

    [Fact]
    public void TransferSpeedTracker_ComputesSmoothedRateAndEta()
    {
        var clock = new ManualTimeProvider();
        var tracker = new TransferSpeedTracker(clock);
        tracker.Reset(0);

        clock.Advance(TimeSpan.FromSeconds(1));
        (double bps1, TimeSpan? eta1) = tracker.Update(1_000_000, 5_000_000);
        Assert.InRange(bps1, 999_000, 1_001_000);
        Assert.InRange(eta1!.Value.TotalSeconds, 3.9, 4.1);

        clock.Advance(TimeSpan.FromSeconds(1));
        (double bps2, TimeSpan? eta2) = tracker.Update(3_000_000, 5_000_000);
        Assert.InRange(bps2, 1_290_000, 1_310_000);
        Assert.InRange(eta2!.Value.TotalSeconds, 1.4, 1.7);
    }

    [Fact]
    public async Task AppCompositionRoot_ExposesLazyTransferServicesAndDisposesCleanly()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), $"oxt-comp-xfer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempBase);
        try
        {
            await using var root = new AppCompositionRoot(new AppCompositionOptions
            {
                BaseDirectory = tempBase,
                EnableOpenSshWatcher = false,
                EnableSystemLockMonitor = false,
                InitializeScrollbackSecurity = false,
                AutoStartLocalShell = false,
            });

            Assert.NotNull(root.TransferSessionRegistry);
            Assert.NotNull(root.RemoteToRemoteTransferService);
            Assert.NotNull(root.TransferQueue);
        }
        finally
        {
            if (Directory.Exists(tempBase))
            {
                Directory.Delete(tempBase, recursive: true);
            }
        }
    }

    private sealed class SyncProgress(Action<long> onReport) : IProgress<long>
    {
        public void Report(long value) => onReport(value);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks = TimeSpan.FromSeconds(100).Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }

    private sealed class RecordingSshTransport : ISshTransport
    {
        public List<string> ExecutedCommands { get; } = [];
        public string SessionId => "rec-ssh";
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
            return Task.FromResult(new SshExecResult(0, string.Empty, string.Empty));
        }

        public Task StartAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;
        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public Task TerminateAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
