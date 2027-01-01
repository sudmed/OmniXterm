using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using OmniXterm.Core.Sessions.Yaml;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

public sealed class YamlDotNetSecurityAndCompatibilityTests : IDisposable
{
    private readonly string _tempDir;

    public YamlDotNetSecurityAndCompatibilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M2R2Tests_" + Guid.NewGuid().ToString("N"));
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
    public async Task LoadAsync_Rejects_BillionLaughs_Alias_Bomb_Immediately()
    {
        const string billionLaughs = """
            schema_version: 1
            a: &a ["lol", "lol", "lol", "lol", "lol", "lol", "lol", "lol", "lol"]
            b: &b [*a, *a, *a, *a, *a, *a, *a, *a, *a]
            c: &c [*b, *b, *b, *b, *b, *b, *b, *b, *b]
            d: &d [*c, *c, *c, *c, *c, *c, *c, *c, *c]
            e: &e [*d, *d, *d, *d, *d, *d, *d, *d, *d]
            f: &f [*e, *e, *e, *e, *e, *e, *e, *e, *e]
            """;

        string path = Path.Combine(_tempDir, "billion-laughs.yaml");
        await File.WriteAllTextAsync(path, billionLaughs);
        using var repo = new YamlSessionRepository(path);

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => repo.LoadAsync());
        Assert.Contains("anchor", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("anchor-on-scalar", "schema_version: 1\nsessions:\n  - id: \"s-1\"\n    name: &n \"web\"\n    host: \"10.0.0.1\"\n")]
    [InlineData("anchor-on-mapping", "schema_version: 1\nsessions:\n  - &item\n    id: \"s-1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n")]
    [InlineData("anchor-on-sequence", "schema_version: 1\nsessions:\n  - id: \"s-1\"\n    name: \"web\"\n    host: \"10.0.0.1\"\n    tags: &t [\"prod\"]\n")]
    [InlineData("anchor-on-root", "&root\nschema_version: 1\nfolders: []\nsessions: []\n")]
    [InlineData("anchor-in-unknown-field", "schema_version: 1\nextra: &x\n  nested: [1, 2]\nsessions: []\n")]
    [InlineData("alias-without-anchor", "schema_version: 1\nsessions:\n  - id: \"s-1\"\n    name: *missing\n    host: \"10.0.0.1\"\n")]
    [InlineData("merge-key-alias", "schema_version: 1\ndefaults: &d\n  port: 22\nsessions:\n  - id: \"s-1\"\n    <<: *d\n    name: \"web\"\n    host: \"10.0.0.1\"\n")]
    public async Task LoadAsync_Rejects_All_Yaml_Anchors_And_Aliases(string caseName, string yaml)
    {
        string path = Path.Combine(_tempDir, $"{caseName}.yaml");
        await File.WriteAllTextAsync(path, yaml);
        using var repo = new YamlSessionRepository(path);

        await Assert.ThrowsAsync<InvalidDataException>(() => repo.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_Rejects_File_Exceeding_32MiB_PreFlight_Limit()
    {
        Assert.Equal(33_554_432L, YamlSessionRepository.MaxYamlFileBytes);

        string path = Path.Combine(_tempDir, "oversized-32mib.yaml");
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.SetLength(YamlSessionRepository.MaxYamlFileBytes + 1);
        }

        using var repo = new YamlSessionRepository(path);
        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => repo.LoadAsync());
        Assert.Contains("33554432", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionYamlReader_Rejects_NonSeekable_Stream_Exceeding_32MiB_Limit()
    {
        using var stream = new RepeatingNonSeekableYamlStream(YamlSessionRepository.MaxYamlFileBytes + 1024);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(stream));
        Assert.Contains("33554432", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_Enforces_Exact_Byte_Limit_Boundary_For_File_And_TextReader()
    {
        const string validYaml = "schema_version: 1\nfolders: []\nsessions: []\n";
        byte[] utf8Bytes = Encoding.UTF8.GetBytes(validYaml);

        string path = Path.Combine(_tempDir, "exact-limit.yaml");
        await File.WriteAllBytesAsync(path, utf8Bytes);

        using var exactRepo = new YamlSessionRepository(path, utf8Bytes.Length);
        SessionTreeSnapshot ok = await exactRepo.LoadAsync();
        Assert.Equal(1, ok.SchemaVersion);

        using var tightRepo = new YamlSessionRepository(path, utf8Bytes.Length - 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => tightRepo.LoadAsync());

        // Multi-byte UTF-8 TextReader enforcement (Japanese chars are 3 UTF-8 bytes each)
        string unicodeYaml = "schema_version: 1\nfolders: []\nsessions:\n  - id: \"s-1\"\n    name: \"東京サーバー\"\n    host: \"10.0.0.1\"\n";
        int unicodeByteLen = Encoding.UTF8.GetByteCount(unicodeYaml);
        Assert.True(unicodeByteLen > unicodeYaml.Length);

        using var okReader = new StringReader(unicodeYaml);
        SessionTreeSnapshot loaded = SessionYamlReader.Read(okReader, unicodeByteLen);
        Assert.Equal("東京サーバー", loaded.Sessions[0].Name);

        using var overReader = new StringReader(unicodeYaml);
        Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(overReader, unicodeByteLen - 1));
    }

    [Fact]
    public void SessionYamlReader_Rejects_Excessive_Nesting_Depth_Without_StackOverflow()
    {
        string deep = "schema_version: 1\nextra: " + new string('[', 80) + "1" + new string(']', 80) + "\n";
        using var reader = new StringReader(deep);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(reader));
        Assert.Contains("nesting depth", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("schema_version: 1\nsessions:\n\t- id: \"s-1\"\n")]
    [InlineData("schema_version: 1\nsessions:\n  - id: \"unterminated\n")]
    [InlineData("schema_version: 2\nfolders: []\nsessions: []\n")]
    [InlineData("schema_version: 1\nfolders: []\n---\nschema_version: 1\nfolders: []\n")]
    [InlineData("schema_version: 1\nsessions:\n  - id: \"s-1\"\n    name: \"n\"\n    port: \"not-int\"\n")]
    [InlineData("schema_version: 1\nsessions:\n  - id: \"s-1\"\n    name: \"n\"\n    protocol: \"999\"\n")]
    [InlineData("schema_version: 1\nsessions:\n  - id: \"s-1\"\n    name: \"n\"\n    overrides:\n      font_size: \"NaN\"\n")]
    public void SessionYamlReader_Rejects_Malformed_MultiDocument_And_Invalid_Typed_Yaml(string yaml)
    {
        using var reader = new StringReader(yaml);
        Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(reader));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n  ")]
    [InlineData("# only comments\n# second line\n")]
    [InlineData("---\n...\n")]
    public async Task LoadAsync_Handles_Empty_And_CommentsOnly_Documents(string yaml)
    {
        string path = Path.Combine(_tempDir, $"empty-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(path, yaml);
        using var repo = new YamlSessionRepository(path);

        SessionTreeSnapshot snapshot = await repo.LoadAsync();
        Assert.Equal(SessionTreeSnapshot.CurrentSchemaVersion, snapshot.SchemaVersion);
        Assert.Empty(snapshot.Folders);
        Assert.Empty(snapshot.Sessions);
    }

    [Fact]
    public async Task SaveAsync_Emits_Canonical_Utf8_NoBom_Deterministic_Yaml_And_Preserves_Quoted_Literals()
    {
        var optsA = new Dictionary<string, string>
        {
            ["zeta"] = "null",
            ["alpha"] = "",
            ["middle"] = "true",
        };
        var optsB = new Dictionary<string, string>
        {
            ["middle"] = "true",
            ["zeta"] = "null",
            ["alpha"] = "",
        };

        var sessionA = new SessionDefinition(
            "s-lit",
            null,
            "null",
            ProtocolType.Ssh,
            "~",
            22,
            Overrides: new SessionOverrides(
                Username: "true",
                EnvironmentVariables: optsA),
            Notes: "quoted & * literal\nsecond line",
            ProtocolOptions: optsA);
        var sessionB = sessionA with
        {
            Overrides = sessionA.Overrides! with { EnvironmentVariables = optsB },
            ProtocolOptions = optsB,
        };

        string pathA = Path.Combine(_tempDir, "canon-a.yaml");
        string pathB = Path.Combine(_tempDir, "canon-b.yaml");
        using var repoA = new YamlSessionRepository(pathA);
        using var repoB = new YamlSessionRepository(pathB);

        await repoA.SaveAsync(new SessionTreeSnapshot(1, [], [sessionA]));
        await repoB.SaveAsync(new SessionTreeSnapshot(1, [], [sessionB]));

        byte[] bytesA = await File.ReadAllBytesAsync(pathA);
        byte[] bytesB = await File.ReadAllBytesAsync(pathB);

        // No UTF-8 BOM
        Assert.False(bytesA.Length >= 3 && bytesA[0] == 0xEF && bytesA[1] == 0xBB && bytesA[2] == 0xBF);
        // Byte-for-byte deterministic regardless of dictionary insertion order
        Assert.Equal(bytesA, bytesB);

        // Also loads cleanly when a user saves with UTF-8 BOM
        string bomPath = Path.Combine(_tempDir, "with-bom.yaml");
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. bytesA];
        await File.WriteAllBytesAsync(bomPath, withBom);
        using var bomRepo = new YamlSessionRepository(bomPath);

        SessionTreeSnapshot reloaded = await bomRepo.LoadAsync();
        SessionDefinition loaded = Assert.Single(reloaded.Sessions);
        Assert.Equal("null", loaded.Name);
        Assert.Equal("~", loaded.Host);
        Assert.Equal("true", loaded.Overrides?.Username);
        Assert.Equal("quoted & * literal\nsecond line", loaded.Notes);
        Assert.Equal("", loaded.ProtocolOptions?["alpha"]);
        Assert.Equal("true", loaded.ProtocolOptions?["middle"]);
        Assert.Equal("null", loaded.ProtocolOptions?["zeta"]);
    }

    [Fact]
    public async Task LoadAsync_Ignores_Extra_Unknown_Properties_And_Stray_Secret_Fields()
    {
        const string yaml = """
            schema_version: 1
            custom_extension:
              nested_list: [1, 2, 3]
            folders:
              - id: "f-1"
                name: "Ops"
                password: "must-not-persist"
                extra_meta: { owner: "team" }
            sessions:
              - id: "s-1"
                folder_id: "f-1"
                name: "app-01"
                protocol: "Ssh"
                host: "10.0.0.10"
                port: 22
                private_key: "-----BEGIN PRIVATE KEY-----"
                overrides:
                  username: "ops"
                  password: "ignored-stray-field"
                  extra_override: [a, b]
            """;

        string path = Path.Combine(_tempDir, "extra-props.yaml");
        await File.WriteAllTextAsync(path, yaml);
        using var repo = new YamlSessionRepository(path);

        SessionTreeSnapshot loaded = await repo.LoadAsync();
        Assert.Single(loaded.Folders);
        Assert.Single(loaded.Sessions);
        Assert.Equal("ops", loaded.Sessions[0].Overrides?.Username);

        await repo.SaveAsync(loaded);
        string saved = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("must-not-persist", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN PRIVATE KEY", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("ignored-stray-field", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void BoundedTextReader_Accounts_Surrogates_Consistently_Across_SingleChar_Chunk_And_Eof()
    {
        const string rocket = "\U0001F680";
        using (var singleOk = new BoundedTextReader(new StringReader(rocket), 4))
        {
            Assert.Equal(rocket[0], singleOk.Read());
            Assert.Equal(rocket[1], singleOk.Read());
            Assert.Equal(-1, singleOk.Read());
        }

        using (var singleOver = new BoundedTextReader(new StringReader(rocket), 3))
        {
            Assert.Equal(rocket[0], singleOver.Read());
            Assert.Throws<InvalidDataException>(() => singleOver.Read());
        }

        // Lone trailing high surrogate encodes to 3 UTF-8 bytes (U+FFFD) at EOF
        using (var loneOk = new BoundedTextReader(new StringReader("\uD83D"), 3))
        {
            Assert.Equal('\uD83D', loneOk.Read());
            Assert.Equal(-1, loneOk.Read());
        }

        using var loneOver = new BoundedTextReader(new StringReader("\uD83D"), 2);
        Assert.Throws<InvalidDataException>(() => loneOver.Read());
    }

    private sealed class RepeatingNonSeekableYamlStream : Stream
    {
        private static readonly byte[] Chunk = Encoding.UTF8.GetBytes("# padding comment line for 32 MiB anti-DoS test\n");
        private readonly long _totalLength;
        private long _position;

        public RepeatingNonSeekableYamlStream(long totalLength)
        {
            _totalLength = totalLength;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _totalLength - _position;
            if (remaining <= 0 || count <= 0)
            {
                return 0;
            }

            int toCopy = (int)Math.Min(remaining, count);
            int copied = 0;
            while (copied < toCopy)
            {
                int chunkOffset = (int)((_position + copied) % Chunk.Length);
                int slice = Math.Min(toCopy - copied, Chunk.Length - chunkOffset);
                Array.Copy(Chunk, chunkOffset, buffer, offset + copied, slice);
                copied += slice;
            }

            _position += copied;
            return copied;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
