using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using OmniXterm.Core.Sessions.Yaml;
using Xunit;
using Xunit.Abstractions;

namespace OmniXterm.UnitTests.Sessions;

public sealed class M2R2YamlDotNetBoundaryQaTests : IDisposable
{
    private readonly string _tempDir;

    public M2R2YamlDotNetBoundaryQaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M2R2BoundaryQa_" + Guid.NewGuid().ToString("N"));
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
    public async Task Exact_32MiB_Cap_Accepts_Exact_Limit_And_Rejects_LimitPlusOne_For_Stream_And_File()
    {
        const long limit = 33_554_432L;
        Assert.Equal(limit, YamlSessionRepository.MaxYamlFileBytes);

        const string header = "schema_version: 1\nfolders: []\nsessions:\n  - id: \"s-32m\"\n    name: \"max\"\n    host: \"10.0.0.1\"\n";

        using (var exactStream = new PaddedNonSeekableYamlStream(header, limit, maxChunkBytes: 16_384))
        {
            SessionTreeSnapshot loaded = SessionYamlReader.Read(exactStream);
            Assert.Equal("s-32m", Assert.Single(loaded.Sessions).Id);
        }

        using (var overStream = new PaddedNonSeekableYamlStream(header, limit + 1, maxChunkBytes: 16_384))
        {
            Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(overStream));
        }

        string exactFile = Path.Combine(_tempDir, "exact-32mib.yaml");
        try
        {
            WritePaddedYamlFile(exactFile, header, limit);
            using var repo = new YamlSessionRepository(exactFile);
            SessionTreeSnapshot fromFile = await repo.LoadAsync();
            Assert.Equal("s-32m", Assert.Single(fromFile.Sessions).Id);

            await using (var append = new FileStream(exactFile, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                append.WriteByte((byte)'\n');
            }

            await Assert.ThrowsAsync<InvalidDataException>(() => repo.LoadAsync());
        }
        finally
        {
            if (File.Exists(exactFile))
            {
                File.Delete(exactFile);
            }
        }
    }

    [Fact]
    public async Task MultiByte_Utf8_Cap_Counts_Bytes_Not_Chars_For_Files_And_Bom()
    {
        const string yaml = "schema_version: 1\nfolders: []\nsessions:\n  - id: \"s-u8\"\n    name: \"Продакшн-Москва-東京-🚀🔐\"\n    host: \"10.0.0.1\"\n";
        byte[] utf8 = Encoding.UTF8.GetBytes(yaml);
        Assert.True(utf8.Length > yaml.Length);

        string path = Path.Combine(_tempDir, "utf8-cap.yaml");
        await File.WriteAllBytesAsync(path, utf8);

        using var okRepo = new YamlSessionRepository(path, utf8.Length);
        SessionTreeSnapshot ok = await okRepo.LoadAsync();
        Assert.Equal("Продакшн-Москва-東京-🚀🔐", Assert.Single(ok.Sessions).Name);

        using var overRepo = new YamlSessionRepository(path, utf8.Length - 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => overRepo.LoadAsync());

        string bomPath = Path.Combine(_tempDir, "utf8-bom-cap.yaml");
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. utf8];
        await File.WriteAllBytesAsync(bomPath, withBom);

        using var bomOk = new YamlSessionRepository(bomPath, withBom.Length);
        Assert.Single((await bomOk.LoadAsync()).Sessions);

