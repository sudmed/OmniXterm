using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class CliHookSecretProviderTests
{
    [Fact]
    public async Task ExecutesNonShellProcess_AndStripsTrailingNewline()
    {
        var profile = new CliSecretProfile(
            "dotnet-ver",
            "dotnet",
            ["--version"],
            TimeSpan.FromSeconds(5));

        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));
        Assert.Equal("cli", provider.Scheme);
        Assert.True(provider.IsUnlocked);

        using var secret = await provider.GetSecretAsync("dotnet-ver");
        Assert.NotNull(secret);
        var text = Encoding.UTF8.GetString(secret.SecretBytes);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotContain('\n', text);
        Assert.DoesNotContain('\r', text);
    }

    [Fact]
    public async Task NonZeroExitCode_ThrowsWithoutLeakingOutput()
    {
        var profile = new CliSecretProfile(
            "fail-cmd",
            "dotnet",
            ["omnix-nonexistent-subcommand-xyz"],
            TimeSpan.FromSeconds(5));

        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("fail-cmd"));
        Assert.Contains("fail-cmd", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("omnix-nonexistent-subcommand-xyz", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_KillsProcessTree_AndThrowsTimeoutException()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("ping", new[] { "-n", "10", "127.0.0.1" })
            : ("sleep", new[] { "10" });

        var profile = new CliSecretProfile(
            "slow-proc",
            exe,
            args,
            TimeSpan.FromMilliseconds(50));

        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));
        await Assert.ThrowsAsync<TimeoutException>(() => provider.GetSecretAsync("slow-proc"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("cmd")]
    [InlineData("cmd.exe")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("powershell.exe")]
    [InlineData("pwsh")]
    [InlineData("sh")]
    [InlineData("/bin/bash")]
    [InlineData("wscript.exe")]
    public async Task RejectsShellInterpretersAndEmptyExecutables(string executable)
    {
        var profile = new CliSecretProfile("bad", executable, ["{key}"]);
        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("bad/item"));
    }

    [Theory]
    [InlineData("hook.bat")]
    [InlineData("hook.CMD")]
    [InlineData(@"C:\tools\secret.cmd")]
    [InlineData("hook.bat.")]
    [InlineData("tool.com")]
    [InlineData("script.ps1")]
    [InlineData("script.vbs")]
    [InlineData("script.vbe")]
    [InlineData("script.js")]
    [InlineData("script.jse")]
    [InlineData("script.wsf")]
    [InlineData("script.wsh")]
    [InlineData("script.hta")]
    [InlineData("/usr/local/bin/fetch.sh")]
    [InlineData("fetch.bash")]
    [InlineData("fetch.zsh")]
    public async Task RejectsDisallowedScriptExtensions(string executable)
    {
        var profile = new CliSecretProfile("bad-script", executable, ["{key}"]);
        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("bad-script/item"));
    }

    [Fact]
    public async Task StdoutCapExceeded_ThrowsInvalidOperationExceptionPromptly_NotTimeout()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"oxv-big-stdout-{Guid.NewGuid():N}.txt");
        try
        {
            var line = new string('A', 1023) + "\n";
            await using (var writer = new StreamWriter(tempFile, append: false, Encoding.ASCII))
            {
                for (var i = 0; i < 1536; i++)
                {
                    await writer.WriteAsync(line);
                }
            }

            var (exe, args) = OperatingSystem.IsWindows()
                ? ("findstr", new[] { ".", tempFile })
                : ("cat", new[] { tempFile });

            var profile = new CliSecretProfile("huge-out", exe, args, TimeSpan.FromSeconds(10));
            var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("huge-out"));
            sw.Stop();

            Assert.Contains("maximum allowed size", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Expected prompt size-limit error, took {sw.Elapsed}.");
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void BuildStartInfo_UsesArgumentListOnly_AndPreservesInjectionPayloadsAsSingleLiteralArg()
    {
        const string payload = "foo; rm -rf / && calc.exe | whoami $(id)";
        var profile = new CliSecretProfile(
            "op",
            "op",
            ["read", "{key}"],
            TimeSpan.FromSeconds(5),
            new Dictionary<string, string> { ["OP_FORMAT"] = "raw" });

        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));
        var startInfo = provider.BuildStartInfo(profile, payload);

        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.Equal(string.Empty, startInfo.Arguments);
        Assert.Equal(["read", payload], startInfo.ArgumentList);
        Assert.Equal("raw", startInfo.Environment["OP_FORMAT"]);

        Assert.Throws<ArgumentException>(() => provider.BuildStartInfo(profile, "bad\nkey"));
        Assert.Throws<ArgumentException>(() => provider.BuildStartInfo(profile, "bad\0key"));
    }

    [Fact]
    public async Task RespectsEnterprisePolicyAndOptionsDisabledState()
    {
        var profile = new CliSecretProfile("dotnet-ver", "dotnet", ["--version"]);
        var policy = new StubPolicyService(new EnterprisePolicy(DisableExternalCliSecretProvider: true));
        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]), policy);

        Assert.False(provider.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("dotnet-ver"));
    }

    private sealed class StubPolicyService(EnterprisePolicy current) : IPolicyService
    {
        public EnterprisePolicy Current { get; } = current;

        public Task ReloadAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
