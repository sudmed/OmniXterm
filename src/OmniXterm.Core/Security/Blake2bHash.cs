using Org.BouncyCastle.Crypto.Digests;

namespace OmniXterm.Core.Security;

internal static class Blake2bHash
{
    public const int MaxDigestSize = 64;

    public static void ComputeHash(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (output.Length is < 1 or > MaxDigestSize)
        {
            throw new ArgumentOutOfRangeException(nameof(output), "BLAKE2b digest length must be between 1 and 64 bytes.");
        }

        var digest = new Blake2bDigest(output.Length * 8);
        try
        {
            if (!input.IsEmpty)
            {
                digest.BlockUpdate(input);
            }

            digest.DoFinal(output);
        }
        finally
        {
            digest.Reset();
        }
    }
}
