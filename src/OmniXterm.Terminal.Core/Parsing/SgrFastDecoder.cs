using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

internal static class SgrFastDecoder
{
    private enum ExtendedColorStatus : byte
    {
        Decoded = 0,
        TruncatedOrUnknown = 1,
        UnsupportedSyntax = 2,
    }

    public static bool TryApplyFastSemicolon(
        in TerminalCellStyle current,
        ReadOnlySpan<byte> paramSpan,
        out TerminalCellStyle result)
    {
        if (paramSpan.IsEmpty)
        {
            result = TerminalCellStyle.Default;
            return true;
        }

        uint fg = current.ForegroundRgba;
        uint bg = current.BackgroundRgba;
        CellAttributes attrs = current.Attributes;
        int pos = 0;
        int paramCount = 0;

        while (pos <= paramSpan.Length)
        {
            if (!TryReadInt(paramSpan, ref pos, ref paramCount, out int code))
            {
                result = default;
                return false;
            }

            if (code is 38 or 48)
            {
                ExtendedColorStatus status = TryReadExtendedColor(paramSpan, ref pos, ref paramCount, out uint rgba);
                if (status == ExtendedColorStatus.UnsupportedSyntax)
                {
                    result = default;
                    return false;
                }

                if (status == ExtendedColorStatus.TruncatedOrUnknown)
                {
                    break;
                }

                AssignExtendedColor(code, rgba, ref fg, ref bg);
                continue;
            }

            SgrStyleDecoder.ApplySingleCode(code, ref fg, ref bg, ref attrs);
        }

        result = new TerminalCellStyle(fg, bg, attrs);
        return true;
    }

    private static void AssignExtendedColor(int code, uint rgba, ref uint fg, ref uint bg)
    {
        if (code == 38)
        {
            fg = rgba;
        }
        else
        {
            bg = rgba;
        }
    }

    private static ExtendedColorStatus TryReadExtendedColor(
        ReadOnlySpan<byte> span,
        ref int pos,
        ref int paramCount,
        out uint rgba)
    {
        rgba = 0u;
        ExtendedColorStatus modeStatus = TryReadComponent(span, ref pos, ref paramCount, out int mode);
        if (modeStatus != ExtendedColorStatus.Decoded)
        {
            return modeStatus;
        }

        if (mode == 5)
        {
            ExtendedColorStatus idxStatus = TryReadComponent(span, ref pos, ref paramCount, out int idx);
            if (idxStatus != ExtendedColorStatus.Decoded)
            {
                return idxStatus;
            }

            rgba = AnsiColorPalette.Get256ColorRgba(idx);
            return ExtendedColorStatus.Decoded;
        }

        if (mode == 2)
        {
            return TryReadRgbColor(span, ref pos, ref paramCount, out rgba);
        }

        return IsRemainingSemicolonOnly(span, pos, paramCount)
            ? ExtendedColorStatus.TruncatedOrUnknown
            : ExtendedColorStatus.UnsupportedSyntax;
    }

    private static ExtendedColorStatus TryReadRgbColor(
        ReadOnlySpan<byte> span,
        ref int pos,
        ref int paramCount,
        out uint rgba)
    {
        rgba = 0u;
        ExtendedColorStatus status = TryReadComponent(span, ref pos, ref paramCount, out int r);
        if (status != ExtendedColorStatus.Decoded)
        {
            return status;
        }

        status = TryReadComponent(span, ref pos, ref paramCount, out int g);
        if (status != ExtendedColorStatus.Decoded)
        {
            return status;
        }

        status = TryReadComponent(span, ref pos, ref paramCount, out int b);
        if (status != ExtendedColorStatus.Decoded)
        {
            return status;
        }

        rgba = AnsiColorPalette.FromRgb(r, g, b);
        return ExtendedColorStatus.Decoded;
    }

    private static ExtendedColorStatus TryReadComponent(
        ReadOnlySpan<byte> span,
        ref int pos,
        ref int paramCount,
        out int value)
    {
        if (pos > span.Length)
        {
            value = 0;
            return ExtendedColorStatus.TruncatedOrUnknown;
        }

        return TryReadInt(span, ref pos, ref paramCount, out value)
            ? ExtendedColorStatus.Decoded
            : ExtendedColorStatus.UnsupportedSyntax;
    }

    private static bool IsRemainingSemicolonOnly(ReadOnlySpan<byte> span, int pos, int paramCount)
    {
        if (pos <= span.Length)
        {
            if (paramCount >= CsiParameterBuffer.MaxParameters)
            {
                return false;
            }

            paramCount++;
        }

        for (int i = pos; i < span.Length; i++)
        {
            byte b = span[i];
            if (b == (byte)';')
            {
                if (paramCount >= CsiParameterBuffer.MaxParameters)
                {
                    return false;
                }

                paramCount++;
                continue;
            }

            if ((uint)(b - '0') > 9)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadInt(ReadOnlySpan<byte> span, ref int pos, ref int paramCount, out int value)
    {
        if (paramCount >= CsiParameterBuffer.MaxParameters)
        {
            value = 0;
            return false;
        }

        paramCount++;
        int acc = 0;
        int i = pos;
        int len = span.Length;

        while (i < len)
        {
            byte b = span[i];
            uint d = (uint)(b - '0');
            if (d <= 9)
            {
                acc = (acc * 10) + (int)d;
                if (acc > CsiParameterBuffer.MaxParameterValue)
                {
                    acc = CsiParameterBuffer.MaxParameterValue;
                }

                i++;
                continue;
            }

            if (b == (byte)';')
            {
                pos = i + 1;
                value = acc;
                return true;
            }

            value = 0;
            return false;
        }

        pos = len + 1;
        value = acc;
        return true;
    }
}
