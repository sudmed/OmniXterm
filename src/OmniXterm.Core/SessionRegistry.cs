using System.Collections.Concurrent;
using OmniXterm.Contracts;

namespace OmniXterm.Core;

public sealed class SessionRegistry
{
    private readonly ConcurrentDictionary<Guid, SessionDescriptor> _sessions = new();

    public int Count => _sessions.Count;

    public void Register(SessionDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.Name);

        if (descriptor.Id == Guid.Empty)
        {
            throw new ArgumentException("Session ID must not be empty.", nameof(descriptor));
        }

        if (!_sessions.TryAdd(descriptor.Id, descriptor))
        {
            throw new InvalidOperationException($"Session '{descriptor.Id}' is already registered.");
        }
    }

    public bool TryGet(Guid id, out SessionDescriptor? descriptor)
    {
        return _sessions.TryGetValue(id, out descriptor);
    }

    public bool Remove(Guid id)
    {
        return _sessions.TryRemove(id, out _);
    }

    public IReadOnlyList<SessionDescriptor> GetAll()
    {
        return [.. _sessions.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
