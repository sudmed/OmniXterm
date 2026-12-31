using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;

namespace OmniXterm.UnitTests.Parsing;

internal sealed class RecordingTerminalSink : ITerminalCommandSink
{
    public List<(int Rune, byte Width)> Runes { get; } = [];

    public List<byte> Controls { get; } = [];

    public List<TerminalCellStyle> Styles { get; } = [];

    public List<string> Commands { get; } = [];

    public List<(TerminalModeFlags Mode, bool Enabled)> ModeChanges { get; } = [];

    public List<TerminalHyperlink?> Hyperlinks { get; } = [];

    public string GetText()
    {
        StringBuilder sb = new(Runes.Count);
        foreach ((int rune, _) in Runes)
        {
            sb.Append(new Rune(rune).ToString());
        }

        return sb.ToString();
    }

    public void PutRune(int rune, byte width) => Runes.Add((rune, width));

    public void ExecuteControl(byte controlByte) => Controls.Add(controlByte);

    public void SetStyle(in TerminalCellStyle style) => Styles.Add(style);

    public void MoveCursorRelative(int deltaColumns, int deltaRows) =>
        Commands.Add($"MoveRel({deltaColumns},{deltaRows})");

    public void SetCursorPosition(int column, int row) =>
        Commands.Add($"SetPos({column},{row})");

    public void SaveCursor() => Commands.Add("SaveCursor");

    public void RestoreCursor() => Commands.Add("RestoreCursor");

    public void SetCursorStyle(CursorStyle style) => Commands.Add($"CursorStyle({style})");

    public void EraseDisplay(EraseMode mode) => Commands.Add($"ED({mode})");

    public void EraseLine(EraseMode mode) => Commands.Add($"EL({mode})");

    public void EraseCharacters(int count) => Commands.Add($"ECH({count})");

    public void InsertLines(int count) => Commands.Add($"IL({count})");

    public void DeleteLines(int count) => Commands.Add($"DL({count})");

    public void InsertCharacters(int count) => Commands.Add($"ICH({count})");

    public void DeleteCharacters(int count) => Commands.Add($"DCH({count})");

    public void ScrollUp(int lines) => Commands.Add($"SU({lines})");

    public void ScrollDown(int lines) => Commands.Add($"SD({lines})");

    public void SetScrollRegion(int topRow, int bottomRow) =>
        Commands.Add($"DECSTBM({topRow},{bottomRow})");

    public void SetMode(TerminalModeFlags mode, bool enabled) =>
        ModeChanges.Add((mode, enabled));

    public void SetHyperlink(TerminalHyperlink? hyperlink) =>
        Hyperlinks.Add(hyperlink);

    public void Reset() => Commands.Add("Reset");
}

internal sealed class CountingTerminalSink : ITerminalAsciiRunSink
{
    public long RuneCount { get; private set; }

    public long StyleCount { get; private set; }

    public long ControlCount { get; private set; }

    public void PutAsciiRun(ReadOnlySpan<byte> asciiBytes) => RuneCount += asciiBytes.Length;

    public void PutRune(int rune, byte width) => RuneCount++;

    public void ExecuteControl(byte controlByte) => ControlCount++;

    public void SetStyle(in TerminalCellStyle style) => StyleCount++;

    public void MoveCursorRelative(int deltaColumns, int deltaRows)
    {
    }

    public void SetCursorPosition(int column, int row)
    {
    }

    public void SaveCursor()
    {
    }

    public void RestoreCursor()
    {
    }

    public void SetCursorStyle(CursorStyle style)
    {
    }

    public void EraseDisplay(EraseMode mode)
    {
    }

    public void EraseLine(EraseMode mode)
    {
    }

    public void EraseCharacters(int count)
    {
    }

    public void InsertLines(int count)
    {
    }

    public void DeleteLines(int count)
    {
    }

    public void InsertCharacters(int count)
    {
    }

    public void DeleteCharacters(int count)
    {
    }

    public void ScrollUp(int lines)
    {
    }

    public void ScrollDown(int lines)
    {
    }

    public void SetScrollRegion(int topRow, int bottomRow)
    {
    }

    public void SetMode(TerminalModeFlags mode, bool enabled)
    {
    }

    public void SetHyperlink(TerminalHyperlink? hyperlink)
    {
    }

    public void Reset()
    {
    }
}
