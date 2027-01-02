using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Views;

namespace OmniXterm.UiTests;

internal static class M305HostHealthUiTestHelpers
{
    public const string HealthyLinuxOutput = """
        ---OXH:UNAME---
        Linux 6.6.15-amd64
        ---OXH:HOSTNAME---
        prod-api-01
        ---OXH:OS---
        PRETTY_NAME="Debian GNU/Linux 12 (bookworm)"
        ---OXH:STAT---
        cpu  1000 0 500 8500 0 0 0 0
        cpu0 500 0 250 4250 0 0 0 0
        cpu1 500 0 250 4250 0 0 0 0
        ---OXH:MEM---
        MemTotal:        8388608 kB
        MemAvailable:    6291456 kB
        SwapTotal:       2097152 kB
        SwapFree:        2097152 kB
        ---OXH:LOAD---
        0.35 0.25 0.15 1/150 444
        ---OXH:UPTIME---
        172800.00 340000.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
          eth0:  102400 100 0 0 0 0 0 0 51200 50 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/sda1 104857600 41943040 62914560 40% /
        ---OXH:END---
        """;

    public const string WarningLinuxOutput = """
        ---OXH:UNAME---
        Linux 6.6.15-amd64
        ---OXH:HOSTNAME---
        stage-db-02
        ---OXH:OS---
        PRETTY_NAME="Ubuntu 24.04 LTS"
        ---OXH:STAT---
        cpu  9000 0 500 500 0 0 0 0
        cpu0 9000 0 500 500 0 0 0 0
        ---OXH:MEM---
        MemTotal:        8388608 kB
        MemAvailable:     838860 kB
        ---OXH:LOAD---
        3.40 2.90 2.10 4/210 777
        ---OXH:UPTIME---
        86400.00 120000.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
          eth0:  204800 200 0 0 0 0 0 0 102400 100 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/sda1 104857600 94371840 10485760 90% /
        ---OXH:END---
        """;

    public static AppCompositionRoot CreateHealthCompositionRoot(
        ISshTransportFactory sshFactory,
        out string tempDir,
        IPolicyService? policyService = null)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"ox-m305-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "portable.marker"), string.Empty);

        return new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            OpenSshConfigPath = Path.Combine(tempDir, "empty-ssh-config"),
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            AutoOpenSftpOnSshConnect = false,
            SshTransportFactory = sshFactory,
            PolicyService = policyService,
            HostHealthPollInterval = TimeSpan.FromSeconds(2),
            VaultArgon2MemoryKiB = 8192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });
    }

    public static async Task<HealthUiFakeSshTransport> ConnectSshAsync(
        MainWindow window,
        HealthUiFakeSshTransportFactory factory,
        string name,
        IReadOnlyList<string> tags,
        IReadOnlyDictionary<string, string>? protocolOptions = null)
    {
        var session = new SessionDefinition(
            Id: $"s-{Guid.NewGuid():N}"[..10],
            FolderId: null,
            Name: name,
            Protocol: ProtocolType.Ssh,
            Host: $"{name}.internal",
            Port: 22,
            ProtocolOptions: protocolOptions);

        var effective = new EffectiveSession(
            Id: session.Id,
            Name: name,
            Protocol: ProtocolType.Ssh,
            Host: session.Host,
            Port: 22,
            Username: "ops",
            CredentialRef: null,
            Proxy: null,
            ThemeName: EffectiveSession.DefaultThemeName,
            FontFamily: EffectiveSession.DefaultFontFamily,
            FontSize: EffectiveSession.DefaultFontSize,
            SftpAutoOpen: false,
            X11Forwarding: false,
            KeepAliveSeconds: 30,
            Tags: tags,
            EnvironmentVariables: new Dictionary<string, string>(),
            ProtocolOptions: protocolOptions ?? new Dictionary<string, string>());

        int nextIndex = factory.CreatedCount;
        Task launchTask = window.LaunchSshSessionAsync(session, effective);
        HealthUiFakeSshTransport transport = await factory.WaitForStartedAsync(nextIndex, TimeSpan.FromSeconds(3));
        await launchTask;
        return transport;
    }
}

internal sealed class HealthUiFakeSshTransportFactory(Func<int, string> outputProvider) : ISshTransportFactory
{
    private readonly Lock _gate = new();
    private readonly List<HealthUiFakeSshTransport> _created = [];

    public int CreatedCount
    {
        get
        {
            lock (_gate)
            {
                return _created.Count;
            }
        }
    }

    public ISshTransport Create(Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null)
    {
        lock (_gate)
        {
            int idx = _created.Count;
            var transport = new HealthUiFakeSshTransport(() => outputProvider(idx));
            _created.Add(transport);
            return transport;
        }
    }

    public async Task<HealthUiFakeSshTransport> WaitForStartedAsync(int index, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            HealthUiFakeSshTransport? candidate = null;
            lock (_gate)
            {
                if (index < _created.Count)
                {
                    candidate = _created[index];
                }
            }

            if (candidate is not null && candidate.StartedTask.IsCompleted)
            {
                return candidate;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for SSH transport[{index}].");
    }
}

internal sealed class HealthUiFakeSshTransport(Func<string> probeOutputProvider) : ISshTransport
{
    private readonly TaskCompletionSource<bool> _startedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _execCount;

    public string SessionId { get; } = $"ui-health-ssh-{Guid.NewGuid():N}";

    public bool IsConnected { get; private set; }

    public bool IsRunning { get; private set; }

    public int? ProcessId => null;

    public int? ExitCode => null;

    public int ExecCount => Volatile.Read(ref _execCount);

    public Task StartedTask => _startedTcs.Task;

    public event Action<ReadOnlyMemory<byte>>? DataReceived
    {
        add { }
        remove { }
    }

    public event Action<int>? Exited;

    public event Action<bool, string?>? ConnectionStateChanged;

    public Task ConnectAsync(
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        CancellationToken ct = default)
    {
        IsConnected = true;
        ConnectionStateChanged?.Invoke(true, null);
        return Task.CompletedTask;
    }

    public Task StartAsync(int columns, int rows, CancellationToken ct = default)
    {
        IsRunning = true;
        _startedTcs.TrySetResult(true);
        return Task.CompletedTask;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;

    public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

    public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) =>
        throw new NotSupportedException("SFTP not used in M3-05 health UI tests.");

    public Task<SshExecResult> ExecuteCommandAsync(
        string command,
        TimeSpan timeout,
        int maxOutputBytes = 65_536,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _execCount);
        return Task.FromResult(new SshExecResult(0, probeOutputProvider(), string.Empty));
    }

    public Task TerminateAsync(CancellationToken ct = default)
    {
        IsConnected = false;
        IsRunning = false;
        ConnectionStateChanged?.Invoke(false, "Closed");
        Exited?.Invoke(0);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        IsConnected = false;
        IsRunning = false;
        return ValueTask.CompletedTask;
    }
}
