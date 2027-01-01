using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Logging;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Logging;

public sealed class SessionLoggerEdgeCasesTests : IDisposable
{
    private readonly string _tempDir;

    public SessionLoggerEdgeCasesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-log-edge-{Guid.NewGuid():N}");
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
    [InlineData(SessionLogFormat.PlainText)]
    [InlineData(SessionLogFormat.RawAnsi)]
    [InlineData(SessionLogFormat.Html)]
    public async Task PemPrivateKey_OneByteChunks_NeverLeaksBodyInAnyFormat(SessionLogFormat format)
    {
        const string bodyMarker1 = "MIIEpAIBAAKCAQEA_PEM_SECRET_CHUNK_ONE";
        const string bodyMarker2 = "ZZZ_PEM_SECRET_CHUNK_TWO_998877";
        string payload =
            "before-pem\n" +
            "-----BEGIN RSA PRIVATE KEY-----\n" +
            bodyMarker1 + "\n" +
            bodyMarker2 + "\n" +
            "-----END RSA PRIVATE KEY-----\n" +
            "after-pem\n";

        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, format, $"pem-{format}.log");
        var context = new SessionLogContext("pem", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            for (int i = 0; i < bytes.Length; i++)
            {
                await logger.WriteAsync(bytes.AsMemory(i, 1));
            }
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Contains("before-pem", content);
        Assert.Contains("after-pem", content);
        Assert.Contains(ISecretRedactor.DefaultMask, content);
        Assert.DoesNotContain(bodyMarker1, content);
        Assert.DoesNotContain(bodyMarker2, content);
        Assert.DoesNotContain("BEGIN RSA PRIVATE KEY", content);
        Assert.DoesNotContain("END RSA PRIVATE KEY", content);
    }

    [Theory]
    [InlineData(SessionLogFormat.PlainText)]
    [InlineData(SessionLogFormat.RawAnsi)]
    [InlineData(SessionLogFormat.Html)]
    public async Task OversizedUnclosedPemBlock_ExceedingMaxBuffer_NeverLeaksKeyBody(SessionLogFormat format)
    {
        const string bodyCanary = "OVERSIZED_PEM_BODY_SECRET_445566";
        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, format, $"bigpem-{format}.log");
        var context = new SessionLogContext("bigpem", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            string hugeBody = new string('K', 35_000) + bodyCanary + "\n";
            await logger.WriteAsync(Encoding.UTF8.GetBytes("header-ok\n-----BEGIN PRIVATE KEY-----\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(hugeBody));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("-----END PRIVATE KEY-----\ntrailer-ok\n"));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Contains("header-ok", content);
        Assert.Contains("trailer-ok", content);
        Assert.Contains(ISecretRedactor.DefaultMask, content);
        Assert.DoesNotContain(bodyCanary, content);
        Assert.DoesNotContain("KKKKKKKKKKKKKKKK", content);
    }

    [Theory]
    [InlineData(SessionLogFormat.PlainText)]
    [InlineData(SessionLogFormat.RawAnsi)]
    [InlineData(SessionLogFormat.Html)]
    public async Task HighWaterNonNewlineSplit_BearerGhpAndPassword_NeverLeakTailInAnyFormat(SessionLogFormat format)
    {
        const string bearerTail = "eyJhbGciOiJIUzI1NiJ9.HEADER_SPLIT_JWT_SECRET_TAIL_991";
        const string ghpToken = "ghp_1234567890abcdefghij1234567890TAIL992";
        const string passwordVal = "UltraSecretPasswordTail_993!";

        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, format, $"highwater-{format}.log");
        var context = new SessionLogContext("hw", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;

            // Place Bearer JWT right across the 16384 - 512 and 16384 chunk boundaries with NO newlines.
            await logger.WriteAsync(Encoding.UTF8.GetBytes(new string('A', 16_372) + " Bearer " + bearerTail[..14]));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(bearerTail[14..] + " "));

            // Place ghp_ token across the next >16KB boundary with NO newlines.
            await logger.WriteAsync(Encoding.UTF8.GetBytes(new string('B', 16_370) + " " + ghpToken[..24]));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(ghpToken[24..] + " "));

            // Place password=... across the next >16KB boundary with NO newlines.
            await logger.WriteAsync(Encoding.UTF8.GetBytes(new string('C', 16_370) + " password=" + passwordVal[..10]));
            await logger.WriteAsync(Encoding.UTF8.GetBytes(passwordVal[10..] + " end-marker"));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Contains("end-marker", content);
        Assert.Contains(ISecretRedactor.DefaultMask, content);
        Assert.DoesNotContain("HEADER_SPLIT_JWT_SECRET_TAIL_991", content);
        Assert.DoesNotContain("TAIL992", content);
        Assert.DoesNotContain("UltraSecretPasswordTail_993!", content);
        Assert.DoesNotContain("PasswordTail_993!", content);
    }

