using System.Diagnostics;
using Xunit;

namespace OmniXterm.E2eTests;

[Collection(PortableE2eCollection.Name)]
public sealed class PortableAppSmokeTests
{
    private const string ExePathEnvVar = "OMNIXTERM_EXE";
    private static readonly TimeSpan WindowReadyTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CleanExitTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task PortableLaunch_RendersMainWindowAndExitsCleanlyWithZeroCrashDumps()
    {
        using PortableRunWorkspace workspace = PortableRunWorkspace.Prepare();
        HashSet<string> existingCrashDumps = SnapshotSystemCrashDumps();

        using Process process = StartAppProcess(workspace.ExecutablePath, workspace.WorkingDirectory);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            NativeWindowSnapshot window = await WaitForRenderedWindowAsync(process, stderrTask);
            AssertRenderedWindowAndPortableData(window, workspace.WorkingDirectory);
            await RequestCleanExitAndAssertZeroExitCodeAsync(process, window.Handle);
        }
        finally
        {
            EnsureProcessTerminated(process);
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

    private static void AssertRenderedWindowAndPortableData(NativeWindowSnapshot window, string workingDirectory)
    {
        Assert.NotEqual(nint.Zero, window.Handle);
        Assert.True(window.WindowWidth >= 200, $"Expected window width >= 200, got {window.WindowWidth}.");
        Assert.True(window.WindowHeight >= 150, $"Expected window height >= 150, got {window.WindowHeight}.");
        Assert.True(window.ClientWidth > 0 && window.ClientHeight > 0, "Expected non-zero rendered client area.");
        Assert.True(window.IsResponsive, "Main window UI thread did not respond to WM_NULL.");
        Assert.Contains("OmniXterm", window.Title, StringComparison.OrdinalIgnoreCase);

        string portableDataDir = Path.Combine(workingDirectory, "data");
        Assert.True(
            Directory.Exists(portableDataDir),
            $"Expected portable data directory '{portableDataDir}' to be created when portable.marker is present.");
    }

    private static async Task RequestCleanExitAndAssertZeroExitCodeAsync(Process process, nint windowHandle)
    {
        bool closePosted = Win32WindowProbe.RequestClose(windowHandle);
        Assert.True(closePosted, "Failed to post WM_CLOSE to OmniXterm main window.");

        using CancellationTokenSource exitCts = new(CleanExitTimeout);
        await process.WaitForExitAsync(exitCts.Token);
        Assert.Equal(0, process.ExitCode);
    }

    private static void EnsureProcessTerminated(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(3000);
        }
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

    private sealed class PortableRunWorkspace : IDisposable
    {
        private readonly bool _ownsTempDirectory;

        private PortableRunWorkspace(string workingDirectory, string executablePath, bool ownsTempDirectory)
        {
            WorkingDirectory = workingDirectory;
            ExecutablePath = executablePath;
            _ownsTempDirectory = ownsTempDirectory;
        }

        public string WorkingDirectory { get; }

        public string ExecutablePath { get; }

        public static PortableRunWorkspace Prepare()
        {
            string? explicitExe = Environment.GetEnvironmentVariable(ExePathEnvVar);
            if (!string.IsNullOrWhiteSpace(explicitExe))
            {
                string fullExePath = Path.GetFullPath(explicitExe);
                Assert.True(File.Exists(fullExePath), $"OMNIXTERM_EXE does not exist: '{fullExePath}'.");
                string exeDir = Path.GetDirectoryName(fullExePath)
                    ?? throw new InvalidOperationException("Cannot determine executable directory.");

                string markerPath = Path.Combine(exeDir, "portable.marker");
                Assert.True(
                    File.Exists(markerPath),
                    $"Expected packaged portable build to contain '{markerPath}'.");

                return new PortableRunWorkspace(exeDir, fullExePath, ownsTempDirectory: false);
            }

            string sourceDir = ResolveBuiltUiOutputDirectory();
            string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-e2e-{Guid.NewGuid():N}");
            CopyDirectory(sourceDir, tempDir);
            File.WriteAllText(Path.Combine(tempDir, "portable.marker"), "portable");

            string copiedExe = Path.Combine(tempDir, "OmniXterm.exe");
            Assert.True(File.Exists(copiedExe), $"Copied OmniXterm.exe not found at '{copiedExe}'.");
            return new PortableRunWorkspace(tempDir, copiedExe, ownsTempDirectory: true);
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
                // Transient file handle release on Windows; ignored during test temp cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Transient file handle release on Windows; ignored during test temp cleanup.
            }
        }

        private static string ResolveBuiltUiOutputDirectory()
        {
            string repoRoot = FindRepoRoot(AppContext.BaseDirectory);
            string configuration = DetectBuildConfiguration(AppContext.BaseDirectory);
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

        private static string FindRepoRoot(string startDir)
        {
            DirectoryInfo? current = new(startDir);
            while (current is not null)
            {
                if (File.Exists(Path.Combine(current.FullName, "OmniXterm.sln")))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate OmniXterm.sln above test output directory.");
        }

        private static string DetectBuildConfiguration(string testBaseDir)
        {
            return testBaseDir.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                ? "Release"
                : "Debug";
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
                File.Copy(file, destFile, overwrite: true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string destSubDir = Path.Combine(destinationDir, Path.GetFileName(subDir));
                CopyDirectory(subDir, destSubDir);
            }
        }
    }
}
