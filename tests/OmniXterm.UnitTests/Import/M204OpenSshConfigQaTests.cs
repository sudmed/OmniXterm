using System.Reflection;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions.OpenSsh;
using OmniXterm.UnitTests.Parsing;
using OmniXterm.UnitTests.Sessions;
using Xunit;

namespace OmniXterm.UnitTests.Import;

public sealed class M204OpenSshConfigQaTests : IDisposable
{
    private readonly string _tempDir;

    public M204OpenSshConfigQaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M204_SshQa_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Include_Conditional_Inside_Host_And_Match_Applies_Only_To_Matching_Hosts()
    {
        string sshDir = Path.Combine(_tempDir, ".ssh");
        string subDir = Path.Combine(sshDir, "cond");
        Directory.CreateDirectory(subDir);

        string prodInc = Path.Combine(subDir, "prod-only.conf");
        await File.WriteAllTextAsync(prodInc, """
            User prod-conditional
            Port 2299
            RemoteForward 9090 127.0.0.1:9000
            """);

        string configPath = Path.Combine(sshDir, "config");
        await File.WriteAllTextAsync(configPath, """
            Host prod-api
                HostName 192.0.2.101

            Host dev-api
                HostName 192.0.2.102

            Host prod-*
                Include cond/prod-only.conf

            Host *
                User generic-user
                Port 22
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        SessionDefinition prod = Assert.Single(snapshot.Sessions, s => s.Name == "prod-api");
        Assert.Equal("prod-conditional", prod.Overrides?.Username);
        Assert.Equal(2299, prod.Port);
        Assert.Equal("9090 127.0.0.1:9000", prod.ProtocolOptions?[ProtocolOptionKeys.RemoteForward]);

        SessionDefinition dev = Assert.Single(snapshot.Sessions, s => s.Name == "dev-api");
        Assert.Equal("generic-user", dev.Overrides?.Username);
        Assert.Equal(22, dev.Port);
        Assert.False(dev.ProtocolOptions?.ContainsKey(ProtocolOptionKeys.RemoteForward) ?? false);
    }

    [Fact]
    public async Task Include_SelfCycle_ThreeWayCycle_And_BoundedDepth_Do_Not_Hang_Or_Overflow()
    {
        string dir = Path.Combine(_tempDir, "cycles");
        Directory.CreateDirectory(dir);

        // Self-cycle + 3-way cycle
        string a = Path.Combine(dir, "a.conf");
        string b = Path.Combine(dir, "b.conf");
        string c = Path.Combine(dir, "c.conf");
        await File.WriteAllTextAsync(a, "Include a.conf\nInclude b.conf\nHost node-a\n  HostName 192.0.2.1\n");
        await File.WriteAllTextAsync(b, "Include c.conf\nHost node-b\n  HostName 192.0.2.2\n");
        await File.WriteAllTextAsync(c, "Include a.conf\nHost node-c\n  HostName 192.0.2.3\n");

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot cyclic = await parser.ParseAsync(a);

        Assert.Equal(3, cyclic.Sessions.Count);
        Assert.Contains(cyclic.Warnings, w => w.Message.Contains("Cyclic", StringComparison.OrdinalIgnoreCase));

        // Deep chain (> 20 levels)
        string deepDir = Path.Combine(_tempDir, "deep");
        Directory.CreateDirectory(deepDir);
        for (int i = 0; i < 25; i++)
        {
            string file = Path.Combine(deepDir, $"level-{i:D2}.conf");
            string content = i < 24
                ? $"Include level-{i + 1:D2}.conf\nHost h{i}\n  HostName 192.0.2.{(i % 200) + 1}\n"
                : $"Host h{i}\n  HostName 192.0.2.250\n";
            await File.WriteAllTextAsync(file, content);
        }

        OpenSshConfigSnapshot deep = await parser.ParseAsync(Path.Combine(deepDir, "level-00.conf"));
        Assert.NotEmpty(deep.Sessions);
        Assert.Contains(deep.Warnings, w => w.Message.Contains("depth", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MatchExec_All_Variants_Never_Execute_And_Emit_Warnings()
    {
        string marker1 = Path.Combine(_tempDir, "m1.txt");
        string marker2 = Path.Combine(_tempDir, "m2.txt");
        string marker3 = Path.Combine(_tempDir, "m3.txt");
        string configPath = Path.Combine(_tempDir, "match_exec_config");

        await File.WriteAllTextAsync(configPath, $"""
            Host target-01
                HostName 192.0.2.50

            Match exec "cmd /c echo x > \"{marker1}\""
                User bad1
                Port 1111

            Match host * exec "powershell -NoProfile -Command \"Set-Content '{marker2}' 'bad'\""
                User bad2
                Port 2222

            MATCH all EXEC "cmd /c echo z > \"{marker3}\""
                User bad3
                Port 3333

            Match host 192.0.2.* user safeops
                Port 2244

            Host target-01
                User safeops
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        Assert.False(File.Exists(marker1));
        Assert.False(File.Exists(marker2));
        Assert.False(File.Exists(marker3));

        int execWarnings = snapshot.Warnings.Count(w => w.Message.Contains("Match exec", StringComparison.OrdinalIgnoreCase));
        Assert.True(execWarnings >= 3, $"Expected at least 3 Match exec warnings, got {execWarnings}.");

        SessionDefinition target = Assert.Single(snapshot.Sessions);
        Assert.Equal("safeops", target.Overrides?.Username);
        Assert.NotEqual(1111, target.Port);
        Assert.NotEqual(2222, target.Port);
        Assert.NotEqual(3333, target.Port);
    }

    [Fact]
    public async Task ProxyJump_Handles_MultiHop_Ipv6Brackets_And_None()
    {
        string configPath = Path.Combine(_tempDir, "proxyjump_config");
        await File.WriteAllTextAsync(configPath, """
            Host multi-hop
                HostName 192.0.2.60
                ProxyJump jump1@bastion1.example:2201,jump2@bastion2.example:2202

            Host ipv6-port
                HostName 192.0.2.61
                ProxyJump v6user@[2001:db8::1]:2222

            Host ipv6-default-port
                HostName 192.0.2.62
                ProxyJump [2001:db8::2]

            Host direct-node
                HostName 192.0.2.63
                ProxyJump none

            Host *
                ProxyJump fallback-bastion.example
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        SessionDefinition multi = Assert.Single(snapshot.Sessions, s => s.Name == "multi-hop");
        Assert.Equal(ProxyConfig.TypeJumpHost, multi.Overrides?.Proxy?.Type);
        Assert.Equal("bastion1.example", multi.Overrides?.Proxy?.Host);
        Assert.Equal(2201, multi.Overrides?.Proxy?.Port);
        Assert.Equal("jump1@bastion1.example:2201,jump2@bastion2.example:2202", multi.ProtocolOptions?[ProtocolOptionKeys.ProxyJump]);

        SessionDefinition v6Port = Assert.Single(snapshot.Sessions, s => s.Name == "ipv6-port");
        Assert.Equal(ProxyConfig.TypeJumpHost, v6Port.Overrides?.Proxy?.Type);
        Assert.Equal("2001:db8::1", v6Port.Overrides?.Proxy?.Host);
        Assert.Equal(2222, v6Port.Overrides?.Proxy?.Port);

        SessionDefinition v6Default = Assert.Single(snapshot.Sessions, s => s.Name == "ipv6-default-port");
        Assert.Equal(ProxyConfig.TypeJumpHost, v6Default.Overrides?.Proxy?.Type);
        Assert.Equal("2001:db8::2", v6Default.Overrides?.Proxy?.Host);
        Assert.Equal(22, v6Default.Overrides?.Proxy?.Port);

        SessionDefinition direct = Assert.Single(snapshot.Sessions, s => s.Name == "direct-node");
        Assert.Null(direct.Overrides?.Proxy);
        Assert.False(direct.ProtocolOptions?.ContainsKey(ProtocolOptionKeys.ProxyJump) ?? false);
    }

    [Fact]
    public async Task Wildcards_QuestionMark_Negation_EqualsSyntax_And_MissingFile_Work_Cleanly()
    {
        string configPath = Path.Combine(_tempDir, "wildcards_config");
        await File.WriteAllTextAsync(configPath, """
            # Comment line
            Host web-1 web-2 web-10
                HostName=192.0.2.70

            Host web-? !web-2
                Port=2277
                User="single-digit-ops"

            Host *
                Port=22
                User=fallback
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        Assert.Equal(3, snapshot.Sessions.Count);
        Assert.Equal(2277, Assert.Single(snapshot.Sessions, s => s.Name == "web-1").Port);
        Assert.Equal("single-digit-ops", Assert.Single(snapshot.Sessions, s => s.Name == "web-1").Overrides?.Username);
        Assert.Equal(22, Assert.Single(snapshot.Sessions, s => s.Name == "web-2").Port);
        Assert.Equal("fallback", Assert.Single(snapshot.Sessions, s => s.Name == "web-2").Overrides?.Username);
        Assert.Equal(22, Assert.Single(snapshot.Sessions, s => s.Name == "web-10").Port);

        OpenSshConfigSnapshot missing = await parser.ParseAsync(Path.Combine(_tempDir, "does-not-exist"));
        Assert.Empty(missing.Sessions);
        Assert.Equal("OpenSSH Config", missing.VirtualFolder.Name);
        Assert.True(missing.VirtualFolder.IsReadOnly);
    }

    [Fact]
    public void PerformanceBenchmarks_Are_Isolated_In_SerialPerformanceBenchmarks_Collection()
    {
        CollectionDefinitionAttribute? defAttr = typeof(SerialPerformanceBenchmarksCollection)
            .GetCustomAttribute<CollectionDefinitionAttribute>();
        Assert.NotNull(defAttr);
        Assert.True(defAttr.DisableParallelization);

        Type[] benchmarkTypes =
        [
            typeof(VtParserFuzzAndBenchmarkTests),
            typeof(YamlSessionRepositoryBenchmarkTests),
            typeof(SessionSearchServiceTests),
        ];

        foreach (Type benchType in benchmarkTypes)
        {
            CustomAttributeData? collectionAttr = benchType.CustomAttributes
                .FirstOrDefault(a => a.AttributeType == typeof(CollectionAttribute));
            Assert.NotNull(collectionAttr);
            Assert.Equal("SerialPerformanceBenchmarks", collectionAttr.ConstructorArguments[0].Value);
        }
    }
}
