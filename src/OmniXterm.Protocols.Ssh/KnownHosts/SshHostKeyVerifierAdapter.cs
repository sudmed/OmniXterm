using OmniXterm.Contracts.Protocols;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace OmniXterm.Protocols.Ssh.KnownHosts;

internal static class SshHostKeyVerifierAdapter
{
    public static void Attach(
        SshClient client,
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        CancellationToken ct)
    {
        var store = new KnownHostsStore(options.KnownHostsPath);
        int port = options.Port > 0 ? options.Port : 22;

        client.HostKeyReceived += (_, args) =>
            VerifyHostKey(store, options.Host, port, args, hostKeyVerifier, ct);
    }

    internal static void VerifyHostKey(
        KnownHostsStore store,
        string host,
        int port,
        HostKeyEventArgs args,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        CancellationToken ct)
    {
        KnownHostCheckResult check = store
            .VerifyAsync(host, port, args.HostKeyName, args.HostKey, ct)
            .GetAwaiter()
            .GetResult();

        if (check.Status == KnownHostStatus.Matched)
        {
            args.CanTrust = true;
            return;
        }

        if (check.Status is KnownHostStatus.Revoked or KnownHostStatus.Mismatch)
        {
            NotifyHardBlock(host, port, args, check, hostKeyVerifier);
            return;
        }

        HandleTofuChallenge(store, host, port, args, check.ReceivedFingerprint, hostKeyVerifier, ct);
    }

    private static void NotifyHardBlock(
        string host,
        int port,
        HostKeyEventArgs args,
        KnownHostCheckResult check,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier)
    {
        // Hard MITM/revocation block at the protocol layer: notify caller, then unconditionally reject.
        string expected = check.Status == KnownHostStatus.Revoked
            ? "REVOKED"
            : check.ExpectedFingerprint ?? string.Empty;
        var blockChallenge = new HostKeyChallenge(
            host,
            port,
            args.HostKeyName,
            check.ReceivedFingerprint,
            IsKeyMismatch: true,
            ExpectedFingerprint: expected);
        _ = hostKeyVerifier(blockChallenge).GetAwaiter().GetResult();
        args.CanTrust = false;
    }

    private static void HandleTofuChallenge(
        KnownHostsStore store,
        string host,
        int port,
        HostKeyEventArgs args,
        string receivedFingerprint,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        CancellationToken ct)
    {
        var tofuChallenge = new HostKeyChallenge(
            host,
            port,
            args.HostKeyName,
            receivedFingerprint,
            IsKeyMismatch: false,
            ExpectedFingerprint: null);

        HostKeyDecision decision = hostKeyVerifier(tofuChallenge).GetAwaiter().GetResult();
        if (decision == HostKeyDecision.Reject)
        {
            args.CanTrust = false;
            return;
        }

        if (decision == HostKeyDecision.AcceptAndSave)
        {
            store.SaveHostKeyAsync(host, port, args.HostKeyName, args.HostKey, ct)
                .GetAwaiter()
                .GetResult();
        }

        args.CanTrust = true;
    }
}
