using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Keys;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace OmniXterm.Protocols.Ssh.Agent;

internal sealed class SshAgentPrivateKeySource : IPrivateKeySource
{
    public SshAgentPrivateKeySource(
        IReadOnlyList<SshAgentIdentity> identities,
        ISshAgent agent,
        string? targetHost,
        bool allowLegacyCrypto,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(agent);

        var algorithms = new List<HostAlgorithm>();
        foreach (SshAgentIdentity identity in identities)
        {
            AddIdentityAlgorithms(algorithms, identity, agent, targetHost, allowLegacyCrypto, confirmationCallback, ct);
        }

        HostKeyAlgorithms = algorithms;
    }

    public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }

    private static void AddIdentityAlgorithms(
        List<HostAlgorithm> algorithms,
        SshAgentIdentity identity,
        ISshAgent agent,
        string? targetHost,
        bool allowLegacyCrypto,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback,
        CancellationToken ct)
    {
        if (!string.Equals(identity.Algorithm, SshPublicKeyCodec.AlgRsa, StringComparison.Ordinal))
        {
            algorithms.Add(new SshAgentHostAlgorithm(
                identity.Algorithm, identity, agent, flags: 0, targetHost, confirmationCallback, ct));
            return;
        }

        algorithms.Add(new SshAgentHostAlgorithm(
            "rsa-sha2-512", identity, agent, SshAgentWireProtocol.FlagRsaSha512, targetHost, confirmationCallback, ct));
        algorithms.Add(new SshAgentHostAlgorithm(
            "rsa-sha2-256", identity, agent, SshAgentWireProtocol.FlagRsaSha256, targetHost, confirmationCallback, ct));

        if (allowLegacyCrypto)
        {
            algorithms.Add(new SshAgentHostAlgorithm(
                SshPublicKeyCodec.AlgRsa, identity, agent, flags: 0, targetHost, confirmationCallback, ct));
        }
    }

    private sealed class SshAgentHostAlgorithm : HostAlgorithm
    {
        private readonly byte[] _publicKeyBlob;
        private readonly ISshAgent _agent;
        private readonly uint _flags;
        private readonly string? _targetHost;
        private readonly Func<SshAgentSignRequest, Task<bool>>? _confirmationCallback;
        private readonly CancellationToken _ct;

        public SshAgentHostAlgorithm(
            string name,
            SshAgentIdentity identity,
            ISshAgent agent,
            uint flags,
            string? targetHost,
            Func<SshAgentSignRequest, Task<bool>>? confirmationCallback,
            CancellationToken ct)
            : base(name)
        {
            _publicKeyBlob = identity.PublicKeyBlob.ToArray();
            _agent = agent;
            _flags = flags;
            _targetHost = targetHost;
            _confirmationCallback = confirmationCallback;
            _ct = ct;
        }

        public override byte[] Data => _publicKeyBlob;

        public override byte[] Sign(byte[] data)
        {
            var request = new SshAgentSignRequest(
                _publicKeyBlob,
                data,
                _flags,
                _targetHost,
                IsForwardedRequest: false);

            return _agent.SignAsync(request, _confirmationCallback, _ct).GetAwaiter().GetResult();
        }

        public override bool VerifySignature(byte[] data, byte[] signature) => false;
    }
}
