namespace OmniXterm.Contracts.Security;

public sealed record EnterprisePolicy(
    bool DisableBuiltInServers = false,
    bool DisablePasswordStorage = false,
    bool DisableLegacyProtocols = false,
    bool DisableExternalCliSecretProvider = false,
    string? ForceSessionLoggingDirectory = null,
    bool DisableHostHealthProbes = false)
{
    public static EnterprisePolicy Default => new();
}

public interface IPolicyService
{
    EnterprisePolicy Current { get; }

    Task ReloadAsync(CancellationToken ct = default);
}
