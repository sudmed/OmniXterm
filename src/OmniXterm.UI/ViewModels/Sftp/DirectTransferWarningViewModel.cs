using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed class DirectTransferWarningViewModel
{
    public DirectTransferWarningViewModel(DirectTransferSecurityWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        Warning = warning;
    }

    public DirectTransferSecurityWarning Warning { get; }

    public string DialogTitle => "Security Warning — Direct Host-to-Host Transfer";

    public string SourceSummary => $"{Warning.SourceHost}:{Warning.SourcePath}";

    public string DestinationSummary => $"{Warning.DestinationHost}:{Warning.DestinationPath}";

    public string WarningMessage => Warning.WarningMessage;
}
