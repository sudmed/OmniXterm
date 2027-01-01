using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal sealed class KeePassEntryRecord : IDisposable
{
    public KeePassEntryRecord(string uuidHex, string fullPath, string title, string? username, byte[] passwordBytes)
    {
        UuidHex = uuidHex;
        FullPath = fullPath;
        Title = title;
        Username = username;
        PasswordBytes = passwordBytes;
    }

    public string UuidHex { get; }
    public string FullPath { get; }
    public string Title { get; }
    public string? Username { get; }
    public byte[] PasswordBytes { get; }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(PasswordBytes);
    }
}

internal static class Kdbx4InnerStreamFactory
{
    public static IKeystreamCipher? Create(KdbxInnerStreamKind kind, ReadOnlySpan<byte> streamKey)
    {
        if (kind == KdbxInnerStreamKind.None)
        {
            return null;
        }

        if (kind == KdbxInnerStreamKind.ChaCha20)
        {
            Span<byte> hash = stackalloc byte[64];
            try
            {
                SHA512.HashData(streamKey, hash);
                return new ChaCha20StreamCipher(hash[..32], hash.Slice(32, 12), initialCounter: 0);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(hash);
            }
        }

        Span<byte> salsaKey = stackalloc byte[32];
        ReadOnlySpan<byte> salsaNonce = [0xE8, 0x30, 0x09, 0x4B, 0x97, 0x20, 0x5D, 0x2A];
        try
        {
            SHA256.HashData(streamKey, salsaKey);
            return new Salsa20StreamCipher(salsaKey, salsaNonce);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salsaKey);
        }
    }
}
