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

public sealed class M205bSessionLoggerQaTests : IDisposable
{
    private readonly string _tempDir;

    public M205bSessionLoggerQaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-m205b-log-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("../../evil", "192.0.2.10", "{session}_{host}_{user}_{protocol}_{date}_{time}_{timestamp}.log")]
    [InlineData(@"..\..\CON", "192.0.2.11:22", @"..\..\{session}\{host}\PRN.log")]
    [InlineData("AUX", "192.0.2.12", "NUL.txt")]
    [InlineData("COM1", "192.0.2.13", "LPT1.html")]
    [InlineData("sess\0null", "host:ads", "{session}:{host}.log")]
    [InlineData("...   ", "   ...", "{session}_{host}.log")]
    public void PathResolver_BlocksTraversalAdsNullAndReservedDeviceNames(
        string sessionName,
        string host,
        string template)
    {
        string logDir = Path.Combine(_tempDir, "logs");
        var options = new SessionLogOptions(logDir, SessionLogFormat.PlainText, template);
        var context = new SessionLogContext(
            sessionName,
            host,
            new DateTimeOffset(2026, 4, 2, 9, 8, 7, TimeSpan.Zero))
        {
            Username = @"..\admin:root",
            Protocol = "ssh/../../bad",
        };

        string resolved = SessionLogPathResolver.ResolveFilePath(options, context);
        string fullLogDir = Path.GetFullPath(logDir);
        string fileName = Path.GetFileName(resolved);
        string stem = Path.GetFileNameWithoutExtension(fileName);

        Assert.Equal(fullLogDir, Path.GetDirectoryName(resolved), StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith(fullLogDir + Path.DirectorySeparatorChar, resolved, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("..", fileName, StringComparison.Ordinal);
        Assert.DoesNotContain(":", fileName, StringComparison.Ordinal);
        Assert.DoesNotContain('\0', fileName);
        Assert.NotEmpty(fileName);
        Assert.DoesNotContain(
            stem.ToUpperInvariant(),
            new[] { "CON", "PRN", "AUX", "NUL", "COM1", "LPT1" });
    }

    [Fact]
    public async Task EnterprisePolicy_ForceSessionLoggingDirectory_LoadedFromDiskPolicyJson_EnforcesDirectory()
    {
        string baseDir = Path.Combine(_tempDir, "app-base");
        string forcedDir = Path.Combine(_tempDir, "forced-audit-logs");
        string userDir = Path.Combine(_tempDir, "untrusted-user-logs");
        Directory.CreateDirectory(baseDir);

        string escapedForcedDir = forcedDir.Replace("\\", "\\\\", StringComparison.Ordinal);
        await File.WriteAllTextAsync(
            Path.Combine(baseDir, "policy.json"),
            $$"""
            {
              "ForceSessionLoggingDirectory": "{{escapedForcedDir}}"
            }
            """);

        var policyService = new PolicyService(baseDir);
        await policyService.ReloadAsync();
        Assert.Equal(forcedDir, policyService.Current.ForceSessionLoggingDirectory);

        var factory = new SessionLoggerFactory(new SecretRedactor(), policyService);
        var options = new SessionLogOptions(userDir, SessionLogFormat.PlainText, "{session}_{host}_{date}.log");
        var context = new SessionLogContext("edge-gw", "192.0.2.25", new DateTimeOffset(2026, 4, 2, 12, 0, 0, TimeSpan.Zero));

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes("audit-entry\r\n"));
        }

        Assert.Equal(Path.GetFullPath(forcedDir), Path.GetDirectoryName(path), StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(path));
        Assert.False(Directory.Exists(userDir));
    }

    [Theory]
    [InlineData(SessionLogFormat.PlainText, 1)]
    [InlineData(SessionLogFormat.PlainText, 3)]
    [InlineData(SessionLogFormat.RawAnsi, 1)]
    [InlineData(SessionLogFormat.RawAnsi, 3)]
    [InlineData(SessionLogFormat.Html, 1)]
    [InlineData(SessionLogFormat.Html, 3)]
    public async Task CanaryZeroLeak_RegisteredSecretSplitAcrossTinyChunks_RedactedInAllFormats(
        SessionLogFormat format,
        int chunkSize)
    {
        const string canary = "QA_VAULT_CANARY_TOKEN_987654321";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var factory = new SessionLoggerFactory(redactor);
        var options = new SessionLogOptions(_tempDir, format, $"tiny_{format}_{chunkSize}.log");
        var context = new SessionLogContext("chunk-test", "192.0.2.30", DateTimeOffset.UtcNow);

        byte[] payload = Encoding.UTF8.GetBytes(
            $"\x1b[32mPrefix \u2603 \x1b[0m{canary} suffix \u65e5\u672c\u8a9e\r\nsecond-{canary}-end\r\n");

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            for (int offset = 0; offset < payload.Length; offset += chunkSize)
            {
                int len = Math.Min(chunkSize, payload.Length - offset);
                await logger.WriteAsync(payload.AsMemory(offset, len));
            }
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain(canary, content, StringComparison.Ordinal);
        Assert.DoesNotContain("QA_VAULT_CANARY", content, StringComparison.Ordinal);
        Assert.Contains(ISecretRedactor.DefaultMask, content, StringComparison.Ordinal);
        Assert.Contains("\u2603", content, StringComparison.Ordinal);
        Assert.Contains("\u65e5\u672c\u8a9e", content, StringComparison.Ordinal);
        if (format == SessionLogFormat.RawAnsi)
        {
            Assert.Contains("\x1b[32m", content, StringComparison.Ordinal);
        }
        else if (format == SessionLogFormat.PlainText)
        {
            Assert.DoesNotContain("\x1b[", content, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(SessionLogFormat.PlainText)]
    [InlineData(SessionLogFormat.RawAnsi)]
    [InlineData(SessionLogFormat.Html)]
    public async Task CanaryZeroLeak_NonNewline16KbBoundarySplit_RedactedInAllFormats(SessionLogFormat format)
    {
        const string canary = "HIGHWATER_CANARY_SECRET_551299";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var factory = new SessionLoggerFactory(redactor);
        var options = new SessionLogOptions(_tempDir, format, $"highwater_{format}.log");
        var context = new SessionLogContext("stream", "192.0.2.40", DateTimeOffset.UtcNow);

        string prefix = new('A', 16_380);
        string middle = new('B', 500);
        string suffix = new('C', 2_000);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes(prefix + canary[..11]));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(canary[11..] + middle));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(suffix));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain(canary, content, StringComparison.Ordinal);
        Assert.DoesNotContain(canary[..11], content, StringComparison.Ordinal);
        Assert.DoesNotContain(canary[11..], content, StringComparison.Ordinal);
        Assert.Contains(ISecretRedactor.DefaultMask, content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SessionLogFormat.PlainText)]
    [InlineData(SessionLogFormat.RawAnsi)]
    [InlineData(SessionLogFormat.Html)]
    public async Task BuiltInSecretPatterns_RedactedAcrossAllThreeFormats(SessionLogFormat format)
    {
        const string jwtPayload = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
        const string rawPassword = "VerySecretPass#2026!";
        const string pemBody = "b3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAAB";

        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, format, $"patterns_{format}.log");
        var context = new SessionLogContext("sec-host", "192.0.2.50", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes($"Authorization: Bearer {jwtPayload}\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes($"password={rawPassword}\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("-----BEGIN OPENSSH PRIVATE KEY-----\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes($"{pemBody}\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("-----END OPENSSH PRIVATE KEY-----\r\n"));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain(jwtPayload, content, StringComparison.Ordinal);
        Assert.DoesNotContain("SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c", content, StringComparison.Ordinal);
        Assert.DoesNotContain(rawPassword, content, StringComparison.Ordinal);
        Assert.DoesNotContain(pemBody, content, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN OPENSSH PRIVATE KEY", content, StringComparison.Ordinal);
        Assert.Contains(ISecretRedactor.DefaultMask, content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HtmlLogger_EscapesAllXssVectorsAndPreservesTrueColorAnd256ColorSgr()
    {
        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.Html, "styled.html");
        var context = new SessionLogContext(
            "\"><script>alert('title')</script>",
            "192.0.2.60&'\"<>",
            DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes(
                "\x1b[1;3;4;9;38;2;18;52;86;48;2;200;100;50m<script>alert(1)</script> & \"q\" 's'\x1b[0m\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(
                "\x1b[38;5;196m</pre><img src=x onerror=alert(2)>\x1b[0m\r\n"));
        }

        string html = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img ", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("&amp;", html, StringComparison.Ordinal);
        Assert.Contains("&quot;q&quot;", html, StringComparison.Ordinal);
        Assert.Contains("&#39;s&#39;", html, StringComparison.Ordinal);
        Assert.Contains("&lt;/pre&gt;&lt;img src=x onerror=alert(2)&gt;", html, StringComparison.Ordinal);
        Assert.Contains("color:#123456;", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("background-color:#C86432;", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("font-weight:bold;", html, StringComparison.Ordinal);
        Assert.Contains("font-style:italic;", html, StringComparison.Ordinal);
        Assert.Contains("underline", html, StringComparison.Ordinal);
        Assert.Contains("line-through", html, StringComparison.Ordinal);
        Assert.Contains("</pre></body>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppendIfExists_AppendsWhenEnabled_AndEnricherSharesRedactorWithZeroCanaryLeak()
    {
        const string sharedCanary = "QA_SHARED_ENRICHER_CANARY_4040";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(sharedCanary);

        var factory = new SessionLoggerFactory(redactor);
        var firstOpts = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "append.log", AppendIfExists: false);
        var appendOpts = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "append.log", AppendIfExists: true);
        var context = new SessionLogContext("append-sess", "192.0.2.70", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger first = factory.Create(firstOpts, context))
        {
            path = first.FilePath;
            await first.WriteAsync(Encoding.UTF8.GetBytes($"first {sharedCanary}\r\n"));
        }

        await using (ISessionLogger second = factory.Create(appendOpts, context))
        {
            await second.WriteAsync(Encoding.UTF8.GetBytes($"second {sharedCanary}\r\n"));
        }

        string fileText = await File.ReadAllTextAsync(path);
        Assert.Contains("first [REDACTED]", fileText, StringComparison.Ordinal);
        Assert.Contains("second [REDACTED]", fileText, StringComparison.Ordinal);
        Assert.DoesNotContain(sharedCanary, fileText, StringComparison.Ordinal);

        var sink = new CapturingSink();
        using var serilog = new LoggerConfiguration()
            .Enrich.With(new SecretRedactingEnricher(redactor))
            .WriteTo.Sink(new SecretRedactingSink(sink, redactor))
            .CreateLogger();

        serilog.Error(new InvalidOperationException($"Boom {sharedCanary}"), "Log failed for {Secret}", sharedCanary);

        LogEvent evt = Assert.Single(sink.Events);
        Assert.DoesNotContain(sharedCanary, evt.RenderMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain(sharedCanary, evt.Exception?.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(ISecretRedactor.DefaultMask, evt.RenderMessage(), StringComparison.Ordinal);
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
