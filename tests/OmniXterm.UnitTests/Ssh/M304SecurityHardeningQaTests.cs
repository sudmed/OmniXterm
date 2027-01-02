using System.Text;
using OmniXterm.Protocols.Ssh.Sftp;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M304SecurityHardeningQaTests
{
    [Theory]
    [InlineData("file://192.0.2.10/var/log/a%01b")]
    [InlineData("file://192.0.2.10/var/log/a%0Ab")]
    [InlineData("file://192.0.2.10/var/log/a%0Db")]
    [InlineData("file://192.0.2.10/var/log/a%1Fb")]
    [InlineData("file://192.0.2.10/var/log/a%7Fb")]
    [InlineData("file://192.0.2.10/var/log/raw\u0001ctrl")]
    [InlineData("file://192.0.2.10/var/log/raw\ncrlf")]
    [InlineData("file://192.0.2.10/var/log/raw\rcrlf")]
    [InlineData("file://192.0.2.10/var/log/raw\u001Fctrl")]
    [InlineData("file://192.0.2.10/var/log/raw\u007Fdel")]
    public void Osc7PathDecoder_Rejects_EncodedAndRaw_C0AndDel_ControlCharacters(string payload)
    {
        Assert.False(Osc7PathDecoder.TryDecodePosixPath(payload, out string decoded));
        Assert.Equal(string.Empty, decoded);
    }

    [Theory]
    [InlineData("deploy@192.0.2.10:/var/log/bad\u0007dir$ ")]
    [InlineData("deploy@192.0.2.10:/var/log/bad\u001Bdir$ ")]
    [InlineData("deploy@192.0.2.10:/var/log/bad\u007Fdir$ ")]
    public void Osc7PathDecoder_PassivePrompt_Rejects_ControlCharacters(string promptLine)
    {
        Assert.False(Osc7PathDecoder.TryExtractPassivePromptPath(promptLine, "/home/deploy", out _));
    }

    [Theory]
    [InlineData("/tmp/PRN.a.b.c", "file_PRN.a.b.c")]
    [InlineData("/tmp/AUX.tar.gz", "file_AUX.tar.gz")]
    [InlineData("/tmp/NUL.1.2", "file_NUL.1.2")]
    [InlineData("/tmp/COM9.bak.tmp", "file_COM9.bak.tmp")]
    [InlineData("/tmp/LPT1.conf.old", "file_LPT1.conf.old")]
    [InlineData("/tmp/conin$.foo.bar", "file_conin$.foo.bar")]
    [InlineData("/tmp/conout$.a.b", "file_conout$.a.b")]
    public void SanitizeTempFileName_Prefixes_MultiDotAndDeviceReservedNames(string remotePath, string expected)
    {
        string sanitized = RemoteFileEditSyncService.SanitizeTempFileName(remotePath);
        Assert.Equal(expected, sanitized);
    }

    [Fact]
    public void SanitizeSessionSegment_Hashes_PreventsCollisions_Traversal_AndReservedNames()
    {
        string sSlash = RemoteFileEditSyncService.SanitizeSessionSegment("ops/host-1");
        string sBackslash = RemoteFileEditSyncService.SanitizeSessionSegment("ops\\host-1");
        string sColon = RemoteFileEditSyncService.SanitizeSessionSegment("ops:host-1");
        string sDots = RemoteFileEditSyncService.SanitizeSessionSegment("../../etc");
        string sReserved = RemoteFileEditSyncService.SanitizeSessionSegment("NUL.a.b");
        string sLongA = RemoteFileEditSyncService.SanitizeSessionSegment(new string('x', 220) + "A");
        string sLongB = RemoteFileEditSyncService.SanitizeSessionSegment(new string('x', 220) + "B");

        string[] all = [sSlash, sBackslash, sColon, sDots, sReserved, sLongA, sLongB];
        Assert.Equal(all.Length, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (string seg in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(seg));
            Assert.NotEqual(".", seg);
            Assert.NotEqual("..", seg);
            Assert.DoesNotContain('/', seg);
            Assert.DoesNotContain('\\', seg);
            Assert.True(seg.Length <= 80, $"Segment too long ({seg.Length}): {seg}");
        }
    }

    [Fact]
    public async Task ExternalEdit_TwoSessionsWithCollidingRawIds_DoNotShareTempDirectories()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ox-m304-sec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var sftp = new InMemorySftpTestDouble();
            sftp.SeedFile("/etc/app/a.conf", Encoding.UTF8.GetBytes("alpha\n"));

            await using var service = new RemoteFileEditSyncService(tempRoot);
            BuiltInRemoteFileDocument doc1 = await service.OpenForBuiltInEditAsync("sess:1", sftp, "/etc/app/a.conf");
            BuiltInRemoteFileDocument doc2 = await service.OpenForBuiltInEditAsync("sess/1", sftp, "/etc/app/a.conf");

            string dir1 = Path.GetDirectoryName(doc1.Handle.LocalDirectory)!;
            string dir2 = Path.GetDirectoryName(doc2.Handle.LocalDirectory)!;
            Assert.NotEqual(dir1, dir2);

            await service.CleanupSessionAsync("sess:1");
            Assert.False(Directory.Exists(dir1));
            Assert.True(File.Exists(doc2.Handle.LocalPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
