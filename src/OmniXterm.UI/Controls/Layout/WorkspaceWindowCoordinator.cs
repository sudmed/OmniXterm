using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;

namespace OmniXterm.UI.Controls.Layout;

public sealed class WorkspaceWindowCoordinator
{
    private readonly List<MainWindow> _windows = [];
    private readonly Func<MainWindow, WorkspaceTab, MainWindow>? _windowFactory;

    public WorkspaceWindowCoordinator(Func<MainWindow, WorkspaceTab, MainWindow>? windowFactory = null)
    {
        _windowFactory = windowFactory;
    }

    public static WorkspaceWindowCoordinator Shared { get; } = new();

    public IReadOnlyList<MainWindow> Windows => _windows;

    public void RegisterWindow(MainWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_windows.Contains(window))
        {
            return;
        }

        _windows.Add(window);
        window.Closed += OnWindowClosed;
    }

    public void UnregisterWindow(MainWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_windows.Remove(window))
        {
            window.Closed -= OnWindowClosed;
        }
    }

    public MainWindow? TearOffTab(
        MainWindow sourceWindow,
        string tabId,
        PixelPoint? targetPosition = null,
        bool showWindow = true)
    {
        ArgumentNullException.ThrowIfNull(sourceWindow);
        ArgumentException.ThrowIfNullOrWhiteSpace(tabId);

        if (!CanAcceptTab(sourceWindow) || sourceWindow.Workspace.Tabs.Count <= 1)
        {
            return null;
        }

        WorkspaceTab? detachedTab = sourceWindow.Workspace.DetachTab(tabId);
        if (detachedTab is null)
        {
            return null;
        }

        MainWindow? newWindow = null;
        try
        {
            newWindow = CreateTornOffWindow(sourceWindow, detachedTab);
            RegisterWindow(newWindow);

            if (targetPosition.HasValue)
            {
                newWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                newWindow.Position = targetPosition.Value;
            }

            if (showWindow)
            {
                newWindow.Show();
            }

            return newWindow;
        }
        catch
        {
            RecoverFailedTearOff(sourceWindow, newWindow, detachedTab);
            throw;
        }
    }

    public bool DockTabInto(MainWindow sourceWindow, string tabId, MainWindow targetWindow)
    {
        ArgumentNullException.ThrowIfNull(sourceWindow);
        ArgumentNullException.ThrowIfNull(targetWindow);
        ArgumentException.ThrowIfNullOrWhiteSpace(tabId);

        if (ReferenceEquals(sourceWindow, targetWindow) ||
            !CanAcceptTab(sourceWindow) ||
            !CanAcceptTab(targetWindow))
        {
            return false;
        }

        WorkspaceTab? detachedTab = sourceWindow.Workspace.DetachTab(tabId);
        if (detachedTab is null)
        {
            return false;
        }

        try
        {
            targetWindow.Workspace.AddExistingTab(detachedTab, select: true);
        }
        catch
        {
            if (!targetWindow.Workspace.IsDisposed &&
                targetWindow.Workspace.Tabs.Any(t => ReferenceEquals(t, detachedTab)))
            {
                targetWindow.Workspace.DetachTab(detachedTab.TabId);
            }

            RestoreOrDisposeTab(sourceWindow, detachedTab);
            throw;
        }

        if (sourceWindow.Workspace.Tabs.Count == 0 && !sourceWindow.IsClosingOrClosed)
        {
            sourceWindow.Close();
        }

        return true;
    }

    public MainWindow? FindDockTarget(MainWindow sourceWindow, PixelPoint screenPoint)
    {
        ArgumentNullException.ThrowIfNull(sourceWindow);

        foreach (MainWindow candidate in _windows)
        {
            if (ReferenceEquals(candidate, sourceWindow) || !candidate.IsVisible || !CanAcceptTab(candidate))
            {
                continue;
            }

            if (ContainsScreenPoint(candidate, screenPoint))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool CanAcceptTab(MainWindow window) =>
        !window.IsClosingOrClosed && !window.Workspace.IsDisposed;

    private void RecoverFailedTearOff(MainWindow sourceWindow, MainWindow? newWindow, WorkspaceTab detachedTab)
    {
        if (newWindow is not null)
        {
            UnregisterWindow(newWindow);
            if (!newWindow.Workspace.IsDisposed &&
                newWindow.Workspace.Tabs.Any(t => ReferenceEquals(t, detachedTab)))
            {
                newWindow.Workspace.DetachTab(detachedTab.TabId);
            }

            TryCloseAbortedWindow(newWindow);
        }

        RestoreOrDisposeTab(sourceWindow, detachedTab);
    }

    private static void TryCloseAbortedWindow(MainWindow window)
    {
        try
        {
            if (!window.IsClosingOrClosed)
            {
                window.Close();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to close aborted tear-off window: {ex.Message}");
        }
    }

    private static void RestoreOrDisposeTab(MainWindow sourceWindow, WorkspaceTab detachedTab)
    {
        if (CanAcceptTab(sourceWindow))
        {
            try
            {
                sourceWindow.Workspace.AddExistingTab(detachedTab, select: true);
                return;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to restore detached tab '{detachedTab.TabId}': {ex.Message}");
            }
        }

        DisposeOrphanedTabAsync(detachedTab);
    }

    private static void DisposeOrphanedTabAsync(WorkspaceTab tab)
    {
        _ = DisposeOrphanedTabCoreAsync(tab);
    }

    private static async Task DisposeOrphanedTabCoreAsync(WorkspaceTab tab)
    {
        try
        {
            await tab.DisposeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to dispose orphaned tab '{tab.TabId}': {ex.Message}");
        }
    }

    private MainWindow CreateTornOffWindow(MainWindow sourceWindow, WorkspaceTab detachedTab)
    {
        if (_windowFactory is not null)
        {
            return _windowFactory(sourceWindow, detachedTab);
        }

        var window = new MainWindow(
            sourceWindow.IsPortableMode,
            coordinator: this,
            initialTab: detachedTab,
            terminalHostFactory: sourceWindow.Workspace.TerminalHostFactory,
            shellDetector: sourceWindow.CustomShellDetector,
            ptySessionFactory: sourceWindow.CustomPtySessionFactory)
        {
            AutoStartLocalShell = sourceWindow.AutoStartLocalShell,
            DataContext = new MainWindowViewModel(),
        };

        if (sourceWindow.Workspace.DetectedShells.Count > 0)
        {
            window.Workspace.ApplyShellSnapshot(
                sourceWindow.Workspace.DetectedShells,
                sourceWindow.Workspace.SelectedDefaultShell);
        }

        window.Workspace.AutoStartPaneSessions = sourceWindow.Workspace.AutoStartPaneSessions;
        return window;
    }

    private static bool ContainsScreenPoint(MainWindow window, PixelPoint screenPoint)
    {
        double scaling = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
        int widthPx = (int)Math.Round(Math.Max(1.0, window.Bounds.Width) * scaling);
        int heightPx = (int)Math.Round(Math.Max(1.0, window.Bounds.Height) * scaling);
        var rect = new PixelRect(window.Position, new PixelSize(widthPx, heightPx));
        return rect.Contains(screenPoint);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is MainWindow window)
        {
            UnregisterWindow(window);
        }
    }
}
