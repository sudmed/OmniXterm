using System.ComponentModel;
using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;

namespace OmniXterm.Protocols.Local.Shells;

public sealed class WindowsLocalShellDetector : ILocalShellDetector
{
    private static readonly TimeSpan DefaultWslTimeout = TimeSpan.FromSeconds(3);

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _getEnvVar;
    private readonly Func<string, CancellationToken, Task<byte[]?>> _runWslListAsync;

    public WindowsLocalShellDetector(TimeSpan? wslTimeout = null)
    {
        TimeSpan effectiveTimeout = wslTimeout ?? DefaultWslTimeout;
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(wslTimeout), "WSL timeout must be positive.");
        }

        _fileExists = File.Exists;
        _getEnvVar = Environment.GetEnvironmentVariable;
        _runWslListAsync = (wslPath, ct) => RunWslListProcessAsync(wslPath, effectiveTimeout, ct);
    }

    internal WindowsLocalShellDetector(
        Func<string, bool> fileExists,
        Func<string, string?> getEnvVar,
        Func<string, CancellationToken, Task<byte[]?>> runWslListAsync)
    {
        _fileExists = fileExists;
        _getEnvVar = getEnvVar;
        _runWslListAsync = runWslListAsync;
    }

    public async Task<IReadOnlyList<LocalShellInfo>> DetectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var shells = new List<LocalShellInfo>();
        TryAddShell(shells, "pwsh", "PowerShell 7", FindPowerShellCore(), string.Empty, ShellKind.PowerShellCore);
        TryAddShell(shells, "powershell", "Windows PowerShell", FindWindowsPowerShell(), string.Empty, ShellKind.WindowsPowerShell);
        TryAddShell(shells, "cmd", "Command Prompt", FindCommandPrompt(), string.Empty, ShellKind.CommandPrompt);
        TryAddShell(shells, "git-bash", "Git Bash", FindGitBash(), "--login -i", ShellKind.GitBash);

        await AppendWslShellsAsync(shells, ct).ConfigureAwait(false);
        return ApplyDefaultSelection(shells);
    }

    private string? FindPowerShellCore()
    {
        string? onPath = FindOnPath("pwsh.exe");
        if (onPath is not null)
        {
            return onPath;
        }

        return FindFirstExisting(
            CombineIfSet(_getEnvVar("ProgramFiles"), "PowerShell", "7", "pwsh.exe"),
            CombineIfSet(_getEnvVar("ProgramFiles(x86)"), "PowerShell", "7", "pwsh.exe"),
            CombineIfSet(_getEnvVar("LocalAppData"), "Microsoft", "WindowsApps", "pwsh.exe"),
            CombineIfSet(_getEnvVar("USERPROFILE"), ".dotnet", "tools", "pwsh.exe"));
    }

    private string? FindWindowsPowerShell()
    {
        return FindFirstExisting(
            CombineIfSet(_getEnvVar("SystemRoot"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
            FindOnPath("powershell.exe"));
    }

    private string? FindCommandPrompt()
    {
        return FindFirstExisting(
            CombineIfSet(_getEnvVar("SystemRoot"), "System32", "cmd.exe"),
            _getEnvVar("ComSpec"),
            FindOnPath("cmd.exe"));
    }

    private string? FindGitBash()
    {
        string? standard = FindFirstExisting(
            CombineIfSet(_getEnvVar("ProgramFiles"), "Git", "bin", "bash.exe"),
            CombineIfSet(_getEnvVar("ProgramFiles(x86)"), "Git", "bin", "bash.exe"),
            CombineIfSet(_getEnvVar("LocalAppData"), "Programs", "Git", "bin", "bash.exe"));

        if (standard is not null)
        {
            return standard;
        }

        string? gitExe = FindOnPath("git.exe");
        if (gitExe is null)
        {
            return null;
        }

        string? gitDir = Path.GetDirectoryName(gitExe);
        string? gitRoot = gitDir is not null ? Path.GetDirectoryName(gitDir) : null;
        return FindFirstExisting(CombineIfSet(gitRoot, "bin", "bash.exe"));
    }

    private string? FindWslExecutable()
    {
        return FindFirstExisting(
            CombineIfSet(_getEnvVar("SystemRoot"), "System32", "wsl.exe"),
            FindOnPath("wsl.exe"));
    }

    private async Task AppendWslShellsAsync(List<LocalShellInfo> shells, CancellationToken ct)
    {
        string? wslPath = FindWslExecutable();
        if (wslPath is null)
        {
            return;
        }

        byte[]? rawOutput = await _runWslListAsync(wslPath, ct).ConfigureAwait(false);
        if (rawOutput is null || rawOutput.Length == 0)
        {
            return;
        }

        IReadOnlyList<WslDistribution> distributions = WslDistributionParser.Parse(rawOutput);
        foreach (WslDistribution dist in distributions)
        {
            string quotedName = ConPtyProcessConfig.QuoteArgument(dist.Name);
            shells.Add(new LocalShellInfo(
                Id: $"wsl:{dist.Name}",
                DisplayName: $"WSL: {dist.Name} (WSL{dist.Version})",
                ExecutablePath: wslPath,
                Arguments: $"-d {quotedName}",
                IsWsl: true,
                Kind: ShellKind.Wsl));
        }
    }

    private string? FindOnPath(string fileName)
    {
        string? pathEnv = _getEnvVar("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = segment.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                continue;
            }

            string candidate = Path.Combine(trimmed, fileName);
            if (_fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private string? FindFirstExisting(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && _fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? CombineIfSet(string? root, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var all = new string[parts.Length + 1];
        all[0] = root;
        Array.Copy(parts, 0, all, 1, parts.Length);
        return Path.Combine(all);
    }

    private static void TryAddShell(
        List<LocalShellInfo> shells,
        string id,
        string displayName,
        string? executablePath,
        string arguments,
        ShellKind kind)
    {
        if (executablePath is null)
        {
            return;
        }

        shells.Add(new LocalShellInfo(id, displayName, executablePath, arguments, IsWsl: false, Kind: kind));
    }

    private static IReadOnlyList<LocalShellInfo> ApplyDefaultSelection(List<LocalShellInfo> shells)
    {
        if (shells.Count == 0)
        {
            return shells;
        }

        int defaultIndex = FindPreferredDefaultIndex(shells);
        shells[defaultIndex] = shells[defaultIndex] with { IsDefault = true };
        return shells;
    }

    private static int FindPreferredDefaultIndex(List<LocalShellInfo> shells)
    {
        ShellKind[] priority =
        [
            ShellKind.PowerShellCore,
            ShellKind.WindowsPowerShell,
            ShellKind.CommandPrompt,
        ];

        foreach (ShellKind kind in priority)
        {
            int index = shells.FindIndex(s => s.Kind == kind);
            if (index >= 0)
            {
                return index;
            }
        }

        return 0;
    }

    private static async Task<byte[]?> RunWslListProcessAsync(
        string wslPath,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = wslPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--list");
        startInfo.ArgumentList.Add("--verbose");

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return null;
        }

        return await ReadWslProcessOutputAsync(process, timeout, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadWslProcessOutputAsync(
        Process process,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            using var stdoutBuffer = new MemoryStream();
            Task copyStdout = process.StandardOutput.BaseStream.CopyToAsync(stdoutBuffer, timeoutCts.Token);
            Task drainStderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeoutCts.Token);

            await Task.WhenAll(copyStdout, drainStderr, process.WaitForExitAsync(timeoutCts.Token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? stdoutBuffer.ToArray() : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillProcess(process);
            return null;
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            throw;
        }
        catch (IOException)
        {
            TryKillProcess(process);
            return null;
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Debug.WriteLine($"Ignoring WSL cleanup error after process exit race: {ex.Message}");
        }
    }
}
