namespace OmniXterm.Contracts;

public sealed record SessionDescriptor(
    Guid Id,
    string Name,
    SessionProtocol Protocol,
    string? Host = null,
    int? Port = null);
