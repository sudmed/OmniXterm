using System.Diagnostics;
using Xunit;

namespace OmniXterm.E2eTests;

[Collection(PortableE2eCollection.Name)]
public sealed class TerminalUiaE2eTests
{
    private const string ExePathEnvVar = "OMNIXTERM_EXE";
    private static readonly TimeSpan WindowReadyTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan UiaDiscoveryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CleanExitTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task PortableLaunch_WindowsUiaDiscoversTerminalControlAutomationPeerAndValuePattern()
    {
        using IsolatedPortableWorkspace workspace = IsolatedPortableWorkspace.Prepare();
        HashSet<string> existingCrashDumps = SnapshotSystemCrashDumps();

        using Process process = StartAppProcess(workspace.ExecutablePath, workspace.WorkingDirectory);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            NativeWindowSnapshot window = await WaitForRenderedWindowAsync(process, stderrTask);
            UiaTerminalElementSnapshot terminalUia = await WaitForTerminalUiaElementAsync(process, window.Handle, stderrTask);

            Assert.Equal("TerminalControl", terminalUia.AutomationId);
            Assert.Equal(WindowsUiaProbe.DocumentControlTypeId, terminalUia.ControlTypeId);
            Assert.False(string.IsNullOrWhiteSpace(terminalUia.Name), "Expected non-empty UIA accessible Name for TerminalControl.");
            Assert.True(terminalUia.IsEnabled, "Expected TerminalControl UIA element to be enabled.");
            Assert.True(terminalUia.SupportsValuePattern, "Expected TerminalControl UIA element to expose IValueProvider (ValuePattern).");
            Assert.False(terminalUia.ValueIsReadOnly, "Expected TerminalControl UIA ValuePattern to be writable when enabled.");
            Assert.NotNull(terminalUia.ValueText);

            bool closePosted = Win32WindowProbe.RequestClose(window.Handle);
            Assert.True(closePosted, "Failed to post WM_CLOSE to OmniXterm main window.");

            using CancellationTokenSource exitCts = new(CleanExitTimeout);
            await process.WaitForExitAsync(exitCts.Token);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }

