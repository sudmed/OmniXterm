namespace OmniXterm.Contracts.Security;

public interface ISecretRedactor
{
    const string DefaultMask = "[REDACTED]";

    void RegisterSecret(ReadOnlySpan<char> secret);

    void ClearRegisteredSecrets();

    string Redact(string input);
}
