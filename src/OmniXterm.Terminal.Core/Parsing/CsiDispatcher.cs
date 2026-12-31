using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

internal interface ICsiCallbackTarget
{
    ITerminalCommandSink? Sink { get; }

    void ApplySgr(CsiParameterBuffer parameters);

    void SetDecPrivateMode(int modeNumber, bool enabled);

    void SetAnsiMode(int modeNumber, bool enabled);

    void EmitResponse(ReadOnlyMemory<byte> response);
}

internal static class CsiDispatcher
{
    private static readonly ReadOnlyMemory<byte> s_deviceStatusOk = "\x1b[0n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> s_primaryDeviceAttributes = "\x1b[?62;4c"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> s_secondaryDeviceAttributes = "\x1b[>0;10;1c"u8.ToArray();

    public static void Dispatch(byte finalByte, CsiParameterBuffer parameters, ICsiCallbackTarget target)
    {
        if (parameters.HasOverflowedIntermediates)
        {
            return;
        }

        parameters.FinalizeParameters();

        byte marker = parameters.PrivateMarker;
        byte intermediateCount = parameters.IntermediateCount;

        if (marker == 0 && intermediateCount == 0)
        {
            DispatchStandard(finalByte, parameters, target);
            return;
        }

        if (marker == (byte)'?' && intermediateCount == 0)
        {
            DispatchDecPrivate(finalByte, parameters, target);
            return;
        }

        if (marker == 0 && intermediateCount == 1 && parameters.FirstIntermediate == (byte)' ')
        {
            DispatchSpaceIntermediate(finalByte, parameters, target);
            return;
        }

        if (marker == (byte)'>' && intermediateCount == 0 && finalByte == (byte)'c')
        {
            target.EmitResponse(s_secondaryDeviceAttributes);
        }
    }

    private static void DispatchStandard(
        byte finalByte,
        CsiParameterBuffer parameters,
        ICsiCallbackTarget target)
    {
        ITerminalCommandSink? sink = target.Sink;
        switch (finalByte)
        {
            case (byte)'m':
                target.ApplySgr(parameters);
                break;
            case (byte)'A':
                sink?.MoveCursorRelative(0, -parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'B':
                sink?.MoveCursorRelative(0, parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'C':
                sink?.MoveCursorRelative(parameters.GetParamOrDefaultPositive(0, 1), 0);
                break;
            case (byte)'D':
                sink?.MoveCursorRelative(-parameters.GetParamOrDefaultPositive(0, 1), 0);
                break;
            case (byte)'E':
                sink?.ExecuteControl(VtControlBytes.Cr);
                sink?.MoveCursorRelative(0, parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'F':
                sink?.ExecuteControl(VtControlBytes.Cr);
                sink?.MoveCursorRelative(0, -parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'G':
            case (byte)'`':
                sink?.SetCursorPosition(parameters.GetParamOrDefaultPositive(0, 1) - 1, -1);
                break;
            case (byte)'d':
                sink?.SetCursorPosition(-1, parameters.GetParamOrDefaultPositive(0, 1) - 1);
                break;
            case (byte)'H':
            case (byte)'f':
                int row = parameters.GetParamOrDefaultPositive(0, 1) - 1;
                int col = parameters.GetParamOrDefaultPositive(1, 1) - 1;
                sink?.SetCursorPosition(col, row);
                break;
            default:
                DispatchStandardSecondary(finalByte, parameters, target);
                break;
        }
    }

    private static void DispatchStandardSecondary(
        byte finalByte,
        CsiParameterBuffer parameters,
        ICsiCallbackTarget target)
    {
        ITerminalCommandSink? sink = target.Sink;
        switch (finalByte)
        {
            case (byte)'J':
                sink?.EraseDisplay(ToEraseDisplayMode(parameters.GetParamOrDefault(0, 0)));
                break;
            case (byte)'K':
                sink?.EraseLine(ToEraseLineMode(parameters.GetParamOrDefault(0, 0)));
                break;
            case (byte)'X':
                sink?.EraseCharacters(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'L':
                sink?.InsertLines(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'M':
                sink?.DeleteLines(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'@':
                sink?.InsertCharacters(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'P':
                sink?.DeleteCharacters(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'S':
                sink?.ScrollUp(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'T':
                sink?.ScrollDown(parameters.GetParamOrDefaultPositive(0, 1));
                break;
            case (byte)'r':
                int top = parameters.GetParamOrDefaultPositive(0, 1) - 1;
                int rawBottom = parameters.GetParamOrDefault(1, 0);
                int bottom = rawBottom <= 0 ? -1 : rawBottom - 1;
                sink?.SetScrollRegion(top, bottom);
                break;
            default:
                DispatchStandardModesAndQueries(finalByte, parameters, target);
                break;
        }
    }

    private static void DispatchStandardModesAndQueries(
        byte finalByte,
        CsiParameterBuffer parameters,
        ICsiCallbackTarget target)
    {
        switch (finalByte)
        {
            case (byte)'s':
                if (parameters.ParameterCount == 0)
                {
                    target.Sink?.SaveCursor();
                }

                break;
            case (byte)'u':
                target.Sink?.RestoreCursor();
                break;
            case (byte)'h':
            case (byte)'l':
                bool enabled = finalByte == (byte)'h';
                for (int i = 0; i < parameters.ParameterCount; i++)
                {
                    target.SetAnsiMode(parameters.GetParamOrDefault(i, 0), enabled);
                }

                break;
            case (byte)'n':
                if (parameters.GetParamOrDefault(0, 0) == 5)
                {
                    target.EmitResponse(s_deviceStatusOk);
                }

                break;
            case (byte)'c':
                if (parameters.GetParamOrDefault(0, 0) == 0)
                {
                    target.EmitResponse(s_primaryDeviceAttributes);
                }

                break;
        }
    }

    private static void DispatchDecPrivate(
        byte finalByte,
        CsiParameterBuffer parameters,
        ICsiCallbackTarget target)
    {
        if (finalByte is not ((byte)'h' or (byte)'l'))
        {
            return;
        }

        bool enabled = finalByte == (byte)'h';
        for (int i = 0; i < parameters.ParameterCount; i++)
        {
            target.SetDecPrivateMode(parameters.GetParamOrDefault(i, 0), enabled);
        }
    }

    private static void DispatchSpaceIntermediate(
        byte finalByte,
        CsiParameterBuffer parameters,
        ICsiCallbackTarget target)
    {
        if (finalByte != (byte)'q')
        {
            return;
        }

        int raw = parameters.GetParamOrDefault(0, 0);
        CursorStyle style = raw is >= 0 and <= 6 ? (CursorStyle)raw : CursorStyle.Default;
        target.Sink?.SetCursorStyle(style);
    }

    private static EraseMode ToEraseDisplayMode(int param)
    {
        return param switch
        {
            1 => EraseMode.ToBeginning,
            2 => EraseMode.Entire,
            3 => EraseMode.EntireAndScrollback,
            _ => EraseMode.ToEnd,
        };
    }

    private static EraseMode ToEraseLineMode(int param)
    {
        return param switch
        {
            1 => EraseMode.ToBeginning,
            2 => EraseMode.Entire,
            _ => EraseMode.ToEnd,
        };
    }
}
