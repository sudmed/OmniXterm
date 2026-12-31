using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public sealed partial class VtTerminalParser
{
    private int ConsumeGroundAsciiRun(ReadOnlySpan<byte> data, int start)
    {
        ReadOnlySpan<byte> remaining = data.Slice(start);
        int runLen = remaining.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E);
        if (runLen < 0)
        {
            runLen = remaining.Length;
        }

        if (runLen == 0)
        {
            return start;
        }

        if (_asciiRunSink is not null)
        {
            _asciiRunSink.PutAsciiRun(remaining.Slice(0, runLen));
            return start + runLen;
        }

        ITerminalCommandSink? sink = _sink;
        if (sink is not null)
        {
            ReadOnlySpan<byte> run = remaining.Slice(0, runLen);
            for (int i = 0; i < run.Length; i++)
            {
                sink.PutRune(run[i], 1);
            }
        }

        return start + runLen;
    }

    private int ConsumeCsiParamRun(ReadOnlySpan<byte> data, int start)
    {
        int i = start;
        int len = data.Length;
        CsiParameterBuffer parameters = _params;

        while (i < len)
        {
            byte b = data[i];
            if ((uint)(b - 0x30) > 0x0B)
            {
                break;
            }

            parameters.PushParamByte(b);
            i++;
        }

        return i;
    }

    private int ConsumeOscAsciiRun(ReadOnlySpan<byte> data, int start)
    {
        ReadOnlySpan<byte> remaining = data.Slice(start);
        int runLen = remaining.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E);
        if (runLen < 0)
        {
            runLen = remaining.Length;
        }

        if (runLen > 0)
        {
            _osc.PutAsciiRun(remaining.Slice(0, runLen));
        }

        return start + runLen;
    }

    private bool TryConsumeFastCsi(ReadOnlySpan<byte> data, ref int index)
    {
        int pos = index + 1;
        if (pos >= data.Length || data[pos] != (byte)'[')
        {
            return false;
        }

        pos++;
        if (pos >= data.Length)
        {
            return false;
        }

        if (TryConsumeFastSgrReset(data, pos, ref index))
        {
            return true;
        }

        if (!TryScanFastCsi(data, pos, out byte marker, out ReadOnlySpan<byte> paramSpan, out byte finalByte, out int nextIndex))
        {
            return false;
        }

        if (finalByte == (byte)'m' && marker == 0 && TryApplyFastSgr(paramSpan))
        {
            index = nextIndex;
            return true;
        }

        if (!_params.TryLoadFast(paramSpan, marker))
        {
            return false;
        }

        index = nextIndex;
        CsiDispatcher.Dispatch(finalByte, _params, this);
        return true;
    }

    private static bool TryScanFastCsi(
        ReadOnlySpan<byte> data,
        int pos,
        out byte marker,
        out ReadOnlySpan<byte> paramSpan,
        out byte finalByte,
        out int nextIndex)
    {
        marker = 0;
        byte first = data[pos];
        if ((uint)(first - 0x3C) <= 3)
        {
            marker = first;
            pos++;
        }

        int paramStart = pos;
        while (pos < data.Length && (uint)(data[pos] - 0x30) <= 0x0B)
        {
            pos++;
        }

        if (pos >= data.Length || (uint)(data[pos] - 0x40) > 0x3E)
        {
            paramSpan = default;
            finalByte = 0;
            nextIndex = 0;
            return false;
        }

        paramSpan = data.Slice(paramStart, pos - paramStart);
        finalByte = data[pos];
        nextIndex = pos + 1;
        return true;
    }

    private bool TryApplyFastSgr(ReadOnlySpan<byte> paramSpan)
    {
        if (!SgrFastDecoder.TryApplyFastSemicolon(in _currentStyle, paramSpan, out TerminalCellStyle nextStyle))
        {
            return false;
        }

        if (_activeHyperlink is not null)
        {
            nextStyle = nextStyle with { Attributes = nextStyle.Attributes | CellAttributes.Hyperlink };
        }

        _currentStyle = nextStyle;
        _sink?.SetStyle(in _currentStyle);
        return true;
    }

    private bool TryConsumeFastSgrReset(ReadOnlySpan<byte> data, int pos, ref int index)
    {
        if (_activeHyperlink is not null)
        {
            return false;
        }

        byte b = data[pos];
        if (b == (byte)'m')
        {
            index = pos + 1;
            _currentStyle = TerminalCellStyle.Default;
            _sink?.SetStyle(in _currentStyle);
            return true;
        }

        if (b == (byte)'0' && pos + 1 < data.Length && data[pos + 1] == (byte)'m')
        {
            index = pos + 2;
            _currentStyle = TerminalCellStyle.Default;
            _sink?.SetStyle(in _currentStyle);
            return true;
        }

        return false;
    }
}
