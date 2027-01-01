using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Import;
using Xunit;

namespace OmniXterm.UnitTests.Import;

public sealed class M204ImportersEdgeCasesAndLimitsQaTests
{
    [Fact]
    public async Task CsvSessionImporter_Handles_Rfc4180_EscapedQuotes_Commas_And_Strips_SensitiveColumns()
    {
        var importer = new CsvSessionImporter();
        const string csv =
            "host,name,protocol,port,username,folder,tags,passwd,autocommand\r\n" +
            "192.0.2.90,\"edge, \"\"primary\"\"\",Ssh,2222,ops,Prod/EU,\"blue,canary\",CsvSecret99,\"whoami\"\r\n" +
            "192.0.2.91,bad-port-node,Ssh,notaport,ops,,,\r\n";

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        ImportResult result = await importer.ImportAsync(ms, "rfc4180.csv");

        SessionDefinition primary = Assert.Single(result.Sessions, s => s.Host == "192.0.2.90");
        Assert.Equal("edge, \"primary\"", primary.Name);
        Assert.Equal(2222, primary.Port);
        Assert.Equal(["blue", "canary"], primary.Overrides?.Tags);
        Assert.Contains(result.Warnings, w => w.Message.Contains("passwd", StringComparison.OrdinalIgnoreCase)
            || w.Message.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, w => w.Message.Contains("autocommand", StringComparison.OrdinalIgnoreCase)
            || w.Message.Contains("command", StringComparison.OrdinalIgnoreCase));
        Assert.All(result.Warnings, w => Assert.DoesNotContain("CsvSecret99", w.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task JsonSessionImporter_Supports_TopLevelArray_And_Rejects_MalformedJson_Safely()
    {
        var importer = new JsonSessionImporter();
        const string topLevelArray = """
            [
              {
                "name": "array-node",
                "protocol": "Ssh",
                "host": "192.0.2.95",
                "port": 22,
                "username": "ops",
                "password": "ArraySecretValue",
                "startup_command": "uname -a"
              }
            ]
            """;

        using (var okStream = new MemoryStream(Encoding.UTF8.GetBytes(topLevelArray)))
        {
            ImportResult res = await importer.ImportAsync(okStream, "array.json");
            SessionDefinition node = Assert.Single(res.Sessions);
            Assert.Equal("array-node", node.Name);
            Assert.Equal("192.0.2.95", node.Host);
            Assert.True(res.Warnings.Count >= 2);
            Assert.All(res.Warnings, w => Assert.DoesNotContain("ArraySecretValue", w.Message, StringComparison.Ordinal));
        }

        const string truncatedJson = """{"sessions": [{"name": "cut-off", "host": "192.0.2""";
        using var badStream = new MemoryStream(Encoding.UTF8.GetBytes(truncatedJson));
        Exception ex = await Record.ExceptionAsync(() => importer.ImportAsync(badStream, "truncated.json"));
        Assert.NotNull(ex);
        Assert.True(
            ex is InvalidDataException or System.Text.Json.JsonException,
            $"Expected safe InvalidDataException or JsonException, got {ex.GetType().FullName}.");
    }

    [Fact]
    public async Task Malformed_Or_Truncated_Inputs_Fail_Safely_Across_All_Importers()
    {
        // 1. Truncated / malformed .mxtsessions
        var mxt = new MxtSessionsImporter();
        using (var s = new MemoryStream(Encoding.UTF8.GetBytes("[Bookmarks_1]\nSubRep=A\\B\nbroken=#109#0%")))
        {
            ImportResult res = await mxt.ImportAsync(s, "broken.mxtsessions");
            Assert.NotNull(res);
        }

        // 2. Truncated / malformed .reg
        var putty = new PuttyRegImporter();
        using (var s = new MemoryStream(Encoding.UTF8.GetBytes("REGEDIT4\r\n[HKEY_CURRENT_USER\\Software\\SimonTatham\\PuTTY\\Sessions\\Broken%ZZ\r\n\"PortNumber\"=dword:nothex")))
        {
            ImportResult res = await putty.ImportAsync(s, "broken.reg");
            Assert.NotNull(res);
        }

        // 3. Truncated / malformed .rdp
        var rdp = new RdpFileImporter();
        using (var s = new MemoryStream(Encoding.UTF8.GetBytes("not a valid rdp line\nfull address:s:\nscreen mode id:i:abc")))
        {
            ImportResult res = await rdp.ImportAsync(s, "broken.rdp");
            Assert.NotNull(res);
            Assert.Empty(res.Sessions);
        }

        // 4. Truncated / malformed CSV (unclosed quote)
        var csv = new CsvSessionImporter();
        using (var s = new MemoryStream(Encoding.UTF8.GetBytes("name,host\n\"unclosed,192.0.2.1")))
        {
            ImportResult res = await csv.ImportAsync(s, "broken.csv");
            Assert.NotNull(res);
        }

        // 5. Malformed Ansible YAML
        var ansible = new AnsibleInventoryImporter();
        using (var s = new MemoryStream(Encoding.UTF8.GetBytes("all:\n  children:\n    - [unclosed: {")))
        {
            Exception? ex = await Record.ExceptionAsync(() => ansible.ImportAsync(s, "broken.yml"));
            if (ex is not null)
            {
                Assert.IsType<InvalidDataException>(ex);
            }
        }
    }

    [Theory]
    [InlineData("mxt")]
    [InlineData("putty")]
    [InlineData("rdp")]
    [InlineData("ansible-ini")]
    [InlineData("ansible-yaml")]
    [InlineData("csv")]
    [InlineData("json")]
    public async Task All_Importers_Enforce_32MiB_Size_Cap(string kind)
    {
        (ISessionImporter importer, string fileName) = kind switch
        {
            "mxt" => ((ISessionImporter)new MxtSessionsImporter(), "huge.mxtsessions"),
            "putty" => (new PuttyRegImporter(), "huge.reg"),
            "rdp" => (new RdpFileImporter(), "huge.rdp"),
            "ansible-ini" => (new AnsibleInventoryImporter(), "huge.ini"),
            "ansible-yaml" => (new AnsibleInventoryImporter(), "huge.yml"),
            "csv" => (new CsvSessionImporter(), "huge.csv"),
            "json" => (new JsonSessionImporter(), "huge.json"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        using var oversized = new OversizedStream(32L * 1024 * 1024 + 4096);
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(oversized, fileName));
    }

    private sealed class OversizedStream(long totalLength) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = totalLength - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            int toFill = (int)Math.Min(count, remaining);
            buffer.AsSpan(offset, toFill).Fill((byte)'x');
            _position += toFill;
            return toFill;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
