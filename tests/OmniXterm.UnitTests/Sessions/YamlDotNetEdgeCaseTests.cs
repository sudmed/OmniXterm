using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using OmniXterm.Core.Sessions.Yaml;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

public sealed class YamlDotNetEdgeCaseTests
{
    [Fact]
    public void BoundedTextReader_ReadLine_And_ReadToEnd_Enforce_Exact_Byte_Limits_With_CrLf_And_NoNewline()
    {
        // Newline-free payload: exact byte count passes, -1 byte throws
        const string noNewline = "abcdef";
        using (var ok = new BoundedTextReader(new StringReader(noNewline), 6))
        {
            Assert.Equal("abcdef", ok.ReadLine());
            Assert.Null(ok.ReadLine());
        }

        using (var over = new BoundedTextReader(new StringReader(noNewline), 5))
        {
            Assert.Throws<InvalidDataException>(() => over.ReadLine());
        }

        // CRLF payload: "ab\r\ncd" = 6 bytes exact; 5 bytes throws (proves \r\n counts 2 bytes, not 1)
        const string crLf = "ab\r\ncd";
        using (var okCrLf = new BoundedTextReader(new StringReader(crLf), 6))
        {
            Assert.Equal("ab", okCrLf.ReadLine());
            Assert.Equal("cd", okCrLf.ReadLine());
            Assert.Null(okCrLf.ReadLine());
        }

        using (var overCrLf = new BoundedTextReader(new StringReader(crLf), 5))
        {
            Assert.Equal("ab", overCrLf.ReadLine());
            Assert.Throws<InvalidDataException>(() => overCrLf.ReadLine());
        }

        // ReadToEnd exact vs over-limit
        using (var okEnd = new BoundedTextReader(new StringReader(crLf), 6))
        {
            Assert.Equal(crLf, okEnd.ReadToEnd());
        }

        using (var overEnd = new BoundedTextReader(new StringReader(crLf), 5))
        {
            Assert.Throws<InvalidDataException>(() => overEnd.ReadToEnd());
        }

        // Unbounded single line without newlines stops immediately after maxBytes + 1 chars
        using var hugeLineInner = new CountingCharReader('a', 1_000_000);
        using var boundedHuge = new BoundedTextReader(hugeLineInner, 64);
        Assert.Throws<InvalidDataException>(() => boundedHuge.ReadLine());
        Assert.Equal(65, hugeLineInner.CharsRead);
    }

