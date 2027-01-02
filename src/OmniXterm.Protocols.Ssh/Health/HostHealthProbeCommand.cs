namespace OmniXterm.Protocols.Ssh.Health;

public static class HostHealthProbeCommand
{
    public const int UnsupportedExitCode = 42;
    public const int MaxOutputBytesCap = 65_536;
    public static readonly TimeSpan MaxProbeTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MinPollInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxPollInterval = TimeSpan.FromSeconds(60);

    internal const string MarkerUname = "---OXH:UNAME---";
    internal const string MarkerHostname = "---OXH:HOSTNAME---";
    internal const string MarkerOs = "---OXH:OS---";
    internal const string MarkerStat = "---OXH:STAT---";
    internal const string MarkerMem = "---OXH:MEM---";
    internal const string MarkerLoad = "---OXH:LOAD---";
    internal const string MarkerUptime = "---OXH:UPTIME---";
    internal const string MarkerNet = "---OXH:NET---";
    internal const string MarkerDf = "---OXH:DF---";
    internal const string MarkerEnd = "---OXH:END---";

    /// <summary>
    /// Strictly read-only POSIX probe command reading Linux /proc telemetry, uname, hostname, os-release, and df.
    /// Contains zero writes, zero privilege escalation, and zero user-supplied interpolation.
    /// </summary>
    public const string ReadOnlyPosixProbe =
        "sh -c 'LC_ALL=C; export LC_ALL; " +
        "[ -r /proc/stat ] && [ -r /proc/meminfo ] || exit 42; " +
        "echo \"---OXH:UNAME---\"; uname -sr 2>/dev/null || true; " +
        "echo \"---OXH:HOSTNAME---\"; (hostname 2>/dev/null || cat /proc/sys/kernel/hostname 2>/dev/null) || true; " +
        "echo \"---OXH:OS---\"; (grep \"^PRETTY_NAME=\" /etc/os-release 2>/dev/null | head -n 1) || true; " +
        "echo \"---OXH:STAT---\"; (grep \"^cpu\" /proc/stat 2>/dev/null || head -n 64 /proc/stat 2>/dev/null) || true; " +
        "echo \"---OXH:MEM---\"; cat /proc/meminfo 2>/dev/null || true; " +
        "echo \"---OXH:LOAD---\"; cat /proc/loadavg 2>/dev/null || true; " +
        "echo \"---OXH:UPTIME---\"; cat /proc/uptime 2>/dev/null || true; " +
        "echo \"---OXH:NET---\"; cat /proc/net/dev 2>/dev/null || true; " +
        "echo \"---OXH:DF---\"; (df -P -k 2>/dev/null || df -k 2>/dev/null) || true; " +
        "echo \"---OXH:END---\"'";
}
