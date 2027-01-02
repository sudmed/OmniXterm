namespace OmniXterm.Contracts.Sessions;

public enum ProtocolType
{
    Ssh = 0,
    Sftp = 1,
    Ftp = 2,
    Ftps = 3,
    Telnet = 4,
    Rdp = 5,
    Vnc = 6,
    Serial = 7,
    Wsl = 8,
    LocalShell = 9,
    DockerExec = 10,
    KubernetesExec = 11,
    Mosh = 12,
    Xdmcp = 13,
    Rsh = 14,
}

public static class ProtocolOptionKeys
{
    public const string AllowInsecureRsh = "allow_insecure_rsh";
    public const string AllowLegacyCrypto = "allow_legacy_crypto";
    public const string IdentityFile = "identity_file";
    public const string ProxyCommand = "proxy_command";
    public const string ProxyCommandSha256 = "proxy_command_sha256";
    public const string ProxyCommandTrusted = "proxy_command_trusted";
    public const string ProxyJump = "proxy_jump";
    public const string UseAgent = "use_agent";
    public const string ForwardAgent = "forward_agent";
    public const string LocalForward = "local_forward";
    public const string RemoteForward = "remote_forward";
    public const string DynamicForward = "dynamic_forward";
    public const string GatewayHostname = "gateway_hostname";
    public const string ScreenModeId = "screen_mode_id";
    public const string EnableCredSspSupport = "enable_credssp_support";
    public const string RedirectClipboard = "redirect_clipboard";
    public const string RedirectDrives = "redirect_drives";
    public const string HostHealthMonitor = "host_health_monitor";
}
