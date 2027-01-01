using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Logging;

public sealed class SecretRedactingSessionLogger : ISessionLogger
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Lock _disposeLock = new();
    private readonly FileStream _stream;
    private readonly Decoder _utf8Decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _pendingText = new();
    private readonly SessionLogSecretRedactor? _redactor;
    private readonly SessionLogChunkExtractor _chunkExtractor;
    private readonly AnsiEscapeStripper? _plainStripper;
    private readonly AnsiHtmlFormatter? _htmlFormatter;
    private readonly string _documentTitle;
    private Task? _disposeTask;
    private bool _htmlHeaderWritten;
    private bool _htmlFooterWritten;
    private bool _disposed;

    internal SecretRedactingSessionLogger(
        string filePath,
        SessionLogFormat format,
        bool redactSecrets,
        bool appendIfExists,
        ISecretRedactor? redactor,
        string documentTitle,
        IUserOnlyPathAclProtector? aclProtector = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        FilePath = filePath;
        Format = format;
        _redactor = redactSecrets ? new SessionLogSecretRedactor(redactor) : null;
        _chunkExtractor = new SessionLogChunkExtractor(_redactor);
        _plainStripper = format == SessionLogFormat.PlainText ? new AnsiEscapeStripper() : null;
        _htmlFormatter = format == SessionLogFormat.Html ? new AnsiHtmlFormatter() : null;
        _documentTitle = documentTitle;

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            aclProtector?.ProtectDirectory(directory);
        }

        FileMode mode = appendIfExists ? FileMode.Append : FileMode.Create;
        _stream = new FileStream(
            filePath,
            mode,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        try
        {
            aclProtector?.ProtectFile(filePath);
            _htmlHeaderWritten = format == SessionLogFormat.Html && _stream.Length > 0;
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    public string FilePath { get; }

    public SessionLogFormat Format { get; }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> rawOutput, CancellationToken ct = default)
    {
        if (rawOutput.IsEmpty)
        {
            return;
        }

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            AppendDecodedBytes(rawOutput.Span, flushDecoder: false);
            await DrainReadyChunksAsync(forceFlushAll: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            AppendDecodedBytes(ReadOnlySpan<byte>.Empty, flushDecoder: true);
            await DrainReadyChunksAsync(forceFlushAll: true, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        Task disposeTask;
        lock (_disposeLock)
        {
            _disposeTask ??= DisposeCoreAsync();
            disposeTask = _disposeTask;
        }

        return new ValueTask(disposeTask);
    }

    private async Task DisposeCoreAsync()
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                AppendDecodedBytes(ReadOnlySpan<byte>.Empty, flushDecoder: true);
                await DrainReadyChunksAsync(forceFlushAll: true, CancellationToken.None).ConfigureAwait(false);
                await WriteHtmlFooterIfNeededAsync(CancellationToken.None).ConfigureAwait(false);
                await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _pendingText.Clear();
                await _stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void AppendDecodedBytes(ReadOnlySpan<byte> bytes, bool flushDecoder)
    {
        if (bytes.IsEmpty && !flushDecoder)
        {
            return;
        }

        int maxChars = _utf8Decoder.GetCharCount(bytes, flushDecoder);
        char[] rented = new char[Math.Max(1, maxChars)];
        try
        {
            int decoded = _utf8Decoder.GetChars(bytes, rented, flushDecoder);
            if (decoded > 0)
            {
                _pendingText.Append(rented, 0, decoded);
            }
        }
        finally
        {
            Array.Clear(rented);
        }
    }

    private async ValueTask DrainReadyChunksAsync(bool forceFlushAll, CancellationToken ct)
    {
        if (_pendingText.Length == 0)
        {
            if (forceFlushAll && Format == SessionLogFormat.Html)
            {
                await EnsureHtmlHeaderWrittenAsync(ct).ConfigureAwait(false);
            }

            return;
        }

        string? ready = _chunkExtractor.Extract(_pendingText, forceFlushAll);
        if (string.IsNullOrEmpty(ready))
        {
            return;
        }

        string formatted = TransformSegment(ready);
        if (Format == SessionLogFormat.Html)
        {
            await EnsureHtmlHeaderWrittenAsync(ct).ConfigureAwait(false);
        }

        if (formatted.Length > 0)
        {
            byte[] encoded = Utf8NoBom.GetBytes(formatted);
            try
            {
                await _stream.WriteAsync(encoded, ct).ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
        }
    }

    private string TransformSegment(string rawSegment)
    {
        return Format switch
        {
            SessionLogFormat.PlainText => TransformPlainText(rawSegment),
            SessionLogFormat.RawAnsi => _redactor is not null ? _redactor.Redact(rawSegment) : rawSegment,
            SessionLogFormat.Html => TransformHtml(rawSegment),
            _ => rawSegment,
        };
    }

    private string TransformPlainText(string rawSegment)
    {
        string stripped = _plainStripper!.Strip(rawSegment);
        return _redactor is not null ? _redactor.Redact(stripped) : stripped;
    }

    private string TransformHtml(string rawSegment)
    {
        string safeSource = rawSegment;
        if (_redactor is not null)
        {
            safeSource = _redactor.Redact(rawSegment);
            var probeStripper = new AnsiEscapeStripper();
            string stripped = probeStripper.Strip(safeSource);
            string redactedStripped = _redactor.Redact(stripped);
            if (!string.Equals(stripped, redactedStripped, StringComparison.Ordinal))
            {
                safeSource = redactedStripped;
            }
        }

        return _htmlFormatter!.FormatChunk(safeSource);
    }

    private async ValueTask EnsureHtmlHeaderWrittenAsync(CancellationToken ct)
    {
        if (Format != SessionLogFormat.Html || _htmlHeaderWritten)
        {
            return;
        }

        _htmlHeaderWritten = true;
        byte[] headerBytes = Utf8NoBom.GetBytes(AnsiHtmlFormatter.BuildDocumentHeader(_documentTitle));
        await _stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
    }

    private async ValueTask WriteHtmlFooterIfNeededAsync(CancellationToken ct)
    {
        if (Format != SessionLogFormat.Html || !_htmlHeaderWritten || _htmlFooterWritten)
        {
            return;
        }

        _htmlFooterWritten = true;
        byte[] footerBytes = Utf8NoBom.GetBytes(AnsiHtmlFormatter.DocumentFooter);
        await _stream.WriteAsync(footerBytes, ct).ConfigureAwait(false);
    }
}
