using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace OmniXterm.Core.Security;

internal enum Argon2Kind : uint
{
    Argon2d = 0,
    Argon2id = 2,
}

internal static class Argon2Kdf
{
    public const int MaxMemoryKiB = 524_288;
    public const int MaxIterations = 64;
    public const int MaxParallelism = 64;
    public const ulong MaxWorkFactorKiB = 4_194_304UL;

    public static void DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int memoryKiB,
        int iterations,
        int parallelism,
        Span<byte> destination,
        ReadOnlySpan<byte> secret = default,
        ReadOnlySpan<byte> associatedData = default) =>
        DeriveKey(
            Argon2Kind.Argon2id,
            password,
            salt,
            memoryKiB,
            iterations,
            parallelism,
            destination,
            secret,
            associatedData);

    public static void DeriveKey(
        Argon2Kind kind,
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int memoryKiB,
        int iterations,
        int parallelism,
        Span<byte> destination,
        ReadOnlySpan<byte> secret = default,
        ReadOnlySpan<byte> associatedData = default,
        int maxMemoryKiB = MaxMemoryKiB,
        int maxIterations = MaxIterations,
        int maxParallelism = MaxParallelism,
        ulong maxWorkFactorKiB = MaxWorkFactorKiB)
    {
        ValidateParameters(
            memoryKiB, iterations, parallelism, destination.Length,
            maxMemoryKiB, maxIterations, maxParallelism, maxWorkFactorKiB);

        var passwordArr = password.ToArray();
        var outputArr = new byte[destination.Length];
        Argon2Parameters? parameters = null;

        try
        {
            parameters = BuildParameters(kind, salt, secret, associatedData, memoryKiB, iterations, parallelism);
            var generator = new Argon2BytesGenerator();
            generator.Init(parameters);
            generator.GenerateBytes(passwordArr, outputArr, 0, outputArr.Length);
            outputArr.CopyTo(destination);
        }
        finally
        {
            parameters?.Clear();
            CryptographicOperations.ZeroMemory(passwordArr);
            CryptographicOperations.ZeroMemory(outputArr);
        }
    }

    private static Argon2Parameters BuildParameters(
        Argon2Kind kind,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> secret,
        ReadOnlySpan<byte> associatedData,
        int memoryKiB,
        int iterations,
        int parallelism)
    {
        var saltArr = salt.ToArray();
        var secretArr = secret.IsEmpty ? null : secret.ToArray();
        var additionalArr = associatedData.IsEmpty ? null : associatedData.ToArray();
        try
        {
            var builder = new Argon2Parameters.Builder(ToBouncyCastleType(kind))
                .WithVersion(Argon2Parameters.Version13)
                .WithMemoryAsKB(memoryKiB)
                .WithIterations(iterations)
                .WithParallelism(parallelism)
                .WithSalt(saltArr);

            if (secretArr is not null)
            {
                builder.WithSecret(secretArr);
            }

            if (additionalArr is not null)
            {
                builder.WithAdditional(additionalArr);
            }

            return builder.Build();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(saltArr);
            ZeroIfNotNull(secretArr);
            ZeroIfNotNull(additionalArr);
        }
    }

    private static int ToBouncyCastleType(Argon2Kind kind) => kind switch
    {
        Argon2Kind.Argon2d => Argon2Parameters.Argon2d,
        Argon2Kind.Argon2id => Argon2Parameters.Argon2id,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static void ZeroIfNotNull(byte[]? buffer)
    {
        if (buffer is not null)
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    internal static bool AreKdfParametersValid(
        int memoryKiB,
        int iterations,
        int parallelism,
        int maxMemoryKiB = MaxMemoryKiB,
        int maxIterations = MaxIterations,
        int maxParallelism = MaxParallelism,
        ulong maxWorkFactorKiB = MaxWorkFactorKiB)
    {
        if (parallelism < 1 || parallelism > maxParallelism)
        {
            return false;
        }

        if (iterations < 1 || iterations > maxIterations)
        {
            return false;
        }

        if (memoryKiB < 8L * parallelism || memoryKiB > maxMemoryKiB)
        {
            return false;
        }

        var workFactor = (UInt128)(uint)memoryKiB * (UInt128)(uint)iterations;
        return workFactor <= (UInt128)maxWorkFactorKiB;
    }

    private static void ValidateParameters(
        int memoryKiB,
        int iterations,
        int parallelism,
        int outputLength,
        int maxMemoryKiB,
        int maxIterations,
        int maxParallelism,
        ulong maxWorkFactorKiB)
    {
        if (parallelism < 1 || parallelism > maxParallelism)
        {
            throw new ArgumentOutOfRangeException(nameof(parallelism));
        }

        if (iterations < 1 || iterations > maxIterations)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations));
        }

        if (memoryKiB < 8L * parallelism || memoryKiB > maxMemoryKiB)
        {
            throw new ArgumentOutOfRangeException(nameof(memoryKiB));
        }

        var workFactor = (UInt128)(uint)memoryKiB * (UInt128)(uint)iterations;
        if (workFactor > (UInt128)maxWorkFactorKiB)
        {
            throw new ArgumentOutOfRangeException(nameof(memoryKiB), "Argon2 work factor exceeds allowed limit.");
        }

        if (outputLength < 4)
        {
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        }
    }
}
