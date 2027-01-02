using System.Diagnostics;
using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Core.Config;
using OmniXterm.Core.Import;
using OmniXterm.Core.Logging;
using OmniXterm.Core.Security;
using OmniXterm.Core.Sessions;
using OmniXterm.Core.Sessions.OpenSsh;
using OmniXterm.Protocols.Local.Agent;
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Protocols.Local.Shells;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Health;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.Protocols.Ssh.Transfers;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Health;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.ViewModels.Security;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.ViewModels.Sftp;
using OmniXterm.UI.Views;

namespace OmniXterm.UI.Composition;

public sealed partial class AppCompositionRoot : IDisposable, IAsyncDisposable
{
    private const string QuickUnlockFileName = "vault.quickunlock.bin";

    private readonly bool _ownsSystemLockMonitor;
    private readonly YamlSessionRepository _yamlSessionRepository;
    private readonly LocalTrustProxyCommandStore _localTrustStore;
    private readonly Lazy<ISshKeyService> _sshKeyService;
    private readonly Lazy<BuiltInVaultSshAgent> _builtInVaultSshAgent;
    private readonly Lazy<CompositeSshAgent> _sshAgentBridge;
    private readonly Lazy<TransferSessionRegistry> _transferSessionRegistry;
    private readonly Lazy<IRemoteToRemoteTransferService> _remoteToRemoteTransferService;
    private readonly Lazy<TransferQueue> _transferQueue;
    private readonly Lazy<RemoteFileEditSyncService> _remoteFileEditSyncService;
    private readonly Lazy<IHostHealthMonitorFactory> _hostHealthMonitorFactory;
    private readonly Lazy<HostHealthFleetRegistry> _hostHealthFleetRegistry;
    private readonly Lazy<SshConnectionPool> _sshConnectionPool;
    private readonly Lazy<ISshTransportFactory> _sshTransportFactory;
    private Func<DirectTransferSecurityWarning, Task<bool>>? _directTransferConfirmer;
    private readonly CancellationTokenSource _rootCts = new();
    private int _disposed;
    private int _openSshStarted;

    public AppCompositionRoot(AppCompositionOptions? options = null)
    {
        Options = options ?? new AppCompositionOptions();
        PathResolver = CreatePathResolver(Options);
        Paths = PathResolver.Resolve();
        ScrollbackDirectory = Path.Combine(Paths.TempDirectory, "scrollback");
        TempEditDirectory = Path.Combine(Paths.TempDirectory, "temp-edit");
        Directory.CreateDirectory(Paths.ConfigDirectory);

        AclProtector = Options.AclProtector ?? (OperatingSystem.IsWindows() ? new WindowsUserOnlyAclProtector() : null);
        if (Options.InitializeScrollbackSecurity)
        {
            ConfigureScrollbackSecurity();
        }

        InheritanceResolver = new SessionInheritanceResolver();
        SearchService = new SessionSearchService();
        _yamlSessionRepository = new YamlSessionRepository(PathResolver, InheritanceResolver, SearchService);
        SessionRepository = _yamlSessionRepository;

        DataProtector = Options.DataProtector ?? new WindowsDataProtector();
        PlatformUnlockProvider = Options.PlatformUnlockProvider ?? new WindowsHelloUnlockProvider();
        SystemLockMonitor = CreateSystemLockMonitor(Options, out _ownsSystemLockMonitor);
        VaultService = CreateVaultService(Options);

        (WindowsCredentialProvider, CliHookProvider, KeePassProvider, SecretRedactor, SecretResolver, PolicyService, SessionLoggerFactory) =
            CreateSecurityAndLoggingServices();
        (_localTrustStore, SessionImportService, OpenSshConfigParser, OpenSshConfigWatcher) =
            CreateSessionImportAndOpenSshServices();
        ProxyCommandTrustStore = _localTrustStore;

        LocalShellDetector = Options.ShellDetector ?? new WindowsLocalShellDetector();
        PtySessionFactory = Options.PtySessionFactory ?? new ConPtySessionFactory();
        ExternalEditorLauncher = Options.ExternalEditorLauncher ?? new ProcessExternalEditorLauncher(TempEditDirectory);
        _directTransferConfirmer = Options.DirectTransferConfirmer;
        (_sshKeyService, _builtInVaultSshAgent, _sshAgentBridge, _transferSessionRegistry, _remoteToRemoteTransferService, _transferQueue, _remoteFileEditSyncService) =
            CreateLazySshAndTransferServices();
        (_hostHealthMonitorFactory, _hostHealthFleetRegistry) = CreateLazyHostHealthServices();
        _sshConnectionPool = new Lazy<SshConnectionPool>(() => new SshConnectionPool(ProxyCommandTrustStore, sshAgentProvider: () => SshAgent));
        _sshTransportFactory = new Lazy<ISshTransportFactory>(() => Options.SshTransportFactory ?? new SshNetTransportFactory(_sshConnectionPool.Value));
        WindowCoordinator = Options.WindowCoordinator ?? new WorkspaceWindowCoordinator(CreateTornOffWindow);
    }

