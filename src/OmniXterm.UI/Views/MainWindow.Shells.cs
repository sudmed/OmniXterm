using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.ViewModels;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private void InitializeSidebarShells()
    {
        SyncLocalShellsToTree(WorkspaceHost.DetectedShells);
    }

    private void OnWorkspaceDetectedShellsChanged(IReadOnlyList<LocalShellInfo> shells)
    {
        SyncLocalShellsToTree(shells);
    }

    private void OnWorkspaceSelectedDefaultShellChanged(LocalShellInfo? _)
    {
        SyncLocalShellsToTree(WorkspaceHost.DetectedShells);
    }

    private void SyncLocalShellsToTree(IReadOnlyList<LocalShellInfo> shells)
    {
        if (DataContext is MainWindowViewModel { SessionTree: { } tree })
        {
            tree.UpdateLocalShells(shells, WorkspaceHost.SelectedDefaultShell);
        }
    }

    private void OnLocalShellLaunchRequested(LocalShellInfo shell)
    {
        SetHomeViewVisible(false);
        WorkspaceHost.OpenShellTab(shell);
    }

    private void OnLocalShellSplitRequested(SplitOrientation orientation, LocalShellInfo shell)
    {
        SetHomeViewVisible(false);
        if (WorkspaceHost.ActiveTab is not null)
        {
            WorkspaceHost.SplitActivePaneWithShell(orientation, shell);
        }
        else
        {
            WorkspaceHost.OpenShellTab(shell);
        }
    }

    private void OnLocalShellSetDefaultRequested(LocalShellInfo shell)
    {
        WorkspaceHost.SelectedDefaultShell = shell;
        SetStatus($"Default local shell set to '{shell.DisplayName}'.");
    }
}
