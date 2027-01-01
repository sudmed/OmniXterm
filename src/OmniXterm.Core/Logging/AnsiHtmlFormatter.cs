using System.Net;
using System.Text;

namespace OmniXterm.Core.Logging;

internal sealed class AnsiHtmlFormatter
{
    private const int MaxCsiParamLength = 256;

    private enum ParseState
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

    private readonly AnsiHtmlSgrState _sgr = new();
    private readonly StringBuilder _csiParams = new();
    private readonly StringBuilder _textRun = new();
    private ParseState _state = ParseState.Ground;

    public static string BuildDocumentHeader(string title)
    {
        string safeTitle = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? "Session" : title);
        return
            "<!DOCTYPE html>\n" +
            "<html lang=\"en\">\n" +
            "<head>\n" +
            "<meta charset=\"utf-8\">\n" +
            $"<title>OmniXterm Session Log - {safeTitle}</title>\n" +
            "<style>\n" +
            "body{background:#1e1e1e;color:#d4d4d4;font-family:Consolas,\"Cascadia Code\",monospace;font-size:13px;margin:16px;}\n" +
            "pre{margin:0;white-space:pre-wrap;word-break:break-word;}\n" +
            "</style>\n" +
            "</head>\n" +
            "<body><pre>";
    }

    public static string DocumentFooter => "</pre></body>\n</html>\n";

    public string FormatChunk(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var output = new StringBuilder(input.Length + 32);
        for (int i = 0; i < input.Length; i++)
        {
            ProcessChar(input[i], output);
        }

        FlushTextRun(output);
        return output.ToString();
    }

    private void ProcessChar(char ch, StringBuilder output)
    {
        switch (_state)
        {
            case ParseState.Ground:
                ProcessGround(ch, output);
                break;
            case ParseState.Escape:
                ProcessEscape(ch);
                break;
            case ParseState.EscapeIntermediate:
                if (ch is < (char)0x20 or > (char)0x2F)
                {
                    _state = ParseState.Ground;
                }

                break;
            case ParseState.Csi:
                ProcessCsi(ch, output);
                break;
            case ParseState.Osc:
                ProcessOsc(ch);
                break;
            case ParseState.OscEscape:
                _state = ch == '\\' ? ParseState.Ground : ParseState.Osc;
                break;
            case ParseState.StringTerminated:
                if (ch == '\x9c')
                {
                    _state = ParseState.Ground;
                }
                else if (ch == '\x1b')
                {
                    _state = ParseState.StringEscape;
                }

                break;
            case ParseState.StringEscape:
                _state = ch == '\\' ? ParseState.Ground : ParseState.StringTerminated;
                break;
        }
    }

    private void ProcessGround(char ch, StringBuilder output)
    {
        if (ch == '\x1b')
        {
            FlushTextRun(output);
            _state = ParseState.Escape;
            return;
        }

        if (ch == '\x9b')
        {
            FlushTextRun(output);
            _csiParams.Clear();
            _state = ParseState.Csi;
            return;
        }

        if (ch == '\x9d')
        {
            FlushTextRun(output);
            _state = ParseState.Osc;
            return;
        }

        if (ch is '\x90' or '\x98' or '\x9e' or '\x9f')
        {
            FlushTextRun(output);
            _state = ParseState.StringTerminated;
            return;
        }

        if (ch is '\n' or '\t')
        {
            _textRun.Append(ch);
            return;
        }

        if (ch < 0x20 || ch == 0x7F || (ch >= 0x80 && ch <= 0x9F))
        {
            return;
        }

        _textRun.Append(ch);
    }

    private void ProcessEscape(char ch)
    {
        switch (ch)
        {
            case '[':
                _csiParams.Clear();
                _state = ParseState.Csi;
                break;
            case ']':
                _state = ParseState.Osc;
                break;
            case 'P':
            case 'X':
            case '^':
            case '_':
                _state = ParseState.StringTerminated;
                break;
            case >= (char)0x20 and <= (char)0x2F:
                _state = ParseState.EscapeIntermediate;
                break;
            default:
                _state = ParseState.Ground;
                break;
        }
    }

    private void ProcessCsi(char ch, StringBuilder output)
    {
        if (ch is >= (char)0x40 and <= (char)0x7E)
        {
            if (ch == 'm')
            {
                FlushTextRun(output);
                _sgr.Apply(_csiParams.ToString());
            }

            _csiParams.Clear();
            _state = ParseState.Ground;
            return;
        }

        if (ch == '\x1b')
        {
            _csiParams.Clear();
            _state = ParseState.Escape;
            return;
        }

        if (_csiParams.Length < MaxCsiParamLength)
        {
            _csiParams.Append(ch);
        }
    }

    private void ProcessOsc(char ch)
    {
        if (ch is '\a' or '\x9c')
        {
            _state = ParseState.Ground;
        }
        else if (ch == '\x1b')
        {
            _state = ParseState.OscEscape;
        }
    }

    private void FlushTextRun(StringBuilder output)
    {
        if (_textRun.Length == 0)
        {
            return;
        }

        string encoded = WebUtility.HtmlEncode(_textRun.ToString());
        _textRun.Clear();

        string? style = _sgr.BuildInlineStyle();
        if (string.IsNullOrEmpty(style))
        {
            output.Append(encoded);
            return;
        }

        output.Append("<span style=\"");
        output.Append(style);
        output.Append("\">");
        output.Append(encoded);
        output.Append("</span>");
    }
}
