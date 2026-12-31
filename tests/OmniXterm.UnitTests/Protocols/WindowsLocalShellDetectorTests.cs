using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.Shells;
using Xunit;

namespace OmniXterm.UnitTests.Protocols;

public sealed class WindowsLocalShellDetectorTests
{
    [Fact]
    public async Task DetectAsync_AllShellsAndWslPresent_DetectsAllAndMarksPwshDefault()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
            @"C:\Windows\System32\cmd.exe",
            @"C:\Program Files\Git\bin\bash.exe",
            @"C:\Windows\System32\wsl.exe",
        };

        var env = CreateBaseEnv();
        byte[] wslBytes = Encoding.Unicode.GetBytes(
            "  NAME            STATE           VERSION\r\n" +
            "* Ubuntu-22.04    Running         2\r\n" +
            "  Arch Linux      Stopped         2\r\n");

        var detector = new WindowsLocalShellDetector(
            files.Contains,
            key => env.GetValueOrDefault(key),
            (_, _) => Task.FromResult<byte[]?>(wslBytes));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        Assert.Equal(6, shells.Count);
        Assert.Contains(shells, s => s.Kind == ShellKind.PowerShellCore && s.IsDefault && !s.IsWsl);
        Assert.Contains(shells, s => s.Kind == ShellKind.WindowsPowerShell && !s.IsDefault);
        Assert.Contains(shells, s => s.Kind == ShellKind.CommandPrompt && !s.IsDefault);
        Assert.Contains(shells, s => s.Kind == ShellKind.GitBash && s.Arguments == "--login -i");
        Assert.Contains(shells, s => s.IsWsl && s.Id == "wsl:Ubuntu-22.04" && s.Arguments == "-d Ubuntu-22.04");
        Assert.Contains(shells, s => s.IsWsl && s.Id == "wsl:Arch Linux" && s.Arguments == "-d \"Arch Linux\"");
        Assert.Single(shells, s => s.IsDefault);
    }

    [Fact]
    public async Task DetectAsync_WithoutPwsh_MarksWindowsPowerShellDefault()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
            @"C:\Windows\System32\cmd.exe",
        };
        var env = CreateBaseEnv();

        var detector = new WindowsLocalShellDetector(
            files.Contains,
            key => env.GetValueOrDefault(key),
            (_, _) => Task.FromResult<byte[]?>(null));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        Assert.Equal(2, shells.Count);
        Assert.Single(shells, s => s.IsDefault && s.Kind == ShellKind.WindowsPowerShell);
    }

    [Fact]
    public async Task DetectAsync_GitOnCustomPath_FindsRelativeGitBash()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows\System32\cmd.exe",
            @"D:\Tools\Git\cmd\git.exe",
            @"D:\Tools\Git\bin\bash.exe",
        };
        var env = CreateBaseEnv();
        env["PATH"] = @"D:\Tools\Git\cmd";

        var detector = new WindowsLocalShellDetector(
            files.Contains,
            key => env.GetValueOrDefault(key),
            (_, _) => Task.FromResult<byte[]?>(null));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        LocalShellInfo gitBash = Assert.Single(shells, s => s.Kind == ShellKind.GitBash);
        Assert.Equal(@"D:\Tools\Git\bin\bash.exe", gitBash.ExecutablePath);
        Assert.Single(shells, s => s.IsDefault && s.Kind == ShellKind.CommandPrompt);
    }

    [Fact]
    public async Task DetectAsync_WhenWslReturnsNullOrEmpty_GracefullyOmitsWslShells()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows\System32\cmd.exe",
            @"C:\Windows\System32\wsl.exe",
        };
        var env = CreateBaseEnv();

        var detector = new WindowsLocalShellDetector(
            files.Contains,
            key => env.GetValueOrDefault(key),
            (_, _) => Task.FromResult<byte[]?>(null));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        Assert.Single(shells);
        Assert.DoesNotContain(shells, s => s.IsWsl);
    }

    [Fact]
    public async Task DetectAsync_RealWindowsHost_DetectsCmdAndWindowsPowerShell()
    {
        var detector = new WindowsLocalShellDetector(TimeSpan.FromSeconds(2));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        Assert.Contains(shells, s => s.Kind == ShellKind.CommandPrompt && File.Exists(s.ExecutablePath));
        Assert.Contains(shells, s => s.Kind == ShellKind.WindowsPowerShell && File.Exists(s.ExecutablePath));
        Assert.Single(shells, s => s.IsDefault);
    }

    private static Dictionary<string, string?> CreateBaseEnv()
    {
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = @"C:\Windows",
            ["ProgramFiles"] = @"C:\Program Files",
            ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
            ["LocalAppData"] = @"C:\Users\Test\AppData\Local",
            ["USERPROFILE"] = @"C:\Users\Test",
            ["PATH"] = string.Empty,
        };
    }
}
