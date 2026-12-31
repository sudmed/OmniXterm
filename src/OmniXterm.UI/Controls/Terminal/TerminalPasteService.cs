using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public static class TerminalPasteService
{
    public static int CountLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                lines++;
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
            }
            else if (c == '\n')
            {
                lines++;
            }
        }

        return lines;
    }

    public static bool IsMultiLine(string? text) => CountLines(text) > 1;

    public static async Task<byte[]?> TryPreparePasteAsync(
        string? rawText,
        TerminalViewOptions options,
        TerminalModeFlags activeModes,
        IMultiLinePasteConfirmer? confirmer,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(rawText))
        {
            return null;
        }

        int lineCount = CountLines(rawText);
        if (lineCount > 1 && options.ConfirmMultiLinePaste)
        {
            if (confirmer is null)
            {
                return null;
            }

            bool approved = await confirmer.ConfirmPasteAsync(rawText, lineCount, ct).ConfigureAwait(true);
            if (!approved)
            {
                return null;
            }
        }

        return TerminalKeyEncoder.EncodePastePayload(rawText, activeModes);
    }
}
