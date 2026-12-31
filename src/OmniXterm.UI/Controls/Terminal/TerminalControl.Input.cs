using System.Diagnostics;
using Avalonia.Input;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl
{
    public async Task CopySelectionAsync(CancellationToken ct = default)
    {
        string text = ExtractSelectionText();
        if (!string.IsNullOrEmpty(text))
        {
            await _clipboard.SetTextAsync(text, ct).ConfigureAwait(true);
        }
    }

    public async Task CopyAndClearSelectionAsync(CancellationToken ct = default)
    {
        string text = ExtractSelectionText();
        _selection.Clear();
        InvalidateVisual();

        if (!string.IsNullOrEmpty(text))
        {
            await _clipboard.SetTextAsync(text, ct).ConfigureAwait(true);
        }
    }

    public async Task<bool> PasteFromClipboardAsync(CancellationToken ct = default)
    {
        string? rawText = await _clipboard.GetTextAsync(ct).ConfigureAwait(true);
        TerminalModeFlags modes = _screenBuffer?.ActiveModes ?? TerminalModeFlags.None;
        byte[]? payload = await TerminalPasteService
            .TryPreparePasteAsync(rawText, _options, modes, _multiLinePasteConfirmer, ct)
            .ConfigureAwait(true);

        if (payload is null || payload.Length == 0)
        {
            return false;
        }

        ScrollOffset = 0;
        ResetCursorVisibilityOnInput();
        EmitInput(payload);
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        if (TryHandleUiShortcut(e))
        {
            e.Handled = true;
            return;
        }

        TerminalModeFlags modes = _screenBuffer?.ActiveModes ?? TerminalModeFlags.None;
        if (TerminalKeyEncoder.TryEncodeKey(e.Key, e.KeyModifiers, modes, out byte[] encoded))
        {
            ScrollOffset = 0;
            ResetCursorVisibilityOnInput();
            EmitInput(encoded);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        byte[] encoded = TerminalKeyEncoder.EncodeText(e.Text);
        if (encoded.Length > 0)
        {
            ScrollOffset = 0;
            ResetCursorVisibilityOnInput();
            EmitInput(encoded);
            e.Handled = true;
        }
    }

    private bool TryHandleUiShortcut(KeyEventArgs e)
    {
        KeyModifiers mods = e.KeyModifiers;
        bool ctrl = (mods & KeyModifiers.Control) != 0;
        bool shift = (mods & KeyModifiers.Shift) != 0;
        bool alt = (mods & KeyModifiers.Alt) != 0;

        if (ctrl && shift && !alt && e.Key == Key.F)
        {
            SearchRequested?.Invoke();
            return true;
        }

        if (e.Key == Key.F3 && !ctrl && !alt && (IsSearchActive || _searchMatches.Count > 0))
        {
            SearchNavigationRequested?.Invoke(shift);
            return true;
        }

        if ((ctrl && shift && !alt && e.Key == Key.C)
            || (ctrl && !shift && !alt && e.Key == Key.Insert)
            || (ctrl && !shift && !alt && e.Key == Key.C && HasActiveSelection()))
        {
            RunObservedAsync(CopySelectionAsync);
            return true;
        }

        if ((ctrl && shift && !alt && e.Key == Key.V) || (shift && !ctrl && !alt && e.Key == Key.Insert))
        {
            RunObservedAsync(PasteFromClipboardAsync);
            return true;
        }

        return false;
    }

    private bool HasActiveSelection()
    {
        return _screenBuffer is not null
            && _selection.CurrentSelection is { } selection
            && !selection.IsEmpty;
    }

    private string ExtractSelectionText()
    {
        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null || _selection.CurrentSelection is not { } selection || selection.IsEmpty)
        {
            return string.Empty;
        }

        return TrimTrailingSpacesPerLine(buffer.ExtractText(selection));
    }

    internal static string TrimTrailingSpacesPerLine(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (!text.Contains('\n', StringComparison.Ordinal))
        {
            return text.TrimEnd(' ');
        }

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = lines[i].TrimEnd(' ');
        }

        return string.Join('\n', lines);
    }

    private void EmitInput(byte[] bytes)
    {
        if (bytes.Length > 0)
        {
            InputGenerated?.Invoke(bytes);
        }
    }

    private static async void RunObservedAsync(Func<CancellationToken, Task> operation)
    {
        try
        {
            await operation(CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Terminal clipboard/paste operation cancelled.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Terminal clipboard/paste operation failed: {ex.Message}");
        }
    }
}
