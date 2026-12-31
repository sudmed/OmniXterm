namespace OmniXterm.Terminal.Core.Parsing;

internal enum Utf8DecodeStatus : byte
{
    NeedMore = 0,
    RuneReady = 1,
    InvalidReprocess = 2,
}

internal struct Utf8StreamDecoder
{
    public const int ReplacementChar = 0xFFFD;

    private int _codePoint;
    private byte _expected;
    private byte _minNext;
    private byte _maxNext;

    public readonly bool HasPending => _expected != 0;

    public void Reset()
    {
        _codePoint = 0;
        _expected = 0;
        _minNext = 0x80;
        _maxNext = 0xBF;
    }

    public bool TryFlushIncomplete(out int rune)
    {
        if (_expected == 0)
        {
            rune = 0;
            return false;
        }

        Reset();
        rune = ReplacementChar;
        return true;
    }

    public Utf8DecodeStatus Feed(byte value, out int rune)
    {
        if (_expected > 0)
        {
            return FeedContinuation(value, out rune);
        }

        return FeedLead(value, out rune);
    }

    private Utf8DecodeStatus FeedLead(byte value, out int rune)
    {
        if (value < 0x80)
        {
            rune = value;
            return Utf8DecodeStatus.RuneReady;
        }

        if (value < 0xC2 || value > 0xF4)
        {
            rune = ReplacementChar;
            return Utf8DecodeStatus.RuneReady;
        }

        rune = 0;
        if (value <= 0xDF)
        {
            _codePoint = value & 0x1F;
            _expected = 1;
            _minNext = 0x80;
            _maxNext = 0xBF;
            return Utf8DecodeStatus.NeedMore;
        }

        if (value <= 0xEF)
        {
            _codePoint = value & 0x0F;
            _expected = 2;
            _minNext = value == 0xE0 ? (byte)0xA0 : (byte)0x80;
            _maxNext = value == 0xED ? (byte)0x9F : (byte)0xBF;
            return Utf8DecodeStatus.NeedMore;
        }

        _codePoint = value & 0x07;
        _expected = 3;
        _minNext = value == 0xF0 ? (byte)0x90 : (byte)0x80;
        _maxNext = value == 0xF4 ? (byte)0x8F : (byte)0xBF;
        return Utf8DecodeStatus.NeedMore;
    }

    private Utf8DecodeStatus FeedContinuation(byte value, out int rune)
    {
        if (value < _minNext || value > _maxNext)
        {
            Reset();
            rune = ReplacementChar;
            return Utf8DecodeStatus.InvalidReprocess;
        }

        _codePoint = (_codePoint << 6) | (value & 0x3F);
        _minNext = 0x80;
        _maxNext = 0xBF;
        _expected--;

        if (_expected == 0)
        {
            rune = _codePoint;
            _codePoint = 0;
            return Utf8DecodeStatus.RuneReady;
        }

        rune = 0;
        return Utf8DecodeStatus.NeedMore;
    }
}
