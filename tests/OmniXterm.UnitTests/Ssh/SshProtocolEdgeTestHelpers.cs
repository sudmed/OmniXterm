using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Sessions;
using Renci.SshNet.Common;

namespace OmniXterm.UnitTests.Ssh;

internal static class SshProtocolEdgeTestHelpers
{
    public static HostKeyEventArgs CreateHostKeyEventArgs(string alg, byte[] keyBlob)
    {
        var args = (HostKeyEventArgs)RuntimeHelpers.GetUninitializedObject(typeof(HostKeyEventArgs));
        typeof(HostKeyEventArgs).GetProperty(nameof(HostKeyEventArgs.HostKeyName))!.SetValue(args, alg);
        typeof(HostKeyEventArgs).GetProperty(nameof(HostKeyEventArgs.HostKey))!.SetValue(args, keyBlob);
        return args;
    }

    internal sealed class LoopbackDuplexStream : Stream
    {
        private readonly System.Threading.Channels.Channel<byte[]> _channel =
            System.Threading.Channels.Channel.CreateUnbounded<byte[]>();

        public bool Disposed { get; private set; }
        public override bool CanRead => !Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => !Disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _channel.Writer.TryWrite(buffer.ToArray());
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!await _channel.Reader.WaitToReadAsync(cancellationToken) || !_channel.Reader.TryRead(out byte[]? chunk))
            {
                return 0;
            }

            int n = Math.Min(chunk.Length, buffer.Length);
            chunk.AsMemory(0, n).CopyTo(buffer);
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            _channel.Writer.TryComplete();
            base.Dispose(disposing);
        }
    }

    internal sealed class InMemoryTrustStore : IProxyCommandTrustStore
    {
        private readonly HashSet<string> _approved = new(StringComparer.Ordinal);

        public string ComputeCommandHash(string commandTemplate) =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(commandTemplate.Trim())));

        public Task<bool> IsTrustedAsync(string commandTemplate, CancellationToken ct = default) =>
            Task.FromResult(_approved.Contains(ComputeCommandHash(commandTemplate)));

        public Task TrustAsync(string commandTemplate, string? hostPattern = null, CancellationToken ct = default)
        {
            _approved.Add(ComputeCommandHash(commandTemplate));
            return Task.CompletedTask;
        }

        public Task RevokeAsync(string commandTemplate, CancellationToken ct = default)
        {
            _approved.Remove(ComputeCommandHash(commandTemplate));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TrustedProxyCommandEntry>> ListTrustedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TrustedProxyCommandEntry>>([]);
    }
}