    [Fact]
    public async Task DisposeAsync_RepeatedAndConcurrentCalls_AreIdempotentWithoutThrowing()
    {
        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "idempotent.log");
        var context = new SessionLogContext("idemp", "localhost", DateTimeOffset.UtcNow);

        ISessionLogger logger = factory.Create(options, context);
        await logger.WriteAsync(Encoding.UTF8.GetBytes("hello\n"));

        await Task.WhenAll(
            logger.DisposeAsync().AsTask(),
            logger.DisposeAsync().AsTask(),
            logger.DisposeAsync().AsTask());
        await logger.DisposeAsync();

        string content = await File.ReadAllTextAsync(logger.FilePath);
        Assert.Equal("hello\n", content);
    }

    [Fact]
    public void Constructor_DisposesFileStreamWhenAclProtectorThrows()
    {
        var factory = new SessionLoggerFactory(
            new SecretRedactor(),
            policyService: null,
            aclProtector: new ThrowingFileAclProtector());
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "acl-fail.log");
        var context = new SessionLogContext("acl", "localhost", DateTimeOffset.UtcNow);

        string expectedPath = factory.ResolveFilePath(options, context);
        Assert.Throws<UnauthorizedAccessException>(() => factory.Create(options, context));

        // If the stream leaked open, File.Delete on Windows would throw IOException.
        if (File.Exists(expectedPath))
        {
            File.Delete(expectedPath);
        }

        Assert.False(File.Exists(expectedPath));
    }

    [Theory]
    [InlineData("CON.foo.log", "_CON.foo.log")]
    [InlineData("NUL.2026.log", "_NUL.2026.log")]
    [InlineData("lpt1.backup.html", "_lpt1.backup.html")]
    public void PathResolver_PrefixesMultiDotWindowsReservedDeviceNames(string template, string expectedFileName)
    {
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, template);
        var context = new SessionLogContext("test", "local", DateTimeOffset.UtcNow);

        string resolved = SessionLogPathResolver.ResolveFilePath(options, context);
        Assert.Equal(expectedFileName, Path.GetFileName(resolved));
    }

    [Fact]
    public void PathResolver_TruncatesLongExtensionsAndReservedPrefixesWithinMaxLength()
    {
        string longExtensionTemplate = "CON." + new string('x', 220);
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, longExtensionTemplate);
        var context = new SessionLogContext("test", "local", DateTimeOffset.UtcNow);

        string resolved = SessionLogPathResolver.ResolveFilePath(options, context);
        string fileName = Path.GetFileName(resolved);

        Assert.True(fileName.Length <= 160, $"Expected filename length <= 160, got {fileName.Length}.");
        Assert.StartsWith("_CON.", fileName, StringComparison.Ordinal);
    }

    private sealed class ThrowingFileAclProtector : IUserOnlyPathAclProtector
    {
        public void ProtectDirectory(string directoryPath)
        {
        }

        public void ProtectFile(string filePath) =>
            throw new UnauthorizedAccessException("Simulated ACL protection failure.");
    }
}
