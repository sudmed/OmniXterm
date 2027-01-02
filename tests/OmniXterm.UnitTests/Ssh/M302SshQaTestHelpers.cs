using System.Diagnostics;
using System.IO.Pipes;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Math;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

internal static class M302SshQaTestHelpers
{
    public static async Task RunMultiKeyPipeServerAsync(
        string pipeName,
        IReadOnlyList<(SshPublicKeyInfo Info, ParsedSshPrivateKey Priv)> keys,
        int expectedRequests,
        CancellationToken ct)
    {
        for (int i = 0; i < expectedRequests; i++)
        {
            await using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            await server.WaitForConnectionAsync(ct);
            byte[]? req = await SshAgentWireProtocol.ReadFramedMessageAsync(server, ct);
            Assert.NotNull(req);

            byte[] resp = BuildMockPipeResponse(req!, keys);
            await SshAgentWireProtocol.WriteFramedMessageAsync(server, resp, ct);
        }
    }

    private static byte[] BuildMockPipeResponse(
        byte[] req,
        IReadOnlyList<(SshPublicKeyInfo Info, ParsedSshPrivateKey Priv)> keys)
    {
        if (req[0] == SshAgentWireProtocol.SshAgentRequestIdentities)
        {
            List<SshAgentIdentity> ids = keys
                .Select(k => new SshAgentIdentity(
                    k.Info.Algorithm,
                    k.Info.PublicKeyBlob,
                    k.Info.Sha256Fingerprint,
                    k.Info.Comment ?? string.Empty,
                    SshAgentKind.WindowsOpenSshPipe))
                .ToList();
            return SshAgentWireProtocol.BuildIdentitiesAnswer(ids);
        }

        if (req[0] != SshAgentWireProtocol.SshAgentSignRequest)
        {
            return SshAgentWireProtocol.BuildFailure();
        }

        (byte[] keyBlob, byte[] data, uint flags) = SshAgentWireProtocol.ParseSignRequest(req);
        for (int k = 0; k < keys.Count; k++)
        {
            if (keys[k].Info.PublicKeyBlob.AsSpan().SequenceEqual(keyBlob))
            {
                return SshAgentWireProtocol.BuildSignResponse(
                    SshKeySigner.SignToSshWireBlob(keys[k].Priv.PrivateKey, data, flags));
            }
        }

        return SshAgentWireProtocol.BuildFailure();
    }

    public static void VerifySshSignatureStrict(
        AsymmetricKeyParameter publicKey,
        ReadOnlySpan<byte> data,
        byte[] signatureBlob,
        string keyAlgorithm,
        uint requestedFlags = 0)
    {
        var reader = new SshWireReader(signatureBlob);
        string sigAlg = reader.ReadUtf8String();
        byte[] rawSig = reader.ReadStringBytes();
        byte[] payload = data.ToArray();

        switch (publicKey)
        {
            case Ed25519PublicKeyParameters ed:
                VerifyEd25519(ed, sigAlg, payload, rawSig);
                break;
            case ECPublicKeyParameters ec:
                VerifyEcdsa(ec, keyAlgorithm, sigAlg, payload, rawSig);
                break;
            case RsaKeyParameters rsa:
                VerifyRsa(rsa, sigAlg, requestedFlags, payload, rawSig);
                break;
            default:
                throw new NotSupportedException($"Unexpected key type {publicKey.GetType().Name}");
        }
    }

    private static void VerifyEd25519(Ed25519PublicKeyParameters ed, string sigAlg, byte[] payload, byte[] rawSig)
    {
        Assert.Equal("ssh-ed25519", sigAlg);
        var verifier = new Ed25519Signer();
        verifier.Init(forSigning: false, ed);
        verifier.BlockUpdate(payload, 0, payload.Length);
        Assert.True(verifier.VerifySignature(rawSig));
    }

