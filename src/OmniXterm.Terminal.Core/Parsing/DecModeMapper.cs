using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public readonly record struct DecModeResolution(
    TerminalModeFlags ModeFlag,
    bool SaveCursorBefore,
    bool RestoreCursorAfter,
    bool IsKnown);

public static class DecModeMapper
{
    public const TerminalModeFlags DefaultModes =
        TerminalModeFlags.AutoWrap | TerminalModeFlags.CursorVisible;

    public static DecModeResolution ResolveDecPrivateMode(int modeNumber)
    {
        return modeNumber switch
        {
            1 => Known(TerminalModeFlags.ApplicationCursorKeys),
            6 => Known(TerminalModeFlags.OriginMode),
            7 => Known(TerminalModeFlags.AutoWrap),
            9 => Known(TerminalModeFlags.MouseX10),
            25 => Known(TerminalModeFlags.CursorVisible),
            47 => Known(TerminalModeFlags.AlternateScreen),
            1000 => Known(TerminalModeFlags.MouseNormal),
            1002 => Known(TerminalModeFlags.MouseButtonEvent),
            1003 => Known(TerminalModeFlags.MouseAnyEvent),
            1004 => Known(TerminalModeFlags.FocusReporting),
            1006 => Known(TerminalModeFlags.MouseSgrExtended),
            1047 => Known(TerminalModeFlags.AlternateScreen),
            1048 => new DecModeResolution(TerminalModeFlags.None, true, true, true),
            1049 => new DecModeResolution(TerminalModeFlags.AlternateScreen, true, true, true),
            2004 => Known(TerminalModeFlags.BracketedPaste),
            2026 => Known(TerminalModeFlags.SynchronizedOutput),
            _ => default,
        };
    }

    public static bool TryResolveAnsiMode(int modeNumber, out TerminalModeFlags modeFlag)
    {
        switch (modeNumber)
        {
            case 4:
                modeFlag = TerminalModeFlags.InsertMode;
                return true;
            case 20:
                modeFlag = TerminalModeFlags.LineFeedNewLine;
                return true;
            default:
                modeFlag = TerminalModeFlags.None;
                return false;
        }
    }

    private static DecModeResolution Known(TerminalModeFlags flag)
    {
        return new DecModeResolution(flag, false, false, true);
    }
}
