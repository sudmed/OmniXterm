using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Layout;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceHostView
{
    private void OnWorkspaceKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }

        if (TryHandleFocusModeShortcut(e) ||
            TryHandleDirectionalFocusShortcut(e) ||
            TryHandleWorkspaceManagementShortcut(e))
        {
            e.Handled = true;
        }
    }

    private bool TryHandleFocusModeShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.None)
        {
            ToggleFocusMode();
            return true;
        }

        if (e.Key == Key.Z && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            ToggleFocusMode();
            return true;
        }

        return false;
    }

    private bool TryHandleDirectionalFocusShortcut(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt)
        {
            return false;
        }

        FocusDirection? direction = e.Key switch
        {
            Key.Left => FocusDirection.Left,
            Key.Right => FocusDirection.Right,
            Key.Up => FocusDirection.Up,
            Key.Down => FocusDirection.Down,
            _ => null,
        };

        return direction.HasValue && MoveFocus(direction.Value);
    }

    private bool TryHandleWorkspaceManagementShortcut(KeyEventArgs e)
    {
        if (e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift))
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.T:
                CreateNewTab();
                return true;

            case Key.W:
                RunUiAsync(CloseActivePaneOrTabAsync, "CloseActivePaneOrTab");
                return true;

            case Key.O:
                RunUiAsync(() => CopyActiveCommandOutputsAsync(1), "CopyLastCommandOutput");
                return true;

            default:
                return false;
        }
    }

    private async Task CloseActivePaneOrTabAsync()
    {
        if (_activeTab is null)
        {
            return;
        }

        bool closedPane = await _activeTab.CloseFocusedPaneAsync().ConfigureAwait(true);
        if (!closedPane)
        {
            await CloseTabAsync(_activeTab.TabId).ConfigureAwait(true);
        }
    }

    private void OnNewTabClick(object? sender, RoutedEventArgs e) => CreateNewTab();

    private void OnSplitHorizontalClick(object? sender, RoutedEventArgs e)
    {
        if (_activeTab is not null)
        {
            SplitActivePane(SplitOrientation.Horizontal);
        }
    }

    private void OnSplitVerticalClick(object? sender, RoutedEventArgs e)
    {
        if (_activeTab is not null)
        {
            SplitActivePane(SplitOrientation.Vertical);
        }
    }

    private void OnClosePaneClick(object? sender, RoutedEventArgs e) =>
        RunUiAsync(CloseActivePaneAsync, "CloseActivePane");

    private void OnPreset1Click(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => ApplyGridPresetAsync(GridLayoutPreset.Single), "Preset1");

    private void OnPreset2Click(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => ApplyGridPresetAsync(GridLayoutPreset.TwoHorizontal), "Preset2");

    private void OnPreset4Click(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => ApplyGridPresetAsync(GridLayoutPreset.Grid2x2), "Preset4");

    private void OnPreset6Click(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => ApplyGridPresetAsync(GridLayoutPreset.Grid3x2), "Preset6");

    private void OnPreset9Click(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => ApplyGridPresetAsync(GridLayoutPreset.Grid3x3), "Preset9");

    private void OnTearOffClick(object? sender, RoutedEventArgs e)
    {
        if (_activeTab is not null)
        {
            TriggerTearOff(_activeTab.TabId);
        }
    }

    private void OnFocusModeClick(object? sender, RoutedEventArgs e) => ToggleFocusMode();

    private void RunUiAsync(Func<Task> operation, string context)
    {
        _ = RunUiAsyncCore(operation, context);
    }

    private static async Task RunUiAsyncCore(Func<Task> operation, string context)
    {
        try
        {
            await operation().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Workspace UI action '{context}' failed: {ex.Message}");
        }
    }
}
