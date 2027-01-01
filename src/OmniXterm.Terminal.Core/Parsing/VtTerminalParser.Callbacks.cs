using System.Runtime.CompilerServices;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public sealed partial class VtTerminalParser
{
    ITerminalCommandSink? ICsiCallbackTarget.Sink => _sink;

    ITerminalCommandSink? IEscCallbackTarget.Sink => _sink;

    void IOscCallbackTarget.OnTitleChanged(string title)
    {
        if (_sink is Buffer.TerminalScreenBuffer buffer)
        {
            buffer.SetTitle(title);
        }

        TitleChanged?.Invoke(title);
    }

    void IOscCallbackTarget.OnWorkingDirectoryChanged(string uri) => WorkingDirectoryChanged?.Invoke(uri);

    void IOscCallbackTarget.OnClipboardWriteRequested(string text) => ClipboardWriteRequested?.Invoke(text);

    void IOscCallbackTarget.OnSemanticMarkerReceived(SemanticPromptMarker marker)
    {
        _semanticSink?.RecordSemanticMarker(marker);
        SemanticMarkerReceived?.Invoke(marker);
    }

    void IOscCallbackTarget.OnHyperlinkChanged(TerminalHyperlink? hyperlink)
    {
        if (hyperlink is null && _activeHyperlink is null)
        {
            return;
        }

        _activeHyperlink = hyperlink;
        CellAttributes attrs = hyperlink is not null
            ? _currentStyle.Attributes | CellAttributes.Hyperlink
            : _currentStyle.Attributes & ~CellAttributes.Hyperlink;
        _currentStyle = _currentStyle with { Attributes = attrs };
        _sink?.SetStyle(in _currentStyle);
        _sink?.SetHyperlink(hyperlink);
        HyperlinkChanged?.Invoke(hyperlink);
    }

    void ICsiCallbackTarget.ApplySgr(CsiParameterBuffer parameters)
    {
        TerminalCellStyle next = SgrStyleDecoder.Apply(in _currentStyle, parameters);
        if (_activeHyperlink is not null)
        {
            next = next with { Attributes = next.Attributes | CellAttributes.Hyperlink };
        }

        _currentStyle = next;
        _sink?.SetStyle(in _currentStyle);
    }

    void ICsiCallbackTarget.SetDecPrivateMode(int modeNumber, bool enabled)
    {
        DecModeResolution resolution = DecModeMapper.ResolveDecPrivateMode(modeNumber);
        if (!resolution.IsKnown)
        {
            return;
        }

        if (enabled && resolution.SaveCursorBefore)
        {
            SaveParserState();
            _sink?.SaveCursor();
        }

        if (resolution.ModeFlag != TerminalModeFlags.None)
        {
            UpdateModeFlag(resolution.ModeFlag, enabled);
        }

        if (!enabled && resolution.RestoreCursorAfter)
        {
            RestoreParserState();
            _sink?.RestoreCursor();
        }
    }

    void ICsiCallbackTarget.SetAnsiMode(int modeNumber, bool enabled)
    {
        if (DecModeMapper.TryResolveAnsiMode(modeNumber, out TerminalModeFlags flag))
        {
            UpdateModeFlag(flag, enabled);
        }
    }

    void ICsiCallbackTarget.EmitResponse(ReadOnlyMemory<byte> response)
    {
        ResponseGenerated?.Invoke(response);
    }

    void IEscCallbackTarget.DesignateCharset(int slot, CharsetDesignation designation)
    {
        if (slot == 0)
        {
            _g0 = designation;
        }
        else if (slot == 1)
        {
            _g1 = designation;
        }
    }

    void IEscCallbackTarget.SaveParserState() => SaveParserState();

    void IEscCallbackTarget.RestoreParserState() => RestoreParserState();

    void IEscCallbackTarget.FullReset() => ResetInternal(notifySink: true);

    private void ExecuteControl(byte controlByte)
    {
        switch (controlByte)
        {
            case VtControlBytes.Bel:
                BellRang?.Invoke();
                break;
            case VtControlBytes.So:
                _activeGl = 1;
                break;
            case VtControlBytes.Si:
                _activeGl = 0;
                break;
        }

        _sink?.ExecuteControl(controlByte);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EmitAsciiByte(byte value)
    {
        int rune = GetActiveCharset() == CharsetDesignation.DecSpecialGraphics
            ? DecSpecialGraphics.Translate(value)
            : value;
        _sink?.PutRune(rune, 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EmitRune(int rune)
    {
        _sink?.PutRune(rune, UnicodeWidth.GetDisplayWidth(rune));
    }

    private void UpdateModeFlag(TerminalModeFlags flag, bool enabled)
    {
        _activeModes = enabled ? _activeModes | flag : _activeModes & ~flag;
        _sink?.SetMode(flag, enabled);
        ModeChanged?.Invoke(flag, enabled);
    }

    private void SaveParserState()
    {
        _savedStyle = _currentStyle;
        _savedG0 = _g0;
        _savedG1 = _g1;
        _savedActiveGl = _activeGl;
    }

    private void RestoreParserState()
    {
        _currentStyle = _savedStyle;
        _g0 = _savedG0;
        _g1 = _savedG1;
        _activeGl = _savedActiveGl;
        _sink?.SetStyle(in _currentStyle);
    }

    private void ResetInternal(bool notifySink)
    {
        _state = VtParserState.Ground;
        _utf8.Reset();
        _params.Clear();
        _osc.Cancel();
        _dcsBytesConsumed = 0;
        _activeModes = DecModeMapper.DefaultModes;
        _currentStyle = TerminalCellStyle.Default;
        _activeHyperlink = null;
        _g0 = CharsetDesignation.Ascii;
        _g1 = CharsetDesignation.Ascii;
        _activeGl = 0;
        _savedStyle = TerminalCellStyle.Default;
        _savedG0 = CharsetDesignation.Ascii;
        _savedG1 = CharsetDesignation.Ascii;
        _savedActiveGl = 0;

        if (notifySink)
        {
            _sink?.Reset();
        }
    }
}
