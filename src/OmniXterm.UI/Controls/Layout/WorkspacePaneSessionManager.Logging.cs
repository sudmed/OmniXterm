using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

internal sealed partial class WorkspacePaneSessionManager
{
    public ISessionLoggerFactory? SessionLoggerFactory { get; set; }

    public string? DefaultLogDirectory { get; set; }

    public ISecretRedactor? SecretRedactor { get; set; }

    public void ConfigurePaneHost(TerminalHostView host, LocalShellInfo? explicitShell, string? sessionName = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (SessionLoggerFactory is not null)
        {
            host.SessionLoggerFactory = SessionLoggerFactory;
        }

        if (!string.IsNullOrWhiteSpace(DefaultLogDirectory))
        {
            host.DefaultLogDirectory = DefaultLogDirectory;
        }

        if (SecretRedactor is not null)
        {
            host.SecretRedactor = SecretRedactor;
        }

        if (!string.IsNullOrWhiteSpace(sessionName))
        {
            host.SessionName = sessionName;
        }
        else if (explicitShell is not null)
        {
            host.SessionName = explicitShell.DisplayName;
        }
    }
}
