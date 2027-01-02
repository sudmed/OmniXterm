using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Composition;

public sealed record AppCompositionOptions
{
    public string? BaseDirectory { get; init; }

    public string? RoamingAppDataDirectory { get; init; }

    public string? LocalAppDataDirectory { get; init; }

    public string? OpenSshConfigPath { get; init; }

    public bool EnableSystemLockMonitor { get; init; } = true;

    public bool EnableOpenSshWatcher { get; init; } = true;

    public bool InitializeScrollbackSecurity { get; init; } = true;

    public bool AutoStartLocalShell { get; init; } = true;

    public TimeSpan VaultIdleLockTimeout { get; init; }

    public int VaultArgon2MemoryKiB { get; init; } = 65_536;

    public int VaultArgon2Iterations { get; init; } = 3;

    public int VaultArgon2Parallelism { get; init; } = 4;

    public string? KeePassDatabasePath { get; init; }

    public string? KeePassKeyFilePath { get; init; }

    public CliSecretProviderOptions? CliSecretOptions { get; init; }

    public WorkspaceWindowCoordinator? WindowCoordinator { get; init; }

    public ILocalShellDetector? ShellDetector { get; init; }

    public IPtySessionFactory? PtySessionFactory { get; init; }

    public ISshTransportFactory? SshTransportFactory { get; init; }

    public ITransferQueue? TransferQueue { get; init; }

    public int MaxConcurrentTransfers { get; init; } = 2;

    public bool AutoOpenSftpOnSshConnect { get; init; } = true;

    public string? ExternalEditorPath { get; init; }

    public OmniXterm.UI.ViewModels.Sftp.IExternalEditorLauncher? ExternalEditorLauncher { get; init; }

    public Func<DirectTransferSecurityWarning, Task<bool>>? DirectTransferConfirmer { get; init; }

    public ISshKeyService? SshKeyService { get; init; }

    public ISshAgent? SshAgent { get; init; }

    public IPageantTransport? PageantTransport { get; init; }

    public string? KnownHostsPath { get; init; }

    public Func<string, TerminalHostView>? TerminalHostFactory { get; init; }

    public IDataProtector? DataProtector { get; init; }

    public IPlatformUnlockProvider? PlatformUnlockProvider { get; init; }

    public ISystemLockMonitor? SystemLockMonitor { get; init; }

    public IUserOnlyPathAclProtector? AclProtector { get; init; }

    public IWindowsCredentialStore? WindowsCredentialStore { get; init; }

    public IPolicyService? PolicyService { get; init; }

    public ISessionLoggerFactory? SessionLoggerFactory { get; init; }

    public IHostHealthMonitorFactory? HostHealthMonitorFactory { get; init; }

    public TimeSpan? HostHealthPollInterval { get; init; }

    public TimeProvider? TimeProvider { get; init; }
}
