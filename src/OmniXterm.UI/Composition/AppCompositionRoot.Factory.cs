using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.Core.Import;
using OmniXterm.Core.Logging;
using OmniXterm.Core.Security;
using OmniXterm.Core.Sessions.OpenSsh;
using OmniXterm.Protocols.Local.Agent;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Health;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.Protocols.Ssh.Transfers;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels.Health;
using OmniXterm.UI.Views;

namespace OmniXterm.UI.Composition;

public sealed partial class AppCompositionRoot
{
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
        if (Directory.Exists(TempEditDirectory))
        {
            _ = new RemoteFileEditSyncService(TempEditDirectory, AclProtector).CleanupOrphanTempDirectories();
        }
    }

    private (
        ISecretProvider WindowsCredentialProvider,
        ISecretProvider CliHookProvider,
        IKeePassSecretProvider? KeePassProvider,
        ISecretRedactor SecretRedactor,
        ISecretResolver SecretResolver,
        IPolicyService PolicyService,
        ISessionLoggerFactory SessionLoggerFactory) CreateSecurityAndLoggingServices()
    {
        var winCred = new WindowsCredentialSecretProvider(Options.WindowsCredentialStore);
        var cliHook = new CliHookSecretProvider(
            Options.CliSecretOptions ?? new CliSecretProviderOptions([], IsEnabled: false));
        IKeePassSecretProvider? keePass = CreateKeePassProvider(Options);
        var redactor = new SecretRedactor();

        var providers = new List<ISecretProvider> { VaultService, winCred, cliHook };
        if (keePass is not null)
        {
            providers.Add(keePass);
        }

        ISecretResolver resolver = new SecretResolver(providers, redactor);
        IPolicyService policy = Options.PolicyService ?? new PolicyService(Paths.BaseDirectory);
        ISessionLoggerFactory loggerFactory = Options.SessionLoggerFactory ?? new SessionLoggerFactory(redactor, policy, AclProtector);
        return (winCred, cliHook, keePass, redactor, resolver, policy, loggerFactory);
    }

    private (
        LocalTrustProxyCommandStore TrustStore,
        ISessionImportService ImportService,
        IOpenSshConfigParser OpenSshParser,
        IOpenSshConfigWatcher OpenSshWatcher) CreateSessionImportAndOpenSshServices()
    {
        var trustStore = new LocalTrustProxyCommandStore(PathResolver);
        var importService = new SessionImportService();
        var openSshParser = new OpenSshConfigParser(trustStore);
        var openSshWatcher = new OpenSshConfigWatcher(openSshParser, Options.OpenSshConfigPath);
        return (trustStore, importService, openSshParser, openSshWatcher);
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

    private (
        Lazy<ISshKeyService> KeyService,
        Lazy<BuiltInVaultSshAgent> VaultAgent,
        Lazy<CompositeSshAgent> AgentBridge,
        Lazy<TransferSessionRegistry> SessionRegistry,
        Lazy<IRemoteToRemoteTransferService> RemoteRelay,
        Lazy<TransferQueue> Queue,
        Lazy<RemoteFileEditSyncService> EditSyncService) CreateLazySshAndTransferServices()
    {
        var keyService = new Lazy<ISshKeyService>(() => Options.SshKeyService ?? new SshKeyService());
        var vaultAgent = new Lazy<BuiltInVaultSshAgent>(() => new BuiltInVaultSshAgent(VaultService));
        var agentBridge = new Lazy<CompositeSshAgent>(CreateCompositeSshAgent);
        var registry = new Lazy<TransferSessionRegistry>(() => new TransferSessionRegistry());
        var relay = new Lazy<IRemoteToRemoteTransferService>(() => new RemoteToRemoteTransferService());
        var queue = new Lazy<TransferQueue>(() => new TransferQueue(
            registry.Value,
            relay.Value,
            Math.Max(1, Options.MaxConcurrentTransfers),
            directTransferConfirmer: ConfirmDirectTransferAsync,
            timeProvider: Options.TimeProvider));
        var editSync = new Lazy<RemoteFileEditSyncService>(CreateRemoteFileEditSyncService);

        return (keyService, vaultAgent, agentBridge, registry, relay, queue, editSync);
    }

    private (
        Lazy<IHostHealthMonitorFactory> MonitorFactory,
        Lazy<HostHealthFleetRegistry> FleetRegistry) CreateLazyHostHealthServices()
    {
        var factory = new Lazy<IHostHealthMonitorFactory>(() =>
            Options.HostHealthMonitorFactory ?? new SshHostHealthMonitorFactory(PolicyService, Options.TimeProvider));
        var fleetRegistry = new Lazy<HostHealthFleetRegistry>(() =>
            new HostHealthFleetRegistry(factory.Value, PolicyService, Options.HostHealthPollInterval));
        return (factory, fleetRegistry);
    }

    private RemoteFileEditSyncService CreateRemoteFileEditSyncService()
    {
        var service = new RemoteFileEditSyncService(TempEditDirectory, AclProtector);
        _ = service.CleanupOrphanTempDirectories();
        return service;
    }

    private Task<bool> ConfirmDirectTransferAsync(DirectTransferSecurityWarning warning)
    {
        Func<DirectTransferSecurityWarning, Task<bool>>? confirmer = Volatile.Read(ref _directTransferConfirmer);
        return confirmer is not null ? confirmer(warning) : Task.FromResult(false);
    }

    private CompositeSshAgent CreateCompositeSshAgent()
    {
        var agents = new List<ISshAgent>
        {
            new OpenSshPipeAgent(),
        };

        IPageantTransport? pageantTransport = Options.PageantTransport
            ?? (OperatingSystem.IsWindows() ? new WindowsPageantTransport() : null);
        if (pageantTransport is not null)
        {
            agents.Add(new PageantSshAgent(pageantTransport));
        }

        agents.Add(_builtInVaultSshAgent.Value);
        return new CompositeSshAgent(agents);
    }

    private async ValueTask DisposeLazySshAgentsAsync()
    {
        if (_hostHealthFleetRegistry.IsValueCreated)
        {
            await _hostHealthFleetRegistry.Value.DisposeAsync().ConfigureAwait(false);
        }

        if (_remoteFileEditSyncService.IsValueCreated)
        {
            await _remoteFileEditSyncService.Value.DisposeAsync().ConfigureAwait(false);
        }

        if (_transferQueue.IsValueCreated)
        {
            await _transferQueue.Value.DisposeAsync().ConfigureAwait(false);
        }

        if (_sshAgentBridge.IsValueCreated)
        {
            await _sshAgentBridge.Value.DisposeAsync().ConfigureAwait(false);
        }
        else if (_builtInVaultSshAgent.IsValueCreated)
        {
            await _builtInVaultSshAgent.Value.DisposeAsync().ConfigureAwait(false);
        }
    }
}