    public AppCompositionOptions Options { get; }

    public IAppDataPathResolver PathResolver { get; }

    public AppDataPaths Paths { get; }

    public bool IsPortableMode => Paths.IsPortable;

    public string ScrollbackDirectory { get; }

    public string TempEditDirectory { get; }

    public IExternalEditorLauncher ExternalEditorLauncher { get; }

    public RemoteFileEditSyncService RemoteFileEditSyncService => _remoteFileEditSyncService.Value;

    public IUserOnlyPathAclProtector? AclProtector { get; }

    public ISessionInheritanceResolver InheritanceResolver { get; }

    public ISessionSearchService SearchService { get; }

    public ISessionRepository SessionRepository { get; }

    public IDataProtector DataProtector { get; }

    public IPlatformUnlockProvider PlatformUnlockProvider { get; }

    public ISystemLockMonitor? SystemLockMonitor { get; }

    public IVaultService VaultService { get; }

    public ISecretProvider WindowsCredentialProvider { get; }

    public IKeePassSecretProvider? KeePassProvider { get; }

    public ISecretProvider CliHookProvider { get; }

    public ISecretRedactor SecretRedactor { get; }

    public ISecretResolver SecretResolver { get; }

    public IPolicyService PolicyService { get; }

    public ISessionLoggerFactory SessionLoggerFactory { get; }

    public IProxyCommandTrustStore ProxyCommandTrustStore { get; }

    public ISessionImportService SessionImportService { get; }

    public IOpenSshConfigParser OpenSshConfigParser { get; }

    public IOpenSshConfigWatcher OpenSshConfigWatcher { get; }

    public ILocalShellDetector LocalShellDetector { get; }

    public IPtySessionFactory PtySessionFactory { get; }

    public SshConnectionPool SshConnectionPool => _sshConnectionPool.Value;

    public ISshTransportFactory SshTransportFactory => _sshTransportFactory.Value;

    public TransferSessionRegistry TransferSessionRegistry => _transferSessionRegistry.Value;

    public IRemoteToRemoteTransferService RemoteToRemoteTransferService => _remoteToRemoteTransferService.Value;

    public ITransferQueue TransferQueue => Options.TransferQueue ?? _transferQueue.Value;

    public ISshKeyService SshKeyService => _sshKeyService.Value;

    public BuiltInVaultSshAgent BuiltInVaultSshAgent => _builtInVaultSshAgent.Value;

    public CompositeSshAgent SshAgentBridge => _sshAgentBridge.Value;

    public ISshAgent SshAgent => Options.SshAgent ?? _sshAgentBridge.Value;

    public IHostHealthMonitorFactory HostHealthMonitorFactory => _hostHealthMonitorFactory.Value;

    public HostHealthFleetRegistry HostHealthFleetRegistry => _hostHealthFleetRegistry.Value;

    internal bool HasHostHealthFleetRegistry => _hostHealthFleetRegistry.IsValueCreated;