    private static void VerifyEcdsa(
        ECPublicKeyParameters ec,
        string keyAlgorithm,
        string sigAlg,
        byte[] payload,
        byte[] rawSig)
    {
        Assert.Equal(keyAlgorithm, sigAlg);
        var rsReader = new SshWireReader(rawSig);
        BigInteger r = rsReader.ReadMpint();
        BigInteger s = rsReader.ReadMpint();
        IDigest digest = keyAlgorithm switch
        {
            "ecdsa-sha2-nistp256" => new Sha256Digest(),
            "ecdsa-sha2-nistp384" => new Sha384Digest(),
            "ecdsa-sha2-nistp521" => new Sha512Digest(),
            _ => throw new NotSupportedException($"Unexpected ECDSA alg {keyAlgorithm}"),
        };
        digest.BlockUpdate(payload, 0, payload.Length);
        byte[] hash = new byte[digest.GetDigestSize()];
        digest.DoFinal(hash, 0);
        var ecdsa = new ECDsaSigner();
        ecdsa.Init(forSigning: false, ec);
        Assert.True(ecdsa.VerifySignature(hash, r, s));
    }

    private static void VerifyRsa(
        RsaKeyParameters rsa,
        string sigAlg,
        uint requestedFlags,
        byte[] payload,
        byte[] rawSig)
    {
        string expectedAlg = requestedFlags switch
        {
            SshAgentWireProtocol.FlagRsaSha512 => "rsa-sha2-512",
            SshAgentWireProtocol.FlagRsaSha256 => "rsa-sha2-256",
            _ => "ssh-rsa",
        };
        Assert.Equal(expectedAlg, sigAlg);
        IDigest digest = sigAlg switch
        {
            "rsa-sha2-512" => new Sha512Digest(),
            "rsa-sha2-256" => new Sha256Digest(),
            _ => new Sha1Digest(),
        };
        var verifier = new RsaDigestSigner(digest);
        verifier.Init(forSigning: false, rsa);
        verifier.BlockUpdate(payload, 0, payload.Length);
        Assert.True(verifier.VerifySignature(rawSig));
    }

    public static string TamperPrivateMacLine(string ppk)
    {
        string[] lines = ppk.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("Private-MAC:", StringComparison.Ordinal))
            {
                string trimmed = lines[i].TrimEnd('\r');
                char flipped = trimmed[^1] == '0' ? '1' : '0';
                lines[i] = trimmed[..^1] + flipped + (lines[i].EndsWith('\r') ? "\r" : string.Empty);
                return string.Join('\n', lines);
            }
        }

        throw new InvalidOperationException("Private-MAC line not found in PPK.");
    }

    public static string TamperFirstPrivateDataLine(string ppk)
    {
        string[] lines = ppk.Split('\n');
        for (int i = 0; i < lines.Length - 1; i++)
        {
            if (lines[i].StartsWith("Private-Lines:", StringComparison.Ordinal))
            {
                string dataLine = lines[i + 1].TrimEnd('\r');
                char flipped = dataLine[0] == 'A' ? 'B' : 'A';
                lines[i + 1] = flipped + dataLine[1..] + (lines[i + 1].EndsWith('\r') ? "\r" : string.Empty);
                return string.Join('\n', lines);
            }
        }

        throw new InvalidOperationException("Private-Lines section not found in PPK.");
    }

    public static string? FindSshKeygenOnSystem()
    {
        if (OperatingSystem.IsWindows())
        {
            string winPath = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh-keygen.exe");
            return File.Exists(winPath) ? winPath : null;
        }

        const string unixPath = "/usr/bin/ssh-keygen";
        return File.Exists(unixPath) ? unixPath : null;
    }

    public static string RunProcess(string fileName, string arguments)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        proc.Start();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(15_000), "ssh-keygen timed out.");
        Assert.True(proc.ExitCode == 0, $"ssh-keygen failed ({proc.ExitCode}): {stderr}");
        return stdout;
    }

    public static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    internal sealed class ScriptedPageantTransport(bool isAvailable, Func<byte[], byte[]> handler) : IPageantTransport
    {
        public bool IsAvailable => isAvailable;

        public Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default)
        {
            if (!isAvailable)
            {
                throw new InvalidOperationException("Pageant is not available.");
            }

            return Task.FromResult(handler(requestPayload.ToArray()));
        }
    }

    internal sealed class PassthroughDataProtector : IDataProtector
    {
        public bool IsSupported => true;
        public byte[] Protect(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> entropy = default) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> protectedData, ReadOnlySpan<byte> entropy = default) => protectedData.ToArray();
    }

    internal sealed class SplitMemoryStream(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => input.Length;
        public override long Position { get => input.Position; set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => output.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => input.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => output.WriteAsync(buffer, cancellationToken);
    }
}
