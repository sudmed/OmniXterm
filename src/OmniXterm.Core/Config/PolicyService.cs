using System.Diagnostics;
using System.Text.Json;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Config;

public sealed class PolicyService : IPolicyService
{
    public const string PolicyFileName = "policy.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string? _policyFilePath;
    private readonly Lock _gate = new();
    private EnterprisePolicy _current;

    public PolicyService(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        _policyFilePath = Path.Combine(Path.GetFullPath(baseDirectory), PolicyFileName);
        _current = LoadFromDisk(_policyFilePath);
    }

    public PolicyService(EnterprisePolicy fixedPolicy)
    {
        ArgumentNullException.ThrowIfNull(fixedPolicy);
        _current = Normalize(fixedPolicy);
    }

    public EnterprisePolicy Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public Task ReloadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_policyFilePath is null)
        {
            return Task.CompletedTask;
        }

        EnterprisePolicy reloaded = LoadFromDisk(_policyFilePath);
        lock (_gate)
        {
            _current = reloaded;
        }

        return Task.CompletedTask;
    }

    private static EnterprisePolicy LoadFromDisk(string path)
    {
        if (!File.Exists(path))
        {
            return EnterprisePolicy.Default;
        }

        try
        {
            string json = File.ReadAllText(path);
            EnterprisePolicy? parsed = JsonSerializer.Deserialize<EnterprisePolicy>(json, JsonOptions);
            return parsed is null ? EnterprisePolicy.Default : Normalize(parsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine($"Failed to load enterprise policy from '{path}': {ex.Message}");
            return EnterprisePolicy.Default;
        }
    }

    private static EnterprisePolicy Normalize(EnterprisePolicy policy)
    {
        string? forcedDir = string.IsNullOrWhiteSpace(policy.ForceSessionLoggingDirectory)
            ? null
            : policy.ForceSessionLoggingDirectory.Trim();
        return policy with { ForceSessionLoggingDirectory = forcedDir };
    }
}
