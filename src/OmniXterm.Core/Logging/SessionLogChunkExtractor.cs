using System.Text;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Logging;

internal sealed class SessionLogChunkExtractor
{
    private const int HighWaterMarkChars = 16_384;
    private const int OverlapChars = 512;
    private const int MaxPemBufferChars = 32_768;
    private const int MaxPemHeaderLineLength = 96;
    private const int PemOverflowTailChars = 128;

    private readonly SessionLogSecretRedactor? _redactor;
    private readonly PlainSessionLineBuffer? _plainLineBuffer;
    private readonly StringBuilder? _plainCompletedLines;
    private bool _inOverflowPemBlock;

    public SessionLogChunkExtractor(SessionLogSecretRedactor? redactor, bool enablePlainLineBuffer = false)
    {
        _redactor = redactor;
        if (enablePlainLineBuffer)
        {
            _plainLineBuffer = new PlainSessionLineBuffer(redactor);
            _plainCompletedLines = new StringBuilder(256);
        }
    }

    public bool HasBufferedData =>
        (_plainLineBuffer?.HasPendingLine ?? false) ||
        (_plainCompletedLines is { Length: > 0 });

    public void Clear()
    {
        _plainLineBuffer?.Clear();
        _plainCompletedLines?.Clear();
        _inOverflowPemBlock = false;
    }

    public string? Extract(StringBuilder pendingText, bool forceFlushAll)
    {
        StringBuilder source = pendingText;
        if (_plainLineBuffer is not null && _plainCompletedLines is not null)
        {
            _plainLineBuffer.Process(pendingText, _plainCompletedLines);
            if (forceFlushAll)
            {
                _plainLineBuffer.FlushCurrentLine(_plainCompletedLines, appendNewLine: false);
            }

            source = _plainCompletedLines;
        }

        return ExtractFromNormalizedBuffer(source, forceFlushAll);
    }

    private string? ExtractFromNormalizedBuffer(StringBuilder pendingText, bool forceFlushAll)
    {
        if (_inOverflowPemBlock)
        {
            return HandleOverflowPemSuppression(pendingText, forceFlushAll);
        }

        if (forceFlushAll)
        {
            return ExtractAllForFinalFlush(pendingText);
        }

        if (pendingText.Length == 0)
        {
            return null;
        }

        string snapshot = pendingText.ToString();
        if (_redactor is not null && TryFindUnclosedPemBegin(snapshot, requireTrailingNewLine: true, out int pemBegin))
        {
            return HandleUnclosedPemSegment(pendingText, snapshot, pemBegin);
        }

        int lastNewLine = snapshot.LastIndexOf('\n');
        if (lastNewLine >= 0)
        {
            int count = lastNewLine + 1;
            pendingText.Remove(0, count);
            return snapshot[..count];
        }

        return snapshot.Length >= HighWaterMarkChars
            ? ExtractSafeHighWaterSegment(pendingText, snapshot)
            : null;
    }

    private string ExtractAllForFinalFlush(StringBuilder pendingText)
    {
        string all = pendingText.ToString();
        pendingText.Clear();

        if (_redactor is not null && TryFindUnclosedPemBegin(all, requireTrailingNewLine: false, out int pemBegin))
        {
            return all[..pemBegin] + ISecretRedactor.DefaultMask;
        }

        return all;
    }

    private string? HandleUnclosedPemSegment(StringBuilder pendingText, string snapshot, int pemBegin)
    {
        if (snapshot.Length < MaxPemBufferChars)
        {
            return null;
        }

        pendingText.Clear();
        _inOverflowPemBlock = true;
        return snapshot[..pemBegin] + ISecretRedactor.DefaultMask;
    }

    private string? HandleOverflowPemSuppression(StringBuilder pendingText, bool forceFlushAll)
    {
        string snapshot = pendingText.ToString();
        if (TryFindPemEndMarkerAfter(snapshot, 0, out int afterEndIndex))
        {
            _inOverflowPemBlock = false;
            pendingText.Clear();
            pendingText.Append(snapshot, afterEndIndex, snapshot.Length - afterEndIndex);
            return forceFlushAll
                ? ExtractAllForFinalFlush(pendingText)
                : ExtractFromNormalizedBuffer(pendingText, forceFlushAll: false);
        }

        if (forceFlushAll)
        {
            pendingText.Clear();
            _inOverflowPemBlock = false;
            return null;
        }

        if (snapshot.Length > PemOverflowTailChars)
        {
            pendingText.Remove(0, snapshot.Length - PemOverflowTailChars);
        }

        return null;
    }

    private string? ExtractSafeHighWaterSegment(StringBuilder pendingText, string snapshot)
    {
        int targetSplit = Math.Max(1, snapshot.Length - OverlapChars);
        int split = _redactor is not null
            ? _redactor.FindSafeSplitIndex(snapshot, targetSplit, OverlapChars)
            : targetSplit;

        if (split <= 0)
        {
            if (snapshot.Length < MaxPemBufferChars)
            {
                return null;
            }

            split = targetSplit;
        }

        pendingText.Remove(0, split);
        return snapshot[..split];
    }

    private static bool TryFindUnclosedPemBegin(string text, bool requireTrailingNewLine, out int beginIndex)
    {
        beginIndex = text.LastIndexOf("-----BEGIN ", StringComparison.Ordinal);
        if (beginIndex < 0)
        {
            return false;
        }

        int lineEnd = text.IndexOf('\n', beginIndex);
        int headerLimit = lineEnd >= 0
            ? Math.Min(lineEnd, beginIndex + MaxPemHeaderLineLength)
            : Math.Min(text.Length, beginIndex + MaxPemHeaderLineLength);

        int privateKeyIndex = text.IndexOf(
            "PRIVATE KEY-----",
            beginIndex,
            headerLimit - beginIndex,
            StringComparison.Ordinal);
        if (privateKeyIndex < 0)
        {
            return false;
        }

        int headerEnd = privateKeyIndex + "PRIVATE KEY-----".Length;
        if (!TryFindPemEndMarkerAfter(text, headerEnd, out int afterEndIndex))
        {
            return true;
        }

        return requireTrailingNewLine && text.IndexOf('\n', afterEndIndex) < 0;
    }

    private static bool TryFindPemEndMarkerAfter(string text, int searchFrom, out int afterEndIndex)
    {
        afterEndIndex = -1;
        int cursor = searchFrom;
        while (cursor < text.Length)
        {
            int endStart = text.IndexOf("-----END ", cursor, StringComparison.Ordinal);
            if (endStart < 0)
            {
                return false;
            }

            int lineEnd = text.IndexOf('\n', endStart);
            int limit = lineEnd >= 0
                ? Math.Min(lineEnd, endStart + MaxPemHeaderLineLength)
                : Math.Min(text.Length, endStart + MaxPemHeaderLineLength);
            int keyEnd = text.IndexOf("PRIVATE KEY-----", endStart, limit - endStart, StringComparison.Ordinal);
            if (keyEnd >= 0)
            {
                afterEndIndex = keyEnd + "PRIVATE KEY-----".Length;
                return true;
            }

            cursor = endStart + "-----END ".Length;
        }

        return false;
    }
}
