using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace OmniXterm.Core.Security;

internal interface IKeystreamCipher : IDisposable
{
    void XorKeystream(Span<byte> buffer);
}

internal sealed class ChaCha20StreamCipher : IKeystreamCipher
{
    private const int KeyLength = 32;
    private const int NonceLength = 12;
    private const int BlockBytes = 64;
    private static readonly byte[] ZeroKey = new byte[KeyLength];
    private static readonly byte[] ZeroNonce = new byte[NonceLength];

    private readonly ChaCha7539Engine _engine = new();
    private bool _disposed;

    public ChaCha20StreamCipher(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, uint initialCounter = 0)
    {
        if (key.Length != KeyLength)
        {
            throw new ArgumentException("ChaCha20 key must be 32 bytes.", nameof(key));
        }

        if (nonce.Length != NonceLength)
        {
            throw new ArgumentException("ChaCha20 nonce must be 12 bytes.", nameof(nonce));
        }

        _engine.Init(forEncryption: true, new ParametersWithIV(new KeyParameter(key), nonce));
        if (initialCounter > 0)
        {
            AdvanceBlocks(initialCounter);
        }
    }

    public static void Transform(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> input,
        Span<byte> output,
        uint initialCounter = 0)
    {
        if (output.Length < input.Length)
        {
            throw new ArgumentException("Output span is smaller than input.", nameof(output));
        }

        using var cipher = new ChaCha20StreamCipher(key, nonce, initialCounter);
        input.CopyTo(output);
        cipher.XorKeystream(output[..input.Length]);
    }

    public void XorKeystream(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
        {
            return;
        }

        _engine.ProcessBytes(buffer, buffer);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ScrubEngineState();
    }

    private void ScrubEngineState()
    {
        Span<byte> zeroBlock = stackalloc byte[BlockBytes];
        Span<byte> discard = stackalloc byte[BlockBytes];
        try
        {
            _engine.Init(forEncryption: true, new ParametersWithIV(new KeyParameter(ZeroKey), ZeroNonce));
            _engine.ProcessBytes(zeroBlock, discard);
            _engine.Reset();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(discard);
        }
    }

    private void AdvanceBlocks(uint blockCount)
    {
        Span<byte> zeroBlock = stackalloc byte[BlockBytes];
        Span<byte> discard = stackalloc byte[BlockBytes];
        try
        {
            for (uint i = 0; i < blockCount; i++)
            {
                _engine.ProcessBytes(zeroBlock, discard);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(discard);
        }
    }
}

internal sealed class Salsa20StreamCipher : IKeystreamCipher
{
    private const int KeyLength = 32;
    private const int NonceLength = 8;
    private const int BlockBytes = 64;
    private static readonly byte[] ZeroKey = new byte[KeyLength];
    private static readonly byte[] ZeroNonce = new byte[NonceLength];

    private readonly Salsa20Engine _engine = new();
    private bool _disposed;

    public Salsa20StreamCipher(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce)
    {
        if (key.Length != KeyLength)
        {
            throw new ArgumentException("Salsa20 key must be 32 bytes.", nameof(key));
        }

        if (nonce.Length != NonceLength)
        {
            throw new ArgumentException("Salsa20 nonce must be 8 bytes.", nameof(nonce));
        }

        _engine.Init(forEncryption: true, new ParametersWithIV(new KeyParameter(key), nonce));
    }

    public void XorKeystream(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
        {
            return;
        }

        _engine.ProcessBytes(buffer, buffer);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ScrubEngineState();
    }

    private void ScrubEngineState()
    {
        Span<byte> zeroBlock = stackalloc byte[BlockBytes];
        Span<byte> discard = stackalloc byte[BlockBytes];
        try
        {
            _engine.Init(forEncryption: true, new ParametersWithIV(new KeyParameter(ZeroKey), ZeroNonce));
            _engine.ProcessBytes(zeroBlock, discard);
            _engine.Reset();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(discard);
        }
    }
}
