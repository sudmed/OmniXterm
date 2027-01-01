using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.Views;
using Xunit;

namespace OmniXterm.UiTests;

internal static class WorkspaceUiTestHelpers
{
    public static AppCompositionRoot CreateIsolatedCompositionRoot(
        out string tempRootDir,
        WorkspaceWindowCoordinator? coordinator = null,
        ILocalShellDetector? shellDetector = null,
        IPtySessionFactory? ptySessionFactory = null,
        Func<string, TerminalHostView>? terminalHostFactory = null,
        bool autoStartLocalShell = false,
        bool isPortable = true)
    {
        tempRootDir = Path.Combine(Path.GetTempPath(), "OmniXterm.UiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRootDir);
        if (isPortable)
        {
            File.WriteAllText(Path.Combine(tempRootDir, "portable.marker"), string.Empty);
        }

        string isolatedSshConfig = Path.Combine(tempRootDir, "empty-ssh-config");
        var options = new AppCompositionOptions
        {
            BaseDirectory = tempRootDir,
            RoamingAppDataDirectory = Path.Combine(tempRootDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempRootDir, "local"),
            OpenSshConfigPath = isolatedSshConfig,
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = autoStartLocalShell,
            VaultArgon2MemoryKiB = 8_192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
            WindowCoordinator = coordinator,
            ShellDetector = shellDetector,
            PtySessionFactory = ptySessionFactory,
            TerminalHostFactory = terminalHostFactory,
        };

        return new AppCompositionRoot(options);
    }

    public static MainWindow CreateTestWindow(
        WorkspaceWindowCoordinator? coordinator = null,
        ILocalShellDetector? shellDetector = null,
        IPtySessionFactory? ptySessionFactory = null,
        Func<string, TerminalHostView>? terminalHostFactory = null,
        bool autoStartLocalShell = false)
    {
        AppCompositionRoot root = CreateIsolatedCompositionRoot(
            out string tempRootDir,
            coordinator: coordinator ?? new WorkspaceWindowCoordinator(),
            shellDetector: shellDetector,
            ptySessionFactory: ptySessionFactory,
            terminalHostFactory: terminalHostFactory,
            autoStartLocalShell: autoStartLocalShell,
            isPortable: true);

        MainWindow window = root.CreateMainWindow();
        window.Closed += (_, _) =>
        {
            root.Dispose();
            TryDeleteTempDirectory(tempRootDir);
        };
        return window;
    }

    public static void TryDeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Temp test directory cleanup deferred for '{path}': {ex.Message}");
        }
    }

    public static void AssertActiveBorderColor(SplitPaneContainer container, string paneId, bool expectedActive)
    {
        Border border = Assert.IsType<Border>(container.TryGetPaneBorder(paneId));
        var brush = Assert.IsType<SolidColorBrush>(border.BorderBrush);
        Color expectedColor = Color.Parse(expectedActive ? "#007ACC" : "#2D2D30");
        Assert.Equal(expectedColor, brush.Color);
    }

    public static void ClickPaneBorder(SplitPaneContainer container, string paneId)
    {
        Border border = Assert.IsType<Border>(container.TryGetPaneBorder(paneId));
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var pressArgs = new PointerPressedEventArgs(
            border,
            pointer,
            border,
            new Point(10, 10),
            timestamp: 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None);
        border.RaiseEvent(pressArgs);
        FlushUi();
    }

    public static string ReadRowText(TerminalHostView host, long rowIndex)
    {
        ReadOnlySpan<OmniXterm.Contracts.Terminal.TerminalCell> row =
            host.SessionController.ScreenBuffer.GetLineSpan(rowIndex);
        var chars = new char[row.Length];
        for (int i = 0; i < row.Length; i++)
        {
            int rune = row[i].Rune;
            chars[i] = rune is >= 32 and <= 126 ? (char)rune : ' ';
        }

        return new string(chars);
    }

    public static string ReadJoinedRows(TerminalHostView host, int rowCount)
    {
        int rows = Math.Min(rowCount, host.SessionController.ScreenBuffer.Rows);
        var parts = new string[rows];
        for (int i = 0; i < rows; i++)
        {
            parts[i] = ReadRowText(host, i).TrimEnd();
        }

        return string.Concat(parts);
    }

    public static async Task CloseWindowAndWaitAsync(MainWindow window)
    {
        if (!window.IsVisible)
        {
            return;
        }

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? s, EventArgs e) => closed.TrySetResult();
        window.Closed += OnClosed;

        try
        {
            window.Close();
            for (int i = 0; i < 40 && !closed.Task.IsCompleted; i++)
            {
                FlushUi();
                await Task.Delay(10);
            }

            Assert.True(closed.Task.IsCompleted, "Window did not close cleanly.");
        }
        finally
        {
            window.Closed -= OnClosed;
        }
    }

    public static void FlushUi()
    {
        Dispatcher.UIThread.RunJobs();
    }
}
