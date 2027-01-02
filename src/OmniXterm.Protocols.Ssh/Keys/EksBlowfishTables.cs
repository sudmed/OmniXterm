using System.Numerics;

namespace OmniXterm.Protocols.Ssh.Keys;

/// <summary>
/// Derives the standard Blowfish P-array (18 words) and four S-boxes (4 x 256 words)
/// from the fractional hexadecimal digits of pi using Machin's formula.
/// </summary>
internal static class EksBlowfishTables
{
    private const int PCount = 18;
    private const int SCount = 256;
    private const int TotalWords = PCount + (4 * SCount);

    private static readonly Lazy<Tables> LazyTables = new(ComputeTables);

    public static uint[] InitialP => LazyTables.Value.P;

    public static uint[] InitialS0 => LazyTables.Value.S0;

    public static uint[] InitialS1 => LazyTables.Value.S1;

    public static uint[] InitialS2 => LazyTables.Value.S2;

    public static uint[] InitialS3 => LazyTables.Value.S3;

    private static Tables ComputeTables()
    {
        const int guardBits = 64;
        BigInteger scale = BigInteger.One << ((TotalWords * 32) + guardBits);
        BigInteger piScaled = ((16 * ComputeArctanInverse(5, scale)) - (4 * ComputeArctanInverse(239, scale))) >> guardBits;

        uint[] words = new uint[TotalWords];
        for (int i = TotalWords - 1; i >= 0; i--)
        {
            words[i] = (uint)(piScaled & 0xFFFFFFFF);
            piScaled >>= 32;
        }

        var p = new uint[PCount];
        var s0 = new uint[SCount];
        var s1 = new uint[SCount];
        var s2 = new uint[SCount];
        var s3 = new uint[SCount];

        Array.Copy(words, 0, p, 0, PCount);
        Array.Copy(words, PCount, s0, 0, SCount);
        Array.Copy(words, PCount + SCount, s1, 0, SCount);
        Array.Copy(words, PCount + (2 * SCount), s2, 0, SCount);
        Array.Copy(words, PCount + (3 * SCount), s3, 0, SCount);

        return new Tables(p, s0, s1, s2, s3);
    }

    private static BigInteger ComputeArctanInverse(int inverseX, BigInteger scale)
    {
        BigInteger term = scale / inverseX;
        BigInteger sum = term;
        BigInteger xSquared = (BigInteger)inverseX * inverseX;
        int denominator = 3;
        bool add = false;

        while (!term.IsZero)
        {
            term /= xSquared;
            BigInteger current = term / denominator;
            if (current.IsZero)
            {
                break;
            }

            sum = add ? sum + current : sum - current;
            add = !add;
            denominator += 2;
        }

        return sum;
    }

    private sealed record Tables(uint[] P, uint[] S0, uint[] S1, uint[] S2, uint[] S3);
}
