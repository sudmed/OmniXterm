using System.Text;

namespace OmniXterm.Core.Logging;

internal sealed class PlainSessionLineBuffer
{
    private const int MaxVirtualColumn = 4_096;
    private const int HighWaterMarkChars = 16_384;
    private const int OverlapChars = 512;
    private const int MaxCsiParamLength = 64;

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

    private readonly SessionLogSecretRedactor? _redactor;
    private readonly List<char> _lineChars = new(256);
    private readonly StringBuilder _csiParams = new(16);
    private ParseState _state = ParseState.Ground;
    private int _cursorCol;

    public PlainSessionLineBuffer(SessionLogSecretRedactor? redactor)
    {
        _redactor = redactor;
    }

    public bool HasPendingLine => _lineChars.Count > 0;

    public void Process(StringBuilder rawInput, StringBuilder completedOutput)
    {
        if (rawInput.Length == 0)
        {
            return;
        }

        string text = rawInput.ToString();
        rawInput.Clear();

        for (int i = 0; i < text.Length; i++)
        {
            ProcessChar(text[i], completedOutput);
            if (_lineChars.Count >= HighWaterMarkChars)
            {
                FlushHighWaterPrefix(completedOutput);
            }
        }
    }

    public void FlushCurrentLine(StringBuilder completedOutput, bool appendNewLine)
    {
        if (_lineChars.Count > 0)
        {
            for (int i = 0; i < _lineChars.Count; i++)
            {
                completedOutput.Append(_lineChars[i]);
            }

            _lineChars.Clear();
        }

        if (appendNewLine)
        {
            completedOutput.Append('\n');
        }

        _cursorCol = 0;
    }

    public void Clear()
    {
        for (int i = 0; i < _lineChars.Count; i++)
        {
            _lineChars[i] = '\0';
        }

        _lineChars.Clear();
        _csiParams.Clear();
        _cursorCol = 0;
        _state = ParseState.Ground;
    }

