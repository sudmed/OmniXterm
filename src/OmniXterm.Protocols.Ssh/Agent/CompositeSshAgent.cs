using System.Collections.Concurrent;
using System.Diagnostics;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Agent;

public sealed class CompositeSshAgent : ISshAgent
{
    private readonly IReadOnlyList<ISshAgent> _agents;
    private readonly ConcurrentDictionary<SshAgentKind, bool> _enabledByKind = new();
    private int _disposed;

    public CompositeSshAgent(IEnumerable<ISshAgent> agents)
    {
        ArgumentNullException.ThrowIfNull(agents);
        _agents = agents.ToArray();
        foreach (ISshAgent agent in _agents)
        {
            _enabledByKind[agent.Kind] = true;
        }
    }

    public SshAgentKind Kind => SshAgentKind.BuiltInVault;

    public bool IsAvailable =>
        Volatile.Read(ref _disposed) == 0
        && _agents.Any(a => IsAgentEnabled(a.Kind) && a.IsAvailable);

    public bool RequireForwardingConfirmation { get; set; } = true;

    public IReadOnlyList<ISshAgent> Agents => _agents;

    public bool IsAgentEnabled(SshAgentKind kind) =>
        _enabledByKind.TryGetValue(kind, out bool enabled) && enabled;

    public void SetAgentEnabled(SshAgentKind kind, bool enabled) =>
        _enabledByKind[kind] = enabled;

    public bool IsAgentAvailable(SshAgentKind kind) =>
        _agents.Any(a => a.Kind == kind && a.IsAvailable);

    public async Task<IReadOnlyList<SshAgentIdentity>> ListIdentitiesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var collected = new List<SshAgentIdentity>();
        foreach (ISshAgent agent in _agents)
        {
            if (!IsAgentEnabled(agent.Kind) || !agent.IsAvailable)
            {
                continue;
            }

            try
            {
                IReadOnlyList<SshAgentIdentity> identities = await agent.ListIdentitiesAsync(ct).ConfigureAwait(false);
                collected.AddRange(identities);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"SSH agent '{agent.Kind}' failed listing identities: {ex.Message}");
            }
        }

        return collected;
    }

    public async Task<byte[]> SignAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);

        Func<SshAgentSignRequest, Task<bool>>? childCallback =
            await EnforceForwardingConfirmationAsync(request, confirmationCallback).ConfigureAwait(false);

        return await SignWithOwningChildAsync(request, childCallback, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (ISshAgent agent in _agents)
        {
            await agent.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<Func<SshAgentSignRequest, Task<bool>>?> EnforceForwardingConfirmationAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback)
    {
        if (!request.IsForwardedRequest || !RequireForwardingConfirmation)
        {
            return request.IsForwardedRequest ? static _ => Task.FromResult(true) : confirmationCallback;
        }

        if (confirmationCallback is null)
        {
            throw new UnauthorizedAccessException(
                "Forwarded SSH agent signing requires an explicit confirmation callback.");
        }

        bool approved = await confirmationCallback(request).ConfigureAwait(false);
        if (!approved)
        {
            throw new UnauthorizedAccessException("Forwarded SSH agent signing request was denied by user.");
        }

        // Approved once at composite level; avoid double prompting child agents.
        return static _ => Task.FromResult(true);
    }

    private async Task<byte[]> SignWithOwningChildAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? childCallback,
        CancellationToken ct)
    {
        foreach (ISshAgent agent in _agents)
        {
            if (!IsAgentEnabled(agent.Kind) || !agent.IsAvailable)
            {
                continue;
            }

            if (await AgentOwnsKeyAsync(agent, request.PublicKeyBlob, ct).ConfigureAwait(false))
            {
                return await agent.SignAsync(request, childCallback, ct).ConfigureAwait(false);
            }
        }

        throw new KeyNotFoundException("No active SSH agent holds the requested public key.");
    }

    private static async Task<bool> AgentOwnsKeyAsync(
        ISshAgent agent,
        ReadOnlyMemory<byte> publicKeyBlob,
        CancellationToken ct)
    {
        try
        {
            IReadOnlyList<SshAgentIdentity> identities = await agent.ListIdentitiesAsync(ct).ConfigureAwait(false);
            return identities.Any(id => id.PublicKeyBlob.Span.SequenceEqual(publicKeyBlob.Span));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"SSH agent '{agent.Kind}' unavailable during sign lookup: {ex.Message}");
            return false;
        }
    }
}
