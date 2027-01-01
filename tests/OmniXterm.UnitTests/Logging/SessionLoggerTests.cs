using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.Core.Logging;
using OmniXterm.Core.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace OmniXterm.UnitTests.Logging;

public sealed class SessionLoggerTests : IDisposable
{
    private readonly string _tempDir;

    public SessionLoggerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-log-tests-{Guid.NewGuid():N}");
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
    public async Task PlainTextLogger_StripsAnsiAndRedactsCrossChunkCanaryAndPatternSecrets()
    {
        const string canary = "CANARY_VAULT_SECRET_847291";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var aclRecorder = new RecordingAclProtector();
        var factory = new SessionLoggerFactory(redactor, policyService: null, aclProtector: aclRecorder);
        var options = new SessionLogOptions(
            _tempDir,
            SessionLogFormat.PlainText,
            "{session}_{host}_{user}_{protocol}_{date}_{time}.log");
        var context = new SessionLogContext("prod-web", "10.0.0.5", new DateTimeOffset(2026, 3, 15, 14, 5, 9, TimeSpan.Zero))
        {
            Username = "deploy",
            Protocol = "ssh",
        };

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes("\x1b[32mHello\x1b[0m \x1b]2;WindowTitle\aCANARY_VAULT_"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("SECRET_847291 done\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.supersecretpayload\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("password=MySuperPassword123!\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("-----BEGIN RSA PRIVATE KEY-----\r\nMIIEpAIBAAKCAQEA"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("secretkeymaterial\r\n-----END RSA PRIVATE KEY-----\r\n"));
            await logger.FlushAsync();
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Contains("Hello [REDACTED] done", content);
        Assert.Contains("Authorization: Bearer [REDACTED]", content);
        Assert.Contains("password=[REDACTED]", content);
        Assert.DoesNotContain("\x1b[", content, StringComparison.Ordinal);
        Assert.DoesNotContain(canary, content);
        Assert.DoesNotContain("supersecretpayload", content);
        Assert.DoesNotContain("MySuperPassword123!", content);
        Assert.DoesNotContain("MIIEpAIBAAKCAQEA", content);
        Assert.DoesNotContain("BEGIN RSA PRIVATE KEY", content);

        Assert.Contains(_tempDir, aclRecorder.ProtectedDirectories);
        Assert.Contains(path, aclRecorder.ProtectedFiles);
        Assert.EndsWith("prod-web_10_0_0_5_deploy_ssh_2026-03-15_14-05-09.log", path);
    }

    [Fact]
    public async Task RawAnsiLogger_PreservesAnsiAndRedactsCrossChunkSecrets()
    {
        const string canary = "ANSI_CANARY_991122";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var factory = new SessionLoggerFactory(redactor);
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.RawAnsi, "{session}_{timestamp}.ans");
        var context = new SessionLogContext("ansi-test", "host1", new DateTimeOffset(2026, 3, 15, 10, 20, 30, TimeSpan.Zero));

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes("\x1b[1;31mToken ANSI_CANARY_"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("991122\x1b[0m\n"));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Contains("\x1b[1;31mToken [REDACTED]\x1b[0m", content);
        Assert.DoesNotContain(canary, content);
    }

    [Fact]
    public async Task HtmlLogger_RendersStyledSafeHtmlWithoutXssOrSecretLeaks()
    {
        const string canary = "HTML_CANARY_7744";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var factory = new SessionLoggerFactory(redactor);
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.Html, "{session}.html");
        var context = new SessionLogContext("<script>title</script>", "srv", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes("\x1b[1;38;2;255;128;0m<script>alert(1)</script>\x1b[0m\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("\x1b[31mHTML_CANARY_\x1b[32m7744\x1b[0m\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("token=ghp_1234567890abcdefghij1234567890abcd\n"));
        }

        string html = await File.ReadAllTextAsync(path);
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("color:#FF8000;", html);
        Assert.Contains("font-weight:bold;", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain(canary, html);
        Assert.DoesNotContain("ghp_1234567890abcdefghij1234567890abcd", html);
        Assert.Contains("</pre></body>", html);
    }

    [Fact]
    public async Task PlainTextLogger_RedactsSecretsSpanningHighWaterMarkWithoutNewlines()
    {
        const string canary = "BOUNDARY_CANARY_XYZZY_42";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var factory = new SessionLoggerFactory(redactor);
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "longline.log");
        var context = new SessionLogContext("long", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            // Place the canary right across the 16384 - 512 overlap boundary without any newline.
            string prefix = new('A', 15_865);
            string suffix = new('B', 800);
            await logger.WriteAsync(Encoding.UTF8.GetBytes(prefix + canary[..12]));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(canary[12..] + suffix));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Contains("[REDACTED]", content);
        Assert.DoesNotContain(canary, content);
        Assert.DoesNotContain(canary[..12], content);
    }

    [Fact]
    public void PathResolver_SanitizesTraversalInvalidCharsAndEnforcesEnterprisePolicyDirectory()
    {
        string forcedDir = Path.Combine(_tempDir, "corporate-logs");
        var policyService = new PolicyService(new EnterprisePolicy(ForceSessionLoggingDirectory: forcedDir));
        var factory = new SessionLoggerFactory(policyService: policyService);

        var options = new SessionLogOptions(
            Path.Combine(_tempDir, "user-logs"),
            SessionLogFormat.PlainText,
            @"..\..\{session}\{host}\CON.log");
        var context = new SessionLogContext("../../../etc/passwd", @"evil\..\host:22", DateTimeOffset.UtcNow);

        string resolved = factory.ResolveFilePath(options, context);
        string fullForcedDir = Path.GetFullPath(forcedDir);

        Assert.StartsWith(fullForcedDir + Path.DirectorySeparatorChar, resolved, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fullForcedDir, Path.GetDirectoryName(resolved), StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("..", Path.GetFileName(resolved));
    }

    [Fact]
    public void PathResolver_PrefixesWindowsReservedDeviceNames()
    {
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "CON.log");
        var context = new SessionLogContext("test", "local", DateTimeOffset.UtcNow);

        string resolved = SessionLogPathResolver.ResolveFilePath(options, context);
        Assert.Equal("_CON.log", Path.GetFileName(resolved));
    }

    [Fact]
    public void SecretRedactor_WorksConsistentlyAcrossSessionLoggerAndSecretRedactingEnricher()
    {
        const string sharedSecret = "SHARED_VAULT_CANARY_55123";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(sharedSecret);

        var sink = new CapturingSink();
        using var serilogLogger = new LoggerConfiguration()
            .Enrich.With(new SecretRedactingEnricher(redactor))
            .WriteTo.Sink(new SecretRedactingSink(sink, redactor))
            .CreateLogger();

        serilogLogger.Information("Connecting with token {Token}", sharedSecret);

        Assert.Single(sink.Events);
        string rendered = sink.Events[0].RenderMessage();
        Assert.DoesNotContain(sharedSecret, rendered);
        Assert.Contains(ISecretRedactor.DefaultMask, rendered);
    }

    private sealed class RecordingAclProtector : IUserOnlyPathAclProtector
    {
        public List<string> ProtectedDirectories { get; } = [];

        public List<string> ProtectedFiles { get; } = [];

        public void ProtectDirectory(string directoryPath) => ProtectedDirectories.Add(directoryPath);

        public void ProtectFile(string filePath) => ProtectedFiles.Add(filePath);
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
