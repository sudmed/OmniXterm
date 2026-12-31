using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Contracts.Protocols;

public sealed record LocalShellInfo(
    string Id,
    string DisplayName,
    string ExecutablePath,
    string Arguments,
    bool IsWsl,
    ShellKind Kind = ShellKind.Custom,
    string? WorkingDirectory = null,
    bool IsDefault = false);

public interface ILocalShellDetector
{
    Task<IReadOnlyList<LocalShellInfo>> DetectAsync(CancellationToken ct = default);
}
