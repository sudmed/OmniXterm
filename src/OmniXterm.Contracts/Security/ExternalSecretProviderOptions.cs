namespace OmniXterm.Contracts.Security;

public sealed record KeePassProviderOptions(
    string DatabasePath,
    string? KeyFilePath = null,
    bool UseWindowsUserAccount = false);

public interface IKeePassSecretProvider : ISecretProvider, IDisposable
{
    string DatabasePath { get; }

    Task<bool> UnlockAsync(
        ReadOnlyMemory<char> masterPassword,
        string? keyFilePath = null,
        CancellationToken ct = default);

    void Lock();
}

public sealed record CliSecretProfile(
    string ProfileName,
    string ExecutablePath,
    IReadOnlyList<string> ArgumentTemplates,
    TimeSpan Timeout = default,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public TimeSpan EffectiveTimeout =>
        Timeout > TimeSpan.Zero ? Timeout : DefaultTimeout;
}

public sealed record CliSecretProviderOptions(
    IReadOnlyList<CliSecretProfile> Profiles,
    bool IsEnabled = true);
