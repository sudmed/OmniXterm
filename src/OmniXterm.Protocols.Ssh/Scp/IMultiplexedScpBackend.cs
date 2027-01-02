using Renci.SshNet;
using Renci.SshNet.Common;

namespace OmniXterm.Protocols.Ssh.Scp;

internal interface IMultiplexedScpBackend : IDisposable
{
    bool IsConnected { get; }

    IRemotePathTransformation RemotePathTransformation { get; set; }

    event EventHandler<ScpUploadEventArgs>? Uploading;

    event EventHandler<ScpDownloadEventArgs>? Downloading;

    void Upload(FileInfo fileInfo, string path);

    void Upload(Stream source, string path);

    void Download(string filename, FileInfo fileInfo);

    void Download(string filename, Stream destination);
}

internal sealed class SshNetScpBackend : IMultiplexedScpBackend
{
    private readonly ScpClient _client;

    public SshNetScpBackend(ScpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public bool IsConnected => _client.IsConnected;

    public IRemotePathTransformation RemotePathTransformation
    {
        get => _client.RemotePathTransformation;
        set => _client.RemotePathTransformation = value;
    }

    public event EventHandler<ScpUploadEventArgs>? Uploading
    {
        add => _client.Uploading += value;
        remove => _client.Uploading -= value;
    }

    public event EventHandler<ScpDownloadEventArgs>? Downloading
    {
        add => _client.Downloading += value;
        remove => _client.Downloading -= value;
    }

    public void Upload(FileInfo fileInfo, string path) => _client.Upload(fileInfo, path);

    public void Upload(Stream source, string path) => _client.Upload(source, path);

    public void Download(string filename, FileInfo fileInfo) => _client.Download(filename, fileInfo);

    public void Download(string filename, Stream destination) => _client.Download(filename, destination);

    public void Dispose() => _client.Dispose();
}
