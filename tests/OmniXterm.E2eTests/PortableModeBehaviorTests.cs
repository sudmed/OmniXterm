using System.Diagnostics;
using Xunit;

namespace OmniXterm.E2eTests;

[Collection(PortableE2eCollection.Name)]
public sealed class PortableModeBehaviorTests
{
    private const string ExePathEnvVar = "OMNIXTERM_EXE";
    private static readonly TimeSpan WindowReadyTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CleanExitTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task NonPortableLaunch_WithoutMarker_DoesNotCreateLocalDataDirectoryAndExitsCleanly()
    {
        string tempDir = PrepareIsolatedCopyWithoutMarker();
        string exePath = Path.Combine(tempDir, "OmniXterm.exe");
        HashSet<string> existingCrashDumps = SnapshotSystemCrashDumps();

        try
        {
            await VerifyNonPortableProcessLifecycleAsync(exePath, tempDir);
            Assert.Empty(FindNewCrashDumps(tempDir, existingCrashDumps));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void CrashDumpProbe_DetectsDumpFilesInWorkspace()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-dump-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string fakeDump = Path.Combine(tempDir, "OmniXterm.exe.1234.dmp");
            File.WriteAllText(fakeDump, "synthetic-dump");

            IReadOnlyList<string> dumps = FindNewCrashDumps(tempDir, SnapshotSystemCrashDumps());
            Assert.Contains(fakeDump, dumps);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task WindowWait_DetectsPrematureNonZeroProcessExit()
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = "cmd.exe",
            Arguments = "/c exit 7",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start cmd.exe.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => WaitForRenderedWindowAsync(process, stderrTask));

            Assert.Contains("code 7", ex.Message, StringComparison.Ordinal);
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
    }

    private static async Task VerifyNonPortableProcessLifecycleAsync(string exePath, string tempDir)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = exePath,
            WorkingDirectory = tempDir,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{exePath}'.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            NativeWindowSnapshot window = await WaitForRenderedWindowAsync(process, stderrTask);
            Assert.True(window.IsResponsive, "Main window UI thread did not respond to WM_NULL.");
            Assert.False(
                Directory.Exists(Path.Combine(tempDir, "data")),
                "Non-portable launch without portable.marker must not create a local data directory next to OmniXterm.exe.");

            Assert.True(Win32WindowProbe.RequestClose(window.Handle), "Failed to post WM_CLOSE.");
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
    }

    private static async Task<NativeWindowSnapshot> WaitForRenderedWindowAsync(Process process, Task<string> stderrTask)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < WindowReadyTimeout)
        {
            if (process.HasExited)
            {
                string stderr = await stderrTask;
                throw new InvalidOperationException($"Process exited prematurely with code {process.ExitCode}. Stderr: {stderr}");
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

    private static string PrepareIsolatedCopyWithoutMarker()
    {
        string sourceDir = ResolveSourceExecutableDirectory();
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-e2e-nonportable-{Guid.NewGuid():N}");
        CopyDirectory(sourceDir, tempDir);

        string markerPath = Path.Combine(tempDir, "portable.marker");
        if (File.Exists(markerPath))
        {
            File.Delete(markerPath);
        }

        string dataDir = Path.Combine(tempDir, "data");
        if (Directory.Exists(dataDir))
        {
            Directory.Delete(dataDir, recursive: true);
        }

        Assert.True(File.Exists(Path.Combine(tempDir, "OmniXterm.exe")));
        return tempDir;
    }

    private static string ResolveSourceExecutableDirectory()
    {
        string? explicitExe = Environment.GetEnvironmentVariable(ExePathEnvVar);
        if (!string.IsNullOrWhiteSpace(explicitExe))
        {
            string fullExePath = Path.GetFullPath(explicitExe);
            Assert.True(File.Exists(fullExePath), $"OMNIXTERM_EXE does not exist: '{fullExePath}'.");
            return Path.GetDirectoryName(fullExePath)
                ?? throw new InvalidOperationException("Cannot determine executable directory.");
        }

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

        return Path.Combine(repoRoot, "src", "OmniXterm.UI", "bin", configuration, "net10.0-windows10.0.19041.0");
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

    private static IReadOnlyList<string> FindNewCrashDumps(string workingDirectory, HashSet<string> existingSystemDumps)
    {
        List<string> detected = [.. Directory.GetFiles(workingDirectory, "*.dmp", SearchOption.AllDirectories)];
        HashSet<string> currentSystemDumps = SnapshotSystemCrashDumps();
        currentSystemDumps.ExceptWith(existingSystemDumps);
        detected.AddRange(currentSystemDumps);
        return detected;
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

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Transient file handle release on Windows; ignored during temp cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Transient file handle release on Windows; ignored during temp cleanup.
        }
    }
}
