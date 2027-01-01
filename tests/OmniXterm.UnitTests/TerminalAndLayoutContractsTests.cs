using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class TerminalAndLayoutContractsTests
{
    [Fact]
    public void Contracts_Csproj_Has_Zero_Package_And_Project_References_And_Targets_Net10()
    {
        string csprojPath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "OmniXterm.Contracts",
            "OmniXterm.Contracts.csproj");

        Assert.True(File.Exists(csprojPath), $"Expected csproj at {csprojPath}");

        XDocument doc = XDocument.Load(csprojPath);
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Empty(doc.Descendants("ProjectReference"));
        Assert.Empty(doc.Descendants("Reference"));

        string? tfm = doc.Descendants("TargetFramework").SingleOrDefault()?.Value;
        Assert.Equal("net10.0", tfm);
    }

    [Fact]
    public void Required_M1_Interfaces_Exist_In_Contracts_Assembly()
    {
        Assembly contractsAssembly = typeof(ITerminalParser).Assembly;
        Type[] requiredInterfaces =
        [
            typeof(ITerminalParser),
            typeof(IScreenBuffer),
            typeof(IPtySession),
            typeof(ITerminalHighlightEngine),
            typeof(ISplitLayoutNode),
        ];

        Assert.Equal("OmniXterm.Contracts", contractsAssembly.GetName().Name);
        foreach (Type contractType in requiredInterfaces)
        {
            Assert.True(contractType.IsInterface, $"{contractType.Name} must be an interface.");
            Assert.Equal(contractsAssembly, contractType.Assembly);
        }
    }

    [Fact]
    public void TerminalParser_Contract_Matches_FR02_Signatures()
    {
        Type type = typeof(ITerminalParser);

        MethodInfo? feed = type.GetMethod(nameof(ITerminalParser.Feed), [typeof(ReadOnlySpan<byte>)]);
        Assert.NotNull(feed);
        Assert.Equal(typeof(void), feed.ReturnType);

        MethodInfo? reset = type.GetMethod(nameof(ITerminalParser.Reset), Type.EmptyTypes);
        Assert.NotNull(reset);
        Assert.Equal(typeof(void), reset.ReturnType);

        Assert.Equal(typeof(Action<string>), type.GetEvent(nameof(ITerminalParser.TitleChanged))?.EventHandlerType);
        Assert.Equal(typeof(Action<string>), type.GetEvent(nameof(ITerminalParser.WorkingDirectoryChanged))?.EventHandlerType);
        Assert.Equal(typeof(Action<string>), type.GetEvent(nameof(ITerminalParser.ClipboardWriteRequested))?.EventHandlerType);
        Assert.Equal(typeof(Action), type.GetEvent(nameof(ITerminalParser.BellRang))?.EventHandlerType);
    }

    [Fact]
    public void ScreenBuffer_Contract_Matches_FR02_Signatures()
    {
        Type type = typeof(IScreenBuffer);

        Assert.True(typeof(IDisposable).IsAssignableFrom(type));
        Assert.Equal(typeof(int), type.GetProperty(nameof(IScreenBuffer.Columns))?.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty(nameof(IScreenBuffer.Rows))?.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty(nameof(IScreenBuffer.CursorX))?.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty(nameof(IScreenBuffer.CursorY))?.PropertyType);
        Assert.Equal(typeof(bool), type.GetProperty(nameof(IScreenBuffer.IsAltScreen))?.PropertyType);
        Assert.Equal(typeof(long), type.GetProperty(nameof(IScreenBuffer.TotalLines))?.PropertyType);

        MethodInfo? resize = type.GetMethod(nameof(IScreenBuffer.Resize), [typeof(int), typeof(int)]);
        Assert.NotNull(resize);
        Assert.Equal(typeof(void), resize.ReturnType);

        MethodInfo? getLine = type.GetMethod(nameof(IScreenBuffer.GetLineSpan), [typeof(long)]);
        Assert.NotNull(getLine);
        Assert.Equal(typeof(ReadOnlySpan<TerminalCell>), getLine.ReturnType);

        MethodInfo? search = type.GetMethod(
            nameof(IScreenBuffer.Search),
            [typeof(string), typeof(bool), typeof(bool), typeof(int)]);
        Assert.NotNull(search);
        Assert.Equal(typeof(IReadOnlyList<SearchMatch>), search.ReturnType);
        ParameterInfo maxMatchesParam = search.GetParameters()[3];
        Assert.True(maxMatchesParam.HasDefaultValue);
        Assert.Equal(10_000, maxMatchesParam.DefaultValue);
    }

    [Fact]
    public void PtySession_And_HighlightEngine_Contracts_Match_FR02_Signatures()
    {
        Type pty = typeof(IPtySession);
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(pty));
        Assert.Equal(typeof(string), pty.GetProperty(nameof(IPtySession.SessionId))?.PropertyType);
        Assert.Equal(typeof(Task), pty.GetMethod(nameof(IPtySession.StartAsync), [typeof(int), typeof(int), typeof(CancellationToken)])?.ReturnType);
        Assert.Equal(typeof(ValueTask), pty.GetMethod(nameof(IPtySession.WriteAsync), [typeof(ReadOnlyMemory<byte>), typeof(CancellationToken)])?.ReturnType);
        Assert.Equal(typeof(Task), pty.GetMethod(nameof(IPtySession.ResizeAsync), [typeof(int), typeof(int), typeof(CancellationToken)])?.ReturnType);
        Assert.Equal(typeof(Action<ReadOnlyMemory<byte>>), pty.GetEvent(nameof(IPtySession.DataReceived))?.EventHandlerType);
        Assert.Equal(typeof(Action<int>), pty.GetEvent(nameof(IPtySession.Exited))?.EventHandlerType);

        Type hl = typeof(ITerminalHighlightEngine);
        MethodInfo? setRules = hl.GetMethod(nameof(ITerminalHighlightEngine.SetRules), [typeof(IReadOnlyList<HighlightRule>)]);
        Assert.NotNull(setRules);
        Assert.Equal(typeof(void), setRules.ReturnType);

        MethodInfo? apply = hl.GetMethod(
            nameof(ITerminalHighlightEngine.ApplyHighlights),
            [typeof(ReadOnlySpan<char>), typeof(Span<TerminalCell>)]);
        Assert.NotNull(apply);
        Assert.Equal(typeof(void), apply.ReturnType);
    }

    [Fact]
    public void TerminalCell_Is_Blittable_Sequential_ValueType_And_Empty_Invariants_Hold()
    {
        Type cellType = typeof(TerminalCell);
        Assert.True(cellType.IsValueType);
        Assert.True(cellType.IsLayoutSequential);
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<TerminalCell>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<TerminalCellStyle>());
        Assert.True(Unsafe.SizeOf<TerminalCell>() <= 16);

        TerminalCell empty = TerminalCell.Empty;
        Assert.Equal(' ', empty.Rune);
        Assert.Equal(0u, empty.ForegroundRgba);
        Assert.Equal(0u, empty.BackgroundRgba);
        Assert.Equal(CellAttributes.None, empty.Attributes);
        Assert.Equal((byte)1, empty.Width);
        Assert.True(empty.IsEmpty);

        Assert.True(new TerminalCell(0, 0u, 0u, CellAttributes.None, 0).IsEmpty);
        Assert.False(new TerminalCell('A', 0u, 0u, CellAttributes.None, 1).IsEmpty);
        Assert.False(new TerminalCell(' ', 0xFF0000FFu, 0u, CellAttributes.None, 1).IsEmpty);
        Assert.False(new TerminalCell(' ', 0u, 0x00FF00FFu, CellAttributes.None, 1).IsEmpty);
        Assert.False(new TerminalCell(' ', 0u, 0u, CellAttributes.Bold, 1).IsEmpty);
        Assert.False(new TerminalCell(' ', 0u, 0u, CellAttributes.None, 2).IsEmpty);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0x00000000u, true)]
    [InlineData(255, 0, 0, 255, 0xFF0000FFu, false)]
    [InlineData(0x12, 0x34, 0x56, 0x78, 0x12345678u, false)]
    [InlineData(255, 255, 255, 255, 0xFFFFFFFFu, false)]
    public void TerminalColor_RoundTrips_Rgba_And_Tracks_Default(
        byte r,
        byte g,
        byte b,
        byte a,
        uint expectedRgba,
        bool expectedDefault)
    {
        var color = new TerminalColor(r, g, b, a);

        Assert.Equal(expectedDefault, color.IsDefault);
        Assert.Equal(expectedRgba, color.ToRgba());
        Assert.Equal(color, TerminalColor.FromRgba(expectedRgba));
    }

    [Fact]
    public void TerminalColor_Default_And_Opaque_Defaults_Are_Consistent()
    {
        Assert.True(TerminalColor.Default.IsDefault);
        Assert.Equal(0u, TerminalColor.Default.ToRgba());

        var opaque = new TerminalColor(10, 20, 30);
        Assert.Equal((byte)255, opaque.A);
        Assert.False(opaque.IsDefault);
        Assert.Equal(0x0A141EFFu, opaque.ToRgba());

        TerminalCellStyle defaultStyle = TerminalCellStyle.Default;
        Assert.Equal(0u, defaultStyle.ForegroundRgba);
        Assert.Equal(0u, defaultStyle.BackgroundRgba);
        Assert.Equal(CellAttributes.None, defaultStyle.Attributes);
    }

    [Fact]
    public void CellAttributes_Is_Flags_UShort_With_Distinct_BitFlags()
    {
        Type attrType = typeof(CellAttributes);
        Assert.Equal(typeof(ushort), Enum.GetUnderlyingType(attrType));
        Assert.NotNull(attrType.GetCustomAttribute<FlagsAttribute>());
        Assert.Equal((ushort)0, (ushort)CellAttributes.None);

        CellAttributes[] nonZeroFlags = Enum.GetValues<CellAttributes>()
            .Where(v => v != CellAttributes.None)
            .ToArray();

        ushort combined = 0;
        foreach (CellAttributes flag in nonZeroFlags)
        {
            ushort bits = (ushort)flag;
            Assert.True((bits & (bits - 1)) == 0, $"{flag} must be a single bit flag.");
            Assert.Equal(0, combined & bits);
            combined |= bits;
        }
    }

    [Theory]
    [InlineData(-10.0, 0.1)]
    [InlineData(0.0, 0.1)]
    [InlineData(0.0999, 0.1)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.5, 0.5)]
    [InlineData(0.9, 0.9)]
    [InlineData(0.9001, 0.9)]
    [InlineData(1.0, 0.9)]
    [InlineData(double.NegativeInfinity, 0.1)]
    [InlineData(double.PositiveInfinity, 0.9)]
    public void SplitBranchNode_ClampRatio_Enforces_Valid_Range(double input, double expected)
    {
        Assert.Equal(0.1, SplitBranchNode.MinSplitRatio);
        Assert.Equal(0.9, SplitBranchNode.MaxSplitRatio);
        Assert.Equal(expected, SplitBranchNode.ClampRatio(input));
    }

    [Fact]
    public void SplitLayoutNodes_Support_Recursive_Tree_And_Value_Equality()
    {
        var leaf1 = new SplitLeafNode("n1", "p1");
        var leaf2 = new SplitLeafNode("n2", "p2", "tab-1");
        var branchA = new SplitBranchNode("root", SplitOrientation.Horizontal, 0.5, leaf1, leaf2);
        var branchB = new SplitBranchNode("root", SplitOrientation.Horizontal, 0.5, leaf1, leaf2);

        ISplitLayoutNode asInterface = branchA;
        Assert.Equal("root", asInterface.NodeId);
        Assert.Null(leaf1.SessionTabId);
        Assert.Equal("tab-1", leaf2.SessionTabId);
        Assert.Equal(branchA, branchB);
        Assert.NotEqual(branchA, branchA with { Orientation = SplitOrientation.Vertical });
    }

    [Fact]
    public void Terminal_Models_Selection_Highlight_And_PtyOptions_Defaults_Hold()
    {
        var pt = new TerminalPoint(5, 10);
        Assert.True(new TerminalSelection(pt, pt, SelectionMode.Stream).IsEmpty);
        Assert.False(new TerminalSelection(pt, new TerminalPoint(5, 11), SelectionMode.Stream).IsEmpty);
        Assert.False(new TerminalSelection(pt, pt, SelectionMode.Word).IsEmpty);
        Assert.False(new TerminalSelection(pt, pt, SelectionMode.Line).IsEmpty);
        Assert.False(new TerminalSelection(pt, pt, SelectionMode.Block).IsEmpty);

        var rule = new HighlightRule("Err", "ERROR", 0xFF0000FFu, null, CellAttributes.Bold, 10);
        Assert.False(rule.CaseSensitive);
        Assert.True(rule.IsEnabled);
        Assert.True(HighlightProfile.AllBuiltIn.HasFlag(HighlightProfile.LinuxSyslog));
        Assert.True(HighlightProfile.AllBuiltIn.HasFlag(HighlightProfile.CiscoCli));

        var scrollback = new ScrollbackOptions();
        Assert.Equal(10_000, scrollback.HotRingCapacityLines);
        Assert.Equal(10_000, ScrollbackOptions.MinRecommendedLines);
        Assert.Equal(1_000_000, ScrollbackOptions.MaxSupportedLines);

        var shell = new LocalShellInfo("pwsh", "PowerShell", "pwsh.exe", "-NoLogo", false, ShellKind.PowerShellCore, "C:\\Work", true);
        PtyOptions fromDefault = PtyOptions.FromShell(shell);
        PtyOptions fromOverride = PtyOptions.FromShell(shell, "C:\\Override");
        Assert.Equal("pwsh.exe", fromDefault.ExecutablePath);
        Assert.Equal("-NoLogo", fromDefault.Arguments);
        Assert.Equal("C:\\Work", fromDefault.WorkingDirectory);
        Assert.Equal("xterm-256color", fromDefault.Term);
        Assert.Equal("C:\\Override", fromOverride.WorkingDirectory);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OmniXterm.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate OmniXterm.sln from test base directory.");
    }
}
