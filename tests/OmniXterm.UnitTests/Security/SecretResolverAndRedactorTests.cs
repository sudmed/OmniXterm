using System.Globalization;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Security;
using OmniXterm.Core.Sessions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class SecretResolverAndRedactorTests : IDisposable
{
    private const string CanarySecret = "OMNIX_CANARY_EXT_SECRET_7731";
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-res-{Guid.NewGuid():N}");

    public SecretResolverAndRedactorTests()
    {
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
    public async Task SecretResolver_RoutesAllSupportedSchemes_AndValidatesInput()
    {
        var vault = new FakeProvider(CredentialSchemes.Vault, "v-key", "vault-secret");
        var wincred = new FakeProvider(CredentialSchemes.WinCred, "wc-target", "wincred-secret");
        var keepass = new FakeProvider(CredentialSchemes.KeePass, "Prod/ssh", "keepass-secret");
        var cli = new FakeProvider(CredentialSchemes.Cli, "op/item", "cli-secret");

        var redactor = new SecretRedactor();
        var resolver = new SecretResolver([vault, wincred, keepass, cli], redactor);

        using (var s1 = await resolver.ResolveAsync("vault://v-key"))
        using (var s2 = await resolver.ResolveAsync("wincred://wc-target"))
        using (var s3 = await resolver.ResolveAsync("keepass://Prod/ssh"))
        using (var s4 = await resolver.ResolveAsync("cli:op/item"))
        {
            Assert.Equal("vault-secret", Encoding.UTF8.GetString(s1!.SecretBytes));
            Assert.Equal("wincred-secret", Encoding.UTF8.GetString(s2!.SecretBytes));
            Assert.Equal("keepass-secret", Encoding.UTF8.GetString(s3!.SecretBytes));
            Assert.Equal("cli-secret", Encoding.UTF8.GetString(s4!.SecretBytes));
        }

        Assert.Equal("[REDACTED]", redactor.Redact("keepass-secret"));
        await Assert.ThrowsAsync<ArgumentException>(() => resolver.ResolveAsync("invalid-ref"));
        await Assert.ThrowsAsync<NotSupportedException>(() => resolver.ResolveAsync("unknown://item"));
    }

    [Fact]
    public void SecretRedactor_RedactsLongestFirst_AndClearsState()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("ABC".AsSpan());
        redactor.RegisterSecret("ABCDEF".AsSpan());

        Assert.Equal("token=[REDACTED]-end", redactor.Redact("token=ABCDEF-end"));
        Assert.Equal("a=[REDACTED] b=[REDACTED]", redactor.Redact("a=ABC b=ABCDEF"));

        redactor.ClearRegisteredSecrets();
        Assert.Equal("token=ABCDEF-end", redactor.Redact("token=ABCDEF-end"));
    }

    [Fact]
    public async Task CanaryZeroLeak_SecretNeverAppearsInSerilogOrSessionsYaml()
    {
        var dbPath = Path.Combine(_tempDir, "canary.kdbx");
        var entries = new[]
        {
            new TestKdbxEntry("Prod", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "canary", "deploy", CanarySecret),
        };
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase("DbMaster#1", null, entries));

        using var keepass = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        Assert.True(await keepass.UnlockAsync("DbMaster#1".AsMemory()));

        var redactor = new SecretRedactor();
        var resolver = new SecretResolver([keepass], redactor);

        using var resolved = await resolver.ResolveAsync("keepass://Prod/canary");
        Assert.NotNull(resolved);
        Assert.Equal(CanarySecret, Encoding.UTF8.GetString(resolved.SecretBytes));

        var sessionsPath = Path.Combine(_tempDir, "sessions.yaml");
        using var repo = new YamlSessionRepository(sessionsPath);
        var snapshot = new SessionTreeSnapshot(
            SessionTreeSnapshot.CurrentSchemaVersion,
            [new SessionFolder("f1", null, "Prod")],
            [
                new SessionDefinition(
                    "s1",
                    "f1",
                    "CanarySSH",
                    ProtocolType.Ssh,
                    "10.0.0.10",
                    22,
                    new SessionOverrides(Username: "deploy", CredentialRef: "keepass://Prod/canary")),
            ]);
        await repo.SaveAsync(snapshot);

        var yamlContent = await File.ReadAllTextAsync(sessionsPath);
        Assert.DoesNotContain(CanarySecret, yamlContent, StringComparison.Ordinal);
        Assert.Contains("keepass://Prod/canary", yamlContent, StringComparison.Ordinal);

        using var logWriter = new StringWriter();
        var innerSink = new TextWriterSink(logWriter);
        using var logger = new LoggerConfiguration()
            .Enrich.With(new SecretRedactingEnricher(redactor))
            .WriteTo.Sink(new SecretRedactingSink(innerSink, redactor))
            .CreateLogger();

        logger.Information("Auth structured {Secret} and list {@List}", CanarySecret, new[] { CanarySecret });
        logger.Warning($"Auth interpolated {CanarySecret}");
        logger.Error(new InvalidOperationException($"Auth failure for {CanarySecret}"), "Failed login");

        var logOutput = logWriter.ToString();
        Assert.DoesNotContain(CanarySecret, logOutput, StringComparison.Ordinal);
        Assert.Contains(ISecretRedactor.DefaultMask, logOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void SecretRedactingEnricherAndSink_RedactsNonPrimitiveScalarValues_AndForwardsDispose()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(CanarySecret.AsSpan());

        var secretUri = new Uri($"https://deploy:{CanarySecret}@prod.internal/api");
        var secretObj = new CustomPayload($"bearer={CanarySecret}");
        var safeObj = new CustomPayload("public-info");

        using var logWriter = new StringWriter();
        var disposableSink = new DisposableTextWriterSink(logWriter);
        using (var logger = new LoggerConfiguration()
            .Enrich.With(new SecretRedactingEnricher(redactor))
            .WriteTo.Sink(new SecretRedactingSink(disposableSink, redactor))
            .CreateLogger())
        {
            logger.Information("Endpoint {Endpoint} Obj {Obj} Safe {Safe} Port {Port}", secretUri, secretObj, safeObj, 22);
        }

        Assert.True(disposableSink.Disposed);

        var output = logWriter.ToString();
        Assert.DoesNotContain(CanarySecret, output, StringComparison.Ordinal);
        Assert.Contains("https://deploy:[REDACTED]@prod.internal/api", output, StringComparison.Ordinal);
        Assert.Contains("bearer=[REDACTED]", output, StringComparison.Ordinal);
        Assert.Contains("public-info", output, StringComparison.Ordinal);
        Assert.Contains("22", output, StringComparison.Ordinal);

        var nonDisposableSink = new TextWriterSink(logWriter);
        using var wrapper = new SecretRedactingSink(nonDisposableSink, redactor);
        wrapper.Dispose();
    }

    private sealed class CustomPayload(string text)
    {
        public override string ToString() => text;
    }

    private sealed class DisposableTextWriterSink(TextWriter writer) : ILogEventSink, IDisposable
    {
        private readonly TextWriterSink _inner = new(writer);

        public bool Disposed { get; private set; }

        public void Emit(LogEvent logEvent) => _inner.Emit(logEvent);

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeProvider(string scheme, string expectedKey, string secretValue) : ISecretProvider
    {
        public string Scheme => scheme;

        public bool IsUnlocked => true;

        public Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default)
        {
            if (!string.Equals(key, expectedKey, StringComparison.Ordinal))
            {
                return Task.FromResult<SecretEntry?>(null);
            }

            return Task.FromResult<SecretEntry?>(new SecretEntry(
                key,
                key,
                SecretKind.Password,
                "user",
                Encoding.UTF8.GetBytes(secretValue)));
        }
    }

    private sealed class TextWriterSink(TextWriter writer) : ILogEventSink
    {
        private readonly MessageTemplateTextFormatter _formatter =
            new("{Level:u3} {Message:lj} {Properties:j}{NewLine}{Exception}", CultureInfo.InvariantCulture);

        public void Emit(LogEvent logEvent) => _formatter.Format(logEvent, writer);
    }
}
