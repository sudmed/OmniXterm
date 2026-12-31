using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace OmniXterm.UI.Controls.Terminal;

public interface ITerminalClipboard
{
    Task<string?> GetTextAsync(CancellationToken ct = default);

    Task SetTextAsync(string text, CancellationToken ct = default);
}

public sealed class AvaloniaTerminalClipboard : ITerminalClipboard
{
    private readonly Visual _visual;

    public AvaloniaTerminalClipboard(Visual visual)
    {
        ArgumentNullException.ThrowIfNull(visual);
        _visual = visual;
    }

    public async Task<string?> GetTextAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IClipboard? clipboard = TopLevel.GetTopLevel(_visual)?.Clipboard;
        if (clipboard is null)
        {
            return null;
        }

        return await clipboard.TryGetTextAsync().ConfigureAwait(true);
    }

    public async Task SetTextAsync(string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ct.ThrowIfCancellationRequested();
        IClipboard? clipboard = TopLevel.GetTopLevel(_visual)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        await clipboard.SetTextAsync(text).ConfigureAwait(true);
    }
}
