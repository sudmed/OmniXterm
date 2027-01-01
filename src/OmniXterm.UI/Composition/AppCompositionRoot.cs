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
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Protocols.Local.Shells;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Security;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;

namespace OmniXterm.UI.Composition;

public sealed class AppCompositionRoot : IDisposable, IAsyncDisposable
{
    private const string QuickUnlockFileName = "vault.quickunlock.bin";

    private readonly bool _ownsSystemLockMonitor;
    private readonly YamlSessionRepository _yamlSessionRepository;
    private readonly LocalTrustProxyCommandStore _localTrustStore;
    private readonly CancellationTokenSource _rootCts = new();
    private int _disposed;
    private int _openSshStarted;

    public AppCompositionRoot(AppCompositionOptions? options = null)
    {
        Options = options ?? new AppCompositionOptions();

        PathResolver = CreatePathResolver(Options);
        Paths = PathResolver.Resolve();
        ScrollbackDirectory = Path.Combine(Paths.TempDirectory, "scrollback");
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

        WindowsCredentialProvider = new WindowsCredentialSecretProvider(Options.WindowsCredentialStore);
        CliHookProvider = new CliHookSecretProvider(
            Options.CliSecretOptions ?? new CliSecretProviderOptions([], IsEnabled: false));
        KeePassProvider = CreateKeePassProvider(Options);
        SecretRedactor = new SecretRedactor();
        SecretResolver = BuildSecretResolver();
        PolicyService = Options.PolicyService ?? new PolicyService(Paths.BaseDirectory);
        SessionLoggerFactory = Options.SessionLoggerFactory ?? new SessionLoggerFactory(SecretRedactor, PolicyService, AclProtector);

        _localTrustStore = new LocalTrustProxyCommandStore(PathResolver);
        ProxyCommandTrustStore = _localTrustStore;
        SessionImportService = new SessionImportService();
        OpenSshConfigParser = new OpenSshConfigParser(ProxyCommandTrustStore);
        OpenSshConfigWatcher = new OpenSshConfigWatcher(OpenSshConfigParser, Options.OpenSshConfigPath);

        LocalShellDetector = Options.ShellDetector ?? new WindowsLocalShellDetector();
        PtySessionFactory = Options.PtySessionFactory ?? new ConPtySessionFactory();
        WindowCoordinator = Options.WindowCoordinator ?? new WorkspaceWindowCoordinator(CreateTornOffWindow);
    }

    public AppCompositionOptions Options { get; }

    public IAppDataPathResolver PathResolver { get; }

    public AppDataPaths Paths { get; }

    public bool IsPortableMode => Paths.IsPortable;

    public string ScrollbackDirectory { get; }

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

    public WorkspaceWindowCoordinator WindowCoordinator { get; }

    public MainWindowViewModel CreateMainWindowViewModel()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var sessionTree = new SessionTreeViewModel(
            SessionRepository,
            InheritanceResolver,
            SearchService,
            OpenSshConfigWatcher,
            VaultService);
        return new MainWindowViewModel(sessionTree);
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

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _rootCts.Cancel();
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

    private static IAppDataPathResolver CreatePathResolver(AppCompositionOptions options)
    {
        string baseDir = string.IsNullOrWhiteSpace(options.BaseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(options.BaseDirectory);

        return new AppDataPathResolver(
            baseDir,
            options.RoamingAppDataDirectory,
            options.LocalAppDataDirectory);
    }

    private static ISystemLockMonitor? CreateSystemLockMonitor(
        AppCompositionOptions options,
        out bool ownsMonitor)
    {
        if (options.SystemLockMonitor is not null)
        {
            ownsMonitor = false;
            return options.SystemLockMonitor;
        }

        if (options.EnableSystemLockMonitor && OperatingSystem.IsWindows())
        {
            ownsMonitor = true;
            return new WindowsSystemLockMonitor();
        }

        ownsMonitor = false;
        return null;
    }

    private IVaultService CreateVaultService(AppCompositionOptions options)
    {
        var vaultOptions = new VaultOptions(
            VaultFilePath: Paths.VaultFilePath,
            QuickUnlockKeyFilePath: PathResolver.GetConfigFilePath(QuickUnlockFileName),
            IdleLockTimeout: options.VaultIdleLockTimeout,
            Argon2MemoryKiB: options.VaultArgon2MemoryKiB,
            Argon2Iterations: options.VaultArgon2Iterations,
            Argon2Parallelism: options.VaultArgon2Parallelism);

        return new VaultService(
            vaultOptions,
            DataProtector,
            PlatformUnlockProvider,
            SystemLockMonitor,
            options.TimeProvider);
    }

    private static IKeePassSecretProvider? CreateKeePassProvider(AppCompositionOptions options) =>
        !string.IsNullOrWhiteSpace(options.KeePassDatabasePath)
            ? new KeePassKdbx4SecretProvider(
                new KeePassProviderOptions(options.KeePassDatabasePath, options.KeePassKeyFilePath))
            : null;

    private void ConfigureScrollbackSecurity()
    {
        if (OperatingSystem.IsWindows() && AclProtector is not null)
        {
            ScrollbackSecurityDefaults.RegisterAclProtector(AclProtector);
        }

        ScrollbackSecurityDefaults.SetDefaultSpillDirectory(ScrollbackDirectory);
        _ = ScrollbackOrphanCleaner.CleanupOrphanFiles(ScrollbackDirectory);
    }

    private ISecretResolver BuildSecretResolver()
    {
        var providers = new List<ISecretProvider>
        {
            VaultService,
            WindowsCredentialProvider,
            CliHookProvider,
        };

        if (KeePassProvider is not null)
        {
            providers.Add(KeePassProvider);
        }

        return new SecretResolver(providers, SecretRedactor);
    }

    private MainWindow CreateTornOffWindow(MainWindow sourceWindow, WorkspaceTab detachedTab)
    {
        MainWindow window = CreateMainWindow(detachedTab);
        if (sourceWindow.Workspace.DetectedShells.Count > 0)
        {
            window.Workspace.ApplyShellSnapshot(
                sourceWindow.Workspace.DetectedShells,
                sourceWindow.Workspace.SelectedDefaultShell);
        }

        window.Workspace.AutoStartPaneSessions = sourceWindow.Workspace.AutoStartPaneSessions;
        return window;
    }
}
