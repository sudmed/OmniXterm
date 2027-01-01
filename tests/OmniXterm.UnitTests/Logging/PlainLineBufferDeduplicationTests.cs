using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Logging;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Logging;

public sealed class PlainLineBufferDeduplicationTests : IDisposable
{
    private readonly string _tempDir;

    public PlainLineBufferDeduplicationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-plainbuf-{Guid.NewGuid():N}");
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
    public async Task PlainLogger_Deduplicates_PsReadLine_CarriageReturn_Cha_And_El_Repaints()
    {
        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "psreadline.log");
        var context = new SessionLogContext("pwsh", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            string stream =
                "PS C:\\> \x1b[?25l" +
                "e\r\x1b[9Gec\r\x1b[9Gech\r\x1b[9Gecho\x1b[K hi\x1b[?25h\r\n" +
                "hi\r\n";

            // Feed byte-by-byte to prove arbitrary chunk boundaries work cleanly.
            byte[] bytes = Encoding.UTF8.GetBytes(stream);
            for (int i = 0; i < bytes.Length; i++)
            {
                await logger.WriteAsync(bytes.AsMemory(i, 1));
            }
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Equal("PS C:\\> echo hi\nhi\n", content);
    }

    [Fact]
    public async Task PlainLogger_Handles_Backspace_El0_El1_El2_And_FinalFlush_Without_Newline()
    {
        var factory = new SessionLoggerFactory(new SecretRedactor());
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "editing.log");
        var context = new SessionLogContext("pwsh", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            await logger.WriteAsync(Encoding.UTF8.GetBytes("echo wrong\b\b\b\b\b\x1b[Kright\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("junk-line\x1b[2K\x1b[1Gclean-line\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("ABCD\x1b[2G\x1b[1K\r\n"));
            await logger.WriteAsync(Encoding.UTF8.GetBytes("partial-final-prompt> "));
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.Equal("echo right\nclean-line\n  CD\npartial-final-prompt> ", content);
    }

    [Fact]
    public async Task PlainLogger_Redacts_Secrets_Across_Repaints_With_Zero_Leaks()
    {
        const string canary = "PSREADLINE_CANARY_TOKEN_7331";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(canary);

        var factory = new SessionLoggerFactory(redactor);
        var options = new SessionLogOptions(_tempDir, SessionLogFormat.PlainText, "ps-secret.log");
        var context = new SessionLogContext("pwsh", "localhost", DateTimeOffset.UtcNow);

        string path;
        await using (ISessionLogger logger = factory.Create(options, context))
        {
            path = logger.FilePath;
            string stream =
                "PS C:\\> $t = 'PSREADLINE_'\r\x1b[1GPS C:\\> $t = '" + canary + "'\x1b[K\r\n" +
                "PS C:\\> curl -H 'Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.supersecret'\r\n";

            byte[] bytes = Encoding.UTF8.GetBytes(stream);
            for (int i = 0; i < bytes.Length; i += 3)
            {
                int len = Math.Min(3, bytes.Length - i);
                await logger.WriteAsync(bytes.AsMemory(i, len));
            }
        }

        string content = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain(canary, content, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecret", content, StringComparison.Ordinal);
        Assert.Contains("PS C:\\> $t = '[REDACTED]'\n", content, StringComparison.Ordinal);
        Assert.Contains("Authorization: Bearer [REDACTED]", content, StringComparison.Ordinal);
    }
}
