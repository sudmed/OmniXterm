using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

internal interface IEscCallbackTarget
{
    ITerminalCommandSink? Sink { get; }

    void DesignateCharset(int slot, CharsetDesignation designation);

    void SaveParserState();

    void RestoreParserState();

    void FullReset();
}

internal static class EscDispatcher
{
    public static void Dispatch(byte finalByte, CsiParameterBuffer parameters, IEscCallbackTarget target)
    {
        if (parameters.HasOverflowedIntermediates)
        {
            return;
        }

        if (parameters.IntermediateCount == 0 && parameters.PrivateMarker == 0)
        {
            DispatchNoIntermediate(finalByte, target);
            return;
        }

        if (parameters.IntermediateCount == 1 && parameters.PrivateMarker == 0)
        {
            DispatchCharset(parameters.FirstIntermediate, finalByte, target);
        }
    }

    private static void DispatchNoIntermediate(byte finalByte, IEscCallbackTarget target)
    {
        switch (finalByte)
        {
            case (byte)'7':
                target.SaveParserState();
                target.Sink?.SaveCursor();
                break;
            case (byte)'8':
                target.RestoreParserState();
                target.Sink?.RestoreCursor();
                break;
            case (byte)'D':
                target.Sink?.ExecuteControl(VtControlBytes.Ind);
                break;
            case (byte)'E':
                target.Sink?.ExecuteControl(VtControlBytes.Nel);
                break;
            case (byte)'H':
                target.Sink?.ExecuteControl(VtControlBytes.Hts);
                break;
            case (byte)'M':
                target.Sink?.ExecuteControl(VtControlBytes.Ri);
                break;
            case (byte)'c':
                target.FullReset();
                break;
        }
    }

    private static void DispatchCharset(byte intermediate, byte finalByte, IEscCallbackTarget target)
    {
        int slot = intermediate switch
        {
            (byte)'(' => 0,
            (byte)')' => 1,
            _ => -1,
        };

        if (slot < 0)
        {
            return;
        }

        CharsetDesignation designation = finalByte == (byte)'0'
            ? CharsetDesignation.DecSpecialGraphics
            : CharsetDesignation.Ascii;
        target.DesignateCharset(slot, designation);
    }
}
