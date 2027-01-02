using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace OmniXterm.Protocols.Ssh.KnownHosts;

internal static class KnownHostsHostMatcher
{
    public static string FormatCanonicalHost(string host, int port)
    {
        string normalized = NormalizeHost(host);
        return port == 22
            ? normalized
            : $"[{normalized}]:{port.ToString(CultureInfo.InvariantCulture)}";
    }

    public static bool MatchesPatternList(string hostPatterns, string host, int port)
    {
        if (string.IsNullOrWhiteSpace(hostPatterns))
        {
            return false;
        }

        string canonical = FormatCanonicalHost(host, port);
        string normalizedHost = NormalizeHost(host);

        if (hostPatterns.StartsWith("|1|", StringComparison.Ordinal))
        {
            return MatchesHashedHost(hostPatterns, canonical)
                || (port == 22 && MatchesHashedHost(hostPatterns, normalizedHost));
        }

        bool matched = false;
        foreach (string rawToken in hostPatterns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool negated = rawToken.StartsWith('!');
            string pattern = negated ? rawToken[1..] : rawToken;
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            bool tokenMatch = MatchesSinglePattern(pattern, canonical, normalizedHost, port);
            if (!tokenMatch)
            {
                continue;
            }

            if (negated)
            {
                return false;
            }

            matched = true;
        }

        return matched;
    }

    public static bool MatchesHashedHost(string hashedToken, string candidate)
    {
        if (!hashedToken.StartsWith("|1|", StringComparison.Ordinal))
        {
            return false;
        }

        string remainder = hashedToken[3..];
        int sep = remainder.IndexOf('|');
        if (sep <= 0 || sep >= remainder.Length - 1)
        {
            return false;
        }

        byte[] salt;
        byte[] expectedDigest;
        try
        {
            salt = Convert.FromBase64String(remainder[..sep]);
            expectedDigest = Convert.FromBase64String(remainder[(sep + 1)..]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expectedDigest.Length != 20)
        {
            return false;
        }

        byte[] candidateBytes = Encoding.UTF8.GetBytes(candidate);
        byte[] computed = ComputeOpenSshKnownHostHmac(salt, candidateBytes);
        return CryptographicOperations.FixedTimeEquals(computed, expectedDigest);
    }

    internal static byte[] ComputeOpenSshKnownHostHmac(ReadOnlySpan<byte> salt, ReadOnlySpan<byte> hostBytes)
    {
        // RFC 2104 HMAC over RFC 3174 160-bit digest strictly for OpenSSH known_hosts |1| host lookup.
        Span<byte> keyBlock = stackalloc byte[64];
        keyBlock.Clear();
        if (salt.Length > 64)
        {
            ComputeRfc3174Digest(salt, keyBlock[..20]);
        }
        else
        {
            salt.CopyTo(keyBlock);
        }

        byte[] innerInput = new byte[64 + hostBytes.Length];
        for (int i = 0; i < 64; i++)
        {
            innerInput[i] = (byte)(keyBlock[i] ^ 0x36);
        }

        hostBytes.CopyTo(innerInput.AsSpan(64));

        Span<byte> innerDigest = stackalloc byte[20];
        ComputeRfc3174Digest(innerInput, innerDigest);

        Span<byte> outerInput = stackalloc byte[64 + 20];
        for (int i = 0; i < 64; i++)
        {
            outerInput[i] = (byte)(keyBlock[i] ^ 0x5c);
        }

        innerDigest.CopyTo(outerInput[64..]);

        byte[] result = new byte[20];
        ComputeRfc3174Digest(outerInput, result);
        return result;
    }

    private static bool MatchesSinglePattern(string pattern, string canonical, string normalizedHost, int port)
    {
        string normalizedPattern = pattern.ToLowerInvariant();
        if (normalizedPattern.StartsWith('['))
        {
            return MatchesWildcard(normalizedPattern, canonical);
        }

        return port == 22 && MatchesWildcard(normalizedPattern, normalizedHost);
    }

    private static string NormalizeHost(string host)
    {
        string trimmed = host.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length > 2)
        {
            trimmed = trimmed[1..^1];
        }

        return trimmed.ToLowerInvariant();
    }

    private static bool MatchesWildcard(string pattern, string text)
    {
        int p = 0;
        int t = 0;
        int starIndex = -1;
        int matchIndex = 0;

        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starIndex = p++;
                matchIndex = t;
            }
            else if (starIndex >= 0)
            {
                p = starIndex + 1;
                t = ++matchIndex;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    private static void ComputeRfc3174Digest(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        uint h0 = 0x67452301u;
        uint h1 = 0xEFCDAB89u;
        uint h2 = 0x98BADCFEu;
        uint h3 = 0x10325476u;
        uint h4 = 0xC3D2E1F0u;

        ulong bitLength = (ulong)data.Length * 8UL;
        int paddedLen = ((data.Length + 9 + 63) / 64) * 64;
        byte[] padded = new byte[paddedLen];
        data.CopyTo(padded);
        padded[data.Length] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(padded.AsSpan(paddedLen - 8, 8), bitLength);

        Span<uint> w = stackalloc uint[80];
        for (int offset = 0; offset < paddedLen; offset += 64)
        {
            ProcessDigestBlock(padded.AsSpan(offset, 64), w, ref h0, ref h1, ref h2, ref h3, ref h4);
        }

        BinaryPrimitives.WriteUInt32BigEndian(destination[0..4], h0);
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..8], h1);
        BinaryPrimitives.WriteUInt32BigEndian(destination[8..12], h2);
        BinaryPrimitives.WriteUInt32BigEndian(destination[12..16], h3);
        BinaryPrimitives.WriteUInt32BigEndian(destination[16..20], h4);
    }

    private static void ProcessDigestBlock(
        ReadOnlySpan<byte> block,
        Span<uint> w,
        ref uint h0,
        ref uint h1,
        ref uint h2,
        ref uint h3,
        ref uint h4)
    {
        for (int i = 0; i < 16; i++)
        {
            w[i] = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(i * 4, 4));
        }

        for (int i = 16; i < 80; i++)
        {
            w[i] = BitOperations.RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
        }

        uint a = h0;
        uint b = h1;
        uint c = h2;
        uint d = h3;
        uint e = h4;

        for (int i = 0; i < 80; i++)
        {
            (uint f, uint k) = i switch
            {
                < 20 => ((b & c) | (~b & d), 0x5A827999u),
                < 40 => (b ^ c ^ d, 0x6ED9EBA1u),
                < 60 => ((b & c) | (b & d) | (c & d), 0x8F1BBCDCu),
                _ => (b ^ c ^ d, 0xCA62C1D6u),
            };

            uint temp = BitOperations.RotateLeft(a, 5) + f + e + k + w[i];
            e = d;
            d = c;
            c = BitOperations.RotateLeft(b, 30);
            b = a;
            a = temp;
        }

        h0 += a;
        h1 += b;
        h2 += c;
        h3 += d;
        h4 += e;
    }
}
