using System.Xml;

namespace OmniXterm.Core.Security;

public sealed record Kdbx4Limits(
    int MaxArgon2MemoryKiB = Kdbx4Limits.DefaultMaxArgon2MemoryKiB,
    int MaxArgon2Iterations = Kdbx4Limits.DefaultMaxArgon2Iterations,
    int MaxArgon2Parallelism = Kdbx4Limits.DefaultMaxArgon2Parallelism,
    ulong MaxArgon2WorkFactorKiB = Kdbx4Limits.DefaultMaxArgon2WorkFactorKiB,
    ulong MaxAesKdfRounds = Kdbx4Limits.DefaultMaxAesKdfRounds,
    TimeSpan MaxAesKdfDuration = default,
    ulong AesKdfCheckInterval = Kdbx4Limits.DefaultAesKdfCheckInterval,
    int MaxDecompressedPayloadBytes = Kdbx4Limits.DefaultMaxDecompressedPayloadBytes,
    long MaxXmlCharacters = Kdbx4Limits.DefaultMaxXmlCharacters)
{
    public const int DefaultMaxArgon2MemoryKiB = 524_288;
    public const int DefaultMaxArgon2Iterations = 64;
    public const int DefaultMaxArgon2Parallelism = 16;
    public const ulong DefaultMaxArgon2WorkFactorKiB = 4_194_304UL;
    public const ulong DefaultMaxAesKdfRounds = 500_000_000UL;
    public const ulong DefaultAesKdfCheckInterval = 65_536UL;
    public const int DefaultMaxDecompressedPayloadBytes = 67_108_864;
    public const long DefaultMaxXmlCharacters = 67_108_864L;

    public static readonly TimeSpan DefaultMaxAesKdfDuration = TimeSpan.FromSeconds(10);

    public static Kdbx4Limits Default { get; } = new();

    public TimeSpan EffectiveMaxAesKdfDuration =>
        MaxAesKdfDuration > TimeSpan.Zero ? MaxAesKdfDuration : DefaultMaxAesKdfDuration;

    internal Kdbx4Limits Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxArgon2MemoryKiB, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxArgon2Iterations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxArgon2Parallelism, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxArgon2WorkFactorKiB, 8UL);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxAesKdfRounds, 1UL);
        ArgumentOutOfRangeException.ThrowIfLessThan(AesKdfCheckInterval, 1UL);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxDecompressedPayloadBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxXmlCharacters, 1L);
        if (MaxAesKdfDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAesKdfDuration), "AES-KDF duration limit cannot be negative.");
        }

        return this;
    }
}

internal static class Kdbx4DpapiDetector
{
    // Windows DPAPI CRYPTPROTECT_BLOB header (version 1 + GUID {DF9D8CD0-1501-11D1-8C7A-00C04FC297EB})
    private static ReadOnlySpan<byte> DpapiBlobHeader =>
    [
        0x01, 0x00, 0x00, 0x00,
        0xD0, 0x8C, 0x9D, 0xDF,
        0x01, 0x15, 0xD1, 0x11,
        0x8C, 0x7A, 0x00, 0xC0,
        0x4F, 0xC2, 0x97, 0xEB,
    ];

    public const string WindowsUserAccountNotSupportedMessage =
        "KeePass Windows User Account (DPAPI) key bindings are not supported. Unlock the database using a master password and/or key file instead.";

    public static bool IsDpapiBlob(ReadOnlySpan<byte> data) =>
        data.Length >= DpapiBlobHeader.Length && data[..DpapiBlobHeader.Length].SequenceEqual(DpapiBlobHeader);

    public static bool IndicatesWindowsUserAccount(IReadOnlyDictionary<string, object> customData)
    {
        foreach (var (key, value) in customData)
        {
            if (!IsWindowsUserAccountKeyName(key))
            {
                continue;
            }

            if (IsTruthyIndicator(value))
            {
                return true;
            }
        }

        return false;
    }

    public static NotSupportedException CreateWindowsUserAccountException() =>
        new(WindowsUserAccountNotSupportedMessage);

    public static void ValidateXmlMetaElement(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var moveNext = true;
        while (!moveNext || reader.Read())
        {
            moveNext = true;
            if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "Meta")
            {
                return;
            }

            if (reader.NodeType == XmlNodeType.Element &&
                reader.Name is "WindowsUserAccount" or "ProtectedUserKey")
            {
                var content = reader.ReadElementContentAsString().Trim();
                moveNext = false;
                if (IsTruthyIndicator(content))
                {
                    throw CreateWindowsUserAccountException();
                }
            }
        }
    }

    private static bool IsWindowsUserAccountKeyName(string key) =>
        key.Contains("WindowsUserAccount", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("ProtectedUserKey", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("WUA", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("DPAPI", StringComparison.OrdinalIgnoreCase);

    private static bool IsTruthyIndicator(object value) => value switch
    {
        bool b => b,
        string s => !string.IsNullOrWhiteSpace(s) &&
                    !string.Equals(s.Trim(), "false", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(s.Trim(), "0", StringComparison.Ordinal),
        byte[] bytes => bytes.Length > 0,
        uint u => u != 0,
        ulong ul => ul != 0,
        int i => i != 0,
        long l => l != 0,
        _ => true,
    };
}
