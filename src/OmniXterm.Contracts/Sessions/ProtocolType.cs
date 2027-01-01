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
    public const string LocalForward = "local_forward";
    public const string RemoteForward = "remote_forward";
    public const string DynamicForward = "dynamic_forward";
}
