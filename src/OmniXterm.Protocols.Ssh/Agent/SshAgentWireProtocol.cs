using System.Buffers.Binary;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Keys;

namespace OmniXterm.Protocols.Ssh.Agent;

public static class SshAgentWireProtocol
{
    public const byte SshAgentFailure = 5;
    public const byte SshAgentSuccess = 6;
    public const byte SshAgentRequestIdentities = 11;
    public const byte SshAgentIdentitiesAnswer = 12;
    public const byte SshAgentSignRequest = 13;
    public const byte SshAgentSignResponse = 14;

    public const uint FlagRsaSha256 = 0x02;
    public const uint FlagRsaSha512 = 0x04;
    public const int MaxMessageLength = 256 * 1024;

    public static byte[] BuildRequestIdentities() => [SshAgentRequestIdentities];

    public static byte[] BuildFailure() => [SshAgentFailure];

    public static byte[] BuildIdentitiesAnswer(IReadOnlyList<SshAgentIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(identities);

        using var writer = new SshWireWriter();
        writer.WriteByte(SshAgentIdentitiesAnswer);
        writer.WriteUInt32((uint)identities.Count);
        foreach (SshAgentIdentity id in identities)
        {
            writer.WriteString(id.PublicKeyBlob.Span);
            writer.WriteUtf8String(id.Comment ?? string.Empty);
        }

        return writer.ToArray();
    }

    public static IReadOnlyList<SshAgentIdentity> ParseIdentitiesAnswer(
        ReadOnlySpan<byte> payload,
        SshAgentKind sourceKind)
    {
        if (payload.IsEmpty)
        {
            throw new FormatException("SSH agent returned an empty response.");
        }

        var reader = new SshWireReader(payload);
        byte msgType = reader.ReadByte();
        if (msgType == SshAgentFailure)
        {
            return Array.Empty<SshAgentIdentity>();
        }

        if (msgType != SshAgentIdentitiesAnswer)
        {
            throw new FormatException($"Unexpected SSH agent response type {msgType}; expected {SshAgentIdentitiesAnswer}.");
        }

        uint count = reader.ReadUInt32();
        if (count > 4096)
        {
            throw new FormatException($"SSH agent identity count {count} exceeds maximum limit.");
        }

        var result = new List<SshAgentIdentity>((int)count);
        for (uint i = 0; i < count; i++)
        {
            byte[] keyBlob = reader.ReadStringBytes();
            string comment = reader.ReadUtf8String();
            string algorithm = SshPublicKeyCodec.ReadAlgorithmFromBlob(keyBlob);
            string fingerprint = SshPublicKeyCodec.ComputeSha256Fingerprint(keyBlob);
            result.Add(new SshAgentIdentity(algorithm, keyBlob, fingerprint, comment, sourceKind));
        }

        return result;
    }

    public static byte[] BuildSignRequest(ReadOnlySpan<byte> keyBlob, ReadOnlySpan<byte> data, uint flags)
    {
        using var writer = new SshWireWriter();
        writer.WriteByte(SshAgentSignRequest);
        writer.WriteString(keyBlob);
        writer.WriteString(data);
        writer.WriteUInt32(flags);
        return writer.ToArray();
    }

    public static (byte[] KeyBlob, byte[] Data, uint Flags) ParseSignRequest(ReadOnlySpan<byte> payload)
    {
        var reader = new SshWireReader(payload);
        byte msgType = reader.ReadByte();
        if (msgType != SshAgentSignRequest)
        {
            throw new FormatException($"Expected SSH_AGENTC_SIGN_REQUEST (13), got {msgType}.");
        }

        byte[] keyBlob = reader.ReadStringBytes();
        byte[] data = reader.ReadStringBytes();
        uint flags = reader.Remaining >= 4 ? reader.ReadUInt32() : 0;
        return (keyBlob, data, flags);
    }

    public static byte[] BuildSignResponse(ReadOnlySpan<byte> signatureBlob)
    {
        using var writer = new SshWireWriter();
        writer.WriteByte(SshAgentSignResponse);
        writer.WriteString(signatureBlob);
        return writer.ToArray();
    }

    public static byte[] ParseSignResponse(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            throw new FormatException("SSH agent returned an empty sign response.");
        }

        var reader = new SshWireReader(payload);
        byte msgType = reader.ReadByte();
        if (msgType == SshAgentFailure)
        {
            throw new InvalidOperationException("SSH agent refused to sign the requested challenge.");
        }

        if (msgType != SshAgentSignResponse)
        {
            throw new FormatException($"Unexpected SSH agent sign response type {msgType}; expected {SshAgentSignResponse}.");
        }

        return reader.ReadStringBytes();
    }

    public static async Task WriteFramedMessageAsync(
        Stream stream,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (payload.Length is <= 0 or > MaxMessageLength)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), $"SSH agent message size {payload.Length} is out of bounds.");
        }

        byte[] header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payload.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<byte[]?> ReadFramedMessageAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[4];
        int headerRead = await ReadExactOrEofAsync(stream, header, ct).ConfigureAwait(false);
        if (headerRead == 0)
        {
            return null;
        }

        if (headerRead < 4)
        {
            throw new EndOfStreamException("Truncated SSH agent message header.");
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length == 0 || length > MaxMessageLength)
        {
            throw new FormatException($"Invalid SSH agent message length {length}.");
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return payload;
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return totalRead;
            }

            totalRead += read;
        }

        return totalRead;
    }
}
