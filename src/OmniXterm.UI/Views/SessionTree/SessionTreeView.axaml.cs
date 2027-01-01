using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Layout;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views.SessionTree;

public sealed partial class SessionTreeView : UserControl
{
    public SessionTreeView()
    {
        InitializeComponent();
    }

    public SessionTreeViewModel? ViewModel => DataContext as SessionTreeViewModel;

    public ListBox TreeListBox => SessionTreeListBox;

    public event Action<string?>? NewSessionRequested;

    public event Action<string?>? NewFolderRequested;

    public event Action<SessionTreeNodeViewModel>? EditNodeRequested;

    public event Action<SessionTreeNodeViewModel>? RenameNodeRequested;

    public event Action? ImportRequested;

    public ContextMenu BuildContextMenu(SessionTreeNodeViewModel? targetNode)
    {
        var menu = new ContextMenu();
        string? targetFolderId = ResolveTargetFolderId(targetNode);

        if (targetNode is { IsLocalShell: true, LocalShell: { } shell })
        {
            AddLocalShellMenuItems(menu, shell);
            return menu;
        }

        AddMenuItem(menu, "Connect", isEnabled: targetNode is { IsSession: true }, () =>
        {
            if (targetNode is not null && ViewModel is not null)
            {
                _ = RunSafeAsync(() => ViewModel.ActivateNodeAsync(targetNode));
            }
        });
        AddMenuItem(menu, "New session...", isEnabled: true, () => NewSessionRequested?.Invoke(targetFolderId));
        AddMenuItem(menu, "New folder...", isEnabled: true, () => NewFolderRequested?.Invoke(targetFolderId));
        menu.Items.Add(new Separator());

        bool canEdit = targetNode is { IsEditable: true };
        AddMenuItem(menu, "Edit...", isEnabled: canEdit, () =>
        {
            if (targetNode is { IsEditable: true })
            {
                EditNodeRequested?.Invoke(targetNode);
            }
        });
        AddMenuItem(menu, "Duplicate", isEnabled: targetNode is { IsSession: true, IsLocalShell: false }, () =>
        {
            if (targetNode is { IsSession: true, IsLocalShell: false } && ViewModel is not null)
            {
                _ = RunSafeAsync(() => ViewModel.DuplicateSessionAsync(targetNode.Id));
            }
        });
        AddMenuItem(menu, "Rename (F2)", isEnabled: canEdit, () =>
        {
            if (targetNode is { IsEditable: true })
            {
                RenameNodeRequested?.Invoke(targetNode);
            }
        });
        AddMenuItem(menu, "Delete (Del)", isEnabled: canEdit, () => DeleteNode(targetNode));
        menu.Items.Add(new Separator());

        bool canFavorite = targetNode is { IsSession: true, IsEditable: true };
        string favHeader = targetNode is { IsFavorite: true } ? "Remove Favorite" : "Toggle Favorite";
        AddMenuItem(menu, favHeader, isEnabled: canFavorite, () =>
        {
            if (targetNode is { IsSession: true, IsEditable: true } && ViewModel is not null)
            {
                _ = RunSafeAsync(() => ViewModel.ToggleFavoriteAsync(targetNode.Id));
            }
        });
        AddMenuItem(menu, "Import sessions...", isEnabled: true, () => ImportRequested?.Invoke());

        return menu;
    }

    private void AddLocalShellMenuItems(ContextMenu menu, Contracts.Protocols.LocalShellInfo shell)
    {
        AddMenuItem(menu, "Connect", isEnabled: true, () =>
        {
            if (ViewModel?.SelectedNode is { IsLocalShell: true } node)
            {
                _ = RunSafeAsync(() => ViewModel.ActivateNodeAsync(node));
            }
        });
        AddMenuItem(menu, "Split Horizontally", isEnabled: true, () =>
            ViewModel?.RequestLocalShellSplit(SplitOrientation.Horizontal, shell));
        AddMenuItem(menu, "Split Vertically", isEnabled: true, () =>
            ViewModel?.RequestLocalShellSplit(SplitOrientation.Vertical, shell));
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Set as Default Shell", isEnabled: true, () =>
            ViewModel?.RequestSetDefaultLocalShell(shell));
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "New session...", isEnabled: true, () => NewSessionRequested?.Invoke(null));
        AddMenuItem(menu, "New folder...", isEnabled: true, () => NewFolderRequested?.Invoke(null));
        AddMenuItem(menu, "Import sessions...", isEnabled: true, () => ImportRequested?.Invoke());
    }

    private void OnUnifiedInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is not null)
        {
            _ = RunSafeAsync(() => ViewModel.ExecuteUnifiedInputEnterAsync());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ViewModel is not null && !string.IsNullOrEmpty(ViewModel.SearchQuery))
        {
            ViewModel.SearchQuery = string.Empty;
            e.Handled = true;
        }
    }

    private void OnClearFilterClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.SearchQuery = string.Empty;
        }
    }

    private void OnFolderExpanderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionTreeNodeViewModel node } && node.IsFolder)
        {
            ViewModel?.ToggleFolderExpanded(node.Id);
            e.Handled = true;
        }
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel?.SelectedNode is { } node)
        {
            _ = RunSafeAsync(() => ViewModel.ActivateNodeAsync(node));
        }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.SelectedNode is not { } node)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            _ = RunSafeAsync(() => ViewModel.ActivateNodeAsync(node));
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && node.IsEditable)
        {
            RenameNodeRequested?.Invoke(node);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && node.IsEditable)
        {
            DeleteNode(node);
            e.Handled = true;
        }
    }

    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SessionTreeListBox).Properties.IsRightButtonPressed)
        {
            return;
        }

        SessionTreeNodeViewModel? hitNode = FindNodeFromEventSource(e.Source);
        if (ViewModel is not null)
        {
            ViewModel.SelectedNode = hitNode;
        }
    }

    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        SessionTreeNodeViewModel? targetNode = FindNodeFromEventSource(e.Source) ?? ViewModel?.SelectedNode;
        if (ViewModel is not null && targetNode is not null)
        {
            ViewModel.SelectedNode = targetNode;
        }

        ContextMenu menu = BuildContextMenu(targetNode);
        SessionTreeListBox.ContextMenu = menu;
        menu.Open(SessionTreeListBox);
        e.Handled = true;
    }

    private void DeleteNode(SessionTreeNodeViewModel? node)
    {
        if (node is not { IsEditable: true } || ViewModel is null)
        {
            return;
        }

        _ = RunSafeAsync(() => node.IsFolder
            ? ViewModel.DeleteFolderAsync(node.Id, recursive: true)
            : ViewModel.DeleteSessionAsync(node.Id));
    }

    private static SessionTreeNodeViewModel? FindNodeFromEventSource(object? source)
    {
        if (source is Control control)
        {
            ListBoxItem? item = control as ListBoxItem ?? control.FindAncestorOfType<ListBoxItem>();
            if (item?.DataContext is SessionTreeNodeViewModel node)
            {
                return node;
            }
        }

        return null;
    }

    private static string? ResolveTargetFolderId(SessionTreeNodeViewModel? node)
    {
        if (node is null || node.IsReadOnly || node.IsVirtualRoot || node.IsLocalShell)
        {
            return null;
        }

        return node.IsFolder ? node.Id : node.ParentFolderId;
    }

    private static void AddMenuItem(ContextMenu menu, string header, bool isEnabled, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = isEnabled,
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SessionTreeView action failed: {ex.Message}");
            ViewModel?.ReportStatus($"Action failed: {ex.Message}");
        }
    }
}
