namespace OmniXterm.Protocols.Ssh.Sftp;

public enum RemoteEditSyncState
{
    Downloading = 0,
    Ready = 1,
    Uploading = 2,
    Synced = 3,
    Error = 4,
    Closed = 5,
}

public sealed record RemoteEditSyncEvent(
    string EditId,
    string SessionId,
    string RemotePath,
    string LocalPath,
    RemoteEditSyncState State,
    string? Message = null);

public sealed record RemoteFileEditHandle(
    string EditId,
    string SessionId,
    string RemotePath,
    string LocalPath,
    string LocalDirectory,
    bool IsExternalWatched,
    bool CreateBackupOnSave);

public sealed record BuiltInRemoteFileDocument(
    RemoteFileEditHandle Handle,
    string Content,
    bool UsesCrLf,
    bool HasUtf8Bom);
