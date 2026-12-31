using Avalonia;
using Avalonia.Controls;

namespace OmniXterm.UI.Controls.Terminal;

public interface IMultiLinePasteConfirmer
{
    Task<bool> ConfirmPasteAsync(string text, int lineCount, CancellationToken ct = default);
}

public sealed class WindowMultiLinePasteConfirmer : IMultiLinePasteConfirmer
{
    private readonly Visual _ownerVisual;

    public WindowMultiLinePasteConfirmer(Visual ownerVisual)
    {
        ArgumentNullException.ThrowIfNull(ownerVisual);
        _ownerVisual = ownerVisual;
    }

    public async Task<bool> ConfirmPasteAsync(string text, int lineCount, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ct.ThrowIfCancellationRequested();

        if (TopLevel.GetTopLevel(_ownerVisual) is not Window ownerWindow)
        {
            return false;
        }

        var dialog = new MultiLinePasteDialog(text, lineCount);
        return await dialog.ShowDialog<bool>(ownerWindow).ConfigureAwait(true);
    }
}