    private void ProcessChar(char ch, StringBuilder completedOutput)
    {
        switch (_state)
        {
            case ParseState.Ground:
                ProcessGround(ch, completedOutput);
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
                ProcessCsi(ch);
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

    private void ProcessGround(char ch, StringBuilder completedOutput)
    {
        switch (ch)
        {
            case '\x1b':
                _state = ParseState.Escape;
                return;
            case '\x9b':
                _csiParams.Clear();
                _state = ParseState.Csi;
                return;
            case '\x9d':
                _state = ParseState.Osc;
                return;
            case '\x90':
            case '\x98':
            case '\x9e':
            case '\x9f':
                _state = ParseState.StringTerminated;
                return;
            case '\r':
                _cursorCol = 0;
                return;
            case '\b':
                if (_cursorCol > 0)
                {
                    _cursorCol--;
                }

                return;
            case '\n':
                FlushCurrentLine(completedOutput, appendNewLine: true);
                return;
            case '\t':
                WriteCharAtCursor('\t');
                return;
        }

        if (ch < 0x20 || ch == 0x7F || (ch >= 0x80 && ch <= 0x9F))
        {
            return;
        }

        WriteCharAtCursor(ch);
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

    private void ProcessCsi(char ch)
    {
        if (ch == '\x1b')
        {
            _csiParams.Clear();
            _state = ParseState.Escape;
            return;
        }

        if (ch is >= (char)0x40 and <= (char)0x7E)
        {
            ExecuteCsi(ch, _csiParams.ToString());
            _csiParams.Clear();
            _state = ParseState.Ground;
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

    private void ExecuteCsi(char finalByte, string rawParams)
    {
        if (rawParams.Length > 0 && rawParams[0] is '?' or '>' or '<' or '=')
        {
            return;
        }

        switch (finalByte)
        {
            case 'G': // CHA - Cursor Horizontal Absolute (1-based)
                {
                    int colOneBased = ParseFirstParam(rawParams, defaultValue: 1);
                    _cursorCol = Math.Clamp(Math.Max(1, colOneBased) - 1, 0, MaxVirtualColumn);
                    break;
                }

            case 'K': // EL - Erase in Line (0=to end, 1=to start, 2=entire line)
                {
                    int mode = ParseFirstParam(rawParams, defaultValue: 0);
                    ApplyEraseInLine(mode);
                    break;
                }

            case 'C': // CUF - Cursor Forward
                {
                    int delta = Math.Max(1, ParseFirstParam(rawParams, defaultValue: 1));
                    _cursorCol = Math.Clamp(_cursorCol + delta, 0, MaxVirtualColumn);
                    break;
                }

            case 'D': // CUB - Cursor Backward
                {
                    int delta = Math.Max(1, ParseFirstParam(rawParams, defaultValue: 1));
                    _cursorCol = Math.Max(0, _cursorCol - delta);
                    break;
                }

            case 'P': // DCH - Delete Character
                {
                    int count = Math.Max(1, ParseFirstParam(rawParams, defaultValue: 1));
                    if (_cursorCol < _lineChars.Count)
                    {
                        int remove = Math.Min(count, _lineChars.Count - _cursorCol);
                        _lineChars.RemoveRange(_cursorCol, remove);
                    }

                    break;
                }

            case 'X': // ECH - Erase Character
                {
                    int count = Math.Max(1, ParseFirstParam(rawParams, defaultValue: 1));
                    int limit = Math.Min(_lineChars.Count, _cursorCol + count);
                    for (int i = _cursorCol; i < limit; i++)
                    {
                        _lineChars[i] = ' ';
                    }

                    break;
                }
        }
    }

    private void ApplyEraseInLine(int mode)
    {
        switch (mode)
        {
            case 0:
                if (_cursorCol < _lineChars.Count)
                {
                    _lineChars.RemoveRange(_cursorCol, _lineChars.Count - _cursorCol);
                }

                break;
            case 1:
                if (_lineChars.Count > 0)
                {
                    int end = Math.Min(_cursorCol, _lineChars.Count - 1);
                    for (int i = 0; i <= end; i++)
                    {
                        _lineChars[i] = ' ';
                    }
                }

                break;
            case 2:
                _lineChars.Clear();
                break;
        }
    }

    private void WriteCharAtCursor(char ch)
    {
        int targetCol = _cursorCol;
        if (targetCol > _lineChars.Count)
        {
            int padEnd = Math.Min(targetCol, MaxVirtualColumn);
            while (_lineChars.Count < padEnd)
            {
                _lineChars.Add(' ');
            }

            targetCol = _lineChars.Count;
        }

        if (targetCol < _lineChars.Count)
        {
            _lineChars[targetCol] = ch;
        }
        else
        {
            _lineChars.Add(ch);
        }

        _cursorCol = targetCol + 1;
    }

    private void FlushHighWaterPrefix(StringBuilder completedOutput)
    {
        string snapshot = new(_lineChars.ToArray());
        int targetSplit = Math.Max(1, snapshot.Length - OverlapChars);
        int split = _redactor is not null
            ? _redactor.FindSafeSplitIndex(snapshot, targetSplit, OverlapChars)
            : targetSplit;

        if (split <= 0)
        {
            split = targetSplit;
        }

        completedOutput.Append(snapshot, 0, split);
        _lineChars.RemoveRange(0, split);
        _cursorCol = Math.Max(0, _cursorCol - split);
    }

    private static int ParseFirstParam(string rawParams, int defaultValue)
    {
        if (string.IsNullOrEmpty(rawParams))
        {
            return defaultValue;
        }

        int sep = rawParams.IndexOf(';');
        ReadOnlySpan<char> first = sep >= 0 ? rawParams.AsSpan(0, sep) : rawParams.AsSpan();
        return int.TryParse(first, out int value) ? value : defaultValue;
    }
}