        using var bomOver = new YamlSessionRepository(bomPath, withBom.Length - 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => bomOver.LoadAsync());
    }

    [Fact]
    public void TextReader_Utf8_ByteCap_Counts_Split_Surrogate_Pairs_Accurately_At_Exact_Limit()
    {
        // Place a 4-byte UTF-8 emoji (UTF-16 surrogate pair) straddling YamlDotNet's 1024-char LookAheadBuffer boundary
        const string prefix = "schema_version: 1\nfolders: []\nsessions:\n  - id: \"s-surr\"\n    host: \"10.0.0.1\"\n    name: \"";
        int padLen = 1023 - prefix.Length;
        string yaml = prefix + new string('a', padLen) + "🚀\"\n";
        int exactUtf8Bytes = Encoding.UTF8.GetByteCount(yaml);

        using var stringReaderOk = new StringReader(yaml);
        SessionTreeSnapshot fromStringReader = SessionYamlReader.Read(stringReaderOk, exactUtf8Bytes);
        Assert.EndsWith("🚀", Assert.Single(fromStringReader.Sessions).Name, StringComparison.Ordinal);

        using var stringReaderOver = new StringReader(yaml);
        Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(stringReaderOver, exactUtf8Bytes - 1));

        // Also verify a chunked TextReader returning 1 char per Read() call
        const string shortYaml = "schema_version: 1\nfolders: []\nsessions:\n  - id: \"s-u8\"\n    name: \"🚀🔐\"\n    host: \"10.0.0.1\"\n";
        int shortBytes = Encoding.UTF8.GetByteCount(shortYaml);

        using var splitOkReader = new SingleCharChunkTextReader(shortYaml);
        SessionTreeSnapshot splitOk = SessionYamlReader.Read(splitOkReader, shortBytes);
        Assert.Equal("🚀🔐", Assert.Single(splitOk.Sessions).Name);

        using var splitOverReader = new SingleCharChunkTextReader(shortYaml);
        Assert.Throws<InvalidDataException>(() => SessionYamlReader.Read(splitOverReader, shortBytes - 1));
    }

    private static void WritePaddedYamlFile(string path, string header, long totalBytes)
    {
        byte[] headerBytes = Encoding.UTF8.GetBytes(header);
        byte[] padLine = Encoding.UTF8.GetBytes("# 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abc\n");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65_536);
        fs.Write(headerBytes);
        long remaining = totalBytes - headerBytes.Length;
        while (remaining >= padLine.Length)
        {
            fs.Write(padLine);
            remaining -= padLine.Length;
        }

        if (remaining > 0)
        {
            fs.WriteByte((byte)'#');
            for (long i = 1; i < remaining - 1; i++)
            {
                fs.WriteByte((byte)'a');
            }

            if (remaining > 1)
            {
                fs.WriteByte((byte)'\n');
            }
        }
    }

    private sealed class PaddedNonSeekableYamlStream : Stream
    {
        private static readonly byte[] PadChunk = Encoding.UTF8.GetBytes("# 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abc\n");
        private readonly byte[] _header;
        private readonly long _totalLength;
        private readonly int _maxChunkBytes;
        private long _position;

        public PaddedNonSeekableYamlStream(string header, long totalLength, int maxChunkBytes)
        {
            _header = Encoding.UTF8.GetBytes(header);
            _totalLength = totalLength;
            _maxChunkBytes = maxChunkBytes;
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

            int toCopy = (int)Math.Min(Math.Min(remaining, count), _maxChunkBytes);
            int copied = 0;

            if (_position < _header.Length)
            {
                int headerRem = _header.Length - (int)_position;
                int headerSlice = Math.Min(toCopy, headerRem);
                Array.Copy(_header, (int)_position, buffer, offset, headerSlice);
                copied += headerSlice;
                _position += headerSlice;
            }

            while (copied < toCopy)
            {
                long padPos = _position - _header.Length;
                int chunkOffset = (int)(padPos % PadChunk.Length);
                int slice = Math.Min(toCopy - copied, PadChunk.Length - chunkOffset);
                Array.Copy(PadChunk, chunkOffset, buffer, offset + copied, slice);
                copied += slice;
                _position += slice;
            }

            return copied;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SingleCharChunkTextReader : TextReader
    {
        private readonly string _text;
        private int _index;

        public SingleCharChunkTextReader(string text)
        {
            _text = text;
        }

        public override int Peek() => _index < _text.Length ? _text[_index] : -1;

        public override int Read() => _index < _text.Length ? _text[_index++] : -1;

        public override int Read(char[] buffer, int index, int count)
        {
            if (_index >= _text.Length || count <= 0)
            {
                return 0;
            }

            buffer[index] = _text[_index++];
            return 1;
        }
    }
}

[Collection("SerialPerformanceBenchmarks")]
public sealed class M2R2YamlDotNetBenchmarkQaTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ITestOutputHelper _output;

    public M2R2YamlDotNetBenchmarkQaTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M2R2BenchQa_" + Guid.NewGuid().ToString("N"));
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
    public async Task Benchmark_10000_Sessions_With_Overrides_Load_Under_200ms_And_FuzzySearch_Under_30ms()
    {
        string path = Path.Combine(_tempDir, "bench-m2r2-10k.yaml");
        using var repo = new YamlSessionRepository(path);

        var folders = Enumerable.Range(0, 20)
            .Select(i => new SessionFolder($"f-{i}", i >= 4 ? $"f-{i % 4}" : null, $"Region-{i}",
                Overrides: new SessionOverrides(Username: "ops", Tags: ["corp"])))
            .ToArray();
        var sessions = Enumerable.Range(0, 10_000)
            .Select(i => new SessionDefinition(
                $"s-{i:D5}", $"f-{i % 20}", $"srv-{i:D5}", ProtocolType.Ssh,
                $"10.{(i / 256) % 255}.{i % 255}.{(i % 200) + 1}", 22,
                new SessionOverrides(CredentialRef: $"vault:k-{i:D5}", Tags: ["prod", "linux"]),
                IsFavorite: i % 100 == 0))
            .ToArray();

        await repo.SaveAsync(new SessionTreeSnapshot(1, folders, sessions));

        for (int w = 0; w < 2; w++)
        {
            SessionTreeSnapshot warm = await repo.LoadAsync();
            Assert.Equal(10_000, warm.Sessions.Count);
            Assert.NotEmpty(repo.FuzzySearch(warm, "srv 042", 50));
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        double[] loadMs = new double[3];
        double[] searchMs = new double[3];
        SessionTreeSnapshot loaded = SessionTreeSnapshot.Empty;
        for (int i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            loaded = await repo.LoadAsync();
            sw.Stop();
            loadMs[i] = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            IReadOnlyList<SessionSearchHit> hits = repo.FuzzySearch(loaded, "region srv 99", 100);
            sw.Stop();
            searchMs[i] = sw.Elapsed.TotalMilliseconds;
            Assert.NotEmpty(hits);
        }

        Array.Sort(loadMs);
        Array.Sort(searchMs);
        _output.WriteLine($"M2-R2 QA 10k Best-of-3: Load={loadMs[0]:F2} ms (<200 ms), FuzzySearch={searchMs[0]:F2} ms (<30 ms)");

        Assert.Equal(10_000, loaded.Sessions.Count);
        Assert.True(loadMs[0] < 200.0, $"10k load best-of-3 was {loadMs[0]:F2} ms (limit < 200 ms).");
        Assert.True(searchMs[0] < 30.0, $"10k search best-of-3 was {searchMs[0]:F2} ms (limit < 30 ms).");
    }
}
