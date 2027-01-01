using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Security;
using OmniXterm.Core.Sessions;
using OmniXterm.Protocols.Local.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class M203ExternalSecretsQaTests : IDisposable
{
    private const string Canary = "OMNIX_CANARY_M203_918273";
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-m203-qa-{Guid.NewGuid():N}");

    public M203ExternalSecretsQaTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task CanaryZeroLeak_ExternalProviders_NeverLeakToSerilogOrSessionsYaml()
    {
        var dbPath = Path.Combine(_tempDir, "canary-m203.kdbx");
        var entryId = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase(
            "QaMaster#203", null, [new TestKdbxEntry("Prod", entryId, "ssh", "deploy", Canary)]));

        using var keepass = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        Assert.True(await keepass.UnlockAsync("QaMaster#203".AsMemory()));
        var wincredStore = new QaCredentialStore(true);
        wincredStore.WriteGeneric("qa/win-target", "ops", Encoding.UTF8.GetBytes(Canary));
        var redactor = new SecretRedactor();
        var resolver = new SecretResolver([keepass, new WindowsCredentialSecretProvider(wincredStore)], redactor);

        Assert.True(CredentialReference.TryParse("keepass://Prod/ssh", out var kpRef));
        Assert.True(CredentialReference.TryParse("wincred://qa/win-target", out var wcRef));
        using var s1 = await resolver.ResolveAsync(kpRef.ToString());
        using var s2 = await resolver.ResolveAsync(wcRef.ToString());
        Assert.Equal(Canary, Encoding.UTF8.GetString(s1!.SecretBytes));
        Assert.Equal(Canary, Encoding.UTF8.GetString(s2!.SecretBytes));

        await AssertSessionsYamlZeroLeakAsync(kpRef, wcRef);
        AssertSerilogZeroLeak(redactor);
    }

    private async Task AssertSessionsYamlZeroLeakAsync(CredentialReference kpRef, CredentialReference wcRef)
    {
        var sessionsPath = Path.Combine(_tempDir, "sessions.yaml");
        using var repo = new YamlSessionRepository(sessionsPath);
        var snapshot = new SessionTreeSnapshot(
            SessionTreeSnapshot.CurrentSchemaVersion,
            [new SessionFolder("f1", null, "Prod")],
            [
                new SessionDefinition("s1", "f1", "CanaryKp", ProtocolType.Ssh, "10.0.0.1", 22,
                    new SessionOverrides("deploy", kpRef.ToString())),
                new SessionDefinition("s2", "f1", "CanaryWc", ProtocolType.Ssh, "10.0.0.2", 22,
                    new SessionOverrides("ops", wcRef.ToString())),
            ]);

        await repo.SaveAsync(snapshot);
        var yaml = await File.ReadAllTextAsync(sessionsPath);
        Assert.DoesNotContain(Canary, yaml, StringComparison.Ordinal);
        Assert.Contains(kpRef.ToString(), yaml, StringComparison.Ordinal);
        Assert.Contains(wcRef.ToString(), yaml, StringComparison.Ordinal);
    }

    private static void AssertSerilogZeroLeak(ISecretRedactor redactor)
    {
        using var writer = new StringWriter();
        var capturingSink = new CapturingTextSink(writer);
        using var logger = new LoggerConfiguration()
            .Enrich.With(new SecretRedactingEnricher(redactor))
            .WriteTo.Sink(new SecretRedactingSink(capturingSink, redactor))
            .CreateLogger();

        logger.Information("Login token={Secret} meta={@Meta}", Canary, new { Token = Canary, Items = new[] { Canary } });
        logger.Warning($"Inline secret={Canary}");
        logger.Error(new InvalidOperationException($"Auth failed with {Canary}"), "Connection error");

        var rendered = writer.ToString();
        Assert.DoesNotContain(Canary, rendered, StringComparison.Ordinal);
        Assert.Contains(ISecretRedactor.DefaultMask, rendered, StringComparison.Ordinal);
        Assert.All(capturingSink.Events, evt =>
        {
            Assert.DoesNotContain(Canary, evt.RenderMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.DoesNotContain(Canary, evt.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
            foreach (var prop in evt.Properties.Values) Assert.DoesNotContain(Canary, prop.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Kdbx4_HeaderHmacAndPayloadTampering_ThrowCryptographicException()
    {
        var dbPath = Path.Combine(_tempDir, "hmac-tamper.kdbx");
        var original = Kdbx4TestBuilder.BuildDatabase("Tamper#203", null,
            [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "Val")]);

        var headerEnd = FindKdbx4HeaderEndOffset(original);
        (string Label, int Offset)[] targets =
        [
            ("outer-header", 20), ("header-sha256", headerEnd), ("header-hmac", headerEnd + 32),
            ("payload-block0-hmac", headerEnd + 64), ("payload-block0-data", original.Length - 40), ("payload-endblock-hmac", original.Length - 10),
        ];

        foreach (var (label, offset) in targets)
        {
            var tampered = (byte[])original.Clone();
            tampered[offset] ^= 0x01;
            await File.WriteAllBytesAsync(dbPath, tampered);

            using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
            var ex = await Record.ExceptionAsync(() => provider.UnlockAsync("Tamper#203".AsMemory()));
            Assert.True(ex is CryptographicException, $"Expected CryptographicException for {label} (offset {offset}), got {ex?.GetType().Name ?? "<none>"}");
            Assert.False(provider.IsUnlocked);
        }
    }

    [Fact]
    public async Task Kdbx4_WrongPassword_XxeDoctype_And_ExcessiveKdf_AreRejected()
    {
        var entry = new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", Canary);
        var validPath = Path.Combine(_tempDir, "wrong-pw.kdbx");
        await File.WriteAllBytesAsync(validPath, Kdbx4TestBuilder.BuildDatabase("Correct#1", null, [entry]));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(validPath)))
        {
            Assert.False(await p.UnlockAsync("Wrong#1".AsMemory()));
            Assert.False(p.IsUnlocked);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => p.GetSecretAsync("k"));
            Assert.DoesNotContain(Canary, ex.Message, StringComparison.Ordinal);
        }

        var xxePath = Path.Combine(_tempDir, "xxe-m203.kdbx");
        const string xxe = "<?xml version=\"1.0\"?><!DOCTYPE root [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><KeePassFile><Root/></KeePassFile>";
        await File.WriteAllBytesAsync(xxePath, Kdbx4TestBuilder.BuildDatabase("Pw", null, [entry], customXmlOverride: xxe));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(xxePath)))
        {
            await Assert.ThrowsAsync<XmlException>(() => p.UnlockAsync("Pw".AsMemory()));
        }

        var dosPath = Path.Combine(_tempDir, "dos-m203.kdbx");
        await File.WriteAllBytesAsync(dosPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw", null, [entry], kdfMemoryBytes: 1024UL * 1024UL * 1024UL));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dosPath)))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => p.UnlockAsync("Pw".AsMemory()));
        }
    }

    [Fact]
    public async Task Kdbx4_SecretEntryDispose_ZeroesBuffer_And_LockBlocksAccess()
    {
        var dbPath = Path.Combine(_tempDir, "zero-m203.kdbx");
        var entry = new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "item", "u", Canary);
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase("Pw#1", null, [entry]));

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        Assert.True(await provider.UnlockAsync("Pw#1".AsMemory()));

        var secret = await provider.GetSecretAsync("item");
        Assert.NotNull(secret);
        var rawBuffer = secret.SecretBytes;
        Assert.Equal(Canary, Encoding.UTF8.GetString(rawBuffer));
        secret.Dispose();
        Assert.All(rawBuffer, b => Assert.Equal(0, b));

        provider.Lock();
        Assert.False(provider.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetSecretAsync("item"));
    }

    [Theory]
    [InlineData("foo & echo PWNED")]
    [InlineData("$(whoami)")]
    [InlineData("; calc")]
    [InlineData("item | dir && id")]
    public void CliHook_Metacharacters_ArePassedLiterallyViaArgumentList(string payload)
    {
        var profile = new CliSecretProfile("vault", "vault", ["kv", "get", "-field=pw", "{key}"]);
        var provider = new CliHookSecretProvider(new CliSecretProviderOptions([profile]));

        var startInfo = provider.BuildStartInfo(profile, payload);

        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.Equal(string.Empty, startInfo.Arguments);
        Assert.Equal(["kv", "get", "-field=pw", payload], startInfo.ArgumentList);
    }

    [Theory]
    [InlineData("cmd.exe")]
    [InlineData("cmd")]
    [InlineData("/bin/sh")]
    [InlineData("powershell.exe")]
    public async Task CliHook_ShellInterpreters_And_PolicyBlock_AreRejected(string shellExe)
    {
        var blockedProfile = new CliSecretProfile("blocked", shellExe, ["{key}"]);
        var shellProvider = new CliHookSecretProvider(new CliSecretProviderOptions([blockedProfile]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => shellProvider.GetSecretAsync("blocked/key"));

        var validProfile = new CliSecretProfile("dotnet-ver", "dotnet", ["--version"]);
        var policy = new QaPolicyService(new EnterprisePolicy(DisableExternalCliSecretProvider: true));
        var disabledProvider = new CliHookSecretProvider(new CliSecretProviderOptions([validProfile]), policy);
        Assert.False(disabledProvider.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => disabledProvider.GetSecretAsync("dotnet-ver"));
    }

    [Fact]
    public async Task CliHook_TimeoutTerminatesHungChild_And_FailureNeverLeaksSecretOutput()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("ping", new[] { "-n", "15", "127.0.0.1" })
            : ("sleep", new[] { "15" });
        var slowProfile = new CliSecretProfile("hung", exe, args, TimeSpan.FromMilliseconds(80));
        var slowProvider = new CliHookSecretProvider(new CliSecretProviderOptions([slowProfile]));

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => slowProvider.GetSecretAsync("hung"));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Hung child took {sw.Elapsed}");

        var failProfile = new CliSecretProfile("leak-test", "dotnet", [$"--omnix-unknown-{Canary}"], TimeSpan.FromSeconds(5));
        var failProvider = new CliHookSecretProvider(new CliSecretProviderOptions([failProfile]));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => failProvider.GetSecretAsync("leak-test"));
        Assert.DoesNotContain(Canary, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WinCred_MockStore_ResolvesZeroesAndHonorsUnsupportedState()
    {
        var store = new QaCredentialStore(isSupported: true);
        store.WriteGeneric("qa/mock-target", "qa-user", Encoding.UTF8.GetBytes(Canary));

        var provider = new WindowsCredentialSecretProvider(store);
        Assert.True(provider.IsUnlocked);
        Assert.Null(await provider.GetSecretAsync("qa/nonexistent"));

        var entry = await provider.GetSecretAsync("//qa/mock-target");
        Assert.NotNull(entry);
        Assert.Equal("qa-user", entry.Username);
        var raw = entry.SecretBytes;
        Assert.Equal(Canary, Encoding.UTF8.GetString(raw));
        entry.Dispose();
        Assert.All(raw, b => Assert.Equal(0, b));

        var unsupported = new WindowsCredentialSecretProvider(new QaCredentialStore(isSupported: false));
        Assert.False(unsupported.IsUnlocked);
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => unsupported.GetSecretAsync("qa/mock-target"));
    }

    [Fact]
    public async Task WinCred_RealWin32Lifecycle_WritesReadsAndDeletesWithCleanup()
    {
        var store = new WindowsCredentialStore();
        Assert.Equal(OperatingSystem.IsWindows(), store.IsSupported);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() => store.ReadGeneric("OmniXterm_QA_NonWin"));
            return;
        }

        var target = $"OmniXterm_QA_Test_{Guid.NewGuid():N}";
        try
        {
            store.WriteGeneric(target, "qa-win-user", Encoding.UTF8.GetBytes(Canary));
            using var record = store.ReadGeneric(target);
            Assert.NotNull(record);
            Assert.Equal("qa-win-user", record.UserName);
            Assert.Equal(Canary, Encoding.UTF8.GetString(record.SecretBytes));

            var provider = new WindowsCredentialSecretProvider(store);
            var entry = await provider.GetSecretAsync(target);
            Assert.NotNull(entry);
            var raw = entry.SecretBytes;
            Assert.Equal(Canary, Encoding.UTF8.GetString(raw));
            entry.Dispose();
            Assert.All(raw, b => Assert.Equal(0, b));

            Assert.True(store.DeleteGeneric(target));
            Assert.Null(store.ReadGeneric(target));
            Assert.False(store.DeleteGeneric(target));
        }
        finally
        {
            store.DeleteGeneric(target);
        }
    }

    private static int FindKdbx4HeaderEndOffset(byte[] kdbx)
    {
        var pos = 12;
        while (pos < kdbx.Length)
        {
            var id = kdbx[pos++];
            pos += 4 + BinaryPrimitives.ReadInt32LittleEndian(kdbx.AsSpan(pos, 4));
            if (id == 0) return pos;
        }
        throw new InvalidDataException("KDBX4 end-of-header marker not found.");
    }

    private sealed class CapturingTextSink(TextWriter writer) : ILogEventSink
    {
        private readonly MessageTemplateTextFormatter _formatter =
            new("{Level:u3} {Message:lj} {Properties:j}{NewLine}{Exception}", CultureInfo.InvariantCulture);
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) { Events.Add(logEvent); _formatter.Format(logEvent, writer); }
    }

    private sealed class QaPolicyService(EnterprisePolicy current) : IPolicyService
    {
        public EnterprisePolicy Current { get; } = current;
        public Task ReloadAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class QaCredentialStore(bool isSupported) : IWindowsCredentialStore
    {
        private readonly Dictionary<string, (string? User, byte[] Secret)> _items = new(StringComparer.Ordinal);
        public bool IsSupported { get; } = isSupported;
        public WindowsCredentialRecord? ReadGeneric(string targetName) => !IsSupported
            ? throw new PlatformNotSupportedException()
            : _items.TryGetValue(targetName, out var e) ? new WindowsCredentialRecord(targetName, e.User, e.Secret.ToArray()) : null;
        public void WriteGeneric(string targetName, string? userName, ReadOnlySpan<byte> secretBytes)
        {
            if (!IsSupported) throw new PlatformNotSupportedException();
            _items[targetName] = (userName, secretBytes.ToArray());
        }
        public bool DeleteGeneric(string targetName) => !IsSupported ? throw new PlatformNotSupportedException() : _items.Remove(targetName);
    }
}
