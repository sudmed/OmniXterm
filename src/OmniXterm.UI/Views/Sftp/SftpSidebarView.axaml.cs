using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views.Sftp;

public sealed partial class SftpSidebarView : UserControl
{
    public SftpSidebarView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    public SftpBrowserViewModel? ViewModel => DataContext as SftpBrowserViewModel;

    public event Action? UploadFilesRequested;

    public event Action<SftpFileItemViewModel>? DownloadEntryRequested;

    public event Action? NewFolderRequested;

    public event Action? NewFileRequested;

    public event Action<SftpFileItemViewModel>? RenameEntryRequested;

    public event Action<SftpFileItemViewModel>? PermissionsRequested;

    public event Action<SftpFileItemViewModel>? EditBuiltInRequested;

    public event Action<SftpFileItemViewModel>? EditExternalRequested;

    public event Action? CommanderRequested;

    public ContextMenu BuildContextMenu(SftpFileItemViewModel? item)
    {
        var menu = new ContextMenu();
        var items = new List<Control>();

        if (item is not null && !item.IsParentLink)
        {
            if (item.IsDirectory)
            {
                items.Add(CreateMenuItem("Open Folder", () => _ = ViewModel?.NavigateToAsync(item.FullPath)));
            }
            else
            {
                items.Add(CreateMenuItem("Edit (Built-in Editor)", () => EditBuiltInRequested?.Invoke(item)));
                items.Add(CreateMenuItem("Edit in External Editor", () => EditExternalRequested?.Invoke(item)));
            }

            items.Add(new Separator());
            items.Add(CreateMenuItem("Download...", () => DownloadEntryRequested?.Invoke(item)));
            items.Add(CreateMenuItem("Rename...", () => RenameEntryRequested?.Invoke(item)));
            items.Add(CreateMenuItem("Permissions (chmod/chown)...", () => PermissionsRequested?.Invoke(item)));
            items.Add(CreateMenuItem("Copy Full Path", () => _ = CopyTextToClipboardAsync(item.FullPath)));
            items.Add(CreateMenuItem("Delete", () => _ = ViewModel?.DeleteEntryAsync(item)));
            items.Add(new Separator());
        }

        items.Add(CreateMenuItem("Upload Files...", () => UploadFilesRequested?.Invoke()));
        items.Add(CreateMenuItem("New Folder...", () => NewFolderRequested?.Invoke()));
        items.Add(CreateMenuItem("New File...", () => NewFileRequested?.Invoke()));
        items.Add(CreateMenuItem("Open 2-Panel Commander", () => CommanderRequested?.Invoke()));
        items.Add(CreateMenuItem("Refresh", () => _ = ViewModel?.RefreshAsync()));

        menu.ItemsSource = items;
        return menu;
    }

    private void OnUpClick(object? sender, RoutedEventArgs e) => _ = ViewModel?.NavigateUpAsync();

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = ViewModel?.RefreshAsync();

    private void OnUploadClick(object? sender, RoutedEventArgs e) => UploadFilesRequested?.Invoke();

    private void OnDownloadClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedEntry is { IsParentLink: false } entry)
        {
            DownloadEntryRequested?.Invoke(entry);
        }
    }

    private void OnNewFolderClick(object? sender, RoutedEventArgs e) => NewFolderRequested?.Invoke();

    private void OnNewFileClick(object? sender, RoutedEventArgs e) => NewFileRequested?.Invoke();

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedEntry is { IsParentLink: false } entry)
        {
            _ = ViewModel.DeleteEntryAsync(entry);
        }
    }

    private void OnPermissionsClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedEntry is { IsParentLink: false } entry)
        {
            PermissionsRequested?.Invoke(entry);
        }
    }

    private void OnCommanderClick(object? sender, RoutedEventArgs e) => CommanderRequested?.Invoke();

    private void OnToggleHiddenClick(object? sender, RoutedEventArgs e) => ViewModel?.ToggleHiddenFiles();

    private void OnClearFilterClick(object? sender, RoutedEventArgs e) => ViewModel?.ClearFilter();

    private void OnPathTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is not null)
        {
            e.Handled = true;
            _ = ViewModel.NavigateToAsync(ViewModel.EditablePath);
        }
    }

    private void OnFilterTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is not null && !string.IsNullOrWhiteSpace(ViewModel.FilterText))
        {
            e.Handled = true;
            _ = ViewModel.SearchRemoteRecursiveAsync(ViewModel.FilterText);
        }
    }

    private void OnFileListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel?.SelectedEntry is not { } item)
        {
            return;
        }

        if (item.IsDirectory)
        {
            _ = ViewModel.NavigateToAsync(item.FullPath);
        }
        else
        {
            EditBuiltInRequested?.Invoke(item);
        }
    }

    private void OnFileListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel is null || !ViewModel.IsBoundToSshSession)
        {
            return;
        }

        SftpFileListBox.ContextMenu = BuildContextMenu(ViewModel.SelectedEntry);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (ViewModel?.IsBoundToSshSession == true && e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        e.DragEffects = DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel?.IsBoundToSshSession != true || !e.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

        IStorageItem[]? storageItems = e.DataTransfer.TryGetFiles();
        if (storageItems is null)
        {
            return;
        }

        var localPaths = new List<string>();
        foreach (IStorageItem item in storageItems)
        {
            string? localPath = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                localPaths.Add(localPath);
            }
        }

        if (localPaths.Count > 0)
        {
            ViewModel.EnqueueUploadLocalPaths(localPaths);
            e.Handled = true;
        }
    }

    private async Task CopyTextToClipboardAsync(string text)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }

    private static MenuItem CreateMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }
}
