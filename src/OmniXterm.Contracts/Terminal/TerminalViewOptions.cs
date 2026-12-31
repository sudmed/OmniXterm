namespace OmniXterm.Contracts.Terminal;

public sealed record TerminalViewOptions(
    string FontFamily = "Cascadia Code",
    double FontSize = 14.0,
    bool EnableLigatures = true,
    bool CopyOnSelect = false,
    bool RightClickPaste = true,
    bool ConfirmMultiLinePaste = true,
    CursorStyle DefaultCursorStyle = CursorStyle.BlinkingBlock,
    int ScrollbackLines = ScrollbackOptions.MinRecommendedLines);
