using System.Runtime.CompilerServices;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public sealed partial class VtTerminalParser :
    ITerminalParser,
    IOscCallbackTarget,
    ICsiCallbackTarget,
    IEscCallbackTarget
{
    private const int MaxDcsBytes = 65_536;

    private readonly ITerminalCommandSink? _sink;
    private readonly ITerminalAsciiRunSink? _asciiRunSink;
    private readonly ISemanticPromptSink? _semanticSink;
    private readonly CsiParameterBuffer _params = new();
    private readonly OscDispatcher _osc;

    private Utf8StreamDecoder _utf8;
    private VtParserState _state;
    private TerminalModeFlags _activeModes;
    private TerminalCellStyle _currentStyle;
    private TerminalHyperlink? _activeHyperlink;

    private CharsetDesignation _g0;
    private CharsetDesignation _g1;
    private byte _activeGl;

    private TerminalCellStyle _savedStyle;
    private CharsetDesignation _savedG0;
    private CharsetDesignation _savedG1;
    private byte _savedActiveGl;

    private int _dcsBytesConsumed;

    public VtTerminalParser(
        ITerminalCommandSink? sink = null,
        int maxOscPayloadBytes = OscDispatcher.DefaultMaxPayloadBytes)
    {
        _sink = sink;
        _asciiRunSink = sink as ITerminalAsciiRunSink;
        _semanticSink = sink as ISemanticPromptSink;
        _osc = new OscDispatcher(maxOscPayloadBytes);
        ResetInternal(notifySink: false);
    }

    public VtParserState State => _state;

    public TerminalModeFlags ActiveModes => _activeModes;

    public TerminalCellStyle CurrentStyle => _currentStyle;

    public TerminalHyperlink? ActiveHyperlink => _activeHyperlink;

    public event Action<string>? TitleChanged;

    public event Action<string>? WorkingDirectoryChanged;

    public event Action<string>? ClipboardWriteRequested;

    public event Action<TerminalHyperlink?>? HyperlinkChanged;

    public event Action<TerminalModeFlags, bool>? ModeChanged;

    public event Action<ReadOnlyMemory<byte>>? ResponseGenerated;

    public event Action? BellRang;

    public event Action<SemanticPromptMarker>? SemanticMarkerReceived;

    public void Feed(ReadOnlySpan<byte> utf8Bytes)
    {
        int index = 0;
        int length = utf8Bytes.Length;

        while (index < length)
        {
            if (_state == VtParserState.Ground &&
                !_utf8.HasPending &&
                GetActiveCharset() == CharsetDesignation.Ascii)
            {
                index = ConsumeGroundAsciiRun(utf8Bytes, index);
                if (index >= length)
                {
                    break;
                }

                byte next = utf8Bytes[index];
                if (next is VtControlBytes.Cr or VtControlBytes.Lf)
                {
                    _sink?.ExecuteControl(next);
                    index++;
                    continue;
                }

                if (next == VtControlBytes.Esc && TryConsumeFastCsi(utf8Bytes, ref index))
                {
                    continue;
                }
            }
            else if (_state == VtParserState.CsiParam)
            {
                index = ConsumeCsiParamRun(utf8Bytes, index);
                if (index >= length)
                {
                    break;
                }
            }
            else if (_state == VtParserState.OscString && !_osc.IsExpectingUtf8Continuation)
            {
                index = ConsumeOscAsciiRun(utf8Bytes, index);
                if (index >= length)
                {
                    break;
                }
            }

            ProcessByte(utf8Bytes[index++]);
        }
    }

    public void Reset() => ResetInternal(notifySink: true);

    private void ProcessByte(byte value)
    {
        if (_state == VtParserState.Ground && (value >= 0x80 || _utf8.HasPending))
        {
            if (HandleGroundUtf8(value))
            {
                return;
            }
        }

        if (_state == VtParserState.OscString &&
            value == VtControlBytes.St &&
            _osc.IsExpectingUtf8Continuation)
        {
            _osc.PutByte(value);
            return;
        }

        byte entry = VtStateTable.Lookup(_state, value);
        VtParserState nextState = VtStateTable.GetNextState(entry);
        VtAction action = VtStateTable.GetAction(entry);

        if (_state == VtParserState.DcsPassthrough && nextState != VtParserState.DcsPassthrough)
        {
            _dcsBytesConsumed = 0;
        }

        ExecuteAction(action, value);

        if (nextState != _state)
        {
            EnterState(nextState);
        }
    }

    private bool HandleGroundUtf8(byte value)
    {
        Utf8DecodeStatus status = _utf8.Feed(value, out int rune);
        if (status == Utf8DecodeStatus.NeedMore)
        {
            return true;
        }

        if (status == Utf8DecodeStatus.RuneReady)
        {
            EmitRune(rune);
            return true;
        }

        EmitRune(rune);
        if (value >= 0x80)
        {
            status = _utf8.Feed(value, out int retryRune);
            if (status == Utf8DecodeStatus.RuneReady)
            {
                EmitRune(retryRune);
            }

            return true;
        }

        return false;
    }

    private void ExecuteAction(VtAction action, byte value)
    {
        switch (action)
        {
            case VtAction.Print:
                EmitAsciiByte(value);
                break;
            case VtAction.Execute:
                ExecuteControl(value);
                break;
            case VtAction.Collect:
                _params.Collect(value);
                break;
            case VtAction.Param:
                _params.PushParamByte(value);
                break;
            case VtAction.EscDispatch:
                EscDispatcher.Dispatch(value, _params, this);
                break;
            case VtAction.CsiDispatch:
                CsiDispatcher.Dispatch(value, _params, this);
                break;
            case VtAction.Put:
                if (_dcsBytesConsumed < MaxDcsBytes)
                {
                    _dcsBytesConsumed++;
                }

                break;
            case VtAction.OscPut:
                _osc.PutByte(value);
                break;
            case VtAction.OscEnd:
                _osc.EndAndDispatch(this);
                break;
            case VtAction.OscCancel:
                _osc.Cancel();
                ExecuteControl(value);
                break;
        }
    }

    private void EnterState(VtParserState nextState)
    {
        _state = nextState;
        switch (nextState)
        {
            case VtParserState.Escape:
            case VtParserState.CsiEntry:
            case VtParserState.DcsEntry:
                _params.Clear();
                break;
            case VtParserState.OscString:
                _osc.Start();
                break;
            case VtParserState.DcsPassthrough:
                _dcsBytesConsumed = 0;
                break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private CharsetDesignation GetActiveCharset() => _activeGl == 0 ? _g0 : _g1;
}
