namespace OmniXterm.Protocols.Local.Shells;

public sealed record WslDistribution(
    string Name,
    string State,
    int Version,
    bool IsDefault);
