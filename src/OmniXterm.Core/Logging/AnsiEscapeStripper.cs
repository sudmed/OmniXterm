using System.Text;

namespace OmniXterm.Core.Logging;

internal sealed class AnsiEscapeStripper
{
    private enum StripState
    {
        Ground = 0,
        Escape = 1,
        EscapeIntermediate = 2,
        Csi = 3,
        Osc = 4,
        OscEscape = 5,
        StringTerminated = 6,
        StringEscape = 7,
    }

    private StripState _state = StripState.Ground;

    public string Strip(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            ProcessChar(input[i], sb);
        }

        return sb.ToString();
    }

    public void Reset() => _state = StripState.Ground;

    private void ProcessChar(char ch, StringBuilder output)
    {
        switch (_state)
        {
            case StripState.Ground:
                ProcessGround(ch, output);
                break;
            case StripState.Escape:
                ProcessEscape(ch);
                break;
            case StripState.EscapeIntermediate:
                if (ch is < (char)0x20 or > (char)0x2F)
                {
                    _state = StripState.Ground;
                }

                break;
            case StripState.Csi:
                if (ch is >= (char)0x40 and <= (char)0x7E)
                {
                    _state = StripState.Ground;
                }
                else if (ch == '\x1b')
                {
                    _state = StripState.Escape;
                }

                break;
            case StripState.Osc:
                ProcessOsc(ch);
                break;
            case StripState.OscEscape:
                _state = ch == '\\' ? StripState.Ground : StripState.Osc;
                break;
            case StripState.StringTerminated:
                if (ch == '\x9c')
                {
                    _state = StripState.Ground;
                }
                else if (ch == '\x1b')
                {
                    _state = StripState.StringEscape;
                }

                break;
            case StripState.StringEscape:
                _state = ch == '\\' ? StripState.Ground : StripState.StringTerminated;
                break;
        }
    }

    private void ProcessGround(char ch, StringBuilder output)
    {
        if (ch == '\x1b')
        {
            _state = StripState.Escape;
            return;
        }

        if (ch == '\x9b')
        {
            _state = StripState.Csi;
            return;
        }

        if (ch == '\x9d')
        {
            _state = StripState.Osc;
            return;
        }

        if (ch is '\x90' or '\x98' or '\x9e' or '\x9f')
        {
            _state = StripState.StringTerminated;
            return;
        }

        if (ch is '\n' or '\t')
        {
            output.Append(ch);
            return;
        }

        if (ch < 0x20 || ch == 0x7F || (ch >= 0x80 && ch <= 0x9F))
        {
            return;
        }

        output.Append(ch);
    }

    private void ProcessEscape(char ch)
    {
        switch (ch)
        {
            case '[':
                _state = StripState.Csi;
                break;
            case ']':
                _state = StripState.Osc;
                break;
            case 'P':
            case 'X':
            case '^':
            case '_':
                _state = StripState.StringTerminated;
                break;
            case >= (char)0x20 and <= (char)0x2F:
                _state = StripState.EscapeIntermediate;
                break;
            default:
                _state = StripState.Ground;
                break;
        }
    }

    private void ProcessOsc(char ch)
    {
        if (ch is '\a' or '\x9c')
        {
            _state = StripState.Ground;
        }
        else if (ch == '\x1b')
        {
            _state = StripState.OscEscape;
        }
    }
}
