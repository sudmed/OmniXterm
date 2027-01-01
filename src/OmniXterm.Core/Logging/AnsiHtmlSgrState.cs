using System.Globalization;
using System.Text;

namespace OmniXterm.Core.Logging;

internal sealed class AnsiHtmlSgrState
{
    private static readonly string[] StandardPalette =
    [
        "#0C0C0C", "#C50F1F", "#13A10E", "#C19C00",
        "#0037DA", "#881798", "#3A96DD", "#CCCCCC",
        "#767676", "#E74856", "#16C60C", "#F9F1A5",
        "#3B78FF", "#B4009E", "#61D6D6", "#F2F2F2",
    ];

    private string? _fgHex;
    private string? _bgHex;
    private bool _bold;
    private bool _dim;
    private bool _italic;
    private bool _underline;
    private bool _strikethrough;
    private bool _inverse;

    public string? BuildInlineStyle()
    {
        string? fg = _inverse ? (_bgHex ?? "#1E1E1E") : _fgHex;
        string? bg = _inverse ? (_fgHex ?? "#D4D4D4") : _bgHex;

        if (fg is null && bg is null && !_bold && !_dim && !_italic && !_underline && !_strikethrough)
        {
            return null;
        }

        var sb = new StringBuilder(64);
        if (fg is not null)
        {
            sb.Append("color:").Append(fg).Append(';');
        }

        if (bg is not null)
        {
            sb.Append("background-color:").Append(bg).Append(';');
        }

        if (_bold)
        {
            sb.Append("font-weight:bold;");
        }

        if (_dim)
        {
            sb.Append("opacity:0.75;");
        }

        if (_italic)
        {
            sb.Append("font-style:italic;");
        }

        AppendTextDecoration(sb);
        return sb.ToString();
    }

    public void Apply(string rawParams)
    {
        if (string.IsNullOrEmpty(rawParams))
        {
            Reset();
            return;
        }

        string[] parts = rawParams.Split(';');
        int[] codes = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            codes[i] = int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : 0;
        }

        for (int i = 0; i < codes.Length; i++)
        {
            ApplyCode(codes, ref i);
        }
    }

    private void ApplyCode(int[] codes, ref int index)
    {
        int code = codes[index];
        switch (code)
        {
            case 0: Reset(); break;
            case 1: _bold = true; break;
            case 2: _dim = true; break;
            case 3: _italic = true; break;
            case 4: _underline = true; break;
            case 7: _inverse = true; break;
            case 9: _strikethrough = true; break;
            case 22: _bold = false; _dim = false; break;
            case 23: _italic = false; break;
            case 24: _underline = false; break;
            case 27: _inverse = false; break;
            case 29: _strikethrough = false; break;
            case >= 30 and <= 37: _fgHex = StandardPalette[code - 30]; break;
            case 38: _fgHex = TryParseExtendedColor(codes, ref index) ?? _fgHex; break;
            case 39: _fgHex = null; break;
            case >= 40 and <= 47: _bgHex = StandardPalette[code - 40]; break;
            case 48: _bgHex = TryParseExtendedColor(codes, ref index) ?? _bgHex; break;
            case 49: _bgHex = null; break;
            case >= 90 and <= 97: _fgHex = StandardPalette[code - 90 + 8]; break;
            case >= 100 and <= 107: _bgHex = StandardPalette[code - 100 + 8]; break;
        }
    }

    private void AppendTextDecoration(StringBuilder sb)
    {
        if (_underline && _strikethrough)
        {
            sb.Append("text-decoration:underline line-through;");
        }
        else if (_underline)
        {
            sb.Append("text-decoration:underline;");
        }
        else if (_strikethrough)
        {
            sb.Append("text-decoration:line-through;");
        }
    }

    private void Reset()
    {
        _fgHex = null;
        _bgHex = null;
        _bold = false;
        _dim = false;
        _italic = false;
        _underline = false;
        _strikethrough = false;
        _inverse = false;
    }

    private static string? TryParseExtendedColor(int[] codes, ref int index)
    {
        if (index + 2 < codes.Length && codes[index + 1] == 5)
        {
            int paletteIndex = Math.Clamp(codes[index + 2], 0, 255);
            index += 2;
            return Resolve256ColorHex(paletteIndex);
        }

        if (index + 4 < codes.Length && codes[index + 1] == 2)
        {
            int r = Math.Clamp(codes[index + 2], 0, 255);
            int g = Math.Clamp(codes[index + 3], 0, 255);
            int b = Math.Clamp(codes[index + 4], 0, 255);
            index += 4;
            return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
        }

        return null;
    }

    private static string Resolve256ColorHex(int index)
    {
        if (index < 16)
        {
            return StandardPalette[index];
        }

        if (index >= 232)
        {
            int gray = 8 + ((index - 232) * 10);
            return string.Create(CultureInfo.InvariantCulture, $"#{gray:X2}{gray:X2}{gray:X2}");
        }

        int cube = index - 16;
        int r = CubeChannel(cube / 36);
        int g = CubeChannel((cube / 6) % 6);
        int b = CubeChannel(cube % 6);
        return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
    }

    private static int CubeChannel(int level) => level == 0 ? 0 : 55 + (level * 40);
}
