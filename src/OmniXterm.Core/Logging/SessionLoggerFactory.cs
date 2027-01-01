using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Logging;

public sealed class SessionLoggerFactory : ISessionLoggerFactory
{
    private readonly ISecretRedactor? _secretRedactor;
    private readonly IPolicyService? _policyService;
    private readonly IUserOnlyPathAclProtector? _aclProtector;

    public SessionLoggerFactory(
        ISecretRedactor? secretRedactor = null,
        IPolicyService? policyService = null,
        IUserOnlyPathAclProtector? aclProtector = null)
    {
        _secretRedactor = secretRedactor;
        _policyService = policyService;
        _aclProtector = aclProtector;
    }

    public string ResolveFilePath(SessionLogOptions options, SessionLogContext context)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(context);
        return SessionLogPathResolver.ResolveFilePath(options, context, _policyService?.Current);
    }

    public ISessionLogger Create(SessionLogOptions options, SessionLogContext context)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(context);

        string resolvedPath = ResolveFilePath(options, context);
        string title = string.IsNullOrWhiteSpace(context.SessionName)
            ? context.Host
            : $"{context.SessionName} ({context.Host})";

        return new SecretRedactingSessionLogger(
            resolvedPath,
            options.Format,
            options.RedactSecrets,
            options.AppendIfExists,
            _secretRedactor,
            title,
            _aclProtector);
    }
}
