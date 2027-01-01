using System.Buffers;
using System.Buffers.Text;
using System.Text;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

internal interface IOscCallbackTarget
{
    void OnTitleChanged(string title);

    void OnWorkingDirectoryChanged(string uri);

    void OnHyperlinkChanged(TerminalHyperlink? hyperlink);

    void OnClipboardWriteRequested(string text);

    void OnSemanticMarkerReceived(SemanticPromptMarker marker);
}

internal sealed class OscDispatcher
{
    public const int DefaultMaxPayloadBytes = 65_536;
    private const int InitialCapacity = 256;

    private readonly int _maxPayloadBytes;
    private byte[] _buffer;
    private int _length;
    private bool _overflowed;
    private byte _utf8Remaining;

    public OscDispatcher(int maxPayloadBytes = DefaultMaxPayloadBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPayloadBytes);
        _maxPayloadBytes = maxPayloadBytes;
        _buffer = new byte[Math.Min(InitialCapacity, maxPayloadBytes)];
    }

    public bool IsExpectingUtf8Continuation => _utf8Remaining > 0;

    public void Start()
    {
        _length = 0;
        _overflowed = false;
        _utf8Remaining = 0;
    }

    public void Cancel()
    {
        _length = 0;
        _overflowed = false;
        _utf8Remaining = 0;
    }

    public void PutByte(byte value)
    {
        UpdateUtf8Tracker(value);
        if (_overflowed)
        {
            return;
        }

        if (_length >= _maxPayloadBytes)
        {
            _overflowed = true;
            return;
        }

        EnsureCapacity(_length + 1);
        _buffer[_length++] = value;
    }

    public void PutAsciiRun(ReadOnlySpan<byte> asciiBytes)
    {
        _utf8Remaining = 0;
        if (_overflowed || asciiBytes.IsEmpty)
        {
            return;
        }

        if (asciiBytes.Length > _maxPayloadBytes - _length)
        {
            _overflowed = true;
            return;
        }

        EnsureCapacity(_length + asciiBytes.Length);
        asciiBytes.CopyTo(_buffer.AsSpan(_length));
        _length += asciiBytes.Length;
    }

    public void EndAndDispatch(IOscCallbackTarget target)
    {
        bool overflowed = _overflowed;
        int len = _length;
        _length = 0;
        _overflowed = false;
        _utf8Remaining = 0;

        if (overflowed || len == 0)
        {
            return;
        }

        ReadOnlySpan<byte> payload = _buffer.AsSpan(0, len);
        int semiIndex = payload.IndexOf((byte)';');
        if (semiIndex <= 0)
        {
            return;
        }

        if (!TryParseCommandNumber(payload[..semiIndex], out int command))
        {
            return;
        }

        ReadOnlySpan<byte> data = payload[(semiIndex + 1)..];
        DispatchCommand(command, data, target);
    }

    private static void DispatchCommand(int command, ReadOnlySpan<byte> data, IOscCallbackTarget target)
    {
        switch (command)
        {
            case 0:
            case 2:
                target.OnTitleChanged(OscPayloadSanitizer.SanitizeTitle(Encoding.UTF8.GetString(data)));
                break;
            case 7:
                target.OnWorkingDirectoryChanged(Encoding.UTF8.GetString(data));
                break;
            case 8:
                DispatchHyperlink(data, target);
                break;
            case 52:
                DispatchClipboard(data, target);
                break;
            case 133:
            case 633:
                if (OscPayloadSanitizer.TryParseSemanticMarker(command, data, out SemanticPromptMarker marker))
                {
                    target.OnSemanticMarkerReceived(marker);
                }

                break;
        }
    }

    private static void DispatchHyperlink(ReadOnlySpan<byte> data, IOscCallbackTarget target)
    {
        int semiIndex = data.IndexOf((byte)';');
        if (semiIndex < 0)
        {
            return;
        }

        ReadOnlySpan<byte> paramBytes = data[..semiIndex];
        ReadOnlySpan<byte> uriBytes = data[(semiIndex + 1)..];
        if (uriBytes.IsEmpty)
        {
            target.OnHyperlinkChanged(null);
            return;
        }

        string? id = OscPayloadSanitizer.SanitizeHyperlinkId(ExtractHyperlinkId(paramBytes));
        string rawUri = Encoding.UTF8.GetString(uriBytes);
        if (!OscPayloadSanitizer.TrySanitizeHyperlinkUri(rawUri, out string safeUri))
        {
            target.OnHyperlinkChanged(null);
            return;
        }

        target.OnHyperlinkChanged(new TerminalHyperlink(id, safeUri));
    }

    private static string? ExtractHyperlinkId(ReadOnlySpan<byte> paramBytes)
    {
        if (paramBytes.IsEmpty)
        {
            return null;
        }

        string paramText = Encoding.UTF8.GetString(paramBytes);
        ReadOnlySpan<char> remaining = paramText.AsSpan();
        while (!remaining.IsEmpty)
        {
            int colon = remaining.IndexOf(':');
            ReadOnlySpan<char> pair = colon >= 0 ? remaining[..colon] : remaining;
            if (pair.StartsWith("id=".AsSpan(), StringComparison.Ordinal))
            {
                ReadOnlySpan<char> value = pair[3..];
                return value.IsEmpty ? null : value.ToString();
            }

            if (colon < 0)
            {
                break;
            }

            remaining = remaining[(colon + 1)..];
        }

        return null;
    }

    private static void DispatchClipboard(ReadOnlySpan<byte> data, IOscCallbackTarget target)
    {
        int semiIndex = data.IndexOf((byte)';');
        if (semiIndex < 0)
        {
            return;
        }

        ReadOnlySpan<byte> payload = data[(semiIndex + 1)..];
        if (payload.Length == 1 && payload[0] == (byte)'?')
        {
            return;
        }

        if (payload.IsEmpty)
        {
            target.OnClipboardWriteRequested(string.Empty);
            return;
        }

        int maxDecodedLen = Base64.GetMaxDecodedFromUtf8Length(payload.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxDecodedLen);
        try
        {
            OperationStatus status = Base64.DecodeFromUtf8(payload, rented, out _, out int bytesWritten);
            if (status != OperationStatus.Done)
            {
                return;
            }

            string decoded = Encoding.UTF8.GetString(rented, 0, bytesWritten);
            target.OnClipboardWriteRequested(decoded);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static bool TryParseCommandNumber(ReadOnlySpan<byte> digits, out int command)
    {
        command = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            uint d = (uint)(digits[i] - '0');
            if (d > 9)
            {
                return false;
            }

            if (command > 10_000)
            {
                return false;
            }

            command = (command * 10) + (int)d;
        }

        return true;
    }

    private void UpdateUtf8Tracker(byte value)
    {
        if (_utf8Remaining > 0)
        {
            if ((value & 0xC0) == 0x80)
            {
                _utf8Remaining--;
                return;
            }

            _utf8Remaining = 0;
        }

        if (value is >= 0xC2 and <= 0xDF)
        {
            _utf8Remaining = 1;
        }
        else if (value is >= 0xE0 and <= 0xEF)
        {
            _utf8Remaining = 2;
        }
        else if (value is >= 0xF0 and <= 0xF4)
        {
            _utf8Remaining = 3;
        }
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _buffer.Length)
        {
            return;
        }

        int newSize = Math.Min(_maxPayloadBytes, Math.Max(required, _buffer.Length * 2));
        Array.Resize(ref _buffer, newSize);
    }
}
