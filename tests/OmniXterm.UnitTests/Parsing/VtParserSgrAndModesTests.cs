using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Parsing;

public sealed class VtParserSgrAndModesTests
{
    [Fact]
    public void Feed_SgrAttributesAndResets_UpdatesCurrentStyleCorrectly()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        parser.Feed("\x1b[1;2;3;4;5;7;8;9m"u8);
        CellAttributes expected =
            CellAttributes.Bold |
            CellAttributes.Dim |
            CellAttributes.Italic |
            CellAttributes.Underline |
            CellAttributes.Blink |
            CellAttributes.Inverse |
            CellAttributes.Hidden |
            CellAttributes.Strikethrough;
        Assert.Equal(expected, parser.CurrentStyle.Attributes);

        parser.Feed("\x1b[21;22;23;25;27;28;29m"u8);
        Assert.Equal(CellAttributes.DoubleUnderline, parser.CurrentStyle.Attributes);

        parser.Feed("\x1b[4:0m"u8);
        Assert.Equal(CellAttributes.None, parser.CurrentStyle.Attributes);

        parser.Feed("\x1b[4:2m"u8);
        Assert.Equal(CellAttributes.DoubleUnderline, parser.CurrentStyle.Attributes);

        parser.Feed("\x1b[m"u8);
        Assert.Equal(TerminalCellStyle.Default, parser.CurrentStyle);
    }

    [Fact]
    public void Feed_Sgr16Color256ColorAndTrueColorSemicolonAndColon_DecodesExpectedRgba()
    {
        VtTerminalParser parser = new();

        parser.Feed("\x1b[31;42m"u8);
        Assert.Equal(AnsiColorPalette.GetAnsi16Rgba(1), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.GetAnsi16Rgba(2), parser.CurrentStyle.BackgroundRgba);

        parser.Feed("\x1b[91;104m"u8);
        Assert.Equal(AnsiColorPalette.GetAnsi16Rgba(9), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.GetAnsi16Rgba(12), parser.CurrentStyle.BackgroundRgba);

        parser.Feed("\x1b[38;5;196;48;5;240m"u8);
        Assert.Equal(AnsiColorPalette.Get256ColorRgba(196), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.Get256ColorRgba(240), parser.CurrentStyle.BackgroundRgba);

        parser.Feed("\x1b[38;2;12;34;56;48;2;200;150;100m"u8);
        Assert.Equal(AnsiColorPalette.FromRgb(12, 34, 56), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.FromRgb(200, 150, 100), parser.CurrentStyle.BackgroundRgba);

        parser.Feed("\x1b[38:2::10:20:30;48:5:226m"u8);
        Assert.Equal(AnsiColorPalette.FromRgb(10, 20, 30), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.Get256ColorRgba(226), parser.CurrentStyle.BackgroundRgba);

        parser.Feed("\x1b[38:2:1:2:3;48:2:0:4:5:6m"u8);
        Assert.Equal(AnsiColorPalette.FromRgb(1, 2, 3), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.FromRgb(4, 5, 6), parser.CurrentStyle.BackgroundRgba);

        parser.Feed("\x1b[39;49m"u8);
        Assert.Equal(0u, parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(0u, parser.CurrentStyle.BackgroundRgba);
    }

    [Fact]
    public void SgrStyleDecoder_SpanOverload_AppliesColorsAndAttributes()
    {
        TerminalCellStyle style = SgrStyleDecoder.Apply(
            TerminalCellStyle.Default,
            [1, 38, 2, 11, 22, 33, 48, 5, 250]);

        Assert.True(style.Attributes.HasFlag(CellAttributes.Bold));
        Assert.Equal(AnsiColorPalette.FromRgb(11, 22, 33), style.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.Get256ColorRgba(250), style.BackgroundRgba);
    }

    [Fact]
    public void Feed_DecPrivateAndAnsiModes_UpdatesFlagsAndRaisesEvents()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        List<(TerminalModeFlags Mode, bool Enabled)> events = [];
        parser.ModeChanged += (mode, enabled) => events.Add((mode, enabled));

        Assert.Equal(TerminalModeFlags.AutoWrap | TerminalModeFlags.CursorVisible, parser.ActiveModes);

        parser.Feed("\x1b[?1;1000;1002;1003;1006;2004h"u8);
        parser.Feed("\x1b[?7;25l"u8);
        parser.Feed("\x1b[4;20h"u8);

        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.ApplicationCursorKeys));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.MouseNormal));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.MouseButtonEvent));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.MouseAnyEvent));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.MouseSgrExtended));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.BracketedPaste));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.InsertMode));
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.LineFeedNewLine));
        Assert.False(parser.ActiveModes.HasFlag(TerminalModeFlags.AutoWrap));
        Assert.False(parser.ActiveModes.HasFlag(TerminalModeFlags.CursorVisible));
        Assert.Equal(sink.ModeChanges, events);
    }

    [Fact]
    public void Feed_AltScreenModes47_1047_1049_TogglesAltScreenAnd1049SavesRestoresCursor()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        parser.Feed("\x1b[1m\x1b[?1049h\x1b[0m"u8);
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.AlternateScreen));
        Assert.Equal(CellAttributes.None, parser.CurrentStyle.Attributes);
        Assert.Contains("SaveCursor", sink.Commands);

        parser.Feed("\x1b[?1049l"u8);
        Assert.False(parser.ActiveModes.HasFlag(TerminalModeFlags.AlternateScreen));
        Assert.Equal(CellAttributes.Bold, parser.CurrentStyle.Attributes);
        Assert.Contains("RestoreCursor", sink.Commands);

        parser.Feed("\x1b[?1047h"u8);
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.AlternateScreen));
        parser.Feed("\x1b[?47l"u8);
        Assert.False(parser.ActiveModes.HasFlag(TerminalModeFlags.AlternateScreen));
    }
}