    [Fact]
    public void Explicit_Null_Overrides_Proxy_And_ProxyJump_Preserve_Parent_Folder_Inheritance()
    {
        const string yaml = """
            schema_version: 1
            folders:
              - id: "f-parent"
                parent_id: null
                name: "Parent"
                overrides:
                  username: "parent-ops"
                  credential_ref: "vault:parent-key"
                  proxy:
                    type: "Socks5"
                    host: "127.0.0.1"
                    port: 1080
                    credential_ref: "wincred:proxy"
              - id: "f-child"
                parent_id: "f-parent"
                name: "Child"
                overrides: null
            sessions:
              - id: "s-null-overrides"
                folder_id: "f-child"
                name: "null-overrides"
                protocol: "Ssh"
                host: "10.0.0.1"
                port: 22
                overrides: null
              - id: "s-null-proxy"
                folder_id: "f-child"
                name: "null-proxy"
                protocol: "Ssh"
                host: "10.0.0.2"
                port: 22
                overrides:
                  proxy: null
              - id: "s-null-jump-nested"
                folder_id: "f-child"
                name: "null-jump-nested"
                protocol: "Ssh"
                host: "10.0.0.3"
                port: 22
                overrides:
                  proxy_jump_session_id: null
              - id: "s-null-jump-flat"
                folder_id: "f-child"
                name: "null-jump-flat"
                protocol: "Ssh"
                host: "10.0.0.4"
                port: 22
                proxy_jump_session_id: null
            """;

        using var reader = new StringReader(yaml);
        SessionTreeSnapshot snapshot = SessionYamlReader.Read(reader);

        SessionFolder childFolder = Assert.Single(snapshot.Folders, f => f.Id == "f-child");
        Assert.Null(childFolder.Overrides);

        SessionDefinition sNullOverrides = Assert.Single(snapshot.Sessions, s => s.Id == "s-null-overrides");
        Assert.Null(sNullOverrides.Overrides);

        SessionDefinition sNullProxy = Assert.Single(snapshot.Sessions, s => s.Id == "s-null-proxy");
        Assert.Null(sNullProxy.Overrides?.Proxy);

        SessionDefinition sNullJumpNested = Assert.Single(snapshot.Sessions, s => s.Id == "s-null-jump-nested");
        Assert.Null(sNullJumpNested.Overrides?.Proxy);

        SessionDefinition sNullJumpFlat = Assert.Single(snapshot.Sessions, s => s.Id == "s-null-jump-flat");
        Assert.Null(sNullJumpFlat.Overrides);

        var resolver = new SessionInheritanceResolver();
        foreach (string id in new[] { "s-null-overrides", "s-null-proxy", "s-null-jump-nested", "s-null-jump-flat" })
        {
            EffectiveSession effective = resolver.ResolveEffective(snapshot, id);
            Assert.Equal("parent-ops", effective.Username);
            Assert.Equal("vault:parent-key", effective.CredentialRef);
            Assert.NotNull(effective.Proxy);
            Assert.Equal(ProxyConfig.TypeSocks5, effective.Proxy.Type);
            Assert.Equal("127.0.0.1", effective.Proxy.Host);
            Assert.Equal(1080, effective.Proxy.Port);
            Assert.Equal("wincred:proxy", effective.Proxy.CredentialRef);
        }
    }

    [Fact]
    public void ReReading_Faulted_BoundedReadStream_And_BoundedTextReader_Throws_InvalidDataException()
    {
        using var innerStream = new NonSeekableByteStream(Encoding.UTF8.GetBytes("0123456789"));
        using var boundedStream = new BoundedReadStream(innerStream, 4);
        byte[] buf = new byte[8];

        Assert.Throws<InvalidDataException>(() => boundedStream.Read(buf, 0, buf.Length));
        // Subsequent reads after catching InvalidDataException must also throw InvalidDataException (never ArgumentOutOfRangeException)
        Assert.Throws<InvalidDataException>(() => boundedStream.Read(buf, 0, buf.Length));
        Assert.Throws<InvalidDataException>(() => boundedStream.Read(Span<byte>.Empty));
        Assert.Throws<InvalidDataException>(() => boundedStream.ReadByte());

        using var boundedReader = new BoundedTextReader(new StringReader("0123456789"), 4);
        char[] cbuf = new char[8];

        Assert.Throws<InvalidDataException>(() => boundedReader.Read(cbuf, 0, cbuf.Length));
        Assert.Throws<InvalidDataException>(() => boundedReader.Read(cbuf, 0, cbuf.Length));
        Assert.Throws<InvalidDataException>(() => boundedReader.Read(Span<char>.Empty));
        Assert.Throws<InvalidDataException>(() => boundedReader.Read());
    }

    private sealed class CountingCharReader : TextReader
    {
        private readonly char _ch;
        private readonly int _total;

        public CountingCharReader(char ch, int total)
        {
            _ch = ch;
            _total = total;
        }

        public int CharsRead { get; private set; }

        public override int Read()
        {
            if (CharsRead >= _total)
            {
                return -1;
            }

            CharsRead++;
            return _ch;
        }
    }

    private sealed class NonSeekableByteStream : Stream
    {
        private readonly byte[] _data;
        private int _pos;

        public NonSeekableByteStream(byte[] data) => _data = data;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _pos;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int available = Math.Min(count, _data.Length - _pos);
            if (available <= 0)
            {
                return 0;
            }

            Array.Copy(_data, _pos, buffer, offset, available);
            _pos += available;
            return available;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
