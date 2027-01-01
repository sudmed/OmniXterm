using System.Text;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

public sealed class SecretRedactor : ISecretRedactor
{
    private readonly Lock _gate = new();
    private readonly List<char[]> _secrets = [];
    private char[][] _orderedSnapshot = [];

    public void RegisterSecret(ReadOnlySpan<char> secret)
    {
        if (secret.IsEmpty)
        {
            return;
        }

        lock (_gate)
        {
            foreach (var existing in _secrets)
            {
                if (existing.AsSpan().SequenceEqual(secret))
                {
                    return;
                }
            }

            _secrets.Add(secret.ToArray());
            RebuildSnapshotLocked();
        }
    }

    public void ClearRegisteredSecrets()
    {
        lock (_gate)
        {
            foreach (var secret in _secrets)
            {
                Array.Clear(secret);
            }

            _secrets.Clear();
            _orderedSnapshot = [];
        }
    }

    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        lock (_gate)
        {
            return _orderedSnapshot.Length == 0
                ? input
                : RedactWithSnapshot(input, _orderedSnapshot);
        }
    }

    private static string RedactWithSnapshot(string input, char[][] snapshot)
    {
        var source = input.AsSpan();
        StringBuilder? builder = null;
        var pos = 0;

        while (pos < source.Length)
        {
            if (!TryFindNextMatch(source[pos..], snapshot, out var matchOffset, out var matchLength))
            {
                break;
            }

            builder ??= new StringBuilder(input.Length);
            if (matchOffset > 0)
            {
                builder.Append(source.Slice(pos, matchOffset));
            }

            builder.Append(ISecretRedactor.DefaultMask);
            pos += matchOffset + matchLength;
        }

        if (builder is null)
        {
            return input;
        }

        if (pos < source.Length)
        {
            builder.Append(source[pos..]);
        }

        return builder.ToString();
    }

    private void RebuildSnapshotLocked()
    {
        _orderedSnapshot = [.. _secrets.OrderByDescending(static s => s.Length)];
    }

    private static bool TryFindNextMatch(
        ReadOnlySpan<char> slice,
        char[][] orderedSecrets,
        out int bestOffset,
        out int bestLength)
    {
        bestOffset = int.MaxValue;
        bestLength = 0;

        foreach (var secret in orderedSecrets)
        {
            if (secret.Length == 0 || secret.Length > slice.Length)
            {
                continue;
            }

            var idx = slice.IndexOf(secret.AsSpan(), StringComparison.Ordinal);
            if (idx < 0)
            {
                continue;
            }

            if (idx < bestOffset || (idx == bestOffset && secret.Length > bestLength))
            {
                bestOffset = idx;
                bestLength = secret.Length;
            }
        }

        return bestOffset != int.MaxValue;
    }
}
