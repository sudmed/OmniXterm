using System.Collections;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using Xunit;

namespace OmniXterm.UnitTests.Protocols;

public sealed class ConPtyProcessConfigTests
{
    [Theory]
    [InlineData("cmd.exe", "", "cmd.exe")]
    [InlineData(@"C:\Program Files\Git\bin\bash.exe", "--login -i", "\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i")]
    [InlineData("\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\"", "-NoLogo", "\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -NoLogo")]
    public void BuildCommandLine_FormatsSafelyWithoutCmdWrapper(string exe, string args, string expected)
    {
        string actual = ConPtyProcessConfig.BuildCommandLine(exe, args);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("Arch Linux", "\"Arch Linux\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\Path With Space\", "\"C:\\Path With Space\\\\\"")]
    public void QuoteArgument_FollowsWin32QuotingRules(string input, string expected)
    {
        string actual = ConPtyProcessConfig.QuoteArgument(input);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildCommandLine_RejectsEmptyAndNulCharacters()
    {
        Assert.Throws<ArgumentException>(() => ConPtyProcessConfig.BuildCommandLine("   ", ""));
        Assert.Throws<ArgumentException>(() => ConPtyProcessConfig.BuildCommandLine("cmd\0.exe", ""));
        Assert.Throws<ArgumentException>(() => ConPtyProcessConfig.BuildCommandLine("cmd.exe", "/k \0bad"));
    }

    [Fact]
    public void BuildEnvironmentBlock_SetsTermSortsKeysAndDoubleNullTerminates()
    {
        var inherited = new Hashtable
        {
            ["Z_VAR"] = "last",
            ["a_var"] = "first",
        };
        var options = new PtyOptions(
            "cmd.exe",
            EnvironmentVariables: new Dictionary<string, string> { ["OMNI_TEST"] = "42" },
            Term: "xterm-256color");

        char[] block = ConPtyProcessConfig.BuildEnvironmentBlock(options, inherited);
        string raw = new(block);

        Assert.EndsWith("\0\0", raw, StringComparison.Ordinal);
        string[] entries = raw.TrimEnd('\0').Split('\0');
        Assert.Equal(
            ["a_var=first", "OMNI_TEST=42", "TERM=xterm-256color", "Z_VAR=last"],
            entries);
    }
}
