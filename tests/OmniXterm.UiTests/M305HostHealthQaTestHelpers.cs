using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Views;

namespace OmniXterm.UiTests;

internal static class M305HostHealthQaTestHelpers
{
    public const string SampleTick1 = """
        ---OXH:UNAME---
        Linux 6.6.15-amd64
        ---OXH:HOSTNAME---
        edge-node-01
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
        SwapFree:        1572864 kB
        ---OXH:LOAD---
        0.40 0.30 0.20 1/140 500
        ---OXH:UPTIME---
        172800.00 340000.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
          eth0:  100000 100 0 0 0 0 0 0 50000 50 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/sda1 104857600 41943040 62914560 40% /
        ---OXH:END---
        """;

    public const string SampleTick2 = """
        ---OXH:UNAME---
        Linux 6.6.15-amd64
        ---OXH:HOSTNAME---
        edge-node-01
        ---OXH:OS---
        PRETTY_NAME="Debian GNU/Linux 12 (bookworm)"
        ---OXH:STAT---
        cpu  1600 0 700 8700 0 0 0 0
        cpu0 800 0 350 4350 0 0 0 0
        cpu1 800 0 350 4350 0 0 0 0
        ---OXH:MEM---
        MemTotal:        8388608 kB
        MemAvailable:    5242880 kB
        SwapTotal:       2097152 kB
        SwapFree:        1572864 kB
        ---OXH:LOAD---
        0.85 0.55 0.35 2/145 555
        ---OXH:UPTIME---
        172802.00 340004.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
          eth0:  300000 200 0 0 0 0 0 0 150000 100 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/sda1 104857600 41943040 62914560 40% /
        ---OXH:END---
        """;

    public static AppCompositionRoot CreateRoot(ISshTransportFactory sshFactory, out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"ox-m305-qa-{Guid.NewGuid():N}");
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
            HostHealthPollInterval = TimeSpan.FromSeconds(2),
            VaultArgon2MemoryKiB = 8192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });
    }

    public static async Task<QaHealthTransport> ConnectSshAsync(
        MainWindow window,
        QaHealthTransportFactory factory,
        string name,
        string hostIp,
        IReadOnlyList<string> tags,
        IReadOnlyDictionary<string, string>? protocolOptions = null)
    {
        var session = new SessionDefinition(
            Id: $"qa-{Guid.NewGuid():N}"[..10],
            FolderId: null,
            Name: name,
            Protocol: ProtocolType.Ssh,
            Host: hostIp,
            Port: 22,
            ProtocolOptions: protocolOptions);

        var effective = new EffectiveSession(
            Id: session.Id, Name: name, Protocol: ProtocolType.Ssh, Host: hostIp, Port: 22,
            Username: "ops", CredentialRef: null, Proxy: null,
            ThemeName: EffectiveSession.DefaultThemeName, FontFamily: EffectiveSession.DefaultFontFamily,
            FontSize: EffectiveSession.DefaultFontSize, SftpAutoOpen: false, X11Forwarding: false,
            KeepAliveSeconds: 30, Tags: tags, EnvironmentVariables: new Dictionary<string, string>(),
            ProtocolOptions: protocolOptions ?? new Dictionary<string, string>());

        int idx = factory.CreatedCount;
        Task launch = window.LaunchSshSessionAsync(session, effective);
        QaHealthTransport transport = await factory.WaitForStartedAsync(idx, TimeSpan.FromSeconds(3));
        await launch;
        return transport;
    }

    internal sealed class QaHealthTransportFactory(Func<int, int, string> outputProvider) : ISshTransportFactory
    {
        private readonly Lock _gate = new();
        private readonly List<QaHealthTransport> _created = [];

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
                var t = new QaHealthTransport(call => outputProvider(idx, call));
                _created.Add(t);
                return t;
            }
        }

        public async Task<QaHealthTransport> WaitForStartedAsync(int index, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                QaHealthTransport? candidate = null;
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

            throw new TimeoutException($"Timed out waiting for QA SSH transport[{index}].");
        }
    }

    internal sealed class QaHealthTransport(Func<int, string> outputProvider) : ISshTransport
    {
        private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _execCount;
        private int _ptyWriteCount;

        public string SessionId { get; } = $"qa-ui-ssh-{Guid.NewGuid():N}";
        public bool IsConnected { get; private set; }
        public bool IsRunning { get; private set; }
        public int? ProcessId => null;
        public int? ExitCode => null;
        public int ExecCount => Volatile.Read(ref _execCount);
        public int PtyWriteCount => Volatile.Read(ref _ptyWriteCount);
        public Task StartedTask => _started.Task;

        public event Action<ReadOnlyMemory<byte>>? DataReceived { add { } remove { } }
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
            _started.TrySetResult(true);
            return Task.CompletedTask;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ptyWriteCount);
            return ValueTask.CompletedTask;
        }

        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<SshExecResult> ExecuteCommandAsync(
            string command,
            TimeSpan timeout,
            int maxOutputBytes = 65_536,
            CancellationToken ct = default)
        {
            int call = Interlocked.Increment(ref _execCount);
            return Task.FromResult(new SshExecResult(0, outputProvider(call), string.Empty));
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
}