    public WorkspaceWindowCoordinator WindowCoordinator { get; }

    public void SetDirectTransferConfirmer(Func<DirectTransferSecurityWarning, Task<bool>>? confirmer) =>
        Volatile.Write(ref _directTransferConfirmer, confirmer);

    public MainWindowViewModel CreateMainWindowViewModel()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var sessionTree = new SessionTreeViewModel(
            SessionRepository,
            InheritanceResolver,
            SearchService,
            OpenSshConfigWatcher,
            VaultService);
        var sftpBrowser = new SftpBrowserViewModel(TransferQueue);
        var hostHealthBar = new HostHealthBarViewModel(PolicyService.Current.DisableHostHealthProbes);
        return new MainWindowViewModel(sessionTree, sftpBrowser, hostHealthBar)
        {
            AutoOpenSftpOnSshConnect = Options.AutoOpenSftpOnSshConnect,
        };
    }

    public FleetSummaryViewModel CreateFleetSummaryViewModel()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new FleetSummaryViewModel(HostHealthFleetRegistry, PolicyService);
    }

    public VaultModalViewModel CreateVaultModalViewModel()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new VaultModalViewModel(VaultService, DataProtector);
    }

    public ImportSessionsViewModel CreateImportSessionsViewModel()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new ImportSessionsViewModel(SessionImportService, OpenSshConfigParser);
    }

    public SshKeyManagerViewModel CreateSshKeyManagerViewModel()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new SshKeyManagerViewModel(
            SshKeyService, VaultService, SshAgentBridge, BuiltInVaultSshAgent, AclProtector);
    }

    public MainWindow CreateMainWindow(WorkspaceTab? initialTab = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        MainWindowViewModel viewModel = CreateMainWindowViewModel();
        var window = new MainWindow(
            compositionRoot: this,
            viewModel: viewModel,
            coordinator: WindowCoordinator,
            initialTab: initialTab,
            terminalHostFactory: Options.TerminalHostFactory,
            shellDetector: LocalShellDetector,
            ptySessionFactory: PtySessionFactory,
            hasShellDetectorOverride: Options.ShellDetector is not null,
            hasPtyFactoryOverride: Options.PtySessionFactory is not null)
        {
            AutoStartLocalShell = initialTab is null && Options.AutoStartLocalShell,
        };

        return window;
    }

    public async Task StartBackgroundServicesAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || !Options.EnableOpenSshWatcher)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _openSshStarted, 1, 0) != 0)
        {
            return;
        }

        using CancellationTokenSource? linked = ct.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_rootCts.Token, ct)
            : null;
        CancellationToken effectiveToken = linked?.Token ?? _rootCts.Token;

        try
        {
            await OpenSshConfigWatcher.StartAsync(effectiveToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("OpenSSH config watcher startup cancelled.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OpenSSH config watcher failed to start: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _rootCts.Cancel();
        if (_sshConnectionPool.IsValueCreated)
        {
            await _sshConnectionPool.Value.DisposeAsync().ConfigureAwait(false);
        }

        await DisposeLazySshAgentsAsync().ConfigureAwait(false);
        DisposeSyncMembers();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _rootCts.Cancel();
        try
        {
            _ = Task.Run(async () =>
            {
                if (_sshConnectionPool.IsValueCreated)
                {
                    await _sshConnectionPool.Value.DisposeAsync().ConfigureAwait(false);
                }

                await DisposeLazySshAgentsAsync().ConfigureAwait(false);
            }).Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring SSH pool sync disposal timeout/error: {ex.Message}");
        }

        DisposeSyncMembers();
    }

    private void DisposeSyncMembers()
    {
        OpenSshConfigWatcher.Dispose();
        VaultService.Dispose();
        KeePassProvider?.Dispose();
        if (_ownsSystemLockMonitor)
        {
            SystemLockMonitor?.Dispose();
        }

        _yamlSessionRepository.Dispose();
        _localTrustStore.Dispose();
        SecretRedactor.ClearRegisteredSecrets();
        _rootCts.Dispose();
    }
}
