using System.Text;
using OmniXterm.Core.Logging;
using Xunit;

namespace OmniXterm.UnitTests.Logging;

public sealed class AnsiLoggingCoverageTests
{
    [Fact]
    public void AnsiEscapeStripper_StripsCsiOscDcsApcPmSosAndPartialSequencesAcrossChunks()
    {
        var stripper = new AnsiEscapeStripper();
        string part1 = stripper.Strip("Hello \x1b[31;1mRed\x1b[0m \x1b]0;WinTitle\x07 \x1b]8;;https://a\x1b\\Link\x1b]8;;\x1b\\ \x1bP1$rfoo\x1b\\ \x1b_apc\x1b\\ \x1b^pm\x1b\\ \x1bXsos\x1b\\ \x1b(B\x1b[");
        string part2 = stripper.Strip("32mGreen\u001b[0m!\u001b" + "7\u001b" + "8\u001b=");
        Assert.Contains("Hello Red", part1, StringComparison.Ordinal);
        Assert.Contains("Link", part1, StringComparison.Ordinal);
        Assert.Equal("Green!", part2);
    }

    [Fact]
    public void PlainSessionLineBuffer_HandlesCursorNavigationEraseAndRepaint()
    {
        var buf = new PlainSessionLineBuffer(redactor: null);
        var output = new StringBuilder();
        var raw = new StringBuilder("abc\b\bXY\x1b[1G\x1b[Kfresh\x1b[2Cend\r\n");
        buf.Process(raw, output);
        Assert.Contains("fresh  end", output.ToString(), StringComparison.Ordinal);

        output.Clear();
        raw.Append("12345\x1b[2D\x1b[0K\x1b[1K\x1b[2Kclean\x1b[10;1Hnext\x1b]0;title\x07\x1bP1$r\x1b\\\r\n");
        buf.Process(raw, output);
        buf.FlushCurrentLine(output, appendNewLine: true);
        Assert.Contains("clean", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("next", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnsiHtmlFormatter_RendersStandard256AndTrueColorAttributes()
    {
        string header = AnsiHtmlFormatter.BuildDocumentHeader("Test <Session>");
        Assert.Contains("Test &lt;Session&gt;", header, StringComparison.Ordinal);
        Assert.Contains("</html>", AnsiHtmlFormatter.DocumentFooter, StringComparison.Ordinal);

        var formatter = new AnsiHtmlFormatter();
        string html = formatter.FormatChunk("\x1b[1;3;4;9;31;44;38;5;200;48;2;10;20;30mStyled<>&\"\x1b[22;23;24;29;39;49mPlain\x1b[0m\x1b]0;T\x07\x1bPdcs\x1b\\\n");
        Assert.Contains("font-weight:bold", html, StringComparison.Ordinal);
        Assert.Contains("font-style:italic", html, StringComparison.Ordinal);
        Assert.Contains("&lt;&gt;&amp;&quot;", html, StringComparison.Ordinal);
        Assert.Contains("Plain", html, StringComparison.Ordinal);
    }
}
