using System.Text;
using OmniXterm.Protocols.Local.Shells;
using Xunit;

namespace OmniXterm.UnitTests.Protocols;

public sealed class WslDistributionParserTests
{
    [Fact]
    public void Parse_Utf16LeWithBom_ParsesDefaultAndNonDefaultDistributions()
    {
        const string sample =
            "  NAME                   STATE           VERSION\r\n" +
            "* Ubuntu-22.04           Running         2\r\n" +
            "  Debian                 Stopped         2\r\n" +
            "  LegacyDistro           Stopped         1\r\n";

        byte[] bom = Encoding.Unicode.GetPreamble();
        byte[] payload = Encoding.Unicode.GetBytes(sample);
        byte[] raw = [.. bom, .. payload];

        IReadOnlyList<WslDistribution> result = WslDistributionParser.Parse(raw);

        Assert.Equal(3, result.Count);
        Assert.Equal(new WslDistribution("Ubuntu-22.04", "Running", 2, true), result[0]);
        Assert.Equal(new WslDistribution("Debian", "Stopped", 2, false), result[1]);
        Assert.Equal(new WslDistribution("LegacyDistro", "Stopped", 1, false), result[2]);
    }

    [Fact]
    public void Parse_Utf16LeWithoutBom_DetectsEncodingAndParsesRows()
    {
        const string sample =
            "  NAME            STATE           VERSION\r\n" +
            "* Ubuntu          Stopped         2\r\n";

        byte[] raw = Encoding.Unicode.GetBytes(sample);

        IReadOnlyList<WslDistribution> result = WslDistributionParser.Parse(raw);

        Assert.Single(result);
        Assert.Equal(new WslDistribution("Ubuntu", "Stopped", 2, true), result[0]);
    }

    [Fact]
    public void Parse_Utf8Output_ParsesCorrectly()
    {
        const string sample =
            "  NAME            STATE           VERSION\n" +
            "* Arch Linux      Running         2\n";

        byte[] raw = Encoding.UTF8.GetBytes(sample);

        IReadOnlyList<WslDistribution> result = WslDistributionParser.Parse(raw);

        Assert.Single(result);
        Assert.Equal(new WslDistribution("Arch Linux", "Running", 2, true), result[0]);
    }

    [Fact]
    public void ParseText_LocalizedHeaderAndEmbeddedNuls_SkipsHeaderAndParsesDistro()
    {
        const string sample =
            "\0  ИМЯ             СОСТОЯНИЕ       ВЕРСИЯ\r\n" +
            "* \0Ubuntu-24.04    Running         2\r\n";

        IReadOnlyList<WslDistribution> result = WslDistributionParser.ParseText(sample);

        Assert.Single(result);
        Assert.Equal(new WslDistribution("Ubuntu-24.04", "Running", 2, true), result[0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("Windows Subsystem for Linux has no installed distributions.\r\n")]
    public void ParseText_EmptyOrNoDistributionsMessage_ReturnsEmpty(string text)
    {
        IReadOnlyList<WslDistribution> result = WslDistributionParser.ParseText(text);

        Assert.Empty(result);
    }

    [Fact]
    public void Parse_EmptySpan_ReturnsEmpty()
    {
        IReadOnlyList<WslDistribution> result = WslDistributionParser.Parse(ReadOnlySpan<byte>.Empty);

        Assert.Empty(result);
    }
}
