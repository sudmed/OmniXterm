using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views.Sftp;

internal sealed record CommanderDragPayload(
    SftpCommanderPaneViewModel SourcePane,
    SftpFileItemViewModel Entry);

public sealed partial class SftpCommanderPaneView : UserControl
{
    private static readonly DataFormat<string> CommanderDragFormat =
        DataFormat.CreateStringApplicationFormat("OmniXterm.CommanderDragToken");
    private static readonly ConcurrentDictionary<string, CommanderDragPayload> ActiveDrags = new(StringComparer.Ordinal);
    private const double DragStartThreshold = 6.0;

    private Point? _dragStartPoint;
    private bool _dragInProgress;

    public SftpCommanderPaneView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    public SftpCommanderPaneViewModel? ViewModel => DataContext as SftpCommanderPaneViewModel;

    public event Action<SftpCommanderPaneViewModel>? PaneActivated;

    public event Action<SftpCommanderPaneViewModel, SftpCommanderPaneViewModel, SftpFileItemViewModel>? PaneItemDropped;

    public event Action<SftpCommanderPaneViewModel, IReadOnlyList<string>>? ExternalFilesDropped;

    private void OnPanePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not null)
        {
            PaneActivated?.Invoke(ViewModel);
        }
    }

    private void OnSourceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && e.RemovedItems.Count > 0)
        {
            _ = ViewModel.InitializeAsync();
        }
    }

    private void OnUpClick(object? sender, RoutedEventArgs e) => _ = ViewModel?.NavigateUpAsync();

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = ViewModel?.RefreshAsync();

    private void OnToggleHiddenClick(object? sender, RoutedEventArgs e) => ViewModel?.ToggleHiddenFiles();

    private void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is not null)
        {
            e.Handled = true;
            _ = ViewModel.NavigateToAsync(ViewModel.EditablePath);
        }
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel?.SelectedEntry is { IsDirectory: true } dir)
        {
            _ = ViewModel.NavigateToAsync(dir.FullPath);
        }
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not null)
        {
            PaneActivated?.Invoke(ViewModel);
        }

        _dragStartPoint = e.GetCurrentPoint(PaneListBox).Properties.IsLeftButtonPressed
            ? e.GetPosition(PaneListBox)
            : null;
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragInProgress || _dragStartPoint is null || ViewModel?.SelectedEntry is not { IsParentLink: false } entry)
        {
            return;
        }

        if (!e.GetCurrentPoint(PaneListBox).Properties.IsLeftButtonPressed)
        {
            _dragStartPoint = null;
            return;
        }

        Point current = e.GetPosition(PaneListBox);
        if (Math.Abs(current.X - _dragStartPoint.Value.X) < DragStartThreshold
            && Math.Abs(current.Y - _dragStartPoint.Value.Y) < DragStartThreshold)
        {
            return;
        }

        _dragStartPoint = null;
        _ = StartPaneDragAsync(e, ViewModel, entry);
    }

    private async Task StartPaneDragAsync(
        PointerEventArgs e,
        SftpCommanderPaneViewModel sourcePane,
        SftpFileItemViewModel entry)
    {
        _dragInProgress = true;
        string token = Guid.NewGuid().ToString("N");
        ActiveDrags[token] = new CommanderDragPayload(sourcePane, entry);

        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(CommanderDragFormat, token));
            _ = await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Commander drag operation interrupted: {ex.Message}");
        }
        finally
        {
            ActiveDrags.TryRemove(token, out _);
            _dragInProgress = false;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (ViewModel is null)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        if (TryGetDragPayload(e.DataTransfer, out CommanderDragPayload? payload)
            && payload is not null
            && !ReferenceEquals(payload.SourcePane, ViewModel))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        e.DragEffects = DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (TryGetDragPayload(e.DataTransfer, out CommanderDragPayload? payload)
            && payload is not null
            && !ReferenceEquals(payload.SourcePane, ViewModel))
        {
            PaneItemDropped?.Invoke(payload.SourcePane, ViewModel, payload.Entry);
            e.Handled = true;
            return;
        }

        if (e.DataTransfer.Contains(DataFormat.File))
        {
            IStorageItem[]? storageItems = e.DataTransfer.TryGetFiles();
            if (storageItems is null)
            {
                return;
            }

            List<string> paths = storageItems
                .Select(static i => i.TryGetLocalPath())
                .Where(static p => !string.IsNullOrWhiteSpace(p))
                .Cast<string>()
                .ToList();
            if (paths.Count > 0)
            {
                ExternalFilesDropped?.Invoke(ViewModel, paths);
                e.Handled = true;
            }
        }
    }

    private static bool TryGetDragPayload(IDataTransfer dataTransfer, out CommanderDragPayload? payload)
    {
        payload = null;
        string? token = dataTransfer.TryGetValue(CommanderDragFormat);
        return !string.IsNullOrWhiteSpace(token) && ActiveDrags.TryGetValue(token, out payload);
    }
}
