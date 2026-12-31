using System.Collections;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Local.Shells;
using Xunit;

namespace OmniXterm.UnitTests.Protocols;

public sealed class ShellDetectionAndQuotingQaTests
{
    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("a\tb", "\"a\tb\"")]
    [InlineData("foo & bar | baz ^ qux", "\"foo & bar | baz ^ qux\"")]
    [InlineData("path\\\\\"quote\"", "\"path\\\\\\\\\\\"quote\\\"\"")]
    [InlineData("trailing\\\\", "trailing\\\\")]
    [InlineData("trailing space\\\\", "\"trailing space\\\\\\\\\"")]
    public void QuoteArgument_HandlesEmptyTabsMetacharactersAndBackslashes(string input, string expected)
    {
        string actual = ConPtyProcessConfig.QuoteArgument(input);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildCommandLine_WithMetacharacters_DoesNotWrapWithCmdExe()
    {
        string cmdLine = ConPtyProcessConfig.BuildCommandLine(
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            "-NoLogo -Command \"echo a&b|c^d\"");

        Assert.DoesNotContain("cmd.exe", cmdLine, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" ", cmdLine, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"cmd.exe\" /c calc.exe \"x\"")]
    [InlineData("\"\"")]
    [InlineData("\"C:\\Dir\\\"")]
    public void BuildCommandLine_MalformedOrInjectedQuotedExecutable_EscapesInsteadOfTrustingQuotes(string maliciousExe)
    {
        string expectedExeToken = ConPtyProcessConfig.QuoteArgument(maliciousExe);

        string withoutArgs = ConPtyProcessConfig.BuildCommandLine(maliciousExe, string.Empty);
        string withArgs = ConPtyProcessConfig.BuildCommandLine(maliciousExe, "--version");

        Assert.Equal(expectedExeToken, withoutArgs);
        Assert.Equal($"{expectedExeToken} --version", withArgs);
    }

    [Fact]
    public void BuildEnvironmentBlock_NullEnvironmentVariableValue_ThrowsArgumentNullException()
    {
        var options = new PtyOptions(
            "cmd.exe",
            EnvironmentVariables: new Dictionary<string, string> { ["OMNI_NULL_VAR"] = null! });

        Assert.Throws<ArgumentNullException>(() =>
            ConPtyProcessConfig.BuildEnvironmentBlock(options, new Hashtable()));
    }

    [Fact]
    public void BuildEnvironmentBlock_OverridesInheritedCaseInsensitively()
    {
        var inherited = new Hashtable
        {
            ["term"] = "dumb",
            ["CUSTOM_KEY"] = "old",
        };
        var options = new PtyOptions(
            "cmd.exe",
            EnvironmentVariables: new Dictionary<string, string> { ["custom_key"] = "new" },
            Term: "xterm-256color");

        char[] block = ConPtyProcessConfig.BuildEnvironmentBlock(options, inherited);
        string[] entries = new string(block).TrimEnd('\0').Split('\0');

        Assert.Single(entries, e => e.StartsWith("TERM=", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => string.Equals(e, "TERM=xterm-256color", StringComparison.OrdinalIgnoreCase));
        Assert.Single(entries, e => e.StartsWith("custom_key=", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => string.Equals(e, "custom_key=new", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PtyOptions_FromShell_CopiesFieldsAndRespectsWorkingDirOverride()
    {
        var shell = new LocalShellInfo(
            "wsl:Ubuntu",
            "WSL: Ubuntu",
            @"C:\Windows\System32\wsl.exe",
            "-d Ubuntu",
            IsWsl: true,
            Kind: ShellKind.Wsl,
            WorkingDirectory: @"C:\Users\Test",
            IsDefault: false);

        PtyOptions defaultDir = PtyOptions.FromShell(shell);
        PtyOptions customDir = PtyOptions.FromShell(shell, @"D:\Work");

        Assert.Equal(shell.ExecutablePath, defaultDir.ExecutablePath);
        Assert.Equal(shell.Arguments, defaultDir.Arguments);
        Assert.Equal(@"C:\Users\Test", defaultDir.WorkingDirectory);
        Assert.Equal(@"D:\Work", customDir.WorkingDirectory);
    }

    [Fact]
    public void WslDistributionParser_Utf16LeBom_SpacesAndWsl1Wsl2_ParsesAccurately()
    {
        const string sample =
            "  NAME                       STATE           VERSION\r\n" +
            "* Ubuntu 24.04 LTS           Running         2\r\n" +
            "  Legacy Distro One          Stopped         1\r\n" +
            "  docker-desktop-data        Stopped         2\r\n\r\n";

        byte[] raw = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(sample)];
        IReadOnlyList<WslDistribution> distros = WslDistributionParser.Parse(raw);

        Assert.Equal(3, distros.Count);
        Assert.Equal(new WslDistribution("Ubuntu 24.04 LTS", "Running", 2, true), distros[0]);
        Assert.Equal(new WslDistribution("Legacy Distro One", "Stopped", 1, false), distros[1]);
        Assert.Equal(new WslDistribution("docker-desktop-data", "Stopped", 2, false), distros[2]);
    }

    [Fact]
    public void WslDistributionParser_Utf8WithBom_ParsesAccurately()
    {
        const string sample =
            "  NAME             STATE           VERSION\n" +
            "* Fedora Linux 40  Running         2\n";

        byte[] raw = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sample)];
        IReadOnlyList<WslDistribution> distros = WslDistributionParser.Parse(raw);

        Assert.Single(distros);
        Assert.Equal(new WslDistribution("Fedora Linux 40", "Running", 2, true), distros[0]);
    }

    [Theory]
    [InlineData("Error: 0x800701bc WSL 2 requires an update to its kernel component.\r\n")]
    [InlineData("The Windows Subsystem for Linux optional component is not enabled.\r\n")]
    [InlineData("  NAME   STATE   VERSION\r\n  BrokenRowOnlyTwoCols  Running\r\n  BadVer  Stopped  abc\r\n")]
    public void WslDistributionParser_ErrorOrMalformedOutput_ReturnsEmptyCleanly(string text)
    {
        IReadOnlyList<WslDistribution> distros = WslDistributionParser.ParseText(text);

        Assert.Empty(distros);
    }

    [Fact]
    public void WslDistributionParser_LocalizedGermanAndJapaneseHeaders_ParsesRows()
    {
        const string sample =
            "  名前               状態            バージョン\r\n" +
            "* Kali Linux         Stopped         2\r\n" +
            "  Alpine 3.20        Running         1\r\n";

        byte[] raw = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(sample)];
        IReadOnlyList<WslDistribution> distros = WslDistributionParser.Parse(raw);

        Assert.Equal(2, distros.Count);
        Assert.Equal(new WslDistribution("Kali Linux", "Stopped", 2, true), distros[0]);
        Assert.Equal(new WslDistribution("Alpine 3.20", "Running", 1, false), distros[1]);
    }

    [Fact]
    public async Task Detector_EmptyHost_ReturnsEmptyListWithoutThrowing()
    {
        var detector = new WindowsLocalShellDetector(
            _ => false,
            _ => null,
            (_, _) => Task.FromResult<byte[]?>(null));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        Assert.Empty(shells);
    }

    [Fact]
    public async Task Detector_CancelledToken_ThrowsOperationCanceledException()
    {
        var detector = new WindowsLocalShellDetector(TimeSpan.FromSeconds(2));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync(cts.Token));
    }

    [Fact]
    public async Task Detector_WslDistroWithMetacharacters_QuotesSafely()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows\System32\cmd.exe",
            @"C:\Windows\System32\wsl.exe",
        };
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = @"C:\Windows",
            ["USERPROFILE"] = @"C:\Users\QA",
            ["PATH"] = string.Empty,
        };
        byte[] wslBytes =
        [
            .. Encoding.Unicode.GetPreamble(),
            .. Encoding.Unicode.GetBytes(
                "  NAME              STATE      VERSION\r\n" +
                "* Dev & Test 2      Running    2\r\n"),
        ];

        var detector = new WindowsLocalShellDetector(
            files.Contains,
            key => env.GetValueOrDefault(key),
            (_, _) => Task.FromResult<byte[]?>(wslBytes));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        LocalShellInfo wsl = Assert.Single(shells, s => s.IsWsl);
        Assert.Equal(ShellKind.Wsl, wsl.Kind);
        Assert.Equal("-d \"Dev & Test 2\"", wsl.Arguments);
        Assert.Equal("wsl:Dev & Test 2", wsl.Id);
    }

    [Fact]
    public async Task Detector_RealWindowsHost_AllDetectedShellsHaveUniqueIdsAndValidFiles()
    {
        var detector = new WindowsLocalShellDetector(TimeSpan.FromSeconds(2));

        IReadOnlyList<LocalShellInfo> shells = await detector.DetectAsync();

        Assert.NotEmpty(shells);
        Assert.Equal(shells.Count, shells.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (LocalShellInfo shell in shells)
        {
            Assert.False(string.IsNullOrWhiteSpace(shell.Id));
            Assert.False(string.IsNullOrWhiteSpace(shell.DisplayName));
            Assert.True(File.Exists(shell.ExecutablePath), $"Missing shell executable: {shell.ExecutablePath}");
        }
    }
}
