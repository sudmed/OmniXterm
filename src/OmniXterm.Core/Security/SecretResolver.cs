using System.Text;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

public sealed class SecretResolver : ISecretResolver
{
    private readonly Dictionary<string, ISecretProvider> _providers;
    private readonly ISecretRedactor? _redactor;

    public SecretResolver(IEnumerable<ISecretProvider> providers, ISecretRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _redactor = redactor;
        _providers = new Dictionary<string, ISecretProvider>(StringComparer.OrdinalIgnoreCase);

        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            _providers[provider.Scheme] = provider;
        }
    }

    public async Task<SecretEntry?> ResolveAsync(string credentialRef, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!CredentialReference.TryParse(credentialRef, out var reference))
        {
            throw new ArgumentException("Invalid credential reference format.", nameof(credentialRef));
        }

        if (!_providers.TryGetValue(reference.Scheme, out var provider))
        {
            throw new NotSupportedException($"No secret provider registered for scheme '{reference.Scheme}'.");
        }

        var key = reference.Key.StartsWith("//", StringComparison.Ordinal)
            ? reference.Key[2..]
            : reference.Key;

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Credential reference key cannot be empty.", nameof(credentialRef));
        }

        var entry = await provider.GetSecretAsync(key, ct).ConfigureAwait(false);
        if (entry is not null && _redactor is not null && entry.SecretBytes.Length > 0)
        {
            RegisterUtf8Secret(entry.SecretBytes, _redactor);
        }

        return entry;
    }

    private static void RegisterUtf8Secret(byte[] secretBytes, ISecretRedactor redactor)
    {
        var maxChars = Encoding.UTF8.GetMaxCharCount(secretBytes.Length);
        var chars = new char[maxChars];
        try
        {
            var count = Encoding.UTF8.GetChars(secretBytes, chars);
            redactor.RegisterSecret(chars.AsSpan(0, count));
        }
        finally
        {
            Array.Clear(chars);
        }
    }
}
