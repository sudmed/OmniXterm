using Org.BouncyCastle.Math;

namespace OmniXterm.Protocols.Ssh.Keys;

internal static class SshKeyLimits
{
    public const int MaxPrivateKeyBytes = 1024 * 1024;
    public const int MaxPpkLines = 4096;

    public const int MinSaltBytes = 1;
    public const int MaxSaltBytes = 1024;

    public const uint MinBcryptRounds = 1;
    public const uint MaxBcryptRounds = 4096;

    public const int MinArgon2MemoryKiB = 8;
    public const int MaxArgon2MemoryKiB = 524_288;
    public const int MinArgon2Passes = 1;
    public const int MaxArgon2Passes = 64;
    public const int MinArgon2Parallelism = 1;
    public const int MaxArgon2Parallelism = 16;
    public const long MaxArgon2WorkFactor = 4_194_304L;

    public static void ValidatePrivateKeySize(int byteLength)
    {
        if (byteLength <= 0)
        {
            throw new ArgumentException("Input private key bytes cannot be empty.", nameof(byteLength));
        }

        if (byteLength > MaxPrivateKeyBytes)
        {
            throw new FormatException(
                $"Private key size ({byteLength} bytes) exceeds maximum allowed size of {MaxPrivateKeyBytes} bytes.");
        }
    }

    public static void ValidateBcryptParameters(int saltLength, uint rounds)
    {
        if (saltLength is < MinSaltBytes or > MaxSaltBytes)
        {
            throw new FormatException(
                $"OpenSSH bcrypt salt length {saltLength} is outside allowed bounds ({MinSaltBytes}..{MaxSaltBytes}).");
        }

        if (rounds is < MinBcryptRounds or > MaxBcryptRounds)
        {
            throw new FormatException(
                $"OpenSSH bcrypt rounds {rounds} is outside allowed bounds ({MinBcryptRounds}..{MaxBcryptRounds}).");
        }
    }

    public static void ValidateArgon2Parameters(PuttyArgon2Params argon2)
    {
        ArgumentNullException.ThrowIfNull(argon2);

        if (argon2.MemoryKiB is < MinArgon2MemoryKiB or > MaxArgon2MemoryKiB)
        {
            throw new FormatException(
                $"Argon2 memory {argon2.MemoryKiB} KiB is outside allowed bounds ({MinArgon2MemoryKiB}..{MaxArgon2MemoryKiB}).");
        }

        if (argon2.Passes is < MinArgon2Passes or > MaxArgon2Passes)
        {
            throw new FormatException(
                $"Argon2 passes {argon2.Passes} is outside allowed bounds ({MinArgon2Passes}..{MaxArgon2Passes}).");
        }

        if (argon2.Parallelism is < MinArgon2Parallelism or > MaxArgon2Parallelism)
        {
            throw new FormatException(
                $"Argon2 parallelism {argon2.Parallelism} is outside allowed bounds ({MinArgon2Parallelism}..{MaxArgon2Parallelism}).");
        }

        long work = (long)argon2.MemoryKiB * argon2.Passes;
        if (work > MaxArgon2WorkFactor)
        {
            throw new FormatException(
                $"Argon2 cost ({argon2.MemoryKiB} KiB x {argon2.Passes} passes = {work}) exceeds maximum allowed work factor {MaxArgon2WorkFactor}.");
        }

        if (argon2.Salt is null || argon2.Salt.Length is < MinSaltBytes or > MaxSaltBytes)
        {
            throw new FormatException(
                $"Argon2 salt length {argon2.Salt?.Length ?? 0} is outside allowed bounds ({MinSaltBytes}..{MaxSaltBytes}).");
        }
    }

    public static void ValidateRsaParameters(BigInteger n, BigInteger e, BigInteger d, BigInteger p, BigInteger q)
    {
        if (n.SignValue <= 0
            || e.SignValue <= 0
            || d.SignValue <= 0
            || p.CompareTo(BigInteger.One) <= 0
            || q.CompareTo(BigInteger.One) <= 0)
        {
            throw new FormatException("Invalid RSA private key parameters (primes p and q must be greater than 1).");
        }
    }
}
