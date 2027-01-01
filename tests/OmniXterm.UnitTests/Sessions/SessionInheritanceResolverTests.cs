using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

public sealed class SessionInheritanceResolverTests
{
    private readonly SessionInheritanceResolver _resolver = new();

    [Fact]
    public void ResolveEffective_Merges_Three_Level_Folder_Hierarchy_Without_Mutating_Sources()
    {
        var rootTags = new List<string> { "corp", "ssh" };
        var rootEnv = new Dictionary<string, string> { ["TERM"] = "xterm", ["REGION"] = "global" };
        var rootFolder = new SessionFolder(
            "f-root",
            null,
            "Corporate",
            Overrides: new SessionOverrides(
                Username: "root-user",
                CredentialRef: "vault:root-key",
                ThemeName: "FluentLight",
                FontFamily: "Consolas",
                FontSize: 12.0,
                SftpAutoOpen: true,
                X11Forwarding: true,
                KeepAliveSeconds: 60,
                Tags: rootTags,
                EnvironmentVariables: rootEnv));

        var midEnv = new Dictionary<string, string> { ["REGION"] = "eu-west", ["TIER"] = "mid" };
        var midFolder = new SessionFolder(
            "f-eu",
            "f-root",
            "EU-West",
            Overrides: new SessionOverrides(
                Username: "eu-ops",
                Proxy: new ProxyConfig(ProxyConfig.TypeJumpHost, JumpSessionId: "s-bastion"),
                ThemeName: "FluentDark",
                X11Forwarding: false,
                Tags: ["eu", "SSH"], // "SSH" should deduplicate case-insensitively with "ssh"
                EnvironmentVariables: midEnv));

        var leafFolder = new SessionFolder(
            "f-prod",
            "f-eu",
            "Production",
            IsReadOnly: true,
            Overrides: new SessionOverrides(
                FontSize: 15.5,
                KeepAliveSeconds: 15,
                Tags: ["prod"]));

        var sessionEnv = new Dictionary<string, string> { ["TIER"] = "web", ["APP"] = "nginx" };
        var sessionOpts = new Dictionary<string, string> { [ProtocolOptionKeys.AllowLegacyCrypto] = "false" };
        var session = new SessionDefinition(
            "s-web01",
            "f-prod",
            "web-01",
            ProtocolType.Ssh,
            "10.10.0.15",
            22,
            Overrides: new SessionOverrides(
                CredentialRef: "wincred:prod/web01",
                Tags: ["nginx"],
                EnvironmentVariables: sessionEnv),
            IsFavorite: true,
            Notes: "Primary edge node",
            ProtocolOptions: sessionOpts);

        var snapshot = new SessionTreeSnapshot(
            SessionTreeSnapshot.CurrentSchemaVersion,
            [rootFolder, midFolder, leafFolder],
            [session]);

        EffectiveSession effective = _resolver.ResolveEffective(snapshot, "s-web01");

        Assert.Equal("eu-ops", effective.Username);
        Assert.Equal("wincred:prod/web01", effective.CredentialRef);
        Assert.Equal(ProxyConfig.TypeJumpHost, effective.Proxy?.Type);
        Assert.Equal("s-bastion", effective.Proxy?.JumpSessionId);
        Assert.Equal("FluentDark", effective.ThemeName);
        Assert.Equal("Consolas", effective.FontFamily);
        Assert.Equal(15.5, effective.FontSize);
        Assert.True(effective.SftpAutoOpen);
        Assert.False(effective.X11Forwarding);
        Assert.Equal(15, effective.KeepAliveSeconds);
        Assert.True(effective.IsFavorite);
        Assert.True(effective.IsReadOnly);
        Assert.Equal("Primary edge node", effective.Notes);

        Assert.Equal(["corp", "ssh", "eu", "prod", "nginx"], effective.Tags);
        Assert.Equal("xterm", effective.EnvironmentVariables["TERM"]);
        Assert.Equal("eu-west", effective.EnvironmentVariables["REGION"]);
        Assert.Equal("web", effective.EnvironmentVariables["TIER"]);
        Assert.Equal("nginx", effective.EnvironmentVariables["APP"]);
        Assert.Equal("false", effective.ProtocolOptions[ProtocolOptionKeys.AllowLegacyCrypto]);

        // Source collections must remain completely unmutated
        Assert.Equal(["corp", "ssh"], rootTags);
        Assert.Equal("global", rootEnv["REGION"]);
        Assert.Equal("mid", midEnv["TIER"]);
        Assert.Equal(2, sessionEnv.Count);
    }

    [Fact]
    public void ResolveEffective_Uses_Defaults_When_No_Overrides_Exist()
    {
        var session = new SessionDefinition("s-1", null, "local", ProtocolType.LocalShell, "localhost", 0);
        var snapshot = new SessionTreeSnapshot(1, [], [session]);

        EffectiveSession effective = _resolver.ResolveEffective(snapshot, "s-1");

        Assert.Null(effective.Username);
        Assert.Null(effective.CredentialRef);
        Assert.Null(effective.Proxy);
        Assert.Equal(EffectiveSession.DefaultThemeName, effective.ThemeName);
        Assert.Equal(EffectiveSession.DefaultFontFamily, effective.FontFamily);
        Assert.Equal(EffectiveSession.DefaultFontSize, effective.FontSize);
        Assert.Equal(EffectiveSession.DefaultKeepAliveSeconds, effective.KeepAliveSeconds);
        Assert.False(effective.SftpAutoOpen);
        Assert.False(effective.X11Forwarding);
        Assert.Empty(effective.Tags);
        Assert.Empty(effective.EnvironmentVariables);
        Assert.Empty(effective.ProtocolOptions);
    }

    [Fact]
    public void ResolveEffective_Throws_On_Folder_Cycle_And_Missing_Session()
    {
        var f1 = new SessionFolder("f-1", "f-2", "A");
        var f2 = new SessionFolder("f-2", "f-1", "B");
        var s1 = new SessionDefinition("s-1", "f-1", "node", ProtocolType.Ssh, "10.0.0.1", 22);
        var snapshot = new SessionTreeSnapshot(1, [f1, f2], [s1]);

        Assert.Throws<InvalidOperationException>(() => _resolver.ResolveEffective(snapshot, "s-1"));
        Assert.Throws<KeyNotFoundException>(() => _resolver.ResolveEffective(snapshot, "missing"));
    }
}
