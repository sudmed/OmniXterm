using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Config;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Local.Security;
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
}