            _ = await Task.WhenAll(stdoutTask, stderrTask);
        }

        AssertZeroNewCrashDumps(workspace.WorkingDirectory, existingCrashDumps);
    }

    private static Process StartAppProcess(string executablePath, string workingDirectory)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{executablePath}'.");
    }

    private static async Task<NativeWindowSnapshot> WaitForRenderedWindowAsync(Process process, Task<string> stderrTask)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < WindowReadyTimeout)
        {
            if (process.HasExited)
            {
                string stderr = await stderrTask;
                Assert.Fail($"OmniXterm exited prematurely with code {process.ExitCode}. Stderr: {stderr}");
            }

            NativeWindowSnapshot? snapshot = Win32WindowProbe.TryFindVisibleWindow(process.Id);
            if (snapshot is not null && snapshot.ClientWidth > 0 && snapshot.ClientHeight > 0)
            {
                return snapshot;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"OmniXterm main window did not render within {WindowReadyTimeout.TotalSeconds}s.");
    }

    private static async Task<UiaTerminalElementSnapshot> WaitForTerminalUiaElementAsync(
        Process process,
        nint windowHandle,
        Task<string> stderrTask)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < UiaDiscoveryTimeout)
        {
            if (process.HasExited)
            {
                string stderr = await stderrTask;
                Assert.Fail($"OmniXterm exited while awaiting UIA TerminalControl (code {process.ExitCode}). Stderr: {stderr}");
            }

            UiaTerminalElementSnapshot? found = WindowsUiaProbe.TryFindTerminalControl(windowHandle);
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException(
            $"Windows UI Automation could not discover TerminalControl inside HWND 0x{windowHandle:X} within {UiaDiscoveryTimeout.TotalSeconds}s.");
    }

    private static HashSet<string> SnapshotSystemCrashDumps()
    {
        string crashDumpDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CrashDumps");

        if (!Directory.Exists(crashDumpDir))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return Directory
            .GetFiles(crashDumpDir, "OmniXterm*.dmp", SearchOption.TopDirectoryOnly)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static void AssertZeroNewCrashDumps(string workingDirectory, HashSet<string> existingSystemDumps)
    {
        string[] localDumps = Directory.GetFiles(workingDirectory, "*.dmp", SearchOption.AllDirectories);
        Assert.Empty(localDumps);

        HashSet<string> currentSystemDumps = SnapshotSystemCrashDumps();
        currentSystemDumps.ExceptWith(existingSystemDumps);
        Assert.Empty(currentSystemDumps);
    }

    private sealed class IsolatedPortableWorkspace : IDisposable
    {
        private readonly bool _ownsTempDirectory;

        private IsolatedPortableWorkspace(string workingDirectory, string executablePath, bool ownsTempDirectory)
        {
            WorkingDirectory = workingDirectory;
            ExecutablePath = executablePath;
            _ownsTempDirectory = ownsTempDirectory;
        }

        public string WorkingDirectory { get; }

        public string ExecutablePath { get; }

        public static IsolatedPortableWorkspace Prepare()
        {
            string? explicitExe = Environment.GetEnvironmentVariable(ExePathEnvVar);
            if (!string.IsNullOrWhiteSpace(explicitExe))
            {
                string fullExePath = Path.GetFullPath(explicitExe);
                Assert.True(File.Exists(fullExePath), $"OMNIXTERM_EXE does not exist: '{fullExePath}'.");
                string exeDir = Path.GetDirectoryName(fullExePath)
                    ?? throw new InvalidOperationException("Cannot determine executable directory.");

                string markerPath = Path.Combine(exeDir, "portable.marker");
                Assert.True(File.Exists(markerPath), $"Expected packaged portable build to contain '{markerPath}'.");
                return new IsolatedPortableWorkspace(exeDir, fullExePath, ownsTempDirectory: false);
            }

            string sourceDir = ResolveBuiltUiOutputDirectory();
            string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-uia-e2e-{Guid.NewGuid():N}");
            CopyDirectory(sourceDir, tempDir);
            File.WriteAllText(Path.Combine(tempDir, "portable.marker"), "portable");

            string copiedExe = Path.Combine(tempDir, "OmniXterm.exe");
            Assert.True(File.Exists(copiedExe), $"Copied OmniXterm.exe not found at '{copiedExe}'.");
            return new IsolatedPortableWorkspace(tempDir, copiedExe, ownsTempDirectory: true);
        }

        public void Dispose()
        {
            if (!_ownsTempDirectory || !Directory.Exists(WorkingDirectory))
            {
                return;
            }

            try
            {
                Directory.Delete(WorkingDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Transient Windows handle release during temp cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Transient Windows handle release during temp cleanup.
            }
        }

        private static string ResolveBuiltUiOutputDirectory()
        {
            DirectoryInfo? current = new(AppContext.BaseDirectory);
            while (current is not null && !File.Exists(Path.Combine(current.FullName, "OmniXterm.sln")))
            {
                current = current.Parent;
            }

            string repoRoot = current?.FullName
                ?? throw new DirectoryNotFoundException("Could not locate OmniXterm.sln above test output directory.");

            string configuration = AppContext.BaseDirectory.Contains(
                $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
                StringComparison.OrdinalIgnoreCase)
                ? "Release"
                : "Debug";

            string candidate = Path.Combine(
                repoRoot,
                "src",
                "OmniXterm.UI",
                "bin",
                configuration,
                "net10.0-windows10.0.19041.0");

            string exePath = Path.Combine(candidate, "OmniXterm.exe");
            Assert.True(File.Exists(exePath), $"Built OmniXterm.exe not found at '{exePath}'.");
            return candidate;
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
            }
        }
    }
}
