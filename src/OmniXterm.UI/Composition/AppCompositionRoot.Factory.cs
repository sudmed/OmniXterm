using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Config;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Local.Agent;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.Transfers;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI.Controls.Layout;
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

    private (
        Lazy<ISshKeyService> KeyService,
        Lazy<BuiltInVaultSshAgent> VaultAgent,
        Lazy<CompositeSshAgent> AgentBridge,
        Lazy<TransferSessionRegistry> SessionRegistry,
        Lazy<IRemoteToRemoteTransferService> RemoteRelay,
        Lazy<TransferQueue> Queue) CreateLazySshAndTransferServices()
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
            timeProvider: Options.TimeProvider));

        return (keyService, vaultAgent, agentBridge, registry, relay, queue);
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
