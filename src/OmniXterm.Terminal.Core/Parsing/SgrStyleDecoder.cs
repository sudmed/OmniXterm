using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public static class SgrStyleDecoder
{
    public static TerminalCellStyle Apply(in TerminalCellStyle current, CsiParameterBuffer parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        parameters.FinalizeParameters();

        int count = parameters.ParameterCount;
        if (count == 0)
        {
            return TerminalCellStyle.Default;
        }

        uint fg = current.ForegroundRgba;
        uint bg = current.BackgroundRgba;
        CellAttributes attrs = current.Attributes;

        for (int i = 0; i < count; i++)
        {
            int code = parameters.GetParamOrDefault(i, 0);
            if (code is 38 or 48)
            {
                if (TryDecodeExtendedColor(parameters, ref i, out uint rgba))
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

                continue;
            }

            if (code == 4 && parameters.GetSubParamCount(i) > 1)
            {
                attrs = ApplyUnderlineSubParam(attrs, parameters.GetSubParam(i, 1, 1));
                continue;
            }

            ApplySingleCode(code, ref fg, ref bg, ref attrs);
        }

        return new TerminalCellStyle(fg, bg, attrs);
    }

    public static TerminalCellStyle Apply(in TerminalCellStyle current, ReadOnlySpan<int> parameters)
    {
        if (parameters.IsEmpty)
        {
            return TerminalCellStyle.Default;
        }

        uint fg = current.ForegroundRgba;
        uint bg = current.BackgroundRgba;
        CellAttributes attrs = current.Attributes;

        for (int i = 0; i < parameters.Length; i++)
        {
            int code = parameters[i];
            if (code is 38 or 48)
            {
                if (TryDecodeExtendedColorSpan(parameters, ref i, out uint rgba))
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

                continue;
            }

            ApplySingleCode(code, ref fg, ref bg, ref attrs);
        }

        return new TerminalCellStyle(fg, bg, attrs);
    }

    internal static void ApplySingleCode(
        int code,
        ref uint fg,
        ref uint bg,
        ref CellAttributes attrs)
    {
        if (code == 0)
        {
            fg = 0u;
            bg = 0u;
            attrs = CellAttributes.None;
            return;
        }

        if (code is >= 30 and <= 37)
        {
            fg = AnsiColorPalette.GetAnsi16Rgba(code - 30);
            return;
        }

        if (code is >= 40 and <= 47)
        {
            bg = AnsiColorPalette.GetAnsi16Rgba(code - 40);
            return;
        }

        if (code is >= 90 and <= 97)
        {
            fg = AnsiColorPalette.GetAnsi16Rgba(code - 90 + 8);
            return;
        }

        if (code is >= 100 and <= 107)
        {
            bg = AnsiColorPalette.GetAnsi16Rgba(code - 100 + 8);
            return;
        }

        ApplyAttributeCode(code, ref fg, ref bg, ref attrs);
    }

    private static void ApplyAttributeCode(
        int code,
        ref uint fg,
        ref uint bg,
        ref CellAttributes attrs)
    {
        switch (code)
        {
            case 1: attrs |= CellAttributes.Bold; break;
            case 2: attrs |= CellAttributes.Dim; break;
            case 3: attrs |= CellAttributes.Italic; break;
            case 4: attrs = (attrs & ~CellAttributes.DoubleUnderline) | CellAttributes.Underline; break;
            case 5:
            case 6: attrs |= CellAttributes.Blink; break;
            case 7: attrs |= CellAttributes.Inverse; break;
            case 8: attrs |= CellAttributes.Hidden; break;
            case 9: attrs |= CellAttributes.Strikethrough; break;
            case 21: attrs = (attrs & ~CellAttributes.Underline) | CellAttributes.DoubleUnderline; break;
            case 22: attrs &= ~(CellAttributes.Bold | CellAttributes.Dim); break;
            case 23: attrs &= ~CellAttributes.Italic; break;
            case 24: attrs &= ~(CellAttributes.Underline | CellAttributes.DoubleUnderline); break;
            case 25: attrs &= ~CellAttributes.Blink; break;
            case 27: attrs &= ~CellAttributes.Inverse; break;
            case 28: attrs &= ~CellAttributes.Hidden; break;
            case 29: attrs &= ~CellAttributes.Strikethrough; break;
            case 39: fg = 0u; break;
            case 49: bg = 0u; break;
        }
    }

    private static CellAttributes ApplyUnderlineSubParam(CellAttributes attrs, int style)
    {
        return style switch
        {
            0 => attrs & ~(CellAttributes.Underline | CellAttributes.DoubleUnderline),
            2 => (attrs & ~CellAttributes.Underline) | CellAttributes.DoubleUnderline,
            1 or 3 or 4 or 5 => (attrs & ~CellAttributes.DoubleUnderline) | CellAttributes.Underline,
            _ => attrs,
        };
    }

    private static bool TryDecodeExtendedColor(
        CsiParameterBuffer parameters,
        ref int index,
        out uint rgba)
    {
        int subCount = parameters.GetSubParamCount(index);
        if (subCount > 1)
        {
            return TryDecodeColonColor(parameters, index, subCount, out rgba);
        }

        int count = parameters.ParameterCount;
        if (index + 1 >= count)
        {
            rgba = 0u;
            index = count - 1;
            return false;
        }

        int mode = parameters.GetParamOrDefault(index + 1, -1);
        if (mode == 5 && index + 2 < count)
        {
            int paletteIndex = parameters.GetParamOrDefault(index + 2, 0);
            rgba = AnsiColorPalette.Get256ColorRgba(paletteIndex);
            index += 2;
            return true;
        }

        if (mode == 2 && index + 4 < count)
        {
            int r = parameters.GetParamOrDefault(index + 2, 0);
            int g = parameters.GetParamOrDefault(index + 3, 0);
            int b = parameters.GetParamOrDefault(index + 4, 0);
            rgba = AnsiColorPalette.FromRgb(r, g, b);
            index += 4;
            return true;
        }

        rgba = 0u;
        index = count - 1;
        return false;
    }

    private static bool TryDecodeColonColor(
        CsiParameterBuffer parameters,
        int index,
        int subCount,
        out uint rgba)
    {
        int mode = parameters.GetSubParam(index, 1, -1);
        if (mode == 5 && subCount >= 3)
        {
            int paletteIndex = parameters.GetSubParam(index, 2, 0);
            rgba = AnsiColorPalette.Get256ColorRgba(paletteIndex);
            return true;
        }

        if (mode == 2 && subCount >= 6)
        {
            int r = parameters.GetSubParam(index, 3, 0);
            int g = parameters.GetSubParam(index, 4, 0);
            int b = parameters.GetSubParam(index, 5, 0);
            rgba = AnsiColorPalette.FromRgb(r, g, b);
            return true;
        }

        if (mode == 2 && subCount == 5)
        {
            int r = parameters.GetSubParam(index, 2, 0);
            int g = parameters.GetSubParam(index, 3, 0);
            int b = parameters.GetSubParam(index, 4, 0);
            rgba = AnsiColorPalette.FromRgb(r, g, b);
            return true;
        }

        rgba = 0u;
        return false;
    }

    private static bool TryDecodeExtendedColorSpan(
        ReadOnlySpan<int> parameters,
        ref int index,
        out uint rgba)
    {
        if (index + 1 >= parameters.Length)
        {
            rgba = 0u;
            index = parameters.Length - 1;
            return false;
        }

        int mode = parameters[index + 1];
        if (mode == 5 && index + 2 < parameters.Length)
        {
            rgba = AnsiColorPalette.Get256ColorRgba(parameters[index + 2]);
            index += 2;
            return true;
        }

        if (mode == 2 && index + 4 < parameters.Length)
        {
            rgba = AnsiColorPalette.FromRgb(
                parameters[index + 2],
                parameters[index + 3],
                parameters[index + 4]);
            index += 4;
            return true;
        }

        rgba = 0u;
        index = parameters.Length - 1;
        return false;
    }
}
